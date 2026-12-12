import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { PackConfig } from '../fleet/fleet-models';
import { AssetAddPage } from './asset-add';
import { AssetDetailPage } from './asset-detail';
import { AssetDetail, AssetLookups } from './models';

/**
 * Run 13 R1 (FLT-12, FLT-13, FLT-14, FLT-15, FLT-56; spec R1 section 6): the asset form and record of a pack class. Choosing a class with
 * pack_config shows its required markers and attribute fields; a save missing a field is refused at the field (client first, the server's
 * 422 errors dictionary the same way); the attributes go in the body; the record shows the vehicle card, the units coupled today and the
 * on-demand meter; a class or safety-critical change asks for a reason of 10 to 500 characters.
 */
const ORG = { id: 'o1', code: 'acme', name: 'Acme Freight', defaultTimeZone: 'America/Chicago' };

const CONFIG: PackConfig = {
  required_fields: [
    { field: 'manufacturer', label: 'Make', message: 'Make is required for class Vehicle.' },
    { field: 'serial_number', label: 'Serial number', message: 'Serial number is required for class Vehicle.' },
    { field: 'attribute:fleet_year', label: 'Year', error_key: 'year', min: 1900, max_offset_years: 1, message: 'Year is required for class Vehicle.' },
    { field: 'attribute:fleet_company_number', label: 'Company number', error_key: 'companyNumber', message: 'Company number is required when the vehicle is marked.',
      when: { field: 'attribute:fleet_marked', op: 'equals', value: 'true' } },
    { field: 'attribute:fleet_owner_name', label: 'Owner or person furnishing the vehicle', error_key: 'ownerName', message: 'Owner is required.',
      when: { field: 'attribute:fleet_ownership', op: 'in', value: ['leased', 'rented', 'driver_owned', 'other'] } },
  ],
  protected_fields: ['class', 'safety_critical', 'attribute:fleet_ownership', 'attribute:fleet_owner_name', 'disposal'],
  identification_fields: ['manufacturer', 'model', 'serial_number', 'attribute:fleet_year', 'attribute:fleet_marked', 'attribute:fleet_company_number'],
  ownership_fields: ['attribute:fleet_ownership', 'attribute:fleet_owner_name'],
  action_verbs: { edit_identification: 'fleet.edit', dispose: 'fleet.approve' },
  disposal_reason_list: 'fleet_disposal_reasons',
  meters: [{ code: 'odometer', name: 'Odometer', unit: 'mi', auto_create: true }, { code: 'engine_hours', name: 'Engine hours', unit: 'h', auto_create: false }],
};

