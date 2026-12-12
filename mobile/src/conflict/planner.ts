// Run 8 WIRING ROUND W4a (K8-96 (1)-(4), MOB-09-R8-AC2, MR8-18-AC1/AC2): the planner half of a conflict on the phone.
// "Keep mine" RAISES the conflict on the server with the person's reason (POST /api/v1/mobile/sync/conflicts) and NOTHING
// is resubmitted - the office value is never overwritten by the phone (K8-96 (2): the old resubmit-with-the-server's-
// rowVersion was a data-loss defect). The op stays parked as a conflict, shown "Waiting for planner". "Keep theirs" is
// recorded on the server too (decision keep_theirs -> resolved_server, the device value kept) and then withdrawn on the
// phone. After every sync pass the phone reads ITS OWN conflicts (GET /api/v1/mobile/sync/conflicts, K8-96 (3)); a
// decided one is kept as a local notice ("Resolved by the planner", "Reason: ...") and its op leaves the queue as a
// LEDGERED outcome - never silently.
import { client, uuidV7 } from '../auth/session';
import { log } from '../diag/log';
import type { Queue } from '../queue';
import type { LocalStore, QueueOp } from '../store/types';

/** One local record per op raised for the planner (the server's conflict id). */
export const RaisedCollection = 'conflict_raised';
/** One local record per decided conflict: the notice the Sync screen shows. */
export const DecidedCollection = 'conflict_decided';

export type Raised = { opId: string; conflictId: string; recordKey: string; field: string; raisedAt: string; decidedAt?: string };
export type Decided = {
  opId: string; conflictId: string; recordKey: string; field: string; workOrderNumber?: string | null;
  decision: string; reason: string | null; resolvedAt: string | null;
};

/** The server's DeviceConflictRow (MobileSyncContracts.cs, W4a) - only the fields the phone reads. */
type DeviceConflictRow = {
  id: string; recordId: string; field: string; status: string; decision?: string | null;
  resolvedAt?: string | null; resolutionReason?: string | null; workOrderNumber?: string | null;
};

/** The field the server records for an op kind (a status transition changes the order's status). */
const FieldOf: Record<string, string> = { transition: 'status', status_change: 'status' };

export function conflictField(op: QueueOp): string {
  return FieldOf[op.kind] ?? op.kind;
}

export type RaiseOutcome = { ok: true } | { ok: false; message: string };

/** W6-F (K8-108 #4): the one raise attempt per op and decision, kept until the server's answer is handled. */
export const RaiseAttemptCollection = 'conflict_raise_attempt';
type RaiseAttempt = { opId: string; decision: 'keep_mine' | 'keep_theirs'; operationId: string; body: Record<string, unknown> };

/**
 * W6-F (K8-108 #4): a retry after a LOST answer reuses the SAME operation id and the SAME body, so the server replays its
 * first answer (X-Client-Operation-Id) instead of raising a second conflict. A different decision is a new attempt.
 */
async function attemptFor(store: LocalStore, op: QueueOp, o: { decision: 'keep_mine' | 'keep_theirs'; reason?: string; serverValue: unknown }, field: string): Promise<RaiseAttempt> {
  const kept = (await store.get(RaiseAttemptCollection, op.opId))?.value as RaiseAttempt | undefined;
  if (kept !== undefined && kept.decision === o.decision && typeof kept.operationId === 'string') return kept;
  const attempt: RaiseAttempt = {
    opId: op.opId, decision: o.decision, operationId: uuidV7(),
    body: {
      recordType: 'work_order', recordId: op.recordKey, field,
      deviceValue: op.body ?? null, serverValue: o.serverValue ?? null,
      reason: o.reason, decision: o.decision,
    },
  };
  await store.put({ collection: RaiseAttemptCollection, id: op.opId, value: attempt, updatedAt: new Date().toISOString() });
  return attempt;
}

/**
 * Raises the op's conflict on the server. keep_mine: open for the planner with the person's reason; keep_theirs: recorded
 * as decided (resolved_server). The server's own refusal wording is shown when it gives one; offline says so.
 */
/** K8-119 #1: a conflict op leaves as withdrawn THROUGH the queue when one is given (its cached active count stays true). */
async function withdrawAsync(store: LocalStore, op: QueueOp, at: string, detail: string, queue?: Pick<Queue, 'resolve'>): Promise<void> {
  if (queue !== undefined) await queue.resolve(op.opId, 'withdrawn', detail);
  else await store.updateOp({ ...op, state: 'withdrawn' }, { opId: op.opId, at, fromState: op.state, toState: 'withdrawn', detail });
}

