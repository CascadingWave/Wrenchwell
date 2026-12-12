import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Component } from '@angular/core';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';
import { INVENTORY_FORMS } from './parts-models';

/**
 * Run 5 R1b frontend, parts and stock (r1_design.md section 10). Every screen is reached through the ONE lazy parent 'parts' of app.routes.
 * Covered: rendering of the list, detail, ledger and phone scan page; permission-gated buttons (New part, Retire part, Override and post,
 * Approve for the drafter); the cost column only with work_orders.view_costs; the X-Client-Operation-Id reused on a retry after a lost answer;
 * the 409 insufficient_stock message with the bin's on hand and the other bins; the phone layout class. Fixtures are synthetic.
 */

const SITE = { id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const ALL = ['inventory.view', 'inventory.create', 'inventory.edit', 'inventory.receive', 'inventory.adjust', 'inventory.override', 'inventory.export',
  'inventory.administer', 'work_orders.view_costs'];
const without = (...p: string[]) => ALL.filter((x) => !p.includes(x));

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, allSitesPermissions: permissions, sites: [SITE], // K248: an administrator whose grants cover all sites (GET /auth/me allSitesPermissions)
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = (ms = 0) => new Promise((r) => setTimeout(r, ms));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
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

function set(c: HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement, value: string): void {
  c.value = value;
  c.dispatchEvent(new Event('input', { bubbles: true }));
  c.dispatchEvent(new Event('change', { bubbles: true }));
}

// ------------------------------------------------------------------------------------------------ fixtures

const ROW = (o: Record<string, unknown> = {}) => ({
  id: 'p1', partNumber: 'SK-20', description: 'Bearing 6205-2RS, sealed', categoryId: null, categoryLabel: 'Bearings', criticality: 'A', criticalityDerived: 'A',
  hazardous: false, status: 'active', shortCode: 'P-000001', countTier: null, onHand: 14, reserved: 2, available: 12, onOrder: 0, inTransit: 0,
  averageUnitCostUsd: 4.25, belowMin: false, ...o,
});
const PART = (o: Record<string, unknown> = {}) => ({
  id: 'p1', partNumber: 'SK-20', description: 'Bearing 6205-2RS, sealed', manufacturer: 'Acme Bearings', manufacturerPartNumber: '6205', categoryId: null,
  baseUnitId: 'u-ea', baseUnitCode: 'EA', baseUnitScale: 0, hazardous: true, shelfLifeDays: null, criticality: 'A', criticalityDerived: 'A', criticalityOverride: null,
  criticalityOverrideReason: null, countTier: null, effectiveCountTier: 'A', shortCode: 'P-000001', status: 'active', retiredReason: null, hasHistory: true,
  onHand: 14, reserved: 2, available: 12, onOrder: 0, inTransit: 0, averageUnitCostUsd: 4.25, lastReceiptUnitCostUsd: 4.1, conversions: [], supplierNumbers: [],
  storerooms: [], allowedTransitions: ['retire'], rowVersion: 3, ...o,
});
const STOCK = [
  { storeroomId: 'r1', storeroomCode: 'MAIN-ST', storeroomName: 'Main storeroom', binId: 'b1', binCode: 'A-03-2', siteId: 's1', onHand: 14, reserved: 2, available: 12, binStatus: 'active' },
];
const LOCATIONS = [
  { id: 'r1', kind: 'storeroom', siteId: 's1', parentId: null, code: 'MAIN-ST', name: 'Main storeroom', description: null, isDefault: true, shortCode: null, status: 'active', closedReason: null, binCount: 2, onHandUnits: 14, rowVersion: 1 },
  { id: 'b1', kind: 'bin', siteId: 's1', parentId: 'r1', code: 'A-03-2', name: null, description: null, isDefault: false, shortCode: 'B-000001', status: 'active', closedReason: null, binCount: 0, onHandUnits: 14, rowVersion: 1 },
  { id: 'b2', kind: 'bin', siteId: 's1', parentId: 'r1', code: 'A-03-3', name: null, description: null, isDefault: false, shortCode: 'B-000002', status: 'active', closedReason: null, binCount: 0, onHandUnits: 3, rowVersion: 1 },
];
const LISTS = { reasons: [{ id: 'rc-dmg', code: 'damaged', label: 'Damaged', system: false }, { id: 'rc-oth', code: 'other', label: 'Other', system: true }],
  categories: [{ id: 'cat-b', code: 'bearings', label: 'Bearings', system: false }] };
const LEDGER = [{
  id: 't1', recordedAt: '2026-11-05T14:12:00Z', kind: 'receive', partId: 'p1', partNumber: 'SK-20', binId: 'b1', storeroomCode: 'MAIN-ST', binCode: 'A-03-2', siteId: 's1',
  quantityBase: 14, unitCode: 'EA', unitCostUsd: 4.25, reason: 'Found', sourceType: 'manual', sourceId: null, workOrderId: null, actorUserId: 'u-me', actorName: 'Avery Admin',
  actorKind: 'human', negativeOverride: false, reversesTransactionId: null, reversedById: 't9',
}];

const COMMON: Record<string, unknown> = {
  '/api/v1/parts': [ROW(), ROW({ id: 'p2', partNumber: 'HYD-46', description: 'Hydraulic oil AW46', hazardous: true, criticality: 'B', shortCode: 'P-000002' })],
  '/api/v1/parts/p1': PART(),
  '/api/v1/parts/p1/stock': STOCK,
  '/api/v1/parts/p1/used-on': [],
  '/api/v1/inventory/locations': LOCATIONS,
  '/api/v1/inventory/units': [{ id: 'u-ea', code: 'EA', name: 'Each', kind: 'count', scale: 0, active: true, seeded: true, inUse: true, rowVersion: 1 }],
  '/api/v1/inventory/lists': LISTS,
  '/api/v1/inventory/locations/b1/stock': [{ partId: 'p1', partNumber: 'SK-20', description: 'Bearing 6205-2RS, sealed', status: 'active', hazardous: false, onHand: 14 }],
  '/api/v1/inventory/transactions': LEDGER,
  '/api/v1/inventory/settings': { allowNegativeStock: false, pendingDraft: null },
  '/api/v1/inventory/scan/resolve': { kind: 'part', id: 'p1', code: 'P-000001', partNumber: 'SK-20', description: 'Bearing', status: 'active', storeroomCode: null, binCode: null, siteId: null },
};

@Component({ template: '' })
class Blank {}

function partsParent(list: Routes = appRoutes): Route | undefined {
  for (const r of list) {
    if (r.path === 'parts' && r.loadChildren) return r;
    const inner = r.children ? partsParent(r.children) : undefined;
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
  const parent = partsParent();
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      ...(parent ? [{ path: 'parts', loadChildren: parent.loadChildren } as Route] : []),
      { path: '**', component: Blank },
    ])],
  });
  const http = TestBed.inject(HttpTestingController);
  signInAs(permissions);
  const h = await RouterTestingHarness.create();
  const o: Opened = { el: document.body, h, http, table: { ...COMMON, ...table } };
  const nav = h.navigateByUrl(url);
  await pump(http, o.table);
  await nav;
  await settle(o);
  return o;
}

