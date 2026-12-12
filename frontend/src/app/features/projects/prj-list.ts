import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { StateBanner } from '../../shell/ui';
import { PrjState, Project, itemsOf, num, stateWord, usd } from './prj-models';
import { prj } from './prj-strings';

/**
 * scr-prj-list (/projects; WOM-61, spec 10): the projects the caller can see (projects.view at any of their sites) with code, name, the state
 * word with its icon, owner, sites, planned dates, member and open counts over the visible orders, progress, and the planned budget only
 * with work_orders.view_costs (the server omits it otherwise). New project needs projects.create (disabled with the reason otherwise).
 */
@Component({
  selector: 'ww-prj-list',
  imports: [RouterLink, StateBanner, PrjState],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.prj-why{font-size:13px;color:var(--ww-mid);margin:4px 0 0}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.workOrders }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      <div class="ww-mainaction">
        @if (canCreate) { <a class="ww-btn ww-btn--primary" routerLink="/projects/new">{{ s.newProject }}</a> }
        @else { <button type="button" class="ww-btn ww-btn--primary" disabled aria-describedby="prj-new-why">{{ s.newProject }}</button>
          <p class="prj-why" id="prj-new-why">{{ s.createWhy }}</p> }
      </div>
    </div>
    @if (loadError(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (rows(); as list) {
      @if (list.length) {
        <form class="ww-filters" role="search" [attr.aria-label]="s.filterForm" (submit)="$event.preventDefault(); apply()">
          <div class="ww-field"><label for="prj-q">{{ s.search }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="prj-q" type="search" [value]="draftQ()" (input)="draftQ.set($any($event.target).value)"></div>
          <div class="ww-field"><label for="prj-st">{{ s.state }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="prj-st" (change)="draftState.set($any($event.target).value)">
              <option value="" [selected]="!draftState()">{{ s.all }}</option>
              @for (k of stateKeys; track k) { <option [value]="k" [selected]="draftState() === k">{{ word(k) }}</option> }
            </select></div>
          <button class="ww-btn" type="submit">{{ s.apply }}</button>
        </form>
        @if (shown().length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
            <thead><tr><th scope="col">{{ s.code }}</th><th scope="col">{{ s.name }}</th><th scope="col">{{ s.stateCol }}</th><th scope="col">{{ s.owner }}</th>
              <th scope="col">{{ s.sites }}</th><th scope="col">{{ s.dates }}</th><th scope="col">{{ s.members }}</th><th scope="col">{{ s.open }}</th>
              <th scope="col">{{ s.progress }}</th>@if (canSeeCosts) { <th scope="col">{{ s.budget }}</th> }</tr></thead>
            <tbody>@for (r of shown(); track r.id) {
              <tr><td class="ww-mono">{{ r.code }}</td>
                <td><a class="ww-rec" [routerLink]="['/projects', r.id]">{{ r.name }}</a></td>
                <td><ww-prj-state [state]="r.state" /></td>
                <td>{{ r.ownerName }}</td>
                <td>{{ (r.siteNames ?? []).join(', ') }}</td>
                <td>{{ dates(r) }}</td>
                <td>{{ r.orderCount }}</td>
                <td>{{ r.openOrderCount }}</td>
                <td>{{ r.progressPercent === null || r.progressPercent === undefined ? c.dash : r.progressPercent + '%' }}</td>
                @if (canSeeCosts) { <td>{{ r.plannedBudgetCost === null || r.plannedBudgetCost === undefined ? c.dash : money(r.plannedBudgetCost) }}</td> }</tr>
            }</tbody></table>
            <div class="ww-listfoot"><span role="status">{{ countText() }}</span></div></div>
        } @else { <div class="ww-empty"><h2>{{ s.noMatch }}</h2></div> }
      } @else {
        <div class="ww-empty"><svg class="ww-ico ww-ico--lg" aria-hidden="true" focusable="false"><use href="#i-chart"></use></svg><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p></div>
      }
    } @else { <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ s.loadingList }}</div></div> }
  `,
})
export class PrjList implements OnInit {
  readonly s = prj.list;
  readonly c = prj.common;
  readonly stateKeys = ['draft', 'active', 'on_hold', 'closed', 'cancelled'];
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly title = inject(Title);
  readonly canCreate = this.session.can('projects.create');
  readonly canSeeCosts = this.session.can('work_orders.view_costs');
  readonly rows = signal<Project[] | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly draftQ = signal('');
  readonly draftState = signal('');
  private readonly applied = signal({ q: '', state: '' });

  readonly shown = computed(() => {
    const a = this.applied();
    const q = a.q.trim().toLowerCase();
    return (this.rows() ?? []).filter((r) => (!a.state || r.state === a.state) && (!q || `${r.code} ${r.name}`.toLowerCase().includes(q)));
  });

  ngOnInit(): void {
    this.title.setTitle(this.s.pageTitle);
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      this.rows.set(itemsOf<Project>(await this.api.get<unknown>('/projects', { pageSize: 200 })));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  apply(): void {
    this.applied.set({ q: this.draftQ(), state: this.draftState() });
  }

  word = (k: string) => stateWord(k);
  money = (n: number) => usd(n);
  dates = (r: Project) => (r.plannedStart || r.plannedEnd ? `${r.plannedStart ?? this.c.dash} to ${r.plannedEnd ?? this.c.dash}` : this.c.dash);
  countText = () => (this.shown().length === 1 ? this.s.showingOne : fmt(this.s.showing, { n: num(this.shown().length), total: num(this.rows()?.length ?? 0) }));
}
