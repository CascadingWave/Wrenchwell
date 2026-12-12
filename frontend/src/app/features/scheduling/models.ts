import { ApiError } from '../../core/api';

/** Run 4 R1c scheduling shapes (backend SiteScheduleContracts.cs, JSON camelCase). Dates are site-local dates from the server. */

export interface SiteOption {
  id: string;
  name: string;
  timeZone: string;
  status?: string;
}

export interface SiteTimeZoneHistoryItem {
  id: string;
  tzId: string;
  previousTzId: string | null;
  effectiveFrom: string;
  reason: string;
  changedBy: string | null;
  changedByName: string | null;
}

export interface SiteTimeZoneView {
  siteId: string;
  siteName: string;
  timeZone: string;
  confirmed: boolean;
  rowVersion: number;
  history: SiteTimeZoneHistoryItem[];
  siteToday?: string;
}

export interface SiteTimeZonePreview {
  valid: boolean;
  openDeadlineClocks: number;
  note: string;
}

export interface SiteExclusion {
  id: string;
  rangeId: string | null;
  name: string | null;
  exclusionKind: string;
  affects: string;
  fromDate: string;
  toDate: string;
  repeatsYearly: boolean;
  note: string | null;
  state: string;
  retiredAt: string | null;
}

export interface SiteExclusionList {
  timeZone: string;
  items: SiteExclusion[];
}

export interface AffectedOrder {
  id: string;
  number: string;
  dueDate: string | null;
}

export interface SiteExclusionAdded {
  exclusion: SiteExclusion;
  affectedOrders: AffectedOrder[];
}

/** The active sites of GET /sites (an array or { items }), else the session's own sites. */
export function sitesOf(body: unknown, fallback: SiteOption[]): SiteOption[] {
  const raw = Array.isArray(body) ? body : ((body as { items?: unknown[] } | null)?.items ?? []);
  const list = (raw as SiteOption[]).filter((x) => x && typeof x.id === 'string' && (!x.status || x.status === 'active'));
  return list.length ? list : fallback.filter((x) => !x.status || x.status === 'active');
}

/** The field keys of a 422 problem, first letter lowercased ("ToDate" and "toDate" both become "toDate"). */
export function errorsOf(x: ApiError): Record<string, string> {
  const out: Record<string, string> = {};
  for (const [k, v] of Object.entries(x.fieldErrors())) {
    const last = k.split('.').pop() ?? k;
    out[last.charAt(0).toLowerCase() + last.slice(1)] = v;
  }
  return out;
}
