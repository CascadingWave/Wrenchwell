import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { DataQualityPageView } from '../assets/data-quality';
import { REPORTS_ROUTES } from './reports.routes';
import {
  ACCESS_ADMIN, ACCESS_TECH, ACCESS_URL, Blank, TECH_PERMS, flushProblem, links, open, path, pump, routerUrl, seen, settle, signInAs, step, text,
} from './reports-spec-kit';
import { DQ_PERMS, DQ_URL, WOM46, dq } from './reports-spec-kit-r2';

/**
 * Run 6 R2b (QA, red first) scr-rpt-dq at /reports/data-quality (a lazy child of the ONE 'reports' parent, catalog-guarded like every
 * reports screen but dashboards; mockup scr-rpt-dq.html; RPT-18-AC1..AC5, r2_contract.md section 3; K300). h1 "Data quality".
 * API (built): GET /reports/data-quality -> DataQualityDashboardView { asOf: null, live: true, open, acknowledged, byKind[{kind, label, open,
 * oldestDays, link}], bySite[], ageBuckets[{key, label, open}], measures[{key, label, count, excludedText, link}] (absent without
 * work_orders.view: never 0), notSetUp[{key, title, label, module}] (the three WOM-46 tiles), trend (KpiTrendView of dq.open_by_kind snapshots),
 * trendLabel ("as of ..." or "Trend starts <date>"), emptyText ("No open data-quality items"), listLink }.
 * Binding: the counts are LIVE (the page says "Live", no as-of on them); the trend carries the server's as-of label; the three "Not set up"
 * tiles show the server's label and NO figure (never 0, never green); the labels and links are the server's (an unknown kind shows its raw
 * code); the dashboard performs no write. C-16: the assets data-quality list gains a link "Open data-quality dashboard" only when the server's
 * GET /reports/access says catalog (no access request at all without reports.view).
 * QA assumptions (named in the report): a kind table (Kind, Open, Oldest, a fix link per kind whose href is the server's link), a site table or
 * list, an age table or list, a measures section, and tiles for notSetUp (each a section / .ww-card / li holding its title and label).
 */

const URL = '/reports/data-quality';
const tileOf = (el: HTMLElement, title: string) =>
  ([...el.querySelectorAll('section, .ww-card, .ww-kpi, li, [role="group"], article')].filter((t) => text(t).includes(title)).sort((a, b) => text(a).length - text(b).length)[0] as
    HTMLElement | undefined);

afterEach(() => { seen.length = 0; });

