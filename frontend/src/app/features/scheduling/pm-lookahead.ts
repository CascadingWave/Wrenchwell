import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { StateBanner } from '../../shell/ui';
import { GenerateNowResult, PmLookaheadItem, PmPartsForecast, numText, oneZone, refusalOf } from './pm-models';
import { pm } from './strings';

type GroupBy = 'week' | 'asset';
type LaTab = 'cycles' | 'parts';
interface Group { key: string; label: string; rows: PmLookaheadItem[] }

/** The Monday of the week of a site-local date (calendar arithmetic on the date as written; no time zone is involved). */
function weekStart(iso: string): string {
  const [y, m, d] = iso.split('-').map(Number);
  const t = new Date(Date.UTC(y, m - 1, d));
  t.setUTCDate(t.getUTCDate() - ((t.getUTCDay() + 6) % 7));
  return t.toISOString().slice(0, 10);
}

/**
 * scr-pm-lookahead (/scheduling/pm/lookahead; PMS-10 AC3, AC6): the upcoming cycles the server computes on the fly for 30, 60 or 90 days
 * (never stored; suspended PM schedules left out by the server), grouped by week or by asset, with the columns of spec 10 (Due with the
 * site zone label, Latest allowed for a regulated PM, Asset, PM schedule, Trigger with the "Forecast" label of a meter cycle). "Generate
 * now" per row for a scheduling.generate holder (disabled with the reason otherwise; the server's 403 is the backstop): the answer names
 * the order, and a second press answers the same order (existing) instead of a second one.
 * Run 4 R4b (PMS-17 AC1, spec 7.10, K60): tabs "Upcoming cycles" / "Parts forecast". The parts tab asks GET parts-forecast?days= with the
 * horizon (again when the horizon changes) and lists Part / Needed by / Qty needed / Cycles / On hand. Stock is not tracked yet: On hand
 * reads "Not tracked", never 0, and the mockup's Shortfall column is left out (there is no stock to compare). Labelled Forecast.
 */
