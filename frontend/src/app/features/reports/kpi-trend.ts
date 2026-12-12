import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { OpApi } from '../work-orders/op-api';
import { TrendChart, TrendChartMarker, TrendChartPoint } from './charts/trend-chart';
import { RagStatus } from './rag-status';
import { ReportsAccess } from './reports-access';
import { KpiDefinition, KpiLive, KpiTrend, OpAttempt, REPORTS_FORMS, TrendPoint, codeOf, detailOf, fieldErrors, formatValue, formatWhen } from './reports-models';
import { rpt } from './reports-strings';

type Mode = 'recompute' | 'compute';

/**
 * scr-kpi-trend (/reports/kpi/:code/trend; RPT-07-AC2/AC4/AC7, RPT-14-AC1/AC2/AC6, C-04, R1.6, R1.7): the values of closed periods from
 * snapshots ("As of <time>", .ww-asof) with the target line and a marker where a new definition version took effect; the open period is the
 * live figure, labelled "Live" (never "As of"). A period without data says "No data"; a restricted cost KPI says "Not available for your role"
 * with no chart; a KPI without a calculator says "Definition only, not yet computed". Recompute this period / Compute now (reports.administer)
 * opens rpt-recompute-form (POST .../snapshots/recompute with a reason and X-Client-Operation-Id).
 */
