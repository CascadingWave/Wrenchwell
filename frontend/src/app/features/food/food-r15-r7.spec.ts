import { Component, Type } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { ApiError } from '../../core/api';
import { Session } from '../../core/session';
import * as strings from '../../core/strings/food';
import * as assetList from '../assets/asset-list';
import * as calR7 from '../parts/cal-r7';
import { ScanPage } from '../labels/scan';
import { WoStepPanel } from '../work-orders/wo-step-panel';
import * as foodR7 from './food-r7';
import foodRoutesDefault from './food.routes';

/**
 * Run 15 R7 frontend (Pack D Food F2 R7; FDA-31, FDA-32, FDA-34, FDA-36, FDA-40, FDA-41, FDA-42; spec 4.1, 4.2, 4.6, 4.7, 4.8, 4.9), written red
 * first. Synthetic data only. CONTRACT (looked up by name so the spec compiles before the code exists):
 * - food-r7.ts scanChips(result) -> [{code,label}] (calibration status in words, "Clean-and-release pending"); foodR7Text(x) readable texts of
 *   draft_not_offered, reclassify_not_allowed, record_sealed_regulated, pack_not_active, review_completed_by_record, finding_text_required;
 *   reclassifyTarget(code); reclassifyErrors(reason) (10 to 1000); isFoodReviewTask(t); reviewOutcomeText(o).
 * - FoodSourceOffers (inputs sourceKind, sourceId, offers): "Start a corrective action" / "Start a correction"; a confirm dialog naming the type;
 *   POST /pack-records/draft-from only after the confirm, then the new record opens; "Records opened from this" from GET /pack-records/by-source.
 * - FoodRecordPanel (input record): Reclassify (food.reclassify; the two types only; reason required) POST /pack-records/{id}/reclassify.
 * - food.routes 'reviews': the Food review tasks; "Record the review" POST /food/review-tasks/{id}/record, then the record opens to sign.
 * - pack-detail: 409 record_sealed_regulated with addendumPath shows "Add a dated addendum"; a signature answer's warnings[] are shown.
 * - scan: an in-service instrument with a status to read stays on the scan page with the chip row.
 * - parts/cal-r7.ts: CalSendOut (input assetId) POST /inventory/calibration/instruments/{id}/send-out; certificateErrors; calR7Text; sendOutErrors.
 * - assets/asset-list: AssetFilters.controlType, CONTROL_TYPES, assetQuery attr=control_type:<value>.
 */
type Fn = (...args: unknown[]) => unknown;
const f7 = foodR7 as unknown as Record<string, unknown>;
const c7 = calR7 as unknown as Record<string, unknown>;
const al = assetList as unknown as Record<string, unknown>;
const fn = (m: Record<string, unknown>, name: string) => {
  const x = m[name];
  expect(typeof x, name).toBe('function');
  return x as Fn;
};
const food = (strings as unknown as { food: Record<string, Record<string, unknown>> }).food;
const r7 = () => (food['r7'] ?? {}) as Record<string, Record<string, string>> & Record<string, string>;

const SITE = { id: 's1', name: 'Plant 1', shortCode: 'P1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const path = (r: { url: string }) => r.url.split('?')[0];
const tick = (ms = 0) => new Promise((r) => setTimeout(r, ms));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
const buttonsIn = (root: ParentNode, name: RegExp) => [...root.querySelectorAll('button')].filter((b) => name.test(text(b))) as HTMLButtonElement[];

@Component({ template: '<p>blank</p>' })
class Blank {}

function signIn(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Dana Whitfield', email: 'dana@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, allSitesPermissions: permissions, sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  } as never);
  TestBed.inject(Session).siteId.set('s1');
}

async function request(http: HttpTestingController, url: string, method = 'GET', h?: { detectChanges(): void }): Promise<TestRequest> {
  for (let i = 0; i < 80; i++) {
    const found = http.match((r) => path(r) === url && r.method === method);
    if (found.length) return found[found.length - 1];
    await tick();
    h?.detectChanges();
  }
  throw new Error(`no ${method} request to ${url}`);
}

