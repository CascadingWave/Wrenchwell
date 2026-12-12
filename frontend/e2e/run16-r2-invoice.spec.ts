import { Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { apiJson } from './support-r2a';
import { firstSite, fitsWidth } from './support-r2b';
import { ADMIN, apiWrite, asPerson, createPart, createStoreroom, esc, main, opId, secondAdmin, storeroomUser, watch } from './support-run5a';
import { pdf } from './support-run5b';
import { PurchaseOrder, readyVendor, sentOrder } from './support-run5c';

// Run 16 round R2 (INV-25, 25a, 25b, 25c, 25d: light vendor invoices) on the live desktop stack, seeded organization acme. Written by QA
// BEFORE the screens exist, against FunctionalSpec_Wrenchwell_Run16_R2_VendorInvoices_v1 sections 4 to 6 and the selector contract of
// src/app/features/purchasing/purchasing-r16.spec.ts. Chained happy path (one browser session for Avery Admin): set-up through the API (part,
// storeroom, vendor with certificate, a Sent PO of 10 at 12.00 raised by Avery and approved by a second administrator, 6 received by the
// Storeroom user) -> the PO shows "Vendor invoices" with "Invoices: none" -> "Record invoice" -> the form: number, a fixed invoice date,
// "Enter one amount instead" 120.00 + tax 9.60 (live total 129.60), a small PDF -> save -> back on the PO: the row (number, 129.60), the badge
// "Differs from received value" (goods 120.00 against 72.00 received), the information note and the document link; API truth: one recorded
// invoice with a document and invoiceSummary differs -> "Void invoice <number>" with a reason -> the row says "Voided", the badge "Invoices:
// none"; API truth: state voided, the void reason kept. Negative spec (excluded from the watch run): an empty invoice number is refused inline
// and nothing persists. Phone (320 px): the record form without sideways scroll.
// Selector assumptions (listed in the QA report): section "Vendor invoices" (heading), badge [data-ww-invoice-status], link "Record invoice",
// form labels "Invoice number", "Invoice date", "Enter one amount instead", "Amount (USD)", "Tax (USD)", "Invoice document", live total
// #inv-total, submit "Record invoice"; row table #po-inv-table; button "Void invoice <number>"; void form form[data-ww-form="po-invoice-void"]
// with "Reason" and submit "Void invoice". Allow-listed refusals: none in the chain.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const STAMP = stamp.toUpperCase();
const INVOICE_DAY = '2026-11-20'; // a fixed calendar date before every run's business date (never "today") // r17-date-ok: a fixed date in the past (history), never compared with today
const NOTE = 'Invoices are recorded for reference. Matching and payment happen in your accounting system.';

type Summary = { status: string; count: number; goodsInvoicedUsd: number; receivedValueUsd: number; differenceUsd: number };
type Invoice = { id: string; invoiceNumber: string; state: string; totalUsd: number; hasDocument: boolean; voidReason: string | null };

async function summaryOf(page: Page, poId: string): Promise<Summary> {
  const r = await apiJson<{ invoiceSummary?: Summary }>(page, 'GET', `/api/v1/purchasing/orders/${poId}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  expect(r.body.invoiceSummary, 'the PO view carries invoiceSummary for a price viewer').toBeTruthy();
  return r.body.invoiceSummary!;
}

async function invoicesOf(page: Page, poId: string): Promise<Invoice[]> {
  const r = await apiJson<Invoice[] | { items: Invoice[] }>(page, 'GET', `/api/v1/purchasing/orders/${poId}/invoices`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return Array.isArray(r.body) ? r.body : r.body.items;
}

/** A Sent PO of 10 at 12.00 (Avery requests and creates; the second administrator approves) with 6 received by the Storeroom user. */
async function receivedOrder(page: Page, browser: import('@playwright/test').Browser, tag: string): Promise<PurchaseOrder> {
  const site = await firstSite(page);
  const p = await createPart(page, `E2E-INV-${tag}-${STAMP}`, `E2E Run 16 R2 bearing ${tag.toLowerCase()} ${stamp}`);
  const { room, main: bin } = await createStoreroom(page, site.id, `INV${tag}${STAMP}`.slice(0, 24), `E2E R16 invoice store ${tag.toLowerCase()} ${stamp}`);
  const v = await readyVendor(page, `E2E Northside ${tag} ${STAMP}`, p.id);
  const two = await asPerson(browser, await secondAdmin(page, browser, stamp));
  let po: PurchaseOrder;
  try {
    po = await sentOrder(page, two.page, site.id, v.id, p.id, room.id, 10, 12);
  } finally {
    await two.ctx.close();
  }
  const clerk = await asPerson(browser, await storeroomUser(page, browser, stamp, site.id));
  try {
    const r = await apiWrite(clerk.page, 'POST', `/api/v1/purchasing/orders/${po.id}/receipts`, {
      packingSlipRef: `PS-${STAMP}`.slice(0, 20), note: null, lines: [{ poLineId: po.lines[0].id, quantity: 6, unitPriceUsd: null, binId: bin.id, expiresOn: null }],
    }, opId());
    expect(r.status, JSON.stringify(r.body)).toBeLessThan(300);
  } finally {
    await clerk.ctx.close();
  }
  return po;
}

const invSection = (page: Page) => main(page).locator('section').filter({ has: page.getByRole('heading', { name: 'Vendor invoices', exact: true }) }).first();

test('INV-25-AC1 INV-25a-AC1 INV-25b-AC1 INV-25c-AC1 INV-25d-AC1 chain: record an invoice with the amount-only form and a document on a partly received PO, see "Differs from received value", void it with a reason', async ({ page, browser }) => {
  test.setTimeout(600_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const po = await receivedOrder(page, browser, 'A');
  const number = `NS-${STAMP}`;
  const net = watch(page);

  // the PO before any invoice
  await page.goto(`/purchasing/orders/${po.id}`);
  const sec = invSection(page);
  await expect(sec).toBeVisible();
  await expect(main(page).locator('[data-ww-invoice-status]')).toHaveText('Invoices: none');
  await expect(sec).toContainText(NOTE);

  // record through the form
  await main(page).getByRole('link', { name: 'Record invoice', exact: true }).click();
  await expect(page).toHaveURL(new RegExp(`/purchasing/orders/${po.id}/invoices/new$`));
  await main(page).getByLabel(/^Invoice number/).fill(number);
  await main(page).getByLabel(/^Invoice date/).fill(INVOICE_DAY);
  await main(page).getByLabel(/^Enter one amount instead/).check();
  await main(page).getByLabel(/^Amount \(USD\)/).fill('120.00');
  await main(page).getByLabel(/^Tax \(USD\)/).fill('9.60');
  await expect(main(page).locator('#inv-total')).toContainText('129.60');
  await main(page).getByLabel(/^Invoice document/).setInputFiles({ name: `${number}.pdf`, mimeType: 'application/pdf', buffer: pdf(`vendor invoice ${number} (synthetic)`) });
  await main(page).getByRole('button', { name: 'Record invoice', exact: true }).click();

  // back on the PO: the row, the badge, the note, the document link (screen) and the API truth
  await expect(page).toHaveURL(new RegExp(`/purchasing/orders/${po.id}$`));
  const row = main(page).locator('#po-inv-table tbody tr').filter({ hasText: number });
  await expect(row).toHaveCount(1);
  await expect(row).toContainText('129.60');
  await expect(row.locator('a[href*="/document/content"]')).toHaveCount(1);
  await expect(main(page).locator('[data-ww-invoice-status]')).toHaveText('Differs from received value');
  await expect(invSection(page)).toContainText('72.00');
  await expect(invSection(page)).toContainText(NOTE);
  const recorded = (await invoicesOf(page, po.id)).filter((i) => i.invoiceNumber === number);
  expect(recorded.map((i) => [i.state, i.totalUsd, i.hasDocument]), 'API: one recorded invoice with its document').toEqual([['recorded', 129.6, true]]);
  const s = await summaryOf(page, po.id);
  expect([s.status, s.count, s.goodsInvoicedUsd, s.receivedValueUsd, s.differenceUsd], 'API: differs, 120.00 against 72.00').toEqual(['differs', 1, 120, 72, 48]);

  // void with a reason
  await main(page).getByRole('button', { name: new RegExp(`^Void invoice ${esc(number)}$`) }).click();
  const dialog = page.locator('form[data-ww-form="po-invoice-void"]');
  await expect(dialog).toBeVisible();
  await dialog.getByLabel(/^Reason/).fill('Vendor sent a corrected invoice (E2E)');
  await dialog.getByRole('button', { name: 'Void invoice', exact: true }).click();
  await expect(dialog).toHaveCount(0);
  await expect(main(page).locator('#po-inv-table tbody tr').filter({ hasText: number })).toContainText('Voided');
  await expect(main(page).locator('[data-ww-invoice-status]')).toHaveText('Invoices: none');
  const voided = (await invoicesOf(page, po.id)).filter((i) => i.invoiceNumber === number);
  expect(voided.map((i) => [i.state, i.voidReason]), 'API: voided, reason kept, row kept').toEqual([['voided', 'Vendor sent a corrected invoice (E2E)']]);
  expect((await summaryOf(page, po.id)).status).toBe('none');
  await net.check('Run 16 R2 invoice chain');
});

test('NEGATIVE INV-25-AC2 INV-25d-AC1: an empty invoice number is refused inline and nothing persists', async ({ page, browser }) => {
  test.setTimeout(600_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const po = await receivedOrder(page, browser, 'N');
  const before = (await invoicesOf(page, po.id)).length;
  const posted: string[] = [];
  page.on('request', (r) => { if (r.method() === 'POST' && /\/invoices$/.test(new URL(r.url()).pathname)) posted.push(r.url()); });

  await page.goto(`/purchasing/orders/${po.id}/invoices/new`);
  await main(page).getByLabel(/^Invoice date/).fill(INVOICE_DAY);
  await main(page).getByLabel(/^Enter one amount instead/).check();
  await main(page).getByLabel(/^Amount \(USD\)/).fill('50.00');
  await main(page).getByRole('button', { name: 'Record invoice', exact: true }).click();

  const numberField = main(page).getByLabel(/^Invoice number/);
  await expect(numberField).toHaveAttribute('aria-invalid', 'true');
  await expect(main(page)).toContainText('Enter the invoice number.');
  expect(posted, 'no record request for an empty number').toEqual([]);
  expect((await invoicesOf(page, po.id)).length, 'nothing persisted (out-of-band read)').toBe(before);
});

test('@phone INV-25d at 320 px: the record form fits without sideways scroll', async ({ page, browser }) => {
  test.setTimeout(600_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const po = await receivedOrder(page, browser, 'P');
  await page.setViewportSize({ width: 320, height: 720 });
  await page.goto(`/purchasing/orders/${po.id}/invoices/new`);
  await expect(main(page).getByLabel(/^Invoice number/)).toBeVisible();
  await fitsWidth(page, 'record invoice form');
  await page.goto(`/purchasing/orders/${po.id}`);
  await expect(invSection(page)).toBeVisible();
  await fitsWidth(page, 'PO detail with the Vendor invoices section');
});
