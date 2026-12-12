import { fmt } from '../../core/i18n';
import { w6 } from '../../core/strings/work-orders-r6a';
import type { ExecuteView } from './models-r4b';

/**
 * F99 implicit start (Closeout spec 11): an Approved, Planned or Scheduled order the caller may start, whose start gate has nothing to
 * acknowledge (no unread safety items, no missing permit or before-start step): the first result or the closeout performs the start.
 */
export function implicitStartEligible(v: ExecuteView | null | undefined): boolean {
  if (!v || !['approved', 'planned', 'scheduled'].includes(v.status)) return false;
  if (!(v.allowedTransitions ?? []).includes('start')) return false;
  const sf = v.safety;
  if (sf?.items?.length && !sf.acknowledged) return false;
  if (sf?.gate?.ready === false || (sf?.gate?.missing ?? []).length) return false;
  return true;
}

// ---------- Run 3 R6a (contract F90-F103): closeout, verify, cost, out of service. API shapes: backend tests Run3/R6aQa.cs H1-H19 ----------

export const NOT_AVAILABLE = w6.notAvailable;
export const PARTS_NOT_INCLUDED = w6.partsNotIncluded;
export const SIGNATURE_NEEDED = w6.signatureNeeded;
export const VERIFICATION_NEEDED = w6.verificationNeeded;
export const A_DIFFERENT_PERSON = w6.differentPerson;
export const NOT_SAVED_OFFLINE = w6.notSavedOffline;
/** Spec 8.3: the "Other" text of a failure field is capped (WOM-20). */
export const OTHER_TEXT_MAX = 200;
/** The code of the "Other" value of each failure list (H12). */
export const OTHER_FAILURE_CODE = 'other';

/** The failure fields of an asset line, in the order the screen shows them (F97; mechanism optional). */
export const FAILURE_KINDS = ['observed_failure', 'cause', 'mechanism', 'failed_component', 'how_detected', 'remedy'] as const;
export type FailureKind = (typeof FAILURE_KINDS)[number];
export const REQUIRED_FAILURE_KINDS: readonly FailureKind[] = ['observed_failure', 'cause', 'failed_component', 'how_detected', 'remedy'];

/** Closeout settings limits (spec 7): the screen checks them, the server repeats the check. */
export const REOPEN_WINDOW_RANGE = { min: 1, max: 365 } as const;
export const FAILURE_FIELDS_RANGE = { min: 1, max: FAILURE_KINDS.length } as const;
export const LOW_RISK_RANK_RANGE = { min: 1, max: 99 } as const;

/** observed_failure -> observedFailure (the body's field stem). */
export function kindStem(kind: string): string {
  return kind.replace(/_([a-z])/g, (_, c: string) => c.toUpperCase());
}

// ---------- the closeout view (H3) ----------

export interface MissingItem {
  code?: string | null;
  field?: string | null;
  lineId?: string | null;
  message?: string | null;
}

export interface CloseoutRound {
  id: string;
  roundNo?: number | null;
  level?: string | null;
  finding?: string | null;
  whatWasDone?: string | null;
  completionNote?: string | null;
  verificationMode?: string | null;
  verificationReason?: string | null;
  state?: string | null;
  completedBy?: string | null;
  completedByName?: string | null;
  completedAt?: string | null;
  selfCertReason?: string | null;
  exceptionKind?: string | null;
  remoteMethod?: string | null;
  remoteMethodLabel?: string | null;
  remoteAt?: string | null;
  returnReason?: string | null;
  verifierUserId?: string | null;
  verifierName?: string | null;
  verifiedAt?: string | null;
  completerSignature?: { signerName?: string | null; meaning?: string | null; signedAt?: string | null } | null;
  assetFailures?: AssetFailureView[] | null;
}

/** The failure data of one asset line as the server shows it (labels, when it sends them). */
export interface AssetFailureView {
  lineId?: string | null;
  assetName?: string | null;
  assetTag?: string | null;
  [key: string]: unknown;
}

export interface VerifierCandidate {
  userId?: string | null;
  name?: string | null;
  eligible?: boolean | null;
  reason?: string | null;
}

