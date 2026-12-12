import { HttpClient } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { ReportResult } from './report-table';
import { ReportRun, codeOf, detailOf } from './reports-models';
import { CatalogItem, CatalogView, PRINT_ROWS, countText, downloadOrQueue, filterQuery } from './reports-r3';
import { rpt } from './reports-strings';
import { ExportStatus, ReportExportView } from './report-exports';

/** The run's largest page (the server's MaxPageSize); the print view asks pages of this size when the answer is paged. */
const PAGE_MAX = 200;

/** The words of a refused export (RPT-23-AC4, K316): the server's row count and limit, else its detail. */
export function exportRefusal(x: ApiError): string {
  const s = rpt.viewer;
  const b = (x.body && typeof x.body === 'object' ? x.body : {}) as Record<string, unknown>;
  const n = (k: string) => (typeof b[k] === 'number' ? countText(b[k] as number) : null);
  const code = codeOf(x);
  if (code === 'export_too_large' && n('rowCount') && n('maxRows')) return fmt(s.tooLarge, { rows: n('rowCount')!, max: n('maxRows')! });
  return detailOf(x, s.exportFailed);
}

/** A run refused because the report is not set up (422 report_not_available): the server's reason. */
function notSetUp(x: ApiError): string | null {
  return x.status === 422 && codeOf(x) === 'report_not_available' ? detailOf(x, rpt.viewer.notSetUp) : null;
}

/**
 * scr-rpt-viewer (/reports/catalog/:code; RPT-01-AC2/AC3/AC5/AC6, RPT-02-AC6, RPT-23-AC1/AC2/AC4): GET /reports/catalog/{code}/run with the
 * site and the URL's filters; the server's title, columns, rows, notice and empty text; "Live" for a live report. "Download CSV" (the server's
 * canExport) goes through the API client so a refusal shows on the page; "Print view" opens catalog/:code/print with the same filters (no other
 * output format). A report that is not set up shows the server's reason; a site outside the caller's view is the missing-record state.
 */
