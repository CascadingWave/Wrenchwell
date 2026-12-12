import { fmt } from '../../core/i18n';
import { food } from '../../core/strings/food';
import { zonedToMs } from '../assets/models';
import { PackNotice, PackNoticeStatement } from '../safety/pack-notice';

/** Run 15 R5 (FDA-01): the notice code of the Food pack (data of the pack; the notice route's data.noticeCode names the same code). */
export const FOOD_NOTICE = 'food_applicability';

/** GET /packs/notices with the R5 content version the notice was read from (FDA-01-AC1). */
export type FoodNotice = PackNotice & { contentVersion?: string | null };

/** Run 15 R5 (spec 4.8): the three Food reports, run through the existing report screen. */
export const FOOD_REPORTS = (['food.unclassified_assets', 'food.part_warnings', 'food.part_approvals'] as const).map((code) => ({
  code, route: `/reports/compliance/${code}`,
}));

/** Run 15 R6 (spec 4.1, 4.5, 4.6): the three R6 Food reports (skipped release steps, facility repairs, instruments with no schedule), same screen. */
export const FOOD_R6_REPORTS = (['food.skipped_release_steps', 'food.facility_repairs', 'food.instruments_no_schedule'] as const).map((code) => ({
  code, route: `/reports/compliance/${code}`,
}));

/** Run 15 R6 (FDA-15, FDA-26; spec 3.1): the protected Food settings in the order shown (a key the server does not list is left out). */
export const FOOD_SETTING_KEYS = ['food.release_verification_required', 'food.calibration_environment_required'];

/** A draft of GET /food/settings (PackSettingView). */
export interface FoodSettingDraft {
  id: string; key: string; siteId: string | null; value: unknown; reason: string | null; effectiveFrom: string | null; status: string; draftedBy: string; draftedByName?: string | null;
}
/** A setting of GET /food/settings (PackSettingItem). */
export interface FoodSettingItem {
  key: string; label: string; type: string; value: unknown; source: string; inForceId: string | null; default: unknown; drafts: FoodSettingDraft[]; locked?: boolean;
}

/** The items of GET /food/settings ({items} or a bare list) in the fixed order; keys the server adds later follow. */
export function foodSettingsOf(body: unknown): FoodSettingItem[] {
  const list = (Array.isArray(body) ? body : ((body as { items?: unknown } | null)?.items ?? [])) as FoodSettingItem[];
  const rank = (k: string) => { const i = FOOD_SETTING_KEYS.indexOf(k); return i < 0 ? FOOD_SETTING_KEYS.length : i; };
  return [...(Array.isArray(list) ? list : [])].map((r) => ({ ...r, drafts: r.drafts ?? [] })).sort((a, b) => rank(a.key) - rank(b.key));
}

/** A setting value in words (on or off for a boolean). */
export function foodSettingText(value: unknown): string {
  if (value === true || value === 'true') return food.settings.on;
  if (value === false || value === 'false') return food.settings.off;
  return value === null || value === undefined || value === '' ? food.common.dash : String(value);
}

/** The Food notice of GET /packs/notices, else null. */
export function foodNoticeOf(list: FoodNotice[] | null | undefined): FoodNotice | null {
  return (list ?? []).find((n) => n.code === FOOD_NOTICE) ?? null;
}

/** The statements of a notice in their groups (statements first, then "Sections not read"); empty groups are left out. */
export function noticeGroups(n: { statements: PackNoticeStatement[] }): { code: 'statement' | 'not_read'; label: string; items: PackNoticeStatement[] }[] {
  const all = n.statements ?? [];
  return [
    { code: 'statement' as const, label: food.home.statements, items: all.filter((s) => s.group !== 'not_read') },
    { code: 'not_read' as const, label: food.home.notRead, items: all.filter((s) => s.group === 'not_read') },
  ].filter((g) => g.items.length);
}

/** An offer of the create answer (confirm-only; R5 creates nothing from it). */
export interface FoodOffer { kind: string; requiresConfirm: boolean; available: boolean }

/** GET /food/broken-parts and the create answer (FDA-11). */
export interface BrokenPart {
  id: string; recordTypeCode: string; siteId: string; assetId: string | null; assetTag: string | null; part: string; kind: string; status: string;
  workOrderId: string | null; note: string | null; occurredAt: string | null; sourceRef: string | null; createdAt: string; createdBy: string;
  offers?: FoodOffer[] | null;
}

/** The values of the broken-part form. */
export interface BrokenPartForm {
  siteId: string; assetId: string; part: string; kind: string; workOrderId?: string; note?: string; occurredAt?: string; clientRecordKey?: string;
}

export const PART_MIN = 3;
export const PART_MAX = 200;
export const NOTE_MAX = 500;

/** Client checks of the form (the server repeats them). */
export function brokenPartErrors(v: BrokenPartForm): Record<string, string> {
  const e: Record<string, string> = {};
  if (!v.siteId) e['siteId'] = food.broken.siteRequired;
  if (!v.assetId) e['assetId'] = food.broken.assetRequired;
  const part = (v.part ?? '').trim();
  if (part.length < PART_MIN || part.length > PART_MAX) e['part'] = food.broken.partRequired;
  if (v.kind !== 'broken' && v.kind !== 'missing') e['kind'] = food.broken.kindRequired;
  if ((v.note ?? '').trim().length > NOTE_MAX) e['note'] = food.broken.noteLong;
  return e;
}

/** POST /food/broken-parts body; occurredAt is the instant of the site-local time (null: now, the database clock). */
export function brokenPartBody(v: BrokenPartForm, zone: string): Record<string, unknown> {
  const note = (v.note ?? '').trim();
  const ms = v.occurredAt ? zonedToMs(v.occurredAt, zone || 'UTC') : NaN;
  return {
    siteId: v.siteId, assetId: v.assetId, part: (v.part ?? '').trim(), kind: v.kind, workOrderId: (v.workOrderId ?? '').trim() || null,
    note: note || null, occurredAt: Number.isNaN(ms) ? null : new Date(ms).toISOString(), clientRecordKey: v.clientRecordKey ?? null,
  };
}

/** A readable line for an offer of the create answer. */
export function offerText(o: FoodOffer): string {
  if (o.kind === 'corrective_action_draft') return o.available ? food.broken.draftAvailable : food.broken.draftNotAvailable;
  return fmt(food.broken.offerOther, { kind: o.kind.replace(/_/g, ' ') });
}

export const kindText = (k: string) => food.broken.kinds[k] ?? k;
export const statusText = (s: string) => food.broken.statuses[s] ?? s;
