import { ApiError } from '../../core/api';
import { rr2 } from '../../core/strings/regulated-records-r2';
import { rr3 } from '../../core/strings/regulated-records-r3';
import { rr4 } from '../../core/strings/regulated-records-r4';
import { uuidv7 } from '../work-orders/client-id';

/**
 * Run 15 R2 (REC-15 to REC-30): the shared helpers of the regulated records screens (settings changes, credential requests) and of the
 * signing refusals shown by the pack record page and the user page. The answers are read tolerantly (camelCase first, snake_case accepted).
 */

export type Obj = Record<string, unknown>;
export const obj = (v: unknown): Obj | null => (v && typeof v === 'object' && !Array.isArray(v) ? (v as Obj) : null);
export const pick = (o: Obj | null, ...keys: string[]): unknown => {
  if (!o) return undefined;
  for (const k of keys) if (o[k] !== undefined && o[k] !== null) return o[k];
  return undefined;
};
export const str = (v: unknown): string | null => (v === undefined || v === null || v === '' ? null : String(v));
export const list = (v: unknown): unknown[] => (Array.isArray(v) ? v : Array.isArray(obj(v)?.['items']) ? (obj(v)!['items'] as unknown[]) : []);

/** The refusal code of a failed call (body.code, else the problem's code or type tail), snake_case (a kebab spelling is accepted). */
export function codeOf(e: unknown): string | null {
  if (!(e instanceof ApiError)) return null;
  const b = obj(e.body);
  const raw = str(pick(b, 'code', 'errorCode', 'error_code')) ?? str(pick(obj(e.problem as unknown), 'code'));
  return raw ? raw.replace(/-/g, '_') : null;
}

/** The server's sentence of a failed call (detail of the problem or the body). */
export function detailOf(e: unknown): string | null {
  if (!(e instanceof ApiError)) return null;
  return str(pick(obj(e.body), 'detail', 'message')) ?? str(e.problem?.detail);
}

/**
 * The readable text of a refusal: the product's sentence for a named code (C1, C2), else the server's sentence, else the fallback. A call
 * that got no answer keeps the fallback.
 */
export function refusalText(e: unknown, fallback: string): string {
  const code = codeOf(e);
  return (code && (rr2.codes[code] || rr3.codes[code] || rr4.codes[code])) || detailOf(e) || fallback;
}

/**
 * Run 15 R3 (REC-33, E4): the readable text of a named signing refusal (signature_disabled_pending_reset and the R2 signature codes) for the
 * sign dialogs that otherwise show a generic sentence; null for any other answer.
 */
export function signingRefusalText(e: unknown): string | null {
  const code = codeOf(e);
  if (code && rr4.codes[code]) return rr4.codes[code]; // Run 15 R4 (D3, D5, D6): the policy gate, the external signer and the addendum refusals
  if (!code || !code.startsWith('signature_')) return null;
  return rr3.codes[code] || rr2.codes[code] || null;
}

/** A client operation id (UUIDv7, the work orders helper; the server keys the replay on it). */
export const opId = (): string => uuidv7();

