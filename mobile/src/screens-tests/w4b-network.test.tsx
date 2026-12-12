// Run 8 WIRING ROUND W4b (QA Engineer, tests first, RED): the phone detects offline and back online by itself (audit cross-cutting
// finding 8: "Phone never detects offline. sync/runtime.ts:340-352 relies on navigator.onLine and window events, which do not
// exist on native"; expo-network is a dependency and is used nowhere). Jest, because a browser CAN fire online/offline events
// (the live web target is exactly the case that works today) - only the native signal is missing.
// MECHANISM today: networkSignal() = navigator.onLine (undefined on native -> "online" for ever) + window 'online'/'offline'
// listeners (globalThis.addEventListener: none on native). So on a phone the engine never pauses when the signal drops (each
// pass burns a 15 s timeout per call) and never resumes the moment it returns (it waits for the 5 s tick at best).
// Contract: on the device the runtime's network signal follows expo-network - it subscribes with
// addNetworkStateListener (and may seed from getNetworkStateAsync); a state change to not connected PAUSES the engine (a
// "Sync now" sends nothing, no /mobile/sync call), a change back to connected RESUMES it at once (a pass starts without the
// tick and without "Sync now"). No browser event is needed for either.
// REAL: sync/runtime (world, engine, queue, pull), store/factory (Jest MemoryStore partition). FAKED (mock* only): the session
// seam (the client answers like the server), expo-network (the OS network state), device-secret client, keystore, router.

const mockUser: { id: string | null } = { id: null };
const mockStarted: Array<() => unknown> = [];
const mockBeforeChange: Array<() => unknown> = [];
const mockCalls: { at: number; what: string }[] = [];

type NetState = { type: string; isConnected: boolean; isInternetReachable: boolean };
const mockNet: { state: NetState; listeners: Array<(s: NetState) => void> } = {
  state: { type: 'WIFI', isConnected: true, isInternetReachable: true },
  listeners: [],
};

function mockAnswer(method: string, path: string): unknown {
  mockCalls.push({ at: Date.now(), what: `${method} ${path}` });
  const ok = (b: unknown) => ({ kind: 'ok', status: 200, body: b, replayed: false });
  if (path.includes('/sync/manifest')) return ok({ workOrders: [], assets: [], counts: [] });
  if (path.includes('/sync/changes')) {
    const collection = /[?&]collection=([a-z_]+)/.exec(path)?.[1] ?? '';
    return ok({ items: [], cursor: `c-${collection}` });
  }
  if (path.includes('/sync/fetch')) return ok({ items: [] });
  if (path.includes('/sync/reconcile')) return ok({ items: [] });
  return ok({});
}

jest.mock('../auth/session', () => ({
  __esModule: true,
  client: () => ({
    get: async (path: string) => mockAnswer('GET', path),
    post: async (path: string) => mockAnswer('POST', path),
    put: async (path: string) => mockAnswer('PUT', path),
    send: async (method: string, path: string) => mockAnswer(method, path),
  }),
  refreshAsync: async () => 'renewed',
  currentAccessToken: () => 'access-1',
  hasAccess: () => mockUser.id !== null,
  currentUserId: () => mockUser.id,
  signedInUserIdAsync: async () => mockUser.id,
  lastUserAsync: async () => null,
  personalUsersAsync: async () => (mockUser.id !== null ? [mockUser.id] : []),
  onSignedIn: () => () => undefined,
  onSignedOut: () => () => undefined,
  onSessionStarted: (cb: () => unknown) => { mockStarted.push(cb); return () => undefined; },
  onBeforeSessionChange: (cb: () => unknown) => { mockBeforeChange.push(cb); return () => undefined; },
  deviceRowIdAsync: async () => 'dev-row-9',
  requestContext: () => ({ appVersion: '1.2.0', platform: 'android', deviceId: 'dev-row-9' }),
  eraseDeviceKeysAsync: async () => undefined,
  uuidV7: () => '01a1d600-0000-7000-8000-000000000001',
}));

