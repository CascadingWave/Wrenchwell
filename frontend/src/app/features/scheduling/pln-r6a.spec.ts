import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Component } from '@angular/core';
import { Session } from '../../core/session';
import { schedulingRoutes } from './scheduling.routes';
import { WorkOrderDetailPage } from '../work-orders/wo-detail';

/**
 * Run 4 R6a frontend, planning (QA, red first: the screens do not exist yet; a route that is not declared lands on the blank page and every
 * assertion on it is the expected red). Screens are reached through the LAZY scheduling routes (brief qa_r6ab; forks K102-K107), so no
 * component class name is guessed: /scheduling/board (scr-pln-board), /scheduling/schedule/:workOrderId (scr-pln-schedule-dialog),
 * /scheduling/availability (scr-pln-availability), /scheduling/freeze (scr-pln-freeze). The WO detail is rendered whole (the wo-r5b pattern).
 * API (all /api/v1, camelCase; no C# DTOs exist yet, so the fixtures follow K102-K105 field lists):
 *   GET /scheduling/board?view=day|week|month&date=&rows=people|crews|locations&siteId= -> { siteTzId, columns, rows[{ key, label, kind,
 *     capacity[{ column, availableHours, scheduledHours, unestimated, capacityNotSet }], qualifications }], cards[...], tray[...] } (K103)
 *   GET /scheduling/work-orders/{id}/schedule-preview?start=&assignee=&duration= -> live guards (K102)
 *   POST /scheduling/work-orders/{id}/schedule { clientOperationId, assigneeUserId?, assigneeTeamId?, start, durationHours?, reason?, reasonText?,
 *     confirm[], notifyAssignee, rowVersion, moveKind } (K102); GET /scheduling/work-orders/{id}/schedule-history (K102)
 *   GET/POST /scheduling/availability (?userId=&from=&to=), PUT /availability/{id}, POST /availability/{id}/remove { reason } (K104)
 *   GET /scheduling/freeze?siteId=; POST /scheduling/freeze/{siteId}/{weekStart}/freeze; POST .../thaw { reason }; GET /scheduling/freeze/breakins.csv (K105)
 * Forms (data-ww-form): pln-schedule, pln-hours, pln-leave, pln-thaw.
 * ACs: PLN-01 AC1 (drag, best effort in jsdom), AC2 (keyboard path: Enter opens the same dialog; arrow keys move between cells), AC3 (412 banner
 * "changed by"), AC4 (no scheduling.move: no drag, action disabled with a reason), AC5 (below 760 px a per-day list, drag off, menu on; DST
 * week places cards by site-local date); PLN-02 AC1/AC2 (reason only when later than the original), AC3 (hard max block quotes date, zone,
 * PM; Save disabled), AC4 (warn: confirm + reason), AC5 (history panel: actor, actor kind, reason); PLN-03 AC1 (capacity numbers, warning
 * only), AC2 (leave confirm), AC4 ("capacity not set"), availability screen; PLN-04 freeze screen (rule, next freeze, Open/Frozen/Elapsed,
 * lock icon with the word, snapshot count, break-ins, Freeze now, Thaw with a reason, no-rule state, CSV), AC5 (no freeze permission).
 * Contract gaps (one line each):
 * - no Planning DTOs in Scheduling.Contracts yet: every fixture shape below is a QA proposal from K102-K105.
 * - board capacity "per column": an array of { column (local date), ... } aligned with columns (QA proposal; either index or key lookup works).
 * - card priority: a display label ("Urgent") plus priorityLabel; safety is a boolean.
 * - schedule-preview shape: { guards[{ name, blocking, requiresConfirm, requiresReason }], laterThanOriginal, originalStart, hardMax{ localDate,
 *   mode, pmName, pmNumber, citation, siteTzId }, freeze{ state, weekStart }, capacity{ scheduledHours, availableHours, capacityNotSet },
 *   leave{ personName, localDate, leaveType }, readiness }: messages are null so the screen owns the spec's wording.
 * - schedule-history answers { items } (QA proposal); a row is { fromStart, toStart, fromAssigneeName, toAssigneeName, reasonCode, reasonText,
 *   actorName, actorKind, moveKind, guards, outcome, createdAt }.
 * - the dialog's people come from GET /users (the wo-assign pattern) and crews from GET /teams; the dialog reads the order from
 *   GET /work-orders/{id} (rowVersion, estimatedHours, scheduledStart); reason codes from GET /config/lists (kind reschedule_reason).
 * - 412 body: problem + code row_version_stale + changedByName (the spec says "changed by <name>"; no field is named in K102).
 * - availability weeklyPattern: { monday: [{ start, end }], ... } (spec 4.3 "per weekday a list of [start, end]").
 * - freeze view: { siteTzId, rule{ freezeWeekday, freezeLocalTime, leadWeeks } | null, nextFreezeAt, weeks[{ weekStart, state, frozenByName,
 *   frozenAt, snapshotCount, breakInCount, rowVersion }], breakIns[{ workOrderNumber, title, at, reasonText, actorName }] }.
 * Mockup-vs-spec differences resolved here (one line each; rulings F30-F35: mockup layout wins, binding spec fields in the nearest section):
 * - mockup routes /planning/board etc.; the brief and spec 9 /scheduling/...: /scheduling/ asserted.
 * - mockup form keys pln-schedule-dialog, pln-availability-hours, pln-availability-leave, pln-freeze; the brief pln-schedule, pln-hours,
 *   pln-leave, pln-thaw: either key accepted for the schedule, hours and leave forms; pln-thaw (the mockup draws no thaw form) is the brief's.
 * - mockup capacity strip "Planned 5.5 / 8.0 h"; spec 7.5 / PLN-03 AC1 "10 h scheduled, 8 h available": either wording accepted.
 * - mockup dialog always shows Reason (optional); spec 7.5 / brief: Reason appears when the preview says a reason is needed: asserted.
 * - mockup dialog says soft capacity over needs a reason; spec SC5: warning only, save succeeds without a reason: the spec is asserted.
 * - mockup dialog button "Schedule" / "Schedule as break-in"; spec "Save": any of the three accepted.
 * - mockup field "Estimated hours"; spec "Duration (default from estimate)": either label accepted.
 * - mockup frozen-week banner "Week of ... is frozen"; spec 7.5 "Frozen week: this is a break-in. Reason required": the spec text asserted.
 * - mockup freeze main action "Freeze week"; spec "Freeze now": either accepted. Mockup thaw dialog has no reason; spec FZ4 reason required.
 * - mockup board has no unscheduled tray and no Day/Week/Month buttons beyond radios: the tray (spec 7.4) is asserted; radios or buttons accepted.
 * QA assumptions (one line each):
 * - the board's site is the session's first site (s1) unless picked; the default view is week and rows people (mockup checked values).
 * - grid cells carry role gridcell (or cell) and a roving tabindex; a card is focusable (tabindex) and Enter on it opens the dialog.
 * - "drag on" = cdk-drag (not cdk-drag-disabled), draggable="true" or a drag handle (cdkDragHandle / .cdk-drag-handle / data-drag-handle).
 * - narrow = window.innerWidth below 760 or matchMedia('(max-width: 759px|760px)') matching: both are stubbed.
 * - "disabled with a reason" = disabled (or aria-disabled) and a reason in aria-describedby, title or a visible read-only banner.
 */

