import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError, Page } from '../../core/api';
import { Session } from '../../core/session';
import { en, fmt } from '../../core/i18n';
import { rx } from '../../core/strings/records';
import { rr3 } from '../../core/strings/regulated-records-r3'; // Run 15 R3 (REC-39, E9)
import { StateBanner } from '../../shell/ui';
import { SortHeader, SortState } from '../../shell/table/sort';
import { StatusBadge, Tone } from '../../shell/table/status-badge';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { FilterChip, FilterChips } from '../../shell/table/filter-chips';
import { SavedFilters } from '../../shell/table/saved-filters';
import { MainAction } from '../../shell/table/main-action';
import { FriendlyPipe } from '../../shell/when';
import {
  AuditEventDetail, AuditEventRow, EXPORTABLE_TYPES, Pager, SealView, SecurityReport, VerificationView, entityText, isUuid, orDash, recordLink,
  shortHash, slice, when,
} from '../records/common';

/** Entity types written by the modules of this release (the filter offers these). */
const AUDIT_ENTITY_TYPES = ['app_user', 'role', 'site', 'legal_hold', 'purge_policy', 'purge_record', 'export_manifest', 'retention_policy', 'retention_policy_proposal', 'rule_set', 'tenant_configuration', 'mfa_factor', 'work_order', 'work_order_clock', 'work_order_priority', 'inspection', 'schedulechange', 'schedulefreeze', 'availability', 'rule', 'run', 'project'];

/** Mockup action options mapped to the action names the audit writer records (the API matches a full name or a ".suffix"). */
const AUDIT_ACTIONS: { value: string; label: string }[] = [
  { value: 'created', label: en.audit.actCreate },
  { value: 'updated', label: en.audit.actUpdate },
  { value: 'deactivated', label: en.audit.actStatus },
  { value: 'export.requested', label: en.audit.actExport },
  { value: 'security.access_denied', label: en.audit.actDenied },
  { value: 'legal_hold.placed', label: en.audit.actHoldPlaced },
  { value: 'legal_hold.released', label: en.audit.actHoldReleased },
  { value: 'purge.executed', label: en.audit.actPurge },
];

interface Chip extends FilterChip {
  key: 'entityType' | 'entityId' | 'relatedToRecordId' | 'actorId' | 'action' | 'siteId' | 'from' | 'to' | 'search';
}

/**
 * scr-aud-event-list (SCR-AUD-001): read-only, server-side paged audit trail. No control edits or deletes an event (PLT-22 AC7).
 * UX1: the trail is paged on the server in sequence order and its endpoint takes no sort, so its headers are not sort
 * buttons (sorting one page in the browser would misstate the order of the whole trail).
 */
