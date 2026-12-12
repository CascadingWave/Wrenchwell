import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { flt } from '../../core/strings/fleet';

/**
 * Run 13 R1 (FLT-12, FLT-13, FLT-15, FLT-17; spec R1 2.2 and 6): the class rules a pack ships on an asset class (GET
 * /asset-classes/{id}/pack-config), read by the asset form, the asset record and the dispose dialog. Everything the screens do follows this
 * data; the server repeats every check.
 */
export interface RequiredFieldRule {
  /** manufacturer, model, serial_number or attribute:<code>. */
  field: string;
  label: string;
  /** The key of the server's errors dictionary for this field (year, companyNumber, ownerName). */
  error_key?: string;
  min?: number;
  max_offset_years?: number;
  message?: string;
  when?: { field: string; op: 'equals' | 'not_equals' | 'in'; value: unknown };
}

export interface ClassMeterDef { code: string; name: string; unit?: string | null; auto_create?: boolean }

export interface PackConfig {
  record_noun?: string;
  required_fields?: RequiredFieldRule[];
  protected_fields?: string[];
  identification_fields?: string[];
  ownership_fields?: string[];
  action_verbs?: { edit_identification?: string; dispose?: string };
  disposal_reason_list?: string;
  disposal_guards?: string[];
  meters?: ClassMeterDef[];
  /** Run 13 R3 close (F1281): the pack record types a person starts from an asset of the class (the asset page's New <type> links). */
  asset_record_types?: string[];
}

/** A value of a config list as a select offers it. */
export interface ReasonOption { id: string; label: string; code?: string | null }

export interface PackConfigAnswer {
  classId: string;
  packConfig: PackConfig | null;
  /** Additive (API gap G-R1-1): the values of pack_config.disposal_reason_list, when the server sends them. */
  disposalReasons?: ReasonOption[] | null;
}

/** GET /fleet/vehicles (fleet.view): one row per asset of the Fleet class at the caller's sites. */
export interface FleetVehicleRow {
  id: string;
  tag: string;
  name: string;
  manufacturer: string | null;
  model: string | null;
  serialNumber: string | null;
  status: string;
  siteId: string;
  attributes: Record<string, string | null>;
  coupledNow: string[];
  latestReadings: Record<string, number | null>;
}

/** GET /assets/{id}/attributes: one row per attribute definition in force at the asset's site. */
export interface AttributeRow {
  id: string | null;
  code: string;
  label: string;
  valueType: string;
  protected: boolean;
  value: string | null;
  effectiveFrom: string | null;
  recordedByName?: string | null;
}

/** GET /assets/{id}/couplings?on=: the units coupled on the date. */
export interface CoupledUnit { assetId: string; tag: string; kindValueId: string | null; startedOn: string; endedOn: string | null; changeoverDay: boolean }

/** A blocker of a 409 disposal_blocked. */
export interface DisposalBlocker { kind: 'hold' | 'clock' | 'out_of_service' | string; id: string; label: string; acceptsDecision: boolean }

/** The kind of input the Fleet attributes take (the attribute definitions of the Fleet pack; text when not listed). */
export const ATTRIBUTE_KINDS: Readonly<Record<string, { kind: 'integer' | 'bool' | 'text' | 'choice'; choices?: string[] }>> = {
  fleet_year: { kind: 'integer' },
  fleet_marked: { kind: 'bool' },
  fleet_company_number: { kind: 'text' },
  fleet_ownership: { kind: 'choice', choices: ['carrier_owned', 'leased', 'rented', 'driver_owned', 'other'] },
  fleet_owner_name: { kind: 'text' },
};

const ATTRIBUTE_LABELS: Readonly<Record<string, string>> = {
  fleet_year: flt.form.year, fleet_marked: flt.form.marked, fleet_company_number: flt.form.companyNumber, fleet_ownership: flt.form.ownership,
  fleet_owner_name: flt.form.ownerName,
};

/** The server's error key of a core field (the asset form's field names). */
const CORE_KEYS: Readonly<Record<string, string>> = { manufacturer: 'manufacturer', model: 'model', serial_number: 'serialNumber' };

