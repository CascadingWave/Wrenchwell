import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { MAT_DIALOG_DATA, MatDialogRef } from '@angular/material/dialog';
import { Session } from '../../core/session';
import { ast } from '../../core/strings/assets';
import { AssetAddPage } from './asset-add';
import { AssetListPage, LAST_LOCATION_KEY } from './asset-list';
import { AssetActionDialog, statusDialog } from './dialogs';
import { AssetDetail, AssetLookups, localInZone, sourceLink, typesInWords, uuidv7, zonedToMs } from './models';

const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Pat Planner', email: 'planner@acme.test' }, organization: ORG, permissions, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 50; i++) {
    const found = http.match((r) => r.url === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 5; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

function type(el: HTMLElement, selector: string, value: string): void {
  const input = el.querySelector(selector) as HTMLInputElement;
  input.value = value;
  input.dispatchEvent(new Event('input'));
  input.dispatchEvent(new Event('change'));
}

function choose(el: HTMLElement, selector: string, value: string): void {
  const select = el.querySelector(selector) as HTMLSelectElement;
  select.value = value;
  select.dispatchEvent(new Event('change'));
}

function tick(el: HTMLElement, selector: string): void {
  const box = el.querySelector(selector) as HTMLInputElement;
  box.click();
}

const LOOKUPS: AssetLookups = {
  classes: [
    { id: 'c-pump', label: 'Pump', active: true, detail: 'PMP-<line>-<n>' },
    { id: 'c-old', label: 'Old class', active: false, detail: null },
  ],
  criticalityLevels: [{ id: 'k-b', label: 'B', active: true, detail: 'Production slows; a spare is available.' }],
  sites: [{ id: 's1', label: 'North Plant', active: true, detail: 'America/Chicago' }],
  locations: [
    { id: 'l-pump', path: 'North Plant / Pump room', siteId: 's1', open: true },
    { id: 'l-closed', path: 'North Plant / Closed bay', siteId: 's1', open: false },
  ],
  outOfServiceReasons: [{ id: 'r-leak', label: 'Seal leak', active: true, detail: 'seal_leak' }],
  retirementReasons: [{ id: 'r-repl', label: 'Replaced', active: true, detail: 'replaced' }],
  transferReasons: [{ id: 'r-line', label: 'Line reconfiguration', active: true, detail: 'line' }],
  packFlags: [{ code: 'lockout_required', name: 'Lockout required', meaning: 'Isolate before work.', packCode: 'safety' }],
  roles: [{ id: 'role-pln', label: 'Planner', active: true, detail: null }],
  canCreate: true, canEdit: true, canAdminister: false,
};

@Component({ selector: 'ww-stub', template: '<p>stub</p>' })
class Stub {}

function bed(): HttpTestingController {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      { path: 'assets', component: AssetListPage },
      { path: 'assets/new', component: AssetAddPage },
      { path: 'assets/:id', component: Stub },
    ])],
  });
  return TestBed.inject(HttpTestingController);
}

describe('asset helpers', () => {
  it('a client id is a version 7 UUID that starts with the time', () => {
    const id = uuidv7(Date.UTC(2026, 9, 31, 12, 0, 0));
    expect(id).toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/);
    expect(id.replace(/-/g, '').slice(0, 12)).toBe(Date.UTC(2026, 9, 31, 12, 0, 0).toString(16).padStart(12, '0'));
    expect(uuidv7()).not.toBe(uuidv7());
  });

  it('site-local wall time round-trips through the zone, on both sides of daylight saving', () => {
    expect(new Date(zonedToMs('2026-10-29T08:00', 'America/Chicago')).toISOString()).toBe('2026-10-29T13:00:00.000Z');
    expect(new Date(zonedToMs('2026-12-01T08:00', 'America/Chicago')).toISOString()).toBe('2026-12-01T14:00:00.000Z');
    expect(localInZone(Date.parse('2026-10-29T13:00:00Z'), 'America/Chicago')).toBe('2026-10-29T08:00');
  });

  it('sources not yet available are named in plain words, never implied empty', () => {
    expect(typesInWords(['work_order', 'inspection', 'certification'])).toBe('Work orders, inspections and certifications');
    expect(sourceLink({ detailRef: 'asset_transfer:t9', subjectId: 'a1' } as never)).toEqual({ link: ['/assets/transfers', 't9'] });
    expect(sourceLink({ detailRef: 'asset_status_event:e1', subjectId: 'a1' } as never)).toEqual({ link: ['/assets', 'a1'], fragment: 't-statushistory' });
  });
});

