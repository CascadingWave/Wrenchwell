import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import { ApiError } from '../../core/api';
import { imp } from '../../core/strings/imports';
import { w7 } from '../../core/strings/work-orders-r7a';

// ---------- API shapes (camelCase JSON of ImportApi.cs and ImportContracts.cs) ----------

export interface ImportColumn {
  name: string;
  required: boolean;
  description: string;
  example: string | null;
  /** Run 7 R3 (ONB-R7-5): other header names the server accepts for this column, when the template view sends them. */
  aliases?: string[];
}

export interface ImportTemplateView {
  kind: string;
  version: number;
  importOrder: number;
  columns: ImportColumn[];
  permissionArea: string;
  permissionAction: string;
  canImport: boolean;
}

export interface ImportListItem {
  id: string;
  batchNumber: string;
  kind: string;
  fileName: string;
  uploadedByName: string;
  uploadedAt: string;
  status: string;
  rowsTotal: number;
  rowsOk: number;
  rowsError: number;
  hasErrorFile: boolean;
  /** UX1 Round B: an uncommitted batch of the caller (validated -> step 3 of 5, dry_run_done -> step 5 of 5), else null. */
  draft?: { step: number; of: number } | null;
  discardable?: boolean;
}

/** GET /imports/drafts/others (imports.administer): other people's uncommitted batches; no rows, no file, no resume. */
export interface OtherDraftItem {
  id: string;
  number: string;
  kind: string;
  fileName: string;
  ownerName: string;
  createdAt: string;
  step: number;
  of: number;
  rowVersion: number;
}

export interface ImportPage {
  items: ImportListItem[];
  total: number;
  pageNumber: number;
  pageSize: number;
  anyBatches: boolean;
  canStart: boolean;
  timeZone: string;
}

export interface ImportCounts {
  created: number;
  updated: number;
  unchanged: number;
  errors: number;
  skipped: number;
  pending: number;
}

export interface ImportBatchDetail {
  id: string;
  batchNumber: string;
  kind: string;
  templateVersion: number;
  sourceFileId: string;
  fileName: string;
  fileSizeBytes: number;
  fileHash: string;
  mode: string;
  skipBadRows: boolean;
  status: string;
  uploadedByName: string;
  uploadedAt: string;
  committedByName: string | null;
  committedAt: string | null;
  rowsTotal: number;
  counts: ImportCounts;
  hasErrorFile: boolean;
  duplicateOfBatch: string | null;
  warnings: string[];
  canRun: boolean;
  canUndo: boolean;
  rowVersion: number;
  timeZone: string;
  /** Run 7 R3 (ONB-R7-5): the column map the batch was uploaded with ({ file header: template column }), null when none. */
  columnMap?: Record<string, string> | null;
}

export interface ImportMessage {
  column: string | null;
  text: string;
  isWarning: boolean;
}

export interface ImportRowView {
  rowNumber: number;
  rawValues: Record<string, string | null>;
  outcome: string;
  messages: ImportMessage[];
  externalKey: string | null;
  targetRecordType: string | null;
  targetRecordId: string | null;
}

export interface ImportRowPage {
  items: ImportRowView[];
  total: number;
  pageNumber: number;
  pageSize: number;
}

export interface UndoCheck {
  canUndo: boolean;
  reason: string | null;
  recordsToUndo: number;
}

// ---------- labels and tones (icon plus label plus colour, never colour alone) ----------

/** Run 3 R7a F130 (WOM-44): the work order history template; its label lives in the lazy R7a strings, not in the initial bundle. */
export const kindLabel = (k: string): string => imp.kinds[k] ?? (k === 'work_orders' ? w7.importKind : k);
export const statusLabel = (s: string): string => imp.statuses[s] ?? s;
export const outcomeLabel = (o: string): string => imp.outcomes[o] ?? o;

export function statusTone(s: string): string {
  return ({ committed: 'success', rejected: 'danger', dry_run_done: 'info', validated: 'info', uploaded: 'neutral', undone: 'neutral', discarded: 'neutral' } as Record<string, string>)[s] ?? 'neutral';
}

