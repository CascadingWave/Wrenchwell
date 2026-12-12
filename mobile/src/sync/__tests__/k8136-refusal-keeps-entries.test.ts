// Run 8 K8-136 F1 (CSE final review cse_final_f86b3f3.md, Medium, signatures - Developer red-first): the RUNNING sync
// path (src/sync/runtime.ts). Before the fix ANY definite refusal of the refresh handed every unsent entry to the server
// quarantine (auth_lost), where a signature, a closeout, a transition and a stock issue are never replayed - so an
// offline signature never reached the record under its signer's name after a plain expiry or an IP allow-list refusal.
// Now: ONLY a refusal the server names user_deactivated (K8-117, MOB-21-AC4 - kept) goes to the intake; every other
// refusal keeps the entries ON THE DEVICE (blocked_auth, "Sign in to send"), and after the person signs in again they
// are sent as that person. Mock shape follows runtime-r4.test.ts (session mocked; REAL MemoryStore, queue and engine).
import { MemoryStore } from '../../store/memory';
import { entry, newOp } from '../../testing/r2Contract';
import type { LocalStore } from '../../store/types';

type Call = { method: string; path: string; body?: unknown };
const mockCalls: Call[] = [];
let mockOpAnswer: () => unknown = () => ({ kind: 'problem', status: 401, problem: { status: 401 }, replayed: false });
const mockRefresh = jest.fn<Promise<string | null | 'unreachable'>, []>(async () => null);
let mockRefused = true;
let mockReason: string | null = 'sign_in_again';
const mockSignedInCbs: Array<() => unknown> = [];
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
  refreshRefused: () => mockRefused,
  refreshRefusedReason: () => (mockRefused ? mockReason : null),
  onSignedIn: (cb: () => unknown) => { mockSignedInCbs.push(cb); return () => undefined; },
  onSignedOut: (cb: () => unknown) => { mockSignedOutCbs.push(cb); },
  deviceRowIdAsync: async () => 'dev-row-9',
  requestContext: () => ({ appVersion: '1.2.0', platform: 'ios', deviceId: 'dev-row-9' }),
  eraseDeviceKeysAsync: async () => undefined,
  hasAccess: () => true,
  // K8-139 (CSE N3, disclosed setup change): the world must belong to a person for that person's sign-in to release it.
  // Was: no currentUserId in this mock (the null world, which K8-139 no longer releases on a sign-in).
  currentUserId: () => 'u-1',
}));

const mockSecretCalls: Call[] = [];
jest.mock('../../device/secretClient', () => ({
  __esModule: true,
  deviceSecretSendAsync: async (method: string, path: string, body?: unknown) => {
    mockSecretCalls.push({ method, path, body });
    if (method === 'GET' && path.endsWith('/status')) return { kind: 'ok', status: 200, body: { status: 'ok', finalSync: false, finalSyncWindowSeconds: 0 } };
    if (path.endsWith('/sync/quarantine')) return { kind: 'ok', status: 200, body: { status: 'received', held: (body as { items: unknown[] }).items.length } };
    return { kind: 'ok', status: 200, body: { status: 'ok' } };
  },
}), { virtual: true });

jest.mock('expo-device', () => ({ __esModule: true, modelName: 'Pixel 9', osVersion: '16' }), { virtual: true });
jest.mock('expo-router', () => ({ __esModule: true, router: { replace: jest.fn(), push: jest.fn() } }));

const mockCreateStore = jest.fn<Promise<LocalStore>, [({ userId?: string } | undefined)?]>();
jest.mock('../../store/factory', () => ({ __esModule: true, createStoreAsync: (...a: [({ userId?: string } | undefined)?]) => mockCreateStore(...a) }));
jest.mock('../../workstation', () => ({ __esModule: true, MaxProfiles: 20, workstation: () => ({ current: () => null }) }), { virtual: true });

function runtime(): typeof import('../runtime') {
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  return require('../runtime') as typeof import('../runtime');
}

let store: MemoryStore;

