import { fmt } from '../../core/i18n';
import { food } from '../../core/strings/food';

/**
 * Run 15 R7 (Pack D Food F2 R7; FDA-31, FDA-36, FDA-40, FDA-41, FDA-42): the pure helpers of the R7 screens. Kept apart from the components so
 * the scan chunk takes the chip words only. The product records and reminds; nothing here judges food, equipment or a control.
 */

/** A chip of the scan landing: a word (never colour alone) and its code. */
export interface ScanChip { code: string; label: string }

/** The R7 additions of GET /scan/resolve (null or absent when the server does not say). */
export interface ScanStatus { calibrationStatus?: string | null; releasePending?: boolean | null }

/** The chips of the scan landing (spec 4.1): the calibration status in words, then "Clean-and-release pending" while it is open. */
export function scanChips(r: ScanStatus | null | undefined): ScanChip[] {
  const out: ScanChip[] = [];
  const st = r?.calibrationStatus;
  if (st) out.push({ code: `calibration_${st}`, label: food.r7.chips[st] ?? st.replace(/_/g, ' ') });
  if (r?.releasePending === true) out.push({ code: 'release_pending', label: food.r7.chips['release'] });
  return out;
}

/** True when the scan has something to read before the asset opens: a calibration status other than in date, or a pending release. */
export function scanNeedsReading(r: ScanStatus | null | undefined): boolean {
  return r?.releasePending === true || (!!r?.calibrationStatus && r.calibrationStatus !== 'current');
}

/** An offer of a source (a step view's offers[], or a layout's draft_offers). */
export interface SourceOffer { recordTypeCode: string; label?: string | null; draftFromUrl?: string | null }

/** POST /pack-records/draft-from and /pack-records/{id}/reclassify and /food/review-tasks/{id}/record answer (FoodRecordAnswer). */
export interface FoodRecordAnswer {
  id: string; recordTypeCode: string; status: string; siteId: string; sourceRef?: string | null; sourceKind?: string | null; sourceId?: string | null; created?: boolean;
}

/** A row of GET /pack-records/by-source. */
export interface BySourceItem {
  id: string; recordTypeCode: string; recordTypeName?: string | null; title: string; status: string; siteId?: string; linkKind?: string; role?: string; createdAt?: string;
}

/** The name of an R7 record type (the offer's own label first). */
export const typeName = (code: string, label?: string | null) => label || food.r7.types[code] || code.replace(/_/g, ' ');

/** The button of an offer: "Start a corrective action", "Start a correction", else "Start a <type> record". */
export function offerButton(o: SourceOffer): string {
  if (o.recordTypeCode === 'fda_corrective_action') return food.r7.offers.startAction;
  if (o.recordTypeCode === 'fda_correction') return food.r7.offers.startCorrection;
  return fmt(food.r7.offers.startOther, { type: typeName(o.recordTypeCode, o.label).toLowerCase() });
}

/** The offers a layout lists (draftOffers or draft_offers: codes or {recordTypeCode}). */
export function layoutOffers(layout: unknown): SourceOffer[] {
  const l = (layout ?? {}) as Record<string, unknown>;
  const raw = l['draftOffers'] ?? l['draft_offers'];
  if (!Array.isArray(raw)) return [];
  return raw.map((x) => (typeof x === 'string' ? { recordTypeCode: x } : (x as SourceOffer))).filter((x) => !!x?.recordTypeCode);
}

const OTHER: Record<string, string> = { fda_correction: 'fda_corrective_action', fda_corrective_action: 'fda_correction' };

/** The type a record can be reclassified to (the other one of the two), else null. */
export function reclassifyTarget(code: string): string | null {
  return OTHER[code] ?? null;
}

export const RECLASSIFY_MIN = 10;
export const RECLASSIFY_MAX = 1000;

/** Client check of the reclassify reason (the server repeats it). */
export function reclassifyErrors(reason: string): Record<string, string> {
  const n = (reason ?? '').trim().length;
  return n < RECLASSIFY_MIN || n > RECLASSIFY_MAX ? { reason: food.r7.reclassify.reasonRequired } : {};
}

/** A review task of the Food pack (its template code). */
export function isFoodReviewTask(t: { templateCode?: string | null }): boolean {
  return (t.templateCode ?? '').startsWith('food.review_');
}

/** The outcome of a Food review task in words ("Reviewed", "Finding recorded"); any other outcome as stored. */
export function reviewOutcomeText(o: string | null | undefined): string {
  return o ? (food.r7.outcomes[o] ?? o) : food.common.dash;
}

/** The code of a refusal body. */
export function codeOfR7(x: unknown): string | null {
  const body = (x as { body?: unknown } | null)?.body as { code?: unknown } | null | undefined;
  return typeof body?.code === 'string' ? body.code : null;
}

/** The addendum path of a sealed refusal (record_sealed_regulated), else null. */
export function addendumPathOf(x: unknown): string | null {
  const body = (x as { body?: unknown } | null)?.body as { addendumPath?: unknown } | null | undefined;
  return typeof body?.addendumPath === 'string' && body.addendumPath ? body.addendumPath : null;
}

/** The readable text of an R7 refusal code, else null. */
export function foodR7Text(x: unknown): string | null {
  const code = codeOfR7(x);
  return code ? (food.r7.codes[code] ?? null) : null;
}

/** The signature answer's warnings (a warn-only qualification gap: the signature went on). */
export function warningsOf(answer: unknown): string[] {
  const w = (answer as { warnings?: unknown } | null)?.warnings;
  return Array.isArray(w) ? w.filter((x): x is string => typeof x === 'string' && !!x) : [];
}
