import { Session } from '../../core/session';

// Run 9 R3 (Functional Spec Pack enablement R3 section 5): API shapes of signing, sign-only accounts and certifications (camelCase JSON).
// Fields marked optional are display extras the API may add; the screens fall back when they are absent.

export interface VerifyResult {
  signatureId?: string;
  result: string;
  hash: string;
  hashAlg: string;
  recordVersion: number | null;
  signerName?: string | null;
  meaning?: string | null;
  signedAt?: string | null;
}

export interface AsSigned {
  signatureId: string;
  signedContent: Record<string, unknown> | null;
  recordVersion: number | null;
  hashAlg: string;
  notice: string | null;
}

export interface SlotRule {
  id: string;
  recordTypeCode: string;
  recordTypeName?: string | null;
  slotNo: number;
  label: string;
  meaning: string;
  signerRole?: string;
  signerMode?: string;
  minSigners?: number | null;
  excludedSets?: string[];
  allowOverride?: boolean;
  requireIdentityAttestation?: boolean;
  signOnlyMaxDays?: number | null;
}

export interface StepUpSetting {
  id: string;
  recordTypeCode: string;
  recordTypeName?: string | null;
  stepUpMode: string;
  status: string;
  effectiveFrom: string;
  reason: string;
  draftedBy?: string;
  draftedByName?: string | null;
  approvedByName?: string | null;
  approvedAt?: string | null;
}

export interface SignOnlyAccount {
  id: string;
  userId: string;
  name: string;
  email: string;
  status: string;
  expiresAt: string;
  recordTypeCode: string | null;
  recordTypeName?: string | null;
  slotNo: number | null;
  slotLabel?: string | null;
  extendedCount: number;
  lastExtensionReason?: string | null;
  deactivatedAt?: string | null;
  deactivatedReason?: string | null;
  acceptPath?: string | null;
}

export interface RecordSig {
  id: string;
  slotNo?: number | null;
  signerName: string;
  meaning?: string;
  meaningLabel?: string | null;
  signedAt: string;
  recordVersion: number;
  hashAlg: string;
  hashPrefix?: string | null;
  level?: string;
  authMethod?: string;
  capturedOffline?: boolean;
  clientTime?: string | null;
}

export interface Certification {
  id: string;
  certificationTypeCode: string;
  certificationTypeLabel?: string | null;
  subjectType: string;
  subjectId: string;
  subjectLabel?: string | null;
  outcome: string;
  certifierName?: string | null;
  certifiedAt: string;
  reason: string;
  effective?: boolean;
  supersedesId?: string | null;
  supersedesCertificationId?: string | null;
  signature?: RecordSig | null;
}

export interface TypeRef {
  code: string;
  name: string;
}

/** A list body: a bare array or { items }. */
export function listOf<T>(b: unknown): T[] {
  if (Array.isArray(b)) return b as T[];
  const items = (b as { items?: unknown } | null)?.items;
  return Array.isArray(items) ? (items as T[]) : [];
}

/** The server's sentence of a failed call (the problem's detail), else the fallback. */
export function sentence(e: unknown, fallback: string): string {
  const x = e as { body?: { detail?: unknown } | null; problem?: { detail?: string | null } | null };
  const d = x?.body && typeof x.body.detail === 'string' ? x.body.detail : (x?.problem?.detail ?? null);
  return d || fallback;
}

/** The 12-hex prefix of a hash. */
export const prefix12 = (h: string | null | undefined): string => (h ?? '').slice(0, 12);

/** The site zone of the signed-in person: the first site's zone, else the organization's default. */
export function siteZone(session: Session): string {
  const me = session.me();
  return me?.sites?.[0]?.timeZone || me?.organization?.defaultTimeZone || 'UTC';
}
