import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { loc } from '../../core/strings/locations';
import { LocationAddPage, LocationDetailPage, LocationListPage } from './locations';
import { ClassFormPage, ClassListPage } from './classes';
import {
  ClassDetail, LocationDetail, LocationType, TreeLevel, allowedUnder, balanced, classBody, depthText, parseRate, typesFor, validateClass, validateLocation,
} from './models';
import { emptyClass } from './classes';

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' }, organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

async function request(http: HttpTestingController, url: string, method = 'GET', param?: [string, string]): Promise<TestRequest> {
  for (let i = 0; i < 50; i++) {
    const found = http.match((r) => r.url === url && r.method === method && (!param || r.params.get(param[0]) === param[1]));
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function settle(h: RouterTestingHarness): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

function type(el: HTMLElement, selector: string, value: string): void {
  const input = el.querySelector(selector) as HTMLInputElement | HTMLSelectElement;
  input.value = value;
  input.dispatchEvent(new Event('input'));
  input.dispatchEvent(new Event('change'));
}

@Component({ template: '' })
class StubPage {}

function bed(): HttpTestingController {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      { path: 'locations', component: LocationListPage },
      { path: 'locations/new', component: LocationAddPage },
      { path: 'locations/:id', component: LocationDetailPage },
      { path: 'assets/classes', component: ClassListPage },
      { path: 'assets/classes/new', component: ClassFormPage },
      { path: 'assets/classes/:id', component: ClassFormPage },
      { path: 'admin/sites/new', component: StubPage },
    ])],
  });
  return TestBed.inject(HttpTestingController);
}

const GUIDE = { warnAboveLevels: 8, citation: 'Wrenchwell platform default', exceeded: false };
const TYPES: LocationType[] = [
  { id: 't-site', name: 'Site', levelGuidance: null, isRootType: true, active: true, allowedParentTypeIds: [], nodeCount: 2, rowVersion: 1 },
  { id: 't-bld', name: 'Building', levelGuidance: null, isRootType: false, active: true, allowedParentTypeIds: ['t-site'], nodeCount: 1, rowVersion: 1 },
  { id: 't-flr', name: 'Floor', levelGuidance: null, isRootType: false, active: true, allowedParentTypeIds: ['t-bld'], nodeCount: 1, rowVersion: 1 },
  { id: 't-zone', name: 'Zone', levelGuidance: null, isRootType: false, active: true, allowedParentTypeIds: [], nodeCount: 0, rowVersion: 1 },
  { id: 't-old', name: 'Shed', levelGuidance: null, isRootType: false, active: false, allowedParentTypeIds: [], nodeCount: 3, rowVersion: 2 },
];
const ROOTS: TreeLevel = {
  items: [
    { id: 'n-ng', name: 'Northgate Plant', shortCode: 'NG1', nodeTypeId: 't-site', nodeTypeName: 'Site', parentId: null, isRoot: true, status: 'active', level: 1, childCount: 1 },
    { id: 'n-rd', name: 'Riverside Depot', shortCode: 'RD2', nodeTypeId: 't-site', nodeTypeName: 'Site', parentId: null, isRoot: true, status: 'active', level: 1, childCount: 0 },
  ],
  treeLevels: 4, guidance: GUIDE,
};

describe('location rules', () => {
  const ok = { name: 'Pump room', nodeTypeId: 't-zone', parentId: 'n-ng', shortCode: 'PR', description: '', externalKey: '' };

  it('requires name, node type, parent and short code at their fields; limits lengths', () => {
    expect(validateLocation(ok)).toEqual({});
    expect(validateLocation({ ...ok, name: ' ', nodeTypeId: '', parentId: '', shortCode: '' })).toEqual({
      name: loc.add.nameRequired, nodeTypeId: loc.add.typeRequired, parentId: loc.add.parentRequired, shortCode: loc.add.codeRequired,
    });
    expect(validateLocation({ ...ok, parentId: '' }, false)).toEqual({});
    expect(validateLocation({ ...ok, shortCode: 'C'.repeat(41), name: 'n'.repeat(201) })).toEqual({ name: 'Use 200 characters or fewer.', shortCode: 'Use 40 characters or fewer.' });
  });

  it('offers only active, non-site types allowed under the chosen parent (no allowed parents = any parent)', () => {
    expect(allowedUnder(TYPES[1], 't-site')).toBe(true);
    expect(allowedUnder(TYPES[2], 't-site')).toBe(false);
    expect(typesFor(TYPES, 't-site').map((t) => t.name)).toEqual(['Building', 'Zone']);
    expect(typesFor(TYPES, 't-bld').map((t) => t.name)).toEqual(['Floor', 'Zone']);
    expect(typesFor(TYPES, null).map((t) => t.name)).toEqual(['Building', 'Floor', 'Zone']);
  });

  it('states the depth guidance from rule data, and nothing when no rule value exists', () => {
    expect(depthText(4, GUIDE)).toBe('A soft warning appears above about 8 levels. This tree is 4 levels deep.');
    expect(depthText(9, { ...GUIDE, exceeded: true })).toContain('9 levels deep, more than the 8 levels');
    expect(depthText(9, { warnAboveLevels: null, citation: null, exceeded: false })).toBeNull();
  });
});

