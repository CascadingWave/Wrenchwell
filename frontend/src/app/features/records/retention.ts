import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { MatDialog } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError, Page } from '../../core/api';
import { Session } from '../../core/session';
import { en, fmt } from '../../core/i18n';
import { rx } from '../../core/strings/records';
import { r5 } from '../../core/strings/records-r5';
import { ConfirmData, ConfirmDialog, StateBanner } from '../../shell/ui';
import { Saved } from '../../shell/feedback';
import { SortHeader, SortState } from '../../shell/table/sort';
import { StatusBadge, Tone } from '../../shell/table/status-badge';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { FilterChip, FilterChips } from '../../shell/table/filter-chips';
import { SavedFilters } from '../../shell/table/saved-filters';
import { MainAction } from '../../shell/table/main-action';
import { FriendlyPipe } from '../../shell/when';
import { Pager, PolicyProposal, PolicyView, RecordTypeView, StampView, basisText, day, orDash, periodText, scopeText, slice, triggerText, when } from './common';
import { pk } from '../../core/strings/pack-records';
import { DirtyTracker } from '../../shell/dirty';
import { dateIn, itemsOf, levelText, messageOf, refusal } from '../pack-records/pack-models';
import { s6 } from '../../core/strings/safety-r6';

/** Run 9 R2 (PEN-14): the signature level of a pack record type today (the API names it signatureLevel; levelNow is accepted too). */
const typeLevel = (t: RecordTypeView | null | undefined): string | null => t?.levelNow ?? t?.signatureLevel ?? null;

/** Run 9 R2 (PEN-15): the source floor of a type in words ("1 year"), or null when the type has none. */
const floorText = (t: RecordTypeView | null | undefined): string | null =>
  t?.floorValue && t.floorUnit ? periodText({ periodValue: t.floorValue, periodUnit: t.floorUnit }) : null;

/** Run 9 R2 (PEN-16): the anchor sources and link relations of the core registry that are available (a pack chooses among them as data). */
export const ANCHOR_SOURCES = ['closed', 'created', 'pack_record.closed', 'pack_record.signed', 'asset.retired', 'asset.disposed'] as const;
export const LINK_RELATIONS = ['pack_record.asset', 'work_order.asset'] as const;

/** A signature level row of a record type (GET /records/record-types/{code}/signature-levels). */
export interface SignatureLevelRow {
  id: string;
  level: string;
  effectiveFrom: string;
  reason: string | null;
  proposedBy: string;
  proposedByName: string | null;
  approvedBy: string | null;
  approvedByName: string | null;
  approvedAt: string | null;
}

/** A record waiting for its retention anchor (GET /records/retention/pending-anchors; PEN-16-AC6). */
export interface PendingAnchorRow {
  recordId: string;
  recordTypeCode: string;
  recordTypeName: string;
  title?: string;
  recordTitle?: string;
  missingAnchor: string;
}

/** A retention period in days, so periods in different units sort by length (rule 9.3); no policy sorts as empty. */
function periodDays(p: Pick<PolicyView, 'periodValue' | 'periodUnit'> | null): number | null {
  if (!p) return null;
  return p.periodValue * ({ day: 1, month: 30.44, year: 365.25 } as Record<string, number>)[p.periodUnit] || p.periodValue;
}

/** One row of the Policies tab: a policy version, or a record type with no policy at all (decision D32). */
export interface PolicyRow {
  recordTypeId: string;
  recordTypeName: string;
  policy: PolicyView | null;
  triggerEvent: string;
}

/** Joins record types and policies so a type with no approved policy is listed with the no-policy wording, never left out. */
export function policyRows(types: RecordTypeView[], policies: PolicyView[], scopeFilter: string): PolicyRow[] {
  const rows: PolicyRow[] = [];
  for (const t of types) {
    const ps = policies.filter((p) => p.recordTypeId === t.id);
    if (ps.length) for (const p of ps) rows.push({ recordTypeId: t.id, recordTypeName: t.name, policy: p, triggerEvent: p.triggerEvent });
    else if (!scopeFilter) rows.push({ recordTypeId: t.id, recordTypeName: t.name, policy: null, triggerEvent: t.triggerEvent });
  }
  return rows;
}

function effectiveText(p: PolicyView): string {
  return p.effectiveTo ? fmt(en.retention.effectiveRange, { from: p.effectiveFrom, to: p.effectiveTo }) : fmt(en.retention.effectiveFrom, { from: p.effectiveFrom });
}

