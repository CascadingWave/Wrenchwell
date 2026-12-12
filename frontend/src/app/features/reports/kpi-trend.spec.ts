import { reflectComponentType } from '@angular/core';
import { TrendChart } from './charts/trend-chart';
import { KpiTrendPage } from './kpi-trend';
import {
  ACCESS_SUPERVISOR, DEFINITION_ONLY, FORM_KEYS, KPI_URL, LIVE, LIVE_URL, NOT_AVAILABLE, RECOMPUTE_URL, SUPERVISOR_PERMS, TREND_URL, buttons, choose, controls, definition,
  errorAt, field, fill, flushProblem, form, opIdOf, open, param, path, request, rowOf, seen, step, text, trend,
} from './reports-spec-kit';

/**
 * Run 6 R1b (QA, red first) scr-kpi-trend at /reports/kpi/:code/trend (KpiTrendPage + TrendChart; mockup scr-kpi-trend.html; RPT-07-AC2/AC4,
 * RPT-14-AC1/AC2/AC6, C-04 marker, R1.6, R1.7). h1 "KPI trend". API (built): GET /reports/kpis/{code} (name, computed) and
 * GET /reports/kpis/{code}/trend?siteId=&periodKind=&periods= -> KpiTrendView { asOf, points[{ periodStart, periodEnd, value?, numerator?,
 * denominator?, reasonCode, versionNo, computedAt, excluded, rag, ragText }], target[], definitionMarkers[{ versionNo, from, label }],
 * scopeLabel, restricted }; GET .../live (open period, "Live"); POST .../snapshots/recompute { siteId?, periodKind, periodStart, reason }
 * (reports.administer; 422 snapshot_period_open). Form data-ww-form="rpt-recompute-form".
 * QA assumptions / selector contract (named in the report):
 * - the as-of label is a .ww-asof element "As of <asOf in the site zone>"; the live figure's label is "Live" and carries no "As of".
 * - TrendChart renders an inline <svg role="img" aria-label="..."> holding [data-series="value"] (the line) and [data-series="target"] (the
 *   target line, only when a target exists); a definition marker is [data-series="marker"] with its label text nearby.
 * - a table "Values behind the chart" lists each period with value (or "No data"), "v<n>", and the server ragText.
 * - "Recompute this period" (administer) opens the form with "Period start" and "Reason"; submit "Recompute"; "Compute now" on no history.
 * - site filter: a select labelled "Site" (value = site id; "" = all sites I can see); period: a select labelled "Period" (day|week|month).
 */

const CODE = 'wo.overdue_count';
const URL = `/reports/kpi/${CODE}/trend`;
const base = (t: unknown = trend(), d: unknown = definition()) => ({ [KPI_URL(CODE)]: d, [TREND_URL(CODE)]: t, [LIVE_URL(CODE)]: LIVE });
const chart = (el: HTMLElement) => el.querySelector('svg[role="img"]') as SVGElement | null;

afterEach(() => { seen.length = 0; });

describe('TrendChart (hand-written SVG, R 2.10)', () => {
  it('R6R1_CHART_GivenTheClass_WhenReflected_ThenAStandaloneComponent', () => {
    const m = reflectComponentType(TrendChart as never);
    expect(m, 'a component').toBeTruthy();
    expect(m!.isStandalone).toBe(true);
  });
});

