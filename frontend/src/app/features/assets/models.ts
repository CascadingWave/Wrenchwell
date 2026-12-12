import type { AssetCustodyMarkerView } from './custody-models';
import { ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { ast } from '../../core/strings/assets';
import { whenIn } from '../records/common';
import type { Tone } from '../../shell/table/status-badge';
import type { SortDir, SortState } from '../../shell/table/sort';

// ---------- API shapes (camelCase JSON of the backend records, AssetContracts.cs and TimelineContracts.cs) ----------

export interface AssetListItem {
  id: string;
  shortCode: string;
  tag: string;
  name: string;
  classId: string;
  className: string;
  locationId: string;
  locationPath: string;
  status: string;
  criticalityLabel: string | null;
  safetyCritical: boolean;
  needsCompletion: boolean;
  isCatchAll: boolean;
  packFlags: string[];
  matchedOldTag: string | null;
  /** Round E custody (AST-30): the asset is checked out now / past its due-back. */
  checkedOut?: boolean;
  custodyOverdue?: boolean;
}

export interface AssetPage {
  items: AssetListItem[];
  total: number;
  pageNumber: number;
  pageSize: number;
  anyAssets: boolean;
}

export interface BrowseLocation {
  id: string;
  parentId: string | null;
  name: string;
  shortCode: string | null;
  isSite: boolean;
  status: string;
  hasChildren: boolean;
  assetCount: number;
}

export interface LookupItem {
  id: string;
  label: string;
  active: boolean;
  detail: string | null;
}

export interface LocationOption {
  id: string;
  path: string;
  siteId: string;
  open: boolean;
}

export interface PackFlagOption {
  code: string;
  name: string;
  meaning: string;
  packCode: string;
}

export interface AssetLookups {
  classes: LookupItem[];
  criticalityLevels: LookupItem[];
  sites: LookupItem[];
  locations: LocationOption[];
  outOfServiceReasons: LookupItem[];
  retirementReasons: LookupItem[];
  transferReasons: LookupItem[];
  packFlags: PackFlagOption[];
  roles: LookupItem[];
  canCreate: boolean;
  canEdit: boolean;
  canAdminister: boolean;
  /** Run 9 R5 (PEN-37): the config list "Hold reason". */
  holdReasons?: LookupItem[];
}

export interface AssetWarning {
  code: string;
  field: string;
  message: string;
  relatedAssetId: string | null;
  relatedShortCode: string | null;
}

export interface CreatedAsset {
  id: string;
  shortCode: string;
  replayed: boolean;
}

export interface AssetRef {
  id: string;
  shortCode: string;
  tag: string;
  name: string;
  status: string;
  locationId: string;
  locationPath: string;
}

export interface TagHistoryRow {
  tag: string;
  validFrom: string;
  validTo: string | null;
  changeReason: string;
  changedByName: string;
}

export interface StatusEventRow {
  id: string;
  fromStatus: string;
  toStatus: string;
  reason: string | null;
  effectiveAt: string;
  recordedAt: string;
  backdateReason: string | null;
  byName: string;
  locationPathAtTime: string;
}

export interface DowntimeInterval {
  start: string;
  end: string | null;
  hours: number | null;
  reason: string | null;
}

export interface PackFlagRow {
  code: string;
  name: string;
  meaning: string;
  note: string | null;
  setAt: string;
  setByName: string;
}

export interface DowntimeRateView {
  assetRate: number | null;
  assetRateFrom: string | null;
  classRate: number | null;
  effectiveRate: number | null;
  effectiveSource: 'asset' | 'class' | null;
  history: { ratePerHour: number; effectiveFrom: string; effectiveTo: string | null; note: string | null; byName: string }[];
}

export interface RestrictionInfo {
  restricted: boolean;
  roleNames: string[];
  userHoldsRole: boolean;
  reason: string | null;
}

export interface AssetTransferRow {
  id: string;
  reference: string;
  fromPath: string;
  toPath: string;
  status: string;
  requestedAt: string;
  effectiveAt: string | null;
}

export interface DataQualityRow {
  id: string;
  kind: string;
  detectedAt: string;
  status: string;
  statusReason: string | null;
}

export interface AssetPermissions {
  canEdit: boolean;
  canChangeStatus: boolean;
  canRetire: boolean;
  canDispose: boolean;
  canRequestTransfer: boolean;
  canSetRate: boolean;
  canSetFlags: boolean;
  canReactivate: boolean;
  readOnlyReason: string | null;
}

/** Run 13b R3 (HCF-30): one finding of a class value check: the value recorded, the flags that made it a finding, and what a person may do. */
export interface ValueCheckFinding { code: string; label: string; attribute: string; value: string; flagCodes: string[]; offer: string }

export interface AssetDetail {
  /** Run 6 R4b (K330): the server's decision behind "Request packet"; absent from an older server = no shortcut. */
  canRequestPacket?: boolean;
  id: string;
  /** Run 5 R4b (INV-30): a measuring instrument and its calibration status (current, due_soon, overdue, never). */
  measuringInstrument?: boolean | null;
  calibrationStatus?: string | null;
  shortCode: string;
  tag: string;
  name: string;
  description: string | null;
  classId: string;
  className: string;
  namingConvention: string | null;
  locationId: string;
  locationPath: string;
  siteId: string;
  siteName: string;
  siteTimeZone: string;
  parent: AssetRef | null;
  children: AssetRef[];
  manufacturer: string | null;
  model: string | null;
  serialNumber: string | null;
  criticalityLevelId: string | null;
  criticalityLabel: string | null;
  criticalityConsequence: string | null;
  safetyCritical: boolean;
  status: string;
  outOfServiceReason: string | null;
  outOfServiceSince: string | null;
  retiredAt: string | null;
  retiredByName: string | null;
  retirementReason: string | null;
  disposalDate: string | null;
  disposalMethod: string | null;
  disposalValue: number | null;
  installDate: string | null;
  purchaseDate: string | null;
  purchaseCost: number | null;
  replacementValue: number | null;
  supplierName: string | null;
  isCatchAll: boolean;
  needsCompletion: boolean;
  createdAt: string;
  createdByName: string;
  updatedAt: string;
  updatedByName: string;
  rowVersion: number;
  tagHistory: TagHistoryRow[];
  statusHistory: StatusEventRow[];
  downtime: DowntimeInterval[];
  totalDowntimeHours: number;
  packFlags: PackFlagRow[];
  availablePackFlags: PackFlagOption[];
  /** Run 13b R3 (HCF-30): the class value check findings, derived on read (never stored); empty when none. */
  valueCheckFindings?: ValueCheckFinding[];
  downtimeRate: DowntimeRateView;
  restriction: RestrictionInfo;
  transfers: AssetTransferRow[];
  dataQuality: DataQualityRow[];
  permissions: AssetPermissions;
  /** Round E custody (AST-30): the class is portable; the Out marker while checked out (holder name only with custody.view). */
  isPortable?: boolean;
  custody?: AssetCustodyMarkerView | null;
  /** Run 9 R5 (PEN-37, T8): the open holds of the asset and the instant they were read; PEN-38: mothball review and idle days. */
  holds?: AssetHold[];
  asOf?: string | null;
  mothballReviewOn?: string | null;
  /** Run 14 R3 (spec 2.4): the class's status confirmations and the mothball interval default (content). */
  statusConfirmations?: { status: string; code: string; label: string }[];
  mothballIntervalDays?: number | null;
  idleSince?: string | null;
  idleDays?: number | null;
  /** Run 12 R4 (SAF-59-AC3): an initial-tier inspection of the asset is open (records and reminds; never a block). */
  initialInspectionPending?: boolean;
}

/** Run 9 R5 (PEN-37): a hold on the asset (a hold never changes the asset status, AM-06). */
export interface AssetHold {
  id: string;
  state: string;
  reasonLabel: string;
  reasonNote: string | null;
  startedAt: string;
  countsAsDowntime: boolean;
  /** Run 9 K684 (U1): a clearance rule for the reason is in force; the hold is cleared with a certification of the hold. */
  clearanceRequired?: boolean;
}

export interface TransferListItem {
  id: string;
  reference: string;
  assetId: string;
  assetLabel: string;
  fromPath: string;
  toPath: string;
  requesterName: string;
  status: string;
  requestedAt: string;
  effectiveAt: string | null;
  followedParent: boolean;
}

export interface TransferPage {
  items: TransferListItem[];
  total: number;
  pageNumber: number;
  pageSize: number;
  awaitingMeCount: number;
  anyTransfers: boolean;
}

export interface TransferDetail {
  id: string;
  reference: string;
  asset: AssetRef;
  fromLocationId: string;
  fromPath: string;
  toLocationId: string;
  toPath: string;
  crossSite: boolean;
  reason: string;
  childrenFollow: boolean;
  children: AssetRef[];
  requestedById: string;
  requesterName: string;
  requestedAt: string;
  status: string;
  decision: string | null;
  approverName: string | null;
  decidedAt: string | null;
  effectiveAt: string | null;
  rowVersion: number;
  canApprove: boolean;
  canComplete: boolean;
  canCancel: boolean;
  approveUnavailableReason: string | null;
  history: { at: string; action: string; byName: string; reason: string | null }[];
}

export interface DataQualityListItem {
  id: string;
  kind: string;
  subjectType: string;
  subjectId: string;
  subjectLabel: string;
  detectedAt: string;
  detectedBy: string;
  status: string;
  statusReason: string | null;
  rowVersion: number;
}

export interface DataQualityPage {
  items: DataQualityListItem[];
  total: number;
  pageNumber: number;
  pageSize: number;
  anyItems: boolean;
  canEdit: boolean;
}

export interface RestrictionView {
  id: string;
  appliesTo: 'asset' | 'asset_class' | 'location_subtree';
  targetId: string;
  targetLabel: string;
  roles: LookupItem[];
  reason: string | null;
  active: boolean;
  createdAt: string;
  createdByName: string;
  rowVersion: number;
}

export interface TimelineItem {
  eventType: string;
  occurredAt: string;
  recordedAt: string;
  actorName: string | null;
  summary: string;
  detailRef: string;
  subjectId: string;
  subjectLabel: string | null;
  locationPathAtTime: string | null;
  /** Run 9 R6 (PEN-41-AC1): the partner's tag when the item comes from a coupled asset (includeCoupled=true); null for own items. */
  viaCoupling?: string | null;
}

export interface TimelinePage {
  subjectKind: 'asset' | 'location' | string;
  subjectId: string;
  subjectLabel: string;
  level: 'self' | 'below' | string;
  basis: 'current' | 'as_at_event' | string;
  basisNote: string;
  timeZone: string;
  availableTypes: string[];
  notYetAvailableTypes: string[];
  items: TimelineItem[];
  pageNumber: number;
  pageSize: number;
  hasMore: boolean;
}

// ---------- helpers ----------

export const OPERATING_STATUSES = ['in_service', 'out_of_service', 'standby'] as const;

/** Run 9 R5 (PEN-38): status values of R5 whose words stay out of the shared string table (the initial bundle is at its budget). */
const R5_STATUS: Record<string, string> = { mothballed: 'Mothballed' };

export function statusText(status: string): string {
  return ast.status[status] ?? R5_STATUS[status] ?? status;
}

/** Chip tone for an asset status: icon-free, always with its text label (never colour alone). */
export function statusTone(status: string): Tone {
  return ({ in_service: 'success', out_of_service: 'danger', standby: 'info', mothballed: 'neutral', retired: 'neutral', disposed: 'neutral' } as Record<string, Tone>)[status] ?? 'neutral';
}

export function transferTone(status: string): Tone {
  return ({ requested: 'info', approved: 'warning', completed: 'success', rejected: 'danger', cancelled: 'neutral' } as Record<string, Tone>)[status] ?? 'neutral';
}

export function dqTone(status: string): Tone {
  return ({ open: 'warning', acknowledged: 'info', resolved: 'success' } as Record<string, Tone>)[status] ?? 'neutral';
}

/** "USD 4,200.00"; a dash when there is no value (never zero for a missing figure). */
export function money(value: number | null | undefined): string {
  if (value === null || value === undefined) return ast.common.dash;
  return fmt(ast.common.usd, { value: value.toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 }) });
}