/** A component on its own (routes: everything else is a blank page). */
async function mount<T>(cmp: Type<T> | undefined, inputs: Record<string, unknown>, permissions: string[]) {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: '**', component: Blank }])] });
  signIn(permissions);
  expect(cmp, 'the component exists').toBeTruthy();
  const fx = TestBed.createComponent(cmp as Type<T>);
  for (const [k, v] of Object.entries(inputs)) fx.componentRef.setInput(k, v);
  fx.detectChanges();
  await tick();
  fx.detectChanges();
  const http = TestBed.inject(HttpTestingController);
  const settle = async () => { for (let i = 0; i < 6; i++) { await tick(); fx.detectChanges(); } };
  return { fx, el: fx.nativeElement as HTMLElement, http, settle, router: TestBed.inject(Router) };
}

function type(el: HTMLInputElement | HTMLTextAreaElement | HTMLSelectElement, value: string): void {
  el.value = value;
  el.dispatchEvent(new Event(el.tagName === 'SELECT' ? 'change' : 'input', { bubbles: true }));
  if (el.tagName !== 'SELECT') el.dispatchEvent(new Event('change', { bubbles: true }));
}

// ------------------------------------------------------------------------------------------------ strings and models

describe('Run 15 R7 Food strings and models (FDA-31, FDA-36, FDA-40, FDA-41, FDA-42)', () => {
  it('FDA31_GivenTheStrings_ThenAnR7SectionAndNoBannedWord', () => {
    expect(food['r7'], 'the r7 strings').toBeTruthy();
    const all = JSON.stringify(food).toLowerCase();
    for (const w of ['audit ready', 'compliant', 'complies', 'meets part 117', 'meets part 11', 'certified', 'fda approved']) expect(all).not.toContain(w);
  });

  it('FDA31_GivenScanStatus_ThenWordsNeverColourAlone', () => {
    const chips = fn(f7, 'scanChips');
    const labels = (x: unknown) => (chips(x) as { label: string }[]).map((c) => c.label);
    expect(labels({ calibrationStatus: 'overdue', releasePending: true })).toEqual(['Calibration overdue', 'Clean-and-release pending']);
    expect(labels({ calibrationStatus: 'current' })).toEqual(['Calibration in date']);
    expect(labels({ calibrationStatus: 'due_soon', releasePending: false })).toEqual(['Calibration due soon']);
    expect(labels({ calibrationStatus: 'never', releasePending: null })).toEqual(['Not calibrated yet']);
    expect(labels({})).toEqual([]);
  });

  it('FDA41_FDA40_GivenTheRefusalCodes_ThenReadableTexts', () => {
    const t = fn(f7, 'foodR7Text');
    for (const code of ['draft_not_offered', 'reclassify_not_allowed', 'record_sealed_regulated', 'pack_not_active', 'review_completed_by_record', 'finding_text_required']) {
      const s = t(new ApiError(code === 'record_sealed_regulated' || code === 'pack_not_active' || code === 'review_completed_by_record' ? 409 : 422, null, { code, detail: 'server words' }));
      expect(typeof s, code).toBe('string');
      expect(s).not.toBe('server words');
      expect((s as string).length).toBeGreaterThan(10);
    }
    expect(t(new ApiError(422, null, { code: 'something_else' }))).toBeNull();
  });

  it('FDA40_GivenReclassify_ThenTheOtherTypeAndAReasonOf10To1000', () => {
    const target = fn(f7, 'reclassifyTarget');
    expect(target('fda_correction')).toBe('fda_corrective_action');
    expect(target('fda_corrective_action')).toBe('fda_correction');
    expect(target('food_broken_part')).toBeNull();
    const errs = fn(f7, 'reclassifyErrors');
    expect(Object.keys(errs('short') as object)).toEqual(['reason']);
    expect(errs('A reason long enough')).toEqual({});
    expect(Object.keys(errs('x'.repeat(1001)) as object)).toEqual(['reason']);
  });

  it('FDA36_GivenReviewTasks_ThenFoodTasksAndOutcomeWords', () => {
    const isFood = fn(f7, 'isFoodReviewTask');
    expect(isFood({ templateCode: 'food.review_correction' })).toBe(true);
    expect(isFood({ templateCode: 'safety.review_permit' })).toBe(false);
    const out = fn(f7, 'reviewOutcomeText');
    expect(out('reviewed')).toBe('Reviewed');
    expect(out('finding')).toBe('Finding recorded');
  });
});