describe('scr-ast-asset-add: duplicate and naming warnings (AST-06)', () => {
  // AST-10 S2: picking criticality B shows its written consequence beside the level
  it('runs the check, shows each warning at its field, needs the acknowledgement, then creates with the acknowledged codes', async () => {
    const http = bed();
    signInAs(['assets.view', 'assets.create', 'assets.edit']);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/assets/new');
    (await request(http, '/api/v1/assets/lookups')).flush(LOOKUPS);
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    expect(el.querySelector('label[for="al"]')?.textContent).toContain('(required)');
    // retired classes and closed locations are not offered
    expect([...el.querySelectorAll('#ac option')].map((o) => o.textContent)).toEqual(['Choose a class', 'Pump']);
    expect([...el.querySelectorAll('#al option')].map((o) => o.textContent)).toEqual(['Choose a location', 'North Plant / Pump room']);

    type(el, '#an', 'Transfer pump 2');
    choose(el, '#ac', 'c-pump');
    choose(el, '#al', 'l-pump');
    type(el, '#at', 'P-200');
    type(el, '#asn', 'SN-88412');
    choose(el, '#acr', 'k-b');
    await settle(h);
    expect(el.querySelector('#an-h')?.textContent).toBe('Naming convention: PMP-<line>-<n>');
    expect(el.querySelector('#acr-h')?.textContent).toBe('Consequence of failure for B: Production slows; a spare is available.');

    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    const check = await request(http, '/api/v1/assets/check', 'POST');
    const checkBody = check.request.body as Record<string, unknown>;
    expect(checkBody['acknowledgedWarnings']).toEqual([]);
    expect(String(checkBody['id'])).toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-7/);
    check.flush({ warnings: [{ code: 'duplicate_serial', field: 'serialNumber', message: 'Serial SN-88412 is already on AST-000150 Coolant pump A.', relatedAssetId: 'a150', relatedShortCode: 'AST-000150' }] });
    await settle(h);
    expect(el.querySelector('#dup-h h2')?.textContent).toBe('Possible duplicate');
    expect(el.querySelector('#asn-w')?.textContent).toBe('Serial SN-88412 is already on AST-000150 Coolant pump A.');
    http.expectNone((r) => r.method === 'POST' && r.url === '/api/v1/assets');

    // saving again without the acknowledgement is refused at the checkbox
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    await settle(h);
    expect(el.querySelector('#aack-e')?.textContent).toBe(ast.add.acknowledgeRequired);
    http.expectNone((r) => r.method === 'POST');

    tick(el, '#aack');
    await settle(h);
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    const create = await request(http, '/api/v1/assets', 'POST');
    const body = create.request.body as Record<string, unknown>;
    expect(body['acknowledgedWarnings']).toEqual(['duplicate_serial']);
    expect(body['id']).toBe(checkBody['id']);
    expect(body).toMatchObject({ name: 'Transfer pump 2', classId: 'c-pump', locationId: 'l-pump', tag: 'P-200', serialNumber: 'SN-88412', criticalityLevelId: 'k-b', quickCreate: false, catchAll: false });
    create.flush({ id: body['id'], shortCode: 'K7Q2M9', replayed: false });
    await settle(h);
    expect(TestBed.inject(Session).me()).not.toBeNull();
  });

  it('refuses a save without a location at the field and sends nothing', async () => {
    const http = bed();
    signInAs(['assets.view', 'assets.create']);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/assets/new');
    (await request(http, '/api/v1/assets/lookups')).flush(LOOKUPS);
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    type(el, '#an', 'Transfer pump 2');
    choose(el, '#ac', 'c-pump');
    type(el, '#at', 'P-201');
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    await settle(h);
    expect(el.querySelector('#sum-h h2')?.textContent).toBe('Fix 1 fields before saving');
    expect(el.querySelector('#al-e')?.textContent).toBe('Location is required.');
    expect(el.querySelector('#al')?.getAttribute('aria-invalid')).toBe('true');
    http.expectNone((r) => r.method === 'POST');
  });

  it('a role without edit gets the quick-create form and sends quickCreate with no tag', async () => {
    const http = bed();
    signInAs(['assets.view', 'assets.create']);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/assets/new');
    (await request(http, '/api/v1/assets/lookups')).flush({ ...LOOKUPS, canEdit: false });
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    expect(el.textContent).toContain('Quick create');
    expect(el.querySelector('#at')).toBeNull();
    expect(el.querySelector('#aph-h')?.textContent).toBe(ast.add.photoNote);
    type(el, '#an', 'Unknown pump');
    choose(el, '#ac', 'c-pump');
    choose(el, '#al', 'l-pump');
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    (await request(http, '/api/v1/assets/check', 'POST')).flush({ warnings: [] });
    const create = await request(http, '/api/v1/assets', 'POST');
    expect(create.request.body).toMatchObject({ quickCreate: true, tag: null, name: 'Unknown pump', acknowledgedWarnings: [] });
    create.flush({ id: 'a1', shortCode: 'X1', replayed: false });
  });
});

