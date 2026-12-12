import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Component } from '@angular/core';
import { Session } from '../../core/session';
import { PmList } from './pm-list';
import { PmDetail } from './pm-detail';
import { PmLookahead } from './pm-lookahead';
import { PmCompliance } from './pm-compliance';

/**
 * Run 4 R3b frontend (QA, red first; PmLookahead and PmCompliance do not exist yet, so an import error is the expected red).
 * Contract: brief qa_r3b "Component contract": features/scheduling/pm-lookahead.ts PmLookahead (/scheduling/pm/lookahead), pm-compliance.ts
 * PmCompliance (/scheduling/pm/compliance), PmDetail gains a "Cycles" tab and per-instance "Generate now" / "Skip this cycle" (dialog
 * data-ww-form="pm-skip"), PmList shows "PM generation has not run since <time>" when worker-status.stale is true.
 * API (all /api/v1, camelCase; PmGenerationContracts.cs; brief qa_r3 "Route contract"): POST /scheduling/pm/instances/{id}/generate ->
 * GenerateNowResult; POST .../instances/{id}/skip (SkipPmCycle { reason }); POST .../instances/{id}/skip/decide (DecidePmSkip { approve,
 * reason }); GET /scheduling/pm/lookahead?days=30|60|90 -> { items: PmLookaheadItem[] }; GET /scheduling/pm/cycles?pmScheduleId=&from=&to=&outcome=
 * -> { items: PmCycleFact[] }; GET/POST /scheduling/pm/kpi-definitions; GET /scheduling/pm/worker-status -> PmWorkerStatus.
 * Mockups (the only UI source): scr-pm-lookahead, scr-pm-compliance, scr-pm-detail (tab "Cycles"), scr-pm-list. Spec: PM 7.3, 7.5, 7.13, 10.
 * ACs: PMS-10 AC3 (generate now once), AC6 (look-ahead: 90 days, regulated target and latest allowed); PMS-11 AC1 (lateness shown), AC4
 * (definition versions stay with each row); PMS-12 AC4 (skip needs reason and permission), AC5 (regulated skip is a request approved by
 * another scheduling.approve holder); PLN-14 AC1-AC4 on the compliance screen (AC5 isolation is server-side, backend R3IsolationTests).
 * Mockup-vs-contract differences resolved here (one line each):
 * - routes: mockups /scheduling/lookahead and /scheduling/compliance; spec and brief /scheduling/pm/lookahead and /scheduling/pm/compliance.
 * - look-ahead columns: mockup Week of / PM schedule / Asset or group / Est. hours / Status; contract Due (zone) / Latest allowed / Asset / PM /
 *   Trigger / Forecast: the contract columns are asserted (the mockup draws Latest allowed nowhere; spec 7.3 requires it).
 * - look-ahead Parts forecast tab (mockup) is PMS-17, Run 4 R4: not asserted.
 * - compliance Result filter: mockup Met / Late / Missed / Skipped; contract outcome (open, completed, skipped, cancelled, consolidated,
 *   suppressed, missed): the "Missed" choice is asserted (both have it) by its query value outcome=missed.
 * - compliance range: mockup "Range" select (Last 12 months, Last quarter, Custom); contract from/to: either drives ?from=.
 * - compliance words: the mockup's "Met" tile is not asserted; spec 2 rule 9: never "compliant", the definition reads "Completed by due date".
 * - KPI definition panel and "New definition version" (dialog pm-kpi-definition) are the contract's (no mockup): asserted by words only.
 * - detail Cycles tab: mockup rows Cycle / Due / Work order / Outcome; contract adds finding, late days and skip state: all asserted as text.
 * - worker banner: no mockup state; the contract's sentence "PM generation has not run since" is asserted.
 * QA assumptions (one line each):
 * - "disabled with a reason" = disabled (or aria-disabled) and aria-describedby names an element with text (UX1 rule 9.4).
 * - an action is a button or a link; Generate now / Skip this cycle sit in the instance's row (Instances tab) or on the page for one instance.
 * - the second Generate now either posts again (the server answers existing: true with the same order) or the row already links the order;
 *   in both cases exactly one order is shown.
 * - the skip reason is a select ("PM skip reason" list) or a text; the dialog's submit is "Skip this cycle", "Skip", "Request skip" or
 *   "Send request".
 * - the requester's own pending skip: PmCycleFact has no requester field (contract gap): the fixture adds skipRequestedBy; the screen may
 *   disable Approve skip with a reason or show the server's 403 pm_separation_of_duties after the press (the stated backstop).
 * - a zone label is the IANA id or its abbreviation (America/Chicago, CST, CT); a date is ISO or "d Mon yyyy".
 */

