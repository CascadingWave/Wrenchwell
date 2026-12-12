import { fmt } from '../../core/i18n';
import { w6b } from '../../core/strings/work-orders-r6b';

// ---------- Run 3 R6b (contract F105-F112, rulings F115-F117): after the seal. API shapes: backend tests Run3/R6bQa.cs H1-H13 ----------

export const ADDENDUM_LABEL = w6b.addendumLabel;
export const COMMENT_LABEL = w6b.commentLabel;
export const COMMENTS_AFTER_CLOSING = w6b.commentsAfterClosing;
export const ADDENDA_HEADING = w6b.addendaHeading;
export const REGULATED_ADDENDA_ONLY = w6b.regulatedOnly;
export const RETENTION_HELD = w6b.retentionHeld;
export const RETENTION_KEPT = w6b.retentionKept;
export const NOT_SENT = w6b.notSent;
export const NOT_CREATED = w6b.notCreated;

/** What an addendum corrects (Closeout spec 4). */
export const TARGET_KINDS = ['field', 'time_entry', 'step', 'attachment', 'cost', 'other'] as const;
export type TargetKind = (typeof TARGET_KINDS)[number];

/** The order view's JSON names an addendum of kind field may name (H2), in the order the form offers them. */
export const ADDENDUM_FIELDS = ['title', 'description', 'dueDate', 'priority', 'estimatedHours', 'location'] as const;

function blankToNull(v: string | null | undefined): string | null {
  const t = (v ?? '').trim();
  return t ? t : null;
}

// ---------- views (read defensively: optional fields may be absent on an older answer) ----------

export interface AddendumAttachment {
  id?: string | null;
  fileId?: string | null;
  fileName?: string | null;
  label?: string | null;
}

/** H1: one addendum. */
export interface AddendumView {
  id: string;
  seq: number;
  reason: string;
  targetKind?: string | null;
  targetId?: string | null;
  fieldName?: string | null;
  oldValue?: string | null;
  newValue?: string | null;
  body?: string | null;
  costImpactNote?: string | null;
  correctionRequestId?: string | null;
  createdBy?: string | null;
  createdByName?: string | null;
  occurredAt?: string | null;
  recordedAt?: string | null;
  signatureId?: string | null;
  attachments?: AddendumAttachment[] | null;
  /** CSE-11 (F153): the server withheld the old and new values (a cost, without view_costs). */
  valuesHidden?: boolean | null;
}

/** H5 / F115: one correction request with the requested and the original value. */
export interface CorrectionRequestView {
  id: string;
  status: string;
  targetKind?: string | null;
  targetId?: string | null;
  reason: string;
  requestedValue?: string | null;
  originalValue?: string | null;
  requestedBy?: string | null;
  requestedByName?: string | null;
  recordedAt?: string | null;
  createdAt?: string | null;
  addendumId?: string | null;
  declineReason?: string | null;
  decidedByName?: string | null;
  /** CSE-11 (F153): the server withheld the original and requested values (a cost, without view_costs). */
  valuesHidden?: boolean | null;
}

/** H9: the retention banner. */
export interface RetentionView {
  recordType?: string | null;
  recordTypeName?: string | null;
  retentionPeriod?: string | null;
  status?: string | null;
  legalHold?: boolean | null;
  label?: string | null;
}

/** H10: one labour rate version. */
export interface LaborRateVersion {
  id?: string | null;
  roleId: string;
  roleName?: string | null;
  ratePerHourUsd: number;
  effectiveFrom: string;
}

/** H8: a follow-up (the child order view or a list row). */
export interface FollowUpItem {
  id: string;
  number?: string | null;
  title?: string | null;
  status?: string | null;
  statusLabel?: string | null;
  source?: string | null;
}

/**
 * The after-the-seal fields of the order view (F108; read defensively, the R6b backend adds them): when it was last closed, whether it
 * was sealed regulated, the organization's reopen window (closeout.reopen_window_days) and the follow-up link (H8).
 */