// ------------------------------------------------------------------------------------------------ scan (FDA-31)

describe('Run 15 R7 scan status chips (FDA-31)', () => {
  const RESULT = { assetId: 'a7', shortCode: 'TH0007', tag: 'TH-07', name: 'Probe thermometer', status: 'in_service', locationPath: 'Plant 1 / Line 2', matchedBy: 'short_code',
    reprintRecommended: false, holds: [], procedures: [], outOfServiceReason: null, outOfServiceSince: null, packFlags: [{ code: 'food.food_contact_surface', label: 'Food contact surface' }] };

  async function scan(answer: unknown) {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'a/:code', component: ScanPage }, { path: 'assets/:id', component: Blank }])],
    });
    signIn(['assets.view']);
    const http = TestBed.inject(HttpTestingController);
    const h = await RouterTestingHarness.create();
    void h.navigateByUrl('/a/TH0007');
    (await request(http, '/api/v1/scan/resolve')).flush(answer as object);
    for (let i = 0; i < 6; i++) { await tick(); h.detectChanges(); }
    return { el: h.fixture.nativeElement as HTMLElement, http };
  }

  it('FDA31_GivenAnOverdueInstrumentWithReleasePending_ThenTheScanPageStaysWithTheChipRow', async () => {
    const { el } = await scan({ ...RESULT, calibrationStatus: 'overdue', releasePending: true });
    expect(TestBed.inject(Router).url).toBe('/a/TH0007');
    const row = el.querySelector('[data-testid="scan-status-chips"]');
    expect(row, 'the chip row').not.toBeNull();
    expect(text(row)).toContain('Calibration overdue');
    expect(text(row)).toContain('Clean-and-release pending');
    expect([...el.querySelectorAll('a')].some((a) => a.getAttribute('href') === '/assets/a7'), 'Open asset').toBe(true);
  });

  it('FDA31_NegativeControl_GivenCalibrationInDateAndNoRelease_ThenTheAssetOpensAtOnce', async () => {
    await scan({ ...RESULT, calibrationStatus: 'current', releasePending: false });
    expect(TestBed.inject(Router).url).toBe('/assets/a7');
  });
});

// ------------------------------------------------------------------------------------------------ draft-from offers (FDA-41)

