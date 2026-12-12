import { w5 } from '../../core/strings/work-orders-r5a';
import type { WorkOrderAssetLine } from './models';

// ---------- API shapes of Run 3 R5a (contract F68-F75; QA assumptions E1-E15 in backend tests Run3/R5aQa.cs; read defensively) ----------

/** E5: one correction of a time entry (the entry itself never changes after stop). */
export interface TimeCorrection {
  originalValues?: Record<string, unknown> | null;
  newValues?: Record<string, unknown> | null;
  reason: string;
  actorName?: string | null;
  createdAt?: string | null;
}

/** E1: a time entry. Rate and cost are omitted for callers without work_orders.view_costs (spec 8). */
export interface TimeEntryView {
  id: string;
  userId: string;
  userName?: string | null;
  state: string;
  startedAt?: string | null;
  endedAt?: string | null;
  occurredAt?: string | null;
  recordedAt?: string | null;
  hours?: number | null;
  lateEntry?: boolean | null;
  lateReason?: string | null;
  note?: string | null;
  overLimit?: boolean | null;
  rateSnapshotUsd?: number | null;
  costUsd?: number | null;
  correctionRequested?: boolean | null;
  correctionRequestReason?: string | null;
  corrections?: TimeCorrection[] | null;
  /** The backend's names: running, stopped, correction_requested, corrected; the owner's fix requests; the value after the latest correction. */
  displayState?: string | null;
  fixRequests?: { reason: string; actorName?: string | null; createdAt?: string | null }[] | null;
  correctedHours?: number | null;
  laborCostUsd?: number | null;
  rateMissing?: boolean | null;
}

/** E6: GET /work-orders/{id}/time (the totals may sit in a nested object). */
export interface TimeViewR5a {
  entries: TimeEntryView[];
  estimateHours?: number | null;
  actualHours?: number | null;
  varianceHours?: number | null;
  lateMarginMinutes?: number | null;
  totals?: { estimateHours?: number | null; actualHours?: number | null; varianceHours?: number | null } | null;
}

export interface DowntimeInterval {
  startedAt: string;
  endedAt: string | null;
  sources?: string[] | null;
}

/** E8: the merged downtime of one asset on the order. */
export interface AssetDowntime {
  assetId: string;
  lineId?: string | null;
  intervals: DowntimeInterval[];
}

/** E9: a part line (placeholder: no stock, no availability). */
export interface PartLine {
  id: string;
  workOrderAssetId?: string | null;
  itemRef?: string | null;
  description: string;
  quantity: number;
  unit?: string | null;
  unitCostUsd?: number | null;
  nonCatalogue?: boolean | null;
  reviewFlag?: boolean | null;
  state: string;
  warning?: string | null;
  rowVersion?: number | null;
  /** The server's cost wording ("Not available" when missing); the cost members are omitted without view_costs. */
  costText?: string | null;
  // Run 5 R2 (WOM-21): the catalogue reference and the stock state of the line (PartLineContracts.PartLineView)
  partId?: string | null;
  partNumber?: string | null;
  shortCode?: string | null;
  hazardous?: boolean | null;
  sdsFileId?: string | null;
  storeroomId?: string | null;
  binId?: string | null;
  reservedQuantity?: number | null;
  backorderQuantity?: number | null;
  issuedQuantity?: number | null;
  returnedQuantity?: number | null;
  stock?: { state: string; available?: number | null; short?: number | null; text: string; onOrderExpected?: string | null } | null;
  /** The actions the line takes now (server decision; lesson 22). Absent from a pre-Run 5 answer. */
  allowedActions?: string[] | null;
  reviewState?: string | null;
  /** Run 5 R3b: the line cost (a direct purchase posts its actual cost; omitted without the cost permission). */
  lineCostUsd?: number | null;
  source?: string | null;
}

/** Run 5 R2: the order of the line buttons; only the server's allowedActions are drawn. */
export const PART_LINE_ACTIONS = ['reserve', 'unreserve', 'issue', 'return', 'substitute', 'not_used'] as const;

/** The line actions to draw: exactly the server's list in a fixed order (mark_used is drawn by its own Run 3 button). */
export function lineActions(allowed: readonly string[] | null | undefined): string[] {
  const set = new Set(allowed ?? []);
  return PART_LINE_ACTIONS.filter((a) => set.has(a));
}

/** The Override reason field after a 409 insufficient_stock: only for a holder of inventory.override where the setting allows negative stock. */
export function overridePossible(code: string, canOverride: boolean, allowNegativeStock: boolean): boolean {
  return code === 'insufficient_stock' && canOverride && allowNegativeStock;
}

/** E10: another cost line (entry now, the cost roll-up in R6). */
export interface OtherCost {
  id: string;
  description: string;
  categoryId?: string | null;
  categoryLabel?: string | null;
  amountUsd?: number | null;
  occurredAt?: string | null;
  enteredByName?: string | null;
}

