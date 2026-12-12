import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { MatDialog } from '@angular/material/dialog';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { en, fmt } from '../../core/i18n';
import { idn } from '../../core/strings/identity';
import { StateBanner } from '../../shell/ui';
import { SortHeader, SortState } from '../../shell/table/sort';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { FilterChip, FilterChips } from '../../shell/table/filter-chips';
import { SavedFilters } from '../../shell/table/saved-filters';
import { MainAction } from '../../shell/table/main-action';
import { Saved } from '../../shell/feedback';
import { day, when } from '../records/common';
import { ErrorSummary, IdnChip, confirmWith } from './common';
import { Delegation, DelegationOptions, areaLabel, focusSoon, todayIn } from './models';

/** Whether the signed-in person can delegate at all: they hold an approve right, or may delegate for others. */
function mayDelegate(session: Session, options: DelegationOptions | null): boolean {
  return !!options?.canDelegateForOthers || [...session.permissions()].some((p) => p.endsWith('.approve'));
}

function scopeText(d: Delegation, siteName: (id: string) => string): string {
  const areas = d.scope.areas.map((a) => fmt(idn.del.areaApprovals, { area: areaLabel(a) })).join(', ');
  const sites = d.scope.allSites ? idn.del.allSites : d.scope.siteIds.map(siteName).join(', ');
  return `${areas} (${sites})`;
}

