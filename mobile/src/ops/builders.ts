// Run 8 R3a/R3-review (D9, MR8-10, R8-29, R8-30): the op builders - one per EXISTING route the queue replays. The
// body of every op is the REAL server DTO (verified against the backend contracts in the R3 review fix round): a
// mismatch makes the entry fail at sync, which is exactly what the offline queue exists to prevent. Every op carries
// its own UUIDv7 op id; creates carry a client body id so a replay after the idempotency window still resolves to
// one record (MOB-08-R8); readings carry a deterministic sourceRef for the server's dedupe; a part issue THROWS
// without an operationId; a safety-concern request wears kind request_safety so the queue drains it FIRST.
import type { NewOp } from '../testing/r2Contract';
import { provisionalCode } from '../domain';
import * as session from '../auth/session';
import { uuidV7 } from '../auth/session';

const NoteMax = 4_000; // CommentContracts BodyMax: refused HERE so the server never has to 422 a queued note

// RecordStepRequest.Result vocabulary (ChecklistStepResults): the device normalises its own words to the server's
const StepResultMap: Record<string, string> = {
  pass: 'passed', passed: 'passed', fail: 'failed', failed: 'failed',
  na: 'not_applicable', 'n/a': 'not_applicable', not_applicable: 'not_applicable',
  skipped: 'skipped', done: 'done',
};

/**
 * W1 (K8-85 item 3, MR8-17-AC3): the op's AUTHOR - the active workstation profile on a shared device, otherwise the REAL
 * signed-in person (the offline grant's `u`). Never the placeholder 'me'; '' only when nobody is signed in (a screen that
 * saves always runs inside a session, so that is a defect the server refuses rather than a guess).
 */
export function opAuthorId(): string {
  try {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const ws = require('../workstation') as Partial<typeof import('../workstation')>;
    const profile = typeof ws.workstation === 'function' ? ws.workstation().current() : null;
    if (profile?.userId) return profile.userId;
  } catch {
    // no workstation module state: a personal phone
  }

  const s = session as Partial<typeof session>;
  return (typeof s.currentUserId === 'function' ? s.currentUserId() : null) ?? '';
}

function baseOp(kind: string, method: string, path: string, recordKey: string, body: unknown, occurredAt: string): NewOp {
  return {
    opId: uuidV7(), userId: opAuthorId(), deviceId: 'this-device', recordKey, kind, method, path, body,
    occurredAt, clientTime: new Date().toISOString(),
  };
}

// Every offline op that carries an occurredAt is LATE at sync by construction (it was queued, then replayed minutes to
// days later), and the server refuses an occurredAt older than the late margin (~15 min) without a lateReason (422
// late_reason_required, WorkOrderService.TimingAsync). So each such op rides this standard reason; the server ignores
// it when the entry turns out not to be late (R3-review C3). RecordReading has no margin check, so readings do not need it.
export const OfflineLate = 'Recorded offline; synced when back in coverage';

/** PUT /work-orders/{id}/steps/{stepId} - RecordStepRequest(Result, Value, ChoiceValue, ..., OccurredAt, LateReason, RowVersion).
 *  Value is string? on the server, so a numeric value is sent as its string form or binding fails (R3-review note). */
export function buildStepResultOp(wo: string, step: string, o: { result: string; value?: number | string; note?: string; rowVersion: number; occurredAt: string; lateReason?: string }): NewOp {
  const result = StepResultMap[o.result.toLowerCase()] ?? o.result; // normalise pass -> passed etc. (contract vocab)
  const value = o.value === undefined ? undefined : String(o.value); // RecordStepRequest.Value is string?
  return baseOp('step_result', 'PUT', `/api/v1/work-orders/${wo}/steps/${step}`, wo,
    { result, value, note: o.note, rowVersion: o.rowVersion, occurredAt: o.occurredAt, lateReason: o.lateReason ?? OfflineLate }, o.occurredAt);
}

