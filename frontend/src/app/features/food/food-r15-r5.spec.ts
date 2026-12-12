import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Type } from '@angular/core';
import { Route, provideRouter } from '@angular/router';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';
import * as models from './food-models';
import * as pages from './broken-parts';
import * as strings from '../../core/strings/food';
import foodRoutesDefault from './food.routes';

/**
 * Run 15 R5 frontend (Pack D Food F2 R5; spec 4.1, 4.7, 4.9), written red first. Synthetic data only.
 * CONTRACT (helpers of food-models.ts, looked up by name so the spec compiles before they exist):
 * - FOOD_NOTICE = 'food_applicability'; FOOD_REPORTS: the three report codes food.unclassified_assets, food.part_warnings, food.part_approvals,
 *   each with route '/reports/compliance/<code>'.
 * - foodNoticeOf(list): the notice with code food_applicability of GET /packs/notices, else null.
 * - noticeGroups(notice): [{code:'statement', items}, {code:'not_read', items}] with empty groups left out.
 * - brokenPartErrors(v): {siteId?, assetId?, part?, kind?, note?}: site and asset required, part 3 to 200 trimmed, kind broken|missing, note at most 500.
 * - brokenPartBody(v, zone): {siteId, assetId, part (trimmed), kind, workOrderId (or null), note (trimmed or null), occurredAt (ISO of the site-local
 *   time, or null when blank), clientRecordKey}.
 * - offerText(offer): a readable line for each offer; corrective_action_draft available false says it is not available yet.
 * Pages (broken-parts.ts): BrokenPartNewPage posts /api/v1/food/broken-parts with X-Client-Operation-Id and then shows the offers, the
 * corrective action draft only as a disabled hint (nothing is created). BrokenPartListPage lists GET /food/broken-parts?siteId=.
 * Routes: app.routes has ONE lazy 'food' parent; food.routes default export has '', 'notice', 'broken-parts', 'broken-parts/new', 'broken-parts/:id'.
 */
type Fn = (...args: unknown[]) => unknown;
const m = models as unknown as Record<string, unknown>;
const fn = (name: string) => m[name] as Fn;
const p = pages as unknown as Record<string, Type<unknown> | undefined>;

const SITE = { id: 's1', name: 'Plant 1', shortCode: 'P1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Dana Whitfield', email: 'dana@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions,
    sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  } as never);
  TestBed.inject(Session).siteId.set('s1');
}

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = () => new Promise((r) => setTimeout(r, 0));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

async function request(http: HttpTestingController, url: string, method = 'GET', h?: { detectChanges(): void }): Promise<TestRequest> {
  for (let i = 0; i < 80; i++) {
    const found = http.match((r) => path(r) === url && r.method === method);
    if (found.length) return found[found.length - 1];
    await tick();
    h?.detectChanges();
  }
  throw new Error(`no ${method} request to ${url}`);
}

const NOTICE = {
  packId: 'pk1', packCode: 'food', packName: 'Food', code: 'food_applicability', version: 1, effectiveFrom: '2026-11-30', citation: '21 CFR 117 as retrieved',
  textStatus: 'placeholder', body: null, confirmed: false, contentVersion: '1.0.0',
  statements: [
    { code: 'a', text: 'The product records, calculates and reminds.', counselToConfirm: true, group: 'statement' },
    { code: 'b', text: 'Not read when this structure was built: the definitions.', counselToConfirm: true, group: 'not_read' },
  ],
};

const RECORD = {
  id: 'r1', recordTypeCode: 'food_broken_part', siteId: 's1', assetId: 'a1', assetTag: 'FL-001', part: 'Guard clip', kind: 'broken', status: 'open', workOrderId: null,
  note: null, occurredAt: '2027-01-05T15:00:00Z', sourceRef: 'k1', createdAt: '2027-01-05T15:01:00Z', createdBy: 'u-me',
  offers: [{ kind: 'corrective_action_draft', requiresConfirm: true, available: false }],
};

