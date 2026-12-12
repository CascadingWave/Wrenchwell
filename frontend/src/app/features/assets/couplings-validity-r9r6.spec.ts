import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';
import { AssetDetailPage } from './asset-detail';

/**
 * Run 9 R6 frontend (QA, red first): couplings, valid-through and instrument readings on the asset detail, and the coupled history on the
 * timeline (PEN-41, PEN-42, PEN-45; D27: lazy panels, strings in a lazy file, no initial-bundle growth). Contract: the doc comment of
 * backend/tests/Wrenchwell.Tests.Integration/Run9/R6Support.cs T2, T3, T6. QA readings (the Developer's markup must match or Gate 4 names the
 * difference):
 * - asset detail '/assets/:id': a card headed "Couplings" reads GET /api/v1/assets/{id}/couplings ({ items: [{ id, partnerAssetId, partnerTag,
 *   startedOn, endedOn, note, rowVersion }] }); each row shows the partner tag, the started date and the ended date ("Open" when null). With
 *   assets.edit an "Add coupling" action opens form data-ww-form="coupling" (Partner (the partner asset id from the asset picker), Started on,
 *   Ended on, Note) that POSTs /api/v1/assets/{id}/couplings { partnerAssetId, startedOn, endedOn, note }; an open row offers "End" (optionally
 *   a form data-ww-form="coupling-end" with Ended on) which PUTs /api/v1/assets/{id}/couplings/{couplingId}/end { endedOn, rowVersion }. A 409
 *   coupling_overlap shows the server message.
 * - a card headed "Valid through" reads GET /api/v1/assets/{id}/validity and shows "<recordTypeLabel>, valid through <validThrough>" and the
 *   days left ("382 days left"); it offers no input (D30: derived only).
 * - an instrument asset (measuringInstrument true) shows a card headed "Readings" with From and To date inputs; "Show" reads
 *   GET /api/v1/instruments/{id}/readings?from=&to= and lists each row's order number, step name, value with unit and occurredAtLocal.
 * - timeline '/assets/:id/timeline': a checkbox "Show coupled history" re-reads GET /api/v1/timeline/assets/{id} with includeCoupled=true; an
 *   item carrying viaCoupling shows "via <tag>".
 */

const SITE = { id: 's1', name: 'Houma Plant', shortCode: 'HP', city: 'Houma', country: 'US', timeZone: 'America/Chicago', status: 'active' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Priya Okafor', email: 'priya@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions,
    sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  } as never);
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

const seen: string[] = [];

async function pump(http: HttpTestingController, table: Record<string, unknown>, rounds = 8): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) {
      seen.push(r.request.urlWithParams);
      r.flush(table[path(r.request)] as object);
    }
    await tick();
  }
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await tick();
    h.detectChanges();
  }
}

const buttons = (root: ParentNode, name: RegExp) =>
  [...root.querySelectorAll('button, [role="tab"], a.ww-btn')].filter((b) => name.test(b.getAttribute('aria-label') || text(b))) as HTMLButtonElement[];
const button = (root: ParentNode, name: RegExp) => buttons(root, name)[0];

function field(root: ParentNode, label: RegExp): HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement | null {
  for (const l of [...root.querySelectorAll('label')]) {
    if (!label.test(text(l))) continue;
    const id = l.getAttribute('for');
    const c = id ? (root.querySelector(`[id="${id}"]`) ?? l.ownerDocument.getElementById(id)) : l.querySelector('input, select, textarea');
    if (c) return c as HTMLInputElement;
  }
  return null;
}

function fill(root: ParentNode, label: RegExp, value: string): void {
  const c = field(root, label);
  if (!c) throw new Error(`no field labelled ${label}`);
  c.value = value;
  c.dispatchEvent(new Event('input', { bubbles: true }));
  c.dispatchEvent(new Event('change', { bubbles: true }));
}

function choose(root: ParentNode, label: RegExp, value: string): void {
  const s = field(root, label) as HTMLSelectElement | null;
  if (!s || s.tagName !== 'SELECT') throw new Error(`no select labelled ${label}`);
  const o = [...s.options].find((x) => x.value === value);
  if (!o) throw new Error(`no option ${value} in ${label}`);
  s.value = o.value;
  s.dispatchEvent(new Event('change', { bubbles: true }));
}

function form(root: ParentNode, key: string): HTMLFormElement {
  const f = root.querySelector(`form[data-ww-form="${key}"]`) ?? document.querySelector(`form[data-ww-form="${key}"]`);
  if (!f) throw new Error(`no form ${key}`);
  return f as HTMLFormElement;
}