/** POST /work-orders/{id}/transitions - TransitionRequest(Transition, RowVersion, ..., OccurredAt, LateReason). The device
 *  sends the named transition (start/hold/release/cancel...) and the work order's current rowVersion, never a target status. */
export function buildTransitionOp(wo: string, o: {
  transition: string; rowVersion: number; reasonText?: string; occurredAt: string; lateReason?: string; permitCachedAt?: string; offlineReason?: string;
}): NewOp {
  // Run 12 R2c (SAF-52, F534): a start judged offline on the cached permit list carries the cache time and, for an internal permit, the reason
  const body: Record<string, unknown> = { transition: o.transition, rowVersion: o.rowVersion, reasonText: o.reasonText, occurredAt: o.occurredAt, lateReason: o.lateReason ?? OfflineLate };
  if (o.permitCachedAt !== undefined) body.permitCachedAt = o.permitCachedAt;
  if (o.offlineReason !== undefined) body.offlineReason = o.offlineReason;
  return baseOp('transition', 'POST', `/api/v1/work-orders/${wo}/transitions`, wo, body, o.occurredAt);
}

export function buildTimeStartOp(wo: string, o: { occurredAt: string }): NewOp {
  // StartTimerRequest(Id): the client id is the entry id the stop op rides across the dead zone
  const op = baseOp('time_entry', 'POST', `/api/v1/work-orders/${wo}/time/start`, wo, {}, o.occurredAt);
  return { ...op, body: { id: op.opId } };
}

export function buildTimeStopOp(wo: string, entryId: string, o: { occurredAt: string; lateReason?: string }): NewOp {
  // StopTimerRequest(EndedAt, LateReason): the end time is the device's occurred-at, late offline like every replay (C3)
  return baseOp('time_entry', 'POST', `/api/v1/work-orders/${wo}/time/${entryId}/stop`, wo,
    { endedAt: o.occurredAt, lateReason: o.lateReason ?? OfflineLate }, o.occurredAt);
}

export function buildTimeAddOp(wo: string, o: { hours: number; note?: string; occurredAt: string; lateReason?: string }): NewOp {
  // AddTimeRequest(UserId, OccurredAt, Hours, Note, LateReason, Id). This is the offline timer's op (C4): its occurred-at
  // is the real start, minutes to days before the sync, so it is late by construction and rides the standard reason (C3).
  const op = baseOp('time_entry', 'POST', `/api/v1/work-orders/${wo}/time`, wo,
    { hours: o.hours, note: o.note, occurredAt: o.occurredAt, lateReason: o.lateReason ?? OfflineLate }, o.occurredAt);
  return { ...op, body: { ...(op.body as object), id: op.opId } };
}

export function buildReadingOp(meter: { id: string; unit: string }, value: number, unit: string, occurredAt: string, o?: { deviceId?: string; note?: string }): NewOp {
  // RecordReading(Value, ObservedAt, SourceRef, Note, ClientTime, DeviceId, Id) - ObservedAt is the as-entered time,
  // SourceRef the dedupe key (MOB-04-AC4). A confirmed cumulative decrease rides its reason in Note (A5).
  // W6-G (MOB-17-AC3, K8-107 (2)): the queued op carries its unit unchanged, as entered; the server keeps the meter's own
  // unit (RecordReading has no unit field and ignores it), so the unit on the op is the device's record of what was typed.
  const op = baseOp('reading', 'POST', `/api/v1/meters/${meter.id}/readings`, meter.id, {}, occurredAt);
  const sourceRef = `mob:${meter.id}:${occurredAt}:${value}`;
  return { ...op, body: { id: op.opId, value, unit, observedAt: occurredAt, sourceRef, note: o?.note, clientTime: op.clientTime, deviceId: o?.deviceId } };
}

