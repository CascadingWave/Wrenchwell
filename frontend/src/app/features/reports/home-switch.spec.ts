import { Route, Routes } from '@angular/router';
import { routes } from '../../app.routes';
import { leaveGuard } from '../../shell/dirty';
import { HomePage } from '../admin/users';
import { BARE_ZERO, Opened, buttons, controls, opIdOf, path, request, seen, text } from './reports-spec-kit';
import {
  ACCESS_ADMIN, ACCESS_TECH, ADMIN_PERMS, DASHBOARD_ACTION_URL, HOME_URL, NOT_FOR_ROLE, NOT_SET_UP, NO_DATA, REPORT_RETIRED, REQUESTER_PERMS, TECH_PERMS, dashboard, hrefs,
  openRoutes, personalCopy, technicianHome, tileOf,
} from './reports-spec-kit-r3';

/**
 * Run 6 R3b (QA, red first) Home (D28, RPT-19-AC2/AC3/AC4/AC9; orchestrator R3 ruling: Home renders the role dashboard ONLY for a person
 * holding reports.view; the existing card page stays reachable as "Home (links)"). Binding UI decisions: app.routes path '' renders a small
 * switch (lazy) that shows the role dashboard from GET /api/v1/reports/dashboards/home when the person holds reports.view, else the existing
 * HomePage; the card page is reachable at /home/links titled "Home (links) - Wrenchwell" (QA reading of "titled Home (links)" under the
 * "<screen> - Wrenchwell" title rule); the Home title stays "Home - Wrenchwell". Tiles are RESOLVED by the server (value, asOfText, notice,
 * restricted, link): the client prints them verbatim and never shows 0 for a missing figure. Demo-selector rule: the existing accessible names
 * stay, so the role-dashboard Home keeps a heading with the organization name (e2e foundation-demo.spec.ts:34 asserts heading "Acme
 * Facilities" right after the administrator signs in; the mockup's h1 "Home" would break it: flagged in the QA report).
 * QA assumptions: the copy action is "Make my copy" (or "Make a copy" / "Edit dashboard" when the server says canCopy); a person without
 * reports.view causes no reports request at all (no 403 in the failed-request counter).
 */

afterEach(() => { seen.length = 0; });

function shellChildren(): Routes {
  return routes.find((r) => r.path === '' && !!r.children)!.children!;
}
const homeRoute = () => shellChildren().find((r) => r.path === '' && r.pathMatch === 'full')!;
const linksRoute = () => shellChildren().find((r) => r.path === 'home/links');

/** The two Home routes mounted as the shell mounts them. */
function homeRoutes(): Routes {
  const h = homeRoute();
  const l = linksRoute();
  const list: Route[] = [{ path: '', pathMatch: 'full', title: h.title, loadComponent: h.loadComponent }];
  if (l) list.push({ path: 'home/links', title: l.title, loadComponent: l.loadComponent });
  return list;
}

const reportsCalls = (o: Opened) => [...seen.map((r) => r.request.url), ...o.http.match((r) => r.url.startsWith('/api/v1/reports')).map((r) => r.request.url)]
  .filter((u) => u.startsWith('/api/v1/reports'));

describe('app.routes, Run 6 R3 Home switch', () => {
  it('R6R3_HOME_GivenAppRoutes_WhenRead_ThenHomeStaysLazyTitledHomeAndTheLinksPageIsAtHomeLinks', async () => {
    const h = homeRoute();
    expect(h.title).toBe('Home - Wrenchwell');
    expect(h.component, 'Home stays lazy').toBeUndefined();
    expect(typeof h.loadComponent).toBe('function');
    expect(h.canDeactivate ?? [], 'leave guard').toContain(leaveGuard);
    const l = linksRoute();
    expect(l, "the card page route 'home/links'").toBeTruthy();
    expect(l!.title).toBe('Home (links) - Wrenchwell');
    expect(l!.component, 'lazy').toBeUndefined();
    expect(await (l!.loadComponent as () => Promise<unknown>)(), 'the existing card page').toBe(HomePage);
    expect(l!.canDeactivate ?? []).toContain(leaveGuard);
  });
});

describe('Home (D28, RPT-19-AC2)', () => {
  it('RPT19_AC2_GivenReportsView_WhenHomeOpens_ThenTheRoleDashboardFromTheServerWithAHomeLinksEntry', async () => {
    const o = await openRoutes(homeRoutes(), '/', { [HOME_URL]: dashboard() }, ADMIN_PERMS, ACCESS_ADMIN);
    expect(seen.some((r) => path(r.request) === HOME_URL), 'GET /reports/dashboards/home').toBe(true);
    expect(text(o.el)).toContain('Supervisor role dashboard');
    expect(text(tileOf(o.el, 'Overdue work orders'))).toMatch(/(?<![\d.])23(?![\d.])/);
    expect(hrefs(o.el), 'the "Home (links)" entry').toContain('/home/links');
    expect(controls(o.el, /^Home \(links\)$/).length, 'named "Home (links)"').toBeGreaterThan(0);
    const headings = [...o.el.querySelectorAll('h1, h2')].map((x) => text(x));
    expect(headings, 'the existing accessible name of Home (demo selector)').toContain('Acme Facilities');
  });

  it('RPT19_AC2_GivenARequesterWithoutReportsView_WhenHomeOpens_ThenTheExistingCardPageUnchangedAndNoReportsRequest', async () => {
    const o = await openRoutes(homeRoutes(), '/', {}, REQUESTER_PERMS, null);
    expect(text(o.el.querySelector('h1'))).toBe('Acme Facilities');
    expect(text(o.el)).toContain('Signed in as Avery Admin.');
    expect(hrefs(o.el)).toContain('/account');
    expect(reportsCalls(o), 'no reports request (no 403 in the counter)').toEqual([]);
    expect(text(o.el)).not.toMatch(/role dashboard|Not available for your role/i);
  });

  it('RPT19_AC9_GivenTheLinksPage_WhenOpened_ThenTheCardsUsersRolesAndAccountWorkAsBefore', async () => {
    const o = await openRoutes(homeRoutes(), '/home/links', {}, [...ADMIN_PERMS, 'users.view', 'roles.view'], ACCESS_ADMIN);
    expect(text(o.el.querySelector('h1'))).toBe('Acme Facilities');
    for (const h of ['/admin/users', '/admin/roles', '/account']) expect(hrefs(o.el), h).toContain(h);
    expect(o.http.match((r) => r.url === HOME_URL).length, 'the links page asks for no dashboard').toBe(0);
  });
});

