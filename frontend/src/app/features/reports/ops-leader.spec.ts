import { BARE_ZERO, choose, field, flushProblem, open, param, path, routerUrl, seen, step, text, visible } from './reports-spec-kit';
import { ACCESS_TECH, NOT_FOR_ROLE, OPS_URL, PLANNER_PERMS, ACCESS_PLANNER, TECH_PERMS, hrefs, opsLeader, tileOf } from './reports-spec-kit-r3';

/**
 * Run 6 R3b (QA, red first) scr-rpt-ops-leader "Operations overview" at /reports/operations (lazy child of the ONE 'reports' parent; mockup
 * scr-rpt-ops-leader.html; RPT-20-AC1/AC2/AC3/AC6/AC7). API (built): GET /reports/operations?siteId= -> OpsLeaderView { siteId, scopeLabel,
 * asOf, tiles: DashboardTileView[], sites: [{ id, name }] }; 403 for the baseline Technician and Storeroom (the service's rule; the reports
 * access view carries no operations decision, so the page asks and shows the denied state: flagged).
 * Binding UI decisions: tiles from the server, printed verbatim (value, asOfText, notice, ragText); "Not available for your role" with no
 * number; "No budget set up" never 0; the menu highlights Dashboards for this page; a site filter re-asks with siteId (the server's sites).
 * QA assumptions: the site filter (role="search" or a plain select) is labelled "Site"; an "All ..." option sends no siteId.
 */

afterEach(() => { seen.length = 0; });

const URL = '/reports/operations';

describe('scr-rpt-ops-leader (RPT-20)', () => {
  it('RPT20_AC1_GivenTheLeader_WhenOpened_ThenH1OperationsOverviewTilesWithTheServerFiguresAsOfAndTrendLinks', async () => {
    const o = await open(URL, { [OPS_URL]: opsLeader() });
    expect(text(o.el.querySelector('h1'))).toBe('Operations overview');
    expect(seen.some((r) => path(r.request) === OPS_URL)).toBe(true);
    expect(text(o.el)).toContain('All my sites (2)');
    expect(text(tileOf(o.el, 'Open work order backlog'))).toMatch(/(?<![\d.])142(?![\d.])/);
    expect(text(tileOf(o.el, 'PM compliance'))).toMatch(/91\.4\s?%/);
    expect(text(tileOf(o.el, 'PM compliance'))).toContain('On target');
    expect(text(o.el)).toContain('As of 2026-11-09 02:00 (America/Chicago)');
    expect(hrefs(tileOf(o.el, 'PM compliance')!), 'the trend / definition one tap away').toContain('/reports/kpi/pm.compliance/trend');
  });

  it('RPT20_AC2_AC3_GivenNoBudgetAndNoCostRight_WhenOpened_ThenTheStatedWordsAndNoNumberOrZero', async () => {
    const o = await open(URL, { [OPS_URL]: opsLeader() }, PLANNER_PERMS, ACCESS_PLANNER);
    const cost = tileOf(o.el, 'Downtime cost')!;
    expect(text(cost)).toContain(NOT_FOR_ROLE);
    expect(text(cost).replace('Downtime cost', ''), 'no number').not.toMatch(/\d/);
    const budget = tileOf(o.el, 'Cost versus budget')!;
    expect(text(budget)).toContain('No budget set up');
    expect(text(budget).replace(/As of [^)]*\)/, ''), 'never zero').not.toMatch(BARE_ZERO);
  });

  it('RPT20_AC4_GivenTheSiteFilter_WhenASiteIsChosen_ThenTheServerIsAskedWithSiteId', async () => {
    const o = await open(URL, { [OPS_URL]: opsLeader() });
    const site = field(o.el, /^Site/);
    expect(site, 'a Site filter').toBeTruthy();
    choose(o.el, /^Site/, 's1', /Northgate Plant/);
    const apply = [...o.el.querySelectorAll('form[role="search"] button[type="submit"]')] as HTMLButtonElement[];
    if (apply.length) apply[0].click();
    await step(o, { [OPS_URL]: opsLeader({ siteId: 's1', scopeLabel: 'Northgate Plant' }) });
    const last = seen.filter((r) => path(r.request) === OPS_URL).pop()!;
    expect(param(last, 'siteId')).toBe('s1');
    expect(text(o.el)).toContain('Northgate Plant');
  });

  it('RPT20_AC7_GivenTheBadActorsTile_WhenShown_ThenSeeAllOpensTheCatalogViewer', async () => {
    const o = await open(URL, { [OPS_URL]: opsLeader() });
    expect(hrefs(tileOf(o.el, 'Top five bad actors')!)).toContain('/reports/catalog/RW-AS-02');
  });

  it('RPT20_AC6_GivenATechnician_WhenTheRouteIsOpenedDirectly_ThenRefusedWithNoFigure', async () => {
    const o = await open(URL, {}, TECH_PERMS, ACCESS_TECH);
    const asked = o.http.match((r) => path(r) === OPS_URL);
    if (asked.length) {
      flushProblem(asked[0], 403, 'forbidden', {}, 'The operations overview is not offered to this role.');
      await step(o);
      expect(visible(o.el)).toMatch(/do not have (access|permission)/i);
    } else {
      expect(routerUrl(), 'a client guard sends the person to the denied page').toBe('/denied');
    }
    expect(text(o.el)).not.toMatch(/(?<![\d.])142(?![\d.])/);
  });
});
