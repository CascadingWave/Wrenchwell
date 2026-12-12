import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Component } from '@angular/core';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';
import { PURCHASING_FORMS } from './pur-models';

/**
 * Run 16 review fix round, record invoice form (po-invoice.ts at a8e11da8). Red first; synthetic fixtures (purchasing-r16.spec.ts shapes).
 * OR9  (review R2, po-invoice.ts:211) after the invoice is RECORDED and the document upload fails, the header, amount and line fields stay
 *      editable, but saving again only retries the upload (RC6), so any edit is silently ignored. Fix asked: once recorded, the invoice fields are
 *      disabled (the file input and the save button stay usable: the document retry), with a notice.
 *      CONTRACT: after a recorded-then-failed-upload, #inv-number, #inv-date, #inv-received, #inv-due, #inv-note, the "Enter one amount instead"
 *      checkbox (#inv-one) and every line control (aria-label "Line 1 kind", "Line 1 description", "Line 1 amount (USD)") are disabled (or
 *      read-only for text inputs); "Add line" is disabled; #inv-file and the submit button are enabled; a second save sends only the document.
 * OR13 (review R2, po-invoice.ts:270) num() strips every comma and accepts any JavaScript number: "1e3" is 1000, "0x10" is 16 and "1,5" is 15,
 *      so a mistyped amount is recorded as a different figure. Fix asked: a strict amount pattern. CONTRACT: an amount that is not plain digits
 *      with an optional point and up to 2 decimals is the field error (aria-invalid="true" on the amount) and nothing is sent.
 */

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

const SUMMARY = { status: 'recorded', count: 0, goodsInvoicedUsd: 0, otherInvoicedUsd: 0, taxInvoicedUsd: 0, totalInvoicedUsd: 0, receivedValueUsd: 72, differenceUsd: -72, differencePct: -100 };
const PO = {
  id: 'po1', number: 'PO-1011', state: 'partially_received', vendorId: 'v1', vendorName: 'Northside Bearings', vendorInsuranceStatus: 'current', requisitionId: 'rq1',
  requisitionNumber: 'REQ-000921', shipToStoreroomId: 'r1', shipToStoreroomCode: 'MAIN-ST', siteId: 's1', siteName: 'Northgate Plant', revisionNo: 0, approvedTotalUsd: 120,
  totalUsd: 120, expectedDate: '2026-11-30', paymentTermsSnapshot: 'Net 30', notes: null, insuranceOverrideReason: null, approvedByName: 'Blair Admin',
  approvedAt: '2026-11-10T15:00:00Z', sentAt: '2026-11-10T16:00:00Z', sentMethod: 'printed', unsentRevision: false, cancelReason: null, closeNote: null, closedAt: null,
  cancelledAt: null, lines: [], revisions: [], sends: [], receipts: [], allowedActions: ['receive', 'record_invoice'], blockedReasons: {}, rowVersion: 4, invoiceSummary: SUMMARY,
};
const INVOICE = (o: Record<string, unknown> = {}) => ({
  id: 'i7', purchaseOrderId: 'po1', purchaseOrderNumber: 'PO-1011', vendorId: 'v1', vendorName: 'Northside Bearings', invoiceNumber: 'NS-2', invoiceDate: '2026-11-20',
  receivedOn: null, dueDate: null, goodsTotalUsd: 10, otherTotalUsd: 0, taxTotalUsd: 0, totalUsd: 10, note: null, state: 'recorded', hasDocument: false, documentName: null,
  recordedAt: '2026-11-21T14:00:00Z', recordedBy: 'u-me', recordedByName: 'Avery Admin', voidedAt: null, voidedBy: null, voidedByName: null, voidReason: null,
  lines: [{ id: 'il1', lineNo: 1, kind: 'goods', description: 'Bearing', purchaseOrderLineId: null, quantity: null, amountUsd: 10 }], summary: SUMMARY, rowVersion: 1, ...o,
});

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
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) r.flush(table[path(r.request)] as object);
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

async function open(): Promise<Opened> {
  const parent = purchasingParent();
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      ...(parent ? [{ path: 'purchasing', loadChildren: parent.loadChildren } as Route] : []),
      { path: '**', component: Blank },
    ])],
  });
  const http = TestBed.inject(HttpTestingController);
  signInAs(ALL);
  const h = await RouterTestingHarness.create();
  const table = { '/api/v1/purchasing/orders/po1': PO, '/api/v1/purchasing/orders/po1/invoices': [] };
  const o: Opened = { el: document.body, h, http, table };
  const nav = h.navigateByUrl('/purchasing/orders/po1/invoices/new');
  await pump(http, table);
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

const form = (o: Opened) => o.el.querySelector(`form[data-ww-form="${PURCHASING_FORMS.invoice}"]`) as HTMLFormElement | null;
const byId = (o: Opened, id: string) => o.el.querySelector(`#${id}`) as HTMLInputElement | HTMLTextAreaElement | null;
const byAria = (root: ParentNode, name: string) => root.querySelector(`[aria-label="${name}"]`) as HTMLInputElement | HTMLSelectElement | null;
const submit = (f: HTMLFormElement) => f.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
const locked = (c: Element | null) => !!c && ((c as HTMLInputElement).disabled === true || (c as HTMLInputElement).readOnly === true);

function set(c: HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement, value: string): void {
  c.value = value;
  c.dispatchEvent(new Event('input', { bubbles: true }));
  c.dispatchEvent(new Event('change', { bubbles: true }));
}

