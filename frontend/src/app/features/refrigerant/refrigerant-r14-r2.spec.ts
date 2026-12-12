import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { refR2 } from '../../core/strings/refrigerant';
import { PostTransactionPage } from './post-transaction';
import { calcReasonText, calcStateText, rateText } from './refrigerant-calc';
import { CylinderEvent, needsDispositionNotice, poundsOk, reasonTextNeeded } from './refrigerant-models';
import { txChips } from './transaction-detail';
import { CylinderDetailPage, countLine, lastCount } from './cylinders';
import { RefrigerantSettingsPage, parseSettingValue, settingRefusal, settingValueText } from './refrigerant-settings';

/**
 * Run 14 R2 (REF-11 to REF-21; spec R2 sections 3 and 8): the post form's reason code, text, seasonal confirmation, contractor block and
 * cylinder pick; the calculation result strip; the transaction chips; the cylinder count line and the disposition notice; the settings lock.
 */
const ME = (permissions: string[]) => ({
  user: { id: 'u-me', name: 'Pat Tech', email: 'pat@acme.test' }, organization: { id: 'o1', code: 'acme', name: 'Acme', defaultTimeZone: 'America/Chicago' }, permissions,
  sites: [{ id: 's1', name: 'Houma Plant', shortCode: null, city: 'Houma', country: 'US', timeZone: 'America/Chicago', status: 'active' }],
  session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
});
const settle = async () => { for (let i = 0; i < 6; i++) await new Promise((r) => setTimeout(r, 0)); };
const APPLIANCE = { id: 'a1', tag: 'RTU-1', name: 'Roof unit 1', parentAssetId: null, parentTag: null, siteId: 's1', ruleSet: 'rule_84_106', category: 'comfort_cooling',
  fullCharge: { state: 'set', value: '40', effectiveFrom: '2026-01-01', editKind: 'changed' }, needsCompletion: false, missing: [], late: false };
const BAL = { received: '25', recoveredIn: '0', addedOut: '0', disposedOut: '0', expectedOnHand: '25', overdrawn: false };
const cyl = (id: string, type: string, extra: Record<string, unknown> = {}) => ({ id, siteId: 's1', cylinderCode: id.toUpperCase(), refrigerantType: type, condition: 'recovered',
  containerClass: 'refillable', sizeLb: '30', tareLb: null, binId: null, status: 'active', retiredAt: null, retiredReason: null, notes: null, rowVersion: 1, balance: BAL, events: [], ...extra });

function setup(permissions: string[], query: Record<string, string> = {}, params: Record<string, string> = {}): HttpTestingController {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([]),
      { provide: ActivatedRoute, useValue: { snapshot: { queryParamMap: convertToParamMap(query), paramMap: convertToParamMap(params), data: {} } } }],
  });
  TestBed.inject(Session).me.set(ME(permissions) as never);
  return TestBed.inject(HttpTestingController);
}
function type(el: HTMLElement, sel: string, v: string): void {
  const i = el.querySelector(sel) as HTMLInputElement | HTMLTextAreaElement | HTMLSelectElement;
  i.value = v;
  i.dispatchEvent(new Event(i.tagName === 'SELECT' ? 'change' : 'input'));
}
function check(el: HTMLElement, sel: string): void {
  const i = el.querySelector(sel) as HTMLInputElement;
  i.checked = true;
  i.dispatchEvent(new Event('change'));
}
const submit = (el: HTMLElement) => (el.querySelector('form') as HTMLFormElement).dispatchEvent(new Event('submit'));

