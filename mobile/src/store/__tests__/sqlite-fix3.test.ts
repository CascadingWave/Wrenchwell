// Run 8 R2 review fix round 3 (QA Engineer, tests-first, RED): verify_74739ad.md findings 4 and 7 - the sqlite
// store contracts the Developer fixed for this round (names FIXED):
//   #4: wipe() runs its migrations WITHOUT the pre-migration copy, runs PRAGMA wal_checkpoint(TRUNCATE), and
//       deletes every wrenchwell.db.pre-migration / wrenchwell.db.damaged-* side file (MOB-20 / K8-21: a wipe
//       leaves NOTHING recoverable). A NORMAL open migration still copies aside (AC4 stands).
//   #7: open classifies busy by the error's CODE (SQLITE_BUSY 5 / SQLITE_LOCKED 6) as well as the message; a BUSY
//       thrown at the Schema/migration step ALSO answers { damaged: false, busy: true } with the db closed; any
//       non-busy migration error (e.g. a SimulatedKill) still propagates out of open().
// Mock shape follows sqlite-open.test.ts (mock-prefix vars, CJS require of the store under test).

const mockExecAsync = jest.fn();
const mockRunAsync = jest.fn();
const mockGetAllAsync = jest.fn();
const mockGetFirstAsync = jest.fn();
const mockCloseAsync = jest.fn();
const mockWithTransactionAsync = jest.fn(async (cb: () => Promise<void>) => { await cb(); });
const mockOpenDatabaseAsync = jest.fn();
const mockCopy = jest.fn();
const mockDelete = jest.fn();
let mockSideFiles: string[] = []; // names present beside wrenchwell.db in the SQLite directory

jest.mock('expo-sqlite', () => ({
  __esModule: true,
  openDatabaseAsync: (...a: unknown[]) => mockOpenDatabaseAsync(...a),
}));

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => 'ab'.repeat(32)),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

jest.mock('expo-file-system', () => {
  class MockFile {
    name: string;
    uri: string;
    constructor(...parts: unknown[]) {
      const last = parts[parts.length - 1];
      this.name = typeof last === 'string' ? last : String((last as { name?: string } | undefined)?.name ?? '');
      this.uri = 'file:///doc/SQLite/' + this.name;
    }

    get exists(): boolean { return this.name === 'wrenchwell.db' || mockSideFiles.includes(this.name); }
    copy(target: { name?: string; uri?: string }) { mockCopy(String(target.name ?? target.uri)); }
    delete() { mockDelete(this.name); mockSideFiles = mockSideFiles.filter(n => n !== this.name); }
  }

  class MockDirectory {
    constructor(..._parts: unknown[]) { /* path parts unused */ }
    list() { return ['wrenchwell.db', ...mockSideFiles].map(n => new MockFile(n)); }
  }

  return { __esModule: true, File: MockFile, Directory: MockDirectory, Paths: { document: '/doc' } };
});

import { SqliteStore } from '../sqlite';

type Behaviour = {
  firstReadError?: Error;           // thrown by the journal_mode PRAGMA (first file read)
  schemaError?: Error;              // thrown by execAsync(Schema) - the CREATE TABLE batch
  migrationRunError?: Error;        // thrown by runAsync for a migration's own statement
};

function busyError(message: string, code?: number): Error {
  return Object.assign(new Error(message), code === undefined ? {} : { code });
}

function wireDb(behaviour: Behaviour = {}): void {
  mockExecAsync.mockReset();
  mockGetAllAsync.mockReset();
  mockGetFirstAsync.mockReset();
  mockRunAsync.mockReset();
  mockCloseAsync.mockReset();
  mockCopy.mockReset();
  mockDelete.mockReset();
  mockOpenDatabaseAsync.mockReset();
  mockSideFiles = [];

  mockExecAsync.mockImplementation(async (sql: string) => {
    if (sql.includes('journal_mode') && behaviour.firstReadError) throw behaviour.firstReadError;
    if (sql.includes('CREATE TABLE') && behaviour.schemaError) throw behaviour.schemaError;
    return undefined;
  });
  mockGetAllAsync.mockImplementation(async (sql: string) =>
    sql.includes('integrity_check') ? [{ integrity_check: 'ok' }] : []);
  mockGetFirstAsync.mockResolvedValue(undefined);
  mockRunAsync.mockImplementation(async (sql: string) => {
    if (behaviour.migrationRunError && sql.includes('MIGRATION_STATEMENT')) throw behaviour.migrationRunError;
    return undefined;
  });
  mockOpenDatabaseAsync.mockResolvedValue({
    execAsync: mockExecAsync,
    runAsync: mockRunAsync,
    getAllAsync: mockGetAllAsync,
    getFirstAsync: mockGetFirstAsync,
    withTransactionAsync: mockWithTransactionAsync,
    closeAsync: mockCloseAsync,
  });
}

