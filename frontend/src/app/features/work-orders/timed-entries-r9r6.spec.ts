import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';
import { WorkOrderDetailPage } from './wo-detail';

/**
 * Run 9 R6 frontend (QA, red first): the Timed entries panel on the work order detail (PEN-47; a lazy panel, D27). Contract: R6Support.cs T8.
 * QA readings: the detail of '/work-orders/:id' shows a card headed "Timed entries" reading GET /api/v1/records/work_order/{id}/timed-entries
 * ({ plans: [{ id, planKey, state, slots: [{ slotNo, dueAt, dueLocal, status open|on_time|late|missed }], entries: [...] }] }); each slot row shows
 * "Slot n", the due time in the site zone ("13:30") and the status label (Open, On time, Late, Missed). While the order is open, an open slot
 * row offers "Record" which POSTs /api/v1/records/work_order/{id}/timed-plans/{planId}/entries { slotNo, note } (the note from an input labelled
 * "Note" in the row or a form data-ww-form="timed-entry"). On a closed order the panel offers "Add addendum" (form data-ww-form="timed-addendum":
 * Slot, Note, Reason (required, at least 3 characters)) which POSTs .../entries/addendum { slotNo, note, reason }; a missing reason shows
 * "Give a reason of at least 3 characters." and nothing is posted; there is no "Record" action on a closed order.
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

function VIEW(o: Record<string, unknown> = {}) {
  return {
    id: 'w1', number: 'HW-2231', title: 'Hot work at the west dock', description: null, status: 'in_progress', statusLabel: 'In progress', priorStatus: null,
    typeId: 't-cm', typeLabel: 'Corrective', closeoutLevel: 'routine', priorityId: 'p-routine', priorityLabel: 'Routine', siteId: 's1', siteName: 'Houma Plant',
    siteTimeZone: 'America/Chicago', locationId: 'l1', locationName: 'West dock', locationPath: 'Houma Plant / West dock',
    assets: [{ lineId: 'l1', assetId: 'a1', name: 'Dock crane', tag: 'HW-01', shortCode: 'AST-000001', safetyCritical: false, outcome: null, failureOccurredAt: null,
      failureTimeUnknown: false, notes: null, rowVersion: 1, skipReason: null }],
    safetyFlag: false, safetyFlagOverridden: false, safetyFlagOverrideReason: null, plannedWork: false, source: 'manual', requestId: null, pmScheduleId: null,
    generated: false, imported: false, kpiExcluded: false, dueDate: '2027-03-10', scheduledStart: null, scheduledEnd: null, estimatedHours: 2, contactUserId: null,
    contactUserName: null, requesterUserId: null, qrCode: 'HW-2231', createdAt: '2027-03-10T18:50:00Z', createdBy: 'u-me', createdByName: 'Priya Okafor',
    rowVersion: 4, allowedTransitions: [], clock: null, customFields: [], assignees: [], approval: null, pmScheduleNumber: null, pmScheduleName: null,
    pmCycleDueDate: null, pmScheduleKind: null, ...o,
  };
}

const SLOTS = [
  { slotNo: 1, dueAt: '2027-03-10T19:30:00Z', dueLocal: '13:30', status: 'on_time' },
  { slotNo: 2, dueAt: '2027-03-10T20:00:00Z', dueLocal: '14:00', status: 'late' },
  { slotNo: 3, dueAt: '2027-03-10T20:30:00Z', dueLocal: '14:30', status: 'missed' },
  { slotNo: 4, dueAt: '2027-03-10T21:00:00Z', dueLocal: '15:00', status: 'open' },
];
const PLANS = (state = 'running') => ({ plans: [{ id: 'p1', planKey: 'fire_watch', state, slots: SLOTS, entries: [] }] });
const DETAIL_ROUTE: Route = { path: 'work-orders/:id', component: WorkOrderDetailPage };
const TECH = ['work_orders.view', 'work_orders.execute', 'work_orders.edit'];
const AT = (view: object, state = 'running'): Record<string, unknown> => ({
  '/api/v1/work-orders/w1': view, '/api/v1/work-orders/w1/history': [], '/api/v1/records/work_order/w1/timed-entries': PLANS(state),
});

describe('work order Timed entries panel (PEN-47)', () => {
  it('TE_PEN47_AC1_GivenPlan_WhenOpened_ThenSlotsDueTimesAndStatusShown', async () => {
    const { el } = await open('/work-orders/w1', TECH, AT(VIEW()), DETAIL_ROUTE);
    const c = card(el, /^Timed entries$/);
    expect(c, 'a Timed entries card').toBeTruthy();
    expect(text(rowWith(c!, 'Slot 1'))).toContain('13:30');
    expect(text(rowWith(c!, 'Slot 1'))).toContain('On time');
    expect(text(rowWith(c!, 'Slot 2'))).toContain('Late');
    expect(text(rowWith(c!, 'Slot 3'))).toContain('Missed');
    expect(text(rowWith(c!, 'Slot 4'))).toContain('15:00');
  });

  it('TE_PEN47_AC1_GivenOpenSlot_WhenRecorded_ThenPostsSlotAndNote', async () => {
    const { el, h, http } = await open('/work-orders/w1', TECH, AT(VIEW()), DETAIL_ROUTE);
    const row = rowWith(card(el, /^Timed entries$/)!, 'Slot 4')!;
    const note = field(row, /^Note/) ?? field(el, /^Note/);
    if (note) fill(note.closest('form, tr, li, div') ?? row, /^Note/, 'no smoldering, checked west dock');
    await click(row, /^Record/, h);
    const f = document.querySelector('form[data-ww-form="timed-entry"]') as HTMLFormElement | null;
    if (f) {
      fill(f, /^Note/, 'no smoldering, checked west dock');
      await settle(h);
      await click(f, /^(Record|Save)$/, h);
    }
    const req = await request(http, '/api/v1/records/work_order/w1/timed-plans/p1/entries', 'POST', h);
    expect(req.request.body).toEqual(expect.objectContaining({ slotNo: 4, note: 'no smoldering, checked west dock' }));
  });

  it('TE_PEN47_AC3_GivenClosedOrder_WhenAddendumWithoutReason_ThenMessageAndNothingPosted', async () => {
    const { el, h, http } = await open('/work-orders/w1', TECH, AT(VIEW({ status: 'closed', statusLabel: 'Closed' }), 'ended_early'), DETAIL_ROUTE);
    const c = card(el, /^Timed entries$/)!;
    expect(c, 'a Timed entries card on a closed order').toBeTruthy();
    expect(button(c, /^Record/), 'no Record on a closed order').toBeFalsy();
    await click(c, /^Add addendum$/, h);
    const f = form(el, 'timed-addendum');
    fill(f, /^Note/, 'fire watch log sheet entry');
    await settle(h);
    await click(f, /^(Add addendum|Save)$/, h);
    expect(text(f)).toContain('Give a reason of at least 3 characters.');
    expect(http.match((r) => r.method === 'POST' && path(r) === '/api/v1/records/work_order/w1/timed-plans/p1/entries/addendum')).toHaveLength(0);
  });

  it('TE_PEN47_AC3_GivenClosedOrder_WhenAddendumWithReason_ThenPostsReason', async () => {
    const { el, h, http } = await open('/work-orders/w1', TECH, AT(VIEW({ status: 'closed', statusLabel: 'Closed' }), 'ended_early'), DETAIL_ROUTE);
    await click(card(el, /^Timed entries$/)!, /^Add addendum$/, h);
    const f = form(el, 'timed-addendum');
    const slot = field(f, /^Slot/);
    if (slot?.tagName === 'SELECT') choose(f, /^Slot/, '4');
    else fill(f, /^Slot/, '4');
    fill(f, /^Note/, 'fire watch log sheet entry');
    fill(f, /^Reason/, 'fire watch log sheet found, entry omitted from the system');
    await settle(h);
    await click(f, /^(Add addendum|Save)$/, h);
    const req = await request(http, '/api/v1/records/work_order/w1/timed-plans/p1/entries/addendum', 'POST', h);
    expect(req.request.body).toEqual(expect.objectContaining({ reason: 'fire watch log sheet found, entry omitted from the system' }));
    expect(Number(req.request.body.slotNo)).toBe(4);
  });
});
