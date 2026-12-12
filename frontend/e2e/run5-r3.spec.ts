import { readFileSync } from 'node:fs';
import { Locator, Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { firstSite, fitsWidth } from './support-r2b';
import { as } from './support-r4b';
import { ADMIN, asPerson, cellUnder, createPart, createStoreroom, ledger, main, receive, rows, secondAdmin, storeroomUser, watch } from './support-run5a';
import { lineRow, partLines, partsPanel, pdf, pickPart, techOrder } from './support-run5b';
import {
  FAR_EXPIRY, NEEDED_BY, PurchaseOrder, RECORDED_AS_SENT, SELF_APPROVAL, SEND_COPY, WIZARD_STEPS, approveRequisition, chooseIn, confirmIfAsked, control, createVendor, dialogOr,
  fillIfShown, fillIn, num, purchaseOrder, readyVendor, receipt, receiptsOf, reorderRows, requisition, requisitionsOf, sentOrder, stepHeading, stockLevels, vendor,
  vendorsNamed,
} from './support-run5c';

// Run 5 round R3b (purchasing: vendors, requisitions, purchase orders, receiving, reorder, direct purchase; INV-22, INV-23, INV-24, INV-18,
// INV-20, INV-19 direct cost on the order) on the live stack, seeded organization acme. Written by QA BEFORE the frontend exists, against the
// binding contract r3_design.md section 5 (routes under /purchasing, labels, copy rule), spec_digest.md R3 and the mockups scr-ven-*,
// scr-req-*, scr-po-*, scr-wiz-po-receive, scr-rcv-list, scr-stk-reorder; backend as built (PurchasingEndpoints.cs, PurchasingViews.cs).
// People (duty separation, spec 5.6): Avery Admin raises requisitions and runs orders (requester); a second Administrator approves; the
// Storeroom user (North Plant only) receives (receiver != requester and != approver). Set-up through the product API; the journey through
// the UI. Every page counts failed requests (response >= 400, requestfailed) and attaches the count; the only allow-listed refusals are the
// two deliberate negatives: POST /purchasing/vendors 409 (duplicate name) and POST /purchasing/requisitions/{id}/submit 422 (no estimated cost),
// plus CREATOR_APPROVE in the chain: POST /purchasing/orders/{id}/approve 409 po_creator_cannot_approve (Gate 4 K256), only if the page offers
// Approve to the PO creator instead of disabling it. K256/K255/K260: every approval or decision is made by a person who is not the creator,
// requester, submitter or editor (the second Administrator approves the requisition and the purchase order).
//   1. chained happy path (RV watch-run): New vendor -> Save vendor -> Add contact -> Add certificate -> Add part -> Make preferred ->
//      New requisition (vendor, line, Needed by) -> Save as draft -> Submit for approval -> the requester's Approve is disabled with "You
//      raised this requisition" -> the second Administrator approves -> Create purchase order -> Approve -> Record send (the dialog copy) ->
//      "Recorded as sent", never "sent to the vendor" -> Print view (text/html) -> Download CSV -> the Storeroom user receives 6 of 10 through
//      the 5-step wizard -> Partially received, backorder 4, ledger receive 6.
// Desktop, each with its own data: duplicate vendor name (negative); Submit without an estimated cost (negative); over-receipt (5 ordered,
// 7 counted) held and listed under Held on the receipts page; reorder "Create requisition draft"; work order parts panel "Request purchase"
// -> direct purchase -> "Record purchase" puts the cost on the order (a used line, no part, no stock movement).
// @phone (320 px): the receive wizard, partial receipt of 2 of 5, every step without sideways scroll.
// Deterministic: fixed far dates (certificate expiry 2030-12-31, needed by 2030-06-28), no weekday or clock dependence; work orders are
// created through the API (Approved, as run3-r5a). Fresh vendors per test, so the split check (same requester and vendor in 24 h) never
// fires; if the related-requisitions tick is shown anyway it is ticked.
// Selector assumptions (the builder must honour them; listed in the QA report): routes /purchasing/vendors, /new, /:id, /:id/edit;
// /purchasing/requisitions, /new (direct: from "Request purchase" with the work order prefilled), /:id, /:id/approve; /purchasing/orders/:id
// (+ /print); /purchasing/receiving (receipts) and /purchasing/receiving/new/step/:n; /parts/stock/reorder. Vendor form: "Vendor name",
// "Payment terms", "Save vendor"; on the vendor (detail or edit) "Add contact" (Name, Role, Email, Phone), "Add certificate" (Certificate file,
// Insurer, Policy number, Expiry date), "Add part" (Part picker, Lead time (days)), row "Make preferred". Requisition form: "Vendor", "Site"
// (when shown), "Add line" then Part, Quantity, "Estimated cost (USD)", Storeroom (or Ship to), "Needed by"; "Save as draft", "Submit for
// approval"; approve page "Approve" (disabled with the server reason), optional checkbox "I have seen the related requisitions"; the
// requisition shows "Create purchase order" and, for a direct one, "Record purchase" (dialog: Vendor, Quantity, Unit price, Reference; submit
// "Record purchase"). PO detail: h1 with the number, "Approve", "Record send" (dialog with the copy, "How it was sent" or "Method" select with
// Printed, optional Reference, submit "Record send" or "Record as sent"), "Recorded as sent", "Print view", "Download CSV", a Lines table with a
// "Backorder" column. Wizard: headings carry the step names; "Purchase order number", "Received now" (per line), "Packing slip number",
// "Bin" (per line), "Next", final "Receive"; step 3 names an over-receipt ("Over-receipt", held). Receipts list: a "Held" filter (checkbox,
// tab or button) and rows with the receipt number and "Held". Reorder: rows with a checkbox, "Create requisition draft" (the name may add
// "for 1 selected"). Work order detail parts panel: "Request purchase". Errors show the server detail text.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const STAMP = stamp.toUpperCase();
const VENDORS = /^\/api\/v1\/purchasing\/vendors$/;
const SUBMIT = /^\/api\/v1\/purchasing\/requisitions\/[0-9a-f-]{36}\/submit$/;
/** K256: the PO creator's approve (allow-listed as CREATOR_APPROVE, 409 po_creator_cannot_approve, only if the page sends it). */
const PO_APPROVE = /^\/api\/v1\/purchasing\/orders\/[0-9a-f-]{36}\/approve$/;
const UUID = /([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})/;

/** The id in the current URL after a path prefix (e.g. /purchasing/requisitions/). */
async function idFromUrl(page: Page, prefix: string): Promise<string> {
  await expect(page).toHaveURL(new RegExp(`${prefix}[0-9a-f-]{36}`));
  return new URL(page.url()).pathname.slice(prefix.length).match(UUID)![1];
}

/** The section of a page holding a heading (Contacts, Insurance certificate, Parts and prices), or main. */
function sectionOf(page: Page, heading: RegExp): Locator {
  return main(page).locator('section, fieldset, .ww-card, [role="tabpanel"]').filter({ has: page.getByRole('heading', { name: heading }).or(page.locator('legend').filter({ hasText: heading })) }).last();
}

/** Opens a tab when the page uses tabs for the section. */
async function openTabIfAny(page: Page, name: RegExp): Promise<void> {
  const tab = main(page).getByRole('tab', { name });
  if (await tab.count()) await tab.first().click();
}

/** Walks the receive wizard for one PO line: find the order, count, check, put away (MAIN), review and receive. */
async function receiveThroughWizard(page: Page, poNumber: string, count: number, phone = false, onStep3?: (page: Page) => Promise<void>): Promise<void> {
  const fits = async (what: string) => { if (phone) { await page.waitForLoadState('networkidle'); await fitsWidth(page, what); } };
  await page.goto('/purchasing/receiving/new/step/1');
  await expect(stepHeading(page, WIZARD_STEPS[0])).toBeVisible();
  await fits('Receive wizard step 1 at 320 px');
  await chooseIn(main(page), /^Purchase order number\b/, poNumber);
  if (!/\/step\/2/.test(page.url())) await control(main(page), /^Next$/).click();
  await expect(page).toHaveURL(/\/purchasing\/receiving\/new\/step\/2/);
  await expect(stepHeading(page, WIZARD_STEPS[1])).toBeVisible();
  await expect(main(page)).toContainText(poNumber);
  await fillIn(main(page), /^Received now\b/, String(count));
  await fillIfShown(main(page), /^Packing slip number\b/, `PS-${STAMP}`);
  await fits('Receive wizard step 2 at 320 px');
  await control(main(page), /^Next$/).click();
  await expect(page).toHaveURL(/\/step\/3/);
  await expect(stepHeading(page, WIZARD_STEPS[2])).toBeVisible();
  if (onStep3) await onStep3(page);
  await fits('Receive wizard step 3 at 320 px');
  await control(main(page), /^Next$/).click();
  await expect(page).toHaveURL(/\/step\/4/);
  await expect(stepHeading(page, WIZARD_STEPS[3])).toBeVisible();
  const bin = main(page).getByLabel(/^Bin\b/).locator('visible=true').first();
  if ((await bin.count()) && (await bin.evaluate((e) => e.tagName)) === 'SELECT' && !/\bMAIN\b/.test((await bin.locator('option:checked').textContent()) ?? '')) await chooseIn(main(page), /^Bin\b/, 'MAIN');
  await fits('Receive wizard step 4 at 320 px');
  await control(main(page), /^Next$/).click();
  await expect(page).toHaveURL(/\/step\/5/);
  await expect(stepHeading(page, WIZARD_STEPS[4])).toBeVisible();
  await fits('Receive wizard step 5 at 320 px');
  await control(main(page), /^Receive$/).click();
}

/** A part, a new North Plant storeroom (MAIN) and a vendor ready to buy it from (current certificate, preferred link). */
async function buyable(admin: Page, tag: string) {
  const site = await firstSite(admin);
  const p = await createPart(admin, `E2E-${tag}-${STAMP}`, `E2E Run 5 R3 ${tag.toLowerCase()} part`);
  const { room, main: bin } = await createStoreroom(admin, site.id, `${tag}${STAMP}`.slice(0, 24), `E2E R3 ${tag.toLowerCase()} store ${stamp}`);
  const v = await readyVendor(admin, `E2E ${tag} Supply ${STAMP}`, p.id);
  return { site, p, room, bin, v };
}

// ================================================================================================ 1. chained happy path

test('INV-22-AC1 INV-23-AC1 INV-23-AC4 INV-24-AC1 INV-24-AC4 INV-24-AC6 INV-18-AC1 chain: vendor with contact, certificate and preferred part -> requisition draft and submit -> requester cannot approve -> second administrator approves -> purchase order -> Record send -> Print view -> Download CSV -> partial receipt leaves a backorder', async ({ page, browser }) => {
  test.setTimeout(900_000);
  const net = watch(page);
  net.allow('POST', PO_APPROVE, [409]); // CREATOR_APPROVE (K256): the creator's own approve, only when the page offers the button
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const site = await firstSite(page);
  const p = await createPart(page, `E2E-PUR-${STAMP}`, `E2E Run 5 R3 seal kit ${stamp}`);
  const { room, main: bin } = await createStoreroom(page, site.id, `PU${STAMP}`.slice(0, 24), `E2E R3 chain store ${stamp}`);
  const vendorName = `E2E Delta Seal Supply ${STAMP}`;

  // ---- INV-22: New vendor -> Save vendor ----
  await page.goto('/purchasing/vendors');
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(/^Vendors$/);
  await control(main(page), /^New vendor$/).click();
  await expect(page).toHaveURL(/\/purchasing\/vendors\/new$/);
  await fillIn(main(page), /^Vendor name\b/, vendorName);
  await fillIfShown(main(page), /^Payment terms\b/, 'Net 30');
  await control(main(page), /^Save vendor$/).click();
  await expect.poll(async () => (await vendorsNamed(page, vendorName)).length, { message: 'one vendor saved' }).toBe(1);
  const vId = (await vendorsNamed(page, vendorName))[0].id;
  await expect(page).toHaveURL(new RegExp(`/purchasing/vendors/${vId}`));
  await net.check('Vendor form (create)');
  if (!(await control(main(page), /^Add contact$/).count())) await page.goto(`/purchasing/vendors/${vId}/edit`);

  // ---- contact ----
  await openTabIfAny(page, /^Contacts\b/);
  await control(main(page), /^Add contact$/).click();
  let scope = await dialogOr(page, sectionOf(page, /^Contacts\b/));
  await fillIn(scope, /^(Contact )?name\b/i, `Dana Synthetic ${stamp}`);
  await fillIfShown(scope, /^Role\b/, 'Counter sales');
  await fillIfShown(scope, /^Email\b/, `dana.${stamp}@vendor.example`);
  await fillIfShown(scope, /^Phone\b/, '555-0100');
  await scope.getByRole('button', { name: /^(Add contact|Save contact|Save)$/ }).last().click();
  await expect.poll(async () => (await vendor(page, vId)).contacts.length, { message: 'one contact (API)' }).toBe(1);
  await expect(main(page)).toContainText(`Dana Synthetic ${stamp}`);
  await net.check('Vendor (add contact)');

  // ---- insurance certificate ----
  await openTabIfAny(page, /^(Insurance|Overview)\b/);
  await control(main(page), /^Add certificate$/).click();
  scope = await dialogOr(page, sectionOf(page, /^Insurance\b/));
  await scope.getByLabel(/^(Certificate file|File)\b/).first().setInputFiles({ name: 'certificate.pdf', mimeType: 'application/pdf', buffer: pdf(`E2E certificate ${stamp}`) });
  await fillIfShown(scope, /^Insurer\b/, 'E2E Mutual');
  await fillIfShown(scope, /^Policy number\b/, `POL-${STAMP}`);
  await fillIn(scope, /^(Insurance )?expiry date\b|^Expires on\b/i, FAR_EXPIRY);
  await scope.getByRole('button', { name: /^(Add certificate|Save certificate|Save)$/ }).last().click();
  await expect.poll(async () => (await vendor(page, vId)).insuranceStatus, { message: 'insurance current (API)' }).toBe('current');
  await expect(main(page)).toContainText('2030-12-31');
  await net.check('Vendor (add certificate)');

  // ---- part link, then Make preferred ----
  await openTabIfAny(page, /^Parts and prices\b/);
  await control(main(page), /^Add part$/).click();
  scope = await dialogOr(page, sectionOf(page, /^Parts and prices\b/));
  await pickPart(scope, /^(Part|Choose a part)\b/, p.partNumber, p.partNumber);
  await fillIfShown(scope, /^Lead time\b/, '5');
  const preferredBox = scope.getByRole('checkbox', { name: /^Preferred\b/ });
  if ((await preferredBox.count()) && (await preferredBox.isChecked())) await preferredBox.uncheck(); // "Make preferred" is the step under test
  await scope.getByRole('button', { name: /^(Add part|Save part|Save)$/ }).last().click();
  await expect.poll(async () => (await vendor(page, vId)).parts.filter((l) => l.partId === p.id).length, { message: 'the part is linked (API)' }).toBe(1);
  const partRow = main(page).locator('tbody tr, li:not(:has(li))').filter({ hasText: p.partNumber }).first();
  await expect(partRow).toBeVisible();
  if (!(await vendor(page, vId)).parts.find((l) => l.partId === p.id)!.preferred) {
    await partRow.getByRole('button', { name: /^Make preferred\b/ }).click();
    await confirmIfAsked(page, /^Make preferred$/);
  }
  await expect.poll(async () => (await vendor(page, vId)).parts.find((l) => l.partId === p.id)?.preferred, { message: 'preferred (API)' }).toBe(true);
  await expect(partRow).toContainText(/Preferred/i);
  await net.check('Vendor (part, make preferred)');

  // ---- INV-23: New requisition -> Save as draft -> Submit for approval ----
  await page.goto('/purchasing/requisitions');
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(/^Requisitions$/);
  await control(main(page), /^New requisition$/).click();
  await expect(page).toHaveURL(/\/purchasing\/requisitions\/new/);
  const siteField = main(page).getByLabel(/^Site\b/).locator('visible=true');
  if (await siteField.count()) await chooseIn(main(page), /^Site\b/, site.name);
  await chooseIn(main(page), /^Vendor\b/, vendorName);
  if (!(await main(page).getByLabel(/^Part\b/).locator('visible=true').count())) await control(main(page), /^Add line$/).click();
  await pickPart(main(page), /^Part\b/, p.partNumber, p.partNumber);
  await fillIn(main(page), /^Quantity\b/, '10');
  await fillIn(main(page), /^Estimated (cost|unit price)\b/i, '6.50');
  const roomField = main(page).getByLabel(/^(Ship-to storeroom|Ship to|Storeroom)\b/).locator('visible=true');
  if (await roomField.count()) await chooseIn(main(page), /^(Ship-to storeroom|Ship to|Storeroom)\b/, room.code);
  await fillIn(main(page), /^Needed by\b/, NEEDED_BY);
  await control(main(page), /^Save as draft$/).click();
  const reqId = await idFromUrl(page, '/purchasing/requisitions/');
  await expect.poll(async () => (await requisition(page, reqId)).state, { message: 'draft (API)' }).toBe('draft');
  let req = await requisition(page, reqId);
  expect(req.vendorId).toBe(vId);
  expect(req.lines.map((l) => [l.partId, l.quantity, l.estimatedUnitPriceUsd, l.storeroomId])).toEqual([[p.id, 10, 6.5, room.id]]);
  await net.check('Requisition form (draft)');
  await control(main(page), /^Submit for approval$/).click();
  await confirmIfAsked(page, /^Submit for approval$/);
  await expect.poll(async () => (await requisition(page, reqId)).state, { message: 'submitted (API)' }).toBe('submitted');
  await expect(main(page)).toContainText(req.number);
  await net.check('Requisition (submit)');

  // ---- INV-23-AC4: the requester cannot approve ----
  await page.goto(`/purchasing/requisitions/${reqId}/approve`);
  await expect(main(page)).toContainText(req.number);
  expect((await requisition(page, reqId)).decision.reasonCode, 'API: the server reason').toBe('requester_cannot_approve');
  await expect(main(page).getByRole('button', { name: /^Approve$/ }).first(), 'Approve disabled for the requester').toBeDisabled();
  await expect(main(page)).toContainText(SELF_APPROVAL);
  await net.check('Approve page (requester)');

  // ---- another Administrator approves ----
  const other = await secondAdmin(page, browser, stamp);
  const two = await asPerson(browser, other);
  try {
    const n2 = watch(two.page);
    await two.page.goto(`/purchasing/requisitions/${reqId}/approve`);
    await expect(main(two.page)).toContainText(req.number);
    const tick = main(two.page).getByRole('checkbox', { name: /I have seen the related requisitions/ });
    if (await tick.count()) await tick.check();
    const approve = main(two.page).getByRole('button', { name: /^Approve$/ }).first();
    await expect(approve).toBeEnabled();
    await approve.click();
    await confirmIfAsked(two.page, /^Approve$/);
    await expect.poll(async () => (await requisition(two.page, reqId)).state, { message: 'approved (API)' }).toBe('approved');
    await n2.check('Approve page (second administrator)');
  } finally {
    await two.ctx.close();
  }

  // ---- INV-24: Create purchase order -> Approve ----
  await page.goto(`/purchasing/requisitions/${reqId}`);
  await control(main(page), /^Create purchase order$/).click();
  await confirmIfAsked(page, /^Create purchase order$/);
  await expect.poll(async () => (await requisition(page, reqId)).orders.length, { message: 'one purchase order (API)' }).toBe(1);
  req = await requisition(page, reqId);
  const poId = req.orders[0].id;
  if (!new RegExp(`/purchasing/orders/${poId}`).test(page.url())) await page.goto(`/purchasing/orders/${poId}`);
  let po = await purchaseOrder(page, poId);
  expect(po.state).toBe('draft');
  await expect(page.getByRole('heading', { level: 1 })).toContainText(po.number);
  await net.check('Requisition (create purchase order)');

  // ---- K256: the creator of the PO cannot approve it (disabled, or refused po_creator_cannot_approve) ----
  const ownApprove = main(page).getByRole('button', { name: /^Approve$/ }).locator('visible=true');
  if ((await ownApprove.count()) && (await ownApprove.first().isEnabled())) {
    const answer = page.waitForResponse((r) => PO_APPROVE.test(new URL(r.url()).pathname) && r.request().method() === 'POST');
    await ownApprove.first().click();
    await confirmIfAsked(page, /^Approve$/);
    const res = await answer;
    expect(res.status(), 'the creator is refused').toBe(409);
    const body = (await res.json()) as { code?: string; detail?: string };
    expect(body.code).toBe('po_creator_cannot_approve');
    await expect(main(page), 'the server message').toContainText(body.detail!);
  } else if (await ownApprove.count()) {
    await expect(ownApprove.first(), 'Approve disabled for the PO creator').toBeDisabled();
  }
  expect((await purchaseOrder(page, poId)).state, 'still a draft after the creator').toBe('draft');
  await net.check('Purchase order (creator cannot approve)');

  // ---- the second Administrator (not the PO creator) approves ----
  const poApprover = await asPerson(browser, other);
  try {
    const n3 = watch(poApprover.page);
    await poApprover.page.goto(`/purchasing/orders/${poId}`);
    await expect(poApprover.page.getByRole('heading', { level: 1 })).toContainText(po.number);
    await control(main(poApprover.page), /^Approve$/).click();
    await confirmIfAsked(poApprover.page, /^Approve$/);
    await expect.poll(async () => (await purchaseOrder(poApprover.page, poId)).state, { message: 'PO approved (API)' }).toBe('approved');
    await n3.check('Purchase order (approve by the second administrator)');
  } finally {
    await poApprover.ctx.close();
  }
  await page.reload();
  await expect(page.getByRole('heading', { level: 1 })).toContainText(po.number);

  // ---- INV-24-AC4: Record send: the copy rule ----
  await control(main(page), /^Record send$/).click();
  const send = page.getByRole('dialog').last();
  await expect(send).toBeVisible();
  await expect(send, 'the send dialog copy').toContainText(SEND_COPY);
  await chooseIn(send, /^(How it was sent|Method)\b/, 'Printed');
  await fillIfShown(send, /^Reference\b/, 'Handed to the counter');
  await send.getByRole('button', { name: /^(Record send|Record as sent)$/ }).last().click();
  await expect.poll(async () => (await purchaseOrder(page, poId)).state, { message: 'sent (API)' }).toBe('sent');
  po = await purchaseOrder(page, poId);
  expect(po.sentMethod).toBe('printed');
  await expect(main(page)).toContainText(RECORDED_AS_SENT);
  await expect(page.locator('body'), 'never "sent to the vendor"').not.toContainText(/sent to the vendor/i);
  await net.check('Purchase order (record send)');

  // ---- INV-24-AC6: Print view (text/html) and Download CSV ----
  const printed = await page.request.get(`/api/v1/purchasing/orders/${poId}/print`);
  expect(printed.status()).toBe(200);
  expect(printed.headers()['content-type'], 'the print view is HTML').toMatch(/^text\/html/);
  const html = await printed.text();
  expect(html).toContain(po.number);
  expect(html).toContain(p.partNumber);
  expect(html, 'no PDF or email wording').not.toMatch(/sent to the vendor/i);
  const popup = page.context().waitForEvent('page', { timeout: 8_000 }).catch(() => null);
  await control(main(page), /^Print view$/).click();
  const view = (await popup) ?? page;
  await expect(view).toHaveURL(new RegExp(`/purchasing/orders/${poId}/print`));
  await expect.poll(async () => view.content(), { message: 'the print view shows the order' }).toContain(po.number);
  if (view !== page) await view.close();
  else await page.goto(`/purchasing/orders/${poId}`);
  await expect(page.getByRole('heading', { level: 1 })).toContainText(po.number);
  const [download] = await Promise.all([page.waitForEvent('download'), control(main(page), /^Download CSV$/).click()]);
  expect(download.suggestedFilename()).toMatch(/\.csv$/i);
  const csv = readFileSync((await download.path())!).toString('utf8');
  expect(csv, 'the CSV lists the part').toContain(p.partNumber);
  await net.check('Purchase order (print view, CSV)');

  // ---- INV-24 receiving: the Storeroom user receives 6 of 10 ----
  const clerk = await storeroomUser(page, browser, stamp, site.id);
  const s = await asPerson(browser, clerk);
  try {
    const ns = watch(s.page);
    await receiveThroughWizard(s.page, po.number, 6);
    await expect.poll(async () => (await purchaseOrder(s.page, poId)).state, { message: 'partially received (API)' }).toBe('partially_received');
    const line = (await purchaseOrder(s.page, poId)).lines[0];
    expect([line.receivedQty, line.openQty], 'backorder 4').toEqual([6, 4]);
    expect((await ledger(page, p.id)).filter((r) => r.kind === 'receive').map((r) => `${r.binId}/${r.quantityBase}`), 'one receive row of 6 into MAIN').toEqual([`${bin.id}/6`]);
    await ns.check('Receive wizard (partial)');
    await s.page.goto(`/purchasing/orders/${poId}`);
    await expect(s.page.getByRole('heading', { level: 1 })).toContainText(po.number);
    await expect(main(s.page)).toContainText(/Partially received/i);
    expect(await cellUnder(s.page, p.partNumber, /^Backorder/i), 'the Backorder column').toMatch(num(4));
    await ns.check('Purchase order (after partial receipt)');
  } finally {
    await s.ctx.close();
  }
});

// ================================================================================================ desktop, each with its own data

test('INV-22-AC2 negative: a vendor name taken by another vendor (case and spaces) is refused with the server message and nothing is created', async ({ page }) => {
  test.setTimeout(300_000);
  const net = watch(page);
  net.allow('POST', VENDORS, [409]);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const name = `E2E Dup Vendor ${STAMP}`;
  const existing = await createVendor(page, name);
  await page.goto('/purchasing/vendors/new');
  await fillIn(main(page), /^Vendor name\b/, `  e2e dup vendor ${stamp.toLowerCase()} `);
  const answer = page.waitForResponse((r) => VENDORS.test(new URL(r.url()).pathname) && r.request().method() === 'POST');
  await control(main(page), /^Save vendor$/).click();
  const res = await answer;
  expect(res.status()).toBe(409);
  const body = (await res.json()) as { code?: string; detail?: string };
  expect(body.code).toBe('vendor_name_taken');
  await expect(main(page), 'the server message').toContainText(body.detail!);
  await expect(page).toHaveURL(/\/purchasing\/vendors\/new$/);
  expect((await vendorsNamed(page, name)).map((v) => v.id), 'nothing created').toEqual([existing.id]);
  await net.check('Vendor form (duplicate name)');
});

test('INV-23-AC2 negative: Submit for approval without an estimated cost is refused with the field error; the requisition stays a draft', async ({ page }) => {
  test.setTimeout(300_000);
  const net = watch(page);
  net.allow('POST', SUBMIT, [422]);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const { site, p, room, v } = await buyable(page, 'NOP');
  await page.goto('/purchasing/requisitions/new');
  await expect(main(page).getByLabel(/^Vendor\b/).locator('visible=true').first(), 'the form is drawn before the Site field is counted').toBeVisible(); // Developer (K224)
  const siteField = main(page).getByLabel(/^Site\b/).locator('visible=true');
  if (await siteField.count()) await chooseIn(main(page), /^Site\b/, site.name);
  await chooseIn(main(page), /^Vendor\b/, v.name);
  if (!(await main(page).getByLabel(/^Part\b/).locator('visible=true').count())) await control(main(page), /^Add line$/).click();
  await pickPart(main(page), /^Part\b/, p.partNumber, p.partNumber);
  await fillIn(main(page), /^Quantity\b/, '3');
  const roomField = main(page).getByLabel(/^(Ship-to storeroom|Ship to|Storeroom)\b/).locator('visible=true');
  if (await roomField.count()) await chooseIn(main(page), /^(Ship-to storeroom|Ship to|Storeroom)\b/, room.code);
  await control(main(page), /^Save as draft$/).click();
  const reqId = await idFromUrl(page, '/purchasing/requisitions/');
  await expect.poll(async () => (await requisition(page, reqId)).state).toBe('draft');
  await control(main(page), /^Submit for approval$/).click();
  await confirmIfAsked(page, /^Submit for approval$/);
  await expect(main(page).locator('.ww-error, [role="alert"]').locator('visible=true').first(), 'the estimated cost error').toBeVisible();
  expect((await requisition(page, reqId)).state, 'still a draft').toBe('draft');
  await net.check('Requisition form (submit refused)');
});

test('INV-24-AC8 over-receipt: 5 ordered, 7 counted -> 5 accepted and 2 held (step "Check differences" says so); the receipts page lists it under Held', async ({ page, browser }) => {
  test.setTimeout(600_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const { site, p, room, bin, v } = await buyable(page, 'OVR');
  const other = await secondAdmin(page, browser, stamp);
  const two = await asPerson(browser, other);
  let po: PurchaseOrder;
  try {
    po = await sentOrder(page, two.page, site.id, v.id, p.id, room.id, 5, 3);
  } finally {
    await two.ctx.close();
  }
  const clerk = await storeroomUser(page, browser, stamp, site.id);
  const s = await asPerson(browser, clerk);
  try {
    const net = watch(s.page);
    await receiveThroughWizard(s.page, po.number, 7, false, async (pg) => {
      await expect(main(pg), 'step 3 names the over-receipt').toContainText(/Over-receipt/i);
      await expect(main(pg)).toContainText(/held/i);
      await expect(main(pg)).toContainText(num(2));
    });
    await expect.poll(async () => (await receiptsOf(s.page, po.id)).length, { message: 'one receipt (API)' }).toBe(1);
    const r = await receipt(s.page, (await receiptsOf(s.page, po.id))[0].id);
    expect(r.lines.map((l) => [l.state, l.quantity, l.holdReason]).sort(), 'accepted 5, held 2 (over_receipt)').toEqual([['accepted', 5, null], ['held', 2, 'over_receipt']].sort());
    expect((await ledger(page, p.id)).filter((x) => x.kind === 'receive').map((x) => `${x.binId}/${x.quantityBase}`), 'only the accepted 5 posted').toEqual([`${bin.id}/5`]);
    await net.check('Receive wizard (over-receipt)');

    await s.page.goto('/purchasing/receiving');
    await expect(s.page.getByRole('heading', { level: 1 })).toHaveText(/^Receiving$/);
    const held = main(s.page).getByRole('checkbox', { name: /^Held\b/ });
    if (await held.count()) await held.first().check();
    else await control(main(s.page), /^Held( \(\d+\))?$/).click();
    await s.page.waitForLoadState('networkidle');
    const row = rows(s.page).filter({ hasText: r.number }).first();
    await expect(row, 'the receipt under Held').toBeVisible();
    await expect(row).toContainText(/Held/);
    await net.check('Receipts (held)');
  } finally {
    await s.ctx.close();
  }
});

test('INV-20-AC1 reorder: a part below its reorder point shows a suggestion; "Create requisition draft" makes one draft for the preferred vendor', async ({ page }) => {
  test.setTimeout(300_000);
  const net = watch(page);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const { p, room, bin, v } = await buyable(page, 'ROP');
  await receive(page, p.id, bin.id, 2);
  await stockLevels(page, p.id, room.id, 5, 10);
  const sug = (await reorderRows(page, room.id)).find((x) => x.partId === p.id);
  expect(sug, 'API: a suggestion').toBeTruthy();
  expect([sug!.triggered, sug!.suggestedBase, sug!.vendorId], 'API: triggered, 10 - 2 = 8, the preferred vendor').toEqual([true, 8, v.id]);
  await page.goto('/parts/stock/reorder');
  await expect(page.getByRole('heading', { level: 1 })).toHaveText(/^Reorder suggestions$/);
  const row = rows(page).filter({ hasText: p.partNumber }).first();
  await expect(row).toBeVisible();
  await expect(row).toContainText(num(8));
  await row.getByRole('checkbox').first().check();
  await control(main(page), /^Create requisition draft\b/).click();
  await expect.poll(async () => (await requisitionsOf(page, `source=reorder_draft&vendorId=${v.id}`)).length, { message: 'one reorder draft (API)' }).toBe(1);
  const d = (await requisitionsOf(page, `source=reorder_draft&vendorId=${v.id}`))[0];
  expect(d.state).toBe('draft');
  const full = await requisition(page, d.id);
  expect(full.lines.map((l) => [l.partId, l.quantity, l.storeroomId])).toEqual([[p.id, 8, room.id]]);
  await expect(main(page), 'the draft is linked').toContainText(d.number);
  await net.check('Reorder (create requisition draft)');
});

test('INV-19-AC1 direct purchase: Request purchase on the work order -> submit -> approved -> Record purchase puts the cost on the order without a stock movement', async ({ page, browser }) => {
  test.setTimeout(600_000);
  const net = watch(page);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const o = await techOrder(page, `E2E R3 direct purchase ${stamp}`);
  const description = `E2E hose clamp 40 mm ${stamp}`;

  // ---- Request purchase from the parts panel (prefilled with the order) ----
  await page.goto(`/work-orders/${o.id}`);
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
  const parts = await partsPanel(page);
  await control(parts, /^Request purchase$/).click();
  await expect(page).toHaveURL(/\/purchasing\/requisitions\/new/);
  await expect(main(page), 'the order is prefilled').toContainText(o.number);
  if (!(await main(page).getByLabel(/^Description\b/).locator('visible=true').count())) await control(main(page), /^Add line$/).click();
  await fillIn(main(page), /^Description\b/, description);
  await fillIn(main(page), /^Quantity\b/, '2');
  await fillIfShown(main(page), /^Unit\b/, 'each');
  await fillIn(main(page), /^Estimated (cost|unit price)\b/i, '12.50');
  await fillIfShown(main(page), /^(Justification|Why it is needed|Reason)\b/, 'Not stocked; needed today');
  await control(main(page), /^Save as draft$/).click();
  const reqId = await idFromUrl(page, '/purchasing/requisitions/');
  await expect.poll(async () => (await requisition(page, reqId)).kind).toBe('direct');
  expect((await requisition(page, reqId)).workOrderId, 'for the order').toBe(o.id);
  await control(main(page), /^Submit for approval$/).click();
  await confirmIfAsked(page, /^Submit for approval$/);
  await expect.poll(async () => (await requisition(page, reqId)).state, { message: 'submitted (API)' }).toBe('submitted');
  await net.check('Direct purchase (request and submit)');

  const other = await secondAdmin(page, browser, stamp);
  const two = await asPerson(browser, other);
  try {
    await approveRequisition(two.page, reqId);
  } finally {
    await two.ctx.close();
  }

  // ---- Record purchase ----
  await page.goto(`/purchasing/requisitions/${reqId}`);
  await control(main(page), /^Record purchase$/).click();
  const dlg = await dialogOr(page, main(page));
  await fillIn(dlg, /^Vendor\b/, 'E2E Hardware Counter');
  await fillIn(dlg, /^Quantity\b/, '2');
  await fillIn(dlg, /^(Unit price|Price)\b/, '12.50');
  await fillIfShown(dlg, /^Reference\b/, `Receipt ${STAMP}`);
  await dlg.getByRole('button', { name: /^Record purchase$/ }).last().click();
  await expect.poll(async () => (await requisition(page, reqId)).state, { message: 'ordered (API)' }).toBe('ordered');
  const line = (await partLines(page, o.id)).find((l) => l.description === description);
  expect(line, 'a part line on the order').toBeTruthy();
  const cost = (line as unknown as { lineCostUsd?: number; source?: string });
  expect([line!.state, line!.partId, cost.source, cost.lineCostUsd], 'used, no part, direct, 2 x 12.50').toEqual(['used', null, 'direct', 25]);
  await net.check('Requisition (record purchase)');

  // ---- the order shows the cost; nothing moved in stock (no part, no ledger row) ----
  await page.goto(`/work-orders/${o.id}`);
  const after = await partsPanel(page);
  const row = lineRow(after, description);
  await expect(row).toBeVisible();
  await expect(row, 'the cost on the order').toContainText(/25\.00(?!\d)/);
  await net.check('Work order detail (direct cost)');
});

// ================================================================================================ @phone (320 px)

test('@phone INV-24-AC10 at 320 px: the receive wizard, 2 of 5 received (backorder 3), every step without sideways scroll', async ({ browser }) => {
  test.setTimeout(600_000);
  const admin = await as(browser, ADMIN);
  try {
    const { site, p, room, v } = await buyable(admin.page, 'PHR');
    const other = await secondAdmin(admin.page, browser, stamp);
    const two = await asPerson(browser, other);
    let po: PurchaseOrder;
    try {
      po = await sentOrder(admin.page, two.page, site.id, v.id, p.id, room.id, 5, 2);
    } finally {
      await two.ctx.close();
    }
    const clerk = await storeroomUser(admin.page, browser, stamp, site.id);
    const s = await asPerson(browser, clerk, { width: 320, height: 640 });
    try {
      const net = watch(s.page);
      await receiveThroughWizard(s.page, po.number, 2, true);
      await expect.poll(async () => (await purchaseOrder(s.page, po.id)).state, { message: 'partially received (API)' }).toBe('partially_received');
      expect((await purchaseOrder(s.page, po.id)).lines.map((l) => [l.receivedQty, l.openQty]), 'backorder 3').toEqual([[2, 3]]);
      await s.page.waitForLoadState('networkidle');
      await fitsWidth(s.page, 'Receive wizard after the receipt at 320 px');
      await net.check('Receive wizard (phone)');
    } finally {
      await s.ctx.close();
    }
  } finally {
    await admin.ctx.close();
  }
});