/** scr-aud-policy-list (SCR-AUD-005): retention policies by record type, with a Record types tab. */
@Component({
  selector: 'ww-policy-list',
  imports: [FormsModule, RouterLink, StateBanner, Pager, MainAction, SortHeader, ListFoot, EmptyState, FilterChips, SavedFilters],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/records/retention">{{ s.recNav.records }}</a></li><li aria-current="page">{{ s.retention.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ s.retention.title }}</h1><p class="ww-sub">{{ s.retention.intro }}</p></div>
      @if (!session.can('records.administer')) { <ww-main-action [label]="s.retention.newVersion" [disabledReason]="x.why.newVersion" /> }
      @else if (recordTypeId) { <ww-main-action [label]="s.retention.newVersion" [link]="newVersionLink()" /> }
      @else { <ww-main-action [label]="s.retention.newVersion" [disabledReason]="s.retention.newVersionWhy" /> }
    </div>
    @if (!session.can('records.administer')) { <p class="ww-asof"><span class="ww-chip ww-chip--neutral">{{ s.common.readOnly }}</span></p> }
    <div class="ww-tabs" role="navigation" [attr.aria-label]="s.retention.tabs">
      <a routerLink="/records/retention" [attr.aria-current]="tab() === 'policies' ? 'page' : null">{{ s.retention.tabPolicies }}</a>
      <a routerLink="/records/retention" [queryParams]="{ tab: 'types' }" [attr.aria-current]="tab() === 'types' ? 'page' : null">{{ s.retention.tabTypes }}</a>
    </div>
    <ww-state [error]="error()" [what]="s.retention.what" [whatData]="s.retention.whatData" [unavailableTitle]="s.retention.unavailableTitle" [unavailableBody]="s.retention.unavailableBody" (retry)="load()" />
    @if (loading()) {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ s.common.loading }}</div>
    } @else if (!error()) {
      @if (tab() === 'policies') {
        <form class="ww-filters" role="search" [attr.aria-label]="s.retention.filterLabel" (ngSubmit)="apply()">
          <div class="ww-field"><label for="rt">{{ s.retention.recordType }} <span class="ww-req">{{ s.common.optional }}</span></label>
            <select class="ww-select" id="rt" name="rt" [(ngModel)]="recordTypeId"><option value="">{{ s.common.any }}</option>
              @for (t of types(); track t.id) { <option [value]="t.id">{{ t.name }}</option> }</select></div>
          <div class="ww-field"><label for="sc">{{ s.retention.scope }} <span class="ww-req">{{ s.common.optional }}</span></label>
            <select class="ww-select" id="sc" name="sc" [(ngModel)]="scope"><option value="">{{ s.common.any }}</option>
              <option value="platform_default">{{ s.rec.scopePlatform }}</option><option value="pack_default">{{ s.rec.scopePack }}</option><option value="org_override">{{ s.rec.scopeOrg }}</option></select></div>
          <button class="ww-btn" type="submit">{{ s.common.apply }}</button>
          <ww-saved-filters listId="retention-policies" [current]="applied()" (apply)="applySaved($event)" />
        </form>
        <ww-filter-chips [chips]="chips()" (remove)="clearOne($event)" (clearAll)="clear()" />
        @if (types().length === 0) {
          <ww-empty-state [title]="s.retention.empty" [body]="s.retention.emptyBody"><a class="ww-btn" routerLink="/records/retention" [queryParams]="{ tab: 'types' }">{{ s.retention.showTypes }}</a></ww-empty-state>
        } @else if (rows().length === 0) {
          <ww-empty-state [title]="s.retention.noResults" [body]="s.audit.noResultsBody"><button type="button" class="ww-btn" (click)="clear()">{{ s.common.clear }}</button></ww-empty-state>
        } @else {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
            <caption class="ww-sr">{{ s.retention.caption }}</caption>
            <thead><tr><th wwSort="recordType" [state]="sort" [label]="s.retention.recordType" (sorted)="pageNo.set(1)"></th><th wwSort="period" [state]="sort" [label]="s.retention.period" (sorted)="pageNo.set(1)"></th>
              <th wwSort="trigger" [state]="sort" [label]="s.retention.trigger" (sorted)="pageNo.set(1)"></th><th wwSort="basis" [state]="sort" [label]="s.retention.basis" (sorted)="pageNo.set(1)"></th>
              <th wwSort="citation" [state]="sort" [label]="s.retention.citation" (sorted)="pageNo.set(1)"></th><th wwSort="scope" [state]="sort" [label]="s.retention.scope" (sorted)="pageNo.set(1)"></th>
              <th wwSort="version" [state]="sort" [label]="s.retention.version" (sorted)="pageNo.set(1)"></th><th wwSort="effective" [state]="sort" [label]="s.retention.effective" (sorted)="pageNo.set(1)"></th>
              <th wwSort="approvedBy" [state]="sort" [label]="s.retention.approvedBy" (sorted)="pageNo.set(1)"></th></tr></thead>
            <tbody>@for (r of pageRows(); track $index) {
              <tr>
                <td><a class="ww-rec" [routerLink]="['/records/retention', r.recordTypeId]">{{ r.recordTypeName }}</a>
                  @if (typeOf(r.recordTypeId); as t) { @if (t.packCode || t.regulated || floor(t)) {
                    <div class="ww-hint">@if (t.packCode) { <code>{{ t.packCode }}</code> } @if (t.regulated) { <span class="ww-chip ww-chip--info">{{ p.regulated }}</span> }
                      @if (level(t)) { <span>{{ p.levelNow }}: {{ level(t) }}</span> } @if (floor(t)) { <span>{{ p.floorCol }}: {{ floor(t) }}</span> }</div>
                  } }</td>
                <td>@if (r.policy) { {{ period(r.policy) }} } @else { <span class="ww-hint" data-testid="no-policy">{{ s.rec.noPolicy }}</span> }</td>
                <td>{{ trigger(r.triggerEvent) }}</td>
                <td>{{ r.policy ? basis(r.policy.basis) : s.rec.dash }}</td>
                <td>{{ dash(r.policy?.sourceCitation) }}</td>
                <td>@if (r.policy?.scope === 'org_override') { <span class="ww-chip ww-chip--info">{{ scopeLabel(r.policy!.scope) }}</span> } @else { {{ r.policy ? scopeLabel(r.policy.scope) : s.rec.dash }} }</td>
                <td>{{ dash(r.policy?.version) }}</td>
                <td>{{ r.policy ? effective(r.policy) : s.rec.dash }}</td>
                <td>{{ dash(r.policy?.approvedByName) }}</td>
              </tr>
            }</tbody>
          </table></div>
          <ww-list-foot [shown]="pageRows().length" [total]="rows().length" [noun]="x.noun.policies" [filtered]="chips().length > 0" [showZone]="false"><ww-pager [total]="rows().length" [(page)]="pageNo" /></ww-list-foot>
          <p class="ww-hint">{{ s.retention.hint }}</p>
        }
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ s.retention.typesCaption }}</caption>
          <thead><tr><th wwSort="name" [state]="typeSort" [label]="s.retention.name" (sorted)="typePageNo.set(1)"></th><th wwSort="module" [state]="typeSort" [label]="s.retention.module" (sorted)="typePageNo.set(1)"></th>
            <th wwSort="trigger" [state]="typeSort" [label]="s.retention.trigger" (sorted)="typePageNo.set(1)"></th><th scope="col">{{ s.retention.governed }}</th>
            <th scope="col">{{ p.pack }}</th><th scope="col">{{ p.regulated }}</th><th scope="col">{{ p.levelNow }}</th><th scope="col">{{ p.floorCol }}</th>
            <th wwSort="description" [state]="typeSort" [label]="s.retention.description" (sorted)="typePageNo.set(1)"></th></tr></thead>
          <tbody>@for (t of typePage(); track t.id) {
            <tr><td><a class="ww-rec" [routerLink]="['/records/retention', t.id]">{{ t.name }}</a></td><td>{{ t.owningModule }}</td><td>{{ trigger(t.triggerEvent) }}</td><td>{{ s.rec.yes }}</td>
              <td>@if (t.packCode) { <code>{{ t.packCode }}</code> } @else { {{ s.rec.dash }} }</td><td>{{ t.regulated ? s.rec.yes : s.rec.no }}</td>
              <td>{{ level(t) ?? s.rec.dash }}</td><td>{{ floor(t) ?? s.rec.dash }}</td><td>{{ t.description }}</td></tr>
          }</tbody>
        </table></div>
        <ww-list-foot [shown]="typePage().length" [total]="types().length" [noun]="x.noun.types" [showZone]="false"><ww-pager [total]="types().length" [(page)]="typePageNo" /></ww-list-foot>
      }
    }
  `,
})
export class PolicyListPage implements OnInit {
  readonly s = en;
  readonly x = rx;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  readonly types = signal<RecordTypeView[]>([]);
  readonly policies = signal<PolicyView[]>([]);
  readonly loading = signal(true);
  readonly error = signal<ApiError | null>(null);
  readonly tab = signal<'policies' | 'types'>('policies');
  readonly pageNo = signal(1);
  readonly typePageNo = signal(1);
  readonly appliedType = signal('');
  readonly appliedScope = signal('');
  recordTypeId = '';
  scope = '';
  /** Policies and record types load whole: both tables sort in the browser (rule 9.3), in record-type order as in Run 1. */
  readonly sort = new SortState('recordType');
  readonly typeSort = new SortState('name');

  readonly rows = computed(() => {
    const t = this.appliedType();
    return this.sort.apply(policyRows(t ? this.types().filter((x) => x.id === t) : this.types(), this.policies(), this.appliedScope()), {
      recordType: (r) => r.recordTypeName, period: (r) => periodDays(r.policy), trigger: (r) => triggerText(r.triggerEvent), basis: (r) => (r.policy ? basisText(r.policy.basis) : null),
      citation: (r) => r.policy?.sourceCitation, scope: (r) => (r.policy ? scopeText(r.policy.scope) : null), version: (r) => r.policy?.version, effective: (r) => r.policy?.effectiveFrom,
      approvedBy: (r) => r.policy?.approvedByName,
    });
  });
  readonly sortedTypes = computed(() => this.typeSort.apply(this.types(), {
    name: (t) => t.name, module: (t) => t.owningModule, trigger: (t) => triggerText(t.triggerEvent), description: (t) => t.description,
  }));
  readonly pageRows = computed(() => slice(this.rows(), this.pageNo()));
  readonly typePage = computed(() => slice(this.sortedTypes(), this.typePageNo()));
  readonly chips = computed<FilterChip[]>(() => {
    const out: FilterChip[] = [];
    const t = this.appliedType();
    const sc = this.appliedScope();
    if (t) out.push({ key: 'recordType', label: fmt(en.audit.filterChip, { name: en.retention.recordType, value: this.types().find((x) => x.id === t)?.name ?? t }) });
    if (sc) out.push({ key: 'scope', label: fmt(en.audit.filterChip, { name: en.retention.scope, value: scopeText(sc) }) });
    return out;
  });
  readonly applied = computed(() => {
    const out: Record<string, string> = {};
    if (this.appliedType()) out['recordTypeId'] = this.appliedType();
    if (this.appliedScope()) out['scope'] = this.appliedScope();
    return out;
  });
  newVersionLink = () => `/records/retention/${this.recordTypeId}`;
  readonly p = pk.floor;
  typeOf = (id: string) => this.types().find((t) => t.id === id) ?? null;
  level = (t: RecordTypeView) => (typeLevel(t) ? levelText(typeLevel(t)) : null);
  floor = floorText;
  period = periodText;
  basis = basisText;
  scopeLabel = scopeText;
  trigger = triggerText;
  effective = effectiveText;
  dash = orDash;

  ngOnInit(): void {
    this.route.queryParamMap.subscribe((q) => this.tab.set(q.get('tab') === 'types' ? 'types' : 'policies'));
    void this.load();
  }

  apply(): void {
    this.pageNo.set(1);
    void this.load();
  }

  clear(): void {
    this.recordTypeId = '';
    this.scope = '';
    this.apply();
  }

  clearOne(key: string): void {
    if (key === 'recordType') this.recordTypeId = '';
    if (key === 'scope') this.scope = '';
    this.apply();
  }

  applySaved(v: Record<string, string>): void {
    this.recordTypeId = v['recordTypeId'] ?? '';
    this.scope = v['scope'] ?? '';
    this.apply();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      const [types, policies] = await Promise.all([
        this.api.get<RecordTypeView[]>('/records/record-types'),
        this.api.get<PolicyView[]>('/records/policies', { recordTypeId: this.recordTypeId, scope: this.scope }),
      ]);
      this.types.set(types);
      this.policies.set(policies);
      this.appliedType.set(this.recordTypeId);
      this.appliedScope.set(this.scope);
    } catch (e) {
      this.error.set(e as ApiError);
    } finally {
      this.loading.set(false);
    }
  }
}

/** scr-aud-policy-detail (SCR-AUD-006): one record type's retention policy, its versions and pending override proposals. */
@Component({
  selector: 'ww-policy-detail',
  imports: [FormsModule, RouterLink, StateBanner, MainAction, SortHeader, StatusBadge, ListFoot, FriendlyPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/records/retention">{{ s.recNav.records }}</a></li><li aria-current="page">{{ type()?.name }}</li></ol></nav>
    @if (error(); as e) {
      @if (e.kind === 'not-found') {
        <div class="ww-empty"><h2>{{ s.common.notFound }}</h2><p>{{ s.rec.notFoundBody }}</p><a class="ww-btn" routerLink="/records/retention">{{ s.rec.back }}</a></div>
      } @else {
        <ww-state [error]="e" what="retention policy" [whatData]="s.policyDetail.whatData" [unavailableTitle]="s.policyDetail.unavailableTitle" [unavailableBody]="s.retention.unavailableBody" (retry)="load()" />
      }
    } @else if (type(); as t) {
      <div class="ww-pagehead">
        <div><h1>{{ title() }}</h1><p class="ww-sub">{{ s.policyDetail.intro }}</p></div>
        @if (session.can('records.administer')) { <div class="ww-mainaction"><a class="ww-btn ww-btn--primary" href="#pv" (click)="focusForm($event)">{{ s.policyDetail.create }}</a></div> }
        @else { <ww-main-action [label]="s.policyDetail.create" [disabledReason]="x.why.createVersion" /> }
      </div>
      @if (!session.can('records.administer') && !session.can('records.approve')) { <p class="ww-asof"><span class="ww-chip ww-chip--neutral">{{ s.common.readOnly }}</span></p> }
      <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><div><h2>{{ s.policyDetail.ruleTitle }}</h2><p>{{ s.policyDetail.ruleBody }}</p></div></div>
      @if (notice()) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ notice() }}</p></div> }
      <ww-state [error]="actionError()" what="change" [retryable]="true" (retry)="load()" />
      @if (floorBanner(); as fb) {
        <div class="ww-banner ww-banner--stale" role="status" data-testid="floor-banner"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span><div><p>{{ fb }}</p>
          @if (t.floorCitation) { <p class="ww-hint">{{ fp.floor }}: {{ floorLine(t) }}</p> }</div></div>
      }
      @if (current()?.anchorWarning) {
        <div class="ww-banner ww-banner--stale" role="status" data-testid="anchor-warning"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span><div><h2>{{ s.policyDetail.anchorWarningTitle }}</h2><p>{{ s.policyDetail.anchorWarningBody }}</p></div></div>
      }
      <div class="ww-card"><h2>{{ s.policyDetail.current }}</h2>
        <dl class="ww-kv">
          <dt>{{ s.policyDetail.recordType }}</dt><dd>{{ t.name }}</dd>
          <dt>{{ s.policyDetail.period }}</dt><dd data-testid="current-period">{{ period(current()) }}</dd>
          <dt>{{ s.policyDetail.trigger }}</dt><dd>{{ trigger(current()?.triggerEvent ?? t.triggerEvent) }}</dd>
          <dt>{{ s.policyDetail.anchor }}</dt><dd data-testid="current-anchor">{{ current() ? anchor(current()!) : s.rec.dash }}</dd>
          <dt>{{ s.policyDetail.basis }}</dt><dd>{{ current() ? basis(current()!.basis) : s.rec.dash }}</dd>
          <dt>{{ s.policyDetail.citation }}</dt><dd>{{ dash(current()?.sourceCitation) }}</dd>
          <dt>{{ s.policyDetail.version }}</dt><dd>{{ current() ? versionCurrent(current()!) : s.rec.dash }}</dd>
          <dt>{{ s.policyDetail.effective }}</dt><dd>{{ current() ? effective(current()!) : s.rec.dash }}</dd>
          <dt>{{ s.policyDetail.scope }}</dt><dd>{{ current() ? scopeLabel(current()!.scope) : s.rec.dash }}</dd>
          <dt>{{ s.policyDetail.approvedBy }}</dt><dd>{{ dash(current()?.approvedByName) }}</dd>
          @if (t.packCode) { <dt>{{ fp.pack }}</dt><dd><code>{{ t.packCode }}</code></dd> }
          @if (t.regulated) { <dt>{{ fp.regulated }}</dt><dd>{{ s.rec.yes }}</dd> }
          @if (floorLine(t); as fl) { <dt>{{ fp.floor }}</dt><dd data-testid="source-floor">{{ fl }}</dd> }
        </dl>
      </div>
      @if (t.packCode) {
        <section class="ww-card" data-testid="signature-level-panel">
          <h2>{{ lv.title }}</h2>
          <p class="ww-hint">{{ lv.intro }}</p>
          <p>{{ levelNowText(t) }}</p>
          @if (levelNotice()) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ levelNotice() }}</p></div> }
          @if (levelError(); as le) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ le }}</p></div> }
          @if (levels().length) {
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ lv.caption }}</caption>
              <thead><tr><th scope="col">{{ lv.level }}</th><th scope="col">{{ lv.effectiveFrom }}</th><th scope="col">{{ lv.reason }}</th><th scope="col">{{ lv.proposedBy }}</th>
                <th scope="col">{{ lv.approvedBy }}</th><th scope="col">{{ s.common.actions }}</th></tr></thead>
              <tbody>@for (l of levels(); track l.id) {
                <tr><td>{{ levelLabel(l.level) }}</td><td>{{ l.effectiveFrom }}</td><td>{{ l.reason ?? s.rec.dash }}</td><td>{{ l.proposedByName ?? s.rec.dash }}</td>
                  <td>@if (l.approvedAt) { {{ l.approvedByName ?? s.rec.dash }} } @else { <span class="ww-chip ww-chip--warning">{{ lv.waiting }}</span> }</td>
                  <td>@if (!l.approvedAt && session.can('records.approve')) {
                    @if (l.proposedBy === me()) { <button class="ww-btn ww-btn-sm" type="button" disabled [attr.aria-describedby]="'lv-why-' + l.id">{{ lv.approve }}</button><span class="ww-btn-why" [id]="'lv-why-' + l.id">{{ lv.approveWhy }}</span> }
                    @else { <button class="ww-btn ww-btn-sm ww-btn--primary" type="button" [disabled]="levelBusy()" (click)="approveLevel(t, l)">{{ lv.approve }}</button> }
                  }</td></tr>
              }</tbody></table></div>
          } @else { <p class="ww-muted">{{ lv.none }}</p> }
          @if (session.can('records.administer')) {
            <h3>{{ lv.formTitle }}</h3>
            <form data-ww-form="signature-level" class="ww-form" (ngSubmit)="saveLevel(t)" novalidate>
              <div class="ww-field" [class.is-invalid]="levelErr()['level']"><label for="lv-level">{{ lv.level }} <span class="ww-req">{{ s.common.required }}</span></label>
                <select class="ww-select" id="lv-level" name="lvLevel" [(ngModel)]="levelValue" [attr.aria-invalid]="levelErr()['level'] ? 'true' : null">
                  <option value="simple">{{ lv.simple }}</option><option value="part11">{{ lv.part11 }}</option></select>
                @if (levelErr()['level']) { <span class="ww-error">{{ levelErr()['level'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="levelErr()['effectiveFrom']"><label for="lv-from">{{ lv.effectiveFrom }} <span class="ww-req">{{ s.common.required }}</span></label>
                <input class="ww-input" id="lv-from" name="lvFrom" type="date" [(ngModel)]="levelFrom" [attr.aria-invalid]="levelErr()['effectiveFrom'] ? 'true' : null" />
                @if (levelErr()['effectiveFrom']) { <span class="ww-error">{{ levelErr()['effectiveFrom'] }}</span> }</div>
              <div class="ww-field"><label for="lv-reason">{{ lv.reason }} <span class="ww-req">{{ s.common.optional }}</span></label>
                <textarea class="ww-textarea" id="lv-reason" name="lvReason" rows="2" maxlength="1000" [(ngModel)]="levelReason"></textarea></div>
              @if (lowering(t)) { <p class="ww-hint" role="status">{{ lv.lowerNote }}</p> }
              <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="levelBusy()">{{ lowering(t) ? lv.propose : lv.save }}</button></div>
            </form>
          }
        </section>
      }
      <!-- Run 12 R6 (SAF-68 AC3, F913, S23): a holder of retention.acknowledge_floor records the acknowledgment of a shorter period ahead of the proposal -->
      @if (ackFloorSomeSites && t.floorValue) { <p class="ww-hint" role="note" data-testid="retention-ack-hint">{{ ackFloorHint }}</p> }
      @if (canAcknowledgeFloor && t.floorValue) {
        <div class="ww-card" data-testid="retention-holder-card"><h2>{{ f6.holderTitle }}</h2><p class="ww-hint">{{ f6.holderIntro }}</p>
          @if (holderNotice(); as hn) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ hn }}</p></div> }
          @if (holderFailure(); as hf) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ hf }}</p></div> }
          <form data-ww-form="retention-holder-ack" class="ww-form" (submit)="$event.preventDefault(); holderAcknowledge()" novalidate>
            <div class="ww-field" [class.is-invalid]="holderErr()['periodValue']"><label for="ha-pv">{{ f6.periodValue }} <span class="ww-req">{{ s.common.required }}</span></label>
              <input class="ww-input" id="ha-pv" name="haPeriod" type="number" min="1" step="1" [value]="haPeriod()" (input)="haPeriod.set($any($event.target).value)"
                [attr.aria-invalid]="holderErr()['periodValue'] ? 'true' : null" [attr.aria-describedby]="holderErr()['periodValue'] ? 'ha-pv-e' : null" />
              @if (holderErr()['periodValue']) { <span class="ww-error" id="ha-pv-e">{{ holderErr()['periodValue'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="holderErr()['periodUnit']"><label for="ha-pu">{{ f6.periodUnit }} <span class="ww-req">{{ s.common.required }}</span></label>
              <select class="ww-select" id="ha-pu" name="haUnit" (change)="haUnit.set($any($event.target).value)" [attr.aria-describedby]="holderErr()['periodUnit'] ? 'ha-pu-e' : null">
                <option value="year" [selected]="haUnit() === 'year'">{{ s.policyDetail.years }}</option><option value="month" [selected]="haUnit() === 'month'">{{ s.policyDetail.months }}</option>
                <option value="day" [selected]="haUnit() === 'day'">{{ s.policyDetail.days }}</option></select>
              @if (holderErr()['periodUnit']) { <span class="ww-error" id="ha-pu-e">{{ holderErr()['periodUnit'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="holderErr()['reason']"><label for="ha-reason">{{ f6.reason }} <span class="ww-req">{{ s.common.required }}</span></label>
              <textarea class="ww-textarea" id="ha-reason" name="haReason" rows="3" maxlength="1000" [value]="haReason()" (input)="haReason.set($any($event.target).value)"
                [attr.aria-invalid]="holderErr()['reason'] ? 'true' : null" [attr.aria-describedby]="'ha-reason-h' + (holderErr()['reason'] ? ' ha-reason-e' : '')"></textarea>
              <span class="ww-hint" id="ha-reason-h">{{ f6.reasonHint }}</span>
              @if (holderErr()['reason']) { <span class="ww-error" id="ha-reason-e">{{ holderErr()['reason'] }}</span> }</div>
            <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ f6.save }}</button></div>
          </form>
        </div>
      }
      @if (session.can('records.administer')) {
        <div class="ww-card"><h2>{{ s.policyDetail.formTitle }}</h2>
          @if (summary()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ summary() }}</h2><p>{{ s.rec.fixBelow }}</p></div></div> }
          <form data-ww-form="retention-propose" class="ww-form" (ngSubmit)="propose()" novalidate>
            <div class="ww-field" [class.is-invalid]="err()['periodValue']"><label for="pv">{{ s.policyDetail.periodValue }} <span class="ww-req">{{ s.common.required }}</span></label>
              <input class="ww-input" id="pv" name="pv" type="number" min="1" step="1" [(ngModel)]="periodValue" aria-describedby="pv-e" />
              @if (err()['periodValue']) { <span class="ww-error" id="pv-e">{{ err()['periodValue'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="err()['periodUnit']"><label for="pu">{{ s.policyDetail.periodUnit }} <span class="ww-req">{{ s.common.required }}</span></label>
              <select class="ww-select" id="pu" name="pu" [(ngModel)]="periodUnit"><option value="year">{{ s.policyDetail.years }}</option><option value="month">{{ s.policyDetail.months }}</option><option value="day">{{ s.policyDetail.days }}</option></select>
              @if (err()['periodUnit']) { <span class="ww-error">{{ err()['periodUnit'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="err()['basis']"><label for="bs">{{ s.policyDetail.basis }} <span class="ww-req">{{ s.common.required }}</span></label>
              <select class="ww-select" id="bs" name="bs" [(ngModel)]="basisValue"><option value="regulation">{{ s.rec.basisRegulation }}</option><option value="contract">{{ s.rec.basisContract }}</option><option value="company_policy">{{ s.rec.basisCompany }}</option></select>
              @if (err()['basis']) { <span class="ww-error">{{ err()['basis'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="err()['sourceCitation']"><label for="ct">{{ s.policyDetail.cite }} <span class="ww-req">{{ s.common.optional }}</span></label>
              <input class="ww-input" id="ct" name="ct" type="text" maxlength="500" [(ngModel)]="citation" aria-describedby="ct-h ct-e" />
              <span class="ww-hint" id="ct-h">{{ s.policyDetail.citeHint }}</span>
              @if (err()['sourceCitation']) { <span class="ww-error" id="ct-e">{{ err()['sourceCitation'] }}</span> }</div>
            <div class="ww-field"><label for="ak">{{ fp.anchor }}</label>
              <select class="ww-select" id="ak" name="ak" [(ngModel)]="anchorKind"><option value="own_event">{{ fp.anchorOwn }}</option>
                <option value="later_of">{{ fp.anchorLaterOf }}</option><option value="linked_record_event">{{ fp.anchorLinked }}</option></select></div>
            @if (anchorKind !== 'own_event') {
              <div class="ww-field" [class.is-invalid]="err()['anchorEvent']"><label for="ae">{{ fp.anchorEvent }} <span class="ww-req">{{ s.common.required }}</span></label>
                <select class="ww-select" id="ae" name="ae" [(ngModel)]="anchorEvent" [attr.aria-invalid]="err()['anchorEvent'] ? 'true' : null" [attr.aria-describedby]="err()['anchorEvent'] ? 'ae-e' : null">
                  <option value="">{{ fp.choose }}</option>@for (x of sources; track x) { <option [value]="x">{{ x }}</option> }</select>
                @if (err()['anchorEvent']) { <span class="ww-error" id="ae-e">{{ err()['anchorEvent'] }}</span> }</div>
            }
            @if (anchorKind === 'later_of') {
              <div class="ww-field" [class.is-invalid]="err()['anchorEventB']"><label for="ab">{{ fp.secondEvent }} <span class="ww-req">{{ s.common.required }}</span></label>
                <select class="ww-select" id="ab" name="ab" [(ngModel)]="anchorEventB" [attr.aria-invalid]="err()['anchorEventB'] ? 'true' : null" [attr.aria-describedby]="err()['anchorEventB'] ? 'ab-e' : null">
                  <option value="">{{ fp.choose }}</option>@for (x of sources; track x) { <option [value]="x">{{ x }}</option> }</select>
                @if (err()['anchorEventB']) { <span class="ww-error" id="ab-e">{{ err()['anchorEventB'] }}</span> }</div>
            }
            @if (anchorKind === 'linked_record_event') {
              <div class="ww-field" [class.is-invalid]="err()['anchorLinkRelation']"><label for="ar">{{ fp.linkRelation }} <span class="ww-req">{{ s.common.required }}</span></label>
                <select class="ww-select" id="ar" name="ar" [(ngModel)]="anchorLinkRelation" [attr.aria-invalid]="err()['anchorLinkRelation'] ? 'true' : null" [attr.aria-describedby]="err()['anchorLinkRelation'] ? 'ar-e' : null">
                  <option value="">{{ fp.choose }}</option>@for (x of relations; track x) { <option [value]="x">{{ x }}</option> }</select>
                @if (err()['anchorLinkRelation']) { <span class="ww-error" id="ar-e">{{ err()['anchorLinkRelation'] }}</span> }</div>
            }
            <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.policyDetail.create }}</button></div>
          </form>
          @if (floorRefusal(); as fr) {
            <div class="ww-card" data-testid="retention-ack-card">
              <h3>{{ fp.ackTitle }}</h3>
              <div class="ww-banner ww-banner--stale" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span><p>{{ fr }}</p></div>
              <p class="ww-hint">{{ fp.ackIntro }}</p>
              <form data-ww-form="retention-ack" class="ww-form" (ngSubmit)="acknowledge()" novalidate>
                <div class="ww-field" [class.is-invalid]="ackErr()"><label for="ack-reason">{{ fp.reason }} <span class="ww-req">{{ s.common.required }}</span></label>
                  <textarea class="ww-textarea" id="ack-reason" name="ackReason" rows="3" maxlength="1000" [(ngModel)]="ackReason" [attr.aria-invalid]="ackErr() ? 'true' : null"
                    [attr.aria-describedby]="ackErr() ? 'ack-reason-e' : null"></textarea>
                  @if (ackErr()) { <span class="ww-error" id="ack-reason-e">{{ ackErr() }}</span> }</div>
                <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="cancelAck()">{{ s.common.cancel }}</button>
                  <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ fp.save }}</button></div>
                <!-- Run 12 R6 (SAF-68 AC2, F913): a Safety pack type needs a holder's acknowledgment; the refusal is shown under the action, the reason kept -->
                @if (holderNeeded(); as hn) {
                  <div class="ww-banner ww-banner--error" role="alert" data-testid="retention-holder-needed"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
                    <div><h3>{{ f6.holderNeeded }}</h3><p>{{ hn }}</p></div></div>
                }
              </form>
            </div>
          }
        </div>
      }
      <div class="ww-card"><h2>{{ s.policyDetail.proposals }}</h2>
        @if (pending().length === 0) { <p class="ww-muted">{{ s.policyDetail.noProposals }}</p> }
        @else {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
            <caption class="ww-sr">{{ s.policyDetail.proposalsCaption }}</caption>
            <thead><tr><th wwSort="period" [state]="proposalSort" [label]="s.retention.period"></th><th wwSort="basis" [state]="proposalSort" [label]="s.retention.basis"></th>
              <th wwSort="citation" [state]="proposalSort" [label]="s.retention.citation"></th><th wwSort="proposedBy" [state]="proposalSort" [label]="s.policyDetail.proposedBy"></th>
              <th wwSort="proposedAt" [state]="proposalSort" [label]="s.policyDetail.proposedAt"></th><th scope="col">{{ s.common.actions }}</th></tr></thead>
            <tbody>@for (p of pendingSorted(); track p.id) {
              <tr><td>{{ period(p) }}</td><td>{{ basis(p.basis) }}</td><td>{{ dash(p.sourceCitation) }}</td><td>{{ p.proposedByName }}</td>
                <td><time [attr.datetime]="p.proposedAt" [title]="time(p.proposedAt)">{{ p.proposedAt | friendly }}</time></td>
                <td><div class="ww-rowact">
                  @if (session.can('records.approve')) {
                    @if (p.proposedBy === me()) { <button class="ww-btn ww-btn-sm" type="button" disabled aria-disabled="true" [attr.aria-describedby]="'why-' + p.id">{{ s.policyDetail.approve }}</button><span class="ww-btn-why" [id]="'why-' + p.id">{{ s.policyDetail.approveWhy }}</span> }
                    @else { <button class="ww-btn ww-btn-sm ww-btn--primary" type="button" (click)="approve(p)">{{ s.policyDetail.approve }}</button> }
                  }
                  @if (session.can('records.administer')) { <button class="ww-btn ww-btn-sm" type="button" (click)="withdraw(p)">{{ s.policyDetail.withdraw }}</button> }
                </div></td></tr>
            }</tbody>
          </table></div>
          <ww-list-foot [shown]="pending().length" [total]="pending().length" [noun]="x.noun.proposals" />
        }
      </div>
      <div class="ww-card"><h2>{{ s.policyDetail.versions }}</h2>
        @if (versions().length === 0) { <p class="ww-muted">{{ s.policyDetail.noVersions }} {{ s.rec.noPolicy }}</p> }
        @else {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
            <caption class="ww-sr">{{ s.policyDetail.versionsCaption }}</caption>
            <thead><tr><th wwSort="version" [state]="versionSort" [label]="s.retention.version"></th><th wwSort="scope" [state]="versionSort" [label]="s.retention.scope"></th>
              <th wwSort="period" [state]="versionSort" [label]="s.retention.period"></th><th wwSort="effective" [state]="versionSort" [label]="s.retention.effective"></th>
              <th wwSort="approvedBy" [state]="versionSort" [label]="s.retention.approvedBy"></th><th wwSort="status" [state]="versionSort" [label]="s.policyDetail.status"></th></tr></thead>
            <tbody>@for (v of versionsSorted(); track v.id) {
              <tr><td>{{ v.version }}</td><td>{{ scopeLabel(v.scope) }}</td><td>{{ period(v) }}</td><td>{{ effective(v) }}</td><td>{{ dash(v.approvedByName) }}</td>
                <td><ww-status-badge [label]="v.current ? s.policyDetail.statusCurrent : s.policyDetail.statusSuperseded" [tone]="v.current ? 'success' : 'neutral'" /></td></tr>
            }</tbody>
          </table></div>
          <ww-list-foot [shown]="versions().length" [total]="versions().length" [noun]="x.noun.versions" [showZone]="false" />
        }
      </div>
      <p><a class="ww-btn" routerLink="/records/status" [queryParams]="{ recordType: t.code }">{{ s.policyDetail.viewStamps }}</a></p>
    } @else {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ s.common.loading }}</div>
    }
  `,
})
export class PolicyDetailPage implements OnInit {
  readonly s = en;
  readonly x = rx;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly dialog = inject(MatDialog);
  private readonly saved = inject(Saved);
  readonly type = signal<RecordTypeView | null>(null);
  readonly versions = signal<PolicyView[]>([]);
  readonly proposals = signal<PolicyProposal[]>([]);
  readonly error = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly notice = signal<string | null>(null);
  readonly err = signal<Record<string, string>>({});
  readonly summary = signal<string | null>(null);
  readonly busy = signal(false);
  periodValue: number | null = null;
  periodUnit = 'year';
  basisValue = 'company_policy';
  citation = '';
  private id = '';
  // Run 9 R2 (PEN-14 to PEN-16): the signature level panel, the floor acknowledgment and the anchor fields
  readonly fp = pk.floor;
  readonly lv = pk.levels;
  readonly sources = ANCHOR_SOURCES;
  readonly relations = LINK_RELATIONS;
  private readonly dirty = inject(DirtyTracker);
  anchorKind = 'own_event';
  anchorEvent = '';
  anchorEventB = '';
  anchorLinkRelation = '';
  readonly floorRefusal = signal<string | null>(null);
  // Run 12 R6 (SAF-68 AC2, AC3; F913, F923): the holder rule of the Safety pack types
  readonly f6 = s6.floor;
  /**
   * Run 12 Gate 4 (F1133): a retention acknowledgment is organization-level, so the holder form is offered only when the verb is held on ALL
   * sites - the server's rule (RetentionService.HoldsAcknowledgeFloorAsync, F1061, F1070) that otherwise answers 403 retention_acknowledge_forbidden.
   */
  readonly canAcknowledgeFloor = this.session.canOnAllSites('retention.acknowledge_floor');
  /** Run 13 R5 FX13-4-AC9: a holder on some sites only sees why the acknowledgment is not offered. */
  readonly ackFloorSomeSites = !this.canAcknowledgeFloor && this.session.can('retention.acknowledge_floor');
  readonly ackFloorHint = r5.ackFloorHint;
  /** The 409 retention_acknowledgment_required of a proposal sent with a reason by a person without the verb (the server's sentence). */
  readonly holderNeeded = signal<string | null>(null);
  readonly haPeriod = signal('');
  readonly haUnit = signal('year');
  readonly haReason = signal('');
  readonly holderErr = signal<Record<string, string>>({});
  readonly holderNotice = signal<string | null>(null);
  readonly holderFailure = signal<string | null>(null);
  ackReason = '';
  readonly ackErr = signal<string | null>(null);
  private pendingBody: Record<string, unknown> | null = null;
  readonly levels = signal<SignatureLevelRow[]>([]);
  readonly levelErr = signal<Record<string, string>>({});
  readonly levelBusy = signal(false);
  readonly levelNotice = signal<string | null>(null);
  readonly levelError = signal<string | null>(null);
  levelValue = 'simple';
  levelFrom = '';
  levelReason = '';
  readonly floorBanner = computed(() => {
    const t = this.type();
    if (!t) return null;
    if (t.floorBanner) return t.floorBanner;
    const a = t.acknowledgment;
    return a ? fmt(pk.floor.banner, { name: a.byName ?? '', date: dateIn(a.at, this.session.me()?.organization.defaultTimeZone) }) : null;
  });
  floorLine = (t: RecordTypeView): string | null => {
    const f = floorText(t);
    return f ? (t.floorCitation ? fmt(pk.floor.floorValue, { period: f, citation: t.floorCitation }) : f) : null;
  };
  levelLabel = levelText;
  levelNowText = (t: RecordTypeView) => fmt(pk.levels.now, { level: levelText(typeLevel(t) ?? 'simple') });
  /** Lowering (a less strict level than today's) is only proposed: another administrator approves it (PEN-14-AC3). */
  lowering = (t: RecordTypeView) => (this.levelValue === 'part11' ? 1 : 0) < ((typeLevel(t) ?? 'simple') === 'part11' ? 1 : 0);