/** Today's date (yyyy-MM-dd) in the time zone. */
export function dateIn(zone: string | null | undefined, nowMs = Date.now()): string {
  try {
    return new Intl.DateTimeFormat('en-CA', { timeZone: zone || 'UTC', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date(nowMs));
  } catch {
    return new Date(nowMs).toISOString().slice(0, 10);
  }
}

// ------------------------------------------------------------------------------------------------ settings (C4, C5)

export const DEVICE_CHECK_KEY = 'regulated_records.signing_device_check';
export const RANGES_KEY = 'regulated_records.signing_ranges';
/** The protected keys of R2 in their fixed order (later rounds add theirs; a key the server lists beyond these still shows). */
export const RR_SETTING_KEYS = [DEVICE_CHECK_KEY, RANGES_KEY] as const;
/**
 * Run 15 R3 (F1649, E2): the credential and access review policy values, protected regulated_records pack settings on the same routes (PUT
 * /regulated-records/settings/{key}); shown in their own section, never in the signing rows.
 */
export const PERIODIC_KEY = 'regulated_records.credential_review_periodic';
export const POLICY_KEYS = [PERIODIC_KEY, 'regulated_records.credential_check_interval_days', 'regulated_records.credential_check_grace_days',
  'regulated_records.access_review_interval_days'] as const;
const DAYS_KEYS: readonly string[] = POLICY_KEYS.slice(1);

/**
 * Run 15 R4 (spec 3.2; REC-48, REC-52, REC-53): the six protected settings of R4, on the same routes, in two sections of their own (the
 * policy acknowledgment and signing statement, the system classification); never in the R2 signing rows.
 */
export const ACK_BLOCK_KEY = 'regulated_records.policy_ack_block';
export const ACK_KINDS_KEY = 'regulated_records.policy_ack_document_kinds';
export const STATEMENT_KEY = 'regulated_records.signing_statement_text';
export const ALLOW_EXTERNAL_KEY = 'regulated_records.allow_external_signers_part11';
export const CLASSIFICATION_KEY = 'regulated_records.esystem_classification';
export const CLASSIFICATION_NOTE_KEY = 'regulated_records.esystem_classification_note';
export const ACK_KEYS = [ACK_BLOCK_KEY, ACK_KINDS_KEY, ALLOW_EXTERNAL_KEY, STATEMENT_KEY] as const;
export const CLASS_KEYS = [CLASSIFICATION_KEY, CLASSIFICATION_NOTE_KEY] as const;
export const R4_KEYS: readonly string[] = [...ACK_KEYS, ...CLASS_KEYS];
export const CLASSIFICATION_CHOICES = ['not_decided', 'closed', 'open'] as const;
/** The bounds of the two free-text settings (the content's max_length, used when the row does not carry one; the server refuses longer). */
export const TEXT_MAX: Record<string, number> = { [STATEMENT_KEY]: 2000, [CLASSIFICATION_NOTE_KEY]: 1000 };
const R4_BOOL_KEYS: readonly string[] = [ACK_BLOCK_KEY, ALLOW_EXTERNAL_KEY];

export interface RrDraft { id: string; value: unknown; reason: string | null; effectiveFrom: string | null; status: string | null; draftedByName: string | null }
export interface RrSettingRow { key: string; value: unknown; source: string | null; drafts: RrDraft[] }
export interface RrStepUpMode { recordTypeCode: string; label: string; mode: string; effectiveFrom: string | null }
export interface RrSigner { id: string; name: string }
export interface RrLetter { documentId: string | null; effectiveDate: string | null; holderNote: string | null }
export interface RrR2Settings { rows: RrSettingRow[]; modes: RrStepUpMode[]; unattested: RrSigner[]; letter: RrLetter | null }

/** Run 15 R2 (C4, C5, REC-17, REC-25, REC-26, REC-30): the R2 parts of GET /regulated-records/settings. */
/** The protected setting rows of the settings answer (every key the server lists). */
function settingRows(body: unknown): RrSettingRow[] {
  const b = obj(body) ?? {};
  return list(pick(b, 'settings', 'protectedSettings', 'protected_settings', 'signingSettings', 'signing_settings')).map((x) => {
    const r = obj(x) ?? {};
    return {
      key: str(pick(r, 'key')) ?? '',
      value: pick(r, 'value'),
      source: str(pick(r, 'source')),
      drafts: list(pick(r, 'drafts')).map((y) => {
        const d = obj(y) ?? {};
        return {
          id: str(pick(d, 'id')) ?? '', value: pick(d, 'value'), reason: str(pick(d, 'reason')), effectiveFrom: str(pick(d, 'effectiveFrom', 'effective_from')),
          status: str(pick(d, 'status')), draftedByName: str(pick(d, 'draftedByName', 'drafted_by_name', 'createdByName')),
        };
      }).filter((d) => d.id !== ''),
    };
  }).filter((r) => r.key !== '');
}

/** Run 15 R4: the rows of the given keys in their fixed order (a key the server does not list shows as not set). */
export function normalizeKeyedSettings(body: unknown, keys: readonly string[]): RrSettingRow[] {
  const raw = settingRows(body);
  return keys.map((k) => raw.find((r) => r.key === k) ?? { key: k, value: null, source: 'pack_default', drafts: [] });
}

/** Run 15 R3 (F1649): the four policy rows in their fixed order (a key the server does not list shows as not set). */
export function normalizePolicySettings(body: unknown): RrSettingRow[] {
  const raw = settingRows(body);
  return POLICY_KEYS.map((k) => raw.find((r) => r.key === k) ?? { key: k, value: null, source: 'pack_default', drafts: [] });
}

export function normalizeR2Settings(body: unknown): RrR2Settings {
  const b = obj(body) ?? {};
  const raw = settingRows(body);
  const rows: RrSettingRow[] = [
    ...RR_SETTING_KEYS.map((k) => raw.find((r) => r.key === k) ?? { key: k, value: k === DEVICE_CHECK_KEY ? 'off' : null, source: 'pack_default', drafts: [] }),
    ...raw.filter((r) => !(RR_SETTING_KEYS as readonly string[]).includes(r.key) && !(POLICY_KEYS as readonly string[]).includes(r.key) && !R4_KEYS.includes(r.key)),
  ];
  const modes = list(pick(b, 'stepUpModes', 'step_up_modes', 'recordTypeModes', 'record_type_modes', 'modesInForce', 'modes_in_force')).map((x) => {
    const m = obj(x) ?? {};
    const code = str(pick(m, 'recordTypeCode', 'record_type_code', 'code')) ?? '';
    return {
      recordTypeCode: code, label: str(pick(m, 'recordTypeName', 'record_type_name', 'recordTypeLabel', 'label', 'name')) ?? code,
      mode: str(pick(m, 'mode', 'stepUpMode', 'step_up_mode')) ?? 'strict', effectiveFrom: str(pick(m, 'effectiveFrom', 'effective_from', 'since')),
    };
  }).filter((m) => m.recordTypeCode !== '');
  const unattested = list(pick(b, 'signersWithoutAttestation', 'signers_without_attestation', 'unattestedSigners', 'unattested_signers')).map((x) => {
    const p = obj(x);
    if (!p) return { id: String(x), name: String(x) };
    const id = str(pick(p, 'userId', 'user_id', 'id')) ?? '';
    return { id, name: str(pick(p, 'name', 'fullName', 'full_name', 'userName', 'user_name')) ?? id };
  }).filter((p) => p.id !== '');
  const l = obj(pick(b, 'certificationLetter', 'certification_letter'));
  const letter = l ? {
    documentId: str(pick(l, 'documentId', 'document_id')), effectiveDate: str(pick(l, 'effectiveDate', 'effective_date', 'effectiveFrom')),
    holderNote: str(pick(l, 'holderNote', 'holder_note')),
  } : null;
  return { rows, modes, unattested, letter };
}

export type SettingKind = 'device' | 'ranges' | 'bool' | 'days' | 'text' | 'choice' | 'list' | 'longtext';
export const settingKindOf = (key: string): SettingKind =>
  (key === DEVICE_CHECK_KEY ? 'device' : key === RANGES_KEY ? 'ranges' : key === PERIODIC_KEY || R4_BOOL_KEYS.includes(key) ? 'bool' : DAYS_KEYS.includes(key) ? 'days'
    : key === CLASSIFICATION_KEY ? 'choice' : key === ACK_KINDS_KEY ? 'list' : key in TEXT_MAX ? 'longtext' : 'text');

/** The value as the screen shows it. */
export function settingValueText(key: string, value: unknown): string {
  if (value === null || value === undefined || value === '') return rr2.settings.dash;
  if (settingKindOf(key) === 'device') return rr2.settings.deviceModes[String(value)] ?? String(value);
  if (settingKindOf(key) === 'bool') return value === true || value === 'true' ? rr3.policy.yes : rr3.policy.no;
  if (settingKindOf(key) === 'choice') return rr4.settings.choices[String(value)] ?? String(value);
  if (Array.isArray(value)) return value.length ? value.map(String).join(', ') : rr2.settings.dash;
  return typeof value === 'object' ? JSON.stringify(value) : String(value);
}

const RANGE = /^(?:\d{1,3}(?:\.\d{1,3}){3}|[0-9a-fA-F:]+)\/\d{1,3}$/;

/** The typed form value parsed to the JSON value the PUT sends, or the field error. */
export function parseSettingValue(key: string, raw: string): { value: unknown } | { error: string } {
  const v = raw.trim();
  switch (settingKindOf(key)) {
    case 'device':
      return v && v in rr2.settings.deviceModes ? { value: v } : { error: rr2.settings.valueRequired };
    case 'ranges': {
      const items = v.split(/[\n,]+/).map((x) => x.trim()).filter((x) => x !== '');
      return items.length && items.every((x) => RANGE.test(x)) ? { value: items } : { error: rr2.settings.rangesInvalid };
    }
    case 'bool':
      return v === 'true' ? { value: true } : v === 'false' ? { value: false } : { error: rr3.policy.boolRequired };
    case 'days':
      return /^\d{1,5}$/.test(v) ? { value: Number(v) } : { error: rr3.policy.daysInvalid };
    case 'choice':
      return (CLASSIFICATION_CHOICES as readonly string[]).includes(v) ? { value: v } : { error: rr4.settings.choiceRequired };
    case 'list': {
      const items = [...new Set(v.split(/[\n,]+/).map((x) => x.trim()).filter((x) => x !== ''))];
      return items.length && items.every((x) => /^[a-z0-9_]{1,100}$/.test(x)) ? { value: items } : { error: rr4.settings.listRequired };
    }
    case 'longtext':
      // the customer's own words (a draft may empty the statement or the note)
      return raw.trim().length > TEXT_MAX[key] ? { error: rr4.settings.tooLong.replace('{max}', String(TEXT_MAX[key])) } : { value: raw.trim() };
    default:
      return v ? { value: v } : { error: rr2.settings.valueRequired };
  }
}

// ------------------------------------------------------------------------------------------------ credential requests (C2)

export interface CredentialRequest {
  id: string; status: string; kind: string; targetUserId: string; targetName: string | null; targetIsSigner: boolean; singleAdministrator: boolean;
  reason: string | null; requestedBy: string | null; requestedByName: string | null; requestedAt: string | null; expiresAt: string | null;
  decidedByName: string | null; decidedAt: string | null; decisionReason: string | null;
}

/** One credential request answer, read tolerantly (the C2 names first). */
export function normalizeRequest(x: unknown): CredentialRequest {
  const r = obj(x) ?? {};
  const target = obj(pick(r, 'target'));
  const requester = obj(pick(r, 'requester'));
  return {
    id: str(pick(r, 'id')) ?? '',
    status: str(pick(r, 'status')) ?? '',
    kind: str(pick(r, 'kind')) ?? '',
    targetUserId: str(pick(r, 'targetUserId', 'target_user_id')) ?? str(pick(target, 'id')) ?? '',
    targetName: str(pick(r, 'targetName', 'target_name', 'targetUserName', 'target_user_name', 'targetFullName')) ?? str(pick(target, 'name', 'fullName')),
    targetIsSigner: pick(r, 'targetIsSigner', 'target_is_signer') === true,
    singleAdministrator: pick(r, 'singleAdministrator', 'single_administrator', 'flaggedSingleAdmin', 'flagged_single_admin') === true,
    reason: str(pick(r, 'reason')),
    requestedBy: str(pick(r, 'requestedBy', 'requested_by', 'requestedById', 'requested_by_id')) ?? str(pick(requester, 'id')),
    requestedByName: str(pick(r, 'requestedByName', 'requested_by_name')) ?? str(pick(requester, 'name', 'fullName')),
    requestedAt: str(pick(r, 'requestedAt', 'requested_at', 'createdAt', 'created_at')),
    expiresAt: str(pick(r, 'expiresAt', 'expires_at')),
    decidedByName: str(pick(r, 'decidedByName', 'decided_by_name')),
    decidedAt: str(pick(r, 'decidedAt', 'decided_at')),
    decisionReason: str(pick(r, 'decisionReason', 'decision_reason')),
  };
}

/** The request kinds (R2's two, then R3's three: E3). */
export const CREDENTIAL_KINDS = ['password_recall', 'second_factor_reset', 'factor_deauthorize', 'recovery_codes_void', 'signing_unlock'] as const;
export const REQUEST_STATUSES = ['pending', 'applied', 'rejected', 'withdrawn', 'expired'] as const;

// ------------------------------------------------------------------------------------------------ user detail (C5)

export interface IdentityAttestation { methodCode: string | null; methodLabel: string | null; verifiedOn: string | null; verifiedByName: string | null; status: string | null }

export function attestationOf(u: unknown): IdentityAttestation | null {
  const a = obj(pick(obj(u), 'identityAttestation', 'identity_attestation'));
  if (!a) return null;
  return {
    methodCode: str(pick(a, 'methodCode', 'method_code')), methodLabel: str(pick(a, 'methodLabel', 'method_label')),
    verifiedOn: str(pick(a, 'verifiedOn', 'verified_on')), verifiedByName: str(pick(a, 'verifiedByName', 'verified_by_name')), status: str(pick(a, 'status')),
  };
}

/** Run 15 R2 (C5): a slot's required role templates as names (codes, or {code, label|name} objects). */
export function templatesOf(v: unknown): string[] {
  return list(v).map((x) => {
    const t = obj(x);
    return t ? (str(pick(t, 'label', 'name', 'code')) ?? '') : String(x);
  }).filter((t) => t !== '');
}
