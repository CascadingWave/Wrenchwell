import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { cus } from '../../core/strings/custody';
import { StateBanner } from '../../shell/ui';
import { StatusBadge } from '../../shell/table/status-badge';
import { ListFoot } from '../../shell/table/list-foot';
import { Pager } from '../records/common';
import { CUSTODY_FILTER_FORM } from './custody-forms';
import { CustodyPageView, CustodyRecordView, siteDay, stateOf } from './custody-models';
import { todayIn, zonedToMs } from './models';

export type CustodyShow = 'all' | 'dueSoon' | 'overdue' | 'mine';

/** The list query of a "Show" choice (spec 9: status out | overdue | all, mine, dueBefore, toolsOnly). */
export function custodyQuery(show: CustodyShow, page: number, pageSize: number, zone: string, toolsOnly: boolean, now = Date.now()): Record<string, string | number | boolean | null> {
  const base: Record<string, string | number | boolean | null> = { status: 'out', page, pageSize, toolsOnly: toolsOnly ? true : null };
  if (show === 'overdue') base['status'] = 'overdue';
  if (show === 'mine') {
    base['mine'] = true;
    base['status'] = 'all'; // the Mine view keeps the person's history too (spec 8)
  }
  if (show === 'dueSoon') {
    // due today or tomorrow in the organization's zone: before the start of the day after tomorrow
    const dayAfter = todayIn(zone, now + 48 * 3600_000);
    base['dueBefore'] = new Date(zonedToMs(`${dayAfter}T00:00`, zone)).toISOString();
  }
  return base;
}