/** An amount typed by a user: null when blank, NaN when not a valid non-negative amount with at most two decimals. */
export function amountOrBlank(value: string | number | null | undefined): number | null {
  const s = value === null || value === undefined ? '' : String(value).trim().replace(/,/g, '');
  if (!s) return null;
  return /^\d+(\.\d{1,2})?$/.test(s) ? Number(s) : NaN;
}

export function orNull(value: string | null | undefined): string | null {
  const t = (value ?? '').trim();
  return t ? t : null;
}

export function text(value: string | number | null | undefined): string {
  return value === null || value === undefined ? '' : String(value);
}

/**
 * A version 7 UUID (time-ordered) for a client-generated record id (PDM Decision 1: idempotent create). The first 48
 * bits are the Unix time in milliseconds; version and variant bits are set; the rest is random.
 */
export function uuidv7(now = Date.now()): string {
  const bytes = new Uint8Array(16);
  crypto.getRandomValues(bytes);
  const ts = now.toString(16).padStart(12, '0').slice(-12);
  for (let i = 0; i < 6; i++) bytes[i] = parseInt(ts.slice(i * 2, i * 2 + 2), 16);
  bytes[6] = (bytes[6] & 0x0f) | 0x70;
  bytes[8] = (bytes[8] & 0x3f) | 0x80;
  const hex = [...bytes].map((b) => b.toString(16).padStart(2, '0')).join('');
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}

