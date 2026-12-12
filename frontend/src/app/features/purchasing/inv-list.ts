import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { StateBanner } from '../../shell/ui';
import { InvoicePage, VendorListRow, listOf, money } from './pur-models';
import { pur } from './pur-strings';

/**
 * Run 16 R2 (INV-25d; spec 4.5, F1810): the cross-order vendor invoice list (/purchasing/invoices; purchasing.view, invoices of orders at
 * sites where the caller sees order prices, applied by the server). Filters (vendor, state, date range, search on the invoice and order number)
 * are sent as query parameters after "Apply filters"; rows link to the order, where the invoice section shows the detail. Information only.
 */
@Component({
  selector: 'ww-inv-list',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.inv-filters{display:flex;flex-wrap:wrap;gap:var(--ww-s3);align-items:flex-end;margin-bottom:var(--ww-s3)}`],
  template: `
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ iv.note }}</p></div></div>
    <form class="inv-filters" role="search" (submit)="$event.preventDefault(); apply()" novalidate>
      <div class="ww-field"><label for="il-vendor">{{ s.vendor }}</label>
        <select class="ww-select" id="il-vendor" name="vendorId" [value]="vendorId()" (change)="vendorId.set($any($event.target).value)">
          <option value="">{{ c.all }}</option>@for (v of vendors(); track v.id) { <option [value]="v.id" [selected]="v.id === vendorId()">{{ v.name }}</option> }</select></div>
      <div class="ww-field"><label for="il-state">{{ s.state }}</label>
        <select class="ww-select" id="il-state" name="state" [value]="state()" (change)="state.set($any($event.target).value)">
          <option value="">{{ c.all }}</option><option value="recorded">{{ iv.states['recorded'] }}</option><option value="voided">{{ iv.states['voided'] }}</option></select></div>
      <div class="ww-field"><label for="il-from">{{ s.from }}</label><input class="ww-input" type="date" id="il-from" name="from" [value]="from()" (input)="from.set($any($event.target).value)" (change)="from.set($any($event.target).value)"></div>
      <div class="ww-field"><label for="il-to">{{ s.to }}</label><input class="ww-input" type="date" id="il-to" name="to" [value]="to()" (input)="to.set($any($event.target).value)" (change)="to.set($any($event.target).value)"></div>
      <div class="ww-field"><label for="il-q">{{ s.search }}</label><input class="ww-input" type="search" id="il-q" name="q" maxlength="60" [value]="q()" (input)="q.set($any($event.target).value)"></div>
      <button type="submit" class="ww-btn">{{ c.apply }}</button>
    </form>
    @if (loadError(); as e) { <ww-state [error]="e" [what]="s.title" (retry)="load()" /> }
    @else if (page(); as p) {
      @if (p.items.length) {
        <div class="ww-tablewrap"><table class="ww-table" id="inv-list-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ iv.number }}</th><th scope="col">{{ s.vendor }}</th><th scope="col">{{ s.order }}</th><th scope="col">{{ iv.date }}</th><th scope="col">{{ iv.due }}</th>
            <th scope="col" class="ww-r">{{ iv.total }}</th><th scope="col" class="ww-r">{{ iv.tax }}</th><th scope="col">{{ iv.state }}</th></tr></thead>
          <tbody>@for (r of p.items; track r.id) {
            <tr><td class="ww-mono">{{ r.invoiceNumber }}</td><td>{{ r.vendorName }}</td><td><a class="ww-rec ww-mono" [routerLink]="['/purchasing/orders', r.purchaseOrderId]">{{ r.purchaseOrderNumber }}</a></td>
              <td>{{ r.invoiceDate }}</td><td>{{ r.dueDate ?? c.dash }}</td><td class="ww-r ww-num">{{ money(r.totalUsd) }}</td><td class="ww-r ww-num">{{ money(r.taxTotalUsd) }}</td>
              <td>{{ iv.states[r.state] ?? r.state }}</td></tr>
          }</tbody></table></div>
        <div class="ww-listfoot"><span role="status">{{ text(s.showing, { n: p.items.length, total: p.total }) }}</span>
          @if (p.page > 1) { <button type="button" class="ww-btn ww-btn-sm" (click)="go(p.page - 1)">{{ s.previous }}</button> }
          @if (p.page * p.pageSize < p.total) { <button type="button" class="ww-btn ww-btn-sm" (click)="go(p.page + 1)">{{ s.next }}</button> }</div>
      } @else { <div class="ww-empty"><h2>{{ s.empty }}</h2></div> }
    } @else { <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ c.loading }}</div></div> }
  `,
})
export class InvList implements OnInit {
  readonly s = pur.invoices.list;
  readonly iv = pur.invoices;
  readonly c = pur.common;
  private readonly api = inject(Api);
  private readonly title = inject(Title);

  readonly vendors = signal<VendorListRow[]>([]);
  readonly page = signal<InvoicePage | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly vendorId = signal('');
  readonly state = signal('');
  readonly from = signal('');
  readonly to = signal('');
  readonly q = signal('');

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.loadVendors();
    void this.load();
  }

  private async loadVendors(): Promise<void> {
    try {
      this.vendors.set(listOf<VendorListRow>(await this.api.get<unknown>('/purchasing/vendors')));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x; // the filter stays at "All"; the list itself still loads
    }
  }

  apply(): void {
    void this.load(1);
  }

  go(p: number): void {
    void this.load(p);
  }

  /** OR11/OR12: only the latest request is shown (an older answer or failure arriving late is dropped); the page moves only on success. */
  private seq = 0;
  private requested = 1;

  async load(pageNo = this.requested): Promise<void> {
    this.requested = pageNo;
    const mine = ++this.seq;
    this.loadError.set(null);
    const params: Record<string, string> = { page: String(pageNo) };
    if (this.vendorId()) params['vendorId'] = this.vendorId();
    if (this.state()) params['state'] = this.state();
    if (this.from()) params['from'] = this.from();
    if (this.to()) params['to'] = this.to();
    if (this.q().trim()) params['q'] = this.q().trim();
    try {
      const answer = await this.api.get<InvoicePage>('/purchasing/invoices', params);
      if (mine !== this.seq) return;
      this.page.set(answer);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (mine !== this.seq) return;
      this.loadError.set(x);
    }
  }

  text = (t: string, v: Record<string, string | number>) => fmt(t, v);
  money = (n: number) => money(n);
}