const SITE = { id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const ALL = ['scheduling.view', 'scheduling.create', 'scheduling.edit', 'scheduling.export', 'scheduling.move', 'scheduling.availability', 'scheduling.freeze',
  'work_orders.view', 'work_orders.edit'];
const VIEW_ONLY = ['scheduling.view', 'work_orders.view'];
/** Run 7 CO-R7-16 D2 (disclosed amendment): the board now needs a board verb; an auditor (scheduling.export) reads it without moving. */
const VIEW_BOARD = [...VIEW_ONLY, 'scheduling.export'];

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

/** The latest pending request to url (method); waits up to about 2 s of real time. */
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

/** Every GET seen so far to url (answered or not) is recorded here by pump. */
const seen: TestRequest[] = [];

async function pump(http: HttpTestingController, table: Record<string, unknown>, rounds = 8): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) {
      seen.push(r);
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

function radioGroup(root: ParentNode, legend: RegExp): HTMLInputElement[] {
  for (const g of [...root.querySelectorAll('fieldset, [role="radiogroup"], [role="group"]')]) {
    const name = text(g.querySelector('legend')) || g.getAttribute('aria-label') || '';
    if (!legend.test(name)) continue;
    const radios = [...g.querySelectorAll('input[type="radio"]')] as HTMLInputElement[];
    if (radios.length) return radios;
  }
  return [];
}

const labelOf = (c: HTMLElement) => text(c.id ? c.ownerDocument.querySelector(`label[for="${c.id}"]`) : null) || text(c.closest('label'));

/** Picks `value` in a select labelled `label` (option by value or text), else in a radio group whose legend matches. */
function chooseValue(root: ParentNode, label: RegExp, value: string, words: RegExp): void {
  const s = selectField(root, label);
  if (s) {
    const o = [...s.options].find((x) => x.value === value) ?? [...s.options].find((x) => words.test(text(x)));
    if (!o) throw new Error(`no option ${value} in ${label}`);
    s.value = o.value;
    s.dispatchEvent(new Event('change', { bubbles: true }));
    return;
  }
  const radios = radioGroup(root, label);
  const r = radios.find((x) => x.value === value) ?? radios.find((x) => words.test(labelOf(x)));
  if (!r) throw new Error(`no select or radio group ${label} with ${value}`);
  r.click();
}

/** A view toggle: a radio whose label matches, else a button / tab with that name. */
function toggle(root: ParentNode, name: RegExp): boolean {
  const radio = ([...root.querySelectorAll('input[type="radio"]')] as HTMLInputElement[]).find((r) => name.test(labelOf(r)));
  if (radio) {
    radio.click();
    radio.dispatchEvent(new Event('change', { bubbles: true }));
    return true;
  }
  const b = controls(root, name)[0];
  if (b) b.click();
  return !!b;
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

const scopeOf = (f: HTMLFormElement): Element => // Developer fix (R6a red run): Element, not ParentNode, so text() accepts it
  f.closest('[role="dialog"], dialog, .cdk-overlay-pane, main, .ww-main') ?? f;

const submitOf = (f: HTMLFormElement, name: RegExp) =>
  (buttons(f, name).pop() ?? buttons(scopeOf(f), name).pop() ?? (f.querySelector('button[type="submit"]') as HTMLButtonElement));

/** A date as the screen may show it: ISO, "10 Nov 2026", "Tue 10 Nov", "Nov 10". */
const date = (iso: string) => {
  const [y, m, d] = iso.split('-').map(Number);
  const mon = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'][m - 1];
  return new RegExp(`${iso}|\\b${d} ${mon}( ${y})?\\b|\\b${mon} ${d}\\b|\\b${String(m).padStart(2, '0')}-${String(d).padStart(2, '0')}\\b`);
};
const ZONE = /America\/Chicago|\bCT\b|\bCST\b|\bCDT\b/;

const rowOf = (root: ParentNode, needle: string) =>
  ([...root.querySelectorAll('tbody tr, li, .ww-card')].filter((r) => text(r).includes(needle)).sort((a, b) => text(a).length - text(b).length)[0] as HTMLElement | undefined);

/** The smallest element whose text holds every needle (a card: its number and title). */
function cardWith(root: ParentNode, must: (string | RegExp)[]): HTMLElement | undefined {
  const ok = (t: string) => must.every((m) => (typeof m === 'string' ? t.includes(m) : m.test(t)));
  return ([...root.querySelectorAll('*')] as HTMLElement[]).filter((e) => ok(text(e))).sort((a, b) => text(a).length - text(b).length)[0];
}

function wordEl(root: ParentNode, word: RegExp): HTMLElement | undefined {
  return ([...root.querySelectorAll('span, b, strong, em, li, td, div, p')] as HTMLElement[]).filter((e) => word.test(text(e))).sort((a, b) => text(a).length - text(b).length)[0];
}

const hasIcon = (e: Element | undefined | null) => !!e && !!(e.querySelector('svg, .ww-ico, [class*="icon"], [class*="ico"], img') ?? e.parentElement?.querySelector(':scope > svg, :scope > .ww-ico'));

const DRAG_ON = '.cdk-drag:not(.cdk-drag-disabled), [draggable="true"], .cdk-drag-handle, [cdkdraghandle], [data-drag-handle]';
const dragOn = (e: Element) => e.matches(DRAG_ON) || !!e.querySelector(DRAG_ON);
const CELL = '[role="gridcell"], [role="cell"]';

/** The card's "Schedule to..." control: in the card, or behind the card's menu trigger. */
async function scheduleAction(card: HTMLElement, h: { detectChanges(): void }): Promise<HTMLElement | undefined> {
  const direct = controls(card, /^Schedule to/)[0];
  if (direct) return direct;
  const trigger = (card.querySelector('[aria-haspopup]') ?? controls(card, /(menu|actions|more)/i)[0]) as HTMLElement | null;
  if (!trigger) return undefined;
  trigger.click();
  await settle(h);
  return controls(document, /^Schedule to/)[0];
}

/** The focusable element of a card (itself or its nearest tabindex holder that is not a link or button). */
function focusable(card: HTMLElement): HTMLElement {
  if (card.hasAttribute('tabindex')) return card;
  const up = card.parentElement?.closest('[tabindex]') as HTMLElement | null;
  if (up && !up.matches(CELL) && up.contains(card) && text(up) === text(card)) return up;
  return (card.querySelector('[tabindex]:not(a):not(button)') as HTMLElement | null) ?? card;
}

function key(el: HTMLElement, k: string): void {
  el.dispatchEvent(new KeyboardEvent('keydown', { key: k, code: k, bubbles: true, cancelable: true }));
  el.dispatchEvent(new KeyboardEvent('keyup', { key: k, code: k, bubbles: true, cancelable: true }));
}

const routerUrl = () => TestBed.inject(Router).url;
const dialogOpened = (id: string) => !!maybeForm('pln-schedule', 'pln-schedule-dialog') || routerUrl() === `/scheduling/schedule/${id}`;

// ------------------------------------------------------------------------------------------------ fixtures (synthetic)

const BOARD_URL = '/api/v1/scheduling/board';
const WEEK = ['2026-11-09', '2026-11-10', '2026-11-11', '2026-11-12', '2026-11-13', '2026-11-14', '2026-11-15'];

const cap = (column: string, o: Record<string, unknown> = {}) => ({ column, availableHours: 8, scheduledHours: 0, unestimated: 0, capacityNotSet: false, ...o });

const CARD = (o: Record<string, unknown> = {}) => ({
  workOrderId: 'w1', number: 'WO-000431', title: 'Quarterly lubrication, Line 1 conveyors', priority: 'Urgent', priorityLabel: 'Urgent', safety: true,
  readiness: 'not_checked', breakIn: false, hardMaxLocalDate: '2026-11-30', hardMaxSource: 'PM-000019 Annual pressure vessel', noEstimate: false,
  start: '2026-11-09T14:00:00Z', end: '2026-11-09T17:00:00Z', rowKey: 'u-tess', draggable: true, rowVersion: 4, status: 'scheduled', estimatedHours: 3, ...o,
});

function BOARD(o: Record<string, unknown> = {}) {
  return {
    siteId: 's1', siteTzId: 'America/Chicago', view: 'week', date: '2026-11-09', columns: WEEK,
    rows: [
      { key: 'u-tess', label: 'Tess Technician', kind: 'person', qualifications: ['Mechanical'],
        capacity: WEEK.map((d, i) => cap(d, i === 0 ? { scheduledHours: 10 } : i === 1 ? { scheduledHours: 3, unestimated: 1 } : i > 4 ? { availableHours: 0 } : {})) },
      { key: 'u-marco', label: 'Marco Reyes', kind: 'person', qualifications: ['Electrical'],
        capacity: WEEK.map((d) => cap(d, { availableHours: 0, capacityNotSet: true })) },
    ],
    cards: [
      CARD(),
      CARD({ workOrderId: 'w2', number: 'WO-000440', title: 'Replace belt, press 2', priority: 'Routine', priorityLabel: 'Routine', safety: false, breakIn: true,
        hardMaxLocalDate: null, hardMaxSource: null, noEstimate: true, start: '2026-11-10T14:00:00Z', end: '2026-11-10T15:00:00Z', rowVersion: 2, estimatedHours: null }),
      CARD({ workOrderId: 'w3', number: 'WO-000436', title: 'Thermal scan, panel B', priority: 'Routine', priorityLabel: 'Routine', safety: false, hardMaxLocalDate: null,
        hardMaxSource: null, start: '2026-11-09T15:00:00Z', end: '2026-11-09T19:00:00Z', rowKey: 'u-marco', draggable: false, status: 'completed' }),
    ],
    tray: [
      CARD({ workOrderId: 'w4', number: 'WO-000452', title: 'Replace seal on transfer pump 2', safety: false, hardMaxLocalDate: null, hardMaxSource: null,
        start: null, end: null, rowKey: null, status: 'approved', rowVersion: 7, estimatedHours: 2.5 }),
    ],
    ...o,
  };
}

const USERS = { items: [
  { id: 'u-tess', fullName: 'Tess Technician', name: 'Tess Technician', status: 'active' },
  { id: 'u-marco', fullName: 'Marco Reyes', name: 'Marco Reyes', status: 'active' },
], total: 2 };
const TEAMS = { items: [{ id: 't-b', name: 'Crew B (mechanical)', status: 'active' }], total: 1 };
const CONFIG_LISTS = [
  { id: 'cl1', kind: 'reschedule_reason', owningArea: 'scheduling', name: 'Reschedule reason', values: [
    { id: 'rv1', code: 'parts_delay', label: 'Parts delay', sortOrder: 1, active: true },
    { id: 'rv2', code: 'customer_request', label: 'Customer or production request', sortOrder: 2, active: true },
    { id: 'rv3', code: 'other', label: 'Other', sortOrder: 3, active: true }] },
  { id: 'cl2', kind: 'leave_type', owningArea: 'scheduling', name: 'Leave type', values: [
    { id: 'lv1', code: 'vacation', label: 'Vacation', sortOrder: 1, active: true },
    { id: 'lv2', code: 'sick', label: 'Sick', sortOrder: 2, active: true },
    { id: 'lv3', code: 'training', label: 'Training', sortOrder: 3, active: true },
    { id: 'lv4', code: 'other', label: 'Other', sortOrder: 4, active: true }] },
];

const COMMON: Record<string, unknown> = {
  '/api/v1/sites': [{ ...SITE }],
  '/api/v1/users': USERS,
  '/api/v1/teams': TEAMS,
  '/api/v1/config/lists': CONFIG_LISTS,
  '/api/v1/scheduling/lookups': CONFIG_LISTS, // Run 7 CO-R7-16 D3 (disclosed amendment): the dialogs read their lists from /scheduling/lookups
  '/api/v1/work-orders/lookups': {
    types: [{ valueId: 't-cm', code: 'corrective', label: 'Corrective', closeoutLevel: 'routine' }],
    priorities: [{ valueId: 'p-urgent', code: 'urgent', label: 'Urgent', rank: 1, emergency: false }],
    holdReasons: [], cancelReasons: [], declineReasons: [], sites: [{ id: 's1', name: 'Northgate Plant' }], locations: [],
  },
};

/** A synthetic work order (WorkOrderView, camelCase) for the dialog and the WO detail. */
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
  leave: null, readiness: 'not_checked', blocked: false, ...o,
});

