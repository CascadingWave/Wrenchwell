import { fmt } from '../../core/i18n';
import { loc } from '../../core/strings/locations';

// ---------- API shapes (backend Wrenchwell.Modules.Locations.Contracts / Catalog.Contracts) ----------

export interface DepthGuidance {
  warnAboveLevels: number | null;
  citation: string | null;
  exceeded: boolean;
}

export interface TreeNodeRow {
  id: string;
  name: string;
  shortCode: string | null;
  nodeTypeId: string;
  nodeTypeName: string;
  parentId: string | null;
  isRoot: boolean;
  status: 'active' | 'closed';
  level: number;
  childCount: number;
}

export interface TreeLevel {
  items: TreeNodeRow[];
  treeLevels: number;
  guidance: DepthGuidance;
}

export interface SearchRow {
  id: string;
  name: string;
  shortCode: string | null;
  nodeTypeId: string;
  nodeTypeName: string;
  path: string;
  status: 'active' | 'closed';
  level: number;
}

export interface SearchPage {
  items: SearchRow[];
  total: number;
  pageNumber: number;
  pageSize: number;
}

export interface PathItem {
  id: string;
  name: string;
  shortCode: string | null;
  nodeTypeId: string;
  nodeTypeName: string;
  status: string;
  level: number;
}

export interface MoveRow {
  id: string;
  movedAt: string;
  byName: string;
  previousParentId: string;
  previousParentPath: string;
  newParentId: string;
  newParentPath: string;
  reason: string;
  assetsAffected: number | null;
}

export interface LocationDetail {
  id: string;
  name: string;
  shortCode: string | null;
  nodeTypeId: string;
  nodeTypeName: string;
  parentId: string | null;
  parentPath: string | null;
  isRoot: boolean;
  description: string | null;
  externalKey: string | null;
  status: 'active' | 'closed';
  rowVersion: number;
  siteId: string;
  siteName: string;
  siteShortCode: string | null;
  siteTimeZone: string;
  level: number;
  path: PathItem[];
  closedAncestorName: string | null;
  guidance: DepthGuidance;
  children: { id: string; name: string; shortCode: string | null; nodeTypeName: string; status: string }[];
  assetCount: number;
  assets: { id: string; tag: string; name: string; status: string }[];
  moves: MoveRow[];
  updatedAt: string;
  updatedByName: string | null;
  /** Run 9 R4 (PEN-40, D18): the custom fields, the live pack flags and the flags that can be set now (fields-flags.ts). */
  fields?: { definitionId: string; label: string; dataKind: string; required: boolean; value: string | null }[] | null;
  packFlags?: { code: string; name: string; note: string | null; setAt: string; setByName: string | null; packOn: boolean }[] | null;
  availableFlags?: { code: string; name: string; appliesTo: string }[] | null;
}

export interface LocationType {
  id: string;
  name: string;
  levelGuidance: string | null;
  isRootType: boolean;
  active: boolean;
  allowedParentTypeIds: string[];
  nodeCount: number;
  rowVersion: number;
}

export interface RateRef {
  id: string;
  appliesTo: string;
  targetId: string;
  ratePerHour: number;
  currency: string;
  effectiveFrom: string;
  effectiveTo: string | null;
  note: string | null;
}

export interface ClassRow {
  id: string;
  name: string;
  parentClassName: string | null;
  namingConvention: string | null;
  defaultCriticalityLabel: string | null;
  downtimeRatePerHour: number | null;
  status: 'active' | 'retired';
  assetCount: number;
}

export interface ClassPage {
  items: ClassRow[];
  total: number;
  pageNumber: number;
  pageSize: number;
}

export interface DefaultFieldView {
  id: string;
  customFieldDefinitionId: string;
  label: string;
  dataKind: 'text' | 'number' | 'date' | 'boolean' | 'choice';
  choices: string[] | null;
  defaultValue: string | null;
  required: boolean;
}

export interface ClassDetail {
  id: string;
  name: string;
  description: string | null;
  parentClassId: string | null;
  parentClassName: string | null;
  namingConvention: string | null;
  defaultCriticalityLevelId: string | null;
  defaultCriticalityLabel: string | null;
  defaultCriticalityConsequence: string | null;
  currentRate: RateRef | null;
  rateHistory: RateRef[];
  defaultFields: DefaultFieldView[];
  status: 'active' | 'retired';
  assetCount: number;
  rowVersion: number;
  updatedAt: string;
  updatedByName: string | null;
  /** Round E custody (AST-30): assets of a portable class can be checked out. */
  isPortable?: boolean;
  retiredAt: string | null;
  retiredByName: string | null;
}

export interface CriticalityLevel {
  id: string;
  label: string;
  rank: number;
  consequenceText: string;
  active: boolean;
  assetCount: number;
  classCount: number;
  rowVersion: number;
}

export interface CriticalityScale {
  id: string | null;
  name: string;
  levels: CriticalityLevel[];
}

/** An asset custom field offered as a class default (/asset-classes/field-options). */
export interface AssetField {
  id: string;
  assetClassId: string | null;
  label: string;
  dataKind: DefaultFieldView['dataKind'];
  choices: string[] | null;
  active: boolean;
}

