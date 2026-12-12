// Run 8 R4b review fix K8-66 (2) (QA Engineer, tests first, RED against 80bec08): signing back in to the SAME
// partition restarts its engine. verify_80bec08 #2: sign-out stops the engine (runtime onSignedOut), activeKey never
// resets, so the next syncWorldAsync for the same key skips engine.start() - nothing sends (and no wipe/revoke poll
// runs) until the app restarts. Covers the personal device (key '') and a workstation user back after an idle
// sign-out. The runtime may learn the sign-in from syncWorldAsync or from a session listener (onSignedIn /
// onSessionStarted) - both are fired here, so either placement passes. Mock shape follows runtime-r4.test.ts.
import { MemoryStore } from '../../store/memory';
import { entry, newOp } from '../../testing/r2Contract';
import type { LocalStore } from '../../store/types';

type Call = { method: string; path: string };
const mockCalls: Call[] = [];
const mockSignedOut: Array<() => unknown> = [];
const mockSignedIn: Array<() => unknown> = [];

function mockAnswer(method: string, path: string): unknown {
  mockCalls.push({ method, path });
  if (path.includes('/sync/manifest')) return { kind: 'ok', status: 200, body: { workOrders: [] }, replayed: false };
  if (path.includes('/sync/changes')) return { kind: 'ok', status: 200, body: { items: [], cursor: 'c0' }, replayed: false };
  if (path.includes('/sync/reconcile')) return { kind: 'ok', status: 200, body: { items: [] }, replayed: false };
  return { kind: 'ok', status: 201, body: {}, replayed: false };
}

const mockSub = (list: Array<() => unknown>) => (cb: () => unknown) => { list.push(cb); return () => undefined; };
jest.mock('../../auth/session', () => ({
  __esModule: true,
  client: () => ({
    get: async (p: string) => mockAnswer('GET', p),
    post: async (p: string) => mockAnswer('POST', p),
    put: async (p: string) => mockAnswer('PUT', p),
    send: async (m: string, p: string) => mockAnswer(m, p),
  }),
  refreshAsync: async () => 'renewed',
  onSignedIn: (cb: () => unknown) => mockSub(mockSignedIn)(cb),
  onSessionStarted: (cb: () => unknown) => mockSub(mockSignedIn)(cb),
  onSignedOut: (cb: () => unknown) => mockSub(mockSignedOut)(cb),
  onBeforeSignOut: () => () => undefined,
  deviceRowIdAsync: async () => 'dev-row-9',
  requestContext: () => ({ appVersion: '1.2.0', platform: 'ios', deviceId: 'dev-row-9' }),
  eraseDeviceKeysAsync: async () => undefined,
  hasAccess: () => true,
  keystoreGetAsync: async () => null,
  keystoreSetAsync: async () => undefined,
  keystoreDeleteAsync: async () => undefined,
}));

jest.mock('../../device/secretClient', () => ({
  __esModule: true,
  deviceSecretSendAsync: async (method: string) => (method === 'GET'
    ? { kind: 'ok', status: 200, body: { status: 'ok', finalSync: false, finalSyncWindowSeconds: 0 } }
    : { kind: 'ok', status: 200, body: {} }),
}));

jest.mock('expo-router', () => ({ __esModule: true, router: { replace: jest.fn(), push: jest.fn() } }));
jest.mock('expo-device', () => ({ __esModule: true, modelName: 'Pixel 9', osVersion: '16' }));

const mockStores = new Map<string, MemoryStore>();
jest.mock('../../store/factory', () => ({
  __esModule: true,
  createStoreAsync: async (o?: { userId?: string }) => {
    const key = o?.userId ?? 'personal';
    if (!mockStores.has(key)) mockStores.set(key, new ((jest.requireActual('../../store/memory') as typeof import('../../store/memory')).MemoryStore)());
    return mockStores.get(key)!;
  },
}));

let mockActive: { userId: string; displayName: string } | null = null;
jest.mock('../../workstation', () => ({
  __esModule: true,
  MaxProfiles: 20,
  workstation: () => ({ current: () => mockActive, profiles: async () => [], restoreAsync: async () => mockActive }),
}));

function runtime(): typeof import('../runtime') {
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  return require('../runtime') as typeof import('../runtime');
}

beforeEach(() => {
  jest.resetModules();
  jest.useFakeTimers({ now: Date.parse('2026-11-12T08:00:00Z') });
  mockCalls.length = 0;
  mockSignedOut.length = 0;
  mockSignedIn.length = 0;
  mockStores.clear();
  mockActive = null;
});

afterEach(async () => {
  for (const cb of mockSignedOut) await cb();
  jest.useRealTimers();
});

async function settleAsync(): Promise<void> {
  for (let i = 0; i < 5; i++) await jest.advanceTimersByTimeAsync(1);
}

async function signOutAsync(): Promise<void> { for (const cb of [...mockSignedOut]) await cb(); }
async function signInAsync(): Promise<void> { for (const cb of [...mockSignedIn]) await cb(); }

const opSendsTo = (path: string) => mockCalls.filter(c => c.path.includes(path)).length;

describe('K8-66 (2): sign out, then sign in to the same partition - the engine runs and drains again', () => {
  test('personal device: after sign-out + sign-in an entry queued afterwards is sent within one tick WITHOUT syncNow', async () => {
    const world = await runtime().syncWorldAsync();
    await settleAsync();

    await signOutAsync(); // the loop stops; the queue is kept (D32)
    await signInAsync();
    const again = await runtime().syncWorldAsync(); // the next screen asks for the world
    expect(again.store).toBe(world.store); // the same partition
    await settleAsync();

    await again.queue.enqueue(entry('e1'), newOp('op-after-return', 'wo-ret'));
    await jest.advanceTimersByTimeAsync(5_100);
    await settleAsync();

    expect(opSendsTo('/work-orders/wo-ret/time')).toBeGreaterThanOrEqual(1); // RED at 80bec08: never restarted
    expect((await again.queue.all()).find(op => op.opId === 'op-after-return')?.state).toBe('applied');
  });

  test('workstation user A back after an idle sign-out: A\'s engine runs again and drains A\'s queue', async () => {
    mockActive = { userId: '0193a1b2-0000-7000-8000-00000000000a', displayName: 'Tess Technician' };
    const world = await runtime().syncWorldAsync();
    await settleAsync();
    await world.queue.enqueue(entry('e1'), newOp('op-a-waiting', 'wo-a'));
    await signOutAsync(); // idle sign-out (_layout -> signOutAsync)
    mockActive = null;
    mockCalls.length = 0;

    mockActive = { userId: '0193a1b2-0000-7000-8000-00000000000a', displayName: 'Tess Technician' };
    await signInAsync();
    await runtime().syncWorldAsync();
    await jest.advanceTimersByTimeAsync(5_100);
    await settleAsync();

    expect(opSendsTo('/work-orders/wo-a/time')).toBeGreaterThanOrEqual(1);
  });

  test('the status poll runs again after the return (a remote wipe or revoke is learned in this process)', async () => {
    await runtime().syncWorldAsync();
    await settleAsync();
    await signOutAsync();
    await signInAsync();
    await runtime().syncWorldAsync();
    mockCalls.length = 0;
    await jest.advanceTimersByTimeAsync(5_100);
    await settleAsync();

    // a pass ran: the pull (manifest) is the first thing a pass does
    expect(mockCalls.some(c => c.path.includes('/sync/manifest'))).toBe(true);
  });
});
