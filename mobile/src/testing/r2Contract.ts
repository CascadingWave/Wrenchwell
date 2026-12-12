// Run 8 R2 (QA Engineer, tests first): the ONE place the R2 mobile module contracts are written down. The tests load each
// module through `load()`, which turns a missing module into a NAMED red reason ("not implemented: ../queue arrives in
// R2 (MOB-07)") instead of a skip. Every other import error is rethrown untouched, so a real defect is never masked.
// The Developer rules on any name difference at round time and updates THIS file only (the R8Support.cs precedent).
//
// Contract assumptions (each lives here once):
// M1  ../queue          createQueue({store, send, refresh?, now?, random?}) -> Queue; nextDelayMs; stateForProblem;
//                       QueueWarningAt = 1000, QueueHardStopAt = 5000 (OS3); QueueFullError thrown at the hard stop.
// M2  Queue.enqueue(entry, op) writes entry + op + ledger in ONE store transaction (SQ-1) and assigns seq per recordKey;
//     recover() returns every in_flight op to queued with the same opId (SQ-3); drainOnce() sends at most one op at a
//     time (SQ-2), per-recordKey FIFO by seq, only ops whose nextAttemptAt has passed; all() lists every op; purgeTombstones
//     removes applied ops older than 30 days (SQ-4, OS2) and nothing else.
// M3  ../sync/engine    createSyncEngine({queue, network, pull, reconcile, now?}) -> {start, stop, syncNow, state};
//                       ResumeWithinMs = 30000 (R8-21). state() answers the StateLine SyncState.
// M4  ../sync/pull      applyManifest(store, collection, manifest) removes cached records outside the manifest, never a
//                       queue op; applyChanges(store, collection, rows) applies each row once by rowVersion.
// M5  ../conflict/ownership  ownerOf(field, map?), officeNotice(field, value, at), keepMine(op, rowVersion, reason),
//                       MaxKeepMine = 3 (OS6).
// M6  ../auth/unlock    validatePin, makeVerifier, verifyPin, createLock, grantState (MOB-19, MOB-21, MS2, R8-24, R8-25).
// M7  ../domain         provisionalCode, draftLabel, ProvisionalAlphabet (R8-19); needsLateReason (MOB-10, R8-23);
//                       planDownloadMore, evictionPlan (MOB-06, D27, R8-22); createDraftStore (MOB-25-R8, R8-26).
// M8  ../sync/ui        ConflictView, RejectedView, HeldView, SyncCenter presentational components (MR8-18, R8-27); the
//                       thin expo-router screens wrap them.
// M9  ../auth/grantSignature (K8-130, MOB-21-AC3): verifyGrantSignatureAsync, pinGrantKeyAsync, pinnedGrantKeyAsync -
//                       the ES256 offline-grant signature check (GrantSignatureModule below; full contract in
//                       auth/__tests__/k8130-grant-signature.test.ts).
import type { LocalStore, OpState, QueueOp, StoredRecord } from '../store/types';
import type { SyncState } from '../ui/StateLine';

export function load<T>(modulePath: string, entry: string): T {
  try {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    return require(modulePath) as T;
  } catch (e) {
    const err = e as { code?: string; message?: string };
    if (err.code === 'MODULE_NOT_FOUND' && String(err.message).includes(`'${modulePath}'`)) {
      throw new Error(`not implemented: ${modulePath} arrives in R2 (${entry})`);
    }
    throw e;
  }
}

export type SendResult =
  | { kind: 'ok'; status: number; body?: unknown; replayed?: boolean }
  | { kind: 'problem'; status: number; problem: { code?: string; detail?: string; current?: unknown; type?: string }; retryAfterSeconds?: number }
  | { kind: 'network'; error: string };

export type NewOp = Omit<QueueOp, 'seq' | 'state' | 'attempts' | 'nextAttemptAt' | 'lastErrorCode'>;

export interface Queue {
  enqueue(entry: StoredRecord, op: NewOp): Promise<QueueOp>;
  recover(): Promise<number>;
  drainOnce(): Promise<{ sent: number }>;
  all(): Promise<QueueOp[]>;
  pressure(): Promise<'ok' | 'warning' | 'full'>;
  purgeTombstones(nowMs: number): Promise<number>;
}

export type QueueModule = {
  createQueue(o: {
    store: LocalStore;
    send: (op: QueueOp) => Promise<SendResult>;
    refresh?: () => Promise<boolean>;
    now?: () => number;
    random?: () => number;
  }): Queue;
  nextDelayMs(attempts: number, random: () => number, retryAfterSeconds?: number): number;
  stateForProblem(status: number, code?: string): OpState;
  QueueWarningAt: number;
  QueueHardStopAt: number;
  QueueFullError: new (...args: never[]) => Error;
};