  readonly current = computed(() => this.versions().find((v) => v.current) ?? null);
  readonly pending = computed(() => this.proposals().filter((p) => p.recordTypeId === this.id && p.status === 'pending'));
  /** Both tables load whole and sort in the browser (rule 9.3): versions newest effective date first, proposals newest first. */
  readonly versionSort = new SortState('effective', 'desc');
  readonly proposalSort = new SortState('proposedAt', 'desc');
  readonly versionsSorted = computed(() => this.versionSort.apply(this.versions(), {
    version: (v) => v.version, scope: (v) => scopeText(v.scope), period: (v) => periodDays(v), effective: (v) => v.effectiveFrom, approvedBy: (v) => v.approvedByName,
    status: (v) => (v.current ? en.policyDetail.statusCurrent : en.policyDetail.statusSuperseded),
  }));
  readonly pendingSorted = computed(() => this.proposalSort.apply(this.pending(), {
    period: (p) => periodDays(p), basis: (p) => basisText(p.basis), citation: (p) => p.sourceCitation, proposedBy: (p) => p.proposedByName, proposedAt: (p) => p.proposedAt,
  }));
  readonly title = computed(() => fmt(en.policyDetail.title, { name: this.type()?.name ?? '' }));
  readonly me = computed(() => this.session.me()?.user.id);
  period = periodText;
  basis = basisText;
  scopeLabel = scopeText;
  trigger = triggerText;
  effective = effectiveText;
  dash = orDash;
  time = (v: string) => when(v);
  versionCurrent = (p: PolicyView) => fmt(en.policyDetail.versionCurrent, { v: p.version });
  /** PEN-16: the policy anchor in words; own_event (or absent) is the record's own trigger event. */
  anchor = (p: PolicyView): string =>
    p.anchorKind === 'later_of' ? fmt(en.policyDetail.anchorLaterOf, { event: p.anchorEvent ?? '' })
      : p.anchorKind === 'linked_record_event' ? fmt(en.policyDetail.anchorLinked, { event: p.anchorEvent ?? '' })
        : en.policyDetail.anchorOwn;

