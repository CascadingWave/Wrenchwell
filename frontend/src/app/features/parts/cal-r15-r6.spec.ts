import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { ApiError } from '../../core/api';
import { Session } from '../../core/session';
import * as cal from './cal-r6';
import { cal6 } from './cal-r6-strings';
import { partRoutes } from './parts.routes';

/**
 * Run 15 R6 frontend (Pack D Food F2 R6, FDA-24 to FDA-28; spec 4.7 to 4.10), written red first. Synthetic data only.
 * CONTRACT (helpers of cal-r6.ts, looked up by name so the spec compiles before they exist):
 * - NO_PROFILE {applies false}; profileOf(body): the profile answer normalized (absent lists become []).
 * - requiredOf(profile, kind): {occurredAt, procedure, standard, adjustment, asLeft, environment} booleans from requiredFields[kind] and environmentRequired
 *   (adjustment and asLeft only for kind calibration).
 * - tolErrors({mode, value, span}): {mode} when no mode, {value} when not a number of 0 or more, {value} for a percentage over 100 or with more than 4
 *   decimals, {span} for percent_of_span without a span greater than 0.
 * - toleranceBody({mode, value, span}): {toleranceMode, toleranceValue (the trimmed TEXT), span (number or null), tolerancePlus null, toleranceMinus null}.
 * - extensionBody(form, zone): {recordKind, occurredAt (ISO of the site-local time or null), lateReason, procedureDocumentRevisionId null, procedureText,
 *   standardAssetId, standardCertExpiry, environmentText, adjustmentMade (true | false | null from 'yes' | 'no' | ''), correctionReason, sourceWorkOrderId};
 *   blanks are null.
 * - missingOf(x): body.missing of a refusal ([] when none); calR6Text(x): readable text of a known R6 code (the missing list for a profile refusal), else null.
 * - returnCalibrationRefusal(x, assetId): for 409 return_requires_calibration {text, route ['/parts/calibration/new'], queryParams {assetId}}, else null.
 * - toleranceText(point): the mode and the value as entered (span named for percent_of_span); the legacy +plus / -minus for a point with no mode.
 * - completesBody(chosen, stored, isNew): {completesCalibrationKind} on a new PM or when changed; {} when an edit leaves it as stored.
 * - completesRefusal(x): readable text for 422 completes_record_requires_instrument (with the count), else null.
 */
type Fn = (...args: unknown[]) => unknown;
const h = cal as unknown as Record<string, Fn | undefined>;
const fn = (name: string) => (h[name] ?? (() => { throw new Error(`${name} is not built`); })) as Fn;

const PROFILE = {
  applies: true, profileCode: 'food.instrument_calibration', version: '1.0.2', kinds: ['calibration', 'accuracy_check'],
  requiredFields: { calibration: ['occurred_at', 'procedure', 'reference_standard', 'adjustment_choice', 'as_left'], accuracy_check: ['occurred_at', 'procedure', 'reference_standard'] },
  environmentRequired: true, toleranceModes: ['absolute', 'percent_of_reading', 'percent_of_span'],
  roundingSet: { code: 'food.calibration.tolerance_compare', status: 'approved', effectiveFrom: '2026-11-01', compareRounding: 'exact', roundingScale: '6' }, returnRequiresPass: true,
};

const problem = (status: number, code: string, extra: Record<string, unknown> = {}) =>
  new ApiError(status, { type: 't', title: 't', status, detail: 'server words', code } as never, { code, detail: 'server words', ...extra });