describe('Run 15 R7 draft from a source after a person confirms (FDA-41)', () => {
  const OFFERS = [
    { recordTypeCode: 'fda_corrective_action', label: 'Corrective action', draftFromUrl: '/api/v1/pack-records/draft-from' },
    { recordTypeCode: 'fda_correction', label: 'Correction', draftFromUrl: '/api/v1/pack-records/draft-from' },
  ];
  const BY_SOURCE = { items: [{ id: 'pr7', recordTypeCode: 'fda_correction', recordTypeName: 'Correction', title: 'COR-7', status: 'open', siteId: 's1',
    linkKind: 'work_order_step', role: 'trigger', createdAt: '2026-11-30T15:00:00Z' }] };
  const offers = () => mount(f7['FoodSourceOffers'] as Type<unknown>, { sourceKind: 'step', sourceId: 'st1', offers: OFFERS }, ['pack_records.view', 'pack_records.create']);

  it('FDA41_GivenOffers_WhenStartIsPressed_ThenAConfirmNamingTheTypeAndNothingIsCreatedYet', async () => {
    const o = await offers();
    const bs = await request(o.http, '/api/v1/pack-records/by-source');
    expect(bs.request.params.get('kind')).toBe('step');
    expect(bs.request.params.get('id')).toBe('st1');
    bs.flush({ items: [] });
    await o.settle();
    expect(buttonsIn(o.el, /^Start a correction$/).length).toBe(1);
    buttonsIn(o.el, /^Start a corrective action$/)[0].click();
    await o.settle();
    const dlg = o.el.querySelector('[role="dialog"]');
    expect(dlg, 'the confirm dialog').not.toBeNull();
    expect(text(dlg)).toContain('Corrective action');
    expect(o.http.match((r) => r.method === 'POST').length, 'nothing created before the confirm').toBe(0);
    buttonsIn(dlg!, /^Cancel$/)[0].click();
    await o.settle();
    expect(o.el.querySelector('[role="dialog"]')).toBeNull();
    expect(o.http.match((r) => r.method === 'POST').length, 'nothing created after cancel').toBe(0);
  });

  it('FDA41_GivenTheConfirm_ThenDraftFromWithTheOperationIdAndTheNewRecordOpens', async () => {
    const o = await offers();
    (await request(o.http, '/api/v1/pack-records/by-source')).flush({ items: [] });
    await o.settle();
    buttonsIn(o.el, /^Start a corrective action$/)[0].click();
    await o.settle();
    buttonsIn(o.el.querySelector('[role="dialog"]')!, /^Create the draft$/)[0].click();
    await o.settle();
    const post = await request(o.http, '/api/v1/pack-records/draft-from', 'POST');
    expect(post.request.headers.has('X-Client-Operation-Id')).toBe(true);
    expect(post.request.body).toEqual(expect.objectContaining({ sourceKind: 'step', sourceId: 'st1', recordTypeCode: 'fda_corrective_action' }));
    expect(typeof post.request.body.clientRecordKey).toBe('string');
    post.flush({ id: 'pr9', recordTypeCode: 'fda_corrective_action', status: 'draft', siteId: 's1', sourceRef: 'draft:step:st1:fda_corrective_action', sourceKind: 'step',
      sourceId: 'st1', created: true }, { status: 201, statusText: 'Created' });
    await o.settle();
    expect(o.router.url).toBe('/records/pack/fda_corrective_action/pr9');
  });

  it('FDA41_GivenDraftNotOffered_ThenAReadableRefusal', async () => {
    const o = await offers();
    (await request(o.http, '/api/v1/pack-records/by-source')).flush({ items: [] });
    await o.settle();
    buttonsIn(o.el, /^Start a correction$/)[0].click();
    await o.settle();
    buttonsIn(o.el.querySelector('[role="dialog"]')!, /^Create the draft$/)[0].click();
    await o.settle();
    (await request(o.http, '/api/v1/pack-records/draft-from', 'POST')).flush({ code: 'draft_not_offered', detail: 'server words' }, { status: 422, statusText: 'x' });
    await o.settle();
    const alert = o.el.querySelector('[role="alert"]');
    expect(text(alert)).toContain(r7()['codes']['draft_not_offered']);
  });

  it('FDA41_GivenRecordsOpenedFromTheSource_ThenTheyAreListedWithLinks', async () => {
    const o = await offers();
    (await request(o.http, '/api/v1/pack-records/by-source')).flush(BY_SOURCE);
    await o.settle();
    expect(text(o.el)).toContain('Records opened from this');
    const a = [...o.el.querySelectorAll('a')].find((x) => x.getAttribute('href') === '/records/pack/fda_correction/pr7');
    expect(a, 'the link to the record').toBeTruthy();
    expect(text(a)).toContain('COR-7');
  });

  it('FDA41_GivenAFailedStepWithOffers_ThenTheStepPanelShowsTheButtons', async () => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: '**', component: Blank }])] });
    signIn(['work_orders.view', 'checklists.execute', 'pack_records.view', 'pack_records.create']);
    const fx = TestBed.createComponent(WoStepPanel);
    fx.componentRef.setInput('workOrderId', 'wo1');
    fx.componentRef.setInput('status', 'in_progress');
    fx.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    (await request(http, '/api/v1/work-orders/wo1/steps')).flush({ progress: { done: 2, total: 2 }, groups: [{ steps: [
      { id: 'st1', sequence: 1, stepType: 'check', label: 'Seal intact', required: true, result: 'failed', rowVersion: 1, offers: OFFERS },
      { id: 'st2', sequence: 2, stepType: 'check', label: 'Guard fitted', required: true, result: 'passed', rowVersion: 1, offers: [] },
    ] }] });
    for (let i = 0; i < 6; i++) { await tick(); fx.detectChanges(); }
    const el = fx.nativeElement as HTMLElement;
    expect(buttonsIn(el, /^Start a corrective action$/).length).toBe(1);
    const bs = http.match((r) => path(r) === '/api/v1/pack-records/by-source');
    expect(bs.length, 'by-source is asked for the step with offers only').toBe(1);
    expect(bs[0].request.params.get('id')).toBe('st1');
  });
});

