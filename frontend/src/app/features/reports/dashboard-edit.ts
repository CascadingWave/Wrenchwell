import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { OpApi } from '../work-orders/op-api';
import { canAuthor } from './dashboards';
import { ReportsAccess } from './reports-access';
import { KpiListItem, OpAttempt, REPORTS_FORMS, codeOf, detailOf, fieldErrors } from './reports-models';
import { CatalogItem, CatalogView, DashboardView, SavedReport } from './reports-r3';
import { rpt } from './reports-strings';
import { ShareChoice, ShareForm } from './share-form';

/** A button change (move, remove) tells the page's one unsaved-changes tracker, as typing does (a change event from inside the form). */
function changed(ev?: Event): void {
  (ev?.target as Element | null)?.dispatchEvent(new Event('change', { bubbles: true }));
}

type EditTile = { kind: string; ref: string; title: string; settings: Record<string, unknown> | null };

/**
 * scr-rpt-dash-edit "Edit dashboard" (/reports/dashboards/:id/edit, and /reports/dashboards/new/edit for a new one; RPT-19-AC5/AC6,
 * RPT-22-AC1/AC4/AC5). The tile picker lists the server's sources (KPI library, catalog, saved reports); a cost KPI stays listed but cannot be
 * chosen when the server's access says viewCosts none ("Not available for your role"). The order table moves and removes tiles. Save is
 * PUT /reports/dashboards/{id} (POST /reports/dashboards for a new one) with name, tiles (kind, ref, settings), layout and the row version,
 * with X-Client-Operation-Id; the tile limit and other refusals are the server's words. Share (the server's canShare; never a personal copy)
 * opens rpt-dash-share-form. Cancel clears the form key and leaves the editor.
 */
