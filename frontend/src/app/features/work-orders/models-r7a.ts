import { w7 } from '../../core/strings/work-orders-r7a';

/**
 * Run 3 R7a pure helpers (contract F121-F128; WOM-37, WOM-38, WOM-39, WOM-07, WOM-45): the list query and its saved-view form, the
 * export links, bulk operations and their summary, the QR deep link and the landing route, and the seam words. The API shapes are
 * the backend QA assumptions R7aQa H1-H14.
 */

export const NOT_EVALUATED = w7.words.notEvaluated;
export const NOT_CLOSED_MARK = w7.words.notClosedMark;
export const GENERATED_BADGE = w7.words.generated;
export const PM_LINE = w7.words.pmLine;
export const IMPORTED_LABEL = w7.words.imported;
export const PLANNED_REQUIRED = w7.words.plannedRequired;
/** F121: saved views are ww-saved-filters entries under the preference key filters.work-orders. */
export const SAVED_VIEWS_LIST_ID = 'work-orders';
/** F123 / spec 7.9: the only bulk operations (never close, verify, sign or complete). */
export const BULK_OPERATIONS = ['assign', 'reprioritize', 'hold', 'release', 'cancel'] as const;
export type BulkOperation = (typeof BULK_OPERATIONS)[number];
/** The shell's phone breakpoint (ww.css: max-width 760px): no bulk controls at or below it (WOM-37 AC5). */
export const PHONE_MAX_WIDTH = 760;
/** Statuses whose record is final: the detail opens first and the print view carries no working-copy mark. */
export const FINAL_STATUSES = ['closed', 'cancelled', 'declined'];

/** The list state (H1 query names). Booleans and numbers are typed here and written as text in the query. */
export interface ListState {
  q?: string | null;
  status?: string | null;
  typeId?: string | null;
  priorityId?: string | null;
  siteId?: string | null;
  locationId?: string | null;
  assigneeId?: string | null;
  unassigned?: boolean | null;
  safety?: boolean | null;
  planned?: boolean | null;
  generated?: boolean | null;
  imported?: boolean | null;
  projectId?: string | null; // Run 4 Gate 4 cheap gap: the project's member orders
  dueFrom?: string | null;
  dueTo?: string | null;
  view?: string | null;
  customFieldId?: string | null;
  customValue?: string | null;
  customMin?: string | null;
  customMax?: string | null;
  customFrom?: string | null;
  customTo?: string | null;
  sort?: string | null;
  dir?: string | null;
  columns?: string[] | null;
  page?: number | null;
  pageSize?: number | null;
}

const TEXT_KEYS = ['q', 'status', 'typeId', 'priorityId', 'siteId', 'locationId', 'assigneeId', 'projectId', 'dueFrom', 'dueTo', 'view', 'sort', 'dir'] as const;
const BOOL_KEYS = ['unassigned', 'safety', 'planned', 'generated', 'imported'] as const;
const CUSTOM_KEYS = ['customValue', 'customMin', 'customMax', 'customFrom', 'customTo'] as const;

/** H1: the list query. Blanks dropped, text trimmed, booleans as 'true'/'false', columns joined; a custom value only with its field. */
export function listParams(s: ListState): Record<string, string> {
  const out: Record<string, string> = {};
  for (const k of TEXT_KEYS) {
    const v = (s[k] ?? '').toString().trim();
    if (v) out[k] = v;
  }
  for (const k of BOOL_KEYS) {
    const v = s[k];
    if (v === true || v === false) out[k] = v ? 'true' : 'false';
  }
  const cols = columnsParam(s.columns ?? []);
  if (cols) out['columns'] = cols;
  if (s.page !== null && s.page !== undefined) out['page'] = String(s.page);
  if (s.pageSize !== null && s.pageSize !== undefined) out['pageSize'] = String(s.pageSize);
  // one custom field at a time, and only with a condition (a field chosen with no value yet filters nothing)
  const field = (s.customFieldId ?? '').trim();
  const conditions = CUSTOM_KEYS.map((k) => [k, (s[k] ?? '').toString().trim()] as const).filter(([, v]) => !!v);
  if (field && conditions.length) {
    out['customFieldId'] = field;
    for (const [k, v] of conditions) out[k] = v;
  }
  return out;
}

function query(p: Record<string, string>): string {
  return new URLSearchParams(p).toString();
}

/** F124: the export takes the same query as the list, without paging. */
export function exportUrl(s: ListState): string {
  return '/api/v1/work-orders/export.csv?' + query(viewFilters(s));
}

/** WRQ-12 AC4: the request list export takes the queue's query, without paging and blanks. */
export function requestExportUrl(p: Record<string, string>): string {
  const out: Record<string, string> = {};
  for (const [k, v] of Object.entries(p)) if (k !== 'page' && k !== 'pageSize' && v !== '' && v !== null && v !== undefined) out[k] = v;
  return '/api/v1/requests/export.csv?' + query(out);
}

/** What a saved view stores: the list query without paging (all values text). */
export function viewFilters(s: ListState): Record<string, string> {
  const p = listParams(s);
  delete p['page'];
  delete p['pageSize'];
  return p;
}

