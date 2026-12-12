import { ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { pm } from './strings';

/**
 * Run 4 R2b PM shapes (backend PmContracts.cs, JSON camelCase) and pure display helpers. Every date is a site-local date from the
 * server, shown as written with the site zone label; the browser does no date arithmetic (the preview and the instances come from
 * the server).
 */

export interface CalendarTrigger {
  intervalN: number;
  intervalUnit: string;
  mode: string;
  anchorDate: string | null;
  anchorDayOfMonth?: number | null;
  weekdays?: number[] | null;
  nthWeekday?: number | null;
  nthWeekdayDay?: number | null;
  windowMinDays?: number | null;
  windowMaxDays?: number | null;
}

export interface PmTriggerInput {
  id: string | null;
  kind: string;
  calendar: CalendarTrigger | null;
  params: Record<string, unknown> | null;
  active: boolean | null;
}

export interface PmTargetInput {
  targetType: string;
  assetId: string | null;
  assetClassId: string | null;
  locationId: string | null;
  siteId: string | null;
}

export interface PmScheduleInput {
  /** Run 15 R6 (FDA-25): calibration | accuracy_check | null; absent keeps the stored value. */
  completesCalibrationKind?: string | null;
  /** Run 9 R1 (PEN-12): non-regulated PMs only; null (or absent) keeps the stored value. */
  keepRunningWhenOutOfService?: boolean | null;
  name: string | null;
  description: string | null;
  kind: string | null;
  workOrderTypeId: string | null;
  priorityId: string | null;
  checklistTemplateId: string | null;
  workOrderTemplateId: string | null;
  procedureRevision: string | null;
  estimatedHours: number | null;
  assigneeTeamId: string | null;
  leadTimeDays: number | null;
  autoApprove: string | null;
  openOrderPolicy: string | null;
  seasonMonths: number[] | null;
  activeFrom: string | null;
  activeTo: string | null;
  regulated: boolean | null;
  hardMaxValue: number | null;
  hardMaxUnit: string | null;
  earliestAllowedValue: number | null;
  earliestAllowedUnit: string | null;
  sourceCitation: string | null;
  intervalEffectiveDate: string | null;
  hardMaxAction: string | null;
  earlyCompletionRule: string | null;
  targets: PmTargetInput[] | null;
  triggers: PmTriggerInput[] | null;
  /** R4 (K52, K60): optional on the wire; null roll keeps the PM's roll, null lines keep its lines. */
  parentPmScheduleId?: string | null;
  exclusionRoll?: string | null;
  partLines?: PmPartLineInput[] | null;
  /** R5 (K79, K89): protected attributes of a regulated PM; regulatory implies regulated. */
  certificateRequired?: boolean | null;
  regulatory?: boolean | null;
  authority?: string | null;
  requirementText?: string | null;
  /** Run 12 R4 (SAF-05): the inspection basis and its note (operating experience only). */
  basisKind?: string | null;
  basisNote?: string | null;
}

/** R4 part line (PmR4Contracts.cs): id null = a new line; a line left out of the list is retired. */
export interface PmPartLineInput {
  id: string | null;
  itemCode: string | null;
  description: string | null;
  quantity: number | null;
  unit: string | null;
  /** Run 5 R2 (PMS-17): picked from the catalogue; null keeps the free-text line. */
  partId?: string | null;
}

export interface PmPartLineView {
  id: string;
  lineNo: number;
  itemCode: string | null;
  description: string;
  quantity: number;
  unit: string;
  partId?: string | null;
}

export interface PmTargetView {
  id: string;
  targetType: string;
  assetId: string | null;
  assetLabel: string | null;
  assetClassId: string | null;
  assetClassName: string | null;
  locationId: string | null;
  locationName: string | null;
  siteId: string;
  siteName: string | null;
}

export interface PmTriggerView {
  id: string;
  kind: string;
  sequence: number;
  calendar: CalendarTrigger | null;
  params: Record<string, unknown> | null;
  active: boolean;
}

export interface PmInstanceView {
  id: string;
  assetId: string;
  assetLabel: string | null;
  siteId: string;
  siteTzId: string;
  state: string;
  nextDueLocalDate: string | null;
  hardMaxDueLocalDate: string | null;
  effectiveDueLocalDate: string | null;
  lastCompletionLocalDate: string | null;
  cycleCounter: number;
  openOrderCount: number;
  /** R3: the skip state of the instance's open cycle (requested, rejected) or null. */
  openSkipState?: string | null;
}

export interface PmVersionView {
  id: string;
  version: number;
  effectiveDate: string;
  proposedBy: string;
  proposedByName: string | null;
  approvedBy: string | null;
  approvedByName: string | null;
  approvedAt: string | null;
  reason: string | null;
}

export interface PmSnapshot {
  number?: string;
  state?: string;
  version?: number;
  input?: Partial<PmScheduleInput>;
}

export interface PmProposalView {
  id: string;
  pmScheduleId: string;
  pmNumber: string;
  pmName: string;
  state: string;
  baseVersion: number;
  proposedBy: string;
  proposedByName: string | null;
  proposedAt: string;
  reason: string;
  effectiveDate: string | null;
  current: PmSnapshot;
  proposed: PmSnapshot;
  changedAttributes: string[];
  decidedBy: string | null;
  decidedByName: string | null;
  decidedAt: string | null;
  decisionReason: string | null;
  affectedOpenOrders: number;
  rowVersion: number;
}

export interface PmScheduleView {
  /** Run 15 R6 (FDA-25): the approved calibration record kind that completes this PM's open cycle (null: completes as usual). */
  completesCalibrationKind?: string | null;
  /** Run 9 R1 (PEN-12): the PM keeps generating work while the asset is out of service (non-regulated PMs). */
  keepRunningWhenOutOfService?: boolean;
  /** Run 6 R4b (K330): the server's decision behind "Request packet"; absent from an older server = no shortcut. */
  canRequestPacket?: boolean;
  id: string;
  number: string;
  name: string;
  description: string | null;
  state: string;
  kind: string;
  workOrderTypeId: string;
  priorityId: string;
  checklistTemplateId: string | null;
  checklistTemplateVersion: number | null;
  workOrderTemplateId: string | null;
  procedureRevision: string | null;
  estimatedHours: number | null;
  assigneeTeamId: string | null;
  leadTimeDays: number;
  autoApprove: string;
  openOrderPolicy: string;
  seasonMonths: number[] | null;
  activeFrom: string | null;
  activeTo: string | null;
  regulated: boolean;
  hardMaxValue: number | null;
  hardMaxUnit: string | null;
  earliestAllowedValue: number | null;
  earliestAllowedUnit: string | null;
  sourceCitation: string | null;
  intervalEffectiveDate: string | null;
  hardMaxAction: string;
  earlyCompletionRule: string;
  modeFloating: boolean;
  suspendCause: string | null;
  suspendReasonText: string | null;
  suspendUntil: string | null;
  version: number;
  createdBy: string;
  rowVersion: number;
  targets: PmTargetView[];
  triggers: PmTriggerView[];
  instances: PmInstanceView[];
  versions: PmVersionView[];
  proposals: PmProposalView[];
  allowedTransitions: string[];
  /** R4 (K52, K60, K61). */
  parentPmScheduleId?: string | null;
  parentPmNumber?: string | null;
  exclusionRoll?: string;
  partLines?: PmPartLineView[] | null;
  importBatchId?: string | null;
  /** R5 (K79, K89). */
  certificateRequired?: boolean;
  regulatory?: boolean;
  authority?: string | null;
  requirementText?: string | null;
  /** Run 12 R4 (SAF-05): the stored basis (absent while the server's view does not carry it). */
  basisKind?: string | null;
  basisNote?: string | null;
}

export interface PmScheduleSummary {
  id: string;
  number: string;
  name: string;
  state: string;
  kind: string;
  regulated: boolean;
  targetCount: number;
  triggerSummary: string;
  nextDue: string | null;
  latestAllowed: string | null;
  nextDueTimeZone: string | null;
  openOrders: number;
}

export interface PmDue {
  targetDue: string;
  latestAllowed: string | null;
  effectiveDue: string;
  firedBy: number[];
  hardMaxWon: boolean;
  seasonDeferred: boolean;
}

export interface PmPreviewResult {
  siteTimeZone: string;
  dues: PmDue[];
}

export interface PmRetireItem {
  itemType: string;
  itemId: string;
  label: string;
  status: string;
}

export interface PmRetireCheck {
  items: PmRetireItem[];
  needsApprovedProposal: boolean;
}

export interface AssetPmItem {
  pmScheduleId: string;
  number: string;
  name: string;
  state: string;
  regulated: boolean;
  instanceId: string;
  instanceState: string;
  nextDue: string | null;
  latestAllowed: string | null;
  siteTzId: string;
}

/** Run 4 R3 (PmGenerationContracts.cs): Generate now, look-ahead, cycle facts, KPI definitions, worker heartbeat. */
export interface GenerateNowResult {
  cycleId: string;
  workOrderId: string | null;
  workOrderNumber: string | null;
  existing: boolean;
  dueLocalDate: string;
}

export interface PmLookaheadItem {
  pmScheduleId: string;
  pmNumber: string;
  pmName: string;
  instanceId: string;
  assetId: string;
  assetLabel: string | null;
  siteId: string;
  siteTzId: string;
  due: string;
  latestAllowed: string | null;
  triggerKind: string;
  regulated: boolean;
  forecast: boolean;
  alreadyGenerated: boolean;
}

export interface PmCycleFact {
  id: string;
  pmScheduleId: string;
  pmNumber: string;
  pmName: string;
  instanceId: string;
  assetId: string;
  assetLabel: string | null;
  siteId: string;
  siteTzId: string;
  cycleKey: string;
  triggerKind: string;
  dueLocalDate: string;
  hardMaxLocalDate: string | null;
  generatedAt: string | null;
  generatedLocalDate: string | null;
  workOrderId: string | null;
  workOrderNumber: string | null;
  completedLocalDate: string | null;
  outcome: string;
  regulated: boolean;
  onTime: boolean;
  lateDays: number | null;
  graceDaysApplied: number | null;
  findingLevel: string | null;
  kpiDefinitionVersion: number | null;
  skipState: string | null;
  findingNote?: string | null;
  skipRequestedBy?: string | null;
  skipRequestedByName?: string | null;
  /** R4 (K53, K63): the parent cycle a child cycle was consolidated into, and whether that parent order is still open. */
  consolidatedIntoCycleId?: string | null;
  parentWorkOrderOpen?: boolean;
  reopenCount?: number;
  correctedCompletedLocalDate?: string | null;
  cancelCause?: string | null;
  /** R4c (K76): the instant the sweep first found the cycle open past its hard maximum (set once), or null. */
  hardMaxBreachedAt?: string | null;
}

/** R4 meter forecast row (K58): the forecast is labelled and never the due test. */
export interface PmMeterForecast {
  triggerId: string;
  meterId: string;
  meterName: string;
  unit: string;
  instanceId: string;
  assetLabel: string | null;
  lastCompletionValue: number | null;
  interval: number;
  nextDueValue: number;
  currentValue: number | null;
  currentAt: string | null;
  ratePerDay: number | null;
  forecastDate: string | null;
  siteTzId: string;
  enoughData: boolean;
  flaggedReadings: number;
  epochNo?: number;
  assetId?: string | null;
}

export interface PmPartsForecastItem {
  itemCode: string | null;
  description: string;
  unit: string;
  quantity: number;
  cycles: number;
  firstDue: string;
  /** R4c: the zone of firstDue when every cycle of the item shares one zone, else null. */
  siteTzId?: string | null;
}

export interface PmPartsForecast {
  items: PmPartsForecastItem[];
  stock: string;
  days: number;
}

export interface PmImportError {
  line: number;
  field: string | null;
  reason: string;
}

export interface PmImportReport {
  batchId: string;
  state: string;
  rows: number;
  creates: number;
  updates: number;
  unchanged: number;
  proposals: number;
  errors: PmImportError[];
  pendingApproval?: string[] | null;
}

/** The allow-list of event codes (PmEventCodes, K59): exactly these, never free text. */
export const PM_EVENT_CODES = ['asset_status_changed', 'work_order_completed', 'checklist_step_failed', 'request_converted'] as const;
export const PM_EXCLUSION_ROLLS = ['forward', 'back', 'none'] as const;
export const METER_COUNT_FROM = ['actual_reading', 'due_value'] as const;

/** An instant shown as the local date and time in a site zone ("2026-11-03 14:05 America/Chicago"); the zone is always named. */
export function instantInZone(iso: string, zone: string): string {
  try {
    const parts = new Intl.DateTimeFormat('en-CA', { timeZone: zone, year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' })
      .formatToParts(new Date(iso));
    const v = (t: string) => parts.find((x) => x.type === t)?.value ?? '';
    return `${v('year')}-${v('month')}-${v('day')} ${v('hour')}:${v('minute')} ${zone}`;
  } catch {
    return `${new Date(iso).toISOString().slice(0, 16).replace('T', ' ')} UTC`;
  }
}

/** A number as shown (grouped, at most 3 decimals). */
export function numText(n: number | null | undefined): string {
  if (n === null || n === undefined) return pm.common.dash;
  return Number(n).toLocaleString('en-US', { maximumFractionDigits: 3 });
}

/** The rule of any trigger in words; meterName names the meter of a meter trigger when known. */
export function triggerRuleText(t: { kind: string; calendar: CalendarTrigger | null; params: Record<string, unknown> | null },
  meterOf?: (id: string) => { name: string; unit: string } | undefined): string {
  if (t.kind === 'meter') {
    const p = t.params ?? {};
    const n = numText(Number(p['intervalValue'] ?? p['interval_value']));
    const m = meterOf?.(String(p['meterId'] ?? p['meter_id'] ?? ''));
    return m ? fmt(pm.mt.meterRule, { n, unit: m.unit, meter: m.name }) : fmt(pm.mt.meterRuleBare, { n });
  }
  if (t.kind === 'event') {
    const code = String(t.params?.['eventCode'] ?? t.params?.['event_code'] ?? '');
    return fmt(pm.mt.eventRule, { event: pm.events[code] ?? code });
  }
  return ruleText(t.calendar);
}

/** The anchor column of any trigger: the calendar anchor, the meter's count-from, or a dash. */
export function triggerAnchorText(t: { kind: string; calendar: CalendarTrigger | null; params: Record<string, unknown> | null }): string {
  if (t.kind === 'meter') return (t.params?.['countFrom'] ?? t.params?.['count_from']) === 'due_value' ? pm.mt.countDueShort : pm.mt.countActualShort;
  if (t.kind === 'event') return pm.common.dash;
  return anchorText(t.calendar);
}

export interface PmKpiDefinition {
  version: number;
  graceDaysRegulated: number;
  graceDaysNonRegulated: number;
  countCancelled: string;
  countSkipped: string;
  countSuspended: string;
  countConsolidated: string;
  effectiveFrom: string;
  formulaText: string;
  createdBy: string | null;
  createdAt: string;
}

export interface PmWorkerStatus {
  lastSweepAt: string | null;
  stale: boolean;
  staleAfterMinutes: number;
  /** Run 7 CO-R7-16: sites whose time zone the PM engine cannot resolve (server G4-A6); absent from an older server. */
  unresolvableZoneSiteIds?: string[];
}

/** The outcome of a cycle in words ("Completed", "Missed", ...). */
export const outcomeText = (o: string) => pm.outcomes[o] ?? o;

/** The finding of a cycle in words (nothing is "Nothing found", never a blank). */
export const findingText = (f: string | null | undefined) => (f ? (pm.findings[f] ?? f) : pm.common.dash);

/** On time or the days late of a cycle; a dash while the cycle is not done. */
export function lateText(f: PmCycleFact): string {
  if (f.outcome !== 'completed') return pm.common.dash;
  if (f.onTime) return pm.cycles.onTime;
  if (f.lateDays === null || f.lateDays === undefined) return pm.cycles.late;
  return f.lateDays === 1 ? pm.cycles.lateOne : fmt(pm.cycles.lateDays, { days: f.lateDays });
}

/** The skip state of a cycle in words, or a dash. */
export const skipText = (s: string | null | undefined) => (s ? (pm.skipStates[s] ?? s) : pm.common.dash);

export const PM_KINDS = ['maintenance', 'inspection_periodic', 'inspection_preuse', 'route'] as const;
export const PM_UNITS = ['days', 'weeks', 'months', 'years'] as const;
export const PM_ACTIONS = ['edit', 'activate', 'propose', 'suspend', 'resume', 'retire'] as const;
export type PmAction = (typeof PM_ACTIONS)[number];

/** The state chip tone of a PM schedule or a proposal (icon plus word, never colour alone). */
export function stateTone(state: string): 'success' | 'warning' | 'neutral' | 'info' | 'danger' {
  switch (state) {
    case 'active': case 'approved': return 'success';
    case 'suspended': case 'due_soon': return 'warning';
    case 'overdue': case 'rejected': return 'danger';
    case 'proposed': case 'waiting': case 'generated': return 'info';
    default: return 'neutral';
  }
}

export const stateText = (state: string) => pm.states[state] ?? state;

/** "12 months" (a value with its unit, as the server holds it). */
export function amountText(value: number | null | undefined, unit: string | null | undefined): string {
  if (value === null || value === undefined) return pm.common.dash;
  return `${value} ${unit ?? ''}`.trim();
}

/** The rule of a calendar trigger in words: "Every 1 months, from a fixed start date". */
export function ruleText(c: CalendarTrigger | null | undefined): string {
  if (!c) return pm.common.dash;
  const base = fmt(pm.trig.every, { n: c.intervalN, unit: pm.units[c.intervalUnit] ?? c.intervalUnit });
  const parts = [base, c.mode === 'floating' ? pm.trig.floatingShort : pm.trig.fixedShort];
  if (c.weekdays?.length) parts.push(c.weekdays.map((d) => pm.weekdays[d]).join(', '));
  if (c.nthWeekday && c.nthWeekdayDay !== null && c.nthWeekdayDay !== undefined) {
    parts.push(fmt(pm.trig.nthText, { nth: pm.nths[String(c.nthWeekday)] ?? c.nthWeekday, day: pm.weekdays[c.nthWeekdayDay] }));
  }
  if (c.windowMinDays !== null && c.windowMinDays !== undefined && c.windowMaxDays !== null && c.windowMaxDays !== undefined) {
    parts.push(fmt(pm.trig.windowText, { min: c.windowMinDays, max: c.windowMaxDays }));
  }
  return parts.join(', ');
}

export function anchorText(c: CalendarTrigger | null | undefined): string {
  if (!c) return pm.common.dash;
  return c.mode === 'floating' ? pm.trig.fromCompletion : (c.anchorDate ? fmt(pm.trig.fromDate, { date: c.anchorDate }) : pm.common.dash);
}

/** The one zone of a set of rows, or null when the rows carry several (then each date carries its own label). */
export function oneZone(zones: (string | null | undefined)[]): string | null {
  const set = new Set(zones.filter((z): z is string => !!z));
  return set.size === 1 ? [...set][0] : null;
}

/** The input of a PM as it is now (the base of an edit, and the unchanged schedule of a "Propose retire"). */
export function inputOf(v: PmScheduleView): PmScheduleInput {
  return {
    name: v.name, description: v.description, kind: v.kind, workOrderTypeId: v.workOrderTypeId, priorityId: v.priorityId, checklistTemplateId: v.checklistTemplateId,
    workOrderTemplateId: v.workOrderTemplateId, procedureRevision: v.procedureRevision, estimatedHours: v.estimatedHours, assigneeTeamId: v.assigneeTeamId,
    leadTimeDays: v.leadTimeDays, autoApprove: v.autoApprove, openOrderPolicy: v.openOrderPolicy, seasonMonths: v.seasonMonths, activeFrom: v.activeFrom,
    activeTo: v.activeTo, regulated: v.regulated, hardMaxValue: v.hardMaxValue, hardMaxUnit: v.hardMaxUnit, earliestAllowedValue: v.earliestAllowedValue,
    earliestAllowedUnit: v.earliestAllowedUnit, sourceCitation: v.sourceCitation, intervalEffectiveDate: v.intervalEffectiveDate, hardMaxAction: v.hardMaxAction,
    earlyCompletionRule: v.earlyCompletionRule,
    targets: v.targets.map((t) => ({
      targetType: t.targetType, assetId: t.assetId, assetClassId: t.assetClassId, locationId: t.locationId, siteId: t.targetType === 'asset_class' ? t.siteId : null,
    })),
    triggers: v.triggers.map((t) => ({ id: t.id, kind: t.kind, calendar: t.calendar, params: t.params, active: t.active })),
  };
}

/** The label of a target row: the asset, the class at its site, or the location. */
export function targetText(t: PmTargetView): string {
  if (t.targetType === 'asset') return t.assetLabel ?? pm.common.dash;
  if (t.targetType === 'asset_class') return fmt(pm.form.classAt, { name: t.assetClassName ?? '', site: t.siteName ?? '' });
  return t.locationName ?? pm.common.dash;
}

/** The value of one attribute of a proposal snapshot, in words (change review, side by side). */
export function attributeValue(attr: string, input: Partial<PmScheduleInput> | undefined): string {
  if (!input) return pm.common.dash;
  const v = (input as Record<string, unknown>)[attr];
  if (attr === 'hardMaxValue' || attr === 'hardMaxUnit') return amountText(input.hardMaxValue, input.hardMaxUnit);
  if (attr === 'earliestAllowedValue' || attr === 'earliestAllowedUnit') return amountText(input.earliestAllowedValue, input.earliestAllowedUnit);
  if (attr === 'triggers') {
    const list = (input.triggers ?? []).filter((t) => t.active !== false);
    return list.length ? list.map((t) => triggerRuleText(t)).join('; ') : pm.common.dash;
  }
  if (attr === 'targets') return fmt(pm.review.targetCount, { count: (input.targets ?? []).length });
  if (attr === 'regulated' || attr === 'regulatory' || attr === 'certificateRequired') return v ? pm.common.yes : pm.common.no;
  if (attr === 'earlyCompletionRule') return pm.early[String(v)] ?? (v ? String(v) : pm.common.dash);
  if (attr === 'seasonMonths') return Array.isArray(v) && v.length ? v.map((m: number) => pm.months[m - 1]).join(', ') : pm.form.allYear;
  if (v === null || v === undefined || v === '') return pm.common.dash;
  return String(v);
}

export const attributeName = (attr: string) => pm.attributes[attr] ?? attr;

/** The field keys of a 422 problem as sent ("triggers[0].intervalN" kept whole, first letter lowercased). */
export function problemErrors(x: ApiError): Record<string, string> {
  const out: Record<string, string> = {};
  for (const [k, v] of Object.entries(x.fieldErrors())) out[k.charAt(0).toLowerCase() + k.slice(1)] = v;
  return out;
}

/** A 409/403 refusal's code and message (problem+json with a top-level code and extensions). */
export function refusalOf(x: ApiError): { code: string; detail: string; body: Record<string, unknown> } {
  const body = (x.body && typeof x.body === 'object' ? x.body : {}) as Record<string, unknown>;
  return { code: typeof body['code'] === 'string' ? (body['code'] as string) : '', detail: x.problem?.detail ?? (typeof body['detail'] === 'string' ? (body['detail'] as string) : ''), body };
}

export function numOrNull(v: string | number | null | undefined): number | null {
  const t = String(v ?? '').trim();
  if (!t) return null;
  const n = Number(t);
  return Number.isFinite(n) ? n : null;
}