describe('Run 15 R6 calibration helpers (FDA-26, FDA-27, FDA-28)', () => {
  it('FDA26_GivenTheProfile_ThenRequiredFieldsPerKind', () => {
    const p = fn('profileOf')(PROFILE);
    expect(fn('requiredOf')(p, 'calibration')).toEqual({ occurredAt: true, procedure: true, standard: true, adjustment: true, asLeft: true, environment: true });
    expect(fn('requiredOf')(p, 'accuracy_check')).toEqual({ occurredAt: true, procedure: true, standard: true, adjustment: false, asLeft: false, environment: true });
    expect((h['NO_PROFILE'] as unknown as { applies: boolean } | undefined)?.applies).toBe(false);
    expect((fn('profileOf')({ applies: false }) as { kinds: unknown[] }).kinds).toEqual([]);
  });

  it('FDA27_GivenToleranceInputs_ThenClientChecks', () => {
    expect(Object.keys(fn('tolErrors')({ mode: '', value: '1', span: '' }) as object)).toEqual(['mode']);
    expect(Object.keys(fn('tolErrors')({ mode: 'absolute', value: 'x', span: '' }) as object)).toEqual(['value']);
    expect(Object.keys(fn('tolErrors')({ mode: 'absolute', value: '-1', span: '' }) as object)).toEqual(['value']);
    expect(Object.keys(fn('tolErrors')({ mode: 'percent_of_reading', value: '100.5', span: '' }) as object)).toEqual(['value']);
    expect(Object.keys(fn('tolErrors')({ mode: 'percent_of_reading', value: '0.12345', span: '' }) as object)).toEqual(['value']);
    expect(Object.keys(fn('tolErrors')({ mode: 'percent_of_span', value: '0.2', span: '0' }) as object)).toEqual(['span']);
    expect(fn('tolErrors')({ mode: 'percent_of_span', value: '0.2', span: '200' })).toEqual({});
    expect(fn('tolErrors')({ mode: 'absolute', value: '0.500000', span: '' })).toEqual({});
  });

  it('FDA27_GivenAPoint_ThenTheBodyCarriesTheTextValueAndNoPlusMinus', () => {
    expect(fn('toleranceBody')({ mode: 'percent_of_span', value: ' 0.2 ', span: '200' })).toEqual({ toleranceMode: 'percent_of_span', toleranceValue: '0.2', span: 200, tolerancePlus: null, toleranceMinus: null });
    expect(fn('toleranceBody')({ mode: 'absolute', value: '0.5', span: '9' })).toEqual({ toleranceMode: 'absolute', toleranceValue: '0.5', span: null, tolerancePlus: null, toleranceMinus: null });
  });

  it('FDA26_GivenTheExtensionForm_ThenTheBody', () => {
    const b = fn('extensionBody')({
      recordKind: 'calibration', occurredAt: '2026-11-20T09:30', lateReason: ' ', procedureText: ' SOP-12 rev 3 ', standardAssetId: 'a9', standardCertExpiry: '2027-05-01',
      environmentText: '', adjustmentMade: 'yes', correctionReason: '', sourceWorkOrderId: 'wo1',
    }, 'America/Chicago') as Record<string, unknown>;
    expect(b).toEqual({
      recordKind: 'calibration', occurredAt: '2026-11-20T15:30:00.000Z', lateReason: null, procedureDocumentRevisionId: null, procedureText: 'SOP-12 rev 3', standardAssetId: 'a9',
      standardCertExpiry: '2027-05-01', environmentText: null, adjustmentMade: true, correctionReason: null, sourceWorkOrderId: 'wo1',
    });
    expect((fn('extensionBody')({ recordKind: 'accuracy_check', occurredAt: '', adjustmentMade: 'no' }, 'UTC') as Record<string, unknown>)['adjustmentMade']).toBe(false);
    expect((fn('extensionBody')({ recordKind: 'accuracy_check', occurredAt: '', adjustmentMade: '' }, 'UTC') as Record<string, unknown>)['occurredAt']).toBeNull();
  });

  it('FDA26_GivenRefusals_ThenReadableTexts', () => {
    const missing = problem(422, 'occurred_at_required', { missing: ['occurred_at_required', 'environment_required'] });
    expect(fn('missingOf')(missing)).toEqual(['occurred_at_required', 'environment_required']);
    const t = fn('calR6Text')(missing) as string;
    expect(t).toContain(cal6.record.missing['occurred_at_required']);
    expect(t).toContain(cal6.record.missing['environment_required']);
    expect(fn('calR6Text')(problem(422, 'tolerance_mode_required'))).toBe(cal6.record.codes['tolerance_mode_required']);
    expect(fn('calR6Text')(problem(422, 'something_else'))).toBeNull();
    expect(fn('missingOf')(problem(422, 'x'))).toEqual([]);
  });

  it('FDA28_GivenTheReturnRefusal_ThenTextAndALinkToRecordACalibration', () => {
    const r = fn('returnCalibrationRefusal')(problem(409, 'return_requires_calibration'), 'a1') as { text: string; route: string[]; queryParams: Record<string, string> };
    expect(r.text).toBe(cal6.ret.refused);
    expect(r.route).toEqual(['/parts/calibration/new']);
    expect(r.queryParams).toEqual({ assetId: 'a1' });
    expect(fn('returnCalibrationRefusal')(problem(409, 'official_order_open'), 'a1')).toBeNull();
    expect(fn('returnCalibrationRefusal')(new Error('x'), 'a1')).toBeNull();
  });

  it('FDA27_GivenPoints_ThenToleranceTextAsEntered', () => {
    expect(fn('toleranceText')({ toleranceMode: 'percent_of_span', toleranceInput: 0.2, span: 200, tolerancePlus: 0.4, toleranceMinus: 0.4, unit: 'C' })).toContain('200');
    expect(fn('toleranceText')({ toleranceMode: 'percent_of_reading', toleranceInput: 0.5, span: null, tolerancePlus: 0.5, toleranceMinus: 0.5, unit: 'C' }))
      .toContain(cal6.record.modeShort['percent_of_reading']);
    expect(fn('toleranceText')({ toleranceMode: null, toleranceInput: null, span: null, tolerancePlus: 0.5, toleranceMinus: 0.25, unit: 'C' })).toBe('+0.5 / -0.25');
  });

  it('FDA25_GivenThePmLink_ThenTheBodyAndTheRefusal', () => {
    expect(fn('completesBody')('calibration', null, true)).toEqual({ completesCalibrationKind: 'calibration' });
    expect(fn('completesBody')('', null, true)).toEqual({ completesCalibrationKind: null });
    expect(fn('completesBody')('calibration', 'calibration', false)).toEqual({});
    expect(fn('completesBody')('', 'accuracy_check', false)).toEqual({ completesCalibrationKind: null });
    const t = fn('completesRefusal')(problem(422, 'completes_record_requires_instrument', { count: 2 })) as string;
    expect(t).toContain('2');
    expect(fn('completesRefusal')(problem(422, 'other'))).toBeNull();
  });

  it('FDA28_GivenTheStrings_ThenNoBannedWord', () => {
    const all = JSON.stringify(cal6).toLowerCase();
    for (const w of ['audit ready', 'compliant', 'complies', 'meets part 117', 'meets part 11', 'certified', 'fda approved']) expect(all).not.toContain(w);
  });
});

