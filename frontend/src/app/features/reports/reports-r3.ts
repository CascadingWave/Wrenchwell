import { HttpClient, HttpErrorResponse, HttpParams } from '@angular/common/http';
import { firstValueFrom } from 'rxjs';
import { ApiError, Problem } from '../../core/api';
import type { Api } from '../../core/api';
import { uuidv7 } from '../work-orders/client-id';
import { codeOf } from './reports-models';

/**
 * Run 6 R3b reporting models (backend Wrenchwell.Modules.Reporting.Contracts/ReportingR3DashContracts.cs and ReportingR3CatalogContracts.cs,
 * camelCase JSON) and the small pure helpers of the R3 screens. The server owns every decision: tile values, notices, as-of texts, links,
 * allowed actions, the catalog list, the builder allow-list and the import/export permissions are shown, never re-derived.
 */

export interface DashboardTrendPoint { periodStart: string; periodEnd: string; value?: number; reasonCode: string | null }
export interface DashboardTile {
  id: string | null; kind: string; ref: string; title: string; position: number; settings: Record<string, unknown> | null; value?: number; unit: string | null;
  asOf: string | null; asOfText: string | null; live: boolean; rag: string | null; ragText: string | null; reasonCode: string | null; notice: string | null;
  restricted: boolean; link: string | null; versionNo: number | null; trend?: DashboardTrendPoint[] | null; scopeLabel: string | null; definitionLink: string | null;
}
export interface DashboardActions { canEdit: boolean; canCopy: boolean; canShare: boolean; canRetire: boolean }
export interface DashboardRoleRef { roleId: string; roleName: string | null }
export interface DashboardView {
  id: string; kind: string; name: string; description: string | null; ownerUserId: string | null; ownerName: string | null; roleId: string | null; roleName: string | null;
  copiedFromId: string | null; visibility: string; state: string; retiredAt: string | null; retiredReason: string | null; rowVersion: number; layout: Record<string, unknown> | null;
  tiles: DashboardTile[]; audience: { roles: DashboardRoleRef[]; siteIds: string[] } | null; actions: DashboardActions; isHome: boolean; link: string | null;
}
export interface DashboardListItem {
  id: string; kind: string; name: string; description: string | null; ownerUserId: string | null; ownerName: string | null; roleId: string | null; roleName: string | null;
  visibility: string; state: string; tileCount: number; mine: boolean; sharedWithMe: boolean; rowVersion: number; link: string | null;
}
export interface OpsLeaderView { siteId: string | null; scopeLabel: string; asOf: string | null; tiles: DashboardTile[]; sites: { id: string; name: string }[] }

export interface CatalogItem {
  code: string; title: string; family: string; description: string; dataset: string | null; available: boolean; reason: string | null; sourceArea: string; sourceVerb: string;
  exportVerb: string | null; canExport: boolean; kpiCode: string | null; definitionLink: string | null; live: boolean;
}
export interface CatalogFamily { family: string; title: string; items: CatalogItem[] }
export interface CatalogView { families: CatalogFamily[]; count: number }

export interface DatasetColumn { code: string; label: string; type: string; operators: string[]; values: string[] | null; cost: boolean; price: boolean }
export interface DatasetView { code: string; title: string; sourceArea: string; sourceVerb: string; columns: DatasetColumn[]; hiddenColumns: number }
export interface FilterSpec { column: string; op: string; value: unknown }
export interface ReportSpecBody {
  dataset: string; columns: string[]; filters: FilterSpec[]; sort: { column: string; dir: string }[]; groupBy: string | null; aggregates: { column: string; fn: string }[];
}

export interface SavedShare { kind: string; roleId: string | null; roleName: string | null; siteId: string | null; siteName: string | null; sharedAt: string }
export interface SavedReport {
  id: string; name: string; description: string | null; dataset: string; baseReportCode: string | null; spec: Record<string, unknown>; specVersion: number; visibility: string;
  state: string; ownerUserId: string; ownerName: string | null; mine: boolean; sharedWithMe: boolean; shares: SavedShare[]; createdAt: string; updatedAt: string;
  retiredAt: string | null; retiredReason: string | null; rowVersion: number; actions: string[];
}

export interface AlertRule {
  id: string; name: string; kpiCode: string; kpiName: string; siteId: string | null; siteName: string | null; comparison: string; threshold?: number; thresholdSource: string;
  periodKind: string; cooldownHours: number; state: string; pausedReason: string | null; ownerUserId: string; ownerName: string | null;
  recipients: { userId: string; name: string | null }[]; lastFiredAt: string | null; retiredAt: string | null; retiredReason: string | null; rowVersion: number;
}

export interface ImportExportEntry {
  code: string; title: string; direction: string; area: string; verb: string; permission: string; alsoRequires: string[]; allowed: boolean; limitRule: string | null;
  limit: number | null; scope: string; route: string | null; formats: string; costColumns: boolean; seam: boolean; note: string | null;
}
export interface ImportExportCatalog { imports: ImportExportEntry[]; exports: ImportExportEntry[]; asOf: string | null }

/** People and share audiences of the server pickers (K320: /reports/people id and name only; /reports/audiences the roles holding reports.view). */
export interface PickItem { id: string; name: string }

/** The print cap the print view pages up to (rule reporting.print max_rows; the server's print mode answers it in one response). */
export const PRINT_ROWS = 1000;

/**
 * A server link made a frontend route: the built report link /reports/viewer/<code> opens the catalog viewer, a KPI definition link
 * (/reports/kpis/<code> or /reports/kpi/<code>) opens the KPI version screen; a link no frontend route serves is dropped (null).
 */
