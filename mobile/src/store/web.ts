// Run 8 MR8-11 (D6, MS6): the WEB TEST TARGET store - IndexedDB with per-record AES-GCM under a NON-EXTRACTABLE
// WebCrypto key. This is the weakest of the three stores by design and is never offered for field use.
import type { IntegrityResult, LedgerRow, LocalMigration, LocalStore, OpState, QueueOp, StoredRecord } from './types';

/** Shown on every screen of the web target (Addendum 2.4). */
export const WebTargetBanner = 'Test target, not for field use';

const DbName = 'wrenchwell-web-store';
const Stores = ['record', 'queue_op', 'ledger', 'meta'] as const;

function webPartitionName(userId: string): string {
  return `${DbName}-${userId.replace(/[^A-Za-z0-9-]/g, '')}`;
}

/** K8-66 (8)+S7: a removed or wiped web partition's database - and the key inside its meta - is deleted outright. */
export function deleteWebPartitionAsync(userId: string): Promise<void> {
  return new Promise(resolve => {
    if (typeof indexedDB === 'undefined') { resolve(); return; }
    const name = webPartitionName(userId);
    // W5b: never held up - an answer that does not come in 5 s leaves the deletion pending (the data was wiped first)
    const timer = setTimeout(resolve, 5_000);
    const done = () => { clearTimeout(timer); resolve(); };
    const req = indexedDB.deleteDatabase(name);
    req.onsuccess = () => done();
    req.onerror = () => done(); // best effort: the data itself was already wiped
    req.onblocked = () => done();
  });
}

export class WebStore implements LocalStore {
  private db: IDBDatabase | undefined;
  private key: CryptoKey | undefined;
  private readonly dbName: string;

  /** K8-63(4): a workstation profile gets its OWN IndexedDB (and so its own key in that database's meta). */
  constructor(o?: { userId?: string }) {
    this.dbName = o?.userId !== undefined ? webPartitionName(o.userId) : DbName;
  }

  async open(migrations: LocalMigration[]): Promise<IntegrityResult> {
    this.db = await openDb(this.dbName);
    try {
      this.key = await this.loadOrMakeKeyAsync();
      await this.decryptProbeAsync(); // integrity: one stored probe must decrypt (AC5)
    } catch {
      return { damaged: true, detail: 'the web store could not be decrypted' };
    }

    this.migrations = [...migrations].sort((a, b) => a.version - b.version); // fix 2 #6: wipe re-runs them
    await this.applyMigrationsAsync();
    return { damaged: false };
  }

  private migrations: import('./types').LocalMigration[] = [];

  private async applyMigrationsAsync(): Promise<void> {
    let current = (await this.metaGet<number>('version')) ?? 0;
    for (const m of this.migrations) {
      if (m.version <= current) continue;
      await m.apply(async () => undefined); // the web store is schemaless; migrations are version stamps here
      await this.metaPut('version', m.version);
      current = m.version;
    }
  }

  async close(): Promise<void> {
    this.db?.close();
    this.db = undefined;
  }

  async version(): Promise<number> { return (await this.metaGet<number>('version')) ?? 0; }

  async put(record: StoredRecord): Promise<void> {
    // seal BEFORE opening the transaction: an await inside an IndexedDB tx callback lets the tx auto-commit first
    const sealed = await this.sealAsync(record.value);
    await this.tx(['record'], async t => {
      t.objectStore('record').put({ k: record.collection + '/' + record.id, collection: record.collection, id: record.id, updatedAt: record.updatedAt, v: sealed });
    });
  }

  async get(collection: string, id: string): Promise<StoredRecord | undefined> {
    const row = await this.read<EncRecord>('record', collection + '/' + id);
    return row ? { collection, id, value: await this.openSealAsync(row.v), updatedAt: row.updatedAt } : undefined;
  }

  async remove(collection: string, id: string): Promise<void> {
    await this.tx(['record'], async t => { t.objectStore('record').delete(collection + '/' + id); });
  }

  async list(collection: string): Promise<StoredRecord[]> {
    const rows = await this.readAll<EncRecord>('record');
    const mine = rows.filter(r => r.collection === collection);
    return Promise.all(mine.map(async r => ({ collection, id: r.id, value: await this.openSealAsync(r.v), updatedAt: r.updatedAt })));
  }

