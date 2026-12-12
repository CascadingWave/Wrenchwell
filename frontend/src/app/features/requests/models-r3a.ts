import { ApiError } from '../../core/api';
import { RequestDetail } from './models-r2b';

/**
 * Run 3 R3a request models (R3a contract F39-F45, "API additions"). Members the contract leaves open are read
 * defensively (allowedActions or actions; convertedWorkOrderId or workOrder.id), as QA's assumptions A1-A6 list them.
 */

/** The action route names of POST /requests/{id}/{action} (spec 16). */
export type RequestAction =
  | 'start-review' | 'ask' | 'decline' | 'propose-decline' | 'confirm-decline' | 'reject-decline' | 'merge' | 'unmerge' | 'spam' | 'restore'
  | 'withdraw' | 'reopen' | 'ack-safety' | 'unflag-safety' | 'release' | 'discard' | 'convert' | 'comments';

/** One comment of a request (F39; requester-visible ones only for a caller without requests.triage). */
export interface RequestComment {
  id: string;
  body: string;
  visibility: 'internal' | 'requester' | string;
  authorKind?: 'user' | 'contact' | string;
  authorName?: string | null;
  author?: string | null;
  postedAt: string;
  mine?: boolean;
}

export interface LinkedWorkOrder {
  id: string;
  number?: string | null;
  status?: string | null;
  statusLabel?: string | null;
}

/** GET /requests/{id} with the R3a members. */
export interface RequestDetailR3 extends RequestDetail {
  locationId?: string | null;
  siteId?: string | null;
  assetId?: string | null;
  comments?: RequestComment[] | null;
  allowedActions?: string[] | null;
  actions?: string[] | null;
  convertedWorkOrderId?: string | null;
  /** Run 12 R6 (SAF-67, F1006): the incident of a request converted to one, named only to a staff reader who sees it. */
  convertedIncidentId?: string | null;
  /** Run 13 R2 (FLT-34, FL11): a defect report request (defectReport, its group) and the pack record it was converted to (converted_to_record). */
  defectReport?: boolean | null;
  defectGroupCode?: string | null;
  convertedRecordId?: string | null;
  convertedPackRecordId?: string | null;
  workOrder?: LinkedWorkOrder | null;
  safetyAcknowledged?: boolean | null;
  safetyAcknowledgedAt?: string | null;
  safetyAcknowledgedByName?: string | null;
  /** The decline reason's label and the message to the requester (RequestView DeclineReason, DeclineReasonText). */
  declineReason?: string | null;
  declineReasonText?: string | null;
  /** R3a extra fields (RequestTriageInfo). */
  triage?: {
    duplicateOfRequestId?: string | null;
    duplicateOfWorkOrderId?: string | null;
    declineProposedBy?: string | null;
    safetyAcknowledgedAt?: string | null;
    safetyAcknowledgedByName?: string | null;
    safetyEscalatedLevel?: number | null;
    needsInfoSince?: string | null;
  } | null;
  mergedInto?: { kind: string; id: string; reference?: string | null; number?: string | null; referenceCode?: string | null } | null;
  mergedIntoReference?: string | null;
  requesterUserId?: string | null;
}

/** GET /requests/{id}/duplicates (F42): open requests and work orders that look alike, in the caller's scope. */
export interface DuplicateItem {
  kind: 'request' | 'work_order' | string;
  id: string;
  /** The request reference code or the work order number (DuplicateSuggestion.Reference). */
  reference?: string | null;
  referenceCode?: string | null;
  number?: string | null;
  title?: string | null;
  description?: string | null;
  summary?: string | null;
  status?: string | null;
  statusLabel?: string | null;
  score?: number | null;
}

/** A decline reason (config list "Request decline reason"). */
export interface DeclineReason {
  valueId?: string;
  id?: string;
  code?: string;
  label: string;
}

export function reasonIdOf(r: DeclineReason): string {
  return r.valueId ?? r.id ?? '';
}

/** The actions the caller may take now (server list, A2); null when the server sends none. */
export function allowedOf(v: RequestDetailR3 | null | undefined): Set<string> | null {
  const list = v?.allowedActions ?? v?.actions;
  return Array.isArray(list) ? new Set(list) : null;
}

