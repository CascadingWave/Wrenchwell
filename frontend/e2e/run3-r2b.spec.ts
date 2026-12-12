import { Locator, Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { apiJson } from './support-r2a';
import {
  Requirement, ensureSiteQueue, firstSite, fitsWidth, items, operatorByBadge, putRequirements, requirements, selectByText, teamNamed, woField, woType,
} from './support-r2b';

// Run 3 round R2b on the live stack (scripts/dev/stack.ps1), signed in as the seeded acme administrator (Avery Admin).
// Request categories, routing, queue and detail, work order custom fields: WRQ-10, WRQ-11, WOM-40 (+ PEN-31-AC5, MOB-02-AC2).
//   1. chained happy path (RV watch-run): Request categories -> Add category with a required yes/no question -> saved (version 1)
//      -> edited with a second question and a version note -> version 2 -> Request routing: the site default queue and a rule
//      "this category -> the E2E team" -> New request with the category: the question appears, answered Yes, submitted ->
//      Requests (the queue): the row shows the category and the routed team -> the detail shows the answer under its version,
//      the routed team and the History tab. Each step asserted on screen and against the API (out-of-band GET).
//   @phone (320 px): the Operator (badge) sees only own requests on the queue with no sideways scroll (PEN-31-AC5, MOB-02-AC2);
//   a reviewer applies "My teams" on the queue in one column (WRQ-10-AC5); custom field entry on Add work order with the right
//   keyboard and a failed save that keeps the typed values (WOM-40-AC5).
// Negative (second category, excluded from the RV watch-run): New request with the category but the required question unanswered
// is refused at the question and nothing is stored; the category form without a name is refused at the field, nothing stored.
// Selectors from design/ui-spec/scr-wrq-queue.html, scr-wrq-detail.html, scr-wrq-category-list.html, scr-wrq-category-form.html,
// scr-wom-add.html, scr-wom-type-list.html; routes from the R2b contract (/admin/requests/categories, /admin/requests/routing,
// /requests, /requests/:id) where the mockups show /settings/... (contract wins). QA assumptions on markup the mockups do not draw:
// a question row added by "Add question" has controls labelled Question (or Label), Type, Required and a public-visibility
// checkbox; the routing page has a "Default queue" select with a button naming "default queue", and "Add rule" opening Category,
// Location (optional) and Team (or Route to) selects confirmed by "Add rule"/"Add"; a yes/no question is a radio group named by
// the question (or a select labelled by it). Routing labels avoid Cancel, Hold, Delete and Save (contract).

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const NAME = 'Avery Admin';
const REF = /[2-9A-HJKMNP-TV-Z]{4}-[2-9A-HJKMNP-TV-Z]{4}/;
const CATEGORY = `E2E Leak ${stamp}`;
const QUESTION = `Is water on the floor? ${stamp}`;
const QUESTION2 = `Which room? ${stamp}`;
const TEAM = `E2E plumbers ${stamp}`;

const sidebar = (page: Page) => page.getByRole('navigation', { name: 'Main navigation' });

async function openRequestsGroup(page: Page): Promise<void> {
  const group = sidebar(page).getByRole('button', { name: /^Requests/ }).first();
  if ((await group.getAttribute('aria-expanded')) === 'false') await group.click();
}

type CategoryView = { id: string; name: string; version: number; fields: { key: string; label: string; required: boolean }[] };

async function categoryByName(page: Page, name: string): Promise<CategoryView | undefined> {
  const list = await apiJson<unknown>(page, 'GET', '/api/v1/admin/requests/categories');
  expect(list.status).toBe(200);
  const hit = items<{ id: string; name: string }>(list.body).find((c) => c.name === name);
  if (!hit) return undefined;
  return (await apiJson<CategoryView>(page, 'GET', `/api/v1/admin/requests/categories/${hit.id}`)).body;
}

/** Adds one question row through "Add question" and fills its last row. */
async function addQuestion(form: Locator, label: string, type: RegExp, required: boolean): Promise<void> {
  // the new row is the next "Question N" group; wait for it (filling .last() before it renders hit the existing row - disclosed test edit R2b close)
  const rows = form.getByRole('group', { name: /^Question \d+$/ });
  const n = await rows.count();
  await form.getByRole('button', { name: /^Add question$/ }).click();
  await expect(rows).toHaveCount(n + 1);
  const row = rows.nth(n);
  await row.getByLabel(/^(Question|Label)/).fill(label);
  await selectByText(row.getByLabel(/^Type/), type);
  const req = row.getByRole('checkbox', { name: /^Required/ });
  if (required) await req.check();
  else await req.uncheck();
}

/** Answers a yes/no question: a radio group named by the question, else a select labelled by it. */
async function answerYesNo(form: Locator, question: string, answer: 'Yes' | 'No'): Promise<void> {
  const group = form.getByRole('radiogroup', { name: question }).or(form.getByRole('group', { name: question }));
  if (await group.count()) await group.first().getByRole('radio', { name: answer }).check();
  else await selectByText(form.getByLabel(question), new RegExp(`^${answer}$`));
}

/** Picks a place of the seeded site North Plant (earlier specs add sites; disclosed test edit R2b close), else the first place. */
async function chooseFirstLocation(field: Locator): Promise<void> {
  const opts = await field.locator('option').evaluateAll((os) => os.map((o) => ({ v: (o as HTMLOptionElement).value, t: o.textContent ?? '' })).filter((o) => o.v));
  expect(opts.length, 'in-scope locations are offered').toBeGreaterThan(0);
  await field.selectOption((opts.find((o) => o.t.includes('North Plant')) ?? opts[0]).v);
}

async function requestByRef(page: Page, ref: string): Promise<{ id: string; categoryName?: string; routedTeamName?: string; status: string } | undefined> {
  const res = await apiJson<{ items: { id: string; referenceCode: string; status: string; categoryName?: string; routedTeamName?: string }[] }>(
    page, 'GET', `/api/v1/requests?q=${encodeURIComponent(ref)}`);
  expect(res.status).toBe(200);
  return res.body.items.find((i) => i.referenceCode === ref);
}

let reference = '';

// ================================================================================================ 1. chained happy path

test('WRQ-11/WRQ-10 happy path: category with a required question (v1 -> v2), routing rule and default queue, a routed request in the queue and its detail', async ({ page }) => {
  test.setTimeout(300_000);
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  const site = await firstSite(page);
  const team = await teamNamed(page, TEAM, site.id); // set-up through the existing Teams API (not an R2b entity)
  await ensureSiteQueue(page, site.id);
  const main = page.getByRole('main');

  // ---- Request categories: add ----
  await openRequestsGroup(page);
  const catLink = sidebar(page).getByRole('link', { name: 'Request categories' });
  if (await catLink.count()) await catLink.click();
  else await page.goto('/admin/requests/categories');
  await expect(page).toHaveURL(/\/admin\/requests\/categories$/);
  await expect(page.getByRole('heading', { name: 'Request categories', level: 1 })).toBeVisible();
  for (const seed of ['Electrical', 'Plumbing or leak', 'Other']) await expect(main.getByRole('row').filter({ hasText: seed }).first()).toBeVisible();
  await main.getByRole('link', { name: /^Add category$/ }).or(main.getByRole('button', { name: /^Add category$/ })).first().click();
  await expect(page).toHaveURL(/\/admin\/requests\/categories\/new$/);
  const form = page.locator('form[data-ww-form="wrq-category-form"]');
  await form.getByLabel(/^Name/).fill(CATEGORY);
  await addQuestion(form, QUESTION, /Yes ?\/ ?No/i, true);
  await form.getByRole('button', { name: /^Save category$/ }).click();
  await expect(page.getByRole('status').first()).toBeVisible();
  // wait for the create to finish (the page moves to the new category's id); leaving earlier aborted the POST (disclosed test edit R2b close)
  await expect(page).toHaveURL(/\/admin\/requests\/categories\/[0-9a-f-]{36}$/, { timeout: 15_000 });
  await page.goto('/admin/requests/categories');
  await expect(main.getByRole('row').filter({ hasText: CATEGORY })).toBeVisible();
  const v1 = await categoryByName(page, CATEGORY);
  expect(v1?.version).toBe(1);
  expect(v1?.fields.find((f) => f.label === QUESTION)?.required).toBe(true);

  // ---- edit: a second question -> version 2 ----
  await main.getByRole('row').filter({ hasText: CATEGORY }).getByRole('link').first().click();
  await expect(page).toHaveURL(new RegExp(`/admin/requests/categories/${v1!.id}$`));
  await expect(form.getByLabel(/^Name/)).toHaveValue(CATEGORY);
  await addQuestion(form, QUESTION2, /Text/i, false);
  await form.getByLabel(/Version note/).fill('Added the room question');
  await form.getByRole('button', { name: /^Save category$/ }).click();
  await expect(page.getByText(/Version 2/).first()).toBeVisible();
  expect((await categoryByName(page, CATEGORY))?.version).toBe(2);

  // ---- Request routing: default queue + rule ----
  const routeLink = sidebar(page).getByRole('link', { name: 'Request routing' });
  if (await routeLink.count()) await routeLink.click();
  else await page.goto('/admin/requests/routing');
  await expect(page).toHaveURL(/\/admin\/requests\/routing$/);
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
  // routing is per site: the seeded site North Plant by name (earlier specs add sites; disclosed test edit R2b close)
  await selectByText(main.getByLabel(/^Site/).first(), /^North Plant/);
  await main.getByRole('button', { name: /^Add rule$/ }).click();
  await selectByText(main.getByLabel(/^Category/).last(), new RegExp(CATEGORY));
  await selectByText(main.getByLabel(/^(Team|Route to)/).last(), new RegExp(TEAM));
  await main.getByRole('button', { name: /^(Add rule|Add)$/ }).last().click();
  await expect(main.getByRole('row').filter({ hasText: CATEGORY }).filter({ hasText: TEAM })).toBeVisible();
  const rules = await apiJson<unknown>(page, 'GET', '/api/v1/admin/requests/routing-rules');
  expect(items<{ teamId: string; categoryId: string }>(rules.body).some((r) => r.teamId === team && r.categoryId === v1!.id)).toBe(true);
  await expect(main.getByText(/Cancel|Hold|Delete|Save/)).toHaveCount(0); // contract: routing labels avoid these words

  // ---- New request with the category ----
  await openRequestsGroup(page);
  await sidebar(page).getByRole('link', { name: 'New request' }).click();
  const add = page.locator('form[data-ww-form="wrq-staff-add"]');
  const what = `E2E routed leak ${stamp}`;
  await add.getByLabel(/^What is wrong\?/).fill(what);
  await chooseFirstLocation(add.getByLabel(/^Location/));
  await selectByText(add.getByLabel(/^Category/), new RegExp(CATEGORY));
  await expect(add.getByText(QUESTION).first()).toBeVisible(); // the category's question appears
  await answerYesNo(add, QUESTION, 'Yes');
  await add.getByRole('radio', { name: 'Soon' }).check();
  await add.getByRole('button', { name: /^Submit request$/ }).click();
  await expect.poll(async () => (await main.innerText()).match(REF)?.[0] ?? '').toMatch(REF);
  reference = (await main.innerText()).match(REF)![0];
  const stored = await requestByRef(page, reference);
  expect(stored?.status).toBe('new');
  expect(stored?.categoryName).toBe(CATEGORY);
  expect(stored?.routedTeamName).toBe(TEAM);

  // ---- the queue ----
  await openRequestsGroup(page);
  await sidebar(page).getByRole('link', { name: 'Requests', exact: true }).click();
  await expect(page).toHaveURL(/\/requests(\?.*)?$/);
  await expect(page.getByRole('heading', { name: 'Requests', level: 1 })).toBeVisible();
  const row = main.getByRole('row').filter({ hasText: reference });
  await expect(row).toBeVisible();
  await expect(row).toContainText(CATEGORY);
  await expect(row).toContainText(TEAM);

  // ---- the detail (read view) ----
  await row.getByRole('link').first().click();
  await expect(page).toHaveURL(new RegExp(`/requests/${stored!.id}$`));
  await expect(page.getByRole('heading', { level: 1 })).toContainText(reference);
  await expect(main.getByText(what).first()).toBeVisible();
  await expect(main.getByText(QUESTION).first()).toBeVisible();
  await expect(main.getByText(/^Yes$/).first()).toBeVisible();
  await expect(main.getByText(TEAM).first()).toBeVisible();
  await main.getByRole('tab', { name: /History/ }).click();
  await expect(main.getByRole('tabpanel').getByText(/New|Received|Submitted/).first()).toBeVisible();
  // R3 close (QA, disclosed test edit): the R2b "read view, no triage buttons" check (F36) is superseded by R3a, which adds the
  // triage actions to this detail by design; they are covered by run3-r3a.spec.ts
});

// ================================================================================================ negative (second category)

test('negative WRQ-11-AC1: New request with the category but the required question unanswered is refused there, nothing stored', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  const cat = await categoryByName(page, CATEGORY);
  expect(cat, 'the happy path created the category (serial order)').toBeTruthy();
  const before = (await apiJson<{ total: number }>(page, 'GET', `/api/v1/requests?categoryId=${cat!.id}`)).body.total;
  await page.goto('/requests/new');
  const add = page.locator('form[data-ww-form="wrq-staff-add"]');
  await add.getByLabel(/^What is wrong\?/).fill(`E2E unanswered ${stamp}`);
  await chooseFirstLocation(add.getByLabel(/^Location/));
  await selectByText(add.getByLabel(/^Category/), new RegExp(CATEGORY));
  await add.getByRole('button', { name: /^Submit request$/ }).click();
  await expect(add.getByText(/required|answer/i).first()).toBeVisible();
  await expect(page).toHaveURL(/\/requests\/new/);
  await expect(add.getByLabel(/^What is wrong\?/)).toHaveValue(`E2E unanswered ${stamp}`); // entries kept
  expect((await apiJson<{ total: number }>(page, 'GET', `/api/v1/requests?categoryId=${cat!.id}`)).body.total).toBe(before);
});