describe('Run 14 R2 refrigerant: helpers', () => {
  it('R14R2_HELPERS_GivenCodes_WhenRead_ThenTheyAreShownInWordsAndTheRulesHold', () => {
    expect(calcStateText('exceeds')).toBe('Above the leak-rate limit');
    expect(calcStateText(null)).toBe('not calculated yet');
    expect(calcReasonText('full_charge_missing')).toBe('no full charge on that date');
    expect(rateText('12.5')).toBe('12.5 %');
    expect(rateText(null)).toBe('');
    expect(reasonTextNeeded('leak_service')).toBe(false);
    expect(reasonTextNeeded('new_installation')).toBe(true);
    expect(poundsOk('12.5')).toBe(true);
    expect(poundsOk('0.03125')).toBe(false);
    expect(needsDispositionNotice('sold', false)).toBe(true);
    expect(needsDispositionNotice('sold', true)).toBe(false);
    expect(needsDispositionNotice('destroyed', false)).toBe(false);
  });

  it('R14R2_CHIPS_GivenAContractorLateCorrection_WhenRead_ThenEachChipShows', () => {
    const chips = txChips({ reversesId: null, correctsId: 'x', lateEntry: true, source: 'contractor', documentationState: 'pending' } as never).map((c) => c.text);
    expect(chips).toEqual(['Correction', 'Late entry', 'Contractor, documentation pending']);
  });

  it('R14R2_CYL_GivenCounts_WhenRead_ThenTheLastCountAndItsResultLineAreShown', () => {
    const ev = (id: string, at: string, extra: Partial<CylinderEvent> = {}) => ({ id, eventKind: 'count', occurredAt: at, reversed: false, reversesId: null, expectedNetLb: '25',
      countedNetLb: '24', varianceLb: '-1', toleranceLb: '0.5', varianceFlag: true, ...extra }) as CylinderEvent;
    const last = lastCount([ev('a', '2026-11-01T10:00:00Z'), ev('b', '2026-11-20T10:00:00Z'), ev('c', '2026-11-22T10:00:00Z', { reversed: true })]);
    expect(last?.id).toBe('b');
    expect(countLine(last!)).toBe('Expected 25 lb, counted 24 lb, variance -1 lb (tolerance 0.5 lb): outside tolerance.');
  });

  it('R14R2_SETTINGS_GivenValuesAndRefusals_WhenRead_ThenTheLockIsNamed', () => {
    expect(parseSettingValue({ key: 'refrigerant.leak_rate_method', type: 'choice' }, 'annualizing')).toEqual({ value: 'annualizing' });
    expect(parseSettingValue({ key: 'refrigerant.cylinder_tolerance_oz', type: 'int' }, '8')).toEqual({ value: 8 });
    expect('error' in parseSettingValue({ key: 'refrigerant.cylinder_tolerance_oz', type: 'int' }, '8.5')).toBe(true);
    expect(settingValueText('refrigerant.leak_rate_method', 'not_chosen')).toBe('Not chosen');
    const locked = new ApiError(409, { type: '', title: '', status: 409, detail: 'x' }, { code: 'setting_locked' });
    expect(settingRefusal(locked).text).toBe(refR2.settings.locked);
  });

  it('R14R2_STRINGS_GivenEveryString_WhenRead_ThenNoneSaysCompliantCertifiedOrApprovedByEpa', () => {
    const text = JSON.stringify(refR2).toLowerCase();
    for (const w of ['compliant', 'compliance', 'certified', 'approved by epa']) expect(text, w).not.toContain(w);
  });
});

