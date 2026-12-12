import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';
import { AssetDetailPage } from './asset-detail';
import { statusDialog } from './dialogs';
import { AssetDetail } from './models';

/**
 * Run 9 R5 frontend (QA, red first): holds and the mothballed status (PEN-37, PEN-38, PEN-31-AC8; D17). Contract: the doc comment of
 * backend/tests/Wrenchwell.Tests.Integration/Run9/R5Support.cs T8 to T10. QA readings (the Developer's markup must match or Gate 4 names the
 * difference):
 * - asset detail '/assets/:id': the detail gains holds [{ id, state active|restored_awaiting_signoff|cleared, reasonLabel, reasonNote, startedAt,
 *   countsAsDowntime }] and asOf; a card headed "Holds" lists each hold's reason and state label ("Active", "Restored, awaiting sign-off",
 *   "Cleared"). With assets.edit a "Place hold" action opens form data-ww-form="hold" (Reason select from the lookups' holdReasons
 *   [{ id, label }] of GET /api/v1/assets/lookups, Note, a "Counts as downtime" checkbox) that POSTs /api/v1/holds { targetKind 'asset',
 *   targetId, reasonValueId, reasonNote, source 'manual', countsAsDowntime }; a hold row offers "Restore" (assets.edit) POSTing
 *   /api/v1/holds/{id}/restore. A person without assets.edit (the Operator and Driver) sees the card but no write action.
 * - the status dialog (statusDialog of dialogs.ts) offers Mothballed; choosing it shows a required field mothballIntervalDays ("Review after
 *   (days)") and the request body carries mothballIntervalDays; a mothballed asset is never offered Out of service.
 * - holds list '/holds' (assets.view): a State filter with the option "Restored, awaiting sign-off" (value restored_awaiting_signoff) that
 *   reads GET /api/v1/holds?state=restored_awaiting_signoff; each row shows the target, reason and the age ("2 h" for 120 minutes).
 * - idle assets '/assets/idle' (assets.view; route declared before assets/:id): GET /api/v1/assets/idle answers { items: [{ assetId, tag,
 *   name, status, idleSince, idleDays }] }; each row shows the status label, the since date and "25 days".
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

const HOLD = { id: 'h1', state: 'active', reasonLabel: 'Brake defect, certify before use', reasonNote: 'Soft pedal', startedAt: '2026-12-04T14:15:00Z', countsAsDowntime: false,
  targetKind: 'asset', targetId: 'a1' };
const TRUCK = {
  id: 'a1', shortCode: 'AST-000204', tag: 'TRK-204', name: 'Truck 204', description: null, classId: 'c-fleet', className: 'Fleet', namingConvention: null,
  locationId: 'l1', locationPath: 'Houma Plant / Truck yard', siteId: 's1', siteName: 'Houma Plant', siteTimeZone: 'America/Chicago', parent: null, children: [],
  manufacturer: null, model: null, serialNumber: null, criticalityLevelId: null, criticalityLabel: null, criticalityConsequence: null,
  safetyCritical: false, status: 'in_service', outOfServiceReason: null, outOfServiceSince: null, retiredAt: null, retiredByName: null, retirementReason: null,
  disposalDate: null, disposalMethod: null, disposalValue: null, installDate: null, purchaseDate: null, purchaseCost: null, replacementValue: null, supplierName: null,
  isCatchAll: false, needsCompletion: false, createdAt: '2026-10-30T14:00:00Z', createdByName: 'Pat Planner', updatedAt: '2026-10-30T14:00:00Z', updatedByName: 'Pat Planner',
  rowVersion: 3, tagHistory: [], statusHistory: [], downtime: [], totalDowntimeHours: 0, packFlags: [], availablePackFlags: [],
  downtimeRate: { assetRate: null, assetRateFrom: null, classRate: null, effectiveRate: null, effectiveSource: null, history: [] },
  restriction: { restricted: false, roleNames: [], userHoldsRole: false, reason: null }, transfers: [], dataQuality: [],
  permissions: { canEdit: true, canChangeStatus: true, canRetire: true, canDispose: true, canRequestTransfer: true, canSetRate: true, canSetFlags: true, canReactivate: false, readOnlyReason: null },
  holds: [HOLD], asOf: '2026-12-04T15:00:00Z', idleSince: null, idleDays: null, mothballReviewOn: null,
};
const LOOKUPS = {
  classes: [], criticalityLevels: [], sites: [], locations: [], outOfServiceReasons: [{ id: 'r-brk', label: 'Breakdown', active: true }], retirementReasons: [], transferReasons: [],
  packFlags: [], roles: [], canCreate: true, canEdit: true, canAdminister: false,
  holdReasons: [{ id: 'hr-brake', label: 'Brake defect, certify before use', active: true }, { id: 'hr-spr', label: 'Sprinkler impairment', active: true }],
};
const AT: Record<string, unknown> = { '/api/v1/assets/a1': TRUCK, '/api/v1/assets/lookups': LOOKUPS };
const DETAIL_ROUTE: Route = { path: 'assets/:id', component: AssetDetailPage };
const EDITOR = ['assets.view', 'assets.edit', 'locations.view'];
const OPERATOR = ['assets.view', 'meters.view', 'meters.create', 'requests.view', 'requests.create', 'comments.view', 'checklists.execute'];

describe('asset detail Holds card (PEN-37-AC1, PEN-31-AC8)', () => {
  it('HOLD_PEN37_AC1_GivenHeldTruck_WhenOpened_ThenHoldsCardShowsReasonAndState', async () => {
    const { el } = await open('/assets/a1', EDITOR, AT, DETAIL_ROUTE);
    const c = card(el, /^Holds$/);
    expect(c, 'a Holds card').toBeTruthy();
    expect(text(rowWith(c!, 'Brake defect, certify before use'))).toContain('Active');
    expect(text(el)).toContain('In service'); // a hold does not change the asset status (AM-06)
  });

  it('HOLD_PEN37_GivenEditor_WhenHoldPlaced_ThenPostsTargetReasonAndDowntimeFlag', async () => {
    const { el, h, http } = await open('/assets/a1', EDITOR, { ...AT, '/api/v1/assets/a1': { ...TRUCK, holds: [] } }, DETAIL_ROUTE);
    await click(card(el, /^Holds$/)!, /^Place hold$/, h);
    const f = form(el, 'hold');
    choose(f, /^Reason/, 'hr-brake');
    fill(f, /^Note/, 'Driver reported a soft pedal');
    await settle(h);
    await click(f, /^(Place hold|Save)$/, h);
    const req = await request(http, '/api/v1/holds', 'POST', h);
    expect(req.request.body).toEqual(expect.objectContaining({ targetKind: 'asset', targetId: 'a1', reasonValueId: 'hr-brake', reasonNote: 'Driver reported a soft pedal', countsAsDowntime: false }));
  });

  it('HOLD_PEN37_GivenEditor_WhenRestoreClicked_ThenPostsRestore', async () => {
    const { el, h, http } = await open('/assets/a1', EDITOR, AT, DETAIL_ROUTE);
    await click(rowWith(card(el, /^Holds$/)!, 'Brake defect, certify before use')!, /^Restore/, h);
    const confirm = buttons(document, /^Restore$/).filter((b) => !b.disabled);
    if (confirm.length > 1) {
      confirm[confirm.length - 1].click();
      await settle(h);
    }
    await request(http, '/api/v1/holds/h1/restore', 'POST', h);
  });

  it('HOLD_PEN31_AC8_GivenOperatorAndDriver_WhenOpened_ThenHoldShownWithoutWriteActions', async () => {
    const { el } = await open('/assets/a1', OPERATOR, { ...AT, '/api/v1/assets/a1': { ...TRUCK, permissions: { ...TRUCK.permissions, canEdit: false, canChangeStatus: false } } }, DETAIL_ROUTE);
    const c = card(el, /^Holds$/);
    expect(c, 'a Holds card for the operator').toBeTruthy();
    expect(text(c)).toContain('Brake defect, certify before use');
    for (const n of [/^Place hold$/, /^Restore/, /^Clear/]) {
      const b = button(c!, n);
      expect(!b || b.disabled).toBe(true);
    }
  });
});

describe('status dialog: mothballed (PEN-38-AC1/AC2)', () => {
  const asset = (status: string) => ({ ...TRUCK, status }) as unknown as AssetDetail;

  it('MOTH_PEN38_AC1_GivenInServiceAsset_WhenDialogBuilt_ThenMothballedOfferedWithIntervalField', () => {
    const d = statusDialog(asset('in_service'), LOOKUPS as never);
    const status = d.fields.find((f) => f.key === 'status')!;
    expect((status.options ?? []).map((o) => o.value)).toContain('mothballed');
    const interval = d.fields.find((f) => f.key === 'mothballIntervalDays');
    expect(interval, 'a mothballIntervalDays field').toBeTruthy();
    expect(interval!.show?.({ status: 'mothballed' } as never)).toBe(true);
    expect(interval!.show?.({ status: 'standby' } as never)).toBe(false);
  });

  it('MOTH_PEN38_AC2_GivenMothballedWithoutInterval_WhenValidated_ThenIntervalRequired', () => {
    const d = statusDialog(asset('in_service'), LOOKUPS as never);
    const errors = d.validate!({ status: 'mothballed', reasonValueId: '', reasonText: 'Seasonal shutdown', effectiveAt: d.initial['effectiveAt'], backdateReason: '', mothballIntervalDays: '' } as never);
    expect(Object.keys(errors)).toContain('mothballIntervalDays');
  });

  it('MOTH_PEN38_AC1_GivenInterval_WhenRequestBuilt_ThenBodyCarriesIt', () => {
    const d = statusDialog(asset('in_service'), LOOKUPS as never);
    const r = d.request({ status: 'mothballed', reasonValueId: '', reasonText: 'Seasonal shutdown', effectiveAt: d.initial['effectiveAt'], backdateReason: '', mothballIntervalDays: '90' } as never);
    expect(r.body).toEqual(expect.objectContaining({ status: 'mothballed', mothballIntervalDays: 90 }));
  });

  it('MOTH_PEN38_AC2_GivenMothballedAsset_WhenDialogBuilt_ThenOutOfServiceNotOffered', () => {
    const d = statusDialog(asset('mothballed'), LOOKUPS as never);
    const values = (d.fields.find((f) => f.key === 'status')!.options ?? []).map((o) => o.value);
    expect(values).not.toContain('out_of_service');
    expect(values).toEqual(expect.arrayContaining(['in_service', 'standby']));
  });
});

describe('holds list and idle assets (PEN-37-AC4, PEN-38-AC3)', () => {
  it('HOLDL_PEN37_AC4_GivenRestoredFilter_WhenChosen_ThenListsAwaitingWithAge', async () => {
    const awaiting = { id: 'h2', state: 'restored_awaiting_signoff', targetKind: 'asset', targetId: 'a1', targetLabel: 'TRK-204 Truck 204', reasonLabel: 'Brake defect, certify before use',
      restoredAt: '2026-12-05T13:00:00Z', ageMinutes: 120 };
    const { el, h, http } = await open('/holds', ['assets.view'], { '/api/v1/holds': { items: [HOLD] } });
    choose(el, /^State/, 'restored_awaiting_signoff');
    await settle(h);
    const req = await request(http, '/api/v1/holds', 'GET', h);
    expect(req.request.urlWithParams).toContain('state=restored_awaiting_signoff');
    req.flush({ items: [awaiting] });
    await settle(h);
    const row = rowWith(el, 'TRK-204');
    expect(row, 'the awaiting hold row').toBeTruthy();
    expect(text(row)).toContain('2 h');
  });

  it('IDLE_PEN38_AC3_GivenStandbyAndMothballed_WhenOpened_ThenSinceAndDaysShown', async () => {
    const items = [
      { assetId: 'a3', tag: 'PMP-03', name: 'Pump 3', status: 'standby', idleSince: '2026-11-20', idleDays: 25 },
      { assetId: 'a7', tag: 'RTU-07', name: 'Rooftop unit 7', status: 'mothballed', idleSince: '2026-12-01', idleDays: 14 },
    ];
    const { el } = await open('/assets/idle', ['assets.view'], { '/api/v1/assets/idle': { items } });
    expect(text(rowWith(el, 'PMP-03'))).toContain('25 days');
    expect(text(rowWith(el, 'RTU-07'))).toContain('Mothballed');
    expect(text(rowWith(el, 'RTU-07'))).toContain('14 days');
    expect(seen.some((u) => u.startsWith('/api/v1/assets/idle'))).toBe(true);
  });
});