  async saveEntry(entry: StoredRecord, op: QueueOp, ledger: LedgerRow): Promise<void> {
    // one IndexedDB transaction over the three object stores = all or nothing (AC3)
    const sealedEntry = await this.sealAsync(entry.value);
    const sealedOp = await this.sealAsync(op);
    await this.tx(['record', 'queue_op', 'ledger'], async t => {
      t.objectStore('record').put({ k: entry.collection + '/' + entry.id, collection: entry.collection, id: entry.id, updatedAt: entry.updatedAt, v: sealedEntry });
      t.objectStore('queue_op').put({ k: op.opId, state: op.state, seq: op.seq, recordKey: op.recordKey, v: sealedOp });
      t.objectStore('ledger').add({ ...ledger });
    });
  }

  async getOp(opId: string): Promise<QueueOp | undefined> {
    const row = await this.read<EncOp>('queue_op', opId);
    return row ? (await this.openSealAsync(row.v)) as QueueOp : undefined;
  }

  async opsByState(...states: OpState[]): Promise<QueueOp[]> {
    const wanted = new Set(states);
    const rows = (await this.readAll<EncOp>('queue_op')).filter(r => wanted.has(r.state as OpState));
    const ops = await Promise.all(rows.map(async r => (await this.openSealAsync(r.v)) as QueueOp));
    return ops.sort((a, b) => a.recordKey === b.recordKey ? a.seq - b.seq : a.recordKey.localeCompare(b.recordKey));
  }

  async updateOp(op: QueueOp, ledger: LedgerRow): Promise<void> {
    const sealed = await this.sealAsync(op);
    await this.tx(['queue_op', 'ledger'], async t => {
      t.objectStore('queue_op').put({ k: op.opId, state: op.state, seq: op.seq, recordKey: op.recordKey, v: sealed });
      t.objectStore('ledger').add({ ...ledger });
    });
  }

  async removeOp(opId: string): Promise<void> {
    // R2 (SQ-4/OS2): tombstone purge only; the ledger keeps the history
    await this.tx(['queue_op'], async t => { t.objectStore('queue_op').delete(opId); });
  }

  async appendLedger(row: LedgerRow): Promise<void> {
    await this.tx(['ledger'], async t => { t.objectStore('ledger').add({ ...row }); });
  }

  async listLedger(opId?: string): Promise<LedgerRow[]> {
    const rows = await this.readAll<LedgerRow>('ledger');
    return rows.filter(r => opId === undefined || r.opId === opId);
  }

  async wipe(): Promise<void> {
    // review fix R1b-3 (K8-21): factory reset of the DATA - record, queue, ledger and the version - while the
    // store's KEY and probe survive, so the store stays usable and re-openable after the wipe (this.key still
    // matches what is persisted; clearing meta while this.key lived made every post-wipe write undecryptable).
    await this.tx(['record', 'queue_op', 'ledger'], async t => {
      t.objectStore('record').clear();
      t.objectStore('queue_op').clear();
      t.objectStore('ledger').clear();
    });
    await this.metaPut('version', 0);
    await this.applyMigrationsAsync(); // fix 2 #6 (K8-21): factory reset INCLUDING the migrations, store stays usable
  }

  // ---------------------------------------------------------------- crypto
  private async loadOrMakeKeyAsync(): Promise<CryptoKey> {
    const stored = await this.metaGet<CryptoKey | { jwk: JsonWebKey }>('key');
    if (stored) {
      if (typeof CryptoKey !== 'undefined' && stored instanceof CryptoKey) return stored;
      if (typeof stored === 'object' && 'jwk' in stored) {
        return crypto.subtle.importKey('jwk', stored.jwk, { name: 'AES-GCM' }, false, ['encrypt', 'decrypt']);
      }

      throw new Error('web store key unusable'); // an unknown stored shape is damage, never a silent new key
    }

    // non-extractable in real browsers: the key object can be USED from this origin but its bytes can never be read
    // out. Jest's fake-indexeddb cannot structured-clone a CryptoKey, so a SUPPORT PROBE decides: where the clone is
    // unsupported the TEST TARGET falls back to a stored JWK (this whole store is the labelled weakest store, test
    // target only - Addendum 2.4/D6; real browsers always take the non-extractable path).
    const key = await crypto.subtle.generateKey({ name: 'AES-GCM', length: 256 }, false, ['encrypt', 'decrypt']);
    let cloneSupported = true;
    try {
      await this.metaPut('key', key);
      const back = await this.metaGet<CryptoKey>('key');
      cloneSupported = typeof CryptoKey !== 'undefined' && back instanceof CryptoKey;
    } catch {
      cloneSupported = false;
    }

    if (cloneSupported) {
      await this.metaPut('probe', await this.sealAsync({ ok: true }, key));
      return key;
    }

    const exportable = await crypto.subtle.generateKey({ name: 'AES-GCM', length: 256 }, true, ['encrypt', 'decrypt']);
    await this.metaPut('key', { jwk: await crypto.subtle.exportKey('jwk', exportable), testOnlyExportable: true });
    const usable = await crypto.subtle.importKey('jwk', await crypto.subtle.exportKey('jwk', exportable), { name: 'AES-GCM' }, false, ['encrypt', 'decrypt']);
    await this.metaPut('probe', await this.sealAsync({ ok: true }, usable));
    return usable;
  }

