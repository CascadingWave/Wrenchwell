import { fmt } from '../../core/i18n';
import { rec } from '../../core/strings/asset-records';
import { LookupItem } from '../assets/models';
import type { Tone } from '../../shell/table/status-badge';

// ---------- API shapes (backend Wrenchwell.Modules.Assets.Contracts/AssetRecordContracts.cs) ----------

export interface UploadRulesView {
  extensions: string[];
  contentTypes: string[];
  maxBytes: number;
  citation: string;
}

export interface DocumentRevisionRow {
  id: string;
  revisionNo: number;
  fileName: string;
  contentType: string;
  sizeBytes: number;
  sha256: string;
  revisionNote: string | null;
  effectiveDate: string | null;
  uploadedAt: string;
  uploadedByName: string;
  supersededAt: string | null;
  current: boolean;
}

export interface DocumentRow {
  id: string;
  title: string;
  categoryValueId: string;
  categoryLabel: string;
  description: string | null;
  status: string;
  currentRevisionNo: number | null;
  offlineWanted: boolean;
  archivedAt: string | null;
  rowVersion: number;
  revisions: DocumentRevisionRow[];
}

export interface AssetDocumentsView {
  assetId: string;
  items: DocumentRow[];
  categories: LookupItem[];
  rules: UploadRulesView;
  permissions: { canAdd: boolean; canRevise: boolean; canArchive: boolean; readOnlyReason: string | null };
}

export interface WarrantyDocumentRef {
  documentId: string;
  title: string;
}

export interface WarrantyRow {
  id: string;
  provider: string;
  startDate: string;
  endDate: string;
  terms: string | null;
  alertLeadDays: number;
  alertFrom: string;
  status: string;
  documents: WarrantyDocumentRef[];
  createdAt: string;
  createdByName: string;
}

export interface AssetWarrantiesView {
  assetId: string;
  today: string;
  items: WarrantyRow[];
  defaultLeadDays: number;
  defaultLeadDaysCitation: string;
  documentChoices: WarrantyDocumentRef[];
  canAdd: boolean;
  readOnlyReason: string | null;
}

export interface BomLineRow {
  id: string;
  partDescription: string;
  quantity: number;
  note: string | null;
  partId: string | null;
  createdAt: string;
  createdByName: string;
}

export interface AssetBomView {
  assetId: string;
  items: BomLineRow[];
  canAdd: boolean;
  readOnlyReason: string | null;
}

export interface CostLine {
  code: string;
  label: string;
  amount: number | null;
  state: 'value' | 'not_recorded' | 'provided_with_work_orders' | 'reference';
  definition: string;
  inTotal: boolean;
}

export interface DowntimeCostInterval {
  start: string;
  end: string | null;
  hours: number | null;
  ratePerHour: number | null;
  rateSource: string | null;
  cost: number | null;
  notCountedReason: string | null;
}

export interface CostOfOwnershipView {
  assetId: string;
  currency: string;
  lines: CostLine[];
  knownTotal: number;
  knownTotalDefinition: string;
  downtime: DowntimeCostInterval[];
  timeZone: string;
  computedAt: string;
}

export interface ClassFieldDefinition {
  definitionId: string;
  label: string;
  dataKind: 'text' | 'number' | 'date' | 'boolean' | 'choice';
  choices: string[] | null;
  required: boolean;
  defaultValue: string | null;
  helpText: string | null;
}

export interface AssetClassFieldValue {
  definitionId: string;
  label: string;
  dataKind: ClassFieldDefinition['dataKind'];
  choices: string[] | null;
  required: boolean;
  value: string | null;
  helpText: string | null;
  fromClass: boolean;
}

export interface AssetClassFieldsView {
  assetId: string;
  classId: string;
  fields: AssetClassFieldValue[];
  canEdit: boolean;
  readOnlyReason: string | null;
}