/** Status codes in which a request is still open (spec 4.4). */
export const OPEN_STATUSES = ['awaiting_confirmation', 'held', 'new', 'in_review', 'needs_information', 'pending_second_review'];

/**
 * The actions offered when the server sends no allowedActions: derived from the status and the caller's permissions
 * (the server checks every one again; this only decides which buttons to show).
 */
export function derivedActions(v: RequestDetailR3, can: (p: string) => boolean): Set<string> {
  const out = new Set<string>();
  const triage = can('requests.triage');
  const admin = can('requests.administer');
  const spam = can('requests.spam') || admin;
  const s = v.status;
  if (s === 'held') {
    if (triage || admin) out.add('release').add('discard');
    if (spam) out.add('spam');
  }
  if (triage && ['new', 'in_review', 'needs_information'].includes(s)) {
    if (s === 'new') out.add('start-review');
    if (s !== 'needs_information') out.add('ask');
    out.add('convert').add(v.safetyFlag ? 'propose-decline' : 'decline').add('merge');
    if (spam && !v.safetyFlag) out.add('spam');
  }
  if (triage && s === 'pending_second_review') out.add('confirm-decline').add('reject-decline');
  if (triage && s === 'duplicate') out.add('unmerge');
  if (triage && s === 'declined') out.add('reopen');
  if (admin && s === 'spam') out.add('restore');
  if (triage && v.safetyFlag && !ackedAt(v) && OPEN_STATUSES.includes(s)) out.add('ack-safety');
  if (triage && v.safetyFlag && OPEN_STATUSES.includes(s)) out.add('unflag-safety');
  if (triage) out.add('comments');
  return out;
}

/** When the safety concern was acknowledged (RequestTriageInfo), if it was. */
export function ackedAt(v: RequestDetailR3 | null | undefined): string | null {
  return v?.triage?.safetyAcknowledgedAt ?? v?.safetyAcknowledgedAt ?? null;
}

/** The order made from this request (converted), if any. */
export function workOrderOf(v: RequestDetailR3 | null | undefined): LinkedWorkOrder | null {
  if (!v) return null;
  if (v.workOrder?.id) return v.workOrder;
  return v.convertedWorkOrderId ? { id: v.convertedWorkOrderId } : null;
}

/** A problem code of a refusal (problem.type ".../already_converted", body.code, or problem.title). */
export function codeOfProblem(x: unknown): string {
  if (!(x instanceof ApiError)) return '';
  const body = (x.body ?? {}) as { code?: unknown; error?: unknown };
  if (typeof body.code === 'string') return body.code;
  if (typeof body.error === 'string') return body.error;
  const t = x.problem?.type ?? '';
  const tail = t.split('/').pop() ?? '';
  return tail || (x.problem?.title ?? '');
}

/** The work order id a 409 already_converted names (A4: "workOrderId" or "workOrder.id"). */
export function workOrderIdOfProblem(x: unknown): { id: string; number: string | null } | null {
  if (!(x instanceof ApiError)) return null;
  const b = (x.body ?? {}) as { workOrderId?: unknown; workOrderNumber?: unknown; workOrder?: { id?: unknown; number?: unknown } };
  const id = typeof b.workOrderId === 'string' ? b.workOrderId : typeof b.workOrder?.id === 'string' ? b.workOrder.id : null;
  if (!id) return null;
  const number = typeof b.workOrderNumber === 'string' ? b.workOrderNumber : typeof b.workOrder?.number === 'string' ? b.workOrder.number : null;
  return { id, number };
}

/** The work order id of a conversion answer (the order view "id", or {workOrderId} / {workOrder:{id}}). */
export function workOrderIdOfAnswer(o: { id?: string; workOrderId?: string; workOrder?: { id?: string; number?: string }; number?: string } | null): { id: string; number: string | null } | null {
  if (!o) return null;
  if (o.workOrderId) return { id: o.workOrderId, number: o.workOrder?.number ?? o.number ?? null };
  if (o.workOrder?.id) return { id: o.workOrder.id, number: o.workOrder.number ?? null };
  return o.id ? { id: o.id, number: o.number ?? null } : null;
}

/** Plain-text comment limits (F39: body 1..4000). */
export const COMMENT_MAX = 4000;
/** Reason text limit of the reason dialogs (the work order reasons use the same ceiling). */
export const REASON_MAX = 1000;
