/**
 * Run 14 R1 (spec R1 sections 4.2, 4.5, 6): the API shapes of the refrigerant routes (RefrigerantContracts.cs, ProvisionalClocks.cs; JSON
 * camelCase) and the exact quantity helper the post form shows live. Lazy chunk only.
 */

/** ApplianceValue: a value in force on a date (a blank is unknown, never zero). */
export interface ApplianceValue { state: 'set' | 'unknown' | string; value: string | null; effectiveFrom: string | null; editKind: string | null }

/** GET /refrigerant/appliances: one row. */
export interface ApplianceRow {
  id: string; tag: string; name: string; parentAssetId: string | null; parentTag: string | null; siteId: string; ruleSet: string; category: string | null;
  fullCharge: ApplianceValue; needsCompletion: boolean; missing: string[]; late: boolean | null;
}

/** GET /refrigerant/appliances/{id}/summary?on= */
export interface ApplianceSummary {
  id: string; tag: string; name: string; parentAssetId: string | null; siteId: string; on: string; ruleSet: string;
  values: Record<string, ApplianceValue>; needsCompletion: boolean; missing: string[]; late: boolean | null;
}

export interface AdvisoryCheck { code: string; state: string; value: string | null; threshold: string | null; source: string }
export interface AdvisorySet { set: string; verdict: string; checks: AdvisoryCheck[] }
/** GET /refrigerant/appliances/{id}/advisory: never a decision. */
export interface Advisory { asOf: string; ruleSetChosen: string; sets: AdvisorySet[]; likelyRuleSet: string | null; textCode: string; text: string }

export interface ContentVersion { version: string; effectiveFrom: string; status: string; unverifiedReason: string | null }
export interface RuleSetRow { name: string; version: number; effectiveFrom: string; effectiveTo: string | null; citation: string; status: string }
/** GET /refrigerant/content-summary */
export interface ContentSummary { contentVersions: ContentVersion[]; ruleSets: RuleSetRow[]; notRead: string[] }

export interface PartServiced { part: string | null; service: string | null }

/** RefrigerantTransactionView (the fields the screens show). */
export interface RefrigerantTransaction {
  id: string; siteId: string; applianceId: string; direction: string; occurredAt: string; occurredTimeKnown: boolean; serviceDate: string | null;
  siteTimeZone: string; lateEntry: boolean; lateReason: string | null; refrigerantType: string;
  /** Decimals arrive as strings (Run 14 R2); a number from an older answer is shown as is. */
  quantityPounds: string | number; enteredPounds: string | number | null; enteredOunces: string | number | null; fullChargePounds: string | number | null;
  fullChargeState: string; parts: PartServiced[]; performerName: string | null;
  /** Run 14 R6 (spec 2.6): the stored stamps and flags (JSON text). */
  performerCert?: string | null; supervisorCert?: string | null; supervisorUserId?: string | null; stampFlags?: string[] | null; workOrderId: string | null; packActive: boolean;
  recordedAt?: string | null;
  // Run 14 R2 (spec R2 2.2, 3.2, 3.3)
  reversesId?: string | null; correctsId?: string | null; source?: string; reasonCode?: string; reasonText?: string | null; serviceEventRef?: string | null;
  cylinderId?: string | null; cylinder?: string; contractorCompany?: string | null; documentationState?: string | null; leakRate?: string;
}

/** The post's calculation answer (Run 14 R2; null when no calculation ran). */
export interface PostedCalculation { state: string; stateReason: string | null; ratePercent: string | null; runId: string; calculation: string }

export interface CalculationChainItem { runId: string; supersededByRunId: string | null; actorKind: string; reason: string | null; recordedAt: string }
/** GET /refrigerant/transactions/{id}/calculation: the head of the run chain. */
export interface TransactionCalculation {
  calculation: string; state: string; stateReason: string | null; results: Record<string, string>; inputs: Record<string, string>; parameterSetCode: string;
  parameterSetVersion: number; runId: string; chain: CalculationChainItem[];
}

export interface DocumentationView {
  id: string; transactionId: string; contractorCompany: string; performerName: string; certificationType: string; certificationNumber: string; documentId: string | null;
  receivedOn: string | null; supersedesId: string | null; recordedAt: string | null; recordedBy: string; head: boolean;
}