test('negative WRQ-11: the category form without a name is refused at the field and no category is stored', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  const count = async () => items((await apiJson<unknown>(page, 'GET', '/api/v1/admin/requests/categories')).body).length;
  const before = await count();
  await page.goto('/admin/requests/categories/new');
  const form = page.locator('form[data-ww-form="wrq-category-form"]');
  await form.getByRole('button', { name: /^Save category$/ }).click();
  await expect(form.getByLabel(/^Name/)).toHaveAttribute('aria-invalid', 'true');
  await expect(page).toHaveURL(/\/admin\/requests\/categories\/new$/);
  expect(await count()).toBe(before);
});

// ================================================================================================ @phone

test('@phone PEN-31-AC5, MOB-02-AC2: at 320 px the Operator sees only own requests on the queue, with no sideways scroll', async ({ page, browser }) => {
  test.setTimeout(240_000);
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  const site = await firstSite(page);
  const lk = await apiJson<{ locations: { id: string; siteId: string }[] }>(page, 'GET', '/api/v1/requests/lookups');
  const loc = lk.body.locations.find((l) => l.siteId === site.id) ?? lk.body.locations[0];
  const adminMade = await apiJson<{ referenceCode: string }>(page, 'POST', '/api/v1/requests', {
    siteId: loc.siteId, locationId: loc.id, description: `E2E admin's own ${stamp}`, suggestedUrgency: 'normal', safetyConcern: false,
  });
  expect(adminMade.status, JSON.stringify(adminMade.body)).toBe(201);

  const { ctx, op } = await operatorByBadge(page, browser);
  try {
    await op.setViewportSize({ width: 320, height: 640 });
    const opLk = await apiJson<{ locations: { id: string; siteId: string }[] }>(op, 'GET', '/api/v1/requests/lookups');
    const mine = await apiJson<{ referenceCode: string }>(op, 'POST', '/api/v1/requests', {
      siteId: opLk.body.locations[0].siteId, locationId: opLk.body.locations[0].id, description: `E2E forklift horn ${stamp}`, suggestedUrgency: 'normal', safetyConcern: false,
    });
    expect(mine.status, JSON.stringify(mine.body)).toBe(201);

    await op.goto('/requests');
    await expect(op.getByRole('heading', { level: 1 })).toBeVisible();
    await expect(op.getByText(mine.body.referenceCode).first()).toBeVisible();
    await expect(op.getByText(adminMade.body.referenceCode)).toHaveCount(0);
    await op.waitForLoadState('networkidle');
    await fitsWidth(op, 'Operator queue');
    const opened = op.getByRole('link', { name: new RegExp(mine.body.referenceCode) }).first();
    const box = await opened.boundingBox();
    expect(box?.height ?? 0, 'the row link is a thumb-sized target').toBeGreaterThanOrEqual(24);
    // the own-list API agrees (out-of-band)
    const list = await apiJson<{ items: { referenceCode: string }[] }>(op, 'GET', '/api/v1/requests?pageSize=200');
    expect(list.body.items.some((i) => i.referenceCode === adminMade.body.referenceCode)).toBe(false);
  } finally {
    await ctx.close();
  }
});

