import { readFileSync } from 'node:fs';
import { Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { firstSite, fitsWidth, selectByText } from './support-r2b';
import { as } from './support-r4b';
import {
  ADMIN, TECH, action, adjustDialog, asPerson, auditor, cellUnder, chooseBin, chooseMode, createPart, createStoreroom, esc, fillReason, ledger,
  locations, main, openPartsGroup, openTab, part, partForm, partRows, partStock, qty, receive, requester, reverseDialog, roomForm, rows, rowWith,
  searchParts, secondAdmin, setNegativeStock, settings, settingsPanel, sidebar, storeroomUser, watch,
} from './support-run5a';

// Run 5 round R1b (parts, storerooms, stock ledger; INV-01, 06-12, CO-R5-1) on the live stack, seeded organization acme. Written by QA
// BEFORE the frontend exists, against the binding contract r1_design.md sections 4 and 10 (routes, menu, visible labels, form keys) and the
// backend as built (InventoryEndpoints.cs). Avery Admin (Administrator, all sites, view_costs) sets data up through the product API; people
// of other roles are invited per run (support-run5a.ts). Every page counts failed requests (response >= 400, requestfailed) and attaches the
// count; only the deliberately refused requests of a negative test are allow-listed (method, path, status).
//   1. chained happy path (RV watch-run, one browser session, Administrator): menu Parts -> New part (prt-form: Part number, Description,
//      Base unit, Save) -> the list shows it with its P- code -> Storerooms -> New storeroom (stk-room) -> bin MAIN shown -> part detail,
//      Stock by bin -> Post a movement (stk-adjust: Receive without PO, Bin, Quantity 12, Reason, Post transaction) -> list On hand 12 ->
//      Stock (ledger) shows the receive -> Print labels -> the print view shows the part number and the P- code.
// Desktop, each its own data: duplicate number by case (negative), Storeroom user creates a storeroom (MAIN), menu by permission, Technician
// gets no refusal from the Parts menu items, scrap above on hand refused (negative), reverse from a ledger row, cost column by view_costs,
// Auditor CSV export, retire with stock refused (negative), negative-stock setting by two administrators (restored afterwards).
// @phone (320 px set in the test): /p/<code> shows the part with stock by bin without sideways scroll; the adjust dialog fits 320 px.
// No weekday or clock dependence: no date filters, no times asserted.
// Selector assumptions (the builder must honour them; listed in the QA report): headings h1 "Parts", "New part", "Storerooms and bins",
// "Stock movements"; the detail h1 contains the part number; menu group button "Parts" with links Parts / Storerooms / Stock; forms carry
// data-ww-form prt-form, stk-room, stk-adjust, stk-reverse, stk-settings; the storeroom form has fields labelled Site (when more than one
// site), Code and Name; the adjust dialog has radios (or tabs) Receive without PO / Adjust / Scrap and fields Bin (select whose option text
// carries the storeroom code and the bin code), Quantity, Reason; the reverse dialog has Reason; the settings panel has a checkbox "Allow
// negative stock", a Reason field and a Save button; Retire part opens a dialog with Reason and a confirming "Retire part" (or retires at
// once); the list is a table with an "On hand" column and, with view_costs only, a column whose header contains "cost"; the label view is an
// iframe (srcdoc) of the server HTML; errors show the server's detail text.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const STAMP = stamp.toUpperCase();
const PARTS = /\/api\/v1\/parts$/;

/** The North Plant id (seeded site; the Storeroom user's only site). */
async function north(page: Page): Promise<string> {
  return (await firstSite(page)).id;
}

/** A part with stock: API part (each), a North Plant storeroom (MAIN) and a receive of the quantity (optional unit cost). */
async function stocked(admin: Page, tag: string, quantity: number, unitCostUsd?: number) {
  const p = await createPart(admin, `E2E-${tag}-${STAMP}`, `E2E Run 5 ${tag.toLowerCase()} part`);
  const { room, main: bin } = await createStoreroom(admin, await north(admin), `${tag}${STAMP}`.slice(0, 24), `E2E ${tag} store ${stamp}`);
  await receive(admin, p.id, bin.id, quantity, { unitCostUsd });
  expect((await part(admin, p.id)).onHand, 'the set-up stock').toBe(quantity);
  return { p, room, bin };
}

/** Opens the part detail and its Stock by bin tab, then the adjust dialog through "Post a movement". */
async function openAdjustFromPart(page: Page, partId: string, partNumber: string) {
  await page.goto(`/parts/${partId}`);
  await expect(page.getByRole('heading', { level: 1 })).toContainText(partNumber);
  await openTab(page, 'Stock by bin');
  await action(main(page), /^Post a movement$/).click();
  const dialog = adjustDialog(page);
  await expect(dialog).toBeVisible();
  return dialog;
}

// ================================================================================================ 1. chained happy path

test('INV-01-AC1 INV-09-AC1 INV-11-AC1 INV-10-AC1 INV-08-AC1 chain: New part (prt-form) -> list with P- code -> New storeroom shows MAIN -> Post a movement (receive without PO) -> On hand in the list -> Stock movements -> Print labels', async ({ page }) => {
  test.setTimeout(600_000);
  const net = watch(page);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const site = await firstSite(page);
  const number = `E2E-BRG-${STAMP}`;
  const description = `E2E deep groove bearing ${stamp}`;
  const roomCode = `R5C${STAMP}`.slice(0, 24);

  // ---- INV-01-AC1: menu -> Parts -> New part -> Save ----
  await page.goto('/');
  await openPartsGroup(page);
  await sidebar(page).getByRole('link', { name: 'Parts', exact: true }).click();
  await expect(page).toHaveURL(/\/parts$/);
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(/^Parts$/);
  await expect(page).toHaveTitle('Parts - Wrenchwell');
  await action(main(page), /^New part$/).click();
  await expect(page).toHaveURL(/\/parts\/new$/);
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(/^New part$/);
  const f = partForm(page);
  await expect(f).toBeVisible();
  await f.getByLabel(/^Part number\b/).first().fill(number);
  await f.getByLabel(/^Description\b/).first().fill(description);
  await selectByText(f.getByLabel(/^Base unit\b/).first(), /\beach\b/i);
  await f.getByRole('button', { name: /^Save$/ }).last().click();
  await expect.poll(async () => (await partRows(page, number)).filter((r) => r.partNumber === number).length, { message: 'one part saved' }).toBe(1);
  const made = (await partRows(page, number)).find((r) => r.partNumber === number)!;
  expect(made.status, 'a new part is active').toBe('active');
  expect(made.shortCode, 'numbered P- (6 digits)').toMatch(/^P-\d{6}$/);
  expect((await part(page, made.id)).baseUnitCode.toLowerCase(), 'base unit each').toBe('each');
  await net.check('Part form (create)');

  // ---- INV-01-AC1: the list shows it with its P- code ----
  await page.goto('/parts');
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(/^Parts$/);
  await searchParts(page, number);
  await expect(rowWith(page, number)).toBeVisible();
  await expect(rowWith(page, number)).toContainText(made.shortCode);
  await expect(rowWith(page, number)).toContainText(description);
  await net.check('Parts list (new part)');

  // ---- INV-09-AC1: Storerooms -> New storeroom -> bin MAIN ----
  await openPartsGroup(page);
  await sidebar(page).getByRole('link', { name: 'Storerooms', exact: true }).click();
  await expect(page).toHaveURL(/\/parts\/storerooms$/);
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(/^Storerooms and bins$/);
  await action(main(page), /^New storeroom$/).click();
  const rf = roomForm(page);
  await expect(rf).toBeVisible();
  const siteField = rf.getByLabel(/^Site\b/).first();
  if ((await siteField.count()) && (await siteField.evaluate((e) => e.tagName)) === 'SELECT') await selectByText(siteField, new RegExp(esc(site.name)));
  await rf.getByLabel(/^(Storeroom )?code\b/i).first().fill(roomCode);
  await rf.getByLabel(/^(Storeroom )?name\b/i).first().fill(`E2E chain store ${stamp}`);
  await rf.getByRole('button', { name: /^Save$/ }).last().click();
  await expect.poll(async () => (await locations(page, `siteId=${site.id}&kind=storeroom`)).filter((l) => l.code === roomCode).length, { message: 'one storeroom saved' }).toBe(1);
  const room = (await locations(page, `siteId=${site.id}&kind=storeroom`)).find((l) => l.code === roomCode)!;
  const bins = await locations(page, `parentId=${room.id}&kind=bin`);
  expect(bins.map((b) => b.code), 'the storeroom got bin MAIN').toContain('MAIN');
  await expect(main(page)).toContainText(roomCode);
  await expect(main(page).locator('li, tr, [role="treeitem"], .ww-node, .ww-card').filter({ hasText: roomCode }).first()).toBeVisible();
  await expect(main(page).getByText(/^MAIN$/).or(main(page).getByRole('link', { name: /^MAIN\b/ })).first(), 'bin MAIN on screen').toBeVisible();
  await net.check('Storerooms (create)');

  // ---- INV-11-AC1: part detail -> Stock by bin -> Post a movement -> receive 12 ----
  const dialog = await openAdjustFromPart(page, made.id, number);
  await chooseMode(dialog, 'receive');
  await chooseBin(dialog, roomCode, 'MAIN');
  await dialog.getByLabel(/^Quantity\b/).first().fill('12');
  await fillReason(dialog, 'E2E found stock');
  await dialog.getByRole('button', { name: /^Post transaction$/ }).click();
  await expect.poll(async () => (await part(page, made.id)).onHand, { message: 'on hand 12 (API truth)' }).toBe(12);
  const moves = await ledger(page, made.id);
  expect(moves.map((r) => r.kind), 'one receive row').toEqual(['receive']);
  expect(moves[0].quantityBase).toBe(12);
  await expect(adjustDialog(page)).toBeHidden();
  const stockRow = rowWith(page, roomCode);
  await expect(stockRow, 'Stock by bin: the MAIN row').toContainText('MAIN');
  await expect(stockRow).toContainText(qty(12));
  await net.check('Adjust dialog (receive)');

  // ---- INV-10-AC1: the list shows On hand ----
  await page.goto('/parts');
  await searchParts(page, number);
  await expect(rowWith(page, number)).toBeVisible();
  expect(await cellUnder(page, number, /^On hand/i), 'On hand column').toMatch(qty(12));
  await net.check('Parts list (on hand)');

  // ---- INV-11-AC13: Stock -> the movement ----
  await openPartsGroup(page);
  await sidebar(page).getByRole('link', { name: 'Stock', exact: true }).click();
  await expect(page).toHaveURL(/\/parts\/stock\/ledger$/);
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(/^Stock movements$/);
  await searchParts(page, number);
  const move = rowWith(page, number);
  await expect(move).toBeVisible();
  await expect(move).toContainText(/receive/i);
  await expect(move).toContainText(qty(12));
  await net.check('Stock movements');

  // ---- INV-08-AC1: Print labels -> print view with the part number and the P- code ----
  await page.goto(`/parts/${made.id}`);
  await expect(page.getByRole('heading', { level: 1 })).toContainText(number);
  await action(main(page), /^Print labels$/).click();
  await expect(page).toHaveURL(new RegExp(`/parts/labels\\?.*partIds=${made.id}`));
  const frame = main(page).locator('iframe').first();
  await expect(frame).toBeVisible();
  await expect.poll(async () => (await frame.getAttribute('srcdoc')) ?? '', { message: 'the server label HTML' }).toContain(made.shortCode);
  expect(await frame.getAttribute('srcdoc')).toContain(number);
  await expect(page.frameLocator('main iframe').first().getByText(number).first()).toBeVisible();
  await expect(page.frameLocator('main iframe').first().getByText(made.shortCode, { exact: true }).first()).toBeVisible();
  await expect(action(main(page), /^Print$/)).toBeVisible();
  await net.check('Label print view');
});

// ================================================================================================ desktop, each with its own data

test('INV-01-AC2 negative: a duplicate part number differing by case and spaces is refused with the server message and nothing is created', async ({ page }) => {
  test.setTimeout(300_000);
  const net = watch(page);
  net.allow('POST', PARTS, [409, 422]);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const existing = await createPart(page, `E2E-DUP-${STAMP}`, 'E2E Run 5 duplicate target');
  await page.goto('/parts/new');
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(/^New part$/);
  const f = partForm(page);
  await f.getByLabel(/^Part number\b/).first().fill(` e2e-dup-${stamp} `);
  await f.getByLabel(/^Description\b/).first().fill(`E2E duplicate attempt ${stamp}`);
  await selectByText(f.getByLabel(/^Base unit\b/).first(), /\beach\b/i);
  const answer = page.waitForResponse((r) => PARTS.test(new URL(r.url()).pathname) && r.request().method() === 'POST');
  await f.getByRole('button', { name: /^Save$/ }).last().click();
  const res = await answer;
  expect(res.status(), 'refused').toBe(422);
  const body = (await res.json()) as { code?: string; detail?: string };
  expect(body.code).toBe('part_number_taken');
  await expect(f, 'the server message on the form').toContainText(body.detail!);
  await expect(page).toHaveURL(/\/parts\/new$/);
  const same = (await partRows(page, `E2E-DUP-${STAMP}`)).filter((r) => r.partNumber.trim().toLowerCase() === existing.partNumber.toLowerCase());
  expect(same.map((r) => r.id), 'nothing created').toEqual([existing.id]);
  await net.check('Part form (duplicate)');
});

test('INV-09-AC1 Storeroom user (North Plant only): New storeroom through the UI shows bin MAIN', async ({ page, browser }) => {
  test.setTimeout(400_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const site = await firstSite(page);
  const clerk = await storeroomUser(page, browser, stamp, site.id);
  const { ctx, page: s } = await asPerson(browser, clerk);
  try {
    const net = watch(s);
    const code = `R5S${STAMP}`.slice(0, 24);
    await s.goto('/parts/storerooms');
    await expect(s.getByRole('heading', { level: 1 })).toHaveText(/^Storerooms and bins$/);
    await action(main(s), /^New storeroom$/).click();
    const rf = roomForm(s);
    await expect(rf).toBeVisible();
    const siteField = rf.getByLabel(/^Site\b/).first();
    if ((await siteField.count()) && (await siteField.evaluate((e) => e.tagName)) === 'SELECT') await selectByText(siteField, new RegExp(esc(site.name)));
    await rf.getByLabel(/^(Storeroom )?code\b/i).first().fill(code);
    await rf.getByLabel(/^(Storeroom )?name\b/i).first().fill(`E2E clerk store ${stamp}`);
    await rf.getByRole('button', { name: /^Save$/ }).last().click();
    await expect.poll(async () => (await locations(s, `siteId=${site.id}&kind=storeroom`)).filter((l) => l.code === code).length, { message: 'saved at North Plant' }).toBe(1);
    const room = (await locations(s, `siteId=${site.id}&kind=storeroom`)).find((l) => l.code === code)!;
    expect(room.siteId).toBe(site.id);
    expect((await locations(s, `parentId=${room.id}&kind=bin`)).map((b) => b.code)).toContain('MAIN');
    await expect(main(s)).toContainText(code);
    await expect(main(s).getByText(/^MAIN$/).or(main(s).getByRole('link', { name: /^MAIN\b/ })).first(), 'bin MAIN on screen').toBeVisible();
    await net.check('Storerooms (Storeroom user)');
  } finally {
    await ctx.close();
  }
});

test('CO-1-AC2 CO-1-AC3 menu: group Parts with Parts, Storerooms and Stock for a Storeroom user; no Parts group for a Requester (no inventory.view)', async ({ page, browser }) => {
  test.setTimeout(500_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const clerk = await storeroomUser(page, browser, stamp, await north(page));
  const asker = await requester(page, browser, stamp);

  const a = await asPerson(browser, clerk);
  try {
    const net = watch(a.page);
    await a.page.goto('/');
    await openPartsGroup(a.page);
    for (const name of ['Parts', 'Storerooms', 'Stock']) await expect(sidebar(a.page).getByRole('link', { name, exact: true }), `menu item ${name}`).toBeVisible();
    // Run 5 R2 (K215), R3 (K225), R4 (K246): every Parts item is built, so no unbuilt link remains to exclude
    await net.check('Menu (Storeroom user)');
  } finally {
    await a.ctx.close();
  }

  const b = await asPerson(browser, asker);
  try {
    const net = watch(b.page);
    await b.page.goto('/');
    await expect(sidebar(b.page)).toBeVisible();
    await expect(sidebar(b.page).getByRole('button', { name: 'Parts', exact: true }), 'no Parts group').toHaveCount(0);
    for (const name of ['Parts', 'Storerooms', 'Stock']) await expect(sidebar(b.page).getByRole('link', { name, exact: true }), `no ${name} link`).toHaveCount(0);
    await net.check('Menu (Requester)');
  } finally {
    await b.ctx.close();
  }
});

test('CO-1-AC3 Technician: every Parts menu item opens with no refused request', async ({ page }) => {
  test.setTimeout(300_000);
  const net = watch(page);
  await signIn(page, 'acme', TECH.email, TECH.name);
  await page.goto('/');
  for (const [name, url, heading] of [['Parts', /\/parts$/, /^Parts$/], ['Storerooms', /\/parts\/storerooms$/, /^Storerooms and bins$/], ['Stock', /\/parts\/stock\/ledger$/, /^Stock movements$/]] as const) {
    await openPartsGroup(page);
    await sidebar(page).getByRole('link', { name, exact: true }).click();
    await expect(page).toHaveURL(url);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(heading);
    await page.waitForLoadState('networkidle');
    await net.check(`Technician: ${name}`);
  }
});

test('INV-12-AC2 INV-11-AC3 negative: a scrap above the bin quantity is refused showing the bin on hand; nothing posts and On hand is unchanged (Storeroom user, no override offered)', async ({ page, browser }) => {
  test.setTimeout(400_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const { p, room } = await stocked(page, 'SCR', 5);
  const clerk = await storeroomUser(page, browser, stamp, await north(page));
  const { ctx, page: s } = await asPerson(browser, clerk);
  try {
    const net = watch(s);
    net.allow('POST', /\/api\/v1\/inventory\/stock\/scrap$/, [409]);
    const dialog = await openAdjustFromPart(s, p.id, p.partNumber);
    await chooseMode(dialog, 'scrap');
    await chooseBin(dialog, room.code, 'MAIN');
    await dialog.getByLabel(/^Quantity\b/).first().fill('8');
    await fillReason(dialog, 'E2E damaged');
    const answer = s.waitForResponse((r) => /\/inventory\/stock\/scrap$/.test(new URL(r.url()).pathname));
    await dialog.getByRole('button', { name: /^Post transaction$/ }).click();
    const res = await answer;
    expect(res.status()).toBe(409);
    const body = (await res.json()) as { code?: string; detail?: string; binOnHand?: number };
    expect(body.code).toBe('insufficient_stock');
    expect(body.binOnHand).toBe(5);
    await expect(dialog, 'the server message').toContainText(body.detail!);
    await expect(dialog, 'the bin quantity').toContainText(qty(5));
    await expect(dialog.getByRole('button', { name: /^Override and post$/ }), 'no override without inventory.override').toHaveCount(0);
    expect((await part(s, p.id)).onHand, 'On hand unchanged (API)').toBe(5);
    expect((await ledger(s, p.id)).map((r) => r.kind), 'no scrap row').toEqual(['receive']);
    await dialog.getByRole('button', { name: /^Cancel$/ }).or(dialog.getByRole('link', { name: /^Cancel$/ })).first().click();
    await expect(adjustDialog(s)).toBeHidden();
    await s.reload();
    await openTab(s, 'Stock by bin');
    await expect(rowWith(s, room.code)).toContainText(qty(5));
    await net.check('Adjust dialog (scrap refused)');
  } finally {
    await ctx.close();
  }
});

test('INV-11-AC5 Reverse transaction from a ledger row: a linked reversal is posted and the original row shows reversed', async ({ page }) => {
  test.setTimeout(300_000);
  const net = watch(page);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const { p } = await stocked(page, 'REV', 7);
  const original = (await ledger(page, p.id)).find((r) => r.kind === 'receive')!;
  await net.check('set-up');
  await page.goto('/parts/stock/ledger');
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(/^Stock movements$/);
  await openTab(page, 'All movements');
  await searchParts(page, p.partNumber);
  const row = rowWith(page, p.partNumber);
  await expect(row).toContainText(qty(7));
  await row.getByRole('button', { name: /^Reverse transaction$/ }).click();
  const dialog = reverseDialog(page);
  await expect(dialog).toBeVisible();
  await fillReason(dialog, 'E2E wrong entry');
  await dialog.getByRole('button', { name: /^Reverse transaction$/ }).click();
  await expect.poll(async () => (await ledger(page, p.id)).filter((r) => r.reversesTransactionId === original.id).length, { message: 'one linked reversal' }).toBe(1);
  const after = await ledger(page, p.id);
  const reversal = after.find((r) => r.reversesTransactionId === original.id)!;
  expect(reversal.kind).toBe('adjust');
  expect(reversal.quantityBase).toBe(-7);
  expect(after.find((r) => r.id === original.id)!.reversedById, 'the original links its reversal').toBe(reversal.id);
  expect((await part(page, p.id)).onHand).toBe(0);
  await expect(reverseDialog(page)).toBeHidden();
  await expect(rows(page).filter({ hasText: p.partNumber }).filter({ hasText: /reversed/i }).first(), 'the row shows reversed').toBeVisible();
  await net.check('Ledger (reverse)');
});

test('INV-01-AC14 INV-11-AC13 cost column: absent for a Storeroom user (no work_orders.view_costs), present for the Administrator', async ({ page, browser }) => {
  test.setTimeout(400_000);
  const net = watch(page);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const { p } = await stocked(page, 'CST', 4, 2.5);
  const adminRow = (await partRows(page, p.partNumber)).find((r) => r.id === p.id)!;
  expect(adminRow.averageUnitCostUsd, 'API: the Administrator gets the cost').toBe(2.5);
  await page.goto('/parts');
  await searchParts(page, p.partNumber);
  await expect(rowWith(page, p.partNumber)).toBeVisible();
  await expect(main(page).getByRole('columnheader', { name: /cost/i }).first(), 'cost column for the Administrator').toBeVisible();
  expect(await cellUnder(page, p.partNumber, /cost/i), 'the average cost').toMatch(/2\.50?(0{0,2})?\b/);
  await net.check('Parts list (Administrator)');

  const clerk = await storeroomUser(page, browser, stamp, await north(page));
  const { ctx, page: s } = await asPerson(browser, clerk);
  try {
    const sn = watch(s);
    const row = (await partRows(s, p.partNumber)).find((r) => r.id === p.id)!;
    expect(row.onHand, 'quantities are visible').toBe(4);
    expect('averageUnitCostUsd' in row, 'API: no cost property without view_costs').toBe(false);
    await s.goto('/parts');
    await searchParts(s, p.partNumber);
    await expect(rowWith(s, p.partNumber)).toBeVisible();
    await expect(main(s).getByRole('columnheader', { name: /cost/i }), 'no cost column in the list').toHaveCount(0);
    await s.goto('/parts/stock/ledger');
    await expect(s.getByRole('heading', { level: 1 })).toHaveText(/^Stock movements$/);
    await searchParts(s, p.partNumber);
    await expect(rowWith(s, p.partNumber)).toBeVisible();
    await expect(main(s).getByRole('columnheader', { name: /cost/i }), 'no cost column in the ledger').toHaveCount(0);
    await sn.check('Parts list and ledger (Storeroom user)');
  } finally {
    await ctx.close();
  }
});

test('INV-12-AC9 Auditor: Export CSV of the negative stock overrides from the ledger page (UTF-8 with BOM, no cost column)', async ({ page, browser }) => {
  test.setTimeout(400_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const aud = await auditor(page, browser, stamp);
  const { ctx, page: a } = await asPerson(browser, aud);
  try {
    const net = watch(a);
    await a.goto('/parts/stock/ledger');
    await expect(a.getByRole('heading', { level: 1 })).toHaveText(/^Stock movements$/);
    await openTab(a, 'Negative stock overrides');
    const [download] = await Promise.all([a.waitForEvent('download'), action(main(a), /^Export CSV$/).click()]);
    expect(download.suggestedFilename(), 'a .csv file').toMatch(/\.csv$/i);
    const bytes = readFileSync((await download.path())!);
    expect([bytes[0], bytes[1], bytes[2]], 'UTF-8 byte-order mark').toEqual([0xef, 0xbb, 0xbf]);
    const header = bytes.subarray(3).toString('utf8').split(/\r?\n/)[0];
    expect(header).toContain('Part number');
    expect(header).toContain('Bin');
    expect(header, 'no cost column').not.toMatch(/cost/i);
    await net.check('Ledger export (Auditor)');
  } finally {
    await ctx.close();
  }
});

test('INV-01-AC8 negative: Retire part is refused while stock is on hand and the part stays active', async ({ page }) => {
  test.setTimeout(300_000);
  const net = watch(page);
  net.allow('POST', /\/api\/v1\/parts\/[0-9a-f-]+\/transition$/, [409]);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const { p } = await stocked(page, 'RET', 3);
  await page.goto(`/parts/${p.id}`);
  await expect(page.getByRole('heading', { level: 1 })).toContainText(p.partNumber);
  const answer = page.waitForResponse((r) => /\/transition$/.test(new URL(r.url()).pathname) && r.request().method() === 'POST');
  await action(main(page), /^Retire part$/).click();
  const dialog = page.getByRole('dialog');
  await dialog.first().waitFor({ state: 'visible', timeout: 10_000 }).catch(() => undefined); // the dialog renders on the next change-detection tick
  if (await dialog.count()) {
    await fillReason(dialog.first(), 'E2E no longer stocked');
    await dialog.first().getByRole('button', { name: /^Retire part$/ }).click();
  }
  const res = await answer;
  expect(res.status()).toBe(409);
  const body = (await res.json()) as { code?: string; detail?: string };
  expect(body.code).toBe('part_has_stock');
  await expect(page.getByText(body.detail!).first(), 'the server message').toBeVisible();
  expect((await part(page, p.id)).status, 'still active').toBe('active');
  await page.reload();
  await expect(page.getByRole('heading', { level: 1 })).toContainText(p.partNumber);
  await expect(action(main(page), /^Retire part$/), 'still retirable later (active)').toBeVisible();
  await net.check('Part detail (retire refused)');
});

test('INV-12-AC11 negative-stock setting: Administrator 1 drafts, Approve is disabled for the drafter, Administrator 2 approves (restored afterwards)', async ({ page, browser }) => {
  test.setTimeout(500_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const other = await secondAdmin(page, browser, stamp);
  const before = await settings(page);
  const target = !before.allowNegativeStock;
  const two = await asPerson(browser, other);
  try {
    // ---- Administrator 1 drafts ----
    const net = watch(page);
    await page.goto('/parts/stock/ledger');
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(/^Stock movements$/);
    const panel = settingsPanel(page);
    await expect(panel).toBeVisible();
    const box = panel.getByRole('checkbox', { name: /Allow negative stock/i });
    if (target) await box.check();
    else await box.uncheck();
    await fillReason(panel, 'E2E Run 5 R1 setting test');
    await panel.getByRole('button', { name: /^Save\b/ }).first().click();
    await expect.poll(async () => (await settings(page)).pendingDraft?.allowNegativeStock, { message: 'a pending draft' }).toBe(target);
    const draft = (await settings(page)).pendingDraft!;
    expect((await settings(page)).allowNegativeStock, 'not in force before approval').toBe(before.allowNegativeStock);
    await page.reload();
    const p1 = settingsPanel(page);
    await expect(p1, 'who drafted it').toContainText(draft.draftedByName ?? ADMIN.name);
    await expect(p1.getByRole('button', { name: /^Approve$/ }), 'the drafter cannot approve').toBeDisabled();
    await expect(p1).toContainText('Another administrator must approve this change');
    await net.check('Settings (drafter)');

    // ---- Administrator 2 approves ----
    const n2 = watch(two.page);
    await two.page.goto('/parts/stock/ledger');
    await expect(two.page.getByRole('heading', { level: 1 })).toHaveText(/^Stock movements$/);
    const p2 = settingsPanel(two.page);
    await expect(p2).toContainText(draft.draftedByName ?? ADMIN.name);
    const approve = p2.getByRole('button', { name: /^Approve$/ });
    await expect(approve).toBeEnabled();
    await approve.click();
    await expect.poll(async () => (await settings(two.page)).allowNegativeStock, { message: 'in force after the second administrator' }).toBe(target);
    expect((await settings(two.page)).pendingDraft, 'no draft left').toBeNull();
    await n2.check('Settings (approver)');
  } finally {
    await setNegativeStock(page, two.page, before.allowNegativeStock);
    await two.ctx.close();
  }
});

// ================================================================================================ @phone (320 px)

test('@phone INV-08-AC2 INV-08-AC11 INV-10-AC11 /p/<code> at 320 px: the part with stock by bin, no sideways scroll', async ({ browser }) => {
  test.setTimeout(400_000);
  const admin = await as(browser, ADMIN);
  const setup = await stocked(admin.page, 'PHN', 3);
  const clerkPerson = await storeroomUser(admin.page, browser, stamp, await north(admin.page));
  await admin.ctx.close();
  const { ctx, page } = await asPerson(browser, clerkPerson, { width: 320, height: 640 });
  try {
    const net = watch(page);
    await page.goto(`/p/${setup.p.shortCode}`);
    await expect(page).toHaveURL(new RegExp(`/parts/p/${esc(setup.p.shortCode)}$`));
    await expect(main(page)).toContainText(setup.p.partNumber);
    const stock = await partStock(page, setup.p.id);
    expect(stock.map((b) => `${b.storeroomCode}/${b.binCode}/${b.onHand}`), 'API truth').toEqual([`${setup.room.code}/MAIN/3`]);
    const binCard = rowWith(page, setup.room.code);
    await expect(binCard, 'stock by bin').toBeVisible();
    await expect(binCard).toContainText('MAIN');
    await expect(binCard).toContainText(qty(3));
    await page.waitForLoadState('networkidle');
    expect(await page.evaluate(() => document.documentElement.scrollWidth), 'no sideways scroll').toBeLessThanOrEqual(320);
    await fitsWidth(page, 'Scan page /parts/p/:code at 320 px');
    await net.check('Scan page (phone)');
  } finally {
    await ctx.close();
  }
});

test('@phone INV-11-AC15 the adjust dialog (Post a movement) at 320 px has no sideways scroll', async ({ browser }) => {
  test.setTimeout(400_000);
  const admin = await as(browser, ADMIN);
  const setup = await stocked(admin.page, 'PHA', 2);
  const clerkPerson = await storeroomUser(admin.page, browser, stamp, await north(admin.page));
  await admin.ctx.close();
  const { ctx, page } = await asPerson(browser, clerkPerson, { width: 320, height: 640 });
  try {
    const net = watch(page);
    const dialog = await openAdjustFromPart(page, setup.p.id, setup.p.partNumber);
    await expect(dialog.getByLabel(/^Quantity\b/).first()).toBeVisible();
    await expect(dialog.getByRole('button', { name: /^Post transaction$/ })).toBeVisible();
    expect(await page.evaluate(() => document.documentElement.scrollWidth), 'no sideways scroll with the dialog open').toBeLessThanOrEqual(320);
    await chooseMode(dialog, 'adjust');
    expect(await page.evaluate(() => document.documentElement.scrollWidth), 'no sideways scroll in Adjust mode').toBeLessThanOrEqual(320);
    await net.check('Adjust dialog (phone)');
  } finally {
    await ctx.close();
  }
});
