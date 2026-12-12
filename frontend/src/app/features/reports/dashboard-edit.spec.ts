import {
  KPIS_URL, Opened, buttons, controls, field, fill, flushProblem, form, isOff, kpiList, open, opIdOf, request, routerUrl, seen, step, text, visible,
} from './reports-spec-kit';
import {
  ACCESS_ADMIN, ACCESS_SUPERVISOR, ADMIN_PERMS, AUDIENCES, AUDIENCES_URL, CATALOG_URL, DASHBOARD_ACTION_URL, DASHBOARD_URL, FORM_KEYS_R3, NOT_FOR_ROLE, PLANNER_PERMS, ROLES, ROLES_URL, SAVED_URL,
  catalog, customDashboard, dashboard, savedList,
} from './reports-spec-kit-r3';

/**
 * Run 6 R3b (QA, red first) scr-rpt-dash-edit "Edit dashboard" at /reports/dashboards/:id/edit (lazy child of the ONE 'reports' parent;
 * mockup scr-rpt-dash-edit.html; RPT-19-AC5/AC6, RPT-22-AC1/AC4/AC5). API (built): GET /reports/dashboards/{id}; PUT /reports/dashboards/{id}
 * DashboardBody { name, description?, tiles: [{ kind: kpi | report | list | note, ref, settings? }], layout?, rowVersion } with
 * X-Client-Operation-Id; POST /reports/dashboards/{id}/share DashboardShareBody { roles: [], siteIds: [], rowVersion } (the audience is
 * replaced); 422 dashboard_tile_limit (rule reporting.dashboard max_tiles 12), 409 dashboard_name_taken, 422 copy_not_shareable.
 * Binding UI decisions: forms data-ww-form "rpt-dash-edit-form" and "rpt-dash-share-form" (one constant each); Cancel clears (nothing is
 * sent, the person leaves the editor); tile picker sources from the server (KPI library GET /reports/kpis, catalog GET /reports/catalog,
 * saved reports GET /reports/saved); a cost KPI is unavailable for a person whose SERVER access says viewCosts none ("Not available for your
 * role" beside it, the checkbox disabled), never hidden silently.
 * QA assumptions: "Dashboard name" field; tiles are checkboxes labelled by the tile title; the order table has "Move up" / "Move down" per
 * tile (aria-label may carry the tile title) and a "Remove tile" control; "Save dashboard"; "Share" opens the share form with a "Roles"
 * fieldset of checkboxes by role name and a submit "Save sharing" (or "Share"); the tile-limit refusal prints the server detail.
 */

afterEach(() => { seen.length = 0; });

const URL = '/reports/dashboards/d-weekly/edit';
const table = (d: unknown = customDashboard()) => ({
  [DASHBOARD_URL('d-weekly')]: d, [DASHBOARD_URL('d-sup')]: dashboard(), [KPIS_URL]: kpiList(), [CATALOG_URL]: catalog(), [SAVED_URL]: savedList(), [ROLES_URL]: ROLES,
  [AUDIENCES_URL]: AUDIENCES, // Run 6 K321: the built audience picker (K320)
});

function editForm(): HTMLFormElement {
  const f = form(FORM_KEYS_R3.dashEdit);
  if (!f) throw new Error('no form rpt-dash-edit-form');
  return f;
}

const checkbox = (root: ParentNode, label: string) =>
  ([...root.querySelectorAll('label')].find((l) => text(l).startsWith(label))?.querySelector('input[type="checkbox"]') ??
    (() => { const l = [...root.querySelectorAll('label')].find((x) => text(x).startsWith(label)); const id = l?.getAttribute('for'); return id ? document.getElementById(id) : null; })()) as HTMLInputElement | null;

type Body = { name?: string; tiles?: { kind: string; ref: string }[]; rowVersion?: number; roles?: string[]; siteIds?: string[] };

async function save(o: Opened): Promise<Body> {
  buttons(editForm(), /^Save dashboard$/)[0].click();
  const r = await request(o, DASHBOARD_URL('d-weekly'), 'PUT');
  expect(opIdOf(r), 'X-Client-Operation-Id').toBeTruthy();
  const b = r.request.body as Body;
  r.flush(customDashboard({ rowVersion: 3 }));
  await step(o);
  return b;
}