const SITE = { id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const ALL = ['scheduling.view', 'scheduling.create', 'scheduling.edit', 'scheduling.approve', 'scheduling.suspend', 'scheduling.administer', 'scheduling.generate'];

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

/** A query parameter of a request (HttpParams or the url). */
function param(req: TestRequest, key: string): string | null {
  return req.request.params.get(key) ?? new URLSearchParams(req.request.urlWithParams.split('?')[1] ?? '').get(key);
}

/** The first pending request to url (method); waits up to about 2 s of real time. */
async function request(http: HttpTestingController, url: string, method = 'GET', h?: { detectChanges(): void }): Promise<TestRequest> {
  for (let i = 0; i < 100; i++) {
    const found = http.match((r) => path(r) === url && r.method === method);
    if (found.length) return found[found.length - 1];
    await tick(i < 20 ? 0 : 25);
    h?.detectChanges();
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function pump(http: HttpTestingController, table: Record<string, unknown>, rounds = 8): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) r.flush(table[path(r.request)] as object);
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
const buttons = (root: ParentNode, name: RegExp) => [...root.querySelectorAll('button')].filter((b) => name.test(text(b))) as HTMLButtonElement[];
const controls = (root: ParentNode, name: RegExp) => [...root.querySelectorAll('button, a')].filter((b) => name.test(text(b))) as HTMLElement[];
const isOff = (c: HTMLElement) => (c as HTMLButtonElement).disabled === true || c.getAttribute('aria-disabled') === 'true';

function field(root: ParentNode, label: RegExp): HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement | null {
  for (const l of [...root.querySelectorAll('label')]) {
    if (!label.test(text(l))) continue;
    const id = l.getAttribute('for');
    const c = id ? (root.querySelector(`[id="${id}"]`) ?? l.ownerDocument.getElementById(id)) : l.querySelector('input, select, textarea');
    if (c) return c as HTMLInputElement;
  }
  return null;
}

function set(c: HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement, value: string): void {
  c.value = value;
  c.dispatchEvent(new Event('input', { bubbles: true }));
  c.dispatchEvent(new Event('change', { bubbles: true }));
}

/** Chooses an option of a select by value or text; or clicks the radio labelled by the option pattern. */
function choose(root: ParentNode, label: RegExp, option: RegExp): void {
  const s = field(root, label) as HTMLSelectElement | null;
  if (s && s.tagName === 'SELECT') {
    const o = [...s.options].find((x) => option.test(x.value) || option.test(text(x)));
    if (!o) throw new Error(`no option ${option} in ${label}`);
    s.value = o.value;
    s.dispatchEvent(new Event('change', { bubbles: true }));
    return;
  }
  const r = field(root, option) as HTMLInputElement | null;
  if (!r) throw new Error(`no select ${label} and no radio ${option}`);
  r.click();
}

function describedText(c: HTMLElement, root: ParentNode): string {
  const ids = (c.getAttribute('aria-describedby') ?? '').split(/\s+/).filter(Boolean);
  return ids.map((id) => text(root.querySelector(`[id="${id}"]`) ?? c.ownerDocument.getElementById(id))).join(' ');
}

function disabledWithReason(root: ParentNode, c: HTMLElement | undefined | null, what: string): string {
  expect(c, `${what} is shown`).toBeTruthy();
  expect(isOff(c!), `${what} is disabled`).toBe(true);
  const why = describedText(c!, root);
  expect(why.length, `${what} names its reason`).toBeGreaterThan(0);
  return why;
}

function enabled(c: HTMLElement | undefined | null, what: string): void {
  expect(c, `${what} is shown`).toBeTruthy();
  expect(isOff(c!), `${what} is enabled`).toBe(false);
}

function maybeForm(root: ParentNode, key: string): HTMLFormElement | null {
  return (root.querySelector(`form[data-ww-form="${key}"]`) ?? document.querySelector(`form[data-ww-form="${key}"]`)) as HTMLFormElement | null;
}

function form(root: ParentNode, key: string): HTMLFormElement {
  const f = maybeForm(root, key);
  if (!f) throw new Error(`no form ${key}`);
  return f;
}

/** The dialog's button: in the form, else in its dialog container, else the form's submit button. */
const submitOf = (f: HTMLFormElement, name: RegExp) =>
  (buttons(f, name).pop() ?? buttons(f.closest('[role="dialog"], dialog, .cdk-overlay-pane') ?? f, name).pop()
    ?? (f.querySelector('button[type="submit"]') as HTMLButtonElement));

const CHICAGO = /America\/Chicago|\bC[SD]?T\b/;
const date = (iso: string) => {
  const [y, m, d] = iso.split('-').map(Number);
  const mon = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'][m - 1];
  return new RegExp(`${iso}|\\b${d} ${mon} ${y}\\b`);
};
const refused = (status: number, code: string, detail: string) =>
  ({ type: `urn:wrenchwell:problem:${code.replace(/_/g, '-')}`, title: 'Request refused', status, detail, code });
const forbidden = { status: 403, statusText: 'Forbidden' };

/** The smallest row, list item or card holding the text. */
const rowOf = (root: ParentNode, needle: string) =>
  ([...root.querySelectorAll('tbody tr, li, .ww-card')].filter((r) => text(r).includes(needle)).sort((a, b) => text(a).length - text(b).length)[0] as HTMLElement | undefined);

function inAnyOrder(heads: string[], want: RegExp[]): number[] {
  const idx = want.map((w) => heads.findIndex((t) => w.test(t)));
  for (let i = 0; i < want.length; i++) expect(idx[i], `column ${want[i]} in ${heads.join(' | ')}`).toBeGreaterThanOrEqual(0);
  return idx;
}

/** The links to one work order (staff or technician route). */
const orderLinks = (root: ParentNode, id: string) =>
  [...root.querySelectorAll('a[href]')].filter((a) => new RegExp(`/(work-orders|work)/${id}$`).test(a.getAttribute('href') ?? '')) as HTMLAnchorElement[];

// ------------------------------------------------------------------------------------------------ fixtures (synthetic)

const PM_URL = '/api/v1/scheduling/pm';
const LA_URL = `${PM_URL}/lookahead`;
const CY_URL = `${PM_URL}/cycles`;
const KPI_URL = `${PM_URL}/kpi-definitions`;
const WS_URL = `${PM_URL}/worker-status`;

const LA = (o: Record<string, unknown> = {}) => ({
  pmScheduleId: 'pm1', pmNumber: 'PM-000012', pmName: 'Quarterly lube, transfer pumps', instanceId: 'i1', assetId: 'a1', assetLabel: 'AST-000142 Transfer pump 2',
  siteId: 's1', siteTzId: 'America/Chicago', due: '2026-11-16', latestAllowed: null, triggerKind: 'calendar', regulated: false, forecast: false, alreadyGenerated: false, ...o,
});
const LOOKAHEAD = {
  items: [
    LA(),
    LA({ pmScheduleId: 'pm3', pmNumber: 'PM-000023', pmName: 'Compressor 500 h service', instanceId: 'i3', assetId: 'a3', assetLabel: 'AST-000220 Compressor C-2', due: '2026-11-23', triggerKind: 'meter', forecast: true }),
    LA({ pmScheduleId: 'pm2', pmNumber: 'PM-000019', pmName: 'Annual pressure vessel inspection', instanceId: 'i9', assetId: 'a9', assetLabel: 'AST-000310 Boiler B-1', due: '2026-12-02', latestAllowed: '2027-01-01', regulated: true }),
  ],
};

const FACT = (o: Record<string, unknown> = {}) => ({
  id: 'c1', pmScheduleId: 'pm1', pmNumber: 'PM-000012', pmName: 'Quarterly lube, transfer pumps', instanceId: 'i1', assetId: 'a1', assetLabel: 'AST-000142 Transfer pump 2',
  siteId: 's1', siteTzId: 'America/Chicago', cycleKey: '2026-11-12', triggerKind: 'calendar', dueLocalDate: '2026-11-12', hardMaxLocalDate: null,
  generatedAt: '2026-10-29T14:00:00Z', generatedLocalDate: '2026-10-29', workOrderId: 'w31', workOrderNumber: 'WO-2026-000431', completedLocalDate: '2026-11-10',
  outcome: 'completed', regulated: false, onTime: true, lateDays: 0, graceDaysApplied: 3, findingLevel: 'nothing', kpiDefinitionVersion: 1, plannedFlag: true,
  breakInFlag: false, source: 'pm', skipState: null, ...o,
});
const FACTS = {
  items: [
    FACT(),
    FACT({ id: 'c2', pmScheduleId: 'pm3', pmNumber: 'PM-000023', pmName: 'Compressor 500 h service', instanceId: 'i3', assetId: 'a3', assetLabel: 'AST-000220 Compressor C-2',
      cycleKey: '2026-10-28', dueLocalDate: '2026-10-28', workOrderId: 'w02', workOrderNumber: 'WO-2026-000402', completedLocalDate: '2026-11-03', onTime: false, lateDays: 6,
      findingLevel: 'minor', kpiDefinitionVersion: 2 }),
    FACT({ id: 'c3', pmScheduleId: 'pm2', pmNumber: 'PM-000019', pmName: 'Annual pressure vessel inspection', instanceId: 'i12', assetId: 'a12', assetLabel: 'AST-000312 Receiver tank T-1',
      cycleKey: '2026-06-10', dueLocalDate: '2026-06-10', hardMaxLocalDate: '2026-06-10', workOrderId: null, workOrderNumber: null, completedLocalDate: null, outcome: 'missed',
      regulated: true, onTime: false, lateDays: null, findingLevel: null, kpiDefinitionVersion: 1, graceDaysApplied: 0 }),
    FACT({ id: 'c4', pmScheduleId: 'pm2', pmNumber: 'PM-000019', pmName: 'Annual pressure vessel inspection', instanceId: 'i9', assetId: 'a9', assetLabel: 'AST-000310 Boiler B-1',
      cycleKey: '2026-03-01', dueLocalDate: '2026-03-01', workOrderId: null, workOrderNumber: null, completedLocalDate: null, outcome: 'skipped', regulated: true, onTime: false,
      lateDays: null, findingLevel: null, kpiDefinitionVersion: 1, skipState: 'approved' }),
    FACT({ id: 'c5', pmScheduleId: 'pm1', pmNumber: 'PM-000012', cycleKey: '2026-08-12', dueLocalDate: '2026-08-12', workOrderId: 'w20', workOrderNumber: 'WO-2026-000200',
      completedLocalDate: null, outcome: 'cancelled', onTime: false, lateDays: null, findingLevel: null, kpiDefinitionVersion: 1 }),
  ],
};
const FORMULA_V1 = 'Completed by due date: cycles completed on or before the due date plus grace, divided by cycles due in the period (skipped with a reason and suspended excluded).';
const FORMULA_V2 = 'Completed by due date: as version 1, grace 2 days for non-regulated cycles.';
const KPI = (version: number, o: Record<string, unknown> = {}) => ({
  version, graceDaysRegulated: 0, graceDaysNonRegulated: version === 1 ? 3 : 2, countCancelled: 'not_completed', countSkipped: 'excluded', countSuspended: 'excluded',
  countConsolidated: 'completed_if_survivor_on_time', effectiveFrom: version === 1 ? '2026-01-01' : '2026-10-01', formulaText: version === 1 ? FORMULA_V1 : FORMULA_V2,
  createdBy: 'u-sam', createdAt: version === 1 ? '2026-01-01T12:00:00Z' : '2026-10-01T12:00:00Z', ...o,
});
const KPIS = { items: [KPI(1), KPI(2)] };

const TARGET = (o: Record<string, unknown> = {}) => ({
  id: 'tg1', targetType: 'asset', assetId: 'a1', assetLabel: 'AST-000142 Transfer pump 2', assetClassId: null, assetClassName: null, locationId: null, locationName: null,
  siteId: 's1', siteName: 'Northgate Plant', ...o,
});
const CAL = (o: Record<string, unknown> = {}) => ({
  intervalN: 1, intervalUnit: 'months', mode: 'fixed', anchorDate: '2026-11-16', anchorDayOfMonth: 16, weekdays: null, nthWeekday: null, nthWeekdayDay: null,
  windowMinDays: null, windowMaxDays: null, ...o,
});
const INSTANCE = (o: Record<string, unknown> = {}) => ({
  id: 'i1', assetId: 'a1', assetLabel: 'AST-000142 Transfer pump 2', siteId: 's1', siteTzId: 'America/Chicago', state: 'due_soon', nextDueLocalDate: '2026-11-16',
  hardMaxDueLocalDate: null, effectiveDueLocalDate: '2026-11-16', lastCompletionLocalDate: '2026-10-16', cycleCounter: 3, openOrderCount: 0, ...o,
});
const VERSION = (n: number) => ({
  id: `v${n}`, version: n, effectiveDate: '2026-03-01', proposedBy: 'u-pat', proposedByName: 'Pat Planner', approvedBy: 'u-sam', approvedByName: 'Sam Supervisor',
  approvedAt: '2026-03-01T15:00:00Z', reason: 'Initial version', snapshot: {},
});

function PM(o: Record<string, unknown> = {}) {
  return {
    id: 'pm1', number: 'PM-000012', name: 'Quarterly lube, transfer pumps', description: null, state: 'active', kind: 'maintenance', workOrderTypeId: 't-pm',
    priorityId: 'p-routine', checklistTemplateId: 'ck1', checklistTemplateVersion: 3, workOrderTemplateId: null, procedureRevision: 'Rev A', estimatedHours: 1.5,
    assigneeTeamId: null, leadTimeDays: 14, autoApprove: 'follow_type', openOrderPolicy: 'create_new', seasonMonths: null, activeFrom: null, activeTo: null, regulated: false,
    hardMaxValue: null, hardMaxUnit: null, earliestAllowedValue: null, earliestAllowedUnit: null, sourceCitation: null, intervalEffectiveDate: null, hardMaxAction: 'block',
    earlyCompletionRule: 'from_previous_due', modeFloating: false, suspendCause: null, suspendReasonText: null, suspendUntil: null, version: 1, createdBy: 'u-pat',
    rowVersion: 4, targets: [TARGET()], triggers: [{ id: 't1', kind: 'calendar', sequence: 1, calendar: CAL(), params: null, active: true }],
    instances: [INSTANCE()], versions: [VERSION(1)], proposals: [], allowedTransitions: ['edit', 'suspend', 'retire'], ...o,
  };
}

/** A regulated annual PM on two boilers (i10 due 2026-11-20, hard maximum the same day). */
function REG(o: Record<string, unknown> = {}) {
  return PM({
    id: 'pm2', number: 'PM-000019', name: 'Annual pressure vessel inspection', kind: 'inspection_periodic', regulated: true, hardMaxValue: 12, hardMaxUnit: 'months',
    sourceCitation: 'QA synthetic rule 4.2.1 (not a real authority)', intervalEffectiveDate: '2026-03-01', version: 2, rowVersion: 9,
    targets: [TARGET({ id: 'tg9', assetId: 'a9', assetLabel: 'AST-000310 Boiler B-1' })],
    triggers: [{ id: 't9', kind: 'calendar', sequence: 1, calendar: CAL({ intervalN: 12, anchorDate: '2026-03-01', anchorDayOfMonth: 1 }), params: null, active: true }],
    instances: [
      INSTANCE({ id: 'i9', assetId: 'a9', assetLabel: 'AST-000310 Boiler B-1', lastCompletionLocalDate: '2026-03-10', nextDueLocalDate: '2027-03-01', hardMaxDueLocalDate: '2027-03-10', effectiveDueLocalDate: '2027-03-01', state: 'waiting' }),
      INSTANCE({ id: 'i10', assetId: 'a10', assetLabel: 'AST-000311 Boiler B-2', lastCompletionLocalDate: '2025-11-20', nextDueLocalDate: '2026-11-20', hardMaxDueLocalDate: '2026-11-20', effectiveDueLocalDate: '2026-11-20' }),
    ],
    allowedTransitions: ['edit', 'propose', 'suspend', 'retire'], ...o,
  });
}

const PM_CYCLES = {
  items: [
    FACT({ id: 'c1' }),
    FACT({ id: 'c6', cycleKey: '2026-09-16', dueLocalDate: '2026-09-16', workOrderId: 'w06', workOrderNumber: 'WO-2026-000306', completedLocalDate: '2026-09-21', onTime: false,
      lateDays: 2, findingLevel: 'minor' }),
    FACT({ id: 'c7', cycleKey: '2026-08-16', dueLocalDate: '2026-08-16', workOrderId: null, workOrderNumber: null, completedLocalDate: null, outcome: 'skipped', onTime: false,
      lateDays: null, findingLevel: null, skipState: 'applied' }),
  ],
};

const SUMMARY = (o: Record<string, unknown> = {}) => ({
  id: 'pm1', number: 'PM-000012', name: 'Quarterly lube, transfer pumps', state: 'active', kind: 'maintenance', regulated: false, targetCount: 1,
  triggerSummary: 'Every 1 month (fixed)', nextDue: '2026-11-16', latestAllowed: null, nextDueTimeZone: 'America/Chicago', openOrders: 0, ...o,
});
const LIST = { items: [SUMMARY()] };

const LOOKUPS = {
  '/api/v1/work-orders/lookups': { types: [], priorities: [], holdReasons: [], cancelReasons: [], declineReasons: [], sites: [{ id: 's1', name: 'Northgate Plant' }], locations: [] },
  '/api/v1/sites': [{ ...SITE }],
};

@Component({ template: '' })
class Blank {}

function bed(): HttpTestingController {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      { path: 'scheduling/pm', component: PmList },
      { path: 'scheduling/pm/lookahead', component: PmLookahead },
      { path: 'scheduling/pm/compliance', component: PmCompliance },
      { path: 'scheduling/pm/:id', component: PmDetail },
      { path: '**', component: Blank },
    ])],
  });
  return TestBed.inject(HttpTestingController);
}

