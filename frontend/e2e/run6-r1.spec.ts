import { Locator, Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { apiJson } from './support-r2a';
import { fitsWidth } from './support-r2b';
import { as } from './support-r4b';
import { ADMIN, TECH, apiWrite, asPerson, esc, main, opId, secondAdmin, sidebar, watch } from './support-run5a';
import { chooseIn, confirmIfAsked, control, dialogOr, fillIfShown, fillIn } from './support-run5c';

// Run 6 round R1b (reporting foundation: RPT-05 access, RPT-07 snapshots, RPT-08 KPI library, RPT-13 settings, RPT-14 targets) on the live
// stack, seeded organization acme. Written by QA BEFORE the frontend exists, against the binding contract dev_scratch/r1_contract.md
// (sections 2, 5, 6, 7), the BUILT routes and DTOs (Api/Endpoints/ReportingEndpoints.cs, Modules.Reporting.Contracts/ReportingContracts.cs;
// the built shape wins), spec_digest.md R1.7 and the mockups scr-kpi-library/-version/-settings/-targets/-trend. People: Avery Admin
// (Administrator) drafts; a second Administrator (invited, support-run5a) approves (RS2: a different person); Toni Tech (Technician,
// reports.view only: dashboards/Home only by A11) must not see the Reports menu items. Data is set up through the product API, never SQL;
// all data synthetic. Every page counts failed requests (response >= 400, requestfailed) and attaches the count; deliberate refusals are
// allow-listed by name:
//   PREVIEW_PARTIAL = POST /reports/kpis/{code}/preview 422 (kpi_parameter_invalid while a parameter field is mid-edit)
//   TARGET_PAST     = POST /reports/targets 422 (target_effective_date_past: the deliberate back-dated try; shown at the field)
//   VERSION_PAST    = POST /reports/kpis/{code}/versions 422 (kpi_effective_date_past: the negative spec only)
//   1. chained happy path (RV watch-run): Reports > KPI library -> Overdue work orders -> versions -> Draft a new version (grace N days,
//      future date) -> the SERVER preview says "plus N grace day(s)" -> Save draft (API: draft persisted) -> Report settings shows in force and
//      pending -> the drafter sees Approve disabled "You drafted this version" (API: self-approval 409) -> the second Administrator approves
//      (API: approved; in-force text unchanged because the date is in the future) -> Reports > Targets -> Set a target: back-dated refused at
//      the field, then saved (API: persisted, row on screen) -> KPI trend: As of label, target line when the API returns a target for the
//      window (else recorded not-demonstrable, never faked), Recompute this period for yesterday with a reason (API: new computedAt).
//   2. Technician: no Reports group, no KPI library link; /reports/kpi directly is denied without a failed request.
//   3. negative (not in the RV watch-run): a past effective date on kpi-version-form is refused at the field and no draft is stored.
//   4. @phone 320 px: KPI library and KPI trend without sideways scroll.
// Determinism: dates are derived from the clock so every run is unique and in the future (one day per elapsed hour from 2030-01-01): a target or
// version never collides with an earlier run's; a stale draft of an earlier run is withdrawn through the API first (one draft per KPI).
// Selector assumptions (the builder must honour them; listed in the QA report): menu group button "Reports" with links "KPI library" and
// "Targets"; h1 "KPI library", "Overdue work orders: versions", "Report settings", "KPI targets", "KPI trend"; a library row link named
// "Versions" / "Open versions" / "View versions" and one named "Trend" / "Open trend" / "View trend"; buttons "Draft a new version", "Save draft",
// "Approve version v<n>" (or "Approve"), "Set a target", "Save target", "Recompute this period", "Compute now", submit "Recompute";
// fields "Grace days", "Effective from", "Reason for change", "KPI", "Scope" (option "All sites"), "Target", "Note", "Period start", "Reason";
// forms data-ww-form kpi-version-form, kpi-target-form, rpt-recompute-form; the as-of label .ww-asof "As of ..."; the chart svg[role="img"]
// with [data-series="target"]; settings card "Overdue rule" with "Change awaiting approval".

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const CODE = 'wo.overdue_count';
const KPI_NAME = 'Overdue work orders';
const ZONE = 'America/Chicago'; // acme's default zone (seed); site-local days of the seeded sites use the same zone
const PREVIEW_PARTIAL = /^\/api\/v1\/reports\/kpis\/[a-z0-9_.]+\/preview$/;
const TARGET_PAST = /^\/api\/v1\/reports\/targets$/;
const VERSION_PAST = /^\/api\/v1\/reports\/kpis\/[a-z0-9_.]+\/versions$/;
const APPROVE = /^Approve( version v\d+)?$/;
const YOU_DRAFTED = 'You drafted this version';

/** A date in the org zone, offset in days from today ("YYYY-MM-DD"). */
function zoneDate(offsetDays = 0): string {
  const today = new Intl.DateTimeFormat('en-CA', { timeZone: ZONE, year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());
  const d = new Date(`${today}T12:00:00Z`);
  d.setUTCDate(d.getUTCDate() + offsetDays);
  return d.toISOString().slice(0, 10);
}

/** A future date unique to this run: 2030-01-01 plus one day per hour elapsed since 2026-11-01 (plus an extra offset). */
function runDate(extra = 0): string {
  const hours = Math.floor((Date.now() - Date.UTC(2026, 10, 1)) / 3_600_000);
  const d = new Date(Date.UTC(2030, 0, 1));
  d.setUTCDate(d.getUTCDate() + hours + extra);
  return d.toISOString().slice(0, 10);
}

type Version = { versionNo: number; status: string; parameters: Record<string, unknown>; formulaText: string; effectiveFrom: string; createdByName: string | null; rowVersion: number };
type Definition = { code: string; name: string; current: { versionNo: number; formulaText: string } | null; versions: Version[] };
type Target = { id: string; kpiCode: string; siteId: string | null; value: number; effectiveFrom: string; effectiveTo: string | null; note: string | null };
type TrendPoint = { periodStart: string; value?: number; reasonCode: string | null; versionNo: number | null; computedAt: string | null };
type Trend = { asOf: string | null; points: TrendPoint[]; target: { value: number }[]; scopeLabel: string; restricted: boolean };

async function definition(page: Page, code = CODE): Promise<Definition> {
  const r = await apiJson<Definition>(page, 'GET', `/api/v1/reports/kpis/${code}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

async function targets(page: Page, code = CODE, history = true): Promise<Target[]> {
  const r = await apiJson<Target[]>(page, 'GET', `/api/v1/reports/targets?kpi=${code}${history ? '&history=true' : ''}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

async function trendOf(page: Page, code = CODE, periodKind = 'day'): Promise<Trend> {
  const r = await apiJson<Trend>(page, 'GET', `/api/v1/reports/kpis/${code}/trend?periodKind=${periodKind}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

/** Withdraws an earlier run's open draft (one draft per KPI, 409 kpi_draft_exists otherwise). */
async function noOpenDraft(admin: Page, code = CODE): Promise<void> {
  for (const v of (await definition(admin, code)).versions.filter((x) => x.status === 'draft')) {
    const r = await apiWrite(admin, 'POST', `/api/v1/reports/kpis/${code}/versions/${v.versionNo}/withdraw`, { reason: `E2E Run 6 R1 tidy up ${stamp}` }, opId());
    expect(r.status, JSON.stringify(r.body)).toBe(200);
  }
}

/** A grace of 1..14 days that differs from the version in force and from the newest approved version (422 kpi_no_change otherwise). */
function graceFor(d: Definition): number {
  const used = new Set(d.versions.filter((v) => v.status !== 'draft').map((v) => Number(v.parameters['grace_days'])));
  let g = 1 + (Math.floor(Date.now() / 3_600_000) % 14);
  for (let i = 0; i < 14 && used.has(g); i++) g = (g % 14) + 1;
  return g;
}

/** Opens the Reports menu group when collapsed. */
async function openReportsGroup(page: Page): Promise<Locator> {
  const group = sidebar(page).getByRole('button', { name: 'Reports', exact: true });
  await expect(group, 'the Reports menu group').toBeVisible();
  if ((await group.getAttribute('aria-expanded')) === 'false') await group.click();
  await expect(group).toHaveAttribute('aria-expanded', 'true');
  return group;
}

const kpiRow = (page: Page, name: string) => main(page).getByRole('row').filter({ hasText: name }).or(main(page).locator('li, .ww-card').filter({ hasText: name })).first();
const versionForm = (page: Page) => page.locator('form[data-ww-form="kpi-version-form"]');
const targetForm = (page: Page) => page.locator('form[data-ww-form="kpi-target-form"]');
const recomputeForm = (page: Page) => page.locator('form[data-ww-form="rpt-recompute-form"]');

/** The error a field shows (its aria-describedby text or the .ww-error of its field). */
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

test('RPT-08-AC2 RPT-08-AC3 RPT-13-AC2 RPT-14-AC1 RPT-14-AC3 RPT-07-AC2 RPT-07-AC4 chain: Reports > KPI library -> draft overdue grace with a future date -> server preview -> settings in force and pending -> drafter cannot approve -> second administrator approves -> target (back-dated refused, then saved) -> trend As of, target line, Recompute this period', async ({ page, browser }) => {
  test.setTimeout(900_000);
  const net = watch(page);
  net.allow('POST', PREVIEW_PARTIAL, [422]);
  net.allow('POST', TARGET_PAST, [422]);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  await noOpenDraft(page);
  const before = await definition(page);
  const grace = graceFor(before);
  const effective = runDate();
  const inForceText = before.current?.formulaText ?? '';

  // ---- Reports > KPI library ----
  await page.goto('/');
  await openReportsGroup(page);
  await sidebar(page).getByRole('link', { name: 'KPI library', exact: true }).click();
  await expect(page).toHaveURL(/\/reports\/kpi$/);
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('KPI library');
  await expect(page).toHaveTitle('KPI library - Wrenchwell');
  const row = kpiRow(page, KPI_NAME);
  await expect(row, 'the overdue KPI row').toBeVisible();
  await expect(row).toContainText(CODE);
  await expect(row).toContainText(new RegExp(`\\bv${before.current!.versionNo}\\b`));
  await net.check('KPI library');

  // ---- open the KPI, draft a version ----
  await row.getByRole('link', { name: /^(Open |View )?versions$/i }).first().click();
  await expect(page).toHaveURL(new RegExp(`/reports/kpi/${esc(CODE)}/versions$`));
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(`${KPI_NAME}: versions`);
  await control(main(page), /^Draft a new version$/).click();
  const vf = versionForm(page);
  await expect(vf, 'kpi-version-form').toBeVisible();
  await fillIn(vf, /^Grace days/, String(grace));
  await fillIn(vf, /^Effective from/, effective);
  await fillIn(vf, /^Reason for change/, `E2E Run 6 R1 grace ${grace} days (${stamp})`);
  await expect(main(page).getByText(new RegExp(`plus ${grace} grace day\\(s\\)`)).first(), 'the SERVER formula preview').toBeVisible();
  await control(vf, /^Save draft$/).click();
  await expect.poll(async () => (await definition(page)).versions.find((v) => v.status === 'draft')?.parameters['grace_days'], { message: 'draft persisted (API)' }).toBe(grace);
  const draft = (await definition(page)).versions.find((v) => v.status === 'draft')!;
  expect(draft.effectiveFrom).toBe(effective);
  expect(draft.formulaText).toContain(`plus ${grace} grace day(s)`);
  await expect(main(page)).toContainText(draft.formulaText);
  await net.check('KPI version (draft saved)');

  // ---- settings: in force and pending ----
  await page.goto('/reports/kpi/settings');
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('Report settings');
  const overdue = main(page).locator('section, .ww-card, li').filter({ hasText: 'Overdue rule' }).filter({ hasText: 'Change awaiting approval' }).last();
  await expect(overdue, 'the overdue card with a pending change').toBeVisible();
  if (inForceText) await expect(overdue).toContainText(inForceText);
  await expect(overdue).toContainText(effective);
  await expect(overdue).toContainText(ADMIN.name);
  await net.check('Report settings (pending)');

  // ---- the drafter cannot approve ----
  await page.goto(`/reports/kpi/${CODE}/versions`);
  const own = main(page).getByRole('button', { name: APPROVE }).first();
  await expect(own, 'Approve shown to the drafter').toBeVisible();
  await expect(own).toBeDisabled();
  await expect(main(page).getByText(YOU_DRAFTED).first()).toBeVisible();
  const self = await apiWrite<{ code?: string }>(page, 'POST', `/api/v1/reports/kpis/${CODE}/versions/${draft.versionNo}/approve`, { rowVersion: draft.rowVersion }, opId());
  expect([self.status, self.body?.code], 'API: self-approval refused').toEqual([409, 'kpi_self_approval']);
  await net.check('KPI version (drafter)');

  // ---- a second administrator approves ----
  const ada = await secondAdmin(page, browser, stamp);
  const s = await asPerson(browser, ada);
  try {
    const ns = watch(s.page);
    await s.page.goto(`/reports/kpi/${CODE}/versions`);
    await expect(s.page.getByRole('heading', { level: 1 })).toHaveText(`${KPI_NAME}: versions`);
    await expect(main(s.page).getByText(YOU_DRAFTED)).toHaveCount(0);
    const approve = main(s.page).getByRole('button', { name: APPROVE }).first();
    await expect(approve).toBeEnabled();
    await approve.click();
    await confirmIfAsked(s.page, APPROVE);
    await expect.poll(async () => (await definition(s.page)).versions.find((v) => v.versionNo === draft.versionNo)?.status, { message: 'approved (API)' }).toBe('approved');
    await expect(main(s.page)).toContainText(/Approved/);
    await ns.check('KPI version (second administrator approves)');
  } finally {
    await s.ctx.close();
  }
  const after = await definition(page);
  expect(after.current?.versionNo, 'a future version does not restate today (RPT-08-AC4)').toBe(before.current?.versionNo);

  // ---- Reports > Targets: back-dated refused, then saved ----
  await page.goto('/');
  await openReportsGroup(page);
  await sidebar(page).getByRole('link', { name: 'Targets', exact: true }).click();
  await expect(page).toHaveURL(/\/reports\/kpi\/targets$/);
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('KPI targets');
  const value = 10 + (Math.floor(Date.now() / 60_000) % 30);
  const targetFrom = runDate(1);
  await control(main(page), /^Set a target$/).click();
  const tf = await dialogOr(page, targetForm(page));
  await chooseIn(tf, /^KPI/, KPI_NAME);
  await chooseIn(tf, /^Scope/, 'All sites');
  await fillIn(tf, /^Target/, String(value));
  await fillIn(tf, /^Effective from/, zoneDate(-1));
  await fillIfShown(tf, /^Note/, `E2E Run 6 R1 ${stamp}`);
  await control(tf, /^Save target$/).click();
  await expect.poll(() => fieldError(tf, /^Effective from/), { message: 'back-dated refused at the field' }).toMatch(/today or a later date|past|future/i);
  expect((await targets(page)).some((t) => t.note === `E2E Run 6 R1 ${stamp}` || t.effectiveFrom === zoneDate(-1)), 'nothing stored (API)').toBe(false);
  await fillIn(tf, /^Effective from/, targetFrom);
  await control(tf, /^Save target$/).click();
  // K297: the CURRENT list (a rerun on the same database replaces an earlier target with the same start date; history keeps both)
  await expect.poll(async () => (await targets(page, CODE, false)).find((t) => t.effectiveFrom === targetFrom && t.siteId === null)?.value, { message: 'target persisted (API)' }).toBe(value);
  await expect(main(page).getByRole('row').filter({ hasText: targetFrom }).first()).toContainText(String(value));
  await net.check('KPI targets');

  // ---- KPI trend: As of, target line, Recompute this period ----
  await page.goto('/reports/kpi');
  await kpiRow(page, KPI_NAME).getByRole('link', { name: /^(Open |View )?trend$/i }).first().click();
  await expect(page).toHaveURL(new RegExp(`/reports/kpi/${esc(CODE)}/trend$`));
  await expect(page.getByRole('heading', { level: 1 })).toHaveText('KPI trend');
  await expect(page).toHaveTitle('KPI trend - Wrenchwell');
  // Run 7 CO-R7-6 A (QA, disclosed edit): the trend API always answers the WHOLE window of closed periods (KpiSnapshotService.TileTrendAsync,
  // one point per period, reasonCode no_data when nothing is computed), so "points.length === 0" never happens and the first-use branch never
  // ran: on a freshly reset database no snapshot exists, asOf is null and the page draws no "As of" label (the Gate 5 failure). First use is
  // now "no point has computedAt"; yesterday is the server's last closed period (the window's last point), not the test machine's Intl date;
  // the waits are the recompute POST and the reloaded page's own trend GET, never a delay.
  let t = await trendOf(page);
  expect(t.points.length, 'the trend window (API)').toBeGreaterThan(0);
  const yesterday = t.points[t.points.length - 1].periodStart;
  const recomputed = (p: Page) => p.waitForResponse((r) => r.request().method() === 'POST' && new URL(r.url()).pathname === `/api/v1/reports/kpis/${CODE}/snapshots/recompute`);
  const trendLoaded = (p: Page) => p.waitForResponse((r) => r.request().method() === 'GET' && new URL(r.url()).pathname === `/api/v1/reports/kpis/${CODE}/trend` && r.status() === 200);
  if (!t.points.some((p) => p.computedAt)) {
    // first use: nothing computed yet ("No history yet" + Compute now when the page has no points, else Recompute this period with reason initial)
    await control(main(page), /^(Compute now|Recompute this period)$/).click();
    const cf = await dialogOr(page, recomputeForm(page));
    await fillIn(cf, /^Period start/, yesterday);
    await fillIn(cf, /^Reason/, `E2E Run 6 R1 initial ${stamp}`);
    const first = recomputed(page);
    await control(cf, /^(Recompute|Recompute this period|Compute now)$/).click();
    expect((await first).ok(), 'the first recompute answered 2xx').toBe(true);
    await expect.poll(async () => (await trendOf(page)).points.find((p) => p.periodStart === yesterday)?.computedAt ?? null, { message: 'first snapshot for yesterday (API)' }).not.toBeNull();
    const reloaded = trendLoaded(page);
    await page.reload();
    await reloaded;
    t = await trendOf(page);
  }
  const asof = main(page).locator('.ww-asof').filter({ hasText: /^As of\b/ }).first();
  await expect(asof, 'the As of label').toBeVisible({ timeout: 15_000 });
  const svg = main(page).locator('svg[role="img"]').first();
  await expect(svg, 'the trend chart').toBeVisible();
  if (t.target.length) await expect(svg.locator('[data-series="target"]'), 'the target line (API returned a target for the window)').toHaveCount(1);
  else test.info().annotations.push({ type: 'not-demonstrable', description: 'target line: no target in force inside the closed-period window (targets are never back-dated; a target set today is drawn from tomorrow). Owed live: re-run after the first day.' });
  const shown = t.points.find((p) => p.periodStart === yesterday);
  expect(shown, 'a point for yesterday (API)').toBeDefined();
  const oldComputed = shown?.computedAt ?? null;
  await control(main(page), /^Recompute this period$/).click();
  const rf = await dialogOr(page, recomputeForm(page));
  await fillIn(rf, /^Period start/, yesterday);
  await fillIn(rf, /^Reason/, `E2E Run 6 R1 late closeout ${stamp}`);
  const second = recomputed(page);
  await control(rf, /^(Recompute|Recompute this period)$/).click();
  expect((await second).ok(), 'the recompute answered 2xx').toBe(true);
  await expect.poll(async () => (await trendOf(page)).points.find((p) => p.periodStart === yesterday)?.computedAt ?? null, { message: 'recomputed (API)' }).not.toBe(oldComputed);
  const fresh = (await trendOf(page)).points.find((p) => p.periodStart === yesterday)!;
  const line = main(page).getByRole('row').filter({ hasText: yesterday }).first();
  await expect(line, 'the recomputed period in the values table').toBeVisible();
  if (fresh.value !== undefined) await expect(line).toContainText(String(fresh.value));
  else await expect(line).toContainText(/No data/);
  await net.check('KPI trend (recompute)');
});

// ================================================================================================ 2. Technician (reports.view only)

test('A11 RPT-05-AC1 a Technician (reports.view only) sees no Reports menu items and the KPI library is denied', async ({ browser }) => {
  test.setTimeout(300_000);
  const tech = await as(browser, TECH);
  try {
    const net = watch(tech.page);
    await tech.page.goto('/');
    await expect(sidebar(tech.page).getByRole('link').first()).toBeVisible();
    // Run 6 K321: the Technician now sees the Reports group with the Dashboards item only (the server's dashboards decision), no catalog item
    await expect(sidebar(tech.page).locator('a[href^="/reports/"]').filter({ hasNotText: /^\s*Dashboards\s*$/ }), 'Dashboards only, no catalog items').toHaveCount(0);
    await expect(sidebar(tech.page).getByRole('link', { name: 'KPI library', exact: true })).toHaveCount(0);
    await expect(sidebar(tech.page).getByRole('link', { name: 'Targets', exact: true })).toHaveCount(0);
    const access = await apiJson<{ catalog: boolean }>(tech.page, 'GET', '/api/v1/reports/access');
    expect([access.status, access.body.catalog], 'the server decision').toEqual([200, false]);
    await tech.page.goto('/reports/kpi');
    await expect(main(tech.page).getByRole('heading', { name: 'You do not have permission to do this' })).toBeVisible();
    await expect(main(tech.page).getByRole('row').filter({ hasText: KPI_NAME }), 'no KPI rows').toHaveCount(0);
    await net.check('Technician: menu and /reports/kpi');
  } finally {
    await tech.ctx.close();
  }
});

// ================================================================================================ 3. negative (not in the RV watch-run)

test('negative RPT-08-AC2 a past effective date on kpi-version-form is refused at the field and no draft is stored', async ({ page }) => {
  test.setTimeout(300_000);
  const net = watch(page);
  net.allow('POST', PREVIEW_PARTIAL, [422]);
  net.allow('POST', VERSION_PAST, [422]);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  await noOpenDraft(page);
  const d = await definition(page);
  await page.goto(`/reports/kpi/${CODE}/versions`);
  await control(main(page), /^Draft a new version$/).click();
  const vf = versionForm(page);
  await fillIn(vf, /^Grace days/, String(graceFor(d)));
  await fillIn(vf, /^Effective from/, zoneDate(-1));
  await fillIn(vf, /^Reason for change/, `E2E Run 6 R1 negative ${stamp}`);
  await control(vf, /^Save draft$/).click();
  await expect.poll(() => fieldError(vf, /^Effective from/), { message: 'refused at Effective from' }).toMatch(/today or a later date|past|future/i);
  await expect(vf, 'the form stays open').toBeVisible();
  expect((await definition(page)).versions.filter((v) => v.status === 'draft'), 'no draft stored (API)').toEqual([]);
  await net.check('KPI version (past date refused)');
});

// ================================================================================================ 4. @phone (320 px)

test('@phone RPT-08 RPT-14 at 320 px: the KPI library and the KPI trend without sideways scroll', async ({ browser }) => {
  test.setTimeout(300_000);
  const admin = await as(browser, ADMIN, 320);
  try {
    const net = watch(admin.page);
    await admin.page.goto('/reports/kpi');
    await expect(admin.page.getByRole('heading', { level: 1 })).toHaveText('KPI library');
    await expect(kpiRow(admin.page, KPI_NAME)).toBeVisible();
    await admin.page.waitForLoadState('networkidle');
    await fitsWidth(admin.page, 'KPI library at 320 px');
    await net.check('KPI library (phone)');
    await admin.page.goto(`/reports/kpi/${CODE}/trend`);
    await expect(admin.page.getByRole('heading', { level: 1 })).toHaveText('KPI trend');
    await expect(main(admin.page).locator('svg[role="img"]').or(main(admin.page).getByText('No history yet')).first()).toBeVisible();
    await admin.page.waitForLoadState('networkidle');
    await fitsWidth(admin.page, 'KPI trend at 320 px');
    const svg = main(admin.page).locator('svg[role="img"]').first();
    if (await svg.count()) expect((await svg.boundingBox())!.width, 'the chart fits').toBeLessThanOrEqual(320);
    await net.check('KPI trend (phone)');
  } finally {
    await admin.ctx.close();
  }
});