/** An open out-of-service episode of an asset of the order (CloseoutView.openEpisodes); thisOrder false = opened by another order. */
export interface OutOfServiceEpisode {
  assetId: string;
  assetName?: string | null;
  workOrderId?: string | null;
  thisOrder?: boolean | null;
  lowRisk?: boolean | null;
  open?: boolean | null;
  since?: string | null;
  reason?: string | null;
}

export interface CloseoutView {
  workOrderId?: string | null;
  status?: string | null;
  current?: CloseoutRound | null;
  rounds?: CloseoutRound[] | null;
  level?: string | null;
  failureRequired?: boolean | null;
  /** Lines whose failure data is required, when the server names them (regulated: assets with a failed result). */
  failureLineIds?: string[] | null;
  failureFieldsMax?: number | null;
  /** The failure kinds shown (closeout.failure_fields_max applied by the server) and the required ones among them. */
  failureKinds?: string[] | null;
  requiredFailureKinds?: string[] | null;
  threeTapBlockers?: string[] | null;
  mayComplete?: boolean | null;
  mayVerifyRemote?: boolean | null;
  mayReturn?: boolean | null;
  mayClose?: boolean | null;
  openEpisodes?: OutOfServiceEpisode[] | null;
  /** Run 13 R3 (FLT-42, FL19): the overdue regulated items in words (null when none). */
  overdueRegulatedPm?: string | null;
  /** Run 13 R3 (FLT-42): the overdue regulated items of the order's assets, evaluated now. */
  overdueRegulated?: { kind: string; name: string; dueLocalDate: string; hardMaxLocalDate: string | null; daysOverdue: number; refId: string; pastHardMax: boolean }[];
  rowVersion?: number | null;
  verificationMode?: string | null;
  verificationReason?: string | null;
  missing?: MissingItem[] | null;
  threeTap?: boolean | null;
  mayVerify?: boolean | null;
  verifyRefusal?: { code?: string | null; reason?: string | null } | null;
  verifiers?: VerifierCandidate[] | null;
  /** H19: absent = a signature is sent. */
  signatureRequired?: boolean | null;
  selfCertify?: boolean | null;
  lateEntryRequired?: boolean | null;
  outOfService?: OutOfServiceEpisode[] | null;
  remoteAllowed?: boolean | null;
}

export interface FailureCode {
  id: string;
  kind: string;
  code: string;
  label: string;
  assetClassId?: string | null;
  active?: boolean | null;
  system?: boolean | null;
  sortOrder?: number | null;
}

// ---------- the form ----------

export interface CloseoutForm {
  finding: 'nothing_found' | 'found' | null;
  whatWasDone: string;
  completionNote: string;
  selfCertReason: string;
}

/** Nothing pre-selected (PD15): the finding is null until the person chooses (the 3-tap path fills it from tap 1). */
export function emptyCloseoutForm(): { finding: null; whatWasDone: ''; completionNote: ''; selfCertReason: '' } {
  return { finding: null, whatWasDone: '', completionNote: '', selfCertReason: '' };
}

function blankToNull(v: string | null | undefined): string | null {
  const t = (v ?? '').trim();
  return t ? t : null;
}

/** One asset line's failure data for the closeout body (H1): blank Other text is null; Unknown sends no time. */
export function failureBody(lineId: string, picks: Partial<Record<string, string | null>>, other: Partial<Record<string, string>>, unknownTime: boolean,
  occurredAt: string | null): Record<string, unknown> {
  const out: Record<string, unknown> = { lineId };
  for (const k of FAILURE_KINDS) out[`${kindStem(k)}Id`] = picks[k] || null;
  for (const k of FAILURE_KINDS) out[`${kindStem(k)}OtherText`] = blankToNull(other[k]);
  out['failureOccurredAt'] = unknownTime ? null : occurredAt || null;
  out['failureTimeUnknown'] = unknownTime;
  return out;
}

/** POST /work-orders/{id}/closeout (H1): blank texts are null. */
export function closeoutBody(form: CloseoutForm, failures: object[], signature: ({ meaning: string } & Record<string, unknown>) | null,
  late: { occurredAt: string | null; lateReason: string | null } = { occurredAt: null, lateReason: null }) {
  return {
    finding: form.finding, whatWasDone: blankToNull(form.whatWasDone), completionNote: blankToNull(form.completionNote), assetFailures: failures,
    selfCertReason: blankToNull(form.selfCertReason), signature, occurredAt: late.occurredAt, lateReason: blankToNull(late.lateReason),
  };
}