async function open(http: HttpTestingController, url: string, table: Record<string, unknown>): Promise<{ el: HTMLElement; h: RouterTestingHarness }> {
  const all = { ...LOOKUPS, ...table };
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await pump(http, all);
  await nav;
  await settle(h);
  await pump(http, all, 3);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h };
}

async function openTab(el: HTMLElement, h: { detectChanges(): void }, name: RegExp, http?: HttpTestingController, table?: Record<string, unknown>): Promise<void> {
  const t = [...el.querySelectorAll('[role="tab"], button, a')].find((x) => name.test(text(x))) as HTMLElement | undefined;
  if (t) {
    t.click();
    await settle(h);
  }
  if (http && table) {
    await pump(http, { ...LOOKUPS, ...table }, 4);
    await settle(h);
  }
}

// ================================================================================================ scr-pm-lookahead (PmLookahead, PMS-10)

describe('scr-pm-lookahead (PmLookahead, PMS-10 AC3, AC6)', () => {
  it('PMS10_AC6_GivenUpcomingCycles_WhenOpened_ThenAsksThirtyDaysAndShowsDueWithZoneLatestAllowedAssetPmTriggerAndForecast', async () => {
    const http = bed();
    signInAs(ALL);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/scheduling/pm/lookahead');
    const first = await request(http, LA_URL, 'GET', h);
    expect(param(first, 'days'), 'the default horizon').toBe('30');
    first.flush(LOOKAHEAD);
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    expect(text(el.querySelector('h1'))).toMatch(/look-?ahead/i);
    const heads = [...el.querySelectorAll('thead th')].map((th) => text(th));
    const idx = inAnyOrder(heads, [/^Due/, /^Latest allowed/, /^Asset/, /^PM/, /^Trigger/]);
    const pump1 = rowOf(el, 'AST-000142')!;
    expect(pump1, 'row of the pump').toBeTruthy();
    expect(text(pump1)).toMatch(date('2026-11-16'));
    expect(text(pump1)).toContain('PM-000012');
    expect(text(pump1)).toMatch(/Calendar/i);
    expect(text(el.querySelector(`thead th:nth-child(${idx[0] + 1})`)) + ' ' + text(pump1) + ' ' + text(el.querySelector('caption'))).toMatch(CHICAGO);
    // regulated: target and latest allowed side by side (PMS-10-AC6)
    const boiler = rowOf(el, 'AST-000310')!;
    expect(text(boiler)).toMatch(date('2026-12-02'));
    expect(text(boiler)).toMatch(date('2027-01-01'));
    expect(text(pump1)).not.toMatch(date('2027-01-01'));
    // meter forecast row carries the forecast label
    const comp = rowOf(el, 'AST-000220')!;
    expect(text(comp)).toMatch(/Forecast/i);
    expect(text(pump1)).not.toMatch(/Forecast/i);
  });

  it('PMS10_AC6_GivenTheHorizon_WhenNinetyDaysIsChosen_ThenTheLookAheadIsAskedAgainWithDays90', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/lookahead', { [LA_URL]: LOOKAHEAD });
    const horizon = field(el, /^Horizon/);
    expect(horizon, 'the Horizon control').toBeTruthy();
    if (horizon!.tagName === 'SELECT') {
      const values = [...(horizon as HTMLSelectElement).options].map((o) => `${o.value} ${text(o)}`);
      for (const n of ['30', '60', '90']) expect(values.some((v) => v.includes(n)), `${n} days offered`).toBe(true);
      expect(`${(horizon as HTMLSelectElement).value} ${text((horizon as HTMLSelectElement).selectedOptions[0])}`).toContain('30');
    }
    choose(el, /^Horizon/, /^90/);
    await settle(h);
    const again = await request(http, LA_URL, 'GET', h);
    expect(param(again, 'days')).toBe('90');
    again.flush({ items: [LA({ due: '2027-01-20' })] });
    await settle(h);
    expect(text(el)).toMatch(date('2027-01-20'));
  });

  it('PMS10_AC6_GivenGroupByAsset_WhenChosen_ThenTheCyclesAreGroupedUnderTheAssetInsteadOfTheWeek', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/lookahead', { [LA_URL]: LOOKAHEAD });
    expect(text(el), 'grouped by week by default').toMatch(/Week/i);
    choose(el, /^Group by/, /Asset/i);
    await settle(h);
    await pump(http, { [LA_URL]: LOOKAHEAD }, 3);
    await settle(h);
    const groupHeads = [...el.querySelectorAll('h2, h3, h4, caption, th[scope="rowgroup"], th[colspan], tr.ww-group th, tr.ww-group td, [role="rowheader"]')].map((x) => text(x));
    expect(groupHeads.some((t) => t.includes('AST-000310')), `a group heading names the asset (${groupHeads.join(' | ')})`).toBe(true);
    expect(text(el)).toMatch(date('2026-12-02'));
  });

  it('PMS10_AC3_GivenAGenerateHolder_WhenGenerateNowIsPressedTwice_ThenOneOrderIsShownAndTheSecondPressOpensTheSameOrder', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/lookahead', { [LA_URL]: LOOKAHEAD });
    let row = rowOf(el, 'AST-000142')!;
    const gen = controls(row, /^Generate now$/)[0];
    enabled(gen, 'Generate now');
    gen.click();
    await settle(h);
    const post = await request(http, `${PM_URL}/instances/i1/generate`, 'POST', h);
    post.flush({ cycleId: 'cy1', workOrderId: 'w77', workOrderNumber: 'WO-2026-000777', existing: false, dueLocalDate: '2026-11-16' });
    await settle(h);
    await pump(http, { [LA_URL]: { items: [LA({ alreadyGenerated: true }), ...LOOKAHEAD.items.slice(1)] } }, 3);
    await settle(h);
    expect(text(document.body)).toContain('WO-2026-000777');
    row = rowOf(el, 'AST-000142')!;
    const again = controls(row, /^Generate now$/).filter((c) => !isOff(c))[0];
    if (again) {
      again.click();
      await settle(h);
      const second = http.match((r) => r.method === 'POST' && path(r) === `${PM_URL}/instances/i1/generate`);
      for (const r of second) r.flush({ cycleId: 'cy1', workOrderId: 'w77', workOrderNumber: 'WO-2026-000777', existing: true, dueLocalDate: '2026-11-16' });
      await settle(h);
    }
    const links = orderLinks(document.body, 'w77');
    expect(links.length, 'the one order is linked').toBeGreaterThan(0);
    expect(new Set(links.map((a) => a.getAttribute('href'))).size, 'one order').toBe(1);
    expect(text(document.body)).not.toMatch(/WO-2026-000778/);
  });

  it('PMS10_GivenNoGeneratePermission_WhenOpened_ThenNoEnabledGenerateNowAndNothingIsSent', async () => {
    const http = bed();
    signInAs(['scheduling.view']);
    const { el } = await open(http, '/scheduling/pm/lookahead', { [LA_URL]: LOOKAHEAD });
    expect(rowOf(el, 'AST-000142'), 'the rows are still listed').toBeTruthy();
    for (const c of controls(el, /^Generate now$/)) expect(isOff(c), 'Generate now is not enabled').toBe(true);
    http.expectNone((r) => r.method === 'POST');
  });

  it('PMS10_GivenNoUpcomingCycles_WhenOpened_ThenTheEmptyStateSaysSo', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/pm/lookahead', { [LA_URL]: { items: [] } });
    expect(text(el)).toMatch(/No cycles/i);
    expect(el.querySelectorAll('tbody tr').length).toBe(0);
  });
});

