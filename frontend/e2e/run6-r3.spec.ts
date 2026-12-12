import { readFileSync } from 'node:fs';
import { Locator, Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { apiJson } from './support-r2a';
import { fitsWidth, items, selectByText } from './support-r2b';
import { as } from './support-r4b';
import { ADMIN, TECH, apiWrite, asPerson, esc, invitedPerson, main, opId, requester, sidebar, watch } from './support-run5a';
import { chooseIn, control, dialogOr, fillIfShown, fillIn } from './support-run5c';

// Run 6 round R3b (reporting: RPT-19 Home and role dashboards, RPT-22 custom dashboards and sharing, RPT-20 operations overview, RPT-01 the
// report catalog and viewer, RPT-23 CSV export and the print view, RPT-02 the allow-listed builder and saved reports, RPT-04 KPI alerts,
// PLT-31 the imports and exports catalog) on the live stack, seeded organization acme. Written by QA BEFORE the frontend exists, against
// r3_contract.md (section 0 rulings), register K311-K319, the BUILT routes and DTOs (Api/Endpoints/ReportingEndpointsR3Catalog.cs and
// ReportingEndpointsR3Dash.cs, Modules.Reporting.Contracts/ReportingR3CatalogContracts.cs and ReportingR3DashContracts.cs; the built shape
// wins), the entries and the mockups scr-rpt-home / -dash-list / -dash-edit / -ops-leader / -catalog / -viewer / -builder / -saved,
// scr-kpi-alerts, scr-imp-catalog. Data is set up through the product UI (the chained flow) or API (isolation and teardown), never SQL; all
// data synthetic. Every page counts failed requests (response >= 400, requestfailed) and attaches the count; deliberate refusals are
// allow-listed by name:
//   BUILDER_BAD = POST /reports/builder/run 422 (the negative spec only)
//   SAVED_RUN_TECH = GET /reports/saved/{id}/run 403 (K315: the baseline Technician lacks the A11 catalog verb; recorded, never hidden)
// People: Avery Admin (Administrator: every reports verb + view_costs); an invited Planner/Scheduler limited to the first site (reports.view,
// reports.create, no view_costs: RPT-20-AC3) is the never-widens viewer; Toni Tech (Technician) is the kickoff's viewer (K315/K318 make a
// baseline Technician's saved-report run 403: the screen must say so, the never-widens rows are then shown with the Planner); an invited
// Requester (no reports.view) sees the old Home.
//   1. chained happy path (RV watch-run): Home = the role dashboard (API truth -> tiles) -> Home (links) -> Reports > Report catalog -> a
//      report (API truth columns and first row) -> Export CSV (download received; streamed: no Content-Length; BOM and the server header)
//      -> Print view -> Report builder (dataset Assets, columns incl. a cost column, a Status filter, run: API truth) -> Save report
//      (persisted, API) -> Saved reports > Share with Technician and Planner/Scheduler (persisted, API) -> the Planner (one site, no
//      view_costs) runs it: no cost column, own-site rows only (API truth); Toni Tech sees it under Shared with me -> Dashboards: make a
//      personal copy of the Home default, edit it (rename, remove a tile, persisted) -> New dashboard (a tile, persisted) -> share with
//      Supervisor/Approver (persisted) -> Operations overview (API truth) -> KPI alerts: a rule with a user recipient (persisted) ->
//      Imports and exports (API truth). Teardown retires what the run created (retire only).
//   2. negative (not in the RV watch-run): the builder refuses an unknown column (the request rewritten in flight, as a tampering client would)
//      with a 422 shown on the page and nothing saved; the API refuses SQL text (422 spec_invalid) and the unknown column (422 column_unknown).
//   3. a Requester without reports.view sees the old Home (heading and links) and causes no reports request.
//   4. @phone 320 px: the Home dashboard, a custom dashboard and the report viewer without sideways scroll.
// Selector assumptions (the builder must honour them; listed in the QA report): menu links "Dashboards", "Report catalog", "Report builder",
// "Saved reports", "Imports and exports" in the Reports group; Home keeps the heading "Acme Facilities" and shows a link "Home (links)" to
// /home/links (title "Home (links) - Wrenchwell"); h1 "Report catalog", the report title, "Report builder", "Saved reports", "Dashboards",
// "Edit dashboard", "Operations overview", "KPI alerts", "Imports and exports"; the catalog links each report title to /reports/catalog/<code>;
// viewer actions "Export CSV" (or "Download CSV") and "Print view" (route /reports/catalog/<code>/print); builder form
// data-ww-form="rpt-builder-form" with "Dataset", a "Columns" fieldset of checkboxes by label, "Column" / "Operator" / "Value", "Add filter",
// "Run report", "Save report" (dialog "Name"); saved list tabs "Mine" / "Shared with me", row "Share" -> rpt-share-form (role checkboxes,
// "Save sharing"), row "Run" (or "Open"); dashboards list "New dashboard", row "Make a copy" (or "Copy"), the editor rpt-dash-edit-form
// ("Dashboard name", tile checkboxes, "Remove tile", "Save dashboard"), "Share" -> rpt-dash-share-form; alerts "New alert rule" ->
// kpi-alert-form ("Name", "KPI", "Site", "Condition", "Threshold", "Who is told", "Cooldown", "Save rule").

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const BUILDER_BAD = /^\/api\/v1\/reports\/builder\/run$/;
const SAVED_RUN = /^\/api\/v1\/reports\/saved\/[0-9a-f-]+\/run$/;
const NOT_FOR_ROLE = 'Not available for your role';
const EXPORT = /^(Export CSV|Download CSV)$/;

type Site = { id: string; name: string };
type Tile = { id: string | null; kind: string; ref: string; title: string; value?: number; asOfText: string | null; notice: string | null; restricted: boolean; live: boolean };
type Dash = { id: string; kind: string; name: string; rowVersion: number; tiles: Tile[]; audience: { roles: { roleId: string; roleName: string | null }[] }; state: string };
type DashItem = { id: string; kind: string; name: string; state: string; mine: boolean; rowVersion: number };
type Col = { key: string; label: string; cost: boolean };
type Run = { title: string; columns: Col[]; rows: Record<string, unknown>[]; total: number; truncated: boolean; notice: string | null; emptyText: string | null; live: boolean };
type CatItem = { code: string; title: string; available: boolean; canExport: boolean };
type Catalog = { families: { family: string; title: string; items: CatItem[] }[]; count: number };
type Saved = { id: string; name: string; state: string; rowVersion: number; shares: { roleName: string | null }[]; sharedWithMe: boolean; mine: boolean };
type Alert = { id: string; name: string; rowVersion: number; state: string; recipients: { userId: string; name: string | null }[] };
type Role = { id: string; name: string };
type ImpExp = { imports: { code: string; title: string; limit: number | null; allowed: boolean }[]; exports: { code: string; title: string; limit: number | null }[] };

const fmt = (n: number) => new RegExp(`(?<![\\d.,])${n.toLocaleString('en-US').replace(/,/g, ',?').replace('.', '\\.')}(?![\\d])`);

async function sites(page: Page): Promise<Site[]> {
  const r = await apiJson<unknown>(page, 'GET', '/api/v1/sites');
  expect(r.status).toBe(200);
  return items<Site>(r.body);
}

async function roleId(page: Page, name: string): Promise<string> {
  const r = await apiJson<unknown>(page, 'GET', '/api/v1/roles');
  const role = items<Role>(r.body).find((x) => x.name === name);
  expect(role, `role ${name}`).toBeTruthy();
  return role!.id;
}

async function meId(page: Page): Promise<string> {
  const r = await apiJson<{ user: { id: string } }>(page, 'GET', '/api/v1/auth/me');
  expect(r.status).toBe(200);
  return r.body.user.id;
}

async function openReportsGroup(page: Page): Promise<void> {
  const group = sidebar(page).getByRole('button', { name: 'Reports', exact: true });
  await expect(group, 'the Reports menu group').toBeVisible();
  if ((await group.getAttribute('aria-expanded')) === 'false') await group.click();
  await expect(group).toHaveAttribute('aria-expanded', 'true');
}

async function menuTo(page: Page, label: string, href: string): Promise<void> {
  await openReportsGroup(page);
  await sidebar(page).locator(`a[href="${href}"]`).filter({ hasText: label }).first().click();
  await expect(page).toHaveURL(new RegExp(`${esc(href)}$`));
}

/** Retires every active personal copy and every E2E custom dashboard the person owns (Home falls back to the role default). */
async function tidyDashboards(page: Page): Promise<void> {
  const r = await apiJson<DashItem[]>(page, 'GET', '/api/v1/reports/dashboards');
  for (const d of items<DashItem>(r.body).filter((x) => x.mine && x.state === 'active' && (x.kind === 'personal_copy' || x.name.startsWith('E2E R3')))) {
    const w = await apiWrite(page, 'POST', `/api/v1/reports/dashboards/${d.id}/retire`, { reason: `E2E Run 6 R3 tidy up ${stamp}`, rowVersion: d.rowVersion }, opId());
    expect(w.status, JSON.stringify(w.body)).toBe(200);
  }
}

const tileBox = (page: Page, title: string) => main(page).locator('article, .ww-card, section, li').filter({ has: page.getByRole('heading', { name: title, exact: true }) }).last();
const checkbox = (scope: Locator, label: string) => scope.getByRole('checkbox', { name: new RegExp(`^${esc(label)}`) }).first();
const builderForm = (page: Page) => page.locator('form[data-ww-form="rpt-builder-form"]');
const shareForm = (page: Page) => page.locator('form[data-ww-form="rpt-share-form"]');
const dashEditForm = (page: Page) => page.locator('form[data-ww-form="rpt-dash-edit-form"]');
const dashShareForm = (page: Page) => page.locator('form[data-ww-form="rpt-dash-share-form"]');
const alertForm = (page: Page) => page.locator('form[data-ww-form="kpi-alert-form"]');

async function openTab(page: Page, name: string): Promise<void> {
  const t = main(page).getByRole('tab', { name: new RegExp(`^${esc(name)}`) }).or(main(page).getByRole('button', { name: new RegExp(`^${esc(name)}( \\(\\d+\\))?$`) }));
  if (await t.count()) await t.first().click();
}

/** Picks the Value of a builder filter: a select (option text) or a text box. */
async function filterValue(scope: Locator, value: string): Promise<void> {
  const v = scope.getByLabel(/^Value/).locator('visible=true').first();
  if ((await v.evaluate((e) => e.tagName)) === 'SELECT') await chooseIn(scope, /^Value/, value);
  else await v.fill(value);
}

// ================================================================================================ 1. chained happy path

test('RPT-19-AC2 RPT-01-AC1 RPT-23-AC1 RPT-23-AC6 RPT-02-AC1 RPT-02-AC5 RPT-22-AC1 RPT-19-AC5 RPT-20-AC1 RPT-04-AC6 PLT-31-AC1 chain: Home dashboard -> Home (links) -> catalog -> report -> CSV -> print -> builder -> save -> share -> viewer access -> dashboards -> operations -> alert -> imports and exports', async ({ page, browser }) => {
  test.setTimeout(1_200_000);
  const net = watch(page);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  await tidyDashboards(page);
  // Developer, Run 7 fix round 3 full regression (disclosed test edit): the seeded North Plant by name (it has in-service assets); the first
  // site of the list is, after the Run 5 specs, an "E2E Run 5 Site ..." without any, so the invited planner rightly saw no rows
  const allSites = await sites(page);
  const site = allSites.find((s) => s.name === 'North Plant') ?? allSites[0];
  const adminId = await meId(page);
  const created: { saved?: Saved; custom?: string; alert?: string } = {};
  try {
    // ---- Home = the role dashboard (API truth -> tiles) ----
    await page.goto('/');
    await expect(page).toHaveTitle('Home - Wrenchwell');
    const home = await apiJson<Dash>(page, 'GET', '/api/v1/reports/dashboards/home');
    expect(home.status, JSON.stringify(home.body)).toBe(200);
    await expect(main(page)).toContainText(home.body.name);
    await expect(page.getByRole('heading', { name: 'Acme Facilities' }).first(), 'the existing accessible name of Home').toBeVisible();
    for (const t of home.body.tiles.slice(0, 4)) {
      const box = tileBox(page, t.title);
      await expect(box, `tile ${t.title}`).toBeVisible();
      if (t.restricted || t.notice) await expect(box).toContainText(t.notice ?? NOT_FOR_ROLE);
      else if (typeof t.value === 'number') await expect(box, `${t.title}: the server value`).toContainText(fmt(t.value));
      if (t.asOfText) await expect(box).toContainText(t.asOfText);
      if (t.live) await expect(box, 'a live list carries no as-of').not.toContainText('As of');
    }
    await net.check('Home (role dashboard)');

    // ---- Home (links) ----
    await main(page).getByRole('link', { name: 'Home (links)' }).click();
    await expect(page).toHaveURL(/\/home\/links$/);
    await expect(page).toHaveTitle('Home (links) - Wrenchwell');
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Acme Facilities');
    await expect(main(page).getByRole('link', { name: /My account/ }).first()).toBeVisible();
    await net.check('Home (links)');

    // ---- Reports > Report catalog -> a report ----
    await menuTo(page, 'Report catalog', '/reports/catalog');
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Report catalog');
    await expect(page).toHaveTitle('Report catalog - Wrenchwell');
    const cat = (await apiJson<Catalog>(page, 'GET', '/api/v1/reports/catalog')).body;
    const all = cat.families.flatMap((f) => f.items);
    for (const f of cat.families) await expect(main(page), `family ${f.title}`).toContainText(f.title);
    const pick = all.find((x) => x.code === 'RW-WO-01' && x.available) ?? all.find((x) => x.available && x.canExport)!;
    await main(page).locator(`a[href$="/reports/catalog/${pick.code}"]`).first().click();
    await expect(page).toHaveURL(new RegExp(`/reports/catalog/${esc(pick.code)}$`));
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(pick.title);
    const run = (await apiJson<Run>(page, 'GET', `/api/v1/reports/catalog/${pick.code}/run`)).body;
    // K321: the viewer draws the table only when the server returns rows; an empty result shows the empty-state heading
    if (run.rows.length) await expect(main(page).locator('thead th')).toHaveText(run.columns.map((c) => c.label));
    else await expect(main(page).getByRole('heading', { level: 2, name: /No rows match/ })).toBeVisible();
    if (run.rows.length) {
      const first = String(run.rows[0][run.columns[0].key] ?? '');
      if (first) await expect(main(page).locator('tbody tr').first(), 'the server first row').toContainText(first);
    } else await expect(main(page)).toContainText(run.emptyText ?? 'No rows');
    await expect(main(page).getByText(/\bLive\b/).first()).toBeVisible();
    await net.check(`Viewer ${pick.code}`);

    // ---- Export CSV: a download, streamed ----
    if (run.total <= 10_000 && pick.canExport) {
      const resp = page.waitForResponse((r) => r.url().includes(`/api/v1/reports/catalog/${pick.code}/export`));
      const [download] = await Promise.all([page.waitForEvent('download'), control(main(page), EXPORT).click()]);
      const res = await resp;
      expect(res.status()).toBe(200);
      expect(res.headers()['content-length'], 'streamed: no Content-Length (chunked)').toBeUndefined();
      expect(download.suggestedFilename()).toMatch(/\.csv$/i);
      const bytes = readFileSync((await download.path())!);
      expect([...bytes.subarray(0, 3)], 'UTF-8 BOM').toEqual([0xef, 0xbb, 0xbf]);
      const header = bytes.toString('utf8').slice(1).split('\r\n')[0];
      expect(header, 'the header is the server column labels').toBe(run.columns.map((c) => (/[",]/.test(c.label) ? `"${c.label.replace(/"/g, '""')}"` : c.label)).join(','));
    } else {
      test.info().annotations.push({ type: 'not-demonstrable', description: `RPT-23-AC1: ${pick.code} has ${run.total} rows (above queue_rows 10000: 422 export_queue_required, K316) or no export right; owed live RV.` });
    }
    await net.check(`Export ${pick.code}`);

    // ---- Print view ----
    await control(main(page), /^Print view$/).click();
    await expect(page).toHaveURL(new RegExp(`/reports/catalog/${esc(pick.code)}/print`));
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(pick.title);
    expect(await main(page).locator('tbody tr').count(), 'never past the print cap').toBeLessThanOrEqual(1000);
    if (run.total > 1000) await expect(main(page)).toContainText(/first 1,?000 (of [\d,]+ )?rows; export CSV for all/i);
    await expect(main(page)).not.toContainText(/\bPDF\b/);
    await net.check(`Print view ${pick.code}`);

    // ---- Report builder: Assets, columns incl. a cost column, a Status filter, run (API truth) ----
    await menuTo(page, 'Report builder', '/reports/builder');
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Report builder');
    const bf = builderForm(page);
    await chooseIn(bf, /^Dataset/, 'Assets');
    for (const c of ['Asset', 'Name', 'Site', 'Purchase cost (USD)']) await checkbox(bf, c).check();
    await chooseIn(bf, /^Column/, 'Status');
    await chooseIn(bf, /^Operator/, 'eq');
    await filterValue(bf, 'in_service');
    const add = bf.getByRole('button', { name: /^Add filter$/ });
    if (await add.count()) await add.first().click();
    const spec = { dataset: 'ds_assets', columns: ['asset_number', 'name', 'site', 'purchase_cost'], filters: [{ column: 'status', op: 'eq', value: 'in_service' }], sort: [], aggregates: [] };
    const posted = page.waitForRequest((r) => r.url().includes('/api/v1/reports/builder/run') && r.method() === 'POST');
    await control(page.getByRole('main'), /^Run report$/).click();
    const body = (await posted).postDataJSON() as Record<string, unknown>;
    expect(Object.keys(body).filter((k) => !['dataset', 'columns', 'filters', 'sort', 'groupBy', 'aggregates', 'chart', 'limit'].includes(k)), 'codes only, no SQL').toEqual([]);
    const truth = await apiWrite<Run>(page, 'POST', '/api/v1/reports/builder/run', spec);
    expect(truth.status, JSON.stringify(truth.body)).toBe(200);
    await expect(main(page).locator('thead th')).toHaveText(truth.body.columns.map((c) => c.label));
    if (truth.body.rows.length) await expect(main(page).locator('tbody tr').first()).toContainText(String(truth.body.rows[0]['asset_number']));
    await net.check('Builder (run)');

    // ---- Save report (persisted) ----
    const name = `E2E R3 assets ${stamp}`;
    await control(main(page), /^Save report$/).click();
    const sd = await dialogOr(page, bf);
    await fillIn(sd, /^Name/, name);
    await sd.getByRole('button', { name: /^Save report$/ }).last().click();
    await expect.poll(async () => items<Saved>((await apiJson<Saved[]>(page, 'GET', '/api/v1/reports/saved')).body).find((s) => s.name === name)?.state,
      { message: 'saved report persisted (API)' }).toBe('active');
    created.saved = items<Saved>((await apiJson<Saved[]>(page, 'GET', '/api/v1/reports/saved')).body).find((s) => s.name === name)!;
    await net.check('Builder (saved)');

    // ---- Saved reports > Share with Technician and Planner/Scheduler (persisted) ----
    await menuTo(page, 'Saved reports', '/reports/saved');
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Saved reports');
    await openTab(page, 'Mine');
    const row = main(page).getByRole('row').filter({ hasText: name }).first();
    await control(row, /^Share$/).click();
    const sf = await dialogOr(page, shareForm(page));
    await expect(shareForm(page)).toBeVisible();
    await expect(shareForm(page), 'sharing never widens').toContainText(/own access|only what/i);
    await checkbox(sf, 'Technician').check();
    await checkbox(sf, 'Planner/Scheduler').check();
    await sf.getByRole('button', { name: /^(Save sharing|Share)$/ }).last().click();
    await expect.poll(async () => (await apiJson<Saved>(page, 'GET', `/api/v1/reports/saved/${created.saved!.id}`)).body.shares.map((s) => s.roleName).sort(),
      { message: 'audience persisted (API)' }).toEqual(['Planner/Scheduler', 'Technician']);
    await net.check('Saved reports (shared)');

    // ---- the viewer's access: the Planner at one site (rows never widen; cost per the server, K322) ----
    const pat = await invitedPerson(page, browser, 'Planner/Scheduler', stamp, 'Pat Planner', [site.id]);
    const p = await asPerson(browser, pat);
    try {
      // Developer, Gate 4 full regression (disclosed edit): the viewer follows the header's Site, which defaults to the first site the
      // person can pick; after the Run 5 specs that is an "E2E Run 5 Site ..." with none of this report's rows, so the planner picks the
      // report's site first (the API check below is site-free and expects rows of that site only)
      const siteSel = p.page.getByRole('banner').getByLabel(/^Site$/);
      if (await siteSel.count()) await selectByText(siteSel, new RegExp(esc(site.name)));
      const np = watch(p.page);
      const theirs = await apiJson<Run>(p.page, 'GET', `/api/v1/reports/saved/${created.saved!.id}/run`);
      expect(theirs.status, JSON.stringify(theirs.body)).toBe(200);
      // K322: every A11-capable baseline role holds view_costs (the Planner too), so the cost column follows the SERVER's decision for this
      // viewer; the no-cost viewer is proven in R3SavedReportTests RPT02_AC5 (custom role). The screen must equal the server's columns.
      const viewerSeesCost = theirs.body.columns.some((c) => c.key === 'purchase_cost');
      expect(theirs.body.rows.every((r) => r['site'] === site.name || r['site'] == null), 'RPT-02-AC5: own-site rows only (API)').toBe(true);
      await p.page.goto('/reports/saved');
      await openTab(p.page, 'Shared with me');
      const shared = main(p.page).getByRole('row').filter({ hasText: name }).first();
      await expect(shared).toBeVisible();
      await control(shared, /^(Run|Open)$/).click();
      await expect(main(p.page).locator('thead th')).toHaveText(theirs.body.columns.map((c) => c.label));
      if (!viewerSeesCost) await expect(main(p.page).locator('thead')).not.toContainText('Purchase cost');
      for (const cell of await main(p.page).locator('tbody tr td:nth-child(3)').allTextContents()) expect(cell.trim(), 'own site on screen').toBe(site.name);
      await np.check('Planner: the shared report (viewer access)');
    } finally {
      await p.ctx.close();
    }
    const tech = await as(browser, TECH);
    try {
      const nt = watch(tech.page);
      nt.allow('GET', SAVED_RUN, [403]);
      await tech.page.goto('/reports/saved');
      await openTab(tech.page, 'Shared with me');
      await expect(main(tech.page).getByRole('row').filter({ hasText: name }).first(), 'Toni Tech: the shared report is listed').toBeVisible();
      const tr = await apiJson<Run>(tech.page, 'GET', `/api/v1/reports/saved/${created.saved!.id}/run`);
      if (tr.status === 200) {
        expect(tr.body.columns.map((c) => c.key), 'the Technician: no cost column').not.toContain('purchase_cost');
      } else {
        expect(tr.status, 'K315: the baseline Technician lacks the A11 catalog verb').toBe(403);
        test.info().annotations.push({ type: 'known-gap', description: 'Kickoff: "a Technician sees the shared report without cost columns"; built K315/K318: a baseline Technician run is 403 (A11). Never-widens shown with the one-site Planner; Orchestrator ruling owed.' });
      }
      await nt.check('Technician: Shared with me');
    } finally {
      await tech.ctx.close();
    }

    // ---- Dashboards: personal copy of the Home default, edit (persisted) ----
    await menuTo(page, 'Dashboards', '/reports/dashboards');
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Dashboards');
    await openTab(page, 'Role defaults');
    const defRow = main(page).getByRole('row').filter({ hasText: home.body.name }).first();
    await control(defRow, /^(Make a copy|Copy|Make my copy)$/).click();
    let copy: DashItem | undefined;
    await expect.poll(async () => {
      copy = items<DashItem>((await apiJson<DashItem[]>(page, 'GET', '/api/v1/reports/dashboards')).body).find((d) => d.mine && d.kind === 'personal_copy' && d.state === 'active');
      return !!copy;
    }, { message: 'personal copy persisted (API)' }).toBe(true);
    if (!/\/edit$/.test(page.url())) await page.goto(`/reports/dashboards/${copy!.id}/edit`);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Edit dashboard');
    const ef = dashEditForm(page);
    const copyName = `E2E R3 copy ${stamp}`;
    await fillIn(ef, /^Dashboard name/, copyName);
    const before = (await apiJson<Dash>(page, 'GET', `/api/v1/reports/dashboards/${copy!.id}`)).body.tiles.length;
    const remove = ef.getByRole('button', { name: /^Remove( tile)?/ });
    if (await remove.count()) await remove.first().click();
    await ef.getByRole('button', { name: /^Save dashboard$/ }).click();
    await expect.poll(async () => {
      const d = (await apiJson<Dash>(page, 'GET', `/api/v1/reports/dashboards/${copy!.id}`)).body;
      return [d.name, d.tiles.length];
    }, { message: 'copy edited (API)' }).toEqual([copyName, before - 1]);
    await net.check('Dashboards (personal copy edited)');

    // ---- New dashboard (persisted) and share with Supervisor/Approver (persisted) ----
    await menuTo(page, 'Dashboards', '/reports/dashboards');
    await control(main(page), /^New dashboard$/).click();
    await expect(dashEditForm(page)).toBeVisible();
    const customName = `E2E R3 weekly ${stamp}`;
    await fillIn(dashEditForm(page), /^Dashboard name/, customName);
    await checkbox(dashEditForm(page), 'Overdue work orders').check();
    await dashEditForm(page).getByRole('button', { name: /^Save dashboard$/ }).click();
    await expect.poll(async () => {
      const d = items<DashItem>((await apiJson<DashItem[]>(page, 'GET', '/api/v1/reports/dashboards')).body).find((x) => x.name === customName && x.state === 'active');
      created.custom = d?.id;
      return d?.kind;
    }, { message: 'custom dashboard persisted (API)' }).toBe('custom');
    const sup = await roleId(page, 'Supervisor/Approver');
    if (!/\/edit$/.test(page.url())) await page.goto(`/reports/dashboards/${created.custom}/edit`);
    await control(main(page), /^Share( dashboard)?$/).click();
    const dsf = await dialogOr(page, dashShareForm(page));
    await expect(dashShareForm(page)).toBeVisible();
    await checkbox(dsf, 'Supervisor/Approver').check();
    await dsf.getByRole('button', { name: /^(Save sharing|Share)$/ }).last().click();
    await expect.poll(async () => (await apiJson<Dash>(page, 'GET', `/api/v1/reports/dashboards/${created.custom}`)).body.audience.roles.map((r) => r.roleId),
      { message: 'audience persisted (API)' }).toEqual([sup]);
    await page.goto(`/reports/dashboards/${created.custom}`);
    await expect(main(page)).toContainText(customName);
    await expect(tileBox(page, 'Overdue work orders')).toBeVisible();
    await net.check('Dashboards (custom, shared)');

    // ---- Operations overview (API truth) ----
    await page.goto('/reports/operations');
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Operations overview');
    await expect(page).toHaveTitle('Operations overview - Wrenchwell');
    const ops = (await apiJson<{ scopeLabel: string; tiles: Tile[] }>(page, 'GET', '/api/v1/reports/operations')).body;
    await expect(main(page)).toContainText(ops.scopeLabel);
    for (const t of ops.tiles.slice(0, 3)) {
      const box = tileBox(page, t.title);
      await expect(box, t.title).toBeVisible();
      if (t.notice) await expect(box).toContainText(t.notice);
      else if (typeof t.value === 'number') await expect(box).toContainText(fmt(t.value));
    }
    await net.check('Operations overview');

    // ---- KPI alerts: a rule with a user recipient (persisted) ----
    await page.goto('/reports/alerts');
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('KPI alerts');
    await control(main(page), /^New alert rule$/).click();
    const af = await dialogOr(page, alertForm(page));
    await expect(alertForm(page)).toBeVisible();
    const alertName = `E2E R3 alert ${stamp}`;
    await fillIn(af, /^(Name|Rule name)/, alertName);
    await chooseIn(af, /^KPI/, 'Overdue work orders');
    await chooseIn(af, /^Site/, site.name);
    await chooseIn(af, /^Condition/, 'above');
    await fillIn(af, /^Threshold/, '1000');
    const who = af.getByLabel(/^Who is told/).locator('visible=true').first();
    if ((await who.count()) && (await who.evaluate((e) => e.tagName)) === 'SELECT') await who.selectOption({ label: ADMIN.name });
    else await checkbox(af, ADMIN.name).check();
    await fillIfShown(af, /^Cooldown/, '24');
    await af.getByRole('button', { name: /^Save rule$/ }).last().click();
    await expect.poll(async () => {
      const a = items<Alert>((await apiJson<Alert[]>(page, 'GET', '/api/v1/reports/alerts')).body).find((x) => x.name === alertName);
      created.alert = a?.id;
      return a?.recipients.map((r) => r.userId);
    }, { message: 'alert rule persisted with the user recipient (API)' }).toEqual([adminId]);
    await expect(main(page).getByRole('row').filter({ hasText: 'Overdue work orders' }).filter({ hasText: site.name }).first()).toBeVisible();
    await net.check('KPI alerts (rule saved)');

    // ---- Imports and exports (API truth) ----
    await menuTo(page, 'Imports and exports', '/reports/imports-exports');
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Imports and exports');
    const ie = (await apiJson<ImpExp>(page, 'GET', '/api/v1/reports/imports-exports')).body;
    const imp = ie.imports.find((x) => x.limit !== null)!;
    await openTab(page, 'Imports');
    const impRow = main(page).getByRole('row').filter({ hasText: imp.title }).first();
    await expect(impRow).toBeVisible();
    await expect(impRow, 'the limit in force').toContainText(fmt(imp.limit!));
    await openTab(page, 'Exports');
    await expect(main(page).getByRole('row').filter({ hasText: ie.exports[0].title }).first()).toBeVisible();
    await net.check('Imports and exports');
  } finally {
    // ---- teardown: retire only ----
    if (created.alert) {
      const a = (await apiJson<Alert>(page, 'GET', `/api/v1/reports/alerts/${created.alert}`)).body;
      await apiWrite(page, 'POST', `/api/v1/reports/alerts/${created.alert}/retire`, { reason: `E2E Run 6 R3 tidy up ${stamp}`, rowVersion: a.rowVersion }, opId());
    }
    if (created.saved) {
      const s = (await apiJson<Saved>(page, 'GET', `/api/v1/reports/saved/${created.saved.id}`)).body;
      await apiWrite(page, 'POST', `/api/v1/reports/saved/${created.saved.id}/retire`, { reason: `E2E Run 6 R3 tidy up ${stamp}`, rowVersion: s.rowVersion }, opId());
    }
    await tidyDashboards(page);
  }
});

// ================================================================================================ 2. negative (not in the RV watch-run)

test('negative RPT-02-AC2 the builder refuses an unknown column (422 shown, nothing saved) and the API refuses SQL text', async ({ page }) => {
  test.setTimeout(300_000);
  const net = watch(page);
  net.allow('POST', BUILDER_BAD, [422]);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const savedBefore = items<Saved>((await apiJson<Saved[]>(page, 'GET', '/api/v1/reports/saved')).body).length;

  const sql = await apiWrite<{ code: string }>(page, 'POST', '/api/v1/reports/builder/run', { dataset: 'ds_assets', columns: ['asset_number'], sql: 'select * from app.app_user' });
  expect([sql.status, sql.body.code], 'a property outside the grammar').toEqual([422, 'spec_invalid']);
  const bad = await apiWrite<{ code: string }>(page, 'POST', '/api/v1/reports/builder/run', { dataset: 'ds_assets', columns: ['status; drop table x'] });
  expect([bad.status, bad.body.code], 'an unknown column').toEqual([422, 'column_unknown']);

  // a tampering client: the UI offers only server codes, so the request is rewritten in flight
  await page.route('**/api/v1/reports/builder/run', async (route) => {
    const b = route.request().postDataJSON() as { columns: string[] };
    await route.continue({ postData: JSON.stringify({ ...b, columns: [...b.columns, 'status; drop table x'] }) });
  });
  await page.goto('/reports/builder');
  const bf = builderForm(page);
  await chooseIn(bf, /^Dataset/, 'Assets');
  await checkbox(bf, 'Asset').check();
  await control(page.getByRole('main'), /^Run report$/).click();
  await expect(main(page).getByText(/is not a column of ds_assets/).first(), 'the server message is shown').toBeVisible();
  await expect(main(page).locator('tbody tr'), 'no partial result').toHaveCount(0);
  expect(items<Saved>((await apiJson<Saved[]>(page, 'GET', '/api/v1/reports/saved')).body).length, 'nothing saved (API)').toBe(savedBefore);
  await page.unroute('**/api/v1/reports/builder/run');
  await net.check('Builder (unknown column refused)');
});

// ================================================================================================ 3. a Requester without reports.view

test('RPT-19-AC2 a Requester without reports.view sees the old Home and causes no reports request', async ({ page, browser }) => {
  test.setTimeout(300_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const rey = await requester(page, browser, stamp);
  const r = await asPerson(browser, rey);
  try {
    const net = watch(r.page);
    const reportsCalls: string[] = [];
    r.page.on('request', (q) => { if (new URL(q.url()).pathname.startsWith('/api/v1/reports')) reportsCalls.push(q.url()); });
    await r.page.goto('/');
    await expect(r.page).toHaveTitle('Home - Wrenchwell');
    await expect(r.page.getByRole('heading', { level: 1 })).toHaveText('Acme Facilities');
    await expect(main(r.page)).toContainText(`Signed in as ${rey.name}.`);
    await expect(main(r.page).getByRole('link', { name: /My account/ }).first()).toBeVisible();
    await expect(main(r.page)).not.toContainText(/role dashboard/i);
    expect(reportsCalls, 'no reports request (no 403 in the counter)').toEqual([]);
    await net.check('Requester Home');
  } finally {
    await r.ctx.close();
  }
});

// ================================================================================================ 4. @phone (320 px)

test('@phone RPT-19-AC9 RPT-22 RPT-01 at 320 px: the Home dashboard, a custom dashboard and the report viewer without sideways scroll', async ({ browser }) => {
  test.setTimeout(300_000);
  const admin = await as(browser, ADMIN, 320);
  let id: string | undefined;
  try {
    const net = watch(admin.page);
    await admin.page.goto('/');
    const home = (await apiJson<Dash>(admin.page, 'GET', '/api/v1/reports/dashboards/home')).body;
    await expect(main(admin.page)).toContainText(home.name);
    await admin.page.waitForLoadState('networkidle');
    await fitsWidth(admin.page, 'Home dashboard at 320 px');
    await net.check('Home (phone)');

    const made = await apiWrite<Dash>(admin.page, 'POST', '/api/v1/reports/dashboards',
      { name: `E2E R3 phone ${stamp}`, tiles: [{ kind: 'kpi', ref: 'wo.overdue_count' }, { kind: 'kpi', ref: 'wo.backlog_open' }, { kind: 'report', ref: 'RW-WO-01' }] }, opId());
    expect(made.status, JSON.stringify(made.body)).toBe(201);
    id = made.body.id;
    await admin.page.goto(`/reports/dashboards/${id}`);
    await expect(main(admin.page)).toContainText(`E2E R3 phone ${stamp}`);
    await admin.page.waitForLoadState('networkidle');
    await fitsWidth(admin.page, 'Custom dashboard at 320 px');
    await net.check('Custom dashboard (phone)');

    await admin.page.goto('/reports/catalog/RW-WO-01');
    await expect(admin.page.getByRole('heading', { level: 1 })).toBeVisible();
    await admin.page.waitForLoadState('networkidle');
    await fitsWidth(admin.page, 'Report viewer at 320 px');
    await net.check('Report viewer (phone)');
  } finally {
    if (id) {
      const d = (await apiJson<Dash>(admin.page, 'GET', `/api/v1/reports/dashboards/${id}`)).body;
      await apiWrite(admin.page, 'POST', `/api/v1/reports/dashboards/${id}/retire`, { reason: `E2E Run 6 R3 tidy up ${stamp}`, rowVersion: d.rowVersion }, opId());
    }
    await admin.ctx.close();
  }
});