export interface CylinderBalance { received: string; recoveredIn: string; addedOut: string; disposedOut: string; expectedOnHand: string; overdrawn: boolean }
export interface CylinderEvent {
  id: string; eventKind: string; reversesId: string | null; occurredAt: string; serviceDate: string | null; recordedAt: string | null; lateEntry: boolean; quantityLb: string | null;
  grossLb: string | null; tareLb: string | null; netLb: string | null; expectedNetLb: string | null; countedNetLb: string | null; varianceLb: string | null;
  toleranceLb: string | null; varianceFlag: boolean | null; varianceOfId: string | null; dispositionCode: string | null; recipientName: string | null;
  recipientIsReclaimer: boolean | null; disposedOn: string | null; noticeAcknowledged: boolean; recoveryTransactionId: string | null; note: string | null; createdBy: string;
  reversed: boolean;
}
export interface Cylinder {
  id: string; siteId: string; cylinderCode: string; refrigerantType: string; condition: string; containerClass: string; sizeLb: string; tareLb: string | null;
  binId: string | null; status: string; retiredAt: string | null; retiredReason: string | null; notes: string | null; rowVersion: number; balance: CylinderBalance;
  events: CylinderEvent[];
}

/** GET /refrigerant/settings items (PackSettingItem). */
export interface SettingDraft { id: string; key: string; siteId: string | null; value: unknown; reason: string; effectiveFrom: string; status: string; draftedByName?: string | null }
export interface SettingItem { key: string; label: string; type: string; value: unknown; source: string; inForceId: string | null; default: unknown; drafts: SettingDraft[] }

/** The closed reason vocabularies (RefrigerantReasons in the contracts; labels in the strings). */
export const ADDITION_REASONS = ['leak_service', 'new_installation', 'post_retrofit', 'seasonal_variance', 'other'] as const;
export const REMOVAL_REASONS = ['seasonal_removal', 'leak_service_removal', 'retrofit_removal', 'other_removal'] as const;
/** The addition reasons whose text may be left out (spec R2 3.1: reason text 3 to 500 unless leak service). */
export const reasonTextNeeded = (code: string): boolean => !!code && code !== 'leak_service';

/** The cylinder vocabularies (CylinderService). */
export const CYLINDER_CONDITIONS = ['virgin_purchased', 'recovered', 'reclaimed'] as const;
export const CYLINDER_CLASSES = ['disposable', 'refillable'] as const;
export const CYLINDER_EVENT_KINDS = ['receive', 'weigh_out', 'weigh_in', 'count', 'disposition', 'variance_note'] as const;
export const DISPOSITIONS = ['held', 'returned_to_supplier', 'sent_to_reclaimer', 'destroyed', 'sold', 'other'] as const;
/** A sale to a recipient not recorded as a reclaimer needs the notice acknowledged (spec R2 3.4). */
export const needsDispositionNotice = (code: string, reclaimer: boolean | null): boolean => code === 'sold' && reclaimer === false;

/** Pounds as text with up to four decimal places (no sign); '' is left to the required check. */
export const poundsOk = (raw: string): boolean => /^\d+(\.\d{1,4})?$/.test(raw.trim());
const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
export const isUuid = (v: string): boolean => UUID.test(v.trim());

export interface RefrigerantWarning { code: string; message: string }
/** POST /refrigerant/transactions answer. */
export interface PostedTransaction { transaction: RefrigerantTransaction; applianceCreated: boolean; warnings: RefrigerantWarning[]; calculation: unknown; replayed: boolean;
  /** Run 14 R6 (REF-60 to REF-63): the stamp facts as user text (never a block). */
  stampWarnings?: { code: string; message?: string | null; userId?: string | null }[] }

/** GET /refrigerant/provisional-clocks items (the daily admin list row). */
export interface ProvisionalClock {
  clockId: string; reviewTaskId: string | null; siteId: string; subjectKind: string; subjectId: string | null; applianceId: string | null;
  applianceTag: string | null; applianceName: string | null; state: string; templateCode: string; startedOn: string | null; dueLocalDate: string | null;
  deadlineStatus: string; ageDays: number | null; advisoryText: string | null; likelyRuleSet: string | null;
}

export interface CodeLabel { code: string; label: string }
/** GET /refrigerant/form-options (refrigerant.view): the pack lists, the attribute choices and the attribute labels. */
export interface FormOptions {
  parts: CodeLabel[]; serviceTypes: CodeLabel[]; attributeChoices: Record<string, string[]>; attributeLabels: Record<string, string>;
}

