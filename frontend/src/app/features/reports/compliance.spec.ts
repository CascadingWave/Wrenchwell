import {
  ACCESS_TECH, BARE_ZERO, NOT_AVAILABLE, TECH_PERMS, choose, flushProblem, links, open, param, path, routerUrl, seen, step, text,
} from './reports-spec-kit';
import { CAL_COLUMNS, COMPLIANCE_PERMS, COMPLIANCE_URL, REPORT_URL, calibrationReport, complianceList, pmReport } from './reports-spec-kit-r2';

/**
 * Run 6 R2b (QA, red first) scr-rpt-compliance: the list at /reports/compliance (h1 "Compliance reports") and one report at
 * /reports/compliance/:code (h1 = the report's title; the report viewer), lazy children of the ONE 'reports' parent, catalog-guarded
 * (mockup scr-rpt-compliance.html; RPT-15-AC1/AC3/AC8, K299, K306, r2_contract.md section 4).
 * API (built): GET /reports/compliance -> ComplianceReportListItem[] { code, title, available, reason, module, sourceArea, sourceVerb } (already
 * filtered by the caller's verbs); GET /reports/compliance/{code}?siteId=&from=&to=&page=&pageSize= -> ReportRunResult { code, title, available,
 * live: true, siteId, columns[{key, label, type, cost}], rows[{...}], total, truncated, page, pageSize, maxRows, summary, emptyText };
 * 404 unknown or out-of-scope; 422 report_not_available for a "Not set up" source.
 * Binding: a "Not set up" source shows the server's reason and module, NO count, no 0 and no green state, and is not a link to a run; the viewer
 * prints exactly the server's columns (a cost column the caller may not see is absent from the answer and so from the table) and rows in the
 * server's order (never calibrated first: no client re-sort); live tables say "Live"; "more rows than shown" when truncated; the PM report's
 * percentage is the server's summary.percent (pm.compliance live, version in force), never computed here, never 0 when absent; never the word
 * "compliant".
 * QA assumptions (named in the report): the list renders each report as a row / card / li holding its title; an available report is a link
 * named by its title to /reports/compliance/<code>; the viewer has a filter form (role="search") with "Site" (option value = site id, "" = all
 * the caller's sites) and optional From / To; the viewer table has one header per server column with the server label.
 */

const LIST = '/reports/compliance';
const VIEW = (code: string) => `/reports/compliance/${code}`;
const cardOf = (el: HTMLElement, title: string) =>
  ([...el.querySelectorAll('tbody tr, li, .ww-card, section, article, [role="row"]')].filter((t) => text(t).includes(title)).sort((a, b) => text(a).length - text(b).length)[0] as
    HTMLElement | undefined);

afterEach(() => { seen.length = 0; });

