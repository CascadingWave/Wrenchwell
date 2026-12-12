import { HttpClient } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { OpApi } from '../work-orders/op-api';
import { ReportResult } from './report-table';
import { OpAttempt, REPORTS_FORMS, ReportRun, detailOf, fieldErrors, humanize } from './reports-models';
import { SavedReport, downloadOrQueue } from './reports-r3';
import { ExportStatus, ReportExportView } from './report-exports';
import { rpt } from './reports-strings';
import { ShareChoice, ShareForm } from './share-form';
import { exportRefusal } from './viewer';

type Section = { key: 'mine' | 'shared'; title: string; items: SavedReport[] };

/** A dataset code as a word ("ds_work_orders" reads "Work orders"). */
const datasetWord = (code: string) => humanize(code.replace(/^ds_/, ''));

/**
 * scr-rpt-saved "Saved reports" (/reports/saved; RPT-02-AC1/AC5/AC7, RPT-22): GET /reports/saved under Mine and Shared with me. The row
 * actions are the SERVER's (run, export, share, retire); Run opens /reports/saved/:id, which runs with the VIEWER's access (sharing never
 * widens). Share opens rpt-share-form (POST .../share { roles, siteIds } replaces the audience); Retire asks first and posts .../retire with a
 * reason and the row version (never a DELETE). A report its owner retired reads "This report was retired" and cannot run.
 */