describe('Run 15 R5 Food helpers (FDA-01, FDA-11)', () => {
  it('FDA01_GivenNotices_WhenPicked_ThenTheFoodNoticeAndItsGroups', () => {
    expect(m['FOOD_NOTICE']).toBe('food_applicability');
    expect((fn('foodNoticeOf')([{ ...NOTICE, code: 'other' }, NOTICE]) as { code: string }).code).toBe('food_applicability');
    expect(fn('foodNoticeOf')([{ ...NOTICE, code: 'other' }])).toBeNull();
    const groups = fn('noticeGroups')(NOTICE) as { code: string; items: unknown[] }[];
    expect(groups.map((g) => g.code)).toEqual(['statement', 'not_read']);
    expect((fn('noticeGroups')({ ...NOTICE, statements: [NOTICE.statements[0]] }) as unknown[]).length).toBe(1);
  });

  it('FDA01_GivenReports_ThenTheThreeCodesWithTheirReportRoutes', () => {
    const reports = m['FOOD_REPORTS'] as { code: string; route: string }[];
    expect(reports.map((r) => r.code)).toEqual(['food.unclassified_assets', 'food.part_warnings', 'food.part_approvals']);
    for (const r of reports) expect(r.route).toBe(`/reports/compliance/${r.code}`);
  });

  it('FDA11_GivenFormValues_WhenChecked_ThenSiteAssetPartKindAndNoteRules', () => {
    const ok = { siteId: 's1', assetId: 'a1', part: 'Guard clip', kind: 'broken', note: '' };
    expect(fn('brokenPartErrors')(ok)).toEqual({});
    const bad = fn('brokenPartErrors')({ siteId: '', assetId: '', part: ' ab ', kind: '', note: 'x'.repeat(501) }) as Record<string, string>;
    expect(Object.keys(bad).sort()).toEqual(['assetId', 'kind', 'note', 'part', 'siteId']);
    expect(Object.keys(fn('brokenPartErrors')({ ...ok, part: 'x'.repeat(201) }) as object)).toEqual(['part']);
    expect(fn('brokenPartErrors')({ ...ok, part: 'abc', kind: 'missing', note: 'x'.repeat(500) })).toEqual({});
  });

  it('FDA11_GivenFormValues_WhenBuilt_ThenTheContractBody', () => {
    const body = fn('brokenPartBody')(
      { siteId: 's1', assetId: 'a1', part: '  Guard clip ', kind: 'missing', workOrderId: '', note: '  ', occurredAt: '', clientRecordKey: 'k1' }, 'America/Chicago');
    expect(body).toEqual({ siteId: 's1', assetId: 'a1', part: 'Guard clip', kind: 'missing', workOrderId: null, note: null, occurredAt: null, clientRecordKey: 'k1' });
    const timed = fn('brokenPartBody')(
      { siteId: 's1', assetId: 'a1', part: 'Pin', kind: 'broken', workOrderId: 'w1', note: ' seen at start ', occurredAt: '2027-01-05T09:00', clientRecordKey: 'k2' }, 'America/Chicago') as Record<string, unknown>;
    expect(timed['occurredAt']).toBe('2027-01-05T15:00:00.000Z');
    expect(timed['workOrderId']).toBe('w1');
    expect(timed['note']).toBe('seen at start');
  });

  it('FDA11_GivenOffers_ThenReadableLinesAndNotAvailableSaysSo', () => {
    const off = fn('offerText')({ kind: 'corrective_action_draft', requiresConfirm: true, available: false }) as string;
    const on = fn('offerText')({ kind: 'corrective_action_draft', requiresConfirm: true, available: true }) as string;
    expect(typeof off).toBe('string');
    expect(off).not.toBe(on);
    expect(off.toLowerCase()).toContain('not available');
  });

  it('FDA01_GivenStrings_ThenTheFoodStringsExist', () => {
    const s = (strings as unknown as { food: Record<string, unknown> }).food;
    expect(Object.keys(s)).toEqual(expect.arrayContaining(['home', 'broken', 'flags', 'foodGrade', 'adopt']));
  });
});