/** scr-idn-delegation-list (PLT-17): the person's own given and received delegations; all for delegations.view holders. */
@Component({
  selector: 'ww-delegation-list',
  imports: [FormsModule, RouterLink, StateBanner, IdnChip, SortHeader, ListFoot, EmptyState, FilterChips, SavedFilters, MainAction],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ s.nav.admin }}</li><li aria-current="page">{{ t.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ t.title }}</h1><p class="ww-sub">{{ t.intro }}</p></div>
      <ww-main-action [label]="t.add" link="/admin/delegations/new" [disabledReason]="canAdd() ? '' : u.delReadOnly" />
    </div>
    @if (!canAdd()) { <p><span class="ww-chip ww-chip--neutral">{{ t.readOnly }}</span></p> }
    <p class="ww-hint">{{ t.rule }}</p>
    <form class="ww-filters" role="search" [attr.aria-label]="t.filterLabel" (ngSubmit)="apply()">
      <div class="ww-field ww-search"><label for="dl-q">{{ s.common.search }} <span class="ww-req">{{ s.common.optional }}</span></label>
        <input id="dl-q" name="q" class="ww-input" type="search" [(ngModel)]="search" /></div>
      <div class="ww-field"><label for="dl-st">{{ t.statusFilter }} <span class="ww-req">{{ s.common.optional }}</span></label>
        <select id="dl-st" name="st" class="ww-select" [(ngModel)]="status">
          <option value="">{{ s.common.any }}</option>
          @for (k of statusKeys; track k) { <option [value]="k">{{ t.statuses[k] }}</option> }
        </select></div>
      <div class="ww-field"><label for="dl-who">{{ t.delegatorFilter }} <span class="ww-req">{{ s.common.optional }}</span></label>
        <select id="dl-who" name="who" class="ww-select" [(ngModel)]="delegator">
          <option value="">{{ s.common.any }}</option>
          @for (p of delegators(); track p.id) { <option [value]="p.id">{{ p.name }}</option> }
        </select></div>
      <button type="submit" class="ww-btn">{{ s.common.apply }}</button>
      <ww-saved-filters listId="delegations" [current]="applied()" (apply)="applySaved($event)" />
    </form>
    <ww-filter-chips [chips]="chips()" (remove)="removeChip($event)" (clearAll)="clear()" />
    <ww-state [error]="error()" [what]="t.what" [whatData]="t.whatData" (retry)="load()" />
    <ww-state [error]="actionError()" what="change" [retryable]="false" />
    @if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ t.loading }}</div></div>
    } @else if (!error()) {
      @if (all().length === 0 && !filtered()) {
        <ww-empty-state [title]="t.empty" [body]="t.emptyBody">
          @if (canAdd()) { <a class="ww-btn ww-btn--primary" routerLink="/admin/delegations/new">{{ t.add }}</a> }</ww-empty-state>
      } @else if (visible().length === 0) {
        <ww-empty-state [title]="t.noResults" [body]="t.noResultsBody"><button type="button" class="ww-btn" (click)="clear()">{{ s.common.clear }}</button></ww-empty-state>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ t.title }}</caption>
          <thead><tr><th wwSort="delegator" [state]="sort" [label]="t.delegator"></th><th wwSort="delegate" [state]="sort" [label]="t.delegate"></th><th wwSort="period" [state]="sort" [label]="t.period"></th><th wwSort="scope" [state]="sort" [label]="t.scope"></th><th wwSort="status" [state]="sort" [label]="s.common.status"></th><th scope="col">{{ s.common.actions }}</th></tr></thead>
          <tbody>
            @for (d of sorted(); track d.id) {
              <tr>
                <td><a class="ww-rec" [routerLink]="['/admin/delegations', d.id]">{{ d.delegatorName }}</a></td>
                <td>{{ d.delegateName }}</td>
                <td>{{ period(d) }}</td>
                <td>{{ scope(d) }}</td>
                <td><ww-idn-chip [status]="d.status" [label]="t.statuses[d.status] ?? d.status" /></td>
                <td><div class="ww-rowact">
                  <a class="ww-btn" [routerLink]="['/admin/delegations', d.id]" [attr.aria-label]="t.open + ': ' + d.delegatorName + ' - ' + d.delegateName">{{ t.open }}</a>
                  @if (canRevoke(d)) { <button type="button" class="ww-btn" (click)="revoke(d)" [attr.aria-label]="t.revoke + ': ' + d.delegatorName + ' - ' + d.delegateName">{{ t.revoke }}</button> }
                </div></td>
              </tr>
            }
          </tbody>
        </table></div>
        <ww-list-foot [shown]="visible().length" [total]="all().length" [noun]="u.nouns['del']" [filtered]="filtered()" [showZone]="false" />
      }
    }
  `,
})
export class DelegationListPage implements OnInit {
  readonly s = en;
  readonly t = idn.del;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly dialog = inject(MatDialog);
  readonly statusKeys = ['scheduled', 'active', 'ended', 'revoked'];
  readonly all = signal<Delegation[]>([]);
  readonly options = signal<DelegationOptions | null>(null);
  readonly loading = signal(true);
  readonly error = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly filtered = signal(false);
  readonly applied = signal<Record<string, string>>({ search: '', status: '', delegator: '' });
  readonly u = idn.ux;
  readonly sort = new SortState('delegator');
  readonly sorted = computed(() => this.sort.apply(this.visible(), {
    delegator: (d) => d.delegatorName, delegate: (d) => d.delegateName, period: (d) => d.startsOn, scope: (d) => this.scope(d), status: (d) => idn.del.statuses[d.status] ?? d.status,
  }));
  readonly chips = computed<FilterChip[]>(() => {
    const a = this.applied();
    const c: FilterChip[] = [];
    if (a['search']) c.push({ key: 'search', label: fmt(idn.ux.chip, { label: idn.ux.search, value: a['search'] }) });
    if (a['status']) c.push({ key: 'status', label: fmt(idn.ux.chip, { label: idn.ux.status, value: idn.del.statuses[a['status']] ?? a['status'] }) });
    if (a['delegator']) c.push({ key: 'delegator', label: fmt(idn.ux.chip, { label: idn.ux.delegator, value: this.delegators().find((p) => p.id === a['delegator'])?.name ?? a['delegator'] }) });
    return c;
  });
  search = '';
  status = '';
  delegator = '';

  readonly canAdd = computed(() => mayDelegate(this.session, this.options()));
  readonly delegators = computed(() => {
    const seen = new Map<string, string>();
    for (const d of this.all()) seen.set(d.delegatorId, d.delegatorName);
    return [...seen].map(([id, name]) => ({ id, name })).sort((a, b) => a.name.localeCompare(b.name));
  });
  readonly visible = computed(() => {
    const { search, delegator } = this.applied();
    const q = (search ?? '').toLowerCase();
    return this.all().filter((d) => (!delegator || d.delegatorId === delegator) && (!q || d.delegatorName.toLowerCase().includes(q) || d.delegateName.toLowerCase().includes(q) || (d.reason ?? '').toLowerCase().includes(q)));
  });

  period = (d: Delegation) => fmt(idn.del.periodValue, { from: day(d.startsOn), to: day(d.endsOn) });
  scope = (d: Delegation) => scopeText(d, (id) => this.session.me()?.sites.find((s) => s.id === id)?.name ?? id);
  canRevoke = (d: Delegation) => (d.status === 'active' || d.status === 'scheduled') && (d.delegatorId === this.session.me()?.user.id || !!this.options()?.canDelegateForOthers);

  async ngOnInit(): Promise<void> {
    try {
      this.options.set(await this.api.get<DelegationOptions>('/delegations/options'));
    } catch {
      this.options.set(null); // the list still loads; Add and Revoke follow the permissions alone
    }
    await this.load();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      this.all.set(await this.api.get<Delegation[]>('/delegations', { status: this.applied()['status'] }));
    } catch (e) {
      this.error.set(e as ApiError);
      this.all.set([]);
    } finally {
      this.loading.set(false);
    }
  }

  apply(): void {
    this.filtered.set(!!(this.search.trim() || this.status || this.delegator));
    this.applied.set({ search: this.search.trim(), status: this.status, delegator: this.delegator });
    void this.load();
  }

  applySaved(f: Record<string, string>): void {
    this.search = f['search'] ?? '';
    this.status = f['status'] ?? '';
    this.delegator = f['delegator'] ?? '';
    this.apply();
  }

  removeChip(key: string): void {
    if (key === 'search') this.search = '';
    if (key === 'status') this.status = '';
    if (key === 'delegator') this.delegator = '';
    this.apply();
  }

  clear(): void {
    this.search = '';
    this.status = '';
    this.delegator = '';
    this.apply();
  }

  async revoke(d: Delegation): Promise<void> {
    const reason = await confirmWith(this.dialog, {
      title: fmt(idn.del.revokeTitle, { delegator: d.delegatorName, delegate: d.delegateName }), body: fmt(idn.del.revokeBody, { from: day(d.startsOn), to: day(d.endsOn) }),
      records: [`${d.delegatorName} - ${d.delegateName}: ${this.period(d)}`], confirmLabel: idn.del.revoke, danger: true, reasonLabel: en.common.reason,
    });
    if (typeof reason !== 'string') return;
    this.actionError.set(null);
    try {
      await this.api.post(`/delegations/${d.id}/revoke`, { reason });
      await this.load();
    } catch (e) {
      this.actionError.set(e as ApiError);
    }
  }
}

/**
 * scr-idn-delegation-form (PLT-17). /admin/delegations/new creates; /admin/delegations/:id shows the delegation read
 * only with Revoke (the API has no edit: a delegation is revoked and added again to change it).
 */
@Component({
  selector: 'ww-delegation-form',
  imports: [FormsModule, RouterLink, StateBanner, IdnChip, ErrorSummary],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ s.nav.admin }}</li><li><a routerLink="/admin/delegations">{{ t.title }}</a></li><li aria-current="page">{{ heading() }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ heading() }}</h1></div>
      @if (existing(); as d) { @if (canRevoke(d)) { <div class="ww-actions"><button type="button" class="ww-btn ww-btn--danger" (click)="revoke(d)">{{ t.revoke }}</button></div> } }
    </div>
    <p class="ww-hint">{{ t.rule }}</p>
    @if (notFound()) {
      <div class="ww-empty"><h2>{{ s.common.notFound }}</h2><a class="ww-btn" routerLink="/admin/delegations">{{ t.back }}</a></div>
    } @else {
      <ww-state [error]="error()" [what]="t.whatOne" [whatData]="t.whatData" (retry)="load()" />
      @if (existing(); as d) {
        @if (d.status === 'ended') {
          <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><div><h2>{{ t.endedTitle }}</h2><p>{{ endedBody(d) }}</p></div></div>
        } @else if (d.status === 'revoked') {
          <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><div><h2>{{ t.revokedTitle }}</h2><p>{{ revokedBody(d) }}</p></div></div>
        }
        <dl class="ww-kv">
          <dt>{{ t.delegator }}</dt><dd>{{ d.delegatorName }}</dd>
          <dt>{{ t.delegate }}</dt><dd>{{ d.delegateName }}</dd>
          <dt>{{ t.startsOn }}</dt><dd>{{ day(d.startsOn) }}</dd>
          <dt>{{ t.endsOn }}</dt><dd>{{ day(d.endsOn) }}</dd>
          <dt>{{ t.areasLegend }}</dt><dd>{{ scope(d) }}</dd>
          <dt>{{ t.reason }}</dt><dd>{{ d.reason || c.dash }}</dd>
          <dt>{{ s.common.status }}</dt><dd><ww-idn-chip [status]="d.status" [label]="t.statuses[d.status] ?? d.status" /></dd>
          <dt>{{ t.createdAt }}</dt><dd>{{ when(d.createdAt) }}</dd>
        </dl>
        <p class="ww-hint">{{ t.viewNote }} {{ t.hint }}</p>
        <a class="ww-btn" routerLink="/admin/delegations">{{ t.back }}</a>
      } @else if (options(); as o) {
        <ww-idn-summary [errors]="err()" summaryId="dl-summary" />
        <form data-ww-form="delegations-save" class="ww-form" (ngSubmit)="save()" novalidate>
          @if (o.canDelegateForOthers) {
            <div class="ww-field" [class.is-invalid]="err()['delegatorId']">
              <label for="dl-delegator">{{ t.delegator }} <span class="ww-req">{{ s.common.required }}</span></label>
              <select id="dl-delegator" name="delegator" class="ww-select" [(ngModel)]="delegatorId" [attr.aria-invalid]="!!err()['delegatorId']" [attr.aria-describedby]="'dl-delegator-h' + (err()['delegatorId'] ? ' dl-delegator-e' : '')">
                @for (p of o.people; track p.id) { <option [value]="p.id">{{ p.fullName }}</option> }
              </select>
              <span class="ww-hint" id="dl-delegator-h">{{ t.delegatorHint }}</span>
              @if (err()['delegatorId']) { <span class="ww-error" id="dl-delegator-e">{{ err()['delegatorId'] }}</span> }
            </div>
          }
          <div class="ww-field" [class.is-invalid]="err()['delegateId']">
            <label for="dl-delegate">{{ t.delegate }} <span class="ww-req">{{ s.common.required }}</span></label>
            <select id="dl-delegate" name="delegate" class="ww-select" [(ngModel)]="delegateId" [attr.aria-invalid]="!!err()['delegateId']" [attr.aria-describedby]="err()['delegateId'] ? 'dl-delegate-e' : null">
              <option value="">{{ t.chooseDelegate }}</option>
              @for (p of o.people; track p.id) { <option [value]="p.id">{{ p.fullName }}</option> }
            </select>
            @if (err()['delegateId']) { <span class="ww-error" id="dl-delegate-e">{{ err()['delegateId'] }}</span> }
          </div>
          <div class="ww-field" [class.is-invalid]="err()['startsOn']">
            <label for="dl-start">{{ t.startsOn }} <span class="ww-req">{{ s.common.required }}</span></label>
            <input id="dl-start" name="start" class="ww-input" type="date" [(ngModel)]="startsOn" [attr.aria-invalid]="!!err()['startsOn']" [attr.aria-describedby]="err()['startsOn'] ? 'dl-start-e' : null" />
            @if (err()['startsOn']) { <span class="ww-error" id="dl-start-e">{{ err()['startsOn'] }}</span> }
          </div>
          <div class="ww-field" [class.is-invalid]="err()['endsOn']">
            <label for="dl-end">{{ t.endsOn }} <span class="ww-req">{{ s.common.required }}</span></label>
            <input id="dl-end" name="end" class="ww-input" type="date" [(ngModel)]="endsOn" [attr.aria-invalid]="!!err()['endsOn']" [attr.aria-describedby]="err()['endsOn'] ? 'dl-end-e' : null" />
            @if (err()['endsOn']) { <span class="ww-error" id="dl-end-e">{{ err()['endsOn'] }}</span> }
          </div>
          <fieldset class="ww-fieldset" [class.is-invalid]="err()['areas']" [attr.aria-describedby]="err()['areas'] ? 'dl-areas-e' : null">
            <legend>{{ t.areasLegend }} <span class="ww-req">{{ s.common.required }}</span></legend>
            @for (a of o.approvalAreas; track a) {
              <div class="ww-check"><input type="checkbox" [id]="'dl-area-' + a" [name]="'dl-area-' + a" [checked]="areas().has(a)" (change)="flipArea(a)" />
                <label [for]="'dl-area-' + a">{{ areaText(a) }}</label></div>
            }
            @if (err()['areas']) { <span class="ww-error" id="dl-areas-e">{{ err()['areas'] }}</span> }
          </fieldset>
          <fieldset class="ww-fieldset" [class.is-invalid]="err()['siteIds']" [attr.aria-describedby]="err()['siteIds'] ? 'dl-sites-e' : null">
            <legend>{{ t.sitesLegend }} <span class="ww-req">{{ s.common.required }}</span></legend>
            <div class="ww-check"><input type="checkbox" id="dl-all" name="all" [(ngModel)]="allSites" /><label for="dl-all">{{ t.allSites }}</label></div>
            @if (!allSites) {
              @for (st of session.me()?.sites ?? []; track st.id) {
                <div class="ww-check"><input type="checkbox" [id]="'dl-site-' + st.id" [name]="'dl-site-' + st.id" [checked]="sites().has(st.id)" (change)="flipSite(st.id)" />
                  <label [for]="'dl-site-' + st.id">{{ st.name }}</label></div>
              }
            }
            @if (err()['siteIds']) { <span class="ww-error" id="dl-sites-e">{{ err()['siteIds'] }}</span> }
          </fieldset>
          <div class="ww-field" [class.is-invalid]="err()['reason']">
            <label for="dl-reason">{{ t.reason }} <span class="ww-req">{{ s.common.optional }}</span></label>
            <textarea id="dl-reason" name="reason" class="ww-textarea" maxlength="500" [(ngModel)]="reason" [attr.aria-invalid]="!!err()['reason']" [attr.aria-describedby]="err()['reason'] ? 'dl-reason-e' : null"></textarea>
            @if (err()['reason']) { <span class="ww-error" id="dl-reason-e">{{ err()['reason'] }}</span> }
          </div>
          <p class="ww-hint">{{ t.hint }}</p>
          <div class="ww-formfoot">
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? c.saving : t.save }}</button>
            <a class="ww-btn" routerLink="/admin/delegations">{{ s.common.cancel }}</a>
          </div>
        </form>
      } @else if (!error()) {
        <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ t.loadingOne }}</div></div>
      }
    }
  `,
})
export class DelegationFormPage implements OnInit {
  readonly s = en;
  readonly t = idn.del;
  readonly c = idn.common;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly dialog = inject(MatDialog);
  private readonly saved = inject(Saved);
  readonly existing = signal<Delegation | null>(null);
  readonly options = signal<DelegationOptions | null>(null);
  readonly notFound = signal(false);
  readonly error = signal<ApiError | null>(null);
  readonly err = signal<Record<string, string>>({});
  readonly busy = signal(false);
  readonly areas = signal(new Set<string>());
  readonly sites = signal(new Set<string>());
  readonly day = day;
  readonly when = when;
  delegatorId = '';
  delegateId = '';
  startsOn = '';
  endsOn = '';
  allSites = true;
  reason = '';
  private id: string | null = null;