/** The form options with every part present (an older or partial answer reads as empty lists). */
export function formOptionsOf(b: Partial<FormOptions> | null | undefined): FormOptions {
  return { parts: b?.parts ?? [], serviceTypes: b?.serviceTypes ?? [], attributeChoices: b?.attributeChoices ?? {}, attributeLabels: b?.attributeLabels ?? {} };
}

/** The choice that lets the person type a refrigerant type not in the list (1 to 60 characters). */
export const OTHER_TYPE = 'other';

/** The items of an {items: [...]} answer (or a bare array). */
export function itemsOf<T>(b: unknown): T[] {
  if (Array.isArray(b)) return b as T[];
  const items = (b as { items?: unknown } | null)?.items;
  return Array.isArray(items) ? (items as T[]) : [];
}

// ------------------------------------------------------------------------------------------------ exact quantity (spec R1 4.5)

/** The largest number of decimal places a stored quantity keeps (the server refuses more: quantity_not_exact; never rounded). */
export const QUANTITY_SCALE = 4;
const OUNCES_PER_POUND = 16n;

export type QuantityProblem = 'number_invalid' | 'quantity_invalid' | 'ounces_out_of_range' | 'quantity_not_exact';
export interface QuantityResult { ok: boolean; pounds: string | null; exact: string | null; problem: QuantityProblem | null }

/** A non-negative decimal typed as text: [digits, places] in base 10, or null when it is not a plain number. */
function parse(raw: string): { units: bigint; places: number } | null {
  const v = raw.trim();
  if (!/^\d+(\.\d+)?$|^\.\d+$/.test(v)) return null;
  const [whole, frac = ''] = v.split('.');
  return { units: BigInt((whole || '0') + frac), places: frac.length };
}

/** The decimal text of units / 10^places, trailing zeros removed. */
function text(units: bigint, places: number): string {
  let s = units.toString().padStart(places + 1, '0');
  if (places > 0) s = `${s.slice(0, -places)}.${s.slice(-places)}`;
  return s.includes('.') ? s.replace(/0+$/, '').replace(/\.$/, '') : s;
}

/**
 * Pounds and ounces to pounds, exactly (BigInt, no floating point): lb = pounds + ounces / 16. Blank pounds count as 0, blank ounces as 0.
 * Refused as the server refuses: not a number, zero, ounces of 16 or more, or a result with more than four decimal places (0.5 oz is
 * 0.03125 lb). `exact` is the full result even when it is refused, so the form can show it.
 */
export function toPounds(poundsRaw: string, ouncesRaw: string): QuantityResult {
  const lb = poundsRaw.trim() ? parse(poundsRaw) : { units: 0n, places: 0 };
  const oz = ouncesRaw.trim() ? parse(ouncesRaw) : { units: 0n, places: 0 };
  if (!lb || !oz) return { ok: false, pounds: null, exact: null, problem: 'number_invalid' };
  if (oz.units >= OUNCES_PER_POUND * 10n ** BigInt(oz.places)) return { ok: false, pounds: null, exact: null, problem: 'ounces_out_of_range' };
  // ounces / 16 terminates within places + 4 digits (16 = 2^4)
  const scale = Math.max(lb.places, oz.places + 4);
  const ozUnits = (oz.units * 10n ** BigInt(scale - oz.places)) / OUNCES_PER_POUND;
  const total = lb.units * 10n ** BigInt(scale - lb.places) + ozUnits;
  const exact = text(total, scale);
  if (total === 0n) return { ok: false, pounds: null, exact, problem: 'quantity_invalid' };
  const places = exact.includes('.') ? exact.split('.')[1].length : 0;
  if (places > QUANTITY_SCALE) return { ok: false, pounds: null, exact, problem: 'quantity_not_exact' };
  return { ok: true, pounds: exact, exact, problem: null };
}

/** Whole days from a yyyy-MM-dd date to today (UTC calendar), for the provisional list's age; null without a date. */
export function ageDays(startedOn: string | null | undefined, now = Date.now()): number | null {
  if (!startedOn || !/^\d{4}-\d{2}-\d{2}$/.test(startedOn)) return null;
  const start = Date.UTC(+startedOn.slice(0, 4), +startedOn.slice(5, 7) - 1, +startedOn.slice(8, 10));
  const d = new Date(now);
  return Math.max(0, Math.floor((Date.UTC(d.getUTCFullYear(), d.getUTCMonth(), d.getUTCDate()) - start) / 86_400_000));
}