describe('asset class rules', () => {
  it('parses the downtime rate: blank, number, negative, too many decimals, not a number (AST-29 AC3)', () => {
    expect(parseRate('')).toEqual({ rate: null, error: null });
    expect(parseRate(' 120.00 ')).toEqual({ rate: 120, error: null });
    expect(parseRate('-5').error).toBe(loc.form.rateNegative);
    expect(parseRate('1.234').error).toBe(loc.form.rateDecimals);
    expect(parseRate('lots').error).toBe(loc.form.rateNumber);
  });

  it('validates the class draft: name required, braces balanced, rate at the field', () => {
    expect(validateClass({ ...emptyClass(), name: 'Pumps', namingConvention: 'PMP-{site}-{nnn}', rate: '120' })).toEqual({});
    expect(validateClass({ ...emptyClass(), name: '', namingConvention: 'PMP-{site', rate: '-1' })).toEqual({
      name: loc.form.nameRequired, namingConvention: loc.form.namingBraces, downtimeRatePerHour: loc.form.rateNegative,
    });
    expect(balanced('A-{b}-{c}')).toBe(true);
    expect(balanced('A-{b{c}}')).toBe(false);
    expect(balanced('A-}b{')).toBe(false);
  });

  it('builds the save body: blanks become null, the rate a number, defaults trimmed', () => {
    const body = classBody({ ...emptyClass(), name: ' Pumps ', rate: '120.50', fields: [{ customFieldDefinitionId: 'f1', label: 'Maker', dataKind: 'text', choices: null, defaultValue: ' Acme ', required: true }] }, 3, null);
    expect(body).toEqual({
      name: 'Pumps', parentClassId: null, description: null, namingConvention: null, defaultCriticalityLevelId: null, downtimeRatePerHour: 120.5,
      defaultFields: [{ customFieldDefinitionId: 'f1', defaultValue: 'Acme', required: true }], rowVersion: 3, note: null,
    });
  });
});