  heading = () => (this.id ? this.t.titleOne : this.t.add);
  areaText = (a: string) => fmt(idn.del.areaApprovals, { area: areaLabel(a) });
  scope = (d: Delegation) => scopeText(d, (id) => this.session.me()?.sites.find((s) => s.id === id)?.name ?? id);
  endedBody = (d: Delegation) => fmt(idn.del.endedBody, { date: day(d.endsOn) });
  revokedBody = (d: Delegation) => fmt(idn.del.revokedBody, { time: when(d.revokedAt) });
  canRevoke = (d: Delegation) => (d.status === 'active' || d.status === 'scheduled') && (d.delegatorId === this.session.me()?.user.id || !!this.options()?.canDelegateForOthers);

  ngOnInit(): void {
    this.id = this.route.snapshot.paramMap.get('id');
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    this.notFound.set(false);
    try {
      const options = await this.api.get<DelegationOptions>('/delegations/options');
      if (this.id) this.existing.set(await this.api.get<Delegation>(`/delegations/${this.id}`));
      else this.delegatorId = this.session.me()?.user.id ?? '';
      this.options.set(options);
    } catch (e) {
      const ex = e as ApiError;
      if (ex.status === 404) this.notFound.set(true);
      else this.error.set(ex);
    }
  }

  flipArea(a: string): void {
    const next = new Set(this.areas());
    if (next.has(a)) next.delete(a);
    else next.add(a);
    this.areas.set(next);
  }

