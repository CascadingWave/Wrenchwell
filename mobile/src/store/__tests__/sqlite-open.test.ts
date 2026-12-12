// Run 8 R1b-delta review finding 1 (QA Engineer, tests-first, RED): the sqlite store's damaged-file path.
// verify_3c8e7e6.md section 1: PRAGMA key / journal_mode run OUTSIDE the integrity try, so a wrong key or damaged
// header throws out of open() instead of taking the preserve-and-report branch (MR8-11-AC5, F12).
// NOTE on the red reason: sqlite.ts still loads its expo packages with a dynamic import(), which Jest's vm cannot
// service (the same defect class the Developer already fixed in session.ts/keys.ts/factory.ts). Until that lands,
// these cases fail on the dynamic-import error first and on the journal_mode-outside-try defect second; both are
// production fixes, and the asserts below state the required end behaviour.
// Also carries the F7 sqlite half: wipe() must leave the schema in a state migrations can re-run against cleanly.

const mockExecAsync = jest.fn();
const mockRunAsync = jest.fn();
const mockGetAllAsync = jest.fn();
const mockGetFirstAsync = jest.fn();
const mockCloseAsync = jest.fn();
const mockWithTransactionAsync = jest.fn(async (cb: () => Promise<void>) => { await cb(); });
const mockOpenDatabaseAsync = jest.fn();
const mockCopy = jest.fn();

jest.mock('expo-sqlite', () => ({
  __esModule: true,
  openDatabaseAsync: (...a: unknown[]) => mockOpenDatabaseAsync(...a),
}));

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => 'ab'.repeat(32)), // a stored 256-bit key in hex
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

jest.mock('expo-file-system', () => {
  class MockFile {
    exists = true;
    uri = 'file:///SQLite/wrenchwell.db';
    copy(target: { uri: string }) { mockCopy(target.uri); }
    constructor(..._parts: unknown[]) { /* path parts unused in the mock */ }
  }

  class MockDirectory { constructor(..._parts: unknown[]) { /* unused */ } }
  return { __esModule: true, File: MockFile, Directory: MockDirectory, Paths: { document: '/doc' } };
});

import { SqliteStore } from '../sqlite';

type Behaviour = {
  /** throw this error on the FIRST statement that reads the database file */
  firstReadError?: Error;
  /** what PRAGMA integrity_check answers */
  integrity?: string | Error;
};

function wireDb(behaviour: Behaviour): void {
  mockExecAsync.mockReset();
  mockGetAllAsync.mockReset();
  mockGetFirstAsync.mockReset();
  mockRunAsync.mockReset();
  mockCloseAsync.mockReset();
  mockCopy.mockReset();
  mockOpenDatabaseAsync.mockReset();

  mockExecAsync.mockImplementation(async (sql: string) => {
    // PRAGMA key only sets the key; journal_mode is the first statement that READS the file header
    if (sql.includes('journal_mode') && behaviour.firstReadError) throw behaviour.firstReadError;
    return undefined;
  });
  mockGetAllAsync.mockImplementation(async (sql: string) => {
    if (sql.includes('integrity_check')) {
      if (behaviour.integrity instanceof Error) throw behaviour.integrity;
      return [{ integrity_check: behaviour.integrity ?? 'ok' }];
    }

    return [];
  });
  mockGetFirstAsync.mockResolvedValue(undefined);
  mockOpenDatabaseAsync.mockResolvedValue({
    execAsync: mockExecAsync,
    runAsync: mockRunAsync,
    getAllAsync: mockGetAllAsync,
    getFirstAsync: mockGetFirstAsync,
    withTransactionAsync: mockWithTransactionAsync,
    closeAsync: mockCloseAsync,
  });
}

