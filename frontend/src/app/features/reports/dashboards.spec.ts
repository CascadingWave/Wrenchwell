import {
  Opened, buttons, controls, isOff, open, opIdOf, path, pending, request, routerUrl, rowOf, seen, step, text, visible,
} from './reports-spec-kit';
import {
  ACCESS_SUPERVISOR, ACCESS_TECH, DASHBOARDS_URL, DASHBOARD_ACTION_URL, DASHBOARD_URL, NOT_FOR_ROLE, NO_ACCESS_TILE, SUPERVISOR_PERMS, TECH_PERMS,
  customDashboard, dashboard, dashboardList, hrefs, personalCopy, tile, tileOf,
} from './reports-spec-kit-r3';

/**
 * Run 6 R3b (QA, red first) scr-rpt-dash-list "Dashboards" at /reports/dashboards and the dashboard view at /reports/dashboards/:id (lazy
 * children of the ONE 'reports' parent; mockups scr-rpt-dash-list.html, scr-rpt-home.html; RPT-19, RPT-22-AC1/AC3/AC6/AC9). API (built,
 * ReportingEndpointsR3Dash.cs): GET /reports/dashboards -> DashboardListItem[] (kind role_default | custom | personal_copy |
 * operations_leader; mine, sharedWithMe, link); GET /reports/dashboards/{id} -> DashboardView (tiles resolved with the VIEWER's access,
 * actions { canEdit, canCopy, canShare, canRetire } the SERVER's decision); POST .../copy, .../retire with X-Client-Operation-Id.
 * Binding UI decisions: the actions shown follow the server's actions (never re-derived); a tile prints the server's notice verbatim; a report
 * tile opens the viewer route /reports/catalog/<code> (the built link is /reports/viewer/<code>, which no route serves: flagged as a backend
 * gap, the screen must still open the catalog viewer); "Not available for your role" verbatim.
 * QA assumptions: list sections or tabs "Mine", "Shared with me", "Role defaults" (digest R3.4; the mockup draws a Kind filter: either is
 * accepted as long as each dashboard is listed once by name with a link); row actions "Open", "Make a copy" (or "Copy"), "Retire"; the
 * retire confirmation "Retire dashboard" / "Keep dashboard"; a Technician (view only, F-28) sees no New dashboard, copy or retire control.
 */

afterEach(() => { seen.length = 0; });

const LIST = '/reports/dashboards';
const listTable = (list: unknown = dashboardList()) => ({ [DASHBOARDS_URL]: list });

/** Opens a list tab when the screen uses tabs (a sectioned list needs no click). */
async function tab(o: Opened, name: string): Promise<void> {
  const c = controls(o.el, new RegExp(`^${name}( \\(\\d+\\))?$`));
  if (c.length) {
    c[0].click();
    await step(o);
  }
}

