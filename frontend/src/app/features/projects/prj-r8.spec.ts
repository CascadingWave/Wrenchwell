import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Route, Router, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Component } from '@angular/core';
import { Session } from '../../core/session';
import { Toast } from '../../shell/toast';
import { routes as appRoutes } from '../../app.routes';
import { WorkOrderDetailPage } from '../work-orders/wo-detail';

/**
 * Run 4 R8 frontend, projects (QA, red first: the screens do not exist yet). WOM-61 (entity, lifecycle, membership), WOM-62 minimal (read-time
 * roll-ups), WOM-63 minimal (progress, closing rule). Forks K147-K151 (briefs/r8_forks.md); Functional Spec Projects v1 section 10.
 * Every screen is reached through the ONE lazy parent the app declares at 'projects' (app.routes, loadChildren; K151), found at run time: while
 * it is missing every test lands on the blank page and fails on its own assertion (no import of a file that does not exist yet).
 * Routes: /projects (scr-prj-list), /projects/new (scr-prj-form), /projects/:id (scr-prj-detail; tabs Orders / Cost and time / Progress).
 * Forms (data-ww-form): prj-form (add/edit), prj-link (link orders dialog), prj-close (close dialog).
 * API contract (all /api/v1, camelCase; K147-K149; no C# DTOs exist yet, the field names below are QA proposals, marked in the gaps):
 *   GET  /projects -> { items[{ id, code, name, state draft|active|on_hold|closed|cancelled, ownerUserId, ownerName, siteIds, siteNames,
 *        plannedStart, plannedEnd, plannedBudgetCost?, plannedHours, orderCount, openOrderCount, progressPercent, rowVersion }], total }
 *   POST /projects { id (client UUID), name, description, ownerUserId, siteIds, plannedStart, plannedEnd, plannedBudgetCost, plannedHours,
 *        budgetRef } -> 201 the project (state draft, code PRJ-nnnn)
 *   GET  /projects/{id} -> the project + orders[{ id, number, title, status, statusLabel, siteId, siteName, assigneeName, dueDate, overdue,
 *        parentWorkOrderId }] + partialView; PUT /projects/{id} (rowVersion)
 *   POST /projects/{id}/transition { to, reason }            (close = { to: 'closed' }, projects.administer, closes NO work order)
 *   POST /projects/{id}/orders { workOrderIds[] }            (link; projects.edit)
 *   POST /projects/{id}/orders/remove { workOrderIds[] }     (unlink; projects.edit)
 *   GET  /projects/{id}/rollup -> { costsVisible, laborCost?, laborHours, partsCost?, otherCost?, totalCost?, downtimeHours, plannedBudgetCost?,
 *        plannedHours, rateMissing, partialView, asOf }   (money OMITTED without work_orders.view_costs, K148)
 *   GET  /projects/{id}/progress -> { total, open, completed, closed, cancelled, overdue, percent, partialView }   (K149)
 *   Work order view gains projectId, projectCode, projectName (flat; a nested project{ id, code, name } is also in the fixture).
 * Frontend: ONE lazy parent route 'projects' (children '', 'new', ':id'); exactly ONE new inline menu item "Projects" under Work orders
 * (projects.view) - asserted in shell/menu-run4-r8.spec.ts.
 * ACs here: WOM-61-AC1 (link orders; the project shows on each order), AC3 (close lists the open orders, no order changes), WOM-62-AC3 (no
 * view_costs: the cost section is replaced by a sentence, hours show), WOM-63-AC1 (60 percent, overdue 1), AC2 (partial view: "n orders not
 * visible", K148), AC3 (close overrides nothing: no work order request), AC4 (Close disabled with a reason without projects.administer). Server
 * ACs (403/404/422, isolation, audit, cross-project parent refusal) are backend tests; the 422 is asserted here only as a message in the dialog.
 * Contract gaps (one line each):
 * - every field name above is a QA proposal (no backend contract on disk at R8 QA time).
 * - the member list arrives inside GET /projects/{id} (orders[]): the contract names no GET /projects/{id}/orders.
 * - the "not visible" count: K148 says the view says "n orders not visible"; spec 7.3 / ruling R-J3 says NO hidden count ("Partial view"
 *   only). K148 (the binding fork) is asserted; the conflict is for the Orchestrator.
 * - the link picker searches GET /work-orders (q, siteId); the contract names no candidate route.
 * - the link POST answer is not fixed (results or the project); a 422 problem { detail } is shown in the dialog.
 * - close body { to: 'closed', reason } with reason optional (PJ6 names no reason guard).
 * Mockup-vs-contract differences (rulings F30-F35: mockup layout wins, binding fields go in the nearest section):
 * - mockup detail tabs Roll-ups / Work orders / History; the brief's Orders / Cost and time / Progress asserted (Work orders / Members accepted
 *   for Orders).
 * - mockup form has ONE Site select; spec 5.1 site_ids (multi): a select (single or multiple) or checkboxes accepted.
 * - mockup marks Start / End date required; spec 5.1 optional: not asserted either way. Mockup "Budget (USD)" = spec "Planned budget".
 * - mockup has no Activate, Planned hours, Budget reference; spec 10 binding (not asserted here except Activate in the E2E).
 * - mockup "Drop project" (form) = spec Cancel (PJ7): not asserted here.
 * - mockup close has no dialog; brief prj-close dialog asserted. Mockup has no link dialog; brief prj-link asserted.
 * - mockup list columns Number / Name / State / Owner / Dates / Work orders / Complete / Budget; asserted: code, name, state word, owner.
 * QA assumptions (one line each):
 * - the session's sites are Northgate Plant (s1) and Eastside Depot (s2); the owner picker reads GET /users.
 * - "disabled with a reason" = disabled (or aria-disabled) plus aria-describedby / title / nearby text naming the permission or role.
 * - a confirmation dialog on Remove is answered when shown (its Reason filled), never required.
 */

