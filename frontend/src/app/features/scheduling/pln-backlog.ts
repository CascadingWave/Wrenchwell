import { HttpClient } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Preferences } from '../../shell/preferences';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { WoDialog } from '../work-orders/dialog';
import { PLN_BACKLOG_VIEW_FORM } from './form-keys';
import { SiteOption, sitesOf } from './models';
import { listOf } from './pln-models';
import {
  BACKLOG_TABS, BACKLOG_VIEWS_KEY, BacklogFilters, BacklogItem, BacklogPage, BacklogTab, EMPTY_FILTERS, FILTER_KEYS, SavedView,
} from './pln-models-r6b';
import { PlnReadiness } from './pln-readiness';
import { PlnSchedule } from './pln-schedule';
import { pl6 } from './pln-strings';
import { pl7 } from './pln-strings-r6b';
import { downloadCsv } from './pm-csv';

const PAGE_SIZE = 25;
const READY_ICON: Record<string, string> = { ready: 'check', not_ready: 'alert', unknown: 'circle' };
const READY_TONE: Record<string, string> = { ready: 'success', not_ready: 'warning', unknown: 'neutral' };

interface Option { value: string; label: string }

/**
 * scr-pln-backlog (/scheduling/backlog; PLN-05, spec 7.3, K120, K121, K127): the server-paged backlog of one site with the tabs Ready /
 * Planned / On hold and their counts, the filters (priority, type, assignee, crew, asset class, origin, regulated, readiness) applied with
 * Apply filters and shown as removable chips, saved views through the person preference store (key scheduling.backlog.views; the store is
 * cleared at sign-out), the readiness chip with its reasons, the hard-max chip on a regulated row (the server pins those first; its order is
 * kept), Show readiness (the readiness panel of the row) and Schedule to... (the R6a dialog) per row, and Export CSV (scheduling.export).
 */
