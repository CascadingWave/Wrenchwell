import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { OpApi } from '../work-orders/op-api';
import { OpAttempt, messageOf } from '../parts/parts-models';
import { PurchaseOrderView, RequisitionListRow, listOf, money } from './pur-models';
import { pur } from './pur-strings';
import { exportHref } from '../parts/parts-r4-models';

const STATES = ['draft', 'submitted', 'changed', 'approved', 'ordered', 'rejected', 'cancelled'];

/**
 * scr-req-list (/purchasing/requisitions; INV-23, INV-18): filters state, kind, "Raised by me", "Awaiting my approval" (the server lists the
 * submitted requisitions at the caller's sites not raised by them) and a search; columns Number, Kind, State, Requester, Site, Vendor, Total,
 * Lines, Age. "New requisition" and "New direct purchase" (purchasing.create); an approved standard row offers "Create purchase order"
 * (purchasing.order; the server checks again). Totals are absent without the cost permission: nothing is shown, never 0.
 */
@Component({
  selector: 'ww-req-list',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  preserveWhitespaces: true,
  styles: [`
    .pur-filter{display:flex;flex-wrap:wrap;gap:var(--ww-s3);align-items:flex-end;margin-bottom:var(--ww-s3)}
    .pur-filter .ww-field{flex:0 1 200px;min-width:0;margin:0}
    .pur-filter .ww-input,.pur-filter .ww-select{width:100%;box-sizing:border-box}
    .pur-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:flex-start}
    .pur-why{font-size:13px;color:var(--ww-mid);margin:4px 0 0;max-width:360px}
    td{overflow-wrap:anywhere}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.parts }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="pur-acts">
        @if (canCreate) {
          <a class="ww-btn ww-btn--primary" routerLink="/purchasing/requisitions/new">{{ s.newRequisition }}</a>
          <a class="ww-btn" routerLink="/purchasing/requisitions/new" [queryParams]="{ kind: 'direct' }">{{ s.newDirect }}</a>
        }
        @if (canExport) { <a class="ww-btn" [href]="exportUrl()" download>{{ c.exportCsv }}</a> }
        @if (!canCreate) {
          <div><button type="button" class="ww-btn ww-btn--primary" disabled aria-describedby="req-new-why">{{ s.newRequisition }}</button>
            <p class="pur-why" id="req-new-why">{{ s.createWhy }}</p></div>
        }
      </div>
    </div>
    <form class="pur-filter" role="search" [attr.aria-label]="s.filterForm" (submit)="$event.preventDefault(); load()">
      <div class="ww-field"><label for="rq-q">{{ s.search }} <span class="ww-req">{{ c.opt }}</span></label>
        <input class="ww-input" id="rq-q" name="q" type="search" [value]="q()" (input)="q.set($any($event.target).value)"></div>
      <div class="ww-field"><label for="rq-state">{{ s.state }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="rq-state" name="state" (change)="state.set($any($event.target).value)">
          <option value="" [selected]="!state()">{{ c.all }}</option>
          @for (k of states; track k) { <option [value]="k" [selected]="state() === k">{{ st[k] }}</option> }</select></div>
      <div class="ww-field"><label for="rq-kind">{{ s.kind }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="rq-kind" name="kind" (change)="kind.set($any($event.target).value)">
          <option value="" [selected]="!kind()">{{ c.all }}</option>
          <option value="standard" [selected]="kind() === 'standard'">{{ kinds['standard'] }}</option><option value="direct" [selected]="kind() === 'direct'">{{ kinds['direct'] }}</option></select></div>
      <label class="ww-check" for="rq-mine"><input type="checkbox" id="rq-mine" name="mine" [checked]="mine()" (change)="mine.set($any($event.target).checked)"> {{ s.mine }}</label>
      <label class="ww-check" for="rq-await"><input type="checkbox" id="rq-await" name="awaitingMyApproval" [checked]="awaiting()" (change)="awaiting.set($any($event.target).checked)"> {{ s.awaiting }}</label>
      <button type="submit" class="ww-btn">{{ c.apply }}</button>
    </form>
    @if (note(); as n) { <p [class]="n.error ? 'ww-error' : 'ww-hint'" [attr.role]="n.error ? 'alert' : 'status'">{{ n.text }}</p> }
    @if (loadError(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (rows(); as list) {
      @if (list.length) {
        <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.number }}</th><th scope="col">{{ s.kind }}</th><th scope="col">{{ s.state }}</th><th scope="col">{{ s.requester }}</th><th scope="col">{{ s.site }}</th>
            <th scope="col">{{ s.vendor }}</th><th scope="col" class="ww-r">{{ s.total }}</th><th scope="col" class="ww-r">{{ s.lines }}</th><th scope="col">{{ s.age }}</th><th scope="col">{{ s.actions }}</th></tr></thead>
          <tbody>@for (r of list; track r.id) {
            <tr><td><a class="ww-rec ww-mono" [routerLink]="['/purchasing/requisitions', r.id]">{{ r.number }}</a></td>
              <td>{{ kinds[r.kind] ?? r.kind }}@if (r.source === 'reorder_draft') { <span class="ww-chip ww-chip--info">{{ s.reorderDraft }}</span> }</td>
              <td>{{ st[r.state] ?? r.state }}@if (r.splitFlag) { <span class="ww-chip ww-chip--warning">{{ s.split }}</span> }</td>
              <td>{{ r.requesterName ?? c.dash }}</td><td>{{ r.siteName ?? c.dash }}</td><td>{{ r.vendorName ?? c.dash }}</td>
              <td class="ww-r ww-num">{{ money(r.totalUsd) }}</td><td class="ww-r">{{ r.lineCount }}</td><td>{{ fmtText(s.ageDays, { n: r.ageDays }) }}</td>
              <td>@if (canOrder && r.state === 'approved' && r.kind === 'standard') {
                <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" [attr.aria-label]="fmtText(s.createOrderName, { number: r.number })" (click)="createOrder(r)">{{ s.createOrder }}</button> }</td></tr>
          }</tbody></table></div>
      } @else if (state() || kind() || mine() || awaiting() || q()) { <div class="ww-empty"><h2>{{ s.noMatch }}</h2></div> }
      @else { <div class="ww-empty"><h2>{{ s.empty }}</h2></div> }
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class ReqList implements OnInit {
  readonly s = pur.requisitions;
  readonly c = pur.common;
  readonly st = pur.reqStates;
  readonly kinds = pur.reqKinds;
  readonly states = STATES;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly router = inject(Router);
  private readonly toast = inject(Toast);
  private readonly title = inject(Title);
  private readonly session = inject(Session);
  readonly canCreate = this.session.can('purchasing.create');
  readonly canOrder = this.session.can('purchasing.order');
  readonly canExport = this.session.can('purchasing.export');
  exportUrl = () => exportHref('/purchasing/requisitions/export.csv', { state: this.state() });
  private readonly attempt = new OpAttempt();
  readonly q = signal('');
  readonly state = signal('');
  readonly kind = signal('');
  readonly mine = signal(false);
  readonly awaiting = signal(false);
  readonly rows = signal<RequisitionListRow[] | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly busy = signal(false);
  readonly note = signal<{ text: string; error: boolean } | null>(null);

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    this.rows.set(null);
    try {
      this.rows.set(listOf<RequisitionListRow>(await this.api.get<unknown>('/purchasing/requisitions', {
        state: this.state() || null, kind: this.kind() || null, mine: this.mine() || null, awaitingMyApproval: this.awaiting() || null, q: this.q().trim() || null,
      })));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  async createOrder(r: RequisitionListRow): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.note.set(null);
    const body = { vendorId: null, insuranceOverrideReason: null };
    try {
      const res = await this.op.post<{ orders: PurchaseOrderView[] }>(`/purchasing/requisitions/${r.id}/orders`, body, this.attempt.op({ id: r.id }));
      this.attempt.done();
      const orders = res?.orders ?? [];
      this.toast.show(fmt(this.s.ordersCreated, { numbers: orders.map((o) => o.number).join(', ') }));
      if (orders.length === 1) void this.router.navigate(['/purchasing/orders', orders[0].id]);
      else await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      this.note.set({ text: messageOf(x, this.c.failed), error: true });
    } finally {
      this.busy.set(false);
    }
  }

  money = (n: number | null | undefined) => money(n);
  fmtText = (t: string, v: Record<string, string | number | null | undefined>) => fmt(t, v);
}
