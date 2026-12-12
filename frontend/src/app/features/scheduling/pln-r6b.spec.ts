import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Component } from '@angular/core';
import { Session } from '../../core/session';
import { Preferences } from '../../shell/preferences';
import { schedulingRoutes } from './scheduling.routes';
import { WorkOrderDetailPage } from '../work-orders/wo-detail';

/**
 * Run 4 R6b frontend, planning (QA, red first: the backlog and print screens do not exist yet; a route that is not declared lands on the blank
 * page and every assertion on it is the expected red). Screens are reached through the LAZY scheduling routes (brief qa_r6bb; forks K118-K126),
 * so no component class name is guessed: /scheduling/backlog (scr-pln-backlog), /scheduling/print (scr-pln-print), plus the R6a screens
 * extended here (/scheduling/board, /scheduling/schedule/:workOrderId, /scheduling/availability). The WO detail is rendered whole (wo-r5b pattern).
 * API (all /api/v1, camelCase; no C# DTOs exist yet for R6b, so the fixtures follow the K120-K126 field lists):
 *   GET /scheduling/backlog?tab=ready|planned|on_hold&site&type&priority&assignee&team&assetClass&source&regulated&ready&page&pageSize&sort ->
 *     { items[{ workOrderId, number, title, assetLabel, locationName, type, priority, dueLocalDate, siteTzId, plannedLocalDate, agingBucket,
 *     readiness{ overall, reasons[] }, hardMaxWarning, assigneeName, rowVersion }], total, counts{ ready, planned, onHold } } (K120)
 *   saved views: PUT /me/preferences/scheduling.backlog.views through the shell Preferences store (K120)
 *   GET /scheduling/work-orders/{id}/readiness -> { overall ready|not_ready|unknown, forced, components[{ key, state, reason }] };
 *     POST .../readiness/force { reason } (scheduling.edit) (K121)
 *   GET /scheduling/print.csv?<filters> (scheduling.export + view) (K123); board response gains defaultDropLocalTime (K125)
 * Forms (data-ww-form): pln-backlog-view (save view), pln-force-ready (brief).
 * ACs: PLN-05 AC1 (Ready / Planned tabs with counts and aging), AC2 (a not-ready row shows its reason), AC4 (regulated pinned first with the
 * maximum shown; empty state with a next step); PLN-06 AC1 (all ok: Ready with each component listed), AC2 ("Parts not checked", not Ready),
 * AC3 ("permit expires <date>"), AC4 (qualification warning listed, save allowed: the preview test); force ready with a reason (K121 ruling);
 * PLN-11 AC3 (no export: Download CSV disabled with a reason), AC5 (print view: zone-labelled, controls outside the printed area), print CSV with
 * the filters; PLN-15 AC1 (capacity by craft line), crafts per person with the primary marked (K126); K125 (drop time from the response,
 * qualification warning in the preview, save allowed). PLN-05 AC3/AC5, PLN-06 AC5, PLN-11 AC1/AC2/AC4, PLN-15 AC2-AC4 are server rules (backend).
 * Contract gaps (one line each):
 * - backlog agingBucket: a display label ("8-14 days") (QA proposal; K120 names the field only).
 * - backlog hardMaxWarning: { localDate, pmNumber, pmName } or null (QA proposal); hardMaxLocalDate is also given for tolerance.
 * - backlog type / priority are display labels (typeLabel / priorityLabel also given).
 * - saved-view value shape is the builder's: the apply test replays the value the screen itself saved (no shape is guessed).
 * - readiness component reasons are server text ("permit expires 2026-11-09", "Parts not checked"); the screen may also own the parts wording.
 * - the backlog row expansion control: an [aria-expanded] button in the row, or a control named Readiness / Details / Show readiness.
 * - the print view's data: GET /scheduling/board with the inherited filters (view, date, rows, siteId) (QA proposal; K123 names only print.csv).
 * - print filters in the URL use the board's names: date, rows, siteId (view=week implied).
 * - crafts: GET /scheduling/crafts (or /scheduling/availability/crafts, or fields crafts / capacityByCraft on the availability answer) ->
 *   { people[{ userId, userName, crafts[{ name, primary, retired }] }], capacityByCraft[{ craft, availableHours, scheduledHours }] } (QA proposal).
 * - preview qualification warning: guard qualification_warned (K125) plus qualification{ missing[] } / qualificationWarnings[] (QA proposal).
 * Mockup-vs-spec differences resolved here (one line each; rulings F30-F35: mockup layout wins, binding spec fields in the nearest section):
 * - mockup routes /planning/backlog, /planning/print, /planning/readiness/:id; the brief /scheduling/backlog, /scheduling/print, panel on WO detail
 *   and backlog: the brief asserted.
 * - mockup backlog has no Ready/Planned/On hold tabs and columns Select, Estimate, Status; spec 7.3 tabs and columns (Asset, Location, Type,
 *   Planned date, Aging, Hard max, Assignee) are binding: the spec asserted; the mockup's extra columns are allowed.
 * - mockup backlog filter form key pln-backlog-filter; the brief names only pln-backlog-view (save view): only pln-backlog-view is asserted.
 * - mockup readiness words Ready / Needs attention / Blocked / Not checked; K121 overall ready|not_ready|unknown: "Not ready" or the mockup
 *   words accepted for not_ready.
 * - mockup readiness says "Readiness never blocks scheduling"; K121 force ready (mockup draws none): the brief's pln-force-ready asserted.
 * - mockup print buttons "Print" / "Export CSV"; spec "Print" / "Download CSV": either accepted. Mockup has no Include costs: spec asserted.
 * - mockup availability draws no crafts or capacity-by-craft line; K126 / spec 9 (capacity preview, crafts): the fork asserted.
 * QA assumptions (one line each):
 * - the backlog's site is the session's first site (s1); tabs are role tab (or buttons) whose names start Ready / Planned / On hold.
 * - "dimmed", "chip with icon": an svg / .ww-ico in the chip; Next is a button named Next.
 * - window.print is called directly by the Print button (spied).
 */