export function otherTextValid(text: string | null | undefined): boolean {
  return (text ?? '').length <= OTHER_TEXT_MAX;
}

/** "Choose the observed failure" from a code, when the server gave no sentence. */
function codeWords(code: string): string {
  if (code === 'signature') return SIGNATURE_NEEDED;
  if (code === 'verification') return VERIFICATION_NEEDED;
  const kind = w6.kinds[code] ?? w6.kinds[code.replace(/Id$/, '').replace(/[A-Z]/g, (c) => '_' + c.toLowerCase())];
  if (kind) return fmt(w6.closeout.choiceRequired, { kind, asset: '' }).replace(' ()', '');
  const known = w6.missingCodes[code];
  if (known) return known;
  const words = code.replace(/[_.-]+/g, ' ').trim();
  return words ? words.charAt(0).toUpperCase() + words.slice(1) : '';
}

/** The "What is missing" list in words: the server's sentence when given, else the words for the code; never an empty line. */
export function missingWords(missing: readonly MissingItem[] | null | undefined): string[] {
  return (missing ?? [])
    .map((m) => {
      const msg = (m.message ?? '').trim();
      if (msg) return msg;
      return codeWords((m.code ?? m.field ?? '').trim());
    })
    .filter((s) => !!s);
}

/** The separation refusal in one sentence: the server's words, or the rule when it gave none (never another person's name of our own). */
export function refusalText(problem: { code?: string | null; reason?: string | null; detail?: string | null } | null | undefined): string {
  const r = (problem?.reason ?? '').trim() || (problem?.detail ?? '').trim();
  return r || A_DIFFERENT_PERSON;
}

/**
 * Run 15 R6 (FDA-15; spec Pack D R6 4.2): the sentence of a 403 wo_separation_of_duties (the server's reason, for example "The food-contact release
 * setting requires a second person.", else its detail); null for any other answer.
 */
export function separationText(x: unknown): string | null {
  const e = x as { status?: number; body?: unknown; problem?: { detail?: string | null; code?: string } | null } | null;
  const body = (e?.body && typeof e.body === 'object' ? e.body : {}) as { code?: string; reason?: string | null; detail?: string | null };
  const code = body.code ?? e?.problem?.code ?? null;
  if (code !== 'wo_separation_of_duties') return null;
  return refusalText({ code, reason: body.reason ?? null, detail: e?.problem?.detail ?? body.detail ?? null });
}

/** POST /work-orders/{id}/verify-remote (H5). */
export function remoteBody(method: string, at: string, reason: string, rowVersion: number, factors: Record<string, unknown> = {}) {
  return { method, at, reason, signature: { meaning: 'Verified', ...factors }, rowVersion };
}

/** A write's outcome: no answer or a server failure is "Not saved" (Retry, never "Completed"); 2xx saved; any other answer refused. */
export function saveState(status: number | 'offline'): 'saved' | 'not_saved' | 'refused' {
  if (status === 'offline' || status === 0 || status >= 500) return 'not_saved';
  if (status >= 200 && status < 300) return 'saved';
  return 'refused';
}

// ---------- cost (F96, H11) ----------

export interface CostView {
  laborCost?: number | null;
  partsCost?: number | null;
  otherCost?: number | null;
  totalCost?: number | null;
  currency?: string | null;
  entriesWithoutRate?: number | null;
  incompleteCost?: boolean | null;
  frozen?: boolean | null;
  frozenAt?: string | null;
}

/** H11 allows *Usd names: read either, never invent a number. */
export function costOf(body: unknown): CostView | null {
  if (!body || typeof body !== 'object') return null;
  const b = body as Record<string, unknown>;
  const num = (a: string): number | null => {
    const v = b[a] ?? b[`${a}Usd`];
    return typeof v === 'number' ? v : null;
  };
  const without = b['entriesWithoutRate'] ?? b['rateMissingCount'];
  return {
    laborCost: num('laborCost'), partsCost: num('partsCost'), otherCost: num('otherCost'), totalCost: num('totalCost'),
    currency: typeof b['currency'] === 'string' ? (b['currency'] as string) : null,
    entriesWithoutRate: typeof without === 'number' ? without : null,
    incompleteCost: b['incompleteCost'] === true,
    frozen: b['frozen'] === true,
    frozenAt: typeof b['frozenAt'] === 'string' ? (b['frozenAt'] as string) : null,
  };
}

