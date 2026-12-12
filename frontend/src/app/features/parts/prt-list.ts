import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { StateBanner } from '../../shell/ui';
import { ListValue, LocationView, PartListRow, PrtStatus, inventoryLists, itemsOf, qty, usd } from './parts-models';
import { prt } from './parts-strings';
import { exportHref } from './parts-r4-models';
import { p4 } from './parts-r4-strings';

type Filters = { q: string; status: string; categoryId: string; criticality: string; storeroomId: string; hazardous: boolean; belowMin: boolean };
const NONE: Filters = { q: '', status: 'active', categoryId: '', criticality: '', storeroomId: '', hazardous: false, belowMin: false };

/**
 * scr-prt-list (/parts; INV-01, INV-04, INV-07, INV-10): the part master with stock summed over the caller's sites (on hand, reserved,
 * available, on order, from the server), criticality and the Hazard chip, filters sent to the server (GET /parts?q&status&categoryId&hazardous&
 * criticality&storeroomId&belowMin), the average cost column only with work_orders.view_costs (the server omits it otherwise). New part needs
 * inventory.create (disabled with the reason otherwise); Print labels opens the label print view for the selected parts.
 */
@Component({
  selector: 'ww-prt-list',
  imports: [RouterLink, StateBanner, PrtStatus],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.prt-why{font-size:13px;color:var(--ww-mid);margin:4px 0 0}.prt-flags{display:flex;flex-wrap:wrap;gap:var(--ww-s3);align-items:flex-end}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.parts }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="ww-mainaction">
        @if (canCreate) { <a class="ww-btn ww-btn--primary" routerLink="/parts/new">{{ s.newPart }}</a> }
        @else { <button type="button" class="ww-btn ww-btn--primary" disabled aria-describedby="prt-new-why">{{ s.newPart }}</button>
          <p class="prt-why" id="prt-new-why">{{ createWhy }}</p> }
        <button type="button" class="ww-btn" [disabled]="!picked().length" (click)="printLabels()">{{ s.printLabels }}</button>
        @if (canExport) { <a class="ww-btn" [href]="exportUrl" download>{{ exportLabel }}</a> }
      </div>
    </div>
    @if (canAdminister) { <p><a class="ww-rec" routerLink="/parts/checks">Part checks</a></p> }
    <form class="ww-filters" role="search" [attr.aria-label]="s.filterForm" (submit)="$event.preventDefault(); apply()">
      <div class="ww-field ww-search"><label for="prt-q">{{ s.search }} <span class="ww-req">{{ c.opt }}</span></label>
        <input class="ww-input" id="prt-q" type="search" [placeholder]="s.searchHint" [value]="draft().q" (input)="patch({ q: $any($event.target).value })"></div>
      <div class="ww-field"><label for="prt-status">{{ s.status }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="prt-status" (change)="patch({ status: $any($event.target).value })">
          <option value="active" [selected]="draft().status === 'active'">{{ s.statusLive }}</option>
          <option value="retired" [selected]="draft().status === 'retired'">{{ s.statusRetired }}</option>
          <option value="all" [selected]="draft().status === 'all'">{{ s.statusAll }}</option>
        </select></div>
      <div class="ww-field"><label for="prt-crit">{{ s.criticality }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="prt-crit" (change)="patch({ criticality: $any($event.target).value })">
          <option value="" [selected]="!draft().criticality">{{ s.any }}</option>
          @for (b of bands; track b) { <option [value]="b" [selected]="draft().criticality === b">{{ b }}</option> }
        </select></div>
      @if (categories().length) {
        <div class="ww-field"><label for="prt-cat">{{ s.category }} <span class="ww-req">{{ c.opt }}</span></label>
          <select class="ww-select" id="prt-cat" (change)="patch({ categoryId: $any($event.target).value })">
            <option value="" [selected]="!draft().categoryId">{{ s.any }}</option>
            @for (v of categories(); track v.id) { <option [value]="v.id" [selected]="draft().categoryId === v.id">{{ v.label }}</option> }
          </select></div>
      }
      @if (rooms().length) {
        <div class="ww-field"><label for="prt-room">{{ s.storeroom }} <span class="ww-req">{{ c.opt }}</span></label>
          <select class="ww-select" id="prt-room" (change)="patch({ storeroomId: $any($event.target).value })">
            <option value="" [selected]="!draft().storeroomId">{{ s.allStorerooms }}</option>
            @for (r of rooms(); track r.id) { <option [value]="r.id" [selected]="draft().storeroomId === r.id">{{ r.code }}{{ r.name ? ' ' + r.name : '' }}</option> }
          </select></div>
      }
      <div class="prt-flags">
        <label class="ww-check" for="prt-haz"><input type="checkbox" id="prt-haz" [checked]="draft().hazardous" (change)="patch({ hazardous: $any($event.target).checked })"> {{ s.hazardous }}</label>
        <label class="ww-check" for="prt-below"><input type="checkbox" id="prt-below" [checked]="draft().belowMin" (change)="patch({ belowMin: $any($event.target).checked })"> {{ s.belowMin }}</label>
      </div>
      <button class="ww-btn" type="submit">{{ c.apply }}</button>
      @if (filtered()) { <button class="ww-btn ww-btn--text" type="button" (click)="clear()">{{ s.clear }}</button> }
    </form>
    @if (loadError(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (rows(); as list) {
      @if (list.length) {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr>
            <th scope="col"><input type="checkbox" [attr.aria-label]="s.selectAll" [checked]="picked().length === list.length" (change)="pickAll($any($event.target).checked)"></th>
            <th scope="col">{{ s.partNumber }}</th><th scope="col">{{ s.labelCode }}</th><th scope="col">{{ s.description }}</th><th scope="col">{{ s.categoryCol }}</th>
            <th scope="col">{{ s.criticalityCol }}</th><th scope="col">{{ s.hazard }}</th><th scope="col" class="ww-r">{{ s.onHand }}</th>
            <th scope="col" class="ww-r">{{ s.reserved }}</th><th scope="col" class="ww-r">{{ s.available }}</th><th scope="col" class="ww-r">{{ s.onOrder }}</th>
            @if (canSeeCosts) { <th scope="col" class="ww-r">{{ s.avgCost }}</th> }
            <th scope="col">{{ s.statusCol }}</th></tr></thead>
          <tbody>@for (r of list; track r.id) {
            <tr><td><input type="checkbox" [attr.aria-label]="fmtText(s.select, { part: r.partNumber })" [checked]="picked().includes(r.id)" (change)="pick(r.id, $any($event.target).checked)"></td>
              <td><a class="ww-rec ww-mono" [routerLink]="['/parts', r.id]">{{ r.partNumber }}</a></td>
              <td class="ww-mono">{{ r.shortCode }}</td>
              <td>{{ r.description }}</td>
              <td>{{ r.categoryLabel ?? s.uncategorized }}</td>
              <td>@if (r.criticality) { <span [class]="'ww-chip ww-chip--' + tone(r.criticality)">{{ fmtText(s.critChip, { c: r.criticality }) }}</span> } @else { {{ c.dash }} }</td>
              <td>@if (r.hazardous) { <span class="ww-chip ww-chip--warning"><svg class="ww-ico ww-ico--sm" aria-hidden="true" focusable="false"><use href="#i-alert"></use></svg>{{ s.hazardChip }}</span> }</td>
              <td class="ww-r ww-num">{{ q(r.onHand) }}</td>
              <td class="ww-r ww-num">{{ q(r.reserved) }}</td>
              <td class="ww-r ww-num">{{ q(r.available) }}@if (r.belowMin) { <span class="ww-chip ww-chip--danger">{{ s.belowMinChip }}</span> }</td>
              <td class="ww-r ww-num">{{ q(r.onOrder) }}</td>
              @if (canSeeCosts) { <td class="ww-r ww-num">{{ money(r.averageUnitCostUsd) }}</td> }
              <td><ww-prt-status [status]="r.status" /></td></tr>
          }</tbody></table>
          <div class="ww-listfoot"><span role="status">{{ countText() }}</span></div></div>
      } @else if (filtered()) { <div class="ww-empty"><h2>{{ s.noMatch }}</h2><button type="button" class="ww-btn" (click)="clear()">{{ s.clear }}</button></div> }
      @else {
        <div class="ww-empty"><svg class="ww-ico ww-ico--lg" aria-hidden="true" focusable="false"><use href="#i-box"></use></svg><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p>
          @if (canCreate) { <a class="ww-btn ww-btn--primary" routerLink="/parts/new">{{ s.newPart }}</a> }</div>
      }
    } @else { <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ s.loadingList }}</div></div> }
  `,
})
export class PrtList implements OnInit {
  readonly s = prt.list;
  readonly c = prt.common;
  readonly bands = ['A', 'B', 'C'];
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly router = inject(Router);
  private readonly title = inject(Title);
  /** POST /parts is organization-wide (OnAllSites): New part needs inventory.create at every site. */
  readonly canCreate = this.session.canOnAllSites('inventory.create');
  readonly createWhy = this.session.can('inventory.create') ? prt.list.createAllSitesWhy : prt.list.createWhy;
  /** Run 5 R4b (INV-33, K234): the parts export, own verb; cost columns follow the server's cost gate. */
  readonly canExport = this.session.can('inventory.export');
  /** Run 9 R6 (PEN-46): the part checks page (inventory.administer), reached from here (no menu item: the initial bundle has no room). */
  readonly canAdminister = this.session.can('inventory.administer');
  readonly exportUrl = exportHref('/inventory/parts/export.csv');
  readonly exportLabel = p4.common.exportCsv;
  readonly canSeeCosts = this.session.can('work_orders.view_costs');
  readonly rows = signal<PartListRow[] | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly categories = signal<ListValue[]>([]);
  readonly rooms = signal<LocationView[]>([]);
  readonly draft = signal<Filters>({ ...NONE });
  readonly applied = signal<Filters>({ ...NONE });
  readonly picked = signal<string[]>([]);
  private seq = 0;

  readonly filtered = computed(() => JSON.stringify(this.applied()) !== JSON.stringify(NONE));

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.load();
    void inventoryLists(this.api).then((l) => this.categories.set(l.categories));
    void this.api.get<unknown>('/inventory/locations', { kind: 'storeroom' }).then((b) => this.rooms.set(itemsOf<LocationView>(b)), () => undefined);
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    const f = this.applied();
    const seq = ++this.seq;
    try {
      const body = await this.api.get<unknown>('/parts', {
        q: f.q.trim() || null, status: f.status === 'all' ? null : f.status, categoryId: f.categoryId || null, criticality: f.criticality || null,
        storeroomId: f.storeroomId || null, hazardous: f.hazardous ? true : null, belowMin: f.belowMin ? true : null,
      });
      if (seq !== this.seq) return;
      const list = itemsOf<PartListRow>(body);
      this.rows.set(list);
      this.picked.set(this.picked().filter((id) => list.some((r) => r.id === id)));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (seq === this.seq) this.loadError.set(x);
    }
  }

  patch(p: Partial<Filters>): void {
    this.draft.set({ ...this.draft(), ...p });
  }

  apply(): void {
    this.applied.set({ ...this.draft() });
    void this.load();
  }

  clear(): void {
    this.draft.set({ ...NONE });
    this.apply();
  }

  pick(id: string, on: boolean): void {
    this.picked.set(on ? [...new Set([...this.picked(), id])] : this.picked().filter((x) => x !== id));
  }

  pickAll(on: boolean): void {
    this.picked.set(on ? (this.rows() ?? []).map((r) => r.id) : []);
  }

  printLabels(): void {
    if (this.picked().length) void this.router.navigate(['/parts/labels'], { queryParams: { partIds: this.picked().join(',') } });
  }

  tone = (b: string) => (b === 'A' ? 'danger' : b === 'B' ? 'warning' : 'neutral');
  q = (n: number) => qty(n);
  money = (n: number | null | undefined) => usd(n);
  fmtText = (t: string, v: Record<string, string | number>) => fmt(t, v);
  countText = () => (this.rows()?.length === 1 ? this.s.showingOne : fmt(this.s.showing, { n: this.rows()?.length ?? 0 }));
}