const SITE = { id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const SITE2 = { id: 's2', name: 'Eastside Depot', shortCode: 'ED1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const ALL = ['projects.view', 'projects.create', 'projects.edit', 'projects.administer', 'work_orders.view', 'work_orders.view_costs', 'sites.view', 'users.view'];
const without = (...p: string[]) => ALL.filter((x) => !p.includes(x));

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [SITE, SITE2],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = (ms = 0) => new Promise((r) => setTimeout(r, ms));

const seen: TestRequest[] = [];

async function pump(http: HttpTestingController, table: Record<string, unknown>, rounds = 8): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) {
      seen.push(r);
      const body = table[path(r.request)];
      r.flush((typeof body === 'function' ? (body as (q: TestRequest) => unknown)(r) : body) as object);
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

const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
const nameOf = (b: Element) => b.getAttribute('aria-label') || text(b);
const buttons = (root: ParentNode, name: RegExp) => [...root.querySelectorAll('button')].filter((b) => name.test(nameOf(b))) as HTMLButtonElement[];
const controls = (root: ParentNode, name: RegExp) =>
  [...root.querySelectorAll('button, a, [role="tab"], [role="menuitem"]')].filter((b) => name.test(nameOf(b))) as HTMLElement[];
const isOff = (c: HTMLElement) => (c as HTMLButtonElement).disabled === true || c.getAttribute('aria-disabled') === 'true';

type Control = HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement;

function fields(root: ParentNode, label: RegExp): Control[] {
  const out: Control[] = [];
  for (const l of [...root.querySelectorAll('label')]) {
    if (!label.test(text(l))) continue;
    const id = l.getAttribute('for');
    const c = id ? (root.querySelector(`[id="${id}"]`) ?? l.ownerDocument.getElementById(id)) : l.querySelector('input, select, textarea');
    if (c && !out.includes(c as Control)) out.push(c as Control);
  }
  return out;
}

const field = (root: ParentNode, label: RegExp): Control | null => fields(root, label)[0] ?? null;

function set(c: Control, value: string): void {
  c.value = value;
  c.dispatchEvent(new Event('input', { bubbles: true }));
  c.dispatchEvent(new Event('change', { bubbles: true }));
}

function fill(root: ParentNode, label: RegExp, value: string): void {
  const c = field(root, label);
  if (!c) throw new Error(`no field labelled ${label}`);
  set(c, value);
}

const labelOf = (c: HTMLElement) => text(c.id ? c.ownerDocument.querySelector(`label[for="${c.id}"]`) : null) || text(c.closest('label'));

function chooseIn(s: HTMLSelectElement, value: string, words: RegExp): void {
  const o = [...s.options].find((x) => x.value === value) ?? [...s.options].find((x) => words.test(text(x)));
  if (!o) throw new Error(`no option ${value} in ${labelOf(s)}`);
  if (s.multiple) o.selected = true;
  else s.value = o.value;
  s.dispatchEvent(new Event('change', { bubbles: true }));
}

function describedText(c: HTMLElement, root: ParentNode): string {
  const ids = (c.getAttribute('aria-describedby') ?? '').split(/\s+/).filter(Boolean);
  return ids.map((id) => text(root.querySelector(`[id="${id}"]`) ?? c.ownerDocument.getElementById(id))).join(' ');
}

/** The error text bound to a control: its aria-describedby, or the .ww-error inside its field. */
function errorAt(c: Element | null | undefined): string {
  if (!c) return '';
  const own = describedText(c as HTMLElement, document);
  const box = c.closest('.ww-field, fieldset, [role="group"]');
  return `${own} ${[...(box?.querySelectorAll('.ww-error, [role="alert"]') ?? [])].map((e) => text(e)).join(' ')}`.trim();
}

/** The reason a disabled control gives: aria-describedby, title, or the text of its nearest container. */
const reasonOf = (c: HTMLElement) => `${describedText(c, document)} ${c.getAttribute('title') ?? ''} ${text(c.closest('.ww-actions, .ww-field, div, p'))}`;

function maybeForm(...keys: string[]): HTMLFormElement | null {
  for (const key of keys) {
    const f = document.querySelector(`form[data-ww-form="${key}"]`) as HTMLFormElement | null;
    if (f) return f;
  }
  return null;
}

function form(...keys: string[]): HTMLFormElement {
  const f = maybeForm(...keys);
  if (!f) throw new Error(`no form ${keys.join(' / ')}`);
  return f;
}

const scopeOf = (f: HTMLFormElement): Element => f.closest('[role="dialog"], dialog, .cdk-overlay-pane, main, .ww-main') ?? f;

const submitOf = (f: HTMLFormElement, name: RegExp) =>
  (buttons(f, name).pop() ?? buttons(scopeOf(f), name).pop() ?? (f.querySelector('button[type="submit"]') as HTMLButtonElement));

/** The smallest table row / list item / card holding the needle. */
const rowOf = (root: ParentNode, needle: string) =>
  ([...root.querySelectorAll('tbody tr, li, .ww-card, [role="row"]')].filter((r) => text(r).includes(needle)).sort((a, b) => text(a).length - text(b).length)[0] as HTMLElement | undefined);

function wordEl(root: ParentNode, word: RegExp): HTMLElement | undefined {
  return ([...root.querySelectorAll('span, b, strong, em, li, td, div, p, dd')] as HTMLElement[]).filter((e) => word.test(text(e))).sort((a, b) => text(a).length - text(b).length)[0];
}

const ICON = 'svg, .ww-ico, [class*="icon"], [class*="ico"], img';
const hasIcon = (e: Element | undefined | null) => !!e && !!(e.querySelector(ICON) ?? e.parentElement?.querySelector(':scope > svg, :scope > .ww-ico'));

/** A short element (a KPI, a list line, a table row) whose text has the label and the number as a whole number. */
function figure(root: ParentNode, label: RegExp, n: number | string): HTMLElement | undefined {
  const num = new RegExp(`(^|[^\\d.,])${String(n).replace('.', '\\.')}(?![\\d])`);
  return ([...root.querySelectorAll('div, li, tr, dd, dt, p, span, section, dl')] as HTMLElement[])
    .filter((e) => label.test(text(e)) && num.test(text(e)) && text(e).length < 80)
    .sort((a, b) => text(a).length - text(b).length)[0];
}

const routerUrl = () => TestBed.inject(Router).url;

/** Everything the person can read, the routed page plus a dialog or toast outside it. */
const visible = (el: Element) => `${text(el)} ${text(document.querySelector('[role="dialog"], dialog, .cdk-overlay-container'))} ${TestBed.inject(Toast).current()?.text ?? ''}`;

// ------------------------------------------------------------------------------------------------ fixtures (synthetic)

const API = '/api/v1/projects';
const PRJ_URL = (id = 'p1') => `${API}/${id}`;
const ROLLUP_URL = (id = 'p1') => `${API}/${id}/rollup`;
const PROGRESS_URL = (id = 'p1') => `${API}/${id}/progress`;
const TRANSITION_URL = (id = 'p1') => `${API}/${id}/transition`;
const LINK_URL = (id = 'p1') => `${API}/${id}/orders`;
const UNLINK_URL = (id = 'p1') => `${API}/${id}/orders/remove`;

const ORDER = (o: Record<string, unknown> = {}) => ({
  id: 'w1', number: 'WO-000431', title: 'Replace drive motor, conveyor 2A', status: 'completed', statusLabel: 'Completed', siteId: 's1', siteName: 'Northgate Plant',
  assetName: 'Conveyor 2A', assigneeName: 'Tess Technician', dueDate: '2026-11-03', overdue: false, parentWorkOrderId: null, ...o,
});

const ORDERS = [
  ORDER(),
  ORDER({ id: 'w2', number: 'WO-000440', title: 'Replace belt, conveyor 2B', status: 'in_progress', statusLabel: 'In progress', assetName: 'Conveyor 2B' }),
  ORDER({ id: 'w3', number: 'WO-000446', title: 'Align rollers, conveyor 2C', status: 'scheduled', statusLabel: 'Scheduled', assetName: 'Conveyor 2C',
    assigneeName: 'Marco Reyes' }),
];

const P = (o: Record<string, unknown> = {}) => ({
  id: 'p1', code: 'PRJ-0007', name: 'Line 2 conveyor upgrade', description: 'Replace drive motors and belts on the Line 2 conveyors.', state: 'active',
  ownerUserId: 'u-sam', ownerName: 'Sam Supervisor', ownerActive: true, siteIds: ['s1'], siteNames: ['Northgate Plant'], plannedStart: '2026-10-05',
  plannedEnd: '2026-12-18', plannedBudgetCost: 42500, plannedHours: 340, budgetRef: null, orderCount: 3, openOrderCount: 2, progressPercent: 33,
  holdReason: null, cancelReason: null, activatedAt: '2026-10-05T14:00:00Z', closedAt: null, closedByName: null, openOrdersAtClose: null, rowVersion: 4,
  allowedTransitions: ['hold', 'close', 'cancel'], orders: ORDERS, partialView: false, ...o,
});

const PROJECTS = {
  items: [
    P(),
    P({ id: 'p2', code: 'PRJ-0006', name: 'Boiler 1 annual shutdown', state: 'draft', ownerUserId: 'u-priya', ownerName: 'Priya Nair', orderCount: 0, openOrderCount: 0,
      progressPercent: 0, plannedStart: '2027-01-11', plannedEnd: '2027-01-22', plannedBudgetCost: 18000 }),
    P({ id: 'p3', code: 'PRJ-0005', name: 'Compressor room relocation', state: 'on_hold', orderCount: 9, openOrderCount: 6, progressPercent: 33,
      holdReason: 'Waiting for the motor delivery' }),
    P({ id: 'p4', code: 'PRJ-0004', name: 'Signage refresh', state: 'closed', ownerUserId: 'u-marco', ownerName: 'Marco Reyes', orderCount: 12, openOrderCount: 0,
      progressPercent: 100 }),
    P({ id: 'p5', code: 'PRJ-0003', name: 'Warehouse lighting retrofit', state: 'cancelled', orderCount: 2, openOrderCount: 0, progressPercent: 0,
      cancelReason: 'Moved to the next budget year' }),
  ].map(({ orders: _o, ...rest }) => rest),
  total: 5,
};

const ROLLUP = (o: Record<string, unknown> = {}) => ({
  projectId: 'p1', costsVisible: true, laborCost: 2400, laborHours: 37, partsCost: 300, otherCost: 800, totalCost: 3500, downtimeHours: 4.5,
  plannedBudgetCost: 42500, plannedHours: 340, rateMissing: false, partialView: false, asOf: '2026-11-05T15:00:00Z', ...o,
});

/** Without work_orders.view_costs the server omits money (spec 3.7, K148): no cost key at all. */
const ROLLUP_NO_COST = (o: Record<string, unknown> = {}) => ({
  projectId: 'p1', costsVisible: false, laborHours: 37, downtimeHours: 4.5, plannedHours: 340, rateMissing: false, partialView: false, asOf: '2026-11-05T15:00:00Z', ...o,
});

/** WOM-63-AC1: 10 orders, 6 closed, 3 in progress, 1 overdue (open) -> 60 percent. */
const PROGRESS = (o: Record<string, unknown> = {}) => ({
  projectId: 'p1', total: 10, open: 4, completed: 0, closed: 6, cancelled: 0, overdue: 1, percent: 60, partialView: false, ...o,
});

const CANDIDATES = { items: [
  { id: 'w4', number: 'WO-000452', title: 'Replace seal on transfer pump 2', status: 'approved', statusLabel: 'Approved', siteId: 's1', siteName: 'Northgate Plant', projectId: null },
  { id: 'w5', number: 'WO-000460', title: 'Lubricate conveyor 2D bearings', status: 'approved', statusLabel: 'Approved', siteId: 's1', siteName: 'Northgate Plant', projectId: null },
], total: 2, page: 1, pageSize: 25 };

const COMMON: Record<string, unknown> = {
  '/api/v1/sites': [{ ...SITE }, { ...SITE2 }],
  '/api/v1/users': { items: [
    { id: 'u-sam', fullName: 'Sam Supervisor', name: 'Sam Supervisor', status: 'active' },
    { id: 'u-priya', fullName: 'Priya Nair', name: 'Priya Nair', status: 'active' },
    { id: 'u-marco', fullName: 'Marco Reyes', name: 'Marco Reyes', status: 'active' },
    { id: 'u-me', fullName: 'Avery Admin', name: 'Avery Admin', status: 'active' },
  ], total: 4 },
  '/api/v1/work-orders': CANDIDATES,
  '/api/v1/work-orders/lookups': { types: [], priorities: [], holdReasons: [], cancelReasons: [], declineReasons: [], sites: [{ id: 's1', name: 'Northgate Plant' }], locations: [] },
  '/api/v1/config/lists': [],
  [API]: PROJECTS,
  [PRJ_URL('p1')]: P(),
  [ROLLUP_URL('p1')]: ROLLUP(),
  [PROGRESS_URL('p1')]: PROGRESS(),
};

@Component({ template: '' })
class Blank {}

/** The one lazy parent the app declares for projects ('projects' with loadChildren), wherever it sits in app.routes. */
function projectsParent(list: Routes = appRoutes): Route | undefined {
  for (const r of list) {
    if (r.path === 'projects' && r.loadChildren) return r;
    const inner = r.children ? projectsParent(r.children) : undefined;
    if (inner) return inner;
  }
  return undefined;
}

function bed(): HttpTestingController {
  const parent = projectsParent();
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      ...(parent ? [{ path: 'projects', loadChildren: parent.loadChildren, canMatch: parent.canMatch, canActivate: parent.canActivate } as Route] : []),
      { path: '**', component: Blank },
    ])],
  });
  return TestBed.inject(HttpTestingController);
}

