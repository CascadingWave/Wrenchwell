import { Component, Type } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { ApiError } from '../../core/api';
import { Session } from '../../core/session';
import * as strings from '../../core/strings/food';
import { routes as appRoutes } from '../../app.routes';
import { CalAsset } from '../parts/cal-asset';
import { PacketsPage } from '../reports/packets';
import { ComplianceReportPage } from '../reports/compliance';
import { PackSwitchesPage } from '../config/packs';
import * as packs from '../config/packs';
import * as models8 from './food-r8-models';
import * as comp8 from './food-r8';
import foodRoutesDefault from './food.routes';

/**
 * Run 15 R8 frontend (Pack D Food R8; FDA-47, FDA-48, FDA-49, FDA-52, FDA-54, FDA-55, FDA-57; spec 4.1, 4.2, 4.4, 4.6, 4.7, 4.9), written red
 * first. Synthetic data only. CONTRACT (looked up by name so the spec compiles before the code exists):
 * - food.routes 'floor': lazy (loadComponent), guarded; GET /food/floor?siteId= lists the caller's items, each ONE link (one tap) to its screen
 *   (work order, review task, calibration record), overdue in words, a site picker, Refresh (reads again), a Scan link; 404 = Food not on here.
 * - food-r8-models.ts floorLink(item) -> router path; occurrenceRefusal(x) -> {field, text} | null for occurrence_late_reason_required (margin in
 *   words) and occurrence_future_time; blockerKindText(kind) for open_review_task and open_regulated_record; calibrationResultText(v).
 * - pack new (/records/pack/:type/new): the 422 late text shows under the reason field, which takes focus; the future text under the time field.
 * - pack record print: the identity block (facility, address, occurred at and recorded at in site time, performer printed name, initials).
 * - pack detail retention line: the citation of the policy.
 * - food-r8.ts FoodInstrumentPacket (input assetId): POST /exports {kind record_packet, entityType instrument, entityId} with an operation id;
 *   CalAsset shows it for a measuring instrument; the packets list names kind instrument "Instrument".
 * - compliance report detail: definitionVersion beside the formula; cmp_calibration latestResult in words.
 * - packs switch-off: open_review_task and open_regulated_record blockers carry a readable kind and open their screen.
 */
type Fn = (...args: unknown[]) => unknown;
const m8 = models8 as unknown as Record<string, unknown>;
const c8 = comp8 as unknown as Record<string, unknown>;
const pk = packs as unknown as Record<string, unknown>;
const fn = (m: Record<string, unknown>, name: string) => {
  const x = m[name];
  expect(typeof x, name).toBe('function');
  return x as Fn;
};
const food = (strings as unknown as { food: Record<string, unknown> }).food;

const SITE = { id: 's1', name: 'Plant 1', shortCode: 'P1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const SITE2 = { id: 's2', name: 'Plant 2', shortCode: 'P2', city: 'Albany', country: 'US', timeZone: 'America/New_York', status: 'active' };
const path = (r: { url: string }) => r.url.split('?')[0];
const tick = (ms = 0) => new Promise((r) => setTimeout(r, ms));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
const buttonsIn = (root: ParentNode, name: RegExp) => [...root.querySelectorAll('button')].filter((b) => name.test(text(b))) as HTMLButtonElement[];

@Component({ template: '<p>blank</p>' })
class Blank {}

function signIn(permissions: string[], sites = [SITE]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Dana Whitfield', email: 'dana@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, allSitesPermissions: permissions, sites,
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

async function pumpTable(http: HttpTestingController, table: Record<string, unknown>, h?: { detectChanges(): void }, rounds = 8): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) r.flush(table[path(r.request)] as object);
    await tick();
    h?.detectChanges();
  }
}

function routeAt(paths: string[], list: Routes = appRoutes, prefix = ''): { full: string; route: Route } | undefined {
  for (const r of list) {
    const full = [prefix, r.path ?? ''].filter((x) => x !== '').join('/');
    if (paths.includes(full) && (r.loadChildren || r.loadComponent)) return { full, route: r };
    const inner = r.children ? routeAt(paths, r.children, full) : undefined;
    if (inner) return inner;
  }
  return undefined;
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
  return { fx, el: fx.nativeElement as HTMLElement, http, settle };
}