@Component({
  selector: 'ww-pm-lookahead',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    .la-group th{background:var(--ww-surface-2, transparent);font-weight:600;text-align:left}
    .la-sub{display:block;font-size:.875rem;color:var(--ww-mid)}
    .ww-tabs a{cursor:pointer}
    @media (max-width:600px){
      .la-table thead{position:absolute;width:1px;height:1px;overflow:hidden;clip:rect(0 0 0 0)}
      .la-table,.la-table tbody,.la-table tr,.la-table td,.la-table th{display:block;width:100%}
      .la-table tr{border:1px solid var(--ww-border);border-radius:var(--ww-r1);padding:var(--ww-s2) var(--ww-s3);margin-bottom:var(--ww-s2)}
      .la-table tr.la-group{border:0;padding:var(--ww-s2) 0 0}
      .la-table td{border:0;padding:2px 0;overflow-wrap:anywhere}
      .la-table td[data-label]::before{content:attr(data-label) ": ";color:var(--ww-mid);font-size:.875rem}
    }
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li><a routerLink="/scheduling/pm">{{ c.list }}</a></li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <form class="ww-filters" role="search" [attr.aria-label]="s.filtersLabel" (submit)="$event.preventDefault(); load()">
      <div class="ww-field"><label for="la-h">{{ s.horizon }} <span class="ww-req">{{ c.req }}</span></label>
        <select class="ww-select" id="la-h" (change)="setDays($any($event.target).value)">
          @for (d of horizons; track d) { <option [value]="d" [selected]="days() === d">{{ daysText(d) }}</option> }
        </select></div>
      <div class="ww-field"><label for="la-g">{{ s.groupBy }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="la-g" (change)="groupBy.set($any($event.target).value)">
          <option value="week" [selected]="groupBy() === 'week'">{{ s.byWeek }}</option>
          <option value="asset" [selected]="groupBy() === 'asset'">{{ s.byAsset }}</option>
        </select></div>
    </form>
    @if (result(); as r) {
      <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
        <div><p>{{ resultText(r) }} <a class="ww-rec" [routerLink]="['/work-orders', r.workOrderId]">{{ r.workOrderNumber }}</a></p></div></div>
    }
    @if (actionError(); as f) {
      <div class="ww-banner ww-banner--error" role="alert" id="la-fail" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
        <div><h2>{{ g.failed }}</h2><p>{{ f }}</p></div></div>
    }
    <div class="ww-tabs" role="tablist" [attr.aria-label]="s.title">
      @for (t of tabs; track t.id) {
        <a role="tab" [id]="'la-tab-' + t.id" [attr.href]="'#la-panel-' + t.id" [attr.aria-selected]="tab() === t.id" [attr.aria-current]="tab() === t.id ? 'page' : null"
          [attr.aria-controls]="'la-panel-' + t.id" (click)="$event.preventDefault(); openTab(t.id)">{{ t.label }}</a>
      }
    </div>
    <div role="tabpanel" [id]="'la-panel-' + tab()" [attr.aria-labelledby]="'la-tab-' + tab()">
    @if (tab() === 'parts') {
      @if (partsError(); as e) {
        @if (e.kind === 'denied') {
          <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
            <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
        } @else { <ww-state [error]="e" [what]="p.what" (retry)="loadParts()" /> }
      } @else if (parts(); as pf) {
        <div class="ww-card"><h2>{{ p.title }} <span class="ww-chip ww-chip--info">{{ s.forecast }}</span></h2>
          <p class="ww-hint">{{ partsNote(pf.days) }}</p>
          @if (!pf.items.length) {
            <div class="ww-empty"><h3>{{ partsEmpty(pf.days) }}</h3><p>{{ p.emptyBody }}</p></div>
          } @else {
            @let pzone = partsZone(pf);
            <div class="ww-tablewrap"><table class="ww-table la-table"><caption class="ww-sr">{{ p.caption }}</caption>
              <thead><tr><th scope="col">{{ p.part }}</th><th scope="col">{{ pzone ? fmtZone(p.neededByZone, pzone) : p.neededBy }}</th><th scope="col">{{ p.qty }}</th>
                <th scope="col">{{ p.cycles }}</th><th scope="col">{{ p.onHand }}</th></tr></thead>
              <tbody>@for (x of pf.items; track $index) {
                <tr>
                  <td [attr.data-label]="p.part"> {{ x.description }}@if (x.itemCode) { <span class="la-sub"> {{ x.itemCode }}</span> }</td>
                  <td [attr.data-label]="p.neededBy"> {{ pzone || !x.siteTzId ? x.firstDue : x.firstDue + ' ' + x.siteTzId }}</td>
                  <td [attr.data-label]="p.qty"> {{ num(x.quantity) }} {{ x.unit }}</td>
                  <td [attr.data-label]="p.cycles"> {{ x.cycles }}</td>
                  <td [attr.data-label]="p.onHand"> {{ stockText(pf.stock) }}</td>
                </tr>
              }</tbody></table>
              <div class="ww-listfoot"><span role="status">{{ partsCount(pf.items.length) }}</span>@if (pzone) { <span>{{ fmtZone(s.zoneFoot, pzone) }}</span> }</div></div>
          }
        </div>
      } @else {
        <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading">{{ p.loading }}</div></div>
      }
    } @else if (error(); as e) {
      @if (e.kind === 'denied') {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
      } @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    } @else if (items(); as list) {
      @if (!list.length) {
        <div class="ww-empty"><h2>{{ emptyText() }}</h2><p>{{ s.emptyBody }}</p></div>
      } @else {
        @let zone = zone$();
        <div class="ww-card"><h2>{{ s.caption }}</h2>
          <div class="ww-tablewrap"><table class="ww-table la-table"><caption class="ww-sr">{{ s.caption }}</caption>
            <thead><tr><th scope="col">{{ zone ? fmtZone(s.dueZone, zone) : s.due }}</th><th scope="col">{{ s.latest }}</th><th scope="col">{{ s.asset }}</th>
              <th scope="col">{{ s.pm }}</th><th scope="col">{{ s.trigger }}</th><th scope="col">{{ s.order }}</th><th scope="col">{{ s.actions }}</th></tr></thead>
            <tbody>
              @for (grp of groups(); track grp.key) {
                <tr class="la-group ww-group"><th colspan="7" scope="rowgroup">{{ grp.label }}</th></tr>
                @for (i of grp.rows; track i.instanceId + i.due) {
                  <tr>
                    <td [attr.data-label]="s.due">{{ dated(i.due, i, zone) }}</td>
                    <td [attr.data-label]="s.latest">{{ i.latestAllowed ? dated(i.latestAllowed, i, zone) : c.dash }}</td>
                    <td [attr.data-label]="s.asset">{{ i.assetLabel ?? c.dash }}</td>
                    <td [attr.data-label]="s.pm"><a class="ww-rec" [routerLink]="['/scheduling/pm', i.pmScheduleId]">{{ i.pmNumber }}</a> {{ i.pmName }}
                      @if (i.regulated) { <span class="ww-chip ww-chip--warning">{{ s.regulated }}</span> }</td>
                    <td [attr.data-label]="s.trigger">{{ triggerText(i.triggerKind) }}@if (i.forecast) { <span class="ww-chip ww-chip--info">{{ s.forecast }}</span> }</td>
                    <td [attr.data-label]="s.order">
                      @if (made()[i.instanceId]; as m) { <a class="ww-rec" [routerLink]="['/work-orders', m.workOrderId]">{{ m.workOrderNumber }}</a> }
                      @else if (i.alreadyGenerated) { {{ s.generated }} } @else { {{ c.dash }} }</td>
                    <td>
                      @if (canGenerate) {
                        <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy() === i.instanceId" (click)="generate(i)">{{ g.generate }}</button>
                      } @else {
                        <button type="button" class="ww-btn ww-btn-sm" disabled aria-describedby="la-gen-why">{{ g.generate }}</button>
                      }</td>
                  </tr>
                }
              }
            </tbody></table>
            <div class="ww-listfoot"><span role="status">{{ countText(list.length) }}</span>@if (zone) { <span>{{ fmtZone(s.zoneFoot, zone) }}</span> }</div></div>
          @if (!canGenerate) { <p class="ww-btn-why" id="la-gen-why">{{ g.generateWhy }}</p> }
        </div>
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
    }
    </div>
  `,
})
export class PmLookahead implements OnInit {
  readonly s = pm.look;
  readonly p = pm.pf;
  readonly g = pm.gen;
  readonly tabs: { id: LaTab; label: string }[] = [{ id: 'cycles', label: pm.pf.cyclesTab }, { id: 'parts', label: pm.pf.tab }];
  readonly tab = signal<LaTab>('cycles');
  readonly parts = signal<PmPartsForecast | null>(null);
  readonly partsError = signal<ApiError | null>(null);
  private partsSeq = 0;
  readonly c = pm.common;
  readonly horizons = ['30', '60', '90'];
  private readonly api = inject(Api);
  private readonly title = inject(Title);
  readonly canGenerate = inject(Session).can('scheduling.generate');

  readonly days = signal('30');
  readonly groupBy = signal<GroupBy>('week');
  readonly items = signal<PmLookaheadItem[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly actionError = signal<string | null>(null);
  readonly busy = signal<string | null>(null);
  /** The orders Generate now answered, per instance (the second press answers the same order). */
  readonly made = signal<Record<string, GenerateNowResult>>({});
  readonly result = signal<GenerateNowResult | null>(null);
  readonly zone$ = computed(() => oneZone((this.items() ?? []).map((i) => i.siteTzId)));
  readonly groups = computed<Group[]>(() => {
    const list = [...(this.items() ?? [])].sort((a, b) => (a.due < b.due ? -1 : a.due > b.due ? 1 : 0));
    const out = new Map<string, Group>();
    for (const i of list) {
      const byAsset = this.groupBy() === 'asset';
      const key = byAsset ? i.assetId : weekStart(i.due);
      const label = byAsset ? (i.assetLabel ?? this.c.dash) : fmt(this.s.weekOf, { date: key });
      if (!out.has(key)) out.set(key, { key, label, rows: [] });
      out.get(key)!.rows.push(i);
    }
    return [...out.values()].sort((a, b) => (this.groupBy() === 'asset' ? a.label.localeCompare(b.label) : 0));
  });
  private seq = 0;

  fmtZone = (t: string, zone: string) => fmt(t, { zone });
  daysText = (d: string) => fmt(this.s.days, { days: d });
  emptyText = () => fmt(this.s.empty, { days: this.days() });
  triggerText = (k: string) => pm.triggerKinds[k] ?? k;
  countText = (n: number) => (n === 1 ? this.s.countOne : fmt(this.s.count, { count: n }));
  /** A site-local date with its zone label (in the cell when the rows carry several zones). */
  dated = (d: string, i: PmLookaheadItem, zone: string | null) => (zone ? d : `${d} ${i.siteTzId}`);
  num = numText;
  /** The one zone of the parts rows (each row's siteTzId), or null when they differ or one is unknown (then each row names its own). */
  partsZone = (pf: PmPartsForecast) => (pf.items.every((x) => !!x.siteTzId) ? oneZone(pf.items.map((x) => x.siteTzId)) : null);
  partsNote = (days: number | string) => fmt(this.p.note, { days });
  partsEmpty = (days: number | string) => fmt(this.p.empty, { days });
  partsCount = (n: number) => (n === 1 ? this.p.countOne : fmt(this.p.count, { count: n }));
  /** Stock is not tracked until the parts area exists: never a 0. */
  stockText = (stock: string) => (stock === 'not_tracked' || !stock ? this.p.notTracked : stock);
  resultText = (r: GenerateNowResult) => fmt(r.existing ? this.g.existing : this.g.made, { number: r.workOrderNumber ?? '', date: r.dueLocalDate });

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.load();
  }

  setDays(value: string): void {
    this.days.set(value);
    void this.load();
    if (this.tab() === 'parts') void this.loadParts();
    else this.parts.set(null);
  }

  openTab(id: LaTab): void {
    this.tab.set(id);
    if (id === 'parts' && (this.parts() === null || String(this.parts()!.days) !== this.days())) void this.loadParts();
  }

  /** PMS-17: the demand of the part lines over the horizon, computed by the server (no reservation). */
  async loadParts(): Promise<void> {
    const mine = ++this.partsSeq;
    this.partsError.set(null);
    this.parts.set(null);
    try {
      const r = await this.api.get<PmPartsForecast>('/scheduling/pm/parts-forecast', { days: this.days() });
      if (mine === this.partsSeq) this.parts.set({ items: r.items ?? [], stock: r.stock ?? 'not_tracked', days: r.days || Number(this.days()) });
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (mine === this.partsSeq) this.partsError.set(x);
    }
  }

  async load(): Promise<void> {
    const mine = ++this.seq;
    this.error.set(null);
    try {
      const r = await this.api.get<{ items: PmLookaheadItem[] }>('/scheduling/pm/lookahead', { days: this.days() });
      if (mine === this.seq) this.items.set(r.items ?? []);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (mine === this.seq) this.error.set(x);
    }
  }

  async generate(i: PmLookaheadItem): Promise<void> {
    if (!this.canGenerate || this.busy()) return;
    this.busy.set(i.instanceId);
    this.actionError.set(null);
    try {
      const r = await this.api.post<GenerateNowResult>(`/scheduling/pm/instances/${i.instanceId}/generate`, {});
      if (r.workOrderId) this.made.update((m) => ({ ...m, [i.instanceId]: r }));
      this.result.set(r.workOrderId ? r : null);
      void this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.actionError.set(refusalOf(x).detail || x.message);
      setTimeout(() => document.getElementById('la-fail')?.focus());
    } finally {
      this.busy.set(null);
    }
  }
}