// ------------------------------------------------------------------------------------------------ reclassify (FDA-40)

describe('Run 15 R7 reclassify (FDA-40)', () => {
  const REC = { id: 'pr1', recordTypeCode: 'fda_correction', recordTypeName: 'Correction', siteId: 's1', assetId: null, title: 'COR-1', status: 'open',
    fields: { what_found: 'Loose guard' }, recordVersion: 1, rowVersion: 1, closedAt: null, sealedRegulated: false, addenda: [], signatures: [], layout: null };
  const panel = (perms: string[], rec: unknown = REC) => mount(f7['FoodRecordPanel'] as Type<unknown>, { record: rec }, perms);

  it('FDA40_GivenFoodReclassify_WhenTheReasonIsMissing_ThenAnErrorAndNoPost', async () => {
    const o = await panel(['pack_records.view', 'food.reclassify']);
    for (const r of o.http.match((x) => x.method === 'GET')) r.flush({ items: [] });
    await o.settle();
    buttonsIn(o.el, /^Reclassify$/)[0].click();
    await o.settle();
    const dlg = o.el.querySelector('[role="dialog"]')!;
    expect(text(dlg)).toContain('Corrective action');
    (dlg.querySelector('form') as HTMLFormElement).dispatchEvent(new Event('submit', { cancelable: true }));
    await o.settle();
    expect(text(dlg)).toContain(r7()['reclassify']['reasonRequired']);
    expect(o.http.match((r) => r.method === 'POST').length).toBe(0);
  });

  it('FDA40_GivenAReason_ThenReclassifyWithTheOperationIdAndTheNewRecordOpens', async () => {
    const o = await panel(['pack_records.view', 'food.reclassify']);
    for (const r of o.http.match((x) => x.method === 'GET')) r.flush({ items: [] });
    await o.settle();
    buttonsIn(o.el, /^Reclassify$/)[0].click();
    await o.settle();
    const dlg = o.el.querySelector('[role="dialog"]')!;
    type(dlg.querySelector('textarea') as HTMLTextAreaElement, 'Found on three lines, not one');
    await o.settle();
    (dlg.querySelector('form') as HTMLFormElement).dispatchEvent(new Event('submit', { cancelable: true }));
    await o.settle();
    const post = await request(o.http, '/api/v1/pack-records/pr1/reclassify', 'POST');
    expect(post.request.headers.has('X-Client-Operation-Id')).toBe(true);
    expect(post.request.body).toEqual(expect.objectContaining({ toRecordType: 'fda_corrective_action', reason: 'Found on three lines, not one' }));
    expect(typeof post.request.body.clientOperationKey).toBe('string');
    post.flush({ id: 'pr2', recordTypeCode: 'fda_corrective_action', status: 'draft', siteId: 's1', sourceRef: 'reclassify:pr1', sourceKind: null, sourceId: null, created: true });
    await o.settle();
    expect(o.router.url).toBe('/records/pack/fda_corrective_action/pr2');
  });

  it('FDA40_NegativeControl_GivenNoFoodReclassifyOrAnotherType_ThenNoReclassify', async () => {
    const o = await panel(['pack_records.view']);
    for (const r of o.http.match((x) => x.method === 'GET')) r.flush({ items: [] });
    await o.settle();
    expect(buttonsIn(o.el, /^Reclassify$/).length).toBe(0);
    TestBed.resetTestingModule();
    const p = await panel(['pack_records.view', 'food.reclassify'], { ...REC, recordTypeCode: 'food_broken_part' });
    for (const r of p.http.match((x) => x.method === 'GET')) r.flush({ items: [] });
    await p.settle();
    expect(buttonsIn(p.el, /^Reclassify$/).length).toBe(0);
  });
});

