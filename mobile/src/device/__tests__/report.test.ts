// Run 8 R4b MOB-23 (QA Engineer, tests first, RED): the device report (r4Contract Q3). The app reports name, OS,
// app version, build and the unsynced count through PUT /mobile/devices/{id} - NEVER a mode (K8-57 1: the mode is
// set by an Administrator only) and never the device secret (R8-40) - and reports each sync run through
// POST /mobile/sync/runs with the server's own vocabulary (MobileSyncService.cs: completed | partial | failed).
import { load, opIn, type DeviceReportModule } from '../../testing/r4Contract';

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async (k: string) => (k === 'ww.device.secret' ? 'secret-never-sent' : null)),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

jest.mock('expo-device', () => ({ __esModule: true, modelName: 'iPhone 15', osVersion: '18.1', deviceName: 'Tess phone' }));

type Call = { method: string; path: string; body?: unknown };
const mockCalls: Call[] = [];
jest.mock('../../auth/session', () => ({
  __esModule: true,
  ...jest.requireActual('../../auth/session'),
  deviceRowIdAsync: async () => 'dev-row-42',
  client: () => ({
    put: async (path: string, body?: unknown) => { mockCalls.push({ method: 'PUT', path, body }); return { kind: 'ok', status: 204, body: undefined, replayed: false }; },
    send: async (method: string, path: string, o?: { body?: unknown }) => { mockCalls.push({ method, path, body: o?.body }); return { kind: 'ok', status: 204, body: undefined, replayed: false }; },
    post: async (path: string, body?: unknown) => { mockCalls.push({ method: 'POST', path, body }); return { kind: 'ok', status: 200, body: {}, replayed: false }; },
    get: async (path: string) => { mockCalls.push({ method: 'GET', path }); return { kind: 'ok', status: 200, body: {}, replayed: false }; },
  }),
}));

const report = () => load<DeviceReportModule>('../report', 'MOB-23');

beforeEach(() => { mockCalls.length = 0; });

describe('MOB-23: the device report body', () => {
  test('carries EXACTLY the five UpdateOwnDeviceRequest members - never mode, secret or token', () => {
    const body = report().deviceReportBody({ deviceName: 'iPhone 15', osVersion: '18.1', appVersion: '1.2.0', build: '42', unsyncedCount: 2 });

    expect(Object.keys(body).sort()).toEqual(['appVersion', 'build', 'deviceName', 'osVersion', 'unsyncedCount']);
    expect(body).toEqual({ deviceName: 'iPhone 15', osVersion: '18.1', appVersion: '1.2.0', build: '42', unsyncedCount: 2 });
    expect(JSON.stringify(body)).not.toMatch(/mode|secret|token/i);
  });

  test('a device name over 100 characters is never sent longer than 100', () => {
    const body = report().deviceReportBody({ deviceName: 'X'.repeat(140), osVersion: '18.1', appVersion: '1.2.0', build: '42', unsyncedCount: 0 });
    expect((body.deviceName ?? '').length).toBeLessThanOrEqual(100);
    expect((body.deviceName ?? '').length).toBeGreaterThan(0);
  });

  test('unsyncedCount counts every op still held on the device (all but applied and withdrawn)', () => {
    const ops = [
      opIn('a', 'queued'), opIn('b', 'in_flight'), opIn('c', 'conflict'), opIn('d', 'rejected'), opIn('e', 'quarantined'),
      opIn('f', 'blocked_auth'), opIn('g', 'blocked_version'), opIn('h', 'needs_attention'), opIn('i', 'applied'), opIn('j', 'withdrawn'),
    ];
    expect(report().unsyncedCount(ops)).toBe(8);
    expect(report().unsyncedCount([])).toBe(0);
  });
});

describe('MOB-23-AC2: the sync-run report', () => {
  test('a run that leaves 2 entries waiting reports unsyncedAfter 2 and result partial', () => {
    const before = [opIn('a', 'queued'), opIn('b', 'queued'), opIn('c', 'queued'), opIn('d', 'queued')];
    const after = [opIn('a', 'applied'), opIn('b', 'applied'), opIn('c', 'queued'), opIn('d', 'queued')];
    const body = report().syncRunReport({ startedAt: '2026-11-12T08:00:00.000Z', appVersion: '1.2.0', before, after });

    expect(body).toEqual({
      applied: 2, conflicts: 0, rejected: 0, quarantined: 0, withdrawn: 0, unsyncedAfter: 2,
      appVersion: '1.2.0', result: 'partial', startedAt: '2026-11-12T08:00:00.000Z',
    });
  });

  test('counts only ops that ENTERED a state during the run (an op already applied before is not re-counted)', () => {
    const before = [opIn('old', 'applied'), opIn('a', 'queued'), opIn('b', 'queued'), opIn('c', 'queued'), opIn('q', 'queued')];
    const after = [opIn('old', 'applied'), opIn('a', 'conflict'), opIn('b', 'rejected'), opIn('c', 'applied'), opIn('q', 'quarantined')];
    const body = report().syncRunReport({ startedAt: '2026-11-12T08:00:00.000Z', appVersion: '1.2.0', before, after });

    expect(body.applied).toBe(1);
    expect(body.conflicts).toBe(1);
    expect(body.rejected).toBe(1);
    expect(body.quarantined).toBe(1);
    expect(body.unsyncedAfter).toBe(3); // conflict + rejected + quarantined are still held on the device
  });

  test('an emptied queue reports completed with unsyncedAfter 0; the result is always the server vocabulary', () => {
    const body = report().syncRunReport({
      startedAt: '2026-11-12T08:00:00.000Z', appVersion: '1.2.0', before: [opIn('a', 'queued')], after: [opIn('a', 'applied')],
    });
    expect(body.result).toBe('completed');
    expect(body.unsyncedAfter).toBe(0);
    expect(['completed', 'partial', 'failed']).toContain(body.result);
  });
});

describe('MOB-23-AC1: reportDeviceAsync sends PUT /mobile/devices/{device row id}', () => {
  test('the PUT names the device row, defaults the name to the model and never sends a mode or the secret', async () => {
    await report().reportDeviceAsync({ unsyncedCount: 2 });

    const puts = mockCalls.filter(c => c.method === 'PUT');
    expect(puts).toHaveLength(1);
    expect(puts[0].path).toBe('/api/v1/mobile/devices/dev-row-42');
    const body = puts[0].body as Record<string, unknown>;
    expect(body.deviceName).toBe('iPhone 15');
    expect(body.unsyncedCount).toBe(2);
    expect(typeof body.appVersion).toBe('string');
    expect(typeof body.build).toBe('string');
    expect(body).not.toHaveProperty('mode');
    expect(JSON.stringify(mockCalls)).not.toContain('secret-never-sent');
  });
});
