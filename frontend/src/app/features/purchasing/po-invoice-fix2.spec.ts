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
 * Run 16 review fix round 2, OR39 (orchestrator fix-delta review at b74ea50c; po-invoice.ts num(), :277): the strict OR13 amount pattern
 * /^(?:\d{1,3}(?:,\d{3})+|\d+)(?:\.\d{1,2})?$/ refuses the common forms ".5" and "5." with the generic amountBad error although they are clear
 * amounts. Orchestrator's pick (CONTRACT): ACCEPT a leading point (".5", ".50") and a trailing point ("5.") as 0.50 and 5.00 (sent as the numbers
 * 0.5 and 5); keep REFUSING "$12.00" (a currency sign) with the field error (aria-invalid="true" on the amount and an error text), nothing sent.
 * The OR13 refusals ("1e3", "0x10", "1,5", "+5", ".5e1") stay (po-invoice-or.spec.ts, not edited). Harness and fixtures copied from
 * po-invoice-or.spec.ts (synthetic data).
 */

const SITE = { id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const ALL = ['purchasing.view', 'purchasing.create', 'purchasing.edit', 'purchasing.approve', 'purchasing.order', 'purchasing.receive', 'purchasing.administer', 'inventory.view'];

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
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions: ALL, allSitesPermissions: ALL, sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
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

const RECORD = '/api/v1/purchasing/orders/po1/invoices';
const form = (o: Opened) => o.el.querySelector(`form[data-ww-form="${PURCHASING_FORMS.invoice}"]`) as HTMLFormElement | null;
const byId = (o: Opened, id: string) => o.el.querySelector(`#${id}`) as HTMLInputElement | HTMLTextAreaElement | null;
const byAria = (root: ParentNode, name: string) => root.querySelector(`[aria-label="${name}"]`) as HTMLInputElement | HTMLSelectElement | null;
const submit = (f: HTMLFormElement) => f.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));

function set(c: HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement, value: string): void {
  c.value = value;
  c.dispatchEvent(new Event('input', { bubbles: true }));
  c.dispatchEvent(new Event('change', { bubbles: true }));
}

/** The header and one goods line (description "Bearing", the given amount text). */
async function fill(o: Opened, amount: string): Promise<HTMLFormElement> {
  const f = form(o);
  expect(f, 'the record form').toBeTruthy();
  set(byId(o, 'inv-number')!, 'NS-9');
  set(byId(o, 'inv-date')!, '2026-11-20');
  set(byAria(f!, 'Line 1 description')!, 'Bearing');
  set(byAria(f!, 'Line 1 amount (USD)')!, amount);
  await settle(o);
  return f!;
}

describe('Run 16 review fix round 2 OR39: amount forms of the record invoice form', () => {
  afterEach(() => { try { TestBed.inject(HttpTestingController).match(() => true); } catch { /* not configured */ } });

  for (const [typed, sent] of [['.5', 0.5], ['.50', 0.5], ['5.', 5]] as const) {
    // Expected red (b74ea50c): num() refuses the leading or trailing point, so the line amount shows the amountBad error and no POST is sent.
    it(`OR39_GivenTheLineAmount_${typed}_WhenSaved_ThenItIsSentAs_${sent}`, async () => {
      const o = await open();
      const f = await fill(o, typed);
      expect(byAria(f, 'Line 1 amount (USD)')!.getAttribute('aria-invalid'), 'no field error before saving').not.toBe('true');
      submit(f);
      const [rec] = await posts(o, RECORD);
      expect(rec, `the record POST for the amount "${typed}"`).toBeTruthy();
      expect((rec.request.body as { lines: { amountUsd: number }[] }).lines[0].amountUsd).toBe(sent);
    });
  }

  // Expected red (b74ea50c): the amount-only form shares num(): the tax ".50" is refused (taxUsd field error) and nothing is sent.
  it('OR39_GivenTheOneAmountForm_WhenTheTaxIsALeadingPoint_ThenTaxIsSentAsHalf', async () => {
    const o = await open();
    const f = form(o)!;
    set(byId(o, 'inv-number')!, 'NS-10');
    set(byId(o, 'inv-date')!, '2026-11-20');
    const one = byId(o, 'inv-one') as HTMLInputElement;
    one.checked = true;
    one.dispatchEvent(new Event('change', { bubbles: true }));
    await settle(o);
    set(byId(o, 'inv-amount')!, '12.');
    set(byId(o, 'inv-tax')!, '.50');
    await settle(o);
    submit(f);
    const [rec] = await posts(o, RECORD);
    expect(rec, 'the record POST').toBeTruthy();
    const body = rec.request.body as { amountUsd: number; taxUsd: number };
    expect([body.amountUsd, body.taxUsd]).toEqual([12, 0.5]);
  });

  // Pin (green at b74ea50c): "$12.00" is refused inline (the currency sign is not part of the amount); the error text shows; nothing is sent.
  it('OR39_GivenTheLineAmountWithACurrencySign_WhenSaved_ThenRefusedInlineWithAnErrorTextAndNothingSent', async () => {
    const o = await open();
    const f = await fill(o, '$12.00');
    submit(f);
    await settle(o);
    expect(o.http.match((r) => r.method === 'POST').length, 'nothing is sent for "$12.00"').toBe(0);
    expect(byAria(f, 'Line 1 amount (USD)')!.getAttribute('aria-invalid')).toBe('true');
    const error = [...f.querySelectorAll('.ww-error')].map((e) => text(e)).filter((t) => t.length > 0);
    expect(error.length, 'an error text is shown for the amount').toBeGreaterThan(0);
  });
});
