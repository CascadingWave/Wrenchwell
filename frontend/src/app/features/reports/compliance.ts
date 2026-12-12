import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Title } from '@angular/platform-browser';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { refR7 } from '../../core/strings/refrigerant';
import { Session } from '../../core/session';
import { StateBanner } from '../../shell/ui';
import { ComplianceReportItem, ReportColumn, ReportRun, codeOf, detailOf, formatValue, humanize } from './reports-models';
import { rpt } from './reports-strings';
import { food } from '../../core/strings/food'; // Run 15 R8 (FDA-54)
import { calibrationResultText } from '../food/food-r8-models';

/**
 * scr-rpt-compliance, the list (/reports/compliance; RPT-15-AC8, K306): the compliance reports the caller may run (the server filters them by
 * the source verbs). A source that is not built shows the server's reason and module, no count, no zero, no green state and no run link.
 */
@Component({
  selector: 'ww-rpt-compliance',
  preserveWhitespaces: true,
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rpt-reports{list-style:none;padding:0;margin:0;display:grid;grid-template-columns:repeat(auto-fit,minmax(260px,1fr));gap:var(--ww-s3)}
    .rpt-reports>li{min-width:0}.rpt-reports p{margin:var(--ww-s1) 0 0}`],
  template: `
    <nav class="ww-crumbs" [attr.aria-label]="c.breadcrumb"><ol><li>{{ c.reports }}&ngsp;</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (error(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (items(); as list) {
      @if (!list.length) { <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p></div> }
      @else {
        <p class="ww-asof">{{ s.live }}</p>
        <ul class="rpt-reports" [attr.aria-label]="s.caption">
          @for (r of list; track r.code) {
            <li class="ww-card">
              @if (r.available) {
                <h2 class="ww-h3"><a [routerLink]="['/reports/compliance', r.code]">{{ r.title }}</a></h2>
                <p class="ww-hint">{{ source(r) }}</p>
              } @else {
                <h2 class="ww-h3">{{ r.title }}</h2>
                <p><span class="ww-chip ww-chip--neutral">{{ s.notSetUp }}</span></p>
                @if (r.reason) { <p>{{ r.reason }}</p> }
                @if (r.module) { <p class="ww-hint">{{ moduleText(r.module) }}</p> }
              }
            </li>
          }
        </ul>
      }
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class CompliancePage implements OnInit {
  readonly s = rpt.compliance;
  readonly c = rpt.common;
  private readonly api = inject(Api);
  readonly items = signal<ComplianceReportItem[] | null>(null);
  readonly error = signal<ApiError | null>(null);

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const l = await this.api.get<ComplianceReportItem[]>('/reports/compliance');
      this.items.set(Array.isArray(l) ? l : []);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.error.set(x);
    }
  }

  moduleText = (m: string) => fmt(this.s.module, { module: m });
  source = (r: ComplianceReportItem) => fmt(this.s.source, { area: humanize(r.sourceArea) });
}

/**
 * scr-rpt-compliance, one report (/reports/compliance/:code; RPT-15-AC1/AC3/AC9, K299, K306): exactly the server's columns and rows in the
 * server's order (never calibrated first; no client re-sort), "Live", the row cap notice, the server's empty text. The PM report's percentage
 * is the server's summary (pm.compliance live under the version in force), never computed here and never 0 when absent. A source that is not
 * built answers 422 report_not_available ("Not set up"); an unknown or out-of-scope code answers 404.
 */
@Component({
  selector: 'ww-rpt-compliance-report',
  preserveWhitespaces: true,
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`td{overflow-wrap:anywhere}.rpt-sum{display:flex;flex-wrap:wrap;gap:var(--ww-s3);margin:0}`],
  template: `
    <nav class="ww-crumbs" [attr.aria-label]="c.breadcrumb"><ol><li>{{ c.reports }}&ngsp;</li><li><a routerLink="/reports/compliance">{{ s.back }}</a>&ngsp;</li><li aria-current="page">{{ heading() }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ heading() }}</h1></div></div>
    <form class="ww-filters" role="search" [attr.aria-label]="s.filters" (submit)="$event.preventDefault(); load()">
      <div class="ww-field"><label for="cr-site">{{ s.site }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="cr-site" name="siteId" [value]="site()" (change)="site.set($any($event.target).value); load()">
          <option value="">{{ s.allSites }}</option>
          @for (st of sites(); track st.id) { <option [value]="st.id" [selected]="st.id === site()">{{ st.name }}</option> }
        </select></div>
      <div class="ww-field"><label for="cr-from">{{ s.from }} <span class="ww-req">{{ c.opt }}</span></label>
        <input class="ww-input" id="cr-from" type="date" name="from" [value]="from()" (change)="from.set($any($event.target).value); load()"></div>
      <div class="ww-field"><label for="cr-to">{{ s.to }} <span class="ww-req">{{ c.opt }}</span></label>
        <input class="ww-input" id="cr-to" type="date" name="to" [value]="to()" (change)="to.set($any($event.target).value); load()"></div>
    </form>
    @if (notSetUp(); as n) {
      <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><div><h2>{{ s.notSetUp }}</h2><p>{{ n }}</p></div></div>
    } @else if (notFound()) {
      <div class="ww-empty"><h2>{{ s.notFound }}</h2><p>{{ s.notFoundBody }}</p></div>
    } @else if (error(); as e) { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    @else if (run(); as r) {
      <p class="ww-asof">{{ s.live }}</p>
      @if (r.formulaText || r.rulesText || r.definitionVersion) {
        <section class="ww-card" aria-labelledby="cr-fx-h" data-testid="report-formula"><h2 id="cr-fx-h">{{ fx.formula }}</h2>
          @if (r.formulaText) { <p><strong>{{ fx.formulaLabel }}:</strong> {{ r.formulaText }}</p> }
          @if (r.rulesText) { <p><strong>{{ fx.rules }}:</strong> {{ r.rulesText }}</p> }
          <!-- Run 15 R8 (FDA-54): the definition version the pack states, beside the formula -->
          @if (r.definitionVersion) { <p class="ww-hint">{{ versionText(r.definitionVersion) }}</p> }</section>
      }
      @if (summaryLines().length) {
        <section class="ww-card" aria-labelledby="cr-sum-h"><h2 id="cr-sum-h">{{ s.summary }}</h2>
          @for (l of summaryLines(); track $index) { <p>{{ l }}</p> }</section>
      }
      @if (r.truncated) { <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><div><p>{{ truncatedText(r) }}</p></div></div> }
      @if (!r.rows.length) { <div class="ww-empty"><h2>{{ r.emptyText ?? c.noData }}</h2></div> }
      @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ r.title }}</caption>
          <thead><tr>@for (col of r.columns; track col.key) { <th scope="col" [class.ww-r]="col.type === 'number' || col.type === 'money'">{{ col.label }}</th> }</tr></thead>
          <tbody>@for (row of r.rows; track $index) {
            <tr>@for (col of r.columns; track col.key) { <td [class.ww-r]="col.type === 'number' || col.type === 'money'">@if (linkOf(row, col); as href) { <a [routerLink]="href">{{ s.openLink }}</a> } @else { {{ cell(row, col) }} }&ngsp;</td> }</tr>
          }</tbody></table></div>
        <p class="ww-hint">{{ countText(r.rows.length) }}</p>
      }
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class ComplianceReportPage implements OnInit {
  readonly s = rpt.compliance;
  readonly c = rpt.common;
  readonly fx = refR7.report;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly route = inject(ActivatedRoute);
  private readonly title = inject(Title);
  private readonly destroyRef = inject(DestroyRef);
  private code = '';
  private seq = 0;

  readonly site = signal('');
  readonly from = signal('');
  readonly to = signal('');
  readonly run = signal<ReportRun | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly notSetUp = signal<string | null>(null);
  readonly notFound = signal(false);

  readonly sites = computed(() => this.session.me()?.sites ?? []);
  readonly heading = computed(() => this.run()?.title ?? this.s.viewerTitle);

  /** The server's summary as lines: the PM report's percentage under its version, else the named counts (no figure the server did not give). */
  readonly summaryLines = computed<string[]>(() => {
    const sum = this.run()?.summary;
    if (!sum || typeof sum !== 'object') return [];
    const out: string[] = [];
    if (typeof sum['kpi'] === 'string') {
      const pct = sum['percent'];
      if (typeof pct === 'number') {
        out.push(fmt(this.s.pmLine, { kpi: sum['kpi'] as string, percent: `${new Intl.NumberFormat('en-US', { minimumFractionDigits: 1, maximumFractionDigits: 1 }).format(pct)}%`, n: String(sum['versionNo'] ?? '') }));
      } else {
        out.push(fmt(this.s.pmNa, { reason: typeof sum['reason'] === 'string' ? (sum['reason'] as string) : this.c.notAvailable }));
      }
      const ex = sum['excluded'];
      if (ex && typeof ex === 'object') {
        const entries = Object.entries(ex as Record<string, unknown>).filter(([, v]) => typeof v === 'number') as [string, number][];
        if (entries.length) {
          out.push(fmt(this.s.excluded, { n: entries.reduce((a, [, v]) => a + v, 0), parts: entries.map(([k, v]) => `${k.replace(/_/g, ' ')} ${v}`).join(', ') }));
        }
      }
    }
    const counts = Object.entries(sum).filter(([k, v]) => typeof v === 'number' && k in this.s.summaryKeys) as [string, number][];
    if (counts.length) out.push(counts.map(([k, v]) => `${this.s.summaryKeys[k]}: ${v}`).join('; '));
    return out;
  });

  ngOnInit(): void {
    const sub = this.route.paramMap.subscribe((p) => {
      const code = p.get('code') ?? '';
      if (code === this.code) return;
      this.code = code;
      this.run.set(null);
      void this.load();
    });
    this.destroyRef.onDestroy(() => sub.unsubscribe());
  }

  async load(): Promise<void> {
    const seq = ++this.seq;
    this.error.set(null);
    this.notSetUp.set(null);
    this.notFound.set(false);
    try {
      const r = await this.api.get<ReportRun>(`/reports/compliance/${encodeURIComponent(this.code)}`, {
        siteId: this.site() || null, from: this.from() || null, to: this.to() || null,
      });
      if (seq !== this.seq) return;
      this.run.set(r);
      this.title.setTitle(`${r.title} - Wrenchwell`);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (seq !== this.seq) return;
      this.run.set(null);
      if (x.status === 404) this.notFound.set(true);
      else if (x.status === 422 && codeOf(x) === 'report_not_available') this.notSetUp.set(detailOf(x, this.s.notSetUp));
      else this.error.set(x);
    }
  }

  /** Run 14 R7 (REF-68 owner, age and LINK; REF-67): a pack source's "link" column holds an in-app path; it renders as a link, never a raw path. */
  linkOf(row: Record<string, unknown>, col: ReportColumn): string | null {
    const v = row[col.key];
    return col.key === 'link' && typeof v === 'string' && v.startsWith('/') && !v.startsWith('//') ? v : null;
  }

  cell(row: Record<string, unknown>, col: ReportColumn): string {
    const v = row[col.key];
    if (v === null || v === undefined || v === '') return this.c.none;
    // Run 15 R8 (FDA-54): the calibration report's latest result in words (pass, fail, adjusted)
    if (col.key === 'latestResult' && this.run()?.code === 'cmp_calibration') return calibrationResultText(v) ?? String(v);
    if (typeof v === 'number') return col.type === 'money' ? formatValue(v, 'usd') : String(v);
    if (typeof v === 'boolean') return v ? rpt.yes : rpt.no;
    // Run 15 R4 (REC-57, spec 4.8): a pack row's list (roles, sites) and count map (hash_alg_counts) as words, never "[object Object]"
    if (Array.isArray(v)) return v.length ? v.map((x) => (x !== null && typeof x === 'object' ? JSON.stringify(x) : String(x))).join(', ') : this.c.none;
    if (typeof v === 'object') {
      const parts = Object.entries(v as Record<string, unknown>).map(([k, x]) => `${k}: ${x !== null && typeof x === 'object' ? JSON.stringify(x) : String(x)}`);
      return parts.length ? parts.join(', ') : this.c.none;
    }
    return String(v);
  }

  versionText = (v: string) => fmt(food.r8.reports.version, { version: v });
  truncatedText = (r: ReportRun) => fmt(this.s.truncated, { total: new Intl.NumberFormat('en-US').format(r.total), shown: new Intl.NumberFormat('en-US').format(r.rows.length) });
  countText = (n: number) => (n === 1 ? this.s.countOne : fmt(this.s.count, { count: n }));
}
