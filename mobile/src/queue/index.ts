// Run 8 R2 MOB-07 / OfflineSync section 6 (SQ-1..SQ-8, D9, D10, OS2, OS3): the mutation queue. Ops replay the
// EXISTING REST routes one at a time; an op leaves the queue ONLY as a recorded outcome (applied tombstone, conflict,
// rejected, quarantined, withdrawn) - never silently. Contract shape pinned by src/testing/r2Contract.ts (M1/M2).
import { log } from '../diag/log';
import type { LedgerRow, LocalStore, OpState, QueueOp } from '../store/types';

export type SendResult =
  | { kind: 'ok'; status: number; body?: unknown; replayed?: boolean }
  | { kind: 'problem'; status: number; problem: { code?: string; detail?: string; current?: unknown; type?: string }; retryAfterSeconds?: number }
  | { kind: 'network'; error: string };

export type NewOp = Omit<QueueOp, 'seq' | 'state' | 'attempts' | 'nextAttemptAt' | 'lastErrorCode'>;

/** OS3: visible pressure thresholds - a bounded device refuses loudly, it never loses quietly. */
export const QueueWarningAt = 1000;
export const QueueHardStopAt = 5000;

/** Thrown at the hard stop BEFORE anything is written: the UI says "not saved, send your entries first" (OS3). */
export class QueueFullError extends Error {
  constructor() { super(`The queue holds ${QueueHardStopAt} unsent entries. Send your entries first; nothing new was saved.`); }
}

/** W4b (MR8-02-AC2): an operation id longer than this is refused before it is queued and before it is sent. */
export const OperationIdMax = 200;

/** W4b (MR8-02-AC2): thrown by enqueue BEFORE anything is written when an op id is over OperationIdMax characters. */
export class OperationIdTooLongError extends Error {
  constructor() { super(`An operation id may be at most ${OperationIdMax} characters; nothing was saved.`); }
}

/** W4a (K8-96 6): the words a screen shows when a save did not reach the device - the queue's own words at the
 *  5000-entry stop, otherwise "not saved". The failure is logged by event name only (never the entry's content). */
export function notSavedText(e: unknown): string {
  if (e instanceof QueueFullError) {
    log('queue.save_refused', { reason: 'queue_full' });
    return e.message;
  }

  log('queue.save_failed');
  return 'Not saved: this entry could not be stored on this device. Try again.';
}

/**
 * W4a (WOM-36-AC3, MOB-07-AC3 / MOB-10-AC3; K8-85 item 8 "no edit and resend"): a REJECTED op, corrected by the person,
 * is sent again as the SAME operation (same opId - the server keeps nothing for a refused attempt, ClientOperations.cs,
 * so the corrected body applies exactly once). The entry and the op change together with a ledgered rejected -> queued
 * row; only a rejected op may be resent (anything else is refused here).
 */
export async function resubmitRejectedAsync(store: LocalStore, opId: string, body: unknown, occurredAt?: string): Promise<QueueOp> {
  const op = await store.getOp(opId);
  if (op === undefined || op.state !== 'rejected') throw new Error('Only a rejected entry can be sent again.');
  const at = new Date().toISOString();
  const next: QueueOp = {
    ...op, body, state: 'queued', attempts: 0, nextAttemptAt: undefined, lastErrorCode: undefined,
    ...(occurredAt !== undefined ? { occurredAt } : {}),
  };
  const entry = await store.get(op.kind, opId);
  if (entry !== undefined) await store.put({ ...entry, value: body, updatedAt: at });
  await store.updateOp(next, { opId, at, fromState: 'rejected', toState: 'queued', detail: 'edited and sent again' });
  return next;
}

/** SQ-5: exponential backoff 5 s doubling to a 15 min cap, jitter up to +25%, Retry-After always honoured. */
export function nextDelayMs(attempts: number, random: () => number, retryAfterSeconds?: number): number {
  const base = Math.min(5_000 * 2 ** Math.max(0, attempts - 1), 15 * 60_000);
  const jittered = Math.min(Math.round(base * (1 + random() * 0.25)), 15 * 60_000);
  return retryAfterSeconds !== undefined ? Math.max(jittered, retryAfterSeconds * 1_000) : jittered;
}