@Component({
  selector: 'ww-audit-event-list',
  imports: [FormsModule, RouterLink, StateBanner, Pager, MainAction, ListFoot, EmptyState, FilterChips, SavedFilters, FriendlyPipe, SortHeader],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/audit/events">{{ s.recNav.audit }}</a></li><li aria-current="page">{{ s.audit.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ s.audit.title }}</h1><p class="ww-sub">{{ s.audit.intro }}</p></div>
      @if (session.can('records.export')) { <div class="ww-mainaction"><a class="ww-btn ww-btn--primary" routerLink="/records/exports/new" [queryParams]="exportParams()">{{ s.audit.exportTrail }}</a></div> }
      @else { <ww-main-action [label]="s.audit.exportTrail" [disabledReason]="r.why.exportTrail" /> }
    </div>
    <p class="ww-asof"><span class="ww-chip ww-chip--neutral">{{ s.common.readOnly }}</span> {{ s.audit.readOnlyNote }}</p>
    @if (summary()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ summary() }}</h2><p>{{ s.rec.fixBelow }}</p></div></div> }
    <form class="ww-filters" role="search" [attr.aria-label]="s.audit.filterLabel" (ngSubmit)="apply()" novalidate>
      <div class="ww-field ww-search"><label for="q">{{ s.common.search }} <span class="ww-req">{{ s.common.optional }}</span></label>
        <input class="ww-input" id="q" name="q" type="search" [(ngModel)]="f.search" /></div>
      <div class="ww-field"><label for="rt">{{ s.audit.recordType }} <span class="ww-req">{{ s.common.optional }}</span></label>
        <select class="ww-select" id="rt" name="rt" [(ngModel)]="f.entityType"><option value="">{{ s.common.any }}</option>
          @for (t of entityTypes; track t) { <option [value]="t">{{ entity(t) }}</option> }</select></div>
      <div class="ww-field" [class.is-invalid]="err()['entityId']"><label for="rid">{{ s.audit.record }} <span class="ww-req">{{ s.common.optional }}</span></label>
        <input class="ww-input" id="rid" name="rid" type="text" [(ngModel)]="f.entityId" aria-describedby="rid-h rid-e" />
        <span class="ww-hint" id="rid-h">{{ s.audit.recordHint }}</span>
        @if (err()['entityId']) { <span class="ww-error" id="rid-e">{{ err()['entityId'] }}</span> }</div>
      <!-- Run 15 R3 (REC-39, E9): the record, its signatures, addenda, entries and links (relatedToRecordId; the server applies the visibility rules) -->
      <div class="ww-field" [class.is-invalid]="err()['relatedToRecordId']"><label for="rel">{{ r3.related }} <span class="ww-req">{{ s.common.optional }}</span></label>
        <input class="ww-input" id="rel" name="rel" type="text" [(ngModel)]="f.relatedToRecordId" aria-describedby="rel-h rel-e" />
        <span class="ww-hint" id="rel-h">{{ r3.relatedHint }}</span>
        @if (err()['relatedToRecordId']) { <span class="ww-error" id="rel-e">{{ err()['relatedToRecordId'] }}</span> }</div>
      <div class="ww-field" [class.is-invalid]="err()['actorId']"><label for="act">{{ s.audit.actor }} <span class="ww-req">{{ s.common.optional }}</span></label>
        <input class="ww-input" id="act" name="act" type="text" [(ngModel)]="f.actorId" aria-describedby="act-h act-e" />
        <span class="ww-hint" id="act-h">{{ s.audit.actorHint }}</span>
        @if (err()['actorId']) { <span class="ww-error" id="act-e">{{ err()['actorId'] }}</span> }</div>
      <div class="ww-field"><label for="ac">{{ s.audit.action }} <span class="ww-req">{{ s.common.optional }}</span></label>
        <select class="ww-select" id="ac" name="ac" [(ngModel)]="f.action"><option value="">{{ s.common.any }}</option>
          @for (a of actions; track a.value) { <option [value]="a.value">{{ a.label }}</option> }</select></div>
      <div class="ww-field"><label for="site">{{ s.audit.site }} <span class="ww-req">{{ s.common.optional }}</span></label>
        <select class="ww-select" id="site" name="site" [(ngModel)]="f.siteId"><option value="">{{ s.audit.allSites }}</option>
          @for (x of session.me()?.sites ?? []; track x.id) { <option [value]="x.id">{{ x.name }} ({{ x.shortCode }})</option> }</select></div>
      <div class="ww-field" [class.is-invalid]="err()['to']"><label for="df">{{ s.audit.dateFrom }} <span class="ww-req">{{ s.common.optional }}</span></label>
        <input class="ww-input" id="df" name="df" type="date" [(ngModel)]="f.from" /></div>
      <div class="ww-field" [class.is-invalid]="err()['to']"><label for="dt">{{ s.audit.dateTo }} <span class="ww-req">{{ s.common.optional }}</span></label>
        <input class="ww-input" id="dt" name="dt" type="date" [(ngModel)]="f.to" aria-describedby="dt-e" />
        @if (err()['to']) { <span class="ww-error" id="dt-e">{{ err()['to'] }}</span> }</div>
      <button class="ww-btn" type="submit">{{ s.common.apply }}</button>
      <ww-saved-filters listId="audit-events" [current]="applied()" (apply)="applySaved($event)" />
    </form>
    <ww-filter-chips [chips]="chips()" (remove)="clearOne($any($event))" (clearAll)="clear()" />
    <ww-state [error]="error()" [what]="s.audit.what" [whatData]="s.audit.whatData" [unavailableTitle]="s.audit.unavailableTitle" [unavailableBody]="s.audit.unavailableBody" (retry)="load()" />
    @if (loading()) {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ s.common.loading }}</div>
    } @else if (page(); as p) {
      @if (p.total === 0 && !chips().length) {
        <ww-empty-state [title]="s.audit.empty" [body]="s.audit.emptyBody">
          @if (session.can('users.view')) { <a class="ww-btn" routerLink="/admin/users">{{ s.audit.emptyAction }}</a> }</ww-empty-state>
      } @else if (p.total === 0) {
        <ww-empty-state [title]="s.audit.noResults" [body]="s.audit.noResultsBody"><button type="button" class="ww-btn" (click)="clear()">{{ s.common.clear }}</button></ww-empty-state>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll">
          <table class="ww-table">
            <caption class="ww-sr">{{ s.audit.caption }}</caption>
            <thead><tr><th wwSort="seq" [state]="sort" [label]="s.audit.seq" (sorted)="resort()"></th><th wwSort="occurredAt" [state]="sort" [label]="s.audit.occurred" (sorted)="resort()"></th><th scope="col">{{ s.audit.actorKind }}</th><th scope="col">{{ s.audit.roleAtTime }}</th>
              <th wwSort="action" [state]="sort" [label]="s.audit.action" (sorted)="resort()"></th><th wwSort="entityType" [state]="sort" [label]="s.audit.entityCol" (sorted)="resort()"></th><th scope="col">{{ s.audit.field }}</th><th scope="col">{{ s.audit.oldValue }}</th>
              <th scope="col">{{ s.audit.newValue }}</th><th scope="col">{{ s.audit.site }}</th><th wwSort="source" [state]="sort" [label]="s.audit.source" (sorted)="resort()"></th><th scope="col"><span class="ww-sr">{{ s.common.actions }}</span></th></tr></thead>
            <tbody>
              @for (e of p.items; track e.id) {
                <tr>
                  <td><a class="ww-rec" [routerLink]="['/audit/events', e.id]">{{ e.seq }}</a></td>
                  <td><time [attr.datetime]="e.occurredAt" [title]="time(e.occurredAt)">{{ e.occurredAt | friendly }}</time></td>
                  <td>{{ actor(e) }}</td>
                  <td>{{ dash(e.actorRoleSnapshot) }}</td>
                  <td>{{ e.action }}</td>
                  <td>{{ entityLabel(e) }}</td>
                  <td>{{ e.fieldName ?? (e.action.endsWith('.created') ? s.audit.recordCreated : s.rec.dash) }}</td>
                  <td>{{ dash(e.oldValue) }}</td>
                  <td>{{ dash(e.newValue) }}</td>
                  <td>{{ siteCode(e.siteId) }}</td>
                  <td>{{ e.source }}</td>
                  <td><div class="ww-rowact"><a class="ww-btn ww-btn-sm" [routerLink]="['/audit/events', e.id]">{{ s.audit.openEvent }}</a></div></td>
                </tr>
              }
            </tbody>
          </table>
        </div>
        <ww-list-foot [shown]="p.items.length" [total]="p.total" [noun]="r.noun.events" [filtered]="chips().length > 0">
          <ww-pager [total]="p.total" [size]="size" [page]="pageNo()" (pageChange)="go($event)" />
        </ww-list-foot>
        <p class="ww-hint">{{ hint() }}</p>
      }
    }
  `,
})
export class AuditEventListPage implements OnInit {
  /** UX1 rule 9.3: server sort (seq, occurredAt, action, entityType, source); the Run 1 order is seq descending. */
  readonly sort = new SortState('seq', 'desc');
  readonly s = en;
  readonly r = rx;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  readonly entityTypes = AUDIT_ENTITY_TYPES;
  readonly actions = AUDIT_ACTIONS;
  readonly size = 25;
  readonly page = signal<Page<AuditEventRow> | null>(null);
  readonly loading = signal(true);
  readonly error = signal<ApiError | null>(null);
  readonly err = signal<Record<string, string>>({});
  readonly summary = signal<string | null>(null);
  readonly pageNo = signal(1);
  readonly applied = signal<Record<string, string>>({});
  f = { search: '', entityType: '', entityId: '', relatedToRecordId: '', actorId: '', action: '', siteId: '', from: '', to: '' };
  readonly r3 = rr3.audit;

  readonly chips = computed<Chip[]>(() => {
    const a = this.applied();
    const out: Chip[] = [];
    const add = (key: Chip['key'], name: string, value: string) => { if (a[key]) out.push({ key, label: fmt(en.audit.filterChip, { name, value }) }); };
    add('search', en.common.search, a['search']);
    add('entityType', en.audit.recordType, entityText(a['entityType'] ?? ''));
    add('entityId', en.audit.record, a['entityId']);
    add('relatedToRecordId', rr3.audit.related, a['relatedToRecordId']);
    add('actorId', en.audit.actor, a['actorId']);
    add('action', en.audit.action, AUDIT_ACTIONS.find((x) => x.value === a['action'])?.label ?? a['action']);
    add('siteId', en.audit.site, this.session.me()?.sites.find((x) => x.id === a['siteId'])?.name ?? a['siteId']);
    add('from', en.audit.dateFrom, a['from']);
    add('to', en.audit.dateTo, a['to']);
    return out;
  });

  readonly exportParams = computed(() => {
    const a = this.applied();
    return a['entityType'] && a['entityId'] && EXPORTABLE_TYPES.includes(a['entityType']) ? { entityType: a['entityType'], entityId: a['entityId'] } : { kind: 'audit_packet' };
  });

  readonly hint = computed(() => fmt(en.audit.hint, { org: this.session.me()?.organization.name }));
  time = (v: string) => when(v, true);
  dash = orDash;
  entity = entityText;
  actor = (e: AuditEventRow) => fmt(en.audit.actorWithKind, { name: e.actorName, kind: e.actorKind.replace(/_/g, ' ') });
  entityLabel = (e: AuditEventRow) => fmt(en.audit.entityWithId, { type: entityText(e.entityType), id: e.entityId });
  siteCode = (id: string | null) => (id ? (this.session.me()?.sites.find((x) => x.id === id)?.shortCode ?? id) : en.rec.dash);
  ngOnInit(): void {
    const q = this.route.snapshot.queryParamMap;
    this.f.entityType = q.get('entityType') ?? '';
    this.f.entityId = q.get('entityId') ?? '';
    this.f.relatedToRecordId = q.get('relatedToRecordId') ?? '';
    this.f.action = q.get('action') ?? '';
    this.apply();
  }

  apply(): void {
    const e: Record<string, string> = {};
    if (this.f.entityId.trim() && !isUuid(this.f.entityId)) e['entityId'] = en.rec.uuidInvalid;
    if (this.f.relatedToRecordId.trim() && !isUuid(this.f.relatedToRecordId)) e['relatedToRecordId'] = rr3.audit.idInvalid;
    if (this.f.actorId.trim() && !isUuid(this.f.actorId)) e['actorId'] = en.rec.uuidInvalid;
    if (this.f.from && this.f.to && this.f.to < this.f.from) e['to'] = en.security.dateOrder;
    this.err.set(e);
    this.summary.set(Object.keys(e).length ? fmt(en.rec.fieldsNeedAttention, { count: Object.keys(e).length }) : null);
    if (Object.keys(e).length) return;
    const applied: Record<string, string> = {};
    for (const [k, v] of Object.entries(this.f)) if (v.trim()) applied[k] = v.trim();
    this.applied.set(applied);
    this.pageNo.set(1);
    void this.load();
  }

  clearOne(key: Chip['key']): void {
    this.f[key] = '';
    this.apply();
  }

  clear(): void {
    this.f = { search: '', entityType: '', entityId: '', relatedToRecordId: '', actorId: '', action: '', siteId: '', from: '', to: '' };
    this.apply();
  }

  /** A saved filter (rule 9.6) replaces the form's values and applies them. */
  applySaved(v: Record<string, string>): void {
    this.f = { search: v['search'] ?? '', entityType: v['entityType'] ?? '', entityId: v['entityId'] ?? '', relatedToRecordId: v['relatedToRecordId'] ?? '', actorId: v['actorId'] ?? '', action: v['action'] ?? '', siteId: v['siteId'] ?? '', from: v['from'] ?? '', to: v['to'] ?? '' };
    this.apply();
  }

  go(n: number): void {
    this.pageNo.set(n);
    void this.load();
  }

  resort(): void {
    this.pageNo.set(1);
    void this.load();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      const order = this.sort.key() === 'seq' && this.sort.dir() === 'desc' ? {} : this.sort.query();
      this.page.set(await this.api.get<Page<AuditEventRow>>('/audit/events', { ...this.applied(), ...order, page: this.pageNo(), pageSize: this.size }));
    } catch (e) {
      this.error.set(e as ApiError);
      this.page.set(null);
    } finally {
      this.loading.set(false);
    }
  }
}

/** scr-aud-event-detail (SCR-AUD-002): one audit event, read only. There is no edit, correct or delete control on this screen. */
@Component({
  selector: 'ww-audit-event-detail',
  imports: [RouterLink, StateBanner, MainAction],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/audit/events">{{ s.recNav.audit }}</a></li><li aria-current="page">{{ crumb() }}</li></ol></nav>
    @if (error(); as e) {
      @if (e.kind === 'not-found') {
        <div class="ww-empty"><h2>{{ s.common.notFound }}</h2><p>{{ s.rec.notFoundBody }}</p><a class="ww-btn" routerLink="/audit/events">{{ s.rec.back }}</a></div>
      } @else {
        <ww-state [error]="e" what="audit event" [whatData]="s.auditDetail.whatData" [unavailableTitle]="s.auditDetail.unavailableTitle" [unavailableBody]="s.auditDetail.unavailableBody" (retry)="load()" />
      }
    } @else if (ev(); as e) {
      <div class="ww-pagehead">
        <div><h1>{{ title() }}</h1><p class="ww-sub">{{ s.auditDetail.intro }}</p></div>
        @if (canExport()) {
          <div class="ww-mainaction"><a class="ww-btn ww-btn--primary" routerLink="/records/exports/new" [queryParams]="{ entityType: e.entityType, entityId: e.entityId }">{{ s.auditDetail.exportRecord }}</a></div>
        } @else if (exportable()) {
          <ww-main-action [label]="s.auditDetail.exportRecord" [disabledReason]="r.why.exportRecord" />
        }
      </div>
      <p class="ww-asof"><span class="ww-chip ww-chip--neutral">{{ s.common.readOnly }}</span> {{ s.audit.readOnlyNote }}</p>
      <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span>
        <div><h2>{{ s.auditDetail.readOnlyTitle }}</h2><p>{{ s.auditDetail.readOnlyBody }}</p></div></div>
      <div class="ww-actions" style="margin-bottom:12px">
        @if (e.previousId) { <a class="ww-btn" [routerLink]="['/audit/events', e.previousId]">{{ s.auditDetail.previous }}</a> }
        @else { <button class="ww-btn" type="button" disabled aria-disabled="true" aria-describedby="prev-why">{{ s.auditDetail.previous }}</button><span class="ww-btn-why" id="prev-why">{{ s.auditDetail.firstWhy }}</span> }
        @if (e.nextId) { <a class="ww-btn" [routerLink]="['/audit/events', e.nextId]">{{ s.auditDetail.next }}</a> }
        @else { <button class="ww-btn" type="button" disabled aria-disabled="true" aria-describedby="next-why">{{ s.auditDetail.next }}</button><span class="ww-btn-why" id="next-why">{{ s.auditDetail.latestWhy }}</span> }
        @if (link(); as l) { <a class="ww-btn" [routerLink]="l">{{ s.auditDetail.openRecord }}</a> }
      </div>
      <div class="ww-card"><h2>{{ s.auditDetail.event }}</h2>
        <dl class="ww-kv">
          <dt>{{ s.auditDetail.seq }}</dt><dd>{{ e.seq }}</dd>
          <dt>{{ s.auditDetail.organization }}</dt><dd>{{ session.me()?.organization?.name }}</dd>
          <dt>{{ s.auditDetail.site }}</dt><dd>{{ siteName(e.siteId) }}</dd>
          <dt>{{ s.auditDetail.actor }}</dt><dd>{{ e.actorId }}</dd>
          <dt>{{ s.auditDetail.actorKind }}</dt><dd>{{ e.actorKind.replace('_', ' ') }}</dd>
          <dt>{{ s.auditDetail.actorNameRole }}</dt><dd>{{ actorNameRole(e) }}</dd>
          <dt>{{ s.auditDetail.serverTime }}</dt><dd>{{ time(e.occurredAt) }}</dd>
          <dt>{{ s.auditDetail.deviceTime }}</dt><dd>{{ device(e) }}</dd>
          <dt>{{ s.auditDetail.synced }}</dt><dd>{{ time(e.syncedAt) }}</dd>
          <dt>{{ s.auditDetail.action }}</dt><dd>{{ e.action }}</dd>
          <dt>{{ s.auditDetail.entity }}</dt><dd>{{ entity(e.entityType) }} / @if (link(); as l) { <a class="ww-rec" [routerLink]="l">{{ e.entityId }}</a> } @else { {{ e.entityId }} }</dd>
          <dt>{{ s.auditDetail.field }}</dt><dd>{{ dash(e.fieldName) }}</dd>
          <dt>{{ s.auditDetail.oldValue }}</dt><dd>{{ dash(e.oldValue) }}</dd>
          <dt>{{ s.auditDetail.newValue }}</dt><dd>{{ dash(e.newValue) }}</dd>
          <dt>{{ s.auditDetail.reason }}</dt><dd>{{ dash(e.reason) }}</dd>
          <dt>{{ s.auditDetail.requestId }}</dt><dd>{{ e.requestId }}</dd>
          <dt>{{ s.auditDetail.opKey }}</dt><dd>{{ dash(e.clientOperationKey) }}</dd>
          <dt>{{ s.auditDetail.sessionId }}</dt><dd>{{ dash(e.sessionId) }}</dd>
          <dt>{{ s.auditDetail.address }}</dt><dd>{{ dash(e.sourceAddress) }}</dd>
          <dt>{{ s.auditDetail.source }}</dt><dd>{{ e.source }}</dd>
        </dl>
      </div>
      <div class="ww-grid2" style="margin-top:16px">
        <div class="ww-card"><h2>{{ s.auditDetail.chain }}</h2>
          <dl class="ww-kv">
            <dt>{{ s.auditDetail.prevHash }}</dt><dd><code>{{ prevHash(e) }}</code></dd>
            <dt>{{ s.auditDetail.ownHash }}</dt><dd><code>{{ fullHash() ? e.rowHash : short(e.rowHash) }}</code></dd>
            <dt>{{ s.auditDetail.position }}</dt><dd>{{ e.nextId ? e.seq : head(e) }}</dd>
          </dl>
          <p><button type="button" class="ww-btn" [attr.aria-pressed]="fullHash()" (click)="fullHash.set(!fullHash())">{{ fullHash() ? s.auditDetail.hideHash : s.auditDetail.showHash }}</button></p>
        </div>
        <div class="ww-card"><h2>{{ s.auditDetail.ai }}</h2>
          <dl class="ww-kv"><dt>{{ s.auditDetail.origin }}</dt><dd>{{ s.auditDetail.originHuman }}</dd><dt>{{ s.auditDetail.model }}</dt><dd>{{ s.rec.dash }}</dd>
            <dt>{{ s.auditDetail.suggestion }}</dt><dd>{{ s.rec.dash }}</dd><dt>{{ s.auditDetail.approver }}</dt><dd>{{ s.rec.dash }}</dd><dt>{{ s.auditDetail.approvedAt }}</dt><dd>{{ s.rec.dash }}</dd></dl>
        </div>
        <div class="ww-card"><h2>{{ s.auditDetail.signature }}</h2>
          <dl class="ww-kv"><dt>{{ s.auditDetail.signer }}</dt><dd>{{ s.rec.dash }}</dd><dt>{{ s.auditDetail.meaning }}</dt><dd>{{ s.rec.dash }}</dd>
            <dt>{{ s.auditDetail.signedAt }}</dt><dd>{{ s.rec.dash }}</dd><dt>{{ s.auditDetail.versionHash }}</dt><dd>{{ s.rec.dash }}</dd></dl>
        </div>
      </div>
      <p class="ww-foot">{{ timeNote() }}</p>
    } @else {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ s.common.loading }}</div>
    }
  `,
})
export class AuditEventDetailPage implements OnInit {
  readonly s = en;
  readonly r = rx;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  readonly ev = signal<AuditEventDetail | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly fullHash = signal(false);
  private id = '';

