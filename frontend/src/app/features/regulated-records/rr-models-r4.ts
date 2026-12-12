import { ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { rr4 } from '../../core/strings/regulated-records-r4';
import { obj, pick, str, list } from './rr-models';

/**
 * Run 15 R4 (REC-47 to REC-53, REC-57; QA contracts D1 to D9 of Run15R4Support.cs): the helpers of the policy acknowledgment screen, the
 * policy gate in the sign dialogs, the grant warnings, the signed addendum, the external signers and the R4 reports. Answers are read
 * tolerantly (camelCase first, snake_case accepted).
 */

// ------------------------------------------------------------------------------------------------ policy acknowledgment (D2)

export interface PendingPolicy { documentId: string; title: string; revisionNo: number; effectiveOn: string | null; blocking: boolean; state: 'in_force' | 'upcoming'; fileSha256: string | null }

/** GET /regulated-records/policy-acknowledgments/pending ({items:[...]}): the caller's list, in force first. */
export function normalizePending(body: unknown): PendingPolicy[] {
  return list(body).map((x) => {
    const p = obj(x) ?? {};
    const n = Number(pick(p, 'revisionNo', 'revision_no'));
    return {
      documentId: str(pick(p, 'documentId', 'document_id')) ?? '',
      title: str(pick(p, 'title')) ?? '',
      revisionNo: Number.isFinite(n) ? n : 0,
      effectiveOn: str(pick(p, 'effectiveOn', 'effective_on')),
      blocking: pick(p, 'blocking') === true,
      state: (str(pick(p, 'state')) === 'upcoming' ? 'upcoming' : 'in_force') as PendingPolicy['state'],
      fileSha256: str(pick(p, 'fileSha256', 'file_sha256', 'sha256')),
    };
  }).filter((p) => p.documentId !== '' && p.revisionNo > 0)
    .sort((a, b) => (a.state === b.state ? 0 : a.state === 'in_force' ? -1 : 1));
}

/** The body of POST /regulated-records/policy-acknowledgments (D2). */
export const ackBody = (p: PendingPolicy, fileSha256: string, confirm: boolean) => ({ documentId: p.documentId, revisionNo: p.revisionNo, fileSha256, confirm });

/** The stored file of a revision (the register document route the document screen downloads). */
export const revisionFileUrl = (documentId: string, revisionNo: number) => `/api/v1/documents/${encodeURIComponent(documentId)}/revisions/${revisionNo}/file`;

/** The lower-case hex SHA-256 of the bytes (WebCrypto); null where the browser offers no digest (a page not served over a secure origin). */
export async function sha256Hex(bytes: ArrayBuffer): Promise<string | null> {
  const subtle = globalThis.crypto?.subtle;
  if (!subtle) return null;
  const d = new Uint8Array(await subtle.digest('SHA-256', bytes));
  return [...d].map((b) => b.toString(16).padStart(2, '0')).join('');
}

/** "I have read revision {n} of {title}." (spec 3.5). */
export const confirmLine = (p: PendingPolicy) => fmt(rr4.policies.confirm, { n: p.revisionNo, title: p.title });

// ------------------------------------------------------------------------------------------------ the gate in the sign dialogs (D3)

export interface GateDocument { documentId: string; title: string; revisionNo: number | null }

/** The documents of a 409 policy_ack_required (extension documents[{documentId, title, revisionNo}]); empty for any other answer. */
export function policyGateDocuments(e: unknown): GateDocument[] {
  if (!(e instanceof ApiError)) return [];
  const b = obj(e.body);
  const code = (str(pick(b, 'code', 'errorCode', 'error_code')) ?? '').replace(/-/g, '_');
  if (code !== 'policy_ack_required') return [];
  const ext = obj(pick(b, 'extensions'));
  return list(pick(b, 'documents') ?? pick(ext, 'documents')).map((x) => {
    const d = obj(x) ?? {};
    const n = Number(pick(d, 'revisionNo', 'revision_no'));
    return { documentId: str(pick(d, 'documentId', 'document_id')) ?? '', title: str(pick(d, 'title')) ?? '', revisionNo: Number.isFinite(n) && n > 0 ? n : null };
  }).filter((d) => d.documentId !== '');
}

// ------------------------------------------------------------------------------------------------ grant warnings (D4)

export interface GrantWarning { code: string; typeName: string; expiresOn: string | null }

/** The warnings[] of the role grant answer (absent or empty for a covered person or a role without a sign verb). */
export function grantWarnings(body: unknown): GrantWarning[] {
  return list(pick(obj(body), 'warnings')).map((x) => {
    const w = obj(x) ?? {};
    return { code: str(pick(w, 'code')) ?? '', typeName: str(pick(w, 'typeName', 'type_name')) ?? '', expiresOn: str(pick(w, 'expiresOn', 'expires_on')) };
  }).filter((w) => w.code !== '');
}

/** Run 16 R5 (FX16-42): one warning of a team grant or a team join (the person it is about). */
export interface TeamGrantWarning extends GrantWarning { userId: string; name: string }

/** The most team warnings the screen lists; the rest are counted in the more line. */
export const TEAM_WARNING_CAP = 50;

/** Run 16 R5 (FX16-42): the warnings[] and more of a team grant or join answer, capped at TEAM_WARNING_CAP (an old { id } answer: none). */
export function teamGrantWarnings(body: unknown): { items: TeamGrantWarning[]; more: number } {
  const all = list(pick(obj(body), 'warnings')).map((x) => {
    const w = obj(x) ?? {};
    return {
      userId: str(pick(w, 'userId', 'user_id')) ?? '', name: str(pick(w, 'name')) ?? '', code: str(pick(w, 'code')) ?? '',
      typeName: str(pick(w, 'typeName', 'type_name')) ?? '', expiresOn: str(pick(w, 'expiresOn', 'expires_on')),
    };
    // Run 17 R2 (FX17-18, OR66): a code-free entry is the generic "Training check needed" answer to a person without the qualifications view
  }).filter((w) => w.code !== '' || w.typeName !== '');
  const more = Number(pick(obj(body), 'more'));
  const extra = Number.isFinite(more) && more > 0 ? Math.floor(more) : 0;
  return { items: all.slice(0, TEAM_WARNING_CAP), more: extra + Math.max(0, all.length - TEAM_WARNING_CAP) };
}

export function grantWarningText(w: GrantWarning): string {
  if (!w.code) return w.typeName || rr4.grant.title; // Run 17 R2 (OR66): the generic answer carries no training state
  const type = w.typeName || rr4.grant.title;
  const t = rr4.grant.codes[w.code];
  return t ? fmt(t, { type, date: w.expiresOn ?? '' }) : fmt(rr4.grant.other, { type, code: w.code });
}

// ------------------------------------------------------------------------------------------------ signed addendum (D6)

export interface AddendumSignatureRule { required: boolean; meaning: string | null }

/** The layout key addendum_signature {required, meaning} (camelCase from the API, snake_case accepted); null when absent or not required. */
export function addendumSignatureOf(layout: unknown): AddendumSignatureRule | null {
  const a = obj(pick(obj(layout), 'addendumSignature', 'addendum_signature'));
  if (!a || pick(a, 'required') !== true) return null;
  return { required: true, meaning: str(pick(a, 'meaning', 'meaningLabel', 'meaning_label')) };
}

export interface AddendumSignatureView { name: string; signedAt: string | null; meaning: string | null }

/**
 * The signature of one addendum: the record's signatures whose subject is the addendum (packRecordAddendumId / addendumId, or subject kind
 * pack_record_addendum with the subject id), else a signature object or signatureId on the addendum row.
 */
export function addendumSignature(addendum: unknown, signatures: unknown[]): AddendumSignatureView | null {
  const a = obj(addendum) ?? {};
  const id = str(pick(a, 'id'));
  const sigId = str(pick(a, 'signatureId', 'signature_id'));
  const own = obj(pick(a, 'signature'));
  const match = own ?? signatures.map(obj).find((s) => {
    if (!s) return false;
    const target = str(pick(s, 'packRecordAddendumId', 'pack_record_addendum_id', 'addendumId', 'addendum_id'))
      ?? (str(pick(s, 'subjectKind', 'subject_kind')) === 'pack_record_addendum' ? str(pick(s, 'subjectId', 'subject_id')) : null);
    return (!!id && target === id) || (!!sigId && str(pick(s, 'id')) === sigId);
  }) ?? null;
  if (!match) return null;
  return {
    name: str(pick(match, 'signerName', 'signer_name', 'signerNamePrinted', 'signer_name_printed')) ?? '',
    signedAt: str(pick(match, 'signedAt', 'signed_at')),
    meaning: str(pick(match, 'meaningLabel', 'meaning_label', 'meaning')),
  };
}

/** True for a record signature whose subject is an addendum (shown with its addendum, not in the record's signature table). */
export const isAddendumSignature = (s: unknown): boolean => {
  const o = obj(s);
  return !!str(pick(o, 'packRecordAddendumId', 'pack_record_addendum_id', 'addendumId', 'addendum_id')) || str(pick(o, 'subjectKind', 'subject_kind')) === 'pack_record_addendum';
};

// ------------------------------------------------------------------------------------------------ external signers (D5, PD14)

export interface ExternalSigner { userId: string; person: string; kind: string; sites: string; expiresAt: string | null }

/** The rows of the signers report (regulated_records.signers) that are external accounts (external_kind set). */
export function externalSigners(body: unknown): ExternalSigner[] {
  return list(body).map((x) => {
    const r = obj(x) ?? {};
    const sites = pick(r, 'sites');
    return {
      userId: str(pick(r, 'userId', 'user_id')) ?? '',
      person: str(pick(r, 'person', 'name')) ?? '',
      kind: str(pick(r, 'externalKind', 'external_kind')) ?? '',
      sites: Array.isArray(sites) ? sites.map(String).join(', ') : (str(sites) ?? ''),
      expiresAt: str(pick(r, 'externalExpiresAt', 'external_expires_at')),
    };
  }).filter((r) => r.kind !== '');
}

// ------------------------------------------------------------------------------------------------ reports and tiles (D8, spec 4.8)

export const SIGNERS_REPORT = 'regulated_records.signers';
/** The seven R4 report definitions, then R3's signatures report, in the order the settings screen links them. */
export const RR_REPORTS = [
  'regulated_records.awaiting_signature', SIGNERS_REPORT, 'regulated_records.failed_signings', 'regulated_records.credential_events',
  'regulated_records.access_reviews', 'regulated_records.verification_runs', 'regulated_records.inspection_copies', 'regulated_records.signatures_by_signer',
] as const;
/** The three dashboard tiles (dataset_flag_count; resolved by the server, drawn by the shared tile card). */
export const RR_TILES = ['regulated_records.training_gap', 'regulated_records.policy_ack_gap', 'regulated_records.last_verification_mismatches'] as const;

// ------------------------------------------------------------------------------------------------ settings (spec 3.2)

export {
  ACK_BLOCK_KEY, ACK_KINDS_KEY, STATEMENT_KEY, ALLOW_EXTERNAL_KEY, CLASSIFICATION_KEY, CLASSIFICATION_NOTE_KEY, ACK_KEYS, CLASS_KEYS, R4_KEYS, CLASSIFICATION_CHOICES, TEXT_MAX,
} from './rr-models';

export interface DefinitionsNotice { citations: string[]; statements: { text: string; counselToConfirm: boolean; citation: string | null }[] }

/** The notice regulated_records.system_definitions of the settings answer (systemDefinitions, or one of notices[]); null when absent. */
export function definitionsNotice(body: unknown): DefinitionsNotice | null {
  const b = obj(body) ?? {};
  const n = obj(pick(b, 'systemDefinitions', 'system_definitions'))
    ?? list(pick(b, 'notices')).map(obj).find((x) => str(pick(x, 'code')) === 'regulated_records.system_definitions') ?? null;
  if (!n) return null;
  const statements = list(pick(n, 'statements')).map((x) => {
    const s = obj(x) ?? {};
    return { text: str(pick(s, 'text')) ?? '', counselToConfirm: pick(s, 'counselToConfirm', 'counsel_to_confirm') === true, citation: str(pick(s, 'citation')) };
  });
  const citations = [str(pick(n, 'citation')), ...statements.map((s) => s.citation)].filter((c): c is string => !!c);
  return { citations: [...new Set(citations)], statements: statements.filter((s) => s.text !== '' || s.citation) };
}
