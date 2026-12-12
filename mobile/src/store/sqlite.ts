// Run 8 MR8-11 (D6): the NATIVE store - expo-sqlite with SQLCipher (config plugin), WAL, real transactions.
// The key comes from src/store/keys.ts (keystore; D5). This module lazily imports every expo package so it is never
// loaded under Jest or on the web target (the factory picks the implementation).
import { log } from '../diag/log';
import type { IntegrityResult, LedgerRow, LocalMigration, LocalStore, OpState, QueueOp, StoredRecord } from './types';
import { nativeStoreKeyHexAsync, partitionKeyName, partitionSafeId } from './keys';

type Db = import('expo-sqlite').SQLiteDatabase;

const DbName = 'wrenchwell.db';

/** K8-63(4): a workstation profile's partition - its own file and its own keystore key, named by the user id. */
export function partitionNames(userId?: string): { dbName: string; keyName: string | undefined } {
  if (userId === undefined) return { dbName: DbName, keyName: undefined }; // the personal store is unchanged
  const safe = partitionSafeId(userId);
  if (safe.length === 0) throw new Error('A workstation partition needs a user id.');
  return { dbName: `wrenchwell-${safe}.db`, keyName: partitionKeyName(userId) };
}

const Schema = `
CREATE TABLE IF NOT EXISTS local_schema (version INTEGER NOT NULL);
CREATE TABLE IF NOT EXISTS record (collection TEXT NOT NULL, id TEXT NOT NULL, value TEXT NOT NULL, updated_at TEXT NOT NULL, PRIMARY KEY (collection, id));
CREATE TABLE IF NOT EXISTS queue_op (
  op_id TEXT PRIMARY KEY, user_id TEXT NOT NULL, device_id TEXT NOT NULL, record_key TEXT NOT NULL, seq INTEGER NOT NULL,
  kind TEXT NOT NULL, method TEXT NOT NULL, path TEXT NOT NULL, body TEXT, depends_on TEXT,
  occurred_at TEXT NOT NULL, client_time TEXT NOT NULL, state TEXT NOT NULL, attempts INTEGER NOT NULL DEFAULT 0,
  next_attempt_at TEXT, last_error_code TEXT);
CREATE INDEX IF NOT EXISTS ix_queue_op_state ON queue_op (state, record_key, seq);
CREATE TABLE IF NOT EXISTS ledger (op_id TEXT NOT NULL, at TEXT NOT NULL, from_state TEXT NOT NULL, to_state TEXT NOT NULL, detail TEXT);
CREATE INDEX IF NOT EXISTS ix_ledger_op ON ledger (op_id, at);
`;

export class SqliteStore implements LocalStore {
  private db: Db | undefined;
  private readonly dbName: string;
  private readonly keyName: string | undefined;

  constructor(o?: { userId?: string }) {
    const names = partitionNames(o?.userId);
    this.dbName = names.dbName;
    this.keyName = names.keyName;
  }

  /** review fix 2 (verify_f3f6ad0 #6): kept so wipe() can re-run the migrations into the fresh schema (K8-21). */
  private migrations: LocalMigration[] = [];