export type Network = { online: boolean; subscribe(cb: (online: boolean) => void): () => void };

export interface SyncEngine {
  start(): void;
  stop(): void;
  syncNow(): Promise<void>;
  state(): Promise<SyncState>;
}

export type EngineModule = {
  createSyncEngine(o: {
    queue: Queue;
    network: Network;
    pull: () => Promise<void>;
    reconcile: (opIds: string[]) => Promise<Record<string, 'applied' | 'quarantined' | 'conflict' | 'unknown'>>;
    now?: () => number;
  }): SyncEngine;
  ResumeWithinMs: number;
};

export type PullModule = {
  applyManifest(store: LocalStore, collection: string, manifest: { id: string; rowVersion: number }[]): Promise<{ removed: number }>;
  applyChanges(store: LocalStore, collection: string, rows: { id: string; rowVersion: number; [k: string]: unknown }[]): Promise<{ applied: number; skipped: number }>;
};

export type OwnershipModule = {
  ownerOf(field: string, map?: { technician: string[]; office: string[] }): 'technician' | 'office' | 'unknown';
  officeNotice(field: string, value: string, at: string): string;
  keepMine(op: QueueOp & { resubmits?: number }, currentRowVersion: number, reason: string): QueueOp & { resubmits: number };
  MaxKeepMine: number;
};

export interface AppLock {
  locked(): boolean;
  background(): void;
  foreground(): void;
  touch(): void;
  tick(): void;
  pinFailed(): { delayUntilMs?: number; requireOnline: boolean };
  pinOk(): void;
}

export type UnlockModule = {
  validatePin(pin: string): { ok: true } | { ok: false; reason: string };
  makeVerifier(pin: string): Promise<string>;
  verifyPin(pin: string, verifier: string): Promise<boolean>;
  createLock(o: { now: () => number; autoLockSeconds: number; pinFailures: number; onLock: () => void }): AppLock;
  grantState(grant: { iat: number; exp: number; storedAt?: number } | null, nowSec: number, lastServerSec: number, periodHours: number): 'valid' | 'expired';
};

export type DomainModule = {
  provisionalCode(random: () => number): string;
  draftLabel(code: string): string;
  ProvisionalAlphabet: string;
  needsLateReason(occurredAtMs: number, deviceNowMs: number, marginMinutes?: number): boolean;
  planDownloadMore(o: { usedMb: number; limitMb: number; mbPerDay: number; days: number }): { daysAdded: number; message?: string };
  evictionPlan(items: { key: string; kind: 'cached' | 'queue' | 'ledger' | 'unsent_photo'; lastUsedMs: number; mb: number }[], needMb: number): string[];
  createDraftStore(o: { store: LocalStore; debounceMs?: number }): { set(key: string, value: unknown): void; get(key: string): Promise<unknown>; flush(): Promise<void> };
};

/** K8-130 (M9): the grant public key as GET /mobile/config `grantKey` serves it - a P-256 JWK subset, x/y base64url (32 bytes). */
export type GrantPublicKey = { kty: 'EC'; crv: 'P-256'; alg: 'ES256'; kid: string; x: string; y: string };

export type GrantSignatureModule = {
  /** true only when `grant` is "<b64url payload>.<b64url ES256 r||s>", the payload kid equals key.kid and the signature verifies. */
  verifyGrantSignatureAsync(grant: string, key: GrantPublicKey | null): Promise<boolean>;
  /** Stores the key under keystore 'ww.auth.grant_key' (JSON). Only an authenticated source pins or replaces; returns whether stored. */
  pinGrantKeyAsync(key: GrantPublicKey, source: { authenticated: boolean }): Promise<boolean>;
  pinnedGrantKeyAsync(): Promise<GrantPublicKey | null>;
};

/** A minimal op body for the tests; recordKey defaults to a work order id. */
export function newOp(opId: string, recordKey = 'wo-1', kind = 'time_entry'): NewOp {
  return {
    opId, userId: 'u-1', deviceId: 'd-1', recordKey, kind, method: 'POST', path: `/api/v1/work-orders/${recordKey}/time`,
    body: { id: opId, hours: 1 }, occurredAt: '2026-11-12T07:00:00.000Z', clientTime: '2026-11-12T07:00:00.000Z',
  };
}

export function entry(id: string, value: unknown = { note: 'n' }): StoredRecord {
  return { collection: 'time_entry', id, value, updatedAt: '2026-11-12T07:00:00.000Z' };
}
