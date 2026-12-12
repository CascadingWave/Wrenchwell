import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { ApiError } from '../../core/api';
import { Session } from '../../core/session';
import * as strings from '../../core/strings/food';
import * as dialogs from '../assets/dialogs';
import { cal6 } from '../parts/cal-r6-strings';
import * as wo6 from '../work-orders/models-r6a';
import * as models from './food-models';
import foodRoutesDefault from './food.routes';

/**
 * Run 15 R6 frontend (Pack D Food F2 R6; FDA-14, FDA-15, FDA-21, FDA-24, FDA-28; spec 4.1, 4.2, 4.5, 4.6, 4.10), written red first. Synthetic data only.
 * CONTRACT (looked up by name so the spec compiles before they exist):
 * - food-models.ts FOOD_R6_REPORTS: food.skipped_release_steps, food.facility_repairs, food.instruments_no_schedule, each with route '/reports/compliance/<code>'
 *   (FOOD_REPORTS of R5 stays the three R5 codes).
 * - food-models.ts FOOD_SETTING_KEYS: food.release_verification_required, food.calibration_environment_required (the order shown).
 * - food.routes 'settings' (food.view) loads FoodSettingsPage: GET /food/settings?siteId= (PackSettingList {items}); a draft is PUT /food/settings/{key}
 *   {siteId, value (boolean), reason, effectiveFrom} with X-Client-Operation-Id; approve and withdraw are POST /food/settings/{id}/approve | /withdraw
 *   with X-Client-Operation-Id; 409 approver_must_differ shows a readable sentence.
 * - The Food home links the three R6 reports.
 * - assets/dialogs statusDialog and reactivateDialog: codedErrors['return_requires_calibration'] = {text: cal6.ret.refused, link: {label, route, queryParams {assetId}}}.
 * - work-orders/models-r6a separationText(x): the reason (else the detail) of a 403 wo_separation_of_duties, else null.
 */
type Fn = (...args: unknown[]) => unknown;
const m = models as unknown as Record<string, unknown>;
const food = (strings as unknown as { food: Record<string, Record<string, unknown>> }).food;

const SITE = { id: 's1', name: 'Plant 1', shortCode: 'P1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const path = (r: { url: string }) => r.url.split('?')[0];
const tick = (ms = 0) => new Promise((r) => setTimeout(r, ms));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

describe('Run 15 R6 Food models (FDA-14, FDA-21, FDA-24)', () => {
  it('FDA14_GivenTheR6Reports_ThenThreeCodesThroughTheReportScreen', () => {
    const r6 = m['FOOD_R6_REPORTS'] as { code: string; route: string }[];
    expect(r6.map((r) => r.code)).toEqual(['food.skipped_release_steps', 'food.facility_repairs', 'food.instruments_no_schedule']);
    for (const r of r6) expect(r.route).toBe(`/reports/compliance/${r.code}`);
    expect((m['FOOD_REPORTS'] as unknown[]).length).toBe(3);
  });

  it('FDA15_GivenTheSettings_ThenTheTwoProtectedKeysInOrder', () => {
    expect(m['FOOD_SETTING_KEYS']).toEqual(['food.release_verification_required', 'food.calibration_environment_required']);
  });

  it('FDA15_GivenTheStrings_ThenNoBannedWord', () => {
    const all = JSON.stringify(food).toLowerCase();
    for (const w of ['audit ready', 'compliant', 'complies', 'meets part 117', 'meets part 11', 'certified', 'fda approved']) expect(all).not.toContain(w);
  });
});

describe('Run 15 R6 return to service (FDA-28)', () => {
  const ASSET = { id: 'a1', tag: 'TH-01', name: 'Thermometer', status: 'out_of_service', siteTimeZone: 'America/Chicago', rowVersion: 3, children: [], statusConfirmations: [] };
  const LOOKUPS = { outOfServiceReasons: [], retirementReasons: [] };
  it('FDA28_GivenTheStatusAndReactivateDialogs_ThenTheCalibrationRefusalHasTextAndALink', () => {
    for (const d of [(dialogs.statusDialog as unknown as Fn)(ASSET, LOOKUPS), (dialogs.reactivateDialog as unknown as Fn)(ASSET)] as { codedErrors?: Record<string, { text: string; link?: { route: string[]; queryParams: Record<string, string> } }> }[]) {
      const c = d.codedErrors?.['return_requires_calibration'];
      expect(c?.text).toBe(cal6.ret.refused);
      expect(c?.link?.route).toEqual(['/parts/calibration/new']);
      expect(c?.link?.queryParams).toEqual({ assetId: 'a1' });
    }
  });

  it('FDA15_GivenTheSecondPersonRefusal_ThenTheReasonIsShown', () => {
    const f = (wo6 as unknown as Record<string, Fn | undefined>)['separationText'];
    expect(typeof f).toBe('function');
    const x = new ApiError(403, { type: 't', title: 't', status: 403, detail: 'detail words', code: 'wo_separation_of_duties' } as never,
      { code: 'wo_separation_of_duties', reason: 'The food-contact release setting requires a second person.' });
    expect(f!(x)).toBe('The food-contact release setting requires a second person.');
    expect(f!(new ApiError(403, null, { code: 'other' }))).toBeNull();
  });
});

@Component({ template: '' })
class Blank {}

const LIST = (drafts: unknown[] = []) => ({
  packCode: 'food', siteId: 's1', today: '2026-11-30', items: [
    { key: 'food.calibration_environment_required', label: 'The calibration record states the environment', type: 'bool', value: false, source: 'pack_default', inForceId: null,
      default: false, drafts: [], locked: false },
    { key: 'food.release_verification_required', label: 'A second person verifies the release of food-contact work', type: 'bool', value: false, source: 'pack_default',
      inForceId: null, default: false, drafts, locked: false },
  ],
});
const DRAFT = { id: 'd1', packCode: 'food', key: 'food.release_verification_required', siteId: 's1', value: true, reason: 'Two-person release', effectiveFrom: '2026-12-01',
  status: 'draft', draftedBy: 'u-other', draftedAt: '2026-11-30T10:00:00Z', approvedBy: null, approvedAt: null, draftedByName: 'Riley Admin' };

async function open(url: string, permissions: string[], list: unknown) {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'food', children: foodRoutesDefault }, { path: '**', component: Blank }])],
  });
  const http = TestBed.inject(HttpTestingController);
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Dana Whitfield', email: 'dana@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, allSitesPermissions: permissions, sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  } as never);
  TestBed.inject(Session).siteId.set('s1');
  const harness = await RouterTestingHarness.create();
  const nav = harness.navigateByUrl(url);
  const flushAll = async () => {
    for (let i = 0; i < 6; i++) {
      for (const r of http.match((x) => x.method === 'GET')) {
        if (path(r.request) === '/api/v1/food/settings') r.flush(list as object);
        else if (path(r.request) === '/api/v1/packs/notices') r.flush([]);
        else r.flush([]);
      }
      await tick();
      harness.detectChanges();
    }
  };
  await flushAll();
  await nav;
  await flushAll();
  return { el: harness.routeNativeElement as HTMLElement, harness, http, flushAll };
}