// ------------------------------------------------------------------------------------------------ the record screen

@Component({ template: '' })
class Blank {}

const SITE = { id: 's1', name: 'North Plant', shortCode: 'NP1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const ALL = ['inventory.view', 'inventory.create', 'inventory.edit', 'inventory.export', 'assets.view'];
const path = (r: { url: string }) => r.url.split('?')[0];
const tick = (ms = 0) => new Promise((r) => setTimeout(r, ms));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

const LIST = [{ id: 'a1', rowKind: 'instrument', number: null, state: null, assetId: 'a1', assetName: 'Thermometer', assetTag: 'TH-01', siteId: 's1', siteName: 'North Plant',
  className: null, performedOn: null, result: null, nextDue: null, status: 'never', followUpWorkOrderId: null },
{ id: 'a9', rowKind: 'instrument', number: null, state: null, assetId: 'a9', assetName: 'Reference probe', assetTag: 'RP-09', siteId: 's1', siteName: 'North Plant',
  className: null, performedOn: null, result: null, nextDue: null, status: 'current', followUpWorkOrderId: null }];

const POINT = {
  id: 'p1', pointNo: 1, nominalValue: 100, unit: 'C', asFoundValue: 102.3, asLeftValue: 100.1, tolerancePlus: 0.5115, toleranceMinus: 0.5115, foundInTolerance: false, leftInTolerance: true,
  toleranceMode: 'percent_of_reading', toleranceInput: 0.5, span: null, foundLimit: 0.5115, leftLimit: 0.5005, foundRunId: 'r1', leftRunId: 'r2',
  foundFormulaText: 'percent_of_reading: |102.300000 - 100.000000| = 2.300000000000; limit = |102.300000| x 0.500000 / 100 = 0.511500000000; 2.300000000000 <= 0.511500000000 is false',
  leftFormulaText: 'percent_of_reading: |100.100000 - 100.000000| = 0.100000000000; limit = 0.500500000000; is true',
};
const VIEW = (over: Record<string, unknown> = {}) => ({
  id: 'c1', number: 'CAL-0001', state: 'draft', assetId: 'a1', assetName: 'Thermometer', assetTag: 'TH-01', siteId: 's1', performedOn: '2026-11-20', performedByUserId: null,
  performedByName: null, provider: 'Lab A', standardUsed: 'RP-09 Reference probe', standardCertificateRef: null, certificateFileId: null, result: 'adjusted', nextDue: '2027-11-20',
  approvedAt: null, approvedBy: null, approvedByName: null, correctsRecordId: null, followUpWorkOrderId: null, followUpWorkOrderNumber: null, note: null,
  createdAt: '2026-11-20T16:00:00Z', createdBy: 'u-other', createdByName: 'Riley Tech', instrumentStatus: 'never', points: [POINT], impactedWorkOrders: null, impactNote: null,
  allowedActions: ['approve'], rowVersion: 1, correctedByRecordIds: [], pmCycleId: null,
  extension: { recordKind: 'calibration', occurredAt: '2026-11-20T15:30:00Z', lateEntry: false, lateReason: null, procedureDocumentRevisionId: null, procedureText: 'SOP-12 rev 3',
    standardAssetId: 'a9', standardAssetTag: 'RP-09', standardCertExpiry: '2027-05-01', environmentText: '21 C, 40 %RH', adjustmentMade: true, correctionReason: null,
    sourceWorkOrderId: null, pmCycleId: null, profileCode: 'food.instrument_calibration', profileVersion: '1.0.2' },
  ...over,
});

type Answer = { body: unknown; status?: number };
async function pump(http: HttpTestingController, table: Record<string, Answer>, rounds = 8): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) {
      const a = table[path(r.request)];
      if (a.status && a.status >= 400) r.flush(a.body as object, { status: a.status, statusText: 'x' });
      else r.flush(a.body as object);
    }
    await tick();
  }
}
async function open(url: string, table: Record<string, Answer>) {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'parts', children: partRoutes }, { path: '**', component: Blank }])],
  });
  const http = TestBed.inject(HttpTestingController);
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions: ALL, allSitesPermissions: ALL, sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  } as never);
  const harness = await RouterTestingHarness.create();
  const nav = harness.navigateByUrl(url);
  await pump(http, table);
  await nav;
  for (let i = 0; i < 4; i++) { await pump(http, table, 2); harness.detectChanges(); }
  return { el: harness.routeNativeElement as HTMLElement, harness, http };
}
const BASE = (view: unknown): Record<string, Answer> => ({
  '/api/v1/inventory/calibration': { body: LIST },
  '/api/v1/inventory/calibration/c1': { body: view },
  '/api/v1/inventory/calibration/profile': { body: PROFILE },
  '/api/v1/assets/a1': { body: { id: 'a1', tag: 'TH-01', name: 'Thermometer', siteTimeZone: 'America/Chicago' } },
});