@Component({
  selector: 'ww-rpt-saved',
  imports: [RouterLink, StateBanner, ShareForm, ExportStatus],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rpt-form{max-width:640px;min-width:0}.rpt-form .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}
    td{overflow-wrap:anywhere}.rpt-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2)}`],
  template: `
    <nav class="ww-crumbs" [attr.aria-label]="c.breadcrumb"><ol><li>{{ c.reports }}&ngsp;</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (exportError(); as x) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ x }}</p></div></div> }
    @if (queued(); as q) { <ww-rpt-export-status [view]="q" /> }
    @if (sharing(); as r) {
      <ww-rpt-share-form [formKey]="f.share" [name]="r.name" [initialRoles]="shareRoles(r)" [initialSites]="shareSites(r)" [busy]="busy()"
        [failure]="shareFailure()" [errors]="shareErrs()" (saved)="share(r, $event)" (cancelled)="closeShare()" />
    }
    @if (retiring(); as r) {
      <section class="ww-card" role="dialog" aria-modal="false" aria-labelledby="sr-retire-h">
        <h2 id="sr-retire-h">{{ retireTitle(r) }}</h2>
        <p class="ww-hint">{{ s.retireBody }}</p>
        <div class="rpt-form">
          @if (retireFailure(); as fl) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ fl }}</p></div></div> }
          <div class="ww-field" [class.is-invalid]="!!retireErr()"><label for="sr-retire-reason">{{ s.reason }} <span class="ww-req">{{ c.req }}</span></label>
            <textarea class="ww-textarea" id="sr-retire-reason" name="reason" rows="2" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value); retireErr.set(null)"
              [attr.aria-invalid]="retireErr() ? 'true' : null" [attr.aria-describedby]="retireErr() ? 'sr-retire-e' : null"></textarea>
            @if (retireErr(); as re) { <span class="ww-error" id="sr-retire-e">{{ re }}</span> }</div>
          <div class="ww-formfoot">
            <button type="button" class="ww-btn" (click)="retiring.set(null)">{{ s.keep }}</button>
            <button type="button" class="ww-btn ww-btn--danger" [disabled]="busy()" (click)="retire(r)">{{ s.retireSubmit }}</button>
          </div>
        </div>
      </section>
    }
    @if (error(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (list()) {
      @for (sec of sections(); track sec.key) {
        <section [attr.aria-labelledby]="'sr-sec-' + sec.key">
          <h2 [id]="'sr-sec-' + sec.key">{{ sec.title }}</h2>
          @if (!sec.items.length) { <p class="ww-hint">{{ s.emptySection }}</p> }
          @else {
            <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ caption(sec.title) }}</caption>
              <thead><tr><th scope="col">{{ s.name }}</th><th scope="col">{{ s.dataset }}</th><th scope="col">{{ s.owner }}</th><th scope="col">{{ s.sharing }}</th>
                <th scope="col">{{ s.state }}</th><th scope="col">{{ s.actions }}</th></tr></thead>
              <tbody>
                @for (r of sec.items; track r.id) {
                  <tr>
                    <td class="ww-rec">{{ r.name }}&ngsp;</td>
                    <td>{{ dataset(r.dataset) }}&ngsp;</td>
                    <td>{{ r.ownerName ?? c.none }}&ngsp;</td>
                    <td>{{ audience(r) }}&ngsp;</td>
                    <td>{{ r.state === 'active' ? s.active : s.retiredState }}&ngsp;</td>
                    <td><span class="rpt-acts">
                      @if (r.state === 'active') {
                        @if (can(r, 'run')) { <a class="ww-btn ww-btn-sm" [routerLink]="['/reports/saved', r.id]">{{ s.run }}</a> }
                        @if (can(r, 'export')) { <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="exportCsv(r)">{{ s.download }}</button> }
                        @if (can(r, 'share')) { <button type="button" class="ww-btn ww-btn-sm" (click)="openShare(r)">{{ s.share }}</button> }
                        @if (can(r, 'retire')) { <button type="button" class="ww-btn ww-btn-sm" (click)="askRetire(r)">{{ s.retire }}</button> }
                      }
                    </span></td>
                  </tr>
                }
              </tbody></table></div>
          }
        </section>
      }
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class SavedReportsPage implements OnInit {
  readonly s = rpt.saved;
  readonly c = rpt.common;
  readonly f = REPORTS_FORMS;
  private readonly api = inject(Api);
  private readonly http = inject(HttpClient);
  private readonly op = inject(OpApi);
  private readonly toast = inject(Toast);
  readonly dirty = inject(DirtyTracker);
  private readonly shareAttempt = new OpAttempt();
  private readonly retireAttempt = new OpAttempt();

  readonly list = signal<SavedReport[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly busy = signal(false);
  readonly exportError = signal<string | null>(null);
  /** Run 7 R3 (ONB-R7-8): the export answered 202 (queued above queue_rows): its status, no file saved. */
  readonly queued = signal<ReportExportView | null>(null);
  readonly sharing = signal<SavedReport | null>(null);
  readonly shareFailure = signal<string | null>(null);
  readonly shareErrs = signal<Record<string, string>>({});
  readonly retiring = signal<SavedReport | null>(null);
  readonly reason = signal('');
  readonly retireErr = signal<string | null>(null);
  readonly retireFailure = signal<string | null>(null);

  readonly sections = computed<Section[]>(() => {
    const all = this.list() ?? [];
    return [{ key: 'mine', title: this.s.mine, items: all.filter((r) => r.mine) }, { key: 'shared', title: this.s.shared, items: all.filter((r) => !r.mine) }];
  });

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const l = await this.api.get<SavedReport[]>('/reports/saved');
      this.list.set(Array.isArray(l) ? l : []);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.error.set(x);
    }
  }

  can = (r: SavedReport, a: string) => (r.actions ?? []).includes(a);
  dataset = datasetWord;
  caption = (t: string) => fmt(this.s.caption, { section: t });
  retireTitle = (r: SavedReport) => fmt(this.s.retireTitle, { name: r.name });
  shareRoles = (r: SavedReport) => (r.shares ?? []).filter((x) => x.roleId).map((x) => x.roleId!);
  shareSites = (r: SavedReport) => (r.shares ?? []).filter((x) => x.siteId).map((x) => x.siteId!);
  audience(r: SavedReport): string {
    const names = (r.shares ?? []).map((x) => x.roleName ?? x.siteName).filter((x): x is string => !!x);
    return names.length ? names.join(', ') : this.s.private;
  }

  private replace(r: SavedReport): void {
    this.list.set((this.list() ?? []).map((x) => (x.id === r.id ? { ...x, ...r } : x)));
  }

  async exportCsv(r: SavedReport): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.exportError.set(null);
    try {
      // fix round 3 FR-R7-7: above queue_rows the GET answers 422 and the same press queues through POST /reports/exports
      const q = await downloadOrQueue<ReportExportView>(this.http, this.api, `/reports/saved/${encodeURIComponent(r.id)}/export`, {}, { savedReportId: r.id });
      this.queued.set(q);
      if (!q) this.toast.show(rpt.viewer.exported);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.exportError.set(exportRefusal(x));
    } finally {
      this.busy.set(false);
    }
  }

  openShare(r: SavedReport): void {
    this.retiring.set(null);
    this.shareFailure.set(null);
    this.shareErrs.set({});
    this.sharing.set(r);
  }

  closeShare(): void {
    this.dirty.clear(this.f.share);
    this.sharing.set(null);
  }

  async share(r: SavedReport, choice: ShareChoice): Promise<void> {
    if (this.busy()) return;
    const body = { roles: choice.roles, siteIds: choice.siteIds };
    this.busy.set(true);
    this.shareFailure.set(null);
    try {
      const saved = await this.op.post<SavedReport>(`/reports/saved/${encodeURIComponent(r.id)}/share`, body, this.shareAttempt.op({ id: r.id, ...body }));
      this.shareAttempt.done();
      if (saved && typeof saved === 'object' && 'id' in saved) this.replace(saved);
      this.dirty.clear(this.f.share);
      this.sharing.set(null);
      this.toast.show(rpt.share.saved);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.shareAttempt.done(x);
      this.shareErrs.set(fieldErrors(x));
      this.shareFailure.set(detailOf(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }

  askRetire(r: SavedReport): void {
    this.sharing.set(null);
    this.reason.set('');
    this.retireErr.set(null);
    this.retireFailure.set(null);
    this.retiring.set(r);
    setTimeout(() => document.getElementById('sr-retire-reason')?.focus());
  }

  async retire(r: SavedReport): Promise<void> {
    if (this.busy()) return;
    const body = { reason: this.reason().trim() || null, rowVersion: r.rowVersion };
    this.busy.set(true);
    this.retireFailure.set(null);
    try {
      const saved = await this.op.post<SavedReport>(`/reports/saved/${encodeURIComponent(r.id)}/retire`, body, this.retireAttempt.op({ id: r.id, ...body }));
      this.retireAttempt.done();
      if (saved && typeof saved === 'object' && 'id' in saved) this.replace(saved);
      this.retiring.set(null);
      this.toast.show(this.s.retired);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.retireAttempt.done(x);
      const fe = fieldErrors(x);
      if (fe['reason']) this.retireErr.set(fe['reason']);
      else this.retireFailure.set(detailOf(x, x.status === 412 ? this.c.conflict : this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }
}

/**
 * One saved report run (/reports/saved/:id; RPT-02-AC5): GET /reports/saved/{id}/run with the VIEWER's access (a cost column the viewer may not
 * see is absent, with the server's notice; another site's rows are absent). A refusal (K315: the A11 catalog rule) is shown, never hidden.
 */
@Component({
  selector: 'ww-rpt-saved-run',
  imports: [RouterLink, StateBanner, ReportResult, ExportStatus],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rpt-bar{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:center;margin:var(--ww-s2) 0}`],
  template: `
    <nav class="ww-crumbs" [attr.aria-label]="c.breadcrumb"><ol><li>{{ c.reports }}&ngsp;</li><li><a routerLink="/reports/saved">{{ s.back }}</a>&ngsp;</li>
      <li aria-current="page">{{ heading() }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ heading() }}</h1>
      @if (report()?.description; as d) { <p class="ww-sub">{{ d }}</p> }</div></div>
    @if (exportError(); as x) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ x }}</p></div></div> }
    @if (queued(); as q) { <ww-rpt-export-status [view]="q" /> }
    @if (report()?.state === 'retired') {
      <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><div><p>{{ s.retiredState }}</p></div></div>
    } @else if (error(); as e) { <ww-state [error]="e" [what]="s.whatOne" (retry)="load()" /> }
    @else if (run(); as r) {
      <div class="rpt-bar">
        <span class="ww-asof">&ngsp;{{ r.live ? v.live : v.snapshot }}&ngsp;</span>
        @if (canExport()) { <button type="button" class="ww-btn" [disabled]="exporting()" (click)="exportCsv()">{{ s.download }}</button> }
      </div>
      <ww-rpt-result [run]="r" />
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class SavedRunPage implements OnInit {
  readonly s = rpt.saved;
  readonly v = rpt.viewer;
  readonly c = rpt.common;
  private readonly api = inject(Api);
  private readonly http = inject(HttpClient);
  private readonly route = inject(ActivatedRoute);
  private readonly toast = inject(Toast);
  private readonly destroyRef = inject(DestroyRef);
  private id = '';
  private seq = 0;

  readonly report = signal<SavedReport | null>(null);
  readonly run = signal<ReportRun | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly exportError = signal<string | null>(null);
  /** Run 7 R3 (ONB-R7-8): the export answered 202 (queued above queue_rows): its status, no file saved. */
  readonly queued = signal<ReportExportView | null>(null);
  readonly exporting = signal(false);
  readonly heading = computed(() => this.report()?.name ?? this.run()?.title ?? this.s.whatOne);
  readonly canExport = computed(() => (this.report()?.actions ?? []).includes('export'));

  ngOnInit(): void {
    const sub = this.route.paramMap.subscribe((p) => {
      this.id = p.get('id') ?? '';
      this.report.set(null);
      this.run.set(null);
      this.api.get<SavedReport>(`/reports/saved/${encodeURIComponent(this.id)}`).then((r) => this.report.set(r), () => this.report.set(null));
      void this.load();
    });
    this.destroyRef.onDestroy(() => sub.unsubscribe());
  }

  async load(): Promise<void> {
    const seq = ++this.seq;
    this.error.set(null);
    try {
      const r = await this.api.get<ReportRun>(`/reports/saved/${encodeURIComponent(this.id)}/run`);
      if (seq === this.seq) this.run.set(r);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (seq === this.seq) this.error.set(x);
    }
  }

  async exportCsv(): Promise<void> {
    if (this.exporting()) return;
    this.exporting.set(true);
    this.exportError.set(null);
    try {
      // fix round 3 FR-R7-7: above queue_rows the GET answers 422 and the same press queues through POST /reports/exports
      const q = await downloadOrQueue<ReportExportView>(this.http, this.api, `/reports/saved/${encodeURIComponent(this.id)}/export`, {}, { savedReportId: this.id });
      this.queued.set(q);
      if (!q) this.toast.show(this.v.exported);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.exportError.set(exportRefusal(x));
    } finally {
      this.exporting.set(false);
    }
  }
}
