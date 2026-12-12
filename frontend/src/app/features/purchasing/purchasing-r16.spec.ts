import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Component } from '@angular/core';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';
import { MENU } from '../../shell/menu';
import { PURCHASING_FORMS, invoiceTotal } from './pur-models';
import { pur } from './pur-strings';

/**
 * Run 16 R2 frontend (INV-25d; spec 4.6, 5; RC4, RC5, RC6; QA, red first): the PO detail's "Vendor invoices" section (status badge, the numbers,
 * the invoice table, "Record invoice" allowed or disabled with the server's reason, the information note, the Void dialog with a reason of 3
 * or more characters and a single POST), the record form (lazy route purchasing/orders/:id/invoices/new: header fields, a lines grid with a
 * live total, the "Enter one amount instead" toggle, inline field errors from a 422, the JSON record then the document upload, a failed upload
 * reported while the invoice stays recorded), and the cross-order list (lazy route purchasing/invoices: filters sent as query parameters,
 * rows linking to the order). Every screen is reached through the ONE lazy parent 'purchasing' of app.routes, so this spec compiles before
 * po-invoice.ts and inv-list.ts exist and fails with a named reason until they do. Fixtures are synthetic.
 * CONTRACT the Developer builds to (listed in the QA report; a difference is raised at Gate 4, not silently adapted):
 * - strings: pur.invoices (new block) equals S below for every key S names; the DOM tests use S.
 * - PO detail: section[aria-labelledby="po-inv-h"] with h2#po-inv-h = S.section; badge [data-ww-invoice-status="<status>"] = S.badge[status];
 *   the numbers (goods invoiced, tax, received value, difference) in the section; table #po-inv-table (one tbody row per invoice: number, date,
 *   due, total, tax, state word, document link to .../invoices/{id}/document/content when hasDocument); the note S.note; "Record invoice" is an
 *   <a> to /purchasing/orders/{id}/invoices/new when allowedActions has record_invoice, else (blockedReasons.record_invoice) a disabled
 *   <button> described by #po-why-invoice holding the reason; per recorded row a button aria-label S.voidName (with the number) for
 *   purchasing.order holders; the void dialog form[data-ww-form="po-invoice-void"] with a "Reason" field, submit S.voidSave, cancel "Cancel".
 *   Reads: GET /api/v1/purchasing/orders/{id} (invoiceSummary) and GET /api/v1/purchasing/orders/{id}/invoices (array of VendorInvoiceView).
 * - record form: form[data-ww-form="po-invoice-form"]; labels S.form.number, invoiceDate, receivedOn, dueDate, note, file (input type=file);
 *   checkbox S.form.oneAmount; amount-only inputs labelled S.form.amount and S.form.taxAmount; grid inputs aria-label "Line {n} kind" (select),
 *   "Line {n} description", "Line {n} amount (USD)"; button S.form.addLine; live total in #inv-total; submit S.form.save. Body: lines[] OR
 *   amountUsd + taxUsd (never both, never a total); X-Client-Operation-Id on both POSTs; the document POST is FormData with "file".
 * - list: GET /api/v1/purchasing/invoices with vendorId, state, from, to, q as query parameters after "Apply filters"; table #inv-list-table
 *   rows with a link to /purchasing/orders/{purchaseOrderId}.
 */

const S = {
  section: 'Vendor invoices',
  badge: { none: 'Invoices: none', recorded: 'Invoices: recorded', differs: 'Differs from received value' } as Record<string, string>,
  note: 'Invoices are recorded for reference. Matching and payment happen in your accounting system.',
  record: 'Record invoice',
  goodsInvoiced: 'Goods invoiced', tax: 'Tax', receivedValue: 'Received value', difference: 'Difference',
  states: { recorded: 'Recorded', voided: 'Voided' } as Record<string, string>,
  voidName: 'Void invoice {number}', voidSave: 'Void invoice', voidReasonBad: 'Give a reason of 3 to 300 characters.',
  form: {
    number: 'Invoice number', invoiceDate: 'Invoice date', receivedOn: 'Received on', dueDate: 'Due date', note: 'Note', file: 'Invoice document',
    oneAmount: 'Enter one amount instead', amount: 'Amount (USD)', taxAmount: 'Tax (USD)', addLine: 'Add line', total: 'Total', save: 'Record invoice',
    numberRequired: 'Enter the invoice number.',
    uploadFailed: 'The invoice was recorded, but the document did not upload. Attach it again from the order.',
  },
  kinds: { goods: 'Goods', freight: 'Freight', tax: 'Tax', other: 'Other' } as Record<string, string>,
  list: { title: 'Vendor invoices', vendor: 'Vendor', state: 'State', from: 'From', to: 'To', search: 'Search' },
};