describe('scr-rpt-dash-list (RPT-22, RPT-19)', () => {
  it('R6R3_DASH_GivenTheList_WhenOpened_ThenH1DashboardsAndEveryServerDashboardByNameWithItsLink', async () => {
    const o = await open(LIST, listTable());
    expect(text(o.el.querySelector('h1'))).toBe('Dashboards');
    expect(seen.some((r) => path(r.request) === DASHBOARDS_URL)).toBe(true);
    const names: string[] = [];
    for (const t of ['Mine', 'Shared with me', 'Role defaults']) {
      await tab(o, t);
      names.push(text(o.el));
    }
    const all = names.join(' ');
    for (const n of ['Supervisor role dashboard', 'My supervisor dashboard', 'Weekly review', 'Storeroom stock watch']) expect(all, n).toContain(n);
    const links = hrefs(document.body);
    expect(links, 'a custom dashboard opens its view').toContain('/reports/dashboards/d-weekly');
  });

  it('RPT22_AC1_GivenADashboardSharedWithMe_WhenListed_ThenItShowsUnderSharedWithMeWithItsOwner', async () => {
    const o = await open(LIST, listTable());
    expect(text(o.el), 'a "Shared with me" tab or section').toContain('Shared with me');
    await tab(o, 'Shared with me');
    const row = rowOf(o.el, 'Storeroom stock watch')!;
    expect(row).toBeTruthy();
    expect(text(row)).toContain('Dana Whitfield');
  });

  it('RPT19_AC5_GivenATechnicianWithViewOnly_WhenListed_ThenNoNewDashboardCopyOrRetire', async () => {
    const o = await open(LIST, listTable(), TECH_PERMS, ACCESS_TECH);
    expect(controls(o.el, /^New dashboard$/), 'F-28').toEqual([]);
    expect(controls(o.el, /^(Make a copy|Copy|Make my copy)$/)).toEqual([]);
    expect(controls(o.el, /^Retire/)).toEqual([]);
  });

  it('RPT22_AC6_GivenMyCustomDashboard_WhenRetiredAndConfirmed_ThenPostRetireWithRowVersionAndOperationIdAndNoDelete', async () => {
    const o = await open(LIST, listTable());
    await tab(o, 'Mine');
    const row = rowOf(o.el, 'Weekly review')!;
    controls(row, /^Retire( dashboard)?$/)[0].click();
    await step(o);
    const yes = buttons(document.body, /^Retire dashboard$/);
    expect(yes.length, 'the confirmation').toBeGreaterThan(0);
    expect(buttons(document.body, /^Keep dashboard$/).length).toBeGreaterThan(0);
    yes[yes.length - 1].click();
    const r = await request(o, DASHBOARD_ACTION_URL('d-weekly', 'retire'), 'POST');
    expect(opIdOf(r)).toBeTruthy();
    expect((r.request.body as { rowVersion?: number }).rowVersion).toBe(2);
    r.flush(customDashboard({ state: 'retired', retiredAt: '2026-11-09T17:00:00Z' }));
    expect(o.http.match((x) => x.method === 'DELETE').length, 'retire only').toBe(0);
  });

  it('RPT19_AC5_GivenARoleDefault_WhenMakeACopy_ThenPostCopyAndOpenThePersonalCopy', async () => {
    const o = await open(LIST, listTable());
    await tab(o, 'Role defaults');
    const row = rowOf(o.el, 'Supervisor role dashboard')!;
    controls(row, /^(Make a copy|Copy|Make my copy)$/)[0].click();
    await step(o);
    const r = await request(o, DASHBOARD_ACTION_URL('d-sup', 'copy'), 'POST');
    expect(opIdOf(r)).toBeTruthy();
    r.flush(personalCopy(), { status: 201, statusText: 'Created' });
    await step(o, { [DASHBOARD_URL('d-copy')]: personalCopy() });
    for (let i = 0; i < 40 && !/^\/reports\/dashboards\/d-copy(\/edit)?$/.test(routerUrl()); i++) {
      await new Promise((r) => setTimeout(r, 100));
      await step(o, { [DASHBOARD_URL('d-copy')]: personalCopy() });
    }
    expect(routerUrl(), 'the copy opens (view or edit)').toMatch(/^\/reports\/dashboards\/d-copy(\/edit)?$/);
  });
});