describe('scr-rpt-compliance list (RPT-15)', () => {
  it('R6R2_CMP_GivenTheCatalog_WhenOpened_ThenH1ComplianceReportsAndEachAvailableReportLinksToItsViewer', async () => {
    const { el } = await open(LIST, { [COMPLIANCE_URL]: complianceList() }, COMPLIANCE_PERMS);
    expect(text(el.querySelector('h1'))).toBe('Compliance reports');
    for (const r of complianceList().filter((x) => x.available)) {
      const l = links(el, new RegExp(`/reports/compliance/${r.code}$`));
      expect(l.length, r.code).toBeGreaterThan(0);
      expect(text(cardOf(el, r.title)), `${r.code} title`).toContain(r.title);
    }
  });

  it('RPT15_AC8_GivenTwoNotSetUpSources_WhenListed_ThenReasonAndModuleNoCountNoZeroNoGreenAndNoRunLink', async () => {
    const { el } = await open(LIST, { [COMPLIANCE_URL]: complianceList() }, COMPLIANCE_PERMS);
    for (const r of complianceList().filter((x) => !x.available)) {
      const c = cardOf(el, r.title)!;
      expect(c, r.code).toBeTruthy();
      expect(text(c)).toContain(r.reason!);
      expect(text(c)).toContain(r.module!);
      expect(text(c), `${r.code}: no zero`).not.toMatch(BARE_ZERO);
      expect(c.querySelector('.ww-status--success, .ww-chip--success, .ww-chip--ok'), `${r.code}: never green`).toBeNull();
      expect(links(el, new RegExp(`/reports/compliance/${r.code}$`)).length, `${r.code}: not a run link`).toBe(0);
    }
    // the pack-less tiles do not hide the built reports
    expect(links(el, /\/reports\/compliance\/cmp_[a-z_]+$/).length).toBe(8);
  });

  it('R6R2_CMP_GivenTheList_WhenRead_ThenItIsLiveReadOnlyAndNeverSaysCompliant', async () => {
    const o = await open(LIST, { [COMPLIANCE_URL]: complianceList() }, COMPLIANCE_PERMS);
    expect(text(o.el)).not.toMatch(/\bcompliant\b/i);
    expect(o.http.match((r) => r.method !== 'GET').length).toBe(0);
  });

  it('A11_GivenATechnician_WhenTheListIsOpened_ThenDeniedWithoutReadingIt', async () => {
    await open(LIST, { [COMPLIANCE_URL]: complianceList() }, TECH_PERMS, ACCESS_TECH);
    expect(routerUrl()).toBe('/denied');
    expect(seen.some((r) => path(r.request) === COMPLIANCE_URL)).toBe(false);
  });
});

