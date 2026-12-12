import { ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { wo } from '../../core/strings/work-orders';
import { TrackerStep, TrackerState } from '../../shell/wizard/status-tracker';
import { Tone } from '../../shell/table/status-badge';
import { localInZone, zonedToMs } from '../assets/models';
import type { WorkOrderApprovalState, WorkOrderAssignee } from './models-r3b';

// ---------- API shapes (camelCase JSON of Wrenchwell.Modules.Work.Contracts/WorkOrderContracts.cs) ----------

export interface WorkOrderAssetLine {
  lineId: string;
  assetId: string;
  name: string;
  tag: string;
  shortCode: string;
  safetyCritical: boolean;
  /** Run 15 R5 (FDA-05): the live pack flags of the asset (read-only; absent from an older server). */
  packFlags?: { code: string; label: string }[] | null;
}

export interface WorkOrderView {
  /** Run 6 R4b (K330): the server's decision behind "Request packet"; absent from an older server = no shortcut. */
  canRequestPacket?: boolean;
  id: string;
  number: string;
  title: string;
  description: string | null;
  status: string;
  statusLabel: string;
  priorStatus: string | null;
  typeId: string;
  typeLabel: string;
  closeoutLevel: string;
  priorityId: string;
  priorityLabel: string;
  siteId: string;
  siteName: string;
  siteTimeZone: string;
  locationId: string;
  locationName: string;
  locationPath: string;
  assets: WorkOrderAssetLine[];
  safetyFlag: boolean;
  safetyFlagOverridden: boolean;
  safetyFlagOverrideReason: string | null;
  plannedWork: boolean;
  source: string;
  requestId: string | null;
  pmScheduleId: string | null;
  /** Run 4 R2: the PM origin of a generated order (number, name, cycle due date as a site-local date); null on a manual order. */
  pmScheduleNumber?: string | null;
  pmScheduleName?: string | null;
  pmCycleDueDate?: string | null;
  /** Gate 4 self-review CR-6: the PM cycle of a generated order (null for manual orders and PM follow-ups). */
  pmCycleId?: string | null;
  /** Run 4 R5 (K88): the PM's kind ("route" for a route order) and how many stop lines were skipped. */
  pmScheduleKind?: string | null;
  /** Run 4 R8 (WOM-61-AC1, spec 7.1): the project of the order (name shown to anyone who sees the order, R-J5; the link needs projects.view). */
  projectId?: string | null;
  projectCode?: string | null;
  projectName?: string | null;
  skippedStopCount?: number | null;
  generated: boolean;
  imported: boolean;
  kpiExcluded: boolean;
  dueDate: string | null;
  scheduledStart: string | null;
  scheduledEnd: string | null;
  estimatedHours: number | null;
  /** Omitted for a caller without work_orders.view_costs (spec 8). */
  estimatedCost?: number | null;
  contactUserId: string | null;
  contactUserName: string | null;
  requesterUserId: string | null;
  qrCode: string;
  createdAt: string;
  createdBy: string;
  createdByName: string;
  rowVersion: number;
  allowedTransitions: string[];
  /** R1b WOM-06: the response clock (absent on an older server answer: treated as none). */
  clock?: WorkOrderClock | null;
  /** R2b WOM-40: the stored custom field values (absent on an older server answer). */
  customFields?: WorkOrderCustomValue[] | null;
  /** R3b WOM-09 (B12): the active assignments (absent on an older server answer: treated as none). */
  assignees?: WorkOrderAssignee[] | null;
  /** R3b WOM-34 (F49): the current approval round, when the server sends it. */
  approval?: WorkOrderApprovalState | null;
  /** Run 16 R5 (FX16-45): the calibration this order does (its PM's kind and method, its instruments); null without inventory.view or a PM kind. */
  calibrationJob?: WorkOrderCalibrationJob | null;
}

/** Run 16 R5 (FX16-45): the calibration job of a work order. */
export interface WorkOrderCalibrationJob { kind: string; procedureText: string | null; instruments: { assetId: string; tag: string | null }[] }

/** R2b WOM-40: a stored custom field value; value is a string (text, choice, date yyyy-MM-dd), a number or a boolean. */
export interface WorkOrderCustomValue {
  definitionId: string;
  label: string;
  dataKind: string;
  fieldActive: boolean;
  value: string | number | boolean | null;
}

/** R2b WOM-40: an active work order custom field; requiredAt is what the chosen type requires (create, start, closeout) or null. */
export interface LookupCustomField {
  id: string;
  label: string;
  dataKind: 'text' | 'number' | 'date' | 'boolean' | 'choice' | string;
  choices: string[] | null;
  helpText: string | null;
  sortOrder: number;
  requiredAt: string | null;
}

/** R2b WOM-40: GET /work-orders/settings/custom-field-requirements rows. */
export interface CustomFieldRequirement {
  id?: string;
  definitionId: string;
  label?: string;
  dataKind?: string;
  typeId: string;
  typeLabel?: string;
  requiredAt: string;
  rowVersion?: number;
}

/** The response clock of an order (WorkOrderClockView). remainingMinutes never goes below 0; breached shows 0. */
export interface WorkOrderClock {
  state: string;
  startedAt: string | null;
  targetMinutes: number | null;
  remainingMinutes: number | null;
  breachedAt: string | null;
  basis: string | null;
  calendarFallback?: boolean;
  responseMetAt?: string | null;
}

/** A priority with its response-clock settings (GET /work-orders/settings/priorities). */
export interface WorkOrderPriorityView {
  valueId: string;
  code: string;
  label: string;
  active: boolean;
  rank: number;
  emergency: boolean;
  responseTargetMinutes: number | null;
  clockBasis: string;
  breachAction: string;
  inUse: boolean;
  rowVersion: number;
}

/** The fixed clock bases and breach actions (contract section 1). */
export const CLOCK_BASES = ['wall', 'business'] as const;
export const BREACH_ACTIONS = ['notify_supervisor', 'escalate'] as const;

/** GET /work-orders/lookups (R1b contract 9): active values and the caller's sites only. */
export interface WorkOrderLookups {
  types: { valueId: string; code: string; label: string; closeoutLevel: string | null }[];
  priorities: { valueId: string; code: string; label: string; rank: number; emergency: boolean }[];
  holdReasons: LookupValue[];
  cancelReasons: LookupValue[];
  declineReasons: LookupValue[];
  sites: { id: string; name: string }[];
  locations: { id: string; siteId: string; name: string; path: string }[];
  /** R2b WOM-40: active work order custom fields (requiredAt for the type asked with ?typeId=). */
  customFields?: LookupCustomField[] | null;
}

export interface LookupValue {
  valueId: string;
  code: string;
  label: string;
}

/** GET /work-orders/asset-search (R1b contract 9). */
export interface AssetSearchItem {
  id: string;
  name: string;
  tag: string;
  shortCode: string;
  safetyCritical: boolean;
}

export interface WorkOrderListItem {
  id: string;
  number: string;
  title: string;
  status: string;
  statusLabel: string;
  priorityId: string;
  priorityLabel: string;
  siteId: string;
  siteName: string;
  assetName: string | null;
  dueDate: string | null;
  safetyFlag: boolean;
  createdAt: string;
}

export interface WorkOrderPage {
  items: WorkOrderListItem[];
  total: number;
  page: number;
  pageSize: number;
}

export interface WorkOrderHistoryEntry {
  id: string;
  transition: string;
  fromStatus: string | null;
  toStatus: string;
  occurredAt: string;
  recordedAt: string;
  lateEntry: boolean;
  lateReason: string | null;
  actorId: string | null;
  actorName: string | null;
  reasonId: string | null;
  reasonCode: string | null;
  reasonLabel: string | null;
  reasonText: string | null;
}

export interface WorkOrderTypeView {
  valueId: string;
  code: string;
  label: string;
  active: boolean;
  closeoutLevel: string | null;
  verificationRequired: boolean;
  approvalRequired: boolean;
  plannedDefault: boolean;
  regulated: boolean;
  inUse: boolean;
  rowVersion: number;
}

export interface WorkOrderStatusView {
  status: string;
  label: string;
  hidden: boolean;
  neededBy: string | null;
  rowVersion: number;
}

export interface WorkOrderReasonView {
  valueId: string;
  kind: string;
  code: string;
  label: string;
  active: boolean;
  systemDefined: boolean;
}

export type ReasonKind = 'hold' | 'cancel' | 'decline';

/** A configuration list as GET /config/lists answers it (used for the priority list). */
export interface ConfigListView {
  id: string;
  kind: string;
  owningArea: string;
  name: string;
  values: { id: string; code: string; label: string; sortOrder: number; active: boolean }[];
}

// ---------- fixed codes (spec 6.1; closeout spec 5) ----------

/** The closeout levels: four fixed codes (a type picks one; the order snapshots it). */
export const CLOSEOUT_LEVELS = ['routine', 'breakdown', 'safety_critical', 'regulated_inspection'] as const;

/** Every status code, in the order of the life cycle. */
export const STATUS_CODES = ['draft', 'pending_approval', 'approved', 'planned', 'scheduled', 'in_progress', 'on_hold', 'completed', 'closed', 'cancelled', 'declined'] as const;

/** The order the transition buttons are drawn in (forward steps first, the danger step last). */
export const TRANSITION_ORDER = ['submit', 'approve', 'decline', 'plan', 'schedule', 'unschedule', 'start', 'hold', 'release', 'complete', 'return', 'close', 'reopen', 'cancel'] as const;

/** The transitions that ask for a reason from a list, and the list. */
export const REASON_TRANSITIONS: Record<string, ReasonKind> = { hold: 'hold', cancel: 'cancel', decline: 'decline' };

/** Free text of the reason "other" (and every reason text) is capped at 200 characters (contract section 4). */
export const REASON_TEXT_MAX = 200;
export const OTHER_REASON_CODE = 'other';

export interface TransitionButton {
  code: string;
  label: string;
  /** reason: a reason dialog; schedule: the scheduled start dialog; closeout: the closeout screen (R6a F103); none: taken at once. */
  dialog: 'reason' | 'schedule' | 'closeout' | 'none';
  danger: boolean;
}

/**
 * The transition buttons of a work order: ONLY the codes the server listed in allowedTransitions (the caller's own,
 * taken now), in a fixed order; codes this screen has no label for are not drawn. Nothing is derived from the status on
 * the client, so an illegal status is never offered.
 */
export function transitionButtons(allowed: readonly string[] | null | undefined): TransitionButton[] {
  const set = new Set(allowed ?? []);
  return TRANSITION_ORDER.filter((code) => set.has(code) && !!wo.action[code]).map((code) => ({
    code,
    label: wo.action[code],
    dialog: REASON_TRANSITIONS[code] ? 'reason' : code === 'schedule' ? 'schedule' : code === 'complete' ? 'closeout' : 'none',
    danger: code === 'cancel' || code === 'decline',
  }));
}

/**
 * Client check of a reason choice (the server repeats it): a reason is required; the reason "other" needs a text; any text
 * is at most 200 characters. Keys: reason, text.
 */
export function reasonErrors(reasonCode: string | null | undefined, text: string | null | undefined): Record<string, string> {
  const e: Record<string, string> = {};
  const t = (text ?? '').trim();
  if (!reasonCode) e['reason'] = wo.detail.reasonRequired;
  else if (reasonCode === OTHER_REASON_CODE && !t) e['text'] = wo.detail.otherRequired;
  if (t.length > REASON_TEXT_MAX) e['text'] = fmt(wo.common.tooLong, { max: REASON_TEXT_MAX });
  return e;
}

// ---------- labels and tones ----------

export function statusText(code: string, label?: string | null): string {
  return label || wo.status[code] || code;
}

export function levelText(code: string | null | undefined): string {
  return code ? (wo.level[code] ?? code) : wo.types.notSet;
}

export function transitionDoneText(code: string): string {
  return wo.done[code] ?? code;
}

export function statusTone(code: string): Tone {
  switch (code) {
    case 'in_progress': return 'info';
    case 'on_hold': case 'pending_approval': return 'warning';
    case 'completed': case 'closed': return 'success';
    case 'cancelled': case 'declined': return 'danger';
    default: return 'neutral';
  }
}

/**
 * The status tracker of a work order (UI Standard 10.8): Draft, Approved, Scheduled, In progress, Completed, Closed.
 * Pending approval, Planned and On hold show as state words on their step; Cancelled and Declined on the step where the
 * order stopped (from the history when known), with the later steps Not needed.
 */
export function workOrderTracker(status: string, priorStatus: string | null, stoppedFrom: string | null = null): TrackerStep[] {
  const d = wo.detail;
  const labels = [d.trackDraft, d.trackApproved, d.trackScheduled, d.trackInProgress, d.trackCompleted, d.trackClosed];
  const indexOf = (s: string | null): number => {
    switch (s) {
      case 'draft': return 0;
      case 'pending_approval': case 'approved': return 1;
      case 'planned': case 'scheduled': return 2;
      case 'in_progress': return 3;
      case 'completed': return 4;
      case 'closed': return 5;
      default: return -1;
    }
  };
  const fill = (at: number, here: TrackerState, word?: string): TrackerStep[] =>
    labels.map((label, i) => ({
      label,
      state: i < at ? 'done' : i === at ? here : here === 'cancelled' || here === 'rejected' ? 'skipped' : 'upcoming',
      ...(i === at && word ? { stateWord: word } : {}),
    }));
  switch (status) {
    case 'closed': return labels.map((label) => ({ label, state: 'done' as TrackerState }));
    case 'pending_approval': return fill(1, 'current', wo.status['pending_approval']);
    case 'planned': return fill(2, 'current', wo.status['planned']);
    case 'on_hold': return fill(Math.max(1, indexOf(priorStatus)), 'suspended', wo.status['on_hold']);
    case 'cancelled': return fill(Math.max(1, indexOf(stoppedFrom)), 'cancelled', wo.status['cancelled']);
    case 'declined': return fill(1, 'rejected', wo.status['declined']);
    default: return fill(Math.max(0, indexOf(status)), 'current');
  }
}

// ---------- response clock (WOM-06) ----------

/** "1 h 12 min left", "2 h left", "45 min left" (whole minutes, rounded down, never below 0). */
export function remainingText(minutes: number): string {
  const m = Math.max(0, Math.floor(minutes));
  const h = Math.floor(m / 60);
  const r = m % 60;
  if (h && r) return fmt(wo.detail.leftHoursMinutes, { h, m: r });
  if (h) return fmt(wo.detail.leftHours, { h });
  return fmt(wo.detail.leftMinutes, { m: r });
}

/**
 * The header text of a response clock: running "Response: 1 h 12 min left", paused, stopped, breached; null (nothing
 * shown) when there is no clock (state none or not started). elapsedSinceLoad: wall minutes since the view was read, taken
 * off a running wall-basis clock so an open page does not go stale; a business-basis clock shows the server's figure
 * (only the server knows the site calendar). Never derives a breach on the client: the server's state decides.
 */
export function clockText(clock: WorkOrderClock | null | undefined, elapsedSinceLoad = 0): string | null {
  switch (clock?.state) {
    case 'running': {
      if (clock.remainingMinutes === null || clock.remainingMinutes === undefined) return null;
      const tick = clock.basis === 'business' ? 0 : Math.max(0, elapsedSinceLoad);
      return fmt(wo.detail.clockRunning, { left: remainingText(clock.remainingMinutes - tick) });
    }
    case 'paused': return wo.detail.clockPaused;
    case 'stopped': return wo.detail.clockStopped;
    case 'breached': return wo.detail.clockBreached;
    default: return null;
  }
}

export function clockTone(state: string | null | undefined): Tone {
  switch (state) {
    case 'breached': return 'danger';
    case 'paused': return 'warning';
    case 'stopped': return 'success';
    default: return 'info';
  }
}

/** A priority's target in the list: "60 min" or "No target". */
export function targetText(minutes: number | null | undefined): string {
  return minutes === null || minutes === undefined ? wo.priorities.noTarget : fmt(wo.priorities.minutes, { n: minutes });
}

// ---------- problems ----------

/** The stable problem code of a failed call (top-level `code` of the problem response), or null (platform 422 has none). */
export function problemCode(x: unknown): string | null {
  if (!(x instanceof ApiError)) return null;
  const fromProblem = (x.problem as unknown as { code?: unknown } | null)?.code;
  const fromBody = (x.body as { code?: unknown } | null)?.code;
  return typeof fromProblem === 'string' ? fromProblem : typeof fromBody === 'string' ? fromBody : null;
}

/** A named extension of a problem response ("allowed", "reason", "current"). */
export function problemField<T>(x: unknown, name: string): T | null {
  if (!(x instanceof ApiError)) return null;
  const body = x.body as Record<string, unknown> | null;
  const v = body && typeof body === 'object' ? body[name] : undefined;
  return v === undefined ? null : (v as T);
}

export function problemDetail(x: unknown): string {
  return x instanceof ApiError ? (x.problem?.detail ?? '') : '';
}

// ---------- time ----------

/** "2026-11-02 09:05" in the site's zone. */
export function siteTime(iso: string | null | undefined, zone: string): string {
  if (!iso) return wo.common.dash;
  const ms = Date.parse(iso);
  return Number.isNaN(ms) ? wo.common.dash : localInZone(ms, zone || 'UTC').replace('T', ' ');
}

/** A datetime-local value read in the site's zone, as an ISO instant; null when empty or unreadable. */
export function siteInstant(local: string, zone: string): string | null {
  if (!local) return null;
  const ms = zonedToMs(local.length === 10 ? `${local}T00:00` : local, zone || 'UTC');
  return Number.isNaN(ms) ? null : new Date(ms).toISOString();
}

export function orNull(v: string): string | null {
  const t = v.trim();
  return t ? t : null;
}