  ngOnInit(): void {
    this.id = this.route.snapshot.paramMap.get('id') ?? '';
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const [types, versions, proposals] = await Promise.all([
        this.api.get<RecordTypeView[]>('/records/record-types'),
        this.api.get<PolicyView[]>('/records/policies', { recordTypeId: this.id }),
        this.api.get<PolicyProposal[]>('/records/proposals'),
      ]);
      const t = types.find((x) => x.id === this.id);
      if (!t) {
        this.error.set(new ApiError(404, null, null));
        return;
      }
      const first = !this.type();
      this.type.set(t);
      this.versions.set(versions);
      this.proposals.set(proposals);
      if (first) this.levelValue = typeLevel(t) ?? 'simple';
      if (t.packCode) await this.loadLevels(t);
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }

  private async loadLevels(t: RecordTypeView): Promise<void> {
    try {
      this.levels.set(itemsOf<SignatureLevelRow>(await this.api.get<unknown>(`/records/record-types/${encodeURIComponent(t.code)}/signature-levels`)));
    } catch (e) {
      this.levelError.set(messageOf(e, pk.levels.what));
    }
  }

  async saveLevel(t: RecordTypeView): Promise<void> {
    const e: Record<string, string> = {};
    if (!this.levelValue) e['level'] = pk.levels.levelRequired;
    if (!this.levelFrom) e['effectiveFrom'] = pk.levels.dateRequired;
    this.levelErr.set(e);
    if (Object.keys(e).length || this.levelBusy()) return;
    const lowering = this.lowering(t);
    this.levelBusy.set(true);
    this.levelError.set(null);
    this.levelNotice.set(null);
    try {
      await this.api.post(`/records/record-types/${encodeURIComponent(t.code)}/signature-levels`, { level: this.levelValue, effectiveFrom: this.levelFrom, reason: this.levelReason.trim() || null });
      this.dirty.clear('signature-level');
      this.levelNotice.set(lowering ? pk.levels.proposed : pk.levels.saved);
      this.levelFrom = '';
      this.levelReason = '';
      await this.load();
    } catch (x) {
      const ex = x as ApiError;
      if (ex.kind === 'validation' && Object.keys(ex.fieldErrors()).length) this.levelErr.set(ex.fieldErrors());
      this.levelError.set(messageOf(x, en.rec.fixBelow));
    } finally {
      this.levelBusy.set(false);
    }
  }