export function buildNoteOp(wo: string, text: string): NewOp {
  if (text.length > NoteMax) throw new Error(`Keep the note to ${NoteMax} characters.`);
  const occurredAt = new Date().toISOString();
  const op = baseOp('note', 'POST', `/api/v1/work-orders/${wo}/comments`, wo, { body: text }, occurredAt);
  return { ...op, body: { ...(op.body as object), id: op.opId } };
}

/** POST /work-orders/{id}/safety-ack - SafetyAckRequest(OccurredAt, LateReason). Late offline like every other replay (C3). */
export function buildSafetyAckOp(wo: string, o: { occurredAt: string; lateReason?: string }): NewOp {
  return baseOp('safety_ack', 'POST', `/api/v1/work-orders/${wo}/safety-ack`, wo,
    { occurredAt: o.occurredAt, lateReason: o.lateReason ?? OfflineLate }, o.occurredAt);
}

/** POST /work-orders/{id}/closeout - CompleteCloseoutRequest(Finding, WhatWasDone, AssetFailures, SelfCertReason, Signature,
 *  OccurredAt, LateReason, ...). The server requires a Signature at EVERY level (CloseoutService SignatureRequired => true):
 *  the 3-tap Confirm on a personal device IS that signature (spec 5), carried as CloseoutSignatureInput{meaning} with NO
 *  credential (none travels offline, G9). A simple-level tenant accepts it backed by the authenticated mobile session; the
 *  closeout's device occurred-time is preserved as CompletedAt. A credentialed/Part-11 level is refused at sync and surfaced
 *  (fail-closed, K8-40). Finding is nothing_found | found; a 'found' needing per-line failure data is out of the fast-closeout
 *  scope (owed) - the screen fails that path closed rather than send a 'found' the server 409s for missing AssetFailures. */
export function buildCloseoutOp(wo: string, o: {
  finding: string; whatWasDone?: string; selfCertReason?: string; occurredAt: string; lateReason?: string;
  /** W5b (MOB-24-R8-AC2): the picked failure codes per asset line (server AssetFailureInput), only where the rules require them */
  assetFailures?: Record<string, unknown>[];
}): NewOp {
  // R5a K8-67(1): whatWasDone is the technician's OWN text where the rules require it, else absent - never a default
  const body: Record<string, unknown> = {
    finding: o.finding, occurredAt: o.occurredAt,
    signature: { meaning: 'Completed' }, lateReason: o.lateReason ?? OfflineLate,
  };
  if (o.whatWasDone !== undefined) body.whatWasDone = o.whatWasDone;
  if (o.selfCertReason !== undefined) body.selfCertReason = o.selfCertReason;
  if (o.assetFailures !== undefined && o.assetFailures.length > 0) body.assetFailures = o.assetFailures;
  return baseOp('closeout', 'POST', `/api/v1/work-orders/${wo}/closeout`, wo, body, o.occurredAt);
}

/**
 * W5b (PLT-53-R8-AC4, K8-102): POST /scheduling/inspections/preuse/{cycleId}/submit - SubmitPreuseCheck(Results, ClientTime,
 * DeviceId, OccurredAt, LateReason). occurredAt = when the operator says the check was DONE; the late reason is the
 * operator's own words (only when late) - the server decides the late flag against its margin (M209).
 */
// Run 12 review fix cluster K (fixitems_r5c 1-2): `recordKey` lets a resubmit after a rejection queue apart from the rejected op (the queue's
// per-record FIFO would otherwise hold it behind that op forever); the rejected op stays on the device as rejected and is never re-sent.
export function buildPreuseSubmitOp(cycleId: string, o: { results: { stepId: string; label?: string; result: string }[]; occurredAt: string; lateReason?: string; recordKey?: string }): NewOp {
  const body: Record<string, unknown> = {
    results: o.results.map(r => ({ stepId: r.stepId, label: r.label ?? null, result: r.result, note: null })),
    clientTime: new Date().toISOString(),
    occurredAt: o.occurredAt,
  };
  // W6-F (K8-108): the OfflineLate default like every other occurredAt builder - saved inside the margin, sent after it,
  // it is still accepted on its FIRST send (the server drops the reason when the check is not late, M209)
  body.lateReason = o.lateReason !== undefined && o.lateReason.length > 0 ? o.lateReason : OfflineLate;
  return baseOp('preuse_submit', 'POST', `/api/v1/scheduling/inspections/preuse/${cycleId}/submit`, o.recordKey ?? cycleId, body, o.occurredAt);
}

