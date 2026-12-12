import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { HttpClient } from '@angular/common/http';
import { Api, ApiError } from '../../core/api';
import { w7 } from '../../core/strings/work-orders-r7a';
import { downloadFile } from '../imports/models';
import { requestExportUrl } from '../work-orders/models-r7a';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { rq2 } from '../../core/strings/requests-r2b';
import { rq3 } from '../../core/strings/requests-r3a';
import { StateBanner } from '../../shell/ui';
import { StatusBadge } from '../../shell/table/status-badge';
import { ListFoot } from '../../shell/table/list-foot';
import { FilterChip, FilterChips } from '../../shell/table/filter-chips';
import { Pager } from '../records/common';
import { WRQ_QUEUE_FILTER_FORM } from './form-keys';
import { RequestLookups, displayReference } from './models';
import { CategoryOption, QUEUE_TABS, QueueItem, QueuePage, QueueTab, ageText } from './models-r2b';

interface QueueFilters {
  q: string;
  siteId: string;
  categoryId: string;
  source: string;
  safety: boolean;
  myTeams: boolean;
}

const NO_FILTERS: QueueFilters = { q: '', siteId: '', categoryId: '', source: '', safety: false, myTeams: false };
const SOURCES = ['signed_in', 'staff_entered', 'link', 'qr'] as const;

/**
 * scr-wrq-queue (/requests; WRQ-10 AC5, PEN-31 AC5, MOB-02 AC2; F35). Reviewers (requests.triage, and the read-only
 * auditor) see the requests of their sites in tabs: Needs triage, Held, Needs information, Closed and, with requests.spam
 * or requests.administer, Spam; with filters for site, category, source, safety only and "My teams" (requests routed to a
 * team the caller belongs to). A person without requests.triage sees only their own requests (the server decides; the
 * page shows no tabs then). Safety concerns are pinned on top of every list and carry the word "Safety", never a colour
 * alone. At 320 px the page keeps one column: the table scrolls inside .ww-tablewrap, never the page. The rows stay read
 * only: R3a triage actions (release, discard, spam, restore and the rest) are taken on the request detail; the Held tab
 * explains what holding means and the Spam tab that spam is restorable until the retention rules remove it.
 * /requests/mine keeps working as before.
 */