// ---------- the import wizard's steps (UX1 Round B; Standard 10.2, 10.4, 10.7, 10.9) ----------

export const IMPORT_STEPS = 5;

/** An uncommitted batch (contract A): validated or dry_run_done. Every other status belongs to the batch record. */
export function isUncommitted(status: string): boolean {
  return status === 'validated' || status === 'dry_run_done';
}

/** The first step that is not Done for an uncommitted batch (Resume opens it): validated -> 3, dry_run_done -> 5. */
export function draftStep(status: string): number {
  return status === 'dry_run_done' ? 5 : 3;
}

/**
 * The furthest step a route may show. Before a batch exists: step 1, or 2 once a template is chosen. A validated batch
 * may show steps 1 to 4 (step 3 has defaults, so step 4 is reachable without a server change); a batch with its dry run
 * done may show 1 to 5.
 */
export function maxStep(status: string | null, kindChosen: boolean): number {
  if (!status) return kindChosen ? 2 : 1;
  return status === 'dry_run_done' ? 5 : 4;
}

/** Step states for the indicator: before the shown step Done, the shown step Current (Needs attention after a failed Next). */
export function importStepStates(labels: string[], current: number, attention: boolean): { label: string; state: 'done' | 'current' | 'upcoming' | 'attention' }[] {
  return labels.map((label, i) => ({ label, state: i + 1 < current ? 'done' : i + 1 === current ? (attention ? 'attention' : 'current') : 'upcoming' }));
}

export function outcomeTone(o: string): string {
  return ({ created: 'success', updated: 'info', unchanged: 'neutral', error: 'danger', skipped: 'warning', pending: 'neutral' } as Record<string, string>)[o] ?? 'neutral';
}

/** "column: text; column: text" (errors first), or a dash. */
export function messageText(messages: ImportMessage[]): string {
  if (!messages.length) return imp.common.dash;
  const sorted = [...messages].sort((a, b) => Number(a.isWarning) - Number(b.isWarning));
  return sorted.map((m) => (m.column ? `${m.column}: ${m.text}` : m.text)).join('; ');
}

/** Raw values in file order, comma separated, as the detail screen shows them. */
export function rawText(raw: Record<string, string | null>): string {
  return Object.values(raw).filter((v) => v !== null && v !== '').join(', ');
}

/** The record a row created or changed, as a route (assets and locations have screens; classes open the class form). */
export function recordLink(row: ImportRowView): string[] | null {
  if (!row.targetRecordId) return null;
  switch (row.targetRecordType) {
    case 'asset': return ['/assets', row.targetRecordId];
    case 'location_node': return ['/locations', row.targetRecordId];
    case 'asset_class': return ['/assets/classes', row.targetRecordId];
    default: return null;
  }
}

/** Reads a file as base64 without the data-URL prefix. */
export function fileBase64(file: Blob): Promise<string> {
  return new Promise((resolve, reject) => {
    const r = new FileReader();
    r.onload = () => resolve(String(r.result).replace(/^data:[^,]*,/, ''));
    r.onerror = () => reject(r.error);
    r.readAsDataURL(file);
  });
}

/** GET a file from the API (relative URL) and save it under the name from Content-Disposition. */
export async function downloadFile(http: HttpClient, path: string, fallback: string): Promise<void> {
  try {
    const res = await firstValueFrom(http.get('/api/v1' + path, { observe: 'response', responseType: 'blob' }));
    const disposition = res.headers.get('Content-Disposition') ?? '';
    const name = /filename\*?=(?:UTF-8'')?"?([^";]+)"?/i.exec(disposition)?.[1] ?? fallback;
    const url = URL.createObjectURL(res.body ?? new Blob());
    const a = document.createElement('a');
    a.href = url;
    a.download = decodeURIComponent(name);
    document.body.appendChild(a);
    a.click();
    a.remove();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
  } catch (e) {
    if (e instanceof HttpErrorResponse) throw new ApiError(e.status, null, null);
    throw e;
  }
}