describe('scr-ast-location-list: the tree view', () => {
  async function openList(http: HttpTestingController, roots: TreeLevel = ROOTS): Promise<{ el: HTMLElement; h: RouterTestingHarness }> {
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/locations');
    (await request(http, '/api/v1/location-types')).flush(TYPES);
    (await request(http, '/api/v1/locations/tree')).flush(roots);
    await nav;
    await settle(h);
    return { el: h.routeNativeElement as HTMLElement, h };
  }

  it('shows sites as the first level with type, code and status; a node with children expands on demand and collapses again', async () => {
    const http = bed();
    signInAs(['locations.view', 'locations.create']);
    const { el, h } = await openList(http);
    const tree = el.querySelector('ul.ww-tree')!;
    expect(tree.getAttribute('aria-label')).toBe('Location tree');
    const first = tree.querySelector('[data-node="n-ng"]')!;
    expect(first.querySelector('a.ww-rec')?.textContent).toBe('Northgate Plant (NG1)');
    expect(first.querySelector('a.ww-rec')?.getAttribute('href')).toBe('/locations/n-ng');
    expect(first.textContent).toContain('Site');
    expect(first.querySelector('.ww-chip')?.textContent).toBe('Open');
    expect(tree.querySelector('[data-node="n-rd"] button.ww-twisty')).toBeNull(); // no children: no twisty
    const twisty = first.querySelector('button.ww-twisty') as HTMLButtonElement;
    expect(twisty.getAttribute('aria-expanded')).toBe('false');
    expect(twisty.getAttribute('aria-label')).toBe('Expand Northgate Plant (NG1)');

    twisty.click();
    const req = await request(http, '/api/v1/locations/tree', 'GET', ['parentId', 'n-ng']);
    expect(req.request.params.get('includeClosed')).toBe('false');
    req.flush({ items: [{ id: 'n-a', name: 'Building A', shortCode: 'BLDA', nodeTypeId: 't-bld', nodeTypeName: 'Building', parentId: 'n-ng', isRoot: false, status: 'closed', level: 2, childCount: 0 }], treeLevels: 4, guidance: GUIDE });
    await settle(h);
    expect(twisty.getAttribute('aria-expanded')).toBe('true');
    expect(twisty.getAttribute('aria-label')).toBe('Collapse Northgate Plant (NG1)');
    const child = tree.querySelector('[data-node="n-a"]')!;
    expect(child.querySelector('a.ww-rec')?.textContent).toBe('Building A');
    expect(child.querySelector('.ww-mono')?.textContent).toBe('BLDA');
    expect(child.querySelector('.ww-chip')?.textContent).toBe('Closed');

    twisty.click();
    await settle(h);
    expect(tree.querySelector('[data-node="n-a"]')).toBeNull();
    twisty.click(); // re-open: children are cached, no second request
    await settle(h);
    http.expectNone((r) => r.url === '/api/v1/locations/tree' && r.params.get('parentId') === 'n-ng');
    expect(tree.querySelector('[data-node="n-a"]')).not.toBeNull();
    expect(el.querySelector('[data-testid="depth-notice"]')?.textContent).toContain('This tree is 4 levels deep.');
  });

  it('searches with the full path of each hit, and shows the empty state when only sites exist', async () => {
    const http = bed();
    signInAs(['locations.view']);
    const { el, h } = await openList(http, { ...ROOTS, treeLevels: 1 });
    expect(el.querySelector('.ww-empty h2')?.textContent).toBe('No locations yet');
    expect([...el.querySelectorAll('a')].some((a) => a.textContent === 'Add location')).toBe(false); // read-only role
    type(el, '#lq', 'pump');
    el.querySelector('form.ww-filters')!.dispatchEvent(new Event('submit'));
    (await request(http, '/api/v1/locations/tree')).flush({ ...ROOTS, treeLevels: 4 });
    const s = await request(http, '/api/v1/locations');
    expect(s.request.params.get('q')).toBe('pump');
    s.flush({ items: [{ id: 'n-p', name: 'Pump room', shortCode: 'PR', nodeTypeId: 't-zone', nodeTypeName: 'Room', path: 'Northgate Plant / Building A / Line 1 / Pump room', status: 'active', level: 4 }], total: 1, pageNumber: 1, pageSize: 25 });
    await settle(h);
    const row = el.querySelector('table.ww-table tbody tr')!;
    expect(row.textContent).toContain('Northgate Plant / Building A / Line 1 / Pump room');
    expect(el.querySelector('.ww-fchip')?.textContent).toContain('Search: pump'); // UX1 rule 9.6: shared filter chips
  });
});