  readonly title = computed(() => fmt(en.auditDetail.title, { seq: this.ev()?.seq ?? '' }));
  readonly crumb = computed(() => fmt(en.auditDetail.crumb, { seq: this.ev()?.seq ?? '' }));
  readonly link = computed(() => { const e = this.ev(); return e ? recordLink(e.entityType, e.entityId) : null; });
  readonly exportable = computed(() => { const e = this.ev(); return !!e && EXPORTABLE_TYPES.includes(e.entityType); });
  readonly canExport = computed(() => this.exportable() && this.session.can('records.export'));
  readonly timeNote = computed(() => fmt(en.rec.timeNote, { zone: this.session.me()?.organization.defaultTimeZone }));
  time = (v: string | null) => when(v, true);
  dash = orDash;
  entity = entityText;
  short = shortHash;
  siteName = (id: string | null) => { if (!id) return en.rec.dash; const x = this.session.me()?.sites.find((s) => s.id === id); return x ? `${x.name} (${x.shortCode})` : id; };
  actorNameRole = (e: AuditEventDetail) => (e.actorRoleSnapshot ? fmt(en.auditDetail.nameAtTime, { name: e.actorName, role: e.actorRoleSnapshot }) : fmt(en.auditDetail.nameOnly, { name: e.actorName }));
  device = (e: AuditEventDetail) => (e.clientTime ? fmt(en.auditDetail.deviceDetail, { time: when(e.clientTime, true), device: orDash(e.deviceId), offset: e.clientClockOffsetMs === null ? en.rec.dash : Math.round(e.clientClockOffsetMs / 1000) }) : en.rec.dash);
  prevHash = (e: AuditEventDetail) => fmt(en.auditDetail.prevOf, { hash: this.fullHash() ? e.prevHash : shortHash(e.prevHash), seq: e.seq - 1 });
  head = (e: AuditEventDetail) => fmt(en.auditDetail.head, { seq: e.seq });