/** SQ-5 / section 9: the server's refusal decides the op's resting state; everything else retries as queued. */
export function stateForProblem(status: number, code?: string): OpState {
  if (status === 401) return 'blocked_auth';
  if (status === 403 || status === 404) return 'quarantined'; // C6/D13: real work that lost authority
  if (status === 409 && code === 'use_addendum') return 'conflict'; // C5/D12: closed while offline, never auto-converted
  // W1 (K8-85 item 4, MOB-24-R8-AC4): an order sealed while offline is a CONFLICT - kept, never auto-resent
  if (status === 409 && code === 'wo_sealed') return 'conflict';
  // W1 (MOB-04-AC3): every other CODED 409 is a business refusal (insufficient_stock, invalid_transition...) - terminal,
  // shown with the server's reason; only a codeless 409 (the idempotency in-flight replay) is transient
  if (status === 409 && typeof code === 'string' && code.length > 0) return 'rejected';
  if (status === 412) return 'conflict'; // C3: stale rowVersion, never auto-resubmitted
  if (status === 422) return 'rejected'; // reason shown, entry kept editable
  if (status === 426) return 'blocked_version';
  return 'queued'; // 5xx, 429, 408, in-flight 409: transient, retried forever
}

/** States that still occupy the queue (I1: the entry is held on the device). */
const Active: readonly OpState[] = ['queued', 'in_flight', 'conflict', 'rejected', 'quarantined', 'blocked_auth', 'blocked_version', 'needs_attention'];

/** States drainOnce may pick from (needs_attention stays retried, SQ-5). */
const Sendable: readonly OpState[] = ['queued', 'needs_attention'];

const NeedsAttentionAfter = 10; // SQ-5: consecutive failures before the op is FLAGGED (still queued, never dropped)

export interface Queue {
  enqueue(entry: { collection: string; id: string; value: unknown; updatedAt: string }, op: NewOp): Promise<QueueOp>;
  recover(): Promise<number>;
  /** K8-114 (1): with `skipBackoff` (a person's "Sync now") an op backing off from a network or server failure is
   *  ready at once - except while a server Retry-After holds it, and except the ops in `exclude` (the ones this tap
   *  already sent, so a network that is still down never loops). `opId` names the op that was sent. */
  drainOnce(o?: DrainOptions): Promise<{ sent: number; opId?: string }>;
  all(): Promise<QueueOp[]>;
  pressure(): Promise<'ok' | 'warning' | 'full'>;
  purgeTombstones(nowMs: number): Promise<number>;
  /** Developer adjustment at round time (recorded in r2Contract.ts): the engine resolves a RECOVERED op from the
   * server's reconcile answer without a resend (I2: a lost response is resolved by replay or reconcile). */
  /** K8-119 #1: also the settle of a decision the server holds (an accepted held entry -> applied, a planner's decision ->
   *  withdrawn) - through moveAsync, so the cached active count stays true. */
  resolve(opId: string, state: 'applied' | 'quarantined' | 'conflict' | 'withdrawn', detail?: string): Promise<void>;
  /** K8-136 F1: after an online sign-in, the entries parked "Sign in to send" (blocked_auth) are queued again and sent as
   *  the person now signed in - serialized behind any drain in flight. Answers how many were released. */
  releaseBlockedAuth(): Promise<number>;
}

/** K8-114 (1): how a drain picks its op - the automatic tick keeps the backoff; "Sync now" skips it (not Retry-After). */
export type DrainOptions = { skipBackoff?: boolean; exclude?: ReadonlySet<string> };

/** R4b K8-60: what the quarantine intake answered - the opIds the server TOOK and the ones it did not. */
export type IntakeOutcome = { sent: string[]; failed: string[] };

/** W6-I (K8-116 (3)): the ledger detail of every held op - the quarantine wording, never the refusal's own text. */
export const HeldDetail = 'held for an administrator to review';

/**
 * W6-I (K8-116 (2), MOB-21-AC4): the person's words for the entries held for an administrator - "<n> entries are held for
 * administrator review" (one: "1 entry is held ..."); null when none is held.
 */