export interface SealedFields {
  lastClosedAt?: string | null;
  firstClosedAt?: string | null;
  sealedRegulated?: boolean | null;
  reopenWindowDays?: number | null;
  reopenCount?: number | null;
  parentWorkOrderId?: string | null;
  parentWorkOrderNumber?: string | null;
  /** The server's reopen state of a Closed order (ReopenStateView). */
  reopen?: ServerReopenState | null;
}

export interface ServerReopenState {
  allowed?: boolean | null;
  code?: string | null;
  reason?: string | null;
  lastAllowedDate?: string | null;
  daysLeft?: number | null;
  windowDays?: number | null;
  mayReopen?: boolean | null;
}

// ---------- labels ----------

/** "Addendum 2 by Sam Supervisor on 2026-10-23. Reason: wrong part. Correction: B-88 (was B-80)." - nothing for absent parts. */
export function addendumLine(a: {
  seq: number; createdByName?: string | null; recordedAt?: string | null; occurredAt?: string | null; reason: string; fieldName?: string | null; oldValue?: string | null;
  newValue?: string | null; body?: string | null; valuesHidden?: boolean | null;
}): string {
  const date = (a.recordedAt ?? a.occurredAt ?? '').slice(0, 10);
  const who = (a.createdByName ?? '').trim();
  const parts = [`${fmt(w6b.line.head, { seq: a.seq })}${who ? fmt(w6b.line.by, { who }) : ''}${date ? fmt(w6b.line.on, { date }) : ''}.`];
  if ((a.reason ?? '').trim()) parts.push(fmt(w6b.line.reason, { reason: a.reason.trim() }));
  const nv = (a.newValue ?? '').trim();
  const ov = (a.oldValue ?? '').trim();
  const body = (a.body ?? '').trim();
  if (a.valuesHidden) {
    // CSE-11 (F153): the server decided; never "Correction: (blank)". F166: the body the server still sends is shown too
    parts.push(w6b.line.hidden);
    if (body) parts.push(body);
    return parts.join(' ');
  }
  if (nv) parts.push(fmt(w6b.line.change, { value: ov ? fmt(w6b.line.was, { value: nv, old: ov }) : nv }));
  else if (body) parts.push(fmt(w6b.line.change, { value: body }));
  if (nv && body) parts.push(body);
  return parts.join(' ');
}

export function targetKindText(kind: string | null | undefined): string {
  return kind ? (w6b.targetKinds[kind] ?? kind) : '';
}

/** RETENTION_HELD when held or under a legal hold, RETENTION_KEPT otherwise; '' before it loads. */
export function retentionLabel(r: { status?: string | null; legalHold?: boolean | null } | null | undefined): string {
  if (!r) return '';
  return r.status === 'held' || r.legalHold === true ? RETENTION_HELD : RETENTION_KEPT;
}

// ---------- request bodies ----------

export interface AddendumForm {
  reason: string;
  targetKind: string;
  targetId: string | null;
  fieldName: string;
  newValue: string;
  body: string;
  costImpactNote: string;
}

/** POST /work-orders/{id}/addenda (H1): trimmed, blank text null, never an oldValue (the server reads it from the record). */
export function addendumBody(form: AddendumForm, correctionRequestId: string | null = null) {
  return {
    reason: form.reason.trim(), targetKind: form.targetKind, targetId: form.targetId || null, fieldName: blankToNull(form.fieldName), newValue: blankToNull(form.newValue),
    body: blankToNull(form.body), costImpactNote: blankToNull(form.costImpactNote), correctionRequestId: correctionRequestId ?? null, signature: null as Record<string, unknown> | null,
  };
}

/** POST /work-orders/{id}/correction-requests (H5). */
export function correctionBody(targetKind: string, targetId: string | null, reason: string, requestedValue: string | null) {
  return { targetKind, targetId: targetId || null, reason: reason.trim(), requestedValue: blankToNull(requestedValue) };
}

/** F107: one Ask for a fix, routed by the order's status. */
export function askFixRoute(orderStatus: string): 'correction_request' | 'time_correction' {
  return orderStatus === 'closed' ? 'correction_request' : 'time_correction';
}

export function reopenBody(reason: string, rowVersion: number) {
  return { reason: reason.trim(), rowVersion };
}