  ngOnInit(): void {
    this.route.paramMap.subscribe((p) => {
      this.id = p.get('id') ?? '';
      void this.load();
    });
  }

  async load(): Promise<void> {
    this.error.set(null);
    this.ev.set(null);
    try {
      this.ev.set(await this.api.get<AuditEventDetail>(`/audit/events/${this.id}`));
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }
}

type Period = '7' | '30' | 'custom';

/** scr-aud-security-events (SCR-AUD-003): counts by kind and day over business dates; the CSV export is itself audited. */
@Component({
  selector: 'ww-security-events',
  imports: [FormsModule, RouterLink, StateBanner, Pager, MainAction, SortHeader, ListFoot, EmptyState, FilterChips, SavedFilters, FriendlyPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/audit/events">{{ s.recNav.audit }}</a></li><li aria-current="page">{{ s.security.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ s.security.title }}</h1><p class="ww-sub">{{ s.security.intro }}</p></div>
      @if (!session.can('audit.export')) { <ww-main-action [label]="s.security.exportCsv" [disabledReason]="x.why.exportCsv" /> }
      @else if (report()) { <ww-main-action [label]="s.security.exportCsv" (act)="exportCsv()" /> }
    </div>
    @if (!session.can('audit.export')) { <p class="ww-asof"><span class="ww-chip ww-chip--neutral">{{ s.common.readOnly }}</span> {{ s.security.roleNote }}</p> }
    @if (notice()) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ notice() }}</p></div> }
    <ww-state [error]="actionError()" what="CSV export" [retryable]="false" />
    @if (summary()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ summary() }}</h2><p>{{ s.rec.fixBelow }}</p></div></div> }
    <form class="ww-filters" role="search" [attr.aria-label]="s.security.filterLabel" (ngSubmit)="apply()" novalidate>
      <div class="ww-field"><label for="k">{{ s.security.kind }} <span class="ww-req">{{ s.common.optional }}</span></label>
        <select class="ww-select" id="k" name="k" [(ngModel)]="kind"><option value="">{{ s.common.any }}</option>
          @for (k of kinds; track k) { <option [value]="k">{{ kindLabel(k) }}</option> }</select></div>
      <div class="ww-field"><label for="p">{{ s.security.period }} <span class="ww-req">{{ s.common.optional }}</span></label>
        <select class="ww-select" id="p" name="p" [(ngModel)]="period"><option value="7">{{ s.security.last7 }}</option><option value="30">{{ s.security.last30 }}</option><option value="custom">{{ s.security.custom }}</option></select></div>
      @if (period === 'custom') {
        <div class="ww-field" [class.is-invalid]="err()['from']"><label for="pf">{{ s.security.from }} <span class="ww-req">{{ s.common.required }}</span></label>
          <input class="ww-input" id="pf" name="pf" type="date" [(ngModel)]="from" aria-describedby="pf-e" />
          @if (err()['from']) { <span class="ww-error" id="pf-e">{{ err()['from'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="err()['to']"><label for="pt">{{ s.security.to }} <span class="ww-req">{{ s.common.required }}</span></label>
          <input class="ww-input" id="pt" name="pt" type="date" [(ngModel)]="to" aria-describedby="pt-e" />
          @if (err()['to']) { <span class="ww-error" id="pt-e">{{ err()['to'] }}</span> }</div>
      }
      <div class="ww-field" [class.is-invalid]="err()['user']"><label for="u">{{ s.security.user }} <span class="ww-req">{{ s.common.optional }}</span></label>
        <input class="ww-input" id="u" name="u" type="text" [(ngModel)]="user" aria-describedby="u-h u-e" />
        <span class="ww-hint" id="u-h">{{ s.security.userHint }}</span>
        @if (err()['user']) { <span class="ww-error" id="u-e">{{ err()['user'] }}</span> }</div>
      <button class="ww-btn" type="submit">{{ s.common.apply }}</button>
      <ww-saved-filters listId="security-events" [current]="applied()" (apply)="applySaved($event)" />
    </form>
    <ww-filter-chips [chips]="chips()" (remove)="clearOne($event)" (clearAll)="clear()" />
    <ww-state [error]="error()" [what]="s.security.what" [whatData]="s.security.whatData" [unavailableTitle]="s.security.unavailableTitle" [unavailableBody]="s.security.unavailableBody" (retry)="load()" />
    @if (loading()) {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ s.common.loading }}</div>
    } @else if (report(); as r) {
      @if (r.events.length === 0 && filtered()) {
        <ww-empty-state [title]="s.security.noResults" [body]="s.audit.noResultsBody"><button type="button" class="ww-btn" (click)="clear()">{{ s.common.clear }}</button></ww-empty-state>
      } @else if (r.events.length === 0) {
        <p class="ww-asof">{{ asOf(r) }}</p>
        <ww-empty-state [title]="s.security.empty" [body]="emptyBody(r)" />
      } @else {
        <p class="ww-asof">{{ asOf(r) }}</p>
        <div class="ww-grid2">
          @for (k of kinds; track k) {
            <div class="ww-card"><h2>{{ kindLabel(k) }}</h2><p class="ww-num" style="font-size:28px;margin:0" [attr.data-testid]="'count-' + k">{{ r.countsByKind[k] }}</p>
              <p><span class="ww-chip" [class]="'ww-chip ww-chip--' + tone[k]">{{ periodChip(r) }}</span></p></div>
          }
        </div>
        <h2>{{ s.security.byDay }}</h2>
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ s.security.byDay }}</caption>
          <thead><tr><th wwSort="day" [state]="daySort" [label]="s.security.day" (sorted)="dayPage.set(1)"></th>
            @for (k of kinds; track k) { <th [wwSort]="dayField[k]" [state]="daySort" [label]="kindLabel(k)" (sorted)="dayPage.set(1)"></th> }</tr></thead>
          <tbody>@for (d of daysPage(); track d.day) { <tr><td>{{ d.day }}</td><td>{{ d.failedSignIn }}</td><td>{{ d.permissionDenied }}</td><td>{{ d.lockout }}</td><td>{{ d.adminChange }}</td></tr> }</tbody>
        </table></div>
        <ww-list-foot [shown]="daysPage().length" [total]="r.days.length" [noun]="x.noun.days" [filtered]="filtered()" [showZone]="false"><ww-pager [total]="r.days.length" [(page)]="dayPage" /></ww-list-foot>
        <h2>{{ s.security.events }}</h2>
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ s.security.title }}</caption>
          <thead><tr><th wwSort="kind" [state]="eventSort" [label]="s.security.kind" (sorted)="eventPage.set(1)"></th><th wwSort="time" [state]="eventSort" [label]="s.security.time" (sorted)="eventPage.set(1)"></th>
            <th wwSort="who" [state]="eventSort" [label]="s.security.who" (sorted)="eventPage.set(1)"></th><th wwSort="detail" [state]="eventSort" [label]="s.security.detail" (sorted)="eventPage.set(1)"></th>
            <th scope="col"><span class="ww-sr">{{ s.common.actions }}</span></th></tr></thead>
          <tbody>@for (e of eventsPage(); track e.id) {
            <tr><td>{{ kindLabel(kindOf(e.action)) }}</td><td><time [attr.datetime]="e.occurredAt" [title]="time(e.occurredAt)">{{ e.occurredAt | friendly }}</time></td><td>{{ e.actorName }}</td><td>{{ detail(e) }}</td>
              <td><div class="ww-rowact"><a class="ww-btn ww-btn-sm" [routerLink]="['/audit/events', e.id]">{{ s.audit.openEvent }}</a></div></td></tr>
          }</tbody>
        </table></div>
        <ww-list-foot [shown]="eventsPage().length" [total]="r.events.length" [noun]="x.noun.securityEvents" [filtered]="filtered()"><ww-pager [total]="r.events.length" [(page)]="eventPage" /></ww-list-foot>
      }
    }
  `,
})
export class SecurityEventsPage implements OnInit {
  readonly s = en;
  readonly x = rx;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  readonly kinds = ['failed_sign_in', 'permission_denied', 'lockout', 'admin_change'];
  readonly tone: Record<string, string> = { failed_sign_in: 'danger', permission_denied: 'warning', lockout: 'danger', admin_change: 'info' };
  readonly report = signal<SecurityReport | null>(null);
  readonly loading = signal(true);
  readonly error = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly notice = signal<string | null>(null);
  readonly err = signal<Record<string, string>>({});
  readonly summary = signal<string | null>(null);
  readonly dayPage = signal(1);
  readonly eventPage = signal(1);
  /** The day-row field of each kind (sort keys of the by-day table). */
  readonly dayField: Record<string, string> = { failed_sign_in: 'failedSignIn', permission_denied: 'permissionDenied', lockout: 'lockout', admin_change: 'adminChange' };
  /** The report is loaded whole: both tables sort in the browser (rule 9.3). */
  readonly daySort = new SortState('day', 'desc');
  readonly eventSort = new SortState('time', 'desc');
  /** The filters as last applied (chips and saved filters show these, not the unsubmitted form). */
  readonly appliedF = signal({ kind: '', period: '7' as Period, from: '', to: '', user: '' });
  kind = '';
  period: Period = '7';
  from = '';
  to = '';
  user = '';
  /** Business "today" as the server reported it on the first load (the client clock is never used for the period). */
  private today: string | null = null;
  private query: Record<string, string> = {};

  readonly chips = computed<FilterChip[]>(() => {
    const a = this.appliedF();
    const out: FilterChip[] = [];
    if (a.kind) out.push({ key: 'kind', label: fmt(en.audit.filterChip, { name: en.security.kind, value: this.kindLabel(a.kind) }) });
    if (a.period === '30') out.push({ key: 'period', label: fmt(en.audit.filterChip, { name: en.security.period, value: en.security.last30 }) });
    if (a.period === 'custom') out.push({ key: 'period', label: fmt(en.audit.filterChip, { name: en.security.period, value: fmt(rx.chip.periodRange, { from: a.from, to: a.to }) }) });
    if (a.user) out.push({ key: 'user', label: fmt(en.audit.filterChip, { name: en.security.user, value: a.user }) });
    return out;
  });
  readonly filtered = computed(() => this.chips().length > 0);
  readonly applied = computed(() => {
    const out: Record<string, string> = {};
    for (const [k, v] of Object.entries(this.appliedF())) if (v && !(k === 'period' && v === '7')) out[k] = v;
    return out;
  });
  readonly daysSorted = computed(() => this.daySort.apply(this.report()?.days ?? [], {
    day: (d) => d.day, failedSignIn: (d) => d.failedSignIn, permissionDenied: (d) => d.permissionDenied, lockout: (d) => d.lockout, adminChange: (d) => d.adminChange,
  }));
  readonly eventsSorted = computed(() => this.eventSort.apply(this.report()?.events ?? [], {
    kind: (e) => this.kindLabel(this.kindOf(e.action)), time: (e) => e.occurredAt, who: (e) => e.actorName, detail: (e) => this.detail(e),
  }));
  readonly daysPage = computed(() => slice(this.daysSorted(), this.dayPage()));
  readonly eventsPage = computed(() => slice(this.eventsSorted(), this.eventPage()));
  kindLabel = (k: string) => (en.security as unknown as Record<string, string>)[k] ?? k;
  kindOf = (action: string) => (action === 'security.sign_in_failed' ? 'failed_sign_in' : action === 'security.access_denied' ? 'permission_denied' : action === 'security.lockout' ? 'lockout' : 'admin_change');
  time = (v: string) => when(v);
  asOf = (r: SecurityReport) => fmt(en.security.asOf, { time: when(r.asOf) });
  periodChip = (r: SecurityReport) => fmt(en.security.periodChip, { from: r.from, to: r.to });
  emptyBody = (r: SecurityReport) => fmt(en.security.emptyBody, { from: r.from, to: r.to });
  detail = (e: { action: string; entityType: string; fieldName: string | null }) => [e.action, entityText(e.entityType), e.fieldName].filter(Boolean).join(' / ');

  ngOnInit(): void {
    void this.load();
  }

  apply(): void {
    const e: Record<string, string> = {};
    if (this.period === 'custom') {
      if (!this.from) e['from'] = en.security.dateRequired;
      if (!this.to) e['to'] = en.security.dateRequired;
      if (this.from && this.to && this.to < this.from) e['to'] = en.security.dateOrder;
    }
    if (this.user.trim() && !isUuid(this.user)) e['user'] = en.rec.uuidInvalid;
    this.err.set(e);
    this.summary.set(Object.keys(e).length ? fmt(en.rec.fieldsNeedAttention, { count: Object.keys(e).length }) : null);
    if (Object.keys(e).length) return;
    const q: Record<string, string> = {};
    if (this.kind) q['kind'] = this.kind;
    if (this.user.trim()) q['userId'] = this.user.trim();
    if (this.period === 'custom') {
      q['from'] = this.from;
      q['to'] = this.to;
    } else if (this.period === '30' && this.today) {
      q['to'] = this.today;
      q['from'] = addDays(this.today, -29);
    }
    this.query = q;
    this.appliedF.set({ kind: this.kind, period: this.period, from: this.period === 'custom' ? this.from : '', to: this.period === 'custom' ? this.to : '', user: this.user.trim() });
    void this.load();
  }

  clear(): void {
    this.kind = '';
    this.user = '';
    this.period = '7';
    this.apply();
  }

  clearOne(key: string): void {
    if (key === 'kind') this.kind = '';
    if (key === 'user') this.user = '';
    if (key === 'period') this.period = '7';
    this.apply();
  }

  applySaved(v: Record<string, string>): void {
    this.kind = v['kind'] ?? '';
    this.period = (['7', '30', 'custom'].includes(v['period']) ? v['period'] : '7') as Period;
    this.from = v['from'] ?? '';
    this.to = v['to'] ?? '';
    this.user = v['user'] ?? '';
    this.apply();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      const r = await this.api.get<SecurityReport>('/audit/security', this.query);
      if (!this.today) this.today = r.to;
      this.report.set(r);
      this.dayPage.set(1);
      this.eventPage.set(1);
    } catch (e) {
      this.error.set(e as ApiError);
      this.report.set(null);
    } finally {
      this.loading.set(false);
    }
  }

  async exportCsv(): Promise<void> {
    const r = this.report();
    if (!r) return;
    this.actionError.set(null);
    this.notice.set(null);
    try {
      const file = await this.api.postFile('/audit/security/export', { from: r.from, to: r.to });
      saveBlob(file.blob, file.name);
      this.notice.set(en.security.exported);
    } catch (e) {
      this.actionError.set(e as ApiError);
    }
  }
}

/** scr-aud-seal-list (SCR-AUD-004): daily seals and chain verification; verify is allowed with view, no one can alter a seal. */
@Component({
  selector: 'ww-seal-list',
  imports: [FormsModule, RouterLink, StateBanner, Pager, SortHeader, StatusBadge, ListFoot, EmptyState, FilterChips, SavedFilters, FriendlyPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/audit/events">{{ s.recNav.audit }}</a></li><li aria-current="page">{{ s.seals.crumb }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ s.seals.title }}</h1><p class="ww-sub">{{ s.seals.intro }}</p></div>
      <div class="ww-mainaction"><button type="button" class="ww-btn ww-btn--primary" [disabled]="verifying()" (click)="verify()">{{ verifying() ? s.seals.verifying : s.seals.verify }}</button></div>
    </div>
    <p class="ww-asof">{{ s.seals.roleNote }}</p>
    <ww-state [error]="actionError()" what="verification" [retryable]="false" />
    @if (justVerified(); as v) {
      @if (v.result === 'intact') {
        <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span>
          <div><h2>{{ s.seals.verifiedTitle }}</h2><p>{{ verifiedBody(v) }}</p></div></div>
      } @else {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ breakTitle(v) }}</h2><p>{{ breakBody(v) }}</p></div></div>
      }
    } @else if (latest(); as v) {
      @if (v.result === 'intact') {
        <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span>
          <div><h2>{{ s.seals.intactTitle }}</h2><p>{{ intactBody(v) }}</p></div></div>
      } @else {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ breakTitle(v) }}</h2><p>{{ breakBody(v) }}</p></div></div>
      }
    } @else if (loaded()) {
      <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
        <div><h2>{{ s.seals.notVerifiedTitle }}</h2><p>{{ s.seals.notVerifiedBody }}</p></div></div>
    }
    <form class="ww-filters" role="search" [attr.aria-label]="s.seals.filterLabel" (ngSubmit)="apply()" novalidate>
      <div class="ww-field"><label for="d1">{{ s.seals.from }} <span class="ww-req">{{ s.common.optional }}</span></label><input class="ww-input" id="d1" name="d1" type="date" [(ngModel)]="from" /></div>
      <div class="ww-field"><label for="d2">{{ s.seals.to }} <span class="ww-req">{{ s.common.optional }}</span></label><input class="ww-input" id="d2" name="d2" type="date" [(ngModel)]="to" /></div>
      <div class="ww-field"><label for="r">{{ s.seals.result }} <span class="ww-req">{{ s.common.optional }}</span></label>
        <select class="ww-select" id="r" name="r" [(ngModel)]="result"><option value="">{{ s.common.any }}</option><option value="intact">{{ s.seals.intact }}</option><option value="break_found">{{ s.seals.breakFound }}</option></select></div>
      <button class="ww-btn" type="submit">{{ s.common.apply }}</button>
      <ww-saved-filters listId="audit-seals" [current]="applied()" (apply)="applySaved($event)" />
    </form>
    <ww-filter-chips [chips]="chips()" (remove)="clearOne($event)" (clearAll)="clear()" />
    <ww-state [error]="error()" [what]="s.seals.what" [whatData]="s.seals.whatData" [unavailableTitle]="s.seals.unavailableTitle" [unavailableBody]="s.seals.unavailableBody" (retry)="load()" />
    @if (loading()) {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ s.common.loading }}</div>
    } @else if (seals(); as list) {
      @if (list.length === 0 && !filtered()) {
        <ww-empty-state [title]="s.seals.empty" [body]="s.seals.emptyBody"><button type="button" class="ww-btn" (click)="verify()">{{ s.seals.verify }}</button></ww-empty-state>
      } @else if (list.length === 0) {
        <ww-empty-state [title]="s.seals.noResults" [body]="s.audit.noResultsBody"><button type="button" class="ww-btn" (click)="clear()">{{ s.common.clear }}</button></ww-empty-state>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ s.seals.caption }}</caption>
          <thead><tr><th wwSort="sealDate" [state]="sort" [label]="s.seals.sealDate" (sorted)="pageNo.set(1)"></th><th wwSort="firstSeq" [state]="sort" [label]="s.seals.firstSeq" (sorted)="pageNo.set(1)"></th>
            <th wwSort="lastSeq" [state]="sort" [label]="s.seals.lastSeq" (sorted)="pageNo.set(1)"></th><th wwSort="headHash" [state]="sort" [label]="s.seals.headHash" (sorted)="pageNo.set(1)"></th>
            <th wwSort="sealedAt" [state]="sort" [label]="s.seals.sealedAt" (sorted)="pageNo.set(1)"></th><th wwSort="lastVerifiedAt" [state]="sort" [label]="s.seals.lastVerified" (sorted)="pageNo.set(1)"></th>
            <th wwSort="result" [state]="sort" [label]="s.seals.result" (sorted)="pageNo.set(1)"></th></tr></thead>
          <tbody>@for (x of pageItems(); track x.id) {
            <tr><td>{{ x.sealDate }}</td><td>{{ x.firstSeq }}</td><td>{{ x.lastSeq }}</td><td><code>{{ short(x.headHash) }}</code></td>
              <td><time [attr.datetime]="x.sealedAt" [title]="time(x.sealedAt)">{{ x.sealedAt | friendly }}</time></td>
              <td>@if (x.lastVerifiedAt) { <time [attr.datetime]="x.lastVerifiedAt" [title]="time(x.lastVerifiedAt)">{{ x.lastVerifiedAt | friendly }}</time> } @else { {{ s.rec.dash }} }</td>
              <td><ww-status-badge [label]="resultLabel(x.result)" [tone]="resultTone(x.result)" /></td></tr>
          }</tbody>
        </table></div>
        <ww-list-foot [shown]="pageItems().length" [total]="list.length" [noun]="r.noun.seals" [filtered]="filtered()"><ww-pager [total]="list.length" [(page)]="pageNo" /></ww-list-foot>
        <p class="ww-hint">{{ hint() }}</p>
      }
    }
  `,
})
export class SealListPage implements OnInit {
  readonly s = en;
  readonly r = rx;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  readonly seals = signal<SealView[] | null>(null);
  readonly latest = signal<VerificationView | null>(null);
  readonly justVerified = signal<VerificationView | null>(null);
  readonly loading = signal(true);
  readonly loaded = signal(false);
  readonly verifying = signal(false);
  readonly error = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly pageNo = signal(1);
  /** Seals load whole: the table sorts in the browser (rule 9.3), newest seal first as in Run 1. */
  readonly sort = new SortState('sealDate', 'desc');
  readonly appliedF = signal({ from: '', to: '', result: '' });
  from = '';
  to = '';
  result = '';

