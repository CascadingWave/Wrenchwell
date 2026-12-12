import { Browser, BrowserContext, Locator, Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { apiJson } from './support-r2a';
import { fitsWidth, items } from './support-r2b';

// Run 3 round R3b on the live stack (scripts/dev/stack.ps1 with the Worker), seeded organization acme: Avery Admin (approver),
// Pat Planner (planner, creator), Toni Tech (technician at North Plant; Refrigerant handling expired at seed time, so a type that
// requires it always warns). WOM-09 assignment and queue, WOM-11 qualification warning, WOM-34 approval, WOM-33a notices.
//   1. chained happy path (RV watch-run): Pat assigns Toni through the Assign page on an order whose type requires Refrigerant
//      handling: the warning names it, Pat acknowledges with a reason, Toni shows on the detail -> Toni picks an unassigned order
//      from the queue (API level: the phone My work screen is R4) and sees it assigned to them -> Pat submits an order of a type
//      that needs approval -> Avery sees the notice and decides Approve on the Approvals page -> the order is Approved.
//   2. the notification settings say email and in-app only, with a phone fallback for emergencies (WOM-33-AC4).
//   @phone (320 px): the detail with the assignee panel, no sideways scroll.
// Negative (second category, excluded from the RV watch-run): Assign with nobody chosen is refused at the field and the order
// stays unassigned; a decline without a reason is refused in the decision dialog and the order stays Pending approval.
// Selectors: design/ui-spec/scr-wom-assign.html ("Assign to", "I understand and want to assign anyway", "Reason to assign
// anyway", "Assign anyway", "Choose someone to assign"), scr-wom-approval.html ("Approvals", "Decide", decision "Approve" /
// "Reject and return to Draft" or "Decline", "Give a reason"), scr-wom-detail.html; form keys wom-assign and
// wom-approval-decision (contract F51). API shapes: backend Run3/R3bQa.cs B1-B12 (QA assumptions).
// QA assumptions on markup the mockups do not draw: the people picker offers each person as a checkbox labelled with their name
// (or a searchable combobox); the detail shows the assignee names as text in its assignee panel; the approval row shows the order
// number; a notice's subject names the order number.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const ADMIN = { email: 'admin@acme.test', name: 'Avery Admin' };
const PLANNER = { email: 'planner@acme.test', name: 'Pat Planner' };
const TECH = { email: 'ops@x.test', name: 'Toni Tech' };
const QUAL_TYPE = 'E2E R3b refrigerant work';
const APPROVAL_TYPE = 'E2E R3b approval needed';

const main = (page: Page) => page.getByRole('main');

async function as(browser: Browser, who: { email: string; name: string }, width?: number): Promise<{ ctx: BrowserContext; page: Page }> {
  const ctx = await browser.newContext({ baseURL: test.info().project.use.baseURL, ...(width ? { viewport: { width, height: 760 } } : {}) });
  const page = await ctx.newPage();
  await signIn(page, 'acme', who.email, who.name);
  return { ctx, page };
}

type TypeRow = { valueId: string; label: string; closeoutLevel: string | null; verificationRequired: boolean; approvalRequired: boolean; plannedDefault: boolean;
  regulated: boolean; active: boolean; rowVersion: number; requiredQualificationTypeIds?: string[] };

/** A work order type by label with the given approval flag and required qualifications (created once, kept across runs). */
async function ensureType(admin: Page, label: string, approvalRequired: boolean, requiredQualificationTypeIds: string[]): Promise<string> {
  const list = await apiJson<TypeRow[]>(admin, 'GET', '/api/v1/work-orders/settings/types');
  expect(list.status).toBe(200);
  const hit = list.body.find((t) => t.label === label);
  const body = { label, closeoutLevel: 'routine', verificationRequired: false, approvalRequired, plannedDefault: false, regulated: false, active: true, requiredQualificationTypeIds };
  if (!hit) {
    const made = await apiJson<TypeRow>(admin, 'POST', '/api/v1/work-orders/settings/types', { ...body, rowVersion: null });
    expect(made.status, JSON.stringify(made.body)).toBe(201);
    return made.body.valueId;
  }
  const put = await apiJson<TypeRow>(admin, 'PUT', `/api/v1/work-orders/settings/types/${hit.valueId}`, { ...body, rowVersion: hit.rowVersion });
  expect(put.status, JSON.stringify(put.body)).toBe(200);
  return hit.valueId;
}

async function qualificationType(admin: Page, name: string): Promise<string> {
  const res = await apiJson<unknown>(admin, 'GET', '/api/v1/qualification-types');
  expect(res.status).toBe(200);
  const t = items<{ id: string; name: string }>(res.body).find((q) => q.name === name);
  expect(t, `the seeded qualification type ${name}`).toBeTruthy();
  return t!.id;
}

type Lookups = { types: { valueId: string; label: string }[]; priorities: { valueId: string; code: string; label: string }[];
  sites: { id: string; name: string }[]; locations: { id: string; siteId: string }[] };

/** A work order at a North Plant location created through the API by the signed-in page's user; returns id and number. */
async function order(page: Page, title: string, typeLabel: RegExp, estimatedCost: number | null = null): Promise<{ id: string; number: string }> {
  const lk = await apiJson<Lookups>(page, 'GET', '/api/v1/work-orders/lookups');
  expect(lk.status).toBe(200);
  const site = lk.body.sites.find((s) => s.name === 'North Plant');
  expect(site, 'the seeded site North Plant is offered').toBeTruthy();
  const location = lk.body.locations.find((l) => l.siteId === site!.id);
  const type = lk.body.types.find((t) => typeLabel.test(t.label));
  expect(type, `a type matching ${typeLabel}`).toBeTruthy();
  const priority = lk.body.priorities.find((p) => p.code === 'routine') ?? lk.body.priorities[0];
  const made = await apiJson<{ id: string; number: string }>(page, 'POST', '/api/v1/work-orders', {
    title, typeId: type!.valueId, priorityId: priority.valueId, locationId: location!.id, assetIds: [], estimatedCost,
  });
  expect(made.status, JSON.stringify(made.body)).toBe(201);
  return { id: made.body.id, number: made.body.number };
}

async function view(page: Page, id: string): Promise<Record<string, unknown> & { status: string; rowVersion: number }> {
  const res = await apiJson<Record<string, unknown> & { status: string; rowVersion: number }>(page, 'GET', `/api/v1/work-orders/${id}`);
  expect(res.status, JSON.stringify(res.body)).toBe(200);
  return res.body;
}

async function move(page: Page, id: string, transition: string): Promise<void> {
  const res = await apiJson(page, 'POST', `/api/v1/work-orders/${id}/transitions`, { transition, rowVersion: (await view(page, id)).rowVersion });
  expect(res.status, JSON.stringify(res.body)).toBe(200);
}

async function userId(admin: Page, fullName: string): Promise<string> {
  const users = await apiJson<{ items: { id: string; fullName: string }[] }>(admin, 'GET', '/api/v1/users?pageSize=200');
  const u = users.body.items.find((x) => x.fullName === fullName);
  expect(u, fullName).toBeTruthy();
  return u!.id;
}

/** The assignee names of the order view (B12: "assignees" of active rows). */
async function assignees(page: Page, id: string): Promise<string[]> {
  const v = await view(page, id);
  return ((v['assignees'] as { name: string }[] | undefined) ?? []).map((a) => a.name);
}

async function unassigned(page: Page): Promise<string[]> {
  const res = await apiJson<{ items: { id: string }[] }>(page, 'GET', '/api/v1/work-orders?unassigned=true&pageSize=200');
  expect(res.status, JSON.stringify(res.body)).toBe(200);
  return res.body.items.map((i) => i.id);
}

/**
 * Chooses a person in the people picker (wo-assign: checkboxes labelled with names, loaded after the page opens; a "Find a
 * person" box appears above eight people). R3 close (QA, disclosed test edit): waits for the list instead of counting at once.
 */
async function choosePerson(form: Locator, name: string): Promise<void> {
  const box = form.getByRole('checkbox', { name: new RegExp(`^${name}`) });
  const find = form.getByLabel(/^Find a person/);
  await expect(box.or(find).first()).toBeVisible();
  if (await find.isVisible()) await find.fill(name);
  await box.first().check();
}

// ================================================================================================ 1. chained happy path

test('WOM-09/11/34/33 chain: assign with a qualification warning -> technician picks from the queue -> approval decided on the Approvals page', async ({ page, browser }) => {
  test.setTimeout(420_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const refrigerant = await qualificationType(page, 'Refrigerant handling');
  await ensureType(page, QUAL_TYPE, false, [refrigerant]);
  await ensureType(page, APPROVAL_TYPE, true, []);
  const pat = await as(browser, PLANNER);
  const toni = await as(browser, TECH);
  try {
    const p = pat.page;

    // ---- 1. Pat assigns Toni through the Assign page: the warning names the expired qualification; acknowledged with a reason ----
    const a = await order(p, `E2E R3b recharge chiller ${stamp}`, new RegExp(QUAL_TYPE));
    await move(p, a.id, 'approve');
    await p.goto(`/work-orders/${a.id}`);
    await main(p).getByRole('link', { name: /^Assign/ }).or(main(p).getByRole('button', { name: /^Assign/ })).first().click();
    await expect(p).toHaveURL(new RegExp(`/work-orders/${a.id}/assign$`));
    await expect(p.getByRole('heading', { level: 1, name: /Assign/ })).toBeVisible();
    const form = p.locator('form[data-ww-form="wom-assign"]');
    await choosePerson(form, TECH.name);
    await expect(form.getByText(/Refrigerant handling/).first()).toBeVisible();
    await expect(form.getByText(/expired/i).first()).toBeVisible();
    await form.getByRole('checkbox', { name: /I understand and want to assign anyway/ }).check();
    await form.getByLabel(/^Reason to assign anyway/).fill('Only refrigerant-trained person on shift; supervisor present');
    await form.getByRole('button', { name: /^Assign anyway$/ }).click();
    await expect(p).toHaveURL(new RegExp(`/work-orders/${a.id}$`));
    await expect(main(p).getByText(TECH.name).first()).toBeVisible();
    expect(await assignees(p, a.id)).toContain(TECH.name);

    // ---- 2. Toni picks an unassigned order from the queue (API level) and sees it assigned to them ----
    const b = await order(p, `E2E R3b grease conveyor ${stamp}`, /Routine/);
    await move(p, b.id, 'approve');
    const t = toni.page;
    expect(await unassigned(t)).toContain(b.id);
    const picked = await apiJson(t, 'POST', `/api/v1/work-orders/${b.id}/pick`, { rowVersion: (await view(t, b.id)).rowVersion });
    expect(picked.status, JSON.stringify(picked.body)).toBe(200);
    expect(await unassigned(t)).not.toContain(b.id);
    await t.goto(`/work-orders/${b.id}`);
    await expect(main(t).getByText(TECH.name).first()).toBeVisible();

    // ---- 3. approval: Pat submits; Avery is notified and approves on the Approvals page ----
    const c = await order(p, `E2E R3b replace roof fan ${stamp}`, new RegExp(APPROVAL_TYPE), 4200);
    await move(p, c.id, 'submit');
    expect((await view(p, c.id)).status).toBe('pending_approval');
    await page.goto('/notifications');
    await expect(main(page).getByText(new RegExp(c.number)).first()).toBeVisible();
    await page.goto('/work-orders/approvals');
    await expect(page.getByRole('heading', { level: 1, name: 'Approvals' })).toBeVisible();
    const row = main(page).getByRole('row').filter({ hasText: c.number });
    await expect(row).toBeVisible();
    await expect(row).toContainText(/4,?200\.00/);
    await row.getByRole('button', { name: /^Decide/ }).click();
    const dialog = page.getByRole('dialog');
    const decision = dialog.locator('form[data-ww-form="wom-approval-decision"]');
    await expect(decision).toBeVisible();
    await decision.getByRole('radio', { name: /^Approve$/ }).check();
    await dialog.getByRole('button', { name: /^Approve$/ }).last().click();
    await expect(dialog).toBeHidden();
    await expect(main(page).getByRole('row').filter({ hasText: c.number })).toHaveCount(0);
    await expect.poll(async () => (await view(page, c.id)).status, { timeout: 20_000 }).toBe('approved');
    await page.goto(`/work-orders/${c.id}`);
    await expect(page.getByRole('heading', { name: /^Status: Approved/ })).toBeVisible();
  } finally {
    await pat.ctx.close();
    await toni.ctx.close();
  }
});

// ================================================================================================ 2. settings say no push

test('WOM-33-AC4: the notification settings state email and in-app only, with a phone fallback, and offer no push control', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  await page.goto('/account/notifications');
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
  await expect(main(page).getByText(/email and in-app/i).first()).toBeVisible();
  await expect(main(page).getByText(/phone/i).first()).toBeVisible();
  await expect(main(page).getByRole('checkbox', { name: /push/i })).toHaveCount(0);
});

// ================================================================================================ @phone

test('@phone WOM-09/WOM-33-AC5: at 320 px the work order detail shows the assignee panel with no sideways scroll', async ({ page, browser }) => {
  test.setTimeout(240_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const o = await order(page, `E2E R3b phone detail ${stamp}`, /Routine/);
  await move(page, o.id, 'approve');
  const assigned = await apiJson(page, 'POST', `/api/v1/work-orders/${o.id}/assignments`, {
    userIds: [await userId(page, TECH.name)], teamId: null, acknowledgeWarnings: false, reason: null,
  });
  expect(assigned.status, JSON.stringify(assigned.body)).toBe(200);
  const toni = await as(browser, TECH, 320);
  try {
    await toni.page.goto(`/work-orders/${o.id}`);
    await expect(main(toni.page).getByText(o.number).first()).toBeVisible();
    await expect(main(toni.page).getByText(TECH.name).first()).toBeVisible();
    await fitsWidth(toni.page, 'work order detail with the assignee panel');
  } finally {
    await toni.ctx.close();
  }
});

// ================================================================================================ negative (second category)

test('negative WOM-09: Assign with nobody chosen is refused at the field and the order stays in the unassigned queue', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const o = await order(page, `E2E R3b assign negative ${stamp}`, /Routine/);
  await move(page, o.id, 'approve');
  await page.goto(`/work-orders/${o.id}/assign`);
  const form = page.locator('form[data-ww-form="wom-assign"]');
  await expect(form).toBeVisible();
  await form.getByRole('button', { name: /^Assign( anyway| to team)?$/ }).first().click();
  await expect(page.getByText(/Choose someone to assign/).first()).toBeVisible();
  await expect(page).toHaveURL(new RegExp(`/work-orders/${o.id}/assign$`));
  expect(await assignees(page, o.id)).toEqual([]);
  expect(await unassigned(page)).toContain(o.id);
});

test('negative WOM-34: a decline without a reason is refused in the decision dialog and the order stays Pending approval', async ({ page, browser }) => {
  test.setTimeout(240_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  await ensureType(page, APPROVAL_TYPE, true, []);
  const pat = await as(browser, PLANNER);
  try {
    const o = await order(pat.page, `E2E R3b decline negative ${stamp}`, new RegExp(APPROVAL_TYPE), 900);
    await move(pat.page, o.id, 'submit');
    await page.goto('/work-orders/approvals');
    const row = main(page).getByRole('row').filter({ hasText: o.number });
    await row.getByRole('button', { name: /^Decide/ }).click();
    const dialog = page.getByRole('dialog');
    await dialog.getByRole('radio', { name: /^(Decline|Reject and return to Draft)/ }).check();
    await dialog.getByRole('button', { name: /^(Decline|Reject)/ }).last().click();
    await expect(dialog.getByText(/Give a reason/).first()).toBeVisible();
    expect((await view(page, o.id)).status).toBe('pending_approval');
  } finally {
    await pat.ctx.close();
  }
});
