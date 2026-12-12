// Developer red-first, K8-139 (CSE re-review cse_rereview_267b81c.md N3, Info): a sync world whose partition has NO user
// (userId null - the unpartitioned store of older test seams; a personal phone builds none, a workstation null world runs
// no engine) used to release its parked blocked_auth entries on ANYONE's sign-in. Fix: releaseBlockedAuth is not called
// for a world with no user; such entries are re-queued only by queue.recover() at the next build (restart gate re-check).
// Mock shape copied from k8136-refusal-keeps-entries.test.ts (session mocked WITHOUT currentUserId -> the null world).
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

describe('K8-139 N3: a world with no user never releases its parked entries on a sign-in', () => {
  test('null world: blocked_auth entries stay parked after a sign-in announcement', async () => {
    const world = await runtime().syncWorldAsync();
    await settleAsync();
    await world.queue.enqueue(entry('e-sig'), newOp('op-sig', 'wo-1', 'signature'));
    await world.engine.syncNow();
    await settleAsync();
    expect((await world.queue.all()).find(o => o.opId === 'op-sig')?.state).toBe('blocked_auth');

    mockRefused = false; // somebody signs in
    for (const cb of mockSignedInCbs) await cb();
    await settleAsync();

    expect((await world.queue.all()).find(o => o.opId === 'op-sig')?.state).toBe('blocked_auth'); // RED before K8-139: queued
    expect(intakeCalls()).toHaveLength(0);
  });
});