  async approveLevel(t: RecordTypeView, l: SignatureLevelRow): Promise<void> {
    if (this.levelBusy()) return;
    this.levelBusy.set(true);
    this.levelError.set(null);
    this.levelNotice.set(null);
    try {
      await this.api.post(`/records/record-types/${encodeURIComponent(t.code)}/signature-levels/${l.id}/approve`);
      this.levelNotice.set(pk.levels.approved);
      await this.load();
    } catch (x) {
      this.levelError.set(messageOf(x, en.rec.fixBelow));
    } finally {
      this.levelBusy.set(false);
    }
  }

  /** PEN-15: the refused shorter period is sent again with the acknowledgment reason (10 to 1000 characters). */
  async acknowledge(): Promise<void> {
    const reason = this.ackReason.trim();
    this.ackErr.set(reason.length < 10 ? pk.floor.reasonShort : reason.length > 1000 ? pk.floor.reasonLong : null);
    if (this.ackErr() || !this.pendingBody || this.busy()) return;
    this.busy.set(true);
    this.actionError.set(null);
    try {
      this.holderNeeded.set(null);
      await this.api.post('/records/proposals', { ...this.pendingBody, acknowledgment: { reason } });
      this.afterProposal();
    } catch (x) {
      const ex = x as ApiError;
      if (refusal(x).code === 'retention_below_floor') this.floorRefusal.set(refusal(x).detail ?? ex.message);
      // Run 12 R6 (SAF-68 AC2, F913): a holder must acknowledge first; nothing was written and the person's reason stays in the form
      else if (refusal(x).code === 'retention_acknowledgment_required') this.holderNeeded.set(refusal(x).detail ?? ex.message);
      else if (ex.kind === 'validation' && ex.fieldErrors()['acknowledgment.reason']) this.ackErr.set(ex.fieldErrors()['acknowledgment.reason']);
      else this.actionError.set(ex);
    } finally {
      this.busy.set(false);
    }
  }