/** A routed page under app.routes' parent (records/pack) or a direct route list. */
async function openAt(url: string, routes: Routes, permissions: string[], table: Record<string, unknown>, sites = [SITE]) {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([...routes, { path: '**', component: Blank }])] });
  signIn(permissions, sites);
  const http = TestBed.inject(HttpTestingController);
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await pumpTable(http, table, h);
  await nav;
  await pumpTable(http, table, h, 6);
  return { el: h.routeNativeElement as HTMLElement, h, http, settle: async () => { for (let i = 0; i < 6; i++) { await tick(); h.detectChanges(); } } };
}

function packRoutes(): Routes {
  const hit = routeAt(['records/pack']);
  return hit ? [{ path: hit.full, loadChildren: hit.route.loadChildren, canActivate: hit.route.canActivate } as Route] : [];
}

function fieldByLabel(root: ParentNode, label: RegExp): HTMLInputElement | HTMLTextAreaElement | null {
  for (const l of [...root.querySelectorAll('label')]) {
    if (!label.test(text(l))) continue;
    const id = l.getAttribute('for');
    const c = id ? (root.querySelector(`[id="${id}"]`) ?? l.ownerDocument.getElementById(id)) : l.querySelector('input, select, textarea');
    if (c) return c as HTMLInputElement;
  }
  return null;
}

function fill(root: ParentNode, label: RegExp, value: string): void {
  const c = fieldByLabel(root, label);
  if (!c) throw new Error(`no field labelled ${label}`);
  c.value = value;
  c.dispatchEvent(new Event('input', { bubbles: true }));
  c.dispatchEvent(new Event('change', { bubbles: true }));
}

// ------------------------------------------------------------------------------------------------ strings and models

describe('Run 15 R8 Food strings and models (FDA-47, FDA-55, FDA-57, FDA-54)', () => {
  it('FDA55_GivenTheStrings_ThenAnR8SectionAndNoBannedWord', () => {
    expect(food['r8'], 'the r8 strings').toBeTruthy();
    const all = JSON.stringify(food).toLowerCase();
    for (const w of ['audit ready', 'compliant', 'complies', 'meets part 117', 'meets part 11', 'certified', 'fda approved']) expect(all).not.toContain(w);
  });

  it('FDA55_GivenFloorItems_ThenEachOpensItsScreen', () => {
    const link = fn(m8, 'floorLink');
    const join = (x: unknown) => (Array.isArray(x) ? x.join('/') : String(x)).replace(/\/+/g, '/');
    expect(join(link({ kind: 'work_order', id: 'w1', link: '/work-orders/w1' }))).toBe('/work-orders/w1');
    expect(join(link({ kind: 'review_task', id: 't1', link: '/review-tasks/t1' }))).toBe('/reviews/t1');
    expect(join(link({ kind: 'calibration_draft', id: 'c1', link: '/inventory/calibration/c1' }))).toBe('/parts/calibration/c1');
  });

  it('FDA47_GivenOccurrenceRefusals_ThenReadableTextsNamingTheField', () => {
    const occ = fn(m8, 'occurrenceRefusal');
    const late = occ(new ApiError(422, null, { code: 'occurrence_late_reason_required', detail: 'server words', field: 'late_reason', lateMarginMinutes: 30 })) as
      { field: string; text: string };
    expect(late.field).toBe('late_reason');
    expect(late.text).toContain('30 minutes');
    expect(late.text).not.toBe('server words');
    const fut = occ(new ApiError(422, null, { code: 'occurrence_future_time', detail: 'server words', field: 'occurred_at' })) as { field: string; text: string };
    expect(fut.field).toBe('occurred_at');
    expect(fut.text.length).toBeGreaterThan(10);
    expect(fut.text).not.toBe('server words');
    expect(occ(new ApiError(422, null, { code: 'something_else' }))).toBeNull();
  });

  it('FDA57_GivenTheNewBlockerKinds_ThenReadableKindAndLink', () => {
    const kind = fn(m8, 'blockerKindText');
    expect(kind('open_review_task')).toBe('Open review task');
    expect(kind('open_regulated_record')).toBe('Open regulated record');
    expect(kind('open_permit')).toBeNull();
    const link = fn(pk, 'blockerLink');
    expect(link({ kind: 'open_review_task', recordType: 'review_task', recordId: 't9', label: 'x', siteId: 's1', since: '' })).toEqual(['/reviews', 't9']);
    expect(link({ kind: 'open_regulated_record', recordType: 'fda_corrective_action', recordId: 'r9', label: 'x', siteId: 's1', since: '' }))
      .toEqual(['/records/pack', 'fda_corrective_action', 'r9']);
  });

  it('FDA54_GivenACalibrationResult_ThenWords', () => {
    const t = fn(m8, 'calibrationResultText');
    expect(t('pass')).toBe('Pass');
    expect(t('fail')).toBe('Fail');
    expect(t('adjusted')).toBe('Adjusted');
    expect(t(null)).toBeNull();
  });
});