/** pur.invoices, read loosely so this spec compiles before the block exists. */
const inv = (): Record<string, unknown> | undefined => (pur as unknown as { invoices?: Record<string, unknown> }).invoices;

const SITE = { id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const ALL = ['purchasing.view', 'purchasing.create', 'purchasing.edit', 'purchasing.approve', 'purchasing.order', 'purchasing.receive', 'purchasing.administer', 'inventory.view'];

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, allSitesPermissions: permissions, sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = (ms = 0) => new Promise((r) => setTimeout(r, ms));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
const esc = (s: string) => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
const buttons = (root: ParentNode, name: RegExp) => [...root.querySelectorAll('button')].filter((b) => name.test(b.getAttribute('aria-label') || text(b))) as HTMLButtonElement[];

function field(root: ParentNode, label: RegExp): HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement | null {
  for (const l of [...root.querySelectorAll('label')]) {
    if (!label.test(text(l))) continue;
    const id = l.getAttribute('for');
    const c = id ? document.getElementById(id) : l.querySelector('input, select, textarea');
    if (c) return c as HTMLInputElement;
  }
  return null;
}

/** jsdom has no DataTransfer: the files list is defined on the input (the asset-records.spec.ts pattern), then change fires. */
function choose(input: HTMLInputElement, file: File): void {
  Object.defineProperty(input, 'files', { value: [file], configurable: true });
  input.dispatchEvent(new Event('change', { bubbles: true }));
}

const byAria = (root: ParentNode, name: string) => root.querySelector(`[aria-label="${name}"]`) as HTMLInputElement | HTMLSelectElement | null;

function set(c: HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement, value: string): void {
  c.value = value;
  c.dispatchEvent(new Event('input', { bubbles: true }));
  c.dispatchEvent(new Event('change', { bubbles: true }));
}

function check(c: HTMLInputElement, on = true): void {
  c.checked = on;
  c.dispatchEvent(new Event('change', { bubbles: true }));
  c.dispatchEvent(new Event('input', { bubbles: true }));
}

// ------------------------------------------------------------------------------------------------ fixtures (synthetic)

const SUMMARY = (o: Record<string, unknown> = {}) => ({
  status: 'differs', count: 1, goodsInvoicedUsd: 120, otherInvoicedUsd: 0, taxInvoicedUsd: 9.6, totalInvoicedUsd: 129.6, receivedValueUsd: 72, differenceUsd: 48,
  differencePct: 66.67, ...o,
});

const PO = (o: Record<string, unknown> = {}) => ({
  id: 'po1', number: 'PO-1011', state: 'partially_received', vendorId: 'v1', vendorName: 'Northside Bearings', vendorInsuranceStatus: 'current', requisitionId: 'rq1',
  requisitionNumber: 'REQ-000921', shipToStoreroomId: 'r1', shipToStoreroomCode: 'MAIN-ST', siteId: 's1', siteName: 'Northgate Plant', revisionNo: 0, approvedTotalUsd: 120,
  totalUsd: 120, expectedDate: '2026-11-30', paymentTermsSnapshot: 'Net 30', notes: null, insuranceOverrideReason: null, approvedByName: 'Blair Admin',
  approvedAt: '2026-11-10T15:00:00Z', sentAt: '2026-11-10T16:00:00Z', sentMethod: 'printed', unsentRevision: false, cancelReason: null, closeNote: null, closedAt: null,
  cancelledAt: null,
  lines: [{ id: 'pl1', lineNo: 1, partId: 'p1', partNumber: 'BRG-6204', vendorPartNumber: null, description: 'Bearing 6204', quantityOrdered: 10, purchaseUnitCode: 'EA',
    conversionFactor: 1, unitPriceUsd: 12, amountUsd: 120, expectedDate: null, workOrderId: null, storeroomId: 'r1', receivedQty: 6, shortClosedQty: 0, shortCloseReason: null,
    openQty: 4, heldQty: 0, cancelled: false }],
  revisions: [], sends: [], receipts: [], allowedActions: ['receive', 'print', 'csv', 'close', 'record_invoice'], blockedReasons: {}, rowVersion: 4,
  invoiceSummary: SUMMARY(), ...o,
});

const INVOICE = (o: Record<string, unknown> = {}) => ({
  id: 'i1', purchaseOrderId: 'po1', purchaseOrderNumber: 'PO-1011', vendorId: 'v1', vendorName: 'Northside Bearings', invoiceNumber: 'NS-88412', invoiceDate: '2026-11-20',
  receivedOn: '2026-11-21', dueDate: '2026-12-20', goodsTotalUsd: 120, otherTotalUsd: 0, taxTotalUsd: 9.6, totalUsd: 129.6, note: null, state: 'recorded', hasDocument: true,
  documentName: 'ns-88412.pdf', recordedAt: '2026-11-21T14:00:00Z', recordedBy: 'u-me', recordedByName: 'Avery Admin', voidedAt: null, voidedBy: null, voidedByName: null,
  voidReason: null, lines: [
    { id: 'il1', lineNo: 1, kind: 'goods', description: 'Invoice total', purchaseOrderLineId: null, quantity: null, amountUsd: 120 },
    { id: 'il2', lineNo: 2, kind: 'tax', description: 'Tax', purchaseOrderLineId: null, quantity: null, amountUsd: 9.6 },
  ], summary: SUMMARY(), rowVersion: 2, ...o,
});

const DETAIL: Record<string, unknown> = {
  '/api/v1/purchasing/orders/po1': PO(),
  '/api/v1/purchasing/orders/po1/invoices': [INVOICE()],
};

@Component({ template: '' })
class Blank {}

function purchasingParent(list: Routes = appRoutes): Route | undefined {
  for (const r of list) {
    if (r.path === 'purchasing' && r.loadChildren) return r;
    const inner = r.children ? purchasingParent(r.children) : undefined;
    if (inner) return inner;
  }
  return undefined;
}

type Opened = { el: HTMLElement; h: RouterTestingHarness; http: HttpTestingController; table: Record<string, unknown> };

async function pump(http: HttpTestingController, table: Record<string, unknown>, rounds = 6): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) {
      const body = table[path(r.request)];
      r.flush((typeof body === 'function' ? (body as (q: TestRequest) => unknown)(r) : body) as object);
    }
    await tick();
  }
}

