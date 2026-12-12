import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Component } from '@angular/core';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';
import { MENU } from '../../shell/menu';
import { INVENTORY_FORMS } from './parts-models';
import { receiveState } from './parts-r2-models';

/**
 * Run 5 R2b frontend, parts (r2_design.md section 9): Parts to review (tabs Open / Decided, Link to part, Create part, Dismiss which needs a
 * reason, the Critical asset chip), transfers (the list with New transfer and the Aged chip; Receive at destination disabled with "Needs
 * transfer permission at the destination site" unless the server offers receive), the part detail tabs Alternates and suitability (Approve
 * disabled with the server's reason) and Attachments (Current / Superseded SDS), the hazard banner's SDS link, and the menu item. Every
 * screen is reached through the ONE lazy parent 'parts' of app.routes. Fixtures are synthetic.
 */

const SITE = { id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const ALL = ['inventory.view', 'inventory.create', 'inventory.edit', 'inventory.receive', 'inventory.adjust', 'inventory.transfer', 'inventory.override', 'work_orders.view_costs'];
const without = (...p: string[]) => ALL.filter((x) => !p.includes(x));

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Sam Store', email: 'store@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, allSitesPermissions: permissions, sites: [SITE], // K248: an administrator whose grants cover all sites (GET /auth/me allSitesPermissions)
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = (ms = 0) => new Promise((r) => setTimeout(r, ms));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
const buttons = (root: ParentNode, name: RegExp) => [...root.querySelectorAll('button')].filter((b) => name.test(text(b))) as HTMLButtonElement[];

const REVIEW = [
  { lineId: 'pl1', workOrderId: 'wo5', number: 'WO-2305', orderStatus: 'in_progress', assetLabel: 'Press P-4', critical: true, description: 'Hydraulic hose 3/4 in x 1.2 m',
    quantity: 2, unit: 'EA', enteredBy: 'u-t', enteredByName: 'T. Okafor', ageDays: 3, reviewState: 'open', partId: null },
  { lineId: 'pl2', workOrderId: 'wo6', number: 'WO-2311', orderStatus: 'closed', assetLabel: 'Conveyor CV-4', critical: false, description: 'Spare relay 24 V coil',
    quantity: 1, unit: 'EA', enteredBy: 'u-r', enteredByName: 'R. Delgado', ageDays: 2, reviewState: 'none', partId: null },
];
const TRANSFERS = [
  { id: 't8', number: 'TRF-0008', state: 'in_transit', fromStoreroomId: 'r1', fromStoreroomCode: 'MAIN-ST', toStoreroomId: 'r2', toStoreroomCode: 'NG2-WH', fromSiteId: 's1',
    toSiteId: 's2', lineCount: 1, reference: null, createdAt: '2026-11-01T10:00:00Z', shippedAt: '2026-11-01T11:00:00Z', aged: true },
  { id: 't9', number: 'TRF-0009', state: 'draft', fromStoreroomId: 'r1', fromStoreroomCode: 'MAIN-ST', toStoreroomId: 'r3', toStoreroomCode: 'CRIB', fromSiteId: 's1',
    toSiteId: 's1', lineCount: 2, reference: null, createdAt: '2026-11-06T10:00:00Z', shippedAt: null, aged: false },
];
const TRANSFER = (o: Record<string, unknown> = {}) => ({
  id: 't8', number: 'TRF-0008', state: 'in_transit', fromStoreroomId: 'r1', fromStoreroomCode: 'MAIN-ST', toStoreroomId: 'r2', toStoreroomCode: 'NG2-WH', fromSiteId: 's1',
  toSiteId: 's2', reference: null, note: null, createdAt: '2026-11-01T10:00:00Z', createdByName: 'G. Hebert', shippedAt: '2026-11-01T11:00:00Z', shippedByName: 'G. Hebert',
  receivedAt: null, receivedByName: null, cancelledAt: null, cancelledByName: null, cancelReason: null, aged: true,
  lines: [{ id: 'tl1', partId: 'p1', partNumber: 'SK-20', description: 'Bearing', unitCode: 'EA', fromBinId: 'b1', fromBinCode: 'A-03-2', toBinId: 'b9', toBinCode: 'W-01-1',
    quantityShipped: 3, quantityReceived: null, shortfall: null, shortfallReasonCodeId: null, shortfallReason: null }],
  allowedActions: ['cancel'], receiveBlockedReason: 'Needs transfer permission at the destination site', rowVersion: 2, ...o,
});
const PART = {
  id: 'p1', partNumber: 'HYD-46', description: 'Hydraulic oil AW46', manufacturer: null, manufacturerPartNumber: null, categoryId: null, baseUnitId: 'u-l', baseUnitCode: 'L',
  baseUnitScale: 4, hazardous: true, shelfLifeDays: null, criticality: null, criticalityDerived: null, criticalityOverride: null, criticalityOverrideReason: null, countTier: null,
  effectiveCountTier: 'C', shortCode: 'P-000002', status: 'active', retiredReason: null, hasHistory: true, onHand: 10, reserved: 0, available: 10, onOrder: 0, inTransit: 0,
  conversions: [], supplierNumbers: [], storerooms: [], allowedTransitions: [], rowVersion: 1,
};
const CONTEXT = {
  alternates: [{ id: 'x1', partId: 'p7', partNumber: 'HYD-32', direction: 'both', approved: false, approvedByName: null, addedByName: 'Sam Store', note: null, retired: false,
    canApprove: false, approveBlockedReason: 'Another person must approve' }],
  suitability: [{ id: 's1', assetClassId: 'c1', assetClassName: 'Hydraulic press', suitable: true }],
  attachments: [
    { id: 'att-2', kind: 'sds', title: 'SDS rev C', isPrimary: false, superseded: false, addedAt: '2026-11-03T10:00:00Z', addedByName: 'Sam Store', contentType: 'application/pdf', held: false },
    { id: 'att-1', kind: 'sds', title: 'SDS rev B', isPrimary: false, superseded: true, addedAt: '2026-01-03T10:00:00Z', addedByName: 'Sam Store', contentType: 'application/pdf', held: false },
  ],
  hazardous: true, currentSdsId: 'att-2',
};

const COMMON: Record<string, unknown> = {
  '/api/v1/inventory/review': REVIEW,
  '/api/v1/inventory/transfers': TRANSFERS,
  '/api/v1/inventory/transfers/t8': TRANSFER(),
  '/api/v1/inventory/locations': [],
  '/api/v1/inventory/units': [{ id: 'u-ea', code: 'EA', name: 'Each', kind: 'count', scale: 0, active: true, seeded: true, inUse: true, rowVersion: 1 }],
  '/api/v1/parts/p1': PART,
  '/api/v1/parts/p1/context': CONTEXT,
  '/api/v1/inventory/lists': { reasons: [], categories: [] },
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

async function pump(o: Opened, rounds = 6): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of o.http.match((x) => x.method === 'GET' && path(x) in o.table)) r.flush(o.table[path(r.request)] as object);
    await tick();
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
  await pump(o);
  await nav;
  await pump(o);
  return o;
}

