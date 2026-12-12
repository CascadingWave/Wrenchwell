import { Locator, Page, expect } from '@playwright/test';
import { apiJson, xsrf } from './support-r2a';
import { items } from './support-r2b';
import { apiWrite, esc, opId } from './support-run5a';
import { pdf } from './support-run5b';

// Run 5 R3b E2E support (QA): API set-up and out-of-band reads around purchasing (scr-ven-*, scr-req-*, scr-po-*, scr-wiz-po-receive,
// scr-rcv-list, scr-stk-reorder) and the direct purchase from the work order parts panel. Builds on support-run5a/5b (people, apiWrite with
// X-Client-Operation-Id, parts, storerooms, receive, watch, pickPart). Contract: Runs/Run5/work/dev_scratch/r3_design.md (binding; section 5
// holds the routes and labels). API shapes as built: PurchasingEndpoints.cs and Wrenchwell.Modules.Purchasing.Contracts/PurchasingViews.cs.
// Every state-changing purchasing POST carries X-Client-Operation-Id. Set-up is through the product API, never SQL; all data is synthetic.
// Duty separation (spec 5.6) decides the people: Avery Admin raises (requester), a second Administrator approves, the Storeroom user (North
// Plant only) receives (receiver != requester and != approver).

// ------------------------------------------------------------------------------------------------ shapes (camelCase of the records)

export type VendorView = {
  id: string; name: string; status: string; insuranceStatus: string; rowVersion: number;
  contacts: { id: string; name: string; email: string | null; isPrimary: boolean }[];
  certificates: { id: string; insurer: string | null; policyNumber: string | null; expiresOn: string; status: string }[];
  parts: { id: string; partId: string; partNumber: string; preferred: boolean; leadTimeDays: number | null; active: boolean }[];
};
export type ReqLine = { id: string; partId: string | null; description: string; quantity: number; estimatedUnitPriceUsd: number | null; storeroomId: string | null };
export type Requisition = {
  id: string; number: string; kind: string; source: string; state: string; vendorId: string | null; workOrderId: string | null; totalUsd: number; rowVersion: number;
  lines: ReqLine[]; orders: { id: string; number: string; state: string }[]; decision: { canDecide: boolean; reasonCode: string | null; split: { acknowledgeRequired: boolean } };
  allowedActions: string[];
};
export type PoLine = { id: string; partId: string | null; partNumber: string | null; quantityOrdered: number; unitPriceUsd: number; receivedQty: number; openQty: number; heldQty: number };
export type PurchaseOrder = {
  id: string; number: string; state: string; vendorId: string; requisitionId: string; sentAt: string | null; sentMethod: string | null; rowVersion: number;
  lines: PoLine[]; sends: { method: string }[]; receipts: { id: string; number: string; heldCount: number }[]; allowedActions: string[];
};
export type ReceiptLine = { id: string; partId: string | null; kind: string; quantity: number; state: string; holdReason: string | null; overReceipt: boolean; ledgerTransactionId: string | null };
export type Receipt = { id: string; number: string; kind: string; purchaseOrderId: string | null; lines: ReceiptLine[] };

/** The copy rule of the send dialog and the detail (r3_design.md section 5). */
export const SEND_COPY = 'This records that you sent it. Wrenchwell does not send anything to the vendor.';
export const RECORDED_AS_SENT = 'Recorded as sent';
export const SELF_APPROVAL = 'You raised this requisition';
export const WIZARD_STEPS = ['Find the order', 'Count what arrived', 'Check differences', 'Put away', 'Review and receive'] as const;
/** A fixed date far ahead (no weekday or clock dependence): certificate expiry and needed-by. */
export const FAR_EXPIRY = '2030-12-31';
export const NEEDED_BY = '2030-06-28';

// ------------------------------------------------------------------------------------------------ vendors

