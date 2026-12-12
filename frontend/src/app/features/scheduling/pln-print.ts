import { HttpClient } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { StateBanner } from '../../shell/ui';
import { todayIn } from '../assets/models';
import { SiteOption, sitesOf } from './models';
import { BoardCard, BoardResponse, BoardRow, BoardRows, addDays, hoursText, localDateOf, localTimeOf, weekdayIndex } from './pln-models';
import { pl6 } from './pln-strings';
import { pl7 } from './pln-strings-r6b';
import { downloadCsv } from './pm-csv';

const isDate = (v: string | null | undefined): v is string => !!v && /^\d{4}-\d{2}-\d{2}$/.test(v);
const ROWS: BoardRows[] = ['people', 'crews', 'locations'];

/**
 * scr-pln-print (/scheduling/print; PLN-11 AC1, AC3, AC5; spec 7.10; K123, K127): a printable week of the schedule board (GET /scheduling/board
 * with view week and the filters inherited from the query parameters date, rows and siteId), one row per person, crew or location, each day
 * with its cards (local start time, number and, when chosen, the title) and the day's scheduled hours; times local to the site with the zone
 * named. Print calls the browser's print; every control sits in a .ww-noprint block (the print stylesheet hides it). Download CSV
 * (scheduling.export) asks the server's print.csv with the same filters; without the permission it is disabled with the reason. Include costs
 * is offered only with work_orders.view_costs (it adds the cost columns to the CSV).
 */
