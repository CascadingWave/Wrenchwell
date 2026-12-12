import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { StateBanner } from '../../shell/ui';
import { itemsOf } from './parts-models';
import { TransferListRow } from './parts-r2-models';
import { prt } from './parts-strings';
import { prt2 } from './parts-r2-strings';

const STATES = ['draft', 'in_transit', 'received', 'cancelled'];

/**
 * scr-stk-transfer-list (/parts/stock/transfers; INV-13, INV-10): the transfers of the caller's sites (GET /inventory/transfers?state=), newest
 * first, with the state filter and the derived Aged chip (in transit longer than the aging limit: the server decides). New transfer needs
 * inventory.transfer (disabled with the reason otherwise).
 */
@Component({
  selector: 'ww-stk-transfers',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  preserveWhitespaces: true,
  styles: [`
    .stk-why{font-size:13px;color:var(--ww-mid);margin:4px 0 0;max-width:360px}
    .stk-filter{display:flex;flex-wrap:wrap;gap:var(--ww-s3);align-items:flex-end;margin-bottom:var(--ww-s3)}
    .stk-filter .ww-field{flex:0 1 220px;min-width:0;margin:0}
    td{overflow-wrap:anywhere}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/parts">{{ pc.parts }}</a></li><li><a routerLink="/parts/stock/ledger">{{ pc.stock }}</a></li><li aria-current="page">{{ t.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ t.title }}</h1><p class="ww-sub">{{ t.intro }}</p></div>
      <div class="ww-mainaction">
        @if (canTransfer) { <a class="ww-btn ww-btn--primary" routerLink="/parts/stock/transfers/new">{{ t.newTransfer }}</a> }
        @else { <button type="button" class="ww-btn ww-btn--primary" disabled aria-describedby="stk-tr-why">{{ t.newTransfer }}</button><p class="stk-why" id="stk-tr-why">{{ t.createWhy }}</p> }
      </div>
    </div>
    <form class="stk-filter" role="search" [attr.aria-label]="t.filterForm" (submit)="$event.preventDefault(); load()">
      <div class="ww-field"><label for="stk-tr-state">{{ t.state }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="stk-tr-state" name="state" (change)="state.set($any($event.target).value); load()">
          <option value="" [selected]="!state()">{{ t.all }}</option>
          @for (s of states; track s) { <option [value]="s" [selected]="state() === s">{{ t.states[s] }}</option> }
        </select></div>
    </form>
    @if (loadError(); as e) { <ww-state [error]="e" [what]="t.what" (retry)="load()" /> }
    @else if (rows(); as list) {
      @if (list.length) {
        <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ t.caption }}</caption>
          <thead><tr><th scope="col">{{ t.number }}</th><th scope="col">{{ t.from }}</th><th scope="col">{{ t.to }}</th><th scope="col" class="ww-r">{{ t.lines }}</th>
            <th scope="col">{{ t.state }}</th><th scope="col">{{ t.shipped }}</th></tr></thead>
          <tbody>@for (x of list; track x.id) {
            <tr><td><a class="ww-rec ww-mono" [routerLink]="['/parts/stock/transfers', x.id]">{{ x.number }}</a></td><td class="ww-mono">{{ x.fromStoreroomCode }}</td>
              <td class="ww-mono">{{ x.toStoreroomCode }}</td><td class="ww-r">{{ x.lineCount === 1 ? t.lineOne : fmtText(t.lineCount, { n: x.lineCount }) }}</td>
              <td>{{ t.states[x.state] ?? x.state }} @if (x.aged) { <span class="ww-chip ww-chip--warning" [attr.title]="t.agedHint">{{ t.aged }}</span> }</td>
              <td>{{ x.shippedAt ? when(x.shippedAt) : c.dash }}</td></tr>
          }</tbody></table></div>
      } @else if (state()) {
        <div class="ww-empty"><h2>{{ t.noMatch }}</h2><button type="button" class="ww-btn" (click)="state.set(''); load()">{{ t.clear }}</button></div>
      } @else { <div class="ww-empty"><h2>{{ t.empty }}</h2><p>{{ t.emptyBody }}</p></div> }
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class StkTransfers implements OnInit {
  readonly t = prt2.transfers;
  readonly c = prt2.common;
  readonly pc = prt.common;
  readonly states = STATES;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly title = inject(Title);
  readonly canTransfer = this.session.can('inventory.transfer');
  readonly state = signal('');
  readonly rows = signal<TransferListRow[] | null>(null);
  readonly loadError = signal<ApiError | null>(null);

  ngOnInit(): void {
    this.title.setTitle(this.t.pageTitle);
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    this.rows.set(null);
    try {
      this.rows.set(itemsOf<TransferListRow>(await this.api.get<unknown>('/inventory/transfers', { state: this.state() || null })));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  fmtText = (s: string, v: Record<string, string | number | null | undefined>) => fmt(s, v);
  when = (iso: string) => {
    const zone = this.session.me()?.organization.defaultTimeZone ?? 'UTC';
    const d = new Date(iso);
    return Number.isNaN(d.getTime()) ? iso : `${d.toLocaleString('en-US', { dateStyle: 'medium', timeStyle: 'short', timeZone: zone })} (${zone})`;
  };
}