async function openAdjust(o: Opened): Promise<HTMLFormElement> {
  buttons(o.el, /^Stock by bin$/)[0].click();
  await settle(o);
  buttons(o.el, /^Post a movement$/)[0].click();
  await settle(o);
  const f = document.querySelector(`form[data-ww-form="${INVENTORY_FORMS.adjust}"]`) as HTMLFormElement;
  expect(f, 'the stk-adjust form').toBeTruthy();
  return f;
}

async function fillScrap(o: Opened, f: HTMLFormElement): Promise<void> {
  const scrap = [...f.querySelectorAll('input[type="radio"]')].find((r) => text(r.closest('label')) === 'Scrap') as HTMLInputElement;
  scrap.checked = true;
  scrap.dispatchEvent(new Event('change', { bubbles: true }));
  await settle(o);
  set(field(f, /^Bin\b/)!, 'b1');
  set(field(f, /^Quantity\b/)!, '20');
  set(field(f, /^Reason\b/)!, 'rc-dmg');
  await settle(o);
}


describe('Run 5 R1b parts screens', () => {
  it('R5R1_LIST_GivenParts_WhenOpened_ThenRowsRenderWithHazardAndTheCostColumn', async () => {
    const o = await open('/parts');
    expect(text(o.el.querySelector('h1'))).toBe('Parts');
    const rows = [...o.el.querySelectorAll('tbody tr')];
    expect(rows.length).toBe(2);
    expect(text(rows[0])).toContain('SK-20');
    expect(text(rows[0])).toContain('P-000001');
    expect(text(rows[0])).toContain('14.0000');
    expect(text(rows[1])).toContain('Hazard');
    const heads = [...o.el.querySelectorAll('thead th')].map((t) => text(t));
    expect(heads).toContain('On hand');
    expect(heads.some((x) => /cost/i.test(x))).toBe(true);
    o.http.match(() => true);
  });

  it('R5R1_LIST_GivenNoViewCostsAndNoCreate_WhenOpened_ThenNoCostColumnAndNewPartIsDisabledWithTheReason', async () => {
    const o = await open('/parts', { '/api/v1/parts': [ROW({ averageUnitCostUsd: undefined })] }, without('work_orders.view_costs', 'inventory.create'));
    const heads = [...o.el.querySelectorAll('thead th')].map((t) => text(t));
    expect(heads.some((x) => /cost/i.test(x))).toBe(false);
    const nb = buttons(o.el, /^New part$/)[0];
    expect(nb.disabled).toBe(true);
    expect(text(document.getElementById(nb.getAttribute('aria-describedby')!))).toContain('inventory.create');
    o.http.match(() => true);
  });

  it('R5R1_DETAIL_GivenAHazardousPart_WhenOpened_ThenHeaderBannerAndTabsShow', async () => {
    const o = await open('/parts/p1');
    expect(text(o.el.querySelector('h1'))).toContain('SK-20');
    expect(text(o.el)).toContain('Hazardous material: SK-20');
    for (const t of ['Overview', 'Stock by bin', 'Ledger', 'Used on']) expect(buttons(o.el, new RegExp(`^${t}$`)).length, t).toBe(1);
    expect(buttons(o.el, /^Retire part$/)[0].disabled).toBe(false);
    expect(buttons(o.el, /^Override criticality$/).length).toBe(1);
    buttons(o.el, /^Stock by bin$/)[0].click();
    await settle(o);
    expect(text(o.el.querySelector('tbody tr'))).toContain('A-03-2');
    expect(buttons(o.el, /^Post a movement$/).length).toBe(1);
    o.http.match(() => true);
  });

  it('R5R1_DETAIL_GivenNoInventoryEdit_WhenOpened_ThenRetirePartIsDisabledWithTheReason', async () => {
    const o = await open('/parts/p1', {}, without('inventory.edit'));
    const b = buttons(o.el, /^Retire part$/)[0];
    expect(b.disabled).toBe(true);
    expect(text(document.getElementById(b.getAttribute('aria-describedby')!))).toContain('inventory.edit');
    o.http.match(() => true);
  });

  it('R5R1_ADJUST_GivenALostAnswer_WhenPostedAgain_ThenTheSameOperationIdIsSent', async () => {
    const o = await open('/parts/p1');
    const f = await openAdjust(o);
    await fillScrap(o, f);
    buttons(f, /^Post transaction$/)[0].click();
    await settle(o);
    const first = o.http.expectOne((r) => r.method === 'POST' && path(r) === '/api/v1/inventory/stock/scrap');
    const id = first.request.headers.get('X-Client-Operation-Id');
    expect(id).toBeTruthy();
    expect(first.request.body.reasonCodeId).toBe('rc-dmg');
    first.error(new ProgressEvent('error'), { status: 0, statusText: 'Unknown Error' });
    await settle(o);
    buttons(f, /^Post transaction$/)[0].click();
    await settle(o);
    const second = o.http.expectOne((r) => r.method === 'POST' && path(r) === '/api/v1/inventory/stock/scrap');
    expect(second.request.headers.get('X-Client-Operation-Id')).toBe(id);
    second.flush({ transaction: { transactionId: 't2', kind: 'scrap', partId: 'p1', binId: 'b1', quantityBase: -20, balanceAfter: 0, negativeOverride: false }, balance: 0 });
    await settle(o);
    o.http.match(() => true);
  });

  it('R5R1_ADJUST_GivenInsufficientStock_WhenPosted_ThenTheServerMessageBinOnHandAndOtherBinsShowAndOverrideNeedsThePermission', async () => {
    const o = await open('/parts/p1', {}, without('inventory.override'));
    const f = await openAdjust(o);
    await fillScrap(o, f);
    buttons(f, /^Post transaction$/)[0].click();
    await settle(o);
    o.http.expectOne((r) => r.method === 'POST' && path(r) === '/api/v1/inventory/stock/scrap').flush(
      { type: 'urn:wrenchwell:problem:insufficient-stock', title: 'Request refused', status: 409, detail: 'Not enough stock of SK-20 in bin MAIN-ST / A-03-2: 14 on hand.',
        code: 'insufficient_stock', binOnHand: 14, otherBins: [{ binId: 'b2', binCode: 'A-03-3', storeroomCode: 'MAIN-ST', onHand: 3 }] },
      { status: 409, statusText: 'Conflict' });
    await settle(o);
    const dialog = text(f);
    expect(dialog).toContain('Not enough stock of SK-20 in bin MAIN-ST / A-03-2: 14 on hand.');
    expect(dialog).toContain('insufficient_stock');
    expect(dialog).toContain('Bin on hand: 14.0000');
    expect(dialog).toContain('MAIN-ST / A-03-3: 3.0000');
    expect(buttons(f, /^Override and post$/).length, 'no override without inventory.override').toBe(0);
    o.http.match(() => true);
  });

  it('R5R1_ADJUST_GivenInsufficientStockAndOverridePermission_WhenAnswered_ThenOverrideReasonAndOverrideAndPostShow', async () => {
    const o = await open('/parts/p1');
    const f = await openAdjust(o);
    await fillScrap(o, f);
    buttons(f, /^Post transaction$/)[0].click();
    await settle(o);
    o.http.expectOne((r) => r.method === 'POST' && path(r) === '/api/v1/inventory/stock/scrap').flush(
      { status: 409, title: 'Request refused', detail: 'Not enough stock.', code: 'insufficient_stock', binOnHand: 14, otherBins: [] }, { status: 409, statusText: 'Conflict' });
    await settle(o);
    expect(field(f, /^Override reason\b/)).toBeTruthy();
    set(field(f, /^Override reason\b/)!, 'Night shift receipt not booked');
    await settle(o);
    buttons(f, /^Override and post$/)[0].click();
    await settle(o);
    const req = o.http.expectOne((r) => r.method === 'POST' && path(r) === '/api/v1/inventory/stock/scrap');
    expect(req.request.body.override).toEqual({ reason: 'Night shift receipt not booked' });
    o.http.match(() => true);
  });

  it('R5R1_LEDGER_GivenRows_WhenOpened_ThenReversedShowsAndEachRowHasReverseTransaction', async () => {
    const o = await open('/parts/stock/ledger');
    expect(text(o.el.querySelector('h1'))).toBe('Stock movements');
    const row = o.el.querySelector('tbody tr')!;
    expect(text(row)).toContain('Reversed');
    expect(buttons(row, /^Reverse transaction$/).length).toBe(1);
    expect(o.el.querySelector('input[type="search"]')).toBeTruthy();
    o.http.match(() => true);
  });

  it('R5R1_SETTINGS_GivenMyOwnPendingDraft_WhenOpened_ThenApproveIsDisabledWithTheReason', async () => {
    const o = await open('/parts/stock/ledger', {
      '/api/v1/inventory/settings': { allowNegativeStock: false, pendingDraft: { draftId: 'd1', allowNegativeStock: true, draftedBy: 'u-me', draftedByName: 'Avery Admin', draftedAt: '2026-11-07T10:00:00Z' } },
    });
    const f = document.querySelector(`form[data-ww-form="${INVENTORY_FORMS.settings}"]`)!;
    const panel = f.closest('section')!;
    expect(text(panel)).toContain('Avery Admin');
    const approve = buttons(panel, /^Approve$/)[0];
    expect(approve.disabled).toBe(true);
    expect(text(panel)).toContain('Another administrator must approve this change');
    o.http.match(() => true);
  });

  it('R5R1_SCAN_GivenAPartCode_WhenOpened_ThenThePhoneLayoutShowsThePartAndItsBins', async () => {
    const o = await open('/parts/p/P-000001');
    expect(o.el.querySelector('.ww-phone'), 'phone layout class').toBeTruthy();
    expect(text(o.el.querySelector('h1'))).toContain('SK-20');
    const card = o.el.querySelector('.prt-cards li');
    expect(text(card)).toContain('MAIN-ST / A-03-2');
    expect(text(card)).toContain('14.0000');
    o.http.match(() => true);
  });
  it('R5R1_SCAN_GivenABinCode_WhenOpened_ThenItsContentsPerPartLinkToTheParts', async () => {
    const o = await open('/parts/p/B-000001', {
      '/api/v1/inventory/scan/resolve': { kind: 'bin', id: 'b1', code: 'B-000001', partNumber: null, description: null, status: null, storeroomCode: 'MAIN-ST', binCode: 'A-03-2', siteId: 's1' },
    });
    expect(text(o.el.querySelector('h1'))).toContain('MAIN-ST / A-03-2');
    const link = [...o.el.querySelectorAll('a')].find((a) => text(a) === 'SK-20');
    expect(link?.getAttribute('href')).toBe('/parts/p1');
    expect(text(link?.closest('li'))).toContain('14.0000');
    o.http.match(() => true);
  });

  it('R5R1_LEDGER_GivenASearch_WhenSubmitted_ThenQIsSentToTheServer', async () => {
    const o = await open('/parts/stock/ledger');
    set(o.el.querySelector('input[type="search"]') as HTMLInputElement, 'SK-20');
    (o.el.querySelector('form[role="search"]') as HTMLFormElement).dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    o.h.detectChanges();
    const req = o.http.match((r) => r.method === 'GET' && path(r) === '/api/v1/inventory/transactions');
    expect(req.at(-1)?.request.params.get('q')).toBe('SK-20');
    o.http.match(() => true);
  });
});