export interface CustomFieldInput {
  definitionId: string;
  value: string | null;
}

// ---------- pure helpers (unit tested) ----------

/** Bytes as the screen shows them: "25 MB", "512 KB", "300 bytes". */
export function sizeText(bytes: number): string {
  if (bytes >= 1024 * 1024) {
    const mb = bytes / (1024 * 1024);
    return `${Number.isInteger(mb) ? mb : mb.toFixed(1)} MB`;
  }
  if (bytes >= 1024) return `${Math.round(bytes / 1024)} KB`;
  return `${bytes} bytes`;
}

export function typesText(rules: UploadRulesView): string {
  return rules.extensions.map((e) => e.replace(/^\./, '').toUpperCase()).join(', ');
}

/** The file type column: PDF, PNG, JPEG, CSV, TXT from the current revision's file name. */
export function fileType(row: DocumentRow): string {
  const cur = row.revisions.find((r) => r.current) ?? row.revisions[0];
  if (!cur) return rec.common.dash;
  const dot = cur.fileName.lastIndexOf('.');
  return dot >= 0 ? cur.fileName.slice(dot + 1).toUpperCase() : cur.contentType;
}

/** "Rev 2 (Rev 1 readable)" as in the mockup. */
export function revisionText(row: DocumentRow): string {
  const current = row.currentRevisionNo ?? 0;
  const older = row.revisions.filter((r) => r.revisionNo !== current).map((r) => r.revisionNo).sort((a, b) => a - b);
  if (!older.length) return fmt(rec.docs.revisionValue, { current });
  return fmt(older.length === 1 ? rec.docs.revisionOlder : rec.docs.revisionOlderMany, { current, older: older.join(', ') });
}

export function currentHash(row: DocumentRow): string | null {
  return (row.revisions.find((r) => r.current) ?? row.revisions[0])?.sha256 ?? null;
}

/** Client checks for Add document and Add revision; the server repeats every one (and checks the bytes). */
export function validateUpload(file: { name: string; size: number } | null, rules: UploadRulesView | null): string | null {
  if (!file) return rec.docs.fileRequired;
  if (!rules) return null;
  const dot = file.name.lastIndexOf('.');
  const ext = dot >= 0 ? file.name.slice(dot).toLowerCase() : '';
  if (!rules.extensions.includes(ext)) return fmt(rec.docs.fileType, { types: typesText(rules) });
  if (file.size > rules.maxBytes) return fmt(rec.docs.fileTooLarge, { size: sizeText(rules.maxBytes) });
  return null;
}

export interface DocumentDraft {
  title: string;
  categoryValueId: string;
  description: string;
  revisionNote: string;
  effectiveDate: string;
}

export function validateDocument(d: DocumentDraft, file: { name: string; size: number } | null, rules: UploadRulesView | null): Record<string, string> {
  const e: Record<string, string> = {};
  if (!d.title.trim()) e['title'] = rec.docs.titleRequired;
  else if (d.title.trim().length > 200) e['title'] = fmt(rec.docs.tooLong, { max: 200 });
  if (!d.categoryValueId) e['categoryValueId'] = rec.docs.categoryRequired;
  if (d.description.trim().length > 2000) e['description'] = fmt(rec.docs.tooLong, { max: 2000 });
  if (d.revisionNote.trim().length > 500) e['revisionNote'] = fmt(rec.docs.tooLong, { max: 500 });
  const f = validateUpload(file, rules);
  if (f) e['file'] = f;
  return e;
}

export interface WarrantyDraft {
  provider: string;
  startDate: string;
  endDate: string;
  terms: string;
  alertLeadDays: string;
  documentIds: string[];
}