const ASSET = {
  id: 'a1', shortCode: 'K7Q2M9', tag: 'P-200', name: 'Transfer pump 2', siteTimeZone: 'America/Chicago', status: 'in_service', rowVersion: 7, children: [],
} as unknown as AssetDetail;

function dialogBed(data = statusDialog(ASSET, LOOKUPS)) {
  const close = vi.fn();
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), { provide: MAT_DIALOG_DATA, useValue: data }, { provide: MatDialogRef, useValue: { close } }],
  });
  const f = TestBed.createComponent(AssetActionDialog);
  f.detectChanges();
  return { f, el: f.nativeElement as HTMLElement, close, http: TestBed.inject(HttpTestingController) };
}

describe('change status dialog (AST-15)', () => {
  it('blocks out of service without a reason, requires a back-date reason for a past time, then sends the change', async () => {
    const { f, el, close, http } = dialogBed();
    expect(el.querySelector('h2')?.textContent).toBe('Change status of P-200 Transfer pump 2');
    // the current status is not offered
    // Run 9 R5 (disclosed amendment, register K691): PEN-38 adds Mothballed
    expect([...el.querySelectorAll('#dlg-status option')].map((o) => o.textContent)).toEqual(['Choose a status', 'Out of service', 'Standby', 'Mothballed']);
    expect(el.querySelector('#dlg-reasonValueId')).toBeNull();
    choose(el, '#dlg-status', 'out_of_service');
    await settle(f);
    expect(el.querySelector('label[for="dlg-reasonValueId"]')?.textContent).toContain('(required)');

    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    await settle(f);
    expect(el.querySelector('#dlg-reasonValueId-e')?.textContent).toBe('Choose a reason: out of service needs one.');
    http.expectNone((r) => r.method === 'POST');

    choose(el, '#dlg-reasonValueId', 'r-leak');
    expect(el.querySelector('label[for="dlg-backdateReason"]')?.textContent).toContain('(optional)');
    const past = localInZone(Date.now() - 3 * 3600_000, 'America/Chicago');
    type(el, '#dlg-effectiveAt', past);
    await settle(f);
    expect(el.querySelector('label[for="dlg-backdateReason"]')?.textContent).toContain('(required)');
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    await settle(f);
    expect(el.querySelector('#dlg-reasonValueId-e')).toBeNull();
    expect(el.querySelector('#dlg-backdateReason-e')?.textContent).toBe('Give a reason for back-dating the effective time.');
    http.expectNone((r) => r.method === 'POST');

    type(el, '#dlg-backdateReason', 'Logged late from the night shift');
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    const req = await request(http, '/api/v1/assets/a1/status', 'POST');
    expect(req.request.body).toEqual({
      status: 'out_of_service', reasonValueId: 'r-leak', reasonText: null, effectiveAt: new Date(zonedToMs(past, 'America/Chicago')).toISOString(),
      backdateReason: 'Logged late from the night shift', rowVersion: 7,
    });
    req.flush({ ...ASSET, status: 'out_of_service' });
    await settle(f);
    expect(close).toHaveBeenCalledWith(expect.objectContaining({ status: 'out_of_service' }));
  });

  it('left at its prefilled time, the effective time is sent as now (null) with no back-date reason', async () => {
    const { el, http } = dialogBed();
    choose(el, '#dlg-status', 'standby');
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    const req = await request(http, '/api/v1/assets/a1/status', 'POST');
    expect(req.request.body).toMatchObject({ status: 'standby', reasonValueId: null, effectiveAt: null, backdateReason: null, rowVersion: 7 });
  });

  it('a 422 from the server is shown at its field', async () => {
    const { f, el, http, close } = dialogBed();
    choose(el, '#dlg-status', 'standby');
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    (await request(http, '/api/v1/assets/a1/status', 'POST')).flush(
      { type: 't', title: 'Validation failed', status: 422, detail: 'x', errors: { status: ['The asset already has this status.'] } }, { status: 422, statusText: 'Unprocessable' });
    await settle(f);
    expect(el.querySelector('#dlg-status-e')?.textContent).toBe('The asset already has this status.');
    expect(close).not.toHaveBeenCalled();
  });
});