  readonly chips = computed<FilterChip[]>(() => {
    const a = this.appliedF();
    const out: FilterChip[] = [];
    const add = (key: string, name: string, value: string) => { if (value) out.push({ key, label: fmt(en.audit.filterChip, { name, value }) }); };
    add('from', en.seals.from, a.from);
    add('to', en.seals.to, a.to);
    add('result', en.seals.result, a.result ? this.resultLabel(a.result) : '');
    return out;
  });
  readonly filtered = computed(() => this.chips().length > 0);
  readonly applied = computed(() => Object.fromEntries(Object.entries(this.appliedF()).filter(([, v]) => !!v)) as Record<string, string>);
  readonly sorted = computed(() => this.sort.apply(this.seals() ?? [], {
    sealDate: (x) => x.sealDate, firstSeq: (x) => x.firstSeq, lastSeq: (x) => x.lastSeq, headHash: (x) => x.headHash, sealedAt: (x) => x.sealedAt,
    lastVerifiedAt: (x) => x.lastVerifiedAt, result: (x) => this.resultLabel(x.result),
  }));
  readonly pageItems = computed(() => slice(this.sorted(), this.pageNo()));
  readonly hint = computed(() => fmt(en.seals.hint, { org: this.session.me()?.organization.name }));
  time = (v: string | null) => when(v);
  short = shortHash;
  resultLabel = (v: string | null) => (v === 'intact' ? en.seals.intact : v === 'break_found' ? en.seals.breakFound : en.seals.notVerified);
  resultTone = (v: string | null): Tone => (v === 'intact' ? 'success' : v === 'break_found' ? 'danger' : 'neutral');
  intactBody = (v: VerificationView) => fmt(en.seals.intactBody, { time: when(v.verifiedAt) });
  verifiedBody = (v: VerificationView) => fmt(en.seals.verifiedBody, { time: when(v.verifiedAt), count: v.eventsChecked });
  breakTitle = (v: VerificationView) => fmt(en.seals.breakTitle, { seq: v.breakSeq ?? en.rec.dash });
  breakBody = (v: VerificationView) => fmt(en.seals.breakBody, { time: when(v.verifiedAt), detail: v.detail ?? '' });