const LOOKUPS: AssetLookups = {
  classes: [{ id: 'c-veh', label: 'Vehicle', active: true, detail: null }, { id: 'c-pump', label: 'Pumps', active: true, detail: null }],
  criticalityLevels: [], sites: [{ id: 's1', label: 'Depot North', active: true, detail: 'America/Chicago' }],
  locations: [{ id: 'l1', path: 'Depot North / Yard', siteId: 's1', open: true }], outOfServiceReasons: [], retirementReasons: [], transferReasons: [], packFlags: [], roles: [],
  canCreate: true, canEdit: true, canAdminister: false,
};

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Fran Fleet', email: 'fran@acme.test' }, organization: ORG, permissions, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 80; i++) {
    const found = http.match((r) => r.url === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 8; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

function type(el: HTMLElement, selector: string, value: string): void {
  const input = el.querySelector(selector) as HTMLInputElement | HTMLSelectElement;
  expect(input, selector).toBeTruthy();
  input.value = value;
  input.dispatchEvent(new Event(input instanceof HTMLSelectElement ? 'change' : 'input'));
}

@Component({ template: '' })
class Stub {}

describe('Run 13 R1 asset form of a pack class (FLT-12, FLT-13)', () => {
  async function openAdd() {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'assets/new', component: AssetAddPage }, { path: 'assets/:id', component: Stub }])],
    });
    const http = TestBed.inject(HttpTestingController);
    signInAs(['assets.view', 'assets.create', 'assets.edit', 'fleet.edit']);
    const h = await RouterTestingHarness.create();
    await h.navigateByUrl('/assets/new');
    (await request(http, '/api/v1/assets/lookups')).flush(LOOKUPS);
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    type(el, '#an', 'Tractor 101');
    type(el, '#at', 'TR-101');
    type(el, '#al', 'l1');
    type(el, '#ac', 'c-veh');
    await settle(h);
    (await request(http, '/api/v1/asset-classes/c-veh/pack-config')).flush({ classId: 'c-veh', packConfig: CONFIG });
    for (const r of http.match((x) => x.url === '/api/v1/assets/class-fields')) r.flush([]);
    await settle(h);
    return { http, h, el };
  }

  it('FLT12_GivenVehicleClass_WhenChosen_ThenRequiredMarkersAndAttributeFieldsShown', async () => {
    const { el } = await openAdd();
    expect(el.querySelector('label[for="asn"]')!.textContent).toMatch(/required/i);
    expect(el.querySelector('label[for="amf"]')!.textContent).toMatch(/required/i);
    expect(el.querySelector('label[for="amd"]')!.textContent).toMatch(/optional/i);
    expect(el.querySelector('[data-testid="vehicle-fields"]')).toBeTruthy();
    expect(el.querySelector('#avf-fleet_year')).toBeTruthy();
    expect(el.querySelector('#avf-fleet_ownership')).toBeTruthy();
    expect(el.querySelector('#avf-fleet_company_number'), 'shown only when marked').toBeNull();
  });

  it('FLT12_GivenMissingSerial_WhenSaved_ThenRefusedAtTheFieldAndNothingSent', async () => {
    const { http, h, el } = await openAdd();
    type(el, '#amf', 'Kenworth');
    type(el, '#avf-fleet_year', '2019');
    (el.querySelector('form#asset-form') as HTMLFormElement).dispatchEvent(new Event('submit'));
    await settle(h);
    expect(el.querySelector('#asn-e')?.textContent).toContain('Serial number is required for class Vehicle.');
    expect(http.match((r) => r.method === 'POST').length, 'no call is made').toBe(0);
  });

  it('FLT12_FLT13_GivenCompleteVehicle_WhenSaved_ThenAttributesSentAndServerFieldErrorsShownAtTheirFields', async () => {
    const { http, h, el } = await openAdd();
    type(el, '#amf', 'Kenworth');
    type(el, '#asn', '1XKAD49X');
    type(el, '#avf-fleet_year', '2019');
    type(el, '#avf-fleet_ownership', 'leased');
    await settle(h);
    type(el, '#avf-fleet_owner_name', 'Delta Lease Co');
    (el.querySelector('form#asset-form') as HTMLFormElement).dispatchEvent(new Event('submit'));
    (await request(http, '/api/v1/assets/check', 'POST')).flush({ warnings: [] });
    const post = await request(http, '/api/v1/assets', 'POST');
    expect(post.request.body.attributes).toEqual([
      { code: 'fleet_year', value: '2019' }, { code: 'fleet_ownership', value: 'leased' }, { code: 'fleet_owner_name', value: 'Delta Lease Co' },
    ]);
    expect(post.request.body.serialNumber).toBe('1XKAD49X');
    post.flush({ type: 'v', title: 'Validation', status: 422, detail: 'Fix the fields.', errors: { year: ['Year must be from 1900 to 2028.'] } }, { status: 422, statusText: 'Unprocessable' });
    await settle(h);
    expect(el.textContent).toContain('Year must be from 1900 to 2028.');
  });

  it('FLT12_GivenQuickCreate_WhenPackClassChosen_ThenFullRecordAsked', async () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'assets/new', component: AssetAddPage }, { path: 'assets/:id', component: Stub }])],
    });
    const http = TestBed.inject(HttpTestingController);
    signInAs(['assets.view', 'assets.create']);
    const h = await RouterTestingHarness.create();
    await h.navigateByUrl('/assets/new');
    (await request(http, '/api/v1/assets/lookups')).flush({ ...LOOKUPS, canEdit: false });
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    type(el, '#an', 'Tractor 101');
    type(el, '#al', 'l1');
    type(el, '#ac', 'c-veh');
    (await request(http, '/api/v1/asset-classes/c-veh/pack-config')).flush({ classId: 'c-veh', packConfig: CONFIG });
    for (const r of http.match((x) => x.url === '/api/v1/assets/class-fields')) r.flush([]);
    await settle(h);
    (el.querySelector('form#asset-form') as HTMLFormElement).dispatchEvent(new Event('submit'));
    await settle(h);
    expect(el.querySelector('#ac-e')?.textContent).toContain('This class needs the full record');
    expect(http.match((r) => r.method === 'POST').length).toBe(0);
  });
});

