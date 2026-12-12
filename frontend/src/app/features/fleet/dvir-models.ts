import { ApiError } from '../../core/api';
import { flt } from '../../core/strings/fleet';
import { refusal } from '../pack-records/pack-models';

/**
 * Run 13 R2 (FLT-23 to FLT-31, FLT-33, FLT-34; spec R2 sections 5 and 6; build contract r2_contract.md; QA seams D2 to D7 of
 * FleetR2Support.cs): the shapes of the /fleet/dvir and /fleet/settings answers as the screens read them, and the pure rules of the screens.
 * Every rule here is the server's too (it decides); the screen only asks for what the server would ask for, earlier.
 */

/** The twelve DVIR group codes (the R1 starter step codes, F1216), the order the form shows when the server sends no group list. */
export const DVIR_GROUPS = [
  'service_brakes', 'parking_brake', 'steering', 'lighting', 'tires', 'horn', 'wipers', 'mirrors', 'coupling', 'wheels_rims', 'emergency_equipment', 'other',
] as const;

/** The seven Fleet settings keys (contract 3; spec R2 section 2), in the order the settings screen lists them. */
export const SETTING_KEYS = [
  'fleet.dvir.no_defect_check', 'fleet.dvir.late_margin_minutes', 'fleet.dvir.work_order_mode', 'fleet.dvir.second_certifier_review_first',
  'fleet.dvir.small_fleet_exception', 'fleet.dvir.hold_contact_text', 'fleet.dvir.request_auto_convert',
] as const;

export type SettingKind = 'bool' | 'int' | 'mode' | 'text';

export function settingKind(key: string): SettingKind {
  if (key === 'fleet.dvir.late_margin_minutes') return 'int';
  if (key === 'fleet.dvir.work_order_mode') return 'mode';
  if (key === 'fleet.dvir.hold_contact_text') return 'text';
  return 'bool';
}

export interface DvirGroup { code: string; label?: string | null; starterLabel?: string | null; reviewFirst?: boolean | null }
export interface DvirHold { id: string; reason?: string | null; startedAt?: string | null; contactText?: string | null }
export interface DvirCertification {
  id: string; outcome: string; holdId?: string | null; defectEntryIds?: string[] | null; reason?: string | null;
  certifiedByName?: string | null; certifierName?: string | null; recordedAt?: string | null; certifiedAt?: string | null;
}
export interface DvirReview { id?: string; driverUserId?: string | null; driverName?: string | null; status: string; recordedAt?: string | null }
export interface DvirDefect {
  id: string; groupCode: string; item?: string | null; description?: string | null; reviewFirst?: boolean | null; status: string;
  workOrderId?: string | null; workOrderNumber?: string | null; workOrderStatus?: string | null; awaitingSecondCertifier?: boolean | null; unitAssetId?: string | null;
}
export interface DvirVehicle { id: string; name?: string | null; tag?: string | null; siteId?: string | null; siteTimeZone?: string | null }

/** GET /fleet/dvir/start/{assetId} (D3). */
export interface DvirStart {
  vehicle: DvirVehicle;
  holds?: DvirHold[] | null;
  lastReport?: { id: string; occurredAt?: string | null; checkKind?: string | null; defects?: DvirDefect[] | null; certifications?: DvirCertification[] | null } | null;
  reviewRequired?: boolean | null;
  noDefectAllowed?: boolean | null;
  lateMarginMinutes?: number | null;
  futureToleranceMinutes?: number | null;
  groups?: DvirGroup[] | null;
  reportedByOthers?: { open?: number | string | null } | null;
  pinHelp?: string | null;
  starterLabel?: string | null;
}

/** POST /fleet/dvir 201 (D2). */
export interface DvirPosted {
  id: string; status?: string; occurredAt?: string; recordedAt?: string; lateEntry?: boolean; usedBeforeReport?: boolean; checkKind?: string;
  defects?: DvirDefect[]; holds?: { id: string }[]; workOrders?: { id: string; number?: string | null }[]; nextAction?: string | null;
}

/** GET /fleet/dvir/{id} (D3, the driver limited view; the certify screen reads the same answer). */
export interface DvirReport {
  id: string; status?: string | null; assetId?: string | null; vehicle?: DvirVehicle | null; vehicleName?: string | null; siteId?: string | null;
  occurredAt?: string | null; recordedAt?: string | null; lateEntry?: boolean | null; lateReason?: string | null; usedBeforeReport?: boolean | null;
  checkKind?: string | null; meterReading?: string | number | null; driverName?: string | null; driverUserId?: string | null; reportedByName?: string | null;
  source?: string | null; defects?: DvirDefect[] | null; certifications?: DvirCertification[] | null; reviews?: DvirReview[] | null;
  holds?: DvirHold[] | null; reviewRequired?: boolean | null;
}

/** GET /fleet/dvir/mine (D3). */
export interface DvirMineRow {
  id: string; vehicleName?: string | null; occurredAt?: string | null; recordedAt?: string | null; checkKind?: string | null; defectCount?: number | null;
  holdsActive?: number | null; lateEntry?: boolean | null;
}

/** GET /fleet/dvir shop list (D3). */
export interface DvirShopRow {
  id: string; vehicleName?: string | null; tag?: string | null; assetId?: string | null; occurredAt?: string | null; recordedAt?: string | null; driverName?: string | null;
  checkKind?: string | null; defectCount?: number | null; lateEntry?: boolean | null; held?: boolean | null; awaitingSecondCertifier?: boolean | null;
  reviewsOutstanding?: boolean | number | null;
}

/** GET /fleet/settings (D6). */
export interface FleetSettingDraft {
  id: string; value: unknown; reason?: string | null; effectiveFrom?: string | null; status?: string | null; draftedBy?: string | null; draftedByName?: string | null;
  siteId?: string | null;
}
export interface FleetSettingRow { key: string; value: unknown; source?: string | null; siteId?: string | null; drafts?: FleetSettingDraft[] | null }

