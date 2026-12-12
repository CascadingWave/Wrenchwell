import { ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { idn } from '../../core/strings/identity';

// ---------- PLT-20 service accounts ----------

export interface ServiceAccountListItem {
  id: string;
  name: string;
  ownerUserId: string;
  ownerName: string;
  ownerActive: boolean;
  status: 'active' | 'disabled';
  scopes: string[];
  activeKeys: number;
}

export interface ApiKeyView {
  id: string;
  label: string;
  keyPrefix: string;
  scopes: string[];
  issuedAt: string;
  expiresAt: string;
  lastUsedAt: string | null;
  revokedAt: string | null;
  revokeReason: string | null;
  status: 'active' | 'expired' | 'revoked';
}

export interface ServiceAccountDetail {
  id: string;
  name: string;
  purpose: string | null;
  ownerUserId: string;
  ownerName: string;
  ownerActive: boolean;
  status: 'active' | 'disabled';
  scopes: string[];
  rowVersion: number;
  keys: ApiKeyView[];
  availableScopes: string[];
  maxKeyLifetimeDays: number;
}

/** The response to key creation: the only time the key value leaves the server (PLT-20 AC4). Never kept in state. */
export interface ApiKeyCreated {
  id: string;
  key: string;
  keyPrefix: string;
  scopes: string[];
  expiresAt: string;
}

// ---------- PLT-18 / PLT-19 teams and address ranges ----------

export interface TeamListItem {
  id: string;
  name: string;
  description: string | null;
  siteId: string | null;
  siteName: string | null;
  status: 'active' | 'retired';
  members: number;
  roles: number;
  ipRanges: number;
}

export interface TeamMember {
  id: string;
  userId: string;
  fullName: string;
  joinedOn: string;
  leftOn: string | null;
}

export interface TeamRole {
  id: string;
  roleId: string;
  roleName: string;
  allSites: boolean;
  siteIds: string[];
  effectiveFrom: string;
  effectiveTo: string | null;
  grantReason: string;
}

export interface IpRange {
  id: string;
  appliesTo: string;
  userId: string | null;
  teamId: string | null;
  range: string;
  description: string | null;
  active: boolean;
  addedByName: string;
  addedAt: string;
}

export interface TeamDetail {
  id: string;
  name: string;
  description: string | null;
  siteId: string | null;
  status: 'active' | 'retired';
  rowVersion: number;
  members: TeamMember[];
  roles: TeamRole[];
  ipRanges: IpRange[];
}

export interface SiteOption {
  id: string;
  name: string;
  shortCode: string | null;
}

export interface PersonOption {
  id: string;
  fullName: string;
}

// ---------- PLT-18 qualifications ----------

export interface QualificationType {
  id: string;
  name: string;
  issuerGuidance: string | null;
  requiresExpiry: boolean;
  requiresEvidence: boolean;
  status: 'active' | 'retired';
  inUse: number;
  rowVersion: number;
  /** Run 12 R4b (F808): the type's evaluation cap in months and its source (pack data; null or absent when uncapped). */
  maxValidityMonths?: number | null;
  maxValidityCitation?: string | null;
}

export interface Qualification {
  id: string;
  userId: string;
  qualificationTypeId: string;
  typeName: string;
  certificateNumber: string | null;
  issuer: string | null;
  issuedOn: string | null;
  expiresOn: string | null;
  verifiedByName: string | null;
  verifiedOn: string | null;
  status: 'valid' | 'expiring' | 'expired' | 'revoked' | 'ended' | 'suspended'; // Run 14 R6 (REF-59): suspended
  daysToExpiry: number | null;
  rowVersion: number;
  /** C-03: the evidence file (never its content); files are not scanned for malware. */
  evidenceFile?: { id: string; name: string; sizeBytes: number; uploadedAt: string } | null;
  /** Run 9 R4 (PEN-29, D13): the optional scope (document, pack record procedure or asset class at a revision), role, assessor and end. */
  scopeKind?: string | null;
  scopeRefId?: string | null;
  /** Not in QualificationView yet (the scope target's name; the id is shown when absent). */
  scopeRefName?: string | null;
  scopeRevision?: number | null;
  roleCode?: string | null;
  assessorUserId?: string | null;
  assessorName?: string | null;
  basis?: unknown;
  attestations?: unknown;
  endedOn?: string | null;
  /** Run 12 R4 (SAF-36): the evaluation date a capped type counts from (absent while the server does not send it). */
  evaluatedOn?: string | null;
  retrainingForRevision?: number | null;
}

export interface QualificationHistoryRow {
  at: string;
  action: string;
  actorName: string;
  oldValue: string | null;
  newValue: string | null;
  reason: string | null;
}

// ---------- PLT-17 delegation ----------

export interface Delegation {
  id: string;
  delegatorId: string;
  delegatorName: string;
  delegateId: string;
  delegateName: string;
  startsOn: string;
  endsOn: string;
  scope: { areas: string[]; allSites: boolean; siteIds: string[] };
  reason: string | null;
  revokedAt: string | null;
  status: 'scheduled' | 'active' | 'ended' | 'revoked';
  createdAt: string;
}

export interface DelegationOptions {
  approvalAreas: string[];
  people: PersonOption[];
  canDelegateForOthers: boolean;
}

// ---------- helpers ----------

const cap = (s: string) => (s ? s.charAt(0).toUpperCase() + s.slice(1) : s);

/** "asset_classes" -> "Asset classes". */
export function areaLabel(area: string): string {
  return cap(area.replace(/_/g, ' '));
}

/** "assets.view" -> "Assets: read" (view = read, create = record, edit = edit, export = export). */
export function scopeLabel(scope: string): string {
  const dot = scope.lastIndexOf('.');
  if (dot < 0) return scope;
  const area = scope.slice(0, dot);
  const action = scope.slice(dot + 1);
  return `${areaLabel(area)}: ${idn.scopeActions[action] ?? action}`;
}

export function scopesText(scopes: string[]): string {
  return scopes.length ? scopes.map(scopeLabel).join(', ') : idn.common.none;
}

/** Status chip tone and icon: status is always icon plus label plus colour (patterns-applied section 2). */
export function tone(status: string): { cls: string; icon: string } {
  switch (status) {
    case 'active':
    case 'valid':
      return { cls: 'ww-chip--success', icon: '✓' };
    case 'scheduled':
      return { cls: 'ww-chip--info', icon: 'ℹ' };
    case 'expiring':
      return { cls: 'ww-chip--warning', icon: '⚠' };
    case 'expired':
    case 'stopped':
      return { cls: 'ww-chip--danger', icon: '✖' };
    case 'revoked':
      return { cls: 'ww-chip--danger', icon: '✖' };
    default:
      return { cls: 'ww-chip--neutral', icon: '—' };
  }
}

/** Today as yyyy-MM-dd in the given IANA zone (the organization's), for date-only comparisons. */
export function todayIn(zone: string, now = Date.now()): string {
  const parts = new Intl.DateTimeFormat('en-CA', { timeZone: zone || 'UTC', year: 'numeric', month: '2-digit', day: '2-digit' }).formatToParts(new Date(now));
  const get = (t: string) => parts.find((p) => p.type === t)?.value ?? '';
  return `${get('year')}-${get('month')}-${get('day')}`;
}

export function addDays(isoDay: string, days: number): string {
  const d = new Date(`${isoDay}T00:00:00Z`);
  d.setUTCDate(d.getUTCDate() + days);
  return d.toISOString().slice(0, 10);
}

/** Client-side key expiry check (the server checks again): required, after today, within the maximum lifetime. */
export function keyExpiryError(expiresOn: string, today: string, maxDays: number): string | null {
  if (!expiresOn) return idn.sa.expiryRequired;
  if (expiresOn <= today) return idn.sa.expiryFuture;
  if (expiresOn > addDays(today, maxDays)) return fmt(idn.sa.expiryMax, { days: maxDays });
  return null;
}

/**
 * How a 409 from adding an address range is handled (PLT-19 AC6): a range that would refuse the saving
 * administrator's own current address can be confirmed; a range that would lock out the last administrator cannot.
 */
export function ipConflict(e: unknown): 'own-lockout' | 'last-admin' | null {
  if (!(e instanceof ApiError) || e.status !== 409) return null;
  const detail = (e.problem?.detail ?? (e.body as { detail?: string } | null)?.detail ?? '').toLowerCase();
  if (detail.includes('last administrator')) return 'last-admin';
  if (detail.includes('current address')) return 'own-lockout';
  return null;
}

export function detailOf(e: unknown): string {
  if (e instanceof ApiError) return e.problem?.detail ?? (e.body as { detail?: string } | null)?.detail ?? e.message;
  return String(e);
}

/** Moves focus to an element once Angular has rendered it (state changes that move the user). */
export function focusSoon(id: string, tries = 10): void {
  setTimeout(() => {
    const el = document.getElementById(id);
    if (el) el.focus();
    else if (tries > 0) focusSoon(id, tries - 1);
  }, 16);
}