const SITE = { id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const ALL = ['scheduling.view', 'scheduling.create', 'scheduling.edit', 'scheduling.export', 'scheduling.move', 'scheduling.availability', 'scheduling.freeze',
  'work_orders.view', 'work_orders.edit'];
const without = (...p: string[]) => ALL.filter((x) => !p.includes(x));

function signInAs(permissions: string[], userId = 'u-me'): void {
  TestBed.inject(Session).me.set({
    user: { id: userId, name: 'Avery Admin', email: 'admin@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = (ms = 0) => new Promise((r) => setTimeout(r, ms));

function param(req: TestRequest, key: string): string | null {
  return req.request.params.get(key) ?? new URLSearchParams(req.request.urlWithParams.split('?')[1] ?? '').get(key);
}

async function request(http: HttpTestingController, url: string, method = 'GET', h?: { detectChanges(): void }): Promise<TestRequest> {
  for (let i = 0; i < 100; i++) {
    const found = http.match((r) => path(r) === url && r.method === method);
    if (found.length) return found[found.length - 1];
    await tick(i < 20 ? 0 : 25);
    h?.detectChanges();
  }
  throw new Error(`no ${method} request to ${url}`);
}

const pending = (http: HttpTestingController, url: string, method = 'POST') => http.match((r) => path(r) === url && r.method === method);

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
const selectField = (root: ParentNode, label: RegExp) => (fields(root, label).find((c) => c.tagName === 'SELECT') ?? null) as HTMLSelectElement | null;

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

function chooseValue(root: ParentNode, label: RegExp, value: string, words: RegExp): void {
  const s = selectField(root, label);
  if (s) {
    const o = [...s.options].find((x) => x.value === value) ?? [...s.options].find((x) => words.test(text(x)));
    if (!o) throw new Error(`no option ${value} in ${label}`);
    s.value = o.value;
    s.dispatchEvent(new Event('change', { bubbles: true }));
    return;
  }
  const radios = ([...root.querySelectorAll('fieldset, [role="radiogroup"], [role="group"]')] as HTMLElement[])
    .filter((g) => label.test(text(g.querySelector('legend')) || g.getAttribute('aria-label') || ''))
    .flatMap((g) => [...g.querySelectorAll('input[type="radio"]')] as HTMLInputElement[]);
  const r = radios.find((x) => x.value === value) ?? radios.find((x) => words.test(labelOf(x)));
  if (!r) throw new Error(`no select or radio group ${label} with ${value}`);
  r.click();
}

function describedText(c: HTMLElement, root: ParentNode): string {
  const ids = (c.getAttribute('aria-describedby') ?? '').split(/\s+/).filter(Boolean);
  return ids.map((id) => text(root.querySelector(`[id="${id}"]`) ?? c.ownerDocument.getElementById(id))).join(' ');
}

const errorsText = (root: ParentNode) =>
  [...root.querySelectorAll('.ww-error, [role="alert"], .is-invalid, [aria-invalid="true"]')].map((e) => text(e) || describedText(e as HTMLElement, document)).join(' | ');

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

const date = (iso: string) => {
  const [y, m, d] = iso.split('-').map(Number);
  const mon = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'][m - 1];
  return new RegExp(`${iso}|\\b${d} ${mon}( ${y})?\\b|\\b${mon} ${d}\\b|\\b${String(m).padStart(2, '0')}-${String(d).padStart(2, '0')}\\b`);
};
const ZONE = /America\/Chicago|\bCT\b|\bCST\b|\bCDT\b/;

/** The smallest table row / list item / card holding the needle. */
const rowOf = (root: ParentNode, needle: string) =>
  ([...root.querySelectorAll('tbody tr, li, .ww-card, [role="row"]')].filter((r) => text(r).includes(needle)).sort((a, b) => text(a).length - text(b).length)[0] as HTMLElement | undefined);

function cardWith(root: ParentNode, must: (string | RegExp)[]): HTMLElement | undefined {
  const ok = (t: string) => must.every((m) => (typeof m === 'string' ? t.includes(m) : m.test(t)));
  return ([...root.querySelectorAll('*')] as HTMLElement[]).filter((e) => ok(text(e))).sort((a, b) => text(a).length - text(b).length)[0];
}

function wordEl(root: ParentNode, word: RegExp): HTMLElement | undefined {
  return ([...root.querySelectorAll('span, b, strong, em, li, td, div, p, dd')] as HTMLElement[]).filter((e) => word.test(text(e))).sort((a, b) => text(a).length - text(b).length)[0];
}

const ICON = 'svg, .ww-ico, [class*="icon"], [class*="ico"], img';
const hasIcon = (e: Element | undefined | null) => !!e && !!(e.querySelector(ICON) ?? e.parentElement?.querySelector(':scope > svg, :scope > .ww-ico'));

const routerUrl = () => TestBed.inject(Router).url;
const dialogOpened = (id: string) => !!maybeForm('pln-schedule', 'pln-schedule-dialog') || routerUrl() === `/scheduling/schedule/${id}`;

/** The order of first appearance of each needle in the text of root. */
const orderOf = (root: Element, needles: string[]) => needles.map((n) => text(root).indexOf(n));

// ------------------------------------------------------------------------------------------------ fixtures (synthetic)

const BACKLOG_URL = '/api/v1/scheduling/backlog';
const READY_URL = (id = 'w4') => `/api/v1/scheduling/work-orders/${id}/readiness`;
const FORCE_URL = (id = 'w4') => `/api/v1/scheduling/work-orders/${id}/readiness/force`;
const PREFS_URL = '/api/v1/me/preferences';
const VIEWS_KEY = 'scheduling.backlog.views';
const BOARD_URL = '/api/v1/scheduling/board';
const PRINT_CSV = '/api/v1/scheduling/print.csv';
const SCHED = (id = 'w4') => `/api/v1/scheduling/work-orders/${id}/schedule`;
const PREVIEW_URL = (id = 'w4') => `/api/v1/scheduling/work-orders/${id}/schedule-preview`;
const HISTORY_URL = (id = 'w4') => `/api/v1/scheduling/work-orders/${id}/schedule-history`;

const BL = (o: Record<string, unknown> = {}) => ({
  workOrderId: 'w4', number: 'WO-000452', title: 'Replace seal on transfer pump 2', assetLabel: 'AST-000142 Transfer pump 2', locationName: 'Line 2',
  type: 'Corrective', typeLabel: 'Corrective', priority: 'Urgent', priorityLabel: 'Urgent', dueLocalDate: '2026-11-10', siteTzId: 'America/Chicago',
  plannedLocalDate: '2026-10-27', agingBucket: '8-14 days', readiness: { overall: 'ready', reasons: [] }, hardMaxWarning: null, hardMaxLocalDate: null,
  regulated: false, assigneeName: 'Tess Technician', rowVersion: 7, status: 'approved', ...o,
});

/** Server order: the regulated row inside its pin window first (K120), then the rest. */
const ITEMS = [
  BL({ workOrderId: 'w5', number: 'WO-000460', title: 'Annual pressure vessel inspection, boiler 1', assetLabel: 'AST-000201 Boiler 1', locationName: 'Boiler house',
    type: 'Inspection', typeLabel: 'Inspection', priority: 'Routine', priorityLabel: 'Routine', dueLocalDate: '2026-11-18', plannedLocalDate: '2026-11-03',
    agingBucket: '0-7 days', readiness: { overall: 'not_ready', reasons: ['Parts not checked'] }, regulated: true, pinned: true,
    hardMaxWarning: { localDate: '2026-11-20', pmNumber: 'PM-000019', pmName: 'Annual pressure vessel' }, hardMaxLocalDate: '2026-11-20', assigneeName: null, rowVersion: 3 }),
  BL(),
  BL({ workOrderId: 'w6', number: 'WO-000454', title: 'Replace filter housing, compressor 2', assetLabel: 'AST-000177 Compressor 2', locationName: 'Line 1',
    dueLocalDate: '2026-11-16', plannedLocalDate: '2026-10-12', agingBucket: '15-30 days', readiness: { overall: 'not_ready', reasons: ['permit expires 2026-11-15'] },
    assigneeName: 'Marco Reyes', rowVersion: 2 }),
];

const BACKLOG = (o: Record<string, unknown> = {}) => ({ items: ITEMS, total: 3, page: 1, pageSize: 25, counts: { ready: 4, planned: 10, onHold: 2 }, ...o });

const COMP = (key: string, state: string, reason: string | null = null) => ({ key, state, reason });
const READINESS = (o: Record<string, unknown> = {}) => ({
  workOrderId: 'w4', overall: 'not_ready', forced: false, forcedReason: null, siteTzId: 'America/Chicago',
  components: [COMP('asset', 'ok'), COMP('qualification', 'not_ok', 'Tess Technician lacks Electrical'), COMP('permit', 'not_ok', 'permit expires 2026-11-09'),
    COMP('checklist', 'ok'), COMP('access', 'not_applicable'), COMP('parts', 'unknown', 'Parts not checked')],
  reasons: ['Tess Technician lacks Electrical', 'permit expires 2026-11-09', 'Parts not checked'], ...o,
});
const ALL_OK = READINESS({ overall: 'ready', reasons: [],
  components: [COMP('asset', 'ok'), COMP('qualification', 'ok'), COMP('permit', 'ok'), COMP('checklist', 'ok'), COMP('access', 'ok'), COMP('parts', 'not_applicable')] });

const USERS = { items: [
  { id: 'u-tess', fullName: 'Tess Technician', name: 'Tess Technician', status: 'active' },
  { id: 'u-marco', fullName: 'Marco Reyes', name: 'Marco Reyes', status: 'active' },
], total: 2 };

const COMMON: Record<string, unknown> = {
  '/api/v1/sites': [{ ...SITE }],
  '/api/v1/users': USERS,
  '/api/v1/teams': { items: [{ id: 't-b', name: 'Crew B (mechanical)', status: 'active' }], total: 1 },
  '/api/v1/config/lists': [],
  '/api/v1/scheduling/lookups': [], // Run 7 CO-R7-16 D3 (disclosed amendment)
  '/api/v1/asset-classes': { items: [], total: 0 },
  '/api/v1/work-orders/lookups': {
    types: [{ valueId: 't-cm', code: 'corrective', label: 'Corrective', closeoutLevel: 'routine' }, { valueId: 't-in', code: 'inspection', label: 'Inspection', closeoutLevel: 'regulated' }],
    priorities: [{ valueId: 'p-urgent', code: 'urgent', label: 'Urgent', rank: 1, emergency: false }, { valueId: 'p-routine', code: 'routine', label: 'Routine', rank: 3, emergency: false }],
    holdReasons: [], cancelReasons: [], declineReasons: [], sites: [{ id: 's1', name: 'Northgate Plant' }], locations: [],
  },
};

function WO(o: Record<string, unknown> = {}) {
  return {
    id: 'w4', number: 'WO-000452', title: 'Replace seal on transfer pump 2', description: null, status: 'approved', statusLabel: 'Approved', priorStatus: null,
    typeId: 't-cm', typeLabel: 'Corrective', closeoutLevel: 'routine', priorityId: 'p-urgent', priorityLabel: 'Urgent', siteId: 's1', siteName: 'Northgate Plant',
    siteTimeZone: 'America/Chicago', locationId: 'l1', locationName: 'Line 2', locationPath: 'Northgate Plant / Line 2',
    assets: [{ lineId: 'l1', assetId: 'a2', name: 'Transfer pump 2', tag: 'AST-000142', shortCode: 'AST-000142', safetyCritical: false, outcome: null,
      failureOccurredAt: null, failureTimeUnknown: false, notes: null, rowVersion: 1 }],
    safetyFlag: false, safetyFlagOverridden: false, safetyFlagOverrideReason: null, plannedWork: true, source: 'manual', requestId: null, pmScheduleId: null,
    generated: false, imported: false, kpiExcluded: false, dueDate: '2026-11-10', scheduledStart: null, scheduledEnd: null, estimatedHours: 2.5, contactUserId: null,
    contactUserName: null, requesterUserId: null, qrCode: 'WO-000452', createdAt: '2026-11-02T12:00:00Z', createdBy: 'u-me', createdByName: 'Avery Admin',
    rowVersion: 7, allowedTransitions: ['schedule', 'hold'], clock: null, customFields: [], assignees: [], approval: null,
    pmScheduleNumber: null, pmScheduleName: null, pmCycleDueDate: null, ...o,
  };
}

const PREVIEW = (o: Record<string, unknown> = {}) => ({
  workOrderId: 'w4', siteTzId: 'America/Chicago', guards: [], laterThanOriginal: false, originalStart: null, hardMax: null,
  freeze: { state: 'open', weekStart: '2026-11-09' }, capacity: { scheduledHours: 5, availableHours: 8, capacityNotSet: false, unestimated: 0 },
  leave: null, readiness: 'not_ready', blocked: false, ...o,
});

const WEEK = ['2026-11-09', '2026-11-10', '2026-11-11', '2026-11-12', '2026-11-13', '2026-11-14', '2026-11-15'];
const cap = (column: string) => ({ column, availableHours: 8, scheduledHours: 0, unestimated: 0, capacityNotSet: false });
const CARD = (o: Record<string, unknown> = {}) => ({
  workOrderId: 'w1', number: 'WO-000431', title: 'Quarterly lubrication, Line 1 conveyors', priority: 'Urgent', priorityLabel: 'Urgent', safety: true,
  readiness: 'not_ready', breakIn: false, hardMaxLocalDate: null, hardMaxSource: null, noEstimate: false,
  start: '2026-11-09T14:00:00Z', end: '2026-11-09T17:00:00Z', rowKey: 'u-tess', draggable: true, rowVersion: 4, status: 'scheduled', estimatedHours: 3, ...o,
});
function BOARD(o: Record<string, unknown> = {}) {
  return {
    siteId: 's1', siteTzId: 'America/Chicago', view: 'week', date: '2026-11-09', columns: WEEK, defaultDropLocalTime: '08:00',
    rows: [
      { key: 'u-tess', label: 'Tess Technician', kind: 'person', qualifications: ['Mechanical', 'Electrical'], capacity: WEEK.map((d) => cap(d)) },
      { key: 'u-marco', label: 'Marco Reyes', kind: 'person', qualifications: ['Electrical'], capacity: WEEK.map((d) => cap(d)) },
    ],
    cards: [CARD()],
    tray: [CARD({ workOrderId: 'w4', number: 'WO-000452', title: 'Replace seal on transfer pump 2', safety: false, start: null, end: null, rowKey: null,
      status: 'approved', rowVersion: 7, estimatedHours: 2.5 })],
    ...o,
  };
}

@Component({ template: '' })
class Blank {}

function bed(extra: { path: string; component: unknown }[] = []): HttpTestingController {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      ...(extra as { path: string; component: typeof Blank }[]),
      { path: 'scheduling', children: schedulingRoutes },
      { path: '**', component: Blank },
    ])],
  });
  return TestBed.inject(HttpTestingController);
}