// ------------------------------------------------------------------------------------------------ floor view (FDA-55)

describe('Run 15 R8 Food floor view (FDA-55)', () => {
  const ITEMS = [
    { kind: 'work_order', title: 'WO-1001 Sanitize filler 3', id: 'w1', assetId: 'a1', assetTag: 'FIL-3', dueAt: '2026-11-29T15:00:00Z', state: 'work order overdue',
      overdue: true, link: '/work-orders/w1' },
    { kind: 'review_task', title: 'Review a correction record', id: 't1', assetId: null, assetTag: null, dueAt: '2026-12-09T15:00:00Z', state: 'review to do',
      overdue: false, link: '/review-tasks/t1' },
    { kind: 'calibration_draft', title: 'Calibration CAL-7 of THERM-7', id: 'c1', assetId: 'a7', assetTag: 'THERM-7', dueAt: null, state: 'draft, waiting for approval',
      overdue: false, link: '/inventory/calibration/c1' },
  ];
  const VIEW = { siteId: 's1', asOf: '2026-11-30T14:00:00Z', items: ITEMS };

  async function openFloor(answer: unknown = VIEW, status = 200) {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'food', children: foodRoutesDefault }, { path: '**', component: Blank }])],
    });
    signIn(['food.view', 'pack_records.view'], [SITE, SITE2]);
    const http = TestBed.inject(HttpTestingController);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/food/floor');
    const pump = async (n = 6) => {
      for (let i = 0; i < n; i++) {
        for (const r of http.match((x) => x.method === 'GET' && path(x) === '/api/v1/food/floor')) {
          if (status === 200) r.flush(answer as object);
          else r.flush({ code: 'not_found', detail: 'Not found' }, { status, statusText: 'Not Found' });
        }
        await tick();
        h.detectChanges();
      }
    };
    await pump();
    await nav;
    await pump(4);
    return { el: h.routeNativeElement as HTMLElement, http, h, pump };
  }

  it('FDA55_GivenTheFoodRoutes_ThenFloorIsAGuardedLazyRoute', () => {
    const r = foodRoutesDefault.find((x) => x.path === 'floor');
    expect(r).toBeTruthy();
    expect(r!.canActivate?.length ?? 0).toBeGreaterThan(0);
    expect(typeof r!.loadComponent).toBe('function');
  });

  it('FDA55_GivenItems_ThenOneLinkEachOverdueInWordsAndTheSiteAsked', async () => {
    const o = await openFloor();
    const req = o.http.match(() => true);
    expect(req.length).toBe(0);
    const list = o.el.querySelector('[data-testid="food-floor"]') as HTMLElement;
    expect(list, 'the floor list').toBeTruthy();
    const links = [...list.querySelectorAll('a')] as HTMLAnchorElement[];
    expect(links.length).toBe(3);
    expect(links[0].getAttribute('href')).toBe('/work-orders/w1');
    expect(links[1].getAttribute('href')).toBe('/reviews/t1');
    expect(links[2].getAttribute('href')).toBe('/parts/calibration/c1');
    expect(text(links[0])).toContain('WO-1001 Sanitize filler 3');
    expect(text(links[0])).toContain('Overdue');
    expect(text(links[0])).toContain('FIL-3');
    expect(text(links[1])).not.toContain('Overdue');
    expect(text(o.el)).toContain('Scan');
  });

  it('FDA55_GivenRefreshAndAnotherSite_ThenReadAgainForThatSite', async () => {
    const o = await openFloor();
    const seen: string[] = [];
    buttonsIn(o.el, /^Refresh$/)[0].click();
    o.h.detectChanges();
    for (const r of o.http.match((x) => path(x) === '/api/v1/food/floor')) { seen.push(r.request.params.get('siteId') ?? ''); r.flush(VIEW); }
    await o.pump(2);
    const site = o.el.querySelector('select') as HTMLSelectElement;
    expect(site, 'a site picker').toBeTruthy();
    site.value = 's2';
    site.dispatchEvent(new Event('change', { bubbles: true }));
    o.h.detectChanges();
    for (const r of o.http.match((x) => path(x) === '/api/v1/food/floor')) { seen.push(r.request.params.get('siteId') ?? ''); r.flush({ ...VIEW, siteId: 's2', items: [] }); }
    await o.pump(2);
    expect(seen).toEqual(['s1', 's2']);
    expect(text(o.el)).toContain('Nothing is assigned to you at this site');
  });

  it('FDA55_Given404_ThenFoodNotOnHereInWords', async () => {
    const o = await openFloor(null, 404);
    expect(text(o.el)).toContain('Food records are not on at this site');
  });
});