// ---------- pure rules (unit-tested in locations.spec.ts) ----------

export interface LocationDraft {
  name: string;
  nodeTypeId: string;
  parentId: string;
  shortCode: string;
  description: string;
  externalKey: string;
}

export function validateLocation(d: LocationDraft, withParent = true): Record<string, string> {
  const e: Record<string, string> = {};
  if (!d.name.trim()) e['name'] = loc.add.nameRequired;
  else if (d.name.trim().length > 200) e['name'] = fmt(loc.common.tooLong, { max: 200 });
  if (!d.nodeTypeId) e['nodeTypeId'] = loc.add.typeRequired;
  if (withParent && !d.parentId) e['parentId'] = loc.add.parentRequired;
  if (!d.shortCode.trim()) e['shortCode'] = loc.add.codeRequired;
  else if (d.shortCode.trim().length > 40) e['shortCode'] = fmt(loc.common.tooLong, { max: 40 });
  if (d.description.trim().length > 2000) e['description'] = fmt(loc.common.tooLong, { max: 2000 });
  if (d.externalKey.trim().length > 100) e['externalKey'] = fmt(loc.common.tooLong, { max: 100 });
  return e;
}

/** A type may sit under a parent of type parentTypeId when it lists that type, or lists none (any parent). */
export function allowedUnder(type: LocationType, parentTypeId: string): boolean {
  return !type.isRootType && (type.allowedParentTypeIds.length === 0 || type.allowedParentTypeIds.includes(parentTypeId));
}

/** The node types offered on Add location for a chosen parent: active, not the site type, allowed under the parent. */
export function typesFor(types: LocationType[], parentTypeId: string | null): LocationType[] {
  return types.filter((t) => t.active && !t.isRootType && (parentTypeId === null || allowedUnder(t, parentTypeId)));
}

/** The depth line of the list page (mockup "Depth notice"). */
export function depthText(levels: number, g: DepthGuidance): string | null {
  if (g.warnAboveLevels === null) return null;
  return fmt(g.exceeded ? loc.list.depthOver : loc.list.depthOk, { levels: g.warnAboveLevels, depth: levels });
}

export function nodeLabel(n: { name: string; shortCode: string | null; isRoot?: boolean }): string {
  return n.isRoot && n.shortCode ? `${n.name} (${n.shortCode})` : n.name;
}

/** A rate from the text box: null for blank; NaN when not a number; a field error for negative or more than two decimals. */
export function parseRate(value: string): { rate: number | null; error: string | null } {
  const v = value.trim();
  if (!v) return { rate: null, error: null };
  if (!/^-?\d+(\.\d+)?$/.test(v)) return { rate: NaN, error: loc.form.rateNumber };
  const rate = Number(v);
  if (rate < 0) return { rate, error: loc.form.rateNegative };
  if (/\.\d{3,}$/.test(v)) return { rate, error: loc.form.rateDecimals };
  return { rate, error: null };
}

export function money(value: number | null | undefined): string {
  return value === null || value === undefined ? loc.common.dash : fmt(loc.common.usd, { amount: value.toFixed(2) });
}

export interface ClassDraft {
  name: string;
  parentClassId: string;
  description: string;
  namingConvention: string;
  defaultCriticalityLevelId: string;
  rate: string;
  isPortable: boolean;
  fields: { customFieldDefinitionId: string; label: string; dataKind: DefaultFieldView['dataKind']; choices: string[] | null; defaultValue: string; required: boolean }[];
}

export function validateClass(d: ClassDraft): Record<string, string> {
  const e: Record<string, string> = {};
  if (!d.name.trim()) e['name'] = loc.form.nameRequired;
  else if (d.name.trim().length > 150) e['name'] = fmt(loc.common.tooLong, { max: 150 });
  if (d.description.trim().length > 1000) e['description'] = fmt(loc.common.tooLong, { max: 1000 });
  if (d.namingConvention.trim().length > 200) e['namingConvention'] = fmt(loc.common.tooLong, { max: 200 });
  else if (!balanced(d.namingConvention)) e['namingConvention'] = loc.form.namingBraces;
  const r = parseRate(d.rate);
  if (r.error) e['downtimeRatePerHour'] = r.error;
  return e;
}

/** Braces in a naming convention open and close in pairs, never nested (the server checks the placeholder names). */
export function balanced(pattern: string): boolean {
  let open = false;
  for (const ch of pattern) {
    if (ch === '{') {
      if (open) return false;
      open = true;
    } else if (ch === '}') {
      if (!open) return false;
      open = false;
    }
  }
  return !open;
}

export function classBody(d: ClassDraft, rowVersion: number | null, note: string | null): Record<string, unknown> {
  return {
    name: d.name.trim(), parentClassId: d.parentClassId || null, description: d.description.trim() || null, namingConvention: d.namingConvention.trim() || null,
    defaultCriticalityLevelId: d.defaultCriticalityLevelId || null, downtimeRatePerHour: parseRate(d.rate).rate,
    defaultFields: d.fields.map((f) => ({ customFieldDefinitionId: f.customFieldDefinitionId, defaultValue: f.defaultValue.trim() || null, required: f.required })),
    rowVersion, note,
  };
}
