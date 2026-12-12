// Run 8 R4b MR8-15 / K8-54(a) / K8-60 (QA Engineer, tests first, RED): the quarantine intake client (r4Contract Q5).
// Held ops leave the device as QuarantineEnvelope rows (MobileSyncContracts.cs line 53: opId, kind, method, path, body,
// occurredAt, clientTime - nothing else), through the device-secret client, at most 20 per call (the server's
// per-minute default, MobileQuarantineService.cs), and the answer names which ops the server took - an op the server
// did not take is reported failed, never assumed sent.
import { load, opIn, type IntakeModule } from '../../testing/r4Contract';

const mockSecretSend = jest.fn();
jest.mock('../secretClient', () => ({
  __esModule: true,
  deviceSecretSendAsync: (...a: unknown[]) => mockSecretSend(...a),
}));

const intake = () => load<IntakeModule>('../intake', 'MR8-15 / K8-60');

beforeEach(() => {
  mockSecretSend.mockReset().mockImplementation(async (_m: string, _p: string, body: { items: unknown[] }) =>
    ({ kind: 'ok', status: 200, body: { status: 'received', held: body.items.length } }));
});

describe('MR8-15: the quarantine envelope', () => {
  test('EXACTLY the seven QuarantineEnvelope members, values unchanged', () => {
    const op = opIn('0193a1b2-c3d4-7e5f-8a9b-000000000001', 'blocked_auth', {
      kind: 'closeout', method: 'POST', path: '/api/v1/work-orders/wo-9/closeout',
      body: { finding: 'found', whatWasDone: 'Replaced the bearing', occurredAt: '2026-11-12T06:00:00.000Z' },
      occurredAt: '2026-11-12T06:00:00.000Z', clientTime: '2026-11-12T06:00:05.000Z', attempts: 3, lastErrorCode: '401',
    });
    const e = intake().quarantineEnvelope(op);

    // Developer amendment (K8-66 S4, disclosed): the envelope may ALSO carry the op's author `userId` (the server verifies it
    // against the device's sessions); the seven original members are unchanged and nothing else may be added.
    expect(Object.keys(e).filter(k => k !== 'userId').sort()).toEqual(['body', 'clientTime', 'kind', 'method', 'occurredAt', 'opId', 'path']);
    expect(e).toEqual({
      opId: op.opId, kind: 'closeout', method: 'POST', path: '/api/v1/work-orders/wo-9/closeout', body: op.body,
      occurredAt: '2026-11-12T06:00:00.000Z', clientTime: '2026-11-12T06:00:05.000Z',
    });
  });
});

describe('K8-60: sendToIntakeAsync', () => {
  test('POSTs /api/v1/mobile/sync/quarantine {items} through the device-secret client and answers the ops it took', async () => {
    const ops = [opIn('op-1', 'queued'), opIn('op-2', 'blocked_auth')];
    const out = await intake().sendToIntakeAsync(ops);

    expect(mockSecretSend).toHaveBeenCalledTimes(1);
    const [method, path, body] = mockSecretSend.mock.calls[0] as [string, string, { items: { opId: string }[] }];
    expect(method).toBe('POST');
    expect(path).toBe('/api/v1/mobile/sync/quarantine');
    expect(body.items.map(i => i.opId)).toEqual(['op-1', 'op-2']);
    expect(out.sent.sort()).toEqual(['op-1', 'op-2']);
    expect(out.failed).toEqual([]);
  });

  test('25 held ops go in calls of at most 20 items each and every op is sent once', async () => {
    const ops = Array.from({ length: 25 }, (_, i) => opIn(`op-${i}`, 'queued'));
    const out = await intake().sendToIntakeAsync(ops);

    const sizes = mockSecretSend.mock.calls.map(c => (c[2] as { items: unknown[] }).items.length);
    expect(Math.max(...sizes)).toBeLessThanOrEqual(20);
    const sentIds = mockSecretSend.mock.calls.flatMap(c => (c[2] as { items: { opId: string }[] }).items.map(i => i.opId));
    expect(new Set(sentIds).size).toBe(25);
    expect(out.sent).toHaveLength(25);
  });

  test('a network failure or a 429 marks those ops FAILED (never assumed sent) - nothing is dropped', async () => {
    mockSecretSend.mockReset()
      .mockResolvedValueOnce({ kind: 'network', error: 'offline' });
    const out = await intake().sendToIntakeAsync([opIn('op-a', 'queued'), opIn('op-b', 'queued')]);
    expect(out.sent).toEqual([]);
    expect(out.failed.sort()).toEqual(['op-a', 'op-b']);

    mockSecretSend.mockReset().mockResolvedValue({ kind: 'problem', status: 429, problem: { status: 429 } });
    const limited = await intake().sendToIntakeAsync([opIn('op-c', 'queued')]);
    expect(limited.sent).toEqual([]);
    expect(limited.failed).toEqual(['op-c']);
  });

  test('a wrong-secret 401 is a failure too (the op stays on the device)', async () => {
    mockSecretSend.mockReset().mockResolvedValue({ kind: 'problem', status: 401, problem: { status: 401 } });
    const out = await intake().sendToIntakeAsync([opIn('op-d', 'queued')]);
    expect(out.failed).toEqual(['op-d']);
    expect(out.sent).toEqual([]);
  });

  test('no ops: no call', async () => {
    const out = await intake().sendToIntakeAsync([]);
    expect(mockSecretSend).not.toHaveBeenCalled();
    expect(out).toEqual({ sent: [], failed: [] });
  });
});