// ================================================================================================ scr-pm-compliance (PmCompliance, PLN-14, PMS-11)

describe('scr-pm-compliance (PmCompliance, PLN-14, PMS-11)', () => {
  const TABLE = { [CY_URL]: FACTS, [KPI_URL]: KPIS, [PM_URL]: LIST };

  it('PLN14_AC1_GivenCycleFacts_WhenOpened_ThenOneReadOnlyRowPerCycleWithDueZoneCompletedOutcomeOnTimeOrLateFindingAndKpiVersion', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/pm/compliance', TABLE);
    const heads = [...el.querySelectorAll('thead th')].map((th) => text(th));
    const idx = inAnyOrder(heads, [/^PM/, /^Asset/, /^Due/, /^Completed/, /^(Outcome|Result)/, /(On time|Variance|Late)/i, /^Finding/, /(KPI|Definition)/i]);
    const ontime = rowOf(el, 'WO-2026-000431')!;
    expect(ontime, 'the on-time row').toBeTruthy();
    expect(text(ontime)).toMatch(date('2026-11-12'));
    expect(text(ontime)).toMatch(date('2026-11-10'));
    expect(text(ontime)).toMatch(/on time/i);
    expect(text(ontime)).toMatch(/Nothing found/i);
    expect(text(el.querySelector(`thead th:nth-child(${idx[2] + 1})`)) + ' ' + text(ontime)).toMatch(CHICAGO);
    const late = rowOf(el, 'WO-2026-000402')!;
    expect(text(late)).toMatch(/6 days late|late[^0-9]*6|6[^0-9]*late/i);
    expect(text(late)).toMatch(/Minor/);
    // read only: no form control and no write button in a fact row
    expect(ontime.querySelector('input, select, textarea')).toBeNull();
    expect(buttons(ontime, /^(Edit|Delete|Save|Remove)/).length).toBe(0);
    http.expectNone((r) => r.method !== 'GET');
  });

  it('PMS11_AC4_GivenTwoDefinitionVersions_WhenListed_ThenEachRowKeepsTheVersionItWasTakenUnder', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/pm/compliance', TABLE);
    const heads = [...el.querySelectorAll('thead th')].map((th) => text(th));
    const k = heads.findIndex((t) => /(KPI|Definition)/i.test(t));
    expect(k, 'a KPI version column').toBeGreaterThanOrEqual(0);
    const cell = (needle: string) => text(rowOf(el, needle)!.querySelectorAll('td, th')[k]);
    expect(cell('WO-2026-000431')).toMatch(/^(v|Version )?1$/);
    expect(cell('WO-2026-000402')).toMatch(/^(v|Version )?2$/);
  });

  it('PLN14_AC4_GivenMissedSkippedAndCancelledCycles_WhenListed_ThenEachIsShownNeverHidden', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/pm/compliance', TABLE);
    expect(el.querySelectorAll('tbody tr').length).toBeGreaterThanOrEqual(5);
    expect(text(rowOf(el, 'AST-000312'))).toMatch(/Missed/);
    expect(text(rowOf(el, 'AST-000310'))).toMatch(/Skipped/);
    expect(text(rowOf(el, 'WO-2026-000200'))).toMatch(/Cancel/);
  });

  it('PMS11_AC1_GivenTheScreen_WhenRead_ThenItNeverSaysCompliantAndTheDefinitionReadsCompletedByDueDate', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/pm/compliance', TABLE);
    expect(text(el)).not.toMatch(/\bcompliant\b/i);
    expect(text(el)).toContain('Completed by due date');
  });

  it('PLN14_GivenTheResultFilter_WhenMissedIsChosen_ThenTheFactsAreAskedWithOutcomeMissed', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/compliance', TABLE);
    choose(el, /^(Result|Outcome)/, /missed/i);
    await settle(h);
    const again = await request(http, CY_URL, 'GET', h);
    expect(param(again, 'outcome')).toBe('missed');
    again.flush({ items: [FACTS.items[2]] });
    await settle(h);
    expect(el.querySelectorAll('tbody tr').length).toBe(1);
  });

  it('PLN14_GivenTheDateRange_WhenChanged_ThenTheFactsAreAskedWithAFromDate', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/compliance', TABLE);
    const from = field(el, /^From/);
    if (from) {
      set(from, '2026-01-01');
      await settle(h);
      const r = await request(http, CY_URL, 'GET', h);
      expect(param(r, 'from')).toBe('2026-01-01');
    } else {
      const range = field(el, /^(Range|Period|Date range)/) as HTMLSelectElement | null;
      expect(range, 'a From date or a Range select').toBeTruthy();
      const other = [...range!.options].find((o) => o.value && o.value !== range!.value && !/custom/i.test(`${o.value} ${text(o)}`))!;
      set(range!, other.value);
      await settle(h);
      const r = await request(http, CY_URL, 'GET', h);
      expect(param(r, 'from'), 'a from date').toMatch(/^\d{4}-\d{2}-\d{2}$/);
    }
    expect(field(el, /^PM( schedule)?\b/), 'a PM filter').toBeTruthy();
  });

  it('PMS11_AC4_GivenTheKpiPanel_WhenRead_ThenTheFormulaTextAndTheVersionHistoryWithEffectiveDatesAreShown', async () => {
    const http = bed();
    signInAs(['scheduling.view']);
    const { el } = await open(http, '/scheduling/pm/compliance', TABLE);
    expect(text(el)).toContain(FORMULA_V2);
    expect(text(el)).toMatch(date('2026-10-01'));
    // history: version 1 stays listed with its effective date (shown, or behind a disclosure element in the DOM)
    expect(text(el)).toMatch(date('2026-01-01'));
    expect(text(el)).toMatch(/\bv1\b|Version 1/);
    expect(text(el)).toMatch(/\bv2\b|Version 2/);
    for (const c of controls(el, /^New definition version$/)) expect(isOff(c), 'no new version without scheduling.administer').toBe(true);
  });

  it('PMS11_AC4_GivenAnAdministrator_WhenANewDefinitionVersionIsSaved_ThenItPostsANewVersionAndTheOldOnesStay', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/compliance', TABLE);
    const add = controls(el, /^New definition version$/)[0];
    enabled(add, 'New definition version');
    add.click();
    await settle(h);
    const f = form(el, 'pm-kpi-definition');
    for (const n of [...f.querySelectorAll('input[type="number"]')] as HTMLInputElement[]) set(n, '1');
    for (const d of [...f.querySelectorAll('input[type="date"]')] as HTMLInputElement[]) set(d, '2027-01-01');
    for (const t of [...f.querySelectorAll('textarea, input[type="text"]')] as HTMLInputElement[]) set(t, 'QA: practitioner asked for one grace day');
    await settle(h);
    submitOf(f, /^(Save|Save version|Save new version|Create version|Add version)$/).click();
    await settle(h);
    const post = await request(http, KPI_URL, 'POST', h);
    expect(post.request.body).toEqual(expect.objectContaining({ effectiveFrom: '2027-01-01' }));
    post.flush(KPI(3, { graceDaysRegulated: 1, graceDaysNonRegulated: 1, effectiveFrom: '2027-01-01', formulaText: 'Completed by due date: grace 1 day.' }));
    await settle(h);
    await pump(http, { [KPI_URL]: { items: [KPI(1), KPI(2), KPI(3, { effectiveFrom: '2027-01-01', formulaText: 'Completed by due date: grace 1 day.' })] }, [CY_URL]: FACTS }, 3);
    await settle(h);
    expect(text(el)).toMatch(/\bv3\b|Version 3/);
    expect(text(el)).toMatch(/\bv1\b|Version 1/);
    http.expectNone((r) => r.method === 'PUT' || r.method === 'DELETE');
  });

  it('PMS11_GivenANewDefinitionVersionWithoutAdministerOnTheServer_WhenRefused_ThenTheRefusalIsShown', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/compliance', TABLE);
    controls(el, /^New definition version$/)[0].click();
    await settle(h);
    const f = form(el, 'pm-kpi-definition');
    for (const n of [...f.querySelectorAll('input[type="number"]')] as HTMLInputElement[]) set(n, '1');
    for (const d of [...f.querySelectorAll('input[type="date"]')] as HTMLInputElement[]) set(d, '2027-01-01');
    for (const t of [...f.querySelectorAll('textarea, input[type="text"]')] as HTMLInputElement[]) set(t, 'QA reason');
    await settle(h);
    submitOf(f, /^(Save|Save version|Save new version|Create version|Add version)$/).click();
    await settle(h);
    const post = await request(http, KPI_URL, 'POST', h);
    post.flush(refused(403, 'forbidden', 'You need scheduling.administer to change the KPI definition.'), forbidden);
    await settle(h);
    expect(text(document.body)).toContain('You need scheduling.administer to change the KPI definition.');
  });
});