/** The values a rule set is evaluated on: the core fields by their pack name and each attribute by its code. */
export interface VehicleValues { core: Record<string, string>; attrs: Record<string, string> }

export async function readPackConfig(api: Api, classId: string): Promise<PackConfigAnswer | null> {
  if (!classId) return null;
  try {
    return await api.get<PackConfigAnswer>(`/asset-classes/${classId}/pack-config`);
  } catch {
    return null; // no class rules read: the form behaves as for a core class; the server still applies the rules on save
  }
}

/** The attribute code of a field name (attribute:fleet_year -> fleet_year), or null for a core field. */
export function attributeCode(field: string): string | null {
  return field.startsWith('attribute:') ? field.slice('attribute:'.length) : null;
}

export function attributeLabel(cfg: PackConfig | null, code: string): string {
  const rule = (cfg?.required_fields ?? []).find((r) => r.field === `attribute:${code}`);
  return rule?.label ?? ATTRIBUTE_LABELS[code] ?? code.replace(/^fleet_/, '').replace(/_/g, ' ');
}

export function errorKey(rule: RequiredFieldRule): string {
  return rule.error_key ?? CORE_KEYS[rule.field] ?? attributeCode(rule.field) ?? rule.field;
}

function valueOf(field: string, v: VehicleValues): string {
  const code = attributeCode(field);
  return (code ? v.attrs[code] : v.core[field]) ?? '';
}

/** Whether a rule applies to the resulting values (a rule without a condition always applies). */
export function applies(rule: RequiredFieldRule, v: VehicleValues): boolean {
  const w = rule.when;
  if (!w) return true;
  const actual = valueOf(w.field, v);
  if (w.op === 'in') return Array.isArray(w.value) && w.value.map(String).includes(actual);
  const same = actual === String(w.value ?? '');
  return w.op === 'not_equals' ? !same : same;
}

/** Whether a field (manufacturer, serial_number, attribute:<code>) is required for the values as they stand. */
export function isRequired(cfg: PackConfig | null, field: string, v: VehicleValues): boolean {
  return (cfg?.required_fields ?? []).some((r) => r.field === field && applies(r, v));
}

/** A conditional field (its only rules carry a condition) is shown only while one of them applies; every other field always. */
export function isShown(cfg: PackConfig | null, code: string, v: VehicleValues): boolean {
  const rules = (cfg?.required_fields ?? []).filter((r) => r.field === `attribute:${code}`);
  return !rules.length || rules.some((r) => !r.when) || rules.some((r) => applies(r, v));
}

/** The attribute codes the class names, in order: identification, then ownership, then any other required attribute. */
export function attributeCodes(cfg: PackConfig | null): string[] {
  const out: string[] = [];
  const add = (field: string) => {
    const code = attributeCode(field);
    if (code && !out.includes(code)) out.push(code);
  };
  for (const f of cfg?.identification_fields ?? []) add(f);
  for (const f of cfg?.ownership_fields ?? []) add(f);
  for (const r of cfg?.required_fields ?? []) add(r.field);
  return out;
}

/** The ownership attribute codes (changed only with an effective date through the batch dialog once the asset exists). */
export function ownershipCodes(cfg: PackConfig | null): string[] {
  return (cfg?.ownership_fields ?? []).map(attributeCode).filter((c): c is string => !!c);
}

/** Client checks of the class rules (every applicable field present, the year in range); the server repeats them. Keys are server keys. */
export function validateVehicle(cfg: PackConfig | null, v: VehicleValues, year = new Date().getFullYear()): Record<string, string> {
  const e: Record<string, string> = {};
  for (const r of cfg?.required_fields ?? []) {
    if (!applies(r, v)) continue;
    const raw = valueOf(r.field, v).trim();
    const key = errorKey(r);
    if (!raw) {
      e[key] ??= r.message ?? fmt('{label} is required.', { label: r.label });
      continue;
    }
    if (r.min !== undefined || r.max_offset_years !== undefined) {
      const n = Number(raw);
      const min = r.min ?? Number.MIN_SAFE_INTEGER;
      const max = r.max_offset_years !== undefined ? year + r.max_offset_years : Number.MAX_SAFE_INTEGER;
      if (!Number.isInteger(n) || n < min || n > max) e[key] = fmt(flt.form.yearRange, { min: r.min ?? 0, max });
    }
  }
  return e;
}

