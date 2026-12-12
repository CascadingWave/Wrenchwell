// Run 8 R4b K8-60 CLIENT OBLIGATION (QA Engineer, tests first, RED): a queued op whose 401 is followed by a FAILED
// refresh because the device was revoked or wiped goes to the quarantine intake (device secret) and is marked
// quarantined locally - never dropped, never parked in blocked_auth forever (r4Contract Q6). A 401 whose refresh
// SUCCEEDS still retries normally, and a plain refused refresh keeps today's blocked_auth (controls). The R2/R3
// queue tests are untouched: refresh/intake are additive options.
import { MemoryStore } from '../../store/memory';
import { entry, newOp, type SendResult } from '../../testing/r2Contract';
import { load, type IntakeOutcome, type R4QueueModule } from '../../testing/r4Contract';
import type { QueueOp } from '../../store/types';

const queueModule = () => load<R4QueueModule>('../index', 'MOB-07 / K8-60');

const unauthorized: SendResult = { kind: 'problem', status: 401, problem: { code: 'unauthenticated' } };
const ok: SendResult = { kind: 'ok', status: 200, body: {} };

let store: MemoryStore;
let clock: number;

beforeEach(async () => {
  store = new MemoryStore();
  await store.open([]);
  clock = Date.parse('2026-11-12T08:00:00.000Z');
});

function world(o: {
  send: (op: QueueOp) => Promise<SendResult>;
  refresh: () => Promise<boolean | 'device_revoked'>;
  intake?: (ops: QueueOp[]) => Promise<IntakeOutcome>;
}) {
  return queueModule().createQueue({ store, send: o.send, refresh: o.refresh, intake: o.intake, now: () => clock, random: () => 0 });
}

const stateOf = async (q: { all(): Promise<QueueOp[]> }, opId: string) => (await q.all()).find(op => op.opId === opId)?.state;

describe('K8-60: 401 + refresh refused because the device is revoked -> quarantine intake', () => {
  test('the op goes to the intake with its full content and is marked quarantined locally', async () => {
    const intake = jest.fn(async (ops: QueueOp[]): Promise<IntakeOutcome> => ({ sent: ops.map(o => o.opId), failed: [] }));
    const q = world({ send: async () => unauthorized, refresh: async () => 'device_revoked', intake });
    await q.enqueue(entry('e1'), newOp('op-sig', 'wo-1', 'signature'));

    await q.drainOnce();

    expect(intake).toHaveBeenCalled();
    const sentOps = intake.mock.calls.flatMap(c => c[0]);
    const held = sentOps.find(op => op.opId === 'op-sig');
    expect(held).toBeDefined();
    expect(held?.kind).toBe('signature');
    expect(held?.path).toBe('/api/v1/work-orders/wo-1/time');
    expect(await stateOf(q, 'op-sig')).toBe('quarantined');
    const op = (await q.all()).find(o => o.opId === 'op-sig');
    expect(op?.lastErrorCode).toBe('device_revoked');
  });

  test('EVERY held unsent op (other records too, and ops already in blocked_auth) goes to the intake', async () => {
    const intake = jest.fn(async (ops: QueueOp[]): Promise<IntakeOutcome> => ({ sent: ops.map(o => o.opId), failed: [] }));
    // first a plain refused refresh parks op-old in blocked_auth (today's behaviour)
    let revoked = false;
    const q = world({ send: async () => unauthorized, refresh: async () => (revoked ? 'device_revoked' : false), intake });
    await q.enqueue(entry('e0'), newOp('op-old', 'wo-0'));
    await q.drainOnce();
    expect(await stateOf(q, 'op-old')).toBe('blocked_auth');
    await q.enqueue(entry('e1'), newOp('op-a', 'wo-1'));
    await q.enqueue(entry('e2'), newOp('op-b', 'wo-2'));
    await q.enqueue(entry('e3'), newOp('op-b2', 'wo-2')); // behind op-b on the same record

    revoked = true;
    await q.drainOnce();

    const sentIds = new Set(intake.mock.calls.flatMap(c => c[0]).map(op => op.opId));
    for (const id of ['op-old', 'op-a', 'op-b', 'op-b2']) {
      expect(sentIds.has(id)).toBe(true);
      expect(await stateOf(q, id)).toBe('quarantined');
    }
  });

  test('an intake that fails keeps the op ON THE DEVICE, retryable - never dropped, never blocked_auth', async () => {
    let intakeUp = false;
    const intake = jest.fn(async (ops: QueueOp[]): Promise<IntakeOutcome> =>
      (intakeUp ? { sent: ops.map(o => o.opId), failed: [] } : { sent: [], failed: ops.map(o => o.opId) }));
    const q = world({ send: async () => unauthorized, refresh: async () => 'device_revoked', intake });
    await q.enqueue(entry('e1'), newOp('op-keep', 'wo-1', 'closeout'));

    await q.drainOnce();
    const first = await stateOf(q, 'op-keep');
    expect(first).toBeDefined(); // never dropped
    expect(first).not.toBe('blocked_auth');
    expect(first).not.toBe('applied');
    expect(first).not.toBe('quarantined'); // the server never took it

    intakeUp = true;
    clock += 60 * 60_000; // past any backoff
    await q.drainOnce();
    expect(await stateOf(q, 'op-keep')).toBe('quarantined');
  });

  test('a recover() after the failure does not lose the op either (restart safety)', async () => {
    const intake = jest.fn(async (ops: QueueOp[]): Promise<IntakeOutcome> => ({ sent: [], failed: ops.map(o => o.opId) }));
    const q = world({ send: async () => unauthorized, refresh: async () => 'device_revoked', intake });
    await q.enqueue(entry('e1'), newOp('op-r', 'wo-1'));
    await q.drainOnce();
    await q.recover();
    expect((await q.all()).map(o => o.opId)).toContain('op-r');
  });
});

describe('K8-60 controls', () => {
  test('a 401 whose refresh SUCCEEDS retries the op normally; the intake is never used', async () => {
    const intake = jest.fn(async (): Promise<IntakeOutcome> => ({ sent: [], failed: [] }));
    let calls = 0;
    const q = world({ send: async () => (++calls === 1 ? unauthorized : ok), refresh: async () => true, intake });
    await q.enqueue(entry('e1'), newOp('op-ok', 'wo-1'));

    await q.drainOnce();

    expect(await stateOf(q, 'op-ok')).toBe('applied');
    expect(intake).not.toHaveBeenCalled();
  });

  test('a refused refresh that is NOT a revoke keeps today\'s blocked_auth and never uses the intake', async () => {
    const intake = jest.fn(async (): Promise<IntakeOutcome> => ({ sent: [], failed: [] }));
    const q = world({ send: async () => unauthorized, refresh: async () => false, intake });
    await q.enqueue(entry('e1'), newOp('op-auth', 'wo-1'));

    await q.drainOnce();

    expect(await stateOf(q, 'op-auth')).toBe('blocked_auth');
    expect(intake).not.toHaveBeenCalled();
  });

  test('the quarantine move is in the ledger (the op leaves the queue only as a recorded outcome)', async () => {
    const intake = jest.fn(async (ops: QueueOp[]): Promise<IntakeOutcome> => ({ sent: ops.map(o => o.opId), failed: [] }));
    const q = world({ send: async () => unauthorized, refresh: async () => 'device_revoked', intake });
    await q.enqueue(entry('e1'), newOp('op-l', 'wo-1'));
    await q.drainOnce();

    const ledger = await store.listLedger('op-l');
    expect(ledger.some(r => r.toState === 'quarantined')).toBe(true);
  });
});