// ================================================================================================ scr-pm-detail: Cycles, Generate now, Skip

/** An action of one instance: in its row on the Instances tab, else the first on the page. */
async function instanceAction(el: HTMLElement, h: { detectChanges(): void }, asset: string, name: RegExp): Promise<HTMLElement | undefined> {
  await openTab(el, h, /^Instances/);
  const row = rowOf(el, asset);
  return (row ? controls(row, name)[0] : undefined) ?? controls(el, name)[0];
}

/** A control anywhere on the page, looking on the current, Instances and Cycles tabs in turn. */
async function anywhere(el: HTMLElement, h: { detectChanges(): void }, name: RegExp, http: HttpTestingController, table: Record<string, unknown>): Promise<HTMLElement | undefined> {
  let c = controls(el, name)[0];
  for (const tab of [/^Instances/, /^Cycles/]) {
    if (c) break;
    await openTab(el, h, tab, http, table);
    c = controls(el, name)[0];
  }
  return c;
}

/** Gives the skip reason: a select (first real option, plus any text) or a text; returns the pattern the body must match. */
function giveReason(f: HTMLFormElement, words: string): RegExp {
  const r = field(f, /^Reason/) ?? (f.querySelector('select, textarea, input[type="text"]') as HTMLInputElement | null);
  expect(r, 'a Reason field').toBeTruthy();
  if (r!.tagName === 'SELECT') {
    const o = [...(r as HTMLSelectElement).options].find((x) => x.value && !/^choose/i.test(text(x)))!;
    expect(o, 'a skip reason in the list').toBeTruthy();
    set(r!, o.value);
    const more = f.querySelector('textarea') as HTMLTextAreaElement | null;
    if (more) set(more, words);
    return new RegExp(`${text(o).replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}|${o.value}|${words}`);
  }
  set(r!, words);
  return new RegExp(words);
}