// ------------------------------------------------------------------------------------------------ record quality (FDA-47, FDA-48, FDA-49)

const TYPE_CODE = 'fda_sanitation_test';
const TYPE = {
  code: TYPE_CODE, name: 'Sanitation record (test)', regulated: false, levelNow: 'simple', packCode: 'food', statuses: [{ code: 'open', label: 'Open', closing: false }],
  fields: [
    { code: 'occurred_at', label: 'Occurred at', kind: 'text', required: false, scale: null, choices: null },
    { code: 'late_reason', label: 'Late reason', kind: 'text', required: false, scale: null, choices: null },
  ],
};
const PACK_TABLE = { '/api/v1/pack-records/types': [TYPE], '/api/v1/sites': [SITE], '/api/v1/pack-records': { items: [], total: 0 } };
const PACK_PERMS = ['pack_records.view', 'pack_records.create', 'pack_records.edit', 'pack_records.sign', 'assets.view'];

describe('Run 15 R8 pack record create: occurrence refusals (FDA-47)', () => {
  async function createRefused(body: Record<string, unknown>) {
    const o = await openAt(`/records/pack/${TYPE_CODE}/new`, packRoutes(), PACK_PERMS, PACK_TABLE);
    const f = o.el.querySelector('form[data-ww-form="pack-record-new"]') as HTMLFormElement;
    expect(f, 'the new record form').toBeTruthy();
    fill(f, /^Title/, 'Line 3 sanitation');
    fill(f, /^Occurred at/, '2026-11-30T05:00:00Z');
    await o.settle();
    buttonsIn(f, /^(Create|Save)/)[0].click();
    await o.settle();
    (await request(o.http, '/api/v1/pack-records', 'POST', o.h)).flush({ type: 'urn:x', title: 'Request refused', status: 422, detail: 'server words', ...body },
      { status: 422, statusText: 'Unprocessable Entity' });
    await o.settle();
    await tick(5);
    await o.settle();
    return { ...o, f };
  }

  it('FDA47_GivenLateWithoutReason_ThenTheMarginUnderTheReasonFieldAndFocusThere', async () => {
    const o = await createRefused({ code: 'occurrence_late_reason_required', field: 'late_reason', lateMarginMinutes: 45 });
    const reason = fieldByLabel(o.f, /^Late reason/) as HTMLInputElement;
    expect(reason.getAttribute('aria-invalid')).toBe('true');
    const err = document.getElementById(reason.id + '-e');
    expect(text(err)).toContain('45 minutes');
    expect(document.activeElement).toBe(reason);
  });

  it('FDA47_GivenAFutureTime_ThenReadableTextUnderTheTimeField', async () => {
    const o = await createRefused({ code: 'occurrence_future_time', field: 'occurred_at' });
    const at = fieldByLabel(o.f, /^Occurred at/) as HTMLInputElement;
    expect(at.getAttribute('aria-invalid')).toBe('true');
    const err = document.getElementById(at.id + '-e');
    expect(text(err)).toContain('later than now');
    expect(text(err)).not.toBe('server words');
  });
});

