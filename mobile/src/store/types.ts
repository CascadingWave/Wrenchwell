// Run 8 MR8-11 / OfflineSync sections 3-6: the LocalStore contract. Three implementations (sqlite native, web test
// target, memory for Jest) pass ONE contract test. The queue (R2, MOB-07) builds on the primitives here; nothing in
// this file touches the network.

/** Exactly the seven resting states plus the two blocked states and needs_attention (OfflineSync section 6). */
export type OpState =
  | 'queued'
  | 'in_flight'
  | 'applied'
  | 'conflict'
  | 'rejected'
  | 'quarantined'
  | 'withdrawn'
  | 'blocked_auth'
  | 'blocked_version'
  | 'needs_attention';

export const OpStates: readonly OpState[] = [
  'queued', 'in_flight', 'applied', 'conflict', 'rejected', 'quarantined', 'withdrawn',
  'blocked_auth', 'blocked_version', 'needs_attention',
];

/** The replayable record of an entry (OfflineSync 6): opId doubles as X-Client-Operation-Id and, where the route honours it, the record id. */
export type QueueOp = {
  opId: string;
  userId: string;
  deviceId: string;
  /** the work order or asset the op belongs to; per-recordKey FIFO by seq (SQ-2) */
  recordKey: string;
  seq: number;
  kind: string;
  method: string;
  path: string;
  body: unknown;
  dependsOn?: string;
  occurredAt: string;
  clientTime: string;
  state: OpState;
  attempts: number;
  nextAttemptAt?: string;
  lastErrorCode?: string;
};

/** Append-only local ledger: every state change of every op (OfflineSync 3). */
export type LedgerRow = {
  opId: string;
  at: string;
  fromState: OpState | 'new';
  toState: OpState;
  detail?: string;
};

/** A cached record (download collections: work_order, asset, checklist, document, part, location, lookup, permit). */
export type StoredRecord = { collection: string; id: string; value: unknown; updatedAt: string };

export type LocalMigration = {
  /** forward-only version this migration brings the store TO */
  version: number;
  /** statements or a callback run INSIDE one transaction */
  apply: (run: (sql: string, params?: unknown[]) => Promise<void>) => Promise<void>;
};

export type IntegrityResult =
  // review fix 2 (verify_f3f6ad0 #7): busy = another connection holds the file; retry later, NOTHING is damaged
  | { damaged: false; busy?: boolean }
  | { damaged: true; detail: string; preservedAt?: string };

export interface LocalStore {
  /** Opens (and creates) the store; runs the integrity check first (MR8-11-AC5) and the pending local migrations (AC4). */
  open(migrations: LocalMigration[]): Promise<IntegrityResult>;
  close(): Promise<void>;
  version(): Promise<number>;

  // -------- cached records
  put(record: StoredRecord): Promise<void>;
  get(collection: string, id: string): Promise<StoredRecord | undefined>;
  remove(collection: string, id: string): Promise<void>;
  list(collection: string): Promise<StoredRecord[]>;

  // -------- the queue primitives (R2 builds the queue on these)
  /** ONE atomic transaction writes entry + op + ledger row (MR8-11-AC3, SQ-1): all or nothing. */
  saveEntry(entry: StoredRecord, op: QueueOp, ledger: LedgerRow): Promise<void>;
  getOp(opId: string): Promise<QueueOp | undefined>;
  opsByState(...states: OpState[]): Promise<QueueOp[]>;
  /** State change + its ledger row in the same transaction (I2). */
  updateOp(op: QueueOp, ledger: LedgerRow): Promise<void>;
  appendLedger(row: LedgerRow): Promise<void>;
  listLedger(opId?: string): Promise<LedgerRow[]>;

  /**
   * R2 (SQ-4/OS2, Developer addition at round time): removes ONE op row - used solely by the 30-day tombstone purge
   * of APPLIED ops. The ledger is append-only and keeps the op's full history; nothing else ever deletes an op
   * (rejected, conflict, quarantined and blocked ops stay until decided or withdrawn).
   */
  removeOp(opId: string): Promise<void>;

  // -------- lifecycle
  /**
   * FACTORY RESET (K8-21 as amended by fix round 2 #6; MOB-20 wipe; D32: only ever called by an explicit command):
   * every record, op and ledger row is gone, the schema is rebuilt fresh and every local migration RE-RUNS inside
   * the wipe, so the store stays open, writable and at the LATEST version immediately (the sqlite store drops its
   * tables; web keeps its crypto key so the store stays usable). Keystore erasure for a device wipe is the wipe
   * HANDLER's second step.
   */
  wipe(): Promise<void>;
}