/** '$80.00'; a missing amount is NOT_AVAILABLE, never a zero. */
export function usd(v: number | null | undefined): string {
  if (v === null || v === undefined || !Number.isFinite(v)) return NOT_AVAILABLE;
  return `${v < 0 ? '-' : ''}$${Math.abs(v).toFixed(2)}`;
}

/** The cost panel rows: Labour, Parts (always Not available), Other, Total (Parts not included). A failed load shows no rows. */
export function costRows(cost: CostView | null | undefined): { label: string; amount: string; note?: string }[] {
  if (!cost) return [];
  const n = cost.entriesWithoutRate;
  const labourNote = typeof n === 'number' && n > 0 ? (n === 1 ? w6.cost.withoutRateOne : fmt(w6.cost.withoutRate, { n })) : undefined;
  return [
    { label: w6.cost.labour, amount: usd(cost.laborCost), ...(labourNote ? { note: labourNote } : {}) },
    { label: w6.cost.parts, amount: NOT_AVAILABLE },
    { label: w6.cost.other, amount: usd(cost.otherCost) },
    { label: w6.cost.total, amount: usd(cost.totalCost), note: PARTS_NOT_INCLUDED },
  ];
}

// ---------- the client's own check before Confirm ----------

export interface LineFailureDraft {
  picks: Partial<Record<string, string | null>>;
  other: Partial<Record<string, string>>;
  unknownTime: boolean;
  occurredAt: string;
}

export function emptyLineDraft(): LineFailureDraft {
  return { picks: {}, other: {}, unknownTime: false, occurredAt: '' };
}

/** The failure kinds shown (capped by closeout.failure_fields_max, spec 7; required kinds first so a cap never hides one). */
export function shownKinds(max: number | null | undefined): FailureKind[] {
  const cap = typeof max === 'number' && max >= FAILURE_FIELDS_RANGE.min ? Math.min(max, FAILURE_KINDS.length) : FAILURE_KINDS.length;
  const order: FailureKind[] = [...REQUIRED_FAILURE_KINDS, 'mechanism'];
  const keep = new Set(order.slice(0, Math.max(cap, REQUIRED_FAILURE_KINDS.length)));
  return FAILURE_KINDS.filter((k) => keep.has(k));
}

/** Codes the form itself answers (the server's items with these codes are replaced by the form's live check). */
export const FORM_CODES = new Set<string>([
  'finding', 'what_was_done', 'whatWasDone', 'self_cert_reason', 'selfCertReason', 'signature', 'verification', 'late_reason', 'lateReason', 'failure_required',
  ...FAILURE_KINDS, ...FAILURE_KINDS.map((k) => `${kindStem(k)}Id`), 'failure', 'failure_data', 'failureOccurredAt', 'failure_occurred_at',
]);

/** True when the form itself answers the item (by its code or its field). */
export function formHandled(m: MissingItem): boolean {
  return FORM_CODES.has((m.code ?? '').trim()) || FORM_CODES.has((m.field ?? '').trim());
}

/** The episodes of a closeout view (openEpisodes; outOfService on an older answer), open ones only. */
export function episodesOf(co: CloseoutView | null | undefined): OutOfServiceEpisode[] {
  return (co?.openEpisodes ?? co?.outOfService ?? []).filter((e) => e.open !== false);
}

/** True for a missing item that informs (a signature or a second person comes after Confirm) rather than blocks. */
export function infoOnly(m: MissingItem): boolean {
  const c = (m.code ?? m.field ?? '').trim();
  return c === 'signature' || c === 'verification';
}

/** The completion's verification mode in words. */
export function modeText(mode: string | null | undefined): string {
  return mode ? (w6.modes[mode] ?? mode) : '';
}

export function roundStateText(state: string | null | undefined): string {
  return state ? (w6.states[state] ?? state) : '';
}

export function findingText(f: string | null | undefined): string {
  return f ? (w6.findings[f] ?? f) : '';
}
