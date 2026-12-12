import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { StateBanner } from '../../shell/ui';
import { itemsOf } from './parts-models';
import { CalibrationListRow, calTone, exportHref } from './parts-r4-models';
import { p4 } from './parts-r4-strings';

const STATUSES = ['overdue', 'due_soon', 'current', 'never'];

/**
 * scr-cal-list (/parts/calibration; INV-30): the measuring instruments of the caller's sites (GET /inventory/calibration?siteId=&status=),
 * in the SERVER's order (Run 6 CO-R6-5, K306: headline rows per instrument first, overdue or never, then due soon, then current; history after;
 * no client re-sort) with the cap notice when X-Truncated says the list was cut, the status word with its chip (Current, Due soon, Overdue, Never calibrated), the overdue
 * banner, "Record calibration" (inventory.create) and Export CSV (inventory.export). No compliance claim anywhere.
 */
@Component({
  selector: 'ww-cal-list',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  preserveWhitespaces: true,
  styles: [`
    .cl-filter{display:flex;flex-wrap:wrap;gap:var(--ww-s3);align-items:flex-end;margin-bottom:var(--ww-s3)}
    .cl-filter .ww-field{flex:0 1 220px;min-width:0;margin:0}.cl-filter .ww-select{width:100%;box-sizing:border-box}
    .cl-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:flex-start}
    .cl-why{font-size:13px;color:var(--ww-mid);margin:4px 0 0;max-width:320px}
    td{overflow-wrap:anywhere}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/parts">{{ c.parts }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="cl-acts">
        <div>@if (canRecord) { <a class="ww-btn ww-btn--primary" routerLink="/parts/calibration/new">{{ s.newRecord }}</a> }
          @else { <button type="button" class="ww-btn ww-btn--primary" disabled aria-describedby="cal-why">{{ s.newRecord }}</button><p class="cl-why" id="cal-why">{{ s.recordWhy }}</p> }</div>
        @if (canExport) { <div><a class="ww-btn" [href]="exportUrl()" download>{{ c.exportCsv }}</a></div> }
      </div>
    </div>
    <form class="cl-filter" role="search" [attr.aria-label]="s.filterForm" (submit)="$event.preventDefault(); load()">
      @if (sites().length > 1) {
        <div class="ww-field"><label for="cal-site">{{ s.site }} <span class="ww-req">{{ c.opt }}</span></label>
          <select class="ww-select" id="cal-site" name="siteId" (change)="site.set($any($event.target).value); load()">
            <option value="" [selected]="!site()">{{ s.allSites }}</option>
            @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="site() === x.id">{{ x.name }}</option> }</select></div>
      }
      <div class="ww-field"><label for="cal-status">{{ s.status }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="cal-status" name="status" (change)="status.set($any($event.target).value); load()">
          <option value="" [selected]="!status()">{{ c.all }}</option>
          @for (k of statuses; track k) { <option [value]="k" [selected]="status() === k">{{ st[k] }}</option> }</select></div>
    </form>
    @if (overdue(); as n) {
      <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span><p>{{ n === 1 ? s.overdueOne : fmtText(s.overdueBanner, { n: n }) }}</p></div>
    }
    @if (truncated(); as t) {
      <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><p>{{ truncatedText(t) }}</p></div>
    }
    @if (loadError(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (rows(); as list) {
      @if (list.length) {
        <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.instrument }}</th><th scope="col">{{ s.siteCol }}</th><th scope="col">{{ s.last }}</th><th scope="col">{{ s.due }}</th>
            <th scope="col">{{ s.statusCol }}</th><th scope="col">{{ s.lastRecord }}</th><th scope="col">{{ s.record }}</th></tr></thead>
          <tbody>@for (r of list; track $index) {
            <tr><td><a class="ww-rec" [routerLink]="['/assets', r.assetId]"><span class="ww-mono">{{ r.assetTag }}</span> {{ r.assetName }}</a>@if (r.className) { <span class="ww-hint"> {{ r.className }}</span> }</td>
              <td>{{ r.siteName }}</td><td>{{ r.performedOn ?? c.dash }}</td><td>{{ r.nextDue ?? c.dash }}</td>
              <td><span [class]="'ww-chip ww-chip--' + tone(r.status)">{{ st[r.status] ?? r.status }}</span></td>
              <td>@if (r.rowKind === 'record') { <a class="ww-mono" [routerLink]="['/parts/calibration', r.id]">{{ r.number }}</a>@if (r.result) { <span class="ww-hint"> {{ results[r.result] ?? r.result }}</span> } } @else { {{ c.dash }} }</td>
              <td>@if (canRecord) { <a class="ww-btn ww-btn-sm" routerLink="/parts/calibration/new" [queryParams]="{ assetId: r.assetId }"
                [attr.aria-label]="fmtText(s.newRecordName, { asset: r.assetTag + ' ' + r.assetName })">{{ s.record }}</a> }</td></tr>
          }</tbody></table></div>
      } @else if (status() || site()) { <div class="ww-empty"><h2>{{ s.noMatch }}</h2></div> }
      @else { <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p></div> }
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class CalList implements OnInit {
  readonly s = p4.calibration;
  readonly c = p4.common;
  readonly st = p4.calibration.statuses;
  readonly results = p4.record.results;
  readonly statuses = STATUSES;
  private readonly api = inject(Api);
  private readonly title = inject(Title);
  private readonly session = inject(Session);
  readonly canRecord = this.session.can('inventory.create');
  readonly canExport = this.session.can('inventory.export');
  readonly sites = computed(() => this.session.me()?.sites ?? []);
  readonly site = signal('');
  readonly status = signal('');
  readonly rows = signal<CalibrationListRow[] | null>(null);
  /** CO-R6-5: the server cut the list (X-Truncated: true) and the rows in scope (X-Total-Rows). */
  readonly truncated = signal<{ total: number | null; shown: number; cap: number | null } | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly overdue = computed(() => (this.rows() ?? []).filter((r) => r.status === 'overdue').length);

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    this.rows.set(null);
    this.truncated.set(null);
    try {
      const r = await this.api.getWithHeaders<unknown>('/inventory/calibration', { siteId: this.site() || null, status: this.status() || null });
      const rows = itemsOf<CalibrationListRow>(r.body);
      this.rows.set(rows);
      const total = Number(r.header('X-Total-Rows'));
      const cap = Number(r.header('X-Row-Cap') ?? NaN);
      this.truncated.set(r.header('X-Truncated') === 'true'
        ? { total: Number.isFinite(total) && total > 0 ? total : null, shown: rows.length, cap: Number.isFinite(cap) && cap > 0 ? cap : null } : null);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  exportUrl = () => exportHref('/inventory/calibration/export.csv', { siteId: this.site(), status: this.status() });
  tone = (s: string) => calTone(s);
  truncatedText = (t: { total: number | null; shown: number; cap: number | null }) => {
    const n = new Intl.NumberFormat('en-US');
    return fmt(t.cap !== null ? this.s.truncated : this.s.truncatedNoCap, { cap: t.cap !== null ? n.format(t.cap) : '', total: t.total !== null ? n.format(t.total) : '-', shown: n.format(t.shown) });
  };
  fmtText = (t: string, v: Record<string, string | number | null | undefined>) => fmt(t, v);
}
