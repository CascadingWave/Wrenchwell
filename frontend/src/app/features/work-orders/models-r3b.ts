import { fmt } from '../../core/i18n';
import { wo3 } from '../../core/strings/work-orders-r3b';

// ---------- API shapes of Run 3 R3b (WOM-09, WOM-11, WOM-34; contract F47-F51; QA assumptions B1-B12 in R3bQa.cs) ----------

/** B12: an active assignment of the order view ("assignees"): a person or a team. */
export interface WorkOrderAssignee {
  assignmentId: string;
  kind: 'person' | 'team' | string;
  userId?: string | null;
  teamId?: string | null;
  name: string;
  inactive?: boolean;
  warningCodes?: string[] | null;
}

/** The order's current approval round (F49), when the server sends one with the view. */
export interface WorkOrderApprovalState {
  state: string;
  round?: number | null;
  dueBy?: string | null;
}

/** IQualificationCheck's QualificationWarning (status expired | expiring | missing). */
export interface QualificationWarning {
  userId: string;
  qualificationId?: string | null;
  typeName: string;
  status: string;
  expiresOn?: string | null;
  message?: string | null;
}

/** B1: the answer of POST /work-orders/{id}/assignments. */
export interface AssignResult {
  assignments?: { id?: string; assignmentId?: string; userId?: string | null; teamId?: string | null; name?: string | null }[] | null;
  refused?: { userId?: string | null; teamId?: string | null; code?: string | null; message?: string | null }[] | null;
  warnings?: QualificationWarning[] | null;
}

/** B8: a row of GET /work-orders/approvals?tab=. Names are read tolerantly (workOrderId or id). */
export interface ApprovalQueueItem {
  id?: string;
  workOrderId?: string;
  approvalId?: string | null;
  number: string;
  title: string;
  typeLabel?: string | null;
  requestedByName?: string | null;
  createdByName?: string | null;
  requestedBy?: string | null;
  createdBy?: string | null;
  requestedByUserId?: string | null;
  createdByUserId?: string | null;
  reason?: string | null;
  why?: string | null;
  state?: string | null;
  round?: number | null;
  thresholdSnapshot?: number | null;
  estimateSnapshot?: number | null;
  /** The server's snapshots (omitted without work_orders.view_costs). */
  thresholdUsd?: number | null;
  estimateUsd?: number | null;
  emergency?: boolean | null;
  rowVersion?: number | null;
  estimatedCost?: number | null;
  requestedAt?: string | null;
  dueBy?: string | null;
  safetyFlag?: boolean | null;
  ownOrder?: boolean | null;
  canDecide?: boolean | null;
}

export type ApprovalTab = 'pending' | 'lapsed';

/** People and teams offered by the assign page (GET /users and /teams, active only). */
export interface Candidate {
  id: string;
  name: string;
  /** Run 14 R6 (REF-59): the certification on record (additive on the people reads; never a number). */
  certification?: { state?: string | null; types?: string[] | null; asOf?: string | null } | null;
}

// ---------- helpers ----------

/** The order id of a queue row. */
export function approvalOrderId(r: ApprovalQueueItem): string {
  return r.workOrderId ?? r.id ?? '';
}

/** "4,200.00" (two decimals, grouped); dash when none. */
export function money(n: number | null | undefined): string {
  if (n === null || n === undefined || Number.isNaN(Number(n))) return '-';
  return Number(n).toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 });
}

/** The estimate a row shows: the snapshot taken when approval was asked, else the order's estimate. */
export function rowEstimate(r: ApprovalQueueItem): number | null {
  return r.estimateUsd ?? r.estimateSnapshot ?? r.estimatedCost ?? null;
}

/** The requester's name of a queue row. */
export function requesterName(r: ApprovalQueueItem): string {
  return r.requestedByName ?? r.createdByName ?? r.requestedBy ?? r.createdBy ?? '-';
}

/** Why the row needs approval: the server's words when given, else from the snapshots (never re-deciding the threshold). */
export function whyText(r: ApprovalQueueItem): string {
  const a = wo3.approvals;
  if (r.why || r.reason) return (r.why ?? r.reason)!;
  if (r.state === 'exempt_pending' || r.state === 'exempt_lapsed') return a.whyAfterFact;
  if ((r.round ?? 1) > 1) return a.whyReapproval;
  const threshold = r.thresholdUsd ?? r.thresholdSnapshot ?? null;
  const estimate = rowEstimate(r);
  if (threshold !== null && estimate !== null && estimate >= threshold) return fmt(a.whyCost, { threshold: money(threshold) });
  return r.typeLabel ? fmt(a.whyType, { type: r.typeLabel }) : a.whyTypeRequired;
}

/** "3 hours", "1 day" since the request. */
export function waitingText(iso: string | null | undefined, now = Date.now()): string {
  const a = wo3.approvals;
  const ms = iso ? Date.parse(iso) : NaN;
  if (Number.isNaN(ms)) return '-';
  const min = Math.max(0, Math.floor((now - ms) / 60000));
  if (min < 60) return fmt(a.minutes, { n: min });
  const h = Math.floor(min / 60);
  if (h < 24) return h === 1 ? a.hour : fmt(a.hours, { n: h });
  const d = Math.floor(h / 24);
  return d === 1 ? a.day : fmt(a.days, { n: d });
}

/** One warning line: "Toni Tech: Refrigerant handling expired on 2026-10-01". */
export function warningText(w: QualificationWarning, name: string): string {
  const s = wo3.assign;
  const v = { name, type: w.typeName, date: w.expiresOn ?? '' };
  switch (w.status) {
    case 'expired': return fmt(w.expiresOn ? s.warnExpired : s.warnExpiredNoDate, v);
    case 'expiring': return fmt(w.expiresOn ? s.warnExpiring : s.warnOther, v);
    case 'missing': return fmt(s.warnMissing, v);
    default: return w.message ? `${name}: ${w.message}` : fmt(s.warnOther, v);
  }
}

/** The warnings of an answer: {warnings: [...]} or a bare array. */
export function warningsOf(body: unknown): QualificationWarning[] {
  if (Array.isArray(body)) return body as QualificationWarning[];
  const w = (body as { warnings?: unknown } | null)?.warnings;
  return Array.isArray(w) ? (w as QualificationWarning[]) : [];
}

/** The rows of a list answer: {items: [...]} or a bare array. */
export function itemsOf<T>(body: unknown): T[] {
  if (Array.isArray(body)) return body as T[];
  const items = (body as { items?: unknown } | null)?.items;
  return Array.isArray(items) ? (items as T[]) : [];
}

/** The statuses an order can be assigned or picked in (F47: the unassigned queue holds approved, planned and scheduled). */
/** Statuses in which the assignee can no longer change (the server repeats the rule). */
export const UNASSIGNABLE_STATUSES = ['completed', 'closed', 'cancelled', 'declined'];
export const PICKABLE_STATUSES = ['approved', 'planned', 'scheduled'];
