import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Component } from '@angular/core';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';
import { INVENTORY_FORMS } from './parts-models';
import { p16 } from './parts-r16-strings';

/**
 * Run 16 R1 frontend (INV-14, INV-14c; spec 4.9, 7): the costing method radios and the costing history on the stock settings card, the
 * approve button disabled for the drafter's own costing draft, the FIFO tag on ledger rows, and the part detail cost layers loaded lazily
 * (no GET /inventory/parts/{id}/cost-layers until the "Cost layers" disclosure opens). All copy is asserted through p16 (parts-r16-strings).
 * Harness copied from parts-r1.spec.ts (Run 5 R1b frontend, r1_design.md section 10). Every screen is reached through the ONE lazy parent 'parts' of app.routes.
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

const CUTOVERS = [
  { id: 'c2', method: 'average', previousMethod: 'fifo', effectiveAt: '2026-11-20T09:00:00Z', approvedBy: 'u-b', approvedByName: 'Blair Admin', draftId: 'd2', reason: 'Back to average after the audit' },
  { id: 'c1', method: 'fifo', previousMethod: 'average', effectiveAt: '2026-11-10T09:00:00Z', approvedBy: 'u-b', approvedByName: 'Blair Admin', draftId: 'd1', reason: 'Finance asked for FIFO' },
];
const R16: Record<string, unknown> = {
  '/api/v1/inventory/settings': { allowNegativeStock: false, costingMethod: 'average', costingSince: '2026-11-20T09:00:00Z', pendingDraft: null },
  '/api/v1/inventory/costing/cutovers': CUTOVERS,
};
const LAYERS = {
  partId: 'p1', method: 'fifo', valuationUnitCostUsd: 2.5, averageUnitCostUsd: 2.4, nextIssueUnitCostUsd: 2, uncoveredQty: 0,
  layers: [
    { id: 'l1', seq: 1, sourceKind: 'receive', sourceTransactionId: 't1', originalQty: 5, remainingQty: 3, unitCostUsd: 2, state: 'open', createdAt: '2026-11-11T08:00:00Z' },
    { id: 'l2', seq: 2, sourceKind: 'receive', sourceTransactionId: 't2', originalQty: 5, remainingQty: 5, unitCostUsd: 2.8, state: 'open', createdAt: '2026-11-12T08:00:00Z' },
  ],
  consumptions: [],
};
const settingsPanel = () => document.querySelector(`form[data-ww-form="${INVENTORY_FORMS.settings}"]`)!.closest('section')! as HTMLElement;
const layersCalls = (o: Opened) => o.http.match((r) => r.method === 'GET' && path(r) === '/api/v1/inventory/parts/p1/cost-layers');

describe('Run 16 R1 costing method and cost layers', () => {
  it('R16R1_SETTINGS_GivenAnAdministrator_WhenOpened_ThenTheTwoMethodRadiosTheNoteAndTheHistoryNewestFirstShow', async () => {
    const o = await open('/parts/stock/ledger', R16);
    const panel = settingsPanel();
    const radios = [...panel.querySelectorAll('input[type="radio"][name="costingMethod"]')] as HTMLInputElement[];
    expect(radios.map((r) => r.value)).toEqual(['average', 'fifo']);
    expect(radios.map((r) => text(r.closest('label')))).toEqual([p16.costing.average, p16.costing.fifo]);
    expect(radios[0].checked, 'the method in force is checked').toBe(true);
    expect(text(panel)).toContain(p16.costing.legend);
    expect(text(panel)).toContain(p16.costing.note);
    expect(text(panel)).toContain(p16.costing.history);
    const rows = [...panel.querySelectorAll('#stk-costing-history tbody tr')];
    expect(rows.length).toBe(2);
    expect(text(rows[0])).toContain('Back to average after the audit');
    expect(text(rows[0])).toContain('Blair Admin');
    expect(text(rows[1])).toContain('Finance asked for FIFO');
    expect(text(rows[1])).toContain(p16.costing.methods['fifo']);
    o.http.match(() => true);
  });

  it('R16R1_SETTINGS_GivenNoCutover_WhenOpened_ThenTheEmptyHistoryLineShows', async () => {
    const o = await open('/parts/stock/ledger', { ...R16, '/api/v1/inventory/costing/cutovers': [] });
    expect(text(settingsPanel())).toContain(p16.costing.historyEmpty);
    o.http.match(() => true);
  });

  it('R16R1_SETTINGS_GivenMyOwnCostingDraft_WhenOpened_ThenTheProposedMethodShowsAndApproveIsDisabled', async () => {
    const o = await open('/parts/stock/ledger', {
      ...R16,
      '/api/v1/inventory/settings': { allowNegativeStock: false, costingMethod: 'average', costingSince: null,
        pendingDraft: { draftId: 'd9', allowNegativeStock: false, costingMethod: 'fifo', draftedBy: 'u-me', draftedByName: 'Avery Admin', draftedAt: '2026-11-21T10:00:00Z', status: 'pending' } },
    });
    const panel = settingsPanel();
    expect(text(panel)).toContain(p16.costing.pending.replace('{method}', p16.costing.methods['fifo']));
    const approve = buttons(panel, /^Approve$/)[0];
    expect(approve.disabled).toBe(true);
    expect(text(panel)).toContain('Another administrator must approve this change');
    o.http.match(() => true);
  });

  it('R16R1_SETTINGS_GivenAnotherAdminsCostingDraft_WhenOpened_ThenApproveIsEnabled', async () => {
    const o = await open('/parts/stock/ledger', {
      ...R16,
      '/api/v1/inventory/settings': { allowNegativeStock: false, costingMethod: 'average', costingSince: null,
        pendingDraft: { draftId: 'd9', allowNegativeStock: false, costingMethod: 'fifo', draftedBy: 'u-other', draftedByName: 'Blair Admin', draftedAt: '2026-11-21T10:00:00Z', status: 'pending' } },
    });
    expect(buttons(settingsPanel(), /^Approve$/)[0].disabled).toBe(false);
    o.http.match(() => true);
  });

  it('R16R1_SETTINGS_GivenFifoChosen_WhenDrafted_ThenThePutCarriesCostingMethodAndReason', async () => {
    const o = await open('/parts/stock/ledger', R16);
    const panel = settingsPanel();
    const fifo = panel.querySelector('input[type="radio"][name="costingMethod"][value="fifo"]') as HTMLInputElement;
    fifo.checked = true;
    fifo.dispatchEvent(new Event('change', { bubbles: true }));
    set(field(panel, /^Reason\b/)!, 'Finance asked for FIFO');
    await settle(o);
    (panel.querySelector('form') as HTMLFormElement).dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    // Run 17 final review (FR-2, disclosed harness edit): the save first re-reads the settings (a fresh read), so the GETs are answered before the PUT is checked
    await settle(o);
    const put = o.http.match((r) => r.method === 'PUT' && path(r) === '/api/v1/inventory/settings');
    expect(put.length).toBe(1);
    expect(put[0].request.body).toEqual(expect.objectContaining({ allowNegativeStock: false, costingMethod: 'fifo', reason: 'Finance asked for FIFO' }));
    o.http.match(() => true);
  });

  it('R16R1_LEDGER_GivenAFifoRow_WhenListed_ThenTheFifoTagShowsOnlyOnIt', async () => {
    const o = await open('/parts/stock/ledger', {
      ...R16,
      '/api/v1/inventory/transactions': [{ ...LEDGER[0], id: 'tf', costingMethod: 'fifo', reversedById: null }, { ...LEDGER[0], id: 'ta', costingMethod: 'average', reversedById: null }],
    });
    const rows = [...o.el.querySelectorAll('tbody tr')].filter((r) => text(r).includes('SK-20'));
    expect(rows.length).toBe(2);
    expect(rows[0].querySelector('.stk-fifo-tag'), 'FIFO row').toBeTruthy();
    expect(text(rows[0].querySelector('.stk-fifo-tag'))).toBe(p16.costing.fifoTag);
    expect(rows[1].querySelector('.stk-fifo-tag'), 'average row').toBeNull();
    o.http.match(() => true);
  });

  it('R16R1_DETAIL_GivenAFifoPartAndACostViewer_WhenOpened_ThenCostingLineShowsAndLayersLoadOnlyWhenExpanded', async () => {
    const o = await open('/parts/p1', { '/api/v1/parts/p1': PART({ costingMethod: 'fifo', costingSince: '2026-11-10T09:00:00Z', nextIssueUnitCostUsd: 2, valuationUnitCostUsd: 2.5 }) });
    const block = o.el.querySelector('ww-prt-cost-layers') as HTMLElement;
    expect(block, 'the cost layers block for a cost viewer').toBeTruthy();
    expect(text(block)).toContain(p16.layers.fifoSince.replace('{at}', '2026-11-10'));
    expect(text(block)).toContain('2.00');
    expect(layersCalls(o).length, 'no layers request before the disclosure opens').toBe(0);
    const details = block.querySelector('details#prt-cost-layers') as HTMLDetailsElement;
    expect(text(details.querySelector('summary'))).toBe(p16.layers.show);
    expect(details.open).toBe(false);
    details.open = true;
    details.dispatchEvent(new Event('toggle'));
    await tick();
    const calls = layersCalls(o);
    expect(calls.length, 'exactly one layers request once opened').toBe(1);
    calls[0].flush(LAYERS);
    await settle(o);
    const rows = [...o.el.querySelectorAll('#prt-layers-table tbody tr')];
    expect(rows.length).toBe(2);
    expect(text(rows[0])).toContain(p16.layers.kinds['receive']);
    expect(text(rows[0])).toContain('2.00');
    expect(text(rows[1])).toContain('2.80');
    details.open = false;
    details.dispatchEvent(new Event('toggle'));
    details.open = true;
    details.dispatchEvent(new Event('toggle'));
    await tick();
    expect(layersCalls(o).length, 'reopening does not fetch again').toBe(0);
    o.http.match(() => true);
  });

  it('R16R1_DETAIL_GivenNoViewCosts_WhenOpened_ThenNoCostLayersBlock', async () => {
    const o = await open('/parts/p1', { '/api/v1/parts/p1': PART({ averageUnitCostUsd: undefined, lastReceiptUnitCostUsd: undefined }) }, without('work_orders.view_costs'));
    expect(o.el.querySelector('ww-prt-cost-layers')).toBeNull();
    expect(text(o.el)).not.toContain(p16.layers.show);
    expect(layersCalls(o).length).toBe(0);
    o.http.match(() => true);
  });
});