export async function raiseAsync(store: LocalStore, op: QueueOp, o: {
  decision: 'keep_mine' | 'keep_theirs'; reason?: string; serverValue: unknown;
}, queue?: Pick<Queue, 'resolve'>): Promise<RaiseOutcome> {
  const field = conflictField(op);
  const attempt = await attemptFor(store, op, o, field);
  const res = await client().send<{ id?: string }>('POST', '/api/v1/mobile/sync/conflicts', {
    body: attempt.body,
    operationId: attempt.operationId,
  });
  if (res.kind === 'network') return { ok: false, message: 'Not sent: no connection. Your entry is kept; try again when connected.' };
  await store.remove(RaiseAttemptCollection, op.opId).catch(() => undefined); // the answer is handled: the attempt ends
  if (res.kind === 'problem') {
    log('conflict.raise_refused', { status: res.status, code: res.problem.code ?? '' });
    return { ok: false, message: res.problem.detail ?? 'The server did not take this decision. Your entry is kept.' };
  }

  const at = new Date().toISOString();
  const conflictId = typeof res.body?.id === 'string' ? res.body.id : '';
  if (o.decision === 'keep_mine') {
    const raised: Raised = { opId: op.opId, conflictId, recordKey: op.recordKey, field, raisedAt: at };
    await store.put({ collection: RaisedCollection, id: op.opId, value: raised, updatedAt: at });
    // the op stays a conflict (never resubmitted, K8-96 (2)); its ledger records that the planner now decides
    await store.appendLedger({ opId: op.opId, at, fromState: op.state, toState: op.state, detail: 'Keep mine: sent to the planner' });
  } else {
    // withdrawal is an explicit LEDGERED act (I1): the device value stays in the ledger and in the server's row
    await withdrawAsync(store, op, at, 'keep theirs (recorded on the server)', queue);
  }

  return { ok: true };
}

/** The ops raised for the planner and still waiting (opId -> record). */
export async function waitingAsync(store: LocalStore): Promise<Map<string, Raised>> {
  const out = new Map<string, Raised>();
  for (const r of await store.list(RaisedCollection)) {
    const raised = r.value as Raised;
    if (raised.decidedAt === undefined) out.set(r.id, raised);
  }

  return out;
}

/** The planner's decisions kept on this device, newest first. */
export async function decisionsAsync(store: LocalStore): Promise<Decided[]> {
  const rows = (await store.list(DecidedCollection)).map(r => r.value as Decided);
  return rows.sort((a, b) => (b.resolvedAt ?? '').localeCompare(a.resolvedAt ?? ''));
}

/**
 * After a sync pass: reads this device's conflicts and applies every decision on an op raised from here. Asks only when
 * something is waiting (no extra call on an ordinary pass). Returns how many decisions arrived.
 */
export async function readDecisionsAsync(store: LocalStore, queue?: Pick<Queue, 'resolve'>): Promise<number> {
  const waiting = await waitingAsync(store);
  if (waiting.size === 0) return 0;
  const res = await client().send<{ items?: DeviceConflictRow[] }>('GET', '/api/v1/mobile/sync/conflicts');
  if (res.kind !== 'ok') {
    if (res.kind === 'problem') log('conflict.decisions_refused', { status: res.status });
    return 0;
  }

  const byId = new Map((res.body?.items ?? []).map(row => [row.id, row] as const));
  let arrived = 0;
  for (const raised of waiting.values()) {
    const row = byId.get(raised.conflictId);
    if (row === undefined || !row.status.startsWith('resolved_')) continue;
    const decided: Decided = {
      opId: raised.opId, conflictId: raised.conflictId, recordKey: raised.recordKey, field: raised.field,
      workOrderNumber: row.workOrderNumber ?? null,
      decision: row.decision ?? row.status.slice('resolved_'.length),
      reason: row.resolutionReason ?? null, resolvedAt: row.resolvedAt ?? null,
    };
    const at = new Date().toISOString();
    await store.put({ collection: DecidedCollection, id: raised.conflictId, value: decided, updatedAt: at });
    const op = await store.getOp(raised.opId);
    if (op !== undefined && op.state === 'conflict') {
      // the planner's decision IS the outcome (the server holds it): the op leaves the queue LEDGERED, never resent
      await withdrawAsync(store, op, at, `resolved by the planner (${decided.decision})`, queue);
    }

    // the local marker is kept, stamped decided (nothing is deleted); the decision record is what the screen shows
    await store.put({ collection: RaisedCollection, id: raised.opId, value: { ...raised, decidedAt: at }, updatedAt: at });
    arrived++;
  }

  return arrived;
}