function zoneParts(ms: number, zone: string): Record<string, number> {
  const parts = new Intl.DateTimeFormat('en-CA', {
    timeZone: zone || 'UTC', year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', second: '2-digit', hour12: false,
  }).formatToParts(new Date(ms));
  const out: Record<string, number> = {};
  for (const p of parts) if (p.type !== 'literal') out[p.type] = Number(p.value);
  if (out['hour'] === 24) out['hour'] = 0;
  return out;
}

/** The wall-clock time in an IANA zone as a datetime-local value (YYYY-MM-DDTHH:mm). */
export function localInZone(ms: number, zone: string): string {
  const p = zoneParts(ms, zone);
  const two = (n: number) => String(n).padStart(2, '0');
  return `${p['year']}-${two(p['month'])}-${two(p['day'])}T${two(p['hour'])}:${two(p['minute'])}`;
}

/** A datetime-local value read as wall-clock time in an IANA zone, as an instant (ms); NaN when not valid. */
export function zonedToMs(local: string, zone: string): number {
  const m = /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2})/.exec(local ?? '');
  if (!m) return NaN;
  const guess = Date.UTC(+m[1], +m[2] - 1, +m[3], +m[4], +m[5]);
  const offset = (ms: number) => {
    const p = zoneParts(ms, zone);
    return Date.UTC(p['year'], p['month'] - 1, p['day'], p['hour'], p['minute'], p['second']) - Math.floor(ms / 1000) * 1000;
  };
  let ms = guess - offset(guess);
  ms = guess - offset(ms);
  return ms;
}

