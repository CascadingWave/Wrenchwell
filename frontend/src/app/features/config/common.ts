import { InjectionToken, WritableSignal, signal } from '@angular/core';
import { ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { cfg } from '../../core/strings/config';

// ---------- API shapes (camelCase JSON of the backend records) ----------

export interface PlatformDefault {
  key: string;
  number: number | null;
  bool: boolean | null;
  unit: string | null;
  citation: string | null;
  version: number | string | null;
  effectiveFrom: string | null;
}

export interface PolicyValues {
  passwordMinLength: number | null;
  passwordHistoryDepth: number | null;
  passwordAgingDays: number | null;
  lockoutThreshold: number | null;
  lockoutMinutes: number | null;
  sessionIdleMinutes: number | null;
  sessionAbsoluteMinutes: number | null;
  /** UX1: unfinished import drafts are discarded after this many days. */
  importDraftDays?: number;
}

export interface SettingsView {
  id: string;
  organization: { id: string; code: string; name: string; defaultTimeZone: string; status: string };
  licenseeDisplayName: string | null;
  branding: { licenseeDisplayName: string | null; topBar: string | null; hasLogo: boolean; logoName: string | null; logoContentType: string | null };
  policy: PolicyValues;
  diagnosticsOptIn: boolean;
  ssoEnabled: boolean;
  creatorCannotApprove: boolean;
  mailSecretSet: boolean;
  rowVersion: number | string;
  platformDefaults: PlatformDefault[];
  topBarPalette: string[];
  updatedAt: string | null;
  updatedByName: string | null;
}

export interface MailView {
  host: string | null;
  port: number | null;
  security: 'none' | 'starttls' | 'tls';
  senderName: string | null;
  senderAddress: string | null;
  accountName: string | null;
  secretSet: boolean;
  rowVersion: number | string;
}

/**
 * One row of GET /notifications/templates (backend TemplateView). R6i W2: the screen read `channels` and `isOverride`,
 * which the API never sends (it sends `defaultChannels` and `overridden`), so `channels.join` threw a TypeError.
 */
export interface TemplateRow {
  typeCode: string;
  typeName: string;
  emergency: boolean;
  defaultChannels: string[];
  channel: string;
  subject: string;
  body: string;
  overridden: boolean;
  version: number;
  placeholders: string[];
}

/** The template's default channels in words ("Email, In-app"); a missing list reads as a dash, never an exception. */
export function templateChannels(t: Pick<TemplateRow, 'defaultChannels'>, names: Record<string, string>, dash: string): string {
  const list = t.defaultChannels ?? [];
  return list.length ? list.map((c) => names[c] ?? c).join(', ') : dash;
}

export interface BrandingView {
  licenseeDisplayName: string | null;
  topBar: string | null;
  hasLogo: boolean;
}

export interface ConfigChange {
  id: string;
  at: string;
  byId: string;
  byName: string;
  itemType: string;
  itemId: string;
  summary: string;
  note: string | null;
  auditEventId: string | null;
}

export interface PackSite {
  siteId: string;
  siteName: string;
  override: 'on' | 'off' | null;
  effective: boolean;
}

export interface PackView {
  packId: string;
  code: string;
  name: string;
  organizationState: 'on' | 'off';
  organizationReason: string | null;
  changedAt: string | null;
  changedByName: string | null;
  hasContent: boolean;
  sites: PackSite[];
}

export interface PackContentVersion {
  id: string;
  version: string | number;
  sourceCitation: string | null;
  effectiveFrom: string | null;
  effectiveTo: string | null;
  releasedOn: string | null;
  status: string;
  contentsSummary: string | null;
  /** Run 12 R1b (spec 6): the start of the SHA-256 of the loaded file, and the key id of a signed import. */
  hashPrefix?: string | null;
  signedKeyId?: string | null;
  /** Run 13 R1 (FL26, FLT-09 AC4): the content status the file states (unverified until its release gates close) and why. */
  contentStatus?: string | null;
  unverifiedReason?: string | null;
}

export interface PackContentView {
  packId: string;
  code: string;
  name: string;
  installedVersion: string | number | null;
  activeForOrganization: boolean;
  versions: PackContentVersion[];
  flags: { code: string; name: string; meaning: string; sourceCitation: string | null }[];
  /** R6d PLT-37 AC7: the loaded rule sets of the pack (core: the platform rule sets), read only. */
  ruleSets?: PackRuleSet[];
}

export interface PackRuleSet {
  name: string;
  version: number;
  sourceCitation: string | null;
  effectiveFrom: string;
  effectiveTo: string | null;
  values: { key: string; value: string; unit: string | null; citation: string | null; effectiveFrom: string; effectiveTo: string | null }[];
}

export interface ConfigValue {
  id: string;
  code: string;
  label: string;
  sortOrder: number;
  active: boolean;
  systemDefined: boolean;
  meaningFlags: unknown;
  rowVersion: number | string;
  inUse: boolean;
}

export interface ConfigListView {
  id: string;
  kind: string;
  owningArea: string;
  name: string;
  isSystemLocked: boolean;
  values: ConfigValue[];
}

export interface CustomFieldView {
  id: string;
  appliesTo: 'asset' | 'location_node' | 'work_order';
  assetClassId: string | null;
  label: string;
  dataKind: 'text' | 'number' | 'date' | 'boolean' | 'choice';
  choices: string[] | null;
  required: boolean;
  helpText: string | null;
  active: boolean;
  sortOrder: number;
  hasValues: boolean;
  rowVersion: number | string;
}

export interface NumberingView {
  id: string;
  name: string;
  appliesTo: string;
  prefix: string;
  nextNumber: number;
  digits: number;
  restartRule: 'never' | 'yearly';
  scopeKind: string;
  siteId: string | null;
  siteName: string | null;
  nextPreview: string;
  rowVersion: number | string;
}

export interface IdentityProviderView {
  id: string;
  name: string;
  protocol: string;
  issuer: string;
  authorizationEndpoint: string;
  tokenEndpoint: string;
  jwksUri: string;
  clientId: string;
  secretSet: boolean;
  scopes: string;
  emailClaim: string;
  linkByVerifiedEmail: boolean;
  enabled: boolean;
  allowLocalSignin: boolean;
  rowVersion: number | string;
  updatedAt: string | null;
  /** C-01: SAML providers only (fingerprint and expiry; never the PEM). */
  samlCertificates?: SamlCertificate[] | null;
  samlNameIdFormat?: string | null;
  samlClockSkewSeconds?: number | null;
}

export interface SamlCertificate {
  fingerprintSha256: string;
  notAfter: string;
}

/** C-01: POST /identity-providers/saml/parse-metadata (a preview; nothing is saved). */
export interface SamlMetadataPreview {
  entityId: string;
  ssoUrl: string;
  certificates: SamlCertificate[];
  nameIdFormats: string[];
}

/** C-01: GET /identity-providers/{id}/saml-sp-info. */
export interface SamlSpInfo {
  acsUrl: string;
  spEntityId: string;
  metadataUrl: string;
}

export interface SsoStatus {
  enabled: boolean;
  providerName: string | null;
  allowLocalSignin: boolean;
}

export interface SiteRow {
  id: string;
  name: string;
  shortCode: string | null;
  addressLine1: string | null;
  city: string | null;
  region: string | null;
  country: string | null;
  timeZone: string;
  status: 'active' | 'closed';
}

export interface SiteView {
  id: string;
  name: string;
  shortCode: string | null;
  addressLine1: string;
  addressLine2: string | null;
  city: string;
  region: string | null;
  postalCode: string | null;
  country: string;
  latitude: number | null;
  longitude: number | null;
  timeZone: string;
  contactName: string | null;
  contactDetails: string | null;
  status: 'active' | 'closed';
  rowVersion: number | string;
  updatedAt: string | null;
}

export interface PatternDay {
  weekday: number;
  start: string;
  end: string;
}

export interface CalendarException {
  id: string;
  date: string;
  kind: 'closed' | 'extra_working_day';
  start: string | null;
  end: string | null;
  repeatsYearly: boolean;
  note: string | null;
  state: 'current' | 'superseded' | 'withdrawn';
  supersededById: string | null;
  enteredAt: string;
}

export interface CalendarView {
  siteId: string;
  timeZone: string;
  calendarId: string | null;
  effectiveFrom: string | null;
  pattern: PatternDay[];
  exceptions: CalendarException[];
}

// ---------- helpers ----------

/** Opens the identity provider's address (overridable so specs can assert without navigating). */
export const SSO_REDIRECT = new InjectionToken<(url: string) => void>('ww.ssoRedirect', {
  providedIn: 'root',
  factory: () => (url: string) => window.location.assign(url),
});

/** The zone abbreviation that applies in an IANA zone at an instant (C5), for example CDT or CST. */
export function zoneAbbr(zone: string, at: Date | string = new Date()): string {
  const parts = new Intl.DateTimeFormat('en-US', { timeZone: zone || 'UTC', timeZoneName: 'short' }).formatToParts(new Date(at));
  return parts.find((p) => p.type === 'timeZoneName')?.value ?? zone;
}

/** Field errors plus the summary banner text of ui-spec section 5 (validation state). */
export class FormErrors {
  readonly err = signal<Record<string, string>>({});
  readonly summary = signal<string | null>(null);

  /** Shows the errors; returns true when there are any. */
  set(e: Record<string, string>): boolean {
    this.err.set(e);
    const n = Object.keys(e).length;
    this.summary.set(n ? fmt(cfg.common.fixFields, { count: n }) : null);
    return n > 0;
  }

  clear(): void {
    this.set({});
  }
}

/** A failed save: field errors go to the fields (422), anything else to the action banner. */
export function routeError(x: unknown, form: FormErrors, action: WritableSignal<ApiError | null>): void {
  if (x instanceof ApiError && x.kind === 'validation' && Object.keys(x.problem?.errors ?? {}).length) form.set(x.fieldErrors());
  else if (x instanceof ApiError) action.set(x);
  else throw x;
}

/** A whole number greater than zero, from a text input; null for blank; NaN when not valid. */
export function wholeOrBlank(value: string | number | null | undefined): number | null {
  const s = value === null || value === undefined ? '' : String(value).trim();
  if (!s) return null;
  return /^\d+$/.test(s) && Number(s) > 0 ? Number(s) : NaN;
}

export function text(value: string | number | null | undefined): string {
  return value === null || value === undefined ? '' : String(value);
}

/** Trimmed text, or null when blank (optional API fields). */
export function orNull(value: string | null | undefined): string | null {
  const t = (value ?? '').trim();
  return t ? t : null;
}

export function isHttpsUrl(value: string): boolean {
  try {
    return new URL(value.trim()).protocol === 'https:';
  } catch {
    return false;
  }
}

export const EMAIL = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;

export function siteName(s: { name: string; shortCode: string | null }): string {
  return s.shortCode ? fmt(cfg.sites.nameWithCode, { name: s.name, code: s.shortCode }) : s.name;
}
