// Run 8 W6-I (K8-116 (4), MR8-18-AC3): the administrator's decisions on THIS device's held entries, read after every sync
// pass from the device route GET /api/v1/mobile/sync/quarantine (mobile bearer; the server answers only the calling
// device's own items, org-scoped: id, opId, status held|accepted|rejected, reasonCode, decisionReason, decidedAt) - the
// K8-96 device-route pattern (conflict/planner.ts readDecisionsAsync). A decision is kept as a local record the Sync screen
// and the held-entry screen read; an ACCEPTED entry the server REPLAYED (replayed: true, K8-136 F2) leaves the queue
// LEDGERED as applied; an accept for re-entry at the office and a REJECTED one stay readable on the device with the
// administrator's reason, never sent and never shown as sent. Nothing is deleted. Null-safe: an answer without items
// (an older server, a refusal, no network) changes nothing.
import { client } from '../auth/session';
import { log } from '../diag/log';
import type { Queue } from '../queue';
import type { LocalStore, QueueOp } from '../store/types';

/** One local record per decided (or still held) envelope, keyed by the op id. */
export const QuarantineDecisionCollection = 'quarantine_decision';

export type HeldDecision = {
  opId: string; status: 'held' | 'accepted' | 'rejected';
  reasonCode: string | null; decisionReason: string | null; decidedAt: string | null;
  /** K8-136 F2: true ONLY when the server replayed the accepted entry (DeviceQuarantineRow.replayed); an accept of a
   *  never-replayed kind (signature, closeout, transition, stock issue) is re-entered at the office - not sent. */
  replayed?: boolean;
};

type DeviceQuarantineRow = {
  id?: unknown; opId?: unknown; status?: unknown; reasonCode?: unknown; decisionReason?: unknown; decidedAt?: unknown; replayed?: unknown;
};

/** K8-136 F2: an accepted entry the server really applied (replayed) - the only accept that leaves the queue as sent. */
export function acceptedAndApplied(d: Pick<HeldDecision, 'status' | 'replayed'> | undefined): boolean {
  return d?.status === 'accepted' && d.replayed === true;
}

/** K8-136 F2: the words of an accept that applied nothing on the server (the entry is re-entered at the office). */
export const ReEntryWords = 'Accepted by your administrator - to be re-entered at the office';

const str = (v: unknown): string | null => (typeof v === 'string' && v.length > 0 ? v : null);

function rowsOf(body: unknown): DeviceQuarantineRow[] {
  if (Array.isArray(body)) return body as DeviceQuarantineRow[];
  const items = (body as { items?: unknown } | null)?.items;
  return Array.isArray(items) ? (items as DeviceQuarantineRow[]) : [];
}

/** The words a decision reads on the phone: "Rejected: <reason>", "Accepted" (with the reason when one was given);
 *  K8-136 F2: an accept that applied nothing reads "Accepted by your administrator - to be re-entered at the office". */
export function decisionWords(d: Pick<HeldDecision, 'status' | 'decisionReason' | 'replayed'>): string {
  if (d.status === 'rejected') return d.decisionReason !== null ? `Rejected: ${d.decisionReason}` : 'Rejected';
  if (d.status === 'accepted' && d.replayed !== true) return d.decisionReason !== null ? `${ReEntryWords}: ${d.decisionReason}` : ReEntryWords;
  if (d.status === 'accepted') return d.decisionReason !== null ? `Accepted: ${d.decisionReason}` : 'Accepted';
  return 'Held for administrator review';
}

/** The decisions kept on this device, by op id. */
export async function heldDecisionsAsync(store: LocalStore): Promise<Map<string, HeldDecision>> {
  const out = new Map<string, HeldDecision>();
  for (const r of await store.list(QuarantineDecisionCollection)) {
    const d = r.value as HeldDecision | undefined;
    if (d !== undefined && typeof d.opId === 'string') out.set(d.opId, d);
  }
  return out;
}

/**
 * After a sync pass: asks only when an entry of this device is held (no extra call on an ordinary pass). Records each
 * decision; an accepted entry's op moves to applied with a ledger row (the server applied it). Returns how many decisions
 * arrived on this read.
 */
export async function readQuarantineAsync(store: LocalStore, queue?: Pick<Queue, 'resolve'>): Promise<number> {
  // K8-119 #1: an accepted entry settles THROUGH the queue (its cached active count stays true); the store directly only
  // where no queue is given
  const settleApplied = async (op: QueueOp, at: string, detail: string): Promise<void> => {
    if (queue !== undefined) await queue.resolve(op.opId, 'applied', detail);
    else await store.updateOp({ ...op, state: 'applied' }, { opId: op.opId, at, fromState: op.state, toState: 'applied', detail });
  };

  // a device revoked or wiped has no bearer to ask with (its held work went through the device-secret intake, K8-60)
  const quarantined = (await store.opsByState('quarantined')).filter(op => op.lastErrorCode !== 'device_revoked');
  if (quarantined.length === 0) return 0;
  // K8-119 #2: a decision is final on the server - an op whose decision is already recorded here is never asked about
  // again (an accepted one still held here - a write cut short - settles from the record, with no request)
  const known = await heldDecisionsAsync(store);
  const held: QueueOp[] = [];
  for (const op of quarantined) {
    const d = known.get(op.opId);
    if (d !== undefined && acceptedAndApplied(d)) await settleApplied(op, new Date().toISOString(), decisionWords(d));
    else if (d?.status !== 'rejected' && d?.status !== 'accepted') held.push(op); // K8-136 F2: a re-entry accept is final too
  }

  if (held.length === 0) return 0;
  const res = await client().send<unknown>('GET', '/api/v1/mobile/sync/quarantine');
  if (res.kind !== 'ok') {
    if (res.kind === 'problem') log('quarantine.decisions_refused', { status: res.status });
    return 0;
  }

  const byOp = new Map(held.map(op => [op.opId, op] as const));
  let arrived = 0;
  for (const row of rowsOf(res.body)) {
    const opId = str(row?.opId);
    const status = str(row?.status);
    if (opId === null || (status !== 'held' && status !== 'accepted' && status !== 'rejected')) continue;
    const op = byOp.get(opId);
    if (op === undefined) continue;
    const decision: HeldDecision = {
      opId, status, reasonCode: str(row.reasonCode), decisionReason: str(row.decisionReason), decidedAt: str(row.decidedAt),
      replayed: row.replayed === true, // K8-136 F2: an absent value (an older server) is never read as replayed
    };
    const before = known.get(opId);
    if (before?.status === decision.status && before.decisionReason === decision.decisionReason) continue;
    const at = new Date().toISOString();
    await store.put({ collection: QuarantineDecisionCollection, id: opId, value: decision, updatedAt: at });
    if (decision.status === 'held') continue;
    arrived++;
    if (acceptedAndApplied(decision)) {
      // the administrator accepted it and the server applied it: the op leaves the queue LEDGERED, never resent
      await settleApplied(op, at, decisionWords(decision));
    } else {
      // rejected, or K8-136 F2 accepted for RE-ENTRY at the office (nothing applied on the server): the entry stays on the
      // device, readable and never sent again; the ledger records the administrator's decision in its own words
      await store.appendLedger({ opId, at, fromState: op.state, toState: op.state, detail: decisionWords(decision) });
    }
  }

  return arrived;
}
