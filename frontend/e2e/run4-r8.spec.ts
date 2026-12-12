import { Page, expect, test } from '@playwright/test';
import { daysFromSiteToday } from './support-dates';
import { signIn, answeredOk } from './support';
import { apiJson } from './support-r2a';
import { firstSite, fitsWidth, items, selectByText } from './support-r2b';
import { ADMIN, TECH, as, main, userId } from './support-r4b';
import { order } from './support-r5a';

// Run 4 round R8 (projects: WOM-61 entity, lifecycle and membership; WOM-62 minimal read-time roll-ups; WOM-63 minimal progress and the
// closing rule) on the live stack, seeded organization acme. The seeded administrator Avery Admin (all projects verbs incl. administer and
// work_orders.view_costs) does everything; orders are Approved at North Plant (support-r5a order()).
// API contract (K147-K151; field names are QA assumptions, see below): GET/POST /api/v1/projects, GET/PUT /projects/{id}, POST
// /projects/{id}/transition { to, reason }, POST /projects/{id}/orders { workOrderIds[] }, POST /projects/{id}/orders/remove { workOrderIds[] },
// GET /projects/{id}/rollup, GET /projects/{id}/progress. Frontend: ONE lazy parent /projects ('', new, :id), ONE menu item "Projects" under
// Work orders (projects.view); forms prj-form, prj-link, prj-close; detail tabs Orders / Cost and time / Progress.
//   1. chained happy path (RV watch-run, one browser session): /projects -> New project -> prj-form (name, site North Plant, owner Avery
//      Admin, dates; Save) (out-of-band: one project, state draft, code PRJ-) -> detail: Activate (out-of-band: active) -> Add work orders
//      (prj-link: pick two API-made orders; out-of-band: both are members) -> Orders tab lists both -> Cost and time tab shows the roll-up hours
//      (API truth) -> Progress tab shows the server's percent and open count -> Close project (prj-close lists both open orders and says no
//      order is closed) -> confirm (out-of-band: project closed; both orders keep status and rowVersion) -> the work order detail shows the
//      project link. Every page counts failed requests; the count must be 0 (no expected refusal in the chain).
// Negative (second category, excluded from the RV watch-run): a project without a name is refused at the Name field and nothing is saved.
// @phone (Pixel 7 project, 320 px context): the project list fits without sideways scroll.
// Selectors: design/ui-spec/scr-prj-list.html ("Projects", "New project"), scr-prj-form.html ("Name", "Site", "Owner", "Start date", "End date",
// "Save project", error "Enter a name."), scr-prj-detail.html ("Close project"); brief: prj-form, prj-link, prj-close, tabs, "Add work orders".
// QA assumptions (one line each): GET /projects answers { items[{ id, code, name, state }] } (or a bare array); GET /projects/{id} carries
// orders[{ id }] (or the work order view carries projectId); rollup { laborHours }; progress { percent, open }; Activate is a control on the
// detail (spec PJ3; the mockup lacks it); the link picker has a search field and one checkbox per candidate; North Plant is in Avery's sites.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const API = '/api/v1/projects';

type Failure = { url: string; status: number; method: string };

function watch(page: Page) {
  const failures: Failure[] = [];
  const allowed: { method: string; path: RegExp; status: number[] }[] = [];
  page.on('response', (r) => {
    if (r.status() < 400) return;
    const url = r.url();
    const method = r.request().method();
    if (allowed.some((a) => a.method === method && a.path.test(new URL(url).pathname) && a.status.includes(r.status()))) return;
    failures.push({ url, status: r.status(), method });
  });
  const answered = answeredOk(page); // Run 17 (F1950): a request Chrome reports cancelled AFTER a successful answer (an observation artifact of no-store fetches) is not a failed request
  page.on('requestfailed', (r) => {
    if (answered.has(r) && r.failure()?.errorText === 'net::ERR_ABORTED') return;
    if (/favicon/.test(r.url()) || r.url().startsWith('blob:')) return;
    failures.push({ url: r.url(), status: 0, method: r.method() });
  });
  return {
    allow: (method: string, path: RegExp, status: number[]) => allowed.push({ method, path, status }),
    check: (where: string) => {
      const list = failures.splice(0);
      console.log(`${where}: ${list.length} failed requests`);
      expect(list, `${where}: failed requests`).toEqual([]);
    },
  };
}

