import { Locator, Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { apiJson } from './support-r2a';
import { fitsWidth, items } from './support-r2b';
import { as } from './support-r4b';
import { ADMIN, TECH, apiWrite, asPerson, esc, invitedPerson, main, opId, sidebar, watch } from './support-run5a';
import { chooseIn, control, dialogOr, fillIfShown, fillIn } from './support-run5c';

// Run 6 round R2b (reporting: RPT-27 budgets, RPT-18 data-quality dashboard, RPT-15 compliance reports, RPT-08-AC6 excluded counts on the
// KPI cards, CO-R6-5 calibration list order and form hint, the PM compliance percentage) on the live stack, seeded organization acme. Written
// by QA BEFORE the frontend exists, against r2_contract.md, register K299-K306, the BUILT routes and DTOs (Api/Endpoints/ReportingEndpointsR2.cs,
// Modules.Reporting.Contracts/ReportingR2Contracts.cs; the built shape wins), the entries and the mockups scr-rpt-budgets / -dq / -compliance.
// People: Avery Admin (Administrator: reports.administer + work_orders.view_costs) sets budgets; an invited Supervisor (reports.view, create,
// export + work_orders.view_costs, NO reports.administer) must not see budgets (K304); Toni Tech (Technician) sees no Reports items. Data is
// set up through the product API, never SQL; all data synthetic. Every page counts failed requests (response >= 400, requestfailed) and
// attaches the count; deliberate refusals are allow-listed by name:
//   BUDGET_BAD = POST /reports/budgets 422 (budget_amount_invalid: the negative spec only)
//   1. chained happy path (RV watch-run): Reports > KPI library -> Budgets -> Add budget (rpt-budget-form: site, labor, a run-unique month,
//      amount) -> API: persisted -> the month's budget against actual shows the budget and the SERVER's variance (API truth -> screen) ->
//      Reports > Data quality: Live counts by kind (API truth), the three "Not set up" WOM-46 tiles -> Reports > Compliance: the list, "Not set
//      up" sources without a figure, open a report with rows, the site filter re-asks with siteId (API truth) -> KPI library: a card's excluded
//      line (API truth; recorded not-demonstrable when no KPI carries one, never faked).
//   2. calibration (CO-R6-5): the list keeps the server's order (API truth, first rows), the "more than 2000 rows" notice iff X-Truncated,
//      the record form's Next due hint; PM compliance: the live percentage (API truth) and the link to the compliance report.
//   3. K304: the Supervisor with view_costs but without reports.administer: no Budgets link, /reports/budgets shows no figures and causes no
//      failed request; the API refuses budgets (403).
//   4. negative (not in the RV watch-run): a negative amount on rpt-budget-form is refused at the field and nothing is stored.
//   5. @phone 320 px: the data-quality dashboard and a compliance report (the report viewer) without sideways scroll.
// Selector assumptions (the builder must honour them; listed in the QA report): menu links "Data quality" and "Compliance" in the Reports
// group; h1 "Budgets", "Data quality", "Compliance reports", a report's title; KPI library link to /reports/budgets (named "Budgets" or
// "Open budgets"); "Add budget" (or "Set budget") opens form data-ww-form="rpt-budget-form" with "Site", "Category", "Period start" / "Month",
// "Budget amount (USD)", "Note", submit "Save budget"; the budgets filter form (role="search") has "Site" and "Month" / "Period"; the
// vs-actual table has a row per category whose cell reads the server label (Labor, Parts, Other, Total); the compliance list links each
// available report by its title; the viewer filter form (role="search") has "Site"; the calibration notice names "more than 2000 rows";
// the record form's Next due field carries the hint; the PM compliance page links to /reports/compliance/cmp_pm.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const BUDGET_BAD = /^\/api\/v1\/reports\/budgets$/;
const WOM46 = /Not set up/;
const NEXT_DUE_HINT = 'Leave empty when the calibration fails; the server decides from the points';

type Site = { id: string; name: string };
type Budget = { id: string; siteId: string; periodStart: string; category: string; amountUsd: number; retiredAt: string | null; rowVersion: number };
type VsRow = { category: string; label: string; budgetUsd: number | null; actualUsd: number | null; varianceUsd: number | null; note: string | null };
type VsActual = { siteId: string; notSetUp: boolean; rows: VsRow[] };
type Dq = { live: boolean; byKind: { kind: string; label: string; open: number }[]; notSetUp: { key: string; title: string; label: string }[]; emptyText: string | null };
type CmpItem = { code: string; title: string; available: boolean; reason: string | null };
type Run = { title: string; columns: { key: string; label: string }[]; rows: Record<string, unknown>[]; total: number; truncated: boolean; emptyText: string | null };
type KpiItem = { code: string; name: string; latest: { excludedText?: string | null } | null };
type CalRow = { assetTag: string; assetName: string };

/** A run-unique month (first day): 2031-01 plus one month per hour elapsed since 2026-11-01, wrapping after 40 years. */
function runMonth(): string {
  const hours = Math.floor((Date.now() - Date.UTC(2026, 10, 1)) / 3_600_000) % 480;
  return `${2031 + Math.floor(hours / 12)}-${String((hours % 12) + 1).padStart(2, '0')}-01`;
}

/** A money figure as a screen prints it (optional sign, $ and thousands comma; two decimals). */
function money(n: number): RegExp {
  const [i, d] = Math.abs(n).toFixed(2).split('.');
  const int = i.replace(/\B(?=(\d{3})+(?!\d))/g, ',?');
  return new RegExp(`(?<![\\d.,])${n < 0 ? '[-\\u2212]' : '\\+?'}\\$?${int}\\.${d}(?!\\d)`);
}

async function sites(page: Page): Promise<Site[]> {
  const r = await apiJson<unknown>(page, 'GET', '/api/v1/sites');
  expect(r.status).toBe(200);
  return items<Site>(r.body);
}

async function budgets(page: Page, siteId: string, month: string): Promise<Budget[]> {
  const r = await apiJson<Budget[]>(page, 'GET', `/api/v1/reports/budgets?siteId=${siteId}&from=${month}&to=${month}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return items<Budget>(r.body).filter((b) => !b.retiredAt && b.periodStart === month);
}

async function vsActual(page: Page, siteId: string, month: string): Promise<VsActual> {
  const r = await apiJson<VsActual>(page, 'GET', `/api/v1/reports/budgets/vs-actual?siteId=${siteId}&month=${month}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

/** Retires an earlier run's live budget of the same key (one live row per site, month and category). */
async function noLiveBudget(admin: Page, siteId: string, month: string): Promise<void> {
  for (const b of await budgets(admin, siteId, month)) {
    const r = await apiWrite(admin, 'POST', `/api/v1/reports/budgets/${b.id}/retire`, { reason: `E2E Run 6 R2 tidy up ${stamp}`, rowVersion: b.rowVersion }, opId());
    expect(r.status, JSON.stringify(r.body)).toBe(200);
  }
}

async function openReportsGroup(page: Page): Promise<void> {
  const group = sidebar(page).getByRole('button', { name: 'Reports', exact: true });
  await expect(group, 'the Reports menu group').toBeVisible();
  if ((await group.getAttribute('aria-expanded')) === 'false') await group.click();
  await expect(group).toHaveAttribute('aria-expanded', 'true');
}

const budgetForm = (page: Page) => page.locator('form[data-ww-form="rpt-budget-form"]');
const filters = (page: Page) => main(page).locator('form[role="search"]').first();
/** The vs-actual line whose category cell reads the label. */
const lineOf = (page: Page, label: string) => main(page).getByRole('row').filter({ has: page.getByRole('cell', { name: label, exact: true }) }).first();

/** Sets a month in a filter or form: a select (option text holding YYYY-MM), a month input or a date input. */
async function setMonth(scope: Locator, label: RegExp, month: string): Promise<void> {
  const f = scope.getByLabel(label).locator('visible=true').first();
  await expect(f, `the field ${label}`).toBeVisible();
  const tag = await f.evaluate((e) => `${e.tagName}:${(e as HTMLInputElement).type ?? ''}`);
  if (tag.startsWith('SELECT')) await chooseIn(scope, label, month.slice(0, 7));
  else await f.fill(tag.endsWith(':month') ? month.slice(0, 7) : month);
}

async function fieldError(scope: Locator, label: RegExp): Promise<string> {
  const f = scope.getByLabel(label).locator('visible=true').first();
  return f.evaluate((el) => {
    const ids = (el.getAttribute('aria-describedby') ?? '').split(/\s+/).filter(Boolean);
    const own = ids.map((id) => document.getElementById(id)?.textContent ?? '').join(' ');
    const box = el.closest('.ww-field, fieldset, [role="group"]');
    return `${own} ${[...(box?.querySelectorAll('.ww-error, [role="alert"]') ?? [])].map((e) => e.textContent ?? '').join(' ')}`.replace(/\s+/g, ' ').trim();
  });
}

// ================================================================================================ 1. chained happy path

test('RPT-27-AC1 RPT-27-AC2 RPT-18-AC1 RPT-18-AC3 RPT-15-AC8 RPT-15-AC9 RPT-08-AC6 chain: KPI library -> Budgets -> add a budget -> budget against actual (server variance) -> Data quality (live counts, Not set up tiles) -> Compliance (list, a report, site filter) -> KPI card excluded line', async ({ page }) => {
  test.setTimeout(900_000);
  const net = watch(page);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const site = (await sites(page))[0];
  const month = runMonth();
  const amount = 1000 + (Math.floor(Date.now() / 60_000) % 500) + 0.25;
  await noLiveBudget(page, site.id, month);

  // ---- Reports > KPI library -> Budgets ----
  await page.goto('/');
  await openReportsGroup(page);
  await sidebar(page).getByRole('link', { name: 'KPI library', exact: true }).click();
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('KPI library');
  await main(page).locator('a[href$="/reports/budgets"]').locator('visible=true').first().click();
  await expect(page).toHaveURL(/\/reports\/budgets$/);
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Budgets');
  await expect(page).toHaveTitle('Budgets - Wrenchwell');
  await net.check('Budgets');

  // ---- Add budget through the form ----
  await control(main(page), /^(Add budget|Set budget)$/).click();
  const bf = await dialogOr(page, budgetForm(page));
  await expect(budgetForm(page), 'rpt-budget-form').toBeVisible();
  await chooseIn(bf, /^Site/, site.name);
  await chooseIn(bf, /^Category/, 'Labor');
  await setMonth(bf, /^(Period start|Month)/, month);
  await fillIn(bf, /^Budget amount/, amount.toFixed(2));
  await fillIfShown(bf, /^Note/, `E2E Run 6 R2 ${stamp}`);
  await control(bf, /^Save budget$/).click();
  await expect.poll(async () => (await budgets(page, site.id, month)).find((b) => b.category === 'labor')?.amountUsd, { message: 'budget persisted (API)' }).toBe(amount);
  await net.check('Budgets (saved)');

  // ---- budget against actual for that month: API truth -> screen ----
  await chooseIn(filters(page), /^Site/, site.name);
  await setMonth(filters(page), /^(Month|Period)/, month);
  const vs = await vsActual(page, site.id, month);
  const labor = vs.rows.find((r) => r.category === 'labor')!;
  expect(labor.budgetUsd, 'API: the labor budget').toBe(amount);
  const laborRow = lineOf(page, labor.label);
  await expect(laborRow, 'the Labor line').toBeVisible();
  await expect(laborRow).toContainText(money(amount));
  await expect(laborRow, 'the SERVER variance (actual minus budget)').toContainText(money(labor.varianceUsd!));
  const other = vs.rows.find((r) => r.category === 'other')!;
  if (other.note) await expect(lineOf(page, other.label)).toContainText(other.note);
  await expect(main(page)).not.toContainText(/budget minus actual/i);
  await net.check('Budgets (budget against actual)');

  // ---- Reports > Data quality ----
  await openReportsGroup(page);
  await sidebar(page).locator('a[href="/reports/data-quality"]').click(); // by href: the Assets group may carry a same-named item
  await expect(page).toHaveURL(/\/reports\/data-quality$/);
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Data quality');
  const dq = (await apiJson<Dq>(page, 'GET', '/api/v1/reports/data-quality')).body;
  expect(dq.live, 'API: live counts').toBe(true);
  await expect(main(page).getByText(/\bLive\b/).first()).toBeVisible();
  const kind = dq.byKind.find((k) => k.open > 0);
  if (kind) {
    await expect(main(page).getByRole('row').filter({ hasText: kind.label }).first(), `the ${kind.label} row`).toContainText(new RegExp(`(?<![\\d.])${kind.open}(?![\\d.])`));
  } else {
    await expect(main(page)).toContainText(dq.emptyText ?? 'No open data-quality items');
  }
  expect(dq.notSetUp.length, 'API: the three WOM-46 tiles').toBe(3);
  for (const t of dq.notSetUp) {
    const tile = main(page).locator('section, .ww-card, .ww-kpi, li, article').filter({ hasText: t.title }).last();
    await expect(tile, t.title).toContainText(t.label);
    await expect(tile).toContainText(WOM46);
  }
  await net.check('Data quality');

  // ---- Reports > Compliance: list, a report, the site filter ----
  await openReportsGroup(page);
  await sidebar(page).locator('a[href="/reports/compliance"]').click(); // by href: Scheduling has its own "Compliance" item (PM compliance)
  await expect(page).toHaveURL(/\/reports\/compliance$/);
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Compliance reports');
  const list = (await apiJson<CmpItem[]>(page, 'GET', '/api/v1/reports/compliance')).body;
  for (const off of list.filter((x) => !x.available)) {
    await expect(main(page).getByText(off.title).first(), off.title).toBeVisible();
    await expect(main(page).locator(`a[href$="/reports/compliance/${off.code}"]`), `${off.code} is not a run link`).toHaveCount(0);
  }
  const pick = list.find((x) => x.code === 'cmp_calibration' && x.available) ?? list.find((x) => x.available)!;
  await main(page).getByRole('link', { name: pick.title }).first().click();
  await expect(page).toHaveURL(new RegExp(`/reports/compliance/${esc(pick.code)}$`));
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(pick.title);
  const run = (await apiJson<Run>(page, 'GET', `/api/v1/reports/compliance/${pick.code}`)).body;
  await expect(main(page).locator('thead th')).toHaveText(run.columns.map((c) => c.label));
  if (run.rows.length) {
    const first = String(run.rows[0][run.columns[0].key] ?? '');
    if (first) await expect(main(page).locator('tbody tr').first(), 'the first row is the server first row').toContainText(first);
  } else {
    await expect(main(page)).toContainText(run.emptyText ?? 'Nothing');
  }
  await expect(main(page).getByText(/\bLive\b/).first()).toBeVisible();
  const asked = page.waitForRequest((r) => r.url().includes(`/api/v1/reports/compliance/${pick.code}`) && r.url().includes(`siteId=${site.id}`));
  await chooseIn(filters(page), /^Site/, site.name);
  await asked;
  const scoped = (await apiJson<Run>(page, 'GET', `/api/v1/reports/compliance/${pick.code}?siteId=${site.id}`)).body;
  if (scoped.rows.length) {
    const first = String(scoped.rows[0][scoped.columns[0].key] ?? '');
    if (first) await expect(main(page).locator('tbody tr').first(), 'the site-scoped first row (API truth)').toContainText(first);
    if (scoped.rows.length <= 25) await expect(main(page).locator('tbody tr'), 'the site-scoped row count (API truth)').toHaveCount(scoped.rows.length);
  } else {
    await expect(main(page)).toContainText(scoped.emptyText ?? 'Nothing');
  }
  await net.check(`Compliance report ${pick.code}`);

  // ---- KPI library: a card's excluded line (API truth) ----
  await page.goto('/reports/kpi');
  const kpis = (await apiJson<KpiItem[]>(page, 'GET', '/api/v1/reports/kpis')).body;
  const withExcluded = kpis.find((k) => k.latest?.excludedText);
  if (withExcluded) {
    await expect(main(page).getByRole('row').filter({ hasText: withExcluded.name }).first()).toContainText(withExcluded.latest!.excludedText!);
  } else {
    test.info().annotations.push({ type: 'not-demonstrable', description: 'RPT-08-AC6: no KPI latest value carries excludedText on this database (needs a snapshot with excluded records); owed live RV.' });
  }
  await net.check('KPI library (excluded line)');
});

// ================================================================================================ 2. calibration and PM compliance

test('CO-R6-5 RPT-15-AC1 the calibration list keeps the server order with the cap notice, the record form shows the Next due hint, PM compliance shows the live percentage with a link to the report', async ({ page }) => {
  test.setTimeout(300_000);
  const net = watch(page);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);

  const res = await page.request.get('/api/v1/inventory/calibration');
  expect(res.status()).toBe(200);
  const rows = items<CalRow>(await res.json());
  const truncated = (res.headers()['x-truncated'] ?? '').toLowerCase() === 'true';
  await page.goto('/parts/calibration');
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Calibration');
  if (rows.length) {
    const n = Math.min(rows.length, 8);
    await expect(main(page).locator('tbody tr').first()).toBeVisible();
    const shown = await main(page).locator('tbody tr').evaluateAll((trs, k) => trs.slice(0, k).map((tr) => (tr.querySelector('td')?.textContent ?? '').replace(/\s+/g, ' ').trim()), n);
    expect(shown.map((s, i) => s.includes(rows[i].assetTag)), 'the server order, no client re-sort').toEqual(Array(n).fill(true));
  } else {
    test.info().annotations.push({ type: 'not-demonstrable', description: 'CO-R6-5 order: no measuring instrument on this database; owed live RV.' });
  }
  if (truncated) await expect(main(page).getByText(/more than 2,?000 rows/i).first()).toBeVisible();
  else await expect(main(page).getByText(/more than 2,?000 rows/i)).toHaveCount(0);
  await net.check('Calibration list');

  await page.goto('/parts/calibration/new');
  const due = main(page).getByLabel(/^Next due/).first();
  await expect(due).toBeVisible();
  const hint = await due.evaluate((el) => {
    const ids = (el.getAttribute('aria-describedby') ?? '').split(/\s+/).filter(Boolean);
    return `${ids.map((id) => document.getElementById(id)?.textContent ?? '').join(' ')} ${el.closest('.ww-field')?.textContent ?? ''}`.replace(/\s+/g, ' ');
  });
  expect(hint).toContain(NEXT_DUE_HINT);
  await net.check('Calibration record (new)');

  const live = await apiJson<{ value?: number; versionNo: number }>(page, 'GET', '/api/v1/reports/kpis/pm.compliance/live');
  await page.goto('/scheduling/pm/compliance');
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
  if (live.status === 200 && typeof live.body.value === 'number') {
    await expect(main(page)).toContainText(new RegExp(`${esc(live.body.value.toFixed(1))}\\s?%`));
  } else {
    await expect(main(page)).not.toContainText(/(?<![\d.])0(\.0+)?\s?%/);
    test.info().annotations.push({ type: 'not-demonstrable', description: `PM compliance percentage: the live KPI has no value here (status ${live.status}); owed live RV.` });
  }
  await expect(main(page)).not.toContainText(/\bcompliant\b/i);
  await main(page).locator('a[href*="/reports/compliance/cmp_pm"]').first().click();
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('PM schedule performance');
  await net.check('PM compliance and its report');
});

// ================================================================================================ 3. K304 Supervisor and Technician

test('K304 RPT-27-AC1 a Supervisor with view_costs but without reports.administer sees no budgets; A11 a Technician has no Data quality or Compliance items', async ({ page, browser }) => {
  test.setTimeout(400_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const sue = await invitedPerson(page, browser, 'Supervisor/Approver', stamp, 'Sue Supervisor');
  const s = await asPerson(browser, sue);
  try {
    const ns = watch(s.page);
    const access = await apiJson<{ catalog: boolean; draftKpi: boolean; viewCosts: string }>(s.page, 'GET', '/api/v1/reports/access');
    expect([access.status, access.body.catalog, access.body.draftKpi], 'the server decision: catalog, not administer').toEqual([200, true, false]);
    expect(access.body.viewCosts, 'the Supervisor holds view_costs').not.toBe('none');
    await s.page.goto('/reports/kpi');
    await expect(s.page.getByRole('heading', { level: 1 })).toHaveText('KPI library');
    await expect(main(s.page).locator('a[href$="/reports/budgets"]'), 'no Budgets link').toHaveCount(0);
    await s.page.goto('/reports/budgets');
    await expect(main(s.page).getByText(/do not have (access|permission)|reports\.administer/i).first()).toBeVisible();
    await expect(main(s.page).getByRole('button', { name: /^(Add budget|Save budget)$/ })).toHaveCount(0);
    await ns.check('Supervisor: KPI library and /reports/budgets (no failed request)');
    const api = await apiJson<unknown>(s.page, 'GET', `/api/v1/reports/budgets?siteId=${(await sites(page))[0].id}`);
    expect(api.status, 'API: budgets need reports.administer (K304)').toBe(403);
  } finally {
    await s.ctx.close();
  }

  const tech = await as(browser, TECH);
  try {
    const nt = watch(tech.page);
    await tech.page.goto('/');
    await expect(sidebar(tech.page).getByRole('link').first()).toBeVisible();
    await expect(sidebar(tech.page).locator('a[href="/reports/data-quality"]')).toHaveCount(0);
    await expect(sidebar(tech.page).locator('a[href="/reports/compliance"]')).toHaveCount(0);
    await tech.page.goto('/reports/compliance');
    await expect(main(tech.page).getByRole('heading', { name: 'You do not have permission to do this' })).toBeVisible();
    await nt.check('Technician: no Data quality or Compliance');
  } finally {
    await tech.ctx.close();
  }
});

// ================================================================================================ 4. negative (not in the RV watch-run)

test('negative RPT-27-AC5 a negative amount on rpt-budget-form is refused at the field and nothing is stored', async ({ page }) => {
  test.setTimeout(300_000);
  const net = watch(page);
  net.allow('POST', BUDGET_BAD, [422]);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const site = (await sites(page))[0];
  const month = runMonth();
  const before = (await budgets(page, site.id, month)).filter((b) => b.category === 'parts').length;
  await page.goto('/reports/budgets');
  await control(main(page), /^(Add budget|Set budget)$/).click();
  const bf = await dialogOr(page, budgetForm(page));
  await chooseIn(bf, /^Site/, site.name);
  await chooseIn(bf, /^Category/, 'Parts');
  await setMonth(bf, /^(Period start|Month)/, month);
  await fillIn(bf, /^Budget amount/, '-5');
  await control(bf, /^Save budget$/).click();
  await expect.poll(() => fieldError(bf, /^Budget amount/), { message: 'refused at Budget amount' }).toMatch(/zero or more|0 or more/i);
  await expect(budgetForm(page), 'the form stays open').toBeVisible();
  expect((await budgets(page, site.id, month)).filter((b) => b.category === 'parts').length, 'nothing stored (API)').toBe(before);
  await net.check('Budgets (negative amount refused)');
});

// ================================================================================================ 5. @phone (320 px)

test('@phone RPT-18 RPT-15 at 320 px: the data-quality dashboard and a compliance report without sideways scroll', async ({ browser }) => {
  test.setTimeout(300_000);
  const admin = await as(browser, ADMIN, 320);
  try {
    const net = watch(admin.page);
    await admin.page.goto('/reports/data-quality');
    await expect(admin.page.getByRole('heading', { level: 1 })).toHaveText('Data quality');
    await expect(main(admin.page).getByText(WOM46).first()).toBeVisible();
    await admin.page.waitForLoadState('networkidle');
    await fitsWidth(admin.page, 'Data quality at 320 px');
    await net.check('Data quality (phone)');
    const list = (await apiJson<CmpItem[]>(admin.page, 'GET', '/api/v1/reports/compliance')).body;
    const pick = list.find((x) => x.code === 'cmp_calibration' && x.available) ?? list.find((x) => x.available)!;
    await admin.page.goto(`/reports/compliance/${pick.code}`);
    await expect(admin.page.getByRole('heading', { level: 1 })).toHaveText(pick.title);
    await admin.page.waitForLoadState('networkidle');
    await fitsWidth(admin.page, `Compliance report ${pick.code} at 320 px`);
    await net.check('Compliance report (phone)');
  } finally {
    await admin.ctx.close();
  }
});