/** PUT /inventory/counts/{id}/lines/{lineId} - CountLineBody(CountedQuantity). One op per counted line; a fresh UUIDv7 op id
 *  (ReconcileRequest.OpIds is a Guid list - a composite id cannot bind, C6). PUT is idempotent on the LINE resource, so a
 *  re-count under a new id simply overwrites the counted quantity server-side; it never doubles. */
export function buildCountLineOp(countId: string, lineId: string, countedQuantity: number): NewOp {
  const occurredAt = new Date().toISOString();
  return baseOp('other', 'PUT', `/api/v1/inventory/counts/${countId}/lines/${lineId}`, countId, { countedQuantity }, occurredAt);
}

export function buildPartIssueOp(wo: string, partLine: string, qty: number, bin: string, o: { operationId?: string }): NewOp {
  if (o.operationId === undefined || o.operationId.length === 0) {
    throw new Error('A part issue needs its operation id: the route replays by it and a scan tap must never double-issue.');
  }

  const occurredAt = new Date().toISOString();
  const op = baseOp('stock_issue', 'POST', `/api/v1/work-orders/${wo}/part-lines/${partLine}/issue`, wo,
    { quantity: qty, binId: bin }, occurredAt);
  return { ...op, opId: o.operationId };
}

/** POST /requests - CreateRequest(Id, SiteId, LocationId, AssetId, Description, SuggestedUrgency, SafetyConcern, ...).
 *  SiteId is REQUIRED by the server; the offline screen takes it (and the asset's Guid) from the downloaded record. */
export function buildRequestOp(draft: { description: string; siteId: string; assetId?: string; locationId?: string; suggestedUrgency?: string; safetyConcern?: boolean; id?: string }): NewOp & { provisionalCode: string } {
  const id = draft.id ?? uuidV7(); // W3b: the form may hold its client id from the start (its photos wait behind it)
  const code = provisionalCode(Math.random);
  const occurredAt = new Date().toISOString();
  const op = baseOp(draft.safetyConcern === true ? 'request_safety' : 'request', 'POST', '/api/v1/requests', id, {
    id, siteId: draft.siteId, locationId: draft.locationId, assetId: draft.assetId,
    description: draft.description, suggestedUrgency: draft.suggestedUrgency, safetyConcern: draft.safetyConcern === true,
  }, occurredAt);
  return { ...op, opId: id, provisionalCode: code };
}

/** POST /work-orders - CreateWorkOrder: a work order needs its type, priority and location (the SITE comes from the
 *  location, so CreateWorkOrder has no siteId member - R3-review note). Owed/unwired this round (K8-39); kept to the real
 *  contract so the download-plumbing round can call it without a latent field mismatch. */
export function buildWorkOrderOp(draft: { title: string; locationId: string; typeId: string; priorityId: string; assetIds?: string[] }): NewOp & { provisionalCode: string } {
  const id = uuidV7();
  const code = provisionalCode(Math.random);
  const occurredAt = new Date().toISOString();
  const op = baseOp('work_order', 'POST', '/api/v1/work-orders', id, {
    id, title: draft.title, locationId: draft.locationId,
    typeId: draft.typeId, priorityId: draft.priorityId, assetIds: draft.assetIds,
  }, occurredAt);
  return { ...op, opId: id, provisionalCode: code };
}