/** scr-ast-custody-list (SCR-AST-019, AST-30 / INV-29): who has what; overdue first, marked in text. */
@Component({
  selector: 'ww-custody-list',
  imports: [RouterLink, StateBanner, StatusBadge, ListFoot, Pager],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/assets">{{ nav.crumbAssets }}</a></li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      @if (canCreate) { <div class="ww-mainaction"><a class="ww-btn ww-btn--primary" routerLink="/assets/custody/check-out">{{ s.checkOut }}</a></div> }
    </div>
    <form class="ww-form" role="search" [attr.data-ww-form]="formKey" [attr.aria-label]="s.filterLabel" (submit)="$event.preventDefault()">
      <div class="ww-field"><label for="cf">{{ s.show }}</label>
        <select class="ww-select" id="cf" name="cf" (change)="choose($any($event.target).value)">
          <option value="all" [selected]="show() === 'all'">{{ s.all }}</option>
          <option value="dueSoon" [selected]="show() === 'dueSoon'">{{ s.dueSoon }}</option>
          <option value="overdue" [selected]="show() === 'overdue'">{{ s.overdue }}</option>
          <option value="mine" [selected]="show() === 'mine'">{{ s.mine }}</option>
        </select></div>
      <div class="ww-formfoot"><button class="ww-btn" type="button" (click)="clear()">{{ s.clear }}</button></div>
    </form>
    @if (loadError(); as e) {
      @if (e.kind === 'unavailable') {
        <ww-state [error]="e" [what]="s.what" [unavailableTitle]="s.unavailableTitle" [unavailableBody]="c.unavailableBody" (retry)="load()" />
      } @else {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.errorTitle }}</h2>@if (reference(e); as ref) { <p>{{ ref }}</p> }
            <div class="ww-actions"><button type="button" class="ww-btn" (click)="load()">{{ s.tryAgain }}</button></div></div></div>
      }
    } @else if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
    } @else if (page(); as p) {
      @if (show() === 'overdue' && p.total > 0) {
        <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span>
          <div><h2>{{ overdueTitle(p.total) }}</h2><p>{{ s.overdueBody }}</p></div></div>
      }
      @if (p.items.length === 0) {
        @if (show() === 'all') {
          <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p>
            @if (canCreate) { <div class="ww-actions" style="justify-content:center"><a class="ww-btn ww-btn--primary" routerLink="/assets/custody/check-out">{{ s.checkOut }}</a></div> }</div>
        } @else {
          <div class="ww-empty"><h2>{{ s.noResults }}</h2>
            <div class="ww-actions" style="justify-content:center"><button class="ww-btn" type="button" (click)="clear()">{{ s.clear }}</button></div></div>
        }
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.asset }}</th><th scope="col">{{ s.holder }}</th><th scope="col">{{ s.checkedOut }}</th><th scope="col">{{ s.dueBack }}</th><th scope="col">{{ s.state }}</th></tr></thead>
          <tbody>@for (r of p.items; track r.id) {
            <tr><td><a class="ww-rec" [routerLink]="['/assets', r.assetId]">{{ r.assetShortCode }} {{ r.assetName }}</a></td>
              <td>{{ r.holderName ?? s.holderUnknown }}</td>
              <td>{{ day(r.checkedOutAt, r) }}</td><td>{{ day(r.dueBackAt, r) }}</td>
              <td><ww-status-badge [label]="state(r).label" [tone]="state(r).tone" /></td></tr>
          }</tbody>
        </table></div>
        <ww-list-foot [shown]="p.items.length" [total]="p.total" [noun]="s.noun" [filtered]="show() !== 'all'" [showZone]="false">
          <ww-pager [total]="p.total" [size]="pageSize" [page]="pageNo()" (pageChange)="goPage($event)" /></ww-list-foot>
        <p class="ww-hint">{{ s.zoneNote }}</p>
      }
    }
  `,
})
export class CustodyListPage implements OnInit {
  readonly s = cus.list;
  readonly c = cus.common;
  readonly nav = cus.checkout;
  readonly formKey = CUSTODY_FILTER_FORM;
  readonly pageSize = 25;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly session = inject(Session);
  readonly canCreate = this.session.can('custody.create');
  readonly show = signal<CustodyShow>('all');
  readonly page = signal<CustodyPageView | null>(null);
  readonly loading = signal(true);
  readonly loadError = signal<ApiError | null>(null);
  readonly pageNo = signal(1);
  /** The Tools view (Inventory > Tools) opens this list with ?tools=1: portable classes only. */
  private toolsOnly = false;
  private seq = 0;

  state = (r: CustodyRecordView) => stateOf(r);
  day = (iso: string, r: CustodyRecordView) => siteDay(iso, r.siteTimeZone);
  overdueTitle = (n: number) => (n === 1 ? this.s.overdueTitleOne : fmt(this.s.overdueTitle, { count: n }));
  reference = (e: ApiError) => (e.problem?.traceId ? fmt(this.c.reference, { ref: e.problem.traceId.slice(-8).toUpperCase() }) : '');

  ngOnInit(): void {
    const q = this.route.snapshot.queryParamMap;
    this.toolsOnly = q.get('tools') === '1' || q.get('tools') === 'true';
    void this.load();
  }

  choose(value: string): void {
    this.show.set((['all', 'dueSoon', 'overdue', 'mine'].includes(value) ? value : 'all') as CustodyShow);
    this.pageNo.set(1);
    void this.load();
  }

  clear(): void {
    this.show.set('all');
    this.pageNo.set(1);
    void this.load();
  }

  goPage(n: number): void {
    this.pageNo.set(n);
    void this.load();
  }

  async load(): Promise<void> {
    const mine = ++this.seq;
    this.loading.set(true);
    this.loadError.set(null);
    const zone = this.session.me()?.organization.defaultTimeZone ?? 'UTC';
    try {
      const page = await this.api.get<CustodyPageView>('/custody', custodyQuery(this.show(), this.pageNo(), this.pageSize, zone, this.toolsOnly));
      if (mine !== this.seq) return;
      this.page.set(page);
    } catch (x) {
      if (mine !== this.seq) return;
      this.page.set(null);
      this.loadError.set(x as ApiError);
    } finally {
      if (mine === this.seq) this.loading.set(false);
    }
  }
}