describe('scr-rpt-dq (RPT-18)', () => {
  it('RPT18_AC1_GivenOpenItems_WhenOpened_ThenH1DataQualityAndCountsByKindWithTheServerLabelsOldestAgeAndFixLinks', async () => {
    const o = await open(URL, { [DQ_URL]: dq() }, DQ_PERMS);
    expect(text(o.el.querySelector('h1'))).toBe('Data quality');
    expect(seen.some((r) => path(r.request) === DQ_URL), 'GET /reports/data-quality').toBe(true);
    const dup = tileOf(o.el, 'Duplicate serial number')!;
    expect(dup, 'the duplicate serial row').toBeTruthy();
    expect(text(dup)).toMatch(/\b3\b/);
    expect(text(dup)).toMatch(/\b45\b/);
    expect(text(tileOf(o.el, 'Catch-all asset'))).toMatch(/\b2\b/);
    expect(text(tileOf(o.el, 'Meter reading out of the expected range'))).toMatch(/\b1\b/);
    expect(links(o.el, /\/assets\/data-quality\?kind=duplicate_serial$/).length, 'the fix link is the server link').toBeGreaterThan(0);
    expect(links(o.el, /\/assets\/data-quality$/).length, 'the list link').toBeGreaterThan(0);
  });

  it('RPT18_AC1_GivenAgeBucketsSitesAndAcknowledged_WhenShown_ThenEachBucketTheSiteCountAndAcknowledgedApart', async () => {
    const { el } = await open(URL, { [DQ_URL]: dq() }, DQ_PERMS);
    for (const [label, n] of [['0 to 7 days', 3], ['8 to 30 days', 1], ['31 to 90 days', 1], ['91 days or more', 1]] as const) {
      expect(text(tileOf(el, label)), label).toMatch(new RegExp(`\\b${n}\\b`));
    }
    expect(text(tileOf(el, 'Northgate Plant'))).toMatch(/\b6\b/);
    expect(text(el)).toMatch(/Acknowledged[^0-9]{0,40}2\b|\b2\b[^0-9]{0,40}acknowledged/i);
  });

  it('RPT18_AC1_AC2_GivenLiveCountsAndASnapshotTrend_WhenShown_ThenCountsSayLiveAndTheTrendCarriesTheServerAsOfLabel', async () => {
    const { el } = await open(URL, { [DQ_URL]: dq() }, DQ_PERMS);
    expect(text(el)).toMatch(/\bLive\b/);
    expect(text(el)).toContain('as of 2026-11-09 08:00 UTC');
    const trend = el.querySelector('svg[role="img"]');
    const values = text(el);
    expect(!!trend || /\b5\b.*\b6\b.*\b7\b/.test(values), 'the trend 5, 6, 7 (chart or its table)').toBe(true);
  });

  it('RPT18_AC2_GivenOneSnapshot_WhenShown_ThenTrendStartsInsteadOfALine', async () => {
    const one = dq({ trendLabel: 'Trend starts 2026-11-08', trend: { ...dq().trend, points: [dq().trend.points[0]] } });
    const { el } = await open(URL, { [DQ_URL]: one }, DQ_PERMS);
    expect(text(el)).toContain('Trend starts 2026-11-08');
  });

  it('RPT18_AC3_GivenTheThreeWom46Tiles_WhenShown_ThenEachSaysNotSetUpWithNoFigureAndNoGreenState', async () => {
    const { el } = await open(URL, { [DQ_URL]: dq() }, DQ_PERMS);
    for (const title of ['Closed work orders with placeholder notes', 'Parts not issued', 'Closed work orders meeting their required fields']) {
      const t = tileOf(el, title)!;
      expect(t, title).toBeTruthy();
      expect(text(t), `${title}: the server label`).toContain(WOM46);
      expect(text(t).replace(WOM46, '').replace(title, '').replace(/WOM-46/g, ''), `${title}: no figure`).not.toMatch(/\d/);
      expect(t.querySelector('.ww-status--success, .ww-chip--success, .ww-chip--ok'), `${title}: never green`).toBeNull();
    }
  });

  it('RPT18_AC3_GivenNothingOpenAndAnUnknownKind_WhenShown_ThenTheEmptyTextAndTheRawCodeCounted', async () => {
    let r = await open(URL, { [DQ_URL]: dq({ open: 0, acknowledged: 0, byKind: [], bySite: [], emptyText: 'No open data-quality items' }) }, DQ_PERMS);
    expect(text(r.el)).toContain('No open data-quality items');
    expect(text(r.el)).not.toMatch(/\b0(\.0)?\s?%/);
    TestBed.resetTestingModule();
    r = await open(URL, { [DQ_URL]: dq({ open: 7, byKind: [...dq().byKind, { kind: 'future_kind', label: 'future_kind', open: 1, oldestDays: 2, link: '/assets/data-quality?kind=future_kind' }] }) }, DQ_PERMS);
    expect(text(tileOf(r.el, 'future_kind'))).toMatch(/\b1\b/);
  });

  it('RPT18_AC4_GivenTheBreakdownMeasures_WhenShown_ThenCountsWithTheServerExcludedLineAndAbsentMeasuresAreNotZero', async () => {
    let r = await open(URL, { [DQ_URL]: dq() }, DQ_PERMS);
    const noCode = tileOf(r.el, 'Breakdown work orders with no failure code')!;
    expect(text(noCode)).toMatch(/\b2\b/);
    expect(text(noCode)).toContain('excluded: 1 flagged kpi_excluded');
    expect(text(tileOf(r.el, 'Breakdown work orders with no failure time'))).toMatch(/\b1\b/);
    TestBed.resetTestingModule();
    r = await open(URL, { [DQ_URL]: dq({ measures: [] }) }, DQ_PERMS);
    expect(text(r.el), 'an absent measure is not shown').not.toContain('Breakdown work orders with no failure code');
  });

  it('RPT18_AC8_GivenTheDashboard_WhenOpened_ThenItPerformsNoWrite', async () => {
    const o = await open(URL, { [DQ_URL]: dq() }, DQ_PERMS);
    await step(o);
    expect(o.http.match((r) => r.method !== 'GET').length).toBe(0);
  });

  it('RPT18_AC5_GivenTheServerRefuses_WhenOpened_ThenAnErrorStateAndNoZeroCounts', async () => {
    const o = await open(URL, {}, DQ_PERMS);
    for (const r of o.http.match((x) => path(x) === DQ_URL)) flushProblem(r, 403, 'report_source_forbidden', {}, 'The data-quality dashboard needs data_quality.view.');
    await step(o);
    expect(text(o.el)).toMatch(/do not have access|permission|data_quality\.view|not available/i);
    expect(o.el.querySelectorAll('tbody tr').length).toBe(0);
  });

  it('A11_GivenATechnician_WhenTheDashboardIsOpened_ThenDeniedWithoutReadingIt', async () => {
    await open(URL, { [DQ_URL]: dq() }, TECH_PERMS, ACCESS_TECH);
    expect(routerUrl()).toBe('/denied');
    expect(seen.some((r) => path(r.request) === DQ_URL), 'no dashboard read').toBe(false);
  });
});