type Opened = { el: HTMLElement; h: RouterTestingHarness; http: HttpTestingController; table: Record<string, unknown> };

async function open(url: string, table: Record<string, unknown> = {}, permissions = ALL): Promise<Opened> {
  const http = bed();
  signInAs(permissions);
  const all = { ...COMMON, ...table };
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await pump(http, all);
  await nav;
  await settle(h);
  await pump(http, all, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http, table: all };
}

/** Answers the GETs a step makes after a click, then renders. */
async function step(o: Opened, table: Record<string, unknown> = {}): Promise<HTMLElement> {
  await settle(o.h);
  await pump(o.http, { ...o.table, ...table }, 4);
  await settle(o.h);
  o.el = o.h.routeNativeElement as HTMLElement;
  return o.el;
}

/** Opens a detail tab by its name (a role="tab", a link of the tab bar, or a button). */
async function tab(o: Opened, name: RegExp, table: Record<string, unknown> = {}): Promise<HTMLElement> {
  const t = controls(o.el, name)[0];
  expect(t, `the tab ${name}`).toBeTruthy();
  t.click();
  return step(o, table);
}

const ORDERS_TAB = /^(Orders|Work orders|Members)( \(\d+\))?$/;
const COST_TAB = /^Cost and time$/;
const PROGRESS_TAB = /^Progress$/;