@Component({
  selector: 'ww-rpt-dashboard-edit',
  imports: [RouterLink, StateBanner, ShareForm],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rpt-form{min-width:0}.rpt-form .ww-input,.rpt-form .ww-textarea{width:100%;max-width:640px;box-sizing:border-box}
    .rpt-checks{list-style:none;margin:0 0 var(--ww-s3);padding:0;display:grid;grid-template-columns:repeat(auto-fill,minmax(min(100%,260px),1fr));gap:var(--ww-s1)}
    fieldset{border:0;padding:0;margin:0 0 var(--ww-s3);min-width:0}.rpt-why{color:var(--ww-mid);font-size:14px;margin-inline-start:var(--ww-s1)}
    .rpt-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s1)}td{overflow-wrap:anywhere}`],
  template: `
    <nav class="ww-crumbs" [attr.aria-label]="c.breadcrumb"><ol><li>{{ c.reports }}&ngsp;</li><li><a routerLink="/reports/dashboards">{{ d.title }}</a>&ngsp;</li>
      <li aria-current="page">{{ isNew() ? s.newTitle : s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      @if (canShare()) { <div class="ww-actions"><button type="button" class="ww-btn" (click)="openShare()">{{ s.share }}</button></div> }
    </div>
    @if (error(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (ready()) {
      @if (dash()?.kind === 'role_default') {
        <div class="ww-banner ww-banner--warning" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span><div><p>{{ s.roleWarning }}</p></div></div>
      }
      @if (shareOpen()) {
        <ww-rpt-share-form [formKey]="f.dashShare" [name]="name()" [initialRoles]="audienceRoles()" [initialSites]="dash()?.audience?.siteIds ?? []" [busy]="busy()"
          [failure]="shareFailure()" [errors]="shareErrs()" (saved)="share($event)" (cancelled)="closeShare()" />
      }
      @if (!canEdit()) {
        <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><div><p>{{ s.readOnly }}</p></div></div>
      } @else {
        <form class="ww-form rpt-form" [attr.data-ww-form]="f.dashEdit" novalidate (submit)="$event.preventDefault(); save()">
          @if (failure(); as fl) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ fl }}</p></div></div> }
          @let e = errs();
          <div class="ww-field" [class.is-invalid]="!!e['name']"><label for="de-name">{{ s.name }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="de-name" name="name" maxlength="120" [value]="name()" (input)="name.set($any($event.target).value); drop('name')"
              [attr.aria-invalid]="e['name'] ? 'true' : null" [attr.aria-describedby]="e['name'] ? 'de-name-e' : null">
            @if (e['name']) { <span class="ww-error" id="de-name-e">{{ e['name'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e['description']"><label for="de-desc">{{ s.description }} <span class="ww-req">{{ c.opt }}</span></label>
            <textarea class="ww-textarea" id="de-desc" name="description" rows="2" maxlength="500" [value]="description()" (input)="description.set($any($event.target).value); drop('description')"
              [attr.aria-invalid]="e['description'] ? 'true' : null" [attr.aria-describedby]="e['description'] ? 'de-desc-e' : null"></textarea>
            @if (e['description']) { <span class="ww-error" id="de-desc-e">{{ e['description'] }}</span> }</div>

          <h2>{{ s.order }}</h2>
          @if (!tiles().length) { <p class="ww-hint">{{ s.noTiles }}</p> }
          @else {
            <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.orderCaption }}</caption>
              <thead><tr><th scope="col" class="ww-r">{{ s.position }}</th><th scope="col">{{ s.tile }}</th><th scope="col">{{ s.kind }}</th><th scope="col">{{ d.actions }}</th></tr></thead>
              <tbody>
                @for (t of tiles(); track $index; let i = $index, last = $last) {
                  <tr>
                    <td class="ww-r">{{ i + 1 }}&ngsp;</td>
                    <td>{{ t.title }}&ngsp;</td>
                    <td>{{ kind(t.kind) }}&ngsp;</td>
                    <td><span class="rpt-acts">
                      <button type="button" class="ww-btn ww-btn-sm" [disabled]="i === 0" [attr.aria-label]="named(s.upName, t)" (click)="move(i, -1, $event)">{{ s.up }}</button>
                      <button type="button" class="ww-btn ww-btn-sm" [disabled]="last" [attr.aria-label]="named(s.downName, t)" (click)="move(i, 1, $event)">{{ s.down }}</button>
                      <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="named(s.removeName, t)" (click)="removeAt(i, $event)">{{ s.remove }}</button>
                    </span></td>
                  </tr>
                }
              </tbody></table></div>
          }
          @if (e['tiles']) { <span class="ww-error" id="de-tiles-e">{{ e['tiles'] }}</span> }

          <fieldset>
            <legend>{{ s.pick }}</legend>
            <h3>{{ s.pickKpis }}</h3>
            <ul class="rpt-checks">
              @for (k of kpis(); track k.code) {
                <li><label><input type="checkbox" name="kpi" [value]="k.code" [checked]="has('kpi', k.code)" [disabled]="costLocked(k)"
                  [attr.aria-describedby]="costLocked(k) ? 'de-k-' + $index : null" (change)="toggle('kpi', k.code, k.name)"> {{ k.name }}
                  @if (costLocked(k)) { <span class="rpt-why" [id]="'de-k-' + $index">{{ c.notAvailable }}</span> }</label></li>
              }
            </ul>
            @if (reports().length) {
              <h3>{{ s.pickReports }}</h3>
              <ul class="rpt-checks">
                @for (r of reports(); track r.code) {
                  <li><label><input type="checkbox" name="report" [value]="r.code" [checked]="has('report', r.code)" (change)="toggle('report', r.code, r.title)"> {{ r.title }}</label></li>
                }
              </ul>
            }
            @if (savedReports().length) {
              <h3>{{ s.pickSaved }}</h3>
              <ul class="rpt-checks">
                @for (r of savedReports(); track r.id) {
                  <li><label><input type="checkbox" name="saved" [value]="r.id" [checked]="has('report', r.id)" (change)="toggle('report', r.id, r.name)"> {{ r.name }}</label></li>
                }
              </ul>
            }
          </fieldset>
          <div class="ww-formfoot">
            <button type="button" class="ww-btn" (click)="cancel()">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.save }}</button>
          </div>
        </form>
      }
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class DashboardEditPage implements OnInit {
  readonly s = rpt.dashEdit;
  readonly d = rpt.dash;
  readonly c = rpt.common;
  readonly f = REPORTS_FORMS;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly toast = inject(Toast);
  private readonly session = inject(Session);
  private readonly access = inject(ReportsAccess);
  private readonly destroyRef = inject(DestroyRef);
  readonly dirty = inject(DirtyTracker);
  private readonly attempt = new OpAttempt();
  private readonly shareAttempt = new OpAttempt();
  private id = '';

  readonly isNew = signal(false);
  readonly ready = signal(false);
  readonly dash = signal<DashboardView | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly name = signal('');
  readonly description = signal('');
  readonly tiles = signal<EditTile[]>([]);
  readonly kpis = signal<KpiListItem[]>([]);
  readonly reports = signal<CatalogItem[]>([]);
  readonly savedReports = signal<SavedReport[]>([]);
  readonly errs = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly shareOpen = signal(false);
  readonly shareFailure = signal<string | null>(null);
  readonly shareErrs = signal<Record<string, string>>({});

  readonly canEdit = computed(() => (this.isNew() ? canAuthor(this.access, this.session) : this.dash()?.actions.canEdit === true));
  readonly canShare = computed(() => !this.isNew() && this.dash()?.actions.canShare === true && this.dash()?.kind !== 'personal_copy');
  readonly audienceRoles = computed(() => (this.dash()?.audience?.roles ?? []).map((r) => r.roleId));
  private readonly noCosts = computed(() => this.access.view()?.viewCosts === 'none');

  ngOnInit(): void {
    const sub = this.route.paramMap.subscribe((p) => {
      this.id = p.get('id') ?? '';
      this.isNew.set(this.id === 'new');
      void this.load();
    });
    this.destroyRef.onDestroy(() => sub.unsubscribe());
    this.api.get<KpiListItem[]>('/reports/kpis').then((k) => this.kpis.set(Array.isArray(k) ? k : []), () => this.kpis.set([]));
    this.api.get<CatalogView>('/reports/catalog').then(
      (v) => this.reports.set((v?.families ?? []).flatMap((x) => x.items).filter((r) => r.available)),
      () => this.reports.set([]),
    );
    this.api.get<SavedReport[]>('/reports/saved').then((l) => this.savedReports.set(Array.isArray(l) ? l.filter((r) => r.state === 'active') : []), () => this.savedReports.set([]));
  }

  async load(): Promise<void> {
    this.error.set(null);
    this.failure.set(null);
    this.errs.set({});
    if (this.isNew()) {
      this.dash.set(null);
      this.name.set('');
      this.description.set('');
      this.tiles.set([]);
      this.ready.set(true);
      return;
    }
    try {
      const d = await this.api.get<DashboardView>(`/reports/dashboards/${encodeURIComponent(this.id)}`);
      this.apply(d);
      this.ready.set(true);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.error.set(x);
    }
  }

  private apply(d: DashboardView): void {
    this.dash.set(d);
    this.name.set(d.name);
    this.description.set(d.description ?? '');
    this.tiles.set([...d.tiles].sort((a, b) => a.position - b.position).map((t) => ({ kind: t.kind, ref: t.ref, title: t.title || t.ref, settings: t.settings ?? null })));
  }

  kind = (k: string) => this.s.kinds[k] ?? k;
  named = (pattern: string, t: EditTile) => fmt(pattern, { title: t.title });
  has = (kind: string, ref: string) => this.tiles().some((t) => t.kind === kind && t.ref === ref);
  costLocked = (k: KpiListItem) => k.needsCost && this.noCosts() && !this.has('kpi', k.code);

  toggle(kind: string, ref: string, title: string): void {
    if (this.has(kind, ref)) this.tiles.set(this.tiles().filter((t) => !(t.kind === kind && t.ref === ref)));
    else this.tiles.set([...this.tiles(), { kind, ref, title, settings: null }]);
    this.drop('tiles');
  }

  move(i: number, by: number, ev?: Event): void {
    const list = [...this.tiles()];
    const j = i + by;
    if (j < 0 || j >= list.length) return;
    [list[i], list[j]] = [list[j], list[i]];
    this.tiles.set(list);
    changed(ev);
  }

  removeAt(i: number, ev?: Event): void {
    this.tiles.set(this.tiles().filter((_, k) => k !== i));
    this.drop('tiles');
    changed(ev);
  }

  drop(key: string): void {
    if (!(key in this.errs())) return;
    const next = { ...this.errs() };
    delete next[key];
    this.errs.set(next);
  }

  cancel(): void {
    this.dirty.clear(this.f.dashEdit);
    void this.router.navigate(this.isNew() ? ['/reports/dashboards'] : ['/reports/dashboards', this.id]);
  }

  async save(): Promise<void> {
    if (this.busy()) return;
    const name = this.name().trim();
    if (!name) {
      this.errs.set({ name: this.s.nameRequired });
      setTimeout(() => document.getElementById('de-name')?.focus());
      return;
    }
    const tiles = this.tiles().map((t) => ({ kind: t.kind, ref: t.ref, ...(t.settings ? { settings: t.settings } : {}) }));
    const d = this.dash();
    const body = { name, description: this.description().trim() || null, tiles, layout: d?.layout ?? null, ...(d ? { rowVersion: d.rowVersion } : {}) };
    this.busy.set(true);
    this.failure.set(null);
    try {
      if (this.isNew()) {
        const made = await this.op.post<DashboardView>('/reports/dashboards', body, this.attempt.op(body));
        this.attempt.done();
        this.dirty.clear(this.f.dashEdit);
        this.toast.show(this.s.created);
        await this.router.navigate(['/reports/dashboards', made.id, 'edit'], { replaceUrl: true });
      } else {
        const saved = await this.op.put<DashboardView>(`/reports/dashboards/${encodeURIComponent(this.id)}`, body, this.attempt.op(body));
        this.attempt.done();
        this.dirty.clear(this.f.dashEdit);
        if (saved && typeof saved === 'object' && 'id' in saved) this.apply(saved);
        this.toast.show(this.s.saved);
      }
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      const fe = fieldErrors(x);
      const known = new Set(['name', 'description']);
      this.errs.set(Object.fromEntries(Object.entries(fe).filter(([k]) => known.has(k) || k === 'tiles')));
      if (!Object.keys(fe).length || Object.keys(fe).some((k) => !known.has(k))) {
        const code = codeOf(x);
        const msg = x.status === 412 ? this.c.conflict : detailOf(x, this.c.failed);
        this.failure.set(code ? `${msg} (${code})` : msg);
      }
    } finally {
      this.busy.set(false);
    }
  }

  openShare(): void {
    this.shareFailure.set(null);
    this.shareErrs.set({});
    this.shareOpen.set(true);
  }

  closeShare(): void {
    this.dirty.clear(this.f.dashShare);
    this.shareOpen.set(false);
  }

  async share(choice: ShareChoice): Promise<void> {
    const d = this.dash();
    if (!d || this.busy()) return;
    const body = { roles: choice.roles, siteIds: choice.siteIds, rowVersion: d.rowVersion };
    this.busy.set(true);
    this.shareFailure.set(null);
    try {
      const saved = await this.op.post<DashboardView>(`/reports/dashboards/${encodeURIComponent(d.id)}/share`, body, this.shareAttempt.op(body));
      this.shareAttempt.done();
      if (saved && typeof saved === 'object' && 'rowVersion' in saved) this.dash.set({ ...d, ...saved, tiles: saved.tiles ?? d.tiles });
      this.dirty.clear(this.f.dashShare);
      this.shareOpen.set(false);
      this.toast.show(rpt.share.saved);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.shareAttempt.done(x);
      const fe = fieldErrors(x);
      this.shareErrs.set(fe);
      this.shareFailure.set(x.status === 412 ? this.c.conflict : detailOf(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