const HIST = (o: Record<string, unknown> = {}) => ({
  id: 'sc1', outcome: 'moved', fromStart: null, toStart: '2026-11-10T14:00:00Z', fromAssigneeName: null, toAssigneeName: 'Tess Technician',
  reasonCode: null, reasonText: null, actorId: 'u-pat', actorName: 'Pat Planner', actorKind: 'user', moveKind: 'drag', guards: [], laterThanOriginal: false,
  siteTzId: 'America/Chicago', createdAt: '2026-11-04T15:00:00Z', ...o,
});

const HISTORY = { items: [
  HIST(),
  HIST({ id: 'sc2', fromStart: '2026-11-10T14:00:00Z', toStart: '2026-11-12T14:00:00Z', reasonCode: 'parts_delay', reasonText: 'Seal kit arrives Thursday',
    actorId: 'u-sam', actorName: 'Sam Supervisor', moveKind: 'dialog', laterThanOriginal: true, createdAt: '2026-11-05T10:00:00Z' }),
  HIST({ id: 'sc3', fromStart: '2026-11-12T14:00:00Z', toStart: '2026-11-11T14:00:00Z', actorId: null, actorName: 'Automation rule', actorKind: 'rule',
    moveKind: 'rule', createdAt: '2026-11-05T11:00:00Z' }),
] };

const SCHED = (id = 'w4') => `/api/v1/scheduling/work-orders/${id}/schedule`;
const PREVIEW_URL = (id = 'w4') => `/api/v1/scheduling/work-orders/${id}/schedule-preview`;
const HISTORY_URL = (id = 'w4') => `/api/v1/scheduling/work-orders/${id}/schedule-history`;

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

// ------------------------------------------------------------------------------------------------ narrow viewport stub

let restoreViewport: (() => void) | null = null;

function narrow(width = 600): void {
  const w = window as unknown as { innerWidth: number; matchMedia?: (q: string) => MediaQueryList };
  const oldWidth = Object.getOwnPropertyDescriptor(window, 'innerWidth');
  const oldMatch = w.matchMedia;
  Object.defineProperty(window, 'innerWidth', { configurable: true, writable: true, value: width });
  w.matchMedia = (q: string) => {
    const max = /max-width:\s*(\d+)/.exec(q);
    const min = /min-width:\s*(\d+)/.exec(q);
    const matches = (!max || width <= Number(max[1])) && (!min || width >= Number(min[1])) && (!!max || !!min);
    return { matches, media: q, onchange: null, addListener: () => {}, removeListener: () => {}, addEventListener: () => {}, removeEventListener: () => {},
      dispatchEvent: () => false } as unknown as MediaQueryList;
  };
  window.dispatchEvent(new Event('resize'));
  restoreViewport = () => {
    if (oldWidth) Object.defineProperty(window, 'innerWidth', oldWidth);
    w.matchMedia = oldMatch;
  };
}

afterEach(() => {
  restoreViewport?.();
  restoreViewport = null;
  seen.length = 0;
});

const boardTable = (board: object = BOARD()) => ({ [BOARD_URL]: board });

// ================================================================================================ scr-pln-board

