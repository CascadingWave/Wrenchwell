import { ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { localInZone } from '../assets/models';
import { siteInstant } from '../work-orders/models';

/**
 * Run 12 R2d (spec R2 sections 5 and 6): the shapes the permit screens read (camelCase JSON of Work.Contracts PermitR5Contracts and
 * PermitR12Contracts) and the small helpers they share: the site a board opens on (D2), the form value of a field of each kind and back,
 * and the fields a coded 422 names (permit_field_required at signing, permit_field_required_at_cancel). Lazy (the permits tree and the
 * work order chunk only).
 */

/** A field of a permit template version (fields schema); R2 kinds datetime and person; post_sign fields are entries after signing. */
export interface PermitField {
  key: string;
  label: string;
  type: string;
  required?: boolean | null;
  choices?: string[] | null;
  postSign?: boolean | null;
  locked?: boolean | null;
  roleCode?: string | null;
  countsEntrants?: boolean | null;
  starterLabel?: string | null;
}

export interface PermitSlotDef { slotNo: number; meaning: string; signerRole?: string | null; required?: boolean | null; roleCode?: string | null; signerField?: string | null }

export interface PermitSlotState {
  slotNo: number;
  meaning: string;
  signerRole?: string | null;
  required: boolean;
  signedByUserId?: string | null;
  signedByName?: string | null;
  signedAt?: string | null;
  signatureId?: string | null;
}

export interface PermitEntry {
  id: string;
  fieldKey: string;
  entrySeq: number;
  value: unknown;
  testerLabel?: string | null;
  enteredBy: string;
  enteredByName?: string | null;
  enteredAt?: string | null;
  occurredAt?: string | null;
  supersedesEntryId?: string | null;
}

export interface PermitChild { permitId: string; permitNumber?: string | null; status: string; expiresAt?: string | null; name: string }

export interface PermitLink { id: string; targetKind: string; targetId: string; linkKind: string; createdAt: string; endedAt?: string | null }

/** GET /permits/{id} (PermitDetailView). */
export interface PermitDetail {
  id: string;
  status: string;
  current: boolean;
  permitTemplateId: string;
  name: string;
  permitTemplateVersionId?: string | null;
  versionNo?: number | null;
  maxDurationMinutes?: number | null;
  minWaitMinutes?: number | null;
  fieldsSchema: PermitField[];
  signerSlots: PermitSlotDef[];
  slots: PermitSlotState[];
  fieldValues?: Record<string, unknown> | null;
  permitNumber?: string | null;
  issuedAt?: string | null;
  expiresAt?: string | null;
  expiredAt?: string | null;
  cancelledAt?: string | null;
  cancelReason?: string | null;
  workOrderId?: string | null;
  subjectKind?: string | null;
  subjectId?: string | null;
  siteId: string;
  hardStop: boolean;
  enteredBy: string;
  links: PermitLink[];
  rowVersion: number;
  requestedDurationMinutes?: number | null;
  durationSetBy?: string | null;
  entries?: PermitEntry[] | null;
  children?: PermitChild[] | null;
  cancelAuthorityBasis?: string | null;
  templateCode?: string | null;
}

/** GET /permits (PermitBoardRow). */
export interface PermitBoardRow {
  id: string;
  permitNumber?: string | null;
  permitTemplateId: string;
  templateName: string;
  templateCode?: string | null;
  versionNo?: number | null;
  subjectKind?: string | null;
  subjectId?: string | null;
  subjectName?: string | null;
  workOrderId?: string | null;
  siteId: string;
  supervisorUserId?: string | null;
  supervisorName?: string | null;
  status: string;
  boardState: string;
  issuedAt?: string | null;
  expiresAt?: string | null;
  expiresAtLocal?: string | null;
  minutesLeft?: number | null;
  entrantsCount?: number | null;
  openChildren: number;
}

export interface PermitBoardResult { items: PermitBoardRow[]; nextCursor?: string | null }

/** GET /permits/review-list (PermitReviewListRow). */
export interface PermitReviewRow {
  permitId: string;
  permitNumber?: string | null;
  permitTemplateId: string;
  templateName: string;
  subjectKind?: string | null;
  subjectName?: string | null;
  siteId: string;
  siteName?: string | null;
  issuedAt?: string | null;
  cancelledAt?: string | null;
  cancelledByName?: string | null;
  problemsNoted: boolean;
  problemsText?: string | null;
  listedBecause: string;
  reviewedInRecordId?: string | null;
  reviewedInTitle?: string | null;
  reviewedOn?: string | null;
  reviewDue?: string | null;
}

/** GET /permits/{id}/cancel-preview (PermitCancelPreview). */
export interface PermitCancelPreview {
  permitId: string;
  status: string;
  children: PermitChild[];
  atCancelFields: PermitField[];
  minimumWait: { outcome: string; earliestCloseAt?: string | null; earliestCloseLocal?: string | null; anchorField?: string | null };
  overrideNeeded: boolean;
}

/** GET /permits/{id}/print (PermitPrintView). */
export interface PermitPrintView {
  permitId: string;
  templateName: string;
  versionNo?: number | null;
  permitNumber?: string | null;
  status: string;
  hardStop: boolean;
  siteName?: string | null;
  fields: { key: string; label: string; value?: string | null }[];
  entries: PermitEntry[];
  signatures: { slotNo: number; meaning: string; signerName?: string | null; signedAt?: string | null; signedAtLocal?: string | null }[];
  issuedAtLocal?: string | null;
  expiresAtLocal?: string | null;
  cancelledAtLocal?: string | null;
  cancelReason?: string | null;
  qrTarget: string;
}

/** A permit template as listed (GET /checklists/permit-templates). */
export interface PermitTemplateRow { id: string; name: string; active?: boolean; legallyRequired?: boolean }

/** A version of a permit template (GET /checklists/permit-templates/{id} versions). */
export interface PermitVersionRow {
  id: string;
  versionNo: number;
  state: string;
  fieldsSchema?: PermitField[] | null;
  maxDurationMinutes?: number | null;
  durationRequired?: boolean | null;
  cancelRequiresSignature?: boolean | null;
  effectiveFrom?: string | null;
}

/** The board statuses a person may filter by (open permits only: S37 keeps expired-not-cancelled open). */
export const BOARD_STATUSES = ['pending', 'current', 'expired'] as const;

/** The longest text a permit field takes (PermitRules.MaxTextValue); the server states it again. */
export const PERMIT_TEXT_MAX = 1000;
export const TESTER_MAX = 40;
export const REASON_MAX = 500;

/**
 * D2 (Run 12 R1g pattern, F656): the site a site-scoped permit screen opens on - the shell switcher's site when it is one of the person's
 * sites, else the person's first site; '' only when the person has no site (the screen then asks nothing: never a request without siteId).
 */
export function permitSite(session: Session): string {
  const own = session.me()?.sites ?? [];
  const chosen = session.siteId();
  return own.some((x) => x.id === chosen) ? chosen : (own[0]?.id ?? '');
}

/** The time zone of one of the person's sites ('UTC' when unknown). */
export function zoneOf(session: Session, siteId: string | null | undefined): string {
  return session.me()?.sites?.find((s) => s.id === siteId)?.timeZone || 'UTC';
}

/** The input type of a field kind (choice and person are selects). */
export function inputType(kind: string): string {
  return kind === 'number' ? 'number' : kind === 'date' ? 'date' : kind === 'datetime' ? 'datetime-local' : 'text';
}

/** The form text of a stored value: a datetime instant as the site's local "yyyy-MM-ddTHH:mm"; others as text. */
export function formText(f: PermitField, value: unknown, zone: string): string {
  if (value === null || value === undefined) return '';
  if (f.type === 'datetime' && typeof value === 'string') {
    const ms = Date.parse(value);
    return Number.isNaN(ms) ? value : localInZone(ms, zone);
  }
  return String(value);
}

/** The wire value of a form text (null when empty): a number as a number, a datetime read in the site's zone as an ISO instant. */
export function wireValue(f: PermitField, raw: string, zone: string): unknown {
  const v = f.type === 'text' ? raw.trim() : raw;
  if (!v) return null;
  if (f.type === 'number') {
    const n = Number(v);
    return Number.isFinite(n) ? n : v;
  }
  if (f.type === 'datetime') return siteInstant(v, zone) ?? v;
  return v;
}

/** The fields a coded refusal names (body.fields [{key,label}]) for the codes given; [] for any other answer. */
export function namedFields(e: unknown, codes: string[]): { key: string; label: string }[] {
  const body = (e as ApiError | null)?.body as { code?: unknown; fields?: unknown } | null;
  if (!body || typeof body.code !== 'string' || !codes.includes(body.code) || !Array.isArray(body.fields)) return [];
  return (body.fields as unknown[])
    .map((x) => (typeof x === 'string' ? { key: x, label: x } : (x as { key?: unknown; label?: unknown })))
    .filter((x): x is { key: string; label: string } => typeof x?.key === 'string')
    .map((x) => ({ key: x.key, label: typeof x.label === 'string' ? x.label : x.key }));
}

/** The per-field messages of a refused write keyed by field key ("fieldValues.<key>" and "fieldValues[<key>]" forms). */
export function fieldValueErrors(e: unknown): Record<string, string> {
  if (!(e instanceof ApiError)) return {};
  const out: Record<string, string> = {};
  for (const [k, v] of Object.entries(e.fieldErrors())) {
    const m = /^fieldValues(?:\.|\[)([^\]]+)\]?$/i.exec(k);
    if (m) out[m[1]] = v;
  }
  return out;
}

/** The text of an entry value for a table cell. */
export function entryText(v: unknown): string {
  if (v === null || v === undefined) return '';
  return typeof v === 'object' ? JSON.stringify(v) : String(v);
}