const ITEM = {
  id: 'a1', shortCode: 'K7Q2M9', tag: 'P-200', name: 'Transfer pump 2', classId: 'c-pump', className: 'Pump', locationId: 'l-pump', locationPath: 'North Plant / Pump room',
  status: 'in_service', criticalityLabel: 'B', safetyCritical: true, needsCompletion: false, isCatchAll: false, packFlags: ['lockout_required'], matchedOldTag: 'P-2',
};

async function openBrowser(http: HttpTestingController, lookups: AssetLookups = LOOKUPS): Promise<{ el: HTMLElement; h: RouterTestingHarness }> {
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl('/assets');
  (await request(http, '/api/v1/assets/lookups')).flush(lookups);
  (await request(http, '/api/v1/assets/browse/locations')).flush([
    { id: 'n-site', parentId: null, name: 'North Plant', shortCode: 'NP', isSite: true, status: 'active', hasChildren: true, assetCount: 3 },
  ]);
  const first = await request(http, '/api/v1/assets');
  expect(first.request.params.keys().sort()).toEqual(['page', 'pageSize']);
  first.flush({ items: [ITEM], total: 1, pageNumber: 1, pageSize: 25, anyAssets: true });
  await nav;
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h };
}

describe('scr-ast-asset-list: browser filters (AST-04)', () => {
  beforeEach(() => localStorage.removeItem(LAST_LOCATION_KEY));

  // R5b: scanning and label printing arrived (AST-04 S5, AST-24), so Scan label is now a link to the scan screen and
  // Print labels shows only with labels.view (this R4 assertion said both were disabled for a later release)
  // AST-04 S2: a result row shows current tag with the old tag, name, location and status
  it('shows tag, old tag, status as text and flags; Scan label opens the scan screen', async () => {
    const http = bed();
    signInAs(['assets.view', 'assets.create']);
    const { el } = await openBrowser(http);
    const cells = [...el.querySelectorAll('tbody td')].map((c) => c.textContent?.replace(/\s+/g, ' ').trim());
    expect(cells[0]).toBe('P-200 old tag P-2');
    expect(cells.slice(1, 6)).toEqual(['Transfer pump 2', 'Pump', 'North Plant / Pump room', 'In service', 'B']);
    expect([...el.querySelectorAll('tbody td:nth-child(7) .ww-chip')].map((c) => c.textContent)).toEqual(['Safety-critical', 'Lockout required']);
    const scan = [...el.querySelectorAll('a')].find((b) => b.textContent?.trim() === 'Scan label') as HTMLAnchorElement;
    expect(scan.getAttribute('href')).toBe('/assets/scan');
    expect([...el.querySelectorAll('a')].some((b) => b.textContent?.trim() === ast.list.print)).toBe(false); // no labels.view
    expect(el.querySelector('.ww-tree')?.textContent).toContain('North Plant (3)');
    expect(el.querySelector('.ww-pagehead a')?.textContent).toBe('Add asset');
  });

  it('sends each filter as a query parameter, shows no-results with chips, and Clear all filters returns to the empty state', async () => {
    const http = bed();
    signInAs(['assets.view']);
    const { el, h } = await openBrowser(http, { ...LOOKUPS, canCreate: false, canEdit: false });
    expect(el.querySelector('.ww-pagehead .ww-chip')?.textContent).toBe('Read only for this role');
    type(el, '#aq', 'pump');
    choose(el, '#aloc', 'l-pump');
    choose(el, '#acls', 'c-pump');
    choose(el, '#ast', 'out_of_service');
    choose(el, '#acr', 'k-b');
    choose(el, '#asc', 'yes');
    choose(el, '#asi', 's1');
    choose(el, '#apf', 'lockout_required');
    tick(el, '#aret');
    await settle(h);
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    const req = await request(http, '/api/v1/assets');
    const p = req.request.params;
    expect({
      search: p.get('search'), locationId: p.get('locationId'), includeBelow: p.get('includeBelow'), classId: p.get('classId'), status: p.get('status'),
      criticalityLevelId: p.get('criticalityLevelId'), safetyCritical: p.get('safetyCritical'), siteId: p.get('siteId'), packFlag: p.get('packFlag'),
      showRetired: p.get('showRetired'), page: p.get('page'), pageSize: p.get('pageSize'),
    }).toEqual({
      search: 'pump', locationId: 'l-pump', includeBelow: 'true', classId: 'c-pump', status: 'out_of_service', criticalityLevelId: 'k-b', safetyCritical: 'true',
      siteId: 's1', packFlag: 'lockout_required', showRetired: 'true', page: '1', pageSize: '25',
    });
    req.flush({ items: [], total: 0, pageNumber: 1, pageSize: 25, anyAssets: true });
    await settle(h);
    expect(el.querySelector('.ww-empty h2')?.textContent).toBe('No assets match these filters');
    const chips = [...el.querySelectorAll('.ww-fchip')].map((c) => c.firstChild?.textContent?.trim()); // UX1 rule 9.6: shared filter chips
    expect(chips).toEqual([
      'Search: pump', 'Location: North Plant / Pump room', 'Class: Pump', 'Status: Out of service', 'Criticality: B', 'Safety-critical: Yes', 'Site: North Plant',
      'Pack flag: Lockout required', 'Showing retired',
    ]);
    // the read-only role is told so: Add asset is shown disabled with the reason beside it (UX1 rule 9.4)
    const add = [...el.querySelectorAll('.ww-pagehead button')].find((b) => b.textContent?.trim() === 'Add asset') as HTMLButtonElement;
    expect(add.disabled).toBe(true);
    expect(el.querySelector('.ww-mainaction-why')?.textContent).toBe(ast.list.readOnlyWhy);
    expect([...el.querySelectorAll('a')].some((x) => x.textContent?.trim() === 'Add asset')).toBe(false);

    [...el.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Clear all filters')!.click();
    const cleared = await request(http, '/api/v1/assets');
    expect(cleared.request.params.keys().sort()).toEqual(['page', 'pageSize']);
    cleared.flush({ items: [], total: 0, pageNumber: 1, pageSize: 25, anyAssets: false });
    await settle(h);
    expect(el.querySelector('.ww-empty h2')?.textContent).toBe('No assets yet');
    expect(el.querySelectorAll('.ww-fchip').length).toBe(0);
  });

  it('a short search is not sent until Enter; one chip clears only its filter', async () => {
    const http = bed();
    signInAs(['assets.view']);
    const { el, h } = await openBrowser(http);
    type(el, '#aq', 'p2');
    choose(el, '#acls', 'c-pump');
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    const req = await request(http, '/api/v1/assets');
    expect(req.request.params.get('search')).toBe('p2');
    req.flush({ items: [ITEM], total: 1, pageNumber: 1, pageSize: 25, anyAssets: true });
    await settle(h);
    const clearClass = [...el.querySelectorAll('.ww-fchip button')].find((b) => b.getAttribute('aria-label') === 'Remove filter Class: Pump') as HTMLButtonElement;
    clearClass.click();
    const next = await request(http, '/api/v1/assets');
    expect(next.request.params.get('classId')).toBeNull();
    expect(next.request.params.get('search')).toBe('p2');
  });

  it('remembers the last used location and expands it on the next visit', async () => {
    const http = bed();
    signInAs(['assets.view']);
    localStorage.setItem(LAST_LOCATION_KEY, JSON.stringify(['n-site', 'n-line1']));
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/assets');
    (await request(http, '/api/v1/assets/lookups')).flush(LOOKUPS);
    const roots = await request(http, '/api/v1/assets/browse/locations');
    expect(roots.request.params.get('parentId')).toBeNull();
    roots.flush([{ id: 'n-site', parentId: null, name: 'North Plant', shortCode: 'NP', isSite: true, status: 'active', hasChildren: true, assetCount: 3 }]);
    (await request(http, '/api/v1/assets')).flush({ items: [], total: 0, pageNumber: 1, pageSize: 25, anyAssets: false });
    const kids = await request(http, '/api/v1/assets/browse/locations');
    expect(kids.request.params.get('parentId')).toBe('n-site');
    kids.flush([{ id: 'n-line1', parentId: 'n-site', name: 'Line 1', shortCode: null, isSite: false, status: 'active', hasChildren: false, assetCount: 2 }]);
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    expect(el.querySelector('.ww-tree')?.textContent?.replace(/\s+/g, ' ')).toContain('Line 1 (2) (last used)');
  });
});