describe('scr-pln-board (PLN-01, PLN-03 strip, PLN-04 badge)', () => {
  it('PLN01_BOARD_GivenTheBoard_WhenOpened_ThenItAsksWithViewDateRowsAndSiteAndShowsTheZone', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/board', boardTable());
    const req = seen.find((r) => path(r.request) === BOARD_URL);
    expect(req, 'GET /scheduling/board').toBeTruthy();
    expect(param(req!, 'view'), 'week by default').toBe('week');
    expect(param(req!, 'rows'), 'people by default').toBe('people');
    expect(param(req!, 'siteId')).toBe('s1');
    expect(param(req!, 'date') ?? '', 'a local date').toMatch(/^\d{4}-\d{2}-\d{2}$/);
    expect(text(el.querySelector('h1'))).toMatch(/Schedule board/);
    expect(text(el), 'the site zone label').toMatch(/America\/Chicago/);
  });

  it('PLN01_BOARD_GivenTheViewSwitch_WhenDayThenMonth_ThenEachReQueriesWithItsView', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/board', boardTable());
    for (const [name, v] of [[/^Day$/, 'day'], [/^Month$/, 'month'], [/^Week$/, 'week']] as const) {
      expect(toggle(el, name), `a ${v} control`).toBe(true);
      await settle(h);
      const req = await request(http, BOARD_URL, 'GET', h);
      expect(param(req, 'view'), `view after ${v}`).toBe(v);
      req.flush(BOARD({ view: v }));
      await settle(h);
    }
  });

  it('PLN01_BOARD_GivenTheRowsToggle_WhenCrews_ThenReQueriedWithRowsCrewsAndTheCrewRowShows', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/board', boardTable());
    expect(toggle(el, /^Crews$/), 'a Crews control').toBe(true);
    await settle(h);
    const req = await request(http, BOARD_URL, 'GET', h);
    expect(param(req, 'rows')).toBe('crews');
    req.flush(BOARD({ rows: [{ key: 't-b', label: 'Crew B (mechanical)', kind: 'crew', qualifications: [], capacity: WEEK.map((d) => cap(d, { availableHours: 16 })) }],
      cards: [CARD({ rowKey: 't-b' })] }));
    await settle(h);
    expect(text(el)).toContain('Crew B (mechanical)');
    expect(toggle(el, /^Locations$/), 'a Locations control').toBe(true);
  });

  it('PLN01_BOARD_GivenCards_WhenShown_ThenNumberTitlePrioritySafetyBreakInHardMaxAndNoEstimate', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/board', boardTable());
    const c1 = cardWith(el, ['WO-000431', 'Quarterly lubrication, Line 1 conveyors']);
    expect(c1, 'card WO-000431 with its title').toBeTruthy();
    expect(text(c1)).toMatch(/Urgent/);
    expect(text(c1), 'the safety badge').toMatch(/Safety/i);
    expect(text(c1), 'the hard-max chip with its date').toMatch(date('2026-11-30'));
    expect(text(c1), 'no break-in badge on a planned card').not.toMatch(/Break-in/i);
    const c2 = cardWith(el, ['WO-000440', 'Replace belt, press 2']);
    expect(c2, 'card WO-000440').toBeTruthy();
    expect(text(c2), 'the break-in badge').toMatch(/Break-in/i);
    expect(text(c2), 'the "no estimate" label').toMatch(/no estimate/i);
    expect(text(c2)).not.toMatch(/Safety/i);
  });

  it('PLN01_BOARD_GivenTheUnscheduledTray_WhenShown_ThenItListsTheUnscheduledOrderWithScheduleTo', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/board', boardTable());
    expect(text(el), 'the tray heading').toMatch(/Unscheduled/i);
    const t = cardWith(el, ['WO-000452', 'Replace seal on transfer pump 2']);
    expect(t, 'the tray card').toBeTruthy();
    expect(t!.closest(CELL), 'a tray card is not inside a grid cell').toBeNull();
    expect(await scheduleAction(t!, h), 'Schedule to... on the tray card').toBeTruthy();
  });

  it('PLN03_BOARD_GivenCapacity_WhenShown_ThenTheStripShowsScheduledAndAvailableNumbersUnestimatedAndCapacityNotSet', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/board', boardTable());
    expect(text(el), 'Tess Monday: 10 h scheduled, 8 h available').toMatch(/10(\.0)? h scheduled,? 8(\.0)? h available|Planned 10(\.0)? \/ 8(\.0)? h/);
    expect(text(el), 'Tess Tuesday: 1 unestimated').toMatch(/\b1 unestimated\b/);
    expect(text(el), 'Marco has no working pattern').toMatch(/capacity not set/i);
    const marco = cardWith(el, ['Marco Reyes']);
    expect(marco, 'Marco row label').toBeTruthy();
  });

  it('PLN01_AC2_GivenEveryCard_WhenRead_ThenEachHasScheduleToAndEnterOnTheCardOpensTheDialog', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/board', boardTable());
    for (const [n, t] of [['WO-000431', 'Quarterly lubrication'], ['WO-000440', 'Replace belt'], ['WO-000452', 'Replace seal']]) {
      const c = cardWith(el, [n, t]);
      expect(c, n).toBeTruthy();
      expect(await scheduleAction(c!, h), `Schedule to... on ${n}`).toBeTruthy();
      document.body.click();
      await settle(h);
    }
    const tray = cardWith(el, ['WO-000452', 'Replace seal on transfer pump 2'])!;
    const f = focusable(tray);
    f.focus();
    key(f, 'Enter');
    await settle(h);
    await pump(http, { ...COMMON, '/api/v1/work-orders/w4': WO(), [PREVIEW_URL()]: PREVIEW(), [HISTORY_URL()]: { items: [] } }, 4);
    await settle(h);
    expect(dialogOpened('w4'), 'Enter on the card opens the Schedule-to dialog for WO-000452').toBe(true);
  });

  it('PLN01_AC2_GivenTheGrid_WhenArrowKeysArePressed_ThenFocusMovesBetweenCells', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/board', boardTable());
    const cells = [...el.querySelectorAll(CELL)] as HTMLElement[];
    expect(cells.length, 'grid cells (role gridcell)').toBeGreaterThan(7);
    const start = cells.find((c) => c.getAttribute('tabindex') === '0') ?? cells[0];
    start.focus();
    key(document.activeElement as HTMLElement, 'ArrowRight');
    await settle(h);
    const right = document.activeElement as HTMLElement;
    expect(right, 'focus moved right').not.toBe(start);
    expect(right.closest(CELL), 'focus is on a cell').toBeTruthy();
    key(right, 'ArrowDown');
    await settle(h);
    const down = document.activeElement as HTMLElement;
    expect(down, 'focus moved down').not.toBe(right);
    expect(down.closest(CELL)).toBeTruthy();
    key(down, 'ArrowLeft');
    await settle(h);
    expect(document.activeElement, 'focus moved left').not.toBe(down);
  });

  it('PLN01_AC1_GivenDraggableAndTerminalCards_WhenShown_ThenTheTerminalCardHasNoDragHandleAndThePlannedOneHas', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/board', boardTable());
    const planned = cardWith(el, ['WO-000431', 'Quarterly lubrication'])!;
    const done = cardWith(el, ['WO-000436', 'Thermal scan, panel B'])!;
    expect(dragOn(planned.closest('.cdk-drag, [draggable]') ?? planned), 'the planned card can be dragged').toBe(true);
    expect(dragOn(done.closest('.cdk-drag, [draggable]') ?? done), 'a terminal card (draggable false) has no drag handle').toBe(false);
  });

  it('PLN01_AC1_GivenADrag_WhenACardIsDroppedOnACell_ThenTheSameScheduleCommandIsCalledOrTheDialogOpensForThatSlot', async () => {
    // Best effort in jsdom: native HTML5 drag events, then the cdk mouse sequence with elementFromPoint and rects stubbed.
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/board', boardTable());
    const tray = cardWith(el, ['WO-000452', 'Replace seal on transfer pump 2'])!;
    const src = (tray.closest('.cdk-drag, [draggable="true"]') as HTMLElement | null) ?? tray;
    const cells = [...el.querySelectorAll(CELL)] as HTMLElement[];
    const target = cells.find((c) => !c.querySelector('[class*="card"], .cdk-drag')) ?? cells[cells.length - 1];
    expect(target, 'a target cell').toBeTruthy();
    const rect = (l: number, t: number) => ({ left: l, top: t, right: l + 100, bottom: t + 100, width: 100, height: 100, x: l, y: t, toJSON: () => ({}) });
    src.getBoundingClientRect = () => rect(0, 0) as DOMRect;
    target.getBoundingClientRect = () => rect(300, 300) as DOMRect;
    const doc = document as unknown as { elementFromPoint?: (x: number, y: number) => Element | null };
    const oldFrom = doc.elementFromPoint;
    doc.elementFromPoint = (x: number, y: number) => (x >= 300 && y >= 300 ? target : src);
    try {
      const dt = { data: {} as Record<string, string>, setData(k: string, v: string) { this.data[k] = v; }, getData(k: string) { return this.data[k]; },
        dropEffect: 'move', effectAllowed: 'all', types: [] as string[], files: [], items: [] };
      for (const [t, node] of [['dragstart', src], ['dragenter', target], ['dragover', target], ['drop', target], ['dragend', src]] as const) {
        const e = new Event(t, { bubbles: true, cancelable: true });
        Object.defineProperty(e, 'dataTransfer', { value: dt });
        node.dispatchEvent(e);
      }
      await settle(h);
      if (!pending(http, SCHED()).length && !dialogOpened('w4')) {
        const mouse = (t: string, node: EventTarget, x: number, y: number) => {
          const e = new MouseEvent(t, { bubbles: true, cancelable: true, clientX: x, clientY: y, button: 0, buttons: t === 'mouseup' ? 0 : 1 });
          Object.defineProperty(e, 'offsetX', { value: 5 });
          Object.defineProperty(e, 'offsetY', { value: 5 });
          node.dispatchEvent(e);
        };
        mouse('mousedown', src, 10, 10);
        for (const p of [20, 60, 150, 320, 350]) {
          mouse('mousemove', document, p, p);
          await tick(20);
        }
        mouse('mouseup', document, 350, 350);
        await tick(50);
        await settle(h);
      }
      await pump(http, { ...COMMON, '/api/v1/work-orders/w4': WO(), [PREVIEW_URL()]: PREVIEW(), [HISTORY_URL()]: { items: [] } }, 4);
      await settle(h);
      const posts = pending(http, SCHED());
      if (posts.length) {
        const body = posts[0].request.body as { moveKind: string; clientOperationId: string; rowVersion: number };
        expect(body.moveKind, 'a drag posts moveKind drag').toBe('drag');
        expect(body.rowVersion).toBe(7);
        expect(body.clientOperationId).toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-7/i);
      } else {
        expect(dialogOpened('w4'), 'the drop calls the schedule command or opens the Schedule-to dialog for the slot').toBe(true);
      }
    } finally {
      doc.elementFromPoint = oldFrom;
    }
  });

  it('PLN01_AC4_GivenNoSchedulingMove_WhenOpened_ThenNoCardCanBeDraggedAndScheduleToIsDisabledWithAReason', async () => {
    const http = bed();
    signInAs(VIEW_BOARD);
    const { el, h } = await open(http, '/scheduling/board', boardTable());
    expect(text(el), 'the board still reads').toContain('WO-000431');
    expect(el.querySelectorAll(DRAG_ON).length, 'no drag without scheduling.move').toBe(0);
    for (const [n, t] of [['WO-000431', 'Quarterly lubrication'], ['WO-000452', 'Replace seal']]) {
      const c = cardWith(el, [n, t])!;
      const a = await scheduleAction(c, h);
      if (a) {
        expect(isOff(a), `Schedule to... on ${n} is disabled`).toBe(true);
        const why = describedText(a, el) + ' ' + (a.getAttribute('title') ?? '') + ' ' + text(el);
        expect(why, 'the reason names the permission or says read only').toMatch(/scheduling\.move|read only/i);
      }
    }
  });

  it('PLN01_AC5_GivenANarrowViewport_WhenOpened_ThenAPerDayListWithScheduleToAndNoDrag', async () => {
    narrow(600);
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/board', boardTable());
    expect(el.querySelectorAll(CELL).length, 'no grid below 760 px').toBe(0);
    const heads = [...el.querySelectorAll('h2, h3, h4')].map((x) => text(x));
    expect(heads.some((t) => date('2026-11-09').test(t) || /\b(Mon|Monday)\b/.test(t)), `a day heading (${heads.join(' | ')})`).toBe(true);
    const c = cardWith(el, ['WO-000431', 'Quarterly lubrication']);
    expect(c, 'the card in the per-day list').toBeTruthy();
    expect(await scheduleAction(c!, h), 'the menu action stays on').toBeTruthy();
    expect(el.querySelectorAll(DRAG_ON).length, 'drag is off below 760 px').toBe(0);
  });

  it('PLN01_AC5_GivenADstWeek_WhenShownWide_ThenCardsSitInTheColumnOfTheirSiteLocalDate', async () => {
    const http = bed();
    signInAs(ALL);
    const dst = ['2026-10-26', '2026-10-27', '2026-10-28', '2026-10-29', '2026-10-30', '2026-10-31', '2026-11-01'];
    const board = BOARD({ date: '2026-10-26', columns: dst,
      rows: [{ key: 'u-tess', label: 'Tess Technician', kind: 'person', qualifications: [], capacity: dst.map((d) => cap(d)) }],
      cards: [
        // Sat 31 Oct 08:00 CDT (UTC-5) and Sun 1 Nov 08:00 CST (UTC-6, after the fall-back at 02:00): 25 h day
        CARD({ workOrderId: 'w5', number: 'WO-000501', title: 'Saturday boiler round', start: '2026-10-31T13:00:00Z', end: '2026-10-31T14:00:00Z', hardMaxLocalDate: null }),
        CARD({ workOrderId: 'w6', number: 'WO-000502', title: 'Sunday chiller round', start: '2026-11-01T14:00:00Z', end: '2026-11-01T15:00:00Z', hardMaxLocalDate: null }),
        // 23:30 CST Sun 1 Nov is still Sunday locally (05:30Z Mon)
        CARD({ workOrderId: 'w7', number: 'WO-000503', title: 'Late Sunday check', start: '2026-11-02T05:30:00Z', end: '2026-11-02T06:00:00Z', hardMaxLocalDate: null }),
      ], tray: [] });
    const { el } = await open(http, '/scheduling/board?date=2026-10-26', boardTable(board));
    const headers = [...el.querySelectorAll('[role="columnheader"]')] as HTMLElement[];
    const colOf = (card: HTMLElement): string => {
      const cell = card.closest(CELL) as HTMLElement | null;
      if (!cell) return '';
      const label = `${cell.getAttribute('aria-label') ?? ''} ${cell.getAttribute('data-date') ?? ''}`;
      const byLabel = dst.find((d) => date(d).test(label));
      if (byLabel) return byLabel;
      const row = cell.closest('[role="row"]');
      const idx = row ? [...row.querySelectorAll(CELL)].indexOf(cell) : -1;
      const hdr = headers.filter((x) => dst.some((d) => date(d).test(text(x)) || /\b(Mon|Tue|Wed|Thu|Fri|Sat|Sun)/.test(text(x))));
      return idx >= 0 && hdr[idx] ? (dst.find((d) => date(d).test(text(hdr[idx]))) ?? dst[idx]) : '';
    };
    for (const [n, t, d] of [['WO-000501', 'Saturday boiler round', '2026-10-31'], ['WO-000502', 'Sunday chiller round', '2026-11-01'],
      ['WO-000503', 'Late Sunday check', '2026-11-01']]) {
      const c = cardWith(el, [n, t]);
      expect(c, n).toBeTruthy();
      expect(colOf(c!), `${n} sits in the column of ${d} (site-local)`).toBe(d);
    }
  });

  it('PLN04_BOARD_GivenAFrozenWeek_WhenShown_ThenTheWordFrozenWithTheLockIcon', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/board', boardTable(BOARD({ freeze: { state: 'frozen', weekStart: '2026-11-09', frozenByName: 'Sam Supervisor' } })));
    const w = wordEl(el, /^Frozen$/) ?? wordEl(el, /\bFrozen\b/);
    expect(w, 'the word Frozen').toBeTruthy();
    expect(hasIcon(w), 'the lock icon carries the word').toBe(true);
  });
});