  async open(migrations: LocalMigration[]): Promise<IntegrityResult> {
    // lazy CJS require (Jest-safe, like the factory): Metro bundles it statically
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const SQLite = require('expo-sqlite') as typeof import('expo-sqlite');
    const key = await nativeStoreKeyHexAsync(this.keyName);
    const db = await SQLite.openDatabaseAsync(this.dbName);

    // review fix R1b-1: EVERY first touch of the file runs inside the try - with a wrong key or a damaged header the
    // FIRST reading statement throws "file is not a database", and that throw must take the preserve-and-report path
    // (AC5, F12), never escape open(). The key PRAGMA stays the first statement against the connection (D6).
    try {
      await db.execAsync(`PRAGMA key = "x'${key}'";`);
      await db.execAsync('PRAGMA journal_mode = WAL;');
      await db.execAsync('PRAGMA secure_delete = ON;'); // K8-21: wiped pages are really gone (MOB-20)
      await db.getAllAsync('SELECT count(*) AS n FROM sqlite_master;'); // cheap read: forces the header check
      const rows = await db.getAllAsync<{ integrity_check: string }>('PRAGMA integrity_check;');
      const verdict = rows[0] ? Object.values(rows[0])[0] : 'ok';
      if (String(verdict).toLowerCase() !== 'ok') {
        const preservedAt = await this.preserveDamagedAsync();
        await db.closeAsync();
        log('store.damaged', { reason: 'integrity_check' });
        return { damaged: true, detail: 'integrity check failed', preservedAt };
      }
    } catch (e) {
      // review fix 2 (verify_f3f6ad0 #7) + fix 3 (74739ad #7): a BUSY/LOCKED file is another live connection, not
      // damage - classified by the sqlite error CODE (SQLITE_BUSY 5 / SQLITE_LOCKED 6) as well as the message;
      // close and let the caller retry; nothing is copied aside. Only a real damage signature (wrong key reads
      // "file is not a database", malformed/corrupt header) takes the preserve-and-report path.
      if (isBusy(e)) {
        try { await db.closeAsync(); } catch { /* released with the connection */ }
        log('store.busy', { reason: 'open_locked' });
        return { damaged: false, busy: true };
      }

      const preservedAt = await this.preserveDamagedAsync();
      try { await db.closeAsync(); } catch { /* already unusable */ }
      log('store.damaged', { reason: 'open_failed' });
      return { damaged: true, detail: 'the store could not be opened', preservedAt };
    }

    // fix 3 (74739ad #7): a BUSY at the schema or migration step is the SAME retryable condition, never an escape;
    // every other migration error (a simulated kill, a real defect) still propagates - the pre-copy protects it
    try {
      await db.execAsync(Schema);
      this.db = db;
      this.migrations = [...migrations].sort((a, b) => a.version - b.version);
      await this.applyMigrationsAsync(db, true);
    } catch (e) {
      if (isBusy(e)) {
        this.db = undefined;
        try { await db.closeAsync(); } catch { /* released with the connection */ }
        log('store.busy', { reason: 'schema_locked' });
        return { damaged: false, busy: true };
      }

      throw e;
    }

    return { damaged: false };
  }

  /**
   * AC4: pre-migration copy, then one transaction per migration; a kill mid-way restarts from the copy.
   * Fix 3 (74739ad #4): the WIPE path passes copyAside=false - a wipe must never write the old pages to a side file.
   */
  private async applyMigrationsAsync(db: Db, copyAside: boolean): Promise<void> {
    const current = await this.version();
    for (const m of this.migrations) {
      if (m.version <= current) continue;
      if (copyAside) await this.copyAsideAsync('pre-migration');
      await db.withTransactionAsync(async () => {
        await m.apply(async (sql, params) => { await db.runAsync(sql, (params ?? []) as never); });
        await db.runAsync('DELETE FROM local_schema;');
        await db.runAsync('INSERT INTO local_schema (version) VALUES (?);', [m.version] as never);
      });
    }
  }

  async close(): Promise<void> {
    await this.db?.closeAsync();
    this.db = undefined;
  }

  async version(): Promise<number> {
    const row = await this.must().getFirstAsync<{ version: number }>('SELECT version FROM local_schema LIMIT 1;');
    return row?.version ?? 0;
  }

  async put(record: StoredRecord): Promise<void> {
    await this.must().runAsync(
      'INSERT OR REPLACE INTO record (collection, id, value, updated_at) VALUES (?, ?, ?, ?);',
      [record.collection, record.id, JSON.stringify(record.value), record.updatedAt] as never);
  }

  async get(collection: string, id: string): Promise<StoredRecord | undefined> {
    const row = await this.must().getFirstAsync<{ value: string; updated_at: string }>(
      'SELECT value, updated_at FROM record WHERE collection = ? AND id = ?;', [collection, id] as never);
    return row ? { collection, id, value: JSON.parse(row.value), updatedAt: row.updated_at } : undefined;
  }

  async remove(collection: string, id: string): Promise<void> {
    await this.must().runAsync('DELETE FROM record WHERE collection = ? AND id = ?;', [collection, id] as never);
  }

  async list(collection: string): Promise<StoredRecord[]> {
    const rows = await this.must().getAllAsync<{ id: string; value: string; updated_at: string }>(
      'SELECT id, value, updated_at FROM record WHERE collection = ?;', [collection] as never);
    return rows.map(r => ({ collection, id: r.id, value: JSON.parse(r.value), updatedAt: r.updated_at }));
  }