  /**
   * Run 12 R6 (SAF-68 AC3, F913): POST /records/retention/acknowledgments {recordTypeId, periodValue, periodUnit, reason} by a holder of
   * retention.acknowledge_floor. Field errors under their fields (422), the server's sentence for 403 retention_acknowledge_forbidden or a
   * second pending acknowledgment (409); the entries stay on any refusal.
   */
  async holderAcknowledge(): Promise<void> {
    const e: Record<string, string> = {};
    const v = Number(this.haPeriod());
    const reason = this.haReason().trim();
    if (!Number.isInteger(v) || v <= 0) e['periodValue'] = s6.floor.periodRequired;
    if (reason.length < 10 || reason.length > 1000) e['reason'] = s6.floor.reasonLength;
    this.holderErr.set(e);
    if (Object.keys(e).length || this.busy()) return;
    this.busy.set(true);
    this.holderNotice.set(null);
    this.holderFailure.set(null);
    try {
      await this.api.post('/records/retention/acknowledgments', { recordTypeId: this.id, periodValue: v, periodUnit: this.haUnit(), reason });
      this.dirty.clear('retention-holder-ack');
      this.haPeriod.set('');
      this.haReason.set('');
      this.holderNotice.set(s6.floor.saved);
      void this.load();
    } catch (x) {
      const ex = x as ApiError;
      if (ex.kind === 'validation' && Object.keys(ex.fieldErrors()).length) this.holderErr.set(ex.fieldErrors());
      this.holderFailure.set(messageOf(x, pk.floor.reasonShort));
    } finally {
      this.busy.set(false);
    }
  }

  cancelAck(): void {
    this.dirty.clear('retention-ack');
    this.holderNeeded.set(null);
    this.floorRefusal.set(null);
    this.ackErr.set(null);
    this.ackReason = '';
    this.pendingBody = null;
  }

  private afterProposal(): void {
    this.dirty.clear('retention-ack');
    this.dirty.clear('retention-propose');
    this.saved.saved(en.policyDetail.proposed);
    this.floorRefusal.set(null);
    this.ackReason = '';
    this.ackErr.set(null);
    this.pendingBody = null;
    this.periodValue = null;
    this.citation = '';
    this.anchorKind = 'own_event';
    this.anchorEvent = '';
    this.anchorEventB = '';
    this.anchorLinkRelation = '';
    void this.load();
  }

  focusForm(ev: Event): void {
    ev.preventDefault();
    document.getElementById('pv')?.focus();
  }

