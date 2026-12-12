import { readFileSync } from 'node:fs';
import { Locator, Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { apiJson } from './support-r2a';
import { fitsWidth, selectByText } from './support-r2b';
import { cwp01 } from './support-r4a';
import { ADMIN, TECH, as, main, userId } from './support-r4b';
import { addTimeViaApi, woView } from './support-r6a';
import { closedOrder, inProgressOrder } from './support-r6b';

// Run 3 round R7a on the live stack (scripts/dev/stack.ps1), seeded organization acme: Avery Admin (planner work) and Toni Tech (technician).
// WOM-37 list search, filters, saved view and bulk; WOM-38 print view and CSV; WOM-39 QR deep link; WOM-07 planned radio; WOM-44 import.
//   1. chained happy path (RV watch-run): add an order through scr-wom-add with "Planned work" (its title starts with =1+1) -> the list finds
//      it by search + status filter -> save the view "My open E2E" and reopen it -> Export CSV downloads a file where the title is
//      neutralised as '=1+1 (UTF-8 BOM) -> select it and a Closed order, bulk Change priority: the result page lists one applied and the
//      Closed one skipped with its reason (out-of-band: priorities) -> the print view of an In progress order shows time, parts, the QR code
//      and "Not closed - working copy" -> /w/<code> opens the order; an unknown code shows "not found".
//   2. WOM-39-AC4: a signed-out technician opens /w/<code>, signs in and lands on the order (not the home page); AC5: a Closed order's link
//      shows the Closed status first and no execute action.
//   3. WOM-44: import 3 historical orders through the wizard (dry run, commit); out-of-band: 3 imported, Closed. Skipped when WOM-44 is
//      deferred (WW_R7A_SKIP_IMPORT=1).
//   4. R6 regression: a Closed order's print view still shows the sealed copy and no working-copy mark.
//   @phone (320 x 640): the list renders as cards with status and due date, no sideways scroll, no bulk controls (WOM-37-AC5); the print
//   view offers Print and no Export without export permission (WOM-38-AC5, technician).
// Negative (second category, excluded from the RV watch-run): Save as Draft without choosing planned or unplanned shows the error at the
// radio group and stores nothing; bulk with nothing selected offers no Apply.
// Selectors: design/ui-spec/scr-wom-list.html ("Search", "Filter: status", "Apply filters", "Export CSV", "Bulk actions"), scr-wom-bulk.html
// ("Action", "Change priority", "New priority", "Apply to N work orders", "Applied to 1 of 2 work orders", "Bulk results", "Skipped"),
// scr-wom-print.html ("Print", QR image), scr-wom-add.html ("Planned or unplanned", "Planned work", "Unplanned work"), the shell's saved
// filters (ww-saved-filters: "Saved filters"/"Save filter"/"Name this filter"; the mockup says "Saved views"/"Save view" - either is
// accepted), the R5a import wizard. QA assumptions: a row's select checkbox is named with the order number; the QR is an image (img or svg)
// whose accessible name contains "QR"; the /w/:code not-found page says "Work order not found or no access" (spec 7.10).

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const LOCATION = /North Plant \/ Building A \/ Floor 1 \/ Pump room/;
const FORMULA_TITLE = `=1+1 E2E R7a ${stamp}`;

async function lookups(page: Page): Promise<{ types: { valueId: string; code: string }[]; priorities: { valueId: string; code: string; label?: string }[] }> {
  const lk = await apiJson<{ types: { valueId: string; code: string }[]; priorities: { valueId: string; code: string; label?: string }[] }>(page, 'GET', '/api/v1/work-orders/lookups');
  expect(lk.status).toBe(200);
  return lk.body;
}

async function listTotal(page: Page, query: string): Promise<number> {
  const r = await apiJson<{ total: number }>(page, 'GET', `/api/v1/work-orders?${query}`);
  expect(r.status).toBe(200);
  return r.body.total;
}

const addForm = (page: Page) => page.locator('form[data-ww-form="wom-add"]');
const savedSelect = (page: Page) => main(page).getByLabel(/^Saved (views|filters)/);
const rowSelect = (page: Page, number: string): Locator => main(page).getByRole('checkbox', { name: new RegExp(number) });

async function fillAdd(page: Page, title: string): Promise<void> {
  await page.goto('/work-orders/new');
  await expect(page.getByRole('heading', { name: 'Add work order', level: 1 })).toBeVisible();
  const form = addForm(page);
  await form.getByLabel(/^Title/).fill(title);
  await selectByText(form.getByLabel(/^Type/), /Corrective/);
  await selectByText(form.getByLabel(/^Priority/), /Routine|Normal/);
  await selectByText(form.getByLabel(/^Location/), LOCATION);
}

// ================================================================================================ 1. chained happy path

test('WOM-07/37/38/39 chain: add with Planned work -> search and filter -> saved view -> CSV neutralised -> bulk priority with a skip -> print -> QR link', async ({ page, browser }) => {
  test.setTimeout(480_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const toniId = await userId(page, TECH.name);
  const toni = await as(browser, TECH);
  try {
    // ---- WOM-07-AC1: the add form's required planned/unplanned choice ----
    await fillAdd(page, FORMULA_TITLE);
    const group = addForm(page).getByRole('group', { name: /Planned or unplanned/ });
    await expect(group.getByRole('radio', { name: 'Planned work', exact: true })).not.toBeChecked();
    await expect(group.getByRole('radio', { name: 'Unplanned work' })).not.toBeChecked(); // no default (F128)
    await group.getByRole('radio', { name: 'Planned work', exact: true }).check();
    await addForm(page).getByRole('button', { name: 'Save as Draft' }).click();
    await expect(page).toHaveURL(/\/work-orders\/[0-9a-f-]{36}$/);
    const id = new URL(page.url()).pathname.split('/').pop()!;
    const created = await woView(page, id);
    await expect(main(page).getByText('Planned work', { exact: true }).first()).toBeVisible();
    const api = await apiJson<{ plannedWork: boolean; qrCode: string }>(page, 'GET', `/api/v1/work-orders/${id}`);
    expect(api.body.plannedWork).toBe(true);

    // ---- WOM-37-AC1: search + status filter on the server ----
    await page.goto('/work-orders');
    await main(page).getByLabel(/^Search/).fill(`E2E R7a ${stamp}`);
    await selectByText(main(page).getByLabel(/^Filter: status/), /^Draft$/);
    await main(page).getByRole('button', { name: 'Apply filters' }).click();
    const table = main(page).getByRole('table');
    await expect(table.getByRole('link', { name: created.number })).toBeVisible();
    await expect(table.locator('tbody tr')).toHaveCount(1);

    // ---- saved view "My open E2E" (F121), then reopened from a clean list ----
    const viewName = `My open E2E ${stamp}`;
    await main(page).getByRole('button', { name: /^Save (view|filter)$/ }).click();
    await main(page).getByLabel(/^Name this (view|filter)/).fill(viewName);
    await main(page).getByRole('button', { name: /^Save$/ }).click();
    await page.goto('/work-orders');
    await savedSelect(page).selectOption({ label: viewName });
    await expect(main(page).getByRole('table').getByRole('link', { name: created.number })).toBeVisible();
    await expect(main(page).getByRole('table').locator('tbody tr')).toHaveCount(1);
    await expect(main(page).getByLabel(/^Search/)).toHaveValue(`E2E R7a ${stamp}`);

    // ---- WOM-38-AC2: Export CSV downloads the filtered rows, the =1+1 title neutralised ----
    const [download] = await Promise.all([page.waitForEvent('download'), main(page).getByRole('button', { name: /^Export CSV$/ }).or(main(page).getByRole('link', { name: /^Export CSV$/ })).click()]);
    expect(download.suggestedFilename()).toMatch(/\.csv$/);
    const bytes = readFileSync((await download.path())!);
    expect([bytes[0], bytes[1], bytes[2]], 'UTF-8 byte-order mark').toEqual([0xef, 0xbb, 0xbf]);
    const csv: string = bytes.subarray(3).toString('utf8');
    expect(csv).toContain(`'${FORMULA_TITLE}`);
    expect(csv.split(/\r?\n/).some((line) => line.split(',').some((cell) => cell.replace(/^"/, '').startsWith('=1+1')))).toBe(false);
    expect(csv).toContain(created.number);

    // ---- WOM-37-AC3: bulk Change priority on the new order and a Closed one: one applied, the Closed one skipped with its reason ----
    const closed = await closedOrder(page, toni.page, toniId, `E2E R7a closed ${stamp}`);
    await page.goto('/work-orders');
    await main(page).getByLabel(/^Search/).fill(stamp);
    await main(page).getByRole('button', { name: 'Apply filters' }).click();
    await rowSelect(page, created.number).check();
    await rowSelect(page, closed.number).check();
    await main(page).getByRole('button', { name: /Bulk actions/ }).or(main(page).getByRole('link', { name: /Bulk actions/ })).click();
    await expect(page.getByRole('heading', { name: 'Bulk actions', level: 1 })).toBeVisible();
    await selectByText(main(page).getByLabel(/^Action/), /Change priority/);
    await selectByText(main(page).getByLabel(/^New priority/), /Emergency/);
    await main(page).getByRole('button', { name: /^Apply to 2 work orders$/ }).click();
    await expect(main(page).getByText('Applied to 1 of 2 work orders')).toBeVisible();
    const results = main(page).getByRole('table', { name: /Bulk results/ });
    await expect(results.getByRole('row', { name: new RegExp(closed.number) })).toContainText(/Skipped/);
    await expect(results.getByRole('row', { name: new RegExp(closed.number) })).toContainText(/Closed/);
    const lk = await lookups(page);
    const emergency = lk.priorities.find((p) => p.code === 'emergency')!;
    expect((await apiJson<{ priorityId: string }>(page, 'GET', `/api/v1/work-orders/${id}`)).body.priorityId).toBe(emergency.valueId);
    expect((await apiJson<{ priorityId: string }>(page, 'GET', `/api/v1/work-orders/${closed.id}`)).body.priorityId).not.toBe(emergency.valueId);

    // ---- WOM-38-AC1 / F125: the print view of an In progress order shows time, parts, the QR code and the working-copy mark ----
    const working = await inProgressOrder(page, toni.page, toniId, `E2E R7a print ${stamp}`);
    await addTimeViaApi(toni.page, working.id, 1.5);
    const part = await apiJson(toni.page, 'POST', `/api/v1/work-orders/${working.id}/part-lines`,
      { workOrderAssetId: null, itemRef: null, description: `Seal kit ${stamp}`, quantity: 2, unit: 'each', unitCostUsd: null, nonCatalogue: false });
    expect(part.status).toBeLessThan(300);
    await page.goto(`/work-orders/${working.id}/print`);
    await expect(page.getByRole('heading', { level: 1 })).toContainText(working.number);
    await expect(main(page).getByText('Not closed - working copy')).toBeVisible();
    await expect(main(page).getByRole('heading', { name: /^Time/ })).toBeVisible();
    await expect(main(page).getByText(/1\.5/).first()).toBeVisible();
    await expect(main(page).getByRole('heading', { name: /^Parts/ })).toBeVisible();
    await expect(main(page).getByText(`Seal kit ${stamp}`)).toBeVisible();
    await expect(main(page).getByRole('img', { name: /QR/ })).toBeVisible();
    await expect(main(page).getByRole('button', { name: /^Print$/ })).toBeVisible();

    // ---- WOM-39-AC1: /w/<code> opens the order; an unknown code shows not found ----
    const code = (await apiJson<{ qrCode: string }>(page, 'GET', `/api/v1/work-orders/${working.id}`)).body.qrCode;
    expect(code).toMatch(/^[A-Za-z0-9_-]{12}$/);
    await page.goto(`/w/${code}`);
    await expect(page).toHaveURL(new RegExp(`/work-orders/${working.id}$`));
    await expect(page.getByRole('heading', { level: 1 })).toContainText(working.number);
    await page.goto('/w/ZZZZZZZZZZZZ');
    await expect(main(page).getByText(/Work order not found or no access/)).toBeVisible();
    await expect(main(page).getByText(working.number)).toHaveCount(0);
  } finally {
    await toni.ctx.close();
  }
});

// ================================================================================================ 2. QR sign-in return and Closed first

test('WOM-39-AC4/AC5: a signed-out technician opens the link, signs in and lands on the order; a Closed order shows Closed first', async ({ page, browser }) => {
  test.setTimeout(300_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const toniId = await userId(page, TECH.name);
  const toni = await as(browser, TECH);
  try {
    const open = await inProgressOrder(page, toni.page, toniId, `E2E R7a qr open ${stamp}`);
    const closed = await closedOrder(page, toni.page, toniId, `E2E R7a qr closed ${stamp}`);
    const openCode = (await apiJson<{ qrCode: string }>(page, 'GET', `/api/v1/work-orders/${open.id}`)).body.qrCode;
    const closedCode = (await apiJson<{ qrCode: string }>(page, 'GET', `/api/v1/work-orders/${closed.id}`)).body.qrCode;

    const ctx = await browser.newContext({ baseURL: test.info().project.use.baseURL });
    const fresh = await ctx.newPage();
    try {
      await signIn(fresh, 'acme', TECH.email, TECH.name, undefined, { from: `/w/${openCode}` });
      await expect(fresh).toHaveURL(new RegExp(`/(work|work-orders)/${open.id}$`)); // not the home page
      await expect(main(fresh).getByText(open.number).first()).toBeVisible(); // the execute screen's heading is the title; the number is on the page (disclosed edit, R7)

      await fresh.goto(`/w/${closedCode}`);
      await expect(fresh).toHaveURL(new RegExp(`/work-orders/${closed.id}$`));
      const firstStatus = main(fresh).getByText(/Closed/).first();
      await expect(firstStatus).toBeVisible();
      await expect(main(fresh).getByRole('button', { name: /^(Start|Complete|Start work)$/ })).toHaveCount(0);
    } finally {
      await ctx.close();
    }
  } finally {
    await toni.ctx.close();
  }
});

// ================================================================================================ 3. WOM-44 import

test('WOM-44: import 3 historical orders through the wizard (dry run, commit); they arrive Closed and imported', async ({ page }) => {
  test.skip(process.env['WW_R7A_SKIP_IMPORT'] === '1', 'WOM-44 deferred (F130)');
  test.setTimeout(240_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const asset = await cwp01(page);
  const shortCode = (await apiJson<{ shortCode: string }>(page, 'GET', `/api/v1/assets/${asset.id}`)).body.shortCode;
  const prefix = `E2E-${stamp.toUpperCase()}`;
  const header = 'legacy_number,title,description,assets,location,type,priority,final_status,requested_at,completed_at,closed_at,total_cost';
  const lines = [1, 2, 3].map((i) => `${prefix}-${i},Historic belt change ${stamp} ${i},Replaced belt,${shortCode},,corrective,routine,closed,2025-03-01,2025-03-02,2025-03-03,120.00`);

  await page.goto('/work-orders/import');
  await expect(page.getByRole('heading', { level: 1 })).toContainText(/Import/);
  const template = page.getByLabel(/^Choose template/);
  // the wizard always starts at the template step; wait for it (isVisible() does not wait - a race; disclosed edit, R7)
  await expect(template).toBeVisible();
  await expect(template.locator('option').filter({ hasText: /Work order/ })).toHaveCount(1);
  await selectByText(template, /Work order/);
  await page.locator('.ww-formfoot').getByRole('button', { name: 'Next', exact: true }).click();
  await page.getByLabel(/^(Upload CSV|CSV file)/).setInputFiles({ name: `history-${stamp}.csv`, mimeType: 'text/csv', buffer: Buffer.from([header, ...lines].join('\n') + '\n', 'utf8') });
  const next = page.locator('.ww-formfoot').getByRole('button', { name: 'Next', exact: true });
  await next.click();
  await expect(page.getByRole('heading', { name: /Choose mode/ })).toBeVisible(); // always a step; isVisible() did not wait (disclosed edit, R7)
  await next.click();
  await page.getByRole('button', { name: 'Run dry run' }).click();
  await expect(page.getByText(/Dry run: 3 to create/)).toBeVisible();
  expect(await listTotal(page, `q=${encodeURIComponent(prefix)}&imported=true`)).toBe(0); // the dry run writes nothing
  await next.click();
  await page.getByRole('button', { name: 'Commit batch' }).click();
  await expect(page.getByRole('heading', { name: /^Import batch IMP-/, level: 1 })).toBeVisible();

  const imported = await apiJson<{ total: number; items: { id: string; status: string; imported: boolean }[] }>(page, 'GET',
    `/api/v1/work-orders?q=${encodeURIComponent(`Historic belt change ${stamp}`)}&imported=true&pageSize=10`);
  expect(imported.body.total).toBe(3);
  expect(imported.body.items.every((i) => i.status === 'closed' && i.imported)).toBe(true);
  await page.goto(`/work-orders/${imported.body.items[0].id}`);
  await expect(main(page).getByText(/Imported[ ,-]+unsigned/).first()).toBeVisible();
});

// ================================================================================================ 4. R6 regression

test('R6 regression: a Closed order print view still shows the sealed copy and no working-copy mark', async ({ page, browser }) => {
  test.setTimeout(240_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const toniId = await userId(page, TECH.name);
  const toni = await as(browser, TECH);
  try {
    const closed = await closedOrder(page, toni.page, toniId, `E2E R7a sealed print ${stamp}`, { hours: 1 });
    await page.goto(`/work-orders/${closed.id}/print`);
    await expect(page.locator('[data-ww-sealed]')).toBeVisible();
    await expect(main(page).getByText('Not closed - working copy')).toHaveCount(0);
    await expect(main(page).getByRole('img', { name: /QR/ })).toBeVisible();
  } finally {
    await toni.ctx.close();
  }
});

// ================================================================================================ negative (excluded from the RV watch-run)

test('negative WOM-07-AC1: Save as Draft without planned or unplanned shows the error at the radio group and stores nothing', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const title = `E2E R7a no planned choice ${stamp}`;
  await fillAdd(page, title);
  await addForm(page).getByRole('button', { name: 'Save as Draft' }).click();
  await expect(addForm(page).getByText('Choose planned or unplanned work.')).toBeVisible();
  await expect(page).toHaveURL(/\/work-orders\/new$/);
  expect(await listTotal(page, `q=${encodeURIComponent(title)}`)).toBe(0); // out-of-band: nothing persisted
});

test('negative WOM-37: the bulk page with nothing selected offers no Apply and says so', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  await page.goto('/work-orders/bulk');
  await expect(main(page).getByText(/No work orders selected/)).toBeVisible();
  await expect(main(page).getByRole('button', { name: /^Apply to/ })).toHaveCount(0);
});

// ================================================================================================ @phone

test('@phone WOM-37-AC5 / WOM-38-AC5 at 320 px: list cards with status and due, no bulk; the technician print view offers Print and no Export', async ({ browser }) => {
  test.setTimeout(240_000);
  const admin = await as(browser, ADMIN);
  const toni = await as(browser, TECH, 320);
  try {
    const toniId = await userId(admin.page, TECH.name);
    const o = await inProgressOrder(admin.page, toni.page, toniId, `E2E R7a phone ${stamp}`);
    const ph = toni.page;
    await ph.goto('/work-orders');
    await main(ph).getByLabel(/^Search/).fill(`E2E R7a phone ${stamp}`);
    await main(ph).getByRole('button', { name: 'Apply filters' }).click();
    await expect(main(ph).getByText(o.number).first()).toBeVisible();
    await expect(main(ph).getByText(/In progress/).filter({ visible: true }).first()).toBeVisible();
    await expect(main(ph).getByRole('button', { name: /Bulk actions/ })).toHaveCount(0);
    await expect(main(ph).getByRole('checkbox', { name: new RegExp(o.number) })).toHaveCount(0);
    await expect(main(ph).getByRole('button', { name: /^Export CSV$/ })).toHaveCount(0); // a technician has no work_orders.export
    await fitsWidth(ph, 'work order list at 320 px');

    await ph.goto(`/work-orders/${o.id}/print`);
    await expect(main(ph).getByRole('button', { name: /^Print$/ })).toBeVisible();
    await expect(main(ph).getByText(/Export/)).toHaveCount(0);
    await fitsWidth(ph, 'print view at 320 px');
  } finally {
    await toni.ctx.close();
    await admin.ctx.close();
  }
});
