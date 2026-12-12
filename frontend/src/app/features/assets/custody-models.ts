import { ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { cus } from '../../core/strings/custody';
import { localInZone, todayIn, zonedToMs } from './models';

// ---------- API shapes (camelCase JSON of Wrenchwell.Modules.Assets.Contracts/CustodyContracts.cs) ----------

export interface CustodyRecordView {
  id: string;
  assetId: string;
  assetShortCode: string;
  assetTag: string;
  assetName: string;
  className: string;
  siteId: string;
  siteName: string;
  siteTimeZone: string;
  holderUserId: string;
  holderName: string | null;
  checkedOutBy: string;
  checkedOutByName: string | null;
  checkedOutAt: string;
  dueBackAt: string;
  conditionOut: string;
  conditionOutNote: string | null;
  status: string;
  overdue: boolean;
  overdueFlaggedAt: string | null;
  daysOverdue: number | null;
  checkedInAt: string | null;
  checkedInBy: string | null;
  checkedInByName: string | null;
  conditionIn: string | null;
  conditionInNote: string | null;
  returnReason: string | null;
  outOfServiceSet: boolean | null;
  mine: boolean;
  canCheckIn: boolean;
  canChangeDue: boolean;
  rowVersion: number;
}

export interface CustodyPageView {
  items: CustodyRecordView[];
  total: number;
  pageNumber: number;
  pageSize: number;
}

export interface CustodyAssetSummary {
  id: string;
  shortCode: string;
  tag: string;
  name: string;
  className: string;
  siteId: string;
  siteName: string;
  siteTimeZone: string;
  locationName: string;
  status: string;
}

export interface CustodyLookupView {
  asset: CustodyAssetSummary;
  portable: boolean;
  available: boolean;
  reason: string | null;
  openRecord: CustodyRecordView | null;
  defaultDueBackAt: string;
  maxDueBackAt: string;
  canCheckOutForOthers: boolean;
}

export interface AssetCustodyViewModel {
  portable: boolean;
  current: CustodyRecordView | null;
  history: CustodyRecordView[];
}

export interface CustodyConditionView {
  id: string;
  code: string;
  label: string;
}

/** The Out marker the asset detail answer carries (holder name only with custody.view). */
export interface AssetCustodyMarkerView {
  checkedOut: boolean;
  overdue: boolean;
  checkedOutAt: string;
  dueBackAt: string;
  holderName: string | null;
  recordId: string;
}

// ---------- helpers ----------

/** The stable problem code of a failed call (top-level `code` of the problem response), or null. */
export function problemCode(x: unknown): string | null {
  if (!(x instanceof ApiError)) return null;
  const fromProblem = (x.problem as unknown as { code?: unknown } | null)?.code;
  const fromBody = (x.body as { code?: unknown } | null)?.code;
  const code = typeof fromProblem === 'string' ? fromProblem : typeof fromBody === 'string' ? fromBody : null;
  return code;
}

/** The business date of an instant in an IANA zone (YYYY-MM-DD). */
export function siteDay(iso: string | null | undefined, zone: string): string {
  return iso ? localInZone(Date.parse(iso), zone || 'UTC').slice(0, 10) : cus.common.dash;
}

export function unitOf(n: number): string {
  return n === 1 ? cus.common.day : cus.common.days;
}

/** "Overdue by 5 days" (text, never colour alone); plain "Overdue" when the day count is unknown. */
export function overdueText(days: number | null | undefined): string {
  return days && days > 0 ? fmt(cus.common.overdueBy, { days, unit: unitOf(days) }) : cus.common.overdue;
}

export type StateTone = 'success' | 'warning' | 'danger' | 'info' | 'neutral';

/** The State cell of a record: Overdue by N days / Due soon (today|tomorrow) / Out / Returned (late). */
export function stateOf(r: CustodyRecordView, now = Date.now()): { label: string; tone: StateTone } {
  if (r.status === 'returned') {
    const late = !!r.checkedInAt && Date.parse(r.checkedInAt) > Date.parse(r.dueBackAt);
    return { label: late ? cus.common.returnedLate : cus.common.returned, tone: 'neutral' };
  }
  if (r.overdue) return { label: overdueText(r.daysOverdue), tone: 'danger' };
  const zone = r.siteTimeZone || 'UTC';
  const due = siteDay(r.dueBackAt, zone);
  if (due === todayIn(zone, now)) return { label: fmt(cus.common.dueSoon, { when: cus.common.today }), tone: 'warning' };
  if (due === todayIn(zone, now + 24 * 3600_000)) return { label: fmt(cus.common.dueSoon, { when: cus.common.tomorrow }), tone: 'warning' };
  return { label: cus.common.out, tone: 'info' };
}

/**
 * The instant to send for a chosen due-back date (site time): the offered default when the date is unchanged; otherwise the
 * same time of day as the default, or the end of that day when that time has already passed.
 */
export function dueInstant(day: string, defaultIso: string, zone: string, now = Date.now()): string | null {
  const z = zone || 'UTC';
  if (!/^\d{4}-\d{2}-\d{2}$/.test(day)) return null;
  if (day === siteDay(defaultIso, z)) return defaultIso;
  const timeOfDay = localInZone(Date.parse(defaultIso), z).slice(11);
  let ms = zonedToMs(`${day}T${timeOfDay}`, z);
  if (!Number.isNaN(ms) && ms <= now) ms = zonedToMs(`${day}T23:59`, z);
  return Number.isNaN(ms) ? null : new Date(ms).toISOString();
}

/** Messages for the field-level custody codes when the server sends the code without a field message. */
export const FIELD_CODES: Readonly<Record<string, { field: 'due' | 'condition' | 'holder'; text: string }>> = {
  custody_due_in_past: { field: 'due', text: 'Due back must be today or later.' },
  custody_due_too_far: { field: 'due', text: 'Due back is later than the longest allowed period.' },
  custody_condition_invalid: { field: 'condition', text: 'Choose a condition from the list.' },
  custody_holder_invalid: { field: 'holder', text: 'That person cannot hold this asset.' },
};