describe('Run 15 R8 pack record print and retention (FDA-48, FDA-49)', () => {
  const PRINT = {
    kind: 'print', recordId: 'r1', recordTypeCode: TYPE_CODE, title: 'SAN-0001', inspectionDate: null, followUpDates: [], entityName: null, entityAddress: null,
    companyNumber: null, serialNumber: null, statement: null, validThrough: null, signed: true, qrSvg: '<svg></svg>', note: null, components: [], fields: {},
    signerName: 'Dana Whitfield', signedAt: '2026-11-30T14:00:00Z', signatures: [],
    facilityName: 'Plant 1', facilityAddress: '1 Main St, Springfield, IL', occurredAtSite: '2026-11-30 08:00 (America/Chicago)',
    recordedAtSite: '2026-11-30 08:10 (America/Chicago)', performerNamePrinted: 'Dana Whitfield', performerInitials: 'DW',
  };

  it('FDA48_GivenThePrint_ThenTheIdentityBlock', async () => {
    const o = await openAt('/records/pack/r1/print', packRoutes(), PACK_PERMS, { '/api/v1/pack-records/r1/print': PRINT });
    const id = o.el.querySelector('[data-testid="print-identity"]');
    expect(id, 'the identity block').toBeTruthy();
    const t = text(id);
    for (const s of ['Plant 1', '1 Main St, Springfield, IL', '2026-11-30 08:00 (America/Chicago)', '2026-11-30 08:10 (America/Chicago)', 'Dana Whitfield', 'DW']) expect(t).toContain(s);
  });

  it('FDA48_GivenNoInitials_ThenTheNameOnly', async () => {
    const o = await openAt('/records/pack/r1/print', packRoutes(), PACK_PERMS, { '/api/v1/pack-records/r1/print': { ...PRINT, performerInitials: null } });
    const t = text(o.el.querySelector('[data-testid="print-identity"]'));
    expect(t).toContain('Dana Whitfield');
    expect(t).not.toContain('Initials');
  });

  it('FDA49_GivenARetentionCitation_ThenItIsShown', async () => {
    const RECORD = { id: 'r1', recordTypeCode: TYPE_CODE, siteId: 's1', assetId: null, title: 'SAN-0001', status: 'open', fields: {}, recordVersion: 1, rowVersion: 1,
      closedAt: null, sealedRegulated: false, addenda: [], signatures: [], layoutVersion: null, lockedAt: null, layout: null };
    const table = {
      ...PACK_TABLE, '/api/v1/pack-records/r1': RECORD, '/api/v1/pack-records/r1/signature-slots': [], '/api/v1/pack-records/r1/signatures': [],
      '/api/v1/pack-records/r1/signatures/pending': [], '/api/v1/pack-records/r1/links': [], '/api/v1/pack-records/r1/entries': [], '/api/v1/users': { items: [] },
      '/api/v1/pack-records/r1/retention': { recordId: 'r1', recordTypeCode: TYPE_CODE, retainUntil: '2028-11-30', status: 'kept', text: 'Kept for two years',
        citation: '21 CFR 117.315(c) (unverified)' },
    };
    const o = await openAt(`/records/pack/${TYPE_CODE}/r1`, packRoutes(), PACK_PERMS, table);
    expect(text(o.el.querySelector('[data-testid="pack-retention-citation"]'))).toContain('21 CFR 117.315(c) (unverified)');
  });
});

// ------------------------------------------------------------------------------------------------ instrument packet (FDA-52)

describe('Run 15 R8 instrument packet (FDA-52)', () => {
  const PERMS = ['records.export', 'reports.export', 'assets.view', 'inventory.view'];

  it('FDA52_GivenTheRequest_ThenARecordPacketOfKindInstrument', async () => {
    const o = await mount(c8['FoodInstrumentPacket'] as Type<unknown> | undefined, { assetId: 'a7' }, PERMS);
    buttonsIn(o.el, /instrument file/i)[0].click();
    await o.settle();
    const post = await request(o.http, '/api/v1/exports', 'POST', o.fx);
    const body = post.request.body as Record<string, unknown>;
    expect(body['kind']).toBe('record_packet');
    expect(body['entityType']).toBe('instrument');
    expect(body['entityId']).toBe('a7');
    expect(post.request.headers.has('X-Client-Operation-Id')).toBe(true);
    post.flush({ id: 'x1', status: 'queued' }, { status: 202, statusText: 'Accepted' });
    await o.settle();
    expect(text(o.el)).toContain('Audit packets');
  });

  it('FDA52_Given404_ThenNotOfferedForThisInstrumentInWords', async () => {
    const o = await mount(c8['FoodInstrumentPacket'] as Type<unknown> | undefined, { assetId: 'a7' }, PERMS);
    buttonsIn(o.el, /instrument file/i)[0].click();
    await o.settle();
    (await request(o.http, '/api/v1/exports', 'POST', o.fx)).flush({ code: 'not_found', detail: 'Record not found' }, { status: 404, statusText: 'Not Found' });
    await o.settle();
    expect(text(o.el)).toContain('not available for this asset');
  });

  it('FDA52_GivenAMeasuringInstrument_ThenTheCalibrationSectionOffersTheInstrumentFile', async () => {
    const o = await mount(CalAsset, { assetId: 'a7', instrument: true, calibrationStatus: 'current' }, [...PERMS, 'inventory.create']);
    expect(buttonsIn(o.el, /instrument file/i).length).toBe(1);
  });

  it('FDA52_GivenThePacketsList_ThenKindInstrumentNamed', async () => {
    const o = await mount(PacketsPage, {}, PERMS);
    for (const r of o.http.match((x) => path(x) === '/api/v1/reports/packets')) {
      r.flush({ items: [{ id: 'x1', recordType: 'instrument', recordId: 'a7', recordNumber: 'THERM-7', status: 'ready', requestedAt: '2026-11-30T14:00:00Z', expiresAt: null,
        downloadLink: null }] });
    }
    await o.settle();
    const row = o.el.querySelector('[data-packet="x1"]');
    expect(text(row)).toContain('Instrument THERM-7');
  });
});

