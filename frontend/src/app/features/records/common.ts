import { ChangeDetectionStrategy, Component, computed, input, model } from '@angular/core';
import { en, fmt } from '../../core/i18n';

// ---------- API shapes (camelCase JSON of the backend records) ----------

export interface AuditEventRow {
  id: string;
  seq: number;
  occurredAt: string;
  actorName: string;
  actorKind: string;
  actorRoleSnapshot: string | null;
  action: string;
  entityType: string;
  entityId: string;
  fieldName: string | null;
  oldValue: string | null;
  newValue: string | null;
  siteId: string | null;
  source: string;
}

export interface AuditEventDetail extends AuditEventRow {
  actorId: string;
  clientTime: string | null;
  deviceId: string | null;
  clientClockOffsetMs: number | null;
  syncedAt: string | null;
  reason: string | null;
  requestId: string;
  clientOperationKey: string | null;
  sessionId: string | null;
  sourceAddress: string | null;
  prevHash: string;
  rowHash: string;
  previousId: string | null;
  nextId: string | null;
}

export interface SecurityDay {
  day: string;
  failedSignIn: number;
  permissionDenied: number;
  lockout: number;
  adminChange: number;
}

export interface SecurityReport {
  asOf: string;
  from: string;
  to: string;
  countsByKind: Record<string, number>;
  days: SecurityDay[];
  events: AuditEventRow[];
}

export interface SealView {
  id: string;
  sealDate: string;
  firstSeq: number;
  lastSeq: number;
  headHash: string;
  sealedAt: string;
  lastVerifiedAt: string | null;
  result: string | null;
}

export interface VerificationView {
  id: string;
  verifiedAt: string;
  result: string;
  breakSeq: number | null;
  detail: string | null;
  eventsChecked: number;
}

export interface RecordTypeView {
  id: string;
  code: string;
  name: string;
  owningModule: string;
  tableName: string;
  triggerEvent: string;
  purgeSupported: boolean;
  description: string;
  /** PEN-13 (M032): a closed record of the type takes addenda only. */
  regulated?: boolean;
  /** Run 9 R2 (PEN-13 to PEN-15): the pack of a pack record type, its signature level today, the source floor and its acknowledgment. */
  packCode?: string | null;
  signatureLevel?: string | null;
  levelNow?: string | null;
  floorValue?: number | null;
  floorUnit?: string | null;
  floorCitation?: string | null;
  floorBanner?: string | null;
  acknowledgment?: { byName: string | null; at: string; setValue: number; setUnit: string } | null;
}

export interface PolicyView {
  id: string;
  recordTypeId: string;
  recordTypeCode: string;
  recordTypeName: string;
  periodValue: number;
  periodUnit: string;
  triggerEvent: string;
  basis: string;
  sourceCitation: string | null;
  version: number;
  effectiveFrom: string;
  effectiveTo: string | null;
  scope: string;
  approvedBy: string | null;
  approvedByName: string | null;
  current: boolean;
  /** PEN-16 (M032): own_event | later_of | linked_record_event. */
  anchorKind?: string;
  anchorEvent?: string | null;
  /** True when the anchor is not evaluated: records under it are kept (eligible: never). */
  anchorWarning?: boolean;
}

export interface PolicyProposal {
  id: string;
  recordTypeId: string;
  recordTypeName: string;
  periodValue: number;
  periodUnit: string;
  basis: string;
  sourceCitation: string | null;
  proposedBy: string;
  proposedByName: string;
  proposedAt: string;
  status: string;
}

export interface StampView {
  id: string;
  recordTypeCode: string;
  recordTypeName: string;
  recordId: string;
  triggerOccurredAt: string;
  retainUntil: string;
  policyVersion: number;
  status: string;
  stampedAt: string;
}