describe('Run 14 R2 refrigerant: post form', () => {
  async function openPost(http: HttpTestingController) {
    const f = TestBed.createComponent(PostTransactionPage);
    f.detectChanges();
    http.expectOne((r) => r.url === '/api/v1/refrigerant/appliances').flush({ items: [APPLIANCE] });
    http.expectOne((r) => r.url === '/api/v1/refrigerant/form-options').flush({ parts: [], serviceTypes: [], attributeChoices: { ref_refrigerant_type: ['R-410A', 'R-22', 'other'] }, attributeLabels: {} });
    await settle();
    const cyls = http.expectOne((r) => r.url === '/api/v1/refrigerant/cylinders');
    expect(cyls.request.params.get('siteId')).toBe('s1');
    cyls.flush({ items: [cyl('k1', 'R-410A'), cyl('k2', 'R-22'), cyl('k3', 'R-410A', { siteId: 's9' })] });
    await settle();
    f.detectChanges();
    return { f, el: f.nativeElement as HTMLElement };
  }

  it('R14R2_POST_GivenAnAddition_WhenTheReasonIsMissingOrIncomplete_ThenNothingIsSentAndEachFieldSaysWhy', async () => {
    const http = setup(['refrigerant.view', 'refrigerant.create'], { appliance: 'a1' });
    const { f, el } = await openPost(http);
    type(el, '#rp-dir', 'add');
    type(el, '#rp-lb', '2');
    type(el, '#rp-tsel', 'R-410A');
    f.detectChanges();
    submit(el);
    await settle();
    f.detectChanges();
    expect(el.textContent).toContain(refR2.post.reasonRequired);
    type(el, '#rp-reason', 'seasonal_variance');
    f.detectChanges();
    expect(el.querySelector('#rp-rtext'), 'seasonal variance needs a text').toBeTruthy();
    check(el, '#rp-src-con');
    f.detectChanges();
    submit(el);
    await settle();
    f.detectChanges();
    expect(el.textContent).toContain(refR2.post.reasonTextRequired);
    expect(el.textContent).toContain(refR2.post.seasonRequired);
    expect(el.textContent).toContain(refR2.post.companyRequired);
    expect(el.textContent).toContain(refR2.post.technicianRequired);
    expect(http.match((r) => r.url === '/api/v1/refrigerant/transactions').length).toBe(0);
    http.verify();
  });

  it('R14R2_POST_GivenALeakServiceByAContractorFromACylinder_WhenPosted_ThenTheBodyCarriesThemAndTheResultStripShowsTheRate', async () => {
    const http = setup(['refrigerant.view', 'refrigerant.create'], { appliance: 'a1' });
    const { f, el } = await openPost(http);
    type(el, '#rp-dir', 'add');
    type(el, '#rp-lb', '2');
    type(el, '#rp-oz', '4');
    type(el, '#rp-tsel', 'R-410A');
    f.detectChanges();
    type(el, '#rp-reason', 'leak_service');
    f.detectChanges();
    expect(el.querySelector('#rp-rtext'), 'leak service needs no text').toBeNull();
    const options = [...(el.querySelector('#rp-cyl') as HTMLSelectElement).options].map((o) => o.value);
    expect(options, 'only the active cylinders of the site with the same type').toEqual(['', 'k1']);
    type(el, '#rp-cyl', 'k1');
    type(el, '#rp-evt', 'EV-7');
    check(el, '#rp-src-con');
    f.detectChanges();
    type(el, '#rp-co', 'Cool Air LLC');
    type(el, '#rp-tech', 'Dana Ray');
    f.detectChanges();
    submit(el);
    await settle();
    const post = http.expectOne((r) => r.url === '/api/v1/refrigerant/transactions');
    expect(post.request.body).toEqual(expect.objectContaining({ reasonCode: 'leak_service', reasonText: null, serviceEventRef: 'EV-7', source: 'contractor',
      contractorCompany: 'Cool Air LLC', performedByName: 'Dana Ray', cylinderId: 'k1', confirmedSeasonChange: null, enteredPounds: 2, enteredOunces: 4 }));
    post.flush({ transaction: { id: 't1', applianceId: 'a1', direction: 'add', quantityPounds: '2.25', serviceDate: '2026-11-24', occurredAt: '2026-11-24T15:00:00Z' },
      applianceCreated: false, warnings: [], replayed: false,
      calculation: { state: 'does_not_exceed', stateReason: 'computed', ratePercent: '5.6250', runId: 'r1', calculation: 'leak_rate_annualized' } });
    await settle();
    f.detectChanges();
    const strip = el.querySelector('[data-testid="ref-calculation"]')!.textContent!;
    expect(strip).toContain('At or below the leak-rate limit');
    expect(strip).toContain('5.6250 %');
    expect(el.querySelector('[data-testid="ref-calc-open"]')!.getAttribute('href')).toBe('/refrigerant/transactions/t1');
    http.verify();
  });
});