  async propose(): Promise<void> {
    const e: Record<string, string> = {};
    const v = Number(this.periodValue);
    if (!Number.isInteger(v) || v <= 0) e['periodValue'] = en.policyDetail.periodRequired;
    if (this.basisValue === 'regulation' && !this.citation.trim()) e['sourceCitation'] = en.policyDetail.citeRequired;
    // Run 9 R2 (PEN-16): an anchor other than the record's own event names its event; later_of a second one; a linked event its relation
    if (this.anchorKind !== 'own_event' && !this.anchorEvent) e['anchorEvent'] = pk.floor.anchorEventRequired;
    if (this.anchorKind === 'later_of' && !this.anchorEventB) e['anchorEventB'] = pk.floor.secondEventRequired;
    if (this.anchorKind === 'linked_record_event' && !this.anchorLinkRelation) e['anchorLinkRelation'] = pk.floor.relationRequired;
    this.err.set(e);
    this.summary.set(Object.keys(e).length ? fmt(en.rec.fieldsNeedAttention, { count: Object.keys(e).length }) : null);
    if (Object.keys(e).length) return;
    const body: Record<string, unknown> = { recordTypeId: this.id, periodValue: v, periodUnit: this.periodUnit, basis: this.basisValue, sourceCitation: this.citation.trim() || null };
    if (this.anchorKind !== 'own_event') {
      body['anchorKind'] = this.anchorKind;
      body['anchorEvent'] = this.anchorEvent;
      if (this.anchorKind === 'later_of') body['anchorEventB'] = this.anchorEventB;
      if (this.anchorKind === 'linked_record_event') body['anchorLinkRelation'] = this.anchorLinkRelation;
    }
    this.busy.set(true);
    this.actionError.set(null);
    this.notice.set(null);
    this.floorRefusal.set(null);
    try {
      await this.api.post('/records/proposals', body);
      this.afterProposal();
    } catch (x) {
      const ex = x as ApiError;
      const r = refusal(x);
      if (r.code === 'retention_below_floor') {
        // PEN-15-AC1: shorter than the source floor; the same proposal is sent again with an acknowledgment reason
        this.pendingBody = body;
        this.ackReason = '';
        this.ackErr.set(null);
        this.floorRefusal.set(r.detail ?? ex.message);
        setTimeout(() => document.getElementById('ack-reason')?.focus());
      } else if (ex.kind === 'validation' && Object.keys(ex.fieldErrors()).length) {
        this.err.set(ex.fieldErrors());
        this.summary.set(fmt(en.rec.fieldsNeedAttention, { count: Object.keys(ex.fieldErrors()).length }));
      } else this.actionError.set(ex);
    } finally {
      this.busy.set(false);
    }
  }

  async approve(p: PolicyProposal): Promise<void> {
    const ok = await this.confirm({ title: fmt(en.policyDetail.approveTitle, { name: p.recordTypeName }), body: en.policyDetail.approveBody, records: [`${p.recordTypeName}: ${periodText(p)}`], confirmLabel: en.policyDetail.approve });
    if (ok) await this.act(() => this.api.post(`/records/proposals/${p.id}/approve`), en.policyDetail.approved);
  }

  async withdraw(p: PolicyProposal): Promise<void> {
    const reason = await this.confirm({ title: en.policyDetail.withdrawTitle, body: en.policyDetail.withdrawBody, records: [`${p.recordTypeName}: ${periodText(p)}`], confirmLabel: en.policyDetail.withdraw, reasonLabel: en.common.reason });
    if (typeof reason === 'string') await this.act(() => this.api.post(`/records/proposals/${p.id}/withdraw`, { reason }), en.policyDetail.withdrawn);
  }

  private confirm(data: ConfirmData): Promise<string | boolean | undefined> {
    return firstValueFrom(this.dialog.open(ConfirmDialog, { data, width: '520px' }).afterClosed());
  }

  /** A form save (the new-version proposal) is confirmed by the toast (rule 9.10); approve and withdraw keep their banner. */
  private async act(call: () => Promise<unknown>, notice: string, formSave = false): Promise<void> {
    this.actionError.set(null);
    this.notice.set(null);
    try {
      await call();
      if (formSave) this.saved.saved(notice);
      else this.notice.set(notice);
      await this.load();
    } catch (x) {
      const ex = x as ApiError;
      if (ex.kind === 'validation') {
        this.err.set(ex.fieldErrors());
        this.summary.set(fmt(en.rec.fieldsNeedAttention, { count: Object.keys(ex.fieldErrors()).length || 1 }));
      } else this.actionError.set(ex);
    }
  }
}