export function heldForReviewWords(ops: Pick<QueueOp, 'state'>[]): string | null {
  const n = ops.filter(op => op.state === 'quarantined').length;
  if (n === 0) return null;
  return n === 1 ? '1 entry is held for administrator review' : `${n} entries are held for administrator review`;
}

/** K8-60: the held, unsent states whose ops go to the intake when the device is revoked or wiped. */
const HeldUnsent: readonly OpState[] = ['queued', 'needs_attention', 'blocked_auth'];

export function createQueue(o: {
  store: LocalStore;
  send: (op: QueueOp) => Promise<SendResult>;
  /** true = renewed (retry once); false = refused (park blocked_auth); 'device_revoked' = refused because the
   *  device is revoked or wiped (K8-60: the held ops go to the quarantine intake); 'session_refused' = the server
   *  refused the session itself (W6-I, K8-116 (2), MOB-21-AC4: a deactivated user - every unsent op goes to the
   *  intake, the server records the reason). */
  refresh?: () => Promise<boolean | 'device_revoked' | 'session_refused'>;
  /** R4b K8-60: the device-secret quarantine intake (src/device/intake.ts in the running app). */
  /** W6-I (K8-116 (3)): `applyStatus` 403 rides every envelope of an op the server refused 403 at apply (the server then
   *  records reasonCode forbidden while the user and device are active). */
  intake?: (ops: QueueOp[], o?: { applyStatus?: number }) => Promise<IntakeOutcome>;
  now?: () => number;
  random?: () => number;
}): Queue {
  const now = o.now ?? (() => Date.now());
  const random = o.random ?? Math.random;
  const iso = () => new Date(now()).toISOString();

  const row = (opId: string, fromState: LedgerRow['fromState'], toState: OpState, detail?: string): LedgerRow =>
    ({ opId, at: iso(), fromState, toState, detail });

  async function activeOpsAsync(): Promise<QueueOp[]> {
    return o.store.opsByState(...Active);
  }

  // counters kept beside the store (lazily seeded FROM it) so a 5 000-op queue answers pressure and the next seq
  // without a full scan per save; this queue instance is the store's only writer, so the counters cannot drift
  let counters: { active: number; seqBy: Map<string, number> } | null = null;

  async function countersAsync(): Promise<{ active: number; seqBy: Map<string, number> }> {
    if (counters === null) {
      const active = await activeOpsAsync();
      const seqBy = new Map<string, number>();
      for (const op of active) seqBy.set(op.recordKey, Math.max(seqBy.get(op.recordKey) ?? 0, op.seq));
      counters = { active: active.length, seqBy };
    }

    return counters;
  }

  // K8-114 (1): the server's Retry-After deadline per op (epoch ms). Kept beside the store, not in it: a restart clears
  // every backoff anyway (recover(), SQ-7), so the deadline only ever has to outlive the session that received it.
  const retryAfterUntil = new Map<string, number>();

  async function moveAsync(op: QueueOp, toState: OpState, changes: Partial<QueueOp> = {}, detail?: string): Promise<QueueOp> {
    const next: QueueOp = { ...op, ...changes, state: toState };
    if (next.nextAttemptAt === undefined || !Sendable.includes(toState)) retryAfterUntil.delete(op.opId);
    await o.store.updateOp(next, row(op.opId, op.state, toState, detail));
    if (counters !== null) {
      const was = Active.includes(op.state);
      const is = Active.includes(toState);
      if (was && !is) counters.active--;
      else if (!was && is) counters.active++;
    }

    return next;
  }

  // SQ-2: ONE send in flight globally - every drain pass queues behind the one before it
  let drainChain: Promise<unknown> = Promise.resolve();

  function serialized<T>(work: () => Promise<T>): Promise<T> {
    const next = drainChain.then(work, work);
    drainChain = next.catch(() => undefined);
    return next;
  }

  function readyNow(op: QueueOp, d: DrainOptions | undefined): boolean {
    if (op.nextAttemptAt === undefined || Date.parse(op.nextAttemptAt) <= now()) return true;
    // K8-114 (1): "Sync now" sends now - the network backoff is skipped, the server's Retry-After never is
    if (d?.skipBackoff !== true || d.exclude?.has(op.opId) === true) return false;
    const until = retryAfterUntil.get(op.opId);
    return until === undefined || until <= now();
  }

  async function drainCoreAsync(d?: DrainOptions): Promise<{ sent: number; opId?: string }> {
    const active = await activeOpsAsync();
    // per-recordKey FIFO (SQ-2): only each record's HEAD op may move; a blocked head blocks its record only
    const heads = new Map<string, QueueOp>();
    for (const op of active) {
      const head = heads.get(op.recordKey);
      if (head === undefined || op.seq < head.seq) heads.set(op.recordKey, op);
    }

    const ready = [...heads.values()]
      .filter(op => Sendable.includes(op.state)
        // fix 3 (#6): a keep-mine-limit park wears needs_attention for VISIBILITY but never drains again (OS6)
        && !(op.state === 'needs_attention' && op.lastErrorCode === 'resubmit_limit')
        && readyNow(op, d))
      .sort((a, b) => {
        // R3a (MR8-19-AC2, R8-30): a safety-concern request is FIRST IN LINE whenever it is ready to send
        const safetyA = a.kind === 'request_safety' ? 0 : 1;
        const safetyB = b.kind === 'request_safety' ? 0 : 1;
        if (safetyA !== safetyB) return safetyA - safetyB;
        return a.recordKey === b.recordKey ? a.seq - b.seq : a.recordKey < b.recordKey ? -1 : 1;
      });
    const candidate = ready[0];
    if (candidate === undefined) return { sent: 0 };

    // the one send in flight, awaited to its outcome, before anything else moves
    let op = await moveAsync(candidate, 'in_flight');
    let result = await o.send(op); // a thrown SimulatedKill leaves the op in_flight: recover() picks it up (F1)
    if (result.kind === 'problem' && result.status === 401 && o.refresh !== undefined) {
      // F8: ONE single-flight refresh then one retry; a second 401 parks the op, the queue is kept
      const renewed = await o.refresh();
      if ((renewed === 'device_revoked' || renewed === 'session_refused') && o.intake !== undefined) {
        // K8-60: the device was revoked or wiped - this op AND every other held unsent op go to the quarantine
        // intake (device secret); never dropped, never parked in blocked_auth forever. W6-I (K8-116 (2)): the same for
        // a refused session (a deactivated user) - EVERY unsent op, including the ones behind this one on its record
        await toIntakeAsync(op, renewed);
        return { sent: 1, opId: candidate.opId };
      }

      if (renewed === true) result = await o.send(op);
    }

    switch (result.kind) {
      case 'ok': {
        const body = result.body as { id?: string; number?: string; referenceCode?: string } | undefined;
        // W4b (MOB-08-R8-AC1): the server's number (work order) or reference (request) stays on the ledger row, so the
        // screen that saved the draft can swap its provisional "Draft XXXX" for it
        await moveAsync(op, 'applied', { lastErrorCode: undefined },
          typeof body?.number === 'string' ? `number ${body.number}`
            : typeof body?.referenceCode === 'string' ? `reference ${body.referenceCode}`
              : result.replayed === true ? 'replayed' : undefined);
        return { sent: 1, opId: candidate.opId };
      }

      case 'network': {
        const attempts = op.attempts + 1;
        await moveAsync(op, 'queued', {
          attempts, lastErrorCode: result.error,
          nextAttemptAt: new Date(now() + nextDelayMs(attempts, random)).toISOString(),
        }, 'network failure, retried (F6)');
        return { sent: 1, opId: candidate.opId };
      }

      case 'problem': {
        const target = stateForProblem(result.status, result.problem.code);
        const attempts = op.attempts + 1;
        if (target === 'queued') {
          const flagged = attempts >= NeedsAttentionAfter ? 'needs_attention' : 'queued';
          await moveAsync(op, flagged, {
            attempts, lastErrorCode: result.problem.code ?? String(result.status),
            nextAttemptAt: new Date(now() + nextDelayMs(attempts, random, result.retryAfterSeconds)).toISOString(),
          }, `${result.status} retried`);
          if (result.retryAfterSeconds !== undefined) retryAfterUntil.set(op.opId, now() + result.retryAfterSeconds * 1_000);
          return { sent: 1, opId: op.opId };
        }

        // fix 3 (#7): the server's CURRENT record survives to the conflict screen via the ledger row (C3: both
        // values shown; keep mine resubmits the real rowVersion instead of guessing). W1: the server's own reason
        // (problem.detail) is kept on the ledger row too, so the sync centre shows it after a restart.
        const reason = typeof result.problem.detail === 'string' && result.problem.detail.length > 0 ? result.problem.detail : undefined;
        const parkDetail = target === 'conflict' && result.problem.current !== undefined
          ? JSON.stringify(reason !== undefined ? { current: result.problem.current, detail: reason } : { current: result.problem.current })
          : reason;
        const lastErrorCode = result.problem.code ?? String(result.status);
        if (target === 'quarantined' && o.intake !== undefined) {
          // W1 (MOB-21-AC4 / MR8-19-AC3 / MR8-15): work that lost authority goes to the SERVER quarantine so an
          // administrator sees it held; an op the intake did not take stays queued with backoff (never dropped)
          let taken = false;
          try {
            taken = (await o.intake([op], result.status === 403 ? { applyStatus: 403 } : undefined)).sent.includes(op.opId);
          } catch {
            taken = false;
          }

          if (taken) {
            // W6-I (K8-116 (3)): the held row reads the QUARANTINE wording only - never the refusal's own text (a CSRF
            // "Reload the page" or any web wording does not describe what happens to the entry)
            await moveAsync(op, 'quarantined', { attempts, lastErrorCode }, HeldDetail);
          } else {
            await moveAsync(op, 'queued', {
              attempts, lastErrorCode,
              nextAttemptAt: new Date(now() + nextDelayMs(attempts, random)).toISOString(),
            }, `${result.status}: the quarantine intake did not take it yet, kept and retried`);
          }

          log('queue.op_parked', { state: taken ? 'quarantined' : 'queued', status: result.status });
          return { sent: 1, opId: candidate.opId };
        }

        op = await moveAsync(op, target, { attempts, lastErrorCode }, parkDetail);
        if (target === 'blocked_version') {
          // MR8-16-AC3 / MOB-28-AC2: a 426 pauses SENDING as a whole; every waiting op parks, nothing else is sent
          for (const other of await o.store.opsByState(...Sendable)) {
            await moveAsync(other, 'blocked_version', {}, 'paused by the version gate (426)');
          }
        }

        log('queue.op_parked', { state: target, status: result.status });
        return { sent: 1, opId: candidate.opId };
      }
    }
  }

  /**
   * K8-60: hands the 401'd op plus every other held unsent op to the intake. Each op the server took becomes
   * 'quarantined' (recorded in the ledger); an op it did not take stays ON THE DEVICE, queued with backoff, so a later
   * drain tries again - never dropped and never parked in blocked_auth.
   */
  async function toIntakeAsync(current: QueueOp, why: 'device_revoked' | 'session_refused' = 'device_revoked'): Promise<void> {
    const others = (await o.store.opsByState(...HeldUnsent)).filter(x => x.opId !== current.opId);
    const held = [current, ...others];
    let outcome: IntakeOutcome;
    try {
      outcome = await o.intake!(held);
    } catch {
      outcome = { sent: [], failed: held.map(x => x.opId) };
    }

    const taken = new Set(outcome.sent);
    for (const x of held) {
      const fresh = x.opId === current.opId ? current : (await o.store.getOp(x.opId)) ?? x;
      if (taken.has(x.opId)) {
        await moveAsync(fresh, 'quarantined', { lastErrorCode: why },
          why === 'device_revoked' ? 'device revoked: sent to the quarantine intake (K8-60)' : HeldDetail);
      } else if (x.opId === current.opId || fresh.state === 'blocked_auth') {
        const attempts = fresh.attempts + 1;
        await moveAsync(fresh, 'queued', {
          attempts, lastErrorCode: why,
          nextAttemptAt: new Date(now() + nextDelayMs(attempts, random)).toISOString(),
        }, `${why === 'device_revoked' ? 'device revoked' : 'session refused'}: the intake did not take it, kept and retried (K8-60)`);
      }
    }

    log(why === 'device_revoked' ? 'queue.device_revoked' : 'queue.session_refused', { count: taken.size, reason: `${held.length - taken.size} kept on the device` });
  }

  return {
    async enqueue(entry, op) {
      // W4b (MR8-02-AC2): refused before ANY write - no op, no entry, no ledger row
      if (typeof op.opId !== 'string' || op.opId.length === 0 || op.opId.length > OperationIdMax) throw new OperationIdTooLongError();
      const c = await countersAsync();
      if (c.active >= QueueHardStopAt) throw new QueueFullError(); // OS3: refused BEFORE any write
      const seq = (c.seqBy.get(op.recordKey) ?? 0) + 1;
      const full: QueueOp = { ...op, seq, state: 'queued', attempts: 0 };
      // W6-I (K8-116 (7), MOB-08-R8-AC1): a draft's provisional code rides its first ledger row, so the ledger keeps the
      // draft label beside the server's number on every store (the SQLite op row has no column for it)
      const code = (op as { provisionalCode?: unknown }).provisionalCode;
      await o.store.saveEntry(entry, full, row(op.opId, 'new', 'queued', typeof code === 'string' && code.length > 0 ? `draft ${code}` : undefined)); // SQ-1: ONE transaction or NOT saved
      c.active++;
      c.seqBy.set(op.recordKey, seq);
      return full;
    },

    async recover() {
      const inFlight = await o.store.opsByState('in_flight');
      for (const op of inFlight) await moveAsync(op, 'queued', { nextAttemptAt: undefined }, 'recovered after restart (SQ-3)');
      // a restart (or app resume, SQ-7) clears in-session backoff: the first retry happens promptly, then backs off again
      for (const op of await o.store.opsByState('queued', 'needs_attention')) {
        if (op.nextAttemptAt !== undefined) await moveAsync(op, op.state, { nextAttemptAt: undefined }, 'backoff reset at restart (SQ-7)');
      }

      // a restart re-evaluates the gates: after an app update the 426 is gone, after a sign-in the 401 is - and when
      // they are not, the server answers the same refusal once and the op parks again (one visible send, no loop)
      for (const op of await o.store.opsByState('blocked_version', 'blocked_auth')) {
        await moveAsync(op, 'queued', { nextAttemptAt: undefined }, 'gate re-checked at restart (F3/F8)');
      }

      return inFlight.length;
    },

    drainOnce(d) {
      return serialized(() => drainCoreAsync(d));
    },

    async all() {
      return o.store.opsByState('queued', 'in_flight', 'applied', 'conflict', 'rejected', 'quarantined', 'withdrawn', 'blocked_auth', 'blocked_version', 'needs_attention');
    },

    async pressure() {
      const n = (await activeOpsAsync()).length;
      return n >= QueueHardStopAt ? 'full' : n >= QueueWarningAt ? 'warning' : 'ok';
    },

    async purgeTombstones(nowMs) {
      // SQ-4/OS2: an APPLIED op stays 30 days for reconcile, then leaves; the ledger keeps the history forever
      const applied = await o.store.opsByState('applied');
      let purged = 0;
      for (const op of applied) {
        const ledger = await o.store.listLedger(op.opId);
        const appliedAt = ledger.filter(l => l.toState === 'applied').map(l => Date.parse(l.at)).reduce((m, t) => Math.max(m, t), 0);
        if (appliedAt > 0 && nowMs - appliedAt > 30 * 86_400_000) {
          await o.store.removeOp(op.opId);
          purged++;
        }
      }

      return purged;
    },

    async resolve(opId, state, detail) {
      const op = await o.store.getOp(opId);
      if (op === undefined || op.state === state) return;
      await moveAsync(op, state, {}, detail ?? 'resolved by reconcile (I2)');
    },

    releaseBlockedAuth() {
      return serialized(async () => {
        const parked = await o.store.opsByState('blocked_auth');
        for (const op of parked) await moveAsync(op, 'queued', { nextAttemptAt: undefined }, 'signed in again: sent as the person signed in (K8-136)');
        return parked.length;
      });
    },
  };
}
