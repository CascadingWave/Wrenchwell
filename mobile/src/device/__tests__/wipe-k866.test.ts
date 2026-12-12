// Run 8 R4b review fix K8-66 (3)+(4)+S5+S6 and the client half of S4 (QA Engineer, tests first, RED against 80bec08):
// A WIPE NEVER LOSES SILENTLY on a workstation. Every partition's held ops (not only the active user's) reach the
// quarantine intake BEFORE the device reports 'wiped' (the server retires the device secret at 'wiped', DeviceWipe.cs);
// an intake refusal or a partition that cannot be opened is counted in the 'wiped' unsyncedCount as a TRUE total across
// all partitions; a final-sync wipe retries inside its window; "wipe now" still erases but reports the true total; a
// revoke hands every partition's held ops to the intake. Each envelope names its partition's user (S4: `userId`).
// verify_80bec08 #3/#4/S5/S6: other partitions went to the intake only inside eraseKeys (AFTER 'wiped' -> 401), their
// IntakeOutcome was discarded, an unopenable partition was only logged, and the count covered the active partition only.
// Through the RUNNING path (src/sync/runtime.ts) - mock shape follows runtime-r4.test.ts.
import { MemoryStore } from '../../store/memory';
import { createQueue } from '../../queue';
import { entry, newOp, type SendResult } from '../../testing/r2Contract';
import type { LocalStore } from '../../store/types';

type Call = { method: string; path: string; body?: unknown };
const mockSecret: Call[] = [];
let mockStatus = { status: 'ok', finalSync: false, finalSyncWindowSeconds: 0 };
let mockIntake: (items: { opId: string; userId?: string }[]) => unknown = () => ({ kind: 'ok', status: 200, body: { status: 'received' } });
const mockErase = jest.fn(async () => undefined);

jest.mock('../../auth/session', () => ({
  __esModule: true,
  client: () => ({
    get: async (p: string) => (p.includes('/sync/changes') ? { kind: 'ok', status: 200, body: { items: [], cursor: 'c' }, replayed: false } : { kind: 'ok', status: 200, body: { workOrders: [], items: [] }, replayed: false }),
    post: async () => ({ kind: 'ok', status: 200, body: { items: [] }, replayed: false }),
    put: async () => ({ kind: 'ok', status: 204, body: undefined, replayed: false }),
    send: async () => ({ kind: 'network', error: 'offline' }), // op sends never succeed: the work stays held
  }),
  refreshAsync: async () => 'renewed',
  onSignedIn: () => () => undefined,
  onSessionStarted: () => () => undefined,
  onSignedOut: () => () => undefined,
  onBeforeSignOut: () => () => undefined,
  deviceRowIdAsync: async () => 'dev-row-9',
  requestContext: () => ({ appVersion: '1.2.0', platform: 'android', deviceId: 'dev-row-9' }),
  eraseDeviceKeysAsync: () => mockErase(),
  hasAccess: () => true,
  keystoreGetAsync: async () => null,
  keystoreSetAsync: async () => undefined,
  keystoreDeleteAsync: async () => undefined,
}));

jest.mock('../../device/secretClient', () => ({
  __esModule: true,
  deviceSecretSendAsync: async (method: string, path: string, body?: unknown) => {
    mockSecret.push({ method, path, body });
    if (method === 'GET' && path.endsWith('/status')) return { kind: 'ok', status: 200, body: mockStatus };
    if (path.endsWith('/sync/quarantine')) return mockIntake((body as { items: { opId: string; userId?: string }[] }).items);
    return { kind: 'ok', status: 200, body: { status: (body as { state?: string } | undefined)?.state ?? 'ok' } };
  },
}));

jest.mock('expo-router', () => ({ __esModule: true, router: { replace: jest.fn(), push: jest.fn() } }));
jest.mock('expo-device', () => ({ __esModule: true, modelName: 'Shop tablet', osVersion: '16' }));

const UA = '0193a1b2-0000-7000-8000-00000000000a';
const UB = '0193a1b2-0000-7000-8000-00000000000b';
const UC = '0193a1b2-0000-7000-8000-00000000000c';
const mockUA = UA; // mock-prefixed: the workstation mock factory may only reach mock* variables

