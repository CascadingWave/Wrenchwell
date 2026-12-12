// Run 8 R4b K8-63(4) WORKSTATION PARTITIONS (QA Engineer, tests first, RED): each signed-in profile gets its OWN
// LocalStore (r4Contract Q8b). createStoreAsync({userId}) opens that user's store - one user's records, ops and ledger
// are never readable from another profile's store, and the same user comes back to their own data. On native the
// store is a separate encrypted sqlite file named by the user id with its own keystore key; the personal store
// (no userId) keeps 'wrenchwell.db'. Mocks for the native half follow sqlite-open.test.ts.
import { createQueue } from '../../queue';
import { entry, newOp, type SendResult } from '../../testing/r2Contract';
import { load, type SqliteModule, type StoreFactoryModule } from '../../testing/r4Contract';
import type { LocalStore } from '../types';

const mockOpenDatabaseAsync = jest.fn();
jest.mock('expo-sqlite', () => ({ __esModule: true, openDatabaseAsync: (...a: unknown[]) => mockOpenDatabaseAsync(...a) }));

const mockKeyNames: string[] = [];
jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async (k: string) => { mockKeyNames.push(k); return 'ab'.repeat(32); }),
  setItemAsync: jest.fn(async (k: string) => { mockKeyNames.push(k); }),
  deleteItemAsync: jest.fn(async () => undefined),
}));

jest.mock('expo-file-system', () => {
  class MockFile { exists = false; uri = 'file:///SQLite/x.db'; copy() { /* unused */ } constructor(..._p: unknown[]) { /* unused */ } }
  class MockDirectory { constructor(..._p: unknown[]) { /* unused */ } }
  return { __esModule: true, File: MockFile, Directory: MockDirectory, Paths: { document: '/doc' } };
});

const A = '0193a1b2-0000-7000-8000-00000000000a';
const B = '0193a1b2-0000-7000-8000-00000000000b';

const factory = () => load<StoreFactoryModule>('../factory', 'MOB-22 / K8-63(4)');
const offline = async (): Promise<SendResult> => ({ kind: 'network', error: 'offline' });

async function openedAsync(o?: { userId?: string }): Promise<LocalStore> {
  const s = await factory().createStoreAsync(o);
  await s.open([]);
  return s;
}

describe('K8-63(4): createStoreAsync({userId}) opens that user\'s OWN store (Jest memory path)', () => {
  test("A's records, ops and ledger are not visible from B's store", async () => {
    const a = await openedAsync({ userId: A });
    await a.put({ collection: 'work_order', id: 'wo-a', value: { title: 'A private job' }, updatedAt: '2026-11-12T07:00:00.000Z' });
    await createQueue({ store: a, send: offline }).enqueue(entry('e-a'), newOp('op-a', 'wo-a'));

    const b = await openedAsync({ userId: B });

    expect(b).not.toBe(a);
    expect(await b.list('work_order')).toHaveLength(0);
    expect(await b.list('time_entry')).toHaveLength(0);
    expect(await b.opsByState('queued', 'in_flight', 'blocked_auth', 'needs_attention', 'quarantined')).toHaveLength(0);
    expect(await b.listLedger()).toHaveLength(0);
  });

  test('the same user comes back to their own data (a store per user, not a fresh one per call)', async () => {
    const first = await openedAsync({ userId: A });
    await first.put({ collection: 'work_order', id: 'wo-keep', value: { title: 'kept' }, updatedAt: '2026-11-12T07:00:00.000Z' });

    const again = await factory().createStoreAsync({ userId: A });
    expect(await again.get('work_order', 'wo-keep')).toBeDefined();
  });

  test("the personal store (no userId) is not any profile's store", async () => {
    const a = await openedAsync({ userId: A });
    await a.put({ collection: 'work_order', id: 'wo-a2', value: {}, updatedAt: '2026-11-12T07:00:00.000Z' });
    const personal = await openedAsync();
    expect(personal).not.toBe(a);
    expect(await personal.get('work_order', 'wo-a2')).toBeUndefined();
  });
});

describe('K8-63(4): the native store is a separate encrypted file per user', () => {
  function wireDb(): void {
    mockOpenDatabaseAsync.mockReset().mockResolvedValue({
      execAsync: jest.fn(async () => undefined),
      runAsync: jest.fn(async () => undefined),
      getAllAsync: jest.fn(async (sql: string) => (sql.includes('integrity_check') ? [{ integrity_check: 'ok' }] : [])),
      getFirstAsync: jest.fn(async () => undefined),
      withTransactionAsync: jest.fn(async (cb: () => Promise<void>) => { await cb(); }),
      closeAsync: jest.fn(async () => undefined),
    });
    mockKeyNames.length = 0;
  }

  const sqlite = () => load<SqliteModule>('../sqlite', 'MOB-22 / K8-63(4)');

  test("A and B open DIFFERENT database files, each named by that user's id; personal stays wrenchwell.db", async () => {
    wireDb();
    await new (sqlite().SqliteStore)({ userId: A }).open([]);
    await new (sqlite().SqliteStore)({ userId: B }).open([]);
    await new (sqlite().SqliteStore)().open([]);

    const names = mockOpenDatabaseAsync.mock.calls.map(c => String(c[0]));
    expect(names).toHaveLength(3);
    expect(names[0]).toContain(A);
    expect(names[1]).toContain(B);
    expect(names[0]).not.toBe(names[1]);
    expect(names[1]).not.toContain(A);
    expect(names[2]).toBe('wrenchwell.db');
  });

  test("each user's file has its OWN keystore key entry", async () => {
    wireDb();
    await new (sqlite().SqliteStore)({ userId: A }).open([]);
    const aKeys = new Set(mockKeyNames);
    mockKeyNames.length = 0;
    await new (sqlite().SqliteStore)({ userId: B }).open([]);
    const bKeys = new Set(mockKeyNames);

    expect([...bKeys].some(k => !aKeys.has(k))).toBe(true);
    expect([...bKeys].some(k => k.includes(A))).toBe(false);
  });
});
