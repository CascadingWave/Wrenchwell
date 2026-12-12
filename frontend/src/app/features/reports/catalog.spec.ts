import { fill, links, open, path, routerUrl, rowOf, seen, step, text } from './reports-spec-kit';
import { ACCESS_TECH, CATALOG_URL, PLANNER_PERMS, ACCESS_PLANNER, TECH_PERMS, catalog, hrefs } from './reports-spec-kit-r3';

/**
 * Run 6 R3b (QA, red first) scr-rpt-catalog "Report catalog" at /reports/catalog (lazy child of the ONE 'reports' parent; mockup
 * scr-rpt-catalog.html; RPT-01-AC1/AC3/AC6, A11/K315). API (built, ReportingEndpointsR3Catalog.cs): GET /reports/catalog ->
 * ReportCatalogView { families: [{ family, title, items: ReportCatalogItem[] }], count } where a report the caller cannot source is ABSENT
 * (never greyed); an item with available false carries reason "Not set up: ..."; canExport is the server's decision.
 * Binding UI decisions: the list is the server's (no client-side permission hiding, no invented entries); each available report opens the
 * viewer /reports/catalog/<code>; a "Not set up" report states its reason and has no run link; a definition link per report (a KPI-linked
 * report links its KPI definition screen /reports/kpi/<code>/...; the built definitionLink "/reports/kpis/<code>" is an API-style path no
 * frontend route serves: flagged, the screen must link the frontend route); the catalog route asks the server's catalog decision (A11).
 * QA assumptions: filters "Search" (report name) and "Family" over the server list; the report title is a link; a "Definition" link.
 */

afterEach(() => { seen.length = 0; });

const URL = '/reports/catalog';

describe('scr-rpt-catalog (RPT-01)', () => {
  it('RPT01_AC1_GivenTheCatalog_WhenOpened_ThenH1EveryServerReportByTitleWithItsFamilyDescriptionAndViewerLink', async () => {
    const o = await open(URL, { [CATALOG_URL]: catalog() });
    expect(text(o.el.querySelector('h1'))).toBe('Report catalog');
    expect(seen.some((r) => path(r.request) === CATALOG_URL)).toBe(true);
    for (const [code, title, fam] of [['RW-WO-01', 'Open work orders by status and age', 'Work orders'], ['RW-WO-02', 'Overdue work orders', 'Work orders'],
      ['RW-PM-01', 'PM compliance by site and asset class', 'PM and compliance'], ['RW-KP-01', 'KPI values and history', 'KPI values']]) {
      const row = rowOf(o.el, title)!;
      expect(row, title).toBeTruthy();
      expect(links(row, new RegExp(`^/reports/catalog/${code}$`)).length, `${code} opens the viewer`).toBeGreaterThan(0);
      expect(text(o.el), `${title}: the family`).toContain(fam);
      expect(text(row)).toContain(`${title}: synthetic description.`);
    }
  });

  it('RPT01_AC6_GivenANotSetUpReport_WhenListed_ThenTheReasonAndNoRunLink', async () => {
    const o = await open(URL, { [CATALOG_URL]: catalog() });
    const row = rowOf(o.el, 'Permit log')!;
    expect(text(row)).toContain('Not set up: Safety pack (Module K)');
    expect(links(o.el, /^\/reports\/catalog\/RW-CM-06$/), 'no run link').toEqual([]);
  });

  it('RPT01_AC3_GivenTheServerOmitsCostReports_WhenListed_ThenTheyAreAbsentNotGreyed', async () => {
    const o = await open(URL, { [CATALOG_URL]: catalog({ costs: false }) }, PLANNER_PERMS, ACCESS_PLANNER);
    expect(text(o.el)).not.toContain('Cost by order and type');
    expect(hrefs(o.el).filter((h) => h.includes('RW-CO-01'))).toEqual([]);
  });

  it('R6R3_CAT_GivenAKpiLinkedReport_WhenListed_ThenItsDefinitionLinkOpensTheKpiDefinitionScreen', async () => {
    const o = await open(URL, { [CATALOG_URL]: catalog() });
    const row = rowOf(o.el, 'Overdue work orders')!;
    expect(links(row, /^\/reports\/kpi\/wo\.overdue_count(\/(versions|trend))?$/).length, 'a frontend definition route').toBeGreaterThan(0);
    expect(links(o.el, /^\/reports\/kpis\//), 'never the API-style path').toEqual([]);
  });

  it('R6R3_CAT_GivenSearchAndFamily_WhenFiltered_ThenOnlyMatchingReportsShowAndNoExtraRequest', async () => {
    const o = await open(URL, { [CATALOG_URL]: catalog() });
    const asked = seen.filter((r) => path(r.request) === CATALOG_URL).length;
    fill(o.el, /^Search/, 'overdue');
    const apply = [...o.el.querySelectorAll('form[role="search"] button[type="submit"]')] as HTMLButtonElement[];
    if (apply.length) apply[0].click();
    await step(o);
    expect(text(o.el)).toContain('Overdue work orders');
    expect(text(o.el)).not.toContain('PM compliance by site and asset class');
    expect(seen.filter((r) => path(r.request) === CATALOG_URL).length, 'the server list is filtered on the screen').toBe(asked);
  });

  it('A11_K315_GivenATechnicianWithoutTheCatalogDecision_WhenTheRouteOpens_ThenTheDeniedPageAndNoCatalogRequest', async () => {
    await open(URL, { [CATALOG_URL]: catalog() }, TECH_PERMS, ACCESS_TECH);
    expect(routerUrl()).toBe('/denied');
    expect(seen.filter((r) => path(r.request) === CATALOG_URL)).toEqual([]);
  });
});
