import type { PersonCertification } from '../identity/person-cert-badge';
import { ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { pk } from '../../core/strings/pack-records';
import { isRetryableFailure, uuidv7 } from '../work-orders/client-id';
import { localInZone, zonedToMs } from '../assets/models';

// Run 9 R2 (PEN-13, PEN-14; Functional Spec Pack enablement R2 section 5): API shapes of the pack records (camelCase JSON).

export interface PackStatus {
  code: string;
  label: string;
  closing: boolean;
}

export interface PackField {
  code: string;
  label: string;
  /** text | decimal | integer | date | bool | choice */
  kind: string;
  required: boolean;
  maxLength?: number | null;
  scale?: number | null;
  choices?: string[] | null;
  /** Run 12 R3 (S5e, B-11): needed at the final signature (required_at certify, or a required_when condition). */
  certify?: boolean;
  /** Run 12 R3 (B-11): the condition of a required_when field (drawn only while it holds, or while it has a value). */
  when?: LayoutCondition | null;
  /** Run 12 R6 (S33, F1006): the values of a list field (the organization's config list the layout names; inactive ones only for a held code). */
  listValues?: ListValue[] | null;
  /** Run 12 R6 (SAF-65 K-PRV2): a detail-only text field (never in list rows; the server's cap message). */
  detailOnly?: boolean;
}

/** Run 12 R6 (F1006): one value of a list field as the layout answers it. */
export interface ListValue {
  code: string;
  label: string;
  active: boolean;
}

/** Run 12 R3 (B-11): a layout condition {field_key, in[] | equals} as the API answers it (camelCase). */
export interface LayoutCondition {
  fieldKey: string;
  in: string[];
}

export interface PackType {
  id?: string;
  code: string;
  name: string;
  packCode?: string;
  regulated: boolean;
  /** The level in force today (the API names it level; levelNow is accepted too). */
  level?: string;
  levelNow?: string;
  statuses: PackStatus[];
  fields: PackField[];
  /** Run 12 R1f (F629): the layout in force (null or absent for a type without layouts). */
  layout?: PackLayout | null;
}

export interface PackAddendum {
  id: string;
  seq: number;
  kind: string;
  fieldCode: string | null;
  oldValue: string | null;
  newValue: string | null;
  reason: string;
  createdByName?: string | null;
  createdAt?: string;
  addedByName?: string | null;
  addedAt?: string;
}

export interface PackSignature {
  id: string;
  recordVersion: number;
  level: string;
  authMethod: string;
  hashAlg: string;
  meaning: string;
  signedAt: string;
  signerName: string;
  /** Run 9 R3 (PEN-19-AC7, PEN-20, PEN-22-AC2): the slot, the meaning's label, the 12-hex hash prefix and an offline capture's claimed time. */
  slotNo?: number | null;
  meaningLabel?: string | null;
  hashPrefix?: string | null;
  capturedOffline?: boolean;
  clientTime?: string | null;
}

export interface PackRecord {
  id: string;
  recordTypeCode: string;
  recordTypeName?: string;
  siteId: string;
  siteName?: string | null;
  assetId: string | null;
  title: string;
  status: string;
  fields: Record<string, string | boolean | null>;
  recordVersion: number;
  rowVersion: number;
  closedAt: string | null;
  sealedRegulated: boolean;
  regulated?: boolean;
  updatedAt?: string;
  addenda: PackAddendum[];
  signatures: PackSignature[];
  /** Run 12 R1c/R1e (S5f, S42): the layout the record was written with, the lock instant of a signed record and the layout's warnings. */
  layoutVersion?: number | null;
  lockedAt?: string | null;
  warnings?: PackRecordWarning[] | null;
  /** Run 12 R1f (F629): the layout of the record's own layoutVersion (single-record answers; null for a record without one). */
  layout?: PackLayout | null;
  /** Run 12 RF D (O-1): true when the eligible-inspectors read applies to the record's type (single-record answers; missing = do not ask). */
  eligibleInspectorsApplicable?: boolean | null;
  /**
   * Run 12 R6b (F1016, RS privacy): true when the caller reads the record only as its creator through the owner-visible exception (the type is
   * hidden from them): the page is read-only on the record's own fields and asks none of the slot, signature, entry, link, retention or people reads.
   */
  ownerView?: boolean | null;
  /** Run 12 R6b (F1016): the label of the record's status in its type's status list (single-record answers). */
  statusLabel?: string | null;
}

/** Run 12 R6b (R6-D3, F1017): a person a user_ref field offers (GET /pack-records/people or /pack-records/{id}/people: id and name only). */
export interface PackPerson {
  id: string;
  name: string;
  /** Run 14 R6 (REF-59 spec line 52; FXR6-5): the badge, present only where a certification pack is on at the site (the key is omitted otherwise). */
  certification?: PersonCertification;
}

/** Run 12 R6b (R6-D3, F1017): the people answer ({ items: [{ id, name }] }) as the field's choices; never GET /users (users.view). */
export function peopleOf(b: unknown): PackPerson[] {
  return itemsOf<{ id?: string; name?: string; certification?: PersonCertification }>(b).filter((p) => typeof p?.id === 'string')
    .map((p) => ({ id: p.id as string, name: p.name ?? (p.id as string), ...(p.certification ? { certification: p.certification } : {}) }));
}

/** Run 12 R1c (S42): a warning built by the server from a layout rule (code, the matching record's date, a fixed message). */
export interface PackRecordWarning {
  code: string;
  occurredOn: string;
  message: string;
}

/** A list body: a bare array or { items }. */
export function itemsOf<T>(b: unknown): T[] {
  if (Array.isArray(b)) return b as T[];
  const items = (b as { items?: unknown } | null)?.items;
  return Array.isArray(items) ? (items as T[]) : [];
}

export const levelOf = (t: PackType | null | undefined): string => t?.levelNow ?? t?.level ?? 'simple';

export const levelText = (level: string | null | undefined): string => (level === 'part11' ? pk.levels.part11 : level === 'simple' ? pk.levels.simple : (level ?? pk.common.dash));

/** The coded refusal of a failed call: the snake code and the server's sentence (top-level code/detail or the problem's). */
export function refusal(e: unknown): { code: string | null; detail: string | null } {
  const x = e as ApiError;
  const body = (x?.body ?? null) as { code?: unknown; detail?: unknown } | null;
  const code = typeof body?.code === 'string' ? body.code : null;
  const detail = typeof body?.detail === 'string' ? body.detail : (x?.problem?.detail ?? null);
  return { code, detail };
}

/** The message to show for a failed write: the server's sentence, else the fallback. */
export function messageOf(e: unknown, fallback: string): string {
  return refusal(e).detail ?? fallback;
}

/**
 * A decimal typed as text (D3: never a JSON number): digits with an optional sign and at most `scale` places. Returns the field error, or
 * null when the value is acceptable. An empty value is left to the required check.
 */
export function decimalError(raw: string, label: string, scale: number | null | undefined, signed = false): string | null {
  const v = raw.trim();
  if (!v) return null;
  const re = signed ? /^-?\d+(\.\d+)?$/ : /^\d+(\.\d+)?$/;
  if (!re.test(v)) return fmt(pk.common.decimalInvalid, { label });
  const places = v.includes('.') ? v.split('.')[1].length : 0;
  if (scale !== null && scale !== undefined && places > scale) return fmt(pk.common.decimalPlaces, { label, scale });
  return null;
}

/** The yyyy-MM-dd of an instant in a zone (the organization's), for dates shown beside a name. */
export function dateIn(value: string | null | undefined, zone: string | null | undefined): string {
  if (!value) return pk.common.dash;
  if (/^\d{4}-\d{2}-\d{2}$/.test(value)) return value;
  try {
    return new Intl.DateTimeFormat('en-CA', { timeZone: zone || 'UTC', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date(value));
  } catch {
    return value.slice(0, 10);
  }
}

/** A fresh client operation id (UUID v7; the API keys idempotency on it). */
export const operationId = (): string => uuidv7();

/**
 * Run 9 R4-FIX2 K650 (b): the server's 422 for a client operation id already used for a different request (ClientOperationMiddleware: a
 * validation problem naming operationId). It follows a retry with a changed body after an answer that was not definitive, so the first
 * attempt may have been recorded: the screen reads its data again and tells the person to check it (no server unique rule, ruling K650).
 */
export function operationReused(e: unknown): boolean {
  const x = e as { status?: unknown; problem?: { errors?: Record<string, unknown> } | null } | null;
  return x?.status === 422 && !!x.problem?.errors && Object.prototype.hasOwnProperty.call(x.problem.errors, 'operationId');
}

/**
 * Run 9 R3-FIX2 Z1 (RS signatures): whether a failed write keeps its client operation id for the retry. An answer that is not definitive (no
 * answer at all, status 0; a timeout, 408 or an error that is not an HTTP answer; a server error, 5xx) may have been done by the server, so
 * the retry sends the SAME id (the server replays the one operation or does it once). A definitive refusal (any other 4xx) did nothing: the
 * next attempt is a new operation with a new id, as after a success or a new opening of the dialog.
 */
export function keepsOperation(e: unknown): boolean {
  const status = (e as { status?: unknown } | null)?.status;
  if (typeof status !== 'number') return true;
  return status === 408 || isRetryableFailure({ status });
}

// ---------------------------------------------------------------------------------------------------- Run 12 R1f layouts (F629, F630)

/** A field of a record layout as the API answers it (camelCase keys of the stored layout; data keys under notRequiredWhen verbatim). */
export interface LayoutField {
  code: string;
  label?: string | null;
  kind?: string | null;
  required?: boolean | null;
  requiredAt?: string | null;
  maxLength?: number | null;
  scale?: number | null;
  choices?: string[] | null;
  default?: unknown;
  notRequiredWhen?: Record<string, unknown> | null;
  /** Run 12 R3 (B-11): required at certify while the condition holds. */
  requiredWhen?: { fieldKey?: string; field_key?: string; in?: unknown[] | null; equals?: unknown } | null;
  /** Run 12 R3: a field the server derives and the form never draws. */
  hidden?: boolean | null;
  derived?: boolean | null;
  /** Run 12 R6 (S33): kind list names its config list (code) and, from F1006, carries its values. */
  list?: string | null;
  values?: { code?: unknown; label?: unknown; active?: unknown }[] | null;
  /** Run 12 R6 (SAF-65 K-PRV2): kept out of list rows, notices and general exports by the server. */
  detailOnly?: boolean | null;
}

export interface LayoutEntryStatus {
  code: string;
  closing?: boolean | null;
  transitions?: string[] | null;
}

export interface LayoutEntryKind {
  code: string;
  label?: string | null;
  fields?: LayoutField[] | null;
  statuses?: LayoutEntryStatus[] | null;
  uniqueField?: string | null;
  postLock?: boolean | null;
  minCountAtCertify?: number | null;
  duplicateMessage?: string | null;
}

/**
 * Run 12 R1f (F629, F630): a record layout as the API answers it: GET /pack-records/types `layout` (the layout in force) and GET
 * /pack-records/{id} `layout` (the record's own layout version). The screens draw forms and entry kinds from it, never from a copy.
 */
export interface PackLayout {
  layoutVersion: number;
  fields?: LayoutField[] | null;
  entryKinds?: LayoutEntryKind[] | null;
  statuses?: { code: string; label?: string | null; closing?: boolean | null; requiresVerb?: string | null }[] | null;
  lockOnSigning?: boolean | null;
  [key: string]: unknown;
}

/** An entry kind as the entries panel draws it: its fields and, per status, the statuses it moves to. */
export interface EntryKindDef {
  code: string;
  label: string;
  fields: PackField[];
  transitions: Record<string, string[]>;
  uniqueField?: string;
}

/** A code as a label ("stored_energy_steps" -> "Stored energy steps"), for a value no layout describes. */
export const labelOf = (code: string): string => (code ? code.charAt(0).toUpperCase() + code.slice(1).replace(/_/g, ' ') : code);

/** Text longer than this is drawn as a text area (a layout's long sections). */
const LONG_TEXT = 400;

/** A layout field as a form field (required at create counts as required; long text is drawn as a text area). */
export function layoutField(f: LayoutField): PackField {
  const kind = f.kind || 'text';
  const out: PackField = {
    code: f.code, label: f.label || labelOf(f.code), kind: kind === 'text' && (f.maxLength ?? 0) > LONG_TEXT ? 'longtext' : kind,
    required: !!f.required || f.requiredAt === 'create', maxLength: f.maxLength ?? null, scale: f.scale ?? null, choices: f.choices ?? null,
  };
  // Run 12 R6 (S33, F1006): a list field offers the values the layout carries (code and label; active false = no longer offered)
  if (kind === 'list') out.listValues = listValuesOf(f.values);
  if (f.detailOnly) out.detailOnly = true;
  // Run 12 R3 (S5e, B-11): required at certify, or required while a condition holds (both checked by the server at the final signature)
  const when = conditionOf(f.requiredWhen);
  if (when) out.when = when;
  if (f.requiredAt === 'certify' || when) out.certify = true;
  return out;
}

/** Run 12 R6 (F1006): the values of a list field as answered (entries without a code are left out). */
function listValuesOf(v: LayoutField['values']): ListValue[] {
  return (Array.isArray(v) ? v : []).filter((x) => x && typeof x.code === 'string')
    .map((x) => ({ code: x.code as string, label: typeof x.label === 'string' ? x.label : (x.code as string), active: x.active !== false }));
}

/**
 * Run 12 R6 (S33): the choices a list field offers now: its active values, plus the held value when it is no longer offered (a record that
 * holds a deactivated code keeps it and shows it by its label).
 */
export function listChoices(f: PackField, held: unknown): ListValue[] {
  const all = f.listValues ?? [];
  const h = typeof held === 'string' ? held : '';
  return all.filter((x) => x.active || x.code === h);
}

/** Run 12 R6 (S33): the label of a list code (the code itself when the layout carries no such value). */
export function listLabel(f: PackField | undefined, code: unknown): string {
  const c = code === null || code === undefined ? '' : String(code);
  return f?.listValues?.find((x) => x.code === c)?.label ?? c;
}

/** Run 12 R6 (SAF-65 K-PRV2): the codes of a layout's detail-only fields (never offered as a list search field). */
export function detailOnlyCodes(layout: PackLayout | null | undefined): Set<string> {
  return new Set((layout?.fields ?? []).filter((f) => !!f.detailOnly).map((f) => f.code));
}

/** Run 12 R3 (B-11): a required_when of the layout ({fieldKey, in[]} or {fieldKey, equals}), or null. */
function conditionOf(w: LayoutField['requiredWhen']): LayoutCondition | null {
  const key = w?.fieldKey ?? w?.field_key;
  if (!w || typeof key !== 'string') return null;
  const list = Array.isArray(w.in) ? w.in : w.equals !== undefined && w.equals !== null ? [w.equals] : [];
  return { fieldKey: key, in: list.map((x) => String(x)) };
}

/** Run 12 R3 (B-11): whether a condition holds against the values (stored and typed; a bool as "true"/"false"). */
export function conditionHolds(when: LayoutCondition, values: Record<string, unknown>): boolean {
  const v = values[when.fieldKey];
  if (v === null || v === undefined || v === '') return false;
  return when.in.includes(String(v));
}

/**
 * Run 12 R3 (B-11): the fields to draw now: a field with a condition only while the condition holds, while it holds a value or while it
 * carries an error (a certify refusal that names it); every other field as it is.
 */
export function shownFields(fields: PackField[], values: Record<string, unknown>, errors: Record<string, string> = {}): PackField[] {
  return fields.filter((f) => {
    if (!f.when) return true;
    const v = values[f.code];
    return conditionHolds(f.when, values) || (v !== null && v !== undefined && v !== '' && v !== false) || !!errors[f.code];
  });
}

/**
 * Run 12 R3 (stack rules: display in the site's time zone with the zone named; as the permit screens, F718): an ISO instant with an offset
 * as the site's wall clock "yyyy-MM-ddTHH:mm" in the IANA zone; '' when unreadable.
 */
export function localInput(iso: string | null | undefined, zone: string): string {
  if (!iso) return '';
  const ms = Date.parse(iso);
  return Number.isNaN(ms) ? '' : localInZone(ms, zone || 'UTC');
}

/** Run 12 R3 (S5a): a datetime-local value read as the site's wall clock in the zone, as an ISO instant (Z); null when empty or unreadable. */
export function isoInstant(local: string, zone: string): string | null {
  const v = local.trim();
  if (!v) return null;
  const ms = zonedToMs(v, zone || 'UTC');
  return Number.isNaN(ms) ? null : new Date(ms).toISOString();
}

/** Run 12 R3: the IANA zone of one of the person's sites, else the organization's zone, else UTC. */
export function siteZone(
  me: { sites?: { id: string; timeZone?: string | null }[]; organization?: { defaultTimeZone?: string | null } } | null | undefined,
  siteId: string | null | undefined,
): string {
  return me?.sites?.find((s) => s.id === siteId)?.timeZone || me?.organization?.defaultTimeZone || 'UTC';
}

/**
 * Run 12 R3 (F503): the codes a 422 required_fields_missing names (body.fields: field codes, or an entry kind needed at certify); [] for any
 * other answer.
 */
export function certifyMissing(e: unknown): string[] {
  const body = (e as ApiError | null)?.body as { code?: unknown; fields?: unknown } | null;
  return body?.code === 'required_fields_missing' && Array.isArray(body.fields) ? body.fields.filter((x): x is string => typeof x === 'string') : [];
}

/**
 * Run 12 R3 (SAF-26, SAF-27): the field a coded refusal belongs to, with the server's sentence: body.field (inspector_not_eligible,
 * fields_invalid with a field), else the layout's user_ref_requires_verb rule whose code matches (marker_approver_not_permitted: approver).
 * Only codes of the given fields; {} for any other answer.
 */
export function codedFieldErrors(e: unknown, fields: PackField[], layout?: PackLayout | null): Record<string, string> {
  const body = (e as ApiError | null)?.body as { code?: unknown; field?: unknown } | null;
  if (!body || typeof body !== 'object') return {};
  const detail = refusal(e).detail ?? '';
  const known = (code: unknown): code is string => typeof code === 'string' && fields.some((f) => f.code === code);
  if (known(body.field)) return { [body.field]: detail };
  const rules = (layout?.['userRefRequiresVerb'] ?? layout?.['user_ref_requires_verb']) as { field?: unknown; code?: unknown; message?: unknown }[] | undefined;
  const rule = Array.isArray(rules) ? rules.find((r) => r && r.code === body.code && known(r.field)) : undefined;
  if (rule && known(rule.field)) return { [rule.field]: detail || (typeof rule.message === 'string' ? rule.message : '') };
  return {};
}

/**
 * The fields to draw for a record: its own layout's (the layout the API answered), else the type's fields (a fields_schema type), else one
 * text field per value the record holds (so nothing stored is hidden). A create passes the type's layout in force. Run 12 R3: a layout field
 * marked hidden (derived by the server) is never drawn.
 */
export function layoutFields(layout: PackLayout | null | undefined, type: PackType | null | undefined, values?: Record<string, unknown> | null): PackField[] {
  // Run 14 R6 (spec 2.6): a stamp field is derived by the server, immutable and never typed: it is shown read only (stampFieldsOf), never drawn in a form
  if (layout) return (layout.fields ?? []).filter((f) => !f.hidden && f.kind !== 'stamp').map(layoutField);
  const own = type?.fields ?? [];
  if (own.length) return own;
  return Object.keys(values ?? {}).map((k) => ({ code: k, label: labelOf(k), kind: 'text', required: false, maxLength: null }));
}

/** Run 14 R6 (REF-60, spec 2.6): the stamp fields of a layout (kind stamp), shown read only as chips on the record. */
export const stampFieldsOf = (layout: PackLayout | null | undefined): { code: string; label: string }[] =>
  (layout?.fields ?? []).filter((f) => f.kind === 'stamp').map((f) => ({ code: f.code, label: f.label || labelOf(f.code) }));

/** Whether the form sends every field (a fields_schema type, as before) rather than only the changed ones (a layout or values only). */
export const sendsAllFields = (layout: PackLayout | null | undefined, type: PackType | null | undefined): boolean => !layout && (type?.fields?.length ?? 0) > 0;

/** The entry kinds of a layout (offered even with no entry yet), plus a bare kind for every other kind the entries already use. */
export function entryKindsOf(layout: PackLayout | null | undefined, entries: { entryKind: string; fields: Record<string, unknown> }[] = []): EntryKindDef[] {
  const out: EntryKindDef[] = (layout?.entryKinds ?? []).map((k) => ({
    code: k.code, label: k.label || labelOf(k.code), fields: (k.fields ?? []).map(layoutField),
    transitions: Object.fromEntries((k.statuses ?? []).map((s) => [s.code, [...(s.transitions ?? [])]])), uniqueField: k.uniqueField ?? undefined,
  }));
  for (const e of entries) {
    if (out.some((k) => k.code === e.entryKind)) continue;
    out.push({ code: e.entryKind, label: labelOf(e.entryKind), transitions: {},
      fields: Object.keys(e.fields ?? {}).map((k) => ({ code: k, label: labelOf(k), kind: 'text', required: false, maxLength: null })) });
  }
  return out;
}

/**
 * Run 12 R6 (SAF-66, F909): the open items of a refused close (409 close_requirements_open: body.items in words, from the layout's
 * close_requires messages); [] for any other answer.
 */
export function closeItemsOf(e: unknown): string[] {
  const body = (e as ApiError | null)?.body as { code?: unknown; items?: unknown } | null;
  return body?.code === 'close_requirements_open' && Array.isArray(body.items) ? body.items.filter((x): x is string => typeof x === 'string') : [];
}

/** Run 12 R6 (SAF-68, F912): GET /pack-records/{id}/retention. */
export interface PackRetention {
  recordId: string;
  recordTypeCode: string;
  retainUntil: string | null;
  status: string;
  text: string;
  /** Run 15 R8 (FDA-49-AC1): the source citation of the policy that set the date (absent from an older server). */
  citation?: string | null;
}

/** Run 12 R6 (SAF-66 AC1): the answer of POST /pack-records/{id}/corrective-work-orders. */
export interface CorrectiveWorkOrder {
  workOrderId: string;
  workOrderNumber: string;
  linkId: string;
}