function choose(input: HTMLInputElement, file: File): void {
  Object.defineProperty(input, 'files', { value: [file], configurable: true });
  input.dispatchEvent(new Event('change', { bubbles: true }));
}

/** The header and one goods line (description "Bearing", the given amount text). */
async function fill(o: Opened, amount: string, number = 'NS-2'): Promise<HTMLFormElement> {
  const f = form(o);
  expect(f, 'the record form').toBeTruthy();
  set(byId(o, 'inv-number')!, number);
  set(byId(o, 'inv-date')!, '2026-11-20');
  set(byAria(f!, 'Line 1 description')!, 'Bearing');
  set(byAria(f!, 'Line 1 amount (USD)')!, amount);
  await settle(o);
  return f!;
}

describe('Run 16 review fix OR9 and OR13: the record invoice form', () => {
  afterEach(() => { try { TestBed.inject(HttpTestingController).match(() => true); } catch { /* not configured */ } });

  // Expected red (a8e11da8): after the failed upload every field is still enabled (only uploadFailed is set; nothing disables the inputs).
  it('OR9_GivenARecordedInvoiceWhoseUploadFailed_WhenTheFormShows_ThenTheInvoiceFieldsAreLockedAndOnlyTheDocumentCanBeRetried', async () => {
    const o = await open();
    const f = await fill(o, '10.00');
    choose(byId(o, 'inv-file') as HTMLInputElement, new File(['not really a pdf'], 'scan.pdf', { type: 'application/pdf' }));
    submit(f);
    const [rec] = await posts(o, '/api/v1/purchasing/orders/po1/invoices');
    expect(rec, 'the record POST').toBeTruthy();
    rec.flush(INVOICE(), { status: 201, statusText: 'Created' });
    const [doc] = await posts(o, '/api/v1/purchasing/orders/po1/invoices/i7/document');
    expect(doc, 'the document POST').toBeTruthy();
    doc.flush({ status: 422, title: 'Validation failed', errors: { file: ['The file is not a PDF document.'] } }, { status: 422, statusText: 'Unprocessable Entity' });
    await settle(o);

    for (const id of ['inv-number', 'inv-date', 'inv-received', 'inv-due', 'inv-note', 'inv-one']) expect(locked(byId(o, id)), `#${id} is locked once the invoice is recorded`).toBe(true);
    for (const name of ['Line 1 kind', 'Line 1 description', 'Line 1 amount (USD)']) expect(locked(byAria(f, name)), `${name} is locked`).toBe(true);
    const add = [...f.querySelectorAll('button')].find((b) => text(b) === 'Add line') as HTMLButtonElement | undefined;
    expect(!add || add.disabled, 'Add line is disabled (or gone)').toBe(true);
    expect((byId(o, 'inv-file') as HTMLInputElement).disabled, 'the document can still be chosen').toBe(false);
    const save = f.querySelector('button[type="submit"]') as HTMLButtonElement;
    expect(save.disabled, 'saving again retries the document').toBe(false);

    // a second save sends the document only, never a second record
    choose(byId(o, 'inv-file') as HTMLInputElement, new File(['%PDF-1.4 synthetic'], 'scan2.pdf', { type: 'application/pdf' }));
    submit(f);
    const [again] = await posts(o, '/api/v1/purchasing/orders/po1/invoices/i7/document');
    expect(again, 'the document retry').toBeTruthy();
    expect(o.http.match((r) => r.method === 'POST' && path(r) === '/api/v1/purchasing/orders/po1/invoices').length, 'no second record').toBe(0);
  });

  for (const bad of ['1e3', '0x10', '1,5', '+5', '.5e1']) {
    // Expected red (a8e11da8): num() reads "1e3" as 1000, "0x10" as 16, "1,5" as 15, "+5" as 5 and ".5e1" as 5 (cents() accepts each), so the
    // record POST is sent with a figure the clerk did not type.
    it(`OR13_GivenTheAmount_${bad}_WhenSaved_ThenTheAmountIsRefusedInlineAndNothingIsSent`, async () => {
      const o = await open();
      const f = await fill(o, bad);
      submit(f);
      await settle(o);
      expect(o.http.match((r) => r.method === 'POST').length, `nothing is sent for the amount "${bad}"`).toBe(0);
      expect(byAria(f, 'Line 1 amount (USD)')!.getAttribute('aria-invalid'), 'the amount carries the field error').toBe('true');
    });
  }

  // Expected red (a8e11da8): the amount-only form shares num(): "1e3" is sent as amountUsd 1000.
  it('OR13_GivenTheOneAmountForm_WhenTheAmountIsExponent_ThenRefusedInlineAndNothingIsSent', async () => {
    const o = await open();
    const f = form(o)!;
    set(byId(o, 'inv-number')!, 'NS-3');
    set(byId(o, 'inv-date')!, '2026-11-20');
    const one = byId(o, 'inv-one') as HTMLInputElement;
    one.checked = true;
    one.dispatchEvent(new Event('change', { bubbles: true }));
    await settle(o);
    set(byId(o, 'inv-amount')!, '1e3');
    await settle(o);
    submit(f);
    await settle(o);
    expect(o.http.match((r) => r.method === 'POST').length, 'nothing is sent for "1e3"').toBe(0);
    expect(byId(o, 'inv-amount')!.getAttribute('aria-invalid')).toBe('true');
  });
});