/** E11: an order file or photo. */
export interface OrderAttachment {
  id: string;
  fileId?: string | null;
  fileName: string;
  label?: string | null;
  contentType?: string | null;
  createdAt?: string | null;
  /** CSE-1 (F143): the server holds the bytes until the safety check clears them: no preview, no download. */
  held?: boolean | null;
  previewable?: boolean | null;
}

/** E14: one order with a failure on the asset. */
export interface AssetHistoryItem {
  id?: string | null;
  workOrderId?: string | null;
  number: string;
  title: string;
  outcome?: string | null;
  status?: string | null;
  completedAt?: string | null;
  failureOccurredAt?: string | null;
}

/** E12/E13: an asset line with the R5a fields (absent on an older answer). */
export type AssetLineR5a = WorkOrderAssetLine & {
  outcome?: string | null;
  failureOccurredAt?: string | null;
  failureTimeUnknown?: boolean | null;
  notes?: string | null;
  rowVersion?: number | null;
  removed?: boolean | null;
  removedAt?: string | null;
  /** Run 4 R5 (K82, K88): why a route stop was skipped (outcome not_applicable). */
  skipReason?: string | null;
};

/** A list value as the lookups answer it (valueId or id). */
export interface ListOption {
  id: string;
  label: string;
}

export type Outcome = 'done' | 'not_done' | 'failed' | 'not_applicable';
export const OUTCOMES: readonly Outcome[] = ['done', 'not_done', 'failed', 'not_applicable'];
export type PhotoLabel = 'before' | 'after' | 'none';
export type UploadState = 'attached' | 'not_attached' | 'refused';

// ---------- honest placeholders (F70, spec 7.5: never 0 for a missing value) ----------

export const PARTS_NOTICE = w5.parts.notice;
export const NOT_TRACKED = w5.parts.notTracked;
export const NOT_AVAILABLE = w5.parts.notAvailable;
export const RATE_MISSING = 'Rate missing';

/** The accept list of the general file picker (the file service rules; the server decides). */
export const FILE_ACCEPT = 'image/jpeg,image/png,application/pdf,text/csv,text/plain,.pdf,.csv,.txt';

// ---------- pure helpers ----------

/** h:mm:ss from the SERVER start (WOM-17-AC1), never from the page open. */
export function elapsedText(startedAt: string, now: Date): string {
  const s = Math.max(0, Math.floor((now.getTime() - Date.parse(startedAt)) / 1000));
  const two = (n: number) => String(n).padStart(2, '0');
  return `${Math.floor(s / 3600)}:${two(Math.floor((s % 3600) / 60))}:${two(s % 60)}`;
}

/** A cost: Not available when missing, never 0.00 for a missing value. */
export function costText(v: number | null | undefined): string {
  return v === null || v === undefined ? NOT_AVAILABLE : v.toFixed(2);
}

/** A rate: Rate missing when there is none, never 0. */
export function rateText(v: number | null | undefined): string {
  return v === null || v === undefined ? RATE_MISSING : v.toFixed(2);
}

/** Actual against estimate, signed, one decimal ('' without an estimate). */
export function varianceText(estimate: number | null, actual: number): string {
  if (estimate === null || estimate === undefined) return '';
  const d = Math.round((actual - estimate) * 10) / 10;
  if (d === 0) return '0.0 h';
  return `${d > 0 ? '+' : '-'}${Math.abs(d).toFixed(1)} h`;
}

/** The late-entry reason is asked only when the time is earlier than now beyond the margin. */
export function lateNeeded(occurredAt: Date, now: Date, marginMinutes: number): boolean {
  return now.getTime() - occurredAt.getTime() > marginMinutes * 60_000;
}

function blankNull(v: string | null | undefined): string | null {
  const t = (v ?? '').trim();
  return t ? t : null;
}

/** POST /work-orders/{id}/time body (TE3): hours as a number, blank text as null. */
export function timeBody(form: { person: string | null; date: string; hours: string; note: string; lateReason: string }, occurredAt: string):
  { userId: string | null; occurredAt: string; hours: number; note: string | null; lateReason: string | null } {
  return { userId: form.person || null, occurredAt, hours: Number(String(form.hours).trim().replace(',', '.')), note: blankNull(form.note), lateReason: blankNull(form.lateReason) };
}

/** PUT .../assets/{lineId}/outcome body (F72): an unknown failure time is never sent with a time. */
export function outcomeBody(outcome: string, failureAt: string | null, unknown: boolean, notes: string, rowVersion: number):
  { outcome: string; failureOccurredAt: string | null; failureTimeUnknown: boolean; notes: string | null; rowVersion: number } {
  return { outcome, failureOccurredAt: unknown ? null : failureAt, failureTimeUnknown: unknown, notes: blankNull(notes), rowVersion };
}