function card(root: ParentNode, heading: RegExp): HTMLElement | undefined {
  return [...root.querySelectorAll('section, .ww-card')].find((c) => [...c.querySelectorAll('h2, h3')].some((x) => heading.test(text(x)))) as HTMLElement | undefined;
}

const rowWith = (root: ParentNode, ...parts: string[]) =>
  [...root.querySelectorAll('tbody tr, li, dl > div, [role="row"]')].find((r) => parts.every((p) => text(r).includes(p))) as HTMLElement | undefined;

async function click(root: ParentNode, name: RegExp, h: { detectChanges(): void }): Promise<void> {
  const b = button(root, name);
  if (!b) throw new Error(`no button ${name}`);
  b.click();
  await settle(h);
}

@Component({ template: '' })
class Blank {}

function routeFor(url: string, list: Routes = appRoutes, prefix: string[] = []): { full: string; route: Route } | undefined {
  const segs = url.split('?')[0].split('/').filter((s) => s !== '');
  for (const r of list) {
    const own = (r.path ?? '').split('/').filter((s) => s !== '');
    const full = [...prefix, ...own];
    const fits = full.length <= segs.length && full.every((p, i) => p.startsWith(':') || p === segs[i]);
    if (!fits) continue;
    if (r.loadChildren && full.length > 0) return { full: full.join('/'), route: r };
    if (r.loadComponent && full.length === segs.length) return { full: full.join('/'), route: r };
    const inner = r.children ? routeFor(url, r.children, full) : undefined;
    if (inner) return inner;
  }
  return undefined;
}

