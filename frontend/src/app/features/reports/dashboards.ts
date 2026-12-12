import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { OpApi } from '../work-orders/op-api';
import { DashboardTiles } from './dashboard-tile';
import { ReportsAccess } from './reports-access';
import { OpAttempt, detailOf, fieldErrors, linkParts } from './reports-models';
import { DashboardListItem, DashboardView, frontendLink } from './reports-r3';
import { rpt } from './reports-strings';

/** Whether the person may author dashboards: the server's create decision (K320), else the permission (an older server). */
export function canAuthor(access: ReportsAccess, session: Session): boolean {
  const v = access.view();
  return typeof v?.create === 'boolean' ? v.create : session.can('reports.create');
}

type Section = { key: 'mine' | 'shared' | 'roles'; title: string; items: DashboardListItem[] };

/**
 * scr-rpt-dash-list "Dashboards" (/reports/dashboards; RPT-22-AC1/AC6, RPT-19-AC5): GET /reports/dashboards, listed under Mine, Shared with me
 * and Role defaults (each once, by name, with its link). Authoring (New dashboard, Make a copy, Edit, Retire) follows the server's create
 * decision; a retire needs a confirmation and a reason and is a POST .../retire with the row version (never a DELETE).
 */
@Component({
  selector: 'ww-rpt-dashboards',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rpt-form{max-width:640px;min-width:0}.rpt-form .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}
    td{overflow-wrap:anywhere}.rpt-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2)}`],
  template: `
    <nav class="ww-crumbs" [attr.aria-label]="c.breadcrumb"><ol><li>{{ c.reports }}&ngsp;</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      @if (author()) { <div class="ww-actions"><a class="ww-btn ww-btn--primary" routerLink="/reports/dashboards/new/edit">{{ s.add }}</a></div> }
    </div>
    @if (!author()) { <p class="ww-hint">{{ s.readOnly }}</p> }
    @if (retiring(); as d) {
      <section class="ww-card" role="dialog" aria-modal="false" aria-labelledby="dash-retire-h">
        <h2 id="dash-retire-h">{{ retireTitle(d) }}</h2>
        <p class="ww-hint">{{ s.retireBody }}</p>
        <div class="rpt-form">
          @if (retireFailure(); as fl) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ fl }}</p></div></div> }
          <div class="ww-field" [class.is-invalid]="!!retireErr()"><label for="dash-retire-reason">{{ s.reason }} <span class="ww-req">{{ c.req }}</span></label>
            <textarea class="ww-textarea" id="dash-retire-reason" name="reason" rows="2" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value); retireErr.set(null)"
              [attr.aria-invalid]="retireErr() ? 'true' : null" [attr.aria-describedby]="retireErr() ? 'dash-retire-e' : null"></textarea>
            @if (retireErr(); as re) { <span class="ww-error" id="dash-retire-e">{{ re }}</span> }</div>
          <div class="ww-formfoot">
            <button type="button" class="ww-btn" (click)="retiring.set(null)">{{ s.keep }}</button>
            <button type="button" class="ww-btn ww-btn--danger" [disabled]="busy()" (click)="retire(d)">{{ s.retireSubmit }}</button>
          </div>
        </div>
      </section>
    }
    @if (error(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (list()) {
      @for (sec of sections(); track sec.key) {
        <section [attr.aria-labelledby]="'dash-sec-' + sec.key">
          <h2 [id]="'dash-sec-' + sec.key">{{ sec.title }}</h2>
          @if (!sec.items.length) { <p class="ww-hint">{{ s.emptySection }}</p> }
          @else {
            <div class="ww-tablewrap"><table class="ww-table">
              <caption class="ww-sr">{{ caption(sec.title) }}</caption>
              <thead><tr><th scope="col">{{ s.name }}</th><th scope="col">{{ s.kind }}</th><th scope="col">{{ s.owner }}</th><th scope="col">{{ s.sharing }}</th>
                <th scope="col" class="ww-r">{{ s.tiles }}</th><th scope="col">{{ s.actions }}</th></tr></thead>
              <tbody>
                @for (d of sec.items; track d.id) {
                  <tr>
                    <td class="ww-rec">@if (open(d); as l) { <a [routerLink]="l.path" [queryParams]="l.query">{{ d.name }}</a> } @else { {{ d.name }} }&ngsp;</td>
                    <td>{{ kind(d.kind) }}&ngsp;</td>
                    <td>{{ d.ownerName ?? (d.roleName ?? s.system) }}&ngsp;</td>
                    <td>{{ d.kind === 'role_default' ? (d.roleName ?? s.sharedWord) : d.visibility === 'private' ? s.private : s.sharedWord }}&ngsp;</td>
                    <td class="ww-r">{{ d.tileCount }}&ngsp;</td>
                    <td><span class="rpt-acts">
                      @if (d.mine && author()) {
                        <a class="ww-btn ww-btn-sm" [routerLink]="['/reports/dashboards', d.id, 'edit']">{{ s.edit }}</a>
                        @if (d.kind === 'custom' || d.kind === 'personal_copy') {
                          <button type="button" class="ww-btn ww-btn-sm" (click)="askRetire(d)">{{ s.retire }}</button>
                        }
                      } @else {
                        @if (open(d); as l) { <a class="ww-btn ww-btn-sm" [routerLink]="l.path" [queryParams]="l.query">{{ s.open }}</a> }
                        @if (author() && d.kind !== 'operations_leader') {
                          <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="copy(d)">{{ s.copy }}</button>
                        }
                      }
                    </span></td>
                  </tr>
                }
              </tbody>
            </table></div>
          }
        </section>
      }
      <p class="ww-hint">{{ s.neverWidens }}</p>
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class DashboardsPage implements OnInit {
  readonly s = rpt.dash;
  readonly c = rpt.common;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly router = inject(Router);
  private readonly toast = inject(Toast);
  private readonly session = inject(Session);
  private readonly access = inject(ReportsAccess);
  private readonly attempt = new OpAttempt();

  readonly list = signal<DashboardListItem[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly busy = signal(false);
  readonly retiring = signal<DashboardListItem | null>(null);
  readonly reason = signal('');
  readonly retireErr = signal<string | null>(null);
  readonly retireFailure = signal<string | null>(null);

  readonly author = computed(() => canAuthor(this.access, this.session));
  readonly sections = computed<Section[]>(() => {
    const all = (this.list() ?? []).filter((d) => d.state === 'active');
    const roles = all.filter((d) => d.kind === 'role_default' || d.kind === 'operations_leader');
    const mine = all.filter((d) => d.mine && !roles.includes(d));
    const shared = all.filter((d) => !d.mine && !roles.includes(d));
    return [{ key: 'mine', title: this.s.mine, items: mine }, { key: 'shared', title: this.s.shared, items: shared }, { key: 'roles', title: this.s.roles, items: roles }];
  });

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const l = await this.api.get<DashboardListItem[]>('/reports/dashboards');
      this.list.set(Array.isArray(l) ? l : []);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.error.set(x);
    }
  }

  kind = (k: string) => this.s.kinds[k] ?? k;
  caption = (t: string) => fmt(this.s.caption, { section: t });
  retireTitle = (d: DashboardListItem) => fmt(this.s.retireTitle, { name: d.name });
  open = (d: DashboardListItem) => linkParts(frontendLink(d.link) ?? `/reports/dashboards/${d.id}`);

  async copy(d: DashboardListItem): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    try {
      const made = await this.op.post<DashboardView>(`/reports/dashboards/${d.id}/copy`, { name: null }, this.attempt.op({ id: d.id }));
      this.attempt.done();
      this.toast.show(this.s.copied);
      await this.router.navigate(['/reports/dashboards', made.id, 'edit']);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      this.toast.show(detailOf(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }

  askRetire(d: DashboardListItem): void {
    this.reason.set('');
    this.retireErr.set(null);
    this.retireFailure.set(null);
    this.retiring.set(d);
    setTimeout(() => document.getElementById('dash-retire-reason')?.focus());
  }

  async retire(d: DashboardListItem): Promise<void> {
    if (this.busy()) return;
    const body = { reason: this.reason().trim() || null, rowVersion: d.rowVersion };
    this.busy.set(true);
    this.retireFailure.set(null);
    try {
      await this.op.post<DashboardView>(`/reports/dashboards/${d.id}/retire`, body, this.attempt.op({ id: d.id, ...body }));
      this.attempt.done();
      this.retiring.set(null);
      this.toast.show(this.s.retired);
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      const fe = fieldErrors(x);
      if (fe['reason']) this.retireErr.set(fe['reason']);
      else this.retireFailure.set(x.status === 412 || x.status === 409 ? detailOf(x, this.c.conflict) : detailOf(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }
}

/**
 * The dashboard view (/reports/dashboards/:id; RPT-22-AC1..AC3): the server's tiles resolved with the VIEWER's access (a tile the viewer cannot
 * read states the server's notice with no hidden title; an all-unreadable dashboard explains itself). Edit and copy follow the server's actions.
 */
@Component({
  selector: 'ww-rpt-dashboard-view',
  imports: [RouterLink, StateBanner, DashboardTiles],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" [attr.aria-label]="c.breadcrumb"><ol><li>{{ c.reports }}&ngsp;</li><li><a routerLink="/reports/dashboards">{{ s.title }}</a>&ngsp;</li>
      <li aria-current="page">{{ dash()?.name ?? s.whatOne }}</li></ol></nav>
    @if (error(); as e) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.whatOne }}</h1></div></div>
      <ww-state [error]="e" [what]="s.whatOne" (retry)="load()" />
    } @else if (dash(); as d) {
      <div class="ww-pagehead">
        <div><h1 id="page-h" tabindex="-1">{{ d.name }}</h1>
          @if (d.description) { <p class="ww-sub">{{ d.description }}</p> }
          @if (d.ownerName) { <p class="ww-hint">{{ s.owner }}: {{ d.ownerName }}</p> }</div>
        <div class="ww-actions">
          @if (d.actions.canEdit && d.state === 'active') { <a class="ww-btn" [routerLink]="['/reports/dashboards', d.id, 'edit']">{{ s.editDashboard }}</a> }
          @if (d.actions.canCopy && author() && d.state === 'active') { <button type="button" class="ww-btn" [disabled]="busy()" (click)="copy(d)">{{ s.copy }}</button> }
        </div>
      </div>
      @if (d.state !== 'active') { <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><div><p>{{ s.retiredBanner }}</p></div></div> }
      @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ f }}</p></div></div> }
      @if (allHidden()) {
        <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><div><p>{{ s.allHidden }}</p></div></div>
      }
      @if (d.tiles.length) { <ww-rpt-tiles [tiles]="d.tiles" [label]="d.name" /> }
      @else { <div class="ww-empty"><h2>{{ s.emptyTiles }}</h2></div> }
      <p class="ww-hint">{{ s.neverWidens }}</p>
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class DashboardViewPage implements OnInit {
  readonly s = rpt.dash;
  readonly c = rpt.common;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly toast = inject(Toast);
  private readonly session = inject(Session);
  private readonly access = inject(ReportsAccess);
  private readonly destroyRef = inject(DestroyRef);
  private readonly attempt = new OpAttempt();
  private id = '';
  private seq = 0;

  readonly dash = signal<DashboardView | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly author = computed(() => canAuthor(this.access, this.session));
  readonly allHidden = computed(() => {
    const t = this.dash()?.tiles ?? [];
    return t.length > 0 && t.every((x) => x.restricted);
  });

  ngOnInit(): void {
    const sub = this.route.paramMap.subscribe((p) => {
      this.id = p.get('id') ?? '';
      this.dash.set(null);
      void this.load();
    });
    this.destroyRef.onDestroy(() => sub.unsubscribe());
  }

  async load(): Promise<void> {
    const seq = ++this.seq;
    this.error.set(null);
    try {
      const d = await this.api.get<DashboardView>(`/reports/dashboards/${encodeURIComponent(this.id)}`);
      if (seq === this.seq) this.dash.set(d);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (seq === this.seq) this.error.set(x);
    }
  }

  async copy(d: DashboardView): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      const made = await this.op.post<DashboardView>(`/reports/dashboards/${d.id}/copy`, { name: null }, this.attempt.op({ id: d.id }));
      this.attempt.done();
      this.toast.show(this.s.copied);
      await this.router.navigate(['/reports/dashboards', made.id, 'edit']);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      this.failure.set(detailOf(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
