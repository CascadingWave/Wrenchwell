import { HttpClient } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnDestroy, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { MainAction } from '../../shell/table/main-action';
import { StatusBadge } from '../../shell/table/status-badge';
import { StateBanner } from '../../shell/ui';
import { downloadCsv } from './pm-csv';
import { PmScheduleSummary, PmWorkerStatus, oneZone, stateText, stateTone } from './pm-models';
import { pm } from './strings';

/**
 * scr-pm-list (/scheduling/pm; PMS-01, PMS-09): the PM schedules of the caller's sites with the mockup's columns PM schedule / Name
 * (Regulated chip) / Trigger / Targets / Next due (with the zone label; the latest allowed date beside it for a regulated PM) / Status.
 * The Status filter asks the server (?state=); its default hides retired schedules (mockup "All except Retired", worded so it never
 * reads as the Retired choice); Search asks the server (?q=, debounced). "Add PM schedule" needs scheduling.create; without it the main
 * action is disabled with the reason beside it (PMS-01 AC6). At phone width each row reads as a card (PMS-01 AC7).
 * Run 4 R3b (spec 7.2): a warning banner "PM generation has not run since <time>" when the worker heartbeat is stale (GET worker-status).
 * Run 4 R4b (PMS-18, K61): "Import CSV" (a link to /scheduling/pm/import, scheduling.create) and "Export CSV" (scheduling.export: the
 * server writes the file for the current search and status filter; saved through a blob link, the name from Content-Disposition or
 * pm-schedules.csv). Without the permission each is disabled with its reason beside it.
 */
