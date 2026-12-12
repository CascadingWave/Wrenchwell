import { p4 } from './parts-r4-strings';

/**
 * Run 5 R4b models of counts and calibration: camelCase of the backend records as built (Modules.Inventory CountService.cs CountLineView,
 * CountSheetView, CountReviewLine, CountReviewView, CountListRow; CalibrationService.cs CalibrationPointView, CalibrationView,
 * CalibrationListRow, MeasuringInstrumentView) and the pure logic of the screens. The server owns every rule: blind sheets (K230), who may
 * decide (K231, allowedActions and callerCounted), the calibration result (pass, adjusted, fail) and the sealing (K228).
 */

/** A line as the counter sees it (never a system quantity, K230). */
export interface CountLineView {
  id: string; partId: string; partNumber: string; description: string; unitCode: string; binId: string; binCode: string; round: number; recountsLineId: string | null;
  current: boolean; countedQuantity: number | null; countedByName: string | null; countedAt: string | null; recountRequested: boolean; posted: boolean;
}
/** The sheet (GET /inventory/counts/{id}, and the review answer of a counter). */
export interface CountSheetView {
  id: string; number: string; state: string; tier: string; periodKey: string | null; blind: boolean; storeroomId: string; storeroomCode: string; siteId: string;
  scheduledDate: string; note: string | null; plannedActorKind: string; plannedByName: string | null; createdAt: string; startedAt: string | null; startedByName: string | null;
  submittedAt: string | null; submittedByName: string | null; approvedAt: string | null; approvedByName: string | null; waiveNote: string | null; rejectedAt: string | null;
  rejectedByName: string | null; rejectedReason: string | null; postedAt: string | null; postedByName: string | null; cancelledAt: string | null; cancelledByName: string | null;
  cancelledReason: string | null; callerCounted: boolean; lines: CountLineView[]; allowedActions: string[]; rowVersion: number;
}
/** A variance line (only for a person who counted no line on a Submitted or later sheet). varianceValueUsd only with view_costs. */
export interface CountReviewLine {
  id: string; partId: string; partNumber: string; description: string; unitCode: string; binId: string; binCode: string; round: number; current: boolean;
  snapshotQuantity: number; countedQuantity: number | null; countedByName: string | null; expectedQuantity: number | null; varianceQuantity: number | null;
  varianceValueUsd?: number | null; overThreshold: boolean; recountRequested: boolean; adjustTransactionId: string | null;
}
export interface CountReviewView { sheet: CountSheetView; reviewLines: CountReviewLine[]; variancePercentRule: number; varianceValueUsdRule: number; recountOverThreshold: boolean }
export interface CountListRow {
  id: string; number: string; state: string; tier: string; periodKey: string | null; blind: boolean; storeroomId: string; storeroomCode: string; siteId: string;
  scheduledDate: string; lineCount: number; countedLines: number; plannedActorKind: string; createdAt: string;
}

export interface CalibrationPointView {
  id: string; pointNo: number; nominalValue: number; unit: string; asFoundValue: number; asLeftValue: number | null; tolerancePlus: number; toleranceMinus: number;
  foundInTolerance: boolean; leftInTolerance: boolean | null;
}
export interface ImpactedWorkOrder { id: string; number: string; title: string; closedAt: string | null }
export interface CalibrationView {
  id: string; number: string; state: string; assetId: string; assetName: string; assetTag: string; siteId: string; performedOn: string; performedByUserId: string | null;
  performedByName: string | null; provider: string | null; standardUsed: string; standardCertificateRef: string | null; certificateFileId: string | null; result: string;
  nextDue: string | null; approvedAt: string | null; approvedBy: string | null; approvedByName: string | null; correctsRecordId: string | null; followUpWorkOrderId: string | null;
  followUpWorkOrderNumber: string | null; note: string | null; createdAt: string; createdBy: string; createdByName: string | null; instrumentStatus: string;
  points: CalibrationPointView[]; impactedWorkOrders: ImpactedWorkOrder[] | null; impactNote: string | null; allowedActions: string[]; rowVersion: number;
}
/** A row of GET /inventory/calibration: a record (rowKind "record"), or an instrument never calibrated (rowKind "instrument", id = the asset id). */
export interface CalibrationListRow {
  id: string; rowKind: string; number: string | null; state: string | null; assetId: string; assetName: string; assetTag: string; siteId: string; siteName: string;
  className: string | null; performedOn: string | null; result: string | null; nextDue: string | null; status: string; followUpWorkOrderId: string | null;
}
export interface MeasuringInstrumentView { id: string; measuringInstrument: boolean; calibrationStatus: string | null }

// ------------------------------------------------------------------------------------------------ pure logic

const SYSTEM_WORDS = ['snapshot', 'expected', 'variance', 'systemquantity', 'systemqty'];

/** Whether a key names a system quantity (K230). */
export const isSystemKey = (k: string) => SYSTEM_WORDS.some((w) => k.toLowerCase().includes(w));

/** The counter's view of a line: counted values only (K230 beats the mockup); the system keys of any object are dropped. */
export function counterLine(l: CountLineView | CountReviewLine): Pick<CountLineView, 'id' | 'partId' | 'partNumber' | 'binId' | 'binCode' | 'round' | 'countedQuantity' | 'recountRequested'> {
  return { id: l.id, partId: l.partId, partNumber: l.partNumber, binId: l.binId, binCode: l.binCode, round: l.round, countedQuantity: l.countedQuantity, recountRequested: l.recountRequested };
}