const SKIP_SUBMIT = /^(Skip this cycle|Skip cycle|Skip|Request skip|Send request|Confirm)$/;

describe('scr-pm-detail Cycles tab (PmDetail, PMS-11, PMS-12, PMS-16)', () => {
  it('PMS11_AC1_GivenCycles_WhenTheCyclesTabOpens_ThenEachCycleShowsDueOutcomeOrderLinkFindingLateDaysAndSkipState', async () => {
    const http = bed();
    signInAs(ALL);
    const table = { [`${PM_URL}/pm1`]: PM(), [CY_URL]: PM_CYCLES };
    const { el, h } = await open(http, '/scheduling/pm/pm1', table);
    expect([...el.querySelectorAll('[role="tab"], a, button')].some((x) => /^Cycles/.test(text(x))), 'a Cycles tab').toBe(true);
    await openTab(el, h, /^Cycles/, http, table);
    http.expectNone((r) => r.method !== 'GET');
    const ok = rowOf(el, 'WO-2026-000431')!;
    expect(ok, 'the completed cycle').toBeTruthy();
    expect(text(ok)).toMatch(date('2026-11-12'));
    expect(text(ok)).toMatch(/Completed/i);
    expect(text(ok)).toMatch(/Nothing found/i);
    expect(orderLinks(ok, 'w31').length, 'the order link').toBe(1);
    const late = rowOf(el, 'WO-2026-000306')!;
    expect(text(late)).toMatch(/Minor/);
    expect(text(late)).toMatch(/2 days late|late[^0-9]*2\b/i);
    const skipped = [...el.querySelectorAll('tbody tr, li')].find((r) => date('2026-08-16').test(text(r)));
    expect(text(skipped)).toMatch(/Skipped/);
  });

  // Developer sibling test (R3 close, PMS-16 AC5): the Cycles tab shows a Minor finding's note beside its level.
  it('PMS16_AC5_GivenAMinorFindingWithANote_WhenTheCyclesTabOpens_ThenLevelAndNoteAreShown', async () => {
    const http = bed();
    signInAs(ALL);
    const note = 'Belt guard bracket loose, retightened';
    const cycles = { items: [FACT({ findingLevel: 'minor', findingNote: note })] };
    const table = { [`${PM_URL}/pm1`]: PM(), [CY_URL]: cycles };
    const { el, h } = await open(http, '/scheduling/pm/pm1', table);
    await openTab(el, h, /^Cycles/, http, table);
    const row = rowOf(el, 'WO-2026-000431')!;
    expect(row, 'the cycle row').toBeTruthy();
    expect(text(row)).toMatch(/Minor/);
    expect(text(row)).toContain(note);
  });

  it('PMS11_GivenTheCyclesTab_WhenOpened_ThenTheCyclesOfThisPmAreAsked', async () => {
    const http = bed();
    signInAs(ALL);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/scheduling/pm/pm1');
    await pump(http, { ...LOOKUPS, [`${PM_URL}/pm1`]: PM() });
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    await openTab(el, h, /^Cycles/);
    const r = await request(http, CY_URL, 'GET', h);
    expect(param(r, 'pmScheduleId')).toBe('pm1');
  });
});

