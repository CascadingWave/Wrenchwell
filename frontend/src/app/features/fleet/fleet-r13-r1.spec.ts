import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { MAT_DIALOG_DATA, MatDialogRef } from '@angular/material/dialog';
import { ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { flt } from '../../core/strings/fleet';
import { packNotice } from '../../core/strings/pack-notice';
import { saf } from '../../core/strings/safety';
import { routes as appRoutes } from '../../app.routes';
import { MENU } from '../../shell/menu';
import { unverifiedByPack } from '../config/packs';
import { AssetDetail } from '../assets/models';
import {
  PackConfig, applies, attributeCodes, attributesBody, disposalBlockers, isRequired, isShown, onDemandMeters, ownershipCodes, protectedChange,
  readDisposalReasons, validateVehicle,
} from './fleet-models';
import { FleetNoticePage, FleetVehiclesPage, inForceVersion } from './fleet-pages';
import { fleetRoutes } from './fleet.routes';
import { FleetDisposeDialog, FleetOwnershipDialog, VehicleFields } from './vehicle-parts';

/**
 * Run 13 R1 (FLT-08, FLT-09 AC4, FLT-12, FLT-13, FLT-14, FLT-15, FLT-17, FLT-57; spec R1 section 6): the Fleet screens and the Fleet parts of
 * the asset form and record. The class rules come from pack_config (the shipped Fleet vehicle class below); every check is the server's too.
 */
const CONFIG: PackConfig = {
  record_noun: 'fleet vehicle',
  required_fields: [
    { field: 'manufacturer', label: 'Make', message: 'Make is required for class Vehicle.' },
    { field: 'serial_number', label: 'Serial number', message: 'Serial number is required for class Vehicle.' },
    { field: 'attribute:fleet_year', label: 'Year', error_key: 'year', min: 1900, max_offset_years: 1, message: 'Year is required for class Vehicle.' },
    { field: 'attribute:fleet_company_number', label: 'Company number', error_key: 'companyNumber', message: 'Company number is required when the vehicle is marked.',
      when: { field: 'attribute:fleet_marked', op: 'equals', value: 'true' } },
    { field: 'attribute:fleet_owner_name', label: 'Owner or person furnishing the vehicle', error_key: 'ownerName',
      message: 'Owner or person furnishing the vehicle is required when ownership is not carrier-owned.',
      when: { field: 'attribute:fleet_ownership', op: 'in', value: ['leased', 'rented', 'driver_owned', 'other'] } },
  ],
  protected_fields: ['class', 'safety_critical', 'flag:fleet_bus', 'flag:fleet_public_road', 'attribute:fleet_ownership', 'attribute:fleet_owner_name', 'disposal'],
  identification_fields: ['manufacturer', 'model', 'serial_number', 'attribute:fleet_year', 'attribute:fleet_marked', 'attribute:fleet_company_number'],
  ownership_fields: ['attribute:fleet_ownership', 'attribute:fleet_owner_name'],
  action_verbs: { edit_identification: 'fleet.edit', dispose: 'fleet.approve' },
  disposal_reason_list: 'fleet_disposal_reasons',
  meters: [
    { code: 'odometer', name: 'Odometer', unit: 'mi', auto_create: true },
    { code: 'engine_hours', name: 'Engine hours', unit: 'h', auto_create: false },
  ],
};

const ASSET = {
  id: 'a1', tag: 'TR-101', name: 'Tractor 101', siteTimeZone: 'America/Chicago', rowVersion: 3, classId: 'c-veh', safetyCritical: false,
} as AssetDetail;

async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 80; i++) {
    const found = http.match((r) => r.url === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function settle(fixture: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await new Promise((r) => setTimeout(r, 0));
    fixture.detectChanges();
  }
}

function signInAs(permissions: string[], sites = [{ id: 's1', name: 'Depot North' }]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Dana Whitfield', email: 'dana@acme.test' }, organization: { id: 'o1', code: 'acme', name: 'Acme', defaultTimeZone: 'America/Chicago' },
    permissions, sites,
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  } as never);
}

