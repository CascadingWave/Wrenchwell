import { HttpClient } from '@angular/common/http';
import { ChangeDetectionStrategy, ChangeDetectorRef, Component, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { Icon } from '../../shell/icons';
import { StatusBadge } from '../../shell/table/status-badge';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { InsExistingDialog } from './ins-existing';
import {
  INS_STATES, InspectionList, InspectionListItem, InspectionTiles, InspectionView, PreuseCheckDue, insStateText, insStateTone, itemsOf, preuseStatusText, resultText,
  subjectText,
} from './ins-models';
import { ins } from './ins-strings';
import { downloadCsv } from './pm-csv';
import { PmScheduleSummary, oneZone, stateText, stateTone } from './pm-models';

type Tab = 'tracker' | 'preuse' | 'routes';
const TABS: Tab[] = ['tracker', 'preuse', 'routes'];
const WITHIN = ['30', '60', '90'];

/**
 * scr-ins-tracker-list (/scheduling/inspections; WOM-50, PMS-21, PMS-22 AC5/AC6, PMS-23, PMS-24; forks K79, K81, K82, K87, K88). Rulings
 * F30-F35: the mockup's layout (heading "Inspection tracker", State filter, the table with expiry, asset, inspection, authority, last result
 * and state) with the binding spec fields in the nearest place: tabs Tracker / Pre-use checks / Routes, the count tiles (due and certificates
 * expiring in 30/60/90 days, from the server with its formula text), the "Due within" and "Expiring within" filters (asked of the server),
 * the State filter offering states only (Overdue, Expiring and Expired are flags: words with an icon beside the state, never a state),
 * "Add existing certificate" (dialog ins-existing, scheduling.create) and "Export CSV" (scheduling.export; the server writes the file for the
 * current filters, saved through a blob link). The Pre-use checks tab lists today's and recent checks (Due / Done / Not done / Defect with
 * the defect order); the Routes tab lists the route PMs (GET /scheduling/pm?kind=route) with "New route". At phone width rows read as cards.
 */
@Component({
  selector: 'ww-ins-list',
  imports: [RouterLink, StatusBadge, StateBanner, Icon, InsExistingDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    .ins-head-actions{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:flex-start;justify-content:flex-end}
    .ins-act{display:flex;flex-direction:column;gap:2px;max-width:16rem}
    .ins-tabs{display:flex;flex-wrap:wrap;border-bottom:1px solid var(--ww-border);margin-bottom:var(--ww-s4)}
    .ins-tabs button{all:unset;box-sizing:border-box;display:inline-flex;align-items:center;min-height:44px;padding:0 var(--ww-s4);color:var(--ww-ink);cursor:pointer;border-bottom:3px solid transparent}
    .ins-tabs button[aria-selected="true"]{color:var(--ww-brand-dark);font-weight:600;border-bottom-color:var(--ww-brand-dark)}
    .ins-tabs button:focus-visible{outline:2px solid var(--ww-focus);outline-offset:-2px}
    .ins-tiles{display:grid;grid-template-columns:repeat(auto-fill,minmax(min(100%,9.5rem),1fr));gap:var(--ww-s2);margin:0 0 var(--ww-s2);padding:0;list-style:none}
    .ins-tile{display:flex;flex-direction:column;align-items:flex-start;gap:2px;width:100%;min-height:44px;text-align:left;padding:var(--ww-s2) var(--ww-s3);
      border:1px solid var(--ww-border);border-radius:var(--ww-r1);background:var(--ww-surface);color:var(--ww-ink);cursor:pointer;font:inherit}
    .ins-tile[aria-pressed="true"]{border-color:var(--ww-brand-dark);box-shadow:inset 0 0 0 1px var(--ww-brand-dark)}
    .ins-tile b{font-size:1.5rem;line-height:1.2}
    .ins-flags{display:inline-flex;flex-wrap:wrap;gap:var(--ww-s1);margin-left:var(--ww-s1)}
    td{overflow-wrap:anywhere}
    @media (max-width:600px){
      .ins-table thead{position:absolute;width:1px;height:1px;overflow:hidden;clip:rect(0 0 0 0)}
      .ins-table,.ins-table tbody,.ins-table tr,.ins-table td{display:block;width:100%}
      .ins-table tr{border:1px solid var(--ww-border);border-radius:var(--ww-r1);padding:var(--ww-s2) var(--ww-s3);margin-bottom:var(--ww-s2)}
      .ins-table td{border:0;padding:2px 0}
      .ins-table td[data-label]::before{content:attr(data-label) ": ";color:var(--ww-mid);font-size:.875rem}
    }
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ c.inspections }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="ins-head-actions">
        <div class="ins-act">
          @if (canExport) { <button type="button" class="ww-btn" [disabled]="exporting()" (click)="exportCsv()">{{ s.export }}</button> }
          @else { <button type="button" class="ww-btn" disabled aria-describedby="il-exp-why">{{ s.export }}</button><span class="ww-btn-why" id="il-exp-why">{{ s.exportWhy }}</span> }
        </div>
        <div class="ins-act">
          @if (canCreate) { <a class="ww-btn" routerLink="/scheduling/pm/new">{{ s.newRequirement }}</a> }
          @else { <button type="button" class="ww-btn" disabled aria-describedby="il-new-why">{{ s.newRequirement }}</button><span class="ww-btn-why" id="il-new-why">{{ s.newRequirementWhy }}</span> }
        </div>
        <div class="ins-act">
          @if (canCreate) { <button type="button" class="ww-btn ww-btn--primary" id="il-add" (click)="openExisting()">{{ s.addExisting }}</button> }
          @else { <button type="button" class="ww-btn ww-btn--primary" disabled aria-describedby="il-add-why">{{ s.addExisting }}</button><span class="ww-btn-why" id="il-add-why">{{ s.addExistingWhy }}</span> }
        </div>
      </div>
    </div>
    <p class="ww-hint">{{ s.statePath }}</p>
    @if (exporting()) { <p class="ww-loading" role="status">{{ s.exporting }}</p> }
    @if (exportError(); as f) {
      <div class="ww-banner ww-banner--error" role="alert" id="il-exp-fail" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
        <div><h2>{{ s.exportFailed }}</h2><p>{{ f }}</p></div></div>
    }
    <div class="ins-tabs" role="tablist" [attr.aria-label]="s.tabs">
      @for (t of tabs; track t) {
        <button type="button" role="tab" [id]="'il-tab-' + t" aria-controls="il-panel" [attr.aria-selected]="tab() === t" [attr.tabindex]="tab() === t ? 0 : -1"
          (click)="choose(t)" (keydown)="tabKey($event)">{{ tabLabel(t) }}</button>
      }
    </div>
    <div id="il-panel" role="tabpanel" [attr.aria-labelledby]="'il-tab-' + tab()">
      @if (tab() === 'tracker') {
        @if (tiles(); as tl) {
          <section [attr.aria-label]="s.tilesLabel">
            <ul class="ins-tiles">
              @for (n of within; track n) {
                <li><button type="button" class="ins-tile" [attr.aria-pressed]="dueWithin() === n" (click)="setDue(dueWithin() === n ? '' : n)">
                  <b>{{ dueCount(tl, n) }}</b><span>{{ ' ' + dueLabel(n) }}</span></button></li>
              }
              @for (n of within; track n) {
                <li><button type="button" class="ins-tile" [attr.aria-pressed]="expiringWithin() === n" (click)="setExpiring(expiringWithin() === n ? '' : n)">
                  <b>{{ expCount(tl, n) }}</b><span>{{ ' ' + expLabel(n) }}</span></button></li>
              }
            </ul>
            @if (tl.formulaText) { <p class="ww-hint">{{ tl.formulaText }}</p> }
          </section>
        }
        <form class="ww-filters" role="search" [attr.aria-label]="s.filtersLabel" (submit)="$event.preventDefault(); load()">
          <div class="ww-field"><label for="il-state">{{ s.state }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="il-state" (change)="setState($any($event.target).value)">
              <option value="" [selected]="!state()">{{ s.allStates }}</option>
              @for (x of states; track x) { <option [value]="x" [selected]="state() === x">{{ stateWord(x) }}</option> }
            </select></div>
          <div class="ww-field"><label for="il-due">{{ s.dueWithin }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="il-due" (change)="setDue($any($event.target).value)">
              <option value="" [selected]="!dueWithin()">{{ s.anyTime }}</option>
              @for (n of within; track n) { <option [value]="n" [selected]="dueWithin() === n">{{ daysText(n) }}</option> }
            </select></div>
          <div class="ww-field"><label for="il-exp">{{ s.expiringWithin }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="il-exp" (change)="setExpiring($any($event.target).value)">
              <option value="" [selected]="!expiringWithin()">{{ s.anyTime }}</option>
              @for (n of within; track n) { <option [value]="n" [selected]="expiringWithin() === n">{{ daysText(n) }}</option> }
            </select></div>
          <div class="ww-field"><label for="il-auth">{{ s.authority }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="il-auth" type="search" maxlength="200" [placeholder]="s.authorityHint" [value]="authority()" (input)="typed($any($event.target).value)"
              (keydown.enter)="$event.preventDefault(); load()" /></div>
        </form>
        @if (error(); as e) {
          @if (e.kind === 'denied') {
            <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
              <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
          } @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
        } @else if (items(); as list) {
          @if (!list.length) {
            @if (filtered()) {
              <div class="ww-empty"><h2>{{ s.noMatch }}</h2><p>{{ s.noMatchBody }}</p>
                <div class="ww-actions" style="justify-content:center"><button type="button" class="ww-btn" (click)="clear()">{{ s.clear }}</button></div></div>
            } @else { <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p></div> }
          } @else {
            @let zone = zoneOf(list);
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table ins-table"><caption class="ww-sr">{{ s.title }}</caption>
              <thead><tr><th scope="col">{{ s.number }}</th><th scope="col">{{ s.subject }}</th><th scope="col">{{ s.requirement }}</th><th scope="col">{{ s.authorityCol }}</th>
                <th scope="col">{{ zone ? dueHead(zone) : s.dueCol }}</th><th scope="col">{{ s.expires }}</th><th scope="col">{{ s.validThrough }}</th>
                <th scope="col">{{ s.lastResult }}</th><th scope="col">{{ s.stateCol }}</th></tr></thead>
              <tbody>@for (i of list; track i.id) {
                <tr><td><a class="ww-rec" [routerLink]="['/scheduling/inspections', i.id]">{{ i.number }}</a></td>
                  <td [attr.data-label]="s.subject">{{ subject(i) }}</td>
                  <td [attr.data-label]="s.requirement">{{ i.requirementName || c.dash }}@if (i.source === 'entered') { <span class="ww-chip ww-chip--neutral">{{ s.entered }}</span> }</td>
                  <td [attr.data-label]="s.authorityCol">{{ i.authority || c.dash }}</td>
                  <td [attr.data-label]="s.dueCol">{{ i.dueLocalDate || c.dash }}@if (i.dueLocalDate && (!zone || narrow)) { {{ ' ' + i.siteTzId }} }</td>
                  <td [attr.data-label]="s.expires">{{ i.certificateExpiryLocalDate || c.dash }}</td>
                  <td [attr.data-label]="s.validThrough">{{ i.validThroughLocalDate || c.dash }}</td>
                  <td [attr.data-label]="s.lastResult">{{ lastResult(i) }}</td>
                  <td [attr.data-label]="s.stateCol">{{ ' ' }}<ww-status-badge [label]="stateWord(i.state)" [tone]="tone(i.state)" />{{ ' ' }}
                    @if (i.overdue || i.expiring || i.expired) {
                      <span class="ins-flags">{{ ' ' }}
                        @if (i.overdue) { <span class="ww-chip ww-chip--danger"><ww-icon name="clock" cls="ww-ico--sm" />{{ f.overdue }}</span> }
                        @if (i.expiring) { <span class="ww-chip ww-chip--warning"><ww-icon name="alert" cls="ww-ico--sm" />{{ f.expiring }}</span> }
                        @if (i.expired) { <span class="ww-chip ww-chip--danger"><ww-icon name="x" cls="ww-ico--sm" />{{ f.expired }}</span> }
                      </span>
                    }</td></tr>
              }</tbody></table>
              <div class="ww-listfoot"><span role="status">{{ countText(list.length) }}</span>@if (zone) { <span>{{ zoneFoot(zone) }}</span> }</div></div>
          }
        } @else {
          <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
        }
      } @else if (tab() === 'preuse') {
        @if (preuseError(); as e) { <ww-state [error]="e" [what]="p.what" (retry)="loadPreuse()" /> }
        @else if (preuse(); as list) {
          @if (!list.length) { <div class="ww-empty"><h2>{{ p.empty }}</h2><p>{{ p.emptyBody }}</p></div> }
          @else {
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table ins-table"><caption class="ww-sr">{{ p.caption }}</caption>
              <thead><tr><th scope="col">{{ p.day }}</th><th scope="col">{{ p.asset }}</th><th scope="col">{{ p.check }}</th><th scope="col">{{ p.status }}</th>
                <th scope="col">{{ p.action }}</th></tr></thead>
              <tbody>@for (r of list; track r.cycleId) {
                <tr><td [attr.data-label]="p.day">{{ r.dayLocalDate }} {{ r.siteTzId }}</td>
                  <td [attr.data-label]="p.asset">{{ r.assetLabel || c.dash }}</td>
                  <td [attr.data-label]="p.check">{{ r.pmNumber }} {{ r.pmName }}</td>
                  <td [attr.data-label]="p.status">{{ ' ' }}<ww-status-badge [label]="preuseWord(r.status)" [tone]="preuseTone(r.status)" />{{ ' ' }}</td>
                  <td [attr.data-label]="p.action">
                    @if (r.status === 'due') { <a class="ww-btn ww-btn-sm" [routerLink]="['/scheduling/inspections/preuse', r.cycleId]" [attr.aria-label]="openName(r)">{{ p.open }}</a> }
                    @if (r.defectWorkOrderId) { <a class="ww-rec" [routerLink]="['/work-orders', r.defectWorkOrderId]">{{ defectText(r) }}</a> }
                    @if (r.status !== 'due' && !r.defectWorkOrderId) { {{ c.dash }} }</td></tr>
              }</tbody></table>
              <div class="ww-listfoot"><span role="status">{{ list.length === 1 ? p.countOne : fmtCount(p.count, list.length) }}</span></div></div>
          }
        } @else {
          <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ p.loading }}</div></div>
        }
      } @else {
        <div class="ww-actions" style="justify-content:flex-end;margin-bottom:var(--ww-s3)">
          @if (canCreate) { <a class="ww-btn ww-btn--primary" routerLink="/scheduling/routes/new">{{ r.newRoute }}</a> }
          @else { <button type="button" class="ww-btn ww-btn--primary" disabled aria-describedby="il-rt-why">{{ r.newRoute }}</button><span class="ww-btn-why" id="il-rt-why">{{ r.newRouteWhy }}</span> }
        </div>
        @if (routesError(); as e) { <ww-state [error]="e" [what]="r.what" (retry)="loadRoutes()" /> }
        @else if (routes(); as list) {
          @if (!list.length) { <div class="ww-empty"><h2>{{ r.empty }}</h2><p>{{ r.emptyBody }}</p></div> }
          @else {
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table ins-table"><caption class="ww-sr">{{ r.caption }}</caption>
              <thead><tr><th scope="col">{{ r.number }}</th><th scope="col">{{ r.name }}</th><th scope="col">{{ r.stops }}</th><th scope="col">{{ r.trigger }}</th>
                <th scope="col">{{ r.nextDue }}</th><th scope="col">{{ r.status }}</th></tr></thead>
              <tbody>@for (x of list; track x.id) {
                <tr><td><a class="ww-rec" [routerLink]="['/scheduling/routes', x.id]">{{ x.number }}</a></td>
                  <td [attr.data-label]="r.name">{{ x.name }}</td>
                  <td [attr.data-label]="r.stops">{{ x.targetCount === 1 ? r.stopOne : fmtCount(r.stopCount, x.targetCount) }}</td>
                  <td [attr.data-label]="r.trigger">{{ x.triggerSummary || c.dash }}</td>
                  <td [attr.data-label]="r.nextDue">@if (x.nextDue) { {{ x.nextDue }} {{ x.nextDueTimeZone ?? '' }} } @else { {{ c.dash }} }</td>
                  <td>{{ ' ' }}<ww-status-badge [label]="pmStateText(x.state)" [tone]="pmTone(x.state)" />{{ ' ' }}</td></tr>
              }</tbody></table></div>
          }
        } @else {
          <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ r.loading }}</div></div>
        }
      }
    </div>
    @if (existingOpen()) { <ww-ins-existing-dialog (done)="added($event)" (closed)="closeExisting()" /> }
  `,
})
export class InsList implements OnInit, OnDestroy {
  readonly s = ins.list;
  readonly p = ins.preuseTab;
  readonly r = ins.routesTab;
  readonly c = ins.common;
  readonly f = ins.flags;
  readonly tabs = TABS;
  readonly within = WITHIN;
  readonly states = INS_STATES;
  private readonly api = inject(Api);
  private readonly http = inject(HttpClient);
  private readonly title = inject(Title);
  private readonly session = inject(Session);
  private readonly toast = inject(Toast);
  private readonly cdr = inject(ChangeDetectorRef);
  readonly canCreate = this.session.can('scheduling.create');
  readonly canExport = this.session.can('scheduling.export');
  readonly narrow = typeof window !== 'undefined' && typeof window.matchMedia === 'function' && window.matchMedia('(max-width:600px)').matches;

  readonly tab = signal<Tab>('tracker');
  readonly state = signal('');
  readonly dueWithin = signal('');
  readonly expiringWithin = signal('');
  readonly authority = signal('');
  readonly items = signal<InspectionListItem[] | null>(null);
  readonly tiles = signal<InspectionTiles | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly preuse = signal<PreuseCheckDue[] | null>(null);
  readonly preuseError = signal<ApiError | null>(null);
  readonly routes = signal<PmScheduleSummary[] | null>(null);
  readonly routesError = signal<ApiError | null>(null);
  readonly exporting = signal(false);
  readonly exportError = signal<string | null>(null);
  readonly existingOpen = signal(false);
  readonly filtered = computed(() => !!(this.state() || this.dueWithin() || this.expiringWithin() || this.authority().trim()));
  private timer: ReturnType<typeof setTimeout> | null = null;
  private seq = 0;

  tabLabel = (t: Tab) => (t === 'tracker' ? this.s.tracker : t === 'preuse' ? this.s.preuse : this.s.routes);
  stateWord = insStateText;
  tone = insStateTone;
  pmStateText = stateText;
  pmTone = stateTone;
  subject = subjectText;
  preuseWord = preuseStatusText;
  preuseTone = (st: string) => (st === 'done' ? 'success' : st === 'due' ? 'warning' : st === 'defect' ? 'danger' : 'neutral') as 'success' | 'warning' | 'danger' | 'neutral';
  zoneOf = (list: InspectionListItem[]) => oneZone(list.map((i) => i.siteTzId));
  dueHead = (zone: string) => fmt(this.s.dueZone, { zone });
  zoneFoot = (zone: string) => fmt(this.s.zoneFoot, { zone });
  daysText = (n: string) => fmt(this.s.days, { n });
  dueLabel = (n: string) => fmt(this.s.due, { n });
  expLabel = (n: string) => fmt(this.s.expiring, { n });
  dueCount = (t: InspectionTiles, n: string) => (n === '30' ? t.due30 : n === '60' ? t.due60 : t.due90);
  expCount = (t: InspectionTiles, n: string) => (n === '30' ? t.expiring30 : n === '60' ? t.expiring60 : t.expiring90);
  countText = (n: number) => (n === 1 ? this.s.countOne : fmt(this.s.count, { count: n }));
  fmtCount = (pattern: string, n: number) => fmt(pattern, { count: n });
  openName = (x: PreuseCheckDue) => fmt(this.p.openName, { asset: x.assetLabel ?? x.pmName });
  defectText = (x: PreuseCheckDue) => fmt(this.p.defectOrder, { number: x.defectWorkOrderNumber ?? '' });
  lastResult = (i: InspectionListItem) => (i.result ? fmt(this.s.resultOn, { result: resultText(i.result), date: i.performedLocalDate ?? '' }).trim() : this.c.dash);

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.load();
  }

  ngOnDestroy(): void {
    if (this.timer) clearTimeout(this.timer);
  }

  choose(t: Tab): void {
    this.tab.set(t);
    if (t === 'preuse') void this.loadPreuse();
    else if (t === 'routes') void this.loadRoutes();
    else void this.load();
  }

  tabKey(e: KeyboardEvent): void {
    const i = TABS.indexOf(this.tab());
    let next = i;
    if (e.key === 'ArrowRight') next = (i + 1) % TABS.length;
    else if (e.key === 'ArrowLeft') next = (i + TABS.length - 1) % TABS.length;
    else if (e.key === 'Home') next = 0;
    else if (e.key === 'End') next = TABS.length - 1;
    else return;
    e.preventDefault();
    this.choose(TABS[next]);
    setTimeout(() => document.getElementById(`il-tab-${TABS[next]}`)?.focus());
  }

  setState(v: string): void {
    this.state.set(v);
    void this.load();
  }

  setDue(v: string): void {
    this.dueWithin.set(v);
    void this.load();
  }

  setExpiring(v: string): void {
    this.expiringWithin.set(v);
    void this.load();
  }

  typed(v: string): void {
    this.authority.set(v);
    if (this.timer) clearTimeout(this.timer);
    this.timer = setTimeout(() => void this.load(), 300);
  }

  clear(): void {
    this.state.set('');
    this.dueWithin.set('');
    this.expiringWithin.set('');
    this.authority.set('');
    void this.load();
  }

  /** The server's filters of the Tracker tab and its export. */
  private filters(): Record<string, string | null> {
    return {
      tab: 'tracker', state: this.state() || null, dueWithin: this.dueWithin() || null, expiringWithin: this.expiringWithin() || null,
      authority: this.authority().trim() || null,
    };
  }

  async load(): Promise<void> {
    if (this.timer) clearTimeout(this.timer);
    const mine = ++this.seq;
    this.error.set(null);
    try {
      const res = await this.api.get<InspectionList>('/scheduling/inspections', this.filters());
      if (mine !== this.seq) return;
      this.items.set(res.items ?? []);
      if (res.tiles) this.tiles.set(res.tiles);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (mine === this.seq) this.error.set(x);
    }
  }

  async loadPreuse(): Promise<void> {
    this.preuseError.set(null);
    try {
      this.preuse.set(itemsOf<PreuseCheckDue>(await this.api.get<unknown>('/scheduling/inspections/preuse')));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.preuseError.set(x);
    }
  }

  async loadRoutes(): Promise<void> {
    this.routesError.set(null);
    try {
      const res = await this.api.get<unknown>('/scheduling/pm', { kind: 'route' });
      this.routes.set(itemsOf<PmScheduleSummary>(res).filter((x) => x.kind === 'route'));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.routesError.set(x);
    }
  }

  /** The server writes the CSV of the inspections the current filters select (formula cells neutralised there; audited). */
  async exportCsv(): Promise<void> {
    if (!this.canExport || this.exporting()) return;
    this.exporting.set(true);
    this.exportError.set(null);
    try {
      await downloadCsv(this.http, '/scheduling/inspections/export', this.filters(), 'inspections.csv');
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.exportError.set(x.problem?.detail ?? x.message);
      setTimeout(() => document.getElementById('il-exp-fail')?.focus());
    } finally {
      this.exporting.set(false);
    }
  }

  openExisting(): void {
    this.existingOpen.set(true);
    this.cdr.detectChanges();
  }

  closeExisting(): void {
    this.existingOpen.set(false);
  }

  added(v: InspectionView): void {
    this.existingOpen.set(false);
    this.toast.show(fmt(ins.existing.added, { number: v.certificateNumber ?? v.number }));
    void this.load();
  }
}