// ================================================================================================ scr-pln-schedule-dialog

type Dialog = { el: HTMLElement; h: RouterTestingHarness; f: HTMLFormElement; table: Record<string, unknown> };

async function openDialog(http: HttpTestingController, preview: object, wo: object = WO(), history: object = { items: [] }): Promise<Dialog> {
  const table: Record<string, unknown> = { '/api/v1/work-orders/w4': wo, [PREVIEW_URL()]: preview, [HISTORY_URL()]: history, [BOARD_URL]: BOARD() };
  const { el, h } = await open(http, '/scheduling/schedule/w4', table);
  const f = form('pln-schedule', 'pln-schedule-dialog');
  return { el, h, f, table: { ...COMMON, ...table } };
}

const PERSON = /^(Schedule to|Person|Assignee|Person or crew)/;
const DURATION = /^(Duration|Estimated hours|Hours)/;
const SAVE = /^(Save|Schedule|Schedule as break-in)$/;

async function fillSlot(d: Dialog, o: { person?: string; words?: RegExp; date?: string; time?: string } = {}): Promise<void> {
  chooseValue(d.f, PERSON, o.person ?? 'u-tess', o.words ?? /Tess Technician/);
  fill(d.f, /^Date/, o.date ?? '2026-11-10');
  fill(d.f, /^Start/, o.time ?? '08:00');
  await settle(d.h);
  await pump(TestBed.inject(HttpTestingController), d.table, 4);
  await settle(d.h);
}

const reasonFields = (f: HTMLFormElement) => fields(scopeOf(f), /^Reason/).filter((c) => !(c as HTMLElement).hidden && !c.closest('[hidden]'));

/** Gives a reason: a code from a select (first real option) and/or text in a textarea / input. */
function giveReason(f: HTMLFormElement, words: string): void {
  for (const c of reasonFields(f)) {
    if (c.tagName === 'SELECT') {
      const o = [...(c as HTMLSelectElement).options].find((x) => x.value && !/choose|select/i.test(text(x)));
      if (o) set(c, o.value);
    } else set(c, words);
  }
  const more = fields(scopeOf(f), /^(Reason details|Details|Note)/)[0];
  if (more && more.tagName !== 'SELECT') set(more, words);
}

/** Ticks a confirm checkbox whose label matches, if the dialog has one. */
function tickConfirm(scope: ParentNode, label: RegExp): boolean {
  const box = ([...scope.querySelectorAll('input[type="checkbox"]')] as HTMLInputElement[]).find((c) => label.test(labelOf(c)) || label.test(c.getAttribute('aria-label') ?? ''));
  if (box && !box.checked) box.click();
  return !!box;
}

/** Saves; when a confirm is asked (checkbox, a second button, or a 409 schedule_confirm_required answer), confirms; returns the accepted POST. */
async function saveConfirming(d: Dialog, http: HttpTestingController, guard: string, label: RegExp): Promise<TestRequest> {
  tickConfirm(scopeOf(d.f), label);
  submitOf(d.f, SAVE).click();
  await settle(d.h);
  let posts = pending(http, SCHED());
  if (posts.length && !((posts[0].request.body as { confirm?: string[] }).confirm ?? []).includes(guard)) {
    posts[0].flush({ title: 'Confirm required', status: 409, code: 'schedule_confirm_required', detail: 'Confirm to continue.', guards: [guard] },
      { status: 409, statusText: 'Conflict' });
    await settle(d.h);
    posts = [];
  }
  if (!posts.length) {
    if (!tickConfirm(document, label)) {
      const b = buttons(document, /^(Schedule anyway|Confirm|Yes|Yes, schedule|Continue|Save anyway|Schedule as break-in)$/).pop();
      expect(b, `a confirm for ${guard}`).toBeTruthy();
      b!.click();
    } else submitOf(d.f, SAVE).click();
    await settle(d.h);
    posts = pending(http, SCHED());
  }
  expect(posts.length, `one schedule POST confirming ${guard}`).toBe(1);
  expect((posts[0].request.body as { confirm: string[] }).confirm, 'the confirm list').toContain(guard);
  return posts[0];
}