/**
 * The attributes of a save: on create every shown code with a value; on an edit only the codes whose value differs from the value in force.
 * A conditional field that is hidden is not sent.
 */
export function attributesBody(cfg: PackConfig | null, codes: string[], v: VehicleValues, before?: Record<string, string>): { code: string; value: string }[] {
  return codes
    .filter((c) => isShown(cfg, c, v))
    .map((c) => ({ code: c, value: (v.attrs[c] ?? '').trim() }))
    .filter((x) => (before ? x.value !== (before[x.code] ?? '') : x.value !== ''));
}

/** Whether an edit changes a protected core field of the class (class, safety critical): a reason of 10 to 500 characters is then sent. */
export function protectedChange(cfg: PackConfig | null, before: { classId: string; safetyCritical: boolean }, after: { classId: string; safetyCritical: boolean }): boolean {
  const p = cfg?.protected_fields ?? [];
  return (p.includes('class') && before.classId !== after.classId) || (p.includes('safety_critical') && before.safetyCritical !== after.safetyCritical);
}

export function reasonError(reason: string): string | null {
  const n = reason.trim().length;
  return n >= 10 && n <= 500 ? null : flt.form.reasonLength;
}

export function ownershipLabel(code: string | null | undefined): string {
  return code ? flt.ownership[code] ?? code : flt.common.dash;
}

/** The meters of the class a person adds on demand (auto_create false). */
export function onDemandMeters(cfg: PackConfig | null): ClassMeterDef[] {
  return (cfg?.meters ?? []).filter((m) => !m.auto_create);
}

/** The blockers of a 409 disposal_blocked, or null for any other error. */
export function disposalBlockers(x: unknown): DisposalBlocker[] | null {
  if (!(x instanceof ApiError) || x.status !== 409) return null;
  const b = (x.problem ?? x.body) as { code?: string; blockers?: DisposalBlocker[] } | null;
  return b?.code === 'disposal_blocked' && Array.isArray(b.blockers) ? b.blockers : null;
}

/** The items list of an answer ({items: [...]}) or a bare list. */
export function itemsOf<T>(b: unknown): T[] {
  if (Array.isArray(b)) return b as T[];
  const items = (b as { items?: unknown } | null)?.items;
  return Array.isArray(items) ? (items as T[]) : [];
}

/** The values in force as code -> value (empty string when nothing is recorded). */
export function valuesOf(rows: AttributeRow[]): Record<string, string> {
  return Object.fromEntries(rows.map((r) => [r.code, r.value ?? '']));
}

/**
 * The values of the pack class's disposal reason list: the server's own list when it sends one (G-R1-1); otherwise, for a person with
 * configuration.view, the config list whose name is the list code in words (stop-gap until the read is on the pack-config answer).
 */
export async function readDisposalReasons(api: Api, answer: PackConfigAnswer | null, canReadLists: boolean): Promise<ReasonOption[] | null> {
  if (answer?.disposalReasons?.length) return answer.disposalReasons;
  const code = answer?.packConfig?.disposal_reason_list;
  if (!code || !canReadLists) return null;
  try {
    const lists = itemsOf<{ name: string; values: { id: string; code: string; label: string; active: boolean }[] }>(await api.get<unknown>('/config/lists'));
    const words = code.replace(/_/g, ' ').toLowerCase();
    const list = lists.find((l) => words === l.name.toLowerCase() || words === `${l.name.toLowerCase()}s`);
    return list ? list.values.filter((x) => x.active).map((x) => ({ id: x.id, label: x.label, code: x.code })) : null;
  } catch {
    return null;
  }
}
