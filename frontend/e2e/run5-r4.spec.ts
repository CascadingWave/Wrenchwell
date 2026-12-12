import { readFileSync } from 'node:fs';
import { Locator, Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { firstSite, fitsWidth } from './support-r2b';
import { as } from './support-r4b';
import {
  ADMIN, Person, apiWrite, asPerson, createPart, createStoreroom, ledger, main, opId, openPartsGroup, receive, rows, searchParts, secondAdmin, sidebar,
  storeroomUser, watch,
} from './support-run5a';
import { catalogueLine, lineRow, partLines, partsPanel, pickPart, techOrder } from './support-run5b';
import { chooseIn, confirmIfAsked, control, createVendor, dialogOr, fillIfShown, fillIn, num, readyVendor, reorderRows, sentOrder, stepHeading, stockLevels, vendor } from './support-run5c';
import {
  BLIND_COPY, CAL_STATUS_TEXT, COUNT_STEPS, EMPTY_BIN_COPY, FORBIDDEN_CAL_WORDS, NEXT_DUE, PERFORMED_ON, addContact, asset, bare, calRecord, calibrationRows, cancelCount,
  countRaw, countReviewRaw, countSheet, countsOf, csvLine, draftCalibration, newAsset, setInstrument, systemQuantityKeys,
} from './support-run5d';

// Run 5 round R4b (counts INV-28, calibration INV-30, imports and exports INV-33, carry-overs K237/K238) on the live stack, seeded
// organization acme. Written by QA BEFORE the frontend exists, against the binding contract r4_design.md sections 0 (forks K227-K241), 4
// (screens and copy) and 5 (API), spec_digest.md R4, the mockups scr-cnt-list, scr-wiz-cycle-count, scr-cnt-review, scr-cal-list,
// scr-cal-record, scr-imp-parts-vendors-stock, and the JSON the backend tests read (Tests.Integration/Run5/R5R4Support.cs). People: the
// Storeroom user (North Plant only; inventory.count) counts; Avery Admin (inventory.count, counted nothing) reviews, approves and posts; for
// calibration Avery records (and is the performer) and the second Administrator approves and seals (K228: neither performer nor recorder).
// Every page counts failed requests (response >= 400, requestfailed) and attaches the count. Allow-listed deliberate refusal (by name):
// RECORDER_APPROVE = POST /inventory/calibration/{id}/approve 409 (approver_is_performer), only when the screen offers the button to the
// recorder instead of disabling it. The counter's own approve is tried out of band (API request context, not a page request) and must be 409.
//   1. chained happy path (RV watch-run): Storeroom: Counts -> Plan a count -> Step 1 of 4 (storeroom, ad hoc, part, blind; the blind copy)
//      -> Step 2 of 4 (counted 136; "Enter 0 if the bin is empty."; no system quantity on screen) -> Step 3 of 4 (still no system quantity)
//      -> Step 4 of 4 -> Submit counts -> the counter's review offers no usable Approve and the API refuses approver_is_counter ->
//      Avery opens the review: System quantity 137, Counted 136, Variance -1 -> Approve -> Post count -> Stock movements shows the adjust.
// Desktop, each with its own data: calibration (instrument flag on the asset screen, Record calibration with one in- and one
// out-of-tolerance point, the recorder cannot approve, the second Administrator "Approve and seal", follow-up work order link, no edit
// control, list status, never "compliant"/"certified"); stock_levels import (template download, dry run Opening + a row error, skip bad rows,
// commit, ledger opening); exports (parts and calibration lists produce .csv with a BOM); Reorder off; vendor contact edit; on-order
// expected date in the availability pill (skipped with a note when the API does not return it); the menu shows Counts and Calibration.
// @phone (320 px): the count wizard steps without sideways scroll.
// Deterministic: quantities stay inside the 2 percent variance threshold (137 -> 136, no recount or waiver needed); fixed dates
// (performed 2026-11-02, next due 2027-05-01, PO needed by 2030-06-28); no weekday dependence.
// Selector assumptions (the builder must honour them; listed in the QA report): menu Parts group links "Counts" (/parts/counts) and
// "Calibration" (/parts/calibration). Counts: h1 "Counts", "Plan a count" (or "Start count wizard") -> /parts/counts/new/step/1; headings
// carry the four step titles exactly; step 1 fields "Storeroom" (option text has the code), "Count tier" (or "Tier"/"Scope", option "Ad hoc")
// when shown, a part picker labelled "Part" or "Parts" (listbox options name the part number), radio/checkbox "Blind (expected quantity
// hidden)"; step 2 "Counted quantity" per line; "Next"; step 4 "Submit counts". Review /parts/counts/:id/review: "System quantity",
// "Counted", "Variance" columns, "Approve variances" (or "Approve"), "Post count". Calibration: asset screen checkbox "Measuring instrument"
// (+ Save when the screen saves explicitly); /parts/calibration list (h1 "Calibration", "Record calibration" or "Record", a status filter
// with an "All" option or "All instruments", "Export CSV"/"Download CSV"); record form: "Instrument" picker, "Calibration date",
// "Calibrated by" (select of people) or "Provider", "Standard used", "Next due", per point "Nominal value" (or "Point"), "Unit", "As found",
// "As left", "Tolerance plus", "Tolerance minus", "Add point", submit "Record calibration" (or "Save draft"); "Approve and seal" (disabled
// for the recorder or refused); after approval a link to the follow-up work order and no "Edit"/"Save draft". Imports: the existing wizard
// with the template "Stock levels" (button "Download the Stock levels template"), dry run rows naming "Opening". Lists: "Export CSV" or
// "Download CSV". Reorder suggestions: per row a "Reorder off" checkbox, switch or button. Vendor contacts: row "Edit" -> Role -> Save.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const STAMP = stamp.toUpperCase();
const RECORDER_APPROVE = /^\/api\/v1\/inventory\/calibration\/[0-9a-f-]{36}\/approve$/;
// FAIL_NEXT_DUE = POST /inventory/calibration 422 (next_due_not_allowed_on_fail, review fix C1): the deliberate first try of the failing
// record with a Next due; the server shows its reason at the Next due field and nothing is saved
const CAL_CREATE = /^\/api\/v1\/inventory\/calibration$/;
const EXPORT = /^(Download CSV|Export CSV)$/;

/** A part with `quantity` in MAIN of a new North Plant storeroom. */
async function stocked(admin: Page, tag: string, quantity: number) {
  const site = await firstSite(admin);
  const p = await createPart(admin, `E2E-${tag}-${STAMP}`, `E2E Run 5 R4 ${tag.toLowerCase()} part`);
  const { room, main: bin } = await createStoreroom(admin, site.id, `${tag}${STAMP}`.slice(0, 24), `E2E R4 ${tag.toLowerCase()} store ${stamp}`);
  if (quantity > 0) await receive(admin, p.id, bin.id, quantity);
  return { site, p, room, bin };
}

/** Walks the count wizard as the counter for one part; checks the blind copy and that no system quantity shows; returns the sheet id. */
async function countThroughWizard(page: Page, roomCode: string, partNumber: string, counted: number, systemQty: number, roomId: string, phone = false): Promise<string> {
  const fits = async (what: string) => { if (phone) { await page.waitForLoadState('networkidle'); await fitsWidth(page, what); } };
  const blindChecks = async (where: string) => {
    await expect(main(page).getByText(/^System quantity$/), `${where}: no system quantity column for the counter`).toHaveCount(0);
    await expect(main(page), `${where}: the system quantity is not on screen`).not.toContainText(bare(systemQty));
  };
  await page.goto('/parts/counts');
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(/^Counts$/);
  await control(main(page), /^(Plan a count|Start count wizard)$/).click();
  await expect(page).toHaveURL(/\/parts\/counts\/new\/step\/1/);
  await expect(stepHeading(page, COUNT_STEPS[0])).toBeVisible();
  await chooseIn(main(page), /^Storeroom\b/, roomCode);
  const tier = main(page).getByLabel(/^(Count tier|Tier|Scope)\b/).locator('visible=true').first();
  if ((await tier.count()) && (await tier.evaluate((e) => e.tagName)) === 'SELECT') await chooseIn(main(page), /^(Count tier|Tier|Scope)\b/, 'Ad hoc');
  else {
    const adhoc = main(page).getByRole('radio', { name: /^Ad hoc\b/ });
    if (await adhoc.count()) await adhoc.first().check();
  }
  await pickPart(main(page), /^(Parts?|Add a part)\b/, partNumber, partNumber);
  const blind = main(page).getByRole('radio', { name: /^Blind \(expected quantity hidden\)$/ }).or(main(page).getByRole('checkbox', { name: /^Blind \(expected quantity hidden\)$/ }));
  if (await blind.count()) await blind.first().check();
  await expect(main(page).getByText(BLIND_COPY).first(), 'the blind copy').toBeVisible();
  await fits('Count wizard step 1 at 320 px');
  await control(main(page), /^Next$/).click();

  await expect(page).toHaveURL(/\/step\/2/);
  await expect(stepHeading(page, COUNT_STEPS[1])).toBeVisible();
  await expect(main(page).getByText(EMPTY_BIN_COPY).first(), 'the empty-bin copy').toBeVisible();
  await expect(main(page)).toContainText(partNumber);
  await blindChecks('Step 2');
  await fillIn(main(page), /^Counted quantity\b/, String(counted));
  await fits('Count wizard step 2 at 320 px');
  const sheets = await countsOf(page, roomId);
  expect(sheets.length, 'one sheet planned for the storeroom (API)').toBe(1);
  const sheetId = sheets[0].id;
  const raw = await countRaw(page, sheetId);
  expect(raw.status).toBe(200);
  expect(systemQuantityKeys(raw.body), 'API: the counter view carries no system quantity (K230)').toEqual([]);
  await control(main(page), /^Next$/).click();

  await expect(page).toHaveURL(/\/step\/3/);
  await expect(stepHeading(page, COUNT_STEPS[2])).toBeVisible();
  await expect(main(page)).toContainText(num(counted));
  await blindChecks('Step 3');
  await fits('Count wizard step 3 at 320 px');
  await control(main(page), /^Next$/).click();

  await expect(page).toHaveURL(/\/step\/4/);
  await expect(stepHeading(page, COUNT_STEPS[3])).toBeVisible();
  await blindChecks('Step 4');
  await fits('Count wizard step 4 at 320 px');
  await control(main(page), /^Submit counts$/).click();
  await confirmIfAsked(page, /^Submit counts$/);
  await expect.poll(async () => (await countSheet(page, sheetId)).state, { message: 'submitted (API)' }).toBe('submitted');
  return sheetId;
}

/** Fills the nth visible field of a label (per-point inputs). */
async function fillNth(scope: Locator, label: RegExp, n: number, value: string, optional = false): Promise<void> {
  const f = scope.getByLabel(label).locator('visible=true').nth(n);
  if (optional && !(await f.count())) return;
  await expect(f, `${label} #${n + 1}`).toBeVisible();
  await f.fill(value);
}

// ================================================================================================ 1. chained happy path

test('INV-28-AC1 INV-28-AC2 INV-28-AC5 INV-28-AC7 chain: the Storeroom user counts blind through the 4 steps -> the counter cannot approve -> another count holder reviews the variance, approves and posts -> Stock movements shows the adjust', async ({ page, browser }) => {
  test.setTimeout(900_000);
  const net = watch(page);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const { site, p, room, bin } = await stocked(page, 'CNT', 137);
  const clerk = await storeroomUser(page, browser, stamp, site.id);
  const s = await asPerson(browser, clerk);
  let sheetId = '';
  try {
    const ns = watch(s.page);
    // ---- the menu item ----
    await s.page.goto('/');
    await openPartsGroup(s.page);
    await sidebar(s.page).getByRole('link', { name: 'Counts', exact: true }).click();
    await expect(s.page).toHaveURL(/\/parts\/counts$/);
    await ns.check('Counts (menu)');

    // ---- the 4 steps, blind ----
    sheetId = await countThroughWizard(s.page, room.code, p.partNumber, 136, 137, room.id);
    await ns.check('Count wizard (blind)');

    // ---- the counter cannot approve (screen and API) ----
    await s.page.goto(`/parts/counts/${sheetId}/review`);
    await expect(main(s.page)).toContainText((await countSheet(s.page, sheetId)).number);
    const counterApprove = main(s.page).getByRole('button', { name: /^Approve( variances)?$/ });
    if (await counterApprove.count()) await expect(counterApprove.first(), 'Approve disabled for the counter').toBeDisabled();
    await expect(main(s.page).getByText(/^System quantity$/), 'no system quantity for the counter on the review').toHaveCount(0);
    await expect(main(s.page)).not.toContainText(bare(137));
    const counterReview = await countReviewRaw(s.page, sheetId);
    if (counterReview.status === 200) expect(systemQuantityKeys(counterReview.body), 'API: the counter review has no system quantity').toEqual([]);
    else expect([403, 409], 'API: the counter review is refused').toContain(counterReview.status);
    const self = await apiWrite<{ code?: string }>(s.page, 'POST', `/api/v1/inventory/counts/${sheetId}/approve`, { waiveNote: null }, opId());
    expect([self.status, self.body?.code], 'API: the counter cannot approve').toEqual([409, 'approver_is_counter']);
    expect((await countSheet(s.page, sheetId)).state, 'still submitted').toBe('submitted');
    await ns.check('Count review (counter)');
  } finally {
    await s.ctx.close();
  }

  // ---- another count holder: the variance, Approve, Post ----
  await page.goto(`/parts/counts/${sheetId}/review`);
  await expect(main(page).getByText(/^System quantity$/).first(), 'the approver sees the system quantity').toBeVisible();
  const row = rows(page).filter({ hasText: p.partNumber }).first();
  // Developer (K247): numbers are read per cell (a row's text runs its cells together, e.g. "MAIN137136-1")
  const cell = (re: RegExp) => row.locator('td, [role="cell"]').filter({ hasText: re }).first();
  await expect(cell(num(137)), 'system quantity 137').toBeVisible();
  await expect(cell(num(136)), 'counted 136').toBeVisible();
  await expect(cell(/(?<![\d.])[-−]1(\.0{1,4})?(?![\d.])/), 'variance -1').toBeVisible();
  await control(main(page), /^Approve( variances)?$/).click();
  const waive = await dialogOr(page, main(page));
  await fillIfShown(waive, /^(Waive note|Waiver note|Note)\b/, 'Within threshold (E2E)');
  await confirmIfAsked(page, /^Approve( variances)?$/);
  await expect.poll(async () => (await countSheet(page, sheetId)).state, { message: 'approved (API)' }).toBe('approved');
  await control(main(page), /^Post count$/).click();
  await confirmIfAsked(page, /^Post count$/);
  await expect.poll(async () => (await countSheet(page, sheetId)).state, { message: 'posted (API)' }).toBe('posted');
  const adjusts = (await ledger(page, p.id)).filter((r) => r.kind === 'adjust');
  expect(adjusts.map((r) => `${r.binId}/${r.quantityBase}`), 'one adjust of -1 into MAIN').toEqual([`${bin.id}/-1`]);
  await net.check('Count review (approve, post)');

  await page.goto('/parts/stock/ledger');
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(/^Stock movements$/);
  await searchParts(page, p.partNumber);
  const move = rows(page).filter({ hasText: p.partNumber }).filter({ hasText: /adjust/i }).first();
  await expect(move, 'the adjust row').toBeVisible();
  await expect(move).toContainText(/(?<![\d.])[-−]1(\.0{1,4})?(?![\d.])/);
  await expect(move).toContainText(/Count variance/);
  await net.check('Stock movements (count adjust)');
});

// ================================================================================================ desktop, each with its own data

test('INV-30-AC1 INV-30-AC3 INV-30-AC4 INV-30-AC6 calibration: flag the instrument, record one in- and one out-of-tolerance point, the recorder cannot approve, another Administrator approves and seals, follow-up work order linked, sealed record has no edit control', async ({ page, browser }) => {
  test.setTimeout(700_000);
  const net = watch(page);
  net.allow('POST', RECORDER_APPROVE, [409]);
  net.allow('POST', CAL_CREATE, [422]); // FAIL_NEXT_DUE (in-flight fix after review fix round 1)
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const inst = await newAsset(page, `E2E-PG-${STAMP}`, `E2E pressure gauge ${stamp}`);

  // ---- the instrument flag on the asset screen ----
  await page.goto(`/assets/${inst.id}`);
  await expect(page.getByRole('heading', { level: 1 })).toContainText(inst.tag);
  await main(page).getByRole('checkbox', { name: /Measuring instrument/ }).locator('visible=true').first().check();
  const saveAsset = main(page).getByRole('button', { name: /^Save( changes)?$/ }).locator('visible=true');
  if (await saveAsset.count()) await saveAsset.first().click();
  await expect.poll(async () => (await asset(page, inst.id)).measuringInstrument, { message: 'flagged (API)' }).toBe(true);
  await net.check('Asset (measuring instrument)');

  // ---- Record calibration ----
  await page.goto('/');
  await openPartsGroup(page);
  await sidebar(page).getByRole('link', { name: 'Calibration', exact: true }).click();
  await expect(page).toHaveURL(/\/parts\/calibration$/);
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(/^Calibration$/);
  await control(main(page), /^(Record calibration|Record)$/).click();
  await expect(page).toHaveURL(/\/parts\/calibration\/new/);
  const f = main(page);
  await chooseIn(f, /^Instrument\b/, inst.tag);
  await fillIn(f, /^Calibration date\b/, PERFORMED_ON);
  const by = f.getByLabel(/^Calibrated by\b/).locator('visible=true').first();
  if ((await by.count()) && (await by.evaluate((e) => e.tagName)) === 'SELECT') await chooseIn(f, /^Calibrated by\b/, ADMIN.name);
  else await fillIn(f, /^(Calibrated by|Provider)\b/, 'E2E Metrology (synthetic)');
  await fillIn(f, /^Standard used\b/, 'Dead-weight tester DW-7 (synthetic)');
  await fillIfShown(f, /^Next due\b/, NEXT_DUE);
  if ((await f.getByLabel(/^(Nominal( value)?|Point)\b/).locator('visible=true').count()) < 1) await control(f, /^Add point$/).click();
  await fillNth(f, /^(Nominal( value)?|Point)\b/, 0, '10');
  await fillNth(f, /^Unit\b/, 0, 'bar', true);
  await fillNth(f, /^As found\b/, 0, '10.01');
  await fillNth(f, /^Tolerance (plus|\+)/i, 0, '0.05');
  await fillNth(f, /^Tolerance (minus|-|−)/i, 0, '0.05');
  await control(f, /^Add point$/).click();
  await fillNth(f, /^(Nominal( value)?|Point)\b/, 1, '20');
  await fillNth(f, /^Unit\b/, 1, 'bar', true);
  await fillNth(f, /^As found\b/, 1, '20.30');
  await fillNth(f, /^Tolerance (plus|\+)/i, 1, '0.05');
  await fillNth(f, /^Tolerance (minus|-|−)/i, 1, '0.05');
  // In-flight fix (review fix C1): point 2 is out of tolerance with no as-left, so the record FAILS and the server refuses a Next due:
  // its reason shows at the Next due field and the draft is not saved; with the field emptied the failing draft records
  const before = (await calibrationRows(page)).filter((r) => r.assetId === inst.id && r.number).length;
  await control(f, /^(Record calibration|Save draft)$/).click();
  const dueError = f.locator('#cr-due-e');
  await expect(dueError, 'the server reason at the Next due field').toContainText(/failed calibration has no next due date/i);
  await expect(page).toHaveURL(/\/parts\/calibration\/new/);
  expect((await calibrationRows(page)).filter((r) => r.assetId === inst.id && r.number).length, 'nothing saved').toBe(before);
  await fillIn(f, /^Next due\b/, '');
  await control(f, /^(Record calibration|Save draft)$/).click();
  await expect(page).toHaveURL(/\/parts\/calibration\/[0-9a-f-]{36}/);
  const recId = new URL(page.url()).pathname.match(/\/parts\/calibration\/([0-9a-f-]{36})/)![1];
  let rec = await calRecord(page, recId);
  expect([rec.state, rec.result], 'a draft that fails (point 2 out, no as-left)').toEqual(['draft', 'fail']);
  expect(rec.number).toMatch(/^CAL-/);
  await expect(main(page)).toContainText(rec.number);
  await expect(page.locator('body'), 'never compliant or certified').not.toContainText(FORBIDDEN_CAL_WORDS);
  await net.check('Calibration record (draft)');

  // ---- the recorder cannot approve ----
  const own = main(page).getByRole('button', { name: /^Approve and seal$/ }).locator('visible=true');
  if ((await own.count()) && (await own.first().isEnabled())) {
    const answer = page.waitForResponse((r) => RECORDER_APPROVE.test(new URL(r.url()).pathname) && r.request().method() === 'POST');
    await own.first().click();
    await confirmIfAsked(page, /^Approve and seal$/);
    const res = await answer;
    expect(res.status()).toBe(409);
    const body = (await res.json()) as { code?: string; detail?: string };
    expect(body.code).toBe('approver_is_performer');
    await expect(main(page), 'the server message').toContainText(body.detail!);
  } else if (await own.count()) {
    await expect(own.first()).toBeDisabled();
  }
  expect((await calRecord(page, recId)).state, 'still a draft').toBe('draft');
  await net.check('Calibration record (recorder cannot approve)');

  // ---- another Administrator: Approve and seal ----
  const other = await secondAdmin(page, browser, stamp);
  const two = await asPerson(browser, other);
  try {
    const n2 = watch(two.page);
    await two.page.goto(`/parts/calibration/${recId}`);
    await expect(main(two.page)).toContainText(rec.number);
    await control(main(two.page), /^Approve and seal$/).click();
    await confirmIfAsked(two.page, /^Approve and seal$/);
    await expect.poll(async () => (await calRecord(two.page, recId)).state, { message: 'approved (API)' }).toBe('approved');
    rec = await calRecord(two.page, recId);
    expect(rec.followUpWorkOrderId, 'one follow-up work order (out of tolerance)').toBeTruthy();
    await two.page.reload();
    await expect(main(two.page).locator(`a[href*="${rec.followUpWorkOrderId}"]`).first(), 'the follow-up work order link').toBeVisible();
    await expect(main(two.page).getByRole('button', { name: /^(Edit|Save draft|Record calibration|Approve and seal)$/ }).locator('visible=true'), 'a sealed record has no edit control').toHaveCount(0);
    await expect(two.page.locator('body')).not.toContainText(FORBIDDEN_CAL_WORDS);
    await n2.check('Calibration record (approve and seal)');
  } finally {
    await two.ctx.close();
  }

  // ---- the list shows the status ----
  const status = (await asset(page, inst.id)).calibrationStatus ?? 'never';
  await page.goto('/parts/calibration');
  const statusFilter = main(page).getByLabel(/^Status\b/).locator('visible=true').first();
  if ((await statusFilter.count()) && (await statusFilter.evaluate((e) => e.tagName)) === 'SELECT') await chooseIn(main(page), /^Status\b/, 'All');
  else {
    const all = control(main(page), /^All instruments$/);
    if (await all.count()) await all.click();
  }
  const row = rows(page).filter({ hasText: inst.tag }).first();
  await expect(row).toBeVisible();
  await expect(row, `the status ${status}`).toContainText(CAL_STATUS_TEXT[status] ?? /\w/);
  await expect(page.locator('body')).not.toContainText(FORBIDDEN_CAL_WORDS);
  await net.check('Calibration list');
});

test('INV-33-AC3 INV-33-AC2 stock_levels import: download the template, dry run shows Opening and a row error, commit with skip bad rows, the ledger shows the opening row', async ({ page }) => {
  test.setTimeout(400_000);
  const net = watch(page);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const { p, room, bin } = await stocked(page, 'IMP', 0);
  await page.goto('/');
  await sidebar(page).getByRole('link', { name: 'Imports', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Imports', level: 1 })).toBeVisible();
  await page.getByRole('link', { name: 'Start import' }).first().click();
  await expect(page.getByRole('heading', { name: 'Import wizard', level: 1 })).toBeVisible();

  // ---- the template download gives the header ----
  const [dl] = await Promise.all([page.waitForEvent('download'), page.getByRole('button', { name: /^Download the (Stock levels|stock_levels) template$/i }).click()]);
  const header = readFileSync((await dl.path())!).toString('utf8').replace(/^﻿/, '').split(/\r?\n/)[0].split(',').map((h) => h.trim());
  for (const col of ['part_number', 'storeroom_code', 'quantity']) expect(header, `the template has ${col}`).toContain(col);
  const ghost = `E2E-NOSUCH-${STAMP}`;
  const fileName = `e2e-levels-${stamp}.csv`;
  const csv = [header.join(','), csvLine(header, { part_number: p.partNumber, storeroom_code: room.code, bin_code: 'MAIN', quantity: '12' }),
    csvLine(header, { part_number: ghost, storeroom_code: room.code, bin_code: 'MAIN', quantity: '3' })].join('\r\n') + '\r\n';

  // ---- choose, upload, mode (skip bad rows), dry run ----
  const footNext = page.locator('.ww-formfoot').getByRole('button', { name: 'Next', exact: true });
  const tpl = page.getByLabel(/^Choose template/);
  const label = ((await tpl.locator('option').filter({ hasText: /^(Stock levels|stock_levels)$/i }).first().textContent()) ?? '').trim();
  await tpl.selectOption({ label });
  await footNext.click();
  await expect(page.getByRole('heading', { name: 'Step 2: Upload CSV' })).toBeVisible();
  await page.getByLabel(/^Upload CSV/).setInputFiles({ name: fileName, mimeType: 'text/csv', buffer: Buffer.from(csv, 'utf8') });
  await footNext.click();
  await expect(page.getByText(/rows staged in batch IMP-/)).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Step 3: Choose mode' })).toBeVisible();
  await page.getByLabel(/^Skip bad rows option/).check();
  await footNext.click();
  await page.getByRole('button', { name: 'Run dry run' }).click();
  const result = page.getByRole('table', { name: 'Dry run result' }).locator('tbody tr');
  await expect(result).toHaveCount(2);
  // Developer (K247): the dry run table shows Row, Outcome and Message (no part number column), so rows are told apart by outcome
  await expect(result.filter({ hasText: /Opening/i }), 'the good row is an opening').toHaveCount(1);
  await expect(result.filter({ hasText: /error/i }), 'the unknown part is a row error').toHaveCount(1);
  await footNext.click();
  await page.getByRole('button', { name: 'Commit batch' }).click();
  await expect(page.getByRole('heading', { name: /^Import batch IMP-/, level: 1 })).toBeVisible();
  await expect(page.locator('.ww-kv')).toContainText('Committed');
  await net.check('Import wizard (stock levels)');

  // ---- the ledger: one opening row of 12 into MAIN ----
  expect((await ledger(page, p.id)).map((r) => `${r.kind}/${r.binId}/${r.quantityBase}`), 'one opening row').toEqual([`opening/${bin.id}/12`]);
  await page.goto('/parts/stock/ledger');
  await searchParts(page, p.partNumber);
  const move = rows(page).filter({ hasText: p.partNumber }).filter({ hasText: /opening/i }).first();
  await expect(move).toBeVisible();
  await expect(move).toContainText(num(12));
  await net.check('Stock movements (opening)');
});

test('INV-33-AC10 exports: Export CSV on the parts list and the calibration list produce .csv files (UTF-8 BOM) with the rows', async ({ page }) => {
  test.setTimeout(300_000);
  const net = watch(page);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const { p } = await stocked(page, 'EXP', 3);
  const inst = await newAsset(page, `E2E-MM-${STAMP}`, `E2E multimeter ${stamp}`);
  await setInstrument(page, inst.id);
  await draftCalibration(page, inst.id);

  for (const [url, heading, needle, where] of [['/parts', /^Parts$/, p.partNumber, 'Parts list'], ['/parts/calibration', /^Calibration$/, inst.tag, 'Calibration list']] as const) {
    await page.goto(url);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(heading);
    const [download] = await Promise.all([page.waitForEvent('download'), control(main(page), EXPORT).click()]);
    expect(download.suggestedFilename(), `${where}: a .csv file`).toMatch(/\.csv$/i);
    const bytes = readFileSync((await download.path())!);
    expect([bytes[0], bytes[1], bytes[2]], `${where}: UTF-8 BOM`).toEqual([0xef, 0xbb, 0xbf]);
    expect(bytes.subarray(3).toString('utf8'), `${where}: the row`).toContain(needle);
    await net.check(`${where} (export)`);
  }
  expect((await calibrationRows(page)).length, 'API: the calibration list answers').toBeGreaterThan(0);
});

test('INV-20 K238 Reorder off: the toggle on Reorder suggestions turns reorder off for the part and storeroom', async ({ page }) => {
  test.setTimeout(300_000);
  const net = watch(page);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const { p, room } = await stocked(page, 'ROF', 2);
  await stockLevels(page, p.id, room.id, 5, 10);
  expect((await reorderRows(page, room.id)).find((r) => r.partId === p.id)?.triggered, 'API: suggested before').toBe(true);
  await page.goto('/parts/stock/reorder');
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(/^Reorder suggestions$/);
  const row = rows(page).filter({ hasText: p.partNumber }).first();
  await expect(row).toBeVisible();
  const toggle = row.getByRole('checkbox', { name: /Reorder off/ }).or(row.getByRole('switch', { name: /Reorder off/ }));
  if (await toggle.count()) await toggle.first().check();
  else await row.getByRole('button', { name: /^Reorder off\b/ }).click();
  await confirmIfAsked(page, /^(Reorder off|Turn off|Confirm)$/);
  await expect.poll(async () => {
    const r = (await reorderRows(page, room.id)).find((x) => x.partId === p.id) as { triggered?: boolean; reasons?: string[] } | undefined;
    return !r || r.triggered === false || (r.reasons ?? []).some((x) => /reorder off/i.test(x));
  }, { message: 'reorder off (API)' }).toBe(true);
  await net.check('Reorder suggestions (reorder off)');
});

test('INV-22 K238 vendor contact edit: Edit on a contact changes its role', async ({ page }) => {
  test.setTimeout(300_000);
  const net = watch(page);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const v = await createVendor(page, `E2E Contact Edit Supply ${STAMP}`);
  const contactName = `Jo Synthetic ${stamp}`;
  await addContact(page, v.id, contactName, 'Counter sales');
  await page.goto(`/purchasing/vendors/${v.id}`);
  await expect(page.getByRole('heading', { level: 1 })).toContainText(v.name);
  const tab = main(page).getByRole('tab', { name: /^Contacts\b/ });
  if (await tab.count()) await tab.first().click();
  const row = rows(page).filter({ hasText: contactName }).first();
  await expect(row).toBeVisible();
  await row.getByRole('button', { name: /^Edit\b/ }).click();
  const scope = await dialogOr(page, row);
  await fillIn(scope, /^Role\b/, 'Accounts');
  await scope.getByRole('button', { name: /^(Save contact|Save)$/ }).last().click();
  await expect.poll(async () => (await vendor(page, v.id)).contacts.find((c) => c.name === contactName) as unknown as { role?: string } | undefined, { message: 'the role changed (API)' })
    .toMatchObject({ role: 'Accounts' });
  await expect(rows(page).filter({ hasText: contactName }).first()).toContainText('Accounts');
  await net.check('Vendor (contact edit)');
});

test('INV-16-AC4 K237 the availability pill on the work order shows the on-order expected date (when the API returns it)', async ({ page, browser }) => {
  test.setTimeout(500_000);
  const net = watch(page);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const site = await firstSite(page);
  const p = await createPart(page, `E2E-OOE-${STAMP}`, `E2E on-order filter ${stamp}`);
  const { room } = await createStoreroom(page, site.id, `OOE${STAMP}`.slice(0, 24), `E2E R4 on-order store ${stamp}`);
  const v = await readyVendor(page, `E2E On Order Supply ${STAMP}`, p.id);
  const other: Person = await secondAdmin(page, browser, stamp);
  const two = await asPerson(browser, other);
  try {
    await sentOrder(page, two.page, site.id, v.id, p.id, room.id, 4, 3);
  } finally {
    await two.ctx.close();
  }
  const o = await techOrder(page, `E2E R4 on order ${stamp}`);
  await catalogueLine(page, o.id, p.id, 2);
  const line = (await partLines(page, o.id)).find((l) => l.partId === p.id)!;
  const returned = JSON.stringify(line).includes('2030-06-28');
  test.skip(!returned, 'K237: the part line view does not carry the on-order expected date yet (PartAvailabilityRow only); noted for Gate 4');
  await page.goto(`/work-orders/${o.id}`);
  const parts = await partsPanel(page);
  await expect(lineRow(parts, p.partNumber), 'the expected date in the pill').toContainText('2030-06-28');
  await net.check('Work order parts (on-order expected)');
});

// ================================================================================================ @phone (320 px)

test('@phone INV-28-AC9 at 320 px: the blind count wizard, every step without sideways scroll', async ({ browser }) => {
  test.setTimeout(600_000);
  const admin = await as(browser, ADMIN);
  let sheetId = '';
  try {
    const { site, p, room } = await stocked(admin.page, 'CPH', 25);
    const clerk = await storeroomUser(admin.page, browser, stamp, site.id);
    const s = await asPerson(browser, clerk, { width: 320, height: 640 });
    try {
      const net = watch(s.page);
      sheetId = await countThroughWizard(s.page, room.code, p.partNumber, 24, 25, room.id, true);
      await s.page.waitForLoadState('networkidle');
      await fitsWidth(s.page, 'Count wizard after submit at 320 px');
      await net.check('Count wizard (phone)');
    } finally {
      await s.ctx.close();
    }
  } finally {
    if (sheetId) await cancelCount(admin.page, sheetId);
    await admin.ctx.close();
  }
});