/** Today's business date in an IANA zone (YYYY-MM-DD). */
export function todayIn(zone: string, now = Date.now()): string {
  return localInZone(now, zone).slice(0, 10);
}

/** The server accepts this much clock difference before treating an effective time as back-dated or future. */
export const CLOCK_SKEW_MS = 2 * 60 * 1000;

export function at(value: string | null | undefined, zone: string): string {
  return whenIn(value, zone);
}

/** The status of a failed save: field errors (422) are returned for the fields; anything else is an action error. */
export function fieldErrorsOf(x: unknown): Record<string, string> | null {
  if (x instanceof ApiError && x.kind === 'validation' && Object.keys(x.problem?.errors ?? {}).length) return x.fieldErrors();
  return null;
}

/** Warning codes the server says still need acknowledging (422 with errors.acknowledgedWarnings). */
export function unacknowledgedCodes(x: unknown): string[] {
  if (!(x instanceof ApiError) || x.status !== 422) return [];
  return x.problem?.errors?.['acknowledgedWarnings'] ?? [];
}

/** The plain-words list of timeline source types not yet available: "Work orders, inspections and certifications". */
export function typesInWords(types: string[]): string {
  const words = types.map((t, i) => {
    const w = ast.timeline.types[t] ?? t.replace(/_/g, ' ');
    return i === 0 ? w : w.toLowerCase();
  });
  if (words.length <= 1) return words.join('');
  return `${words.slice(0, -1).join(', ')} and ${words[words.length - 1]}`;
}

/** Where "Open source record" leads for a timeline item (AST-25): the transfer, the status history or the subject asset. */
export function sourceLink(item: TimelineItem): { link: string[]; fragment?: string } {
  const [kind, id] = item.detailRef.split(':');
  if (kind === 'asset_transfer' && id) return { link: ['/assets/transfers', id] };
  if (kind === 'meter_day' && id) return { link: ['/assets', item.subjectId, 'meters', id], fragment: 'm-readings' }; // R5d meters
  if (kind === 'asset_status_event') return { link: ['/assets', item.subjectId], fragment: 't-statushistory' };
  if (kind === 'asset_tag_history') return { link: ['/assets', item.subjectId], fragment: 't-overview' };
  return { link: ['/assets', item.subjectId] };
}

/** Moves focus to the first invalid control, or else to the given element id (focus management on state change). */
export function focusFirstError(fallbackId?: string): void {
  setTimeout(() => {
    const el = document.querySelector<HTMLElement>('.ww-field.is-invalid input, .ww-field.is-invalid select, .ww-field.is-invalid textarea, fieldset.is-invalid input')
      ?? (fallbackId ? document.getElementById(fallbackId) : null);
    el?.focus();
  });
}

/**
 * UX1 rule 9.3: the sort parameters for a list paged by the server (contract E). Nothing is sent while the list is in
 * its Run 1 default order, so the default request stays as it was; any other order is sent on every page.
 */
export function sortQuery(s: SortState, defaultKey: string, defaultDir: SortDir = 'asc'): { sort?: string; dir?: SortDir } {
  return s.key() === defaultKey && s.dir() === defaultDir ? {} : s.query();
}