@Component({
  selector: 'ww-rpt-viewer',
  imports: [RouterLink, StateBanner, ReportResult, ExportStatus],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rpt-bar{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:center;margin:var(--ww-s2) 0}`],
  template: `
    <nav class="ww-crumbs" [attr.aria-label]="c.breadcrumb"><ol><li>{{ c.reports }}&ngsp;</li><li><a routerLink="/reports/catalog">{{ rpt.catalog.title }}</a>&ngsp;</li>
      <li aria-current="page">{{ heading() }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ heading() }}</h1>
      @if (item()?.description; as d) { <p class="ww-sub">{{ d }}</p> }</div></div>
    <form class="ww-filters" role="search" [attr.aria-label]="s.filters" (submit)="$event.preventDefault(); apply()">
      <div class="ww-field"><label for="rv-site">{{ s.site }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="rv-site" name="siteId" [value]="site()" (change)="site.set($any($event.target).value)">
          <option value="">{{ s.allSites }}</option>
          @for (st of sites(); track st.id) { <option [value]="st.id" [selected]="st.id === site()">{{ st.name }}</option> }
        </select></div>
      <div class="ww-field"><button type="submit" class="ww-btn">{{ s.apply }}</button></div>
    </form>
    @if (appliedText(); as a) { <p class="ww-hint">{{ a }}</p> }
    @if (exportError(); as x) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ x }}</p></div></div> }
    @if (queued(); as q) { <ww-rpt-export-status [view]="q" /> }
    @if (reason(); as n) {
      <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><div><h2>{{ s.notSetUp }}</h2><p>{{ n }}</p></div></div>
    } @else if (error(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (run(); as r) {
      <div class="rpt-bar">
        <span class="ww-asof">&ngsp;{{ r.live ? s.live : s.snapshot }}&ngsp;</span>
        @if (canExport()) { <button type="button" class="ww-btn" [disabled]="exporting()" (click)="exportCsv()">{{ s.download }}</button> }
        <button type="button" class="ww-btn" (click)="print()">{{ s.print }}</button>
      </div>
      <ww-rpt-result [run]="r" />
      @if (pages() > 1) {
        <div class="ww-actions">
          <button type="button" class="ww-btn" [disabled]="page() <= 1" (click)="go(-1)">{{ s.previous }}</button>
          <span>{{ pageText() }}</span>
          <button type="button" class="ww-btn" [disabled]="page() >= pages()" (click)="go(1)">{{ s.next }}</button>
        </div>
      }
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class ReportViewerPage implements OnInit {
  readonly rpt = rpt;
  readonly s = rpt.viewer;
  readonly c = rpt.common;
  private readonly api = inject(Api);
  private readonly http = inject(HttpClient);
  private readonly session = inject(Session);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly toast = inject(Toast);
  private readonly destroyRef = inject(DestroyRef);
  private code = '';
  private seq = 0;

  readonly item = signal<CatalogItem | null>(null);
  readonly run = signal<ReportRun | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly reason = signal<string | null>(null);
  readonly exportError = signal<string | null>(null);
  readonly exporting = signal(false);
  /** Run 7 R3 (ONB-R7-8): the export answered 202 (queued above queue_rows): its status, no file saved. */
  readonly queued = signal<ReportExportView | null>(null);
  readonly site = signal('');
  readonly page = signal(1);
  readonly filters = signal<Record<string, string>>({});
  private appliedSite = '';

  readonly sites = computed(() => this.session.me()?.sites ?? []);
  readonly heading = computed(() => this.run()?.title ?? this.item()?.title ?? this.code);
  readonly canExport = computed(() => this.item()?.canExport === true);
  readonly pages = computed(() => {
    const r = this.run();
    if (!r || !r.pageSize) return 1;
    return Math.max(1, Math.ceil(Math.min(r.total, r.maxRows || r.total) / r.pageSize));
  });
  readonly pageText = computed(() => fmt(this.s.page, { page: this.page(), pages: this.pages() }));
  readonly appliedText = computed(() => {
    const f = Object.entries(this.filters());
    return f.length ? fmt(this.s.applied, { list: f.map(([k, v]) => `${k}: ${v}`).join(', ') }) : null;
  });

  ngOnInit(): void {
    const sub = this.route.paramMap.subscribe((p) => {
      this.code = p.get('code') ?? '';
      const q = this.route.snapshot.queryParams as Record<string, string>;
      this.filters.set(filterQuery(q));
      this.site.set(q['siteId'] ?? '');
      this.appliedSite = this.site();
      this.page.set(1);
      void this.loadItem();
      void this.load();
    });
    this.destroyRef.onDestroy(() => sub.unsubscribe());
  }

  private async loadItem(): Promise<void> {
    try {
      const v = await this.api.get<CatalogView>('/reports/catalog');
      this.item.set((v?.families ?? []).flatMap((f) => f.items).find((i) => i.code === this.code) ?? null);
    } catch {
      this.item.set(null); // the run still answers; without the catalog entry there is no export action
    }
  }

  private query(): Record<string, string | number | null> {
    return { ...this.filters(), siteId: this.appliedSite || null };
  }

  async load(): Promise<void> {
    const seq = ++this.seq;
    this.error.set(null);
    this.reason.set(null);
    try {
      const r = await this.api.get<ReportRun>(`/reports/catalog/${encodeURIComponent(this.code)}/run`, { ...this.query(), page: this.page() > 1 ? this.page() : null });
      if (seq === this.seq) this.run.set(r);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (seq !== this.seq) return;
      this.run.set(null);
      const n = notSetUp(x);
      if (n) this.reason.set(n);
      else this.error.set(x);
    }
  }

  apply(): void {
    this.appliedSite = this.site();
    this.page.set(1);
    this.exportError.set(null);
    void this.load();
  }

  go(by: number): void {
    this.page.set(Math.min(this.pages(), Math.max(1, this.page() + by)));
    void this.load();
  }

  async exportCsv(): Promise<void> {
    if (this.exporting()) return;
    this.exporting.set(true);
    this.exportError.set(null);
    try {
      // fix round 3 FR-R7-7: above queue_rows the GET answers 422 and the same press queues through POST /reports/exports
      const q = await downloadOrQueue<ReportExportView>(this.http, this.api, `/reports/catalog/${encodeURIComponent(this.code)}/export`,
        this.query() as Record<string, string | null>, { reportCode: this.code });
      this.queued.set(q);
      if (!q) this.toast.show(this.s.exported);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.exportError.set(exportRefusal(x));
    } finally {
      this.exporting.set(false);
    }
  }

  print(): void {
    const q = { ...this.filters(), ...(this.appliedSite ? { siteId: this.appliedSite } : {}) };
    void this.router.navigate(['/reports/catalog', this.code, 'print'], { queryParams: q });
  }
}

/**
 * The print view (/reports/catalog/:code/print; RPT-23-AC6, K320): the server's print mode (run?print=true answers up to the print cap, rule
 * reporting.print max_rows, in one response; an older answer of one page is paged up to the cap), with the server's notice or "Printing the
 * first N of M rows; export CSV for all" when there are more. Print and CSV are the only outputs.
 */
@Component({
  selector: 'ww-rpt-print',
  imports: [RouterLink, StateBanner, ReportResult],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rpt-bar{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:center;margin:var(--ww-s2) 0}
    @media print{.rpt-bar{display:none}}`],
  template: `
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ run()?.title ?? code }}</h1></div></div>
    <div class="rpt-bar">
      <a class="ww-btn" [routerLink]="['/reports/catalog', code]" [queryParams]="back()">{{ s.back }}</a>
      <button type="button" class="ww-btn ww-btn--primary" (click)="printNow()">{{ s.printNow }}</button>
    </div>
    @if (reason(); as n) {
      <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><div><h2>{{ s.notSetUp }}</h2><p>{{ n }}</p></div></div>
    } @else if (error(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (run(); as r) {
      <p class="ww-asof">&ngsp;{{ r.live ? s.live : s.snapshot }}&ngsp;</p>
      @if (appliedText(); as a) { <p class="ww-hint">{{ a }}</p> }
      <ww-rpt-result [run]="r" [printCap]="cap" />
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class ReportPrintPage implements OnInit {
  readonly s = rpt.viewer;
  readonly c = rpt.common;
  readonly cap = PRINT_ROWS;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  code = '';
  private q: Record<string, string> = {};

  readonly run = signal<ReportRun | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly reason = signal<string | null>(null);
  readonly back = signal<Record<string, string>>({});
  readonly appliedText = computed(() => {
    const f = Object.entries(filterQuery(this.back()));
    return f.length ? fmt(this.s.applied, { list: f.map(([k, v]) => `${k}: ${v}`).join(', ') }) : null;
  });

  ngOnInit(): void {
    this.code = this.route.snapshot.paramMap.get('code') ?? '';
    this.q = { ...(this.route.snapshot.queryParams as Record<string, string>) };
    delete this.q['print'];
    delete this.q['page'];
    delete this.q['pageSize'];
    this.back.set(this.q);
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    this.reason.set(null);
    const path = `/reports/catalog/${encodeURIComponent(this.code)}/run`;
    try {
      let first: ReportRun | null = null;
      const rows: Record<string, unknown>[] = [];
      for (let page = 1; page <= 50; page++) {
        const size: number = page > 1 && first ? first.pageSize : PAGE_MAX;
        const r: ReportRun = await this.api.get<ReportRun>(path, { ...this.q, print: true, page: page > 1 ? page : null, pageSize: size });
        first ??= r;
        rows.push(...(r.rows ?? []));
        const want = Math.min(r.total, this.cap);
        // the server's print mode answers everything up to the cap at once; a paged answer (pageSize below the cap) is asked again
        if (rows.length >= want || !r.rows?.length || r.rows.length < r.pageSize || r.pageSize >= this.cap || page * r.pageSize >= this.cap) break;
      }
      this.run.set({ ...first!, rows: rows.slice(0, this.cap) });
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const n = notSetUp(x);
      if (n) this.reason.set(n);
      else this.error.set(x);
    }
  }

  printNow(): void {
    try {
      window.print();
    } catch {
      // printing is the browser's; nothing to do when it is not available
    }
  }
}