describe('scr-pm-detail Generate now (PmDetail, PMS-10 AC3)', () => {
  it('PMS10_AC3_GivenAGenerateHolder_WhenGenerateNowIsPressed_ThenItPostsForTheInstanceAndLinksTheOrder', async () => {
    const http = bed();
    signInAs(ALL);
    const table = { [`${PM_URL}/pm1`]: PM(), [CY_URL]: PM_CYCLES };
    const { el, h } = await open(http, '/scheduling/pm/pm1', table);
    const gen = await instanceAction(el, h, 'AST-000142', /^Generate now$/);
    enabled(gen, 'Generate now');
    gen!.click();
    await settle(h);
    const post = await request(http, `${PM_URL}/instances/i1/generate`, 'POST', h);
    post.flush({ cycleId: 'cy9', workOrderId: 'w88', workOrderNumber: 'WO-2026-000888', existing: false, dueLocalDate: '2026-11-16' });
    await settle(h);
    await pump(http, table, 3);
    await settle(h);
    expect(text(document.body)).toContain('WO-2026-000888');
  });

  it('PMS10_AC3_GivenTheCycleAlreadyHasAnOrder_WhenGenerateNowAnswersExisting_ThenTheExistingOrderIsShownNotANewOne', async () => {
    const http = bed();
    signInAs(ALL);
    const table = { [`${PM_URL}/pm1`]: PM(), [CY_URL]: PM_CYCLES };
    const { el, h } = await open(http, '/scheduling/pm/pm1', table);
    (await instanceAction(el, h, 'AST-000142', /^Generate now$/))!.click();
    await settle(h);
    (await request(http, `${PM_URL}/instances/i1/generate`, 'POST', h)).flush(
      { cycleId: 'cy1', workOrderId: 'w31', workOrderNumber: 'WO-2026-000431', existing: true, dueLocalDate: '2026-11-12' });
    await settle(h);
    await pump(http, table, 3);
    await settle(h);
    expect(text(document.body)).toContain('WO-2026-000431');
    expect(orderLinks(document.body, 'w31').length, 'the existing order is linked').toBeGreaterThan(0);
  });

  it('PMS10_GivenNoGeneratePermission_WhenOpened_ThenGenerateNowIsDisabledWithAReasonAndNothingIsSent', async () => {
    const http = bed();
    signInAs(['scheduling.view', 'scheduling.edit']);
    const { el, h } = await open(http, '/scheduling/pm/pm1', { [`${PM_URL}/pm1`]: PM(), [CY_URL]: PM_CYCLES });
    disabledWithReason(el, await instanceAction(el, h, 'AST-000142', /^Generate now$/), 'Generate now');
    http.expectNone((r) => r.method === 'POST');
  });
});