describe('Home tiles (RPT-19-AC3, AC4; resolved by the server)', () => {
  it('RPT19_AC3_GivenARestrictedCostTile_WhenShown_ThenTheServerNoticeVerbatimAndNoNumber', async () => {
    const o = await openRoutes(homeRoutes(), '/', { [HOME_URL]: dashboard() }, ADMIN_PERMS, ACCESS_ADMIN);
    const t = tileOf(o.el, 'Downtime cost (month to date)')!;
    expect(t, 'the cost tile keeps its place and title').toBeTruthy();
    expect(text(t)).toContain(NOT_FOR_ROLE);
    expect(text(t).replace('Downtime cost (month to date)', ''), 'no figure').not.toMatch(/\d/);
  });

  it('RPT19_AC4_GivenNoDataNotSetUpAndALiveList_WhenShown_ThenTheStatedWordsNeverZeroAndAsOfOnlyOnSnapshots', async () => {
    const o = await openRoutes(homeRoutes(), '/', { [HOME_URL]: dashboard() }, ADMIN_PERMS, ACCESS_ADMIN);
    const ratio = tileOf(o.el, 'Schedule compliance')!;
    expect(text(ratio)).toContain(NO_DATA);
    expect(text(ratio), 'never 0 percent').not.toMatch(/(?<![\d.])0(\.0+)?\s?%/);
    expect(text(ratio).replace(/As of [^)]*\)/, ''), 'no bare zero').not.toMatch(BARE_ZERO);
    expect(text(tileOf(o.el, 'Certificates expiring'))).toContain(NOT_SET_UP);
    expect(text(tileOf(o.el, 'Overdue work orders')), 'the snapshot as-of, the server text').toContain('As of 2026-11-09 02:00 (America/Chicago)');
    const live = tileOf(o.el, 'Approvals waiting')!;
    expect(text(live), 'a live list carries no as-of').not.toMatch(/As of/);
    expect(hrefs(live), 'a live-list tile is a link').toContain('/work-orders/approvals');
    expect(text(tileOf(o.el, 'Weekly PM review'))).toContain(REPORT_RETIRED);
  });

  it('R6R3_HOME_GivenAKpiTileWithATrend_WhenShown_ThenAHandWrittenSvgSparklineWithAnAccessibleNameAndTheTileLink', async () => {
    const o = await openRoutes(homeRoutes(), '/', { [HOME_URL]: dashboard() }, ADMIN_PERMS, ACCESS_ADMIN);
    const t = tileOf(o.el, 'Overdue work orders')!;
    const svg = t.querySelector('svg[role="img"]');
    expect(svg, 'an svg sparkline').toBeTruthy();
    expect(svg!.getAttribute('aria-label') ?? '', 'the sparkline is named').toMatch(/Overdue work orders/);
    expect(hrefs(t), 'the server link (trend)').toContain('/reports/kpi/wo.overdue_count/trend');
    expect(t.querySelector('canvas'), 'no canvas chart library').toBeNull();
  });

  it('RPT19_AC5_GivenTheServerSaysCanCopy_WhenMakeMyCopy_ThenPostCopyWithAnOperationId', async () => {
    const o = await openRoutes(homeRoutes(), '/', { [HOME_URL]: dashboard() }, ADMIN_PERMS, ACCESS_ADMIN);
    const copy = controls(o.el, /^(Make my copy|Make a copy|Edit dashboard)$/);
    expect(copy.length, 'a copy action (actions.canCopy)').toBeGreaterThan(0);
    copy[0].click();
    const r = await request(o, DASHBOARD_ACTION_URL('d-sup', 'copy'), 'POST');
    expect(opIdOf(r), 'X-Client-Operation-Id').toBeTruthy();
    r.flush(personalCopy());
  });

  it('RPT19_AC5_GivenATechnicianHome_WhenShown_ThenOwnWorkTilesNoCopyOrEditControlAndNoCostTile', async () => {
    const o = await openRoutes(homeRoutes(), '/', { [HOME_URL]: technicianHome() }, TECH_PERMS, ACCESS_TECH);
    expect(text(o.el)).toContain('My work orders today');
    expect(text(o.el)).toContain('My overdue orders');
    expect(controls(o.el, /^(Make my copy|Make a copy|Edit dashboard)$/), 'F-28: no copy or edit control').toEqual([]);
    expect(text(o.el)).not.toMatch(/cost/i);
    expect(buttons(o.el, /^Retire/)).toEqual([]);
  });
});