  async saveEntry(entry: StoredRecord, op: QueueOp, ledger: LedgerRow): Promise<void> {
    const db = this.must();
    await db.withTransactionAsync(async () => { // SQ-1 / AC3: entry + op + ledger or nothing
      await db.runAsync('INSERT OR REPLACE INTO record (collection, id, value, updated_at) VALUES (?, ?, ?, ?);',
        [entry.collection, entry.id, JSON.stringify(entry.value), entry.updatedAt] as never);
      await db.runAsync(InsertOp, opParams(op) as never);
      await db.runAsync(InsertLedger, ledgerParams(ledger) as never);
    });
  }

  async getOp(opId: string): Promise<QueueOp | undefined> {
    const row = await this.must().getFirstAsync<OpRow>('SELECT * FROM queue_op WHERE op_id = ?;', [opId] as never);
    return row ? fromRow(row) : undefined;
  }

  async opsByState(...states: OpState[]): Promise<QueueOp[]> {
    const marks = states.map(() => '?').join(', ');
    const rows = await this.must().getAllAsync<OpRow>(
      `SELECT * FROM queue_op WHERE state IN (${marks}) ORDER BY record_key, seq;`, states as never);
    return rows.map(fromRow);
  }

  async updateOp(op: QueueOp, ledger: LedgerRow): Promise<void> {
    const db = this.must();
    await db.withTransactionAsync(async () => { // I2: the state change and its ledger row commit together
      await db.runAsync('INSERT OR REPLACE INTO queue_op ' + InsertOpSuffix, opParams(op) as never);
      await db.runAsync(InsertLedger, ledgerParams(ledger) as never);
    });
  }

  async removeOp(opId: string): Promise<void> {
    // R2 (SQ-4/OS2): tombstone purge only; the ledger keeps the history
    await this.must().runAsync('DELETE FROM queue_op WHERE op_id = ?;', [opId] as never);
  }

  async appendLedger(row: LedgerRow): Promise<void> {
    await this.must().runAsync(InsertLedger, ledgerParams(row) as never);
  }

  async listLedger(opId?: string): Promise<LedgerRow[]> {
    const rows = opId
      ? await this.must().getAllAsync<LedgerRowDb>('SELECT * FROM ledger WHERE op_id = ? ORDER BY at;', [opId] as never)
      : await this.must().getAllAsync<LedgerRowDb>('SELECT * FROM ledger ORDER BY at;');
    return rows.map(r => ({ opId: r.op_id, at: r.at, fromState: r.from_state as LedgerRow['fromState'], toState: r.to_state as OpState, detail: r.detail ?? undefined }));
  }

  async wipe(): Promise<void> {
    // K8-21 (review 3c8e7e6 #7; fix 2 verify_f3f6ad0 #6): wipe = FACTORY RESET and the store STAYS USABLE. The
    // tables are DROPPED, the base schema is recreated, and every local migration RE-RUNS immediately (not at the
    // next open), so a write right after wipe finds the full current schema. VACUUM with secure_delete releases
    // the old pages (MOB-20: nothing recoverable).
    const db = this.must();
    await db.withTransactionAsync(async () => {
      await db.runAsync('DROP TABLE IF EXISTS record;');
      await db.runAsync('DROP TABLE IF EXISTS queue_op;');
      await db.runAsync('DROP TABLE IF EXISTS ledger;');
      await db.runAsync('DROP TABLE IF EXISTS local_schema;');
    });
    await db.execAsync(Schema);
    await this.applyMigrationsAsync(db, false); // fix 3 (74739ad #4): NEVER a pre-wipe copy - nothing recoverable
    await db.execAsync('PRAGMA wal_checkpoint(TRUNCATE);'); // the old pages leave the WAL too
    await db.execAsync('VACUUM;');
    await this.deleteSideFilesAsync(); // .pre-migration and .damaged-* copies die with the wipe (MOB-20)
  }

  private must(): Db {
    if (!this.db) throw new Error('the store is not open');
    return this.db;
  }

  /** The damaged database file is copied aside for forensics (F12); the fallback (no file API) leaves it in place. */
  private async preserveDamagedAsync(): Promise<string | undefined> {
    try {
      // eslint-disable-next-line @typescript-eslint/no-require-imports
      const FileSystem = require('expo-file-system') as typeof import('expo-file-system'); // lazy CJS require (Jest-safe)
      const dir = new FileSystem.Directory(FileSystem.Paths.document, 'SQLite');
      const source = new FileSystem.File(dir, this.dbName);
      if (!source.exists) return undefined;
      const copy = new FileSystem.File(dir, `${this.dbName}.damaged-${Date.now()}`);
      source.copy(copy);
      return copy.uri;
    } catch {
      return undefined; // the file stays where it is; still preserved, just not renamed
    }
  }