const mockStores = new Map<string, MemoryStore>();
const mockUnopenable = new Set<string>();
jest.mock('../../store/factory', () => ({
  __esModule: true,
  createStoreAsync: async (o?: { userId?: string }) => {
    const key = o?.userId ?? 'personal';
    if (mockUnopenable.has(key)) throw new Error('partition file cannot be opened');
    if (!mockStores.has(key)) mockStores.set(key, new ((jest.requireActual('../../store/memory') as typeof import('../../store/memory')).MemoryStore)());
    return mockStores.get(key)!;
  },
}));

let mockProfiles: { userId: string; displayName: string; unsynced: number }[] = [];
jest.mock('../../workstation', () => ({
  __esModule: true,
  MaxProfiles: 20,
  workstation: () => ({
    current: () => ({ userId: mockUA, displayName: 'Tess Technician' }),
    restoreAsync: async () => ({ userId: mockUA, displayName: 'Tess Technician' }),
    profiles: async () => mockProfiles,
    signOut: () => undefined,
  }),
}));

function runtime(): typeof import('../../sync/runtime') {
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  return require('../../sync/runtime') as typeof import('../../sync/runtime');
}

const offline = async (): Promise<SendResult> => ({ kind: 'network', error: 'offline' });

async function seedAsync(userId: string, ids: string[]): Promise<void> {
  const s = new MemoryStore();
  await s.open([]);
  const q = createQueue({ store: s, send: offline });
  for (const id of ids) await q.enqueue(entry(`e-${id}`), newOp(id, `wo-${id}`));
  mockStores.set(userId, s);
}

beforeEach(async () => {
  jest.resetModules();
  jest.useFakeTimers({ now: Date.parse('2026-11-12T08:00:00Z') });
  mockSecret.length = 0;
  mockStores.clear();
  mockUnopenable.clear();
  mockErase.mockClear();
  mockIntake = () => ({ kind: 'ok', status: 200, body: { status: 'received' } });
  mockStatus = { status: 'ok', finalSync: false, finalSyncWindowSeconds: 0 };
  mockProfiles = [
    { userId: UA, displayName: 'Tess Technician', unsynced: 0 },
    { userId: UB, displayName: 'Rex Operator', unsynced: 2 },
  ];
  await seedAsync(UB, ['op-b-1', 'op-b-2']);
});

afterEach(() => { jest.useRealTimers(); });

async function runWipeAsync(view: typeof mockStatus): Promise<void> {
  const world = await runtime().syncWorldAsync(); // A is active
  for (let i = 0; i < 5; i++) await jest.advanceTimersByTimeAsync(1);
  mockStatus = view;
  const pass = world.engine.syncNow();
  for (let i = 0; i < 40; i++) await jest.advanceTimersByTimeAsync(5_000); // the final-sync window passes, if any
  await pass;
  for (let i = 0; i < 5; i++) await jest.advanceTimersByTimeAsync(1);
}

const wipedAt = () => mockSecret.findIndex(c => c.method === 'POST' && c.path.endsWith('/status') && (c.body as { state?: string }).state === 'wiped');
const wipedCount = () => (mockSecret[wipedAt()]?.body as { unsyncedCount?: number } | undefined)?.unsyncedCount;
const intakeCalls = () => mockSecret.map((c, i) => ({ c, i })).filter(x => x.c.path.endsWith('/sync/quarantine'));
const intakeIndexOf = (opId: string) => intakeCalls().filter(x => (x.c.body as { items: { opId: string }[] }).items.some(it => it.opId === opId)).map(x => x.i);