// ------------------------------------------------------------------------------------------------ pack record detail: sealed and warnings (FDA-42, FDA-36)

describe('Run 15 R7 pack record detail (FDA-42, FDA-36)', () => {
  const TYPE = { code: 'fda_correction', name: 'Correction', regulated: true, levelNow: 'simple', packCode: 'food',
    statuses: [{ code: 'open', label: 'Open', closing: false }, { code: 'closed', label: 'Closed', closing: true }],
    fields: [{ code: 'what_found', label: 'What was found', kind: 'text', required: true, scale: null, choices: null }] };
  const RECORD = { id: 'pr1', recordTypeCode: 'fda_correction', recordTypeName: 'Correction', siteId: 's1', siteName: 'Plant 1', assetId: null, title: 'COR-1', status: 'open',
    fields: { what_found: 'Loose guard' }, recordVersion: 2, rowVersion: 3, closedAt: null, sealedRegulated: false, addenda: [], signatures: [] };
  const POLICY = { level: 'simple', requires: ['credential'], componentsRequired: 1, signerName: 'Dana Whitfield', recordVersion: 2, recordTitle: 'COR-1',
    meanings: [{ code: 'reviewed', label: 'Reviewed' }] };
  const TABLE: Record<string, unknown> = {
    '/api/v1/pack-records/types': [TYPE], '/api/v1/sites': [SITE], '/api/v1/pack-records/pr1': RECORD, '/api/v1/pack-records/pr1/signature-slots': { items: [] },
    '/api/v1/pack-records/pr1/signatures': { items: [] }, '/api/v1/pack-records/pr1/signatures/pending': { items: [] },
    '/api/v1/pack-records/pr1/signature-policy': POLICY, '/api/v1/pack-records/by-source': { items: [] },
  };

  async function openDetail(perms: string[]) {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
        { path: 'records/pack/:typeCode/:id', loadComponent: () => import('../pack-records/pack-detail').then((m) => m.PackDetailPage) }, { path: '**', component: Blank }])],
    });
    signIn(perms);
    const http = TestBed.inject(HttpTestingController);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/records/pack/fda_correction/pr1');
    const pump = async (n = 8) => {
      for (let i = 0; i < n; i++) {
        for (const r of http.match((x) => x.method === 'GET')) r.flush((TABLE[path(r.request)] ?? { items: [] }) as object);
        await tick();
        h.detectChanges();
      }
    };
    await pump();
    await nav;
    await pump(4);
    return { el: h.routeNativeElement as HTMLElement, h, http, pump };
  }

  it('FDA42_GivenASealedRefusalWithAnAddendumPath_ThenAddADatedAddendumIsOffered', async () => {
    const o = await openDetail(['pack_records.view', 'pack_records.edit']);
    (o.el.querySelector('form[data-ww-form="pack-record"]') as HTMLFormElement).dispatchEvent(new Event('submit', { cancelable: true }));
    await o.pump(2);
    (await request(o.http, '/api/v1/pack-records/pr1', 'PATCH')).flush(
      { code: 'record_sealed_regulated', detail: 'This record is sealed.', addendumPath: '/api/v1/pack-records/pr1/addenda' }, { status: 409, statusText: 'Conflict' });
    await o.pump(3);
    const box = o.el.querySelector('[data-testid="pack-sealed-addendum"]');
    expect(box, 'the addendum offer').not.toBeNull();
    expect(buttonsIn(box!, /^Add a dated addendum$/).length).toBe(1);
  });

  it('FDA36_GivenASignatureAnswerWithWarnings_ThenTheWarningsAreShown', async () => {
    const o = await openDetail(['pack_records.view', 'pack_records.sign']);
    buttonsIn(o.el, /^Sign$/)[0].click();
    await o.pump(4);
    const f = o.el.querySelector('form[data-ww-form="pack-sign"]') as HTMLFormElement;
    const sel = f.querySelector('select');
    if (sel) type(sel, 'reviewed');
    else type(f.querySelector('input[type="text"], textarea') as HTMLInputElement, 'Reviewed');
    type(f.querySelector('input[type="password"]') as HTMLInputElement, 'not-a-real-password');
    await o.pump(1);
    f.dispatchEvent(new Event('submit', { cancelable: true }));
    await o.pump(1);
    (await request(o.http, '/api/v1/pack-records/pr1/sign', 'POST')).flush({ id: 'sig1', warnings: ['The signer holds no qualified-individual qualification.'] });
    await o.pump(6);
    const w = o.el.querySelector('[data-testid="pack-sign-warnings"]');
    expect(w, 'the warnings').not.toBeNull();
    expect(text(w)).toContain('The signer holds no qualified-individual qualification.');
  });
});