const VEHICLE: AssetDetail = {
  id: 'a1', shortCode: 'AST-000101', tag: 'TR-101', name: 'Tractor 101', description: null, classId: 'c-veh', className: 'Vehicle', namingConvention: null,
  locationId: 'l1', locationPath: 'Depot North / Yard', siteId: 's1', siteName: 'Depot North', siteTimeZone: 'America/Chicago', parent: null, children: [],
  manufacturer: 'Kenworth', model: 'T680', serialNumber: '1XKAD49X', criticalityLevelId: null, criticalityLabel: null, criticalityConsequence: null,
  safetyCritical: false, status: 'in_service', outOfServiceReason: null, outOfServiceSince: null, retiredAt: null, retiredByName: null, retirementReason: null,
  disposalDate: null, disposalMethod: null, disposalValue: null, installDate: null, purchaseDate: null, purchaseCost: null, replacementValue: null, supplierName: null,
  isCatchAll: false, needsCompletion: false, createdAt: '2026-11-20T14:00:00Z', createdByName: 'Fran Fleet', updatedAt: '2026-11-20T14:00:00Z', updatedByName: 'Fran Fleet',
  rowVersion: 2, tagHistory: [], statusHistory: [], downtime: [], totalDowntimeHours: 0, packFlags: [], availablePackFlags: [],
  downtimeRate: { assetRate: null, assetRateFrom: null, classRate: null, effectiveRate: null, effectiveSource: null, history: [] },
  restriction: { restricted: false, roleNames: [], userHoldsRole: false, reason: null }, transfers: [], dataQuality: [],
  permissions: {
    canEdit: true, canChangeStatus: true, canRetire: true, canDispose: true, canRequestTransfer: true, canSetRate: true, canSetFlags: true, canReactivate: false, readOnlyReason: null,
  },
};

const ATTRS = [
  { id: 'v1', code: 'fleet_year', label: 'Year', valueType: 'integer', protected: false, value: '2019', effectiveFrom: '2026-11-20' },
  { id: 'v2', code: 'fleet_marked', label: 'Marked', valueType: 'bool', protected: false, value: 'false', effectiveFrom: '2026-11-20' },
  { id: 'v3', code: 'fleet_ownership', label: 'Ownership', valueType: 'choice', protected: true, value: 'leased', effectiveFrom: '2026-11-20' },
  { id: 'v4', code: 'fleet_owner_name', label: 'Owner', valueType: 'text', protected: true, value: 'Delta Lease Co', effectiveFrom: '2026-11-20' },
];