async function open(http: HttpTestingController, url: string, table: Record<string, unknown>): Promise<{ el: HTMLElement; h: RouterTestingHarness }> {
  const all = { ...COMMON, ...table };
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await pump(http, all);
  await nav;
  await settle(h);
  await pump(http, all, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h };
}

/** Loads the shell's preference store with the given items (the shell does this at sign-in). */
async function loadPrefs(http: HttpTestingController, items: { key: string; value: unknown; version: number }[] = []): Promise<void> {
  const done = TestBed.inject(Preferences).load();
  (await request(http, PREFS_URL)).flush({ items });
  await done;
}

/** The PUTs of a preference key after the store's 300 ms debounce. */
async function prefPuts(http: HttpTestingController, key: string): Promise<TestRequest[]> {
  await tick(450);
  return pending(http, `${PREFS_URL}/${key}`, 'PUT');
}

afterEach(() => {
  seen.length = 0;
  vi.restoreAllMocks();
});

const backlogTable = (b: object = BACKLOG()) => ({ [BACKLOG_URL]: b });
const lastBacklog = () => [...seen].reverse().find((r) => path(r.request) === BACKLOG_URL);

// ================================================================================================ scr-pln-backlog

describe('scr-pln-backlog (PLN-05)', () => {
  it('PLN05_BL_GivenTheBacklog_WhenOpened_ThenItAsksTheServerPagedListWithATabAndShowsTheSpecColumns', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/backlog', backlogTable());
    expect(text(el.querySelector('h1'))).toMatch(/Backlog/);
    const req = lastBacklog();
    expect(req, 'GET /scheduling/backlog').toBeTruthy();
    expect(['ready', 'planned', 'on_hold'], 'a tab is asked').toContain(param(req!, 'tab'));
    expect(param(req!, 'page') ?? param(req!, 'pageSize'), 'server paging').toBeTruthy();
    const head = [...el.querySelectorAll('thead th, [role="columnheader"]')].map((t) => text(t)).join(' | ');
    for (const c of [/Number/, /Title/, /Asset/, /Location/, /Type/, /Priority/, /Due/, /Planned/, /Ag(e|ing)/, /Readiness/, /Hard max|Maximum|Max/i, /Assignee|Assigned/])
      expect(head, `column ${c}`).toMatch(c);
  });

  it('PLN05_AC1_GivenTheTabs_WhenEachIsChosen_ThenTheListIsReQueriedWithItsTabAndTheCountsShow', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/backlog', backlogTable());
    const tabs = (n: RegExp) => [...el.querySelectorAll('[role="tab"], button')].filter((t) => n.test(text(t))) as HTMLElement[];
    for (const [n, c] of [[/^Ready/, '4'], [/^Planned/, '10'], [/^On hold/, '2']] as const) {
      const t = tabs(n)[0];
      expect(t, `a ${n} tab`).toBeTruthy();
      expect(text(t), `${n} carries its count`).toContain(c);
    }
    const first = param(lastBacklog()!, 'tab');
    const order = [['planned', /^Planned/], ['on_hold', /^On hold/], ['ready', /^Ready/]] as [string, RegExp][];
    const seq = [...order.filter(([v]) => v !== first), ...order.filter(([v]) => v === first)];
    for (const [v, n] of seq) {
      tabs(n)[0].click();
      await settle(h);
      const req = await request(http, BACKLOG_URL, 'GET', h);
      expect(param(req, 'tab'), `tab after ${v}`).toBe(v);
      req.flush(BACKLOG());
      await settle(h);
    }
  });

  it('PLN05_BL_GivenRows_WhenShown_ThenAgingDueWithZoneReadinessChipWithIconAndWordAndAssignee', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/backlog', backlogTable());
    const r = rowOf(el, 'WO-000452');
    expect(r, 'the row of WO-000452').toBeTruthy();
    for (const t of ['Replace seal on transfer pump 2', 'AST-000142', 'Line 2', 'Corrective', 'Urgent', '8-14 days', 'Tess Technician']) expect(text(r), t).toContain(t);
    expect(text(r), 'due date').toMatch(date('2026-11-10'));
    expect(text(r), 'due carries the site zone').toMatch(ZONE);
    expect(text(r), 'planned date').toMatch(date('2026-10-27'));
    const ready = wordEl(r!, /^Ready$/);
    expect(ready, 'the Ready chip word').toBeTruthy();
    expect(hasIcon(ready), 'the Ready chip carries an icon').toBe(true);
  });

  it('PLN05_AC2_GivenANotReadyRow_WhenShown_ThenTheChipSaysNotReadyAndTheReasonIsShown', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/backlog', backlogTable());
    const r = rowOf(el, 'WO-000454')!;
    const chip = wordEl(r, /^(Not ready|Needs attention|Blocked)$/);
    expect(chip, 'a not-ready chip word').toBeTruthy();
    expect(hasIcon(chip)).toBe(true);
    const all = `${text(r)} ${[...r.querySelectorAll('[title], [aria-label]')].map((e) => `${e.getAttribute('title') ?? ''} ${e.getAttribute('aria-label') ?? ''}`).join(' ')} ${describedText(chip!, el)}`;
    expect(all, 'the reason from PLN-06').toMatch(/permit expires/i);
  });

  it('PLN05_AC4_GivenARegulatedRowInsideItsPinWindow_WhenShown_ThenItIsFirstAsTheServerReturnedItWithTheHardMaxChip', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/backlog', backlogTable());
    const body = el.querySelector('tbody') ?? el;
    const [a, b, c] = orderOf(body as Element, ['WO-000460', 'WO-000452', 'WO-000454']);
    expect(a, 'the pinned row is shown').toBeGreaterThanOrEqual(0);
    expect(a, 'pinned first (server order kept)').toBeLessThan(b);
    expect(b).toBeLessThan(c);
    const r = rowOf(el, 'WO-000460')!;
    expect(text(r), 'the hard-max chip shows the maximum').toMatch(date('2026-11-20'));
    expect(text(rowOf(el, 'WO-000452')), 'no hard-max date on an ordinary row').not.toMatch(date('2026-11-20'));
  });

  it('PLN05_BL_GivenAFilter_WhenPriorityIsChosen_ThenTheListIsReQueriedAndAFilterChipShowsWithAWayToClear', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/backlog', backlogTable());
    chooseValue(el, /priority/i, 'p-urgent', /Urgent/);
    const apply = controls(el, /^Apply( filters)?$/)[0];
    if (apply) apply.click();
    await settle(h);
    const req = await request(http, BACKLOG_URL, 'GET', h);
    expect(['p-urgent', 'urgent'], 'priority sent').toContain(param(req, 'priority'));
    req.flush(BACKLOG());
    await settle(h);
    const chips = el.querySelector('[aria-label="Applied filters"], .ww-chipbar, .ww-fchips') ?? el;
    const chip = [...chips.querySelectorAll('.ww-fchip, .ww-chip, button, span')].find((c) => /Urgent/.test(text(c)) && !c.closest('tbody, tr, [role="row"], select, option'));
    expect(chip, 'a filter chip naming Urgent').toBeTruthy();
    expect(controls(el, /^(Clear all( filters)?|Remove|Clear)|Remove filter|Clear filter/i).length, 'a way to clear').toBeGreaterThan(0);
  });

  it('PLN05_BL_GivenSavedViews_WhenSavedAppliedAndDeleted_ThenEachGoesThroughThePreferenceStore', async () => {
    const http = bed();
    signInAs(ALL);
    await loadPrefs(http);
    const { el, h } = await open(http, '/scheduling/backlog', backlogTable());
    chooseValue(el, /priority/i, 'p-urgent', /Urgent/);
    controls(el, /^Apply( filters)?$/)[0]?.click();
    await settle(h);
    await pump(http, { ...COMMON, ...backlogTable() }, 4);
    // save
    let f = maybeForm('pln-backlog-view');
    if (!f) {
      controls(el, /^Save (this )?view/)[0]?.click();
      await settle(h);
      f = maybeForm('pln-backlog-view');
    }
    expect(f, 'the pln-backlog-view form').toBeTruthy();
    fill(f!, /name/i, 'Urgent this week');
    submitOf(f!, /^(Save view|Save)$/).click();
    await settle(h);
    let puts = await prefPuts(http, VIEWS_KEY);
    expect(puts.length, `PUT /me/preferences/${VIEWS_KEY}`).toBeGreaterThan(0);
    const saved = (puts[puts.length - 1].request.body as { value: unknown }).value;
    expect(JSON.stringify(saved), 'the view carries its name and the priority filter').toMatch(/Urgent this week/);
    expect(JSON.stringify(saved)).toMatch(/p-urgent|urgent/);
    puts.forEach((p, i) => p.flush({ key: VIEWS_KEY, value: saved, version: i + 1 }));
    await settle(h);
    // clear the filters, then apply the saved view
    controls(el, /^Clear all( filters)?$|^Clear( filters)?$/)[0]?.click();
    await settle(h);
    await pump(http, { ...COMMON, ...backlogTable() }, 4);
    seen.length = 0;
    const picker = selectField(el, /(saved )?view/i);
    if (picker) {
      const o = [...picker.options].find((x) => /Urgent this week/.test(text(x)));
      expect(o, 'the saved view in the picker').toBeTruthy();
      set(picker, o!.value);
    } else {
      const b = controls(el, /Urgent this week/)[0];
      expect(b, 'the saved view as a control').toBeTruthy();
      b.click();
    }
    await settle(h);
    await pump(http, { ...COMMON, ...backlogTable() }, 4);
    const applied = lastBacklog();
    expect(applied, 'applying the view re-queries').toBeTruthy();
    expect(['p-urgent', 'urgent'], 'the view restores the priority filter').toContain(param(applied!, 'priority'));
    // delete
    const del = controls(el, /(Delete|Remove).*view|view.*(Delete|Remove)/i)[0]
      ?? controls(el, /(Delete|Remove).*Urgent this week/i)[0]
      ?? (cardWith(el, ['Urgent this week']) ? controls(cardWith(el, ['Urgent this week'])!.parentElement ?? el, /^(Delete|Remove)$/i)[0] : undefined);
    expect(del, 'a delete control for the saved view').toBeTruthy();
    del!.click();
    await settle(h);
    const confirmScope = document.querySelector('[role="dialog"]:not([hidden]), dialog[open], [role="alertdialog"]');
    const yes = confirmScope ? buttons(confirmScope, /^(Delete|Remove|Yes|Confirm)( view)?$/).filter((b) => b !== del).pop() : undefined;
    if (yes) yes.click();
    await settle(h);
    puts = await prefPuts(http, VIEWS_KEY);
    expect(puts.length, 'the delete is saved through the store').toBeGreaterThan(0);
    expect(JSON.stringify((puts[puts.length - 1].request.body as { value: unknown }).value ?? null)).not.toMatch(/Urgent this week/);
  });

  it('PLN05_BL_GivenMoreRowsThanAPage_WhenNext_ThenPageTwoIsAskedFromTheServer', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/backlog', backlogTable(BACKLOG({ total: 60 })));
    expect(text(el), 'the row count').toMatch(/\b60\b/);
    const next = controls(el, /^Next( page)?$/)[0];
    expect(next, 'Next').toBeTruthy();
    expect(isOff(next)).toBe(false);
    next.click();
    await settle(h);
    const req = await request(http, BACKLOG_URL, 'GET', h);
    expect(param(req, 'page'), 'page 2').toBe('2');
  });

  it('PLN05_AC4_GivenNothingInTheBacklog_WhenOpened_ThenAnEmptyStateWithASentenceAndANextStep', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/backlog', backlogTable(BACKLOG({ items: [], total: 0, counts: { ready: 0, planned: 0, onHold: 0 } })));
    const empty = el.querySelector('.ww-empty') ?? cardWith(el, [/Nothing|No work orders/]);
    expect(empty, 'an empty state').toBeTruthy();
    expect(text(empty), 'a sentence').toMatch(/\w+[^.]*\./);
    expect(empty!.querySelectorAll('a, button').length, 'a next step').toBeGreaterThan(0);
    expect(el.querySelector('tbody tr'), 'no rows').toBeNull();
  });

  it('PLN05_BL_GivenARow_WhenScheduleToIsPressed_ThenTheScheduleDialogOpensForThatOrder', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/backlog', backlogTable());
    const a = controls(rowOf(el, 'WO-000452')!, /^Schedule to/)[0];
    expect(a, 'Schedule to... on the row').toBeTruthy();
    a.click();
    await settle(h);
    await pump(http, { ...COMMON, '/api/v1/work-orders/w4': WO(), [PREVIEW_URL()]: PREVIEW(), [HISTORY_URL()]: { items: [] }, [BOARD_URL]: BOARD() }, 6);
    await settle(h);
    expect(dialogOpened('w4'), 'the Schedule-to dialog (or its route) for WO-000452').toBe(true);
  });

  it('PLN05_BL_GivenSchedulingExport_WhenOpened_ThenExportCsvIsOfferedAndWithoutItNot', async () => {
    let http = bed();
    signInAs(ALL);
    let o = await open(http, '/scheduling/backlog', backlogTable());
    const ex = controls(o.el, /^(Export CSV|Download CSV|Export)$/)[0];
    expect(ex, 'Export CSV with scheduling.export').toBeTruthy();
    expect(isOff(ex)).toBe(false);
    TestBed.resetTestingModule();
    http = bed();
    signInAs(without('scheduling.export'));
    o = await open(http, '/scheduling/backlog', backlogTable());
    const none = controls(o.el, /^(Export CSV|Download CSV|Export)$/)[0];
    if (none) expect(isOff(none), 'disabled without scheduling.export').toBe(true);
  });

  it('PLN06_BL_GivenARowExpansion_WhenOpened_ThenTheReadinessPanelOfThatOrderShowsItsComponents', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/backlog', backlogTable());
    const r = rowOf(el, 'WO-000454')!;
    const ctl = (r.querySelector('[aria-expanded]') as HTMLElement | null) ?? controls(r, /readiness|details|expand|show/i).filter((c) => !/^Schedule to/.test(nameOf(c)))[0]
      ?? (r.querySelector('button') as HTMLElement | null);
    expect(ctl, 'a row expansion control').toBeTruthy();
    ctl!.click();
    await settle(h);
    await pump(http, { [READY_URL('w6')]: READINESS({ workOrderId: 'w6' }) }, 6);
    await settle(h);
    expect(seen.some((q) => path(q.request) === READY_URL('w6')), 'GET readiness of WO-000454').toBe(true);
    expect(text(el)).toContain('Parts not checked');
    expect(text(el)).toMatch(/permit expires/i);
  });
});