jest.mock('expo-network', () => ({
  __esModule: true,
  NetworkStateType: { NONE: 'NONE', UNKNOWN: 'UNKNOWN', CELLULAR: 'CELLULAR', WIFI: 'WIFI' },
  getNetworkStateAsync: jest.fn(async () => mockNet.state),
  addNetworkStateListener: jest.fn((listener: (s: NetState) => void) => {
    mockNet.listeners.push(listener);
    return { remove: () => { mockNet.listeners = mockNet.listeners.filter(l => l !== listener); } };
  }),
  useNetworkState: () => mockNet.state,
}));

jest.mock('../device/secretClient', () => ({
  __esModule: true,
  deviceSecretSendAsync: async (method: string, path: string) =>
    method === 'GET' && path.endsWith('/status')
      ? { kind: 'ok', status: 200, body: { status: 'ok', finalSync: false, finalSyncWindowSeconds: 0 } }
      : { kind: 'ok', status: 200, body: {} },
}), { virtual: true });
jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));
jest.mock('expo-router', () => ({ __esModule: true, router: { replace: jest.fn(), push: jest.fn(), back: jest.fn() } }));
jest.mock('expo-device', () => ({ __esModule: true, modelName: 'Pixel 9', osVersion: '16' }), { virtual: true });
jest.mock('../workstation', () => ({
  __esModule: true,
  MaxProfiles: 20,
  deviceModeCached: () => 'personal',
  workstation: () => ({ current: () => null }),
}));

const UserId = '01a1cc78-688c-7e3a-a371-58f2464f1e1d';
const syncCalls = (since: number) => mockCalls.filter(c => c.at >= since && c.what.includes('/mobile/sync/'));
const sleep = (ms: number) => new Promise(r => setTimeout(r, ms));

/** The OS reports a network change (expo-network's listener) - no browser event of any kind. */
function osSays(connected: boolean): void {
  mockNet.state = { type: connected ? 'WIFI' : 'NONE', isConnected: connected, isInternetReachable: connected };
  for (const l of [...mockNet.listeners]) l(mockNet.state);
}

afterEach(async () => {
  for (const cb of mockBeforeChange) await cb(); // stops every engine (K8-66 1) so no tick outlives the test
});

describe('W4b offline detection on the device follows expo-network (no browser event needed)', () => {
  test('signal lost -> the engine pauses ("Sync now" sends nothing); signal back -> a pass starts at once', async () => {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const Network = require('expo-network') as { addNetworkStateListener: jest.Mock };
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const runtime = require('../sync/runtime') as typeof import('../sync/runtime');
    // a fresh sign-in (auth/session signInAsync's seams): the person's world is built and its engine started
    for (const cb of mockBeforeChange) await cb();
    mockUser.id = UserId;
    for (const cb of mockStarted) await cb();
    const { engine } = await runtime.syncWorldAsync();
    await engine.syncNow();
    /* precondition: the first pass ran online */ expect(syncCalls(0).length).toBeGreaterThan(0);

    // RED today: runtime.ts networkSignal() never asks expo-network
    /* the runtime subscribes to the OS network state (expo-network) */ expect(Network.addNetworkStateListener).toHaveBeenCalled();

    // the signal drops: the engine is paused - a "Sync now" makes no /mobile/sync call
    osSays(false);
    const offAt = Date.now();
    await engine.syncNow();
    await sleep(300);
    /* paused: nothing is attempted while the OS says not connected */ expect(syncCalls(offAt)).toHaveLength(0);

    // the signal returns: a pass starts AT ONCE (well inside the 5 s tick), without "Sync now"
    const onAt = Date.now();
    osSays(true);
    await sleep(1_500);
    /* resumed by the OS signal alone */ expect(syncCalls(onAt).some(c => c.what.includes('/sync/manifest'))).toBe(true);
  }, 30_000);
});