@Component({
  selector: 'ww-kpi-trend',
  imports: [RouterLink, StateBanner, TrendChart, RagStatus],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rpt-form{max-width:640px;min-width:0}.rpt-form .ww-input,.rpt-form .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}
    .rpt-chart{max-width:100%;min-width:0;overflow:hidden}.rpt-scope{margin:0 0 var(--ww-s1)}`],
  template: `
    <nav class="ww-crumbs" [attr.aria-label]="c.breadcrumb"><ol><li>{{ c.reports }}</li><li><a routerLink="/reports/kpi">{{ c.library }}</a></li><li aria-current="page">{{ t.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ t.title }}</h1>
        <p class="ww-sub">@if (def(); as d) { <strong>{{ d.name }}</strong> ({{ d.code }}). } {{ t.intro }}</p></div>
      @if (canRecompute() && def()?.computed && trend() && !trend()!.restricted && !formOpen()) {
        <div class="ww-actions">
          @if (trend()!.points.length) { <button type="button" class="ww-btn" (click)="openForm('recompute')">{{ t.recompute }}</button> }
          @else { <button type="button" class="ww-btn ww-btn--primary" (click)="openForm('compute')">{{ t.computeNow }}</button> }
        </div>
      }
    </div>
    <form class="ww-filters" role="search" [attr.aria-label]="t.filters" (submit)="$event.preventDefault()">
      <div class="ww-field"><label for="trend-site">{{ t.site }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="trend-site" name="siteId" [value]="site()" (change)="site.set($any($event.target).value); loadTrend()">
          <option value="">{{ t.allSites }}</option>
          @for (st of sites(); track st.id) { <option [value]="st.id" [selected]="st.id === site()">{{ st.name }}</option> }
        </select></div>
      <div class="ww-field"><label for="trend-period">{{ t.period }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="trend-period" name="periodKind" [value]="kind()" (change)="kind.set($any($event.target).value); loadTrend()">
          @for (k of kinds; track k) { <option [value]="k" [selected]="k === kind()">{{ t.periods[k] }}</option> }
        </select></div>
    </form>
    @if (formOpen()) {
      <section class="ww-card" aria-labelledby="rc-form-h">
        <h2 id="rc-form-h">{{ mode() === 'compute' ? t.computeNow : t.recomputeTitle }}</h2>
        <p class="ww-hint">{{ t.recomputeHint }}</p>
        <form class="ww-form rpt-form" [attr.data-ww-form]="f.recompute" novalidate (submit)="$event.preventDefault(); recompute()">
          @if (failure(); as fl) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ fl }}</p></div></div> }
          @let e = errs();
          <div class="ww-field" [class.is-invalid]="!!e['periodStart']"><label for="rc-start">{{ t.periodStart }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="rc-start" type="date" name="periodStart" [value]="periodStart()" (input)="periodStart.set($any($event.target).value); drop('periodStart')"
              (change)="periodStart.set($any($event.target).value); drop('periodStart')"
              [attr.aria-invalid]="e['periodStart'] ? 'true' : null" [attr.aria-describedby]="e['periodStart'] ? 'rc-start-e' : null">
            @if (e['periodStart']) { <span class="ww-error" id="rc-start-e">{{ e['periodStart'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!e['reason']"><label for="rc-reason">{{ t.reason }} <span class="ww-req">{{ c.req }}</span></label>
            <textarea class="ww-textarea" id="rc-reason" name="reason" rows="3" maxlength="1000" [value]="reason()" (input)="reason.set($any($event.target).value); drop('reason')"
              [attr.aria-invalid]="e['reason'] ? 'true' : null" [attr.aria-describedby]="e['reason'] ? 'rc-reason-e' : null"></textarea>
            @if (e['reason']) { <span class="ww-error" id="rc-reason-e">{{ e['reason'] }}</span> }</div>
          <div class="ww-formfoot">
            <button type="button" class="ww-btn" (click)="cancel()">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ t.submit }}</button>
          </div>
        </form>
      </section>
    }
    @if (error(); as e) { <ww-state [error]="e" [what]="t.what" (retry)="load()" /> }
    @else if (def(); as d) {
      @if (!d.computed) {
        <div class="ww-empty"><h2>{{ c.definitionOnly }}</h2></div>
      } @else if (trendError(); as te) { <ww-state [error]="te" [what]="t.what" (retry)="loadTrend()" /> }
      @else if (trend(); as tr) {
        @if (tr.restricted) {
          <div class="ww-banner ww-banner--locked" role="note"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><div><p><strong>{{ c.notAvailable }}</strong></p><p>{{ t.restrictedBody }}</p></div></div>
        } @else if (!tr.points.length) {
          <div class="ww-empty"><h2>{{ t.noHistory }}</h2><p>{{ t.noHistoryBody }}</p></div>
        } @else {
          <div class="ww-card">
            <p class="rpt-scope"><strong>{{ d.name }}</strong>, {{ tr.scopeLabel }}</p>
            @if (tr.asOf) { <p class="ww-asof">{{ asOf(tr.asOf) }}</p> }
            @if (liveText(); as lt) { <p class="ww-asof rpt-live">{{ lt }}</p> }
            <div class="rpt-chart"><ww-trend-chart [points]="chartPoints()" [markers]="chartMarkers()" [label]="chartLabel()" [format]="axisFormat"
              [valueLegend]="t.legendValue" [targetLegend]="t.legendTarget" /></div>
            @if (!tr.target.length) { <p><strong>{{ c.noTarget }}</strong>. {{ t.noTargetBody }}</p> }
            @if (tr.mixedRules) { <p class="ww-hint"><strong>{{ t.mixedRules }}</strong></p> }
            @if (tr.definitionMarkers.length) {
              <p><strong>{{ t.markers }}:</strong> @for (m of tr.definitionMarkers; track m.versionNo; let last = $last) { {{ m.label }}@if (!last) {; } }</p>
            }
          </div>
          <div class="ww-tablewrap">
            <table class="ww-table">
              <caption>{{ t.caption }}</caption>
              <thead><tr><th scope="col">{{ t.periodCol }}</th><th scope="col" class="ww-r">{{ t.value }}</th><th scope="col" class="ww-r">{{ t.target }}</th>
                <th scope="col">{{ t.status }}</th><th scope="col">{{ t.definition }}</th><th scope="col">{{ t.computed }}</th></tr></thead>
              <tbody>
                @for (p of tr.points; track p.periodStart) {
                  <tr>
                    <td>{{ periodText(p) }}&ngsp;</td>
                    <td class="ww-r">{{ valueText(p) }}&ngsp;</td>
                    <td class="ww-r">{{ targetText(p) }}&ngsp;</td>
                    <td>@if (p.ragText) { <ww-rpt-rag [rag]="p.rag" [text]="p.ragText" /> } @else { {{ c.none }} }&ngsp;</td>
                    <td>{{ p.versionNo !== null ? 'v' + p.versionNo : c.none }}&ngsp;</td>
                    <td>{{ when(p.computedAt) }}&ngsp;</td>
                  </tr>
                }
              </tbody>
            </table>
          </div>
          <p class="ww-hint">{{ t.same }} {{ zoneText() }}</p>
        }
      } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
    } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class KpiTrendPage implements OnInit {
  readonly t = rpt.trend;
  readonly c = rpt.common;
  readonly f = REPORTS_FORMS;
  readonly kinds = ['day', 'week', 'month'];
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly toast = inject(Toast);
  private readonly session = inject(Session);
  private readonly access = inject(ReportsAccess);
  private readonly route = inject(ActivatedRoute);
  private readonly destroyRef = inject(DestroyRef);
  readonly dirty = inject(DirtyTracker);
  private readonly attempt = new OpAttempt();
  private code = '';
  private seq = 0;

  readonly def = signal<KpiDefinition | null>(null);
  readonly trend = signal<KpiTrend | null>(null);
  readonly live = signal<KpiLive | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly trendError = signal<ApiError | null>(null);
  readonly site = signal('');
  readonly kind = signal('day');
  readonly formOpen = signal(false);
  readonly mode = signal<Mode>('recompute');
  readonly periodStart = signal('');
  readonly reason = signal('');
  readonly errs = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);

  private readonly zone = computed(() => this.session.me()?.organization.defaultTimeZone ?? 'UTC');
  readonly sites = computed(() => this.session.me()?.sites ?? []);
  readonly canRecompute = computed(() => this.access.view()?.recompute ?? this.session.can('reports.administer'));
  readonly zoneText = computed(() => fmt(this.c.zoneNote, { zone: this.zone() }));
  readonly axisFormat = (v: number) => formatValue(v, this.def()?.unit ?? 'count');

  readonly chartPoints = computed<TrendChartPoint[]>(() => (this.trend()?.points ?? []).map((p) => ({
    label: p.periodStart,
    value: p.value ?? null,
    target: this.targetOf(p),
    title: `${this.periodText(p)}: ${this.valueText(p)}${p.versionNo !== null ? ` (v${p.versionNo})` : ''}`,
  })));
  readonly chartMarkers = computed<TrendChartMarker[]>(() => {
    const pts = this.trend()?.points ?? [];
    return (this.trend()?.definitionMarkers ?? []).map((m) => ({ index: pts.findIndex((p) => p.periodStart >= m.from), label: `v${m.versionNo}` }));
  });
  readonly chartLabel = computed(() => {
    const pts = this.trend()?.points ?? [];
    const tg = this.trend()?.target ?? [];
    return fmt(this.t.chartLabel, {
      name: this.def()?.name ?? '', count: pts.length, from: pts[0]?.periodStart ?? '', to: pts[pts.length - 1]?.periodStart ?? '',
      target: tg.length ? fmt(this.t.chartTarget, { value: this.axisFormat(tg[tg.length - 1].value) }) : '',
    });
  });
  readonly liveText = computed(() => {
    const l = this.live();
    if (!l) return null;
    const value = l.value !== undefined && l.value !== null ? this.axisFormat(l.value) : (this.t.reasons[l.reasonCode ?? 'no_data'] ?? this.c.noData);
    // Run 6 R2 (RPT-08-AC6): the server's excluded line of the live value, verbatim
    return `${fmt(this.t.live, { value })} (${fmt(this.t.liveScope, { scope: l.scopeLabel })})${l.excludedText ? `. ${l.excludedText}` : ''}`;
  });

  ngOnInit(): void {
    const sub = this.route.paramMap.subscribe((p) => {
      const code = p.get('code') ?? '';
      if (code === this.code) return;
      this.code = code;
      void this.load();
    });
    this.destroyRef.onDestroy(() => sub.unsubscribe());
  }

  /** The definition (name, computed) and the trend are read together; the live figure only for a computed, visible KPI with history. */
  async load(): Promise<void> {
    this.error.set(null);
    this.def.set(null);
    const trend = this.loadTrend();
    try {
      this.def.set(await this.api.get<KpiDefinition>(`/reports/kpis/${encodeURIComponent(this.code)}`));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.error.set(x);
    }
    await trend;
  }

  async loadTrend(): Promise<void> {
    const seq = ++this.seq;
    this.trendError.set(null);
    this.live.set(null);
    const code = encodeURIComponent(this.code);
    try {
      const tr = await this.api.get<KpiTrend>(`/reports/kpis/${code}/trend`, { siteId: this.site() || null, periodKind: this.kind() });
      if (seq !== this.seq) return;
      this.trend.set(tr);
      if (!tr.restricted && tr.points.length) {
        this.api.get<KpiLive>(`/reports/kpis/${code}/live`, { siteId: this.site() || null }).then((l) => {
          if (seq === this.seq) this.live.set(l);
        }, () => undefined);
      }
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (seq === this.seq) {
        this.trend.set(null);
        this.trendError.set(x);
      }
    }
  }

  private targetOf(p: TrendPoint): number | null {
    const tr = this.trend();
    if (!tr) return null;
    const hits = tr.target.filter((t) => t.effectiveFrom <= p.periodEnd && (!t.effectiveTo || t.effectiveTo >= p.periodStart));
    const own = hits.filter((t) => (t.siteId ?? null) === (tr.siteId ?? null));
    const pick = (own.length ? own : hits).sort((a, b) => (a.effectiveFrom < b.effectiveFrom ? 1 : -1))[0];
    return pick ? pick.value : null;
  }

  asOf = (iso: string) => fmt(this.t.asOf, { when: formatWhen(iso, this.zone()) });
  when = (iso: string | null) => formatWhen(iso, this.zone());
  periodText = (p: TrendPoint) => (p.periodStart === p.periodEnd ? p.periodStart : `${p.periodStart} - ${p.periodEnd}`);

  /** A figure in the KPI's unit, or the reason in words (no data, restricted): never 0. */
  valueText(p: TrendPoint): string {
    if (p.value !== undefined && p.value !== null) return this.axisFormat(p.value);
    return this.t.reasons[p.reasonCode ?? 'no_data'] ?? this.c.noData;
  }

  targetText(p: TrendPoint): string {
    const v = this.targetOf(p);
    return v === null ? this.c.none : this.axisFormat(v);
  }

  // ------------------------------------------------------------------------------------------------ recompute

  openForm(mode: Mode): void {
    this.mode.set(mode);
    this.periodStart.set('');
    this.reason.set('');
    this.errs.set({});
    this.failure.set(null);
    this.formOpen.set(true);
    setTimeout(() => document.getElementById('rc-start')?.focus());
  }

  cancel(): void {
    this.dirty.clear(this.f.recompute);
    this.formOpen.set(false);
  }

  drop(key: string): void {
    if (!(key in this.errs())) return;
    const next = { ...this.errs() };
    delete next[key];
    this.errs.set(next);
    this.failure.set(null);
  }

  async recompute(): Promise<void> {
    if (this.busy()) return;
    const errs: Record<string, string> = {};
    if (!this.periodStart()) errs['periodStart'] = this.c.dateRequired;
    if (!this.reason().trim()) errs['reason'] = this.c.reasonRequired;
    if (Object.keys(errs).length) {
      this.errs.set(errs);
      return;
    }
    const body = { siteId: this.site() || null, periodKind: this.kind(), periodStart: this.periodStart(), reason: this.reason().trim() };
    this.busy.set(true);
    this.failure.set(null);
    try {
      await this.op.post<unknown>(`/reports/kpis/${encodeURIComponent(this.code)}/snapshots/recompute`, body, this.attempt.op(body));
      this.attempt.done();
      this.dirty.clear(this.f.recompute);
      this.formOpen.set(false);
      this.toast.show(fmt(this.t.recomputed, { period: body.periodStart }));
      await this.loadTrend();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.attempt.done(x);
      const fe = fieldErrors(x);
      const known = new Set(['periodStart', 'reason']);
      this.errs.set(Object.fromEntries(Object.entries(fe).filter(([k]) => known.has(k))));
      if (!Object.keys(fe).length || Object.keys(fe).some((k) => !known.has(k))) {
        const code = codeOf(x);
        const d = x.status === 412 ? this.c.conflict : detailOf(x, this.c.failed);
        this.failure.set(code ? `${d} (${code})` : d);
      }
    } finally {
      this.busy.set(false);
    }
  }
}