export async function vendor(page: Page, id: string): Promise<VendorView> {
  const r = await apiJson<VendorView>(page, 'GET', `/api/v1/purchasing/vendors/${id}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

export async function vendorsNamed(page: Page, name: string): Promise<{ id: string; name: string; status: string }[]> {
  const r = await apiJson<unknown>(page, 'GET', `/api/v1/purchasing/vendors?q=${encodeURIComponent(name)}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return items<{ id: string; name: string; status: string }>(r.body).filter((v) => v.name.trim().toLowerCase() === name.trim().toLowerCase());
}

/** POST /purchasing/vendors (all sites; X-Client-Operation-Id). */
export async function createVendor(admin: Page, name: string): Promise<VendorView> {
  const r = await apiWrite<VendorView>(admin, 'POST', '/api/v1/purchasing/vendors', {
    name, paymentTerms: 'Net 30', taxId: null, notes: 'E2E Run 5 R3 synthetic vendor', acknowledgeSimilarName: true, rowVersion: null,
  }, opId());
  expect(r.status, JSON.stringify(r.body)).toBe(201);
  return r.body;
}

/** A current insurance certificate (multipart: file, insurer, policyNumber, effectiveOn, expiresOn) so no insurance reason is asked. */
export async function addCertificate(admin: Page, vendorId: string, expiresOn = FAR_EXPIRY): Promise<void> {
  const res = await admin.request.post(`/api/v1/purchasing/vendors/${vendorId}/certificates`, {
    headers: { ...(await xsrf(admin)), 'X-Client-Operation-Id': opId() },
    multipart: { file: { name: 'certificate.pdf', mimeType: 'application/pdf', buffer: pdf(`E2E certificate ${vendorId}`) }, insurer: 'E2E Mutual', policyNumber: 'E2E-POL-1', effectiveOn: '', expiresOn },
  });
  expect(res.status(), await res.text()).toBe(201);
}

/** Links a part to the vendor (preferred by default; POST /purchasing/vendors/{id}/parts). */
export async function linkPart(admin: Page, vendorId: string, partId: string, preferred = true): Promise<void> {
  const r = await apiWrite(admin, 'POST', `/api/v1/purchasing/vendors/${vendorId}/parts`, {
    partId, leadTimeDays: 5, minOrderQty: null, orderMultiple: null, purchaseUnitId: null, preferred,
  }, opId());
  expect(r.status, JSON.stringify(r.body)).toBe(201);
}

/** A vendor ready to buy from: current certificate and the part linked as preferred. */
export async function readyVendor(admin: Page, name: string, partId: string): Promise<VendorView> {
  const v = await createVendor(admin, name);
  await addCertificate(admin, v.id);
  await linkPart(admin, v.id, partId, true);
  return vendor(admin, v.id);
}

// ------------------------------------------------------------------------------------------------ requisitions

export async function requisition(page: Page, id: string): Promise<Requisition> {
  const r = await apiJson<Requisition>(page, 'GET', `/api/v1/purchasing/requisitions/${id}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

export async function requisitionsOf(page: Page, query: string): Promise<{ id: string; number: string; state: string; source: string; vendorId: string | null; kind: string }[]> {
  const r = await apiJson<unknown>(page, 'GET', `/api/v1/purchasing/requisitions?${query}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return items(r.body);
}

/** A standard requisition (one catalogue line, ship-to storeroom, needed-by far ahead), created and submitted by the caller. */
export async function submittedRequisition(requester: Page, siteId: string, vendorId: string, partId: string, storeroomId: string, quantity: number, priceUsd: number): Promise<Requisition> {
  const made = await apiWrite<Requisition>(requester, 'POST', '/api/v1/purchasing/requisitions', {
    kind: 'standard', siteId, vendorId, workOrderId: null, requiredBy: null, justification: null, rowVersion: null,
    lines: [{ lineId: null, partId, description: null, quantity, purchaseUnitId: null, unitText: null, estimatedUnitPriceUsd: priceUsd, categoryId: null, storeroomId, neededBy: NEEDED_BY }],
  }, opId());
  expect(made.status, JSON.stringify(made.body)).toBe(201);
  const sub = await apiWrite<Requisition>(requester, 'POST', `/api/v1/purchasing/requisitions/${made.body.id}/submit`, { insuranceOverrideReason: null }, opId());
  expect(sub.status, JSON.stringify(sub.body)).toBe(200);
  expect(sub.body.state).toBe('submitted');
  return sub.body;
}

/** Approves as another person (amount as shown, related requisitions acknowledged). */
export async function approveRequisition(approver: Page, id: string): Promise<Requisition> {
  const v = await requisition(approver, id);
  const r = await apiWrite<Requisition>(approver, 'POST', `/api/v1/purchasing/requisitions/${id}/approve`, {
    splitAcknowledged: true, rowVersion: v.rowVersion, amountUsd: v.totalUsd, insuranceOverrideReason: null,
  }, opId());
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  expect(r.body.state).toBe('approved');
  return r.body;
}

// ------------------------------------------------------------------------------------------------ purchase orders and receipts

export async function purchaseOrder(page: Page, id: string): Promise<PurchaseOrder> {
  const r = await apiJson<PurchaseOrder>(page, 'GET', `/api/v1/purchasing/orders/${id}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

/**
 * A Sent purchase order of `quantity` of the part: requisition raised by the admin, approved by the approver, order created by the admin,
 * approved by the approver (K256: the PO approver is never its creator, 409 po_creator_cannot_approve), recorded as sent by the admin.
 */
export async function sentOrder(admin: Page, approver: Page, siteId: string, vendorId: string, partId: string, storeroomId: string, quantity: number, priceUsd: number): Promise<PurchaseOrder> {
  const req = await submittedRequisition(admin, siteId, vendorId, partId, storeroomId, quantity, priceUsd);
  await approveRequisition(approver, req.id);
  const made = await apiWrite<{ orders: PurchaseOrder[] }>(admin, 'POST', `/api/v1/purchasing/requisitions/${req.id}/orders`, { vendorId: null, insuranceOverrideReason: null }, opId());
  expect(made.status, JSON.stringify(made.body)).toBe(200);
  expect(made.body.orders.length, 'one order (one vendor, one ship-to storeroom)').toBe(1);
  const po = made.body.orders[0];
  const ok = await apiWrite<PurchaseOrder>(approver, 'POST', `/api/v1/purchasing/orders/${po.id}/approve`, { insuranceOverrideReason: null, rowVersion: po.rowVersion }, opId());
  expect(ok.status, JSON.stringify(ok.body)).toBe(200);
  const sent = await apiWrite<PurchaseOrder>(admin, 'POST', `/api/v1/purchasing/orders/${po.id}/send`, { method: 'printed', reference: 'E2E handed to the counter', insuranceOverrideReason: null }, opId());
  expect(sent.status, JSON.stringify(sent.body)).toBe(200);
  expect(sent.body.state).toBe('sent');
  return sent.body;
}

export async function receiptsOf(page: Page, orderId: string): Promise<{ id: string; number: string; heldCount: number; lineCount: number }[]> {
  const r = await apiJson<unknown>(page, 'GET', `/api/v1/purchasing/receipts?orderId=${orderId}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return items(r.body);
}

export async function receipt(page: Page, id: string): Promise<Receipt> {
  const r = await apiJson<Receipt>(page, 'GET', `/api/v1/purchasing/receipts/${id}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

// ------------------------------------------------------------------------------------------------ reorder

/** Stocking levels of the part in the storeroom (PUT /parts/{id}/storerooms/{storeroomId}). */
export async function stockLevels(admin: Page, partId: string, storeroomId: string, min: number, max: number): Promise<void> {
  const r = await apiJson(admin, 'PUT', `/api/v1/parts/${partId}/storerooms/${storeroomId}`, {
    minQuantity: min, maxQuantity: max, leadTimeDays: null, safetyStock: null, reorderEnabled: true, defaultBinId: null,
  });
  expect(r.status, JSON.stringify(r.body)).toBe(200);
}

export async function reorderRows(page: Page, storeroomId: string): Promise<{ partId: string; storeroomId: string; triggered: boolean; suggestedBase: number | null; vendorId: string | null }[]> {
  const r = await apiJson<unknown>(page, 'GET', `/api/v1/inventory/reorder?storeroomId=${storeroomId}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return items(r.body);
}

// ------------------------------------------------------------------------------------------------ screens (labels: r3_design.md section 5, mockups)

/** The visible dialog if one opened, else the inline scope (forms may be inline or in a dialog). */
export async function dialogOr(page: Page, inline: Locator): Promise<Locator> {
  const d = page.getByRole('dialog').last();
  const open = await d.waitFor({ state: 'visible', timeout: 5_000 }).then(() => true).catch(() => false);
  return open ? d : inline;
}

/** A visible button or link by name (hidden duplicates, e.g. a closed menu, are skipped). */
export const control = (scope: Locator, name: RegExp) =>
  scope.getByRole('button', { name }).or(scope.getByRole('link', { name })).locator('visible=true').first();

/** Selects the option whose text matches in a select, else types into a combobox and picks the listbox option. */
export async function chooseIn(scope: Locator, label: RegExp, text: string): Promise<void> {
  const field = scope.getByLabel(label).locator('visible=true').first();
  await expect(field, `the field ${label}`).toBeVisible();
  const re = new RegExp(esc(text));
  if ((await field.evaluate((e) => e.tagName)) === 'SELECT') {
    await expect.poll(async () => field.locator('option').filter({ hasText: re }).count(), { timeout: 15_000 }).toBeGreaterThan(0);
    const label2 = ((await field.locator('option').filter({ hasText: re }).first().textContent()) ?? '').trim();
    await field.selectOption({ label: label2 });
    return;
  }
  await field.fill(text);
  const option = scope.page().getByRole('listbox').getByRole('option', { name: re }).locator('visible=true').first();
  if (await option.waitFor({ state: 'visible', timeout: 10_000 }).then(() => true).catch(() => false)) await option.click();
  else await field.press('Enter');
}

/** Fills a visible field by label (first visible match). */
export async function fillIn(scope: Locator, label: RegExp, value: string): Promise<void> {
  const field = scope.getByLabel(label).locator('visible=true').first();
  await expect(field, `the field ${label}`).toBeVisible();
  await field.fill(value);
}

/** Fills the field when the screen shows it (optional fields of a contract that leaves them open). */
export async function fillIfShown(scope: Locator, label: RegExp, value: string): Promise<void> {
  const field = scope.getByLabel(label).locator('visible=true').first();
  if (await field.count()) await field.fill(value);
}

/** Answers a confirmation dialog when the action asks for one. */
export async function confirmIfAsked(page: Page, name: RegExp): Promise<void> {
  const d = page.getByRole('dialog').filter({ has: page.getByRole('button', { name }) });
  if (await d.first().waitFor({ state: 'visible', timeout: 3_000 }).then(() => true).catch(() => false)) await d.first().getByRole('button', { name }).last().click();
}

/** A number as a screen draws it, never matching inside a longer number (lesson R2: (?!\d) rather than \b). */
export const num = (n: number) => new RegExp(`(?<![\\d.])${esc(String(n))}(\\.0{1,4})?(?![\\d.])`);

/** The wizard step heading ("Step n of 5: Name", or a heading containing the name). */
export const stepHeading = (page: Page, name: string) => page.getByRole('main').getByRole('heading', { name: new RegExp(esc(name)) }).first();