const esc = (s: string) => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

const action = (scope: ReturnType<typeof main>, name: RegExp) =>
  scope.getByRole('button', { name }).or(scope.getByRole('link', { name })).or(scope.getByRole('tab', { name })).first();

type Project = { id: string; code: string; name: string; state: string; description?: string; orders?: { id: string }[]; openOrdersAtClose?: number | null };
type Wo = { id: string; status: string; rowVersion: number; projectId?: string | null };

async function projects(page: Page): Promise<Project[]> {
  const r = await apiJson<unknown>(page, 'GET', `${API}?pageSize=200`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return items<Project>(r.body);
}

async function project(page: Page, id: string): Promise<Project> {
  const r = await apiJson<Project>(page, 'GET', `${API}/${id}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

async function wo(page: Page, id: string): Promise<Wo> {
  const r = await apiJson<Wo>(page, 'GET', `/api/v1/work-orders/${id}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

/** The members of a project: the detail's orders, else the orders whose view carries the project id. */
async function memberIds(page: Page, id: string, candidates: string[]): Promise<string[]> {
  const p = await project(page, id);
  if (Array.isArray(p.orders)) return p.orders.map((o) => o.id).sort();
  const out: string[] = [];
  for (const c of candidates) if ((await wo(page, c)).projectId === id) out.push(c);
  return out.sort();
}

const prjForm = (page: Page) => page.locator('form[data-ww-form="prj-form"]');
const linkForm = (page: Page) => page.locator('form[data-ww-form="prj-link"]');
const closeForm = (page: Page) => page.locator('form[data-ww-form="prj-close"]');
const SAVE = /^Save( project| as draft)?$/i;
const ORDERS_TAB = /^(Orders|Work orders|Members)( \(\d+\))?$/;

async function chooseSite(page: Page, site: string): Promise<void> {
  const f = prjForm(page);
  const s = f.getByLabel(/^Sites?\b/).first();
  if ((await s.count()) && (await s.evaluate((e) => e.tagName)) === 'SELECT') await selectByText(s, new RegExp(esc(site)));
  else await f.getByRole('checkbox', { name: site }).check();
}

async function openTab(page: Page, name: RegExp): Promise<void> {
  await action(main(page), name).click();
  await page.waitForLoadState('networkidle');
}

// ================================================================================================ 1. chained happy path

test('Run 4 R8 chain: new project (prj-form) -> activate -> link two orders (prj-link) -> roll-up and progress -> close lists the open orders (prj-close) -> closed, the orders stay open -> project link on the order', async ({ page }) => {
  test.setTimeout(600_000);
  const net = watch(page);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const north = await firstSite(page);
  const toni = await userId(page, TECH.name);
  const a = await order(page, `E2E R8 order A ${stamp}`, toni, 2);
  const b = await order(page, `E2E R8 order B ${stamp}`, toni, 3);
  let a0 = await wo(page, a.id);
  let b0 = await wo(page, b.id);
  const name = `E2E R8 shutdown ${stamp}`;

  // ---- WOM-61: create through the form ----
  await page.goto('/projects');
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(/^Projects$/);
  await page.waitForLoadState('networkidle');
  await action(main(page), /^New project$/).click();
  await expect(page).toHaveURL(/\/projects\/new$/);
  const f = prjForm(page);
  await expect(f).toBeVisible();
  await f.getByLabel(/^Name\b/).first().fill(name);
  const desc = f.getByLabel(/^Description\b/).first();
  if (await desc.count()) await desc.fill(`E2E R8 ${stamp}`);
  await chooseSite(page, north.name);
  await selectByText(f.getByLabel(/^Owner\b/).first(), new RegExp(esc(ADMIN.name)));
  await f.getByLabel(/^(Planned )?start( date)?\b/i).first().fill('2026-11-02'); // r17-date-ok: a fixed date in the past (history), never compared with today
  await f.getByLabel(/^(Planned )?end( date)?\b/i).first().fill(daysFromSiteToday(60));
  await f.getByRole('button', { name: SAVE }).last().click();
  await expect.poll(async () => (await projects(page)).filter((p) => p.name === name).length, { message: 'one project saved' }).toBe(1);
  const made = (await projects(page)).find((p) => p.name === name)!;
  expect(made.code, 'numbered PRJ-').toMatch(/^PRJ-\d+$/);
  expect((await project(page, made.id)).state, 'a new project is a draft').toBe('draft');
  net.check('Project form (create)');

  // ---- PJ3: activate on the detail ----
  await page.goto(`/projects/${made.id}`);
  await expect(page.getByRole('heading', { level: 1 })).toContainText(name);
  await expect(main(page)).toContainText(made.code);
  await action(main(page), /^Activate( project)?$/i).click();
  await expect.poll(async () => (await project(page, made.id)).state, { message: 'the project is active' }).toBe('active');
  await expect(main(page).getByText(/^Active$/).first()).toBeVisible();
  net.check('Project detail (activate)');

  // ---- WOM-61-AC1: link two orders ----
  await openTab(page, ORDERS_TAB);
  await action(main(page), /^(Add work orders|Link (work )?orders|Add orders)$/i).click();
  const lf = linkForm(page);
  await expect(lf).toBeVisible();
  for (const o of [a, b]) {
    const q = lf.getByLabel(/^(Search|Find|Work order|Number)/i).first();
    if (await q.count()) {
      await q.fill(o.number);
      await page.waitForLoadState('networkidle');
    }
    const box = lf.getByRole('checkbox', { name: new RegExp(esc(o.number)) })
      .or(lf.locator('tr, li, [role="row"], [role="option"]').filter({ hasText: o.number }).getByRole('checkbox')).first();
    await box.check();
  }
  await lf.getByRole('button', { name: /^(Add|Link)( (selected|work orders|orders))?( \(\d+\))?$/i }).last().click();
  await expect.poll(async () => memberIds(page, made.id, [a.id, b.id]), { message: 'both orders are members' }).toEqual([a.id, b.id].sort());
  await page.reload();
  await expect(page.getByRole('heading', { level: 1 })).toContainText(name);
  await openTab(page, ORDERS_TAB);
  await expect(main(page)).toContainText(a.number);
  await expect(main(page)).toContainText(b.number);
  net.check('Link orders');
  // Developer edit (R8 build, sequencing error): linking writes project_id on each order (its row version moves by one); the close check
  // compares the orders as they were just before the close, so the snapshot is re-taken after the link
  a0 = await wo(page, a.id);
  b0 = await wo(page, b.id);

  // ---- WOM-62: the roll-up (API truth on screen) ----
  const roll = await apiJson<{ laborHours?: number; downtimeHours?: number }>(page, 'GET', `${API}/${made.id}/rollup`);
  expect(roll.status, JSON.stringify(roll.body)).toBe(200);
  await openTab(page, /^Cost and time$/);
  await expect(main(page)).toContainText(/hours/i);
  if (typeof roll.body.laborHours === 'number') await expect(main(page)).toContainText(new RegExp(`(^|\\D)${roll.body.laborHours}(\\.0+)?\\b`));
  net.check('Cost and time');

  // ---- WOM-63: progress (API truth on screen) ----
  const prog = await apiJson<{ percent?: number | null; open?: number; total?: number }>(page, 'GET', `${API}/${made.id}/progress`);
  expect(prog.status, JSON.stringify(prog.body)).toBe(200);
  expect(prog.body.open, 'both orders are open').toBe(2);
  await openTab(page, /^Progress$/);
  if (typeof prog.body.percent === 'number') await expect(main(page)).toContainText(new RegExp(`\\b${prog.body.percent}\\s?%`));
  await expect(main(page).locator('div, li, tr, dd, p, span').filter({ hasText: /\bOpen\b/ }).filter({ hasText: /(^|\D)2(\D|$)/ }).first(), 'open 2').toBeVisible();
  net.check('Progress');

  // ---- WOM-61-AC3 / WOM-63-AC3: close lists the open orders, closes none ----
  await action(main(page), /^Close( project)?$/).click();
  const cf = closeForm(page);
  await expect(cf).toBeVisible();
  const dialog = page.getByRole('dialog').filter({ has: cf }).or(cf).first();
  await expect(dialog).toContainText(a.number);
  await expect(dialog).toContainText(b.number);
  await expect(dialog).toContainText(/does not close any work order|no work order is closed/i);
  const reason = cf.getByLabel(/^Reason/).first();
  if (await reason.count()) await reason.fill(`E2E R8 close ${stamp}`);
  await dialog.getByRole('button', { name: /^(Close( project)?|Confirm)$/ }).last().click();
  await expect.poll(async () => (await project(page, made.id)).state, { message: 'the project is closed' }).toBe('closed');
  const closed = await project(page, made.id);
  if (closed.openOrdersAtClose !== undefined) expect(closed.openOrdersAtClose, 'the open count is stored').toBe(2);
  for (const [o, before] of [[a, a0], [b, b0]] as const) {
    const now = await wo(page, o.id);
    expect(now.status, `${o.number} keeps its status`).toBe(before.status);
    expect(now.rowVersion, `${o.number} is unchanged`).toBe(before.rowVersion);
  }
  await expect(main(page).getByText(/^Closed$/).first()).toBeVisible();
  net.check('Close project');

  // ---- WOM-61-AC1: the order shows its project ----
  await page.goto(`/work-orders/${a.id}`);
  await expect(page.getByRole('heading', { level: 1 })).toContainText(a.number);
  const chip = main(page).locator(`a[href$="/projects/${made.id}"]`).first();
  await expect(chip, 'the project link on the order').toBeVisible();
  await expect(chip).toContainText(new RegExp(`${esc(made.code)}|${esc(name)}`));
  net.check('Work order detail (project link)');
});

// ================================================================================================ negative (not in the watch-run)

test('negative WOM-61: a project without a name is refused at the Name field and nothing is saved', async ({ page }) => {
  test.setTimeout(300_000);
  const net = watch(page);
  net.allow('POST', /\/api\/v1\/projects$/, [400, 422]);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const north = await firstSite(page);
  const marker = `E2E R8 no name ${stamp}`;
  await page.goto('/projects/new');
  const f = prjForm(page);
  await expect(f).toBeVisible();
  const desc = f.getByLabel(/^Description\b/).first();
  if (await desc.count()) await desc.fill(marker);
  await chooseSite(page, north.name);
  await selectByText(f.getByLabel(/^Owner\b/).first(), new RegExp(esc(ADMIN.name)));
  await f.getByLabel(/^(Planned )?start( date)?\b/i).first().fill('2026-11-02'); // r17-date-ok: a fixed date in the past (history), never compared with today
  await f.getByLabel(/^(Planned )?end( date)?\b/i).first().fill(daysFromSiteToday(60));
  await f.getByRole('button', { name: SAVE }).last().click();
  const nameField = f.locator('.ww-field').filter({ has: page.getByLabel(/^Name\b/) }).first();
  await expect(nameField.locator('.ww-error, [role="alert"]').first(), 'refused at Name').toContainText(/name/i);
  await expect(f.getByLabel(/^Name\b/).first()).toHaveAttribute('aria-invalid', 'true');
  await expect(page).toHaveURL(/\/projects\/new$/);
  expect((await projects(page)).some((p) => p.description === marker), 'nothing saved').toBe(false);
  net.check('Project form (negative)');
});

// ================================================================================================ @phone

test('@phone scr-prj-list at 320 px fits without sideways scroll', async ({ browser }) => {
  test.setTimeout(300_000);
  const { ctx, page } = await as(browser, ADMIN, 320);
  try {
    const net = watch(page);
    await page.goto('/projects');
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(/^Projects$/);
    await page.waitForLoadState('networkidle');
    await fitsWidth(page, 'Project list at 320 px');
    const first = (await projects(page))[0];
    if (first) await expect(main(page)).toContainText(first.code);
    net.check('Project list (phone)');
  } finally {
    await ctx.close();
  }
});