export function followUpBody(clientId: string, title: string, description: string, priorityId: string | null) {
  return { clientId, title: blankToNull(title), description: blankToNull(description), priorityId: priorityId || null };
}

/** POST /admin/labor-rates (H10): a blank or unreadable rate is null, never 0. */
export function laborRateBody(roleId: string, rate: string, effectiveFrom: string) {
  const t = (rate ?? '').trim().replace(',', '.');
  const n = t && /^\d+(\.\d+)?$/.test(t) ? Number(t) : NaN;
  return { roleId, ratePerHourUsd: Number.isFinite(n) ? n : null, effectiveFrom };
}

/** The newest version of the role in force on the date (effectiveFrom <= on, yyyy-MM-dd); null when none (never 0). */
export function rateInForce(versions: readonly { roleId: string; ratePerHourUsd: number; effectiveFrom: string }[], roleId: string, on: string): number | null {
  let best: { ratePerHourUsd: number; effectiveFrom: string } | null = null;
  for (const v of versions) {
    if (v.roleId !== roleId || v.effectiveFrom.slice(0, 10) > on) continue;
    if (!best || v.effectiveFrom > best.effectiveFrom) best = v;
  }
  return best ? best.ratePerHourUsd : null;
}

// ---------- reopen (F108, SL5) ----------

export type ReopenMode = 'not_closed' | 'regulated' | 'expired' | 'denied' | 'allowed';

const DAY_MS = 86_400_000;

/**
 * What the reopen action may do now: not_closed, regulated (addenda only), denied (no work_orders.reopen), expired (past
 * lastClosedAt + the window; inclusive), allowed (whole days left, never below 0). The window is the organization's setting, never a
 * number of our own; with no close time the server decides (allowed, no date).
 */
export function reopenState(v: { status: string; sealedRegulated?: boolean | null; lastClosedAt?: string | null; reopenWindowDays: number; mayReopen?: boolean | null }, now: Date):
  { mode: ReopenMode; daysLeft: number; lastAllowed: string | null; reason: string | null } {
  if (v.status !== 'closed') return { mode: 'not_closed', daysLeft: 0, lastAllowed: null, reason: null };
  if (v.sealedRegulated === true) return { mode: 'regulated', daysLeft: 0, lastAllowed: null, reason: REGULATED_ADDENDA_ONLY };
  const closed = v.lastClosedAt ? Date.parse(v.lastClosedAt) : NaN;
  const windowOk = Number.isFinite(v.reopenWindowDays) && v.reopenWindowDays > 0;
  const deadline = Number.isFinite(closed) && windowOk ? closed + v.reopenWindowDays * DAY_MS : NaN;
  const lastAllowed = Number.isFinite(deadline) ? new Date(deadline).toISOString().slice(0, 10) : null;
  if (v.mayReopen === false) return { mode: 'denied', daysLeft: 0, lastAllowed, reason: null };
  if (!Number.isFinite(deadline)) return { mode: 'allowed', daysLeft: 0, lastAllowed: null, reason: null };
  const left = deadline - now.getTime();
  if (left < 0) return { mode: 'expired', daysLeft: 0, lastAllowed, reason: null };
  return { mode: 'allowed', daysLeft: Math.max(0, Math.floor(left / DAY_MS)), lastAllowed, reason: null };
}

/** "Reopen is allowed until 2026-10-28 (5 days left)." in the words of the screen. */
export function windowText(daysLeft: number, lastAllowed: string | null, t: { allowed: string; allowedOne: string; allowedLast: string }): string {
  if (!lastAllowed) return '';
  if (daysLeft <= 0) return fmt(t.allowedLast, { date: lastAllowed });
  if (daysLeft === 1) return fmt(t.allowedOne, { date: lastAllowed });
  return fmt(t.allowed, { date: lastAllowed, days: daysLeft });
}

