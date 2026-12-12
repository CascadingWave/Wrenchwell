import { Obj, list, obj, pick, str } from './rr-models';

/**
 * Run 15 R3 (REC-31 to REC-41; QA contracts E3 to E10): the shared helpers of the signing locks, the authenticator checks, the inspection
 * copy, the packet verify and the signed-record search. The answers are read tolerantly (the E-contract names first, snake_case accepted).
 */

const num = (v: unknown): number | null => (typeof v === 'number' && Number.isFinite(v) ? v : typeof v === 'string' && /^\d+$/.test(v) ? Number(v) : null);

export const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

// ------------------------------------------------------------------------------------------------ signing locks (E4)

export interface SigningLock {
  id: string; userId: string; userName: string | null; lockedAt: string | null; failures: number | null; windowMinutes: number | null;
  recordType: string | null; recordId: string | null; recordLabel: string | null; clearedAt: string | null; clearedByRequestId: string | null; open: boolean;
}

export function normalizeLock(x: unknown): SigningLock {
  const r = obj(x) ?? {};
  const user = obj(pick(r, 'user'));
  const clearedAt = str(pick(r, 'clearedAt', 'cleared_at'));
  return {
    id: str(pick(r, 'id')) ?? '',
    userId: str(pick(r, 'userId', 'user_id')) ?? str(pick(user, 'id')) ?? '',
    userName: str(pick(r, 'userName', 'user_name', 'fullName', 'name')) ?? str(pick(user, 'name', 'fullName')),
    lockedAt: str(pick(r, 'lockedAt', 'locked_at')),
    failures: num(pick(r, 'failures')),
    windowMinutes: num(pick(r, 'windowMinutes', 'window_minutes')),
    recordType: str(pick(r, 'recordType', 'record_type')),
    recordId: str(pick(r, 'recordId', 'record_id')),
    recordLabel: str(pick(r, 'recordLabel', 'record_label', 'recordTitle', 'record_title', 'recordNumber', 'record_number')),
    clearedAt,
    clearedByRequestId: str(pick(r, 'clearedByRequestId', 'cleared_by_request_id')),
    open: !clearedAt,
  };
}

/** The screen link of a lock's record (a work order, else a pack record of its type); null when unknown. */
export function lockRecordLink(l: SigningLock): string[] | null {
  if (!l.recordId || !l.recordType) return null;
  return l.recordType === 'work_order' ? ['/work-orders', l.recordId] : ['/records/pack', l.recordType, l.recordId];
}

// ------------------------------------------------------------------------------------------------ authenticator checks (E5)

export interface CredentialCheck {
  id: string; userId: string | null; userName: string | null; dueOn: string | null; result: string; reasonCode: string | null; checkedAt: string | null;
}

/** One check (or null for the {id: null} "no open check" answer). */
export function normalizeCheck(x: unknown): CredentialCheck | null {
  const r = obj(x);
  const id = str(pick(r, 'id'));
  if (!r || !id) return null;
  const user = obj(pick(r, 'user'));
  return {
    id,
    userId: str(pick(r, 'userId', 'user_id')) ?? str(pick(user, 'id')),
    userName: str(pick(r, 'userName', 'user_name', 'fullName', 'name')) ?? str(pick(user, 'name', 'fullName')),
    dueOn: str(pick(r, 'dueOn', 'due_on')),
    result: str(pick(r, 'result')) ?? 'pending',
    reasonCode: str(pick(r, 'reasonCode', 'reason_code')),
    checkedAt: str(pick(r, 'checkedAt', 'checked_at')),
  };
}

export const CHECK_RESULTS = ['failed', 'lapsed', 'not_testable', 'passed'] as const;

// ------------------------------------------------------------------------------------------------ inspection copy (E7) and verify (E8)

/** The set filter (the object the signed-record search builds, E7/E10); empty strings are not set. */
export interface InspectionFilter { recordTypeCodes: string[]; from: string; to: string; signerUserId: string; meaning: string; status: string; siteId: string }

/** POST /exports body of an inspection copy (E7). */
export function inspectionSetBody(f: InspectionFilter, formats: string[]): Obj {
  const n = (v: string) => (v.trim() ? v.trim() : null);
  return {
    kind: 'record_packet', entityType: 'inspection_set', entityId: null, formats, from: f.from, to: f.to,
    filter: { recordTypeCodes: f.recordTypeCodes, from: f.from, to: f.to, signerUserId: n(f.signerUserId), meaning: n(f.meaning), status: n(f.status), siteId: n(f.siteId) },
  };
}

export interface Completeness { included: number; excluded: number; signatures: number; partial: boolean; reasons: string[] }

/** The completeness of a packet (E7 manifest: counts, partial, excluded_reasons codes only), read from the packet's state answer; null when absent. */
export function packetCompleteness(x: unknown): Completeness | null {
  const r = obj(x);
  const m = obj(pick(r, 'manifest')) ?? r;
  const c = obj(pick(m, 'counts'));
  if (!c) return null;
  return {
    included: num(pick(c, 'records_included', 'recordsIncluded')) ?? 0,
    excluded: num(pick(c, 'records_excluded', 'recordsExcluded')) ?? 0,
    signatures: num(pick(c, 'signatures_included', 'signaturesIncluded')) ?? 0,
    partial: pick(m, 'partial') === true,
    reasons: list(pick(m, 'excluded_reasons', 'excludedReasons')).map((v) => String(v)).filter((v) => /^[a-z0-9_]+$/.test(v)),
  };
}

export interface VerifyResult { passed: boolean; filesChecked: number; mismatches: string[] }

/** POST /packets/{id}/verify answer (E8): {passed, filesChecked, mismatches[]} (an entry is a name or an object naming it). */
export function verifyResult(x: unknown): VerifyResult {
  const r = obj(x) ?? {};
  return {
    passed: pick(r, 'passed') === true,
    filesChecked: num(pick(r, 'filesChecked', 'files_checked')) ?? 0,
    mismatches: list(pick(r, 'mismatches')).map((m) => {
      const o = obj(m);
      return o ? (str(pick(o, 'name', 'file', 'path', 'entry')) ?? '') : String(m);
    }).filter((m) => m !== ''),
  };
}

// ------------------------------------------------------------------------------------------------ signed-record search (E10)

export const SIGNATURES_REPORT = 'regulated_records.signatures_by_signer';
export const SIGNATURE_STATUSES = ['valid', 'content_changed'] as const;

export interface SignatureRow {
  signatureId: string; recordId: string; recordType: string | null; title: string | null; signerName: string | null; signerUserId: string | null;
  meaning: string | null; signedAt: string | null; level: string | null; status: string | null;
}

export function normalizeSignatureRow(x: unknown): SignatureRow {
  const r = obj(x) ?? {};
  return {
    signatureId: str(pick(r, 'signature_id', 'signatureId')) ?? '',
    recordId: str(pick(r, 'record_id', 'recordId')) ?? '',
    recordType: str(pick(r, 'record_type', 'recordType')),
    title: str(pick(r, 'title')),
    signerName: str(pick(r, 'signer_name_printed', 'signerNamePrinted')),
    signerUserId: str(pick(r, 'signer_user_id', 'signerUserId')),
    meaning: str(pick(r, 'meaning')),
    signedAt: str(pick(r, 'signed_at', 'signedAt')),
    level: str(pick(r, 'level')),
    status: str(pick(r, 'status')),
  };
}

/** The rows of a report rows answer (rows or items). */
export const rowsOf = (b: unknown): unknown[] => (Array.isArray(obj(b)?.['rows']) ? (obj(b)!['rows'] as unknown[]) : list(b));