describe('Run 14 R2 refrigerant: cylinder and settings screens', () => {
  it('R14R2_CYL_GivenASaleToANonReclaimer_WhenRecorded_ThenTheNoticeMustBeAcknowledgedFirst', async () => {
    const http = setup(['refrigerant.view', 'refrigerant.create', 'refrigerant.edit'], {}, { id: 'k1' });
    const f = TestBed.createComponent(CylinderDetailPage);
    f.detectChanges();
    http.expectOne((r) => r.url === '/api/v1/refrigerant/cylinders/k1').flush(cyl('k1', 'R-410A'));
    await settle();
    f.detectChanges();
    const el = f.nativeElement as HTMLElement;
    expect(el.querySelector('[data-testid="ref-cyl-balance"]')!.textContent).toContain('25 lb');
    (el.querySelector('.ww-pagehead .ww-btn--primary') as HTMLButtonElement).click();
    f.detectChanges();
    type(el, '#rc-e-kind', 'disposition');
    f.detectChanges();
    type(el, '#rc-e-dispositionCode', 'sold');
    f.detectChanges();
    type(el, '#rc-e-quantityLb', '5');
    type(el, '#rc-e-disposedOn', '2026-11-24');
    type(el, '#rc-e-recipientName', 'Gulf Supply');
    f.detectChanges();
    expect(el.querySelector('[data-testid="ref-disposition-notice"]'), 'the notice for a sale to a non-reclaimer').toBeTruthy();
    (el.querySelector('form.rc-dialog') as HTMLFormElement).dispatchEvent(new Event('submit'));
    await settle();
    f.detectChanges();
    expect(el.textContent).toContain(refR2.cyl.noticeRequired);
    expect(http.match((r) => r.url.endsWith('/events')).length).toBe(0);
    check(el, '#rc-e-ack');
    f.detectChanges();
    (el.querySelector('form.rc-dialog') as HTMLFormElement).dispatchEvent(new Event('submit'));
    await settle();
    const post = http.expectOne((r) => r.url === '/api/v1/refrigerant/cylinders/k1/events');
    expect(post.request.body).toEqual(expect.objectContaining({ eventKind: 'disposition', dispositionCode: 'sold', quantityLb: 5, recipientName: 'Gulf Supply',
      recipientIsReclaimer: false, noticeAcknowledged: true, disposedOn: '2026-11-24' }));
    expect(post.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
    post.flush({ id: 'e1', eventKind: 'disposition' });
    await settle();
    http.expectOne((r) => r.url === '/api/v1/refrigerant/cylinders/k1').flush(cyl('k1', 'R-410A'));
    await settle();
    http.verify();
  });

  it('R14R2_SETTINGS_GivenAMethodApprovalRefusedAsLocked_WhenShown_ThenTheRowSaysLockedCalculationsExist', async () => {
    const http = setup(['refrigerant.view', 'refrigerant.administer']);
    const f = TestBed.createComponent(RefrigerantSettingsPage);
    f.detectChanges();
    await settle();
    http.expectOne((r) => r.url === '/api/v1/refrigerant/settings').flush([
      { key: 'refrigerant.cylinder_tolerance_oz', label: 'Tolerance', type: 'int', value: 8, source: 'pack_default', inForceId: null, default: 8, drafts: [] },
      { key: 'refrigerant.leak_rate_method', label: 'Method', type: 'choice', value: 'annualizing', source: 'site', inForceId: 'i1', default: 'not_chosen',
        drafts: [{ id: 'd1', key: 'refrigerant.leak_rate_method', siteId: 's1', value: 'rolling_average', reason: 'switch', effectiveFrom: '2026-12-01', status: 'draft', draftedByName: 'Lee' }] },
    ]);
    await settle();
    f.detectChanges();
    const el = f.nativeElement as HTMLElement;
    expect([...el.querySelectorAll('[data-setting]')].map((x) => x.getAttribute('data-setting')), 'the method first').toEqual(['refrigerant.leak_rate_method', 'refrigerant.cylinder_tolerance_oz']);
    (el.querySelector('[data-draft="d1"] .ww-btn--primary') as HTMLButtonElement).click();
    await settle();
    http.expectOne((r) => r.url === '/api/v1/refrigerant/settings/d1/approve')
      .flush({ type: '', title: 'Conflict', status: 409, detail: 'locked', code: 'setting_locked' }, { status: 409, statusText: 'Conflict' });
    await settle();
    f.detectChanges();
    expect(el.querySelector('[data-setting="refrigerant.leak_rate_method"] [data-testid="setting-locked"]')!.textContent).toContain('Locked: calculations exist');
    http.verify();
  });
});