// ================================================================================================ C-16: the assets data-quality list

describe('scr-ast-dq-list, C-16 link to the data-quality dashboard', () => {
  const LIST = '/api/v1/data-quality';
  const PAGE = { items: [], total: 0, pageNumber: 1, pageSize: 25, anyItems: false, canEdit: false };

  async function openList(permissions: string[], catalog: boolean | null): Promise<{ el: HTMLElement; http: HttpTestingController; asked: number }> {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
        { path: 'assets/data-quality', component: DataQualityPageView }, { path: 'reports', children: REPORTS_ROUTES }, { path: '**', component: Blank }])],
    });
    const http = TestBed.inject(HttpTestingController);
    signInAs(permissions);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/assets/data-quality');
    let asked = 0;
    const table = { [LIST]: PAGE, [ACCESS_URL]: () => { asked++; return { ...ACCESS_ADMIN, catalog: !!catalog }; } };
    await pump(http, table);
    await nav;
    await settle(h);
    await pump(http, table, 4);
    await settle(h);
    return { el: h.routeNativeElement as HTMLElement, http, asked };
  }

  const dashLinks = (el: HTMLElement) => [...el.querySelectorAll('a[href]')].filter((a) => /\/reports\/data-quality$/.test(a.getAttribute('href') ?? ''));

  it('C16_GivenTheServerSaysCatalog_WhenTheListIsShown_ThenOpenDataQualityDashboardLinksToReportsDataQuality', async () => {
    const { el } = await openList(['data_quality.view', 'assets.view', 'reports.view', 'reports.create'], true);
    const l = dashLinks(el);
    expect(l.length).toBe(1);
    expect(text(l[0])).toBe('Open data-quality dashboard');
  });

  it('C16_GivenTheServerSaysNo_WhenTheListIsShown_ThenNoLink', async () => {
    const { el } = await openList(['data_quality.view', 'assets.view', 'reports.view'], false);
    expect(dashLinks(el).length).toBe(0);
  });

  it('C16_GivenNoReportsView_WhenTheListIsShown_ThenNoAccessRequestAndNoLink', async () => {
    const { el, asked } = await openList(['data_quality.view', 'assets.view'], true);
    expect(asked, 'no GET /reports/access without reports.view (no 403 in the failed-request counter)').toBe(0);
    expect(dashLinks(el).length).toBe(0);
  });
});
