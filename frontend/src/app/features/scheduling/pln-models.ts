import { ApiError } from '../../core/api';
import { localInZone, zonedToMs } from '../assets/models';

/**
 * Run 4 R6a planning shapes (forks K102-K105, K108; backend PlanningContracts.cs, JSON camelCase): the board, the schedule command and its
 * live preview, the schedule history, availability entries and the frozen-week view. Dates are site-local dates; instants are UTC.
 */

export type BoardView = 'day' | 'week' | 'month';
export type BoardRows = 'people' | 'crews' | 'locations';

export interface BoardCapacity {
  column: string;
  availableHours: number;
  scheduledHours: number;
  unestimated: number;
  capacityNotSet: boolean;
}

export interface BoardRow {
  key: string;
  label: string;
  kind: string;
  capacity: BoardCapacity[] | null;
  qualifications: string[] | null;
}

export interface BoardCard {
  workOrderId: string;
  number: string;
  title: string;
  priority: string | null;
  priorityLabel?: string | null;
  safety: boolean;
  readiness: string | null;
  breakIn: boolean;
  hardMaxLocalDate: string | null;
  hardMaxSource: string | null;
  noEstimate: boolean;
  start: string | null;
  end: string | null;
  rowKey: string | null;
  draggable: boolean;
  rowVersion: number;
  status?: string | null;
  estimatedHours?: number | null;
  leaveOverlap?: boolean | null;
  frozen?: boolean | null;
}

export interface BoardFreeze {
  state: string;
  weekStart: string;
  frozenByName?: string | null;
}

export interface BoardResponse {
  siteId?: string;
  siteTzId: string;
  view?: string;
  date?: string;
  columns: string[];
  rows: BoardRow[];
  cards: BoardCard[];
  tray: BoardCard[];
  freeze?: BoardFreeze | null;
  maxRows?: number;
  rowsCapped?: boolean;
  /** Run 4 R6b (K125): the local time an unscheduled card lands at when dropped on a day (scheduling.board default_drop_local_time). */
  defaultDropLocalTime?: string | null;
  /** Run 4 R6b (K128): capacity by craft of the shown range (a person counted once, under the primary craft). */
  capacityByCraft?: { craft: string; qualificationTypeId?: string | null; people?: number; capacity?: { availableHours: number; scheduledHours: number }[] | number; hours?: number }[] | null;
}

export interface ScheduleGuard {
  name: string;
  blocking: boolean;
  requiresConfirm: boolean;
  requiresReason: boolean;
  message?: string | null;
}

export interface SchedulePreview {
  workOrderId?: string;
  siteTzId?: string | null;
  guards: ScheduleGuard[] | null;
  laterThanOriginal: boolean;
  originalStart: string | null;
  hardMax: { localDate: string; mode: string; pmName: string | null; pmNumber: string | null; citation: string | null; siteTzId: string | null; exceeded?: boolean } | null;
  freeze: { state: string; weekStart: string | null } | null;
  capacity: { scheduledHours: number; availableHours: number; capacityNotSet: boolean; unestimated?: number } | null;
  leave: { personName: string; localDate: string; leaveType: string | null } | null;
  readiness: string | null;
  blocked?: boolean;
  /** Run 4 R6b (K125, K127): the qualification warning (guard qualification_warned; warning only) with the missing qualification names. */
  qualification?: { warned?: boolean; missing?: string[] | null; messages?: string[] | null } | null;
  qualificationWarnings?: string[] | null;
}

export interface ScheduleHistoryRow {
  id?: string;
  outcome: string;
  fromStart: string | null;
  toStart: string | null;
  fromAssigneeName: string | null;
  toAssigneeName: string | null;
  reasonCode: string | null;
  reasonText: string | null;
  actorName: string | null;
  actorKind: string | null;
  moveKind: string | null;
  guards: string[] | null;
  createdAt: string;
}

/** The body of POST /scheduling/work-orders/{id}/schedule (K102). */
export interface ScheduleCommand {
  clientOperationId: string;
  assigneeUserId: string | null;
  assigneeTeamId: string | null;
  start: string;
  durationHours: number | null;
  reasonCode: string | null;
  reasonText: string | null;
  confirm: string[];
  notifyAssignee: boolean;
  rowVersion: number;
  moveKind: 'drag' | 'dialog' | 'bulk';
}

export interface Period { start: string; end: string }
export type WeeklyPattern = Record<string, Period[]>;