describe('scr-pln-schedule-dialog (PLN-02, PLN-03 AC1/AC2, PLN-04 break-in, PLN-01 AC3)', () => {
  it('PLN02_DIALOG_GivenTheDialog_WhenOpened_ThenPersonDateStartAndDurationDefaultFromTheEstimate', async () => {
    const http = bed();
    signInAs(ALL);
    const d = await openDialog(http, PREVIEW());
    expect(text(d.el), 'the order is named').toContain('WO-000452');
    for (const l of [PERSON, /^Date/, /^Start/, DURATION]) expect(field(d.f, l), `field ${l}`).toBeTruthy();
    const person = selectField(d.f, PERSON);
    if (person) {
      const names = [...person.options].map((o) => text(o)).join(' | ');
      expect(names, 'people').toContain('Tess Technician');
      expect(names, 'crews').toContain('Crew B (mechanical)');
    }
    expect(Number(field(d.f, DURATION)!.value), 'duration defaults from the estimate').toBe(2.5);
    expect(text(d.el), 'the site zone').toMatch(ZONE);
  });

  it('PLN02_DIALOG_GivenASlot_WhenFilled_ThenThePreviewIsAskedWithStartAssigneeAndDuration', async () => {
    const http = bed();
    signInAs(ALL);
    const d = await openDialog(http, PREVIEW());
    await fillSlot(d);
    const req = [...seen].reverse().find((r) => path(r.request) === PREVIEW_URL() && param(r, 'assignee') === 'u-tess');
    expect(req, 'GET schedule-preview for Tess').toBeTruthy();
    expect(Date.parse(param(req!, 'start') ?? ''), 'start = Tue 10 Nov 08:00 America/Chicago (14:00Z)').toBe(Date.parse('2026-11-10T14:00:00Z'));
    expect(Number(param(req!, 'duration'))).toBe(2.5);
  });

  it('PLN02_AC1_GivenAFirstScheduling_WhenSaved_ThenNoReasonAndItPostsTheCommandWithOperationIdConfirmRowVersionAndMoveKindDialog', async () => {
    const http = bed();
    signInAs(ALL);
    const d = await openDialog(http, PREVIEW());
    await fillSlot(d);
    expect(reasonFields(d.f).length, 'no Reason when the preview asks none').toBe(0);
    submitOf(d.f, SAVE).click();
    await settle(d.h);
    const posts = pending(http, SCHED());
    expect(posts.length, 'one POST .../schedule').toBe(1);
    const b = posts[0].request.body as Record<string, unknown>;
    expect(b['clientOperationId'] as string, 'a uuid v7').toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i);
    expect(b['assigneeUserId']).toBe('u-tess');
    expect(Date.parse(b['start'] as string)).toBe(Date.parse('2026-11-10T14:00:00Z'));
    expect(Number(b['durationHours'])).toBe(2.5);
    expect(b['confirm'], 'an empty confirm list').toEqual([]);
    expect(b['rowVersion']).toBe(7);
    expect(b['moveKind']).toBe('dialog');
    expect(b['notifyAssignee'], 'notify the assignee by default').toBe(true);
  });

  it('PLN02_AC2_GivenALaterMove_WhenThePreviewSaysLaterThanOriginal_ThenReasonAppearsAndSaveWithoutItIsRefusedAtTheField', async () => {
    const http = bed();
    signInAs(ALL);
    const scheduled = WO({ status: 'scheduled', scheduledStart: '2026-11-10T14:00:00Z', scheduledEnd: '2026-11-10T16:30:00Z', assignees: [{ userId: 'u-tess', name: 'Tess Technician' }] });
    const d = await openDialog(http, PREVIEW({ laterThanOriginal: true, originalStart: '2026-11-10T14:00:00Z',
      guards: [{ name: 'later_than_original', blocking: false, requiresConfirm: false, requiresReason: true }] }), scheduled);
    await fillSlot(d, { date: '2026-11-12' });
    expect(reasonFields(d.f).length, 'Reason appears for a later move').toBeGreaterThan(0);
    submitOf(d.f, SAVE).click();
    await settle(d.h);
    expect(pending(http, SCHED()).length, 'nothing posted without a reason').toBe(0);
    expect(errorsText(scopeOf(d.f)), 'the inline reason error').toMatch(/reason/i);
    giveReason(d.f, 'Seal kit arrives Thursday');
    await settle(d.h);
    submitOf(d.f, SAVE).click();
    await settle(d.h);
    const posts = pending(http, SCHED());
    expect(posts.length).toBe(1);
    const b = posts[0].request.body as { reason?: string | null; reasonText?: string | null };
    expect(`${b.reason ?? ''}${b.reasonText ?? ''}`.length, 'a reason code or text is sent').toBeGreaterThan(0);
  });

  it('PLN02_AC3_GivenHardMaxBlock_WhenPreviewed_ThenTheMessageQuotesDateZoneAndPmAndSaveIsDisabled', async () => {
    const http = bed();
    signInAs(ALL);
    const d = await openDialog(http, PREVIEW({ blocked: true, guards: [{ name: 'hard_max_blocked', blocking: true, requiresConfirm: false, requiresReason: false }],
      hardMax: { localDate: '2026-11-30', mode: 'block', pmName: 'Annual pressure vessel', pmNumber: 'PM-000019', citation: 'Synthetic boiler rule 4.2', siteTzId: 'America/Chicago', exceeded: true } }));
    await fillSlot(d, { date: '2026-12-02' });
    const msg = text(scopeOf(d.f));
    expect(msg, 'the latest allowed date').toMatch(date('2026-11-30'));
    expect(msg, 'the zone').toMatch(ZONE);
    expect(msg, 'the PM name').toContain('Annual pressure vessel');
    const save = submitOf(d.f, SAVE);
    expect(save && isOff(save), 'Save is disabled').toBe(true);
    save?.click();
    await settle(d.h);
    expect(pending(http, SCHED()).length, 'nothing posted').toBe(0);
  });

  it('PLN02_AC4_GivenHardMaxWarn_WhenSaved_ThenConfirmAndReasonAreNeededAndTheConfirmListCarriesHardMaxWarned', async () => {
    const http = bed();
    signInAs(ALL);
    const d = await openDialog(http, PREVIEW({ guards: [{ name: 'hard_max_warned', blocking: false, requiresConfirm: true, requiresReason: true }],
      hardMax: { localDate: '2026-11-30', mode: 'warn', pmName: 'Annual pressure vessel', pmNumber: 'PM-000019', citation: 'Synthetic boiler rule 4.2', siteTzId: 'America/Chicago', exceeded: true } }));
    await fillSlot(d, { date: '2026-12-02' });
    expect(text(scopeOf(d.f)), 'the warning cites the maximum').toMatch(date('2026-11-30'));
    expect(reasonFields(d.f).length, 'Reason is asked').toBeGreaterThan(0);
    giveReason(d.f, 'Inspector booked for 2 Dec');
    await settle(d.h);
    const post = await saveConfirming(d, http, 'hard_max_warned', /(past|over|beyond).*(max|maximum)|anyway|confirm/i);
    const b = post.request.body as { reason?: string | null; reasonText?: string | null };
    expect(`${b.reason ?? ''}${b.reasonText ?? ''}`.length, 'with a reason').toBeGreaterThan(0);
  });

  it('PLN04_DIALOG_GivenAFrozenWeek_WhenPreviewed_ThenTheBreakInMessageAndReasonAndConfirmFrozenWeek', async () => {
    const http = bed();
    signInAs(ALL);
    const d = await openDialog(http, PREVIEW({ freeze: { state: 'frozen', weekStart: '2026-11-09' },
      guards: [{ name: 'frozen_week_confirmed', blocking: false, requiresConfirm: true, requiresReason: true }] }));
    await fillSlot(d);
    expect(text(scopeOf(d.f))).toMatch(/Frozen week:? this is a break-in\.? Reason required/i);
    submitOf(d.f, SAVE).click();
    await settle(d.h);
    const early = pending(http, SCHED());
    expect(early.length, 'no POST without a reason').toBe(0);
    giveReason(d.f, 'Production stopped on line 2');
    await settle(d.h);
    await saveConfirming(d, http, 'frozen_week_confirmed', /break-in|frozen|anyway|confirm/i);
  });

  it('PLN03_AC2_GivenLeave_WhenPreviewed_ThenTheLeaveMessageAndSaveConfirmsLeaveOverlap', async () => {
    const http = bed();
    signInAs(ALL);
    const d = await openDialog(http, PREVIEW({ guards: [{ name: 'leave_overlap_confirmed', blocking: false, requiresConfirm: true, requiresReason: false }],
      leave: { personName: 'Tess Technician', localDate: '2026-11-11', leaveType: 'vacation' } }));
    await fillSlot(d, { date: '2026-11-11' });
    const msg = text(scopeOf(d.f));
    expect(msg).toMatch(/Tess Technician is on leave/);
    expect(msg).toMatch(/Schedule anyway\?/);
    await saveConfirming(d, http, 'leave_overlap_confirmed', /anyway|leave|confirm/i);
  });

  it('PLN03_AC1_GivenOverCapacity_WhenPreviewed_ThenTheNumbersShowAndSaveSucceedsWithoutConfirmOrReason', async () => {
    const http = bed();
    signInAs(ALL);
    const d = await openDialog(http, PREVIEW({ guards: [{ name: 'capacity_warned', blocking: false, requiresConfirm: false, requiresReason: false }],
      capacity: { scheduledHours: 10, availableHours: 8, capacityNotSet: false, unestimated: 0 } }));
    await fillSlot(d);
    expect(text(scopeOf(d.f))).toMatch(/10(\.0)? h scheduled, 8(\.0)? h available/);
    expect(reasonFields(d.f).length, 'capacity asks no reason (SC5)').toBe(0);
    const save = submitOf(d.f, SAVE);
    expect(isOff(save), 'Save stays enabled').toBe(false);
    save.click();
    await settle(d.h);
    expect(pending(http, SCHED()).length, 'the save goes through').toBe(1);
  });

  it('PLN01_AC3_GivenAStaleRowVersion_WhenSaved_ThenTheConflictBannerSaysChangedByTheFirstMover', async () => {
    const http = bed();
    signInAs(ALL);
    const d = await openDialog(http, PREVIEW());
    await fillSlot(d);
    submitOf(d.f, SAVE).click();
    await settle(d.h);
    const post = await request(http, SCHED(), 'POST', d.h);
    post.flush({ title: 'This record was changed by someone else', status: 412, code: 'row_version_stale', detail: 'Changed by Pat Planner.',
      changedByName: 'Pat Planner', current: { start: '2026-11-11T14:00:00Z', assigneeName: 'Marco Reyes', rowVersion: 8 } }, { status: 412, statusText: 'Precondition Failed' });
    await settle(d.h);
    await pump(http, { ...d.table, '/api/v1/work-orders/w4': WO({ rowVersion: 8, status: 'scheduled', scheduledStart: '2026-11-11T14:00:00Z' }) }, 3);
    await settle(d.h);
    const all = text(document.body);
    expect(all, 'the banner').toMatch(/changed by/i);
    expect(all, 'naming the first mover').toContain('Pat Planner');
  });

  it('PLN02_AC5_GivenHistory_WhenTheDialogOpens_ThenThePanelListsEachRowWithActorActorKindAndReason', async () => {
    const http = bed();
    signInAs(ALL);
    const d = await openDialog(http, PREVIEW(), WO({ status: 'scheduled', scheduledStart: '2026-11-11T14:00:00Z' }), HISTORY);
    const body = text(d.el) + ' ' + text(document.body);
    expect(body, 'a history heading').toMatch(/History/i);
    for (const who of ['Pat Planner', 'Sam Supervisor', 'Automation rule']) expect(body, `actor ${who}`).toContain(who);
    expect(body, 'the reason').toContain('Seal kit arrives Thursday');
    expect(body, 'the actor kind of the rule move').toMatch(/\brule\b/i);
    const r2 = rowOf(document, 'Sam Supervisor');
    expect(r2, 'the second row').toBeTruthy();
    expect(text(r2), 'from and to in site time').toMatch(date('2026-11-12'));
  });

  it('PLN02_DIALOG_GivenNoSchedulingMove_WhenTheRouteIsOpened_ThenNoScheduleFormIsOffered', async () => {
    const http = bed();
    signInAs(VIEW_ONLY);
    await open(http, '/scheduling/schedule/w4', { '/api/v1/work-orders/w4': WO(), [PREVIEW_URL()]: PREVIEW(), [HISTORY_URL()]: { items: [] } });
    const f = maybeForm('pln-schedule', 'pln-schedule-dialog');
    if (f) expect(isOff(submitOf(f, SAVE)), 'Save is disabled without scheduling.move').toBe(true);
    expect(pending(http, SCHED()).length).toBe(0);
  });
});

// ================================================================================================ WO detail "Schedule to..."