/** The after-the-seal fields of an order view, whatever else it carries. */
export function sealedOf(v: unknown): Required<SealedFields> {
  const b = (v ?? {}) as Record<string, unknown>;
  const str = (k: string) => (typeof b[k] === 'string' ? (b[k] as string) : null);
  const ro = b['reopen'] && typeof b['reopen'] === 'object' ? (b['reopen'] as ServerReopenState) : null;
  const days = typeof b['reopenWindowDays'] === 'number' ? b['reopenWindowDays'] : ro?.windowDays;
  const regulated = typeof b['sealedRegulated'] === 'boolean' ? (b['sealedRegulated'] as boolean) : ro?.code === 'wo_sealed_regulated' ? true : null;
  return {
    lastClosedAt: str('lastClosedAt'), firstClosedAt: str('firstClosedAt'),
    sealedRegulated: regulated,
    reopenWindowDays: typeof days === 'number' ? days : null, reopenCount: typeof b['reopenCount'] === 'number' ? (b['reopenCount'] as number) : null,
    parentWorkOrderId: str('parentWorkOrderId'), parentWorkOrderNumber: str('parentWorkOrderNumber'), reopen: ro,
  };
}

/** The level or the type makes a sealed record regulated (fallback when the view does not carry sealedRegulated). */
export function regulatedFallback(closeoutLevel: string | null | undefined, typeRegulated: boolean | null | undefined): boolean {
  return closeoutLevel === 'regulated_inspection' || typeRegulated === true;
}

/** The reopen inputs of an order: sealed regulated, the window (days) and the last close (F108). */
export interface ReopenContext {
  regulated: boolean;
  windowDays: number | null;
  lastClosedAt: string | null;
  /** The server's own verdict when the view carries it (an order with no close time is outside any window). */
  server: ServerReopenState | null;
}

/** The screen's reopen state, with the server's window refusal taking precedence when it gave one. */
export function reopenNow(status: string, x: ReopenContext | null, mayReopen: boolean, now: Date) {
  const st = reopenState({ status, sealedRegulated: x?.regulated ?? null, lastClosedAt: x?.lastClosedAt ?? null, reopenWindowDays: x?.windowDays ?? NaN, mayReopen }, now);
  if (st.mode === 'allowed' && x?.server?.allowed === false && x.server.code === 'wo_reopen_window') {
    return { mode: 'expired' as const, daysLeft: 0, lastAllowed: x.server.lastAllowedDate ?? st.lastAllowed, reason: x.server.reason ?? null };
  }
  return st;
}

/**
 * Reads what the reopen action needs, from the order view first (the R6b fields) and, where the view does not carry a field, from the
 * type settings (regulated type or level), the organization's closeout settings (administrators only) and the order's history (the
 * newest close). A read that fails leaves the field unknown: the server then decides when Reopen is pressed.
 */
export async function reopenContext(api: { get<T>(path: string): Promise<T> }, v: { id: string; typeId: string; closeoutLevel: string } & object,
  canAdminister: boolean): Promise<ReopenContext> {
  const s = sealedOf(v);
  let regulated = s.sealedRegulated;
  if (regulated === null) {
    const types = await api.get<unknown>('/work-orders/settings/types').catch(() => null);
    const list = (Array.isArray(types) ? types : ((types as { items?: unknown[] } | null)?.items ?? [])) as { valueId?: string; regulated?: boolean }[];
    regulated = regulatedFallback(v.closeoutLevel, list.find((t) => t.valueId === v.typeId)?.regulated ?? null);
  }
  let windowDays = s.reopenWindowDays;
  if (windowDays === null && canAdminister) {
    const cs = await api.get<{ reopenWindowDays?: number | null }>('/work-orders/settings/closeout').catch(() => null);
    windowDays = typeof cs?.reopenWindowDays === 'number' ? cs.reopenWindowDays : null;
  }
  let lastClosedAt = s.lastClosedAt;
  if (!lastClosedAt) {
    const h = await api.get<{ transition: string; occurredAt: string }[]>(`/work-orders/${v.id}/history`).catch(() => null);
    const closes = (Array.isArray(h) ? h : []).filter((x) => x.transition === 'close').map((x) => x.occurredAt).sort();
    lastClosedAt = closes.length ? closes[closes.length - 1] : null;
  }
  return { regulated, windowDays, lastClosedAt, server: s.reopen };
}
