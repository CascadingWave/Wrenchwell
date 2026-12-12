import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { StateBanner } from '../../shell/ui';
import { OpApi } from '../work-orders/op-api';
import { ReorderDraftResult, ReorderSuggestion, listOf, qtyText } from '../purchasing/pur-models';
import { pur } from '../purchasing/pur-strings';
import { LocationView, OpAttempt, codeOf, itemsOf, messageOf } from './parts-models';
import { prt } from './parts-strings';
import { p4 } from './parts-r4-strings';

/**
 * scr-stk-reorder (/parts/stock/reorder; INV-20, PUR s.8): the computed reorder suggestions (GET /inventory/reorder; never stored, no cost
 * columns): part, storeroom, on hand, reserved, available, on order, in transit, open requisition, reorder point, suggested quantity, vendor
 * and the reason chips. Rows are selected with a checkbox (or Select all) and "Create requisition draft" (purchasing.create) makes one draft
 * per site and preferred vendor (POST /inventory/reorder/drafts, X-Client-Operation-Id); an open draft that already exists is linked.
 */
@Component({
  selector: 'ww-stk-reorder',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  preserveWhitespaces: true,
  styles: [`
    .rr-filter{display:flex;flex-wrap:wrap;gap:var(--ww-s3);align-items:flex-end;margin-bottom:var(--ww-s3)}
    .rr-filter .ww-field{flex:0 1 220px;min-width:0;margin:0}.rr-filter .ww-select{width:100%;box-sizing:border-box}
    .rr-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:center;margin-bottom:var(--ww-s3)}
    .rr-why{font-size:13px;color:var(--ww-mid);margin:0}
    td{overflow-wrap:anywhere}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/parts">{{ pc.parts }}</a></li><li><a routerLink="/parts/stock/ledger">{{ pc.stock }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <form class="rr-filter" role="search" [attr.aria-label]="s.filterForm" (submit)="$event.preventDefault(); load()">
      <div class="ww-field"><label for="rr-room">{{ s.storeroom }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="rr-room" name="storeroomId" (change)="room.set($any($event.target).value); load()">
          <option value="" [selected]="!room()">{{ s.allStorerooms }}</option>
          @for (r of rooms(); track r.id) { <option [value]="r.id" [selected]="room() === r.id">{{ r.code }}{{ r.name ? ' ' + r.name : '' }}</option> }</select></div>
      <label class="ww-check" for="rr-trig"><input type="checkbox" id="rr-trig" name="triggeredOnly" [checked]="triggered()" (change)="triggered.set($any($event.target).checked); load()"> {{ s.triggered }}</label>
    </form>
    @if (results(); as rs) {
      <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><div><p>{{ s.created }}</p>
        <ul>@for (r of rs; track r.requisitionId) { <li><a class="ww-mono" [routerLink]="['/purchasing/requisitions', r.requisitionId]">{{ r.number }}</a></li> }</ul></div></div>
    }
    @if (notice(); as n) { <p class="ww-hint" role="status">{{ n }}</p> }
    @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ f }}</p></div></div> }
    @if (loadError(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (rows(); as list) {
      @if (list.length) {
        <div class="rr-acts">
          <button type="button" class="ww-btn ww-btn--primary" [disabled]="!canCreate || busy() || !picked().length" aria-describedby="rr-count" (click)="create()">{{ s.create }}</button>
          <p class="rr-why" id="rr-count">{{ canCreate ? fmtText(s.selected, { n: picked().length }) : s.createWhy }}</p>
          @if (!canEdit) { <p class="rr-why" id="rr-off-why">{{ xr.reorderOffWhy }}</p> }
        </div>
        <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col"><label class="ww-check" for="rr-all"><input type="checkbox" id="rr-all" [checked]="allPicked()" (change)="pickAll($any($event.target).checked)"> <span class="ww-sr">{{ s.selectAll }}</span></label></th>
            <th scope="col">{{ s.part }}</th><th scope="col">{{ s.storeroom }}</th><th scope="col" class="ww-r">{{ s.onHand }}</th><th scope="col" class="ww-r">{{ s.reserved }}</th>
            <th scope="col" class="ww-r">{{ s.available }}</th><th scope="col" class="ww-r">{{ s.onOrder }}</th><th scope="col" class="ww-r">{{ s.inTransit }}</th><th scope="col" class="ww-r">{{ s.openReq }}</th>
            <th scope="col" class="ww-r">{{ s.point }}</th><th scope="col" class="ww-r">{{ s.suggested }}</th><th scope="col">{{ s.vendor }}</th><th scope="col">{{ s.reasons }}</th><th scope="col">{{ xr.reorderOff }}</th></tr></thead>
          <tbody>@for (r of list; track key(r)) {
            <tr><td><input type="checkbox" [id]="'rr-' + key(r)" [checked]="sel()[key(r)] ?? false" [attr.aria-label]="fmtText(s.selectRow, { part: r.partNumber, room: r.storeroomCode })" (change)="pick(r, $any($event.target).checked)"></td>
              <td><a class="ww-rec ww-mono" [routerLink]="['/parts', r.partId]">{{ r.partNumber }}</a> {{ r.description }}</td><td class="ww-mono">{{ r.storeroomCode }}</td>
              <td class="ww-r ww-num">{{ q(r.onHand) }}</td><td class="ww-r ww-num">{{ q(r.reserved) }}</td><td class="ww-r ww-num">{{ q(r.available) }}</td><td class="ww-r ww-num">{{ q(r.onOrder) }}</td>
              <td class="ww-r ww-num">{{ q(r.inTransit) }}</td><td class="ww-r ww-num">{{ q(r.openRequisition) }}</td><td class="ww-r ww-num">{{ r.reorderPoint === null ? c.dash : q(r.reorderPoint) }}</td>
              <td class="ww-r ww-num">{{ r.suggestedBase === null ? c.dash : q(r.suggestedBase) }}</td><td>{{ r.vendorName ?? s.noVendor }}</td>
              <td>@for (x of r.reasons; track x) { <span class="ww-chip ww-chip--neutral">{{ x }}</span> }</td>
              <td><input type="checkbox" [id]="'rr-off-' + key(r)" [checked]="isOff(r)" [disabled]="!canEdit || busy()" [attr.aria-label]="fmtText(xr.reorderOffName, { part: r.partNumber, room: r.storeroomCode })"
                [attr.aria-describedby]="canEdit ? null : 'rr-off-why'" (change)="setOff(r, $any($event.target).checked)"></td></tr>
          }</tbody></table></div>
      } @else { <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p></div> }
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class StkReorder implements OnInit {
  readonly s = pur.reorder;
  readonly c = pur.common;
  readonly pc = prt.common;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly title = inject(Title);
  private readonly session = inject(Session);
  readonly canCreate = this.session.can('purchasing.create');
  /** Run 5 R4b (K238): Reorder off per part and storeroom (inventory.edit). */
  readonly canEdit = this.session.can('inventory.edit');
  readonly xr = p4.extras;
  private readonly attempt = new OpAttempt();
  readonly room = signal('');
  readonly triggered = signal(true);
  readonly rooms = signal<LocationView[]>([]);
  readonly rows = signal<ReorderSuggestion[] | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly sel = signal<Record<string, boolean>>({});
  readonly busy = signal(false);
  readonly failure = signal<string | null>(null);
  readonly results = signal<ReorderDraftResult[] | null>(null);
  readonly notice = signal<string | null>(null);
  readonly picked = computed(() => (this.rows() ?? []).filter((r) => this.sel()[this.key(r)]));
  readonly allPicked = computed(() => !!this.rows()?.length && this.picked().length === this.rows()!.length);

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.api.get<unknown>('/inventory/locations', { kind: 'storeroom' }).then((b) => this.rooms.set(itemsOf<LocationView>(b).filter((r) => r.kind === 'storeroom')), () => undefined);
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    this.rows.set(null);
    this.sel.set({});
    try {
      this.rows.set(listOf<ReorderSuggestion>(await this.api.get<unknown>('/inventory/reorder', { storeroomId: this.room() || null, triggeredOnly: this.triggered() || null })));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  key = (r: ReorderSuggestion) => `${r.partId}-${r.storeroomId}`;

  pick(r: ReorderSuggestion, on: boolean): void {
    this.sel.set({ ...this.sel(), [this.key(r)]: on });
  }

  pickAll(on: boolean): void {
    this.sel.set(Object.fromEntries((this.rows() ?? []).map((r) => [this.key(r), on])));
  }

  async create(): Promise<void> {
    const rows = this.picked().map((r) => ({ partId: r.partId, storeroomId: r.storeroomId }));
    if (!rows.length) {
      this.failure.set(this.s.none);
      return;
    }
    const body = { rows };
    this.busy.set(true);
    this.failure.set(null);
    try {
      this.results.set(listOf<ReorderDraftResult>(await this.op.post<unknown>('/inventory/reorder/drafts', body, this.attempt.op(body))));
      this.attempt.done();
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      const b = (x.body && typeof x.body === 'object' ? x.body : {}) as Record<string, unknown>;
      if (codeOf(x) === 'requisition_exists' && typeof b['requisitionId'] === 'string') {
        this.results.set([{ requisitionId: b['requisitionId'] as string, number: (b['number'] as string) ?? '', created: false, siteId: '', vendorId: null, lines: 0 }]);
      }
      this.failure.set(messageOf(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }

  /** Reorder is off for the row: the server's "Reorder off" reason (ReorderService). */
  isOff = (r: ReorderSuggestion) => r.reasons.includes('Reorder off');

  async setOff(r: ReorderSuggestion, off: boolean): Promise<void> {
    if (this.busy()) return;
    const body = { reorderOff: off };
    this.busy.set(true);
    this.failure.set(null);
    try {
      await this.op.put(`/inventory/parts/${r.partId}/storerooms/${r.storeroomId}/reorder`, body, this.attempt.op({ part: r.partId, room: r.storeroomId, ...body }));
      this.attempt.done();
      this.notice.set(fmt(this.xr.reorderSaved, { part: r.partNumber, room: r.storeroomCode, state: off ? this.xr.off : this.xr.on }));
      await this.load();
    } catch (e) {
      if (!(e instanceof ApiError)) throw e;
      this.attempt.done(e);
      this.failure.set(messageOf(e, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }

  q = (n: number) => qtyText(n);
  fmtText = (t: string, v: Record<string, string | number | null | undefined>) => fmt(t, v);
}