// ================================================================================================ scr-pln-readiness (on the WO detail)

describe('scr-pln-readiness panel on the work order detail (PLN-06, K121)', () => {
  async function openOrder(permissions: string[], readiness: object = READINESS()): Promise<{ el: HTMLElement; h: RouterTestingHarness; http: HttpTestingController }> {
    const http = bed([{ path: 'work-orders/:id', component: WorkOrderDetailPage }]);
    signInAs(permissions);
    const table = { ...COMMON, '/api/v1/work-orders/w4': WO(), '/api/v1/work-orders/w4/history': [], [READY_URL()]: readiness, [PREVIEW_URL()]: PREVIEW(),
      [HISTORY_URL()]: { items: [] }, [BOARD_URL]: BOARD() };
    const h = await RouterTestingHarness.create();
    await h.navigateByUrl('/work-orders/w4');
    for (let i = 0; i < 10; i++) {
      await pump(http, table, 1);
      h.detectChanges();
    }
    return { el: h.routeNativeElement as HTMLElement, h, http };
  }

  const panelOf = (el: HTMLElement): HTMLElement => {
    const hd = [...el.querySelectorAll('h2, h3, h4')].find((x) => /^Readiness$/.test(text(x)));
    return ((hd?.closest('section, .ww-card, aside, details') as HTMLElement | null) ?? hd?.parentElement ?? el) as HTMLElement;
  };

  it('PLN06_AC2_AC3_GivenANotReadyOrder_WhenTheDetailIsOpened_ThenThePanelListsEachComponentWithChipsAndReasons', async () => {
    const { el } = await openOrder(ALL);
    expect(seen.some((q) => path(q.request) === READY_URL()), 'GET /scheduling/work-orders/w4/readiness').toBe(true);
    const p = panelOf(el);
    expect(text(p), 'the Readiness heading').toMatch(/Readiness/);
    for (const c of [/Asset/, /Qualification/, /Permit/, /Checklist/, /Access|Shutdown/, /Parts/]) expect(text(p), `component ${c}`).toMatch(c);
    expect(text(p), 'PLN-06-AC2').toContain('Parts not checked');
    expect(text(p), 'PLN-06-AC3').toMatch(/permit expires/i);
    expect(text(p), 'the permit date').toMatch(date('2026-11-09'));
    expect(text(p), 'PLN-06-AC4: the qualification warning is listed').toContain('Tess Technician lacks Electrical');
    const overall = wordEl(p, /^(Not ready|Needs attention|Blocked)$/);
    expect(overall, 'overall not ready').toBeTruthy();
    expect(text(p)).not.toMatch(/Overall:? Ready\b/);
    expect(p.querySelectorAll(ICON).length, 'chips carry icons (overall + 6 components)').toBeGreaterThanOrEqual(6);
  });

  it('PLN06_AC1_GivenEveryComponentOk_WhenRendered_ThenOverallReadyWithEachComponentListed', async () => {
    const { el } = await openOrder(ALL, ALL_OK);
    const p = panelOf(el);
    const w = wordEl(p, /^Ready$/);
    expect(w, 'overall Ready').toBeTruthy();
    expect(hasIcon(w)).toBe(true);
    expect(text(p)).not.toMatch(/Not ready|Needs attention|Blocked|Parts not checked/);
    for (const c of [/Asset/, /Qualification/, /Permit/, /Checklist/, /Parts/]) expect(text(p), `component ${c}`).toMatch(c);
  });

  it('PLN06_FORCE_GivenSchedulingEdit_WhenForceReadyWithoutThenWithAReason_ThenOnlyTheReasonedForcePosts', async () => {
    const { el, h, http } = await openOrder(ALL);
    const a = controls(panelOf(el), /^Force ready/)[0] ?? controls(el, /^Force ready/)[0];
    expect(a, 'Force ready').toBeTruthy();
    expect(isOff(a)).toBe(false);
    a.click();
    await settle(h);
    const f = form('pln-force-ready');
    expect(field(f, /^Reason/), 'a Reason field').toBeTruthy();
    submitOf(f, /^(Force ready|Save|Confirm|Mark ready)$/).click();
    await settle(h);
    expect(pending(http, FORCE_URL()).length, 'no POST without a reason').toBe(0);
    expect(errorsText(scopeOf(f)), 'refused at the field').toMatch(/reason/i);
    fill(f, /^Reason/, 'Parts staged at the line by stores');
    submitOf(f, /^(Force ready|Save|Confirm|Mark ready)$/).click();
    await settle(h);
    const posts = pending(http, FORCE_URL());
    expect(posts.length, 'one POST .../readiness/force').toBe(1);
    expect((posts[0].request.body as { reason: string }).reason).toBe('Parts staged at the line by stores');
  });

  it('PLN06_FORCE_GivenNoSchedulingEdit_WhenOpened_ThenForceReadyIsAbsentOrDisabled', async () => {
    const { el } = await openOrder(without('scheduling.edit'));
    expect(text(panelOf(el))).toContain('Parts not checked');
    const a = controls(el, /^Force ready/)[0];
    if (a) expect(isOff(a), 'disabled without scheduling.edit').toBe(true);
  });

  it('PLN06_FORCE_GivenAForcedOrder_WhenRendered_ThenItSaysForcedWithTheReason', async () => {
    const { el } = await openOrder(ALL, READINESS({ overall: 'ready', forced: true, forcedReason: 'Parts staged at the line by stores', forcedByName: 'Pat Planner' }));
    const p = panelOf(el);
    expect(text(p)).toMatch(/forced/i);
    expect(text(p)).toContain('Parts staged at the line by stores');
  });
});