async function settle(o: Opened): Promise<void> {
  for (let i = 0; i < 3; i++) {
    await pump(o.http, o.table, 3);
    o.h.detectChanges();
  }
  o.el = o.h.routeNativeElement as HTMLElement;
}

async function open(url: string, table: Record<string, unknown> = {}, permissions = ALL): Promise<Opened> {
  const parent = purchasingParent();
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      ...(parent ? [{ path: 'purchasing', loadChildren: parent.loadChildren } as Route] : []),
      { path: '**', component: Blank },
    ])],
  });
  const http = TestBed.inject(HttpTestingController);
  signInAs(permissions);
  const h = await RouterTestingHarness.create();
  const o: Opened = { el: document.body, h, http, table: { ...DETAIL, ...table } };
  const nav = h.navigateByUrl(url);
  await pump(http, o.table);
  await nav;
  await settle(o);
  return o;
}

async function posts(o: Opened, url: string, rounds = 30): Promise<TestRequest[]> {
  for (let i = 0; i < rounds; i++) {
    const found = o.http.match((r) => r.method === 'POST' && path(r) === url);
    if (found.length) return found;
    await tick();
    o.h.detectChanges();
  }
  return [];
}

const section = (o: Opened) => o.el.querySelector('section[aria-labelledby="po-inv-h"]') as HTMLElement | null;
const recordForm = (o: Opened) => o.el.querySelector(`form[data-ww-form="${PURCHASING_FORMS.invoice}"]`) as HTMLFormElement | null;
const submit = (f: HTMLFormElement) => f.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));

/** The route child of the lazy purchasing parent, or undefined (the screen is not built yet). */
async function child(p: string): Promise<Route | undefined> {
  const parent = purchasingParent();
  const children = parent ? ((await (parent.loadChildren as () => Promise<Routes>)()) as Routes) : [];
  return children.find((r) => r.path === p);
}

