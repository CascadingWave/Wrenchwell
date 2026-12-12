import { ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { clk } from './strings';
import { clkR9 } from '../../core/strings/clocks-r9';

/**
 * Run 4 R1c clock shapes (backend ClockContracts.cs, JSON camelCase) and pure helpers. Every date is a site-local date from the
 * server, shown as written with the site zone label; the browser does no date arithmetic (the server counts).
 */

export interface ClockTemplateSummary {
  id: string;
  code: string;
  name: string;
  state: string;
  regulated: boolean;
  currentVersion: number;
  kind: string;
  length: number;
  unit: string;
  effectiveFrom: string;
  /** Cap and fixed date of the current version (server, R1c). */
  capDays?: number | null;
  fixedMonth?: number | null;
  fixedDay?: number | null;
}

export interface ClockVersionInput {
  kind: string;
  unit: string;
  length: number;
  capDays: number | null;
  capAnchor: string;
  fixedMonth: number | null;
  fixedDay: number | null;
  fixedYearOffset: number;
  startDayCounts: boolean;
  endInclusive: boolean;
  roll: string;
  citation: string | null;
  effectiveFrom: string | null;
  warnLeadDays: number[];
  escalationRoleId: string | null;
  extensionMaxCount: number;
  extensionCapDays: number | null;
  /** Run 9 R1 (PEN-02 to PEN-04): hour leads and escalations, the pause rule and the minimum wait (absent from an older server). */
  warnLeadHours?: number[] | null;
  escalationHours?: number[] | null;
  pauseAllowed?: boolean | null;
  pauseReasonRequired?: boolean | null;
  pauseEventCode?: string | null;
  resumeEventCode?: string | null;
  pauseExtendsCap?: boolean | null;
  minWaitLength?: number | null;
  minWaitUnit?: string | null;
  earlyClose?: string | null;
}

export interface ClockVersionView extends ClockVersionInput {
  id: string;
  version: number;
  effectiveFrom: string;
  effectiveTo: string | null;
  publishedBy: string;
  publishedByName: string | null;
  publishedAt: string;
  reason: string | null;
}

export interface ClockTemplateView {
  id: string;
  code: string;
  name: string;
  state: string;
  regulated: boolean;
  startEventCode: string | null;
  nextTemplateId: string | null;
  rowVersion: number;
  current: ClockVersionView;
  versions: ClockVersionView[];
  /** Run 9 R1 (PEN-07): one clock per subject (earliest_wins) or one per event (each_event), and the start event filter. */
  repeatEventPolicy?: string;
  startEventFilter?: unknown;
}

export interface TryClockResult {
  due: string;
  cap: string | null;
  capWon: boolean;
  completeBefore: string | null;
  siteTimeZone: string;
  calendarAssumed: boolean;
  explanation: string[];
  notice: string;
  /** Run 9 R1 (PEN-02): an hour rule answers the due instant and its site-zone text ("2027-11-07 08:00 CST"). */
  dueAt?: string | null;
  dueLocal?: string | null;
}

/** Run 9 R1 (PEN-04): one pause of a clock, newest last. */
export interface ClockPause {
  id?: string;
  pauseKind?: string;
  reason: string | null;
  pausedByName: string | null;
  pausedAt: string;
  resumedAt: string | null;
  daysShifted: number | null;
}

/** Run 9 R1 (PEN-05): a proposal to move a running clock to another version of its template. */
export interface ClockVersionChange {
  id: string;
  clockId: string;
  workOrderId?: string | null;
  /** A label of the clock (an older brief's field; the server's view gives the work order id and the clock id). */
  clockLabel?: string | null;
  fromVersion: number;
  toVersion: number;
  state: string;
  shortens: boolean;
  dueBefore: string;
  dueAfter: string;
  dueAtBefore?: string | null;
  dueAtAfter?: string | null;
  reason?: string | null;
  proposedBy?: string;
  proposedByName: string | null;
  proposedByYou?: boolean;
  decidedByName?: string | null;
  decisionNote?: string | null;
}

export interface ClockExtension {
  id: string;
  status: string;
  requestedBy: string;
  requestedByName: string | null;
  requestedAt: string;
  requestDate: string;
  newDueLocalDate: string;
  reason: string;
  decidedBy: string | null;
  decidedByName: string | null;
  decidedAt: string | null;
  decisionReason: string | null;
}

export interface ClockCorrection {
  id: string;
  oldStartedAt: string;
  oldStartLocalDate: string;
  oldDueLocalDate: string;
  newStartedAt: string;
  newStartLocalDate: string;
  newDueLocalDate: string;
  reason: string;
  correctedBy: string;
  correctedByName: string | null;
  recordedAt: string;
}

export interface DeadlineClock {
  /** R1c: the clock's own version rule (server), for the Target column. */
  kind?: string | null;
  length?: number | null;
  unit?: string | null;
  capDays?: number | null;
  fixedMonth?: number | null;
  fixedDay?: number | null;
  id: string;
  templateId: string;
  templateCode: string;
  templateName: string;
  version: number;
  startEventRef: string;
  startedAt: string;
  startLocalDate: string;
  siteTzId: string;
  dueLocalDate: string;
  capLocalDate: string | null;
  completeBefore: string | null;
  status: string;
  regulated: boolean;
  linkIndex: number;
  chainParentClockId: string | null;
  explanation: string[];
  satisfiedAt: string | null;
  late: boolean;
  closedReasonText: string | null;
  daysRemaining: number;
  rowVersion: number;
  extensions: ClockExtension[];
  corrections: ClockCorrection[];
  /** Run 9 R1 read model (PEN-02 to PEN-04, PEN-07; absent from an older server). */
  dueAt?: string | null;
  dueLocal?: string | null;
  remainingSeconds?: number | null;
  earliestCloseAt?: string | null;
  earlyCloseMode?: string | null;
  subjectKind?: string;
  sourceRunId?: string | null;
  pausedTotalDays?: number;
  pauses?: ClockPause[] | null;
}

export interface ResponseClock {
  state: string;
  startedAt: string | null;
  targetMinutes: number | null;
  remainingMinutes: number | null;
  breachedAt: string | null;
  basis: string | null;
  calendarFallback?: boolean;
  responseMetAt?: string | null;
}

export interface WorkOrderClocks {
  response: ResponseClock | null;
  deadlines: DeadlineClock[];
}

export const CLOCK_KINDS = ['duration', 'capped', 'working_days', 'fixed_date'] as const;
export const CLOCK_UNITS = ['days', 'months', 'working_days', 'hours'] as const;
/** Run 9 R1: the minimum wait counts hours or days; the early close mode and the repeat policy (server constants). */
export const WAIT_UNITS = ['hours', 'days'] as const;
export const EARLY_CLOSE_MODES = ['block', 'reason'] as const;
export const REPEAT_POLICIES = ['earliest_wins', 'each_event'] as const;
export const CLOCK_ROLLS = ['forward', 'back', 'none'] as const;
export const OPEN_STATUSES = ['running', 'extended', 'breached'];

/** A plural-aware count ("1 day", "30 days"). */
function count(n: number, one: string, many: string): string {
  return n === 1 ? one : fmt(many, { n });
}

/** The rule column of the list: "30 days", "5 working days", "Fixed 1 Mar" (the summary's kind, length and unit). */
export function ruleText(t: Pick<ClockTemplateSummary, 'kind' | 'length' | 'unit' | 'fixedMonth' | 'fixedDay'>): string {
  const r = clk.rule;
  if (t.kind === 'fixed_date') {
    return t.fixedMonth && t.fixedDay ? fmt(r.fixed, { day: t.fixedDay, month: clk.months[t.fixedMonth - 1] ?? t.fixedMonth }) : r.fixedDate;
  }
  if (t.kind === 'working_days' || t.unit === 'working_days') return count(t.length, r.workingDay, r.workingDays);
  if (t.unit === 'months') return count(t.length, r.month, r.months);
  if (t.unit === 'hours') return count(t.length, clkR9.rule.hour, clkR9.rule.hours);
  return count(t.length, r.day, r.days);
}

/** The cap column: "120 days", or a dash. */
export function capText(capDays: number | null | undefined): string {
  return capDays ? fmt(clk.rule.capDays, { n: capDays }) : clk.common.dash;
}

/** A status word, never the code. */
export function statusWord(status: string): string {
  if (status === 'paused') return clkR9.panel.paused;
  return clk.panel.statuses[status] ?? status.charAt(0).toUpperCase() + status.slice(1).replace(/_/g, ' ');
}

export function statusTone(status: string): 'success' | 'warning' | 'danger' | 'info' | 'neutral' {
  switch (status) {
    case 'running': return 'info';
    case 'extended': return 'warning';
    case 'paused': return 'warning';
    case 'breached': return 'danger';
    case 'satisfied': return 'success';
    default: return 'neutral';
  }
}

/** "7, 1" -> [7, 1]; anything unreadable is dropped (the server checks the values). */
export function parseWarnDays(text: string): number[] {
  return text.split(/[,\s]+/).map((x) => x.trim()).filter(Boolean).map(Number).filter((n) => Number.isInteger(n));
}

/** A number field's value: null when empty or not a number. */
export function numOrNull(v: string): number | null {
  const t = (v ?? '').trim();
  if (!t) return null;
  const n = Number(t);
  return Number.isFinite(n) ? n : null;
}

/** The field keys of a 422 problem: "version.length" and "Version.Length" both become "length". */
export function fieldErrorsOf(x: ApiError): Record<string, string> {
  const out: Record<string, string> = {};
  for (const [k, v] of Object.entries(x.fieldErrors())) {
    const last = k.split('.').pop() ?? k;
    out[last.charAt(0).toLowerCase() + last.slice(1)] = v;
  }
  return out;
}