@Component({
  selector: 'ww-request-queue',
  imports: [RouterLink, StateBanner, StatusBadge, ListFoot, FilterChips, Pager],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host { display: block; min-width: 0; max-width: 100%; }
    .ww-rq-tabs { display: flex; flex-wrap: wrap; border-bottom: 1px solid var(--ww-border); margin: 0 0 var(--ww-s4); }
    .ww-rq-tabs button { all: unset; box-sizing: border-box; display: inline-flex; align-items: center; min-height: 44px; padding: 0 var(--ww-s3); color: var(--ww-ink); cursor: pointer; border-bottom: 3px solid transparent; }
    .ww-rq-tabs button[aria-selected="true"] { color: var(--ww-brand-dark); font-weight: 600; border-bottom-color: var(--ww-brand-dark); }
    .ww-rq-tabs button:focus-visible { outline: 2px solid var(--ww-focus); outline-offset: -2px; }
    .ww-tablewrap { max-width: 100%; }
    .ww-rq-ref { display: inline-flex; align-items: center; min-height: 44px; white-space: nowrap; }
    .ww-rq-filters .ww-field { min-width: 0; }
    .ww-rq-filters .ww-check label { min-height: 44px; display: inline-flex; align-items: center; }
    .ww-rq-safety { display: inline-flex; flex-wrap: wrap; gap: var(--ww-s1); }
    td { overflow-wrap: anywhere; }
    /* MOB-02 AC5 (R7): on a tablet (768 px) the status stays readable without sideways scrolling; category, team and source are on the request */
    @media (max-width: 900px) { .ww-rq-opt { display: none; } }
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ reviewer ? s.intro : s.introOwn }}</p></div>
      @if (canCreate || canExport) {
        <div class="ww-actions">@if (canCreate) { <a class="ww-btn ww-btn--primary" routerLink="/requests/new">{{ s.add }}</a> }
          @if (canExport) { <button type="button" class="ww-btn" [disabled]="exporting()" (click)="exportCsv()">{{ x7.exportCsv }}</button> }</div>
      }
    </div>
    @if (exportError(); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ m }}</p></div></div> }
    @if (denied()) {
      <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
        <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
    } @else {
      <form class="ww-filters ww-rq-filters" role="search" [attr.data-ww-form]="formKey" [attr.aria-label]="s.filterLabel" (submit)="$event.preventDefault(); apply()">
        <div class="ww-field ww-search"><label for="rqq-q">{{ s.search }} <span class="ww-req">{{ c.opt }}</span></label>
          <input class="ww-input" id="rqq-q" name="q" type="search" maxlength="200" [value]="draft().q" (input)="setDraft('q', $any($event.target).value)" aria-describedby="rqq-q-h" />
          <span class="ww-hint" id="rqq-q-h">{{ s.searchHint }}</span></div>
        @if (reviewer) {
          @if (sites().length > 1) {
            <div class="ww-field"><label for="rqq-site">{{ s.site }} <span class="ww-req">{{ c.opt }}</span></label>
              <select class="ww-select" id="rqq-site" name="siteId" (change)="setDraft('siteId', $any($event.target).value)">
                <option value="" [selected]="!draft().siteId">{{ s.anySite }}</option>
                @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="x.id === draft().siteId">{{ x.name }}</option> }
              </select></div>
          }
          @if (categories().length) {
            <div class="ww-field"><label for="rqq-cat">{{ s.category }} <span class="ww-req">{{ c.opt }}</span></label>
              <select class="ww-select" id="rqq-cat" name="categoryId" (change)="setDraft('categoryId', $any($event.target).value)">
                <option value="" [selected]="!draft().categoryId">{{ s.anyCategory }}</option>
                @for (k of categories(); track k.id) { <option [value]="k.id" [selected]="k.id === draft().categoryId">{{ k.name }}</option> }
              </select></div>
          }
          <div class="ww-field"><label for="rqq-src">{{ s.source }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="rqq-src" name="source" (change)="setDraft('source', $any($event.target).value)">
              <option value="" [selected]="!draft().source">{{ s.anySource }}</option>
              @for (x of sources; track x) { <option [value]="x" [selected]="x === draft().source">{{ sourceText(x) }}</option> }
            </select></div>
          <div class="ww-field"><div class="ww-check"><input type="checkbox" id="rqq-safe" name="safety" [checked]="draft().safety" (change)="setDraft('safety', $any($event.target).checked)" />
            <label for="rqq-safe">{{ s.safetyOnly }}</label></div></div>
          <div class="ww-field"><div class="ww-check"><input type="checkbox" id="rqq-teams" name="myTeams" aria-describedby="rqq-teams-h" [checked]="draft().myTeams" (change)="setDraft('myTeams', $any($event.target).checked)" />
            <label for="rqq-teams">{{ s.myTeams }}</label></div><span class="ww-hint" id="rqq-teams-h">{{ s.myTeamsHint }}</span></div>
        }
        <button class="ww-btn" type="submit">{{ s.apply }}</button>
      </form>
      <ww-filter-chips [chips]="chips()" (remove)="removeChip($event)" (clearAll)="clearAll()" />
      @if (reviewer) {
        <div class="ww-rq-tabs" role="tablist" [attr.aria-label]="s.tabsLabel">
          @for (t of tabs(); track t) {
            <button type="button" role="tab" [id]="'rqt-' + t" aria-controls="rq-panel" [attr.aria-selected]="tab() === t" [attr.tabindex]="tab() === t ? 0 : -1"
              (click)="openTab(t)" (keydown)="tabKey($event)">{{ tabText(t) }}</button>
          }
        </div>
      }
      <div id="rq-panel" [attr.role]="reviewer ? 'tabpanel' : null" [attr.aria-labelledby]="reviewer ? 'rqt-' + tab() : null">
        @if (reviewer && tab() === 'held') {
          <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
            <div><h2>{{ q3.heldTitle }}</h2><p>{{ q3.heldBody }}</p></div></div>
        } @else if (reviewer && tab() === 'spam') {
          <p class="ww-hint">{{ q3.spamHint }}</p>
        }
        @if (loadError(); as e) {
          @if (e.kind === 'unavailable') {
            <ww-state [error]="e" [what]="s.what" [unavailableTitle]="s.unavailableTitle" [unavailableBody]="s.unavailableBody" (retry)="load()" />
          } @else {
            <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
              <div><h2>{{ s.errorTitle }}</h2><p>{{ e.problem?.detail ?? '' }}</p>
                <div class="ww-actions"><button type="button" class="ww-btn" (click)="load()">{{ c.tryAgain }}</button></div></div></div>
          }
        } @else if (loading()) {
          <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
        } @else if (page(); as p) {
          @if (!rows().length) {
            @if (filtered()) {
              <div class="ww-empty"><h2>{{ s.noResults }}</h2><p>{{ s.noResultsBody }}</p>
                <div class="ww-actions ww-empty-actions"><button class="ww-btn" type="button" (click)="clearAll()">{{ s.clear }}</button></div></div>
            } @else {
              <div class="ww-empty"><h2>{{ reviewer ? s.empty : s.emptyOwn }}</h2>@if (reviewer) { <p>{{ s.emptyBody }}</p> }</div>
            }
          } @else {
            @if (hasSafety()) { <p class="ww-hint">{{ s.pinned }}</p> }
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
              <caption class="ww-sr">{{ s.caption }}</caption>
              <thead><tr><th scope="col">{{ s.colRef }}</th><th scope="col">{{ s.colWhat }}</th><th scope="col">{{ s.colWhere }}</th>
                <th scope="col" class="ww-rq-opt">{{ s.colCategory }}</th>@if (reviewer) { <th scope="col" class="ww-rq-opt">{{ s.colTeam }}</th> }<th scope="col" class="ww-rq-opt">{{ s.colSource }}</th>
                <th scope="col">{{ s.colAge }}</th><th scope="col">{{ s.colStatus }}</th></tr></thead>
              <tbody>@for (r of rows(); track r.id) {
                <tr>
                  <td><a class="ww-rec ww-rq-ref ww-mono" [routerLink]="['/requests', r.id]">{{ ref(r) }}</a></td>
                  <td>{{ r.description || c.dash }}</td>
                  <td>{{ where(r) }}</td>
                  <td class="ww-rq-opt">{{ r.categoryName || c.dash }}</td>
                  @if (reviewer) { <td class="ww-rq-opt">{{ r.routedTeamName || s.notRouted }}</td> }
                  <td class="ww-rq-opt">{{ sourceText(r.source) }}</td>
                  <td>{{ age(r) }}</td>
                  <td><span class="ww-rq-safety">@if (r.safetyFlag) { <ww-status-badge [label]="c.safety" tone="warning" /> }<ww-status-badge [label]="r.statusLabel || r.status" tone="info" /></span></td>
                </tr>
              }</tbody>
            </table></div>
            <ww-list-foot [shown]="rows().length" [total]="p.total" [noun]="s.noun" [filtered]="filtered()" [showZone]="false">
              <ww-pager [total]="p.total" [size]="pageSize" [page]="pageNo()" (pageChange)="goPage($event)" /></ww-list-foot>
          }
        }
      </div>
    }
  `,
})
export class RequestQueuePage implements OnInit {
  readonly s = rq2.queue;
  readonly c = rq2.common;
  readonly q3 = rq3.queue;
  readonly formKey = WRQ_QUEUE_FILTER_FORM;
  readonly pageSize = 25;
  readonly sources = SOURCES;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  readonly canCreate = this.session.can('requests.create');
  /** R7a WRQ-12 AC4: Export CSV for requests.export holders (Administrator, Supervisor/Approver, Auditor). */
  readonly canExport = this.session.can('requests.export');
  readonly x7 = w7.requests;
  private readonly http = inject(HttpClient);
  readonly exporting = signal(false);
  readonly exportError = signal<string | null>(null);
  /** Reviewers and the read-only auditor see the queue of their sites; everyone else sees their own requests (F35). */
  readonly reviewer = this.session.can('requests.triage') || this.session.can('audit.view');
  private readonly spamTab = this.session.can('requests.spam') || this.session.can('requests.administer');

  readonly tab = signal<QueueTab>('needs_triage');
  readonly draft = signal<QueueFilters>({ ...NO_FILTERS });
  readonly applied = signal<QueueFilters>({ ...NO_FILTERS });
  readonly page = signal<QueuePage | null>(null);
  readonly pageNo = signal(1);
  readonly loading = signal(true);
  readonly loadError = signal<ApiError | null>(null);
  readonly denied = signal(false);
  readonly sites = signal<{ id: string; name: string }[]>([]);
  readonly categories = signal<CategoryOption[]>([]);
  private seq = 0;

  readonly tabs = computed<QueueTab[]>(() => QUEUE_TABS.filter((t) => t !== 'spam' || this.spamTab));
  /** Safety concerns first (the server pins them too; a stable sort keeps its order otherwise). */
  readonly rows = computed(() => {
    const items = [...(this.page()?.items ?? [])];
    return items.map((r, i) => ({ r, i })).sort((a, b) => Number(b.r.safetyFlag) - Number(a.r.safetyFlag) || a.i - b.i).map((x) => x.r);
  });
  readonly hasSafety = computed(() => this.rows().some((r) => r.safetyFlag));
  readonly filtered = computed(() => {
    const a = this.applied();
    return !!(a.q || a.siteId || a.categoryId || a.source || a.safety || a.myTeams);
  });
  readonly chips = computed<FilterChip[]>(() => {
    const a = this.applied();
    const out: FilterChip[] = [];
    if (a.q) out.push({ key: 'q', label: fmt(this.s.searchChip, { q: a.q }) });
    if (a.siteId) out.push({ key: 'siteId', label: fmt(this.s.siteChip, { site: this.sites().find((x) => x.id === a.siteId)?.name ?? '' }) });
    if (a.categoryId) out.push({ key: 'categoryId', label: fmt(this.s.categoryChip, { category: this.categories().find((k) => k.id === a.categoryId)?.name ?? '' }) });
    if (a.source) out.push({ key: 'source', label: fmt(this.s.sourceChip, { source: this.sourceText(a.source) }) });
    if (a.safety) out.push({ key: 'safety', label: this.s.safetyChip });
    if (a.myTeams) out.push({ key: 'myTeams', label: this.s.myTeamsChip });
    return out;
  });

  ref = (r: QueueItem) => displayReference(r.referenceCode);
  age = (r: QueueItem) => ageText(r.ageDays, r.submittedAt);
  where = (r: QueueItem) => (r.assetName ? `${r.locationLabel} / ${r.assetName}` : r.locationLabel) || this.c.dash;
  sourceText = (x: string) => rq2.source[x] ?? x;

  tabText(t: QueueTab): string {
    const label = { needs_triage: this.s.tabTriage, held: this.s.tabHeld, needs_information: this.s.tabInfo, closed: this.s.tabClosed, spam: this.s.tabSpam }[t];
    const counts = this.page()?.counts;
    const n = counts ? { needs_triage: counts.needsTriage, held: counts.held, needs_information: counts.needsInformation, closed: counts.closed, spam: counts.spam }[t] : undefined;
    return n === undefined || n === null ? label : fmt(this.s.tabCount, { label, count: n });
  }

  ngOnInit(): void {
    const qp = this.route.snapshot.queryParamMap;
    const tab = qp.get('tab') as QueueTab | null;
    if (tab && this.tabs().includes(tab)) this.tab.set(tab);
    const start: QueueFilters = { ...NO_FILTERS, q: qp.get('q') ?? '', myTeams: qp.get('myTeams') === 'true' };
    this.draft.set(start);
    this.applied.set(start);
    if (this.reviewer) void this.loadOptions();
    void this.load();
  }

  /** Filter choices: the caller's sites and the active categories (GET /requests/lookups); without them the filters are not offered. */
  private async loadOptions(): Promise<void> {
    try {
      const lk = await this.api.get<RequestLookups>('/requests/lookups');
      this.sites.set(lk.sites ?? []);
      this.categories.set(lk.categories ?? []);
    } catch {
      // the list works without the site and category filters
    }
  }

  async load(): Promise<void> {
    const seq = ++this.seq;
    this.loading.set(true);
    this.loadError.set(null);
    const a = this.applied();
    try {
      const p = await this.api.get<QueuePage>('/requests', { ...this.query(a), page: this.pageNo(), pageSize: this.pageSize });
      if (seq === this.seq) this.page.set(p);
    } catch (x) {
      if (seq !== this.seq) return;
      if (x instanceof ApiError && x.kind === 'denied') this.denied.set(true);
      else this.loadError.set(x as ApiError);
    } finally {
      if (seq === this.seq) this.loading.set(false);
    }
  }

  /** The queue's query (the list and, R7a WRQ-12 AC4, its CSV export use the same one). */
  private query(a: QueueFilters): Record<string, string | boolean | null> {
    return {
      tab: this.reviewer ? this.tab() : null, mine: this.reviewer ? null : true, q: a.q.trim() || null, siteId: a.siteId || null, categoryId: a.categoryId || null,
      source: a.source || null, safety: a.safety ? true : null, myTeams: a.myTeams ? true : null,
    };
  }

  /** R7a WRQ-12 AC4 (F124): the CSV of the applied filters, through the API (requests.export; audited there; formula-neutral). */
  async exportCsv(): Promise<void> {
    if (this.exporting()) return;
    this.exporting.set(true);
    this.exportError.set(null);
    const p: Record<string, string> = {};
    for (const [k, v] of Object.entries(this.query(this.applied()))) if (v !== null && v !== '') p[k] = String(v);
    try {
      await downloadFile(this.http, requestExportUrl(p).replace(/^\/api\/v1/, ''), 'requests.csv');
    } catch (x) {
      this.exportError.set(x instanceof ApiError && x.status === 403 ? this.x7.exportDenied : this.x7.exportFailed);
    } finally {
      this.exporting.set(false);
    }
  }

  setDraft<K extends keyof QueueFilters>(key: K, value: QueueFilters[K]): void {
    this.draft.update((d) => ({ ...d, [key]: value }));
  }

  apply(): void {
    this.applied.set({ ...this.draft() });
    this.pageNo.set(1);
    this.syncUrl();
    void this.load();
  }

  removeChip(key: string): void {
    const reset = { [key]: NO_FILTERS[key as keyof QueueFilters] } as Partial<QueueFilters>;
    this.draft.update((d) => ({ ...d, ...reset }));
    this.apply();
  }

  clearAll(): void {
    this.draft.set({ ...NO_FILTERS });
    this.apply();
  }

  openTab(t: QueueTab): void {
    if (this.tab() === t) return;
    this.tab.set(t);
    this.pageNo.set(1);
    this.syncUrl();
    void this.load();
  }

  /** Arrow keys, Home and End move between the tabs (the tab pattern). */
  tabKey(e: KeyboardEvent): void {
    const list = this.tabs();
    const i = list.indexOf(this.tab());
    const next = e.key === 'ArrowRight' ? (i + 1) % list.length : e.key === 'ArrowLeft' ? (i - 1 + list.length) % list.length
      : e.key === 'Home' ? 0 : e.key === 'End' ? list.length - 1 : -1;
    if (next < 0) return;
    e.preventDefault();
    this.openTab(list[next]);
    setTimeout(() => document.getElementById('rqt-' + list[next])?.focus());
  }

  goPage(n: number): void {
    this.pageNo.set(n);
    void this.load();
  }

  /** The tab and the search stay in the address, so Back and a shared link return to the same list. */
  private syncUrl(): void {
    const a = this.applied();
    void this.router.navigate([], {
      relativeTo: this.route, replaceUrl: true,
      queryParams: { tab: this.reviewer && this.tab() !== 'needs_triage' ? this.tab() : null, q: a.q || null, myTeams: a.myTeams ? 'true' : null },
    });
  }
}