describe('scr-wom-detail Schedule to... (PLN-02, spec 7.5)', () => {
  async function openOrder(permissions: string[]): Promise<{ el: HTMLElement; h: RouterTestingHarness; http: HttpTestingController }> {
    const http = bed([{ path: 'work-orders/:id', component: WorkOrderDetailPage }]);
    signInAs(permissions);
    const table = { ...COMMON, '/api/v1/work-orders/w4': WO(), '/api/v1/work-orders/w4/history': [], [PREVIEW_URL()]: PREVIEW(), [HISTORY_URL()]: HISTORY,
      [BOARD_URL]: BOARD() };
    const h = await RouterTestingHarness.create();
    await h.navigateByUrl('/work-orders/w4');
    for (let i = 0; i < 10; i++) {
      await pump(http, table, 1);
      h.detectChanges();
    }
    return { el: h.routeNativeElement as HTMLElement, h, http };
  }

  it('PLN02_WO_GivenSchedulingMove_WhenTheOrderIsOpened_ThenScheduleToOpensTheScheduleDialog', async () => {
    const { el, h, http } = await openOrder([...ALL]);
    expect(text(el.querySelector('h1'))).toContain('WO-000452');
    const a = controls(el, /^Schedule to/)[0];
    expect(a, 'a "Schedule to..." action').toBeTruthy();
    expect(isOff(a)).toBe(false);
    a.click();
    await settle(h);
    await pump(http, { ...COMMON, '/api/v1/work-orders/w4': WO(), [PREVIEW_URL()]: PREVIEW(), [HISTORY_URL()]: HISTORY }, 6);
    await settle(h);
    expect(dialogOpened('w4'), 'the pln-schedule dialog (or its route) opens').toBe(true);
  });

  it('PLN02_WO_GivenNoSchedulingMove_WhenOpened_ThenScheduleToIsAbsentOrDisabled', async () => {
    const { el } = await openOrder(['work_orders.view', 'work_orders.edit', 'scheduling.view']);
    const a = controls(el, /^Schedule to/)[0];
    if (a) expect(isOff(a), 'disabled without scheduling.move').toBe(true);
  });

  it('PLN02_WO_GivenScheduleTo_WhenAdded_ThenExistingNamesStayAndNoNewButtonStartsWithStartCloseApproveCompleteOrCancel', async () => {
    const without = await openOrder(['work_orders.view', 'work_orders.edit', 'scheduling.view']);
    const before = [...without.el.querySelectorAll('button, a')].map((b) => nameOf(b)).filter(Boolean);
    TestBed.resetTestingModule();
    const withMove = await openOrder([...ALL]);
    const after = [...withMove.el.querySelectorAll('button, a')].map((b) => nameOf(b)).filter(Boolean);
    expect(after, 'the Run 3 Schedule transition keeps its name').toContain('Schedule');
    for (const n of before) expect(after, `existing name "${n}" kept`).toContain(n);
    for (const n of after.filter((x) => !before.includes(x))) expect(n, 'an added control').not.toMatch(/^(Start|Close|Approve|Complete|Cancel)/);
  });
});

// ================================================================================================ scr-pln-availability

const AV_URL = '/api/v1/scheduling/availability';
const PATTERN = {
  monday: [{ start: '07:00', end: '11:00' }, { start: '11:30', end: '15:30' }], tuesday: [{ start: '07:00', end: '15:30' }], wednesday: [{ start: '07:00', end: '15:30' }],
  thursday: [{ start: '07:00', end: '15:30' }], friday: [{ start: '07:00', end: '11:30' }], saturday: [], sunday: [],
};
const AV = (o: Record<string, unknown> = {}) => ({
  id: 'av1', userId: 'u-tess', userName: 'Tess Technician', kind: 'working_hours', siteId: 's1', effectiveFrom: '2026-11-01', effectiveTo: null, weeklyPattern: PATTERN,
  leaveType: null, leaveTypeLabel: null, startsLocal: null, endsLocal: null, reasonText: null, state: 'active', rowVersion: 1, ...o,
});
const LEAVE = AV({ id: 'av2', kind: 'leave', weeklyPattern: null, effectiveFrom: '2026-11-11', effectiveTo: '2026-11-11', leaveType: 'vacation', leaveTypeLabel: 'Vacation',
  startsLocal: '2026-11-11T00:00:00', endsLocal: '2026-11-11T23:59:00', reasonText: 'Family event', rowVersion: 2 });
const avTable = { [AV_URL]: { items: [AV(), LEAVE] } };

async function openAvailability(http: HttpTestingController): Promise<{ el: HTMLElement; h: RouterTestingHarness }> {
  const o = await open(http, '/scheduling/availability', avTable);
  const p = selectField(o.el, /^Person/);
  if (p && p.value !== 'u-tess') {
    chooseValue(o.el, /^Person/, 'u-tess', /Tess Technician/);
    await settle(o.h);
    await pump(http, { ...COMMON, ...avTable }, 4);
    await settle(o.h);
  }
  return o;
}

const FORM_HOURS = ['pln-hours', 'pln-availability-hours'];
const FORM_LEAVE = ['pln-leave', 'pln-availability-leave'];

describe('scr-pln-availability (PLN-03)', () => {
  it('PLN03_AV_GivenAPerson_WhenOpened_ThenTheWorkingHoursTemplateShowsEachWeekdayWithItsPeriods', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await openAvailability(http);
    expect(text(el.querySelector('h1'))).toMatch(/Availability/);
    const req = seen.find((r) => path(r.request) === AV_URL);
    expect(req, 'GET /scheduling/availability').toBeTruthy();
    for (const day of ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday']) expect(text(el), day).toContain(day);
    const hours = maybeForm(...FORM_HOURS) ?? el;
    const mon = rowOf(hours, 'Monday') ?? cardWith(hours, ['Monday']);
    const monText = `${text(mon)} ${[...(mon?.querySelectorAll('input') ?? [])].map((i) => (i as HTMLInputElement).value).join(' ')}`;
    for (const t of ['07:00', '11:00', '11:30', '15:30']) expect(monText, `Monday period time ${t}`).toContain(t);
  });

  it('PLN03_AV_GivenLeave_WhenShown_ThenTheEntryShowsItsDateAndType', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await openAvailability(http);
    const r = rowOf(el, 'Vacation') ?? cardWith(el, [/Vacation/i, date('2026-11-11')]);
    expect(r, 'the leave row').toBeTruthy();
    expect(text(r)).toMatch(date('2026-11-11'));
  });

  it('PLN03_AV_GivenAddLeave_WhenSaved_ThenItPostsKindLeaveWithPersonTypeAndDates', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await openAvailability(http);
    const f = form(...FORM_LEAVE);
    if (selectField(f, /^Person/)) chooseValue(f, /^Person/, 'u-tess', /Tess Technician/);
    fill(f, /^(From|Start)/, '2026-11-18');
    fill(f, /^(To|End)/, '2026-11-19');
    chooseValue(f, /^(Type|Leave type)/, 'training', /Training/);
    await settle(h);
    submitOf(f, /^(Save leave|Add leave|Save)$/).click();
    await settle(h);
    const posts = pending(http, AV_URL);
    expect(posts.length, 'one POST /scheduling/availability').toBe(1);
    const b = posts[0].request.body as Record<string, unknown>;
    expect(b['kind']).toBe('leave');
    expect(b['userId']).toBe('u-tess');
    expect(b['leaveType']).toBe('training');
    expect(String(b['startsLocal'] ?? b['effectiveFrom'])).toMatch(/^2026-11-18/);
    expect(String(b['endsLocal'] ?? b['effectiveTo'])).toMatch(/^2026-11-19/);
    expect(el).toBeTruthy();
  });

  it('PLN03_AV_GivenLeaveToBeforeFrom_WhenSaved_ThenRefusedAtTheFieldAndNothingPosted', async () => {
    const http = bed();
    signInAs(ALL);
    const { h } = await openAvailability(http);
    const f = form(...FORM_LEAVE);
    if (selectField(f, /^Person/)) chooseValue(f, /^Person/, 'u-tess', /Tess Technician/);
    fill(f, /^(From|Start)/, '2026-11-13');
    fill(f, /^(To|End)/, '2026-11-10');
    await settle(h);
    submitOf(f, /^(Save leave|Add leave|Save)$/).click();
    await settle(h);
    expect(pending(http, AV_URL).length, 'nothing posted').toBe(0);
    expect(errorsText(f)).toMatch(/on or after|before|after/i);
  });

  it('PLN03_AV_GivenRemove_WhenConfirmedWithoutThenWithAReason_ThenOnlyTheReasonedRemovePosts', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await openAvailability(http);
    const r = rowOf(el, 'Vacation') ?? cardWith(el, [/Vacation/i]);
    const rm = buttons(r!, /^Remove/)[0];
    expect(rm, 'Remove on the leave row').toBeTruthy();
    rm.click();
    await settle(h);
    const rf = ([...document.querySelectorAll('form')] as HTMLFormElement[]).find((x) => ![...FORM_HOURS, ...FORM_LEAVE].includes(x.dataset['wwForm'] ?? '') && field(x, /^Reason/));
    expect(rf, 'a remove form with a Reason').toBeTruthy();
    const url = `${AV_URL}/av2/remove`;
    submitOf(rf!, /^(Remove|Remove entry|Remove leave|Confirm)$/).click();
    await settle(h);
    expect(pending(http, url).length, 'no remove without a reason').toBe(0);
    fill(rf!, /^Reason/, 'Entered by mistake');
    await settle(h);
    submitOf(rf!, /^(Remove|Remove entry|Remove leave|Confirm)$/).click();
    await settle(h);
    const posts = pending(http, url);
    expect(posts.length).toBe(1);
    expect((posts[0].request.body as { reason: string }).reason).toBe('Entered by mistake');
  });

  it('PLN03_AV_GivenOverlappingHours_WhenTheServerRefuses_ThenTheOverlapErrorIsShown', async () => {
    const http = bed();
    signInAs(ALL);
    const { h } = await openAvailability(http);
    const f = form(...FORM_HOURS);
    const eff = field(f, /^Effective from/);
    if (eff) set(eff, '2026-11-15');
    const mon = (rowOf(f, 'Monday') ?? cardWith(f, ['Monday'])) as HTMLElement | undefined;
    const times = [...(mon?.querySelectorAll('input[type="time"], input') ?? [])] as HTMLInputElement[];
    if (times.length >= 2) {
      set(times[0], '06:00');
      set(times[1], '14:30');
    }
    await settle(h);
    submitOf(f, /^(Save hours|Save)$/).click();
    await settle(h);
    let post: TestRequest | undefined;
    for (let i = 0; i < 60 && !post; i++) {
      post = http.match((r) => (path(r) === AV_URL && r.method === 'POST') || (path(r) === `${AV_URL}/av1` && r.method === 'PUT'))[0];
      if (!post) await tick(i < 10 ? 0 : 25);
    }
    expect(post, 'POST /scheduling/availability (or PUT /availability/av1)').toBeTruthy();
    if (!post) return;
    const b = post.request.body as Record<string, unknown>;
    if (post.request.method === 'POST') expect(b['kind']).toBe('working_hours');
    expect(JSON.stringify(b['weeklyPattern'] ?? b), 'the pattern carries the edited Monday period').toContain('06:00');
    post.flush({ title: 'Validation failed', status: 422, code: 'availability_overlap', detail: 'Working hours overlap an existing template from 2026-11-01.',
      errors: { effectiveFrom: ['Working hours overlap an existing template from 2026-11-01.'] } }, { status: 422, statusText: 'Unprocessable Entity' });
    await settle(h);
    expect(errorsText(scopeOf(f)) + ' ' + errorsText(document), 'the overlap message').toMatch(/overlap/i);
  });

  it('PLN03_AV_GivenNoSchedulingAvailability_WhenOpened_ThenNoEnabledSaveOrRemove', async () => {
    const http = bed();
    signInAs(VIEW_ONLY);
    const { el } = await open(http, '/scheduling/availability', avTable);
    for (const b of buttons(el, /^(Save hours|Save leave|Add leave|Remove)/)) expect(isOff(b), `${nameOf(b)} disabled`).toBe(true);
    expect(pending(http, AV_URL).length).toBe(0);
  });
});