/** Answers a confirmation dialog when one is shown (Reason filled), else nothing. */
async function confirmIfAsked(o: Opened, name: RegExp): Promise<void> {
  const d = document.querySelector('[role="dialog"], dialog[open]');
  if (!d) return;
  const reason = field(d, /^Reason/);
  if (reason) set(reason, 'Unit: moved to another job');
  await settle(o.h);
  buttons(d, name).pop()?.click();
  await settle(o.h);
}

const posts = (o: Opened, url: string) => o.http.match((r) => r.method === 'POST' && path(r) === url);
const woWrites = (o: Opened) => o.http.match((r) => r.method !== 'GET' && path(r).startsWith('/api/v1/work-orders'));

afterEach(() => {
  seen.length = 0;
  vi.restoreAllMocks();
});

// ================================================================================================ scr-prj-list

describe('scr-prj-list (WOM-61)', () => {
  it('PRJ_LIST_GivenProjects_WhenOpened_ThenEachRowShowsCodeNameOwnerAndTheStateWordWithAnIcon', async () => {
    const { el } = await open('/projects');
    expect(text(el.querySelector('h1'))).toMatch(/^Projects$/);
    expect(seen.some((r) => path(r.request) === API), 'GET /projects').toBe(true);
    const cases: [string, string, RegExp, string][] = [
      ['PRJ-0007', 'Line 2 conveyor upgrade', /^Active$/, 'Sam Supervisor'],
      ['PRJ-0006', 'Boiler 1 annual shutdown', /^Draft$/, 'Priya Nair'],
      ['PRJ-0005', 'Compressor room relocation', /^On hold$/, 'Sam Supervisor'],
      ['PRJ-0004', 'Signage refresh', /^Closed$/, 'Marco Reyes'],
      ['PRJ-0003', 'Warehouse lighting retrofit', /^Cancelled$/, 'Sam Supervisor'],
    ];
    for (const [code, name, state, owner] of cases) {
      const r = rowOf(el, code);
      expect(r, `the row of ${code}`).toBeTruthy();
      expect(text(r)).toContain(name);
      expect(text(r), `${code} owner`).toContain(owner);
      const w = wordEl(r!, state);
      expect(w, `${code} state word ${state}`).toBeTruthy();
      expect(hasIcon(w), `${code} state chip carries an icon`).toBe(true);
    }
  });

  it('PRJ_LIST_GivenProjectsCreate_WhenOpened_ThenNewProjectIsOfferedAndOpensTheForm', async () => {
    const o = await open('/projects');
    const c = controls(o.el, /^New project$/)[0];
    expect(c, 'New project').toBeTruthy();
    expect(isOff(c)).toBe(false);
    c.click();
    await step(o);
    expect(routerUrl()).toBe('/projects/new');
    // the form screen is lazy loaded: on a slow machine it needs more than one settle, so wait for it
    for (let i = 0; i < 40 && !maybeForm('prj-form'); i++) {
      await new Promise((r) => setTimeout(r, 100));
      await step(o);
    }
    expect(maybeForm('prj-form'), 'the prj-form').toBeTruthy();
  });

  it('PRJ_LIST_GivenNoProjectsCreate_WhenOpened_ThenNewProjectIsAbsentOrDisabled', async () => {
    const { el } = await open('/projects', {}, without('projects.create', 'projects.edit', 'projects.administer'));
    expect(rowOf(el, 'PRJ-0007'), 'rows rendered').toBeTruthy();
    for (const c of controls(el, /^New project$/)) expect(isOff(c), 'New project disabled').toBe(true);
  });

  it('PRJ_LIST_GivenNoProjects_WhenOpened_ThenTheEmptyStateSaysNoProjectsYet', async () => {
    const { el } = await open('/projects', { [API]: { items: [], total: 0 } });
    expect(text(el)).toMatch(/No projects yet/);
  });
});

// ================================================================================================ scr-prj-form

const prjForm = () => form('prj-form');
const SAVE = /^Save( project| as draft)?$/i;

async function chooseSite(o: Opened): Promise<void> {
  const s = fields(prjForm(), /^Sites?\b/).find((c) => c.tagName === 'SELECT') as HTMLSelectElement | undefined;
  if (s) chooseIn(s, 's1', /Northgate Plant/);
  else {
    const box = ([...prjForm().querySelectorAll('input[type="checkbox"]')] as HTMLInputElement[]).find((c) => /Northgate Plant/.test(labelOf(c)));
    if (!box) throw new Error('no site control naming Northgate Plant');
    if (!box.checked) box.click();
  }
  await step(o);
}

async function chooseOwner(o: Opened): Promise<void> {
  const s = fields(prjForm(), /^Owner\b/).find((c) => c.tagName === 'SELECT') as HTMLSelectElement | undefined;
  if (s) chooseIn(s, 'u-sam', /Sam Supervisor/);
  else fill(prjForm(), /^Owner\b/, 'Sam Supervisor');
  await step(o);
}

async function fillValid(o: Opened, name = 'Line 3 packer rebuild'): Promise<void> {
  fill(prjForm(), /^Name\b/, name);
  const d = field(prjForm(), /^Description\b/);
  if (d) set(d, 'Rebuild the Line 3 packer gearbox.');
  await chooseSite(o);
  await chooseOwner(o);
  fill(prjForm(), /^(Planned )?start( date)?\b/i, '2026-10-05');
  fill(prjForm(), /^(Planned )?end( date)?\b/i, '2026-12-18');
  const b = field(prjForm(), /^(Planned )?budget\b/i);
  if (b) set(b, '42500.00');
  await step(o);
}