describe('K8-66 (3)+(4): every partition reaches the intake BEFORE "wiped"', () => {
  test('wipe now: B\'s held ops are handed over before the wiped report, each envelope naming B; count 0 when all taken', async () => {
    await runWipeAsync({ status: 'wipe_requested', finalSync: false, finalSyncWindowSeconds: 0 });

    expect(wipedAt()).toBeGreaterThanOrEqual(0);
    for (const id of ['op-b-1', 'op-b-2']) {
      const at = intakeIndexOf(id);
      expect(at.length).toBeGreaterThanOrEqual(1);
      expect(Math.min(...at)).toBeLessThan(wipedAt()); // RED at 80bec08: other partitions go after 'wiped' (secret retired)
    }

    const bItems = intakeCalls().flatMap(x => (x.c.body as { items: { opId: string; userId?: string }[] }).items).filter(it => it.opId.startsWith('op-b-'));
    for (const it of bItems) expect(it.userId).toBe(UB); // S4: the partition's user is the author
    expect(wipedCount()).toBe(0);
    expect(mockErase).toHaveBeenCalled();
  });

  test('an intake that refuses B\'s ops: the wipe still completes (administrator\'s choice) but "wiped" reports the TRUE total 2', async () => {
    mockIntake = items => (items.some(it => it.opId.startsWith('op-b-')) ? { kind: 'problem', status: 429, problem: { status: 429 } } : { kind: 'ok', status: 200, body: {} });
    await runWipeAsync({ status: 'wipe_requested', finalSync: false, finalSyncWindowSeconds: 0 });

    expect(wipedCount()).toBe(2); // RED at 80bec08: 0 - only the active partition is counted, B's outcome discarded
    expect(mockErase).toHaveBeenCalled();
  });

  test('the active partition\'s refused ops and another partition\'s refused ops add up (true total across ALL partitions)', async () => {
    await seedAsync(UA, ['op-a-1']);
    mockProfiles = [
      { userId: UA, displayName: 'Tess Technician', unsynced: 1 },
      { userId: UB, displayName: 'Rex Operator', unsynced: 2 },
    ];
    mockIntake = () => ({ kind: 'problem', status: 401, problem: { status: 401 } });
    await runWipeAsync({ status: 'wipe_requested', finalSync: false, finalSyncWindowSeconds: 0 });

    expect(wipedCount()).toBe(3);
  });

  test('S6: a partition that cannot be opened is COUNTED (never silently 0) and the wipe still ends', async () => {
    mockProfiles = [
      { userId: UA, displayName: 'Tess Technician', unsynced: 0 },
      { userId: UB, displayName: 'Rex Operator', unsynced: 2 },
      { userId: UC, displayName: 'Cal Driver', unsynced: 4 },
    ];
    mockUnopenable.add(UC);
    await runWipeAsync({ status: 'wipe_requested', finalSync: false, finalSyncWindowSeconds: 0 });

    expect(wipedAt()).toBeGreaterThanOrEqual(0);
    expect(wipedCount() ?? 0).toBeGreaterThanOrEqual(1); // RED at 80bec08: only logged (device.partition_wipe_failed)
    expect(mockErase).toHaveBeenCalled();
  });
});

describe('K8-66 (3): a final-sync wipe retries inside its window', () => {
  test('B\'s intake fails once, then takes them on a retry inside the 120 s window: count 0, all before "wiped"', async () => {
    let refusals = 1;
    mockIntake = items => {
      if (items.some(it => it.opId.startsWith('op-b-')) && refusals > 0) { refusals--; return { kind: 'network', error: 'offline' }; }
      return { kind: 'ok', status: 200, body: {} };
    };
    await runWipeAsync({ status: 'wipe_requested', finalSync: true, finalSyncWindowSeconds: 120 });

    expect(intakeIndexOf('op-b-1').length).toBeGreaterThanOrEqual(2);
    expect(Math.max(...intakeIndexOf('op-b-1'))).toBeLessThan(wipedAt());
    expect(wipedCount()).toBe(0);
  });
});

describe('K8-66 S5: revoke hands EVERY partition\'s held ops to the intake', () => {
  test('revoked: B\'s held ops reach the intake naming B (not only the active partition)', async () => {
    await runWipeAsync({ status: 'revoked', finalSync: false, finalSyncWindowSeconds: 0 });

    const at = intakeIndexOf('op-b-1');
    expect(at.length).toBeGreaterThanOrEqual(1); // RED at 80bec08: only the active partition at revoke
    expect(intakeIndexOf('op-b-2').length).toBeGreaterThanOrEqual(1);
    const items = intakeCalls().flatMap(x => (x.c.body as { items: { opId: string; userId?: string }[] }).items).filter(it => it.opId.startsWith('op-b-'));
    for (const it of items) expect(it.userId).toBe(UB);
  });
});