// ------------------------------------------------------------------------------------------------ reports (FDA-54)

describe('Run 15 R8 report detail (FDA-54)', () => {
  it('FDA54_GivenTheCalibrationReport_ThenDefinitionVersionFormulaAndLatestResultInWords', async () => {
    const RUN = {
      code: 'cmp_calibration', title: 'Calibration due and overdue', available: true, live: true, siteId: null,
      columns: [{ key: 'assetTag', label: 'Instrument tag', type: 'text', cost: false }, { key: 'latestResult', label: 'Latest result', type: 'text', cost: false }],
      rows: [{ assetTag: 'THERM-7', latestResult: 'adjusted' }, { assetTag: 'THERM-8', latestResult: 'fail' }], total: 2, truncated: false, page: 1, pageSize: 100, maxRows: 5000,
      summary: null, emptyText: null, formulaText: 'Overdue when next due is before today in the site zone.', rulesText: null, definitionVersion: '1.2',
    };
    const o = await openAt('/reports/compliance/cmp_calibration', [{ path: 'reports/compliance/:code', component: ComplianceReportPage }], ['reports.view', 'inventory.view'],
      { '/api/v1/reports/compliance/cmp_calibration': RUN });
    const fx = o.el.querySelector('[data-testid="report-formula"]');
    expect(text(fx)).toContain('Overdue when next due is before today');
    expect(text(fx)).toContain('Definition version 1.2');
    const cells = [...o.el.querySelectorAll('tbody td')].map((td) => text(td));
    expect(cells).toContain('Adjusted');
    expect(cells).toContain('Fail');
  });
});

// ------------------------------------------------------------------------------------------------ pack switch-off (FDA-57)

describe('Run 15 R8 pack switch-off blockers (FDA-57)', () => {
  it('FDA57_GivenReviewTaskAndRegulatedRecordBlockers_ThenReadableLabelsAndLinks', async () => {
    const PACKS = [{ packId: 'p-food', code: 'food', name: 'Food', organizationState: 'on', organizationReason: 'pilot', changedAt: '2027-01-04T15:00:00Z', changedByName: 'Ada Admin',
      hasContent: true, sites: [{ siteId: 's1', siteName: 'Plant 1', override: null, effective: true }] }];
    const o = await openAt('/admin/packs', [{ path: 'admin/packs', component: PackSwitchesPage }], ['configuration.view', 'configuration.edit'], { '/api/v1/packs/switches': PACKS });
    buttonsIn(o.el, /^Turn pack off$/)[0].click();
    await o.settle();
    (await request(o.http, '/api/v1/packs/p-food/switch-blockers', 'GET', o.h)).flush({
      message: 'Cannot switch off Food: 1 open review task, 1 open regulated record.', truncated: false,
      items: [
        { kind: 'open_review_task', recordType: 'review_task', recordId: 't9', label: 'Review a correction record', siteId: 's1', since: '2027-05-01T13:00:00Z' },
        { kind: 'open_regulated_record', recordType: 'fda_corrective_action', recordId: 'r9', label: 'CA-0009', siteId: 's1', since: '2027-05-02T13:00:00Z' },
      ],
    });
    await o.settle();
    const block = o.el.querySelector('[data-pack="food"] [data-testid="switch-blockers"]') as HTMLElement;
    expect(block, 'the blockers').toBeTruthy();
    const links = [...block.querySelectorAll('a')] as HTMLAnchorElement[];
    expect(links.length).toBe(2);
    expect(text(links[0])).toContain('Open review task');
    expect(text(links[0])).toContain('Review a correction record');
    expect(links[0].getAttribute('href')).toBe('/reviews/t9');
    expect(text(links[1])).toContain('Open regulated record');
    expect(links[1].getAttribute('href')).toBe('/records/pack/fda_corrective_action/r9');
  });
});