describe('Run 15 R6 calibration record screen (FDA-26, FDA-27, FDA-28)', () => {
  it('FDA26_GivenAProfileSite_WhenANewRecord_ThenTheProfileFieldsAndTheToleranceModeNotPlusMinus', async () => {
    const { el } = await open('/parts/calibration/new?assetId=a1', BASE(VIEW()));
    const t = text(el);
    expect(t).toContain(cal6.record.kind);
    expect(t).toContain(cal6.record.toleranceMode);
    expect(t).toContain(cal6.record.environment);
    expect(el.querySelector('#cr-tolPlus-' + 'x')).toBeNull();
    expect(t).not.toContain('Tolerance plus');
    expect(el.querySelector('select[name="toleranceMode"]')).not.toBeNull();
  });

  it('FDA27_GivenADraftWithComputedLimits_ThenTheFormulaTextReadOnly', async () => {
    const { el } = await open('/parts/calibration/c1', BASE(VIEW()));
    const t = text(el);
    expect(t).toContain('2.300000000000 <= 0.511500000000 is false');
    expect(t).toContain(cal6.record.foundLimit);
  });

  it('FDA26_GivenAnApprovedRecord_ThenTheExtensionAndTheFormulaAreShown', async () => {
    const { el } = await open('/parts/calibration/c1', BASE(VIEW({ state: 'approved', allowedActions: [], approvedByName: 'Sam Lead', correctedByRecordIds: ['c2'] })));
    const t = text(el);
    expect(t).toContain('SOP-12 rev 3');
    expect(t).toContain('RP-09');
    expect(t).toContain('21 C, 40 %RH');
    expect(t).toContain(cal6.record.kinds['calibration']);
    expect(t).toContain('is false');
    expect(t).toContain(cal6.record.correctedBy);
    expect(el.querySelector('a[href="/parts/calibration/c2"]')).not.toBeNull();
  });

  it('FDA28_GivenAnApprovalOutOfTolerance_ThenTheOutcomeAndALinkToTheStatusChange', async () => {
    const { el, harness, http } = await open('/parts/calibration/c1', BASE(VIEW()));
    const btn = [...el.querySelectorAll('button')].find((b) => text(b) === 'Approve and seal') as HTMLButtonElement;
    expect(btn).toBeTruthy();
    btn.click();
    await tick();
    const req = http.expectOne((r) => path(r) === '/api/v1/inventory/calibration/c1/approve');
    expect(req.request.headers.has('X-Client-Operation-Id')).toBe(true);
    req.flush(VIEW({ state: 'approved', allowedActions: [], outOfTolerance: true, statusEventId: 'se1' }));
    for (let i = 0; i < 4; i++) { await tick(); harness.detectChanges(); }
    const t = text(el);
    expect(t).toContain(cal6.record.ootTitle);
    expect(t).toContain(cal6.record.ootSet);
    expect(el.querySelector('a[href="/assets/a1/timeline"]')).not.toBeNull();
  });

  it('FDA26_GivenAnApprovalWithMissingFields_ThenTheReadableList', async () => {
    const { el, harness, http } = await open('/parts/calibration/c1', BASE(VIEW()));
    ([...el.querySelectorAll('button')].find((b) => text(b) === 'Approve and seal') as HTMLButtonElement).click();
    await tick();
    http.expectOne((r) => path(r) === '/api/v1/inventory/calibration/c1/approve')
      .flush({ code: 'environment_required', detail: 'server words', missing: ['environment_required', 'procedure_required'] }, { status: 422, statusText: 'x' });
    for (let i = 0; i < 4; i++) { await tick(); harness.detectChanges(); }
    const t = text(el);
    expect(t).toContain(cal6.record.missingTitle);
    expect(t).toContain(cal6.record.missing['environment_required']);
    expect(t).toContain(cal6.record.missing['procedure_required']);
  });
});