beforeEach(() => {
  jest.resetModules();
  jest.useFakeTimers({ now: Date.parse('2026-11-14T08:00:00Z') });
  mockCalls.length = 0;
  mockSecretCalls.length = 0;
  mockSignedInCbs.length = 0;
  mockSignedOutCbs.length = 0;
  mockRefresh.mockReset().mockResolvedValue(null);
  mockOpAnswer = () => ({ kind: 'problem', status: 401, problem: { status: 401 }, replayed: false });
  mockRefused = true;
  mockReason = 'sign_in_again';
  store = new MemoryStore();
  mockCreateStore.mockReset().mockImplementation(async () => store);
});

afterEach(async () => {
  for (const cb of mockSignedOutCbs) await cb();
  jest.useRealTimers();
});

async function settleAsync(): Promise<void> {
  for (let i = 0; i < 5; i++) await jest.advanceTimersByTimeAsync(1);
}

const intakeCalls = () => mockSecretCalls.filter(c => c.method === 'POST' && c.path.endsWith('/sync/quarantine'));

describe('K8-136 F1: a refusal that is NOT a deactivation keeps the entries on the device', () => {
  test('an offline signature and closeout, refresh refused (expiry / IP allow-list): nothing reaches the intake; both wait as "Sign in to send"', async () => {
    const world = await runtime().syncWorldAsync();
    await settleAsync();
    await world.queue.enqueue(entry('e-sig'), newOp('op-sig', 'wo-1', 'signature'));
    await world.queue.enqueue(entry('e-close'), newOp('op-close', 'wo-2', 'closeout'));

    await world.engine.syncNow();
    await settleAsync();

    expect(intakeCalls()).toHaveLength(0); // RED before the fix: both went to the intake (auth_lost, never replayed)
    const all = await world.queue.all();
    expect(all.find(o => o.opId === 'op-sig')?.state).toBe('blocked_auth');
    expect(all.find(o => o.opId === 'op-close')?.state).toBe('blocked_auth');
  });

  test('after the person signs in again the kept signature is SENT (as that person) and applied', async () => {
    const world = await runtime().syncWorldAsync();
    await settleAsync();
    await world.queue.enqueue(entry('e-sig'), newOp('op-sig', 'wo-1', 'signature'));
    await world.engine.syncNow();
    await settleAsync();
    expect((await world.queue.all()).find(o => o.opId === 'op-sig')?.state).toBe('blocked_auth');

    // the online sign-in: new tokens end the refusal, the session announces the sign-in
    mockRefused = false;
    mockOpAnswer = () => ({ kind: 'ok', status: 200, body: {}, replayed: false });
    for (const cb of mockSignedInCbs) await cb();
    await settleAsync();
    await world.engine.syncNow();
    await settleAsync();

    expect(mockCalls.filter(c => c.path.startsWith('/api/v1/work-orders/wo-1') || c.path.startsWith('/api/v1/work-orders/')).length).toBeGreaterThan(0);
    expect((await world.queue.all()).find(o => o.opId === 'op-sig')?.state).toBe('applied'); // RED before: blocked_auth until a restart
    expect(intakeCalls()).toHaveLength(0);
  });
});

describe('K8-136 F1 control (K8-117 kept): the server names the person deactivated', () => {
  test('user_deactivated: every unsent entry goes to the intake once and is held for administrator review', async () => {
    mockReason = 'user_deactivated';
    const world = await runtime().syncWorldAsync();
    await settleAsync();
    await world.queue.enqueue(entry('e-n1'), newOp('op-n1', 'wo-1', 'note'));
    await world.queue.enqueue(entry('e-sig'), newOp('op-sig', 'wo-2', 'signature'));

    await world.engine.syncNow();
    await settleAsync();

    expect(intakeCalls()).toHaveLength(1);
    const items = (intakeCalls()[0].body as { items: { opId: string }[] }).items.map(i => i.opId).sort();
    expect(items).toEqual(['op-n1', 'op-sig']);
    expect((await world.queue.all()).every(o => o.state === 'quarantined' && o.lastErrorCode === 'session_refused')).toBe(true);
  });
});