test('@phone WRQ-10-AC5: a reviewer applies "My teams" on the queue at 320 px: one column, only requests of their teams', async ({ page }) => {
  test.setTimeout(240_000);
  await signIn(page, 'acme', 'planner@acme.test', 'Pat Planner');
  await page.setViewportSize({ width: 320, height: 640 });
  await page.goto('/requests');
  await expect(page.getByRole('heading', { name: 'Requests', level: 1 })).toBeVisible();
  const myTeams = page.getByRole('checkbox', { name: /My teams/ }).or(page.getByLabel(/My teams/));
  await myTeams.first().check();
  const apply = page.getByRole('button', { name: /^Apply filters$/ });
  if (await apply.count()) await apply.click();
  await page.waitForLoadState('networkidle');
  await fitsWidth(page, 'queue with My teams');
  const filtered = await apiJson<{ items: { routedTeamName?: string | null }[] }>(page, 'GET', '/api/v1/requests?myTeams=true&pageSize=200');
  expect(filtered.status).toBe(200);
  expect(filtered.body.items.every((i) => i.routedTeamName === 'North Plant crew')).toBe(true); // Pat's only team (dev seed)
});

test('@phone WOM-40-AC5: a required number field on Add work order at 320 px: numeric keyboard, a failed save keeps the entries, then saves', async ({ page }) => {
  test.setTimeout(240_000);
  await signIn(page, 'acme', 'admin@acme.test', NAME);
  const label = 'E2E meter reading';
  const field = await woField(page, label, 'number');
  const inspection = await woType(page, /^Inspection/);
  const previous: Requirement[] = await requirements(page);
  await putRequirements(page, [...previous.filter((r) => !(r.definitionId === field && r.typeId === inspection)), { definitionId: field, typeId: inspection, requiredAt: 'create' }]);
  try {
    await page.setViewportSize({ width: 320, height: 640 });
    await page.goto('/work-orders/new');
    await expect(page.getByRole('heading', { name: 'Add work order', level: 1 })).toBeVisible();
    const form = page.locator('form[data-ww-form="wom-add"]');
    const title = `E2E inspection with reading ${stamp}`;
    await form.getByLabel(/^Title/).fill(title);
    await selectByText(form.getByLabel(/^Type/), /^Inspection/);
    await selectByText(form.getByLabel(/^Priority/), /Routine|Normal/);
    await chooseFirstLocation(form.getByLabel(/^Location/));
    await form.getByRole('radio', { name: 'Unplanned work' }).check(); // R7a F128/F133 (disclosed QA edit): planned or unplanned is required, no default (scr-wom-add a-plan2)
    const reading = form.getByLabel(new RegExp(`^${label}`));
    await expect(reading).toBeVisible();
    const kind = await reading.evaluate((el) => `${(el as HTMLInputElement).type}|${el.getAttribute('inputmode') ?? ''}`);
    expect(kind, 'number keyboard').toMatch(/^number\||\|(decimal|numeric)$/);
    await fitsWidth(page, 'Add work order with a custom field');

    await form.getByRole('button', { name: 'Save as Draft' }).click();
    await expect(reading).toHaveAttribute('aria-invalid', 'true');
    await expect(form.getByLabel(/^Title/)).toHaveValue(title); // typed values kept
    await reading.fill('1234.5');
    await form.getByRole('button', { name: 'Save as Draft' }).click();
    await expect(page.getByRole('heading', { level: 1, name: new RegExp(`^WO-\\d{6} ${title}$`) })).toBeVisible();
    await expect(page.getByRole('main').getByText(/1,?234\.5/).first()).toBeVisible();
  } finally {
    await page.setViewportSize({ width: 1280, height: 800 });
    await putRequirements(page, previous); // other specs create inspection orders without the field
  }
});