/** The inverse of viewFilters: booleans parsed, columns split, unknown keys ignored. */
export function viewState(f: Record<string, string>): ListState {
  const s: ListState = {};
  for (const k of TEXT_KEYS) if (typeof f[k] === 'string' && f[k] !== '') s[k] = f[k];
  for (const k of BOOL_KEYS) if (f[k] === 'true' || f[k] === 'false') s[k] = f[k] === 'true';
  if (f['customFieldId']) {
    s.customFieldId = f['customFieldId'];
    for (const k of CUSTOM_KEYS) if (typeof f[k] === 'string' && f[k] !== '') s[k] = f[k];
  }
  if (f['columns']) s.columns = f['columns'].split(',').filter(Boolean);
  return s;
}

/** Distinct, in order, joined with ','. */
export function columnsParam(cols: readonly string[]): string {
  return [...new Set(cols.filter(Boolean))].join(',');
}

// ---------- bulk (F123, H6) ----------

export interface BulkResult {
  id: string;
  outcome: 'applied' | 'refused' | string;
  code?: string | null;
  reason?: string | null;
  number?: string | null;
}

export interface BulkResponse {
  bulkOperationId: string;
  results: BulkResult[];
}

/** What the bulk page is handed by the list (router state; nothing secret, never in the URL). */
export interface BulkSelection {
  id: string;
  number: string;
  title: string;
  status: string;
  statusLabel: string;
}

export function bulkBody(operation: string, ids: string[], params: object, clientId: string): { operation: string; ids: string[]; params: object; clientId: string } {
  return { operation, ids, params, clientId };
}

export function bulkAllowed(op: string): boolean {
  return (BULK_OPERATIONS as readonly string[]).includes(op);
}

export function bulkSummary(results: BulkResult[]): { applied: number; refused: number; total: number; text: string } {
  const applied = results.filter((r) => r.outcome === 'applied').length;
  const total = results.length;
  return { applied, refused: total - applied, total, text: w7.bulk.applied.replace('{applied}', String(applied)).replace('{total}', String(total)) };
}

/** WOM-37 AC5: bulk controls only above the phone breakpoint and with work_orders.edit. */
export function bulkOffered(viewportWidth: number, canEdit: boolean): boolean {
  return canEdit && viewportWidth > PHONE_MAX_WIDTH;
}

// ---------- QR deep link (F127, WOM-39) ----------

/** The text the QR encodes: the origin, /w/ and the opaque code; nothing else (WOM-39 AC2). */
export function woDeepLink(origin: string, qrCode: string): string {
  return `${origin.replace(/\/+$/, '')}/w/${qrCode}`;
}

/** WOM-39 AC5: a technician opens the execute screen of an open order; staff, and everyone on a final order, the detail. */
export function landingRoute(v: { id: string; status: string }, technician: boolean): string {
  return technician && !FINAL_STATUSES.includes(v.status) ? `/work/${v.id}` : `/work-orders/${v.id}`;
}

// ---------- seams (F128, WOM-07, WOM-45) ----------

export function brokeInLabel(v: boolean | null | undefined): string {
  return v === true ? w7.seams.yes : v === false ? w7.seams.no : NOT_EVALUATED;
}

export function brokeInBody(value: boolean, reason: string, rowVersion: number): { value: boolean; reason: string; rowVersion: number } {
  return { value, reason: reason.trim(), rowVersion };
}

/** The add form's rule (F133): planned or unplanned is required, with no default. */
export function plannedError(v: boolean | null): string {
  return v === true || v === false ? '' : PLANNED_REQUIRED;
}

export function plannedLocked(v: { generated?: boolean | null; pmScheduleId?: string | null }): boolean {
  return v.generated === true || !!v.pmScheduleId;
}

// ---------- print (F125) ----------

export function printMark(status: string): string {
  return FINAL_STATUSES.includes(status) ? '' : NOT_CLOSED_MARK;
}

/** The R7a fields of the order view and the list item (H3, F128); read defensively. */
export interface R7aViewFields {
  brokeIntoSchedule?: boolean | null;
  brokeInOverrideReason?: string | null;
  brokeInOverriddenByName?: string | null;
  provisionalAlias?: string | null;
}

export interface R7aListItem {
  id: string;
  number: string;
  title: string;
  status: string;
  statusLabel: string;
  priorityLabel: string;
  siteName: string;
  assetName: string | null;
  dueDate: string | null;
  safetyFlag: boolean;
  typeLabel?: string | null;
  assigneeNames?: string[] | null;
  assignedTo?: string | null;
  customValues?: Record<string, unknown> | null;
  customFields?: { definitionId: string; value: unknown }[] | null;
}

/** A custom column's value of a list item (customValues object or customFields array). */
export function customCell(item: R7aListItem, definitionId: string): string {
  const fromMap = item.customValues?.[definitionId];
  const v = fromMap !== undefined ? fromMap : item.customFields?.find((x) => x.definitionId === definitionId)?.value;
  if (v === null || v === undefined || v === '') return '';
  if (typeof v === 'boolean') return v ? w7.seams.yes : w7.seams.no;
  return String(v);
}