// ================================================================================================ scr-pln-print

const PRINT_Q = '/scheduling/print?view=week&date=2026-11-09&rows=people&siteId=s1';

describe('scr-pln-print (PLN-11, K123)', () => {
  const printTable = { [BOARD_URL]: BOARD() };

  it('PLN11_PRINT_GivenFiltersInTheUrl_WhenOpened_ThenTheyAreUsedAndTimesCarryTheZone', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, PRINT_Q, printTable);
    expect(text(el.querySelector('h1'))).toMatch(/Print/);
    const asked = seen.find((r) => param(r, 'date') === '2026-11-09' || param(r, 'week') === '2026-11-09' || param(r, 'weekStart') === '2026-11-09');
    expect(asked, 'the data is asked with the inherited week').toBeTruthy();
    expect(param(asked!, 'siteId') ?? param(asked!, 'site'), 'and the inherited site').toBe('s1');
    const wk = field(el, /^(Week starting|Week|Date|From)/);
    if (wk) expect(wk.value, 'the week field shows the filter').toBe('2026-11-09');
    expect(text(el), 'site zone').toMatch(ZONE);
    expect(text(el), 'the schedule content').toContain('Tess Technician');
  });

  it('PLN11_AC5_GivenThePrintView_WhenPrint_ThenWindowPrintIsCalledAndTheControlsAreOutsideThePrintedArea', async () => {
    const http = bed();
    signInAs(ALL);
    const spy = vi.spyOn(window, 'print').mockImplementation(() => undefined);
    const { el, h } = await open(http, PRINT_Q, printTable);
    const p = controls(el, /^Print$/)[0];
    expect(p, 'Print').toBeTruthy();
    p.click();
    await settle(h);
    expect(spy, 'window.print').toHaveBeenCalledTimes(1);
    const NOPRINT = '.ww-noprint, [class*="noprint"], [class*="no-print"], [data-print="hide"]';
    for (const b of [...el.querySelectorAll('button, select, input')]) expect(!!b.closest(NOPRINT), `control "${nameOf(b)}" is not printed`).toBe(true);
  });

  it('PLN11_PRINT_GivenViewCosts_WhenOpened_ThenIncludeCostsIsOfferedAndWithoutItNot', async () => {
    let http = bed();
    signInAs([...ALL, 'work_orders.view_costs']);
    let o = await open(http, PRINT_Q, printTable);
    expect(field(o.el, /^Include costs/), 'Include costs with work_orders.view_costs').toBeTruthy();
    TestBed.resetTestingModule();
    http = bed();
    signInAs(ALL);
    o = await open(http, PRINT_Q, printTable);
    expect(field(o.el, /^Include costs/), 'no Include costs without work_orders.view_costs').toBeNull();
    expect(text(o.el)).not.toMatch(/Include costs/);
  });

  it('PLN11_AC1_GivenSchedulingExport_WhenDownloadCsv_ThenItCallsPrintCsvWithTheFilters', async () => {
    const http = bed();
    signInAs(ALL);
    const u = URL as unknown as { createObjectURL?: (b: Blob) => string; revokeObjectURL?: (s: string) => void };
    if (!u.createObjectURL) u.createObjectURL = () => 'blob:x';
    if (!u.revokeObjectURL) u.revokeObjectURL = () => undefined;
    const { el, h } = await open(http, PRINT_Q, printTable);
    const ex = controls(el, /^(Download CSV|Export CSV)$/)[0];
    expect(ex, 'Download CSV').toBeTruthy();
    expect(isOff(ex)).toBe(false);
    const href = ex.getAttribute('href') ?? '';
    if (href.includes('/scheduling/print.csv')) {
      expect(href).toMatch(/2026-11-09/);
      expect(href).toMatch(/s1/);
      return;
    }
    ex.click();
    await settle(h);
    const req = await request(http, PRINT_CSV, 'GET', h);
    expect(param(req, 'date') ?? param(req, 'week') ?? param(req, 'weekStart'), 'the week').toBe('2026-11-09');
    expect(param(req, 'siteId') ?? param(req, 'site'), 'the site').toBe('s1');
    req.flush(new Blob(['Number,Title\n'], { type: 'text/csv' }));
  });

  it('PLN11_AC3_GivenNoSchedulingExport_WhenOpened_ThenDownloadCsvIsDisabledWithAReason', async () => {
    const http = bed();
    signInAs(without('scheduling.export'));
    const { el, h } = await open(http, PRINT_Q, printTable);
    const ex = controls(el, /^(Download CSV|Export CSV)$/)[0];
    expect(ex, 'Download CSV is shown').toBeTruthy();
    expect(isOff(ex), 'disabled').toBe(true);
    const why = `${describedText(ex, el)} ${ex.getAttribute('title') ?? ''} ${text(el)}`;
    expect(why, 'the reason names the export permission').toMatch(/scheduling\.export|export permission|permission to export|not allowed to export/i);
    ex.click();
    await settle(h);
    expect(http.match((r) => path(r) === PRINT_CSV).length, 'no CSV call').toBe(0);
  });
});