export interface HoldView {
  id: string;
  reference: string;
  scopeKind: string;
  scopeRecordTypeId: string | null;
  scopeRecordTypeName: string | null;
  scopeRecordId: string | null;
  dateFrom: string | null;
  dateTo: string | null;
  reason: string;
  placedBy: string;
  placedByName: string;
  placedAt: string;
  releasedBy: string | null;
  releasedByName: string | null;
  releasedAt: string | null;
  releaseReason: string | null;
  rowVersion: number;
}

export interface PurgePreview {
  dryRunRef: string;
  ranAt: string;
  wouldPurge: number;
  excludedByHold: number;
  ruleVersion: number;
}

export interface PurgePolicyView {
  id: string;
  reference: string;
  recordTypeId: string;
  recordTypeName: string;
  criteria: string;
  status: string;
  createdBy: string;
  createdByName: string;
  approvedBy: string | null;
  approvedByName: string | null;
  approvedAt: string | null;
  preview: PurgePreview | null;
  rowVersion: number;
}

export interface PurgeRecordView {
  id: string;
  purgePolicyId: string;
  recordTypeName: string;
  recordsPurged: number;
  ruleVersion: number;
  approvedByName: string;
  executedByName: string;
  executedAt: string;
  manifestHash: string;
  dryRunRef: string;
}

export interface ExportView {
  id: string;
  reference: string;
  kind: string;
  scopeSummary: string;
  requestedByName: string;
  requestedAt: string;
  completedAt: string | null;
  schemaVersion: string;
  rowCount: number | null;
  fileCount: number | null;
  formats: string[];
  chainResult: string;
  retentionSummary: string | null;
  deliveredTo: string | null;
  outputFileId: string | null;
  jobStatus: string;
  /** R6d PLT-41 AC5: the background job of a complete export (null for exports produced at once). */
  jobId?: string | null;
}

export interface HashCheck {
  passed: boolean;
  mismatches: string[];
  filesChecked: number;
}

// ---------- formatting ----------

/**
 * Timestamps are shown in UTC with the "UTC" label. Angular's DatePipe takes offsets, not IANA zone names, so the
 * organization zone cannot be applied through it; the screen names the organization zone in a note instead of
 * converting silently.
 */
let displayZone = 'UTC';

/** Set by the session: the organization's IANA time zone (Standards Guide C5). */
export function setDisplayZone(zone: string | null | undefined): void {
  displayZone = zone || 'UTC';
}

/** The zone every list footer names ("Times shown in America/Chicago", UX1 rule 9.3). */
export function displayZoneName(): string {
  return displayZone;
}

/**
 * An instant shown in the organization's own time zone and always labelled with it (C5: entity-local, never silently
 * converted to the viewer's clock). Intl handles IANA zone names directly.
 */
export function when(value: string | null | undefined, withSeconds = false): string {
  return whenIn(value, displayZone, withSeconds);
}

/**
 * The same format as when(), in a given IANA zone (for example a site's own zone), with the zone abbreviation named
 * (C5). Daylight-saving changes come from Intl, so each instant carries the abbreviation that applied at that instant.
 */
export function whenIn(value: string | null | undefined, zone: string, withSeconds = false): string {
  if (!value) return en.rec.dash;
  const parts = new Intl.DateTimeFormat('en-CA', {
    timeZone: zone || 'UTC', year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit',
    second: withSeconds ? '2-digit' : undefined, hour12: false, timeZoneName: 'short',
  }).formatToParts(new Date(value));
  const get = (t: string) => parts.find((x) => x.type === t)?.value ?? '';
  const time = `${get('hour') === '24' ? '00' : get('hour')}:${get('minute')}${withSeconds ? ':' + get('second') : ''}`;
  return `${get('year')}-${get('month')}-${get('day')} ${time} ${get('timeZoneName')}`;
}

/** A business date (DateOnly) as delivered by the API; never converted. */
export function day(value: string | null | undefined): string {
  return value ? value.slice(0, 10) : en.rec.dash;
}