describe('Run 15 R6 Food settings and home (FDA-15, FDA-14, FDA-21, FDA-24)', () => {
  it('FDA15_GivenTheFoodRoutes_ThenSettingsNeedsFoodView', () => {
    const r = foodRoutesDefault.find((x) => x.path === 'settings');
    expect(r).toBeTruthy();
    expect(r!.canActivate?.length ?? 0).toBeGreaterThan(0);
    expect(typeof r!.loadComponent).toBe('function');
  });

  it('FDA14_GivenTheHome_ThenTheThreeR6ReportsAreLinked', async () => {
    const { el } = await open('/food', ['pack_records.view', 'reports.view', 'food.view'], LIST());
    for (const code of ['food.skipped_release_steps', 'food.facility_repairs', 'food.instruments_no_schedule']) {
      expect(el.querySelector(`a[href="/reports/compliance/${code}"]`), code).not.toBeNull();
    }
    expect(el.querySelector('a[href="/food/settings"]')).not.toBeNull();
  });

  it('FDA15_GivenTheSettings_WhenADraftIsSaved_ThenPutWithTheBooleanAndTheOperationId', async () => {
    const { el, harness, http, flushAll } = await open('/food/settings', ['food.view', 'configuration.edit'], LIST());
    const sec = el.querySelector('[data-setting="food.release_verification_required"]') as HTMLElement;
    expect(sec).not.toBeNull();
    // the fixed order: release verification first
    expect(el.querySelector('[data-setting]')!.getAttribute('data-setting')).toBe('food.release_verification_required');
    const sel = sec.querySelector('select') as HTMLSelectElement;
    sel.value = 'true';
    sel.dispatchEvent(new Event('change'));
    const reason = sec.querySelector('textarea') as HTMLTextAreaElement;
    reason.value = 'Two-person release on line 3';
    reason.dispatchEvent(new Event('input'));
    harness.detectChanges();
    (sec.querySelector('form button[type="submit"]') as HTMLButtonElement).click();
    await tick();
    const req = http.expectOne((r) => r.method === 'PUT' && path(r) === '/api/v1/food/settings/food.release_verification_required');
    expect(req.request.headers.has('X-Client-Operation-Id')).toBe(true);
    expect(req.request.body).toEqual(expect.objectContaining({ siteId: 's1', value: true, reason: 'Two-person release on line 3' }));
    req.flush({ ...DRAFT });
    await flushAll();
  });

  it('FDA15_GivenADraft_WhenTheDrafterApproves_ThenTheSecondPersonSentence', async () => {
    const { el, harness, http } = await open('/food/settings', ['food.view', 'configuration.edit'], LIST([DRAFT]));
    const btn = [...el.querySelectorAll('[data-draft="d1"] button')].find((b) => /Approve/.test(text(b))) as HTMLButtonElement;
    expect(btn).toBeTruthy();
    btn.click();
    await tick();
    const req = http.expectOne((r) => r.method === 'POST' && path(r) === '/api/v1/food/settings/d1/approve');
    expect(req.request.headers.has('X-Client-Operation-Id')).toBe(true);
    req.flush({ code: 'approver_must_differ', detail: 'server words' }, { status: 409, statusText: 'x' });
    for (let i = 0; i < 4; i++) { await tick(); harness.detectChanges(); }
    const refused = el.querySelector('[data-testid="setting-refused"]');
    expect(text(refused)).toBe((food['settings'] as Record<string, string>)['approverMustDiffer']);
  });

  it('FDA15_GivenViewOnly_ThenNoDraftForm', async () => {
    const { el } = await open('/food/settings', ['food.view'], LIST([DRAFT]));
    expect(el.querySelector('[data-setting="food.release_verification_required"]')).not.toBeNull();
    expect(el.querySelector('form[data-ww-form^="food-setting-"]')).toBeNull();
  });
});