describe('scr-rpt-dash-edit (RPT-19, RPT-22)', () => {
  it('R6R3_DASHEDIT_GivenACustomDashboard_WhenTheEditorOpens_ThenH1EditDashboardTheFormAndTheNamePrefilled', async () => {
    const o = await open(URL, table());
    expect(text(o.el.querySelector('h1'))).toBe('Edit dashboard');
    const f = editForm();
    expect((field(f, /^Dashboard name/) as HTMLInputElement).value).toBe('Weekly review');
    expect(text(f)).toContain('Overdue work orders');
    expect(text(f)).toContain('Open work orders by status and age');
  });

  it('RPT22_AC1_GivenATileAddedFromTheKpiLibrary_WhenSaved_ThenPutCarriesNameTilesKindRefAndRowVersion', async () => {
    const o = await open(URL, table());
    const f = editForm();
    fill(f, /^Dashboard name/, 'Weekly review (plant)');
    const cb = checkbox(f, 'Open work order backlog')!;
    expect(cb, 'a KPI of the library is offered').toBeTruthy();
    cb.click();
    await step(o);
    const b = await save(o);
    expect(b.name).toBe('Weekly review (plant)');
    expect(b.rowVersion).toBe(2);
    expect(b.tiles!.map((t) => [t.kind, t.ref])).toEqual([['kpi', 'wo.overdue_count'], ['report', 'RW-WO-01'], ['kpi', 'wo.backlog_open']]);
  });

  it('R6R3_DASHEDIT_GivenMoveDownOnTheFirstTile_WhenSaved_ThenTheTilesGoInTheNewOrder', async () => {
    const o = await open(URL, table());
    const down = controls(editForm(), /^Move down/).filter((c) => !isOff(c));
    expect(down.length).toBeGreaterThan(0);
    down[0].click();
    await step(o);
    const b = await save(o);
    expect(b.tiles!.map((t) => t.ref)).toEqual(['RW-WO-01', 'wo.overdue_count']);
  });

  it('R6R3_DASHEDIT_GivenRemoveTile_WhenSaved_ThenTheTileIsLeftOut', async () => {
    const o = await open(URL, table());
    const remove = controls(editForm(), /^Remove( tile)?/);
    if (remove.length) remove[0].click();
    else checkbox(editForm(), 'Overdue work orders')!.click();
    await step(o);
    const b = await save(o);
    expect(b.tiles!.map((t) => t.ref)).toEqual(['RW-WO-01']);
  });

  it('RPT19_AC6_GivenThe13thTile_WhenTheServerRefusesTileLimit_ThenTheServerMessageAndTheFormStaysOpen', async () => {
    const o = await open(URL, table());
    checkbox(editForm(), 'Open work order backlog')!.click();
    await step(o);
    buttons(editForm(), /^Save dashboard$/)[0].click();
    const r = await request(o, DASHBOARD_URL('d-weekly'), 'PUT');
    flushProblem(r, 422, 'dashboard_tile_limit', { tiles: ['A dashboard can hold 12 tiles.'] }, 'A dashboard can hold 12 tiles (12 of 12).');
    await step(o);
    expect(visible(o.el)).toMatch(/12 tiles/);
    expect(form(FORM_KEYS_R3.dashEdit), 'the form stays').toBeTruthy();
  });

  it('R6R3_DASHEDIT_GivenCancel_WhenPressed_ThenNothingIsSentAndTheEditorIsLeft', async () => {
    const o = await open(URL, table());
    fill(editForm(), /^Dashboard name/, 'Changed then cancelled');
    controls(o.el, /^Cancel$/)[0].click();
    await step(o);
    const leave = buttons(document.body, /^Leave and discard$/);
    if (leave.length) { leave[0].click(); await step(o); }
    expect(o.http.match((r) => r.method === 'PUT').length, 'no PUT').toBe(0);
    expect(routerUrl()).not.toMatch(/\/edit$/);
  });

  it('RPT19_AC3_GivenAViewerWithoutCostAccess_WhenThePickerShows_ThenCostKpisAreUnavailableWithTheNoticeNotHidden', async () => {
    await open(URL, table(), PLANNER_PERMS, ACCESS_SUPERVISOR);
    const f = editForm();
    const cost = [...f.querySelectorAll('label')].find((l) => text(l).startsWith('Downtime cost'))!;
    expect(cost, 'the cost KPI stays listed').toBeTruthy();
    expect(text(cost.closest('li, tr, .ww-field, label') ?? cost)).toContain(NOT_FOR_ROLE);
    const cb = checkbox(f, 'Downtime cost')!;
    expect(cb.disabled, 'not selectable').toBe(true);
  });

  it('RPT19_AC5_GivenAnAdministratorEditingARoleDefault_WhenOpened_ThenTheSharedRoleDashboardWarning', async () => {
    const o = await open('/reports/dashboards/d-sup/edit', { ...table(), [DASHBOARD_URL('d-sup')]: dashboard({ actions: { canEdit: true, canCopy: true, canShare: false, canRetire: false } }) },
      ADMIN_PERMS, ACCESS_ADMIN);
    expect(visible(o.el)).toMatch(/editing the shared role dashboard|every (Supervisor|person with this role)/i);
  });
});

describe('rpt-dash-share-form (RPT-22-AC1, AC5)', () => {
  it('RPT22_AC1_GivenShareWithTheSupervisorRole_WhenSaved_ThenPostShareRolesSiteIdsRowVersionAndOperationId', async () => {
    const o = await open(URL, table());
    controls(o.el, /^Share( dashboard)?$/)[0].click();
    await step(o);
    const f = form(FORM_KEYS_R3.dashShare);
    expect(f, 'form rpt-dash-share-form').toBeTruthy();
    expect(text(f!), 'sharing never widens data').toMatch(/own access|only what/i);
    const sup = checkbox(f!, 'Supervisor/Approver')!;
    expect(sup).toBeTruthy();
    sup.click();
    await step(o);
    buttons(f!, /^(Save sharing|Share)$/)[0].click();
    const r = await request(o, DASHBOARD_ACTION_URL('d-weekly', 'share'), 'POST');
    expect(opIdOf(r)).toBeTruthy();
    const b = r.request.body as Body;
    expect(b.roles).toEqual(['r-sup']);
    expect(b.siteIds ?? []).toEqual([]);
    expect(b.rowVersion).toBe(2);
    r.flush(customDashboard({ visibility: 'shared', audience: { roles: [{ roleId: 'r-sup', roleName: 'Supervisor/Approver' }], siteIds: [] } }));
  });

  it('R6R3_DASHEDIT_GivenAPersonalCopy_WhenTheEditorOpens_ThenNoShareControl', async () => {
    const copy = customDashboard({ kind: 'personal_copy', actions: { canEdit: true, canCopy: true, canShare: false, canRetire: true } });
    const o = await open(URL, table(copy));
    expect(controls(o.el, /^Share( dashboard)?$/).filter((c) => !isOff(c)), 'SR3d: a personal copy is not shareable').toEqual([]);
  });
});