export function orDash(value: string | number | null | undefined): string {
  return value === null || value === undefined || value === '' ? en.rec.dash : String(value);
}

export function shortHash(hash: string | null | undefined): string {
  if (!hash) return en.rec.dash;
  return hash.length > 16 ? `${hash.slice(0, 8)}...${hash.slice(-4)}` : hash;
}

export function unitText(unit: string, value: number): string {
  const one = value === 1;
  if (unit === 'day') return one ? en.rec.unitDay1 : en.rec.unitDay;
  if (unit === 'month') return one ? en.rec.unitMonth1 : en.rec.unitMonth;
  if (unit === 'year') return one ? en.rec.unitYear1 : en.rec.unitYear;
  return unit;
}

/**
 * Decision D32: no retention period is invented. With no approved policy the period reads the no-policy wording,
 * never blank and never a number.
 */
export function periodText(policy: Pick<PolicyView, 'periodValue' | 'periodUnit'> | null | undefined): string {
  if (!policy) return en.rec.noPolicy;
  return fmt(en.rec.period, { value: policy.periodValue, unit: unitText(policy.periodUnit, policy.periodValue) });
}

export function basisText(basis: string): string {
  return ({ regulation: en.rec.basisRegulation, contract: en.rec.basisContract, company_policy: en.rec.basisCompany } as Record<string, string>)[basis] ?? basis;
}

export function scopeText(scope: string): string {
  return ({ platform_default: en.rec.scopePlatform, pack_default: en.rec.scopePack, org_override: en.rec.scopeOrg } as Record<string, string>)[scope] ?? scope;
}

export function entityText(type: string): string {
  return en.rec.entity[type] ?? type;
}

export function triggerText(trigger: string): string {
  return trigger ? trigger.charAt(0).toUpperCase() + trigger.slice(1).replace(/_/g, ' ') : en.rec.dash;
}

export const UUID = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;

export function isUuid(value: string): boolean {
  return UUID.test(value.trim());
}

/** Entity types a single-record export accepts (the export service allow-list). */
export const EXPORTABLE_TYPES = ['app_user', 'role', 'site', 'legal_hold', 'purge_policy', 'location_node', 'asset'];

/** The screen of a record in this release, when one exists. */
export function recordLink(entityType: string, entityId: string): string[] | null {
  switch (entityType) {
    case 'app_user': return ['/admin/users', entityId];
    case 'role': return ['/admin/roles', entityId];
    case 'legal_hold': return ['/records/holds', entityId];
    case 'purge_policy': return ['/records/purge', entityId];
    case 'work_order': return ['/work-orders', entityId];
    default: return null;
  }
}

/** Paginator footer used by every list (server-side or in-memory paging). */
@Component({
  selector: 'ww-pager',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-paginator">
      <span>{{ perPage() }}</span>
      <span>{{ range() }}</span>
      <button type="button" class="ww-btn ww-btn-sm" [disabled]="page() <= 1" (click)="page.set(page() - 1)">{{ s.common.previous }}</button>
      <button type="button" class="ww-btn ww-btn-sm" [disabled]="page() * size() >= total()" (click)="page.set(page() + 1)">{{ s.common.next }}</button>
    </div>
  `,
})
export class Pager {
  readonly s = en;
  readonly total = input.required<number>();
  readonly size = input(25);
  readonly page = model(1);
  readonly perPage = computed(() => fmt(en.rec.itemsPerPage, { size: this.size() }));
  readonly range = computed(() => {
    const total = this.total();
    if (total === 0) return fmt(en.common.of, { from: 0, to: 0, total: 0 });
    const from = (this.page() - 1) * this.size() + 1;
    return fmt(en.common.of, { from, to: Math.min(from + this.size() - 1, total), total });
  });
}

/** In-memory page of a list. */
export function slice<T>(items: T[], page: number, size = 25): T[] {
  return items.slice((page - 1) * size, page * size);
}