/** scr-aud-stamp-list (SCR-AUD-007): retain-until and status per governed record, server-side paged and sorted (UX1 contract E). */
@Component({
  selector: 'ww-stamp-list',
  imports: [FormsModule, RouterLink, StateBanner, Pager, MainAction, SortHeader, StatusBadge, ListFoot, EmptyState, FilterChips, SavedFilters, FriendlyPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/records/retention">{{ s.recNav.records }}</a></li><li aria-current="page">{{ s.stamps.crumb }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ s.stamps.title }}</h1><p class="ww-sub">{{ s.stamps.intro }}</p></div>
      @if (!canHold()) { <ww-main-action [label]="s.stamps.placeHold" [disabledReason]="r.why.placeHold" /> }
      @else if (selected().size === 1) { <div class="ww-mainaction"><a class="ww-btn ww-btn--primary" routerLink="/records/holds/new" [queryParams]="{ scopeKind: 'record', recordId: firstSelected() }">{{ s.stamps.placeHold }}</a></div> }
      @else { <ww-main-action [label]="s.stamps.placeHold" [disabledReason]="s.stamps.placeHoldWhy" /> }
    </div>
    @if (!canHold()) { <p class="ww-asof"><span class="ww-chip ww-chip--neutral">{{ s.common.readOnly }}</span></p> }
    <div class="ww-tabs" role="navigation" [attr.aria-label]="s.stamps.title">
      <a routerLink="/records/status" [attr.aria-current]="tab() === 'stamps' ? 'page' : null">{{ pa.tabStamps }}</a>
      <a routerLink="/records/status" [queryParams]="{ tab: 'anchors' }" [attr.aria-current]="tab() === 'anchors' ? 'page' : null">{{ pa.tab }}</a>
    </div>
    @if (tab() === 'anchors') {
      <p class="ww-sub">{{ pa.intro }}</p>
      <ww-state [error]="pendingError()" [what]="pa.what" (retry)="loadPending()" />
      @if (pending(); as list) {
        @if (list.length === 0) { <ww-empty-state [title]="pa.empty" [body]="pa.intro" /> }
        @else {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ pa.caption }}</caption>
            <thead><tr><th scope="col">{{ pa.record }}</th><th scope="col">{{ pa.type }}</th><th scope="col">{{ pa.missing }}</th></tr></thead>
            <tbody>@for (x of list; track x.recordId) {
              <tr><td><a class="ww-rec" [routerLink]="['/records/pack', x.recordTypeCode, x.recordId]">{{ x.title ?? x.recordTitle ?? x.recordId }}</a></td><td>{{ x.recordTypeName }}</td>
                <td><code>{{ x.missingAnchor }}</code></td></tr>
            }</tbody></table></div>
          <ww-list-foot [shown]="list.length" [total]="list.length" [noun]="r.noun.stamps" [showZone]="false" />
        }
      } @else if (!pendingError()) { <div class="ww-loading" role="status">{{ s.common.loading }}</div> }
    } @else {
    <form class="ww-filters" role="search" [attr.aria-label]="s.stamps.filterLabel" (ngSubmit)="apply()">
      <div class="ww-field"><label for="rt">{{ s.stamps.recordType }} <span class="ww-req">{{ s.common.optional }}</span></label>
        <select class="ww-select" id="rt" name="rt" [(ngModel)]="recordType"><option value="">{{ s.common.any }}</option>
          @for (t of types(); track t.id) { <option [value]="t.code">{{ t.name }}</option> }</select></div>
      <div class="ww-field"><label for="st">{{ s.stamps.status }} <span class="ww-req">{{ s.common.optional }}</span></label>
        <select class="ww-select" id="st" name="st" [(ngModel)]="status"><option value="">{{ s.common.any }}</option>
          @for (k of statuses; track k) { <option [value]="k">{{ statusLabel(k) }}</option> }</select></div>
      <div class="ww-field"><label for="r1">{{ s.stamps.from }} <span class="ww-req">{{ s.common.optional }}</span></label><input class="ww-input" id="r1" name="r1" type="date" [(ngModel)]="from" /></div>
      <div class="ww-field"><label for="r2">{{ s.stamps.to }} <span class="ww-req">{{ s.common.optional }}</span></label><input class="ww-input" id="r2" name="r2" type="date" [(ngModel)]="to" /></div>
      <button class="ww-btn" type="submit">{{ s.common.apply }}</button>
      <ww-saved-filters listId="retention-status" [current]="applied()" (apply)="applySaved($event)" />
    </form>
    <ww-filter-chips [chips]="chips()" (remove)="clearOne($event)" (clearAll)="clear()" />
    <ww-state [error]="error()" [what]="s.stamps.what" [whatData]="s.stamps.whatData" [unavailableTitle]="s.stamps.unavailableTitle" [unavailableBody]="s.stamps.unavailableBody" (retry)="load()" />
    @if (loading()) {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ s.common.loading }}</div>
    } @else if (page(); as p) {
      @if (p.total === 0 && !filtered()) {
        <ww-empty-state [title]="s.stamps.empty" [body]="s.stamps.emptyBody"><a class="ww-btn" routerLink="/records/retention">{{ s.stamps.viewPolicies }}</a></ww-empty-state>
      } @else if (p.total === 0) {
        <ww-empty-state [title]="s.stamps.noResults" [body]="s.audit.noResultsBody"><button type="button" class="ww-btn" (click)="clear()">{{ s.common.clear }}</button></ww-empty-state>
      } @else {
        @if (heldCount() > 0) {
          <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span>
            <div><h2>{{ s.stamps.holdTitle }}</h2><p>{{ heldText() }} <a class="ww-rec" routerLink="/records/holds">{{ s.stamps.openHolds }}</a></p></div></div>
        }
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ s.stamps.caption }}</caption>
          <thead><tr>@if (canHold()) { <th scope="col"><span class="ww-sr">{{ s.stamps.select }}</span></th> }
            <th wwSort="recordTypeName" [state]="sort" [label]="s.stamps.recordType" (sorted)="resort()"></th><th scope="col">{{ s.stamps.record }}</th>
            <th wwSort="triggerOccurredAt" [state]="sort" [label]="s.stamps.trigger" (sorted)="resort()"></th><th wwSort="retainUntil" [state]="sort" [label]="s.stamps.retainUntil" (sorted)="resort()"></th>
            <th scope="col">{{ s.stamps.policyVersion }}</th><th wwSort="status" [state]="sort" [label]="s.stamps.status" (sorted)="resort()"></th>
            <th wwSort="stampedAt" [state]="sort" [label]="s.stamps.stampedAt" (sorted)="resort()"></th></tr></thead>
          <tbody>@for (x of p.items; track x.id) {
            <tr>@if (canHold()) { <td><input type="checkbox" [attr.aria-label]="selectLabel(x)" [checked]="selected().has(x.recordId)" (change)="toggle(x.recordId)" /></td> }
              <td>{{ x.recordTypeName }}</td><td><code>{{ x.recordId }}</code></td>
              <td><time [attr.datetime]="x.triggerOccurredAt" [title]="time(x.triggerOccurredAt)">{{ x.triggerOccurredAt | friendly }}</time></td><td>{{ d(x.retainUntil) }}</td><td>{{ x.policyVersion }}</td>
              <td><ww-status-badge [label]="statusLabel(x.status)" [tone]="tone(x.status)" /></td>
              <td><time [attr.datetime]="x.stampedAt" [title]="time(x.stampedAt)">{{ x.stampedAt | friendly }}</time></td></tr>
          }</tbody>
        </table></div>
        <ww-list-foot [shown]="p.items.length" [total]="p.total" [noun]="r.noun.stamps" [filtered]="filtered()"><ww-pager [total]="p.total" [size]="size" [page]="pageNo()" (pageChange)="go($event)" /></ww-list-foot>
        <p class="ww-hint">{{ hint() }}</p>
      }
    }
    }
  `,
})
export class StampListPage implements OnInit {
  readonly s = en;
  readonly r = rx;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  readonly statuses = ['running', 'eligible_kept', 'held', 'purged'];
  readonly size = 25;
  readonly types = signal<RecordTypeView[]>([]);
  readonly page = signal<Page<StampView> | null>(null);
  readonly loading = signal(true);
  readonly error = signal<ApiError | null>(null);
  readonly pageNo = signal(1);
  readonly selected = signal(new Set<string>());
  /** Sorted on the server (sort keys of GET /records/stamps); retain-until ascending is the Run 1 default order. */
  readonly sort = new SortState('retainUntil', 'asc');
  readonly appliedF = signal({ recordType: '', status: '', from: '', to: '' });
  recordType = '';
  status = '';
  from = '';
  to = '';

  readonly canHold = computed(() => this.session.can('records.administer'));
  readonly heldCount = computed(() => (this.page()?.items ?? []).filter((x) => x.status === 'held').length);
  readonly heldText = computed(() => fmt(en.stamps.holdBody, { count: this.heldCount() }));
  readonly hint = computed(() => fmt(en.stamps.hint, { org: this.session.me()?.organization.name }));
  readonly firstSelected = computed(() => [...this.selected()][0]);
  readonly chips = computed<FilterChip[]>(() => {
    const a = this.appliedF();
    const out: FilterChip[] = [];
    const add = (key: string, name: string, value: string) => { if (value) out.push({ key, label: fmt(en.audit.filterChip, { name, value }) }); };
    add('recordType', en.stamps.recordType, a.recordType ? (this.types().find((t) => t.code === a.recordType)?.name ?? a.recordType) : '');
    add('status', en.stamps.status, a.status ? this.statusLabel(a.status) : '');
    add('from', en.stamps.from, a.from);
    add('to', en.stamps.to, a.to);
    return out;
  });
  readonly filtered = computed(() => this.chips().length > 0);
  readonly applied = computed(() => Object.fromEntries(Object.entries(this.appliedF()).filter(([, v]) => !!v)) as Record<string, string>);
  statusLabel = (k: string) => (en.stamps as unknown as Record<string, string>)[k] ?? k;
  tone = (k: string): Tone => ({ running: 'info', eligible_kept: 'neutral', held: 'warning', purged: 'danger' } as Record<string, Tone>)[k] ?? 'neutral';
  time = (v: string) => when(v);
  d = day;
  selectLabel = (x: StampView) => fmt(en.stamps.selectRecord, { id: x.recordId });

  // Run 9 R2 (PEN-16-AC6): the Pending anchors tab (records with a non-own anchor that has not happened yet: no stamp, kept)
  readonly pa = pk.pending;
  readonly tab = signal<'stamps' | 'anchors'>('stamps');
  readonly pending = signal<PendingAnchorRow[] | null>(null);
  readonly pendingError = signal<ApiError | null>(null);

  async loadPending(): Promise<void> {
    this.pendingError.set(null);
    try {
      this.pending.set(itemsOf<PendingAnchorRow>(await this.api.get<unknown>('/records/retention/pending-anchors')));
    } catch (e) {
      this.pendingError.set(e as ApiError);
    }
  }

  async ngOnInit(): Promise<void> {
    this.recordType = this.route.snapshot.queryParamMap.get('recordType') ?? '';
    this.appliedF.set({ recordType: this.recordType, status: '', from: '', to: '' });
    this.route.queryParamMap.subscribe((q) => {
      const t = q.get('tab') === 'anchors' ? 'anchors' : 'stamps';
      this.tab.set(t);
      if (t === 'anchors' && this.pending() === null) void this.loadPending();
    });
    void this.load();
    try {
      this.types.set(await this.api.get<RecordTypeView[]>('/records/record-types'));
    } catch {
      // the filter falls back to "Any"; the list itself reports its own state
    }
  }

  apply(): void {
    this.appliedF.set({ recordType: this.recordType, status: this.status, from: this.from, to: this.to });
    this.pageNo.set(1);
    void this.load();
  }

  clear(): void {
    this.recordType = '';
    this.status = '';
    this.from = '';
    this.to = '';
    this.apply();
  }

  clearOne(key: string): void {
    if (key === 'recordType') this.recordType = '';
    if (key === 'status') this.status = '';
    if (key === 'from') this.from = '';
    if (key === 'to') this.to = '';
    this.apply();
  }

  applySaved(v: Record<string, string>): void {
    this.recordType = v['recordType'] ?? '';
    this.status = v['status'] ?? '';
    this.from = v['from'] ?? '';
    this.to = v['to'] ?? '';
    this.apply();
  }

  /** A new sort starts again at page 1; the server keeps the order across pages. */
  resort(): void {
    this.pageNo.set(1);
    void this.load();
  }

  go(n: number): void {
    this.pageNo.set(n);
    void this.load();
  }

  toggle(id: string): void {
    const next = new Set(this.selected());
    if (next.has(id)) next.delete(id);
    else next.add(id);
    this.selected.set(next);
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      this.page.set(await this.api.get<Page<StampView>>('/records/stamps', { ...this.appliedF(), ...this.sort.query(), page: this.pageNo(), pageSize: this.size }));
    } catch (e) {
      this.error.set(e as ApiError);
      this.page.set(null);
    } finally {
      this.loading.set(false);
    }
  }
}