// ================================================================================================ scr-pln-freeze

const FREEZE_URL = '/api/v1/scheduling/freeze';
const CSV_URL = '/api/v1/scheduling/freeze/breakins.csv';
const WEEKROW = (o: Record<string, unknown> = {}) => ({ weekStart: '2026-11-16', state: 'open', frozenByKind: null, frozenByName: null, frozenAt: null, snapshotCount: 0,
  breakInCount: 0, thawedAt: null, rowVersion: 1, ...o });
function FREEZE(o: Record<string, unknown> = {}) {
  return {
    siteId: 's1', siteTzId: 'America/Chicago',
    rule: { freezeWeekday: 'thursday', freezeLocalTime: '15:00', leadWeeks: 1, weekStartDay: 'monday' },
    nextFreezeAt: '2026-11-12T21:00:00Z', nextFreezeLocal: '2026-11-12T15:00:00',
    weeks: [
      WEEKROW({ weekStart: '2026-11-02', state: 'elapsed', frozenByKind: 'system', frozenByName: 'System', frozenAt: '2026-10-29T20:00:00Z', snapshotCount: 9 }),
      WEEKROW({ weekStart: '2026-11-09', state: 'frozen', frozenByKind: 'human', frozenByName: 'Sam Supervisor', frozenAt: '2026-11-04T21:00:00Z', snapshotCount: 14, breakInCount: 1, rowVersion: 3 }),
      WEEKROW(),
    ],
    breakIns: [{ workOrderId: 'w8', workOrderNumber: 'WO-000458', title: 'Pump bearing failure, line 2', weekStart: '2026-11-09', at: '2026-11-05T15:20:00Z',
      reasonText: 'Production stopped; customer order at risk.', actorId: 'u-priya', actorName: 'Priya Nair', actorKind: 'user' }],
    ...o,
  };
}
const freezeTable = (v: object = FREEZE()) => ({ [FREEZE_URL]: v });

describe('scr-pln-freeze (PLN-04)', () => {
  it('PLN04_FREEZE_GivenARule_WhenOpened_ThenTheRuleAndTheNextFreezeMomentWithTheZone', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/freeze', freezeTable());
    const req = seen.find((r) => path(r.request) === FREEZE_URL);
    expect(req, 'GET /scheduling/freeze').toBeTruthy();
    expect(param(req!, 'siteId')).toBe('s1');
    const t = text(el);
    expect(t, 'the rule weekday').toMatch(/Thursday/);
    expect(t, 'the rule time').toContain('15:00');
    expect(t, 'the next freeze date').toMatch(date('2026-11-12'));
    expect(t, 'the zone').toMatch(ZONE);
  });

  it('PLN04_FREEZE_GivenWeeks_WhenShown_ThenStateWordsSnapshotCountAndFrozenAlwaysWithTheLockIcon', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/freeze', freezeTable());
    const elapsed = rowOf(el, '2026-11-02') ?? cardWith(el, [date('2026-11-02'), /Elapsed/]);
    const frozen = rowOf(el, '2026-11-09') ?? cardWith(el, [date('2026-11-09'), /Frozen/]);
    const openRow = rowOf(el, '2026-11-16') ?? cardWith(el, [date('2026-11-16'), /Open/]);
    expect(text(elapsed)).toMatch(/\bElapsed\b/);
    expect(text(openRow)).toMatch(/\bOpen\b/);
    expect(text(frozen)).toMatch(/\bFrozen\b/);
    expect(text(frozen), 'the snapshot count').toMatch(/\b14\b/);
    for (const w of [...el.querySelectorAll('*')].filter((e) => text(e) === 'Frozen')) {
      const host = w.parentElement ?? w;
      expect(hasIcon(w) || hasIcon(host), 'the word Frozen carries the lock icon').toBe(true);
    }
    const lockWords = [...el.querySelectorAll('svg')].filter((s) => /lock/.test(s.outerHTML)).map((s) => text(s.parentElement));
    for (const t of lockWords) expect(t, 'a lock icon is never shown without the word Frozen').toMatch(/Frozen|scheduling\.freeze/);
  });

  it('PLN04_FREEZE_GivenBreakIns_WhenShown_ThenEachRowHasTheOrderReasonAndActor', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/freeze', freezeTable());
    const r = rowOf(el, 'WO-000458');
    expect(r, 'the break-in row').toBeTruthy();
    expect(text(r)).toContain('Production stopped; customer order at risk.');
    expect(text(r)).toContain('Priya Nair');
  });

  it('PLN04_FREEZE_GivenSchedulingFreeze_WhenFreezeNowOnTheOpenWeek_ThenItPostsTheFreezeRoute', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/freeze', freezeTable());
    const row = rowOf(el, '2026-11-16') ?? el;
    const b = buttons(row, /^(Freeze now|Freeze week)$/)[0] ?? buttons(el, /^(Freeze now|Freeze week)$/)[0];
    expect(b, 'Freeze now').toBeTruthy();
    expect(isOff(b)).toBe(false);
    b.click();
    await settle(h);
    const confirm = buttons(document, /^(Freeze now|Freeze week|Freeze|Confirm)$/).filter((x) => x !== b).pop();
    if (!pending(http, `${FREEZE_URL}/s1/2026-11-16/freeze`).length && confirm) {
      confirm.click();
      await settle(h);
    }
    expect(pending(http, `${FREEZE_URL}/s1/2026-11-16/freeze`).length, 'POST /scheduling/freeze/s1/2026-11-16/freeze').toBe(1);
  });

  it('PLN04_FREEZE_GivenThaw_WhenSubmittedWithoutThenWithAReason_ThenOnlyTheReasonedThawPosts', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/freeze', freezeTable());
    const row = rowOf(el, '2026-11-09') ?? el;
    const b = buttons(row, /^Thaw( week)?$/)[0];
    expect(b, 'Thaw on the frozen week').toBeTruthy();
    b.click();
    await settle(h);
    const f = form('pln-thaw');
    const url = `${FREEZE_URL}/s1/2026-11-09/thaw`;
    submitOf(f, /^(Thaw|Thaw week)$/).click();
    await settle(h);
    expect(pending(http, url).length, 'no thaw without a reason').toBe(0);
    expect(errorsText(f) + ' ' + errorsText(scopeOf(f))).toMatch(/reason/i);
    fill(f, /^Reason/, 'Shutdown moved a week');
    await settle(h);
    submitOf(f, /^(Thaw|Thaw week)$/).click();
    await settle(h);
    const posts = pending(http, url);
    expect(posts.length).toBe(1);
    expect((posts[0].request.body as { reason: string }).reason).toBe('Shutdown moved a week');
  });

  it('PLN04_AC5_GivenNoSchedulingFreeze_WhenOpened_ThenFreezeNowAndThawAreAbsentOrDisabled', async () => {
    const http = bed();
    signInAs(ALL.filter((p) => p !== 'scheduling.freeze'));
    const { el } = await open(http, '/scheduling/freeze', freezeTable());
    expect(text(el), 'the screen still reads').toContain('WO-000458');
    for (const b of buttons(el, /^(Freeze now|Freeze week|Thaw|Thaw week)$/)) expect(isOff(b), `${nameOf(b)} disabled without scheduling.freeze`).toBe(true);
  });

  it('PLN04_AC5_GivenNoRuleForTheSite_WhenOpened_ThenTheScreenSaysSo', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/freeze', freezeTable(FREEZE({ rule: null, nextFreezeAt: null, nextFreezeLocal: null, weeks: [], breakIns: [] })));
    expect(text(el)).toContain('No freeze rule is set for this site');
    expect(wordEl(el, /^Frozen$/), 'no Frozen flag without a rule').toBeFalsy();
  });

  it('PLN04_FREEZE_GivenSchedulingExport_WhenBreakInsCsv_ThenItCallsTheCsvRoute', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/freeze', freezeTable());
    const ex = controls(el, /^(Export break-ins( CSV)?|Download CSV|Export CSV|Break-ins CSV)$/)[0];
    expect(ex, 'the break-ins CSV control').toBeTruthy();
    expect(isOff(ex)).toBe(false);
    const href = ex.getAttribute('href') ?? '';
    if (!href.includes('/scheduling/freeze/breakins.csv')) {
      ex.click();
      await settle(h);
      const req = await request(http, CSV_URL, 'GET', h);
      expect(param(req, 'siteId')).toBe('s1');
    }
  });
});