export function frontendLink(url: string | null | undefined): string | null {
  if (!url || !url.startsWith('/') || url.startsWith('/api/')) return null;
  const [path, q] = url.split('?');
  const viewer = /^\/reports\/viewer\/([^/]+)$/.exec(path);
  if (viewer) return `/reports/catalog/${viewer[1]}${q ? `?${q}` : ''}`;
  const kpi = /^\/reports\/kpis?\/([^/]+)$/.exec(path);
  if (kpi && !['settings', 'targets'].includes(kpi[1])) return `/reports/kpi/${kpi[1]}/versions`;
  if (/^\/reports\/(kpis|definitions)\//.test(path)) return null;
  return url;
}

/** A cell as printed: the server's value; null is a dash, never 0. */
export function cellText(v: unknown): string {
  if (v === null || v === undefined || v === '') return '-';
  if (typeof v === 'number') return new Intl.NumberFormat('en-US', { maximumFractionDigits: 2 }).format(v);
  if (typeof v === 'boolean') return v ? 'Yes' : 'No';
  if (typeof v === 'object') return JSON.stringify(v);
  return String(v);
}

/** A count with a thousands comma. */
export const countText = (n: number) => new Intl.NumberFormat('en-US').format(n);

/** The query parameters of the current URL that are report filters (everything except the viewer's own keys). */
export function filterQuery(params: Record<string, string>, own: string[] = ['siteId', 'page', 'pageSize', 'print']): Record<string, string> {
  return Object.fromEntries(Object.entries(params).filter(([k, v]) => !own.includes(k) && v !== ''));
}

/** The problem of a failed file download (the body of a blob response is the problem JSON). */
async function problemOf(e: HttpErrorResponse): Promise<ApiError> {
  let body: unknown = e.error;
  if (typeof Blob !== 'undefined' && body instanceof Blob) {
    try {
      const b = body as Blob;
      const t = typeof b.text === 'function' ? await b.text() : await new Response(b).text();
      body = JSON.parse(t);
    } catch {
      body = null;
    }
  } else if (typeof body === 'string') {
    try {
      body = JSON.parse(body);
    } catch {
      // not JSON: the raw text stays the body
    }
  }
  const problem = body && typeof body === 'object' && 'status' in body && 'title' in body ? (body as Problem) : null;
  return new ApiError(e.status, problem, body, e.headers?.get('Retry-After') ?? null);
}

/**
 * RPT-23: a CSV export through the API client (a refusal before the first byte, 422 export_too_large / export_queue_required, is shown on the
 * page); the file is saved with the server's file name. Lazy on purpose (core/api.ts is in the initial bundle).
 */
export async function downloadCsv<T = unknown>(http: HttpClient, path: string, query: Record<string, string | null | undefined>): Promise<T | null> {
  let params = new HttpParams();
  for (const [k, v] of Object.entries(query)) if (v !== null && v !== undefined && v !== '') params = params.set(k, v);
  let res;
  try {
    // code review round 2 (1): the app's own download names itself (since fix round 3 FR-R7-7 a GET never queues; kept as a harmless marker)
    res = await firstValueFrom(http.get(`/api/v1${path}`, { params, observe: 'response', responseType: 'blob', headers: { 'X-Requested-With': 'XMLHttpRequest' } }));
  } catch (e) {
    if (e instanceof HttpErrorResponse) throw await problemOf(e);
    throw e;
  }
  // Run 7 R3 (ONB-R7-8): 202 Accepted = the export was queued (above queue_rows): its JSON body is answered and no file is saved
  if (res.status === 202) return await acceptedBody<T>(res.body);
  const disposition = res.headers.get('Content-Disposition') ?? '';
  const raw = /filename\*?=(?:UTF-8'')?"?([^";]+)"?/i.exec(disposition)?.[1] ?? 'report.csv';
  let name = raw;
  try {
    name = decodeURIComponent(raw);
  } catch {
    // keep the raw name
  }
  const blob = res.body instanceof Blob ? res.body : new Blob([res.body ?? '']);
  if (typeof URL.createObjectURL !== 'function') return null;
  const href = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = href;
  a.download = name;
  a.style.display = 'none';
  document.body.appendChild(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(href), 1000);
  return null;
}

/** The JSON body of a 202 answer read as a blob (null when unreadable). */
async function acceptedBody<T>(body: unknown): Promise<T | null> {
  try {
    if (typeof Blob !== 'undefined' && body instanceof Blob) {
      const t = typeof body.text === 'function' ? await body.text() : await new Response(body).text();
      return JSON.parse(t) as T;
    }
    if (typeof body === 'string') return JSON.parse(body) as T;
    return (body as T) ?? null;
  } catch {
    return null;
  }
}

/**
 * Run 7 fix round 3 FR-R7-7 (CSE-R7-G4-06): the report Download CSV. The GET export streams at or under queue_rows; above it the server
 * answers 422 export_queue_required (a GET never queues), and the screen then queues the same report for the person through
 * POST /reports/exports with an operation id (one per press: a retried press of the same click is the same request). Answers the queued
 * request (shown as Export queued), or null when the file was downloaded.
 */
export async function downloadOrQueue<T>(http: HttpClient, api: Api, path: string, query: Record<string, string | null | undefined>,
  target: { reportCode: string } | { savedReportId: string }): Promise<T | null> {
  try {
    return await downloadCsv<T>(http, path, query);
  } catch (x) {
    if (!(x instanceof ApiError) || x.status !== 422 || codeOf(x) !== 'export_queue_required') throw x;
    const { siteId, ...rest } = query;
    const filter: Record<string, string> = {};
    for (const [k, v] of Object.entries(rest)) if (v !== null && v !== undefined && v !== '') filter[k] = v;
    return await api.post<T>('/reports/exports', { ...target, siteId: siteId || null, filter }, { 'X-Client-Operation-Id': uuidv7() });
  }
}