describe('Run 15 R5 Food routes (FDA-01, spec 4.9)', () => {
  it('FDA01_GivenAppRoutes_ThenOneLazyFoodParent', () => {
    const all: Route[] = [];
    const walk = (rs: Route[]) => rs.forEach((r) => { all.push(r); if (r.children) walk(r.children); });
    walk(appRoutes);
    const food = all.filter((r) => r.path === 'food');
    expect(food.length).toBe(1);
    expect(typeof food[0].loadChildren).toBe('function');
    expect(food[0].component).toBeUndefined();
  });

  it('FDA01_GivenFoodRoutes_ThenHomeNoticeAndTheBrokenPartScreens', () => {
    const paths = foodRoutesDefault.map((r) => r.path);
    expect(paths).toEqual(expect.arrayContaining(['', 'notice', 'broken-parts', 'broken-parts/new', 'broken-parts/:id']));
    expect(paths.indexOf('broken-parts/new')).toBeLessThan(paths.indexOf('broken-parts/:id'));
    for (const r of foodRoutesDefault.filter((x) => !x.redirectTo)) expect(r.canActivate?.length ?? 0).toBeGreaterThan(0);
  });
});

describe('Run 15 R5 broken-part pages (FDA-11)', () => {
  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
    signInAs(['pack_records.view', 'pack_records.create', 'assets.view']);
  });
  afterEach(() => document.querySelectorAll('.cdk-overlay-container').forEach((e) => (e.innerHTML = '')));

  it('FDA11_AC1_GivenTheForm_WhenSaved_ThenPostsWithOperationIdAndShowsTheOfferAsAHintOnly', async () => {
    const page = p['BrokenPartNewPage'];
    expect(page).toBeDefined();
    const http = TestBed.inject(HttpTestingController);
    const f = TestBed.createComponent(page!);
    f.detectChanges();
    const c = f.componentInstance as Record<string, unknown> & { save(): Promise<void>; form: Record<string, unknown> };
    Object.assign(c.form, { siteId: 's1', assetId: 'a1', part: 'Guard clip', kind: 'broken' });
    const saving = c.save();
    const req = await request(http, '/api/v1/food/broken-parts', 'POST', f);
    expect(req.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
    expect(req.request.body).toEqual(expect.objectContaining({ siteId: 's1', assetId: 'a1', part: 'Guard clip', kind: 'broken' }));
    expect(typeof (req.request.body as { clientRecordKey: unknown }).clientRecordKey).toBe('string');
    req.flush(RECORD, { status: 201, statusText: 'Created' });
    await saving;
    for (let i = 0; i < 4; i++) { await tick(); f.detectChanges(); }
    const el = f.nativeElement as HTMLElement;
    const offers = el.querySelector('[data-testid="food-offers"]');
    expect(offers).not.toBeNull();
    const draft = [...el.querySelectorAll('button')].find((b) => /corrective action/i.test(text(b)));
    expect(draft?.disabled).toBe(true);
    expect(http.match((r) => r.method === 'POST' && path(r) !== '/api/v1/food/broken-parts').length).toBe(0);
  });

  it('FDA11_GivenTheList_WhenLoaded_ThenReadsTheSiteListAndShowsEachRecord', async () => {
    const page = p['BrokenPartListPage'];
    expect(page).toBeDefined();
    const http = TestBed.inject(HttpTestingController);
    const f = TestBed.createComponent(page!);
    f.detectChanges();
    const req = await request(http, '/api/v1/food/broken-parts', 'GET', f);
    expect(req.request.params.get('siteId')).toBe('s1');
    req.flush({ items: [RECORD] });
    for (let i = 0; i < 4; i++) { await tick(); f.detectChanges(); }
    expect(text(f.nativeElement as HTMLElement)).toContain('Guard clip');
    expect(text(f.nativeElement as HTMLElement)).toContain('FL-001');
  });
});