const m1 = { version: 1, apply: async (run: (sql: string) => Promise<void>) => { await run('INSERT MIGRATION_STATEMENT;'); } };

describe('F74-4: wipe leaves nothing recoverable', () => {
  test('wipe re-migrates WITHOUT a pre-migration copy, checkpoints the WAL and deletes the side files', async () => {
    wireDb();
    const store = new SqliteStore();
    await store.open([m1]);
    expect(mockCopy).toHaveBeenCalled(); // detector: the NORMAL open migration copied aside (AC4)
    mockCopy.mockClear();
    mockSideFiles = ['wrenchwell.db.pre-migration', 'wrenchwell.db.damaged-1763000000000', 'wrenchwell.db.damaged-1763000100000'];

    await store.wipe();

    // RED today: wipe re-runs applyMigrationsAsync WITH the copy, writing the pre-wipe pages (WAL included) to a
    // side file the same key still opens - the wipe is recoverable (MOB-20 broken)
    expect(mockCopy).not.toHaveBeenCalled();
    const executed = mockExecAsync.mock.calls.map(c => String(c[0])).join('\n');
    expect(executed).toMatch(/wal_checkpoint\(TRUNCATE\)/i); // the old pages leave the WAL too
    expect(mockDelete).toHaveBeenCalledWith('wrenchwell.db.pre-migration');
    expect(mockDelete).toHaveBeenCalledWith('wrenchwell.db.damaged-1763000000000');
    expect(mockDelete).toHaveBeenCalledWith('wrenchwell.db.damaged-1763000100000');
  });

  test('a NORMAL open migration still copies aside first (the wipe flag never leaks into open)', async () => {
    wireDb();
    const store = new SqliteStore();
    await store.open([m1]);
    expect(mockCopy).toHaveBeenCalled();
  });
});

describe('F74-7: busy is classified by code AND caught at every open step', () => {
  test.each([5, 6])('a code-%i error with a non-matching message resolves busy, no copy, db closed', async code => {
    wireDb({ firstReadError: busyError('api call error', code) });
    const store = new SqliteStore();
    const result = await store.open([]);
    // RED today: detection is substring matching on locked/busy only, so a coded SQLITE_BUSY reads as damage
    expect(result.damaged).toBe(false);
    expect((result as { busy?: boolean }).busy).toBe(true);
    expect(mockCopy).not.toHaveBeenCalled();
    expect(mockCloseAsync).toHaveBeenCalled();
  });

  test('a BUSY thrown at the Schema step also resolves busy with the db closed (never an escape)', async () => {
    wireDb({ schemaError: busyError('database is locked (SQLITE_BUSY)') });
    const store = new SqliteStore();
    // RED today: execAsync(Schema) runs OUTSIDE the try, so the throw escapes open() unhandled
    const result = await store.open([]);
    expect(result.damaged).toBe(false);
    expect((result as { busy?: boolean }).busy).toBe(true);
    expect(mockCopy).not.toHaveBeenCalled();
    expect(mockCloseAsync).toHaveBeenCalled();
  });

  test('a BUSY thrown inside a migration also resolves busy with the db closed', async () => {
    wireDb({ migrationRunError: busyError('database error', 5) });
    const store = new SqliteStore();
    const result = await store.open([m1]);
    expect(result.damaged).toBe(false);
    expect((result as { busy?: boolean }).busy).toBe(true);
    expect(mockCloseAsync).toHaveBeenCalled();
  });

  test('a NON-busy migration error (SimulatedKill) still propagates out of open()', async () => {
    wireDb({ migrationRunError: new Error('SimulatedKill') });
    const store = new SqliteStore();
    await expect(store.open([m1])).rejects.toThrow('SimulatedKill');
  });
});