describe('scr-ast-location-add and detail', () => {
  it('choosing Site sends the user to Add site; types follow the chosen parent', async () => {
    const http = bed();
    signInAs(['locations.view', 'locations.create']);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/locations/new');
    (await request(http, '/api/v1/location-types')).flush(TYPES);
    (await request(http, '/api/v1/locations')).flush({ items: [{ id: 'n-ng', name: 'Northgate Plant', shortCode: 'NG1', nodeTypeId: 't-site', nodeTypeName: 'Site', path: 'Northgate Plant', status: 'active', level: 1 }], total: 1, pageNumber: 1, pageSize: 100 });
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    expect(el.querySelector('label[for="lc"]')?.textContent).toContain('(required)');
    type(el, '#lp', 'n-ng');
    await settle(h);
    const options = [...el.querySelectorAll('#lt option')].map((o) => o.textContent);
    expect(options).toEqual(['Choose a node type', 'Building', 'Zone', 'Site (use Add site instead)']);
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    await settle(h);
    expect(el.querySelector('#ln-e')?.textContent).toBe(loc.add.nameRequired);
    http.expectNone((r) => r.method === 'POST');
    type(el, '#lt', '__site');
    await settle(h);
    expect(TestBed.inject(Router).url).toBe('/admin/sites/new');
  });

  const NODE: LocationDetail = {
    id: 'n-pr', name: 'Pump room', shortCode: 'PR', nodeTypeId: 't-zone', nodeTypeName: 'Zone', parentId: 'n-l1', parentPath: 'Northgate Plant / Building A / Line 1', isRoot: false,
    description: 'Transfer and coolant pumps.', externalKey: 'LOC-0042', status: 'closed', rowVersion: 7, siteId: 'n-ng', siteName: 'Northgate Plant', siteShortCode: 'NG1',
    siteTimeZone: 'America/Chicago', level: 4,
    path: [
      { id: 'n-ng', name: 'Northgate Plant', shortCode: 'NG1', nodeTypeId: 't-site', nodeTypeName: 'Site', status: 'active', level: 1 },
      { id: 'n-a', name: 'Building A', shortCode: 'BLDA', nodeTypeId: 't-bld', nodeTypeName: 'Building', status: 'active', level: 2 },
      { id: 'n-l1', name: 'Line 1', shortCode: 'L1', nodeTypeId: 't-zone', nodeTypeName: 'Zone', status: 'active', level: 3 },
      { id: 'n-pr', name: 'Pump room', shortCode: 'PR', nodeTypeId: 't-zone', nodeTypeName: 'Zone', status: 'closed', level: 4 },
    ],
    closedAncestorName: null, guidance: GUIDE, children: [], assetCount: 0, assets: [], moves: [], updatedAt: '2026-09-30T15:00:00Z', updatedByName: 'Ada Admin',
  };

  it('a closed location is locked: banner with who and when, disabled fields, Move disabled, Reopen offered', async () => {
    const http = bed();
    signInAs(['locations.view', 'locations.edit', 'locations.close', 'locations.create']);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/locations/n-pr');
    (await request(http, '/api/v1/locations/n-pr')).flush(NODE);
    (await request(http, '/api/v1/location-types')).flush(TYPES);
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    expect(el.querySelector('h1')?.textContent).toBe('Pump room');
    expect(el.querySelector('.ww-sub')?.textContent).toBe('Zone under Northgate Plant / Building A / Line 1.');
    const banner = el.querySelector('.ww-banner--locked')!;
    expect(banner.textContent).toContain('This location is closed and read only');
    expect(banner.textContent).toContain('Closed on 2026-09-30 10:00 CDT by Ada Admin.');
    expect((el.querySelector('#ln') as HTMLInputElement).disabled).toBe(true);
    const buttons = [...el.querySelectorAll('button')];
    expect((buttons.find((b) => b.textContent === 'Move location') as HTMLButtonElement).disabled).toBe(true);
    expect(buttons.filter((b) => b.textContent === 'Reopen location').length).toBeGreaterThan(0);
    expect(el.querySelector('.ww-mainaction-why')?.textContent).toBe('Locked: closed location is read only.'); // UX1 rule 9.4: Save in the page head, disabled with the reason
    expect([...el.querySelectorAll('nav.ww-tabs a')].map((a) => a.textContent)).toEqual(['Overview', 'Children', 'Assets here', 'Move history', 'History']);
  });
});