  flipSite(id: string): void {
    const next = new Set(this.sites());
    if (next.has(id)) next.delete(id);
    else next.add(id);
    this.sites.set(next);
  }

  async save(): Promise<void> {
    const me = this.session.me()?.user.id ?? '';
    const delegator = this.options()?.canDelegateForOthers ? this.delegatorId : me;
    const today = todayIn(this.session.me()?.organization.defaultTimeZone ?? 'UTC');
    const e: Record<string, string> = {};
    if (!this.delegateId) e['delegateId'] = idn.del.delegateRequired;
    else if (this.delegateId === delegator) e['delegateId'] = idn.del.delegateSelf;
    if (!this.startsOn) e['startsOn'] = idn.del.startRequired;
    else if (this.startsOn < today) e['startsOn'] = idn.del.startPast;
    if (!this.endsOn) e['endsOn'] = idn.del.endRequired;
    else if (this.startsOn && this.endsOn < this.startsOn) e['endsOn'] = idn.del.endBeforeStart;
    if (this.areas().size === 0) e['areas'] = idn.del.areasRequired;
    if (!this.allSites && this.sites().size === 0) e['siteIds'] = idn.del.sitesRequired;
    this.err.set(e);
    if (Object.keys(e).length) {
      focusSoon('dl-summary');
      return;
    }
    this.busy.set(true);
    this.error.set(null);
    try {
      const r = await this.api.post<{ id: string }>('/delegations', {
        delegatorId: this.options()?.canDelegateForOthers ? delegator : null, delegateId: this.delegateId, startsOn: this.startsOn, endsOn: this.endsOn,
        areas: [...this.areas()], allSites: this.allSites, siteIds: this.allSites ? [] : [...this.sites()], reason: this.reason.trim() || null,
      });
      const people = this.options()?.people ?? [];
      const name = (id: string) => people.find((p) => p.id === id)?.fullName ?? this.session.me()?.user.name ?? '';
      this.saved.saved(fmt(idn.ux.delSaved, { delegator: name(delegator), delegate: name(this.delegateId) }));
      await this.router.navigate(['/admin/delegations', r.id]);
    } catch (x) {
      const ex = x as ApiError;
      if (ex.kind === 'validation') {
        this.err.set(ex.fieldErrors());
        focusSoon('dl-summary');
      } else this.error.set(ex);
    } finally {
      this.busy.set(false);
    }
  }

  async revoke(d: Delegation): Promise<void> {
    const reason = await confirmWith(this.dialog, {
      title: fmt(idn.del.revokeTitle, { delegator: d.delegatorName, delegate: d.delegateName }), body: fmt(idn.del.revokeBody, { from: day(d.startsOn), to: day(d.endsOn) }),
      records: [`${d.delegatorName} - ${d.delegateName}`], confirmLabel: idn.del.revoke, danger: true, reasonLabel: en.common.reason,
    });
    if (typeof reason !== 'string') return;
    this.error.set(null);
    try {
      await this.api.post(`/delegations/${d.id}/revoke`, { reason });
      this.existing.set(await this.api.get<Delegation>(`/delegations/${d.id}`));
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }
}