describe('Run 13 R1 asset record of a pack class (FLT-13, FLT-14, FLT-15, FLT-56)', () => {
  async function openDetail(permissions = ['assets.view', 'assets.edit', 'fleet.edit', 'fleet.view']) {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'assets/:id', component: AssetDetailPage }])] });
    const http = TestBed.inject(HttpTestingController);
    signInAs(permissions);
    const h = await RouterTestingHarness.create();
    await h.navigateByUrl('/assets/a1');
    const urls: string[] = [];
    for (let i = 0; i < 12; i++) {
      await new Promise((r) => setTimeout(r, 0));
      h.detectChanges();
      for (const req of http.match((r) => r.method === 'GET')) {
        urls.push(req.request.urlWithParams);
        if (req.request.url === '/api/v1/assets/a1') req.flush(VEHICLE);
        else if (req.request.url === '/api/v1/assets/lookups') req.flush(LOOKUPS);
        else if (req.request.url === '/api/v1/asset-classes/c-veh/pack-config') req.flush({ classId: 'c-veh', packConfig: CONFIG });
        else if (req.request.url === '/api/v1/assets/a1/attributes') req.flush({ items: ATTRS });
        else if (req.request.url === '/api/v1/assets/a1/couplings' && req.request.params.has('on'))
          req.flush({ items: [], asOf: req.request.params.get('on'), units: [{ assetId: 'a2', tag: 'TL-201', kindValueId: null, startedOn: '2026-11-01', endedOn: null, changeoverDay: false }] });
      }
    }
    await settle(h);
    return { http, h, el: h.routeNativeElement as HTMLElement, urls };
  }

  it('FLT13_FLT14_FLT15_GivenVehicle_WhenOpened_ThenVehicleCardOwnershipCoupledTodayAndOnDemandMeter', async () => {
    const { el, urls } = await openDetail();
    const card = el.querySelector('[data-testid="vehicle-record"]') as HTMLElement;
    expect(card, 'the vehicle record card').toBeTruthy();
    expect(card.querySelector('[data-attr="fleet_ownership"]')?.textContent).toContain('Leased');
    expect(card.querySelector('[data-attr="fleet_owner_name"]')?.textContent).toContain('Delta Lease Co');
    expect(card.querySelector('[data-testid="coupled-today"]')?.textContent).toContain('TL-201');
    expect(urls.some((u) => /^\/api\/v1\/assets\/a1\/couplings\?on=\d{4}-\d{2}-\d{2}$/.test(u)), 'couplings read as of the site date').toBe(true);
    const buttons = [...card.querySelectorAll('button')].map((b) => b.textContent!.trim());
    expect(buttons).toContain('Change ownership');
    expect(buttons).toContain('Add engine hours meter');
    expect(buttons.some((b) => b.includes('odometer')), 'the auto-created meter is not offered').toBe(false);
    expect((el.querySelector('#ovf-fleet_year') as HTMLInputElement).value).toBe('2019');
    expect(el.querySelector('#ovf-fleet_ownership'), 'ownership changes through the dialog only').toBeNull();
    expect(el.querySelector('label[for="o-serial"]')!.textContent).toMatch(/required/i);
  });

  it('FLT56_GivenSafetyCriticalChange_WhenSavedWithoutReason_ThenReasonAskedThenSentWithChangedAttributes', async () => {
    const { http, h, el } = await openDetail();
    const safety = el.querySelector('#o-safety') as HTMLInputElement;
    safety.checked = true;
    safety.dispatchEvent(new Event('change'));
    type(el, '#ovf-fleet_year', '2020');
    await settle(h);
    expect(el.querySelector('#o-preason'), 'the reason field appears').toBeTruthy();
    const save = [...el.querySelectorAll('button')].find((b) => b.textContent!.trim() === 'Save') as HTMLButtonElement;
    save.click();
    await settle(h);
    expect(el.querySelector('#o-preason-e')?.textContent).toContain('10 to 500 characters');
    expect(http.match((r) => r.method === 'PUT').length).toBe(0);
    type(el, '#o-preason', 'Vehicle now carries hazardous material placards.');
    await settle(h);
    save.click();
    const put = await request(http, '/api/v1/assets/a1', 'PUT');
    expect(put.request.body.safetyCritical).toBe(true);
    expect(put.request.body.reason).toBe('Vehicle now carries hazardous material placards.');
    expect(put.request.body.attributes).toEqual([{ code: 'fleet_year', value: '2020' }]);
  });

  it('FLT13_GivenViewerWithoutFleetEdit_WhenOpened_ThenOwnershipChangeExplained', async () => {
    const { el } = await openDetail(['assets.view', 'assets.edit']);
    const card = el.querySelector('[data-testid="vehicle-record"]') as HTMLElement;
    expect([...card.querySelectorAll('button')].some((b) => b.textContent!.includes('Change ownership'))).toBe(false);
    expect(card.textContent).toContain('Changing ownership needs assets.edit and fleet.edit at this site.');
  });
});