describe('scr-prj-form (WOM-61, prj-form)', () => {
  it('PRJ_FORM_GivenNameSiteAndOwner_WhenSaved_ThenItPostsOneProjectWithAClientId', async () => {
    const o = await open('/projects/new');
    expect(maybeForm('prj-form'), 'data-ww-form prj-form').toBeTruthy();
    await fillValid(o);
    submitOf(prjForm(), SAVE).click();
    await step(o);
    const sent = posts(o, API);
    expect(sent.length, 'one POST /projects').toBe(1);
    const body = sent[0].request.body as Record<string, unknown> & { siteIds?: string[]; siteId?: string };
    expect(body['name']).toBe('Line 3 packer rebuild');
    expect(body['ownerUserId']).toBe('u-sam');
    expect(body.siteIds ?? [body.siteId], 'the site goes as siteIds').toContain('s1');
    expect(String(body['plannedStart'] ?? '')).toMatch(/^2026-10-05/);
    expect(String(body['plannedEnd'] ?? '')).toMatch(/^2026-12-18/);
    expect(String(body['id'] ?? body['clientId'] ?? ''), 'a client UUID (spec 3.6, idempotent create)').toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i);
    sent[0].flush(P({ id: 'p9', code: 'PRJ-0008', name: 'Line 3 packer rebuild', state: 'draft', orders: [], orderCount: 0, rowVersion: 1 }), { status: 201, statusText: 'Created' });
    await step(o, { [PRJ_URL('p9')]: P({ id: 'p9', code: 'PRJ-0008', name: 'Line 3 packer rebuild', state: 'draft', orders: [], orderCount: 0, rowVersion: 1 }),
      [ROLLUP_URL('p9')]: ROLLUP({ projectId: 'p9' }), [PROGRESS_URL('p9')]: PROGRESS({ projectId: 'p9', total: 0, open: 0, closed: 0, overdue: 0, percent: 0 }) });
    expect(visible(o.el), 'the new number is shown').toContain('PRJ-0008');
  });

  it('PRJ_FORM_GivenNoName_WhenSaved_ThenRefusedAtTheNameFieldAndNothingPosted', async () => {
    const o = await open('/projects/new');
    await fillValid(o);
    fill(prjForm(), /^Name\b/, '');
    await step(o);
    submitOf(prjForm(), SAVE).click();
    await step(o);
    expect(posts(o, API).length, 'no POST without a name').toBe(0);
    expect(errorAt(field(prjForm(), /^Name\b/)), 'the error is at Name').toMatch(/name/i);
  });

  it('PRJ_FORM_GivenAWhitespaceName_WhenSaved_ThenRefusedAtTheNameField', async () => {
    const o = await open('/projects/new');
    await fillValid(o, '   ');
    submitOf(prjForm(), SAVE).click();
    await step(o);
    expect(posts(o, API).length, 'no POST with a blank name').toBe(0);
    expect(errorAt(field(prjForm(), /^Name\b/))).toMatch(/name/i);
  });

  it('PRJ_FORM_GivenAnEndBeforeTheStart_WhenSaved_ThenRefusedAtTheEndDateAndNothingPosted', async () => {
    const o = await open('/projects/new');
    await fillValid(o);
    fill(prjForm(), /^(Planned )?end( date)?\b/i, '2026-10-01');
    await step(o);
    submitOf(prjForm(), SAVE).click();
    await step(o);
    expect(posts(o, API).length, 'no POST with end before start').toBe(0);
    expect(errorAt(field(prjForm(), /^(Planned )?end( date)?\b/i)), 'the error is at the end date').toMatch(/start|before|after|end/i);
  });

  it('PRJ_FORM_GivenNoViewCosts_WhenOpened_ThenThereIsNoBudgetField', async () => {
    await open('/projects/new', {}, without('work_orders.view_costs'));
    expect(maybeForm('prj-form'), 'the form').toBeTruthy();
    expect(field(prjForm(), /^(Planned )?budget\b/i), 'money needs view_costs (spec 5.1)').toBeNull();
  });
});

// ================================================================================================ scr-prj-detail

describe('scr-prj-detail header and tabs (WOM-61, WOM-62, WOM-63)', () => {
  it('PRJ_DETAIL_GivenAProject_WhenOpened_ThenNameCodeStateAndTheTabsOrdersCostAndTimeProgressShow', async () => {
    const { el } = await open('/projects/p1');
    expect(seen.some((r) => path(r.request) === PRJ_URL('p1')), 'GET /projects/p1').toBe(true);
    expect(text(el.querySelector('h1'))).toContain('Line 2 conveyor upgrade');
    expect(text(el)).toContain('PRJ-0007');
    expect(text(el)).toContain('Sam Supervisor');
    const w = wordEl(el, /^Active$/);
    expect(w, 'the state word').toBeTruthy();
    expect(hasIcon(w), 'the state chip carries an icon').toBe(true);
    for (const t of [ORDERS_TAB, COST_TAB, PROGRESS_TAB]) expect(controls(el, t).length, `the tab ${t}`).toBeGreaterThan(0);
  });

  it('WOM61_ORDERS_GivenMembers_WhenTheOrdersTabIsOpen_ThenEveryMemberOrderIsListedWithItsStatus', async () => {
    const o = await open('/projects/p1');
    const el = await tab(o, ORDERS_TAB);
    for (const [n, title, status] of [['WO-000431', 'Replace drive motor, conveyor 2A', /Completed/], ['WO-000440', 'Replace belt, conveyor 2B', /In progress/],
      ['WO-000446', 'Align rollers, conveyor 2C', /Scheduled/]] as [string, string, RegExp][]) {
      const r = rowOf(el, n);
      expect(r, `the row of ${n}`).toBeTruthy();
      expect(text(r)).toContain(title);
      expect(text(r)).toMatch(status);
    }
  });

  it('PRJ_DETAIL_GivenNoMembers_WhenTheOrdersTabIsOpen_ThenItSaysThereAreNoWorkOrders', async () => {
    const o = await open('/projects/p1', { [PRJ_URL('p1')]: P({ orders: [], orderCount: 0, openOrderCount: 0 }),
      [PROGRESS_URL('p1')]: PROGRESS({ total: 0, open: 0, closed: 0, overdue: 0, percent: 0 }) });
    const el = await tab(o, ORDERS_TAB);
    expect(text(el)).toMatch(/No work orders/i);
  });
});