function setup(permissions: string[], extra: unknown[] = []): HttpTestingController {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([]), ...(extra as never[])] });
  signInAs(permissions);
  return TestBed.inject(HttpTestingController);
}

function problem(status: number, body: Record<string, unknown>): ApiError {
  return new ApiError(status, { type: 't', title: 'x', status, detail: String(body['detail'] ?? 'refused'), ...body } as never, body);
}

describe('Run 13 R1 class rules (fleet-models)', () => {
  const v = (attrs: Record<string, string>, core: Record<string, string> = {}) => ({ core, attrs });

  it('FLT12_GivenClassRules_WhenMissingFields_ThenEveryMissingFieldNamedByItsServerKey', () => {
    const e = validateVehicle(CONFIG, v({}), 2027);
    expect(Object.keys(e).sort()).toEqual(['manufacturer', 'serialNumber', 'year']);
    expect(e['serialNumber']).toBe('Serial number is required for class Vehicle.');
    expect(validateVehicle(CONFIG, v({ fleet_year: '2019' }, { manufacturer: 'Kenworth', serial_number: '1XKAD49X' }), 2027)).toEqual({});
  });

  it('FLT12_GivenYear_WhenOutOfRange_ThenRangeMessageFromMinAndOffset', () => {
    const core = { manufacturer: 'Kenworth', serial_number: '1X' };
    expect(validateVehicle(CONFIG, v({ fleet_year: '1899' }, core), 2027)['year']).toBe('Enter a year from 1900 to 2028.');
    expect(validateVehicle(CONFIG, v({ fleet_year: '2029' }, core), 2027)['year']).toBe('Enter a year from 1900 to 2028.');
    expect(validateVehicle(CONFIG, v({ fleet_year: '2028' }, core), 2027)['year']).toBeUndefined();
  });

  it('FLT13_GivenConditionalRules_WhenMarkedOrNotCarrierOwned_ThenCompanyNumberAndOwnerRequiredAndShown', () => {
    const rule = CONFIG.required_fields![3];
    expect(applies(rule, v({ fleet_marked: 'true' }))).toBe(true);
    expect(applies(rule, v({ fleet_marked: 'false' }))).toBe(false);
    expect(isRequired(CONFIG, 'attribute:fleet_owner_name', v({ fleet_ownership: 'leased' }))).toBe(true);
    expect(isRequired(CONFIG, 'attribute:fleet_owner_name', v({ fleet_ownership: 'carrier_owned' }))).toBe(false);
    expect(isShown(CONFIG, 'fleet_company_number', v({}))).toBe(false);
    expect(isShown(CONFIG, 'fleet_company_number', v({ fleet_marked: 'true' }))).toBe(true);
    expect(isShown(CONFIG, 'fleet_marked', v({}))).toBe(true);
    const core = { manufacturer: 'K', serial_number: '1' };
    expect(validateVehicle(CONFIG, v({ fleet_year: '2020', fleet_marked: 'true', fleet_ownership: 'rented' }, core), 2027)).toEqual({
      companyNumber: 'Company number is required when the vehicle is marked.',
      ownerName: 'Owner or person furnishing the vehicle is required when ownership is not carrier-owned.',
    });
    expect(isRequired(CONFIG, 'serial_number', v({}))).toBe(true);
    expect(isRequired(CONFIG, 'model', v({}))).toBe(false);
  });

  it('FLT12_GivenCodes_WhenBodyBuilt_ThenShownValuesOnCreateAndChangedOnesOnEdit', () => {
    const codes = attributeCodes(CONFIG);
    expect(codes).toEqual(['fleet_year', 'fleet_marked', 'fleet_company_number', 'fleet_ownership', 'fleet_owner_name']);
    expect(ownershipCodes(CONFIG)).toEqual(['fleet_ownership', 'fleet_owner_name']);
    const attrs = { fleet_year: '2019', fleet_marked: 'false', fleet_company_number: 'should-not-go', fleet_ownership: 'carrier_owned', fleet_owner_name: 'x' };
    expect(attributesBody(CONFIG, codes, v(attrs))).toEqual([
      { code: 'fleet_year', value: '2019' }, { code: 'fleet_marked', value: 'false' }, { code: 'fleet_ownership', value: 'carrier_owned' },
    ]);
    expect(attributesBody(CONFIG, ['fleet_year', 'fleet_marked'], v({ fleet_year: '2020', fleet_marked: 'false' }), { fleet_year: '2019', fleet_marked: 'false' }))
      .toEqual([{ code: 'fleet_year', value: '2020' }]);
  });

  it('FLT56_GivenProtectedFields_WhenClassOrSafetyCriticalChanges_ThenReasonAsked', () => {
    expect(protectedChange(CONFIG, { classId: 'a', safetyCritical: false }, { classId: 'b', safetyCritical: false })).toBe(true);
    expect(protectedChange(CONFIG, { classId: 'a', safetyCritical: false }, { classId: 'a', safetyCritical: true })).toBe(true);
    expect(protectedChange(CONFIG, { classId: 'a', safetyCritical: false }, { classId: 'a', safetyCritical: false })).toBe(false);
    expect(protectedChange(null, { classId: 'a', safetyCritical: false }, { classId: 'b', safetyCritical: true })).toBe(false);
  });

  it('FLT15_GivenClassMeters_WhenRead_ThenOnlyOnDemandMetersOffered', () => {
    expect(onDemandMeters(CONFIG).map((m) => m.code)).toEqual(['engine_hours']);
  });

  it('FLT17_GivenA409_WhenDisposalBlocked_ThenBlockersRead', () => {
    const blockers = [{ kind: 'hold', id: 'h1', label: 'DVIR defect awaiting certification, held since 2027-05-02', acceptsDecision: false }];
    expect(disposalBlockers(problem(409, { code: 'disposal_blocked', blockers }))).toEqual(blockers);
    expect(disposalBlockers(problem(409, { code: 'other' }))).toBeNull();
    expect(disposalBlockers(problem(422, { code: 'disposal_blocked', blockers }))).toBeNull();
  });

  it('FLT09_AC4_GivenContentVersions_WhenStatusUnverified_ThenChipLineForThePackInForce', () => {
    const list = [
      { packId: 'p1', code: 'fleet', name: 'Fleet', installedVersion: '1.0.1', activeForOrganization: true, flags: [],
        versions: [{ id: 'v1', version: '1.0.1', sourceCitation: null, effectiveFrom: '2027-01-15', effectiveTo: null, releasedOn: null, status: 'active', contentsSummary: null,
          contentStatus: 'unverified', unverifiedReason: 'release gates open' }] },
      { packId: 'p2', code: 'safety_energy_control', name: 'Energy', installedVersion: '1', activeForOrganization: true, flags: [],
        versions: [{ id: 'v2', version: '1', sourceCitation: null, effectiveFrom: '2027-01-01', effectiveTo: null, releasedOn: null, status: 'active', contentsSummary: null, contentStatus: 'verified' }] },
    ];
    expect(unverifiedByPack(list)).toEqual({ fleet: 'Unverified: release gates open' });
    expect(inForceVersion(list as never, 'fleet')?.contentStatus).toBe('unverified');
  });

  it('FLT17_GivenPackConfigAnswer_WhenReasonsSent_ThenUsedElseConfigListByCodeInWords', async () => {
    const http = setup(['configuration.view']);
    const api = TestBed.inject((await import('../../core/api')).Api);
    const own = await readDisposalReasons(api, { classId: 'c', packConfig: CONFIG, disposalReasons: [{ id: 'r1', label: 'Sold' }] }, true);
    expect(own).toEqual([{ id: 'r1', label: 'Sold' }]);
    const p = readDisposalReasons(api, { classId: 'c', packConfig: CONFIG }, true);
    (await request(http, '/api/v1/config/lists')).flush([
      { id: 'l1', kind: 'reason', owningArea: 'assets', name: 'Retirement reason', isSystemLocked: true, values: [{ id: 'x', code: 'x', label: 'X', active: true }] },
      { id: 'l2', kind: 'reason', owningArea: 'assets', name: 'Fleet disposal reason', isSystemLocked: true,
        values: [{ id: 'r-sold', code: 'sold', label: 'Sold', active: true }, { id: 'r-old', code: 'old', label: 'Old', active: false }] },
    ]);
    expect(await p).toEqual([{ id: 'r-sold', label: 'Sold', code: 'sold' }]);
    expect(await readDisposalReasons(api, { classId: 'c', packConfig: CONFIG }, false)).toBeNull();
  });
});