  /** Fix 3 (74739ad #4): a wipe erases every side copy of the database file - forensic and migration copies alike. */
  private async deleteSideFilesAsync(): Promise<void> {
    try {
      // eslint-disable-next-line @typescript-eslint/no-require-imports
      const FileSystem = require('expo-file-system') as typeof import('expo-file-system'); // lazy CJS require (Jest-safe)
      const dir = new FileSystem.Directory(FileSystem.Paths.document, 'SQLite');
      for (const item of dir.list()) {
        const name = (item as { name?: string }).name ?? '';
        if (name.startsWith(this.dbName + '.pre-migration') || name.startsWith(this.dbName + '.damaged-')) {
          (item as { delete(): void }).delete();
        }
      }
    } catch {
      // no file API (unexpected on native): the DROP + checkpoint + VACUUM above still erased the live data
    }
  }

  private async copyAsideAsync(tag: string): Promise<void> {
    try {
      // eslint-disable-next-line @typescript-eslint/no-require-imports
      const FileSystem = require('expo-file-system') as typeof import('expo-file-system'); // lazy CJS require (Jest-safe)
      const dir = new FileSystem.Directory(FileSystem.Paths.document, 'SQLite');
      const source = new FileSystem.File(dir, this.dbName);
      if (source.exists) source.copy(new FileSystem.File(dir, `${this.dbName}.${tag}`));
    } catch {
      // expo-file-system unavailable (unexpected on native): the transactional migration alone still protects rows
    }
  }
}

/** Fix 3 (74739ad #7): SQLITE_BUSY (5) / SQLITE_LOCKED (6) by CODE, with the message text as the fallback. */
function isBusy(e: unknown): boolean {
  const code = (e as { code?: unknown } | undefined)?.code;
  if (code === 5 || code === 6) return true;
  const message = String((e as Error | undefined)?.message ?? e).toLowerCase();
  return message.includes('locked') || message.includes('busy');
}

const InsertOpSuffix = `(op_id, user_id, device_id, record_key, seq, kind, method, path, body, depends_on,
  occurred_at, client_time, state, attempts, next_attempt_at, last_error_code)
  VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)`;
const InsertOp = 'INSERT INTO queue_op ' + InsertOpSuffix;
const InsertLedger = 'INSERT INTO ledger (op_id, at, from_state, to_state, detail) VALUES (?, ?, ?, ?, ?);';

type OpRow = {
  op_id: string; user_id: string; device_id: string; record_key: string; seq: number; kind: string; method: string;
  path: string; body: string | null; depends_on: string | null; occurred_at: string; client_time: string;
  state: string; attempts: number; next_attempt_at: string | null; last_error_code: string | null;
};

type LedgerRowDb = { op_id: string; at: string; from_state: string; to_state: string; detail: string | null };

function opParams(op: QueueOp): unknown[] {
  return [op.opId, op.userId, op.deviceId, op.recordKey, op.seq, op.kind, op.method, op.path,
    op.body === undefined ? null : JSON.stringify(op.body), op.dependsOn ?? null,
    op.occurredAt, op.clientTime, op.state, op.attempts, op.nextAttemptAt ?? null, op.lastErrorCode ?? null];
}

function ledgerParams(l: LedgerRow): unknown[] {
  return [l.opId, l.at, l.fromState, l.toState, l.detail ?? null];
}

function fromRow(r: OpRow): QueueOp {
  return {
    opId: r.op_id, userId: r.user_id, deviceId: r.device_id, recordKey: r.record_key, seq: r.seq, kind: r.kind,
    method: r.method, path: r.path, body: r.body === null ? undefined : JSON.parse(r.body),
    dependsOn: r.depends_on ?? undefined, occurredAt: r.occurred_at, clientTime: r.client_time,
    state: r.state as OpState, attempts: r.attempts, nextAttemptAt: r.next_attempt_at ?? undefined,
    lastErrorCode: r.last_error_code ?? undefined,
  };
}