describe('scr-prj-detail link and unlink (WOM-61-AC1, prj-link)', () => {
  async function openLink(o: Opened): Promise<HTMLFormElement> {
    await tab(o, ORDERS_TAB);
    const add = controls(o.el, /^(Add work orders|Link (work )?orders|Add orders)$/i)[0];
    expect(add, 'Add work orders').toBeTruthy();
    expect(isOff(add)).toBe(false);
    add.click();
    await step(o);
    const f = form('prj-link');
    const q = field(f, /^(Search|Find|Work order|Number)/i);
    if (q) {
      set(q, 'WO-0004');
      await step(o);
    }
    return form('prj-link');
  }

  /** Ticks the candidate whose label or row names the order number. */
  function pick(f: HTMLFormElement, number: string): void {
    const box = ([...f.querySelectorAll('input[type="checkbox"]')] as HTMLInputElement[])
      .find((c) => labelOf(c).includes(number) || text(c.closest('tr, li, [role="row"], [role="option"]')).includes(number));
    if (!box) throw new Error(`no checkbox for ${number} in prj-link`);
    if (!box.checked) box.click();
  }

  it('WOM61_AC1_GivenTwoCandidates_WhenBothArePickedAndLinked_ThenOnePostCarriesBothIds', async () => {
    const o = await open('/projects/p1');
    const f = await openLink(o);
    expect(seen.some((r) => path(r.request) === '/api/v1/work-orders'), 'the picker reads the work order list').toBe(true);
    pick(f, 'WO-000452');
    pick(f, 'WO-000460');
    await step(o);
    submitOf(form('prj-link'), /^(Add|Link)( (selected|work orders|orders))?( \(\d+\))?$/i).click();
    await step(o);
    const sent = posts(o, LINK_URL());
    expect(sent.length, 'one POST /projects/p1/orders').toBe(1);
    const ids = (sent[0].request.body as { workOrderIds: string[] }).workOrderIds;
    expect([...ids].sort()).toEqual(['w4', 'w5']);
    const after = P({ orders: [...ORDERS, ORDER({ id: 'w4', number: 'WO-000452', title: 'Replace seal on transfer pump 2', status: 'approved', statusLabel: 'Approved' }),
      ORDER({ id: 'w5', number: 'WO-000460', title: 'Lubricate conveyor 2D bearings', status: 'approved', statusLabel: 'Approved' })], orderCount: 5, rowVersion: 5 });
    sent[0].flush({ added: ['w4', 'w5'], refused: [], project: after });
    o.table = { ...o.table, [PRJ_URL('p1')]: after };
    const el = await step(o);
    await tab(o, ORDERS_TAB);
    expect(rowOf(el, 'WO-000452') ?? rowOf(o.el, 'WO-000452'), 'the linked order is listed').toBeTruthy();
    expect(text(o.el)).toContain('WO-000460');
  });

  it('WOM61_AC2_GivenTheServerRefusesTheLink_WhenLinked_ThenTheReasonIsShownInTheDialog', async () => {
    const o = await open('/projects/p1');
    const f = await openLink(o);
    pick(f, 'WO-000460');
    await step(o);
    submitOf(form('prj-link'), /^(Add|Link)( (selected|work orders|orders))?( \(\d+\))?$/i).click();
    await step(o);
    const sent = posts(o, LINK_URL());
    expect(sent.length).toBe(1);
    sent[0].flush({ title: 'Not linked', status: 422, code: 'parent_in_other_project', detail: 'WO-000460: its parent work order is in another project.' },
      { status: 422, statusText: 'Unprocessable Entity' });
    await step(o);
    expect(visible(o.el), 'the refusal reason').toMatch(/parent work order is in another project/);
  });

  it('WOM61_UNLINK_GivenAMember_WhenRemoved_ThenItPostsTheOrderIdToOrdersRemove', async () => {
    const o = await open('/projects/p1');
    await tab(o, ORDERS_TAB);
    const r = rowOf(o.el, 'WO-000440');
    expect(r, 'the row of WO-000440').toBeTruthy();
    const rm = buttons(r!, /^(Remove|Unlink)\b/i)[0];
    expect(rm, 'Remove on the row').toBeTruthy();
    rm.click();
    await step(o);
    await confirmIfAsked(o, /^(Remove|Unlink|Confirm)\b/i);
    await step(o);
    const sent = posts(o, UNLINK_URL());
    expect(sent.length, 'one POST /projects/p1/orders/remove').toBe(1);
    expect((sent[0].request.body as { workOrderIds: string[] }).workOrderIds).toEqual(['w2']);
    expect(woWrites(o).length, 'the order itself is not written').toBe(0);
  });

  it('PRJ_LINK_GivenNoProjectsEdit_WhenOpened_ThenAddWorkOrdersAndRemoveAreAbsentOrDisabled', async () => {
    const o = await open('/projects/p1', {}, without('projects.edit', 'projects.create', 'projects.administer'));
    await tab(o, ORDERS_TAB);
    expect(rowOf(o.el, 'WO-000440'), 'rows rendered').toBeTruthy();
    for (const c of controls(o.el, /^(Add work orders|Link (work )?orders|Add orders|Remove|Unlink)\b/i)) expect(isOff(c), nameOf(c)).toBe(true);
  });
});

describe('scr-prj-detail Cost and time (WOM-62, K148)', () => {
  it('WOM62_GivenViewCosts_WhenTheTabIsOpen_ThenTotalCostAndLaborHoursShowFromTheReadTimeRollup', async () => {
    const o = await open('/projects/p1');
    const el = await tab(o, COST_TAB);
    expect(seen.some((r) => path(r.request) === ROLLUP_URL()), 'GET /projects/p1/rollup').toBe(true);
    expect(text(el), 'total cost 3,500 USD').toMatch(/3,500(\.00)?/);
    expect(figure(el, /hours|\bh\b/i, 37) ?? figure(el, /hours|\bh\b/i, '37.0'), 'labor hours 37').toBeTruthy();
    expect(text(el), 'downtime').toMatch(/downtime/i);
  });

  it('WOM62_AC3_GivenNoViewCosts_WhenTheTabIsOpen_ThenNoMoneyIsShownASentenceSaysWhyAndHoursStillShow', async () => {
    const o = await open('/projects/p1', { [ROLLUP_URL('p1')]: ROLLUP_NO_COST(), [PRJ_URL('p1')]: (() => {
      const { plannedBudgetCost: _b, ...rest } = P();
      return rest;
    })() }, without('work_orders.view_costs'));
    const el = await tab(o, COST_TAB);
    const t = text(el);
    expect(t, 'no money').not.toMatch(/\$\s?\d|\d+\.\d\d\s?USD|3,500|42,500/);
    expect(t, 'a sentence replaces the cost section').toMatch(/cost[^.]*\b(permission|view_costs|not shown|hidden|need)/i);
    expect(figure(el, /hours|\bh\b/i, 37) ?? figure(el, /hours|\bh\b/i, '37.0'), 'hours still show').toBeTruthy();
  });

  it('WOM62_GivenARateMissing_WhenTheTabIsOpen_ThenItSaysRateMissingNeverZero', async () => {
    const o = await open('/projects/p1', { [ROLLUP_URL('p1')]: ROLLUP({ rateMissing: true, laborCost: null, totalCost: null }) });
    const el = await tab(o, COST_TAB);
    expect(text(el)).toMatch(/Rate missing/);
  });

  it('K148_GivenOrdersAtSitesTheViewerCannotSee_WhenTheTabIsOpen_ThenItSaysNOrdersNotVisible', async () => {
    const o = await open('/projects/p1', { [ROLLUP_URL('p1')]: ROLLUP({ partialView: true }), [PRJ_URL('p1')]: P({ partialView: true }),
      [PROGRESS_URL('p1')]: PROGRESS({ partialView: true }) });
    await tab(o, COST_TAB);
    // Developer edit (K154): spec 7.3 / R-J3 - a partial view is stated WITHOUT a count of hidden orders (no leak across sites)
    expect(visible(o.el), 'the partial-view note').toMatch(/Partial view/i);
    expect(visible(o.el), 'no hidden count').not.toMatch(/\b\d+ (work )?orders? (are )?not visible\b/i);
  });
});