  ngOnInit(): void {
    void this.load();
  }

  apply(): void {
    this.appliedF.set({ from: this.from, to: this.to, result: this.result });
    this.pageNo.set(1);
    void this.load();
  }

  clear(): void {
    this.from = '';
    this.to = '';
    this.result = '';
    this.apply();
  }

  clearOne(key: string): void {
    if (key === 'from') this.from = '';
    if (key === 'to') this.to = '';
    if (key === 'result') this.result = '';
    this.apply();
  }

  applySaved(v: Record<string, string>): void {
    this.from = v['from'] ?? '';
    this.to = v['to'] ?? '';
    this.result = v['result'] ?? '';
    this.apply();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      const r = await this.api.get<{ seals: SealView[]; latest: VerificationView | null }>('/audit/seals', this.appliedF());
      this.seals.set(r.seals);
      this.latest.set(r.latest);
      this.loaded.set(true);
    } catch (e) {
      this.error.set(e as ApiError);
      this.seals.set(null);
      this.latest.set(null);
      this.loaded.set(false);
    } finally {
      this.loading.set(false);
    }
  }

  async verify(): Promise<void> {
    this.verifying.set(true);
    this.actionError.set(null);
    try {
      this.justVerified.set(await this.api.post<VerificationView>('/audit/verify'));
      await this.load();
    } catch (e) {
      this.actionError.set(e as ApiError);
    } finally {
      this.verifying.set(false);
    }
  }
}

export function addDays(isoDate: string, days: number): string {
  const d = new Date(`${isoDate}T00:00:00Z`);
  d.setUTCDate(d.getUTCDate() + days);
  return d.toISOString().slice(0, 10);
}

export function saveBlob(blob: Blob, name: string): void {
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = name;
  document.body.appendChild(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 1000);
}