describe('scr-pm-detail Skip this cycle (PmDetail, dialog pm-skip, PMS-12 AC4, AC5)', () => {
  it('PMS12_AC4_GivenANonRegulatedPm_WhenSkipIsSubmittedWithoutAReason_ThenTheReasonFieldShowsAnErrorAndNothingIsSent', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/pm1', { [`${PM_URL}/pm1`]: PM(), [CY_URL]: PM_CYCLES });
    const skip = await instanceAction(el, h, 'AST-000142', /^Skip this cycle$/);
    enabled(skip, 'Skip this cycle');
    skip!.click();
    await settle(h);
    const f = form(el, 'pm-skip');
    submitOf(f, SKIP_SUBMIT).click();
    await settle(h);
    http.expectNone((r) => r.method === 'POST');
    const err = f.querySelector('.ww-error, [aria-invalid="true"]');
    expect(err, 'an inline error on the reason').toBeTruthy();
    expect(text(f)).toMatch(/reason/i);
  });

  it('PMS12_AC4_GivenANonRegulatedPm_WhenSkippedWithAReason_ThenPostsTheSkipForTheInstanceWithTheReason', async () => {
    const http = bed();
    signInAs(ALL);
    const table = { [`${PM_URL}/pm1`]: PM(), [CY_URL]: PM_CYCLES };
    const { el, h } = await open(http, '/scheduling/pm/pm1', table);
    (await instanceAction(el, h, 'AST-000142', /^Skip this cycle$/))!.click();
    await settle(h);
    const f = form(el, 'pm-skip');
    expect(text(f), 'a non-regulated skip is not a request').not.toMatch(/request/i);
    const want = giveReason(f, 'Line shut down for the refit');
    await settle(h);
    submitOf(f, SKIP_SUBMIT).click();
    await settle(h);
    const post = await request(http, `${PM_URL}/instances/i1/skip`, 'POST', h);
    expect(String((post.request.body as { reason?: string }).reason ?? '')).toMatch(want);
    post.flush(PM({ instances: [INSTANCE({ nextDueLocalDate: '2026-12-16', effectiveDueLocalDate: '2026-12-16', state: 'waiting' })] }));
    await settle(h);
    await pump(http, { [`${PM_URL}/pm1`]: PM({ instances: [INSTANCE({ nextDueLocalDate: '2026-12-16', effectiveDueLocalDate: '2026-12-16', state: 'waiting' })] }), [CY_URL]: PM_CYCLES }, 3);
    await settle(h);
    expect(maybeForm(el, 'pm-skip'), 'the dialog closes').toBeNull();
  });

  it('PMS12_AC4_GivenViewOnly_WhenOpened_ThenSkipThisCycleIsDisabledWithAReason', async () => {
    const http = bed();
    signInAs(['scheduling.view']);
    const { el, h } = await open(http, '/scheduling/pm/pm1', { [`${PM_URL}/pm1`]: PM({ allowedTransitions: [] }), [CY_URL]: PM_CYCLES });
    disabledWithReason(el, await instanceAction(el, h, 'AST-000142', /^Skip this cycle$/), 'Skip this cycle');
    http.expectNone((r) => r.method === 'POST');
  });

  it('PMS12_AC5_GivenARegulatedPm_WhenSkipIsOpened_ThenTheDialogSaysItIsARequestAndPostsTheRequest', async () => {
    const http = bed();
    signInAs(ALL);
    const table = { [`${PM_URL}/pm2`]: REG(), [CY_URL]: { items: [] } };
    const { el, h } = await open(http, '/scheduling/pm/pm2', table);
    (await instanceAction(el, h, 'AST-000311', /^Skip this cycle$/))!.click();
    await settle(h);
    const f = form(el, 'pm-skip');
    const around = text(f.closest('[role="dialog"], dialog') ?? f);
    expect(around).toMatch(/request/i);
    expect(around).toMatch(/approv/i);
    giveReason(f, 'Vessel out of service for the shutdown');
    await settle(h);
    submitOf(f, SKIP_SUBMIT).click();
    await settle(h);
    const post = await request(http, `${PM_URL}/instances/i10/skip`, 'POST', h);
    post.flush(REG());
    await settle(h);
  });

  it('PMS12_AC5_GivenAPendingSkipRequest_WhenAnotherApproverApproves_ThenPostsTheDecisionForTheInstance', async () => {
    const http = bed();
    signInAs(ALL, 'u-sam');
    const pending = { items: [FACT({ id: 'c10', pmScheduleId: 'pm2', instanceId: 'i10', assetId: 'a10', assetLabel: 'AST-000311 Boiler B-2', dueLocalDate: '2026-11-20',
      cycleKey: '2026-11-20', regulated: true, outcome: 'open', completedLocalDate: null, onTime: false, lateDays: null, findingLevel: null, workOrderId: null,
      workOrderNumber: null, skipState: 'requested', skipRequestedBy: 'u-pat' })] };
    const table = { [`${PM_URL}/pm2`]: REG(), [CY_URL]: pending };
    const { el, h } = await open(http, '/scheduling/pm/pm2', table);
    const approve = await anywhere(el, h, /^Approve skip$/, http, table);
    enabled(approve, 'Approve skip');
    expect(controls(el, /^Reject skip$/)[0], 'Reject skip').toBeTruthy();
    approve!.click();
    await settle(h);
    const confirm = document.querySelector('[role="dialog"], dialog');
    if (confirm && buttons(confirm, /^Approve/).length) buttons(confirm, /^Approve/).pop()!.click();
    await settle(h);
    const post = await request(http, `${PM_URL}/instances/i10/skip/decide`, 'POST', h);
    expect(post.request.body).toEqual(expect.objectContaining({ approve: true }));
    post.flush(REG());
    await settle(h);
  });

  it('PMS12_AC5_GivenAPendingSkipRequest_WhenTheViewerLacksSchedulingApprove_ThenApproveSkipIsDisabledWithAReason', async () => {
    const http = bed();
    signInAs(['scheduling.view', 'scheduling.edit', 'scheduling.suspend'], 'u-pat');
    const pending = { items: [FACT({ id: 'c10', pmScheduleId: 'pm2', instanceId: 'i10', regulated: true, outcome: 'open', completedLocalDate: null, onTime: false,
      lateDays: null, findingLevel: null, workOrderId: null, workOrderNumber: null, skipState: 'requested', skipRequestedBy: 'u-pat', dueLocalDate: '2026-11-20' })] };
    const table = { [`${PM_URL}/pm2`]: REG(), [CY_URL]: pending };
    const { el, h } = await open(http, '/scheduling/pm/pm2', table);
    disabledWithReason(el, await anywhere(el, h, /^Approve skip$/, http, table), 'Approve skip');
    http.expectNone((r) => r.method === 'POST');
  });

  it('PMS12_AC5_GivenTheRequesterHoldsApprove_WhenApproveSkipIsTried_ThenItIsDisabledWithAReasonOrTheSeparationRefusalIsShown', async () => {
    const http = bed();
    signInAs(ALL, 'u-me');
    const pending = { items: [FACT({ id: 'c10', pmScheduleId: 'pm2', instanceId: 'i10', regulated: true, outcome: 'open', completedLocalDate: null, onTime: false,
      lateDays: null, findingLevel: null, workOrderId: null, workOrderNumber: null, skipState: 'requested', skipRequestedBy: 'u-me', dueLocalDate: '2026-11-20' })] };
    const table = { [`${PM_URL}/pm2`]: REG(), [CY_URL]: pending };
    const { el, h } = await open(http, '/scheduling/pm/pm2', table);
    const approve = await anywhere(el, h, /^Approve skip$/, http, table);
    expect(approve, 'Approve skip is shown').toBeTruthy();
    if (isOff(approve!)) {
      disabledWithReason(el, approve, 'Approve skip (requester)');
      return;
    }
    approve!.click();
    await settle(h);
    const confirm = document.querySelector('[role="dialog"], dialog');
    if (confirm && buttons(confirm, /^Approve/).length) buttons(confirm, /^Approve/).pop()!.click();
    await settle(h);
    const post = await request(http, `${PM_URL}/instances/i10/skip/decide`, 'POST', h);
    post.flush(refused(403, 'pm_separation_of_duties', 'A different person with approval rights must approve this skip: you requested it.'), forbidden);
    await settle(h);
    expect(text(document.body)).toContain('A different person with approval rights must approve this skip: you requested it.');
  });
});

// ================================================================================================ scr-pm-list stale-heartbeat banner

describe('scr-pm-list worker banner (PmList, spec 7.2)', () => {
  it('PMS10_GivenAStaleHeartbeat_WhenTheListOpens_ThenAWarningSaysPmGenerationHasNotRunSince', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/pm', { [PM_URL]: LIST, [WS_URL]: { lastSweepAt: '2026-11-04T09:15:00Z', stale: true, staleAfterMinutes: 30 } });
    const banner = [...el.querySelectorAll('[role="alert"], [role="status"], .ww-banner')].find((b) => /PM generation has not run since/.test(text(b)));
    expect(banner, 'the stale banner').toBeTruthy();
    expect(text(banner)).toMatch(/2026|Nov|\d{1,2}:\d{2}/);
    expect(rowOf(el, 'PM-000012'), 'the list is still shown').toBeTruthy();
  });

  it('PMS10_GivenAFreshHeartbeat_WhenTheListOpens_ThenNoGenerationBanner', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/pm', { [PM_URL]: LIST, [WS_URL]: { lastSweepAt: '2026-11-05T09:15:00Z', stale: false, staleAfterMinutes: 30 } });
    expect(text(el)).not.toMatch(/PM generation has not run/);
  });

  it('PMS10_GivenTheList_WhenOpened_ThenTheWorkerStatusIsAsked', async () => {
    const http = bed();
    signInAs(ALL);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/scheduling/pm');
    await pump(http, { [PM_URL]: LIST });
    await nav;
    (await request(http, WS_URL, 'GET', h)).flush({ lastSweepAt: null, stale: true, staleAfterMinutes: 30 });
    await settle(h);
  });
});
