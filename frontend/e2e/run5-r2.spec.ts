import { Locator, Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { firstSite, fitsWidth } from './support-r2b';
import { cwp01 } from './support-r4a';
import { as } from './support-r4b';
import {
  ADMIN, TECH, action, asPerson, cellUnder, createPart, createStoreroom, ledger, main, openPartsGroup, part, qty, receive, rows, searchParts, sidebar,
  storeroomUser, watch,
} from './support-run5a';
import {
  CATALOGUE_FIELD, NEEDS_DESTINATION, PARTS_SHORT_ONE, PART_FIELD, addAlternate, addPartDialog, bom, bomLine, cancelOrder, cancelTransfer, catalogueLine,
  chooseBinIn, chooseRoom, confirm, draftPm, issueDialog, lineButton, lineOf, lineRow, partLines, partsPanel, pickPart, pmView, readiness, readinessPanel, returnDialog,
  reviewRows, shippedTransfer, siteB, startedOrder, stockedDefault, substituteDialog, techOrder, textLine, transfer, transferForm, transfersOfPart, uploadSds,
} from './support-run5b';

// Run 5 round R2b (work order parts panel, Parts to review, transfers, PM catalogue pick, asset parts list link, readiness parts reason;
// WOM-21, INV-02, 03, 04, 13, 15, 16, 17, PMS-17, PLN-06, AST-20) on the live stack, seeded organization acme. Written by QA BEFORE the
// frontend exists, against the binding contract r2_design.md (section 9: routes and visible labels) and the backend as built
// (ExecutionEndpoints.cs, InventoryEndpoints.cs, InventoryCatalogEndpoints.cs). Avery Admin (Administrator, all sites) sets data up through
// the product API; Toni Tech (Technician, seeded; work_orders.execute, inventory.view, no inventory.override) works the parts panel on the
// execute screen /work/:id; a Storeroom user limited to North Plant is invited per run (support-run5a). Every page counts failed requests
// (response >= 400, requestfailed) and attaches the count; only the deliberate refusals of a negative test are allow-listed.
//   1. chained happy path (RV watch-run, Toni's one browser session): Parts -> Add part -> Catalogue part (typeahead) -> Quantity -> the line
//      with "Available 5" -> Reserve (reserved 2) -> Issue: the hazard banner "Hazardous part" and "Open safety data sheet" BEFORE the
//      confirm (the sheet opens out of band), Bin MAIN, Quantity 2 -> Issued; the parts list shows On hand 3 -> Return (Return to stock) ->
//      Returned; On hand 5 again.
// Desktop, each with its own data: a second order cannot issue stock reserved for the first (negative, server message, nothing posts);
// Substitute with an unapproved alternate shows "Needs approval" (negative); Not used releases; cancelling an order releases its reserved
// line; Parts to review (Dismiss without a reason refused, Link to part, the order shows the part number); transfers (draft, ship, receive
// with a shortfall reason, ledger rows); Storeroom user at the source site only sees Receive disabled with the destination message (Site B
// seeded through the API); PM form "Pick from catalogue" keeps the part on save; asset parts list "Link to part"; readiness reason "Parts
// short: 1 line" on the work order detail (an Approved order: readiness does not depend on the schedule, so no scheduling is needed).
// @phone (320 px): the parts panel, the Add part dialog by typed P- code and the Issue dialog (hazard banner) without sideways scroll.
// Deterministic: no weekday or clock dependence (orders are created and started through the API as in run3-r5a; no dates are entered or
// asserted). Stock for panel lines sits in the North Plant default storeroom (the storeroom a line without one reserves from).
// Selector assumptions (the builder must honour them; listed in the QA report): the execute screen has a Parts tab or region (name starts
// "Parts"); its "Add part" opens form wom-part-line with a field labelled "Catalogue part" (typeahead listing options that name the part
// number; a typed P- code or part number resolves) and "Quantity", submit "Add part"; a line is a list item or table row holding the part
// number, with buttons whose names start Reserve / Unreserve / Issue / Return / Substitute / Not used and the texts "Available N", "Short N",
// "Reserved", "Issued", "Returned", "Not used"; Issue opens form wo-part-issue (Bin select naming storeroom code and bin code, Quantity, the
// banner text "Hazardous part", a link "Open safety data sheet", submit "Issue"); Return opens wo-part-return (Quantity, "Return to stock"
// radio or submit, optional Reason); Substitute opens wo-part-substitute (Alternate part, Reason, "Needs approval" for an unapproved pair,
// submit "Substitute"); the server detail of a refusal shows in the dialog. /parts/review: h1 "Parts to review", menu item "Parts to review"
// in the Parts group, tabs Open / Decided, row buttons "Link to part", "Dismiss" (dialog with Reason and a confirming "Dismiss"/"Dismiss line"
// that shows an error when the reason is empty); the link picker is labelled "Choose a part" (or "Part"), confirm "Link". Transfers: the
// ledger page has a "Transfers" link to /parts/stock/transfers with "New transfer"; form stk-transfer with From storeroom, To storeroom,
// Part, From bin, To bin, Quantity, "Save draft", "Ship transfer", "Receive at destination" (then per line "Quantity received" and a
// "Shortfall reason" select, confirm "Receive at destination"); Receive disabled with the text "Needs transfer permission at the destination
// site". PM form: "Add part line", then "Pick from catalogue" in the line, picker "Catalogue part" or "Part"; save "Save as Draft" or "Save
// changes". Asset parts list (#t-partslist): row button "Link to part", picker as above, confirm "Link". Readiness panel: the reason text.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const STAMP = stamp.toUpperCase();
const ISSUE = /\/api\/v1\/work-orders\/[0-9a-f-]{36}\/part-lines\/[0-9a-f-]{36}\/issue$/;
const SUBSTITUTE = /\/api\/v1\/work-orders\/[0-9a-f-]{36}\/part-lines\/[0-9a-f-]{36}\/substitute$/;
const DISMISS = /\/api\/v1\/inventory\/review\/[0-9a-f-]{36}\/dismiss$/;
const ADD_SUBMIT = /^(Add part|Save|Add line)$/;
const ISSUE_SUBMIT = /^(Issue|Issue part|Issue to work order)$/;

/** The visible dialog if one opened, else the given inline scope. */
async function dialogOr(page: Page, inline: Locator): Promise<Locator> {
  const d = page.getByRole('dialog').last();
  const open = await d.waitFor({ state: 'visible', timeout: 5_000 }).then(() => true).catch(() => false);
  return open ? d : inline;
}

/** Chooses the first real reason of a select (not "Other", not a "Choose ..." prompt). */
async function firstReason(field: Locator): Promise<void> {
  await expect(field).toBeVisible();
  expect(await field.evaluate((e) => e.tagName), 'the shortfall reason is a list (the server needs a reason code)').toBe('SELECT');
  await expect.poll(async () => field.locator('option').evaluateAll((os) => os.filter((o) => (o as HTMLOptionElement).value !== '').length), { timeout: 15_000 }).toBeGreaterThan(0);
  const options = await field.locator('option').evaluateAll((os) => os.map((o) => ({ value: (o as HTMLOptionElement).value, label: (o.textContent ?? '').trim() })));
  const hit = options.find((o) => o.value !== '' && !/^other$/i.test(o.label) && !/^choose/i.test(o.label)) ?? options.find((o) => o.value !== '');
  await field.selectOption(hit!.value);
}

/** The Parts list cell of a part under a column (searching the list for its number first). */
async function listCell(page: Page, partNumber: string, header: RegExp): Promise<string> {
  await page.goto('/parts');
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(/^Parts$/);
  await searchParts(page, partNumber);
  return cellUnder(page, partNumber, header);
}

/** Adds a catalogue line through the panel's Add part dialog (Catalogue part by query, Quantity). */
async function addCatalogueLine(page: Page, parts: Locator, query: string, partNumber: string, quantity: string): Promise<void> {
  await parts.getByRole('button', { name: /^Add part$/ }).first().click();
  const add = addPartDialog(page);
  await expect(add).toBeVisible();
  await pickCatalogue(add, query, partNumber);
  await add.getByLabel(/^Quantity\b/).first().fill(quantity);
  await confirm(add, ADD_SUBMIT);
  await expect(addPartDialog(page)).toBeHidden();
}

/** The catalogue field of the Add part dialog, by part number or typed P- code. */
const pickCatalogue = (scope: Locator, query: string, partNumber: string) => pickPart(scope, CATALOGUE_FIELD, query, partNumber);

/** Answers a confirmation dialog when the action asks for one (Not used, Ship transfer). */
async function confirmIfAsked(page: Page, name: RegExp): Promise<void> {
  const d = page.getByRole('dialog').filter({ has: page.getByRole('button', { name }) });
  if (await d.first().waitFor({ state: 'visible', timeout: 3_000 }).then(() => true).catch(() => false)) await d.first().getByRole('button', { name }).last().click();
}

// ================================================================================================ 1. chained happy path

test('WOM-21-R5-AC1 WOM-21-R5-AC2 INV-15-AC1 INV-16-AC1 INV-04-AC2 WOM-21-R5-AC3 INV-15-AC5 INV-15-AC10 WOM-21-R5-AC4 chain: Add part from the catalogue -> Available -> Reserve -> Issue with the hazard banner and SDS link before the confirm -> Issued, On hand drops -> Return to stock -> On hand back', async ({ page, browser }) => {
  test.setTimeout(600_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const { p, room, bin } = await stockedDefault(page, `E2E-HAZ-${STAMP}`, `E2E hydraulic oil AW46 ${stamp}`, 5, stamp, { hazardous: true });
  await uploadSds(page, p.id, `E2E SDS rev C ${stamp}`);
  const toni = await as(browser, TECH);
  try {
    const t = toni.page;
    const net = watch(t);
    const o = await startedOrder(page, t, `E2E R2 parts chain ${stamp}`);

    // ---- WOM-21-R5-AC1 / INV-16-AC1: Add part -> Catalogue part -> the line with its availability ----
    await t.goto(`/work/${o.id}`);
    let parts = await partsPanel(t);
    await addCatalogueLine(t, parts, p.partNumber, p.partNumber, '2');
    await expect.poll(async () => (await partLines(t, o.id)).filter((l) => l.partId === p.id).length, { message: 'one catalogue line' }).toBe(1);
    const line = (await partLines(t, o.id)).find((l) => l.partId === p.id)!;
    expect(line.state).toBe('planned');
    expect(line.nonCatalogue, 'a catalogue line is not flagged for review').toBe(false);
    expect(line.hazardous, 'API: the line carries the hazard').toBe(true);
    expect(line.sdsFileId, 'API: the line carries the current sheet').toBeTruthy();
    let row = lineRow(parts, p.partNumber);
    await expect(row).toBeVisible();
    await expect(row, 'availability pill').toContainText(/Available 5(?!\d)/); // Developer correction: the next label follows without a space
    await net.check('Parts panel (add from catalogue)');

    // ---- WOM-21-R5-AC2 / INV-15-AC1: Reserve ----
    await lineButton(row, 'Reserve').click();
    await expect.poll(async () => (await lineOf(t, o.id, line.id)).reservedQuantity, { message: 'reserved 2 (API)' }).toBe(2);
    expect((await lineOf(t, o.id, line.id)).state).toBe('reserved');
    expect((await part(t, p.id)).reserved, 'the part shows 2 reserved').toBe(2);
    await expect(row).toContainText(/Reserved/);
    await expect(row).toContainText(qty(2));
    await net.check('Parts panel (reserve)');

    // ---- INV-04-AC2 / WOM-21-R5-AC3: Issue: the banner and the sheet link before the confirm ----
    await lineButton(row, 'Issue').click();
    const issue = issueDialog(t);
    await expect(issue).toBeVisible();
    await expect(issue.getByText(/Hazardous part/).first(), 'hazard banner before the confirm').toBeVisible();
    const sds = issue.getByRole('link', { name: /^Open safety data sheet/ }).first();
    await expect(sds, 'the sheet link before the confirm').toBeVisible();
    const href = await sds.getAttribute('href');
    expect(href, 'the link points at the sheet').toBeTruthy();
    const sheet = await t.request.get(new URL(href!, t.url()).toString());
    expect(sheet.status(), 'the current sheet opens (out of band)').toBe(200);
    expect((await ledger(page, p.id)).filter((r) => r.kind === 'issue').length, 'nothing issued before the confirm').toBe(0);
    await chooseBinIn(issue, /^Bin\b/, room.code, bin.code);
    await issue.getByLabel(/^Quantity\b/).first().fill('2');
    await confirm(issue, ISSUE_SUBMIT);
    await expect(issueDialog(t)).toBeHidden();
    await expect.poll(async () => (await lineOf(t, o.id, line.id)).issuedQuantity, { message: 'issued 2 (API)' }).toBe(2);
    expect((await lineOf(t, o.id, line.id)).state).toBe('issued');
    const issues = (await ledger(page, p.id)).filter((r) => r.kind === 'issue');
    expect(issues.map((r) => `${r.binId}/${r.quantityBase}`), 'one issue row from MAIN').toEqual([`${bin.id}/-2`]);
    expect((await part(t, p.id)).onHand, 'On hand 3 (API)').toBe(3);
    expect((await part(t, p.id)).reserved, 'the reservation was fulfilled').toBe(0);
    await expect(row).toContainText(/Issued/);
    await net.check('Issue dialog (hazard part)');
    expect(await listCell(t, p.partNumber, /^On hand/i), 'Parts list: On hand dropped to 3').toMatch(qty(3));
    await net.check('Parts list (after issue)');

    // ---- INV-15-AC10 / WOM-21-R5-AC4: Return to stock ----
    await t.goto(`/work/${o.id}`);
    parts = await partsPanel(t);
    row = lineRow(parts, p.partNumber);
    await lineButton(row, 'Return').click();
    const ret = returnDialog(t);
    await expect(ret).toBeVisible();
    await ret.getByLabel(/^Quantity\b/).first().fill('2');
    const restock = ret.getByRole('radio', { name: /^Return to stock$/ });
    if (await restock.count()) await restock.first().check();
    const reason = ret.getByLabel(/^Reason\b/).first();
    if ((await reason.count()) && (await reason.isVisible()) && (await reason.evaluate((e) => e.tagName)) !== 'SELECT') await reason.fill('E2E not needed after all');
    await confirm(ret, /^(Return to stock|Return|Save)$/);
    await expect(returnDialog(t)).toBeHidden();
    await expect.poll(async () => (await lineOf(t, o.id, line.id)).returnedQuantity, { message: 'returned 2 (API)' }).toBe(2);
    expect((await lineOf(t, o.id, line.id)).state).toBe('returned');
    expect((await ledger(page, p.id)).filter((r) => r.kind === 'return').map((r) => `${r.binId}/${r.quantityBase}`), 'one return row into MAIN').toEqual([`${bin.id}/2`]);
    expect((await part(t, p.id)).onHand, 'On hand 5 again (API)').toBe(5);
    await expect(row).toContainText(/Returned/);
    await net.check('Return dialog');
    expect(await listCell(t, p.partNumber, /^On hand/i), 'Parts list: On hand back to 5').toMatch(qty(5));
    await net.check('Parts list (after return)');
  } finally {
    await toni.ctx.close();
  }
});

// ================================================================================================ desktop, each with its own data

test('INV-15-AC6 INV-16-AC2 WOM-21-R5-AC7 negative: a second order cannot issue stock reserved for the first; the server message shows and nothing posts', async ({ page, browser }) => {
  test.setTimeout(400_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const { p, room, bin } = await stockedDefault(page, `E2E-RSV-${STAMP}`, `E2E reserved bearing ${stamp}`, 2, stamp);
  const first = await techOrder(page, `E2E R2 first order ${stamp}`);
  const held = await catalogueLine(page, first.id, p.id, 2, { storeroomId: room.id, reserve: true });
  expect(held.reservedQuantity, 'the first order holds both').toBe(2);
  const toni = await as(browser, TECH);
  try {
    const t = toni.page;
    const net = watch(t);
    net.allow('POST', ISSUE, [409]);
    const second = await startedOrder(page, t, `E2E R2 second order ${stamp}`);
    const line = await catalogueLine(t, second.id, p.id, 1);
    await t.goto(`/work/${second.id}`);
    const parts = await partsPanel(t);
    const row = lineRow(parts, p.partNumber);
    await expect(row, 'availability counts the other order').toContainText(/Short 1(?!\d)/);
    await lineButton(row, 'Issue').click();
    const issue = issueDialog(t);
    await expect(issue).toBeVisible();
    await chooseBinIn(issue, /^Bin\b/, room.code, bin.code);
    await issue.getByLabel(/^Quantity\b/).first().fill('1');
    const answer = t.waitForResponse((r) => ISSUE.test(new URL(r.url()).pathname) && r.request().method() === 'POST');
    await confirm(issue, ISSUE_SUBMIT);
    const res = await answer;
    expect(res.status()).toBe(409);
    const body = (await res.json()) as { code?: string; detail?: string };
    expect(body.code).toBe('reserved_for_other_orders');
    await expect(issue, 'the server message').toContainText(body.detail!);
    const after = await lineOf(t, second.id, line.id);
    expect([after.state, after.issuedQuantity], 'the line is unchanged').toEqual(['planned', 0]);
    expect((await ledger(page, p.id)).filter((r) => r.kind === 'issue'), 'no issue row').toEqual([]);
    expect((await part(page, p.id)).onHand, 'On hand unchanged').toBe(2);
    expect((await lineOf(page, first.id, held.id)).reservedQuantity, 'the first order still holds both').toBe(2);
    await net.check('Issue dialog (reserved for another order)');
  } finally {
    await toni.ctx.close();
  }
});

test('INV-02-AC4 WOM-21-R5-AC5 negative: Substitute with an unapproved alternate shows "Needs approval" for the technician and the line keeps its part', async ({ page, browser }) => {
  test.setTimeout(400_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const planned = await createPart(page, `E2E-FLT-${STAMP}`, `E2E filter element ${stamp}`);
  const { p: alt } = await stockedDefault(page, `E2E-FLTB-${STAMP}`, `E2E filter element high capacity ${stamp}`, 3, stamp);
  await addAlternate(page, planned.id, alt.id);
  const toni = await as(browser, TECH);
  try {
    const t = toni.page;
    const net = watch(t);
    net.allow('POST', SUBSTITUTE, [409]);
    const o = await startedOrder(page, t, `E2E R2 substitute ${stamp}`);
    const line = await catalogueLine(t, o.id, planned.id, 1);
    await t.goto(`/work/${o.id}`);
    const parts = await partsPanel(t);
    await lineButton(lineRow(parts, planned.partNumber), 'Substitute').click();
    const dialog = substituteDialog(t);
    await expect(dialog).toBeVisible();
    await pickPart(dialog, /^Alternate part\b/, alt.partNumber, alt.partNumber);
    await expect(dialog.getByText(/Needs approval/).locator('visible=true').first(), 'the unapproved pair is marked').toBeVisible(); // Developer correction: the option text matches first and is hidden
    await dialog.getByLabel(/^Reason\b/).first().fill('E2E planned filter out of stock');
    const submit = dialog.getByRole('button', { name: /^Substitute$/ }).last();
    if (await submit.isEnabled()) {
      const answer = t.waitForResponse((r) => SUBSTITUTE.test(new URL(r.url()).pathname) && r.request().method() === 'POST');
      await submit.click();
      const res = await answer;
      expect(res.status()).toBe(409);
      const body = (await res.json()) as { code?: string; detail?: string };
      expect(body.code).toBe('alternate_not_approved');
      await expect(dialog, 'the server message').toContainText(body.detail!);
    }
    const after = await lineOf(t, o.id, line.id);
    expect([after.partId, after.state], 'the line keeps its part').toEqual([planned.id, 'planned']);
    await net.check('Substitute dialog (unapproved alternate)');
  } finally {
    await toni.ctx.close();
  }
});

test('INV-15-AC1 WOM-21-R5-AC6 Not used releases the reservation of a reserved line', async ({ page, browser }) => {
  test.setTimeout(400_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const { p } = await stockedDefault(page, `E2E-NU-${STAMP}`, `E2E V-belt ${stamp}`, 3, stamp);
  const toni = await as(browser, TECH);
  try {
    const t = toni.page;
    const net = watch(t);
    const o = await startedOrder(page, t, `E2E R2 not used ${stamp}`);
    const line = await catalogueLine(t, o.id, p.id, 2, { reserve: true });
    expect(line.reservedQuantity, 'reserved at add (default storeroom)').toBe(2);
    expect((await part(page, p.id)).reserved).toBe(2);
    await t.goto(`/work/${o.id}`);
    const parts = await partsPanel(t);
    const row = lineRow(parts, p.partNumber);
    await expect(row).toContainText(/Reserved/);
    await lineButton(row, 'Not used').click();
    await confirmIfAsked(t, /^(Not used|Confirm|Mark not used)$/);
    await expect.poll(async () => (await lineOf(t, o.id, line.id)).state, { message: 'not used (API)' }).toBe('not_used');
    expect((await part(page, p.id)).reserved, 'the reservation is released').toBe(0);
    await expect(row).toContainText(/Not used/);
    await net.check('Parts panel (not used)');
    expect(await listCell(t, p.partNumber, /^Reserved/i), 'Parts list: Reserved 0').toMatch(qty(0));
    await net.check('Parts list (after not used)');
  } finally {
    await toni.ctx.close();
  }
});

test('INV-15-AC11 WOM-21-R5-AC6 cancelling an order releases its reserved line: the part\'s Reserved figure drops and the line shows Not used', async ({ page }) => {
  test.setTimeout(300_000);
  const net = watch(page);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const { p, room } = await stockedDefault(page, `E2E-CNL-${STAMP}`, `E2E coupling insert ${stamp}`, 4, stamp);
  const o = await techOrder(page, `E2E R2 cancel releases ${stamp}`);
  const line = await catalogueLine(page, o.id, p.id, 3, { storeroomId: room.id, reserve: true });
  expect(line.reservedQuantity).toBe(3);
  expect(await listCell(page, p.partNumber, /^Reserved/i), 'Parts list: Reserved 3 before the cancel').toMatch(qty(3));
  await net.check('Parts list (reserved)');
  await cancelOrder(page, o.id);
  await expect.poll(async () => (await part(page, p.id)).reserved, { message: 'released (API)' }).toBe(0);
  expect((await lineOf(page, o.id, line.id)).state, 'the line is not used').toBe('not_used');
  expect(await listCell(page, p.partNumber, /^Reserved/i), 'Parts list: Reserved 0 after the cancel').toMatch(qty(0));
  await net.check('Parts list (after cancel)');
  await page.goto(`/work-orders/${o.id}`);
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
  const parts = await partsPanel(page);
  await expect(lineRow(parts, p.partNumber)).toContainText(/Not used/);
  await net.check('Work order detail (cancelled order parts)');
});

test('INV-17-AC2 INV-17-AC4 Parts to review: a non-catalogue line is listed, Dismiss without a reason is refused, Link to part links it and the order shows the part number', async ({ page, browser }) => {
  test.setTimeout(400_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const target = await createPart(page, `E2E-HSE-${STAMP}`, `E2E hose 3/4 in x 1.2 m ${stamp}`);
  const description = `E2E hydraulic hose typed ${stamp}`;
  const toni = await as(browser, TECH);
  let o: { id: string; number: string };
  let lineId: string;
  try {
    o = await startedOrder(page, toni.page, `E2E R2 review ${stamp}`);
    lineId = (await textLine(toni.page, o.id, description, 2)).id;
  } finally {
    await toni.ctx.close();
  }
  expect((await reviewRows(page, 'open')).map((r) => r.lineId), 'API: the line waits for review').toContain(lineId);
  const net = watch(page);
  net.allow('POST', DISMISS, [400, 422]);

  // ---- the menu item and the Open tab ----
  await page.goto('/');
  await openPartsGroup(page);
  await sidebar(page).getByRole('link', { name: 'Parts to review', exact: true }).click();
  await expect(page).toHaveURL(/\/parts\/review$/);
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(/^Parts to review$/);
  await action(main(page), /^Open( \(\d+\))?$/).click();
  const row = rows(page).filter({ hasText: description }).first();
  await expect(row).toBeVisible();
  await expect(row).toContainText(o.number);
  await net.check('Parts to review (open)');

  // ---- INV-17-AC4 negative: Dismiss without a reason ----
  await row.getByRole('button', { name: /^Dismiss\b/ }).first().click();
  const dismiss = page.getByRole('dialog').last();
  await expect(dismiss).toBeVisible();
  await confirm(dismiss, /^(Dismiss|Dismiss line)$/);
  await expect(dismiss.locator('.ww-error, [role="alert"]').first(), 'the reason is required').toBeVisible();
  expect((await reviewRows(page, 'open')).map((r) => r.lineId), 'still open (nothing decided)').toContain(lineId);
  await dismiss.getByRole('button', { name: /^Cancel$/ }).first().click();
  await expect(dismiss).toBeHidden();
  await net.check('Parts to review (dismiss refused)');

  // ---- INV-17-AC2: Link to part ----
  await row.getByRole('button', { name: /^Link to part\b/ }).first().click();
  const scope = await dialogOr(page, row);
  await pickPart(scope, PART_FIELD, target.partNumber, target.partNumber);
  await confirm(scope, /^(Link|Link line|Link to part|Save)$/);
  await expect.poll(async () => (await reviewRows(page, 'decided')).find((r) => r.lineId === lineId)?.reviewState, { message: 'linked (API)' }).toBe('linked');
  expect((await lineOf(page, o.id, lineId)).partId, 'the order line now carries the part').toBe(target.id);
  expect((await reviewRows(page, 'open')).map((r) => r.lineId), 'gone from Open').not.toContain(lineId);
  await action(main(page), /^Decided( \(\d+\))?$/).click();
  await expect(rows(page).filter({ hasText: description }).first(), 'listed under Decided').toBeVisible();
  await net.check('Parts to review (linked)');

  // ---- the order shows the part number ----
  await page.goto(`/work-orders/${o.id}`);
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
  const parts = await partsPanel(page);
  await expect(lineRow(parts, description), 'the line shows the part number').toContainText(target.partNumber);
  await net.check('Work order detail (linked line)');
});

test('INV-13-AC2 INV-13-AC3 INV-13-AC4 transfers: New transfer -> Save draft -> Ship transfer -> Receive at destination with a shortfall reason -> the ledger shows the transfer rows', async ({ page }) => {
  test.setTimeout(400_000);
  const net = watch(page);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const site = await firstSite(page);
  const p = await createPart(page, `E2E-TRF-${STAMP}`, `E2E transfer bearing ${stamp}`);
  const a = await createStoreroom(page, site.id, `TA${STAMP}`.slice(0, 24), `E2E transfer source ${stamp}`);
  const b = await createStoreroom(page, site.id, `TB${STAMP}`.slice(0, 24), `E2E transfer destination ${stamp}`);
  await receive(page, p.id, a.main.id, 5);

  // ---- draft through the form ----
  await page.goto('/parts/stock/ledger');
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(/^Stock movements$/);
  await action(main(page), /^Transfers$/).click();
  await expect(page).toHaveURL(/\/parts\/stock\/transfers$/);
  await action(main(page), /^New transfer$/).click();
  await expect(page).toHaveURL(/\/parts\/stock\/transfers\/new$/);
  const f = transferForm(page);
  await expect(f).toBeVisible();
  await chooseRoom(f, /^From storeroom\b/, a.room.code);
  await chooseRoom(f, /^To storeroom\b/, b.room.code);
  if (!(await f.getByLabel(/^Part\b/).count())) await action(f, /^Add (a )?line$/).click();
  await pickPart(f, /^Part\b/, p.partNumber, p.partNumber);
  await chooseBinIn(f, /^From bin\b/, a.room.code, 'MAIN');
  await chooseBinIn(f, /^To bin\b/, b.room.code, 'MAIN');
  await f.getByLabel(/^Quantity\b/).last().fill('3');
  await f.getByRole('button', { name: /^Save draft$/ }).click();
  await expect.poll(async () => (await transfersOfPart(page, p.id)).length, { message: 'one transfer saved' }).toBe(1);
  const made = (await transfersOfPart(page, p.id))[0];
  expect(made.state).toBe('draft');
  expect(made.number).toMatch(/^TRF-/);
  await expect(page).toHaveURL(new RegExp(`/parts/stock/transfers/${made.id}$`));
  await expect(main(page)).toContainText(made.number);
  await net.check('Transfer form (draft)');

  // ---- Ship transfer ----
  await action(main(page), /^Ship transfer$/).click();
  await confirmIfAsked(page, /^Ship transfer$/);
  await expect.poll(async () => (await transfer(page, made.id)).state, { message: 'in transit (API)' }).toBe('in_transit');
  expect((await ledger(page, p.id)).filter((r) => r.kind === 'transfer_out').map((r) => `${r.binId}/${r.quantityBase}`)).toEqual([`${a.main.id}/-3`]);
  await net.check('Transfer (ship)');

  // ---- Receive at destination with a shortfall reason ----
  await page.reload();
  await action(main(page), /^Receive at destination$/).click();
  const recv = await dialogOr(page, main(page));
  await recv.getByLabel(/^(Quantity )?received\b/i).first().fill('2');
  await firstReason(recv.getByLabel(/^(Shortfall reason|Reason)\b/i).first());
  await confirm(recv, /^(Receive at destination|Receive|Confirm receipt|Post receipt)$/);
  await expect.poll(async () => (await transfer(page, made.id)).state, { message: 'received (API; Gate 3 F-16 refined: the shortfall is a recorded loss)' }).toBe('received');
  const done = await transfer(page, made.id);
  expect(done.lines.map((l) => [l.quantityShipped, l.quantityReceived, l.shortfall])).toEqual([[3, 2, 1]]);
  expect(done.lines[0].shortfallReason, 'the shortfall reason is recorded').toBeTruthy();
  const moves = await ledger(page, p.id);
  expect(moves.filter((r) => r.kind === 'transfer_in').map((r) => `${r.binId}/${r.quantityBase}`), 'transfer in at the destination').toEqual([`${b.main.id}/2`]);
  expect((await part(page, p.id)).onHand, 'On hand 4 (5 - 3 shipped + 2 received)').toBe(4);
  await net.check('Transfer (receive)');

  // ---- the ledger shows the transfer rows ----
  await page.goto('/parts/stock/ledger');
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(/^Stock movements$/);
  await searchParts(page, p.partNumber);
  await expect.poll(async () => rows(page).filter({ hasText: p.partNumber }).filter({ hasText: /transfer/i }).count(), { message: 'transfer out and in rows on screen' }).toBeGreaterThanOrEqual(2);
  await net.check('Stock movements (transfers)');
});

test('INV-13-AC6 RS6 Storeroom user at the source site only: Receive at destination is disabled with "Needs transfer permission at the destination site"', async ({ page, browser }) => {
  test.setTimeout(500_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const north = await firstSite(page);
  const b = await siteB(page);
  const p = await createPart(page, `E2E-XS-${STAMP}`, `E2E cross-site seal ${stamp}`);
  const src = await createStoreroom(page, north.id, `TN${STAMP}`.slice(0, 24), `E2E north source ${stamp}`);
  const dst = await createStoreroom(page, b.id, `TS${STAMP}`.slice(0, 24), `E2E site B store ${stamp}`);
  await receive(page, p.id, src.main.id, 2);
  const t = await shippedTransfer(page, { room: src.room, bin: src.main }, { room: dst.room, bin: dst.main }, p.id, 1);
  const clerk = await storeroomUser(page, browser, stamp, north.id);
  const s = await asPerson(browser, clerk);
  try {
    const net = watch(s.page);
    const view = await transfer(s.page, t.id);
    expect(view.receiveBlockedReason, 'API: the server says why').toBe(NEEDS_DESTINATION);
    expect(view.allowedActions, 'API: no receive').not.toContain('receive');
    await s.page.goto(`/parts/stock/transfers/${t.id}`);
    await expect(main(s.page)).toContainText(t.number);
    await expect(main(s.page).getByRole('button', { name: /^Receive at destination$/ }), 'Receive is shown disabled').toBeDisabled();
    await expect(main(s.page)).toContainText(NEEDS_DESTINATION);
    expect((await transfer(s.page, t.id)).state, 'still in transit').toBe('in_transit');
    await net.check('Transfer (Storeroom user, source site only)');
  } finally {
    await s.ctx.close();
    await cancelTransfer(page, t.id);
  }
});

test('PMS-17-R5-AC1 PM form: Pick from catalogue on a part line keeps the part on save', async ({ page }) => {
  test.setTimeout(400_000);
  const net = watch(page);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const p = await createPart(page, `E2E-GRS-${STAMP}`, `E2E grease cartridge ${stamp}`);
  const id = await draftPm(page, `E2E R2 PM parts ${stamp}`);
  await page.goto(`/scheduling/pm/${id}/edit`);
  const f = page.locator('form[data-ww-form="pm-form"]');
  await expect(f).toBeVisible();
  const sec = f.getByRole('group', { name: 'Parts', exact: true }); // Developer correction: the outer unnamed fieldset also contains the Parts legend
  await sec.getByRole('button', { name: /^Add part line$/ }).click();
  const lineGroup = sec.getByRole('group', { name: /^Part line \d+$/ }).last();
  await lineGroup.getByRole('button', { name: /^Pick from catalogue/ }).click(); // Developer correction: the name carries the line number
  const scope = await dialogOr(page, lineGroup);
  await pickPart(scope, PART_FIELD, p.partNumber, p.partNumber);
  if (scope !== lineGroup) {
    const use = scope.getByRole('button', { name: /^(Use part|Choose|Select|Pick|Add)$/ });
    if (await use.count()) await use.last().click();
  }
  await lineGroup.getByLabel(/^Quantity\b/).first().fill('1');
  const desc = lineGroup.getByLabel(/^Description\b/).first();
  if (!(await desc.inputValue())) await desc.fill(p.description); // the server defaults it from the part; the form may leave it to the server
  const unit = lineGroup.getByLabel(/^Unit\b/).first();
  if ((await unit.evaluate((e) => e.tagName)) !== 'SELECT' && !(await unit.inputValue())) await unit.fill('each');
  await f.getByRole('button', { name: /^(Save as [Dd]raft|Save changes)$/ }).first().click();
  await expect.poll(async () => (await pmView(page, id)).partLines?.map((l) => l.partId ?? null) ?? [], { message: 'the part is kept (API)' }).toContain(p.id);
  await net.check('PM form (pick from catalogue)');
  await page.goto(`/scheduling/pm/${id}/edit`);
  await expect(page.locator('form[data-ww-form="pm-form"] fieldset').filter({ has: page.locator('legend').filter({ hasText: /^Parts\b/ }) }).first(), 'the line shows the part after reload')
    .toContainText(p.partNumber);
  await net.check('PM form (reopened)');
});

test('AST-20-R5-AC1 asset parts list: Link to part links a free-text line to a catalogue part', async ({ page }) => {
  test.setTimeout(300_000);
  const net = watch(page);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const asset = await cwp01(page);
  const description = `E2E mechanical seal 35 mm ${stamp}`;
  const line = await bomLine(page, asset.id, description);
  const p = await createPart(page, `E2E-SEAL-${STAMP}`, `E2E mechanical seal ${stamp}`);
  await page.goto(`/assets/${asset.id}`);
  await expect(page.getByRole('heading', { level: 1 })).toContainText(asset.tag);
  const tab = main(page).getByRole('tab', { name: /^Parts list\b/ });
  if (await tab.count()) await tab.first().click();
  const sec = page.locator('#t-partslist');
  const row = sec.getByRole('row').filter({ hasText: description }).first();
  await expect(row).toBeVisible();
  await row.getByRole('button', { name: /^Link to part\b/ }).click();
  const scope = await dialogOr(page, sec); // Developer correction: the link form opens in its own row under the line
  await pickPart(scope, PART_FIELD, p.partNumber, p.partNumber);
  await confirm(scope, /^(Link|Link to part|Save)$/);
  await expect.poll(async () => (await bom(page, asset.id)).find((r) => r.id === line.id)?.partId, { message: 'linked (API)' }).toBe(p.id);
  await expect(sec.getByRole('row').filter({ hasText: description }).first(), 'the row shows the part number').toContainText(p.partNumber);
  await net.check('Asset parts list (link to part)');
});

test('PLN-06-R5-AC2 readiness: an order with a short catalogue part is not ready and the panel shows "Parts short: 1 line"', async ({ page }) => {
  test.setTimeout(300_000);
  const net = watch(page);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const { p } = await stockedDefault(page, `E2E-SHT-${STAMP}`, `E2E short gasket ${stamp}`, 1, stamp);
  const o = await techOrder(page, `E2E R2 readiness ${stamp}`);
  await catalogueLine(page, o.id, p.id, 3);
  const r = await readiness(page, o.id);
  const parts = r.components?.find((c) => c.key === 'parts');
  expect(parts, 'a parts component').toBeTruthy();
  expect([parts!.state, parts!.reason], 'API: short with the reason').toEqual(['not_ok', PARTS_SHORT_ONE]);
  expect(r.overall, 'not ready').not.toBe('ready');
  const panel = await readinessPanel(page, o.id);
  await expect(panel, 'the parts reason on the panel').toContainText(PARTS_SHORT_ONE);
  await net.check('Work order readiness (parts short)');
});

// ================================================================================================ @phone (320 px)

test('@phone WOM-21-R5-AC13 WOM-21-AC5 INV-04-AC2 at 320 px: the parts panel, Add part by typed P- code and the Issue dialog (hazard banner) without sideways scroll; the issue posts', async ({ browser }) => {
  test.setTimeout(500_000);
  const admin = await as(browser, ADMIN);
  const toni = await as(browser, TECH, 320);
  try {
    const { p, room, bin } = await stockedDefault(admin.page, `E2E-PHN-${STAMP}`, `E2E phone hazard grease ${stamp}`, 3, stamp, { hazardous: true });
    await uploadSds(admin.page, p.id, `E2E SDS phone ${stamp}`);
    const t = toni.page;
    const net = watch(t);
    const o = await startedOrder(admin.page, t, `E2E R2 phone issue ${stamp}`);
    await t.goto(`/work/${o.id}`);
    const parts = await partsPanel(t);
    await t.waitForLoadState('networkidle');
    await fitsWidth(t, 'Execute screen with the parts panel at 320 px');

    // ---- Add part by the typed P- code ----
    await parts.getByRole('button', { name: /^Add part$/ }).first().click();
    const add = addPartDialog(t);
    await expect(add).toBeVisible();
    await fitsWidth(t, 'Add part dialog at 320 px');
    await pickCatalogue(add, p.shortCode, p.partNumber);
    await add.getByLabel(/^Quantity\b/).first().fill('1');
    await confirm(add, ADD_SUBMIT);
    await expect(addPartDialog(t)).toBeHidden();
    await expect.poll(async () => (await partLines(t, o.id)).filter((l) => l.partId === p.id).length, { message: 'the P- code resolved to the part' }).toBe(1);
    const line = (await partLines(t, o.id)).find((l) => l.partId === p.id)!;
    const row = lineRow(parts, p.partNumber);
    await expect(row).toBeVisible();
    await fitsWidth(t, 'Parts panel with a catalogue line at 320 px');

    // ---- Issue dialog at 320 px ----
    await lineButton(row, 'Issue').click();
    const issue = issueDialog(t);
    await expect(issue).toBeVisible();
    await expect(issue.getByText(/Hazardous part/).first()).toBeVisible();
    await expect(issue.getByRole('link', { name: /^Open safety data sheet/ }).first()).toBeVisible();
    await fitsWidth(t, 'Issue dialog at 320 px');
    const code = issue.getByLabel(/^(Scan|Type the part|Part number|Part or bin code|Code)\b/i).first();
    if ((await code.count()) && (await code.isVisible())) await code.fill(p.shortCode);
    await chooseBinIn(issue, /^Bin\b/, room.code, bin.code);
    await issue.getByLabel(/^Quantity\b/).first().fill('1');
    await confirm(issue, ISSUE_SUBMIT);
    await expect(issueDialog(t)).toBeHidden();
    await expect.poll(async () => (await lineOf(t, o.id, line.id)).issuedQuantity, { message: 'issued 1 (API)' }).toBe(1);
    expect((await ledger(admin.page, p.id)).filter((r) => r.kind === 'issue').length, 'one issue row').toBe(1);
    expect((await part(t, p.id)).onHand).toBe(2);
    await expect(row).toContainText(/Issued/);
    await fitsWidth(t, 'Parts panel after the issue at 320 px');
    expect(await t.evaluate(() => document.documentElement.scrollWidth), 'no sideways scroll').toBeLessThanOrEqual(320);
    await net.check('Parts panel and Issue dialog (phone)');
  } finally {
    await toni.ctx.close();
    await admin.ctx.close();
  }
});

