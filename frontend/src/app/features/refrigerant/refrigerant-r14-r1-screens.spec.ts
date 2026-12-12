import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { Session } from '../../core/session';
import { PackNoticeComponent } from '../safety/pack-notice';
import { PostTransactionPage } from './post-transaction';
import { ProvisionalPage } from './refrigerant-pages';

/**
 * Run 14 R1 (REF-01, REF-09; spec R1 sections 4.5 and 6): the rendered post form (the exact quantity shown live, half an ounce refused before
 * sending, a late entry's reason asked from the 422 with nothing typed lost, the result "not calculated yet") and the notice groups.
 */
const ME = (permissions: string[]) => ({
  user: { id: 'u-me', name: 'Pat Tech', email: 'pat@acme.test' }, organization: { id: 'o1', code: 'acme', name: 'Acme', defaultTimeZone: 'America/Chicago' }, permissions,
  sites: [{ id: 's1', name: 'Houma Plant', shortCode: null, city: 'Houma', country: 'US', timeZone: 'America/Chicago', status: 'active' }],
  session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
});
const settle = async () => { for (let i = 0; i < 6; i++) await new Promise((r) => setTimeout(r, 0)); };
const APPLIANCE = { id: 'a1', tag: 'RTU-1', name: 'Roof unit 1', parentAssetId: null, parentTag: null, siteId: 's1', ruleSet: 'undetermined', category: null,
  fullCharge: { state: 'unknown', value: null, effectiveFrom: null, editKind: null }, needsCompletion: true, missing: ['full_charge'], late: null };

const OPTIONS = {
  parts: [{ code: 'compressor', label: 'Compressor' }], serviceTypes: [{ code: 'repair', label: 'Repair' }],
  attributeChoices: { ref_refrigerant_type: ['R-410A', 'R-22', 'other'] }, attributeLabels: { ref_full_charge: 'Full charge (lb)' },
};

const CYLINDERS = [
  { id: 'k1', siteId: 's1', cylinderCode: 'CYL-1', refrigerantType: 'R-410A', condition: 'virgin_purchased', containerClass: 'disposable', sizeLb: '25', tareLb: null, binId: null,
    status: 'active', retiredAt: null, retiredReason: null, notes: null, rowVersion: 1,
    balance: { received: '25', recoveredIn: '0', addedOut: '0', disposedOut: '0', expectedOnHand: '25', overdrawn: false }, events: [] },
  { id: 'k2', siteId: 's1', cylinderCode: 'CYL-2', refrigerantType: 'R-22', condition: 'recovered', containerClass: 'refillable', sizeLb: '30', tareLb: null, binId: null,
    status: 'active', retiredAt: null, retiredReason: null, notes: null, rowVersion: 1,
    balance: { received: '0', recoveredIn: '0', addedOut: '0', disposedOut: '0', expectedOnHand: '0', overdrawn: false }, events: [] },
];

function setup(permissions: string[], query: Record<string, string> = {}): HttpTestingController {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([]),
      { provide: ActivatedRoute, useValue: { snapshot: { queryParamMap: convertToParamMap(query), paramMap: convertToParamMap({}), data: {} } } }],
  });
  TestBed.inject(Session).me.set(ME(permissions) as never);
  return TestBed.inject(HttpTestingController);
}

function type(el: HTMLElement, sel: string, v: string): void {
  const i = el.querySelector(sel) as HTMLInputElement | HTMLTextAreaElement | HTMLSelectElement;
  i.value = v;
  i.dispatchEvent(new Event(i.tagName === 'SELECT' ? 'change' : 'input'));
}

async function openPost(http: HttpTestingController) {
  const f = TestBed.createComponent(PostTransactionPage);
  f.detectChanges();
  http.expectOne((r) => r.url === '/api/v1/refrigerant/appliances').flush({ items: [APPLIANCE] });
  http.expectOne((r) => r.url === '/api/v1/refrigerant/form-options').flush(OPTIONS);
  await settle();
  // Run 14 R2 (disclosed): the active cylinders of the appliance's site are read once the site is known
  for (const r of http.match((x) => x.url === '/api/v1/refrigerant/cylinders')) r.flush({ items: CYLINDERS });
  await settle();
  f.detectChanges();
  return { f, el: f.nativeElement as HTMLElement };
}

const submit = (el: HTMLElement) => (el.querySelector('form') as HTMLFormElement).dispatchEvent(new Event('submit'));