describe('Run 13 R1 Fleet strings, routes and menu', () => {
  it('FLT10_AC3_GivenFleetAndNoticeStrings_WhenScanned_ThenNoClaimWordNoParagraphNumber', () => {
    const texts: string[] = [];
    const walk = (o: unknown) => {
      if (typeof o === 'string') texts.push(o);
      else if (o && typeof o === 'object') Object.values(o).forEach(walk);
    };
    walk(flt);
    walk(packNotice);
    expect(texts.length).toBeGreaterThan(50);
    for (const t of texts) {
      expect(t, t).not.toMatch(/compliant|compliance|certified/i);
      expect(t, t).not.toMatch(/\b396\.\d+|\bappendix\s+A\b/i);
    }
  });

  it('FLT08_F4_GivenSafetyStrings_WhenNoticeMoved_ThenSafetyReExportsTheSameText', () => {
    expect(saf.notice).toBe(packNotice);
    expect(saf.notice.confirmLine).toBe('Notice version {version} effective {date}: confirm');
    expect(saf.notice.title).toBe('Applicability notice');
  });

  it('FLT08_AC3_GivenFleetRoutes_WhenRead_ThenNoticeCarriesNoticeCodeAndEachChildItsVerbTitleAndLeaveGuard', () => {
    const notice = fleetRoutes.find((r) => r.path === 'notice')!;
    expect(notice.data?.['noticeCode']).toBe('fleet_applicability');
    const vehicles = fleetRoutes.find((r) => r.path === 'vehicles')!;
    for (const r of [notice, vehicles]) {
      expect(r.title, r.path).toMatch(/ - Wrenchwell$/);
      expect((r.canActivate ?? []).length, r.path).toBe(1);
      expect((r.canDeactivate ?? []).length, r.path).toBe(1);
    }
    expect(fleetRoutes.find((r) => r.path === '')?.redirectTo).toBe('vehicles');
  });

  it('F1227_GivenAppRoutes_WhenRead_ThenOneLazyFleetParentWithoutPermissionGuard', async () => {
    const shell = appRoutes.find((r) => (r.children ?? []).some((c) => c.path === 'fleet'))!;
    const parent = shell.children!.filter((c) => c.path === 'fleet');
    expect(parent.length).toBe(1);
    expect(parent[0].loadChildren).toBeTruthy();
    expect((parent[0].canActivate ?? []).length, 'no permission guard on the parent').toBe(0);
    const loaded = (await (parent[0].loadChildren as () => Promise<unknown>)()) as { default?: unknown };
    expect(loaded.default).toBe(fleetRoutes);
  });

  it('FLT57_GivenTheMenu_WhenRead_ThenOneFleetItemInAssetsWithFleetView', () => {
    const items = MENU.flatMap((g) => g.items.map((i) => ({ ...i, group: g.id }))).filter((i) => i.route.startsWith('/fleet'));
    expect(items).toEqual([{ label: 'Fleet', route: '/fleet', icon: 'box', permission: 'fleet.view', group: 'assets' }]);
  });
});

