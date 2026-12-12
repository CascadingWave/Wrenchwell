// Run 8 R4b WIRING (QA Engineer, tests first, RED): the RUNNING app path - the sync runtime (src/sync/runtime.ts) -
// calls the R4 modules (the standing wiring rule: one test per new module proving the app calls it).
//   K8-54(a) / MOB-23: after a pass the runtime POSTs /mobile/sync/runs and PUTs /mobile/devices/{id} (never a mode).
//   K8-60: a 401 + a refused refresh + a device-secret status of revoked -> the op goes to POST /mobile/sync/quarantine
//          through the device-secret client and is quarantined locally (control: status ok -> blocked_auth as today).
//   MOB-20: the runtime polls GET /mobile/devices/{id}/status with the device secret; wipe_requested ends with the
//          store wiped, "wiped" reported, the keystore erased and the app on /wipe.
//   K8-63(4): the runtime opens the ACTIVE workstation user's store - createStoreAsync({userId}) - and a switched user
//          gets their own world; a personal device (no active profile) keeps the personal store.
// Mock shape follows runtime-fix3.test.ts (session client mocked, a REAL MemoryStore under the REAL queue/engine).
import { MemoryStore } from '../../store/memory';
import { entry, newOp } from '../../testing/r2Contract';
import type { LocalStore } from '../../store/types';

type Call = { method: string; path: string; body?: unknown };
const mockCalls: Call[] = [];
let mockOpAnswer: () => unknown = () => ({ kind: 'problem', status: 503, problem: { status: 503 }, replayed: false });
const mockRefresh = jest.fn<Promise<string | null | 'unreachable'>, []>(async () => 'renewed');
const mockErase = jest.fn(async () => undefined);
const mockSignedOutCbs: Array<() => unknown> = [];

function mockAnswer(method: string, path: string, body?: unknown): unknown {
  mockCalls.push({ method, path, body });
  if (path.startsWith('/api/v1/work-orders/')) return mockOpAnswer();
  if (path.includes('/sync/manifest')) return { kind: 'ok', status: 200, body: { workOrders: [] }, replayed: false };
  if (path.includes('/sync/changes')) return { kind: 'ok', status: 200, body: { items: [], cursor: 'c0' }, replayed: false };
  if (path.includes('/sync/reconcile')) return { kind: 'ok', status: 200, body: { items: [] }, replayed: false };
  return { kind: 'ok', status: 200, body: {}, replayed: false };
}

jest.mock('../../auth/session', () => ({
  __esModule: true,
  client: () => ({
    get: async (path: string) => mockAnswer('GET', path),
    post: async (path: string, body?: unknown) => mockAnswer('POST', path, body),
    put: async (path: string, body?: unknown) => mockAnswer('PUT', path, body),
    send: async (method: string, path: string, o?: { body?: unknown }) => mockAnswer(method, path, o?.body),
  }),
  refreshAsync: () => mockRefresh(),
  onSignedIn: jest.fn(),
  onSignedOut: (cb: () => unknown) => { mockSignedOutCbs.push(cb); },
  deviceRowIdAsync: async () => 'dev-row-9',
  requestContext: () => ({ appVersion: '1.2.0', platform: 'ios', deviceId: 'dev-row-9' }),
  eraseDeviceKeysAsync: () => mockErase(),
  hasAccess: () => true,
}));

const mockSecretCalls: Call[] = [];
let mockStatus: { status: string; finalSync: boolean; finalSyncWindowSeconds: number } = { status: 'ok', finalSync: false, finalSyncWindowSeconds: 0 };
jest.mock('../../device/secretClient', () => ({
  __esModule: true,
  deviceSecretSendAsync: async (method: string, path: string, body?: unknown) => {
    mockSecretCalls.push({ method, path, body });
    if (method === 'GET' && path.endsWith('/status')) return { kind: 'ok', status: 200, body: mockStatus };
    if (path.endsWith('/sync/quarantine')) return { kind: 'ok', status: 200, body: { status: 'received', held: (body as { items: unknown[] }).items.length } };
    return { kind: 'ok', status: 200, body: { status: (body as { state?: string } | undefined)?.state ?? 'ok' } };
  },
}), { virtual: true });

jest.mock('expo-device', () => ({ __esModule: true, modelName: 'Pixel 9', osVersion: '16' }), { virtual: true });

const mockReplace = jest.fn();
jest.mock('expo-router', () => ({ __esModule: true, router: { replace: (...a: unknown[]) => mockReplace(...a), push: jest.fn() } }));

