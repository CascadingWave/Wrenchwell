import { ApiError } from '../../core/api';
import type { CategoryOption } from './models-r2b';

/**
 * Run 3 R2a request models: the JSON of the request and intake endpoints (backend Modules.Work.Contracts
 * RequestContracts.cs, camelCase) and small pure helpers of the request screens.
 */

export const URGENCIES = ['low', 'normal', 'urgent'] as const;
export type Urgency = (typeof URGENCIES)[number];

// ---------- public intake ----------

export interface PublicForm {
  status: string;
  emergencyNotice: string | null;
  siteName?: string | null;
  locations: { id: string; label: string }[];
  photosAccepted: boolean;
  maxPhotos: number;
  maxPhotoMb?: number;
  formToken: string;
  /** R2b: active categories with only their visibleToAnonymous questions. */
  categories?: CategoryOption[];
}

export interface PublicAsset {
  assetId: string;
  label: string;
  locationId: string;
}

export interface ConfirmResult {
  referenceCode: string;
  status: 'received' | 'held' | string;
  alreadyConfirmed: boolean;
}

export interface PublicStatusView {
  referenceCode: string;
  status: string;
  statusLabel: string;
  submittedAt: string;
  locationLabel: string;
  description: string;
  lastUpdate: string;
  /** R3a F45: requester-visible messages only; the author is "You" or "Maintenance team" as the server words it. */
  comments?: { body: string; author?: string | null; postedAt: string }[] | null;
  /** R3a: the decline message, only when declined. */
  declineReason?: string | null;
  /** R3a: what the requester may do now (reply, withdraw). */
  actions?: string[] | null;
}

/** What the sent page shows, handed over in the navigation state (never in storage). */
export interface SentState {
  referenceCode: string;
  notice: string | null;
  safety: boolean;
}

// ---------- staff ----------

/** GET /requests/lookups (requests.create): the caller's sites and their locations. */
export interface RequestLookups {
  sites: { id: string; name: string }[];
  locations: { id: string; siteId: string; label: string }[];
  /** R2b: active categories with their current form version and questions. */
  categories?: CategoryOption[];
}

export interface RequestView {
  id: string;
  referenceCode: string;
  status: string;
  statusLabel: string;
  source: string;
  siteId: string;
  siteName: string;
  locationId: string;
  locationLabel: string;
  assetId: string | null;
  assetName: string | null;
  description: string;
  suggestedUrgency: string;
  safetyFlag: boolean;
  submittedAt: string;
  rowVersion: number;
}

export interface RequestListItem {
  id: string;
  referenceCode: string;
  status: string;
  statusLabel: string;
  submittedAt: string;
  siteId: string;
  locationId: string;
  locationLabel: string;
  safetyFlag: boolean;
  source: string;
  description?: string;
}

export interface RequestPage {
  items: RequestListItem[];
  total: number;
}

// ---------- intake links (admin) ----------

export interface IntakeReviewer {
  userId: string;
  name: string;
  kind: 'designated' | 'fallback' | string;
  eligible: boolean;
}

export interface IntakeLinkView {
  id: string;
  siteId: string;
  siteName: string;
  label: string;
  status: 'disabled' | 'enabled' | 'expired' | 'retired' | string;
  expiresAt: string | null;
  scopeLocationId: string;
  scopeLabel: string;
  emergencyNotice: string | null;
  showSiteName: boolean;
  holdUnknownContacts: boolean;
  rotatedFromId: string | null;
  retiredAt: string | null;
  graceUntil: string | null;
  reviewers: IntakeReviewer[];
  rowVersion: number;
  /** The link's own public-intake limits (null = the organization's requests.intake setting). */
  ratePerIpHour?: number | null;
  ratePerLinkHour?: number | null;
  ratePerContactDay?: number | null;
  safetyBypassPerLinkHour?: number | null;
  safetyBypassPerContactDay?: number | null;
}

export interface IntakeLinkIssued {
  link: IntakeLinkView;
  token: string;
  url: string;
}

/** The plain link of a create or rotate answer, kept in page memory only (never stored), with its QR when it was served. */
export interface IssuedLink {
  url: string;
  qrSvg: string | null;
}

// ---------- helpers ----------

/** The code of a problem answer (problem.code or body.code), or null. */
export function codeOf(x: unknown): string | null {
  if (!(x instanceof ApiError)) return null;
  const p = (x.problem as unknown as { code?: unknown } | null)?.code;
  const b = (x.body as { code?: unknown } | null)?.code;
  return typeof p === 'string' ? p : typeof b === 'string' ? b : null;
}

/** The server's sentence of a problem or plain answer (detail, else message), or ''. */
export function messageOf(x: unknown): string {
  if (!(x instanceof ApiError)) return '';
  const b = x.body as { message?: unknown; detail?: unknown } | null;
  if (typeof b?.message === 'string') return b.message;
  if (typeof x.problem?.detail === 'string') return x.problem.detail;
  return typeof b?.detail === 'string' ? b.detail : '';
}

/** The reference code as shown: XXXX-XXXX (SF-18); a code already in that form, or of another length, is returned as given. */
export function displayReference(code: string): string {
  const bare = (code ?? '').replace(/-/g, '').toUpperCase();
  return bare.length === 8 ? `${bare.slice(0, 4)}-${bare.slice(4)}` : (code ?? '');
}

/** A plausible email address (the server checks again). */
export function looksLikeEmail(v: string): boolean {
  return /^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(v.trim());
}

/** The "missing" list of a 422 intake_not_ready answer. */
export function missingOf(x: unknown): string[] {
  if (!(x instanceof ApiError)) return [];
  const p = (x.problem as unknown as { missing?: unknown } | null)?.missing ?? (x.body as { missing?: unknown } | null)?.missing;
  return Array.isArray(p) ? p.filter((m): m is string => typeof m === 'string') : [];
}

/** Minutes to wait after a 429, from Retry-After (at least 1). */
export function waitMinutes(x: unknown): number {
  return x instanceof ApiError ? Math.max(1, Math.ceil(x.retryAfterSeconds / 60)) : 10;
}

export function orNull(v: string): string | null {
  const t = (v ?? '').trim();
  return t ? t : null;
}

/** "2026-11-02 09:05" in the browser's zone (public pages have no site zone to show). */
export function shortDateTime(iso: string | null | undefined): string {
  if (!iso) return '-';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return '-';
  const p = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())} ${p(d.getHours())}:${p(d.getMinutes())}`;
}
