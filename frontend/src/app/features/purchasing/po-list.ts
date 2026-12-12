import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { StateBanner } from '../../shell/ui';
import { PurchaseOrderListRow, listOf, money } from './pur-models';
import { pur } from './pur-strings';
import { exportHref } from '../parts/parts-r4-models';
import { Session } from '../../core/session';

const STATES = ['draft', 'approved', 'sent', 'partially_received', 'received', 'closed', 'cancelled'];

/** scr-po-list (/purchasing/orders; INV-24): filters state, overdue and a search; columns Number, State, Vendor, Site, Ship to, Total, Expected, Requisition. */
@Component({
  selector: 'ww-po-list',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  preserveWhitespaces: true,
  styles: [`
    .pur-filter{display:flex;flex-wrap:wrap;gap:var(--ww-s3);align-items:flex-end;margin-bottom:var(--ww-s3)}
    .pur-filter .ww-field{flex:0 1 220px;min-width:0;margin:0}.pur-filter .ww-input,.pur-filter .ww-select{width:100%;box-sizing:border-box}
    td{overflow-wrap:anywhere}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.parts }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      @if (canExport) { <div class="ww-mainaction"><a class="ww-btn" [href]="exportUrl()" download>{{ c.exportCsv }}</a></div> }</div>
    <form class="pur-filter" role="search" [attr.aria-label]="s.filterForm" (submit)="$event.preventDefault(); load()">
      <div class="ww-field"><label for="po-q">{{ s.search }} <span class="ww-req">{{ c.opt }}</span></label>
        <input class="ww-input" id="po-q" name="q" type="search" [value]="q()" (input)="q.set($any($event.target).value)"></div>
      <div class="ww-field"><label for="po-state">{{ s.state }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="po-state" name="state" (change)="state.set($any($event.target).value)">
          <option value="" [selected]="!state()">{{ c.all }}</option>
          @for (k of states; track k) { <option [value]="k" [selected]="state() === k">{{ ps[k] }}</option> }</select></div>
      <label class="ww-check" for="po-overdue"><input type="checkbox" id="po-overdue" name="overdue" [checked]="overdue()" (change)="overdue.set($any($event.target).checked)"> {{ s.overdue }}</label>
      <button type="submit" class="ww-btn">{{ c.apply }}</button>
    </form>
    @if (loadError(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (rows(); as list) {
      @if (list.length) {
        <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.number }}</th><th scope="col">{{ s.state }}</th><th scope="col">{{ s.vendor }}</th><th scope="col">{{ s.site }}</th><th scope="col">{{ s.shipTo }}</th>
            <th scope="col" class="ww-r">{{ s.total }}</th><th scope="col">{{ s.expected }}</th><th scope="col">{{ s.requisition }}</th></tr></thead>
          <tbody>@for (o of list; track o.id) {
            <tr><td><a class="ww-rec ww-mono" [routerLink]="['/purchasing/orders', o.id]">{{ o.number }}</a></td><td>{{ ps[o.state] ?? o.state }}</td><td>{{ o.vendorName }}</td>
              <td>{{ o.siteName ?? c.dash }}</td><td class="ww-mono">{{ o.shipToStoreroomCode }}</td><td class="ww-r ww-num">{{ money(o.totalUsd) }}</td>
              <td>{{ o.expectedDate ?? c.dash }}@if (o.overdue) { <span class="ww-chip ww-chip--warning">{{ s.overdueChip }}</span> }</td><td class="ww-mono">{{ o.requisitionNumber }}</td></tr>
          }</tbody></table></div>
      } @else if (q() || state() || overdue()) { <div class="ww-empty"><h2>{{ s.noMatch }}</h2></div> }
      @else { <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p></div> }
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class PoList implements OnInit {
  readonly s = pur.orders;
  readonly c = pur.common;
  readonly ps = pur.poStates;
  readonly states = STATES;
  private readonly api = inject(Api);
  private readonly title = inject(Title);
  /** Run 5 R4b (K234): one row per line; prices only with purchasing.order (the server decides). */
  readonly canExport = inject(Session).can('purchasing.export');
  exportUrl = () => exportHref('/purchasing/orders/export.csv', { state: this.state() });
  readonly q = signal('');
  readonly state = signal('');
  readonly overdue = signal(false);
  readonly rows = signal<PurchaseOrderListRow[] | null>(null);
  readonly loadError = signal<ApiError | null>(null);

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    this.rows.set(null);
    try {
      this.rows.set(listOf<PurchaseOrderListRow>(await this.api.get<unknown>('/purchasing/orders', { state: this.state() || null, overdue: this.overdue() || null, q: this.q().trim() || null })));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  money = (n: number | null | undefined) => money(n);
}