@Component({
  selector: 'ww-pln-print',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;min-width:0}
    .pp-card{display:block;font-size:13px;margin-bottom:4px;overflow-wrap:anywhere}
    .pp-hours{display:block;font-size:12px;color:var(--ww-mid)}
    .pp-head{margin-top:var(--ww-s4)}
    .ww-check{display:flex;gap:var(--ww-s2);align-items:center;min-height:44px}
    @media print{
      :host .ww-tablewrap{overflow:visible}
      :host .ww-table{font-size:11px}
      :host .ww-table td,:host .ww-table th{padding:4px}
    }
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/scheduling/board">{{ c.crumb }}</a></li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub ww-noprint">{{ s.intro }}</p></div></div>
    <div class="ww-noprint">
      <form class="ww-form" role="search" [attr.aria-label]="s.options" (submit)="$event.preventDefault()">
        <div class="ww-field"><label for="pp-site">{{ s.site }} <span class="ww-req">{{ c.req }}</span></label>
          <select class="ww-select" id="pp-site" (change)="pickSite($any($event.target).value)">
            @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="x.id === siteId()">{{ x.name }} ({{ x.timeZone }})</option> }
          </select></div>
        <div class="ww-field"><label for="pp-week">{{ s.week }} <span class="ww-req">{{ c.req }}</span></label>
          <input class="ww-input" id="pp-week" type="date" [value]="date()" aria-describedby="pp-week-h" (change)="setDate($any($event.target).value)"
            (keydown.enter)="$event.preventDefault(); setDate($any($event.target).value)" />
          <span class="ww-hint" id="pp-week-h">{{ zoneHint() }}</span></div>
        <div class="ww-field"><label for="pp-rows">{{ s.rows }} <span class="ww-req">{{ c.req }}</span></label>
          <select class="ww-select" id="pp-rows" (change)="setRows($any($event.target).value)">
            @for (r of rowModes; track r) { <option [value]="r" [selected]="r === rowsMode()">{{ s.rowNames[r] }}</option> }
          </select></div>
        <div class="ww-field"><div class="ww-check"><input type="checkbox" id="pp-titles" [checked]="titles()" (change)="titles.set($any($event.target).checked)" />
          <label for="pp-titles">{{ s.titles }}</label></div></div>
        @if (canCosts) {
          <div class="ww-field"><div class="ww-check"><input type="checkbox" id="pp-costs" [checked]="costs()" (change)="costs.set($any($event.target).checked)" aria-describedby="pp-costs-h" />
            <label for="pp-costs">{{ s.costs }}</label></div><span class="ww-hint" id="pp-costs-h">{{ s.costsHint }}</span></div>
        }
        <div class="ww-formfoot">
          <button class="ww-btn ww-btn--primary" type="button" (click)="print()">{{ s.print }}</button>
          <button class="ww-btn" type="button" [disabled]="!canExport || !siteId()" [attr.aria-describedby]="canExport ? null : 'pp-csv-why'" [attr.title]="canExport ? null : s.csvWhy"
            (click)="csv()">{{ s.csv }}</button>
          @if (!canExport) { <span class="ww-hint" id="pp-csv-why">{{ s.csvWhy }}</span> }
        </div>
      </form>
      @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ f }}</p></div></div> }
      @if (notice(); as n) { <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span><div><p>{{ n }}</p></div></div> }
    </div>
    @if (loadError(); as e) {
      @if (e.kind === 'denied') {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
      } @else { <div class="ww-noprint"><ww-state [error]="e" [what]="s.what" (retry)="load()" /></div> }
    } @else if (noSites()) {
      <div class="ww-empty"><h2>{{ s.noSites }}</h2></div>
    } @else if (board(); as bd) {
      <h2 class="pp-head">{{ heading(bd) }}</h2>
      @if (!bd.cards.length) {
        <div class="ww-empty"><h3>{{ s.empty }}</h3><p>{{ s.emptyBody }}</p></div>
      }
      <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
        <thead><tr><th scope="col">{{ s.rowNames[rowsMode()] }}</th>@for (d of days(bd); track d) { <th scope="col">{{ dayLabel(d) }}</th> }</tr></thead>
        <tbody>@for (row of rows(); track row.key) {
          <tr><th scope="row">{{ row.label }}</th>
            @for (d of days(bd); track d) {
              <td>@for (card of cardsOn(bd, row, d); track card.workOrderId) {
                  <span class="pp-card">{{ timeOf(bd, card) }} {{ bd.siteTzId }} {{ card.number }}@if (titles()) { {{ ' ' + card.title }} }</span>
                }
                @if (hoursOn(bd, row, d); as h) { <span class="pp-hours">{{ h }}</span> }</td>
            }</tr>
        }</tbody></table>
        <div class="ww-listfoot"><span>{{ footText(bd) }}</span><span>{{ zoneFoot() }}</span></div></div>
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ s.loading }}</div></div>
    }
  `,
})
export class PlnPrint implements OnInit {
  readonly s = pl7.print;
  readonly c = pl6.common;
  readonly rowModes = ROWS;
  private readonly api = inject(Api);
  private readonly http = inject(HttpClient);
  private readonly session = inject(Session);
  private readonly title = inject(Title);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  readonly canExport = this.session.can('scheduling.export');
  readonly canCosts = this.session.can('work_orders.view_costs');

  readonly sites = signal<SiteOption[]>([]);
  readonly siteId = signal('');
  readonly noSites = signal(false);
  readonly date = signal('');
  readonly rowsMode = signal<BoardRows>('people');
  readonly titles = signal(true);
  readonly costs = signal(false);
  readonly board = signal<BoardResponse | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly notice = signal<string | null>(null);
  private seq = 0;

  readonly site = computed(() => this.sites().find((x) => x.id === this.siteId()) ?? null);
  readonly zone = computed(() => this.board()?.siteTzId || this.site()?.timeZone || 'UTC');
  readonly zoneHint = computed(() => fmt(this.c.zoneHint, { zone: this.zone() }));
  readonly zoneFoot = computed(() => fmt(this.s.zoneFoot, { zone: this.zone() }));
  readonly rows = computed<BoardRow[]>(() => {
    const bd = this.board();
    if (!bd) return [];
    const keys = new Set(bd.rows.map((r) => r.key));
    const orphan = bd.cards.some((c) => !keys.has(c.rowKey ?? ''));
    return orphan ? [...bd.rows, { key: '', label: this.s.unassigned, kind: 'unassigned', capacity: null, qualifications: null }] : bd.rows;
  });

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    const q = this.route.snapshot.queryParamMap;
    const r = q.get('rows');
    if (r === 'people' || r === 'crews' || r === 'locations') this.rowsMode.set(r);
    const d = q.get('date');
    if (isDate(d)) this.date.set(d);
    void this.init(q.get('siteId') ?? q.get('site'));
  }

  private async init(wanted: string | null): Promise<void> {
    const list = sitesOf(await this.api.get<unknown>('/sites').catch(() => []), this.session.me()?.sites ?? []);
    this.sites.set(list);
    const pick = wanted && list.some((x) => x.id === wanted) ? wanted : list.some((x) => x.id === this.session.siteId()) ? this.session.siteId() : (list[0]?.id ?? '');
    this.siteId.set(pick);
    if (!pick) {
      this.noSites.set(true);
      return;
    }
    if (!this.date()) {
      const today = todayIn(this.site()?.timeZone || 'UTC');
      this.date.set(addDays(today, -weekdayIndex(today)));
    }
    await this.load();
  }

  private filters(): Record<string, string> {
    return { view: 'week', date: this.date(), rows: this.rowsMode(), siteId: this.siteId() };
  }

  async load(): Promise<void> {
    if (!this.siteId()) return;
    const n = ++this.seq;
    this.loadError.set(null);
    try {
      const bd = await this.api.get<BoardResponse>('/scheduling/board', this.filters());
      if (n !== this.seq) return;
      this.board.set({ ...bd, columns: bd.columns ?? [], rows: bd.rows ?? [], cards: bd.cards ?? [], tray: bd.tray ?? [] });
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (n === this.seq) this.loadError.set(x);
    }
  }

  /** The filters stay in the address, so the printed view can be reopened with the same week. */
  private changed(): void {
    void this.router.navigate([], { relativeTo: this.route, queryParams: this.filters(), replaceUrl: true });
    void this.load();
  }

  pickSite(id: string): void {
    if (id === this.siteId()) return;
    this.siteId.set(id);
    this.board.set(null);
    this.changed();
  }

  setDate(v: string): void {
    if (!isDate(v) || v === this.date()) return;
    this.date.set(v);
    this.changed();
  }

  setRows(v: string): void {
    if (!ROWS.includes(v as BoardRows) || v === this.rowsMode()) return;
    this.rowsMode.set(v as BoardRows);
    this.changed();
  }

  print(): void {
    window.print();
  }

  async csv(): Promise<void> {
    if (!this.canExport || !this.siteId()) return;
    this.failure.set(null);
    try {
      const notice = await downloadCsv(this.http, '/scheduling/print.csv', { ...this.filters(), includeCosts: this.canCosts && this.costs() ? 'true' : null }, this.s.csvFile);
      this.notice.set(notice);
    } catch {
      this.failure.set(this.s.csvFailed);
    }
  }

  days(bd: BoardResponse): string[] {
    const list = bd.columns.filter((c) => isDate(c));
    return list.length ? list : Array.from({ length: 7 }, (_, i) => addDays(this.date(), i));
  }

  cardsOn(bd: BoardResponse, row: BoardRow, day: string): BoardCard[] {
    return bd.cards.filter((c) => (c.rowKey ?? '') === row.key && !!c.start && localDateOf(c.start, bd.siteTzId || 'UTC') === day)
      .sort((a, b) => (a.start ?? '').localeCompare(b.start ?? ''));
  }

  hoursOn(bd: BoardResponse, row: BoardRow, day: string): string {
    const cap = (row.capacity ?? []).find((x) => x.column === day);
    const h = cap ? cap.scheduledHours : this.cardsOn(bd, row, day).reduce((t, c) => t + Number(c.estimatedHours ?? 0), 0);
    return h ? fmt(this.s.total, { n: hoursText(h) }) : '';
  }

  timeOf = (bd: BoardResponse, card: BoardCard) => (card.start ? localTimeOf(card.start, bd.siteTzId || 'UTC') : '');
  dayLabel = (d: string) => `${pl6.board.weekdaysShort[weekdayIndex(d)]} ${d.slice(5)}`;
  heading = (bd: BoardResponse) => fmt(this.s.heading, { date: this.date(), zone: bd.siteTzId || this.zone(), site: this.site()?.name ?? '' });
  footText = (bd: BoardResponse) => fmt(this.s.foot, { n: this.rows().length, date: todayIn(bd.siteTzId || 'UTC'), zone: bd.siteTzId || this.zone() });
}