// ================================================================================================ scr-pln-availability crafts (PLN-15, K126)

const AV_URL = '/api/v1/scheduling/availability';
const CRAFTS = {
  from: '2026-11-09', to: '2026-12-06', siteTzId: 'America/Chicago',
  people: [
    { userId: 'u-tess', userName: 'Tess Technician', crafts: [{ name: 'Mechanical', primary: true, isPrimary: true, retired: false }, { name: 'Electrical', primary: false, isPrimary: false, retired: false }] },
    { userId: 'u-marco', userName: 'Marco Reyes', crafts: [{ name: 'Electrical', primary: true, isPrimary: true, retired: false }] },
  ],
  capacityByCraft: [{ craft: 'Mechanical', availableHours: 128, scheduledHours: 36 }, { craft: 'Electrical', availableHours: 96, scheduledHours: 12 }],
};
const AV = { id: 'av1', userId: 'u-tess', userName: 'Tess Technician', kind: 'working_hours', siteId: 's1', effectiveFrom: '2026-11-01', effectiveTo: null,
  weeklyPattern: { monday: [{ start: '07:00', end: '15:30' }], tuesday: [], wednesday: [], thursday: [], friday: [], saturday: [], sunday: [] },
  leaveType: null, leaveTypeLabel: null, startsLocal: null, endsLocal: null, reasonText: null, state: 'active', rowVersion: 1 };