// ------------------------------------------------------------------------------------------------ Food review tasks (FDA-36)

describe('Run 15 R7 Food review tasks (FDA-36)', () => {
  const TASKS = [
    { id: 't1', templateCode: 'food.review_correction', templateName: 'Review a correction record', siteId: 's1', subjectKind: 'pack_record', subjectId: 'pr1',
      recordLabel: 'COR-1', state: 'open', late: false, dueLocalDate: '2026-12-09', assigneeRoleName: 'Food record reviewer' },
    { id: 't2', templateCode: 'safety.review_permit', templateName: 'Review a permit', siteId: 's1', subjectKind: 'pack_record', subjectId: 'pr2',
      recordLabel: 'PER-2', state: 'open', late: false, dueLocalDate: '2026-12-09' },
  ];

  async function openReviews(perms: string[]) {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'food', children: foodRoutesDefault }, { path: '**', component: Blank }])],
    });
    signIn(perms);
    const http = TestBed.inject(HttpTestingController);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/food/reviews');
    const pump = async (n = 6) => {
      for (let i = 0; i < n; i++) {
        for (const r of http.match((x) => x.method === 'GET')) r.flush(path(r.request) === '/api/v1/reviews/tasks' ? { items: TASKS } : []);
        await tick();
        h.detectChanges();
      }
    };
    await pump();
    await nav;
    await pump(4);
    return { el: h.routeNativeElement as HTMLElement, http, pump };
  }

  it('FDA36_GivenTheFoodRoutes_ThenReviewsIsAGuardedLazyRoute', () => {
    const r = foodRoutesDefault.find((x) => x.path === 'reviews');
    expect(r).toBeTruthy();
    expect(r!.canActivate?.length ?? 0).toBeGreaterThan(0);
    expect(typeof r!.loadComponent).toBe('function');
  });

  it('FDA36_GivenTheQueue_ThenOnlyFoodTasksAndRecordTheReviewOpensTheRecord', async () => {
    const o = await openReviews(['reviews.view', 'pack_records.view', 'pack_records.create']);
    expect(text(o.el)).toContain('COR-1');
    expect(text(o.el)).not.toContain('PER-2');
    buttonsIn(o.el, /^Record the review$/)[0].click();
    await o.pump(2);
    const post = await request(o.http, '/api/v1/food/review-tasks/t1/record', 'POST');
    expect(post.request.headers.has('X-Client-Operation-Id')).toBe(true);
    post.flush({ id: 'pr5', recordTypeCode: 'fda_record_review', status: 'open', siteId: 's1', sourceRef: 'review_task:t1', sourceKind: null, sourceId: null, created: true },
      { status: 201, statusText: 'Created' });
    await o.pump(2);
    expect(TestBed.inject(Router).url).toBe('/records/pack/fda_record_review/pr5');
  });
});

// ------------------------------------------------------------------------------------------------ calibration (FDA-32)

