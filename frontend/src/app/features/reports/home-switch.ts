import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { HomePage } from '../admin/users';
import { OpApi } from '../work-orders/op-api';
import { DashboardTiles } from './dashboard-tile';
import { FirstStepsCard } from './first-steps';
import { OpAttempt, detailOf } from './reports-models';
import { DashboardView } from './reports-r3';
import { rpt } from './reports-strings';
import { s6 } from '../../core/strings/safety-r6';

/**
 * Run 6 R3b Home with the role dashboard (scr-rpt-home; D28, RPT-19-AC2..AC5; orchestrator R3 ruling, K320). GET /reports/dashboards/home
 * answers the person's Home dashboard (an active personal copy, else the role default), its tiles resolved by the server with the person's
 * access. The page keeps the organization name as its h1 (the existing accessible name of Home); "Home (links)" opens the old card page. The
 * copy action follows the server's actions.canCopy only (F-28: a Technician has none).
 */
@Component({
  selector: 'ww-home-dashboard',
  imports: [RouterLink, StateBanner, DashboardTiles],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rpt-homehead{display:flex;flex-wrap:wrap;gap:var(--ww-s3);justify-content:space-between;align-items:flex-start;margin:var(--ww-s3) 0}
    .rpt-homehead h2{margin:0}.rpt-homehead>div{min-width:0}`],
  template: `
    <h1 id="page-h" tabindex="-1">{{ session.me()?.organization?.name }}</h1>
    @if (error(); as e) {
      <p><a routerLink="/home/links">{{ s.links }}</a></p>
      <ww-state [error]="e" [what]="s.what" (retry)="load()" />
    } @else if (dash(); as d) {
      <div class="rpt-homehead">
        <div><h2>{{ d.name }}</h2>
          <p class="ww-sub">{{ d.kind === 'role_default' ? s.roleIntro : d.kind === 'pack_page' ? packIntro : (d.description ?? '') }}</p></div>
        <div class="ww-actions">
          <a class="ww-btn" routerLink="/home/links">{{ s.links }}</a>
          <a class="ww-btn" routerLink="/reports/dashboards">{{ s.allDashboards }}</a>
          @if (d.actions.canCopy && d.kind === 'role_default') {
            <button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="copy(d)">{{ s.copy }}</button>
          } @else if (d.actions.canEdit) {
            <a class="ww-btn ww-btn--primary" [routerLink]="['/reports/dashboards', d.id, 'edit']">{{ dl.editDashboard }}</a>
          }
        </div>
      </div>
      @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ f }}</p></div></div> }
      <p class="ww-hint">{{ s.intro }}</p>
      @if (d.tiles.length) { <ww-rpt-tiles [tiles]="d.tiles" [label]="d.name" /> }
      @else { <div class="ww-empty"><h2>{{ s.empty }}</h2></div> }
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class HomeDashboard implements OnInit {
  readonly s = rpt.home;
  readonly dl = rpt.dash;
  readonly c = rpt.common;
  /** Run 12 R6 (SAF-70, S22, D12): the pack page a role template opens with (kind pack_page: no copy, no edit; live figures over the viewer's sites). */
  readonly packIntro = s6.home.packIntro;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly router = inject(Router);
  private readonly toast = inject(Toast);
  private readonly attempt = new OpAttempt();

  readonly dash = signal<DashboardView | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.dash.set(await this.api.get<DashboardView>('/reports/dashboards/home'));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.error.set(x);
    }
  }

  async copy(d: DashboardView): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.failure.set(null);
    const body = { name: null };
    try {
      const made = await this.op.post<DashboardView>(`/reports/dashboards/${d.id}/copy`, body, this.attempt.op({ id: d.id }));
      this.attempt.done();
      this.toast.show(this.s.copied);
      await this.router.navigate(['/reports/dashboards', made.id, 'edit']);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      this.failure.set(detailOf(x, this.s.failed));
    } finally {
      this.busy.set(false);
    }
  }
}

/**
 * Home (D28, orchestrator R3 ruling): the role dashboard for a person holding reports.view, else the existing card page (no reports request).
 * Run 7 R3 (ONB-R7-4): the First steps card above both branches (it asks nothing without imports.administer on all sites).
 */
@Component({
  selector: 'ww-home-switch',
  imports: [HomePage, HomeDashboard, FirstStepsCard],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<ww-first-steps />@if (dashboard()) { <ww-home-dashboard /> } @else { <ww-home /> }`,
})
export class HomeSwitch {
  private readonly session = inject(Session);
  readonly dashboard = computed(() => this.session.can('reports.view'));
}