describe('Run 14 R1 refrigerant: rendered screens', () => {
  it('R14R1_POST_GivenTheForm_WhenPoundsAndOuncesAreTyped_ThenTheExactResultShowsAndHalfAnOunceIsRefusedBeforeSending', async () => {
    const http = setup(['refrigerant.view', 'refrigerant.create'], { appliance: 'a1' });
    const { f, el } = await openPost(http);
    type(el, '#rp-lb', '12');
    type(el, '#rp-oz', '8');
    f.detectChanges();
    expect(el.querySelector('[data-testid="ref-quantity"]')!.textContent!.trim()).toBe('12 lb 8 oz = 12.5 lb');
    type(el, '#rp-lb', '0');
    type(el, '#rp-oz', '0.5');
    type(el, '#rp-dir', 'add');
    type(el, '#rp-tsel', 'R-410A');
    f.detectChanges();
    submit(el);
    await settle();
    f.detectChanges();
    expect(http.match((r) => r.url === '/api/v1/refrigerant/transactions').length, 'nothing is sent').toBe(0);
    expect(el.querySelector('[data-testid="ref-quantity"]')!.textContent).toContain('0.03125');
    http.verify();
  });

  it('R14R1_POST_GivenALateEntry_WhenTheServerAsksForAReason_ThenTheFieldAppearsAndNothingTypedIsLost', async () => {
    const http = setup(['refrigerant.view', 'refrigerant.create'], { appliance: 'a1' });
    const { f, el } = await openPost(http);
    type(el, '#rp-dir', 'recover');
    type(el, '#rp-lb', '3');
    expect(el.querySelector('#rp-type'), 'no free text while a listed type can be chosen').toBeNull();
    type(el, '#rp-tsel', 'other');
    f.detectChanges();
    type(el, '#rp-type', 'R-1234yf');
    f.detectChanges();
    submit(el);
    await settle();
    const post = http.expectOne((r) => r.url === '/api/v1/refrigerant/transactions');
    expect(post.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
    expect(post.request.body).toEqual(expect.objectContaining({ applianceId: 'a1', newAppliance: null, direction: 'recover', enteredPounds: 3, enteredOunces: null, refrigerantType: 'R-1234yf' }));
    post.flush({ title: 'Validation', status: 422, detail: 'Fix the problems.',
      errors: { lateReason: ['This entry is late; say why in 3 to 500 characters.'], 'lateReason.code': ['occurrence_late_reason_required'] } },
    { status: 422, statusText: 'Unprocessable' });
    await settle();
    f.detectChanges();
    expect(el.querySelector('#rp-late'), 'the late reason field').toBeTruthy();
    expect(el.textContent).toContain('This entry is late; say why in 3 to 500 characters.');
    expect((el.querySelector('#rp-lb') as HTMLInputElement).value).toBe('3');
    expect((el.querySelector('#rp-type') as HTMLInputElement).value).toBe('R-1234yf');
    type(el, '#rp-late', 'Paper log entered a day later');
    submit(el);
    await settle();
    const again = http.expectOne((r) => r.url === '/api/v1/refrigerant/transactions');
    expect(again.request.body.lateReason).toBe('Paper log entered a day later');
    again.flush({ transaction: { id: 't1', applianceId: 'a1', direction: 'recover', quantityPounds: 3, serviceDate: '2026-11-23', occurredAt: '2026-11-23T18:00:00Z' },
      applianceCreated: false, warnings: [{ code: 'full_charge_unknown', message: 'The full charge on the service date is unknown.' }], calculation: null, replayed: false });
    await settle();
    f.detectChanges();
    expect(el.querySelector('[data-testid="ref-calculation"]')!.textContent!.trim()).toBe('not calculated yet');
    expect(el.querySelector('[data-testid="ref-post-warnings"]')!.textContent).toContain('full charge on the service date is unknown');
    http.verify();
  });

  it('R14R1_PROV_GivenTheDailyList_WhenShown_ThenEachRowNamesTheApplianceItsAgeAndTheAdvisoryText', async () => {
    const http = setup(['refrigerant.view']);
    const f = TestBed.createComponent(ProvisionalPage);
    f.detectChanges();
    http.expectOne((r) => r.url === '/api/v1/refrigerant/provisional-clocks').flush({ items: [{
      clockId: 'c1', reviewTaskId: 'r1', siteId: 's1', subjectKind: 'asset', subjectId: 'a1', applianceId: 'a1', applianceTag: 'RTU-1', applianceName: 'Roof unit 1',
      state: 'provisional', templateCode: 'ref.provisional', startedOn: '2026-11-20', dueLocalDate: '2026-12-20', deadlineStatus: 'open', ageDays: 4,
      advisoryText: 'likely covered, rule set not chosen', likelyRuleSet: 'rule_84_106' }] });
    await settle();
    f.detectChanges();
    const row = (f.nativeElement as HTMLElement).querySelector('[data-clock="c1"]')!;
    expect(row.textContent).toContain('RTU-1');
    expect(row.textContent).toContain('Roof unit 1');
    expect(row.textContent).toContain('4 days');
    expect(row.textContent).toContain('likely covered, rule set not chosen');
    expect(row.querySelector('button'), 'deciding needs refrigerant.approve').toBeNull();
    http.verify();
  });

  it('R14R1_NOTICE_GivenStatementsInGroupsAndATurnsOnList_WhenShown_ThenEachGroupHasItsHeading', async () => {
    const http = setup(['refrigerant.view']);
    TestBed.inject(Session).siteId.set('s1');
    const f = TestBed.createComponent(PackNoticeComponent);
    f.componentRef.setInput('noticeCode', 'refrigerant_applicability');
    f.detectChanges();
    await settle();
    http.expectOne((r) => r.url === '/api/v1/packs/notices').flush([{
      packId: 'p1', packCode: 'hvac_refrigerant', packName: 'HVAC and refrigerant', code: 'refrigerant_applicability', version: 1, effectiveFrom: '2026-11-24',
      citation: 'counsel to confirm', textStatus: 'placeholder', body: null, confirmed: true,
      statements: [{ code: 'a', text: 'Statement A', counselToConfirm: true, group: 'statement' }, { code: 'b', text: 'Gap B', counselToConfirm: true, group: 'not_read' }],
      turnsOn: [{ code: 'appliance_record', label: 'The appliance record' }],
    }]);
    await settle();
    f.detectChanges();
    const el = f.nativeElement as HTMLElement;
    expect(el.querySelector('[data-group="statement"]')!.textContent).toContain('Statement A');
    expect(el.querySelector('[data-group="statement"]')!.textContent).not.toContain('Gap B');
    expect(el.querySelector('[data-group="not_read"]')!.textContent).toContain('Gap B');
    expect(el.querySelector('[data-group="turns_on"]')!.textContent).toContain('The appliance record');
    expect(el.textContent).toContain('Sections not read');
    expect(el.textContent).toContain('This switch turns on');
    http.verify();
  });
});