const mockCreateStore = jest.fn<Promise<LocalStore>, [({ userId?: string } | undefined)?]>();
jest.mock('../../store/factory', () => ({ __esModule: true, createStoreAsync: (...a: [({ userId?: string } | undefined)?]) => mockCreateStore(...a) }));

let mockActive: { userId: string; displayName: string } | null = null;
jest.mock('../../workstation', () => ({
  __esModule: true,
  MaxProfiles: 20,
  workstation: () => ({ current: () => mockActive }),
}), { virtual: true });

function runtime(): typeof import('../runtime') {
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  return require('../runtime') as typeof import('../runtime');
}

let store: MemoryStore;

beforeEach(() => {
  jest.resetModules();
  jest.useFakeTimers({ now: Date.parse('2026-11-12T08:00:00Z') });
  mockCalls.length = 0;
  mockSecretCalls.length = 0;
  mockSignedOutCbs.length = 0;
  mockReplace.mockClear();
  mockErase.mockClear();
  mockRefresh.mockReset().mockResolvedValue('renewed');
  mockOpAnswer = () => ({ kind: 'problem', status: 503, problem: { status: 503 }, replayed: false });
  mockStatus = { status: 'ok', finalSync: false, finalSyncWindowSeconds: 0 };
  store = new MemoryStore();
  mockActive = null;
  mockCreateStore.mockReset().mockImplementation(async () => store);
});

afterEach(async () => {
  for (const cb of mockSignedOutCbs) await cb();
  jest.useRealTimers();
});

async function settleAsync(): Promise<void> {
  for (let i = 0; i < 5; i++) await jest.advanceTimersByTimeAsync(1);
}

describe('K8-54(a) / MOB-23: the runtime reports the run and the device after a pass', () => {
  test('two entries left waiting: POST /mobile/sync/runs {unsyncedAfter 2} and PUT /mobile/devices/dev-row-9 {unsyncedCount 2}', async () => {
    const world = await runtime().syncWorldAsync();
    await settleAsync();
    await world.queue.enqueue(entry('e1'), newOp('op-1', 'wo-1'));
    await world.queue.enqueue(entry('e2'), newOp('op-2', 'wo-2'));
    mockCalls.length = 0;

    await world.engine.syncNow();
    await settleAsync();

    const run = mockCalls.find(c => c.method === 'POST' && c.path === '/api/v1/mobile/sync/runs');
    expect(run).toBeDefined(); // RED today: the app never calls the run report (K8-54 a)
    const runBody = run?.body as { unsyncedAfter?: number; result?: string; appVersion?: string; startedAt?: string };
    expect(runBody.unsyncedAfter).toBe(2);
    expect(['completed', 'partial', 'failed']).toContain(runBody.result);
    expect(runBody.startedAt).toBeTruthy();

    const device = mockCalls.find(c => c.method === 'PUT' && c.path === '/api/v1/mobile/devices/dev-row-9');
    expect(device).toBeDefined();
    const deviceBody = device?.body as Record<string, unknown>;
    expect(deviceBody.unsyncedCount).toBe(2);
    expect(deviceBody).not.toHaveProperty('mode'); // K8-57(1): the app never sends mode
  });
});

describe('K8-60: a revoked device sends held work to the quarantine intake (device secret)', () => {
  test('401 + refused refresh + status revoked -> POST /mobile/sync/quarantine with the op; the op is quarantined', async () => {
    mockOpAnswer = () => ({ kind: 'problem', status: 401, problem: { status: 401 }, replayed: false });
    mockRefresh.mockResolvedValue(null);
    mockStatus = { status: 'revoked', finalSync: false, finalSyncWindowSeconds: 0 };
    const world = await runtime().syncWorldAsync();
    await settleAsync();
    await world.queue.enqueue(entry('e1'), newOp('op-held', 'wo-1', 'closeout'));

    await world.engine.syncNow();
    await settleAsync();

    const intake = mockSecretCalls.find(c => c.method === 'POST' && c.path === '/api/v1/mobile/sync/quarantine');
    expect(intake).toBeDefined();
    const items = (intake?.body as { items: { opId: string; kind: string }[] }).items;
    expect(items.map(i => i.opId)).toContain('op-held');
    expect((await world.queue.all()).find(op => op.opId === 'op-held')?.state).toBe('quarantined');
    // the bearer routes never carried the intake
    expect(mockCalls.some(c => c.path.includes('/sync/quarantine'))).toBe(false);
  });

  test('control: a refused refresh on an ACTIVE device (status ok) keeps blocked_auth and sends nothing to the intake', async () => {
    mockOpAnswer = () => ({ kind: 'problem', status: 401, problem: { status: 401 }, replayed: false });
    mockRefresh.mockResolvedValue(null);
    const world = await runtime().syncWorldAsync();
    await settleAsync();
    await world.queue.enqueue(entry('e1'), newOp('op-auth', 'wo-1'));

    await world.engine.syncNow();
    await settleAsync();

    expect(mockSecretCalls.some(c => c.path.endsWith('/sync/quarantine'))).toBe(false);
    expect((await world.queue.all()).find(op => op.opId === 'op-auth')?.state).toBe('blocked_auth');
  });
});

