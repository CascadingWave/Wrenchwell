import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { StateBanner } from '../../shell/ui';
import { VendorListRow, listOf } from './pur-models';
import { pur } from './pur-strings';
import { exportHref } from '../parts/parts-r4-models';

/**
 * scr-ven-list (/purchasing/vendors; INV-22): the organization's vendors (one-site viewers see all of them), the status and insurance filters,
 * a search, the insurance chip (Current, Expired, Superseded, None) and "New vendor" (purchasing.create, disabled with the reason otherwise).
 */
@Component({
  selector: 'ww-ven-list',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  preserveWhitespaces: true,
  styles: [`
    .pur-filter{display:flex;flex-wrap:wrap;gap:var(--ww-s3);align-items:flex-end;margin-bottom:var(--ww-s3)}
    .pur-filter .ww-field{flex:0 1 220px;min-width:0;margin:0}
    .pur-filter .ww-input,.pur-filter .ww-select{width:100%;box-sizing:border-box}
    .pur-why{font-size:13px;color:var(--ww-mid);margin:4px 0 0;max-width:360px}
    td{overflow-wrap:anywhere}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.parts }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="ww-mainaction">
        @if (canCreate) { <a class="ww-btn ww-btn--primary" routerLink="/purchasing/vendors/new">{{ s.newVendor }}</a> }
        @else { <button type="button" class="ww-btn ww-btn--primary" disabled aria-describedby="ven-new-why">{{ s.newVendor }}</button><p class="pur-why" id="ven-new-why">{{ createWhy }}</p> }
        @if (canExport) { <a class="ww-btn" [href]="exportUrl()" download>{{ exportLabel }}</a> }
      </div>
    </div>
    <form class="pur-filter" role="search" [attr.aria-label]="s.filterForm" (submit)="$event.preventDefault(); load()">
      <div class="ww-field"><label for="ven-q">{{ s.search }} <span class="ww-req">{{ c.opt }}</span></label>
        <input class="ww-input" id="ven-q" name="q" type="search" [value]="q()" (input)="q.set($any($event.target).value)"></div>
      <div class="ww-field"><label for="ven-status">{{ s.status }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="ven-status" name="status" (change)="status.set($any($event.target).value)">
          <option value="active" [selected]="status() === 'active'">{{ s.active }}</option><option value="inactive" [selected]="status() === 'inactive'">{{ s.inactive }}</option>
          <option value="all" [selected]="status() === 'all'">{{ c.all }}</option></select></div>
      <div class="ww-field"><label for="ven-ins">{{ s.insurance }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="ven-ins" name="insurance" (change)="insurance.set($any($event.target).value)">
          <option value="" [selected]="!insurance()">{{ c.all }}</option>
          @for (k of insuranceKeys; track k) { <option [value]="k" [selected]="insurance() === k">{{ ins[k] }}</option> }</select></div>
      <button type="submit" class="ww-btn">{{ c.apply }}</button>
    </form>
    @if (loadError(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (rows(); as list) {
      @if (list.length) {
        <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.name }}</th><th scope="col">{{ s.status }}</th><th scope="col">{{ s.insurance }}</th><th scope="col">{{ s.contact }}</th>
            <th scope="col" class="ww-r">{{ s.parts }}</th><th scope="col" class="ww-r">{{ s.openOrders }}</th></tr></thead>
          <tbody>@for (v of list; track v.id) {
            <tr><td><a class="ww-rec" [routerLink]="['/purchasing/vendors', v.id]">{{ v.name }}</a></td><td>{{ v.status === 'active' ? s.active : s.inactive }}</td>
              <td><span [class]="'ww-chip ww-chip--' + tone(v.insuranceStatus)">{{ ins[v.insuranceStatus] ?? v.insuranceStatus }}</span>
                @if (v.insuranceExpiresOn) { <span class="ww-hint"> {{ until(v.insuranceExpiresOn) }}</span> }</td>
              <td>{{ v.primaryContactName ?? c.dash }}</td><td class="ww-r">{{ v.partCount }}</td><td class="ww-r">{{ v.openOrderCount }}</td></tr>
          }</tbody></table></div>
      } @else if (q() || insurance() || status() !== 'active') { <div class="ww-empty"><h2>{{ s.noMatch }}</h2></div> }
      @else { <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p></div> }
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class VenList implements OnInit {
  readonly s = pur.vendors;
  readonly c = pur.common;
  readonly ins = pur.insurance;
  readonly insuranceKeys = ['current', 'expired', 'none'];
  private readonly api = inject(Api);
  private readonly title = inject(Title);
  private readonly sess = inject(Session);
  /** POST /purchasing/vendors is organization-wide (OnAllSites): purchasing.create at every site. */
  readonly canCreate = this.sess.canOnAllSites('purchasing.create');
  readonly createWhy = this.sess.can('purchasing.create') ? pur.vendors.createAllSitesWhy : pur.vendors.createWhy;
  /** Run 5 R4b (K234): the vendors export (purchasing.export; contact details only with purchasing.edit too, tax id never: the server decides). */
  readonly canExport = this.sess.can('purchasing.export');
  readonly exportLabel = pur.common.exportCsv;
  exportUrl = () => exportHref('/purchasing/vendors/export.csv', { status: this.status() === 'all' ? null : this.status() });
  readonly q = signal('');
  readonly status = signal('active');
  readonly insurance = signal('');
  readonly rows = signal<VendorListRow[] | null>(null);
  readonly loadError = signal<ApiError | null>(null);

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    this.rows.set(null);
    try {
      this.rows.set(listOf<VendorListRow>(await this.api.get<unknown>('/purchasing/vendors', {
        status: this.status() === 'all' ? null : this.status(), insurance: this.insurance() || null, q: this.q().trim() || null,
      })));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  tone = (s: string) => (s === 'current' ? 'success' : s === 'expired' ? 'danger' : 'neutral');
  until = (d: string) => fmt(this.ins['until'], { date: d });
}