async function open(url: string, permissions: string[], table: Record<string, unknown>, direct?: Route) {
  const hit = direct ? undefined : routeFor(url);
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      ...(direct ? [direct] : []),
      ...(hit ? [{ path: hit.full, loadChildren: hit.route.loadChildren, loadComponent: hit.route.loadComponent, canActivate: hit.route.canActivate } as Route] : []),
      { path: '**', component: Blank },
    ])],
  });
  const http = TestBed.inject(HttpTestingController);
  signInAs(permissions);
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await pump(http, table);
  await nav;
  await settle(h);
  await pump(http, table, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

// ------------------------------------------------------------------------------------------------ fixtures (synthetic)

const TRACTOR = {
  id: 'a1', shortCode: 'AST-000114', tag: 'T-114', name: 'Tractor T-114', description: null, classId: 'c-fleet', className: 'Fleet', namingConvention: null,
  locationId: 'l1', locationPath: 'Baton Rouge yard / Lot A', siteId: 's1', siteName: 'Baton Rouge yard', siteTimeZone: 'America/Chicago', parent: null, children: [],
  manufacturer: null, model: null, serialNumber: null, criticalityLevelId: null, criticalityLabel: null, criticalityConsequence: null,
  safetyCritical: false, status: 'in_service', outOfServiceReason: null, outOfServiceSince: null, retiredAt: null, retiredByName: null, retirementReason: null,
  disposalDate: null, disposalMethod: null, disposalValue: null, installDate: null, purchaseDate: null, purchaseCost: null, replacementValue: null, supplierName: null,
  isCatchAll: false, needsCompletion: false, createdAt: '2027-03-01T14:00:00Z', createdByName: 'Pat Planner', updatedAt: '2027-03-01T14:00:00Z', updatedByName: 'Pat Planner',
  rowVersion: 3, tagHistory: [], statusHistory: [], downtime: [], totalDowntimeHours: 0, packFlags: [], availablePackFlags: [],
  downtimeRate: { assetRate: null, assetRateFrom: null, classRate: null, effectiveRate: null, effectiveSource: null, history: [] },
  restriction: { restricted: false, roleNames: [], userHoldsRole: false, reason: null }, transfers: [], dataQuality: [],
  permissions: { canEdit: true, canChangeStatus: true, canRetire: true, canDispose: true, canRequestTransfer: true, canSetRate: true, canSetFlags: true, canReactivate: false, readOnlyReason: null },
  holds: [], asOf: '2027-03-21T15:00:00Z', idleSince: null, idleDays: null, mothballReviewOn: null, measuringInstrument: false,
};
const COUPLING = { id: 'cp1', assetId: 'a1', partnerAssetId: 'a2', partnerTag: 'TR-208', startedOn: '2027-03-10', endedOn: null, note: 'Tractor and trailer', rowVersion: 1 };
const VALIDITY = { id: 'dv1', recordType: 'test_pack_annual_inspection', recordTypeLabel: 'Annual inspection', validThrough: '2028-03-31', daysLeft: 382, sourceRecordId: 'pr1',
  derivationCode: 'end_of_month_plus_months' };
const LOOKUPS = { classes: [], criticalityLevels: [], sites: [], locations: [], outOfServiceReasons: [], retirementReasons: [], transferReasons: [], packFlags: [], roles: [],
  canCreate: true, canEdit: true, canAdminister: false, holdReasons: [] };
const AT: Record<string, unknown> = {
  '/api/v1/assets/a1': TRACTOR, '/api/v1/assets/lookups': LOOKUPS, '/api/v1/assets/a1/couplings': { items: [COUPLING] }, '/api/v1/assets/a1/validity': { items: [VALIDITY] },
};
const DETAIL_ROUTE: Route = { path: 'assets/:id', component: AssetDetailPage };
const EDITOR = ['assets.view', 'assets.edit', 'locations.view', 'work_orders.view'];

describe('asset detail Couplings card (PEN-41)', () => {
  it('CPL_PEN41_AC1_GivenOpenCoupling_WhenOpened_ThenPartnerAndDatesShown', async () => {
    const { el } = await open('/assets/a1', EDITOR, AT, DETAIL_ROUTE);
    const c = card(el, /^Couplings$/);
    expect(c, 'a Couplings card').toBeTruthy();
    const row = rowWith(c!, 'TR-208');
    expect(text(row)).toContain('2027-03-10');
    expect(text(row)).toContain('Open');
    expect(seen.some((u) => u.startsWith('/api/v1/assets/a1/couplings'))).toBe(true);
  });

  it('CPL_PEN41_AC2_GivenEditor_WhenCouplingAdded_ThenPostsPartnerAndDatesAndShowsOverlapMessage', async () => {
    const { el, h, http } = await open('/assets/a1', EDITOR, { ...AT, '/api/v1/assets/a1/couplings': { items: [] } }, DETAIL_ROUTE);
    await click(card(el, /^Couplings$/)!, /^Add coupling$/, h);
    const f = form(el, 'coupling');
    fill(f, /^Partner/, 'a3');
    fill(f, /^Started on/, '2027-03-10');
    fill(f, /^Note/, 'Reefer on trailer');
    await settle(h);
    await click(f, /^(Add coupling|Save)$/, h);
    const req = await request(http, '/api/v1/assets/a1/couplings', 'POST', h);
    expect(req.request.body).toEqual(expect.objectContaining({ partnerAssetId: 'a3', startedOn: '2027-03-10', note: 'Reefer on trailer' }));
    req.flush({ code: 'coupling_overlap', detail: 'These assets are already coupled from 2027-03-10; end that coupling first.' }, { status: 409, statusText: 'Conflict' });
    await settle(h);
    expect(text(el)).toContain('These assets are already coupled from 2027-03-10; end that coupling first.');
  });

  it('CPL_PEN41_GivenOpenRow_WhenEnded_ThenPutsEndWithRowVersion', async () => {
    const { el, h, http } = await open('/assets/a1', EDITOR, AT, DETAIL_ROUTE);
    await click(rowWith(card(el, /^Couplings$/)!, 'TR-208')!, /^End/, h);
    const f = document.querySelector('form[data-ww-form="coupling-end"]') as HTMLFormElement | null;
    if (f) {
      fill(f, /^Ended on/, '2027-03-15');
      await settle(h);
      await click(f, /^(End|End coupling|Save)$/, h);
    }
    const req = await request(http, '/api/v1/assets/a1/couplings/cp1/end', 'PUT', h);
    expect(req.request.body).toEqual(expect.objectContaining({ rowVersion: 1 }));
  });

  it('CPL_PEN41_GivenViewer_WhenOpened_ThenNoWriteActions', async () => {
    const { el } = await open('/assets/a1', ['assets.view'], { ...AT, '/api/v1/assets/a1': { ...TRACTOR, permissions: { ...TRACTOR.permissions, canEdit: false } } }, DETAIL_ROUTE);
    const c = card(el, /^Couplings$/);
    expect(c, 'a Couplings card for a viewer').toBeTruthy();
    for (const n of [/^Add coupling$/, /^End/]) {
      const b = button(c!, n);
      expect(!b || b.disabled).toBe(true);
    }
  });
});

describe('asset detail Valid through card (PEN-42)', () => {
  it('VAL_PEN42_AC1_GivenCurrentRow_WhenOpened_ThenTypeDateAndDaysLeftShownReadOnly', async () => {
    const { el } = await open('/assets/a1', EDITOR, AT, DETAIL_ROUTE);
    const c = card(el, /^Valid through$/);
    expect(c, 'a Valid through card').toBeTruthy();
    expect(text(c)).toContain('Annual inspection, valid through 2028-03-31');
    expect(text(c)).toContain('382 days left');
    expect(c!.querySelector('input, select, textarea')).toBeNull(); // derived only (D30)
  });
});

describe('instrument Readings card (PEN-45-AC1)', () => {
  it('RDG_PEN45_AC1_GivenInstrument_WhenRangeShown_ThenQueriesAndListsReadings', async () => {
    const th = { ...TRACTOR, id: 'a9', tag: 'TH-07', name: 'Thermometer TH-07', measuringInstrument: true };
    const { el, h, http } = await open('/assets/a9', EDITOR,
      { ...AT, '/api/v1/assets/a9': th, '/api/v1/assets/a9/couplings': { items: [] }, '/api/v1/assets/a9/validity': { items: [] } }, DETAIL_ROUTE);
    const c = card(el, /^Readings$/);
    expect(c, 'a Readings card on an instrument').toBeTruthy();
    fill(c!, /^From/, '2027-03-01');
    fill(c!, /^To/, '2027-03-31');
    await click(c!, /^Show$/, h);
    const req = await request(http, '/api/v1/instruments/a9/readings', 'GET', h);
    expect(req.request.urlWithParams).toContain('from=2027-03-01');
    expect(req.request.urlWithParams).toContain('to=2027-03-31');
    req.flush({ items: [{ readingId: 'r1', source: 'work_order_step', workOrderId: 'w1', workOrderNumber: 'WO-2027-000310', stepName: 'Cooler temperature', value: '4.2',
      unit: 'degrees C', occurredAtLocal: '2027-03-12 09:40', inTolerance: true, performerName: 'Rosalie T', instrumentReason: null, amended: false }] });
    await settle(h);
    const row = rowWith(c!, 'WO-2027-000310');
    expect(text(row)).toContain('Cooler temperature');
    expect(text(row)).toContain('4.2');
    expect(text(row)).toContain('2027-03-12 09:40');
  });

  it('RDG_PEN45_GivenNotAnInstrument_WhenOpened_ThenNoReadingsCard', async () => {
    const { el } = await open('/assets/a1', EDITOR, AT, DETAIL_ROUTE);
    expect(card(el, /^Couplings$/), 'the page rendered its R6 cards').toBeTruthy();
    expect(card(el, /^Readings$/)).toBeUndefined();
  });
});

describe('timeline: coupled history (PEN-41-AC1)', () => {
  const PAGE = (items: unknown[]) => ({ subjectKind: 'asset', subjectId: 'a1', subjectLabel: 'T-114 Tractor T-114', level: 'self', basis: 'current', basisNote: '',
    timeZone: 'America/Chicago', availableTypes: ['meter_reading'], notYetAvailableTypes: [], items, pageNumber: 1, pageSize: 50, hasMore: false });
  const OWN = { eventType: 'meter_reading', occurredAt: '2027-03-13T18:00:00Z', recordedAt: '2027-03-13T18:00:00Z', actorName: 'Avery Admin', summary: '1 reading, 88000 miles',
    detailRef: 'meter_day:m1:2027-03-13', subjectId: 'a1', subjectLabel: 'T-114', locationPathAtTime: null, viaCoupling: null };
  const VIA = { ...OWN, occurredAt: '2027-03-12T18:00:00Z', summary: '1 reading, 1200 miles', detailRef: 'meter_day:m2:2027-03-12', subjectId: 'a2', subjectLabel: 'TR-208',
    viaCoupling: 'TR-208' };

  it('TL_PEN41_AC1_GivenToggle_WhenChecked_ThenReadsCoupledAndMarksVia', async () => {
    const { el, h, http } = await open('/assets/a1/timeline', ['assets.view'], { '/api/v1/assets/a1': TRACTOR, '/api/v1/timeline/assets/a1': PAGE([OWN]) });
    const box = field(el, /^Show coupled history/) as HTMLInputElement | null;
    expect(box, 'a Show coupled history checkbox').toBeTruthy();
    box!.click();
    box!.dispatchEvent(new Event('change', { bubbles: true }));
    await settle(h);
    if (button(el, /^(Apply|Show)$/)) await click(el, /^(Apply|Show)$/, h);
    const req = await request(http, '/api/v1/timeline/assets/a1', 'GET', h);
    expect(req.request.urlWithParams).toContain('includeCoupled=true');
    req.flush(PAGE([OWN, VIA]));
    await settle(h);
    expect(text(rowWith(el, '1200 miles'))).toContain('via TR-208');
    expect(text(rowWith(el, '88000 miles'))).not.toContain('via');
  });
});
