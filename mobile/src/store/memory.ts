// Run 8 MR8-11: the Jest implementation. Full contract semantics including transaction atomicity, an injectable
// write-failure seam (failNextWrite, AC3) and a simulated integrity check / damaged-file path (F12).
import type { IntegrityResult, LedgerRow, LocalMigration, LocalStore, OpState, QueueOp, StoredRecord } from './types';

export class MemoryStore implements LocalStore {
  private records = new Map<string, StoredRecord>();
  private ops = new Map<string, QueueOp>();
  private ledger: LedgerRow[] = [];
  private schemaVersion = 0;
  private opened = false;

  /** AC3 seam: the next write (or the nth) throws AFTER nothing was persisted - the transaction rolls back whole. */
  failNextWrite = 0;

  /** F12 seam: pretend the file is damaged at the next open; the "file" is preserved for forensics. */
  simulateDamage = false;

  /** review fix 2 (verify_f3f6ad0 #6): kept so wipe() re-runs the migrations, same contract as the native store. */
  private migrations: LocalMigration[] = [];

  async open(migrations: LocalMigration[]): Promise<IntegrityResult> {
    if (this.simulateDamage) {
      return { damaged: true, detail: 'integrity check failed (simulated)', preservedAt: 'memory://damaged-copy' };
    }

    this.migrations = [...migrations].sort((a, b) => a.version - b.version);
    await this.applyMigrationsAsync();
    this.opened = true;
    return { damaged: false };
  }

  private async applyMigrationsAsync(): Promise<void> {
    for (const m of this.migrations) {
      if (m.version <= this.schemaVersion) continue;
      // forward-only, transactional: run against a copy, swap on success (AC4)
      const copy = this.snapshot();
      try {
        await m.apply(async () => undefined);
        this.schemaVersion = m.version;
      } catch (e) {
        this.restore(copy);
        throw e;
      }
    }
  }

  async close(): Promise<void> { this.opened = false; }
  async version(): Promise<number> { return this.schemaVersion; }

  private gate(): void {
    if (this.failNextWrite > 0 && --this.failNextWrite === 0) throw new Error('write failed (injected)');
  }

  async put(record: StoredRecord): Promise<void> {
    this.gate();
    this.records.set(record.collection + '/' + record.id, { ...record });
  }

  async get(collection: string, id: string): Promise<StoredRecord | undefined> {
    const hit = this.records.get(collection + '/' + id);
    return hit ? { ...hit } : undefined;
  }

  async remove(collection: string, id: string): Promise<void> { this.records.delete(collection + '/' + id); }

  async list(collection: string): Promise<StoredRecord[]> {
    return [...this.records.values()].filter(r => r.collection === collection).map(r => ({ ...r }));
  }

  async saveEntry(entry: StoredRecord, op: QueueOp, ledger: LedgerRow): Promise<void> {
    // one atomic unit: validate the gate for each of the three writes BEFORE mutating anything (AC3)
    const copy = this.snapshot();
    try {
      this.gate();
      this.records.set(entry.collection + '/' + entry.id, { ...entry });
      this.gate();
      this.ops.set(op.opId, { ...op });
      this.gate();
      this.ledger.push({ ...ledger });
    } catch (e) {
      this.restore(copy);
      throw e;
    }
  }

  async getOp(opId: string): Promise<QueueOp | undefined> {
    const hit = this.ops.get(opId);
    return hit ? { ...hit } : undefined;
  }

  async opsByState(...states: OpState[]): Promise<QueueOp[]> {
    const wanted = new Set(states);
    return [...this.ops.values()].filter(o => wanted.has(o.state)).sort((a, b) => a.seq - b.seq).map(o => ({ ...o }));
  }

  async updateOp(op: QueueOp, ledger: LedgerRow): Promise<void> {
    const copy = this.snapshot();
    try {
      this.gate();
      this.ops.set(op.opId, { ...op });
      this.ledger.push({ ...ledger });
    } catch (e) {
      this.restore(copy);
      throw e;
    }
  }

  async removeOp(opId: string): Promise<void> {
    this.ops.delete(opId); // R2 (SQ-4/OS2): tombstone purge only; the ledger keeps the history
  }

  async appendLedger(row: LedgerRow): Promise<void> {
    this.gate();
    this.ledger.push({ ...row });
  }

  async listLedger(opId?: string): Promise<LedgerRow[]> {
    return this.ledger.filter(l => opId === undefined || l.opId === opId).map(l => ({ ...l }));
  }

  async wipe(): Promise<void> {
    this.records.clear();
    this.ops.clear();
    this.ledger = [];
    this.schemaVersion = 0;
    await this.applyMigrationsAsync(); // fix 2 #6 (K8-21): factory reset INCLUDING the migrations, store stays usable
  }

  private snapshot() {
    return {
      records: new Map(this.records),
      ops: new Map(this.ops),
      ledger: [...this.ledger],
      version: this.schemaVersion,
    };
  }

  private restore(s: ReturnType<MemoryStore['snapshot']>): void {
    this.records = s.records;
    this.ops = s.ops;
    this.ledger = s.ledger;
    this.schemaVersion = s.version;
  }
}