describe('Run 15 R7 calibration send-out and certificate (FDA-32)', () => {
  it('FDA32_GivenCertificateDates_ThenExpiryNotBeforeTheDate', () => {
    const errs = fn(c7, 'certificateErrors');
    expect(Object.keys(errs('2026-11-10', '2026-11-01') as object)).toEqual(['certificateExpiry']);
    expect(errs('2026-11-01', '2027-11-01')).toEqual({});
    expect(errs('', '')).toEqual({});
  });

  it('FDA32_GivenTheNewCodes_ThenReadableTexts', () => {
    const t = fn(c7, 'calR7Text');
    for (const code of ['certificate_dates_invalid', 'certificate_required', 'certificate_dates_required', 'not_an_instrument']) {
      const s = t(new ApiError(422, null, { code, detail: 'server words' }));
      expect(typeof s, code).toBe('string');
      expect(s).not.toBe('server words');
    }
    expect(t(new ApiError(422, null, { code: 'other' }))).toBeNull();
  });

  it('FDA32_GivenTheSendOutForm_ThenVendor2To200AndNoteUpTo500', () => {
    const errs = fn(c7, 'sendOutErrors');
    expect(Object.keys(errs({ vendor: 'A', expectedBack: '', note: '' }) as object)).toEqual(['vendor']);
    expect(errs({ vendor: 'Acme Metrology', expectedBack: '2026-12-15', note: '' })).toEqual({});
    expect(Object.keys(errs({ vendor: 'Acme Metrology', expectedBack: '', note: 'x'.repeat(501) }) as object)).toEqual(['note']);
  });

  it('FDA32_GivenSendToAVendor_ThenPostWithTheOperationIdAndTheAnswerInWords', async () => {
    const o = await mount(c7['CalSendOut'] as Type<unknown>, { assetId: 'a1' }, ['inventory.view', 'inventory.edit']);
    buttonsIn(o.el, /^Send to a vendor$/)[0].click();
    await o.settle();
    const dlg = o.el.querySelector('[role="dialog"]')!;
    expect(dlg, 'the send-out dialog').not.toBeNull();
    const inputs = [...dlg.querySelectorAll('input, textarea')] as HTMLInputElement[];
    type(inputs.find((i) => i.type === 'text')!, 'Acme Metrology');
    type(inputs.find((i) => i.type === 'date')!, '2026-12-15');
    type(dlg.querySelector('textarea')!, 'Annual certificate');
    await o.settle();
    (dlg.querySelector('form') as HTMLFormElement).dispatchEvent(new Event('submit', { cancelable: true }));
    await o.settle();
    const post = await request(o.http, '/api/v1/inventory/calibration/instruments/a1/send-out', 'POST');
    expect(post.request.headers.has('X-Client-Operation-Id')).toBe(true);
    expect(post.request.body).toEqual({ vendor: 'Acme Metrology', expectedBack: '2026-12-15', note: 'Annual certificate' });
    post.flush({ assetId: 'a1', status: 'out_of_service', reasonKey: 'at_vendor', vendor: 'Acme Metrology', expectedBack: '2026-12-15', statusEventId: 'e1', started: true });
    await o.settle();
    expect(text(o.el)).toContain('Acme Metrology');
    expect(o.el.querySelector('[role="dialog"]')).toBeNull();
  });

  it('FDA32_NegativeControl_GivenNoInventoryEdit_ThenNoSendOut', async () => {
    const o = await mount(c7['CalSendOut'] as Type<unknown>, { assetId: 'a1' }, ['inventory.view']);
    expect(buttonsIn(o.el, /^Send to a vendor$/).length).toBe(0);
  });
});

// ------------------------------------------------------------------------------------------------ asset list attribute filter (FDA-34)

describe('Run 15 R7 asset list control type filter (FDA-34)', () => {
  it('FDA34_GivenAControlType_ThenTheAttrFilterIsSent', () => {
    expect(al['CONTROL_TYPES']).toEqual(['process', 'allergen', 'sanitation', 'other']);
    const empty = fn(al, 'emptyFilters')() as Record<string, unknown>;
    expect(empty['controlType']).toBe('');
    const q = fn(al, 'assetQuery');
    expect((q({ ...empty, controlType: 'allergen' }, 1, 25) as Record<string, unknown>)['attr']).toBe('control_type:allergen');
    expect((q(empty, 1, 25) as Record<string, unknown>)['attr']).toBeNull();
  });
});
