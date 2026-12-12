// Run 8 R5a A3 WIRING (QA Engineer, tests first, RED): the RUNNING runtime (src/sync/runtime.ts) pulls EVERY download
// collection the screens read - work_order, lookup, asset, count (K8-67 1+2) - not only work_order as today, and what
// it pulls lands where the screens read it (r5Contract S1/S2). Mock shape follows runtime-r4.test.ts (session client
// mocked, a REAL MemoryStore under the REAL queue/engine/pull).
import { MemoryStore } from '../../store/memory';
import type { LocalStore } from '../../store/types';
import {
  A3Collections, LookupIds, WoId, WoLookupsValue, serverAssetRow, serverCountRow, serverLookupRow, serverWorkOrderRow,
} from '../../testing/r5Contract';

type Call = { method: string; path: string; body?: unknown };
const mockCalls: Call[] = [];
const mockSignedOutCbs: Array<() => unknown> = [];

function mockPage(collection: string | null): unknown[] {
  switch (collection) {
    case 'work_order': return [serverWorkOrderRow()];
    case 'lookup': return [
      serverLookupRow(LookupIds.authMe, { permissions: ['requests.create', 'work_orders.create', 'inventory.count'] }),
      serverLookupRow(LookupIds.signatureSettings, { part11: false, workstation: false }),
      serverLookupRow(LookupIds.woLookups, WoLookupsValue),
    ];
    case 'asset': return [serverAssetRow('a-91', 'AST-000091', 'Conveyor 3', 'site-1', 'loc-9')];
    case 'count': return [serverCountRow('cc-31')];
    default: return [];
  }
}

function mockAnswer(method: string, path: string, body?: unknown): unknown {
  mockCalls.push({ method, path, body });
  if (path.includes('/sync/manifest')) return { kind: 'ok', status: 200, body: { workOrders: [{ id: WoId, rowVersion: 4 }] }, replayed: false };
  if (path.includes('/sync/changes')) {
    const collection = /[?&]collection=([a-z_]+)/.exec(path)?.[1] ?? null;
    return { kind: 'ok', status: 200, body: { items: mockPage(collection), cursor: `c-${collection}` }, replayed: false };
  }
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
  refreshAsync: async () => 'renewed',
  onSignedIn: jest.fn(),
  onSignedOut: (cb: () => unknown) => { mockSignedOutCbs.push(cb); },
  deviceRowIdAsync: async () => 'dev-row-9',
  requestContext: () => ({ appVersion: '1.2.0', platform: 'ios', deviceId: 'dev-row-9' }),
  eraseDeviceKeysAsync: async () => undefined,
  hasAccess: () => true,
}));

jest.mock('../../device/secretClient', () => ({
  __esModule: true,
  deviceSecretSendAsync: async (method: string, path: string) =>
    method === 'GET' && path.endsWith('/status')
      ? { kind: 'ok', status: 200, body: { status: 'ok', finalSync: false, finalSyncWindowSeconds: 0 } }
      : { kind: 'ok', status: 200, body: {} },
}), { virtual: true });

jest.mock('expo-device', () => ({ __esModule: true, modelName: 'Pixel 9', osVersion: '16' }), { virtual: true });
jest.mock('expo-router', () => ({ __esModule: true, router: { replace: jest.fn(), push: jest.fn() } }));

const mockCreateStore = jest.fn<Promise<LocalStore>, [({ userId?: string } | undefined)?]>();
jest.mock('../../store/factory', () => ({ __esModule: true, createStoreAsync: (...a: [({ userId?: string } | undefined)?]) => mockCreateStore(...a) }));

jest.mock('../../workstation', () => ({
  __esModule: true,
  MaxProfiles: 20,
  workstation: () => ({ current: () => null }),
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
  mockSignedOutCbs.length = 0;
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

describe('A3 WIRING: one pass pulls every collection the screens read', () => {
  test('GET /mobile/sync/changes is asked for work_order, lookup, asset AND count', async () => {
    const world = await runtime().syncWorldAsync();
    await settleAsync();
    await world.engine.syncNow();
    await settleAsync();

    const asked = new Set(mockCalls
      .filter(c => c.method === 'GET' && c.path.startsWith('/api/v1/mobile/sync/changes'))
      .map(c => /[?&]collection=([a-z_]+)/.exec(c.path)?.[1]));
    for (const c of A3Collections) expect(asked).toContain(c); // RED today: only work_order is pulled
  });

  test('after the pass the store holds what each screen reads: WO detail, auth_me, wo_lookups, asset, count', async () => {
    const world = await runtime().syncWorldAsync();
    await settleAsync();
    await world.engine.syncNow();
    await settleAsync();

    const woValue = (await store.get('work_order', WoId))?.value as { steps?: unknown[]; closeoutRules?: unknown };
    expect(woValue?.steps).toHaveLength(3);
    expect(woValue?.closeoutRules).toBeDefined();
    expect(((await store.get('lookup', 'auth_me'))?.value as { permissions?: string[] })?.permissions).toContain('work_orders.create');
    expect(((await store.get('lookup', 'wo_lookups'))?.value as { types?: unknown[] })?.types).toHaveLength(2);
    expect(((await store.get('asset', 'a-91'))?.value as { code?: string })?.code).toBe('AST-000091');
    expect(((await store.get('count', 'cc-31'))?.value as { code?: string })?.code).toBe('CC-000031');
    // each collection keeps its OWN cursor (a resumable pull per collection)
    for (const c of A3Collections) expect((await store.get('sync_cursor', c))?.value).toEqual({ cursor: `c-${c}` });
  });
});