export interface AvailabilityEntry {
  id: string;
  userId: string;
  userName?: string | null;
  kind: 'working_hours' | 'leave' | string;
  siteId: string | null;
  effectiveFrom: string | null;
  effectiveTo: string | null;
  weeklyPattern: WeeklyPattern | null;
  leaveType: string | null;
  leaveTypeLabel?: string | null;
  startsLocal: string | null;
  endsLocal: string | null;
  reasonText: string | null;
  state: string;
  rowVersion: number;
}

export interface FreezeWeek {
  weekStart: string;
  state: string;
  frozenByKind?: string | null;
  frozenByName: string | null;
  frozenAt?: string | null;
  snapshotCount: number;
  breakInCount: number;
  rowVersion: number;
}

export interface FreezeBreakIn {
  workOrderId?: string;
  workOrderNumber: string;
  title: string;
  weekStart?: string;
  at: string;
  reasonText: string | null;
  actorName: string | null;
  actorKind?: string | null;
}

export interface FreezeViewResponse {
  siteId?: string;
  siteTzId: string;
  rule: { enabled?: boolean; freezeWeekday: string; freezeLocalTime: string; leadWeeks: number; weekStartDay?: string } | null;
  nextFreezeAt: string | null;
  weeks: FreezeWeek[];
  breakIns: FreezeBreakIn[];
}

export const WEEKDAYS = ['monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday', 'sunday'] as const;

/** A list body: an array or { items }. */
export function listOf<T>(body: unknown): T[] {
  if (Array.isArray(body)) return body as T[];
  const items = (body as { items?: unknown } | null)?.items;
  return Array.isArray(items) ? (items as T[]) : [];
}

/** The site-local date (YYYY-MM-DD) of an instant. */
export function localDateOf(iso: string, zone: string): string {
  return localInZone(Date.parse(iso), zone).slice(0, 10);
}

/** The site-local time (HH:mm) of an instant. */
export function localTimeOf(iso: string, zone: string): string {
  return localInZone(Date.parse(iso), zone).slice(11, 16);
}

/** A site-local date and time as an ISO instant (UTC), or null when either part is missing or invalid. */
export function instantOf(date: string, time: string, zone: string): string | null {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(date) || !/^\d{2}:\d{2}/.test(time)) return null;
  const ms = zonedToMs(`${date}T${time.slice(0, 5)}`, zone || 'UTC');
  return Number.isNaN(ms) ? null : new Date(ms).toISOString();
}

/** Hours as shown: whole numbers bare, otherwise one decimal ("10", "2.5"). */
export function hoursText(n: number | null | undefined): string {
  const v = Number(n ?? 0);
  return Number.isInteger(v) ? String(v) : v.toFixed(1);
}

/** Hours of a list of periods (end before start reads as running past midnight). */
export function periodHours(list: Period[] | null | undefined): number {
  let total = 0;
  for (const p of list ?? []) {
    const a = minutes(p.start);
    const b = minutes(p.end);
    if (a === null || b === null) continue;
    total += (b > a ? b - a : b + 1440 - a) / 60;
  }
  return total;
}

function minutes(t: string | null | undefined): number | null {
  const m = /^(\d{2}):(\d{2})/.exec(t ?? '');
  return m ? Number(m[1]) * 60 + Number(m[2]) : null;
}

/** Days of a week (local dates) and the weekday name of a local date. */
export function addDays(iso: string, n: number): string {
  return new Date(Date.parse(`${iso}T12:00:00Z`) + n * 86_400_000).toISOString().slice(0, 10);
}

export function weekdayIndex(iso: string): number {
  return (new Date(`${iso}T12:00:00Z`).getUTCDay() + 6) % 7; // Monday 0
}

/** The problem body of a refusal: its code and the named extensions. */
export function problemBody(x: ApiError): Record<string, unknown> {
  return (x.body && typeof x.body === 'object' ? x.body : {}) as Record<string, unknown>;
}

/** The field errors of a 422 problem with first-letter-lowercased keys. */
export function fieldErrorsOf(x: ApiError): Record<string, string> {
  const out: Record<string, string> = {};
  for (const [k, v] of Object.entries(x.fieldErrors())) {
    const last = k.split('.').pop() ?? k;
    out[last.charAt(0).toLowerCase() + last.slice(1)] = v;
  }
  return out;
}

/** A planning configuration list by its kind key or its seeded name (the server finds "Reschedule reason" and "Leave type" by name). */
export function planningList<T extends { kind: string; name: string }>(lists: unknown, kind: string, name: string): T | undefined {
  const all = Array.isArray(lists) ? (lists as T[]) : [];
  return all.find((l) => l.kind === kind) ?? all.find((l) => (l.name ?? '').trim().toLowerCase() === name.toLowerCase());
}