describe('scr-pln-availability crafts (PLN-15, K126)', () => {
  const table = { [AV_URL]: { items: [AV], ...CRAFTS }, '/api/v1/scheduling/crafts': CRAFTS, '/api/v1/scheduling/availability/crafts': CRAFTS };

  it('PLN15_AV_GivenCrafts_WhenOpened_ThenEachPersonsCraftsShowWithThePrimaryMarked', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/availability', table);
    expect(text(el)).toContain('Mechanical');
    expect(text(el)).toContain('Electrical');
    expect(text(el), 'Tess: Mechanical is the primary craft').toMatch(/Mechanical\s*\(?\s*primary|primary( craft)?:?\s*Mechanical/i);
  });

  it('PLN15_AC1_GivenCapacityByCraft_WhenOpened_ThenTheCapacityByCraftLineShowsTheHours', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/availability', table);
    expect(text(el)).toMatch(/capacity by craft/i);
    const line = cardWith(el, ['Mechanical', '128']);
    expect(line, 'Mechanical 128 h available').toBeTruthy();
    expect(cardWith(el, ['Electrical', '96']), 'Electrical 96 h available').toBeTruthy();
  });
});

// ================================================================================================ R6a gaps (K125)

describe('scr-pln-board and the schedule dialog, R6a gaps (K125)', () => {
  it('K125_BOARD_GivenDefaultDropLocalTimeInTheResponse_WhenAnUnscheduledCardIsDropped_ThenThatTimeIsUsedNot0800', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/board', { [BOARD_URL]: BOARD({ defaultDropLocalTime: '07:30' }) });
    const tray = cardWith(el, ['WO-000452', 'Replace seal on transfer pump 2'])!;
    const src = (tray.closest('ww-pln-card, .cdk-drag, [draggable="true"]') as HTMLElement | null) ?? tray;
    const tess = [...el.querySelectorAll('[role="row"]')].find((r) => text(r.querySelector('[role="rowheader"]')).includes('Tess Technician'))!;
    const cells = [...tess.querySelectorAll('[role="gridcell"], [role="cell"]')] as HTMLElement[];
    const target = cells.find((c) => c.getAttribute('data-date') === '2026-11-10') ?? cells[1];
    expect(target, 'Tess on Tue 10 Nov').toBeTruthy();
    const dt = { data: {} as Record<string, string>, setData(k: string, v: string) { this.data[k] = v; }, getData(k: string) { return this.data[k]; },
      dropEffect: 'move', effectAllowed: 'all', types: [] as string[], files: [], items: [] };
    for (const [t, node] of [['dragstart', src], ['dragenter', target], ['dragover', target], ['drop', target]] as const) {
      const e = new Event(t, { bubbles: true, cancelable: true });
      Object.defineProperty(e, 'dataTransfer', { value: dt });
      node.dispatchEvent(e);
    }
    await settle(h);
    const req = await request(http, PREVIEW_URL(), 'GET', h);
    expect(Date.parse(param(req, 'start') ?? ''), 'Tue 10 Nov 07:30 America/Chicago = 13:30Z (the response time, not 08:00)').toBe(Date.parse('2026-11-10T13:30:00Z'));
  });

  it('K125_DIALOG_GivenAQualificationWarning_WhenPreviewed_ThenTheMissingQualificationShowsAndSaveIsAllowed', async () => {
    const http = bed();
    signInAs(ALL);
    const preview = PREVIEW({ guards: [{ name: 'qualification_warned', blocking: false, requiresConfirm: false, requiresReason: false, message: null }],
      qualification: { warned: true, missing: ['Electrical'] }, qualificationWarnings: ['Electrical'] });
    const table: Record<string, unknown> = { ...COMMON, '/api/v1/work-orders/w4': WO(), [PREVIEW_URL()]: preview, [HISTORY_URL()]: { items: [] }, [BOARD_URL]: BOARD() };
    const { h } = await open(http, '/scheduling/schedule/w4', table);
    const f = form('pln-schedule', 'pln-schedule-dialog');
    chooseValue(f, /^(Schedule to|Person|Assignee|Person or crew)/, 'u-tess', /Tess Technician/);
    fill(f, /^Date/, '2026-11-10');
    fill(f, /^Start/, '08:00');
    await settle(h);
    await pump(http, table, 4);
    await settle(h);
    const scope = scopeOf(f);
    expect(text(scope), 'a qualification warning').toMatch(/qualif/i);
    expect(text(scope), 'naming the missing qualification').toContain('Electrical');
    const save = submitOf(f, /^(Save|Schedule|Schedule as break-in)$/);
    expect(isOff(save), 'Save stays enabled (warning only)').toBe(false);
    save.click();
    await settle(h);
    const posts = pending(http, SCHED());
    expect(posts.length, 'the schedule POST is sent').toBe(1);
    expect((posts[0].request.body as Record<string, unknown>)['assigneeUserId']).toBe('u-tess');
  });
});