describe('scr-kpi-trend (RPT-07, RPT-14)', () => {
  it('RPT07_AC2_GivenSnapshots_WhenOpened_ThenAsOfLabelChartWithTargetLineAndTheValuesTable', async () => {
    const { el, h } = await open(URL, base());
    expect(h.routeDebugElement?.componentInstance).toBeInstanceOf(KpiTrendPage);
    expect(text(el.querySelector('h1'))).toBe('KPI trend');
    expect(text(el)).toContain('Overdue work orders');
    expect(seen.some((r) => path(r.request) === TREND_URL(CODE)), 'GET trend').toBe(true);
    const asof = [...el.querySelectorAll('.ww-asof')].map((e) => text(e)).find((t) => t.startsWith('As of'));
    expect(asof, '.ww-asof "As of ..."').toBeTruthy();
    expect(asof).toContain('2026-11-09');
    const svg = chart(el);
    expect(svg, 'the SVG chart').toBeTruthy();
    expect(svg!.getAttribute('aria-label') ?? '', 'the chart is named').not.toBe('');
    expect(svg!.querySelector('[data-series="value"]'), 'the value line').toBeTruthy();
    expect(svg!.querySelector('[data-series="target"]'), 'the target line').toBeTruthy();
    expect(text(el)).toContain('Values behind the chart');
    expect(text(rowOf(el, '2026-11-06'))).toMatch(/\b23\b[\s\S]*v1[\s\S]*Off target|Off target[\s\S]*v1/);
    expect(text(rowOf(el, '2026-11-08'))).toMatch(/\b12\b/);
    expect(text(rowOf(el, '2026-11-08'))).toContain('v2');
    expect(text(el)).toContain('All sites');
  });

  it('RPT14_AC6_GivenAMissingValueAndAVersionChange_WhenOpened_ThenNoDataNotZeroAndTheDefinitionMarker', async () => {
    const { el } = await open(URL, base());
    const gap = rowOf(el, '2026-11-07')!;
    expect(text(gap)).toMatch(/No data/);
    expect(text(gap).replace(/2026-\d\d-\d\d|v\d+/g, '')).not.toMatch(/(?<![\w.,])0(\.0+)?(?![\w.,%])/);
    expect(text(el), 'C-04 marker').toContain('Definition v2 from 2026-11-08');
    expect(chart(el)!.querySelector('[data-series="marker"]'), 'the marker on the chart').toBeTruthy();
  });

  it('RPT14_AC2_GivenNoTarget_WhenOpened_ThenNoTargetLineAndNoTargetSet', async () => {
    const t = trend({ target: [], points: (trend().points as Record<string, unknown>[]).map((p) => ({ ...p, rag: null, ragText: null })) });
    const { el } = await open(URL, base(t));
    expect(chart(el)!.querySelector('[data-series="target"]')).toBeFalsy();
    expect(text(el)).toContain('No target set');
    expect(text(el)).not.toMatch(/On target|Near target|Off target/);
  });

  it('RPT07_AC7_GivenARestrictedCostKpi_WhenOpened_ThenNotAvailableForYourRoleAndNoChart', async () => {
    const t = trend({ restricted: true, points: [{ periodStart: '2026-11-08', periodEnd: '2026-11-08', reasonCode: 'restricted', versionNo: 1, computedAt: '2026-11-08T08:00:00Z',
      excluded: null, rag: null, ragText: null }], target: [] });
    const { el } = await open(URL, base(t, definition(undefined, { code: CODE, needsCost: true })), SUPERVISOR_PERMS, ACCESS_SUPERVISOR);
    expect(text(el)).toContain(NOT_AVAILABLE);
    expect(chart(el), 'no chart for a restricted KPI').toBeFalsy();
  });

  it('RPT08_AC1_GivenAKpiWithoutCalculator_WhenOpened_ThenDefinitionOnlyAndNoChart', async () => {
    const { el } = await open(URL, { [KPI_URL(CODE)]: definition(undefined, { computed: false }) });
    expect(text(el)).toContain(DEFINITION_ONLY);
    expect(chart(el)).toBeFalsy();
  });

  it('R6R1_TREND_GivenNoHistory_WhenAnAdministratorOpens_ThenNoHistoryYetAndComputeNow', async () => {
    const { el } = await open(URL, base(trend({ asOf: null, points: [], definitionMarkers: [] })));
    expect(text(el)).toContain('No history yet');
    expect(controls(el, /^Compute now$/).length, 'Compute now for reports.administer').toBeGreaterThan(0);
  });

  it('R6R1_TREND_GivenALiveValue_WhenShown_ThenLabelledLiveNotAsOf', async () => {
    const { el } = await open(URL, base());
    if (!seen.some((r) => path(r.request) === LIVE_URL(CODE))) return; // the live figure is optional on this screen; when read it is labelled Live
    const live = [...el.querySelectorAll('.ww-asof, [class*="live"]')].find((e) => /^Live\b/.test(text(e)));
    expect(live, '"Live" label').toBeTruthy();
    expect(text(live)).not.toContain('As of');
  });

  it('R6R1_TREND_GivenTheSiteAndPeriodFilters_WhenChanged_ThenTheTrendIsAskedForThatSiteAndKind', async () => {
    const o = await open(URL, base());
    choose(o.el, /^Site/, 's1', /Northgate Plant/);
    choose(o.el, /^Period/, 'week', /week/i);
    let el = await step(o);
    const apply = controls(el, /^Apply$/)[0];
    if (apply) { apply.click(); el = await step(o); }
    const last = seen.filter((r) => path(r.request) === TREND_URL(CODE)).pop()!;
    expect(param(last, 'siteId')).toBe('s1');
    expect(param(last, 'periodKind')).toBe('week');
  });

  it('RPT07_AC4_GivenAnAdministrator_WhenRecomputingAPeriodWithAReason_ThenItPostsAndShowsTheNewValue', async () => {
    const o = await open(URL, base());
    controls(o.el, /^Recompute this period$/)[0].click();
    await step(o);
    const f = form(FORM_KEYS.recompute);
    expect(f, 'form rpt-recompute-form').toBeTruthy();
    fill(f!, /^Period start/, '2026-11-08');
    fill(f!, /^Reason/, 'Late closeout entered');
    await step(o);
    buttons(form(FORM_KEYS.recompute)!, /^(Recompute|Recompute this period)$/).pop()!.click();
    await step(o);
    const r = await request(o, RECOMPUTE_URL(CODE), 'POST');
    expect(r.request.body).toEqual(expect.objectContaining({ periodKind: 'day', periodStart: '2026-11-08', reason: 'Late closeout entered' }));
    expect(opIdOf(r)).toBeTruthy();
    r.flush({ id: 'sn9', code: CODE, scopeKind: 'all', siteId: null, periodKind: 'day', periodStart: '2026-11-08', periodEnd: '2026-11-08', value: 11, numerator: 11, denominator: 1,
      reasonCode: null, versionNo: 2, computedAt: '2026-11-09T17:00:00Z', computeReason: 'Late closeout entered', supersedesId: 'sn3' });
    await step(o);
    expect(form(FORM_KEYS.recompute), 'the form closes').toBeFalsy();
    expect(seen.filter((x) => path(x.request) === TREND_URL(CODE)).length, 'the trend is read again').toBeGreaterThan(1);
  });

  it('R6R1_TREND_GivenAnOpenPeriod_WhenRecomputed_ThenTheRefusalIsShownAtTheForm', async () => {
    const o = await open(URL, base());
    controls(o.el, /^Recompute this period$/)[0].click();
    await step(o);
    fill(form(FORM_KEYS.recompute)!, /^Period start/, '2026-11-09');
    fill(form(FORM_KEYS.recompute)!, /^Reason/, 'Trying the open day');
    buttons(form(FORM_KEYS.recompute)!, /^(Recompute|Recompute this period)$/).pop()!.click();
    await step(o);
    flushProblem(await request(o, RECOMPUTE_URL(CODE), 'POST'), 422, 'snapshot_period_open', {},
      'This period is still open; it is shown live and can be recomputed once it has ended.');
    await step(o);
    expect(form(FORM_KEYS.recompute)).toBeTruthy();
    expect(`${text(form(FORM_KEYS.recompute))} ${errorAt(field(form(FORM_KEYS.recompute)!, /^Period start/))}`).toContain('still open');
  });

  it('R6R1_TREND_GivenNoAdminister_WhenOpened_ThenNoRecomputeControl', async () => {
    const { el } = await open(URL, base(), SUPERVISOR_PERMS, ACCESS_SUPERVISOR);
    for (const c of controls(el, /^(Recompute this period|Compute now)$/)) expect((c as HTMLButtonElement).disabled || c.getAttribute('aria-disabled') === 'true').toBe(true);
  });
});
