import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { StateBanner } from '../../shell/ui';
import { TrendChart, TrendChartPoint } from './charts/trend-chart';
import { DataQualityDashboard, linkParts } from './reports-models';
import { rpt } from './reports-strings';

/**
 * scr-rpt-dq (/reports/data-quality; RPT-18-AC1..AC5, K300): the open data-quality items by kind (the server's label, count, oldest age and
 * the server's fix link), by site and by age bucket, the acknowledged count apart, the work-order measures with the server's excluded line
 * (absent when the server leaves them out: never 0) and the three "Not set up" tiles of WOM-46 (the server's label, no figure, never a green
 * state). The counts are LIVE; the trend is the snapshot series with the server's label ("as of ..." or "Trend starts ..."). Read only.
 */
@Component({
  selector: 'ww-rpt-dq',
  preserveWhitespaces: true,
  imports: [RouterLink, StateBanner, TrendChart],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rpt-tiles{list-style:none;padding:0;margin:0 0 var(--ww-s3);display:grid;grid-template-columns:repeat(auto-fit,minmax(220px,1fr));gap:var(--ww-s3)}
    .rpt-tiles>li{min-width:0}.rpt-chart{max-width:100%;min-width:0;overflow:hidden}td{overflow-wrap:anywhere}`],
  template: `
    <nav class="ww-crumbs" [attr.aria-label]="c.breadcrumb"><ol><li>{{ c.reports }}&ngsp;</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      @if (listLink(); as l) { <div class="ww-actions"><a class="ww-btn" [routerLink]="l.path" [queryParams]="l.query">{{ s.openList }}</a></div> }
    </div>
    @if (error(); as e) { <ww-state [error]="e" [what]="s.what" [whatData]="s.what" (retry)="load()" /> }
    @else if (view(); as v) {
      <p class="ww-asof">{{ s.live }}. {{ s.liveNote }}</p>
      <ul class="rpt-tiles">
        <li class="ww-kpi"><div>{{ s.open }}</div> <div class="ww-kpi-val">{{ v.open }}</div></li>
        <li class="ww-kpi"><div>{{ s.acknowledged }}</div> <div class="ww-kpi-val">{{ v.acknowledged }}</div> <div class="ww-kpi-def">{{ s.acknowledgedNote }}</div></li>
      </ul>
      @if (v.emptyText && (!v.byKind.length || v.open === 0)) {
        <div class="ww-empty"><h2>{{ v.emptyText }}</h2></div>
      }
      @if (v.byKind.length) {
        <section aria-labelledby="dq-kind-h">
          <h2 id="dq-kind-h">{{ s.byKind }}</h2>
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.byKind }}</caption>
            <thead><tr><th scope="col">{{ s.kind }}</th><th scope="col" class="ww-r">{{ s.openCol }}</th><th scope="col">{{ s.oldest }}</th><th scope="col">{{ s.fix }}</th></tr></thead>
            <tbody>@for (k of v.byKind; track k.kind) {
              <tr><td>{{ k.label || k.kind }}&ngsp;</td><td class="ww-r">{{ k.open }}&ngsp;</td><td>{{ k.oldestDays !== null ? days(k.oldestDays) : c.none }}&ngsp;</td>
                <td>@if (parts(k.link); as l) { <a [routerLink]="l.path" [queryParams]="l.query">{{ s.fixLink }}</a> } @else { {{ c.none }} }</td></tr>
            }</tbody></table></div>
        </section>
      }
      @if (v.bySite.length) {
        <section aria-labelledby="dq-site-h">
          <h2 id="dq-site-h">{{ s.bySite }}</h2>
          <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.bySite }}</caption>
            <thead><tr><th scope="col">{{ s.site }}</th><th scope="col" class="ww-r">{{ s.openCol }}</th></tr></thead>
            <tbody>@for (st of v.bySite; track st.siteId) { <tr><td>{{ st.siteName }}&ngsp;</td><td class="ww-r">{{ st.open }}</td></tr> }</tbody></table></div>
        </section>
      }
      @if (v.ageBuckets.length && v.open > 0) {
        <section aria-labelledby="dq-age-h">
          <h2 id="dq-age-h">{{ s.byAge }}</h2>
          <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ s.byAge }}</caption>
            <thead><tr><th scope="col">{{ s.age }}</th><th scope="col" class="ww-r">{{ s.openCol }}</th></tr></thead>
            <tbody>@for (a of v.ageBuckets; track a.key) { <tr><td>{{ a.label }}&ngsp;</td><td class="ww-r">{{ a.open }}</td></tr> }</tbody></table></div>
        </section>
      }
      @if (v.measures?.length) {
        <section aria-labelledby="dq-measures-h">
          <h2 id="dq-measures-h">{{ s.measures }}</h2>
          <ul class="rpt-tiles">@for (m of v.measures; track m.key) {
            <li class="ww-card"><p><strong>{{ m.label }}</strong></p> <p class="ww-kpi-val">{{ m.count }}</p>
              @if (m.excludedText) { <p class="ww-hint">{{ m.excludedText }}</p> }
              @if (parts(m.link); as l) { <a [routerLink]="l.path" [queryParams]="l.query">{{ s.openMeasure }}</a> }</li>
          }</ul>
        </section>
      }
      @if (v.notSetUp.length) {
        <section aria-labelledby="dq-nsu-h">
          <h2 id="dq-nsu-h">{{ s.notSetUp }}</h2>
          <ul class="rpt-tiles">@for (t of v.notSetUp; track t.key) {
            <li class="ww-card"><p><strong>{{ t.title }}</strong></p> <p><span class="ww-chip ww-chip--neutral">{{ t.label }}</span></p></li>
          }</ul>
        </section>
      }
      <section class="ww-card" aria-labelledby="dq-trend-h">
        <h2 id="dq-trend-h">{{ s.trend }}</h2>
        @if (v.trendLabel) { <p class="ww-asof">{{ v.trendLabel }}</p> }
        @if (points().length > 1) {
          <div class="rpt-chart"><ww-trend-chart [points]="points()" [label]="chartLabel()" [valueLegend]="s.value" /></div>
          <div class="ww-tablewrap"><table class="ww-table"><caption>{{ s.trendCaption }}</caption>
            <thead><tr><th scope="col">{{ s.date }}</th><th scope="col" class="ww-r">{{ s.value }}</th></tr></thead>
            <tbody>@for (p of points(); track p.label) { <tr><td>{{ p.label }}&ngsp;</td><td class="ww-r">{{ p.value ?? c.noData }}</td></tr> }</tbody></table></div>
        }
      </section>
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class DataQualityDashboardPage implements OnInit {
  readonly s = rpt.dq;
  readonly c = rpt.common;
  private readonly api = inject(Api);

  readonly view = signal<DataQualityDashboard | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly listLink = computed(() => linkParts(this.view()?.listLink ?? '/assets/data-quality'));
  readonly points = computed<TrendChartPoint[]>(() => (this.view()?.trend?.points ?? []).map((p) => ({
    label: p.periodStart, value: p.value ?? null, target: null, title: `${p.periodStart}: ${p.value ?? this.c.noData}`,
  })));
  readonly chartLabel = computed(() => {
    const p = this.points();
    return fmt(this.s.trendChart, { count: p.length, from: p[0]?.label ?? '', to: p[p.length - 1]?.label ?? '' });
  });

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.view.set(await this.api.get<DataQualityDashboard>('/reports/data-quality'));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.view.set(null);
      this.error.set(x);
    }
  }

  parts = (url: string | null | undefined) => linkParts(url);
  days = (n: number) => fmt(this.s.days, { n });
}