/** The order's downtime in hours: overlapping intervals merged, so an hour counts once; an open interval runs to now. */
export function mergedHours(intervals: readonly { startedAt: string; endedAt: string | null }[], now: Date): number {
  const spans = intervals
    .map((i) => [Date.parse(i.startedAt), i.endedAt ? Date.parse(i.endedAt) : now.getTime()] as [number, number])
    .filter(([a, b]) => !Number.isNaN(a) && !Number.isNaN(b) && b > a)
    .sort((x, y) => x[0] - y[0]);
  let total = 0;
  let cur: [number, number] | null = null;
  for (const s of spans) {
    if (cur && s[0] <= cur[1]) cur[1] = Math.max(cur[1], s[1]);
    else {
      if (cur) total += cur[1] - cur[0];
      cur = [s[0], s[1]];
    }
  }
  if (cur) total += cur[1] - cur[0];
  return total / 3_600_000;
}

/** One upload's result: attached; Not attached with Retry (no answer or a server failure); refused (a definite answer). */
export function uploadState(status: number | 'offline'): UploadState {
  if (status === 'offline' || status === 0 || status >= 500) return 'not_attached';
  if (status >= 200 && status < 300) return 'attached';
  return 'refused';
}

/** "6.00 h". */
export function hoursText(h: number | null | undefined): string {
  return h === null || h === undefined ? '-' : `${h.toFixed(2)} h`;
}

/** A photo the server will refuse anyway (HEIC, WebP, any other image type): refused before upload with the D6 message. */
export function photoRefused(file: { name: string; type: string }): boolean {
  const type = (file.type || '').toLowerCase();
  if (/\.(heic|heif|webp)$/i.test(file.name || '')) return true;
  return type.startsWith('image/') && type !== 'image/jpeg' && type !== 'image/png';
}

/** The time view, whatever shape the server answers (E6). */
export function timeViewOf(body: unknown): TimeViewR5a {
  if (Array.isArray(body)) return { entries: body as TimeEntryView[] };
  const b = (body ?? {}) as TimeViewR5a & { items?: TimeEntryView[] };
  const t = b.totals ?? {};
  return {
    ...b,
    entries: b.entries ?? b.items ?? [],
    estimateHours: b.estimateHours ?? t.estimateHours ?? null,
    actualHours: b.actualHours ?? t.actualHours ?? null,
    varianceHours: b.varianceHours ?? t.varianceHours ?? null,
  };
}

/** A list answer: a bare array or {items} (or {assets}). */
export function itemsOf<T>(body: unknown, key: 'items' | 'assets' = 'items'): T[] {
  if (Array.isArray(body)) return body as T[];
  const b = (body ?? {}) as Record<string, unknown>;
  const v = b[key] ?? b['items'];
  return Array.isArray(v) ? (v as T[]) : [];
}

/** The hours an entry stands at now: the latest correction's new hours, else the recorded hours. */
export function currentHours(e: TimeEntryView): number | null {
  if (e.correctedHours !== null && e.correctedHours !== undefined) return e.correctedHours;
  const list = e.corrections ?? [];
  for (let i = list.length - 1; i >= 0; i--) {
    const h = list[i].newValues?.['hours'];
    if (typeof h === 'number') return h;
  }
  return e.hours ?? null;
}

/** Entries in date order (oldest first), so the list reads like a time sheet. */
export function sortedEntries(list: readonly TimeEntryView[]): TimeEntryView[] {
  const at = (e: TimeEntryView) => Date.parse(e.occurredAt ?? e.startedAt ?? e.recordedAt ?? '') || 0;
  return [...list].sort((a, b) => at(a) - at(b));
}

/** Lookup values as {id, label}, from a list of {valueId|id, label}. */
export function optionsOf(list: unknown): ListOption[] {
  if (!Array.isArray(list)) return [];
  return list
    .map((x) => x as { valueId?: string; id?: string; label?: string; name?: string; active?: boolean })
    .filter((x) => x.active !== false && !!(x.valueId ?? x.id))
    .map((x) => ({ id: (x.valueId ?? x.id) as string, label: x.label ?? x.name ?? '' }));
}

/** A decimal typed in a text field (comma or point); NaN when it is not one. */
export function decimalOf(v: string): number {
  const t = (v ?? '').trim().replace(',', '.');
  return /^\d+(\.\d+)?$|^\.\d+$/.test(t) ? Number(t) : NaN;
}

/** The owner asked for a fix that is not yet filed (TE4). */
export function fixPending(e: TimeEntryView): boolean {
  return !!e.correctionRequested || e.displayState === 'correction_requested';
}

/** The reason of the latest fix request, when the server sends one. */
export function fixReasonOf(e: TimeEntryView): string | null {
  const list = e.fixRequests ?? [];
  return e.correctionRequestReason ?? (list.length ? list[list.length - 1].reason : null);
}
