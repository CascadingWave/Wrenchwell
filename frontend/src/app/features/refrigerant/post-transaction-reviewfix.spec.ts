import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ActivatedRoute, convertToParamMap, provideRouter } from '@angular/router';
import { Session } from '../../core/session';
import { refR2 } from '../../core/strings/refrigerant';
import { PostTransactionPage } from './post-transaction';

/**
 * Run 14 review fix R2-7 (QA H14, red first against 10bd041a): on the post form, changing the direction resets the reason code and the seasonal
 * confirmation, and the seasonal confirmation is checked only for an addition. Synthetic data only; the setup mirrors refrigerant-r14-r2.spec.ts.
 */
const ME = (permissions: string[]) => ({
  user: { id: 'u-me', name: 'Pat Tech', email: 'pat@acme.test' }, organization: { id: 'o1', code: 'acme', name: 'Acme', defaultTimeZone: 'America/Chicago' }, permissions,
  sites: [{ id: 's1', name: 'Houma Plant', shortCode: null, city: 'Houma', country: 'US', timeZone: 'America/Chicago', status: 'active' }],
  session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
});
const settle = async () => { for (let i = 0; i < 6; i++) await new Promise((r) => setTimeout(r, 0)); };
const APPLIANCE = { id: 'a1', tag: 'RTU-1', name: 'Roof unit 1', parentAssetId: null, parentTag: null, siteId: 's1', ruleSet: 'rule_84_106', category: 'comfort_cooling',
  fullCharge: { state: 'set', value: '40', effectiveFrom: '2026-01-01', editKind: 'changed' }, needsCompletion: false, missing: [], late: false };

function setup(): HttpTestingController {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([]),
      { provide: ActivatedRoute, useValue: { snapshot: { queryParamMap: convertToParamMap({ appliance: 'a1' }), paramMap: convertToParamMap({}), data: {} } } }],
  });
  TestBed.inject(Session).me.set(ME(['refrigerant.view', 'refrigerant.create']) as never);
  return TestBed.inject(HttpTestingController);
}
function type(el: HTMLElement, sel: string, v: string): void {
  const i = el.querySelector(sel) as HTMLInputElement | HTMLSelectElement;
  i.value = v;
  i.dispatchEvent(new Event(i.tagName === 'SELECT' ? 'change' : 'input'));
}
function check(el: HTMLElement, sel: string): void {
  const i = el.querySelector(sel) as HTMLInputElement;
  i.checked = true;
  i.dispatchEvent(new Event('change'));
}
const submit = (el: HTMLElement) => (el.querySelector('form') as HTMLFormElement).dispatchEvent(new Event('submit'));

async function openPost(http: HttpTestingController) {
  const f = TestBed.createComponent(PostTransactionPage);
  f.detectChanges();
  http.expectOne((r) => r.url === '/api/v1/refrigerant/appliances').flush({ items: [APPLIANCE] });
  http.expectOne((r) => r.url === '/api/v1/refrigerant/form-options').flush({ parts: [], serviceTypes: [], attributeChoices: { ref_refrigerant_type: ['R-410A', 'R-22', 'other'] }, attributeLabels: {} });
  await settle();
  http.match((r) => r.url === '/api/v1/refrigerant/cylinders').forEach((c) => c.flush({ items: [] }));
  await settle();
  f.detectChanges();
  return { f, el: f.nativeElement as HTMLElement };
}

describe('Run 14 review fix R2-7: the post form direction change', () => {
  it('FIX_R2_7_GivenSeasonalAdditionConfirmed_WhenDirectionChangedToRecover_ThenReasonAndConfirmationReset', async () => {
    const http = setup();
    const { f, el } = await openPost(http);
    type(el, '#rp-dir', 'add');
    f.detectChanges();
    type(el, '#rp-reason', 'seasonal_variance');
    f.detectChanges();
    check(el, '#rp-season');
    f.detectChanges();
    expect(f.componentInstance.season(), 'set-up: the confirmation is ticked').toBe(true);
    type(el, '#rp-dir', 'recover');
    f.detectChanges();
    expect(f.componentInstance.reasonCode(), 'the addition reason is cleared with the direction').toBe('');
    expect(f.componentInstance.season(), 'the seasonal confirmation is cleared with the direction').toBe(false);
    expect(el.querySelector('#rp-season'), 'no seasonal confirmation on a removal').toBeNull();
  });

  it('FIX_R2_7_GivenUnconfirmedSeasonalAddition_WhenChangedToRecoverAndPosted_ThenNoSeasonErrorAndTheRemovalIsSent', async () => {
    const http = setup();
    const { f, el } = await openPost(http);
    type(el, '#rp-dir', 'add');
    type(el, '#rp-lb', '2');
    type(el, '#rp-tsel', 'R-410A');
    f.detectChanges();
    type(el, '#rp-reason', 'seasonal_variance');
    f.detectChanges();
    type(el, '#rp-dir', 'recover');
    f.detectChanges();
    submit(el);
    await settle();
    f.detectChanges();
    expect(el.textContent, 'the seasonal confirmation is asked only for an addition').not.toContain(refR2.post.seasonRequired);
    const post = http.expectOne((r) => r.url === '/api/v1/refrigerant/transactions');
    expect(post.request.body).toEqual(expect.objectContaining({ direction: 'recover', reasonCode: null, confirmedSeasonChange: null }));
  });
});