describe('scr-rpt-compliance report viewer (RPT-15, K299)', () => {
  it('RPT15_AC3_GivenTheCalibrationReport_WhenOpened_ThenH1IsTheTitleTheServerColumnsAndRowsInTheServerOrder', async () => {
    const { el } = await open(VIEW('cmp_calibration'), { [REPORT_URL('cmp_calibration')]: calibrationReport() }, COMPLIANCE_PERMS);
    expect(text(el.querySelector('h1'))).toBe('Calibration due and overdue');
    expect([...el.querySelectorAll('thead th')].map((th) => text(th)), 'exactly the server columns, in order').toEqual(CAL_COLUMNS.map((c) => c.label));
    const tags = [...el.querySelectorAll('tbody tr')].map((tr) => text(tr.querySelector('td, th')));
    expect(tags, 'never calibrated first: the server order, no client re-sort').toEqual(['TW-07', 'PG-22', 'SC-02']);
    expect(text(el)).toMatch(/\bLive\b/);
    expect(text(el)).not.toMatch(/\bcompliant\b/i);
  });

  it('R6R2_CMP_GivenAColumnTheServerLeftOut_WhenShown_ThenTheTableHasNoSuchColumnAndNoEmptyCostCell', async () => {
    const two = calibrationReport({ columns: CAL_COLUMNS.slice(0, 2), rows: calibrationReport().rows.map((r) => ({ id: r.id, assetTag: r.assetTag, assetName: r.assetName })) });
    const { el } = await open(VIEW('cmp_calibration'), { [REPORT_URL('cmp_calibration')]: two }, COMPLIANCE_PERMS);
    expect(el.querySelectorAll('thead th').length).toBe(2);
    expect(text(el)).not.toMatch(/\$|USD|Cost/);
  });

  it('R6R2_CMP_GivenTruncatedRows_WhenShown_ThenMoreRowsThanShownIsSaid', async () => {
    const { el } = await open(VIEW('cmp_calibration'), { [REPORT_URL('cmp_calibration')]: calibrationReport({ total: 2001, truncated: true }) }, COMPLIANCE_PERMS);
    expect(text(el)).toMatch(/more rows than (are )?shown|more than 2,?000 rows/i);
  });

  it('R6R2_CMP_GivenTheSiteFilter_WhenASiteIsChosen_ThenTheReportIsAskedForThatSite', async () => {
    const o = await open(VIEW('cmp_calibration'), { [REPORT_URL('cmp_calibration')]: calibrationReport() }, COMPLIANCE_PERMS);
    const form = o.el.querySelector('form[role="search"]') as HTMLElement | null;
    expect(form, 'the viewer filter form').toBeTruthy();
    choose(form!, /^Site/, 's2', /Riverside Depot/);
    await step(o, { [REPORT_URL('cmp_calibration')]: calibrationReport({ siteId: 's2', rows: calibrationReport().rows.slice(2), total: 1 }) });
    const asked = seen.filter((r) => path(r.request) === REPORT_URL('cmp_calibration')).map((r) => param(r, 'siteId'));
    expect(asked).toContain('s2');
    expect([...o.el.querySelectorAll('tbody tr')].map((tr) => text(tr.querySelector('td, th')))).toEqual(['SC-02']);
  });

  it('R6R2_CMP_GivenNoRows_WhenShown_ThenTheServerEmptyTextNeverNotSetUp', async () => {
    const { el } = await open(VIEW('cmp_calibration'), { [REPORT_URL('cmp_calibration')]: calibrationReport({ rows: [], total: 0, summary: null }) }, COMPLIANCE_PERMS);
    expect(text(el)).toContain('Nothing due in this window');
    expect(text(el)).not.toContain('Not set up');
  });

  it('RPT15_AC1_GivenThePmReport_WhenShown_ThenTheServerPercentUnderTheVersionInForceAndTheExcludedCount', async () => {
    const { el } = await open(VIEW('cmp_pm'), { [REPORT_URL('cmp_pm')]: pmReport() }, COMPLIANCE_PERMS);
    expect(text(el.querySelector('h1'))).toBe('PM schedule performance');
    expect(text(el)).toMatch(/75\.0\s?%/);
    expect(text(el)).toMatch(/\b(v1|version 1|Version 1)\b/);
    expect(text(el)).toMatch(/Excluded:?\s*4\b|4 (records |cycles )?excluded/i);
    expect(text(el)).not.toMatch(/\bcompliant\b/i);
  });

  it('R6R2_CMP_GivenThePmPercentIsNotAvailable_WhenShown_ThenNoFigureAndNeverZero', async () => {
    const na = pmReport({ summary: { cycles: 12, kpi: 'pm.compliance', percent: null, reasonCode: 'not_available', reason: 'The KPI library needs reports.create, export, approve or administer.' } });
    const { el } = await open(VIEW('cmp_pm'), { [REPORT_URL('cmp_pm')]: na }, COMPLIANCE_PERMS);
    expect(text(el)).not.toMatch(/(?<![\d.])0(\.0)?\s?%/);
    expect(text(el)).toMatch(new RegExp(`${NOT_AVAILABLE}|Not available|needs reports`));
  });

  it('RPT15_AC8_GivenANotSetUpCodeOpenedDirectly_WhenTheServerAnswers422_ThenNotSetUpAndNoRows', async () => {
    const o = await open(VIEW('cmp_permit_register'), {}, COMPLIANCE_PERMS);
    for (const r of o.http.match((x) => path(x) === REPORT_URL('cmp_permit_register'))) flushProblem(r, 422, 'report_not_available', {}, 'Not set up: the Safety pack permit register is not built.');
    await step(o);
    expect(text(o.el)).toMatch(/Not set up/);
    expect(o.el.querySelectorAll('tbody tr').length).toBe(0);
    expect(text(o.el)).not.toMatch(BARE_ZERO);
  });

  it('negative RPT15_AC9_GivenAnUnknownOrOutOfScopeCode_WhenTheServerAnswers404_ThenNotFoundAndNoRows', async () => {
    const o = await open(VIEW('cmp_nope'), {}, COMPLIANCE_PERMS);
    for (const r of o.http.match((x) => path(x) === REPORT_URL('cmp_nope'))) flushProblem(r, 404, 'not_found', {}, 'Report not found.');
    await step(o);
    expect(text(o.el)).toMatch(/not found/i);
    expect(o.el.querySelectorAll('tbody tr').length).toBe(0);
  });
});