@Component({
  selector: 'ww-pm-list',
  imports: [RouterLink, MainAction, StatusBadge, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    .pm-latest{display:block;font-size:.875rem;color:var(--ww-mid)}
    .pm-head-actions{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:flex-start;justify-content:flex-end}
    .pm-csv{display:flex;flex-direction:column;gap:2px;max-width:16rem}
    @media (max-width:600px){
      .pm-table thead{position:absolute;width:1px;height:1px;overflow:hidden;clip:rect(0 0 0 0)}
      .pm-table,.pm-table tbody,.pm-table tr,.pm-table td{display:block;width:100%}
      .pm-table tr{border:1px solid var(--ww-border);border-radius:var(--ww-r1);padding:var(--ww-s2) var(--ww-s3);margin-bottom:var(--ww-s2)}
      .pm-table td{border:0;padding:2px 0}
      .pm-table td[data-label]::before{content:attr(data-label) ": ";color:var(--ww-mid);font-size:.875rem}
    }
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="pm-head-actions">
        <div class="pm-csv">
          @if (canCreate) { <a class="ww-btn" routerLink="/scheduling/pm/import">{{ x.import }}</a> }
          @else { <button type="button" class="ww-btn" disabled aria-describedby="pl-imp-why">{{ x.import }}</button><span class="ww-btn-why" id="pl-imp-why">{{ x.importWhy }}</span> }
        </div>
        <div class="pm-csv">
          @if (canExport) { <button type="button" class="ww-btn" [disabled]="exporting()" (click)="exportCsv()">{{ x.export }}</button> }
          @else { <button type="button" class="ww-btn" disabled aria-describedby="pl-exp-why">{{ x.export }}</button><span class="ww-btn-why" id="pl-exp-why">{{ x.exportWhy }}</span> }
        </div>
        <ww-main-action [label]="s.add" [link]="canCreate ? '/scheduling/pm/new' : null" [disabledReason]="canCreate ? '' : s.addWhy" />
      </div>
    </div>
    @if (exporting()) { <p class="ww-loading" role="status">{{ x.exporting }}</p> }
    @if (exportError(); as f) {
      <div class="ww-banner ww-banner--error" role="alert" id="pl-exp-fail" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
        <div><h2>{{ x.exportFailed }}</h2><p>{{ f }}</p></div></div>
    }
    @if (worker(); as ws) { @if (ws.stale) {
      <div class="ww-banner ww-banner--hold" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
        <div><h2>{{ staleText(ws) }}</h2><p>{{ w.body }}</p></div></div>
    }
    @if (canView && ws.unresolvableZoneSiteIds?.length) {
      <div class="ww-banner ww-banner--hold" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
        <div><h2>{{ zonesText(ws) }}</h2><p>{{ w.zonesBody }} <a routerLink="/scheduling/time-zone">{{ w.zonesLink }}</a></p></div></div>
    } }
    <form class="ww-filters" role="search" [attr.aria-label]="s.filtersLabel" (submit)="$event.preventDefault(); load()">
      <div class="ww-field"><label for="pl-q">{{ s.search }} <span class="ww-req">{{ c.opt }}</span></label>
        <input class="ww-input" id="pl-q" type="search" [placeholder]="s.searchHint" [value]="q()" (input)="typed($any($event.target).value)"
          (keydown.enter)="$event.preventDefault(); load()" /></div>
      <div class="ww-field"><label for="pl-st">{{ s.status }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="pl-st" (change)="setState($any($event.target).value)">
          <option value="" [selected]="state() === ''">{{ s.current }}</option>
          @for (x of states; track x) { <option [value]="x" [selected]="state() === x">{{ stateText(x) }}</option> }
          <option value="*" [selected]="state() === '*'">{{ s.all }}</option>
        </select></div>
      <div class="ww-check"><input type="checkbox" id="pl-reg" [checked]="regulatedOnly()" (change)="setRegulated($any($event.target).checked)" />
        <label for="pl-reg">{{ s.regulatedOnly }}</label></div>
    </form>
    @if (error(); as e) {
      @if (e.kind === 'denied') {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
      } @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    } @else if (rows(); as list) {
      @if (!list.length) {
        @if (filtered()) {
          <div class="ww-empty"><h2>{{ s.noMatch }}</h2><p>{{ s.noMatchBody }}</p>
            <div class="ww-actions" style="justify-content:center"><button type="button" class="ww-btn" (click)="clear()">{{ s.clear }}</button></div></div>
        } @else {
          <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p>
            @if (canCreate) { <div class="ww-actions" style="justify-content:center"><a class="ww-btn ww-btn--primary" routerLink="/scheduling/pm/new">{{ s.add }}</a></div> }</div>
        }
      } @else {
        @let zone = zoneOf(list);
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table pm-table"><caption class="ww-sr">{{ s.title }}</caption>
          <thead><tr><th scope="col">{{ s.number }}</th><th scope="col">{{ s.name }}</th><th scope="col">{{ s.trigger }}</th><th scope="col">{{ s.targets }}</th>
            <th scope="col">{{ zone ? nextDueHead(zone) : s.nextDue }}</th><th scope="col">{{ s.state }}</th></tr></thead>
          <tbody>@for (p of list; track p.id) {
            <tr><td><a class="ww-rec" [routerLink]="['/scheduling/pm', p.id]">{{ p.number }}</a></td>
              <td>{{ p.name }} @if (p.regulated) { <span class="ww-chip ww-chip--warning">{{ s.regulated }}</span> }</td>
              <td [attr.data-label]="s.trigger">{{ p.triggerSummary || c.dash }}</td>
              <td [attr.data-label]="s.targets">{{ targetsText(p.targetCount) }}</td>
              <td [attr.data-label]="s.nextDue">@if (p.nextDue) { {{ p.nextDue }}@if (!zone || narrow) { {{ ' ' + (p.nextDueTimeZone ?? '') }} }
                  @if (p.latestAllowed) { <span class="pm-latest">{{ latestText(p.latestAllowed) }}</span> } }
                @else { {{ p.state === 'draft' ? s.notGenerated : c.dash }} }</td>
              <td><ww-status-badge [label]="stateText(p.state)" [tone]="tone(p.state)" /></td></tr>
          }</tbody></table>
          <div class="ww-listfoot"><span role="status">{{ countText(list.length) }}</span>@if (zone) { <span>{{ zoneFoot(zone) }}</span> }</div></div>
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
    }
  `,
})
export class PmList implements OnInit, OnDestroy {
  readonly s = pm.list;
  readonly x = pm.csv;
  readonly w = pm.worker;
  readonly c = pm.common;
  readonly states = ['draft', 'active', 'suspended', 'retired'];
  private readonly api = inject(Api);
  private readonly title = inject(Title);
  private readonly http = inject(HttpClient);
  private readonly session = inject(Session);
  readonly canCreate = this.session.can('scheduling.create');
  readonly canExport = this.session.can('scheduling.export');
  readonly canView = this.session.can('scheduling.view');
  readonly exporting = signal(false);
  readonly exportError = signal<string | null>(null);
  /** At phone width the zone label is repeated in each card (the header is hidden there). */
  readonly narrow = typeof window !== 'undefined' && typeof window.matchMedia === 'function' && window.matchMedia('(max-width:600px)').matches;
  readonly q = signal('');
  readonly state = signal('');
  readonly regulatedOnly = signal(false);
  readonly items = signal<PmScheduleSummary[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly worker = signal<PmWorkerStatus | null>(null);
  readonly filtered = computed(() => !!this.q().trim() || this.state() !== '' || this.regulatedOnly());
  /** The rows shown: the default view leaves retired schedules out; "Regulated only" narrows the answer. */
  readonly rows = computed(() => {
    const list = this.items();
    if (!list) return null;
    return list.filter((p) => (this.state() !== '' || p.state !== 'retired') && (!this.regulatedOnly() || p.regulated));
  });
  private timer: ReturnType<typeof setTimeout> | null = null;
  private seq = 0;
  stateText = stateText;
  tone = stateTone;
  zoneOf = (list: PmScheduleSummary[]) => oneZone(list.filter((p) => p.nextDue).map((p) => p.nextDueTimeZone));
  nextDueHead = (zone: string) => fmt(this.s.nextDueZone, { zone });
  zoneFoot = (zone: string) => fmt(this.s.zoneFoot, { zone });
  latestText = (date: string) => fmt(this.s.latest, { date });
  targetsText = (n: number) => (n === 1 ? this.s.targetOne : fmt(this.s.targetCount, { count: n }));
  countText = (n: number) => (n === 1 ? this.s.countOne : fmt(this.s.count, { count: n }));
  zonesText = (ws: PmWorkerStatus) => fmt(this.w.zones, { count: ws.unresolvableZoneSiteIds?.length ?? 0 });
  /** The last sweep as an instant in UTC (a server time, not a site date). */
  staleText = (ws: PmWorkerStatus) => (ws.lastSweepAt ? fmt(this.w.stale, { time: `${new Date(ws.lastSweepAt).toISOString().slice(0, 16).replace('T', ' ')} UTC` }) : this.w.never);

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.load();
    // the heartbeat banner is advisory: a failed read shows nothing rather than an error on the list
    this.api.get<PmWorkerStatus>('/scheduling/pm/worker-status').then((r) => this.worker.set(r), () => this.worker.set(null));
  }

  ngOnDestroy(): void {
    if (this.timer) clearTimeout(this.timer);
  }

  typed(value: string): void {
    this.q.set(value);
    if (this.timer) clearTimeout(this.timer);
    this.timer = setTimeout(() => void this.load(), 300);
  }

  setState(value: string): void {
    this.state.set(value);
    void this.load();
  }

  setRegulated(on: boolean): void {
    this.regulatedOnly.set(on);
    void this.load();
  }

  clear(): void {
    this.q.set('');
    this.state.set('');
    this.regulatedOnly.set(false);
    void this.load();
  }

  /** The server's filters of the list and the export: the status choice (state=all for "All"), the search and "Regulated only". */
  private filters(forExport = false): { state: string | null; q: string | null; regulated: string | null } {
    const st = this.state();
    // the list answers every state when no state is sent; the export's default is the list's default view, so "All" is state=all there
    const state = st === '*' ? (forExport ? 'all' : null) : st || null;
    return { state, q: this.q().trim() || null, regulated: this.regulatedOnly() ? 'true' : null };
  }

  /** PMS-18: the server writes the CSV of the PM schedules the current filters select (formula cells neutralised there). */
  async exportCsv(): Promise<void> {
    if (!this.canExport || this.exporting()) return;
    this.exporting.set(true);
    this.exportError.set(null);
    try {
      await downloadCsv(this.http, '/scheduling/pm/export', this.filters(true), 'pm-schedules.csv');
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.exportError.set(x.problem?.detail ?? x.message);
      setTimeout(() => document.getElementById('pl-exp-fail')?.focus());
    } finally {
      this.exporting.set(false);
    }
  }

  async load(): Promise<void> {
    if (this.timer) clearTimeout(this.timer);
    const mine = ++this.seq;
    this.error.set(null);
    try {
      const r = await this.api.get<{ items: PmScheduleSummary[] }>('/scheduling/pm', this.filters());
      if (mine === this.seq) this.items.set(r.items ?? []);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (mine === this.seq) this.error.set(x);
    }
  }
}