describe('scr-prj-detail Progress (WOM-63, K149)', () => {
  it('WOM63_AC1_GivenTenOrdersSixClosedOneOverdue_WhenTheTabIsOpen_Then60PercentOverdue1AndTheCountsByStatus', async () => {
    const o = await open('/projects/p1');
    const el = await tab(o, PROGRESS_TAB);
    expect(seen.some((r) => path(r.request) === PROGRESS_URL()), 'GET /projects/p1/progress').toBe(true);
    expect(text(el)).toMatch(/\b60\s?%/);
    expect(figure(el, /Overdue/i, 1), 'overdue 1').toBeTruthy();
    expect(figure(el, /\bOpen\b/i, 4), 'open 4').toBeTruthy();
    expect(figure(el, /\bClosed\b/i, 6), 'closed 6').toBeTruthy();
    expect(figure(el, /\bCompleted\b/i, 0), 'completed 0').toBeTruthy();
    expect(figure(el, /\bCancelled\b/i, 0), 'cancelled 0').toBeTruthy();
  });

  it('WOM63_AC1_GivenTheFigure_WhenShown_ThenTheFormulaIsStated', async () => {
    const o = await open('/projects/p1');
    const el = await tab(o, PROGRESS_TAB);
    const all = `${text(el)} ${[...el.querySelectorAll('[title]')].map((e) => e.getAttribute('title')).join(' ')}`;
    expect(all, 'the formula (spec 7.4)').toMatch(/(Completed|completed)[^.]*(Closed|closed)/);
  });

  it('WOM63_AC2_GivenAPartialView_WhenTheTabIsOpen_ThenItSaysNOrdersNotVisible', async () => {
    const o = await open('/projects/p1', { [PROGRESS_URL('p1')]: PROGRESS({ total: 6, open: 2, closed: 4, overdue: 0, percent: 67, partialView: true }),
      [PRJ_URL('p1')]: P({ partialView: true }), [ROLLUP_URL('p1')]: ROLLUP({ partialView: true }) });
    await tab(o, PROGRESS_TAB);
    expect(visible(o.el)).toMatch(/Partial view/i); // Developer edit (K154)
    expect(visible(o.el)).not.toMatch(/\b\d+ (work )?orders? (are )?not visible\b/i);
    expect(text(o.el)).toMatch(/\b67\s?%/);
  });

  it('E22_GivenNoMembers_WhenTheTabIsOpen_ThenNoDivisionByZeroIsShown', async () => {
    const o = await open('/projects/p1', { [PRJ_URL('p1')]: P({ orders: [], orderCount: 0, openOrderCount: 0 }),
      [PROGRESS_URL('p1')]: PROGRESS({ total: 0, open: 0, closed: 0, overdue: 0, percent: null }) });
    const el = await tab(o, PROGRESS_TAB);
    expect(text(el)).not.toMatch(/NaN|Infinity/);
    expect(text(el)).toMatch(/No work orders/i);
  });
});

describe('scr-prj-detail Close (WOM-61-AC3, WOM-63-AC3, WOM-63-AC4, prj-close)', () => {
  const CLOSE = /^Close( project)?$/;

  it('WOM61_AC3_GivenOpenMembers_WhenCloseIsPressed_ThenTheDialogListsTheOpenOrdersAndSaysNoOrderIsClosed', async () => {
    const o = await open('/projects/p1');
    const c = controls(o.el, CLOSE)[0];
    expect(c, 'Close project').toBeTruthy();
    expect(isOff(c)).toBe(false);
    c.click();
    await step(o);
    const f = form('prj-close');
    const d = scopeOf(f);
    expect(text(d), 'open order WO-000440').toContain('WO-000440');
    expect(text(d), 'open order WO-000446').toContain('WO-000446');
    expect(text(d), 'the closing rule').toMatch(/does not close any work order|no work order is closed/i);
  });

  it('WOM63_AC3_GivenTheDialog_WhenConfirmed_ThenItPostsTheTransitionToClosedAndNoWorkOrderIsWritten', async () => {
    const o = await open('/projects/p1');
    controls(o.el, CLOSE)[0].click();
    await step(o);
    const f = form('prj-close');
    const reason = field(f, /^Reason/);
    if (reason) set(reason, 'Shutdown finished; two orders carry on');
    await step(o);
    submitOf(form('prj-close'), /^(Close( project)?|Confirm)$/).click();
    await step(o);
    const sent = posts(o, TRANSITION_URL());
    expect(sent.length, 'one POST /projects/p1/transition').toBe(1);
    expect((sent[0].request.body as { to: string }).to).toBe('closed');
    expect(woWrites(o).length, 'closing closes no work order').toBe(0);
    const closed = P({ state: 'closed', closedAt: '2026-11-06T15:00:00Z', closedByName: 'Avery Admin', openOrdersAtClose: 2, allowedTransitions: [], rowVersion: 5 });
    sent[0].flush(closed);
    o.table = { ...o.table, [PRJ_URL('p1')]: closed };
    const el = await step(o);
    expect(wordEl(el, /^Closed$/), 'the state word Closed').toBeTruthy();
  });

  it('WOM63_AC4_GivenNoProjectsAdminister_WhenOpened_ThenCloseIsDisabledWithAReason', async () => {
    const o = await open('/projects/p1', {}, without('projects.administer'));
    const c = controls(o.el, CLOSE)[0];
    expect(c, 'Close is shown (disabled), UI Standard 9.4').toBeTruthy();
    expect(isOff(c), 'Close disabled').toBe(true);
    expect(reasonOf(c), 'the reason names the permission or role').toMatch(/administer|permission|Supervisor|Administrator/i);
  });

  it('E11_GivenAClosedProject_WhenOpened_ThenCloseAndAddWorkOrdersAreAbsentOrDisabled', async () => {
    const o = await open('/projects/p1', { [PRJ_URL('p1')]: P({ state: 'closed', closedAt: '2026-08-14T15:00:00Z', allowedTransitions: [], openOrdersAtClose: 2 }) });
    await tab(o, ORDERS_TAB);
    for (const c of controls(o.el, /^(Close( project)?|Add work orders|Link (work )?orders|Add orders|Remove|Unlink)\b/i)) expect(isOff(c), nameOf(c)).toBe(true);
  });
});