describe('Run 13 R1 Fleet screens', () => {
  it('FLT12_GivenVehicles_WhenListed_ThenThinColumnsOwnershipCoupledAndOdometer', async () => {
    const http = setup(['fleet.view', 'assets.view', 'assets.create']);
    const fixture = TestBed.createComponent(FleetVehiclesPage);
    fixture.detectChanges();
    const get = await request(http, '/api/v1/fleet/vehicles');
    get.flush({ items: [
      { id: 'a1', tag: 'TR-101', name: 'Tractor', manufacturer: 'Kenworth', model: 'T680', serialNumber: '1XKAD49X', status: 'in_service', siteId: 's1',
        attributes: { fleet_year: '2019', fleet_marked: 'true', fleet_company_number: '101', fleet_ownership: 'leased', fleet_owner_name: 'Delta Lease Co' },
        coupledNow: ['a2'], latestReadings: { odometer: 412345 } },
    ] });
    await settle(fixture);
    const el = fixture.nativeElement as HTMLElement;
    const row = el.querySelector('tr[data-vehicle="TR-101"]') as HTMLElement;
    expect(row).toBeTruthy();
    const cells = [...row.querySelectorAll('td')].map((td) => td.textContent!.trim());
    expect(cells[0]).toBe('TR-101');
    expect(cells.slice(1, 6)).toEqual(['101', 'Kenworth', '1XKAD49X', '2019', 'Leased']);
    expect(cells[7]).toBe('1');
    expect(cells[8]).toBe('412,345');
    expect(el.querySelector('a[href="/fleet/notice"]')?.textContent).toContain('Applicability notice');
    expect(el.textContent).not.toMatch(/compliant/i);
  });

  it('FLT12_GivenNoVehicles_WhenListed_ThenEmptyState', async () => {
    const http = setup(['fleet.view']);
    const fixture = TestBed.createComponent(FleetVehiclesPage);
    fixture.detectChanges();
    (await request(http, '/api/v1/fleet/vehicles')).flush({ items: [] });
    await settle(fixture);
    expect((fixture.nativeElement as HTMLElement).textContent).toContain(flt.vehicles.empty);
  });

  it('FLT08_AC3_FLT09_AC4_GivenNoticePage_WhenContentUnverified_ThenNoticeAndUnverifiedChipWithReason', async () => {
    const http = setup(['assets.view', 'configuration.view']);
    TestBed.inject(Session).siteId.set('s1');
    const fixture = TestBed.createComponent(FleetNoticePage);
    fixture.detectChanges();
    (await request(http, '/api/v1/packs/content')).flush([
      { packId: 'p1', code: 'fleet', name: 'Fleet', versions: [{ id: 'v', version: '1.0.1', status: 'active', contentStatus: 'unverified', unverifiedReason: 'release gates open' }], flags: [] },
    ]);
    (await request(http, '/api/v1/packs/notices')).flush([
      { packId: 'p1', packCode: 'fleet', packName: 'Fleet', code: 'fleet_applicability', version: 1, effectiveFrom: '2027-01-15', citation: 'counsel to confirm',
        textStatus: 'placeholder', body: 'Notice text supplied by the licensee or counsel.', confirmed: true,
        statements: [{ code: 'records_not_decides', text: 'Wrenchwell records information and does not decide applicability.', counselToConfirm: true }] },
    ]);
    await settle(fixture);
    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('[data-testid="pack-notice"]')?.textContent).toContain('Wrenchwell records information and does not decide applicability.');
    expect(el.querySelector('[data-testid="content-unverified"]')?.textContent?.trim()).toBe('Unverified');
    expect(el.querySelector('[data-testid="content-unverified-reason"]')?.textContent).toContain('release gates open');
  });

  it('FLT08_GivenNoticePageWithoutConfigurationView_WhenShown_ThenNoContentRead', async () => {
    const http = setup(['assets.view']);
    TestBed.inject(Session).siteId.set('s1');
    const fixture = TestBed.createComponent(FleetNoticePage);
    fixture.detectChanges();
    (await request(http, '/api/v1/packs/notices')).flush([]);
    await settle(fixture);
    expect(http.match('/api/v1/packs/content').length).toBe(0);
    expect((fixture.nativeElement as HTMLElement).querySelector('[data-testid="content-unverified"]')).toBeNull();
  });
});