describe('Run 5 R2b parts screens', () => {
  it('R5R2_MENU_GivenTheMenu_WhenRead_ThenThePartsGroupHasPartsToReviewGatedByInventoryEdit', () => {
    const g = MENU.find((x) => (x.id as string) === 'parts')!;
    const item = g.items.find((i) => i.label === 'Parts to review');
    expect(item, 'Parts to review').toBeTruthy();
    expect(item!.route).toBe('/parts/review');
    expect(item!.permission).toBe('inventory.edit');
  });

  it('R5R2_FORMS_GivenInventoryForms_WhenRead_ThenTheR2KeysAreThereAndUnique', () => {
    const v = Object.values(INVENTORY_FORMS);
    for (const k of ['prt-review-link', 'prt-review-create', 'prt-review-dismiss', 'stk-transfer', 'stk-transfer-receive', 'stk-transfer-cancel', 'prt-alternate', 'prt-suitability', 'prt-attachment']) {
      expect(v, k).toContain(k);
    }
    expect(new Set(v).size).toBe(v.length);
  });

  it('R5R2_REVIEW_GivenOpenLines_WhenOpened_ThenTabsButtonsAndTheCriticalAssetChipShow', async () => {
    const o = await open('/parts/review');
    expect(text(o.el.querySelector('h1'))).toBe('Parts to review');
    expect([...o.el.querySelectorAll('[role="tab"]')].map((t) => text(t))).toEqual(['Open', 'Decided']);
    const rows = [...o.el.querySelectorAll('tbody tr')];
    expect(rows.length).toBe(2);
    expect(text(rows[0])).toContain('Critical asset');
    expect(text(rows[1])).not.toContain('Critical asset');
    for (const b of ['Link to part', 'Create part', 'Dismiss']) expect(buttons(rows[0], new RegExp(`^${b}$`)).length, b).toBe(1);
    o.http.match(() => true);
  });

  it('R5R2_REVIEW_GivenDismiss_WhenSubmittedWithoutAReason_ThenNothingIsSentAndTheReasonIsAsked', async () => {
    const o = await open('/parts/review');
    buttons(o.el, /^Dismiss$/)[0].click();
    await pump(o, 2);
    const f = document.querySelector(`form[data-ww-form="${INVENTORY_FORMS.reviewDismiss}"]`) as HTMLFormElement;
    expect(f, 'the prt-review-dismiss form').toBeTruthy();
    (f.querySelector('button[type="submit"]') as HTMLButtonElement).click();
    await pump(o, 2);
    expect(o.http.match((r) => r.method === 'POST').length).toBe(0);
    expect(text(f)).toContain('Give a reason of 3 to 500 characters.');
    const ta = f.querySelector('#rv-reason') as HTMLTextAreaElement;
    ta.value = 'One-off consumable, not kept in stock';
    ta.dispatchEvent(new Event('input', { bubbles: true }));
    (f.querySelector('button[type="submit"]') as HTMLButtonElement).click();
    await tick();
    const post = o.http.expectOne((r) => r.method === 'POST' && r.url.endsWith('/inventory/review/pl1/dismiss'));
    expect(post.request.body).toEqual({ reason: 'One-off consumable, not kept in stock' });
    expect(post.request.headers.has('X-Client-Operation-Id')).toBe(true);
    o.http.match(() => true);
  });

  it('R5R2_TRANSFERS_GivenTransfers_WhenListed_ThenNewTransferAndTheAgedChipShow', async () => {
    const o = await open('/parts/stock/transfers');
    expect(text(o.el.querySelector('h1'))).toBe('Transfers');
    expect([...o.el.querySelectorAll('a')].some((a) => text(a) === 'New transfer')).toBe(true);
    const rows = [...o.el.querySelectorAll('tbody tr')];
    expect(rows.length).toBe(2);
    expect(text(rows[0])).toContain('In transit');
    expect(text(rows[0])).toContain('Aged');
    expect(text(rows[1])).not.toContain('Aged');
    o.http.match(() => true);
  });

  it('R5R2_TRANSFERS_GivenNoTransferPermission_WhenListed_ThenNewTransferIsDisabledWithTheReason', async () => {
    const o = await open('/parts/stock/transfers', {}, without('inventory.transfer'));
    const b = buttons(o.el, /^New transfer$/)[0];
    expect(b.disabled).toBe(true);
    expect(text(document.getElementById(b.getAttribute('aria-describedby')!))).toContain('inventory.transfer');
    o.http.match(() => true);
  });

  it('R5R2_TRANSFER_GivenAnInTransitTransferTheServerDoesNotOfferToReceive_WhenOpened_ThenReceiveIsDisabledWithTheReason', async () => {
    const o = await open('/parts/stock/transfers/t8');
    const b = buttons(o.el, /^Receive at destination$/)[0];
    expect(b, 'Receive at destination').toBeTruthy();
    expect(b.disabled).toBe(true);
    expect(text(document.getElementById(b.getAttribute('aria-describedby')!))).toBe('Needs transfer permission at the destination site');
    expect(buttons(o.el, /^Cancel transfer$/).length).toBe(1);
    o.http.match(() => true);
  });

  it('R5R2_TRANSFER_GivenReceiveOffered_WhenOpened_ThenReceiveIsEnabledAndOpensThePerLineDialog', async () => {
    const o = await open('/parts/stock/transfers/t8', { '/api/v1/inventory/transfers/t8': TRANSFER({ allowedActions: ['receive', 'cancel'], receiveBlockedReason: null }) });
    const b = buttons(o.el, /^Receive at destination$/)[0];
    expect(b.disabled).toBe(false);
    b.click();
    await pump(o, 2);
    const f = document.querySelector(`form[data-ww-form="${INVENTORY_FORMS.transferReceive}"]`) as HTMLFormElement;
    expect(f).toBeTruthy();
    expect((f.querySelector('#tr-rq-tl1') as HTMLInputElement).value).toBe('3');
    o.http.match(() => true);
  });

  it('R5R2_TRANSFER_GivenReceiveState_WhenTheCallerLacksTheTransferPermission_ThenDisabledWithTheFallbackReason', () => {
    const t = { state: 'in_transit', allowedActions: ['receive'], receiveBlockedReason: null };
    expect(receiveState(t, true, 'why')).toEqual({ show: true, enabled: true, why: null });
    expect(receiveState(t, false, 'Needs transfer permission at the destination site')).toEqual({ show: true, enabled: false, why: 'Needs transfer permission at the destination site' });
    expect(receiveState({ ...t, allowedActions: [], receiveBlockedReason: 'Needs transfer permission at both sites' }, true, 'x').why).toBe('Needs transfer permission at both sites');
    expect(receiveState({ ...t, state: 'draft' }, true, 'x').show).toBe(false);
  });

  it('R5R2_DETAIL_GivenAHazardousPartWithAnSds_WhenOpened_ThenTheBannerLinksTheSdsAndTheNewTabsShow', async () => {
    const o = await open('/parts/p1');
    expect(text(o.el)).toContain('Hazardous material: HYD-46');
    const sds = [...o.el.querySelectorAll('a')].find((a) => text(a) === 'Open safety data sheet') as HTMLAnchorElement;
    expect(sds.getAttribute('href')).toBe('/api/v1/parts/p1/attachments/att-2/content');
    buttons(o.el, /^Alternates and suitability$/)[0].click();
    await pump(o, 2);
    const approve = buttons(o.el, /^Approve$/)[0];
    expect(approve.disabled).toBe(true);
    expect(text(document.getElementById(approve.getAttribute('aria-describedby')!))).toBe('Another person must approve');
    for (const b of ['Add alternate', 'Remove', 'Set suitability', 'Clear']) expect(buttons(o.el, new RegExp(`^${b}$`)).length, b).toBeGreaterThan(0);
    expect(text(o.el)).toContain('Hydraulic press');
    buttons(o.el, /^Attachments$/)[0].click();
    await pump(o, 2);
    const rows = [...o.el.querySelectorAll('tbody tr')];
    expect(text(rows[0])).toContain('Current');
    expect(text(rows[1])).toContain('Superseded');
    expect(buttons(o.el, /^Upload attachment$/).length).toBe(1);
    o.http.match(() => true);
  });
});
