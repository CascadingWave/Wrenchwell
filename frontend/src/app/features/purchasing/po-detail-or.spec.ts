import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Component } from '@angular/core';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';

/**
 * Run 16 review fix round, OR8 (orchestrator review R2 at 00ea88c7; po-detail.ts:299 at a8e11da8): PoDetail.load() reads the order and then
 * its invoices inside ONE try; a failed invoice-list GET sets loadError and the whole purchase order page is replaced by the error state (the
 * order, its lines, actions, receipts and revisions vanish). Fix asked: a separate try/catch; the failure shows INLINE in the "Vendor invoices"
 * section while the rest of the page stays. Red first; synthetic fixtures (same shapes as purchasing-r16.spec.ts).
 * CONTRACT the Developer builds to: on an invoice-list failure the page heading (h1#page-h, "Purchase order PO-1011") and the order's lines stay;
 * section[aria-labelledby="po-inv-h"] stays and holds the inline failure (a [role="alert"] element or a ww-state inside the section); no error
 * state outside that section; the invoice table is absent (nothing stale shown).
 * OR10 (reload inside post()) is not tested here: load() catches every ApiError itself (po-detail.ts:300-303) and the toast is shown before
 * the reload (po-detail.ts:348), so a failed reload never reaches post()'s catch and never reads as a failed void (does not reproduce).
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

const SUMMARY = { status: 'differs', count: 1, goodsInvoicedUsd: 120, otherInvoicedUsd: 0, taxInvoicedUsd: 9.6, totalInvoicedUsd: 129.6, receivedValueUsd: 72, differenceUsd: 48, differencePct: 66.67 };

const PO = {
  id: 'po1', number: 'PO-1011', state: 'partially_received', vendorId: 'v1', vendorName: 'Northside Bearings', vendorInsuranceStatus: 'current', requisitionId: 'rq1',
  requisitionNumber: 'REQ-000921', shipToStoreroomId: 'r1', shipToStoreroomCode: 'MAIN-ST', siteId: 's1', siteName: 'Northgate Plant', revisionNo: 0, approvedTotalUsd: 120,
  totalUsd: 120, expectedDate: '2026-11-30', paymentTermsSnapshot: 'Net 30', notes: null, insuranceOverrideReason: null, approvedByName: 'Blair Admin',
  approvedAt: '2026-11-10T15:00:00Z', sentAt: '2026-11-10T16:00:00Z', sentMethod: 'printed', unsentRevision: false, cancelReason: null, closeNote: null, closedAt: null,
  cancelledAt: null,
  lines: [{ id: 'pl1', lineNo: 1, partId: 'p1', partNumber: 'BRG-6204', vendorPartNumber: null, description: 'Bearing 6204', quantityOrdered: 10, purchaseUnitCode: 'EA',
    conversionFactor: 1, unitPriceUsd: 12, amountUsd: 120, expectedDate: null, workOrderId: null, storeroomId: 'r1', receivedQty: 6, shortClosedQty: 0, shortCloseReason: null,
    openQty: 4, heldQty: 0, cancelled: false }],
  revisions: [], sends: [], receipts: [], allowedActions: ['receive', 'print', 'csv', 'close', 'record_invoice'], blockedReasons: {}, rowVersion: 4, invoiceSummary: SUMMARY,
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

/** A table answer: a body, or a function that answers the request itself (flush or error) and returns HANDLED. */
const HANDLED = Symbol('handled');
type Answer = unknown | ((r: TestRequest) => unknown);
type Opened = { el: HTMLElement; h: RouterTestingHarness; http: HttpTestingController; table: Record<string, Answer> };

async function pump(http: HttpTestingController, table: Record<string, Answer>, rounds = 6): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) {
      const a = table[path(r.request)];
      const body = typeof a === 'function' ? (a as (q: TestRequest) => unknown)(r) : a;
      if (body !== HANDLED) r.flush(body as object);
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

async function open(url: string, table: Record<string, Answer>): Promise<Opened> {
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
  const o: Opened = { el: document.body, h, http, table };
  const nav = h.navigateByUrl(url);
  await pump(http, table);
  await nav;
  await settle(o);
  return o;
}

const failWith = (status: number) => (r: TestRequest) => {
  r.flush({ status, title: status >= 500 ? 'Service unavailable' : 'Error', detail: 'The invoices could not be read (synthetic).' }, { status, statusText: 'Error' });
  return HANDLED;
};

describe('Run 16 review fix OR8: the PO detail survives a failed invoice list', () => {
  afterEach(() => { try { TestBed.inject(HttpTestingController).match(() => true); } catch { /* not configured */ } });

  for (const status of [500, 403]) {
    // Expected red (a8e11da8): loadError is set by the invoice GET failure: the template renders only the ww-state error (or the not-found
    // heading), so h1#page-h does not say "Purchase order PO-1011", the lines are gone and the invoice section is absent.
    it(`OR8_GivenTheInvoiceListFails${status}_WhenTheOrderOpens_ThenTheOrderStaysAndTheInvoiceSectionShowsTheFailureInline`, async () => {
      const o = await open('/purchasing/orders/po1', {
        '/api/v1/purchasing/orders/po1': PO,
        '/api/v1/purchasing/orders/po1/invoices': failWith(status),
      });
      expect(text(o.el.querySelector('#page-h')), 'the order heading stays').toContain('PO-1011');
      expect(text(o.el), 'the order lines stay').toContain('Bearing 6204');
      const sec = o.el.querySelector('section[aria-labelledby="po-inv-h"]') as HTMLElement | null;
      expect(sec, 'the Vendor invoices section stays').toBeTruthy();
      expect(sec!.querySelector('[role="alert"], ww-state'), 'the invoice failure is shown inside the section').toBeTruthy();
      expect(sec!.querySelector('#po-inv-table'), 'no stale invoice table').toBeNull();
      const outside = [...o.el.querySelectorAll('ww-state')].filter((s) => !sec!.contains(s));
      expect(outside.length, 'no page-level error state').toBe(0);
    });
  }
});