@Component({
  imports: [VehicleFields],
  template: `<ww-vehicle-fields [config]="config" [codes]="codes" [values]="values" [errors]="errors()" />`,
})
class FieldsHost {
  readonly config = CONFIG;
  readonly codes = attributeCodes(CONFIG);
  readonly values: Record<string, string> = {};
  readonly errors = signal<Record<string, string>>({});
}

describe('Run 13 R1 Fleet form parts', () => {
  it('FLT13_GivenVehicleFields_WhenMarkedAndLeased_ThenCompanyNumberAndOwnerAppearRequired', async () => {
    setup([]);
    const fixture = TestBed.createComponent(FieldsHost);
    fixture.detectChanges();
    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('#vf-fleet_company_number')).toBeNull();
    expect(el.querySelector('#vf-fleet_owner_name')).toBeNull();
    expect(el.querySelector('label[for="vf-fleet_year"]')?.textContent).toMatch(/required/i);
    const marked = el.querySelector('#vf-fleet_marked') as HTMLInputElement;
    marked.checked = true;
    marked.dispatchEvent(new Event('change'));
    const own = el.querySelector('#vf-fleet_ownership') as HTMLSelectElement;
    own.value = 'leased';
    own.dispatchEvent(new Event('change'));
    await settle(fixture);
    expect(fixture.componentInstance.values).toEqual({ fleet_marked: 'true', fleet_ownership: 'leased' });
    expect(el.querySelector('label[for="vf-fleet_company_number"]')?.textContent).toMatch(/required/i);
    expect(el.querySelector('label[for="vf-fleet_owner_name"]')?.textContent).toMatch(/required/i);
    fixture.componentInstance.errors.set({ ownerName: 'Owner or person furnishing the vehicle is required when ownership is not carrier-owned.' });
    await settle(fixture);
    expect(el.textContent).toContain('Owner or person furnishing the vehicle is required');
  });

  it('FLT13_GivenOwnershipDialog_WhenSaved_ThenBatchFromTheTypedDateAllOrNone', async () => {
    const closed: unknown[] = [];
    const http = setup(['assets.edit', 'fleet.edit'], [
      { provide: MAT_DIALOG_DATA, useValue: { asset: ASSET, config: CONFIG, current: { fleet_ownership: 'carrier_owned', fleet_owner_name: '' } } },
      { provide: MatDialogRef, useValue: { close: (r: unknown) => closed.push(r) } },
    ]);
    const fixture = TestBed.createComponent(FleetOwnershipDialog);
    fixture.detectChanges();
    const dlg = fixture.componentInstance;
    dlg.from.set('2027-03-15');
    dlg.values['fleet_ownership'] = 'leased';
    await dlg.save();
    expect(dlg.e()['ownerName'], 'the owner is required when leased').toBeTruthy();
    dlg.values['fleet_owner_name'] = 'Delta Lease Co';
    const p = dlg.save();
    const post = await request(http, '/api/v1/assets/a1/attributes/batch', 'POST');
    expect(post.request.body).toEqual({
      effectiveFrom: '2027-03-15', editKind: 'changed', reason: null,
      items: [{ code: 'fleet_ownership', value: 'leased' }, { code: 'fleet_owner_name', value: 'Delta Lease Co' }],
    });
    post.flush({ items: [] });
    await p;
    expect(closed.length).toBe(1);
  });

  it('FLT13_GivenCorrection_WhenNoReason_ThenReasonAsked', async () => {
    setup(['assets.edit'], [
      { provide: MAT_DIALOG_DATA, useValue: { asset: ASSET, config: CONFIG, current: { fleet_ownership: 'carrier_owned' } } },
      { provide: MatDialogRef, useValue: { close: () => undefined } },
    ]);
    const dlg = TestBed.createComponent(FleetOwnershipDialog).componentInstance;
    dlg.kind.set('correction');
    await dlg.save();
    expect(dlg.e()['reason']).toBe(flt.form.reasonLength);
  });

  it('FLT17_GivenDisposeDialog_WhenBlocked_ThenBlockersListedAndDecisionRecordedForAClock', async () => {
    const closed: unknown[] = [];
    const http = setup(['assets.edit', 'fleet.approve'], [
      { provide: MAT_DIALOG_DATA, useValue: { asset: ASSET, answer: { classId: 'c-veh', packConfig: CONFIG, disposalReasons: [{ id: 'r-sold', label: 'Sold' }] } } },
      { provide: MatDialogRef, useValue: { close: (r: unknown) => closed.push(r) } },
    ]);
    const fixture = TestBed.createComponent(FleetDisposeDialog);
    fixture.detectChanges();
    await settle(fixture);
    const el = fixture.nativeElement as HTMLElement;
    expect([...el.querySelectorAll('#fd-reason option')].map((o) => o.textContent!.trim())).toContain('Sold');
    const dlg = fixture.componentInstance;
    await dlg.dispose();
    expect(dlg.e()['reasonValueId']).toBeTruthy();
    dlg.reasonId.set('r-sold');
    const p = dlg.dispose();
    const post = await request(http, '/api/v1/assets/a1/dispose', 'POST');
    expect(post.request.body).toMatchObject({ reasonValueId: 'r-sold', rowVersion: 3 });
    post.flush({ type: 't', title: 'Request refused', status: 409, detail: 'blocked', code: 'disposal_blocked', blockers: [
      { kind: 'hold', id: 'h1', label: 'DVIR defect awaiting certification, held since 2027-05-02', acceptsDecision: false },
      { kind: 'clock', id: 'k1', label: 'Repair clock open since 2027-05-01', acceptsDecision: true },
    ] }, { status: 409, statusText: 'Conflict' });
    await p;
    await settle(fixture);
    const box = el.querySelector('[data-testid="disposal-blockers"]') as HTMLElement;
    expect(box.textContent).toContain('DVIR defect awaiting certification, held since 2027-05-02');
    expect(box.querySelector('[data-blocker="hold"]')?.textContent).toContain(flt.dispose.liftFirst);
    expect(closed.length, 'the dialog stays open').toBe(0);
    const clock = dlg.blockers()!.find((b) => b.kind === 'clock')!;
    dlg.startDecision(clock);
    dlg.decisionReason.set('short');
    await dlg.decide(clock);
    expect(dlg.decisionError()).toBe(flt.form.reasonLength);
    dlg.decisionReason.set('Vehicle sold; the repair clock is closed with the sale.');
    const d = dlg.decide(clock);
    const dpost = await request(http, '/api/v1/assets/a1/disposal-decisions', 'POST');
    expect(dpost.request.body).toEqual({ blockerKind: 'clock', blockerId: 'k1', decision: 'closed_with_reason', reason: 'Vehicle sold; the repair clock is closed with the sale.' });
    dpost.flush({ id: 'd1' }, { status: 201, statusText: 'Created' });
    await d;
    expect(dlg.decided()).toEqual(['k1']);
  });

  it('FLT17_GivenDisposerWithoutApprove_WhenBlocked_ThenNoDecisionButton', async () => {
    const http = setup(['assets.edit'], [
      { provide: MAT_DIALOG_DATA, useValue: { asset: ASSET, answer: { classId: 'c-veh', packConfig: CONFIG, disposalReasons: [{ id: 'r-sold', label: 'Sold' }] } } },
      { provide: MatDialogRef, useValue: { close: () => undefined } },
    ]);
    const fixture = TestBed.createComponent(FleetDisposeDialog);
    fixture.detectChanges();
    await settle(fixture);
    const dlg = fixture.componentInstance;
    dlg.reasonId.set('r-sold');
    const p = dlg.dispose();
    (await request(http, '/api/v1/assets/a1/dispose', 'POST')).flush(
      { status: 409, code: 'disposal_blocked', blockers: [{ kind: 'out_of_service', id: 'o1', label: 'Out of service since 2027-05-01', acceptsDecision: true }] },
      { status: 409, statusText: 'Conflict' });
    await p;
    await settle(fixture);
    const el = fixture.nativeElement as HTMLElement;
    expect(el.textContent).toContain(flt.dispose.decideNeeds);
    expect([...el.querySelectorAll('button')].some((b) => b.textContent!.includes(flt.dispose.decide))).toBe(false);
  });
});