describe('F1: sqlite open takes the damaged path, never an escape (MR8-11-AC5, F12)', () => {
  test('a wrong key or damaged header on the first file read RESOLVES damaged and preserves the file', async () => {
    wireDb({ firstReadError: new Error('file is not a database') });
    const store = new SqliteStore();
    const result = await store.open([]); // RED today: the error escapes open() because journal_mode runs outside the try
    expect(result.damaged).toBe(true);
    expect(mockCopy).toHaveBeenCalled(); // the damaged file was copied aside for forensics, not reset
    expect(mockCloseAsync).toHaveBeenCalled(); // and the unusable connection was closed, not leaked
  });

  test('Sibling_F1: an integrity probe that throws reports damaged, preserves and closes', async () => {
    wireDb({ integrity: new Error('database disk image is malformed') });
    const store = new SqliteStore();
    const result = await store.open([]);
    expect(result.damaged).toBe(true);
    expect(mockCopy).toHaveBeenCalled();
    expect(mockCloseAsync).toHaveBeenCalled();
  });

  test('Sibling_F1: integrity_check answering not-ok reports damaged with the file preserved', async () => {
    wireDb({ integrity: 'row 3 missing from index ix_queue_op_state' });
    const store = new SqliteStore();
    const result = await store.open([]);
    expect(result.damaged).toBe(true);
    if (result.damaged) expect(result.preservedAt).toBeTruthy();
  });

  test('Sibling_F1: a clean open runs the pending migrations inside a transaction', async () => {
    wireDb({});
    const store = new SqliteStore();
    const applied: string[] = [];
    const result = await store.open([{ version: 1, apply: async run => { applied.push('v1'); await run('SELECT 1;'); } }]);
    expect(result.damaged).toBe(false);
    expect(applied).toEqual(['v1']);
    expect(mockWithTransactionAsync).toHaveBeenCalled();
  });
});

// ---------------------------------------------------------------- review fix round 2 (appended, RED first)
// verify_f3f6ad0.md finding 7: the widened try now catches SQLITE_BUSY / SQLITE_LOCKED from PRAGMA journal_mode and
// classes a TRANSIENT lock as a damaged store - forensic copy, recovery flow, possible data loss for a condition a
// retry would clear. Contract: a busy/locked error resolves { damaged: false, busy: true }, preserves nothing, and
// still closes the connection. The 'file is not a database' damaged-with-preserve sibling stays the existing F1
// test above - not duplicated.
describe('FR2-7: a transient lock is busy, never damaged', () => {
  test.each(['database is locked (SQLITE_BUSY)', 'database table is locked'])(
    'journal_mode throwing "%s" resolves busy without preserving, and closes the db', async message => {
      wireDb({ firstReadError: new Error(message) });
      const store = new SqliteStore();
      const result = await store.open([]); // RED today: the bare catch marks every throw damaged and copies the file aside
      expect(result.damaged).toBe(false);
      expect((result as { busy?: boolean }).busy).toBe(true);
      expect(mockCopy).not.toHaveBeenCalled(); // no forensic copy for a lock that will clear
      expect(mockCloseAsync).toHaveBeenCalled(); // the connection is closed, not leaked
    });
});

// verify_f3f6ad0.md finding 6 (sqlite half; K8-21 wipe = factory reset INCLUDING migrations): wipe() re-executes
// only the base Schema, so every table or column a LocalMigration adds is missing until the next open while the
// store stays open and writable (types.ts contract). The cross-implementation behaviour contract lives in
// contract.test.ts; this mock-level case pins that the sqlite wipe re-runs the migration loop itself.
describe('FR2-6 (sqlite half): wipe re-applies the migrations against the fresh schema', () => {
  test('a migration applied at open runs AGAIN inside wipe and local_schema gets its version back', async () => {
    wireDb({});
    const store = new SqliteStore();
    const applied: string[] = [];
    const m1 = { version: 1, apply: async (run: (sql: string) => Promise<void>) => { applied.push('v1'); await run('CREATE TABLE extra (id TEXT);'); } };
    await store.open([m1]);
    expect(applied).toEqual(['v1']); // detector: the open applied it once

    const before = mockRunAsync.mock.calls.length;
    await store.wipe(); // RED today: wipe recreates only the base Schema and leaves migrations for the next open
    expect(applied).toEqual(['v1', 'v1']);
    const afterWipe = mockRunAsync.mock.calls.slice(before).map(c => String(c[0])).join('\n');
    expect(afterWipe).toMatch(/INSERT INTO local_schema/i); // the version row is back without a reopen
  });
});

describe('F7 (sqlite half): wipe leaves a schema migrations can re-run against', () => {
  test('wipe drops and recreates the data tables (or drops them) so a version-0 re-migration cannot collide', async () => {
    wireDb({});
    const store = new SqliteStore();
    await store.open([]);
    await store.wipe(); // RED today: wipe only DELETEs rows and local_schema, leaving tables for migrations to trip on
    const executed = [
      ...mockRunAsync.mock.calls.map(c => String(c[0])),
      ...mockExecAsync.mock.calls.map(c => String(c[0])),
    ].join('\n');
    expect(executed).toMatch(/DROP TABLE/i);
  });
});