// ================================================================================================ scr-wom-detail project chip

const LINE = (o: Record<string, unknown> = {}) => ({
  lineId: 'l1', assetId: 'a1', name: 'Conveyor 2B', tag: 'AST-000100', shortCode: 'AST-000100', safetyCritical: false, outcome: null, failureOccurredAt: null,
  failureTimeUnknown: false, notes: null, rowVersion: 1, skipReason: null, ...o,
});

/** A synthetic manual order (WorkOrderView, camelCase; the wo-r5b fixture) with or without the project fields. */
function WO(o: Record<string, unknown> = {}) {
  return {
    id: 'w2', number: 'WO-000440', title: 'Replace belt, conveyor 2B', description: null, status: 'in_progress', statusLabel: 'In progress', priorStatus: null,
    typeId: 't-cm', typeLabel: 'Corrective', closeoutLevel: 'routine', priorityId: 'p-routine', priorityLabel: 'Routine', siteId: 's1', siteName: 'Northgate Plant',
    siteTimeZone: 'America/Chicago', locationId: 'l1', locationName: 'Line 2', locationPath: 'Northgate Plant / Line 2', assets: [LINE()],
    safetyFlag: false, safetyFlagOverridden: false, safetyFlagOverrideReason: null, plannedWork: true, source: 'manual', requestId: null, pmScheduleId: null,
    generated: false, imported: false, kpiExcluded: false, dueDate: '2026-11-10', scheduledStart: null, scheduledEnd: null, estimatedHours: 6, contactUserId: null,
    contactUserName: null, requesterUserId: null, qrCode: 'WO-000440', createdAt: '2026-11-01T12:00:00Z', createdBy: 'u-me', createdByName: 'Avery Admin',
    rowVersion: 3, allowedTransitions: [], clock: null, customFields: [], assignees: [], approval: null,
    projectId: null, projectCode: null, projectName: null, project: null, ...o,
  };
}

const IN_PROJECT = () => WO({ projectId: 'p1', projectCode: 'PRJ-0007', projectName: 'Line 2 conveyor upgrade',
  project: { id: 'p1', code: 'PRJ-0007', name: 'Line 2 conveyor upgrade' } });

describe('scr-wom-detail project chip (WOM-61-AC1, spec 7.1, ruling R-J5)', () => {
  let http: HttpTestingController;
  let harness: RouterTestingHarness;

  async function openOrder(view: object, permissions: string[]): Promise<HTMLElement> {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'work-orders/:id', component: WorkOrderDetailPage }])] });
    http = TestBed.inject(HttpTestingController);
    signInAs(permissions);
    harness = await RouterTestingHarness.create();
    await harness.navigateByUrl('/work-orders/w2');
    for (let i = 0; i < 10; i++) {
      await tick();
      harness.detectChanges();
      for (const req of http.match((r) => r.method === 'GET' && (r.url === '/api/v1/work-orders/w2' || r.url === '/api/v1/work-orders/w2/history'))) {
        req.flush(req.request.url.endsWith('/history') ? [] : view);
      }
    }
    return harness.routeNativeElement as HTMLElement;
  }

  const projectLinks = (el: ParentNode) => [...el.querySelectorAll('a')].filter((a) => /\/projects\/p1(\b|$)/.test(a.getAttribute('href') ?? '')) as HTMLAnchorElement[];

  it('WOM61_AC1_GivenAnOrderInAProjectAndProjectsView_WhenOpened_ThenTheProjectShowsAsALinkToTheProject', async () => {
    const el = await openOrder(IN_PROJECT(), ['work_orders.view', 'work_orders.execute', 'work_orders.edit', 'projects.view']);
    expect(text(el.querySelector('h1'))).toContain('WO-000440');
    const links = projectLinks(el);
    expect(links.length, 'a link to /projects/p1').toBeGreaterThan(0);
    expect(text(links[0]), 'the chip names the project').toMatch(/PRJ-0007|Line 2 conveyor upgrade/);
  });

  it('RJ5_GivenAnOrderInAProjectWithoutProjectsView_WhenOpened_ThenTheNameShowsWithNoLink', async () => {
    const el = await openOrder(IN_PROJECT(), ['work_orders.view', 'work_orders.execute']);
    expect(text(el), 'the technician sees the project name').toContain('Line 2 conveyor upgrade');
    expect(projectLinks(el).length, 'no link').toBe(0);
  });

  it('PRJ_WO_GivenAnOrderWithNoProject_WhenOpened_ThenNoProjectChip', async () => {
    const el = await openOrder(WO(), ['work_orders.view', 'projects.view']);
    expect(text(el.querySelector('h1'))).toContain('WO-000440');
    expect(projectLinks(el).length).toBe(0);
    expect(text(el)).not.toContain('PRJ-0007');
  });

  it('PRJ_WO_GivenTheProjectChip_WhenShown_ThenNoNewButtonStartsWithStartCloseApproveCompleteOrCancel', async () => {
    const perms = ['work_orders.view', 'work_orders.execute', 'work_orders.edit', 'projects.view', 'projects.edit'];
    const withProject = await openOrder(IN_PROJECT(), perms);
    const names = [...withProject.querySelectorAll('button')].map((b) => nameOf(b));
    TestBed.resetTestingModule();
    const plain = await openOrder(WO(), perms);
    const before = [...plain.querySelectorAll('button')].map((b) => nameOf(b));
    const added = names.filter((n) => !before.includes(n));
    for (const n of added) expect(n, 'a button added with the project').not.toMatch(/^(Start|Close|Approve|Complete|Cancel)/);
  });
});