describe('dashboard view /reports/dashboards/:id (RPT-22-AC2, AC3)', () => {
  it('RPT22_AC1_GivenACustomDashboard_WhenOpened_ThenItsTilesFromTheServerAndAReportTileOpensTheCatalogViewer', async () => {
    const o = await open('/reports/dashboards/d-weekly', { [DASHBOARD_URL('d-weekly')]: customDashboard() });
    expect(text(o.el)).toContain('Weekly review');
    expect(text(tileOf(o.el, 'Overdue work orders'))).toMatch(/(?<![\d.])23(?![\d.])/);
    const rep = tileOf(o.el, 'Open work orders by status and age')!;
    expect(hrefs(rep), 'the catalog viewer route (binding)').toContain('/reports/catalog/RW-WO-01');
    expect(controls(o.el, /^(Edit dashboard|Edit)$/).length, 'canEdit: the edit entry').toBeGreaterThan(0);
  });

  it('RPT22_AC2_GivenTheViewerLacksCostAccess_WhenASharedDashboardOpens_ThenTheCostTileIsTheNoticeWithNoValue', async () => {
    const d = customDashboard({ actions: { canEdit: false, canCopy: true, canShare: false, canRetire: false }, ownerName: 'Avery Admin', mine: false,
      tiles: [tile({ id: 'c1', ref: 'cost.downtime', title: 'Downtime cost', value: undefined, unit: 'usd', restricted: true, notice: NOT_FOR_ROLE, asOf: null, asOfText: null,
        rag: null, ragText: null, trend: undefined }), tile({ id: 'c2', position: 1 })] });
    const o = await open('/reports/dashboards/d-weekly', { [DASHBOARD_URL('d-weekly')]: d }, SUPERVISOR_PERMS, ACCESS_SUPERVISOR);
    const t = tileOf(o.el, 'Downtime cost')!;
    expect(text(t)).toContain(NOT_FOR_ROLE);
    expect(text(t).replace('Downtime cost', ''), 'no number').not.toMatch(/\d/);
    expect(controls(o.el, /^(Edit dashboard|Edit)$/), 'canEdit false: no edit entry').toEqual([]);
    expect(controls(o.el, /^Share$/)).toEqual([]);
  });

  it('RPT22_AC3_GivenTwoUnreadableTiles_WhenOpened_ThenTwoTilesRenderAndTwoStateTheNoticeWithNoHiddenTitle', async () => {
    const d = customDashboard({ tiles: [tile(), tile({ id: 'x2', position: 1, title: 'Schedule compliance', ref: 'wo.schedule_compliance', value: 88.5, unit: 'percent' }),
      tile({ id: 'x3', position: 2, title: '', ref: 'secret', value: undefined, restricted: true, notice: NO_ACCESS_TILE, trend: undefined, asOf: null, asOfText: null, rag: null, ragText: null }),
      tile({ id: 'x4', position: 3, title: '', ref: 'secret2', value: undefined, restricted: true, notice: NO_ACCESS_TILE, trend: undefined, asOf: null, asOfText: null, rag: null, ragText: null })] });
    const o = await open('/reports/dashboards/d-weekly', { [DASHBOARD_URL('d-weekly')]: d });
    expect(text(o.el).split(NO_ACCESS_TILE).length - 1, 'two notices').toBe(2);
    expect(text(o.el)).toContain('Schedule compliance');
    expect(text(o.el)).not.toContain('secret');
  });

  it('RPT22_AC3_GivenAnAllUnreadableDashboard_WhenOpened_ThenAnExplanationNotAnEmptyPage', async () => {
    const d = customDashboard({ tiles: [tile({ title: '', ref: 's', value: undefined, restricted: true, notice: NO_ACCESS_TILE, trend: undefined, asOf: null, asOfText: null })] });
    const o = await open('/reports/dashboards/d-weekly', { [DASHBOARD_URL('d-weekly')]: d });
    expect(visible(o.el)).toMatch(/do not have access/i);
    expect(text(o.el).length, 'never an empty page').toBeGreaterThan(30);
  });

  it('R6R3_DASH_GivenTheRoleDefaultForATechnician_WhenOpened_ThenNoEditCopyShareOrRetire', async () => {
    const o = await open('/reports/dashboards/d-sup', { [DASHBOARD_URL('d-sup')]: dashboard({ actions: { canEdit: false, canCopy: false, canShare: false, canRetire: false } }) },
      TECH_PERMS, ACCESS_TECH);
    for (const n of [/^(Edit dashboard|Edit)$/, /^(Make my copy|Make a copy|Copy)$/, /^Share$/, /^Retire/]) {
      expect(controls(o.el, n).filter((c) => !isOff(c)), String(n)).toEqual([]);
    }
    expect(pending(o, DASHBOARD_ACTION_URL('d-sup', 'copy')).length).toBe(0);
  });
});