@Component({
  selector: 'ww-pln-backlog',
  imports: [RouterLink, StateBanner, WoDialog, PlnReadiness, PlnSchedule],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;min-width:0}
    .bl-tabs{display:flex;flex-wrap:wrap;border-bottom:1px solid var(--ww-border);margin:var(--ww-s3) 0}
    .bl-tabs button{all:unset;box-sizing:border-box;display:inline-flex;align-items:center;gap:6px;min-height:44px;padding:0 var(--ww-s3);color:var(--ww-ink);cursor:pointer;border-bottom:3px solid transparent}
    .bl-tabs button[aria-selected="true"]{color:var(--ww-brand-dark);font-weight:600;border-bottom-color:var(--ww-brand-dark)}
    .bl-tabs button:focus-visible{outline:2px solid var(--ww-focus);outline-offset:-2px}
    .bl-count{display:inline-block;min-width:1.5em;padding:0 6px;border-radius:10px;background:var(--ww-tint);font-size:.8125rem;text-align:center}
    .bl-views{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:flex-end;margin-bottom:var(--ww-s3)}
    .bl-views .ww-field{margin:0}
    .bl-why{display:block;font-size:12px;color:var(--ww-mid)}
    .pln-tz{font-size:12px;color:var(--ww-mid);border:1px solid var(--ww-border);border-radius:4px;padding:0 4px;margin-left:2px}
    .bl-actions{display:flex;flex-wrap:wrap;gap:4px}
    .bl-detail td{background:var(--ww-tint)}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/scheduling/board">{{ c.crumb }}</a></li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ introText() }}</p></div>
      <div class="ww-actions">
        <button type="button" class="ww-btn" [disabled]="!canExport || !siteId()" [attr.aria-describedby]="canExport ? null : 'bl-ex-why'" (click)="exportCsv()">{{ s.exportCsv }}</button>
        @if (!canExport) { <span class="ww-hint" id="bl-ex-why">{{ s.exportWhy }}</span> }
      </div></div>
    <form class="ww-filters" role="search" [attr.aria-label]="s.filterForm" (submit)="$event.preventDefault(); apply()">
      <div class="ww-field"><label for="bl-site">{{ s.site }} <span class="ww-req">{{ c.req }}</span></label>
        <select class="ww-select" id="bl-site" (change)="pickSite($any($event.target).value)">
          @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="x.id === siteId()">{{ x.name }} ({{ x.timeZone }})</option> }
        </select></div>
      @for (f of filterFields(); track f.key) {
        <div class="ww-field"><label [attr.for]="'bl-' + f.key">{{ f.label }} <span class="ww-req">{{ c.opt }}</span></label>
          <select class="ww-select" [id]="'bl-' + f.key" (change)="setDraft(f.key, $any($event.target).value)">
            <option value="" [selected]="!draft()[f.key]">{{ s.any }}</option>
            @for (o of f.options; track o.value) { <option [value]="o.value" [selected]="o.value === draft()[f.key]">{{ o.label }}</option> }
          </select></div>
      }
      <button class="ww-btn" type="submit">{{ s.apply }}</button>
    </form>
    @if (chips().length) {
      <div class="ww-chipbar" role="group" [attr.aria-label]="s.applied">
        @for (ch of chips(); track ch.key) {
          <span class="ww-fchip">{{ ch.text }}<button type="button" [attr.aria-label]="removeName(ch.text)" (click)="removeFilter(ch.key)"><svg class="ww-ico" aria-hidden="true" focusable="false"><use href="#i-close"></use></svg></button></span>
        }
        <button type="button" class="ww-btn ww-btn--text ww-btn-sm" (click)="clearAll()">{{ s.clearAll }}</button>
      </div>
    }
    <div class="bl-views">
      <div class="ww-field"><label for="bl-view">{{ s.views }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="bl-view" (change)="applyView($any($event.target).value)">
          <option value="" [selected]="!viewName()">{{ s.chooseView }}</option>
          @for (v of views(); track v.name) { <option [value]="v.name" [selected]="v.name === viewName()">{{ v.name }}</option> }
        </select></div>
      <button type="button" class="ww-btn" (click)="openSave()">{{ s.saveView }}</button>
      <button type="button" class="ww-btn" [disabled]="!viewName()" [attr.aria-label]="viewName() ? deleteName(viewName()) : s.deleteView" (click)="deleteView()">{{ s.deleteView }}</button>
    </div>
    <div class="bl-tabs" role="tablist" [attr.aria-label]="s.tabs">
      @for (t of tabs; track t) {
        <button type="button" role="tab" [id]="'bl-tab-' + t" aria-controls="bl-panel" [attr.aria-selected]="tab() === t" [attr.tabindex]="tab() === t ? 0 : -1"
          (click)="chooseTab(t)" (keydown)="tabKey($event)">{{ s.tabNames[t] }} <span class="bl-count">{{ countOf(t) }}</span></button>
      }
    </div>
    <div id="bl-panel" role="tabpanel" [attr.aria-labelledby]="'bl-tab-' + tab()">
      @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ f }}</p></div></div> }
      @if (loadError(); as e) {
        @if (e.kind === 'denied') {
          <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
            <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
        } @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
      } @else if (noSites()) {
        <div class="ww-empty"><h2>{{ s.noSites }}</h2></div>
      } @else if (data(); as d) {
        @if (!d.items.length) {
          @if (chips().length) {
            <div class="ww-empty"><svg class="ww-ico ww-ico--lg" aria-hidden="true" focusable="false"><use href="#i-filter"></use></svg><h2>{{ s.noResults }}</h2><p>{{ s.noResultsBody }}</p>
              <div class="ww-actions ww-empty-actions"><button type="button" class="ww-btn" (click)="clearAll()">{{ s.clearFilters }}</button></div></div>
          } @else {
            <div class="ww-empty"><svg class="ww-ico ww-ico--lg" aria-hidden="true" focusable="false"><use href="#i-check"></use></svg><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p>
              <div class="ww-actions ww-empty-actions"><a class="ww-btn" routerLink="/scheduling/board">{{ s.openBoard }}</a></div></div>
          }
        } @else {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
            <thead><tr><th scope="col">{{ s.number }}</th><th scope="col">{{ s.titleCol }}</th><th scope="col">{{ s.asset }}</th><th scope="col">{{ s.location }}</th>
              <th scope="col">{{ s.typeCol }}</th><th scope="col">{{ s.priorityCol }}</th><th scope="col">{{ s.due }}</th><th scope="col">{{ s.planned }}</th>
              <th scope="col">{{ s.aging }}</th><th scope="col">{{ s.readiness }}</th><th scope="col">{{ s.hardMax }}</th><th scope="col">{{ s.assigneeCol }}</th>
              <th scope="col">{{ s.actions }}</th></tr></thead>
            <tbody>@for (r of d.items; track r.workOrderId) {
              <tr>
                <td><a class="ww-rec" [routerLink]="['/work-orders', r.workOrderId]">{{ r.number }}</a></td>
                <td> {{ r.title }}</td>
                <td> {{ r.assetLabel ?? c.dash }}</td>
                <td> {{ r.locationName ?? c.dash }}</td>
                <td> {{ r.typeLabel ?? r.type ?? c.dash }}</td>
                <td> {{ r.priorityLabel ?? r.priority ?? c.dash }}</td>
                <td>@if (r.dueLocalDate) { <time [attr.datetime]="r.dueLocalDate">{{ r.dueLocalDate }}</time> <span class="pln-tz">{{ zoneOf(r) }}</span> } @else { {{ c.dash }} }</td>
                <td>@if (r.plannedLocalDate) { <time [attr.datetime]="r.plannedLocalDate">{{ r.plannedLocalDate }}</time> } @else { {{ c.dash }} }</td>
                <td> {{ r.agingBucket ?? c.dash }}</td>
                <td><span [class]="'ww-status ww-status--' + readyTone(r)"><svg class="ww-ico" aria-hidden="true" focusable="false"><use [attr.href]="'#i-' + readyIcon(r)"></use></svg>{{ readyWord(r) }}</span>
                  @for (why of r.readiness?.reasons ?? []; track $index) { <span class="bl-why">{{ why }}</span> }</td>
                <td>@if (hardMaxOf(r); as hm) { <span class="ww-chip ww-chip--warning" [title]="hardMaxTitle(r)">{{ hardMaxText(hm) }}</span> }
                  @if (r.pinned || r.regulated) { <span class="ww-chip ww-chip--info">{{ s.pinned }}</span> }
                  @if (!hardMaxOf(r) && !r.pinned && !r.regulated) { {{ c.dash }} }</td>
                <td> {{ r.assigneeName ?? s.unassigned }}</td>
                <td><div class="bl-actions">
                  <button type="button" class="ww-btn ww-btn-sm" [attr.aria-expanded]="open() === r.workOrderId" [attr.aria-controls]="'bl-rd-' + r.workOrderId"
                    (click)="toggle(r)">{{ s.showReadiness }}</button>
                  <button type="button" class="ww-btn ww-btn-sm" [disabled]="!canMove" [attr.aria-describedby]="canMove ? null : 'bl-mv-why'" (click)="schedule(r)">{{ s.scheduleTo }}</button>
                </div></td>
              </tr>
              @if (open() === r.workOrderId) {
                <tr class="bl-detail" [id]="'bl-rd-' + r.workOrderId"><td colspan="13"><ww-pln-readiness [workOrderId]="r.workOrderId" [number]="r.number" (changed)="load()" /></td></tr>
              }
            }</tbody></table>
            <div class="ww-listfoot"><span role="status">{{ showing(d) }}</span><span>{{ zoneFoot() }}</span>
              <span class="ww-paginator">
                <button class="ww-btn ww-btn-sm" type="button" [disabled]="page() <= 1" (click)="goPage(page() - 1)">{{ s.previous }}</button>
                <span>{{ pageText(d) }}</span>
                <button class="ww-btn ww-btn-sm" type="button" [disabled]="page() * pageSize >= d.total" (click)="goPage(page() + 1)">{{ s.next }}</button>
              </span></div></div>
          <p class="ww-hint">{{ s.interim }}</p>
          @if (!canMove) { <p class="ww-hint" id="bl-mv-why">{{ dlg.readOnlyWhy }}</p> }
        }
      } @else {
        <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
      }
    </div>
    @if (saving()) {
      <ww-wo-dialog [heading]="s.viewTitle" [intro]="s.viewIntro" (dismissed)="closeSave()">
        <form class="ww-form" [attr.data-ww-form]="viewKey" (submit)="$event.preventDefault(); saveView()" novalidate>
          <div class="ww-field" [class.is-invalid]="!!nameError()"><label for="bl-view-name">{{ s.viewName }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="bl-view-name" type="text" maxlength="60" [value]="newName()" (input)="setName($any($event.target).value)"
              [attr.aria-invalid]="nameError() ? 'true' : null" aria-describedby="bl-view-name-h bl-view-name-e" />
            <span class="ww-hint" id="bl-view-name-h">@if (nameTaken()) { {{ s.viewNameTaken }} }</span>
            @if (nameError(); as ne) { <span class="ww-error" id="bl-view-name-e">{{ ne }}</span> }</div>
          <div class="ww-formfoot">
            <button class="ww-btn" type="button" (click)="closeSave()">{{ c.cancel }}</button>
            <button class="ww-btn ww-btn--primary" type="submit">{{ s.saveView }}</button>
          </div>
        </form>
      </ww-wo-dialog>
    }
    @if (dialog(); as id) {
      <ww-pln-schedule [workOrderId]="id" [embedded]="true" (saved)="afterSchedule($event)" (closed)="dialog.set(null)" />
    }
  `,
})
export class PlnBacklog implements OnInit {
  readonly s = pl7.backlog;
  readonly c = pl6.common;
  readonly dlg = pl6.dialog;
  readonly tabs = BACKLOG_TABS;
  readonly viewKey = PLN_BACKLOG_VIEW_FORM;
  readonly pageSize = PAGE_SIZE;
  private readonly api = inject(Api);
  private readonly http = inject(HttpClient);
  private readonly session = inject(Session);
  private readonly prefs = inject(Preferences);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly title = inject(Title);
  readonly canExport = this.session.can('scheduling.export');
  readonly canMove = this.session.can('scheduling.move');

  readonly sites = signal<SiteOption[]>([]);
  readonly siteId = signal('');
  readonly noSites = signal(false);
  readonly tab = signal<BacklogTab>('ready');
  readonly page = signal(1);
  readonly draft = signal<BacklogFilters>({ ...EMPTY_FILTERS });
  readonly applied = signal<BacklogFilters>({ ...EMPTY_FILTERS });
  readonly data = signal<BacklogPage | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly open = signal<string | null>(null);
  readonly dialog = signal<string | null>(null);
  readonly viewName = signal('');
  readonly saving = signal(false);
  readonly newName = signal('');
  readonly nameError = signal<string | null>(null);
  readonly options = signal<Record<string, Option[]>>({});
  private seq = 0;

  readonly site = computed(() => this.sites().find((x) => x.id === this.siteId()) ?? null);
  readonly zone = computed(() => this.site()?.timeZone || 'UTC');
  readonly introText = computed(() => fmt(this.s.intro, { site: this.site()?.name ?? '', zone: this.zone() }));
  readonly zoneFoot = computed(() => fmt(this.s.zoneFoot, { zone: this.zone() }));
  readonly views = computed(() => {
    const v = this.prefs.get<unknown>(BACKLOG_VIEWS_KEY, []);
    return (Array.isArray(v) ? v : []).filter((x): x is SavedView => !!x && typeof (x as SavedView).name === 'string');
  });
  readonly nameTaken = computed(() => this.views().some((v) => v.name.toLowerCase() === this.newName().trim().toLowerCase()));
  readonly filterFields = computed(() => {
    const o = this.options();
    const yesNo: Option[] = [{ value: 'true', label: this.s.yes }, { value: 'false', label: this.s.no }];
    const ready: Option[] = [{ value: 'true', label: this.s.readyValues['ready'] }, { value: 'false', label: this.s.readyValues['not_ready'] }];
    const source: Option[] = Object.entries(this.s.sources).map(([value, label]) => ({ value, label }));
    return [
      { key: 'priority' as const, label: this.s.priority, options: o['priority'] ?? [] },
      { key: 'type' as const, label: this.s.type, options: o['type'] ?? [] },
      { key: 'assignee' as const, label: this.s.assignee, options: o['assignee'] ?? [] },
      { key: 'team' as const, label: this.s.team, options: o['team'] ?? [] },
      { key: 'assetClass' as const, label: this.s.assetClass, options: o['assetClass'] ?? [] },
      { key: 'source' as const, label: this.s.source, options: source },
      { key: 'regulated' as const, label: this.s.regulated, options: yesNo },
      { key: 'ready' as const, label: this.s.ready, options: ready },
    ];
  });
  readonly chips = computed(() => {
    const a = this.applied();
    const fields = this.filterFields();
    return FILTER_KEYS.filter((k) => a[k]).map((k) => {
      const value = fields.find((f) => f.key === k)?.options.find((o) => o.value === a[k])?.label ?? a[k];
      return { key: k, text: fmt(this.s.chip, { name: this.s.chipNames[k], value }) };
    });
  });

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    this.lookups();
    void this.init();
  }

  private async init(): Promise<void> {
    const list = sitesOf(await this.api.get<unknown>('/sites').catch(() => []), this.session.me()?.sites ?? []);
    this.sites.set(list);
    const pick = list.some((x) => x.id === this.session.siteId()) ? this.session.siteId() : (list[0]?.id ?? '');
    this.siteId.set(pick);
    if (!pick) {
      this.noSites.set(true);
      return;
    }
    await this.load();
  }

  /** Each filter's options as its answer arrives (one slow or refused list never holds back the others). */
  private lookups(): void {
    const byLabel = (a: Option, b: Option) => a.label.localeCompare(b.label);
    const put = (more: Record<string, Option[]>) => this.options.update((o) => ({ ...o, ...more }));
    void this.api.get<{ types?: { valueId: string; label: string }[]; priorities?: { valueId: string; label: string; rank?: number }[] }>('/work-orders/lookups')
      .then((lk) => put({
        priority: [...(lk.priorities ?? [])].sort((a, b) => (a.rank ?? 0) - (b.rank ?? 0)).map((p) => ({ value: p.valueId, label: p.label })),
        type: (lk.types ?? []).map((t) => ({ value: t.valueId, label: t.label })),
      })).catch(() => undefined);
    void this.api.get<unknown>('/users', { pageSize: 200, status: 'active' })
      .then((users) => put({ assignee: listOf<{ id: string; fullName?: string; name?: string; status?: string }>(users).filter((u) => !u.status || u.status === 'active')
        .map((u) => ({ value: u.id, label: u.fullName ?? u.name ?? '' })).sort(byLabel) })).catch(() => undefined);
    void this.api.get<unknown>('/teams', { pageSize: 200, status: 'active' })
      .then((teams) => put({ team: listOf<{ id: string; name: string; status?: string }>(teams).filter((t) => !t.status || t.status === 'active')
        .map((t) => ({ value: t.id, label: t.name })).sort(byLabel) })).catch(() => undefined);
    void this.api.get<unknown>('/asset-classes/selectable')
      .then((classes) => put({ assetClass: listOf<{ id: string; name?: string; label?: string }>(classes).map((x) => ({ value: x.id, label: x.name ?? x.label ?? '' })).sort(byLabel) }))
      .catch(() => undefined);
  }

  private query(): Record<string, string | number> {
    const q: Record<string, string | number> = { tab: this.tab(), siteId: this.siteId() };
    const a = this.applied();
    for (const k of FILTER_KEYS) if (a[k]) q[k] = a[k];
    return q;
  }

  async load(): Promise<void> {
    if (!this.siteId()) return;
    const n = ++this.seq;
    this.loadError.set(null);
    try {
      const body = await this.api.get<BacklogPage>('/scheduling/backlog', { ...this.query(), page: this.page(), pageSize: PAGE_SIZE });
      if (n !== this.seq) return;
      this.data.set({ ...body, items: body.items ?? [], total: body.total ?? 0, counts: body.counts ?? null });
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (n === this.seq) this.loadError.set(x);
    }
  }

  private reload(): void {
    this.page.set(1);
    this.open.set(null);
    void this.load();
  }

  pickSite(id: string): void {
    if (id === this.siteId()) return;
    this.siteId.set(id);
    this.data.set(null);
    this.reload();
  }

  chooseTab(t: BacklogTab): void {
    if (t === this.tab()) return;
    this.tab.set(t);
    this.reload();
  }

  tabKey(e: KeyboardEvent): void {
    const i = this.tabs.indexOf(this.tab());
    const next = e.key === 'ArrowRight' ? (i + 1) % this.tabs.length : e.key === 'ArrowLeft' ? (i + this.tabs.length - 1) % this.tabs.length : e.key === 'Home' ? 0 : e.key === 'End' ? this.tabs.length - 1 : -1;
    if (next < 0) return;
    e.preventDefault();
    this.chooseTab(this.tabs[next]);
    setTimeout(() => document.getElementById('bl-tab-' + this.tabs[next])?.focus());
  }

  goPage(p: number): void {
    if (p < 1) return;
    this.page.set(p);
    this.open.set(null);
    void this.load();
  }

  setDraft(key: keyof BacklogFilters, value: string): void {
    this.draft.set({ ...this.draft(), [key]: value });
  }

  apply(): void {
    this.applied.set({ ...this.draft() });
    this.viewName.set('');
    this.reload();
  }

  removeFilter(key: keyof BacklogFilters): void {
    this.applied.set({ ...this.applied(), [key]: '' });
    this.draft.set({ ...this.draft(), [key]: '' });
    this.viewName.set('');
    this.reload();
  }

  clearAll(): void {
    this.applied.set({ ...EMPTY_FILTERS });
    this.draft.set({ ...EMPTY_FILTERS });
    this.viewName.set('');
    this.reload();
  }

  // ------------------------------------------------------------------------------------------------ saved views (preference store)

  applyView(name: string): void {
    this.viewName.set(name);
    const v = this.views().find((x) => x.name === name);
    if (!v) return;
    const f: BacklogFilters = { ...EMPTY_FILTERS };
    for (const k of FILTER_KEYS) f[k] = typeof v.filters?.[k] === 'string' ? (v.filters[k] as string) : '';
    this.applied.set(f);
    this.draft.set({ ...f });
    const tab = (v.filters?.tab ?? v.tab) as BacklogTab | undefined;
    if (tab && BACKLOG_TABS.includes(tab)) this.tab.set(tab);
    this.reload();
  }

  openSave(): void {
    this.newName.set(this.viewName());
    this.nameError.set(null);
    this.saving.set(true);
  }

  closeSave(): void {
    this.dirty.clear(this.viewKey);
    this.saving.set(false);
  }

  setName(v: string): void {
    this.newName.set(v);
    if (this.nameError()) this.nameError.set(null);
  }

  saveView(): void {
    const name = this.newName().trim();
    if (!name) {
      this.nameError.set(this.s.viewNameRequired);
      setTimeout(() => document.getElementById('bl-view-name')?.focus());
      return;
    }
    const filters: Partial<BacklogFilters> = {};
    const a = this.applied();
    for (const k of FILTER_KEYS) if (a[k]) filters[k] = a[k];
    // the server keeps the saved-filters shape [{ name, filters{} }] (string values only), so the tab rides inside the filters
    const next: SavedView[] = [...this.views().filter((v) => v.name.toLowerCase() !== name.toLowerCase()), { name, filters: { ...filters, tab: this.tab() } }];
    this.prefs.set(BACKLOG_VIEWS_KEY, next);
    this.viewName.set(name);
    this.closeSave();
    this.toast.show(fmt(this.s.viewSaved, { name }));
  }

  deleteView(): void {
    const name = this.viewName();
    if (!name) return;
    this.prefs.set(BACKLOG_VIEWS_KEY, this.views().filter((v) => v.name !== name));
    this.viewName.set('');
    this.toast.show(fmt(this.s.viewDeleted, { name }));
  }

  // ------------------------------------------------------------------------------------------------ rows

  toggle(r: BacklogItem): void {
    this.open.set(this.open() === r.workOrderId ? null : r.workOrderId);
  }

  schedule(r: BacklogItem): void {
    if (!this.canMove || this.dialog()) return;
    this.dialog.set(r.workOrderId);
  }

  afterSchedule(message: string): void {
    this.dialog.set(null);
    this.toast.show(message);
    void this.load();
  }

  async exportCsv(): Promise<void> {
    if (!this.canExport || !this.siteId()) return;
    this.failure.set(null);
    try {
      // API gap (reported): the server has no backlog CSV route; the schedule CSV (print.csv) is asked with the backlog's site and filters
      const q = this.query() as Record<string, string>;
      delete q['tab'];
      await downloadCsv(this.http, '/scheduling/print.csv', q, this.s.csvFile);
    } catch {
      this.failure.set(this.s.csvFailed);
    }
  }

  countOf(t: BacklogTab): string {
    const c = this.data()?.counts;
    if (!c) return '';
    return String(t === 'ready' ? c.ready : t === 'planned' ? c.planned : c.onHold);
  }

  zoneOf = (r: BacklogItem) => r.siteTzId || this.zone();
  readyState = (r: BacklogItem) => (r.readiness?.forced ? 'ready' : (r.readiness?.overall ?? 'unknown'));
  readyWord = (r: BacklogItem) => pl7.readiness.overallWords[this.readyState(r)] ?? this.readyState(r);
  readyIcon = (r: BacklogItem) => READY_ICON[this.readyState(r)] ?? 'info';
  readyTone = (r: BacklogItem) => READY_TONE[this.readyState(r)] ?? 'neutral';
  hardMaxOf = (r: BacklogItem) => r.hardMaxWarning?.localDate ?? r.hardMaxLocalDate ?? null;
  hardMaxText = (date: string) => fmt(this.s.hardMaxChip, { date });
  hardMaxTitle = (r: BacklogItem) => fmt(this.s.hardMaxTitle, {
    date: this.hardMaxOf(r) ?? '', zone: this.zoneOf(r), pm: [r.hardMaxWarning?.pmNumber, r.hardMaxWarning?.pmName].filter(Boolean).join(' '),
  });
  removeName = (label: string) => fmt(this.s.removeChip, { label });
  deleteName = (name: string) => fmt(this.s.deleteViewName, { name });
  showing = (d: BacklogPage) => (d.total ? fmt(this.s.showing, { from: (this.page() - 1) * PAGE_SIZE + 1, to: (this.page() - 1) * PAGE_SIZE + d.items.length, total: d.total }) : this.s.showingNone);
  pageText = (d: BacklogPage) => fmt(this.s.page, { page: this.page(), pages: Math.max(1, Math.ceil(d.total / PAGE_SIZE)) });
}