/** The label of a group: the server's, else the product's fallback, else the code. */
export function groupLabel(code: string, groups?: DvirGroup[] | null): string {
  return groups?.find((g) => g.code === code)?.label || flt.groups[code] || code;
}

/** The group list the form shows: the server's (pack data), else the twelve codes. */
export function groupsOf(start: DvirStart | null | undefined): DvirGroup[] {
  const list = start?.groups;
  return list?.length ? list : DVIR_GROUPS.map((code) => ({ code, label: flt.groups[code], reviewFirst: null }));
}

/** Minutes from the inspection to now (negative when the inspection time is in the future). */
export function minutesSince(occurredIso: string | null, nowMs: number): number {
  if (!occurredIso) return 0;
  const t = Date.parse(occurredIso);
  return Number.isNaN(t) ? 0 : (nowMs - t) / 60_000;
}

/** FLT-26: a late entry when the inspection was MORE than the margin ago (the exact margin is not late; the server rules the same). */
export function isLate(occurredIso: string | null, nowMs: number, marginMinutes: number | null | undefined): boolean {
  if (!occurredIso || marginMinutes === null || marginMinutes === undefined) return false;
  return minutesSince(occurredIso, nowMs) > marginMinutes;
}

/** FLT-26: an inspection time more than the tolerance (default 2 minutes) after now. */
export function isFuture(occurredIso: string | null, nowMs: number, toleranceMinutes: number | null | undefined): boolean {
  if (!occurredIso) return false;
  return -minutesSince(occurredIso, nowMs) > (toleranceMinutes ?? 2);
}

/** One defect as the form holds it (one per group marked Defect). */
export interface DefectDraft { groupCode: string; item: string; description: string }

/** The POST /fleet/dvir body (D2); the PIN only when one was typed; the check kind from the defects. */
export function dvirBody(x: {
  assetId: string; occurredAt: string | null; results: Record<string, 'ok' | 'defect' | ''>; defects: DefectDraft[]; meter: string; lateReason: string;
  pin: string | null; groups: string[];
}): Record<string, unknown> {
  const defects = x.defects.filter((d) => x.results[d.groupCode] === 'defect');
  return {
    assetId: x.assetId,
    occurredAt: x.occurredAt,
    checkKind: defects.length ? 'defects_found' : 'no_defect',
    groups: x.groups.map((g) => ({ groupCode: g, result: x.results[g] === 'defect' ? 'defect' : 'ok' })),
    defects: defects.map((d) => ({ groupCode: d.groupCode, item: d.item.trim() || null, description: d.description.trim(), unitAssetId: null, photoFileId: null })),
    meterReading: x.meter.trim() || null,
    lateReason: x.lateReason.trim() || null,
    signature: { pin: x.pin || null, confirm: true },
  };
}

/** The odometer typed as text (decimal, never a JSON number): '' or digits with an optional decimal part. */
export function meterValid(raw: string): boolean {
  const v = raw.trim();
  return !v || /^\d+(\.\d+)?$/.test(v);
}

/** The coded refusal of a failed call: its code and the screen's sentence for it (the server's sentence when the code is unknown here). */
export function refusalOf(e: unknown, fallback: string): { code: string | null; text: string } {
  const r = refusal(e);
  const code = r.code ?? (e instanceof ApiError && e.status === 503 ? 'unavailable' : null);
  return { code: r.code, text: (code && flt.codes[code]) || r.detail || (e instanceof ApiError && e.status === 0 ? flt.common.notSaved : fallback) };
}

/** The value of a setting as the screen shows it. */
export function settingText(key: string, value: unknown): string {
  if (value === null || value === undefined || value === '') return flt.common.dash;
  switch (settingKind(key)) {
    case 'bool': return value === true || value === 'true' ? flt.settings.on : flt.settings.off;
    case 'mode': return flt.settings.modes[String(value)] ?? String(value);
    default: return String(value);
  }
}

/** A typed setting value read for the PUT body (D6): a boolean, a whole number, a mode code or a text; an error sentence when invalid. */
export function parseSetting(key: string, raw: string): { value: unknown } | { error: string } {
  const v = raw.trim();
  switch (settingKind(key)) {
    case 'bool':
      return v === 'true' || v === 'false' ? { value: v === 'true' } : { error: flt.settings.valueInvalid };
    case 'int': {
      if (!/^\d+$/.test(v)) return { error: flt.settings.intRange };
      const n = Number(v);
      return n <= 1440 ? { value: n } : { error: flt.settings.intRange };
    }
    case 'mode':
      return v === 'per_report' || v === 'per_defect' ? { value: v } : { error: flt.settings.valueInvalid };
    default:
      if (!v) return { error: flt.settings.valueInvalid };
      return v.length > 200 ? { error: flt.settings.textLong } : { value: v };
  }
}

/** The site-local date (yyyy-MM-dd) of an instant in an IANA zone. */
export function siteDate(nowMs: number, zone: string): string {
  try {
    return new Intl.DateTimeFormat('en-CA', { timeZone: zone || 'UTC', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date(nowMs));
  } catch {
    return new Date(nowMs).toISOString().slice(0, 10);
  }
}

/** A count that may come as a number or a string (D3 reportedByOthers.open). */
export const countOf = (v: number | string | null | undefined): number => {
  const n = typeof v === 'string' ? Number(v) : (v ?? 0);
  return Number.isFinite(n) ? n : 0;
};

/** The work order is Completed (status code completed, any case). */
export const woCompleted = (status: string | null | undefined): boolean => (status ?? '').toLowerCase() === 'completed';