describe('scr-ast-class-list and scr-ast-class-form', () => {
  const SCALE = {
    id: 'sc', name: 'Criticality', levels: [
      { id: 'l-a', label: 'A', rank: 1, consequenceText: 'Production stops; no workaround.', active: true, assetCount: 0, classCount: 0, rowVersion: 1 },
      { id: 'l-b', label: 'B', rank: 2, consequenceText: 'Production slows; a spare is available.', active: true, assetCount: 0, classCount: 0, rowVersion: 1 },
      { id: 'l-c', label: 'C', rank: 3, consequenceText: 'Little effect.', active: false, assetCount: 2, classCount: 0, rowVersion: 2 },
    ],
  };
  const FIELDS = [{ id: 'f-maker', assetClassId: null, label: 'Manufacturer', dataKind: 'text', choices: null, active: true }, { id: 'f-seal', assetClassId: null, label: 'Seal type', dataKind: 'choice', choices: ['Mechanical', 'Packing'], active: true }];

  async function openForm(http: HttpTestingController, url: string, detail?: ClassDetail): Promise<{ el: HTMLElement; h: RouterTestingHarness }> {
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl(url);
    (await request(http, '/api/v1/criticality')).flush(SCALE);
    (await request(http, '/api/v1/asset-classes/selectable')).flush([{ id: 'c-rot', name: 'Rotating equipment' }]);
    (await request(http, '/api/v1/asset-classes/field-options')).flush(FIELDS);
    (await request(http, '/api/v1/asset-classes/naming-placeholders')).flush({ placeholders: ['{site}', '{location}', '{nn}', '{building}'] });
    if (detail) (await request(http, `/api/v1/asset-classes/${detail.id}`)).flush(detail);
    await nav;
    await settle(h);
    return { el: h.routeNativeElement as HTMLElement, h };
  }

  it('the library ships empty: the empty state offers Add class and Import classes', async () => {
    const http = bed();
    signInAs(['asset_classes.view', 'asset_classes.create', 'asset_classes.administer']);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/assets/classes');
    (await request(http, '/api/v1/asset-classes')).flush({ items: [], total: 0, pageNumber: 1, pageSize: 25 });
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    expect(el.querySelector('.ww-empty h2')?.textContent).toBe('No asset classes yet');
    expect([...el.querySelectorAll('.ww-empty a')].map((a) => a.textContent)).toEqual(['Add class', 'Import classes']);
  });

  it('add class: the consequence shows beside the chosen level; a negative rate is refused at the field; a valid form posts defaults and the rate', async () => {
    const http = bed();
    signInAs(['asset_classes.view', 'asset_classes.create', 'asset_classes.edit']);
    const { el, h } = await openForm(http, '/assets/classes/new');
    expect(el.querySelector('h1')?.textContent).toBe('Add asset class');
    expect(el.querySelector('label[for="cr"]')?.textContent).toContain('Downtime cost rate per hour');
    expect(el.querySelector('#cr-h')?.textContent).toContain("Labelled as the customer's figure");
    expect(el.querySelector('#cnc-p')?.textContent).toContain('{building}');
    expect([...el.querySelectorAll('#ccl option')].map((o) => o.textContent)).toEqual(['None', 'A', 'B']); // inactive C is not offered anew
    expect(el.textContent).toContain('Provided with preventive maintenance');
    type(el, '#cn', 'Pumps');
    type(el, '#ccl', 'l-b');
    await settle(h);
    expect(el.querySelector('[data-testid="consequence"]')?.textContent).toBe('B: Production slows; a spare is available.');
    type(el, '#cr', '-5');
    (el.querySelector('#class-form') as HTMLFormElement).dispatchEvent(new Event('submit'));
    await settle(h);
    expect(el.querySelector('#cr-e')?.textContent).toBe(loc.form.rateNegative);
    http.expectNone((r) => r.method === 'POST');

    type(el, '#cr', '120.00');
    type(el, '#cadd', 'f-seal');
    [...el.querySelectorAll('button')].find((b) => b.textContent === 'Add default field')!.click();
    await settle(h);
    type(el, '#dv0', 'Packing');
    (el.querySelector('#dr0') as HTMLInputElement).click();
    await settle(h);
    (el.querySelector('#class-form') as HTMLFormElement).dispatchEvent(new Event('submit'));
    const post = await request(http, '/api/v1/asset-classes', 'POST');
    expect(post.request.body).toMatchObject({
      name: 'Pumps', defaultCriticalityLevelId: 'l-b', downtimeRatePerHour: 120, defaultFields: [{ customFieldDefinitionId: 'f-seal', defaultValue: 'Packing', required: true }],
    });
  });

  it('a retired class is locked: banner, disabled fields, Save disabled with the reason, Retire disabled', async () => {
    const http = bed();
    signInAs(['asset_classes.view', 'asset_classes.edit', 'asset_classes.administer']);
    const detail: ClassDetail = {
      id: 'c-fork', name: 'Forklift (legacy)', description: null, parentClassId: null, parentClassName: null, namingConvention: null, defaultCriticalityLevelId: 'l-c',
      defaultCriticalityLabel: 'C', defaultCriticalityConsequence: 'Little effect.', currentRate: null, rateHistory: [], defaultFields: [], status: 'retired', assetCount: 2,
      rowVersion: 5, updatedAt: '2026-07-01T14:00:00Z', updatedByName: 'Ada Admin', retiredAt: '2026-07-01T14:00:00Z', retiredByName: 'Ada Admin',
    };
    const { el } = await openForm(http, '/assets/classes/c-fork', detail);
    expect(el.querySelector('.ww-banner--locked')?.textContent).toContain('The class stays on the 2 assets that use it and cannot be chosen for new ones.');
    expect((el.querySelector('#cn') as HTMLInputElement).disabled).toBe(true);
    expect([...el.querySelectorAll('#ccl option')].map((o) => o.textContent)).toContain('C (inactive)');
    const buttons = [...el.querySelectorAll('button')];
    // UX1 rule 9.4: the main action stays in the page head, disabled with the reason beside it
    expect((buttons.find((b) => b.textContent === 'Save class') as HTMLButtonElement).disabled).toBe(true);
    expect(el.querySelector('.ww-mainaction-why')?.textContent).toBe('Locked: a retired class is read only. Add a new class instead.');
    expect((buttons.find((b) => b.textContent === 'Retire class') as HTMLButtonElement).disabled).toBe(true);
  });
});
