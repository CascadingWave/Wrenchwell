import { ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { zonedToMs } from '../assets/models';
import { cal6 } from './cal-r6-strings';

/**
 * Run 15 R6 (FDA-24 to FDA-28; spec Pack D R6 3.2 to 4.10): the calibration profile as the form reads it (GET /inventory/calibration/profile), the
 * record extension and the tolerance-mode points of a profile site, the readable texts of the R6 refusals, the return-to-service refusal shared by
 * every return screen and the PM link. The server owns every rule: what approval needs, the limits and the verdict of each point (the registered
 * tolerance comparison; nothing is computed here), the out-of-service change and the return gate.
 */

export interface CalibrationRoundingSet { code: string; status: string | null; effectiveFrom: string | null; compareRounding: string | null; roundingScale: string | null }
export interface CalibrationProfile {
  applies: boolean; profileCode: string | null; version: string | null; kinds: string[]; requiredFields: Record<string, string[]>; environmentRequired: boolean;
  toleranceModes: string[]; roundingSet: CalibrationRoundingSet | null; returnRequiresPass: boolean;
}
export interface CalibrationExtensionView {
  recordKind: string; occurredAt: string | null; lateEntry: boolean; lateReason: string | null; procedureDocumentRevisionId: string | null; procedureText: string | null;
  standardAssetId: string | null; standardAssetTag: string | null; standardCertExpiry: string | null; environmentText: string | null; adjustmentMade: boolean | null;
  correctionReason: string | null; sourceWorkOrderId: string | null; pmCycleId: string | null; profileCode: string | null; profileVersion: string | null;
  /** Run 16 R5 (FX16-44): the document of the stored method revision, when the reader may see it (absent or null otherwise). */
  procedureDocumentId?: string | null; procedureDocumentTitle?: string | null; procedureDocumentRevisionNo?: number | null;
}
/** The R6 fields of a point view (null on a legacy plus and minus point). */
export interface CalibrationPointR6 {
  toleranceMode?: string | null; toleranceInput?: number | null; span?: number | null; foundLimit?: number | null; leftLimit?: number | null; foundRunId?: string | null;
  leftRunId?: string | null; foundFormulaText?: string | null; leftFormulaText?: string | null;
}

export const NO_PROFILE: CalibrationProfile = {
  applies: false, profileCode: null, version: null, kinds: [], requiredFields: {}, environmentRequired: false, toleranceModes: [], roundingSet: null, returnRequiresPass: false,
};

/** The profile answer with absent lists made empty (an older server or no pack: applies false). */
export function profileOf(body: unknown): CalibrationProfile {
  const b = (body && typeof body === 'object' ? body : {}) as Partial<CalibrationProfile>;
  return {
    ...NO_PROFILE, ...b, applies: b.applies === true, kinds: Array.isArray(b.kinds) ? b.kinds : [], toleranceModes: Array.isArray(b.toleranceModes) ? b.toleranceModes : [],
    requiredFields: b.requiredFields && typeof b.requiredFields === 'object' ? b.requiredFields : {}, environmentRequired: b.environmentRequired === true,
    roundingSet: b.roundingSet ?? null, returnRequiresPass: b.returnRequiresPass === true,
  };
}

export interface Required { occurredAt: boolean; procedure: boolean; standard: boolean; adjustment: boolean; asLeft: boolean; environment: boolean }

/** What the profile asks for at approval for a record kind (the adjustment choice and the as-left only for a calibration). */
export function requiredOf(p: CalibrationProfile, kind: string): Required {
  const f = p.requiredFields[kind] ?? [];
  const cal = kind === 'calibration';
  return {
    occurredAt: f.includes('occurred_at'), procedure: f.includes('procedure'), standard: f.includes('reference_standard'), adjustment: cal && f.includes('adjustment_choice'),
    asLeft: cal && f.includes('as_left'), environment: p.environmentRequired,
  };
}

/** The extension fields of the form (text as typed; adjustmentMade is '' | 'yes' | 'no'). */
export interface ExtForm {
  recordKind: string; occurredAt?: string; lateReason?: string; procedureText?: string; standardAssetId?: string; standardCertExpiry?: string; environmentText?: string;
  adjustmentMade?: string; correctionReason?: string; sourceWorkOrderId?: string;
  /** Run 16 R5 (FX16-44): the chosen approved revision of the method document (blank: none). */
  procedureDocumentRevisionId?: string;
}

const blankToNull = (v: string | null | undefined) => (v ?? '').trim() || null;

/** The extension of the record body; occurredAt is the instant of the site-local time (null when blank). */
export function extensionBody(f: ExtForm, zone: string): Record<string, unknown> {
  const ms = f.occurredAt ? zonedToMs(f.occurredAt, zone || 'UTC') : NaN;
  return {
    recordKind: f.recordKind || null, occurredAt: Number.isNaN(ms) ? null : new Date(ms).toISOString(), lateReason: blankToNull(f.lateReason), procedureDocumentRevisionId: blankToNull(f.procedureDocumentRevisionId),
    procedureText: blankToNull(f.procedureText), standardAssetId: blankToNull(f.standardAssetId), standardCertExpiry: blankToNull(f.standardCertExpiry),
    environmentText: blankToNull(f.environmentText), adjustmentMade: f.adjustmentMade === 'yes' ? true : f.adjustmentMade === 'no' ? false : null,
    correctionReason: blankToNull(f.correctionReason), sourceWorkOrderId: blankToNull(f.sourceWorkOrderId),
  };
}

/** Client checks of the extension (the server repeats them): the lengths, the late reason when given, the correction reason of a correction. */
export function extErrors(f: ExtForm, correcting: boolean): Record<string, string> {
  const e: Record<string, string> = {};
  const len = (v: string | undefined) => (v ?? '').trim().length;
  if (len(f.procedureText) > 300) e['procedureText'] = cal6.record.procedure;
  if (len(f.environmentText) > 300) e['environmentText'] = cal6.record.environment;
  if (len(f.lateReason) > 0 && (len(f.lateReason) < 3 || len(f.lateReason) > 500)) e['lateReason'] = cal6.record.correctionRequired;
  if (correcting && (len(f.correctionReason) < 3 || len(f.correctionReason) > 500)) e['correctionReason'] = cal6.record.correctionRequired;
  return e;
}

export interface TolInput { mode: string; value: string; span: string }

/** Client checks of a point's tolerance: a mode, a number of 0 or more (a percentage 0 to 100 with at most 4 decimals), a span for percent of span. */
export function tolErrors(t: TolInput): Record<string, 'mode' | 'value' | 'percent' | 'span'> {
  const e: Record<string, 'mode' | 'value' | 'percent' | 'span'> = {};
  if (!t.mode) {
    e['mode'] = 'mode';
    return e;
  }
  const v = t.value.trim();
  if (!/^\d+(\.\d{1,6})?$/.test(v)) e['value'] = 'value';
  else if (t.mode !== 'absolute' && (Number(v) > 100 || !/^\d+(\.\d{1,4})?$/.test(v))) e['value'] = 'percent';
  if (t.mode === 'percent_of_span') {
    const s = t.span.trim();
    if (!/^\d+(\.\d+)?$/.test(s) || Number(s) <= 0) e['span'] = 'span';
  }
  return e;
}

/** The R6 fields of a point body: the mode, the tolerance as TEXT (the server parses it exactly), the span; the legacy plus and minus stay null. */
export function toleranceBody(t: TolInput): { toleranceMode: string; toleranceValue: string; span: number | null; tolerancePlus: null; toleranceMinus: null } {
  const span = t.mode === 'percent_of_span' && t.span.trim() ? Number(t.span.trim()) : null;
  return { toleranceMode: t.mode, toleranceValue: t.value.trim(), span, tolerancePlus: null, toleranceMinus: null };
}

const bodyOf = (x: unknown): Record<string, unknown> => (x instanceof ApiError && x.body && typeof x.body === 'object' ? (x.body as Record<string, unknown>) : {});
const codeOfX = (x: unknown): string => {
  const c = bodyOf(x)['code'];
  const p = x instanceof ApiError ? (x.problem as unknown as { code?: unknown } | null) : null;
  return typeof c === 'string' ? c : typeof p?.code === 'string' ? p.code : '';
};

/** The missing list of an approval refusal (body.missing), else []. */
export function missingOf(x: unknown): string[] {
  const m = bodyOf(x)['missing'];
  return Array.isArray(m) ? m.filter((v): v is string => typeof v === 'string') : [];
}

/** Readable text of an R6 refusal: the profile's missing list, or the sentence of a known code; null for anything else. */
export function calR6Text(x: unknown): string | null {
  const missing = missingOf(x);
  if (missing.length) return `${cal6.record.missingTitle} ${missing.map((c) => cal6.record.missing[c] ?? c.replace(/_/g, ' ')).join('; ')}.`;
  const code = codeOfX(x);
  return cal6.record.codes[code] ?? (code && cal6.record.missing[code] ? `${cal6.record.missingTitle} ${cal6.record.missing[code]}.` : null);
}

export const RETURN_REQUIRES_CALIBRATION = 'return_requires_calibration';

/** The link to record a calibration for an instrument (the calibration list when the instrument is not known on the screen). */
export function recordCalibrationLink(assetId: string | null): { label: string; route: string[]; queryParams: Record<string, string> } {
  return assetId ? { label: cal6.ret.record, route: ['/parts/calibration/new'], queryParams: { assetId } } : { label: cal6.ret.record, route: ['/parts/calibration'], queryParams: {} };
}

/** 409 return_requires_calibration on a return screen: the readable text and the link to record a calibration; else null. */
export function returnCalibrationRefusal(x: unknown, assetId: string | null): { text: string; route: string[]; queryParams: Record<string, string> } | null {
  if (!(x instanceof ApiError) || codeOfX(x) !== RETURN_REQUIRES_CALIBRATION) return null;
  const l = recordCalibrationLink(assetId);
  return { text: cal6.ret.refused, route: l.route, queryParams: l.queryParams };
}

const num = (n: number | null | undefined) => (typeof n === 'number' ? String(n) : '');

/** A point's tolerance as entered: the mode and the value (the span named for percent of span); the legacy point as +plus / -minus. */
export function toleranceText(p: CalibrationPointR6 & { tolerancePlus: number; toleranceMinus: number; unit?: string }): string {
  if (!p.toleranceMode) return `+${num(p.tolerancePlus)} / -${num(p.toleranceMinus)}`;
  const mode = cal6.record.modeShort[p.toleranceMode] ?? p.toleranceMode;
  const value = p.toleranceMode === 'absolute' ? `${num(p.toleranceInput)} ${p.unit ?? ''}`.trim() : num(p.toleranceInput);
  return p.toleranceMode === 'percent_of_span' ? fmt(cal6.record.toleranceSpan, { value, mode, span: num(p.span) }) : fmt(cal6.record.toleranceLine, { value, mode });
}

/** The PM body key: always on a new PM; on an edit only when the person changed it (an absent key keeps the stored value). */
export function completesBody(chosen: string, stored: string | null | undefined, isNew: boolean): { completesCalibrationKind?: string | null } {
  const v = chosen || null;
  if (!isNew && v === (stored ?? null)) return {};
  return { completesCalibrationKind: v };
}

/** 422 completes_record_requires_instrument as a readable sentence (with the count), else null. */
export function completesRefusal(x: unknown): string | null {
  if (codeOfX(x) !== 'completes_record_requires_instrument') return null;
  const count = bodyOf(x)['count'];
  return typeof count === 'number' ? fmt(cal6.pm.requiresInstrument, { count }) : cal6.pm.requiresInstrumentNoCount;
}

// ------------------------------------------------------------------ Run 16 R5 (FX16-44): the method document revision picker

/** The approved revisions of a document detail (GET /documents/{id}), newest first: the only ones a record may name. */
export function approvedRevisions(detail: unknown): { id: string; revisionNo: number }[] {
  const revs = (detail as { revisions?: unknown } | null | undefined)?.revisions;
  if (!Array.isArray(revs)) return [];
  return revs
    .map((x) => x as { id?: unknown; revisionNo?: unknown; state?: unknown })
    .filter((x) => x.state === 'approved' && typeof x.id === 'string' && typeof x.revisionNo === 'number')
    .map((x) => ({ id: x.id as string, revisionNo: x.revisionNo as number }))
    .sort((a, b) => b.revisionNo - a.revisionNo);
}

/** "{title}, revision {n}": the line of a method document revision. */
export function revisionSummary(title: string, n: number | string): string {
  return fmt(cal6.record.methodRevisionLine, { title, n });
}