describe('MOB-20: the runtime polls the device status with the device secret', () => {
  test('a pass reads GET /mobile/devices/dev-row-9/status through the device-secret client', async () => {
    const world = await runtime().syncWorldAsync();
    await settleAsync();
    await world.engine.syncNow();
    await settleAsync();

    expect(mockSecretCalls.some(c => c.method === 'GET' && c.path === '/api/v1/mobile/devices/dev-row-9/status')).toBe(true);
  });

  test('wipe_requested ("wipe now"): store wiped, held op to the intake, wiped reported, keys erased, app on /wipe', async () => {
    const world = await runtime().syncWorldAsync();
    await settleAsync();
    await store.put({ collection: 'work_order', id: 'wo-1', value: { title: 'Transfer pump 2 bearing' }, updatedAt: '2026-11-12T07:00:00.000Z' });
    await world.queue.enqueue(entry('e1'), newOp('op-w', 'wo-1'));
    mockStatus = { status: 'wipe_requested', finalSync: false, finalSyncWindowSeconds: 0 };

    await world.engine.syncNow();
    await settleAsync();

    expect(mockSecretCalls.some(c => c.path.endsWith('/sync/quarantine') && JSON.stringify(c.body).includes('op-w'))).toBe(true);
    expect(mockSecretCalls.some(c => c.method === 'POST' && c.path === '/api/v1/mobile/devices/dev-row-9/status'
      && (c.body as { state?: string }).state === 'wiped')).toBe(true);
    expect(await store.list('work_order')).toHaveLength(0);
    expect(await store.listLedger()).toHaveLength(0);
    expect(mockErase).toHaveBeenCalled();
    expect(mockReplace).toHaveBeenCalledWith('/wipe');
  });
});

describe("K8-63(4) WIRING: the sync runtime uses the ACTIVE user's store", () => {
  const userA = { userId: '0193a1b2-0000-7000-8000-00000000000a', displayName: 'Tess Technician' };
  const userB = { userId: '0193a1b2-0000-7000-8000-00000000000b', displayName: 'Rex Operator' };

  test('workstation user B active: the store is opened with {userId: B}', async () => {
    mockActive = userB;
    await runtime().syncWorldAsync();
    await settleAsync();

    expect(mockCreateStore.mock.calls.some(c => c[0]?.userId === userB.userId)).toBe(true);
    expect(mockCreateStore.mock.calls.some(c => c[0]?.userId === userA.userId)).toBe(false);
  });

  test("a user switch gives the new user their OWN world: A's queued op is not in B's queue", async () => {
    const stores = new Map<string, MemoryStore>();
    mockCreateStore.mockImplementation(async (o?: { userId?: string }) => {
      const key = o?.userId ?? 'personal';
      if (!stores.has(key)) stores.set(key, new MemoryStore());
      return stores.get(key)!;
    });
    mockActive = userA;
    const worldA = await runtime().syncWorldAsync();
    await settleAsync();
    await worldA.queue.enqueue(entry('e-a'), newOp('op-a-private', 'wo-a'));

    mockActive = userB;
    const worldB = await runtime().syncWorldAsync();
    await settleAsync();

    expect(worldB.store).not.toBe(worldA.store);
    expect((await worldB.queue.all()).map(op => op.opId)).not.toContain('op-a-private');
    expect((await worldA.queue.all()).map(op => op.opId)).toContain('op-a-private'); // A's entry stays under A
  });

  test('a personal device (no active profile) keeps the personal store (no userId)', async () => {
    await runtime().syncWorldAsync();
    await settleAsync();
    expect(mockCreateStore.mock.calls.every(c => c[0]?.userId === undefined)).toBe(true);
  });
});