  private async decryptProbeAsync(): Promise<void> {
    const probe = await this.metaGet<Sealed>('probe');
    if (probe) await this.openSealAsync(probe);
  }

  private async sealAsync(value: unknown, key?: CryptoKey): Promise<Sealed> {
    const iv = crypto.getRandomValues(new Uint8Array(12));
    const data = new TextEncoder().encode(JSON.stringify(value));
    const cipher = await crypto.subtle.encrypt({ name: 'AES-GCM', iv }, key ?? this.key!, data);
    return { iv: Array.from(iv), c: Array.from(new Uint8Array(cipher)) };
  }

  private async openSealAsync(sealed: Sealed): Promise<unknown> {
    const plain = await crypto.subtle.decrypt({ name: 'AES-GCM', iv: new Uint8Array(sealed.iv) }, this.key!, new Uint8Array(sealed.c));
    return JSON.parse(new TextDecoder().decode(plain));
  }

  // ---------------------------------------------------------------- plumbing
  private tx(stores: string[], work: (t: IDBTransaction) => Promise<void>): Promise<void> {
    return new Promise((resolve, reject) => {
      const t = this.must().transaction(stores, 'readwrite');
      t.oncomplete = () => resolve();
      t.onerror = () => reject(t.error);
      t.onabort = () => reject(t.error ?? new Error('transaction aborted'));
      void work(t).catch(e => { try { t.abort(); } catch { /* already done */ } reject(e); });
    });
  }

  private read<T>(store: string, key: string): Promise<T | undefined> {
    return new Promise((resolve, reject) => {
      const r = this.must().transaction(store, 'readonly').objectStore(store).get(key);
      r.onsuccess = () => resolve(r.result as T | undefined);
      r.onerror = () => reject(r.error);
    });
  }

  private readAll<T>(store: string): Promise<T[]> {
    return new Promise((resolve, reject) => {
      const r = this.must().transaction(store, 'readonly').objectStore(store).getAll();
      r.onsuccess = () => resolve(r.result as T[]);
      r.onerror = () => reject(r.error);
    });
  }

  private metaGet<T>(key: string): Promise<T | undefined> { return this.read<T>('meta', key); }

  private metaPut(key: string, value: unknown): Promise<void> {
    return this.tx(['meta'], async t => { t.objectStore('meta').put(value, key); });
  }

  private must(): IDBDatabase {
    if (!this.db) throw new Error('the store is not open');
    return this.db;
  }
}

type Sealed = { iv: number[]; c: number[] };
type EncRecord = { k: string; collection: string; id: string; updatedAt: string; v: Sealed };
type EncOp = { k: string; state: string; seq: number; recordKey: string; v: Sealed };

function openDb(name: string): Promise<IDBDatabase> {
  return new Promise((resolve, reject) => {
    const req = indexedDB.open(name, 1);
    req.onupgradeneeded = () => {
      const db = req.result;
      if (!db.objectStoreNames.contains('record')) db.createObjectStore('record', { keyPath: 'k' });
      if (!db.objectStoreNames.contains('queue_op')) db.createObjectStore('queue_op', { keyPath: 'k' });
      if (!db.objectStoreNames.contains('ledger')) db.createObjectStore('ledger', { autoIncrement: true });
      if (!db.objectStoreNames.contains('meta')) db.createObjectStore('meta');
    };
    req.onsuccess = () => {
      const db = req.result;
      // W6-F (K8-108 #7): a deletion (the wipe's deleteDatabase) or an upgrade elsewhere closes this connection, so no
      // leaked or still-open connection can ever block the partition's erase
      db.onversionchange = () => db.close();
      resolve(db);
    };
    req.onerror = () => reject(req.error);
  });
}