/** The review answer: the variance view for a non-counter ({ sheet, reviewLines }), else the plain sheet (a counter, K230). */
export function readReview(body: CountReviewView | CountSheetView): { sheet: CountSheetView; reviewLines: CountReviewLine[] | null; recountOverThreshold: boolean } {
  return 'sheet' in body && 'reviewLines' in body
    ? { sheet: body.sheet, reviewLines: body.reviewLines, recountOverThreshold: !!body.recountOverThreshold }
    : { sheet: body as CountSheetView, reviewLines: null, recountOverThreshold: false };
}

/** A counted quantity typed by a person: 0 or more with at most 4 decimals; '' is "not entered". */
export function parseCount(v: string): number | null | 'bad' {
  const t = v.trim();
  if (!t) return null;
  if (!/^\d+(\.\d{1,4})?$/.test(t)) return 'bad';
  return Number(t);
}

export const countProgress = (lines: Pick<CountLineView, 'countedQuantity'>[]) => ({ done: lines.filter((l) => l.countedQuantity !== null && l.countedQuantity !== undefined).length, total: lines.length });

/** The line a scanned or typed code names: the bin code first, then the part number (case ignored). */
export function lineForCode(lines: CountLineView[], code: string): CountLineView | null {
  const c = code.trim().toLowerCase();
  if (!c) return null;
  return lines.find((l) => l.binCode.toLowerCase() === c) ?? lines.find((l) => l.partNumber.toLowerCase() === c) ?? null;
}

/**
 * A decision on a sheet (approve, reject, post, recount, cancel): enabled when the server's allowedActions lists it; otherwise the reason. The
 * server drops approve, reject and post for a person who counted a line (callerCounted), so that reason is named.
 */
export function actionState(s: Pick<CountSheetView, 'allowedActions' | 'callerCounted'>, action: string): { enabled: boolean; why: string | null } {
  if (s.allowedActions.includes(action)) return { enabled: true, why: null };
  const decision = action === 'approve' || action === 'reject' || action === 'post';
  return { enabled: false, why: decision && s.callerCounted ? p4.review.reasons['approver_is_counter'] : p4.review.reasons['missing_count_permission'] };
}

/** Current lines over the threshold not marked for recount: an approval needs a waive note when the rule asks for a recount (409 recount_required). */
export const needsWaive = (lines: CountReviewLine[], recountOverThreshold: boolean) =>
  recountOverThreshold && lines.some((l) => l.current && l.overThreshold && !l.recountRequested);

export interface PointInput { nominal: string; unit: string; asFound: string; asLeft: string; tolPlus: string; tolMinus: string }

/** Field checks of a reading (the server checks again and computes the result). Keys: nominal, unit, asFound, asLeft, tolPlus, tolMinus. */
export function pointErrors(p: PointInput): Record<string, 'number' | 'tol' | 'unit'> {
  const e: Record<string, 'number' | 'tol' | 'unit'> = {};
  const num = (v: string) => /^-?\d+(\.\d+)?$/.test(v.trim());
  if (!num(p.nominal)) e['nominal'] = 'number';
  if (!p.unit.trim()) e['unit'] = 'unit';
  if (!num(p.asFound)) e['asFound'] = 'number';
  if (p.asLeft.trim() && !num(p.asLeft)) e['asLeft'] = 'number';
  for (const k of ['tolPlus', 'tolMinus'] as const) if (!num(p[k]) || Number(p[k]) < 0) e[k] = 'tol';
  return e;
}

export const calTone = (s: string | null | undefined) => (s === 'overdue' || s === 'fail' ? 'danger' : s === 'due_soon' || s === 'adjusted' || s === 'never' ? 'warning' : s === 'current' || s === 'pass' ? 'success' : 'neutral');

/** The instruments of the list (one per asset, records and never-calibrated instruments alike), for the Instrument select. */
export function instrumentsOf(rows: CalibrationListRow[]): { assetId: string; label: string }[] {
  const seen = new Set<string>();
  const out: { assetId: string; label: string }[] = [];
  for (const r of rows) if (!seen.has(r.assetId)) {
    seen.add(r.assetId);
    out.push({ assetId: r.assetId, label: `${r.assetTag} ${r.assetName}`.trim() });
  }
  return out;
}

/** The point result word from the server's flags (never derived from the numbers here). */
export function pointResult(p: Pick<CalibrationPointView, 'foundInTolerance' | 'leftInTolerance'>): string {
  if (p.foundInTolerance) return p4.record.pointResults['in'];
  return p.leftInTolerance ? p4.record.pointResults['adjusted'] : p4.record.pointResults['out'];
}

/** An export link: the endpoint plus the current filters (empty values dropped). */
export function exportHref(path: string, filters: Record<string, string | number | boolean | null | undefined> = {}): string {
  const q = Object.entries(filters).filter(([, v]) => v !== null && v !== undefined && v !== '' && v !== false).map(([k, v]) => `${encodeURIComponent(k)}=${encodeURIComponent(String(v))}`);
  return `/api/v1${path}${q.length ? '?' + q.join('&') : ''}`;
}

/** No compliance claim in the copy (domain rule): the strings never say "compliant" or "certified". */
export const claimFree = (texts: string[]) => texts.every((t) => !/\bcompliant\b|\bcertified\b/i.test(t));