export function validateWarranty(d: WarrantyDraft): Record<string, string> {
  const e: Record<string, string> = {};
  if (!d.provider.trim()) e['provider'] = rec.warranties.providerRequired;
  else if (d.provider.trim().length > 200) e['provider'] = fmt(rec.docs.tooLong, { max: 200 });
  if (!d.startDate) e['startDate'] = rec.warranties.startRequired;
  if (!d.endDate) e['endDate'] = rec.warranties.endRequired;
  else if (d.startDate && d.endDate < d.startDate) e['endDate'] = rec.warranties.endBeforeStart;
  if (d.terms.trim().length > 4000) e['terms'] = fmt(rec.docs.tooLong, { max: 4000 });
  if (!d.alertLeadDays.trim()) e['alertLeadDays'] = rec.warranties.leadRequired;
  else if (!/^\d+$/.test(d.alertLeadDays.trim())) e['alertLeadDays'] = rec.warranties.leadWhole;
  return e;
}

export function warrantyBody(d: WarrantyDraft): Record<string, unknown> {
  return {
    provider: d.provider.trim(), startDate: d.startDate || null, endDate: d.endDate || null, terms: d.terms.trim() || null,
    alertLeadDays: /^\d+$/.test(d.alertLeadDays.trim()) ? Number(d.alertLeadDays.trim()) : null, documentIds: d.documentIds,
  };
}

export function warrantyTone(status: string): Tone {
  return status === 'expired' ? 'neutral' : status === 'expiring' ? 'warning' : status === 'active' ? 'success' : 'info';
}

export interface BomDraft {
  partDescription: string;
  quantity: string;
  note: string;
}

export function validateBom(d: BomDraft): Record<string, string> {
  const e: Record<string, string> = {};
  if (!d.partDescription.trim()) e['partDescription'] = rec.parts.descriptionRequired;
  else if (d.partDescription.trim().length > 300) e['partDescription'] = fmt(rec.docs.tooLong, { max: 300 });
  const q = d.quantity.trim();
  if (!q) e['quantity'] = rec.parts.quantityRequired;
  else if (!/^-?\d+(\.\d+)?$/.test(q) || Number(q) <= 0) e['quantity'] = rec.parts.quantityPositive;
  else if (/\.\d{4,}$/.test(q)) e['quantity'] = rec.parts.quantityDecimals;
  if (d.note.trim().length > 500) e['note'] = fmt(rec.docs.tooLong, { max: 500 });
  return e;
}

/** A class field's value from a form control: booleans as "true"/"false", everything else trimmed; blank is null. */
export function fieldValue(v: string | boolean | null | undefined): string | null {
  if (v === true) return 'true';
  if (v === false) return 'false';
  const s = (v ?? '').trim();
  return s ? s : null;
}

/** Client checks for class fields (required, number, date); the server repeats them and checks choices. */
export function validateFields(fields: { definitionId: string; label: string; dataKind: string; required: boolean }[], values: Record<string, string>,
  enforceRequired: boolean): Record<string, string> {
  const e: Record<string, string> = {};
  for (const f of fields) {
    const v = (values[f.definitionId] ?? '').trim();
    const key = `customFields.${f.definitionId}`;
    if (!v) {
      if (enforceRequired && f.required) e[key] = fmt(rec.fields.required, { label: f.label });
      continue;
    }
    if (f.dataKind === 'number' && !/^-?\d+(\.\d+)?$/.test(v)) e[key] = fmt(rec.fields.number, { label: f.label });
    if (f.dataKind === 'date' && !/^\d{4}-\d{2}-\d{2}$/.test(v)) e[key] = fmt(rec.fields.date, { label: f.label });
  }
  return e;
}

export function fieldInputs(fields: { definitionId: string }[], values: Record<string, string>): CustomFieldInput[] {
  return fields.map((f) => ({ definitionId: f.definitionId, value: fieldValue(values[f.definitionId]) }));
}

/** Money as the Cost tab shows it: "USD 4,200.00". */
export function usd(v: number | null | undefined): string {
  if (v === null || v === undefined) return rec.common.dash;
  return `USD ${v.toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 })}`;
}