describe('Run 16 R2 vendor invoices (INV-25d)', () => {
  afterEach(() => { try { TestBed.inject(HttpTestingController).match(() => true); } catch { /* not configured */ } });

  // ---------------------------------------------------------------------------------------------- contract: strings, forms, routes, menu

  it('R16R2_STRINGS_GivenThePurchasingStrings_WhenRead_ThenTheInvoicesBlockCarriesTheContractCopy', () => {
    const b = inv();
    expect(b, 'pur.invoices exists (new block in pur-strings.ts)').toBeTruthy();
    for (const k of ['section', 'note', 'record', 'goodsInvoiced', 'receivedValue', 'difference', 'voidName', 'voidSave', 'voidReasonBad'] as const) expect(b![k], k).toBe(S[k]);
    expect(b!['badge']).toEqual(S.badge);
    expect(b!['states']).toEqual(S.states);
    expect(b!['kinds']).toEqual(S.kinds);
    const form = b!['form'] as Record<string, string>;
    for (const [k, v] of Object.entries(S.form)) expect(form?.[k], `form.${k}`).toBe(v);
    // the copy rule (RC4, product rule): information only; never "overbilled", "mismatch", "approved for payment" or "paid"
    const all = JSON.stringify(b);
    expect(all).not.toMatch(/overbill|mismatch|approved for payment|\bpaid\b|three-way|3-way/i);
  });

  it('R16R2_FORMS_GivenThePurchasingForms_WhenRead_ThenTheInvoiceFormKeysAreStableAndUnique', () => {
    expect(PURCHASING_FORMS.invoice).toBe('po-invoice-form');
    expect(PURCHASING_FORMS.invoiceVoid).toBe('po-invoice-void');
    const v = Object.values(PURCHASING_FORMS);
    expect(new Set(v).size).toBe(v.length);
  });

  it('R16R2_TOTAL_GivenLineAmounts_WhenTotalled_ThenCentsExactAndEmptyIgnored', () => {
    expect(invoiceTotal([{ amountUsd: 120 }, { amountUsd: 9.6 }])).toBe(129.6);
    expect(invoiceTotal([{ amountUsd: 0.1 }, { amountUsd: 0.2 }])).toBe(0.3);
    expect(invoiceTotal([{ amountUsd: null }, { amountUsd: 5 }])).toBe(5);
    expect(invoiceTotal([])).toBe(0);
  });

  it('R16R2_ROUTES_GivenThePurchasingChildren_WhenRead_ThenTheRecordFormAndTheListAreLazyAndBeforeId', async () => {
    const parent = purchasingParent();
    const children = (await (parent!.loadChildren as () => Promise<Routes>)()) as Routes;
    const paths = children.map((r) => r.path);
    expect(paths, 'orders/:id/invoices/new').toContain('orders/:id/invoices/new');
    expect(paths, 'invoices').toContain('invoices');
    expect(paths.indexOf('orders/:id/invoices/new')).toBeLessThan(paths.indexOf('orders/:id'));
    for (const p of ['orders/:id/invoices/new', 'invoices']) expect(children.find((r) => r.path === p)?.loadComponent, `${p} is lazy`).toBeTruthy();
  });

  it('R16R2_MENU_GivenTheMenu_WhenRead_ThenThePartsGroupHasVendorInvoicesBehindPurchasingView', () => {
    const g = MENU.find((x) => (x.id as string) === 'parts')!;
    expect(g.items.map((i) => [i.label, i.route, i.permission])).toContainEqual(['Vendor invoices', '/purchasing/invoices', 'purchasing.view']);
  });

  // ---------------------------------------------------------------------------------------------- PO detail section

  it('R16R2_PO_GivenADiffersSummary_WhenOpened_ThenTheBadgeTheNumbersTheRowTheDocumentLinkAndTheNoteShow', async () => {
    const o = await open('/purchasing/orders/po1');
    const sec = section(o);
    expect(sec, 'the Vendor invoices section').toBeTruthy();
    expect(text(sec!.querySelector('#po-inv-h'))).toBe(S.section);
    const badge = o.el.querySelector('[data-ww-invoice-status]') as HTMLElement;
    expect(badge?.getAttribute('data-ww-invoice-status')).toBe('differs');
    expect(text(badge)).toBe(S.badge['differs']);
    const t = text(sec);
    for (const s of [S.goodsInvoiced, S.receivedValue, S.difference, '120.00', '72.00', '48.00', '9.60', S.note]) expect(t, s).toContain(s);
    const rows = [...sec!.querySelectorAll('#po-inv-table tbody tr')];
    expect(rows.length).toBe(1);
    for (const s of ['NS-88412', '2026-11-20', '2026-12-20', '129.60', S.states['recorded']]) expect(text(rows[0]), s).toContain(s);
    const doc = rows[0].querySelector('a[href*="/document/content"]') as HTMLAnchorElement;
    expect(doc?.getAttribute('href') ?? '').toContain('/purchasing/orders/po1/invoices/i1/document/content');
  });

  it('R16R2_PO_GivenNoAndRecordedStatus_WhenOpened_ThenTheBadgeSaysSo', async () => {
    const o = await open('/purchasing/orders/po1', {
      '/api/v1/purchasing/orders/po1': PO({ invoiceSummary: SUMMARY({ status: 'none', count: 0, goodsInvoicedUsd: 0, taxInvoicedUsd: 0, totalInvoicedUsd: 0, differenceUsd: -72, differencePct: -100 }) }),
      '/api/v1/purchasing/orders/po1/invoices': [],
    });
    expect(text(o.el.querySelector('[data-ww-invoice-status="none"]'))).toBe(S.badge['none']);
    TestBed.resetTestingModule();
    const r = await open('/purchasing/orders/po1', { '/api/v1/purchasing/orders/po1': PO({ invoiceSummary: SUMMARY({ status: 'recorded', receivedValueUsd: 120, differenceUsd: 0, differencePct: 0 }) }) });
    expect(text(r.el.querySelector('[data-ww-invoice-status="recorded"]'))).toBe(S.badge['recorded']);
  });

  it('R16R2_PO_GivenNoPriceView_WhenOpened_ThenNoInvoiceNumbersAndNoInvoiceRead', async () => {
    const o = await open('/purchasing/orders/po1', { '/api/v1/purchasing/orders/po1': PO({ invoiceSummary: undefined, allowedActions: ['receive'] }) }, ['purchasing.view', 'purchasing.receive']);
    expect(o.el.querySelector('[data-ww-invoice-status]'), 'no badge without the summary').toBeNull();
    expect(o.el.querySelector('#po-inv-table'), 'no invoice table without prices').toBeNull();
    expect(buttons(o.el, new RegExp(`^${esc(S.record)}$`)).length + [...o.el.querySelectorAll('a')].filter((a) => text(a) === S.record).length, 'no Record invoice').toBe(0);
  });

  it('R16R2_PO_GivenRecordAllowed_WhenOpened_ThenRecordInvoiceLinksToTheForm', async () => {
    const o = await open('/purchasing/orders/po1');
    const link = [...o.el.querySelectorAll('a')].find((a) => text(a) === S.record) as HTMLAnchorElement;
    expect(link, 'a Record invoice link').toBeTruthy();
    expect(link.getAttribute('href')).toBe('/purchasing/orders/po1/invoices/new');
  });

  it('R16R2_PO_GivenADraftOrder_WhenOpened_ThenRecordInvoiceIsDisabledWithTheServerReason', async () => {
    const why = 'Not available until the order is approved.';
    const o = await open('/purchasing/orders/po1', {
      '/api/v1/purchasing/orders/po1': PO({ state: 'draft', allowedActions: ['approve'], blockedReasons: { record_invoice: why }, invoiceSummary: SUMMARY({ status: 'none', count: 0 }) }),
      '/api/v1/purchasing/orders/po1/invoices': [],
    });
    const b = buttons(o.el, new RegExp(`^${esc(S.record)}$`))[0];
    expect(b, 'a disabled Record invoice button').toBeTruthy();
    expect(b.disabled).toBe(true);
    expect(b.getAttribute('aria-describedby')).toBe('po-why-invoice');
    expect(text(o.el.querySelector('#po-why-invoice'))).toBe(why);
  });

  it('R16R2_VOID_GivenAShortReason_WhenSubmitted_ThenNothingIsSentAndCancelClosesCleanly', async () => {
    const o = await open('/purchasing/orders/po1');
    const v = buttons(o.el, new RegExp(`^${esc(S.voidName.replace('{number}', 'NS-88412'))}$`))[0];
    expect(v, 'the Void button of NS-88412').toBeTruthy();
    v.click();
    await settle(o);
    const form = document.querySelector(`form[data-ww-form="${PURCHASING_FORMS.invoiceVoid}"]`) as HTMLFormElement;
    expect(form, 'the void dialog').toBeTruthy();
    set(field(form, /^Reason\b/)!, 'ab');
    submit(form);
    await settle(o);
    expect(o.http.match((r) => r.method === 'POST').length, 'nothing sent for a 2-character reason').toBe(0);
    expect(text(form)).toContain(S.voidReasonBad);
    buttons(document, /^Cancel$/).find((b) => form.contains(b) || b.closest('dialog, [role="dialog"]'))!.click();
    await settle(o);
    expect(document.querySelector(`form[data-ww-form="${PURCHASING_FORMS.invoiceVoid}"]`), 'the dialog closed').toBeNull();
    expect(o.http.match((r) => r.method === 'POST').length).toBe(0);
  });

  it('R16R2_VOID_GivenAReason_WhenSubmittedTwice_ThenOnePostWithTheReasonAndAnOperationId', async () => {
    const o = await open('/purchasing/orders/po1');
    buttons(o.el, new RegExp(`^${esc(S.voidName.replace('{number}', 'NS-88412'))}$`))[0].click();
    await settle(o);
    const form = document.querySelector(`form[data-ww-form="${PURCHASING_FORMS.invoiceVoid}"]`) as HTMLFormElement;
    set(field(form, /^Reason\b/)!, 'Vendor sent a corrected invoice');
    await settle(o);
    submit(form);
    submit(form);
    const sent = await posts(o, '/api/v1/purchasing/orders/po1/invoices/i1/void');
    expect(sent.length, 'one POST for a double submit').toBe(1);
    expect(sent[0].request.body).toEqual({ reason: 'Vendor sent a corrected invoice' });
    expect(sent[0].request.headers.get('X-Client-Operation-Id')).toBeTruthy();
  });

  // ---------------------------------------------------------------------------------------------- record form

  it('R16R2_FORM_GivenTheAmountOnlyToggle_WhenSaved_ThenAmountAndTaxAreSentWithoutLinesThenTheFileUploads', async () => {
    expect(await child('orders/:id/invoices/new'), 'the record form route exists').toBeTruthy();
    const o = await open('/purchasing/orders/po1/invoices/new');
    const f = recordForm(o);
    expect(f, 'the record form').toBeTruthy();
    set(field(f!, new RegExp(`^${esc(S.form.number)}`))!, 'NS-88412');
    set(field(f!, new RegExp(`^${esc(S.form.invoiceDate)}`))!, '2026-11-20');
    check(field(f!, new RegExp(`^${esc(S.form.oneAmount)}`)) as HTMLInputElement);
    await settle(o);
    set(field(f!, new RegExp(`^${esc(S.form.amount)}`))!, '120.00');
    set(field(f!, new RegExp(`^${esc(S.form.taxAmount)}`))!, '9.60');
    await settle(o);
    expect(text(o.el.querySelector('#inv-total'))).toContain('129.60');
    const file = field(f!, new RegExp(`^${esc(S.form.file)}`)) as HTMLInputElement;
    expect(file?.type).toBe('file');
    choose(file, new File(['%PDF-1.4 synthetic'], 'ns-88412.pdf', { type: 'application/pdf' }));
    submit(f!);

    const [rec] = await posts(o, '/api/v1/purchasing/orders/po1/invoices');
    expect(rec, 'the record POST').toBeTruthy();
    const body = rec.request.body as Record<string, unknown>;
    expect([body['invoiceNumber'], body['invoiceDate'], body['amountUsd'], body['taxUsd']]).toEqual(['NS-88412', '2026-11-20', 120, 9.6]);
    expect(body['lines'] ?? null, 'no lines with the amount-only form').toBeNull();
    expect(Object.keys(body).filter((k) => /total/i.test(k)), 'never a client total').toEqual([]);
    expect(rec.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
    rec.flush(INVOICE({ id: 'i9', hasDocument: false, documentName: null }), { status: 201, statusText: 'Created' });

    const [doc] = await posts(o, '/api/v1/purchasing/orders/po1/invoices/i9/document');
    expect(doc, 'the document POST after the record').toBeTruthy();
    expect(doc.request.body instanceof FormData).toBe(true);
    expect(((doc.request.body as FormData).get('file') as File)?.name).toBe('ns-88412.pdf');
    expect(doc.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
  });

  it('R16R2_FORM_GivenTheLinesGrid_WhenFilled_ThenTheLiveTotalAddsUpAndTheLinesAreSent', async () => {
    const o = await open('/purchasing/orders/po1/invoices/new');
    const f = recordForm(o);
    expect(f, 'the record form').toBeTruthy();
    set(field(f!, new RegExp(`^${esc(S.form.number)}`))!, 'NS-90001');
    set(field(f!, new RegExp(`^${esc(S.form.invoiceDate)}`))!, '2026-11-20');
    set(byAria(f!, 'Line 1 description')!, 'Bearing 6204 x 10');
    set(byAria(f!, 'Line 1 amount (USD)')!, '120.00');
    buttons(f!, new RegExp(`^${esc(S.form.addLine)}$`))[0].click();
    await settle(o);
    set(byAria(f!, 'Line 2 kind') as HTMLSelectElement, 'freight');
    set(byAria(f!, 'Line 2 description')!, 'Freight');
    set(byAria(f!, 'Line 2 amount (USD)')!, '15.00');
    await settle(o);
    expect(text(o.el.querySelector('#inv-total'))).toContain('135.00');
    submit(f!);
    const [rec] = await posts(o, '/api/v1/purchasing/orders/po1/invoices');
    const body = rec.request.body as { lines: { kind: string; description: string; amountUsd: number }[]; amountUsd?: unknown };
    expect(body.lines.map((l) => [l.kind, l.description, l.amountUsd])).toEqual([['goods', 'Bearing 6204 x 10', 120], ['freight', 'Freight', 15]]);
    expect(body.amountUsd ?? null, 'never both forms').toBeNull();
  });

  it('R16R2_FORM_GivenAnEmptyNumber_WhenSaved_ThenTheInlineErrorShowsAndNothingIsSent', async () => {
    const o = await open('/purchasing/orders/po1/invoices/new');
    const f = recordForm(o);
    expect(f, 'the record form').toBeTruthy();
    set(field(f!, new RegExp(`^${esc(S.form.invoiceDate)}`))!, '2026-11-20');
    set(byAria(f!, 'Line 1 description')!, 'Bearing');
    set(byAria(f!, 'Line 1 amount (USD)')!, '10.00');
    submit(f!);
    await settle(o);
    expect(o.http.match((r) => r.method === 'POST').length, 'nothing sent').toBe(0);
    const number = field(f!, new RegExp(`^${esc(S.form.number)}`))!;
    expect(number.getAttribute('aria-invalid')).toBe('true');
    expect(text(f)).toContain(S.form.numberRequired);
  });

  it('R16R2_FORM_GivenAFutureDateRefusedByTheServer_WhenSaved_ThenTheFieldErrorShowsInlineAndNoUploadFollows', async () => {
    const o = await open('/purchasing/orders/po1/invoices/new');
    const f = recordForm(o);
    expect(f, 'the record form').toBeTruthy();
    set(field(f!, new RegExp(`^${esc(S.form.number)}`))!, 'NS-1');
    set(field(f!, new RegExp(`^${esc(S.form.invoiceDate)}`))!, '2099-01-01');
    set(byAria(f!, 'Line 1 description')!, 'Bearing');
    set(byAria(f!, 'Line 1 amount (USD)')!, '10.00');
    submit(f!);
    const [rec] = await posts(o, '/api/v1/purchasing/orders/po1/invoices');
    const message = 'The invoice date cannot be after today at the site.';
    rec.flush({ status: 422, title: 'Validation failed', detail: 'Check the highlighted fields.', errors: { invoiceDate: [message] } }, { status: 422, statusText: 'Unprocessable Entity' });
    await settle(o);
    const date = field(f!, new RegExp(`^${esc(S.form.invoiceDate)}`))!;
    expect(date.getAttribute('aria-invalid')).toBe('true');
    expect(text(f)).toContain(message);
    expect(o.http.match((r) => r.method === 'POST' && path(r).endsWith('/document')).length).toBe(0);
  });

  it('R16R2_FORM_GivenAFailedUpload_WhenSaved_ThenTheFailureIsReportedPlainlyAndTheRecordIsNotSentAgain', async () => {
    const o = await open('/purchasing/orders/po1/invoices/new');
    const f = recordForm(o);
    expect(f, 'the record form').toBeTruthy();
    set(field(f!, new RegExp(`^${esc(S.form.number)}`))!, 'NS-2');
    set(field(f!, new RegExp(`^${esc(S.form.invoiceDate)}`))!, '2026-11-20');
    set(byAria(f!, 'Line 1 description')!, 'Bearing');
    set(byAria(f!, 'Line 1 amount (USD)')!, '10.00');
    const file = field(f!, new RegExp(`^${esc(S.form.file)}`)) as HTMLInputElement;
    choose(file, new File(['not really a pdf'], 'scan.pdf', { type: 'application/pdf' }));
    submit(f!);
    const [rec] = await posts(o, '/api/v1/purchasing/orders/po1/invoices');
    rec.flush(INVOICE({ id: 'i7', invoiceNumber: 'NS-2', hasDocument: false }), { status: 201, statusText: 'Created' });
    const [doc] = await posts(o, '/api/v1/purchasing/orders/po1/invoices/i7/document');
    doc.flush({ status: 422, title: 'Validation failed', errors: { file: ['The file is not a PDF document.'] } }, { status: 422, statusText: 'Unprocessable Entity' });
    await settle(o);
    expect(text(document.body)).toContain(S.form.uploadFailed);
    expect(o.http.match((r) => r.method === 'POST' && path(r) === '/api/v1/purchasing/orders/po1/invoices').length, 'the record is not sent again').toBe(0);
  });

  // ---------------------------------------------------------------------------------------------- list

  it('R16R2_LIST_GivenFilters_WhenApplied_ThenTheQueryCarriesThemAndRowsLinkToTheOrder', async () => {
    expect(await child('invoices'), 'the invoice list route exists').toBeTruthy();
    const page = { items: [{ id: 'i1', purchaseOrderId: 'po1', purchaseOrderNumber: 'PO-1011', vendorId: 'v1', vendorName: 'Northside Bearings', siteId: 's1',
      invoiceNumber: 'NS-88412', invoiceDate: '2026-11-20', dueDate: '2026-12-20', taxTotalUsd: 9.6, totalUsd: 129.6, state: 'recorded', hasDocument: true,
      recordedAt: '2026-11-21T14:00:00Z' }], page: 1, pageSize: 50, total: 1 };
    const seen: string[] = [];
    const o = await open('/purchasing/invoices', {
      '/api/v1/purchasing/invoices': (r: TestRequest) => { seen.push(r.request.urlWithParams); return page; },
      '/api/v1/purchasing/vendors': [{ id: 'v1', name: 'Northside Bearings', status: 'active' }, { id: 'v2', name: 'Harbor Supply', status: 'active' }],
    });
    expect(text(o.el)).toContain(S.list.title);
    const rows = [...o.el.querySelectorAll('#inv-list-table tbody tr')];
    expect(rows.length).toBe(1);
    expect(text(rows[0])).toContain('NS-88412');
    expect(text(rows[0])).toContain('129.60');
    expect([...rows[0].querySelectorAll('a')].some((a) => (a.getAttribute('href') ?? '') === '/purchasing/orders/po1'), 'a link to the order').toBe(true);

    set(field(o.el, new RegExp(`^${esc(S.list.vendor)}`)) as HTMLSelectElement, 'v1');
    set(field(o.el, new RegExp(`^${esc(S.list.state)}`)) as HTMLSelectElement, 'voided');
    set(field(o.el, new RegExp(`^${esc(S.list.from)}`))!, '2026-10-01');
    set(field(o.el, new RegExp(`^${esc(S.list.to)}`))!, '2026-11-30');
    set(field(o.el, new RegExp(`^${esc(S.list.search)}`))!, 'NS-88');
    await settle(o);
    const apply = buttons(o.el, new RegExp(`^${esc(pur.common.apply)}$`))[0];
    if (apply) apply.click();
    else submit(o.el.querySelector('form') as HTMLFormElement);
    await settle(o);
    const last = seen[seen.length - 1] ?? '';
    for (const p of ['vendorId=v1', 'state=voided', 'from=2026-10-01', 'to=2026-11-30', 'q=NS-88']) expect(last, p).toContain(p);
  });

  it('R16R2_CONSOLE_GivenThePoDetailAndTheForm_WhenOpened_ThenNoConsoleError', async () => {
    const errors: unknown[] = [];
    const original = console.error;
    console.error = (...a: unknown[]) => { errors.push(a); };
    try {
      await open('/purchasing/orders/po1');
      TestBed.resetTestingModule();
      await open('/purchasing/orders/po1/invoices/new');
    } finally {
      console.error = original;
    }
    expect(errors).toEqual([]);
  });
});
