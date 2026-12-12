import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Component } from '@angular/core';
import { Session } from '../../core/session';
import { PmList } from './pm-list';
import { PmForm } from './pm-form';
import { PmDetail } from './pm-detail';
import { PmChangeReview } from './pm-change-review';

/**
 * Run 4 R2b frontend, PM core screens (QA, red first; the components do not exist yet, so an import error is the expected red).
 * Contract: brief qa_r2b "Component contract" (PmList, PmForm, PmDetail, PmSuspendDialog opened from PmDetail, PmChangeReview); files
 * features/scheduling/pm-list.ts, pm-form.ts, pm-detail.ts, pm-change-review.ts (QA choice of file names beside pm-list.ts; the dialog is
 * reached through the detail page, so its file name is free). API: PmEndpoints.cs, PmContracts.cs (camelCase); 409 bodies are problem+json
 * with a top-level "code" and the extensions ("attributes", "items") at the top level (Problems writer).
 * Mockups (the only UI source): scr-pm-list, scr-pm-form, scr-pm-detail, scr-pm-change-review, scr-pm-suspend.
 * ACs: PMS-01 AC1-AC3, AC6 (disabled with a reason), PMS-02 AC1, AC4, AC5, PMS-03 AC1, AC5, PMS-13 AC2-AC5, PMS-14 AC1, AC4, AC5,
 * PMS-09 AC1 (instances list), PMS-07 AC4, AC5, PMS-15 AC4, AC5.
 * Mockup-vs-contract differences resolved here (the mockup wins on wording; the assertions accept both where the mockup is silent):
 * - list main action: mockup "Add PM schedule", contract "New PM schedule": either name is accepted.
 * - list columns: mockup PM schedule / Name / Trigger / Targets / Next due (site, zone) / Status; the contract's Number / State are accepted as
 *   the same columns; Latest allowed (spec 10 acceptance "Latest allowed shows beside Next due") is asserted as the date in the row.
 * - list filter: mockup "Status" select (All except Retired, Draft, Active, Suspended, Retired); contract "state chips": either drives ?state=.
 * - form: the mockup has no preview list; the contract's live "Next 6 due dates" is asserted by its dates and the zone label only.
 * - form regulated block: mockup "This schedule is regulated", "Regulation reference", "Maximum interval (months)"; API hardMaxValue/Unit,
 *   sourceCitation, intervalEffectiveDate: labels matched by either wording.
 * - detail actions: mockup links Edit / Suspend; the contract's buttons enabled from allowedTransitions: a control is a button or a link,
 *   "disabled" is the disabled property or aria-disabled="true".
 * - suspend dialog: mockup splits forms pm-suspend / pm-resume / pm-retire and a group choice for open orders; contract one dialog
 *   (pm-suspend) with a per-row decision table (spec 7.6, API decisions per item): any of the three keys; per-row decisions.
 * - change review: mockup buttons "Approve change" / "Reject change" / "Withdraw proposal", note "Decision note"; routes per Functional
 *   Spec PM 10 (/scheduling/pm/changes, /scheduling/pm/changes/:id), not the ui-spec 13 route /scheduling/pm/:id/changes/:proposalId.
 * QA assumptions (one line each):
 * - "disabled with a reason" = disabled (or aria-disabled) and aria-describedby names an element with text (UX1 rule 9.4).
 * - a zone label is the IANA id or its abbreviation (America/Chicago, CST, CT); a date is ISO or "d Mon yyyy".
 * - lookups the form may ask: GET /work-orders/lookups (types, priorities, sites) and /checklists/templates are answered; others stay pending.
 * - the trigger editor is data-ww-form="pm-trigger" (inside or beside pm-form); on edit a row "Edit" opens a trigger into it.
 * - the preview may be debounced: requests are awaited for up to 2 s of real time.
 * - season months are 12 checkboxes in a group whose legend names "Season" (labels Jan..Dec or January..December).
 */

const SITE = { id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const ALL = ['scheduling.view', 'scheduling.create', 'scheduling.edit', 'scheduling.approve', 'scheduling.suspend', 'scheduling.administer'];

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

/** The first request to url (method); waits up to about 2 s of real time (a debounced preview or search). */
async function request(http: HttpTestingController, url: string, method = 'GET', h?: { detectChanges(): void }): Promise<TestRequest> {
  for (let i = 0; i < 100; i++) {
    const found = http.match((r) => path(r) === url && r.method === method);
    if (found.length) return found[0];
    await tick(i < 20 ? 0 : 25);
    h?.detectChanges();
  }
  throw new Error(`no ${method} request to ${url}`);
}

function none(http: HttpTestingController, url: string | RegExp, method: string): void {
  http.expectNone((r) => r.method === method && (typeof url === 'string' ? path(r) === url : url.test(path(r))));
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
const button = (root: ParentNode, name: RegExp) => buttons(root, name)[0];
/** Buttons and links by their text (the mockups draw some actions as links). */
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

/** The first field found for the first label pattern that matches (priority order). */
function fieldAny(root: ParentNode, labels: RegExp[]): HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement | null {
  for (const l of labels) {
    const f = field(root, l);
    if (f) return f;
  }
  return null;
}

/** The hard maximum value: mockup "Maximum interval (months)" or "Hard maximum" (not the mockup's "Hard maximum: never later than" grace). */
const hardMaxField = (root: ParentNode) => fieldAny(root, [/^Maximum interval/, /^Hard maximum(?!: never)/]);
const REGULATED = /This schedule is regulated|^Regulated/i;

function set(c: HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement, value: string): void {
  c.value = value;
  c.dispatchEvent(new Event('input', { bubbles: true }));
  c.dispatchEvent(new Event('change', { bubbles: true }));
}

function fill(root: ParentNode, label: RegExp, value: string): void {
  const c = field(root, label);
  if (!c) throw new Error(`no field labelled ${label}`);
  set(c, value);
}

function choose(root: ParentNode, label: RegExp, option: RegExp): boolean {
  const s = field(root, label) as HTMLSelectElement | null;
  if (!s || s.tagName !== 'SELECT') return false;
  const o = [...s.options].find((x) => option.test(x.value) || option.test(text(x)));
  if (!o) throw new Error(`no option ${option} in ${label}`);
  s.value = o.value;
  s.dispatchEvent(new Event('change', { bubbles: true }));
  return true;
}

function tickBox(root: ParentNode, label: RegExp, on = true): void {
  const c = field(root, label) as HTMLInputElement | null;
  if (!c) throw new Error(`no checkbox or radio labelled ${label}`);
  if (c.checked !== on) c.click();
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

function maybeForm(root: ParentNode, ...keys: string[]): HTMLFormElement | null {
  for (const key of keys) {
    const f = root.querySelector(`form[data-ww-form="${key}"]`) ?? document.querySelector(`form[data-ww-form="${key}"]`);
    if (f) return f as HTMLFormElement;
  }
  return null;
}

function form(root: ParentNode, ...keys: string[]): HTMLFormElement {
  const f = maybeForm(root, ...keys);
  if (!f) throw new Error(`no form ${keys.join(' / ')}`);
  return f;
}

const CHICAGO = /America\/Chicago|\bC[SD]?T\b/;
const date = (iso: string) => {
  const [y, m, d] = iso.split('-').map(Number);
  const mon = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'][m - 1];
  return new RegExp(`${iso}|\\b${d} ${mon} ${y}\\b`);
};
const problem = (errors: Record<string, string[]>) => ({ type: 'about:blank', title: 'One or more validation errors occurred.', status: 422, errors });
const unprocessable = { status: 422, statusText: 'Unprocessable Entity' };
const refused = (status: number, code: string, detail: string, ext: Record<string, unknown> = {}) =>
  ({ type: `urn:wrenchwell:problem:${code.replace(/_/g, '-')}`, title: 'Request refused', status, detail, code, ...ext });
const conflict = { status: 409, statusText: 'Conflict' };
const forbidden = { status: 403, statusText: 'Forbidden' };

// ------------------------------------------------------------------------------------------------ fixtures (synthetic)

const PM_URL = '/api/v1/scheduling/pm';
const CAL = (o: Record<string, unknown> = {}) => ({
  intervalN: 1, intervalUnit: 'months', mode: 'fixed', anchorDate: '2027-01-31', anchorDayOfMonth: 31, weekdays: null, nthWeekday: null, nthWeekdayDay: null,
  windowMinDays: null, windowMaxDays: null, ...o,
});
const TRIGGER = (id: string, sequence: number, calendar: Record<string, unknown>) => ({ id, kind: 'calendar', sequence, calendar, params: null, active: true });
const TARGET = (o: Record<string, unknown> = {}) => ({
  id: 'tg1', targetType: 'asset', assetId: 'a1', assetLabel: 'AST-000142 Transfer pump 2', assetClassId: null, assetClassName: null, locationId: null, locationName: null,
  siteId: 's1', siteName: 'Northgate Plant', ...o,
});
const INSTANCE = (o: Record<string, unknown> = {}) => ({
  id: 'i1', assetId: 'a1', assetLabel: 'AST-000142 Transfer pump 2', siteId: 's1', siteTzId: 'America/Chicago', state: 'waiting', nextDueLocalDate: '2026-11-30',
  hardMaxDueLocalDate: null, effectiveDueLocalDate: '2026-11-30', lastCompletionLocalDate: null, cycleCounter: 0, openOrderCount: 0, ...o,
});
const VERSION = (n: number, o: Record<string, unknown> = {}) => ({
  id: `v${n}`, version: n, effectiveDate: n === 1 ? '2026-03-01' : '2026-10-05', proposedBy: 'u-pat', proposedByName: 'Pat Planner', approvedBy: 'u-sam',
  approvedByName: 'Sam Supervisor', approvedAt: '2026-10-05T15:00:00Z', reason: n === 1 ? 'Initial version' : 'Insurer asked for a tighter limit', snapshot: {}, ...o,
});

/** A non-regulated monthly PM on one pump (state per test). */
function PM(o: Record<string, unknown> = {}) {
  return {
    id: 'pm1', number: 'PM-000012', name: 'Quarterly lube, transfer pumps', description: 'Lubricate drive and driven bearings.', state: 'active', kind: 'maintenance',
    workOrderTypeId: 't-pm', priorityId: 'p-routine', checklistTemplateId: 'ck1', checklistTemplateVersion: 3, workOrderTemplateId: null, procedureRevision: 'Rev A',
    estimatedHours: 1.5, assigneeTeamId: null, leadTimeDays: 14, autoApprove: 'follow_type', openOrderPolicy: 'create_new', seasonMonths: null, activeFrom: null, activeTo: null,
    regulated: false, hardMaxValue: null, hardMaxUnit: null, earliestAllowedValue: null, earliestAllowedUnit: null, sourceCitation: null, intervalEffectiveDate: null,
    hardMaxAction: 'block', earlyCompletionRule: 'from_previous_due', modeFloating: false, suspendCause: null, suspendReasonText: null, suspendUntil: null, version: 1,
    createdBy: 'u-pat', rowVersion: 4, targets: [TARGET()], triggers: [TRIGGER('t1', 1, CAL())],
    instances: [INSTANCE()], versions: [VERSION(1)], proposals: [], allowedTransitions: ['edit', 'propose', 'suspend', 'retire'], ...o,
  };
}

const CITATION = 'QA synthetic rule 4.2.1 (not a real authority)';

/** A regulated annual PM (PMS-03-AC1: last completed 10 Mar 2026, hard maximum 12 months, latest allowed 10 Mar 2027, target 1 Mar 2027). */
function REG(o: Record<string, unknown> = {}) {
  return PM({
    id: 'pm2', number: 'PM-000019', name: 'Annual pressure vessel inspection', kind: 'inspection_periodic', regulated: true, hardMaxValue: 12, hardMaxUnit: 'months',
    sourceCitation: CITATION, intervalEffectiveDate: '2026-03-01', version: 2, rowVersion: 9,
    targets: [TARGET({ id: 'tg9', assetId: 'a9', assetLabel: 'AST-000310 Boiler B-1' })],
    triggers: [TRIGGER('t9', 1, CAL({ intervalN: 12, anchorDate: '2026-03-01', anchorDayOfMonth: 1 }))],
    instances: [
      INSTANCE({ id: 'i9', assetId: 'a9', assetLabel: 'AST-000310 Boiler B-1', lastCompletionLocalDate: '2026-03-10', nextDueLocalDate: '2027-03-01', hardMaxDueLocalDate: '2027-03-10', effectiveDueLocalDate: '2027-03-01' }),
      INSTANCE({ id: 'i10', assetId: 'a10', assetLabel: 'AST-000311 Boiler B-2', lastCompletionLocalDate: '2025-11-20', nextDueLocalDate: '2026-11-20', hardMaxDueLocalDate: '2026-11-20', effectiveDueLocalDate: '2026-11-20', state: 'due_soon' }),
    ],
    versions: [VERSION(1, { reason: 'Initial version' }), VERSION(2)], ...o,
  });
}

const LOOKUPS = {
  '/api/v1/work-orders/lookups': {
    types: [{ valueId: 't-pm', code: 'routine_pm', label: 'Routine PM', closeoutLevel: 'routine' }, { valueId: 't-insp', code: 'inspection', label: 'Inspection', closeoutLevel: 'inspection' }],
    priorities: [{ valueId: 'p-routine', code: 'routine', label: 'Routine', rank: 3, emergency: false }],
    holdReasons: [], cancelReasons: [], declineReasons: [], sites: [{ id: 's1', name: 'Northgate Plant' }], locations: [{ id: 'l1', siteId: 's1', name: 'Pump room', path: 'Northgate Plant / Pump room' }],
  },
  '/api/v1/checklists/templates': { items: [{ id: 'ck1', name: 'JP-014 Pump bearing lubrication', kind: 'checklist', status: 'active', currentVersion: 3 }], total: 1 },
  '/api/v1/sites': [{ ...SITE, addressLine1: '100 Example Way', region: 'IL' }],
};

@Component({ template: '' })
class Blank {}

function bed(): HttpTestingController {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      { path: 'scheduling/pm', component: PmList },
      { path: 'scheduling/pm/new', component: PmForm },
      { path: 'scheduling/pm/changes', component: PmChangeReview },
      { path: 'scheduling/pm/changes/:id', component: PmChangeReview },
      { path: 'scheduling/pm/:id/edit', component: PmForm },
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

function inAnyOrder(heads: string[], want: RegExp[]): number[] {
  const idx = want.map((w) => heads.findIndex((t) => w.test(t)));
  for (let i = 0; i < want.length; i++) expect(idx[i], `column ${want[i]} in ${heads.join(' | ')}`).toBeGreaterThanOrEqual(0);
  return idx;
}

/** The smallest row, list item or card holding the text (a card around a whole table never wins over its row). */
const rowOf = (root: ParentNode, needle: string) =>
  ([...root.querySelectorAll('tbody tr, li, .ww-card')].filter((r) => text(r).includes(needle)).sort((a, b) => text(a).length - text(b).length)[0] as HTMLElement | undefined);

// ================================================================================================ scr-pm-list

const SUMMARY = (o: Record<string, unknown> = {}) => ({
  id: 'pm1', number: 'PM-000012', name: 'Quarterly lube, transfer pumps', state: 'active', kind: 'maintenance', regulated: false, targetCount: 4,
  triggerSummary: 'Every 3 months (fixed)', nextDue: '2026-11-16', latestAllowed: null, nextDueTimeZone: 'America/Chicago', openOrders: 1, ...o,
});
const LIST = {
  items: [
    SUMMARY(),
    SUMMARY({ id: 'pm2', number: 'PM-000019', name: 'Annual pressure vessel inspection', regulated: true, targetCount: 1, triggerSummary: 'Every 12 months (fixed)', nextDue: '2026-12-02', latestAllowed: '2027-01-01', openOrders: 0 }),
    SUMMARY({ id: 'pm3', number: 'PM-000031', name: 'Fire pump flow test', state: 'draft', regulated: true, targetCount: 1, nextDue: null, latestAllowed: null, openOrders: 0 }),
  ],
};

describe('scr-pm-list (PmList, PMS-01, PMS-09)', () => {
  it('PMS01_LIST_GivenPms_WhenOpened_ThenTitleMockupColumnsAndOneRowPerPmLinkingToItsDetail', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/pm', { [PM_URL]: LIST });
    expect(text(el.querySelector('h1'))).toBe('PM schedules');
    const heads = [...el.querySelectorAll('thead th')].map((th) => text(th));
    const idx = inAnyOrder(heads, [/^(PM schedule|Number)/, /^Name/, /^Triggers?/, /^Targets/, /^Next due/, /^(Status|State)/]);
    // the zone label sits in the Next due header (mockup "Next due (NG1, America/Chicago)") or in the cells
    const first = rowOf(el, 'PM-000012')!;
    expect(first, 'row PM-000012').toBeTruthy();
    expect(text(el.querySelector('thead th:nth-child(' + (idx[4] + 1) + ')')) + ' ' + text(first)).toMatch(CHICAGO);
    expect(text(first)).toMatch(date('2026-11-16'));
    expect(text(first)).toContain('Quarterly lube, transfer pumps');
    expect(text(first)).toMatch(/Active/);
    expect(text(first)).toMatch(/Every 3 months/);
    const link = first.querySelector('a[href]') as HTMLAnchorElement;
    expect(link?.getAttribute('href')).toBe('/scheduling/pm/pm1');
    expect(el.querySelectorAll('tbody tr').length).toBe(3);
  });

  it('PMS03_LIST_GivenARegulatedPm_WhenListed_ThenTheRegulatedChipAndTheLatestAllowedDateBesideNextDue', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/pm', { [PM_URL]: LIST });
    const reg = rowOf(el, 'PM-000019')!;
    expect(text(reg)).toMatch(/Regulated/);
    expect(text(reg)).toMatch(date('2026-12-02'));
    expect(text(reg)).toMatch(date('2027-01-01'));
    expect(text(rowOf(el, 'PM-000012'))).not.toMatch(/Regulated/);
  });

  it('PMS01_LIST_GivenSchedulingCreate_WhenOpened_ThenTheMainActionOpensTheNewForm', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/pm', { [PM_URL]: LIST });
    const main = controls(el, /^(Add|New) PM schedule$/)[0];
    enabled(main, 'Add PM schedule');
    if (main.tagName === 'A') expect(main.getAttribute('href')).toBe('/scheduling/pm/new');
  });

  it('PMS01_AC6_GivenNoSchedulingCreate_WhenOpened_ThenTheMainActionIsDisabledWithAReasonNamingSchedulingCreate', async () => {
    const http = bed();
    signInAs(['scheduling.view']);
    const { el } = await open(http, '/scheduling/pm', { [PM_URL]: LIST });
    const why = disabledWithReason(el, controls(el, /^(Add|New) PM schedule$/)[0], 'Add PM schedule');
    expect(why + ' ' + text(el)).toMatch(/scheduling\.create/);
    http.expectNone((r) => r.method !== 'GET');
  });

  it('PMS01_LIST_GivenTheStatusFilterAndSearch_WhenChanged_ThenTheListIsAskedWithStateAndQ', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm', { [PM_URL]: LIST });
    if (!choose(el, /^(Status|State)/, /Retired/i)) button(el, /^Retired$/)!.click();
    await settle(h);
    let asked: TestRequest | undefined;
    for (let i = 0; i < 80 && !asked; i++) {
      asked = http.match((r) => path(r) === PM_URL && r.params.get('state') === 'retired')[0];
      for (const r of http.match((x) => path(x) === PM_URL && x !== asked?.request)) r.flush(LIST);
      if (!asked) await tick(25);
    }
    expect(asked, 'GET /scheduling/pm?state=retired').toBeTruthy();
    asked!.flush({ items: [SUMMARY({ id: 'pm8', number: 'PM-000008', name: 'Conveyor belt tension check', state: 'retired', nextDue: null })] });
    await settle(h);
    expect(text(el)).toContain('PM-000008');
    fill(el, /^Search/, 'lube');
    await settle(h);
    let q: TestRequest | undefined;
    for (let i = 0; i < 80 && !q; i++) {
      q = http.match((r) => path(r) === PM_URL && r.params.get('q') === 'lube')[0];
      if (!q) {
        const enter = field(el, /^Search/)!;
        if (i === 10) enter.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
        const apply = button(el, /^(Apply|Search|Apply filters)$/);
        if (i === 12 && apply) apply.click();
        await tick(25);
        h.detectChanges();
      }
    }
    expect(q, 'GET /scheduling/pm?q=lube').toBeTruthy();
  });

  it('PMS01_LIST_GivenNoPms_WhenOpened_ThenTheEmptyStateWithTheMainAction', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/pm', { [PM_URL]: { items: [] } });
    expect(text(el)).toContain('No PM schedules yet');
    expect(controls(el, /^(Add|New) PM schedule$/).length).toBeGreaterThan(0);
  });
});

// ================================================================================================ scr-pm-form

const PREVIEW = '/api/v1/scheduling/pm/preview';
const DUES = ['2027-01-31', '2027-02-28', '2027-03-31', '2027-04-30', '2027-05-31', '2027-06-30'];
const previewResult = (dues = DUES) => ({
  siteTimeZone: 'America/Chicago',
  dues: dues.map((d) => ({ targetDue: d, latestAllowed: null, effectiveDue: d, firedBy: [0], hardMaxWon: false, seasonDeferred: false })),
});

/** Answers every preview the form asks for with `result` (or a 422); returns the last request body. */
async function answerPreviews(http: HttpTestingController, h: { detectChanges(): void }, result: object, status?: { status: number; statusText: string }, ms = 1500): Promise<unknown> {
  let body: unknown = null;
  const until = Date.now() + ms;
  while (Date.now() < until) {
    for (const r of http.match((x) => x.method === 'POST' && path(x) === PREVIEW)) {
      body = r.request.body;
      r.flush(result, status);
    }
    await tick(25);
    h.detectChanges();
  }
  return body;
}

/** The trigger editor: data-ww-form="pm-trigger"; on an existing PM a row "Edit" (or "Add trigger") opens it. */
async function triggerEditor(el: HTMLElement, h: { detectChanges(): void }, row = 0): Promise<HTMLFormElement> {
  let t = maybeForm(el, 'pm-trigger');
  if (!t || !field(t, /^Every/)) {
    const edit = buttons(el, /^Edit/).filter((b) => b.closest('tr'))[row];
    (edit ?? button(el, /^Add trigger$/))?.click();
    await settle(h);
    t = form(el, 'pm-trigger');
  }
  return t;
}

/** Rows of the triggers table (caption or label "Triggers", or a Rule column). */
const triggerRows = (el: ParentNode) => [...el.querySelectorAll('table')]
  .filter((t) => /^Triggers/.test(text(t.querySelector('caption')) || t.getAttribute('aria-label') || '') || /(^| )Rule( |$)/.test(text(t.querySelector('thead'))))
  .flatMap((t) => [...t.querySelectorAll('tbody tr')]) as HTMLElement[];

const saveButton = (el: ParentNode) => buttons(el, /^(Save as [Dd]raft|Save changes|Save)$/).pop();

describe('scr-pm-form (PmForm, PMS-01, 02, 03, 07, 13, 15)', () => {
  it('PMS01_FORM_GivenANewPm_WhenOpened_ThenTheFormKeyTitleTheMockupFieldsAndSaveAsDraft', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/pm/new', {});
    expect(text(el.querySelector('h1'))).toMatch(/^(New )?PM schedule/);
    const f = form(el, 'pm-form');
    expect(field(f, /^Name/), 'Name').toBeTruthy();
    expect(field(f, /^Description/), 'Description').toBeTruthy();
    expect(field(f, /^Priority/), 'Priority').toBeTruthy();
    expect(field(f, /^Work order type/), 'Work order type').toBeTruthy();
    expect(field(f, /^(Job plan|Checklist)/), 'Job plan').toBeTruthy();
    expect(field(el, /(Generate work orders this many days before due|Lead time)/), 'Lead time').toBeTruthy();
    expect(field(el, REGULATED), 'Regulated').toBeTruthy();
    expect(button(el, /^Save as [Dd]raft$/), 'Save as Draft').toBeTruthy();
    expect(controls(el, /^Cancel$/).length, 'Cancel').toBeGreaterThan(0);
  });

  it('PMS01_AC1_GivenAnEmptyNewPm_WhenSaveAsDraft_ThenRefusedAtTheNamedFieldsAndNothingIsStored', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/new', {});
    button(el, /^Save as [Dd]raft$/)!.click();
    await settle(h);
    const posts = http.match((r) => r.method === 'POST' && path(r) === PM_URL);
    for (const p of posts) {
      p.flush(problem({
        name: ['Use 3 to 200 characters.'], targets: ['Add at least one target: an asset, an asset class or a location.'], triggers: ['Add at least one active trigger.'],
        checklistTemplateId: ['Pin the job plan: a checklist template or a work order template.'],
      }), unprocessable);
    }
    await settle(h);
    const f = form(el, 'pm-form');
    expect(field(f, /^Name/)!.getAttribute('aria-invalid')).toBe('true');
    if (posts.length) {
      expect(text(el)).toContain('Add at least one target: an asset, an asset class or a location.');
      expect(text(el)).toContain('Add at least one active trigger.');
      expect(text(el)).toContain('Pin the job plan: a checklist template or a work order template.');
    } else {
      expect(text(el)).toMatch(/trigger/i);
      expect(text(el)).toMatch(/target/i);
    }
    http.expectNone((r) => r.method === 'PUT');
  });

  it('PMS02_AC1_GivenAMonthlyFixedTriggerAnchoredOnThe31st_WhenEntered_ThenThePreviewShowsTheNext6DatesWithTheMonthEndClampAndTheZone', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/new', {});
    const site = field(el, /^Site/);
    if (site && site.tagName === 'SELECT') choose(el, /^Site/, /Northgate Plant|^s1$/);
    const t = await triggerEditor(el, h);
    fill(t, /^Every/, '1');
    choose(t, /^(Unit|Interval unit|Every unit|Period)/, /months/i);
    const fixed = field(t, /fixed/i) as HTMLInputElement | null;
    if (fixed && fixed.type === 'radio') fixed.click();
    else choose(t, /^(Calculate next due|Mode)/, /fixed/i);
    fill(t, /^(First due date|Anchor)/, '2027-01-31');
    await settle(h);
    const body = (await answerPreviews(http, h, previewResult())) as { siteId: string; triggers: { kind: string; calendar: { intervalN: number; intervalUnit: string; mode: string; anchorDate: string } }[] };
    expect(body, 'POST /scheduling/pm/preview').toBeTruthy();
    expect(body.siteId).toBe('s1');
    const cal = body.triggers.find((x) => x.kind === 'calendar')!.calendar;
    expect(cal.intervalN).toBe(1);
    expect(cal.intervalUnit).toBe('months');
    expect(cal.mode).toBe('fixed');
    expect(cal.anchorDate).toBe('2027-01-31');
    expect(text(el)).toMatch(/Next 6 due dates/i);
    for (const d of DUES) expect(text(el), d).toMatch(date(d));
    expect(text(el)).toMatch(CHICAGO);
    http.expectNone((r) => r.method === 'POST' && path(r) === PM_URL);
  });

  it('PMS02_AC5_GivenIntervalZero_WhenThePreviewIsRefused_ThenTheEveryFieldShowsTheErrorAndThePreviewShowsNoDates', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/new', {});
    const t = await triggerEditor(el, h);
    fill(t, /^(First due date|Anchor)/, '2027-01-31');
    fill(t, /^Every/, '0');
    await settle(h);
    await answerPreviews(http, h, problem({ 'triggers[0].intervalN': ['Enter 1 or more.'], triggers: ['Enter 1 or more.'] }), unprocessable);
    const t2 = form(el, 'pm-trigger');
    expect(field(t2, /^Every/)!.getAttribute('aria-invalid')).toBe('true');
    for (const d of DUES.slice(1)) expect(text(el)).not.toMatch(date(d));
  });

  it('PMS01_AC2_GivenRegulatedWithoutItsThreeAttributes_WhenSaved_ThenEachMessageShowsAtItsFieldAndTheBodyIsRegulated', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/pm1/edit', { [`${PM_URL}/pm1`]: PM({ state: 'draft', allowedTransitions: ['edit', 'activate', 'retire'] }) });
    const f = form(el, 'pm-form');
    expect((field(f, /^Name/) as HTMLInputElement).value).toBe('Quarterly lube, transfer pumps');
    tickBox(el, REGULATED);
    await settle(h);
    // the regulated block (spec 7.1): hard maximum, citation, interval effective date
    expect(hardMaxField(el), 'hard maximum').toBeTruthy();
    expect(field(el, /(Citation|Regulation reference)/i), 'citation').toBeTruthy();
    expect(field(el, /effective/i), 'interval effective date').toBeTruthy();
    saveButton(el)!.click();
    await settle(h);
    const put = await request(http, `${PM_URL}/pm1`, 'PUT', h);
    const body = put.request.body as { schedule: { regulated: boolean; name: string }; rowVersion: number };
    expect(body.schedule.regulated).toBe(true);
    expect(body.schedule.name).toBe('Quarterly lube, transfer pumps');
    expect(body.rowVersion).toBe(4);
    put.flush(problem({
      hardMaxValue: ['A regulated PM needs its hard maximum.'], sourceCitation: ['A regulated PM needs the source citation of its interval.'],
      intervalEffectiveDate: ['A regulated PM needs the date its interval took effect.'],
    }), unprocessable);
    await settle(h);
    expect(text(el)).toContain('A regulated PM needs its hard maximum.');
    expect(text(el)).toContain('A regulated PM needs the source citation of its interval.');
    expect(text(el)).toContain('A regulated PM needs the date its interval took effect.');
    expect(field(el, /(Citation|Regulation reference)/i)!.getAttribute('aria-invalid')).toBe('true');
    expect(field(el, /effective/i)!.getAttribute('aria-invalid')).toBe('true');
    expect(el.querySelectorAll('[aria-invalid="true"]').length).toBeGreaterThanOrEqual(3);
  });

  it('PMS02_AC4_GivenARegulatedFloatingTrigger_WhenTheServerRefuses_ThenTheTriggerMessageNamingPms02Shows', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/pm2/edit', { [`${PM_URL}/pm2`]: REG({ state: 'draft', allowedTransitions: ['edit', 'activate', 'retire'] }) });
    saveButton(el)!.click();
    await settle(h);
    (await request(http, `${PM_URL}/pm2`, 'PUT', h)).flush(problem({ triggers: ['A regulated PM cannot float: choose a fixed schedule (PMS-02).'] }), unprocessable);
    await settle(h);
    expect(text(el)).toContain('A regulated PM cannot float: choose a fixed schedule (PMS-02).');
  });

  it('PMS13_AC2_GivenAnActiveRegulatedPm_WhenANormalSaveGets409ProposalRequired_ThenTheFormProposesNamesTheAttributesAndNeedsAReason', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/pm2/edit', { [`${PM_URL}/pm2`]: REG({ state: 'active' }) });
    fill(form(el, 'pm-form'), /^Name/, 'Annual pressure vessel inspection, boilers');
    await settle(h);
    saveButton(el)!.click();
    await settle(h);
    (await request(http, `${PM_URL}/pm2`, 'PUT', h)).flush(refused(409, 'pm_proposal_required',
      'These attributes of a regulated PM change only through an approved proposal: hardMaxValue.', { attributes: ['hardMaxValue'] }), conflict);
    await settle(h);
    const propose = button(el, /^Propose change$/);
    expect(propose, 'Propose change').toBeTruthy();
    expect(text(el)).toMatch(/hardMaxValue|hard maximum/i);
    const reason = field(el, /^Reason/);
    expect(reason, 'a Reason field').toBeTruthy();
    propose!.click();
    await settle(h);
    none(http, `${PM_URL}/pm2/proposals`, 'POST');
    fill(el, /^Reason/, 'Insurer asked for a tighter limit after the 2026 audit');
    await settle(h);
    button(el, /^Propose change$/)!.click();
    await settle(h);
    const post = await request(http, `${PM_URL}/pm2/proposals`, 'POST', h);
    const body = post.request.body as { schedule: { name: string; hardMaxValue: number }; reason: string; rowVersion: number };
    expect(body.reason).toBe('Insurer asked for a tighter limit after the 2026 audit');
    expect(body.schedule.name).toBe('Annual pressure vessel inspection, boilers');
    expect(body.rowVersion).toBe(9);
  });

  it('PMS03_AC5_GivenAnActiveRegulatedPm_WhenTheHardMaximumChanges_ThenNothingIsAppliedDirectlyAndAProposalCarriesTheNewMaximum', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/pm2/edit', { [`${PM_URL}/pm2`]: REG({ state: 'active' }) });
    const hm = hardMaxField(el)!;
    expect(hm.value).toBe('12');
    set(hm, '18');
    await settle(h);
    // the form may offer "Propose change" (with its Reason) before saving; otherwise the server refuses the normal save with 409
    const early = button(el, /^Propose change$/);
    if (!field(el, /^Reason/) && early && !early.disabled) {
      early.click();
      await settle(h);
      none(http, `${PM_URL}/pm2/proposals`, 'POST');
    }
    if (!field(el, /^Reason/)) {
      saveButton(el)!.click();
      await settle(h);
      (await request(http, `${PM_URL}/pm2`, 'PUT', h)).flush(refused(409, 'pm_proposal_required',
        'These attributes of a regulated PM change only through an approved proposal: hardMaxValue.', { attributes: ['hardMaxValue'] }), conflict);
      await settle(h);
    }
    fill(el, /^Reason/, 'Authority bulletin QA-7 extends the interval');
    await settle(h);
    button(el, /^Propose change$/)!.click();
    await settle(h);
    const post = await request(http, `${PM_URL}/pm2/proposals`, 'POST', h);
    expect((post.request.body as { schedule: { hardMaxValue: number } }).schedule.hardMaxValue).toBe(18);
    http.expectNone((r) => r.method === 'PUT' && path(r) === `${PM_URL}/pm2`);
  });

  it('PMS15_AC5_GivenSeasonMonths_WhenAprilAndMayAreTicked_ThenTheSaveSendsThemAndAServerRefusalShowsAtTheSeason', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/pm1/edit', { [`${PM_URL}/pm1`]: PM({ state: 'draft', allowedTransitions: ['edit', 'activate', 'retire'] }) });
    const group = [...el.querySelectorAll('fieldset')].find((fs) => /Season/i.test(text(fs.querySelector('legend'))));
    expect(group, 'a Season months group').toBeTruthy();
    expect(group!.querySelectorAll('input[type="checkbox"]').length).toBe(12);
    tickBox(group!, /^Apr/);
    tickBox(group!, /^May/);
    await settle(h);
    saveButton(el)!.click();
    await settle(h);
    const put = await request(http, `${PM_URL}/pm1`, 'PUT', h);
    expect([...(put.request.body as { schedule: { seasonMonths: number[] } }).schedule.seasonMonths].sort((a, b) => a - b)).toEqual([4, 5]);
    put.flush(problem({ seasonMonths: ['The season (Apr to May) cannot meet the hard maximum, which falls in November.'] }), unprocessable);
    await settle(h);
    expect(text(group!.parentElement)).toContain('The season (Apr to May) cannot meet the hard maximum, which falls in November.');
  });

  it('PMS07_AC4_GivenTwoTriggers_WhenTheSecondIsRemoved_ThenTheSaveKeepsOnlyTheFirstActive', async () => {
    const http = bed();
    signInAs(ALL);
    const two = PM({ triggers: [TRIGGER('t1', 1, CAL()), TRIGGER('t2', 2, CAL({ intervalN: 6, intervalUnit: 'weeks', anchorDate: '2026-11-09', anchorDayOfMonth: null }))] });
    const { el, h } = await open(http, '/scheduling/pm/pm1/edit', { [`${PM_URL}/pm1`]: two });
    const rows = triggerRows(el).filter((r) => button(r, /^Remove$/));
    expect(rows.length, 'one row per trigger with Remove').toBe(2);
    button(rows[1], /^Remove$/)!.click();
    await settle(h);
    const confirm = document.querySelector('[role="dialog"], dialog');
    if (confirm && button(confirm, /^Remove/)) button(confirm, /^Remove/)!.click();
    await settle(h);
    saveButton(el)!.click();
    await settle(h);
    const put = await request(http, `${PM_URL}/pm1`, 'PUT', h);
    const triggers = (put.request.body as { schedule: { triggers: { id: string | null; active: boolean | null }[] } }).schedule.triggers;
    expect(triggers.filter((t) => t.active !== false).map((t) => t.id)).toEqual(['t1']);
  });

  it('PMS07_AC5_GivenOneTrigger_WhenItIsRemoved_ThenTheRemovalIsRefusedAndNothingIsSaved', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/pm1/edit', { [`${PM_URL}/pm1`]: PM() });
    const remove = triggerRows(el).map((r) => button(r, /^Remove$/)).find(Boolean);
    expect(remove, 'Remove on the trigger row').toBeTruthy();
    if (remove!.disabled) {
      expect(describedText(remove!, el) + ' ' + text(el), 'the reason is named').toMatch(/at least one (active )?trigger/i);
      return;
    }
    remove!.click();
    await settle(h);
    saveButton(el)?.click();
    await settle(h);
    const puts = http.match((r) => r.method === 'PUT' && path(r) === `${PM_URL}/pm1`);
    for (const p of puts) p.flush(problem({ triggers: ['Add at least one active trigger.'] }), unprocessable);
    await settle(h);
    expect(text(el)).toMatch(/at least one (active )?trigger/i);
  });
});

// ================================================================================================ scr-pm-detail

const detailOf = (pm: ReturnType<typeof PM>) => ({ [`${PM_URL}/${pm.id}`]: pm });

/** Clicks a tab (role tab or a tab button) when the page has one; panels drawn on one page need no click. */
async function openTab(el: HTMLElement, h: { detectChanges(): void }, name: RegExp): Promise<void> {
  const t = [...el.querySelectorAll('[role="tab"], button')].find((x) => name.test(text(x))) as HTMLElement | undefined;
  if (t) {
    t.click();
    await settle(h);
  }
}

const ACTIONS: [string, RegExp][] = [
  ['edit', /^Edit$/], ['activate', /^Activate$/], ['propose', /^Propose change$/], ['suspend', /^Suspend$/], ['resume', /^Resume$/], ['retire', /^Retire$/],
];

describe('scr-pm-detail (PmDetail, PMS-03, 09, 13, 14)', () => {
  it('PMS03_AC1_GivenARegulatedPm_WhenOpened_ThenHeaderStateRegulatedHardMaximumCitationVersionAndLatestAllowedWithTheZone', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/pm/pm2', detailOf(REG()));
    expect(text(el.querySelector('h1'))).toContain('PM-000019');
    expect(text(el.querySelector('h1'))).toContain('Annual pressure vessel inspection');
    expect(text(el)).toMatch(/Active/);
    expect(text(el)).toMatch(/Regulated/);
    expect(text(el)).toContain(CITATION);
    expect(text(el)).toMatch(/12 months/);
    expect(text(el)).toMatch(/\bv2\b|Version 2/);
    expect(text(el)).toMatch(/Latest allowed|Hard maximum/);
    expect(text(el)).toMatch(date('2027-03-10'));
    expect(text(el)).toMatch(CHICAGO);
  });

  it('PMS09_AC1_GivenTwoInstances_WhenTheInstancesTabOpens_ThenOneRowPerAssetWithNextDueLatestAllowedStateAndTheZone', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/pm2', detailOf(REG()));
    for (const t of [/^Overview/, /^Instances/, /^Versions/]) expect([...el.querySelectorAll('[role="tab"], a, button')].some((x) => t.test(text(x))), `tab ${t}`).toBe(true);
    await openTab(el, h, /^Instances/);
    const b1 = rowOf(el, 'AST-000310')!;
    const b2 = rowOf(el, 'AST-000311')!;
    expect(b1, 'Boiler B-1 row').toBeTruthy();
    expect(b2, 'Boiler B-2 row').toBeTruthy();
    expect(text(b1)).toMatch(date('2027-03-01'));
    expect(text(b1)).toMatch(date('2027-03-10'));
    expect(text(b2)).toMatch(date('2026-11-20'));
    expect(text(b2)).toMatch(/Due soon/i);
    const table = b1.closest('table');
    expect(text(table?.querySelector('thead')) + ' ' + text(b1)).toMatch(CHICAGO);
  });

  it('PMS13_AC4_GivenTwoVersions_WhenTheVersionsTabOpens_ThenV1StaysViewableWithItsEffectiveDate', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/pm2', detailOf(REG()));
    await openTab(el, h, /^Versions/);
    const v1 = [...el.querySelectorAll('tbody tr')].find((r) => /\bv1\b|^1\b/.test(text(r)) && text(r).includes('Initial version'));
    expect(v1, 'version 1 row').toBeTruthy();
    expect(text(v1)).toMatch(date('2026-03-01'));
    expect([...el.querySelectorAll('tbody tr')].some((r) => /\bv2\b/.test(text(r)) || date('2026-10-05').test(text(r)))).toBe(true);
  });

  it('PMS13_GivenAllowedTransitions_WhenOpened_ThenEachActionIsEnabledOnlyWhenTheServerAllowsIt', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/pm/pm1', detailOf(PM({ allowedTransitions: ['edit', 'suspend'] })));
    enabled(controls(el, /^Edit$/)[0], 'Edit');
    enabled(controls(el, /^Suspend$/)[0], 'Suspend');
    for (const [, name] of ACTIONS.filter(([k]) => !['edit', 'suspend'].includes(k))) {
      for (const c of controls(el, name)) expect(isOff(c), `${name} is not enabled`).toBe(true);
    }
    const edit = controls(el, /^Edit$/)[0];
    if (edit.tagName === 'A') expect(edit.getAttribute('href')).toBe('/scheduling/pm/pm1/edit');
  });

  it('PMS01_AC6_GivenNoTransitionsForTheCaller_WhenOpened_ThenEditAndSuspendAreDisabledWithAReasonAndNothingIsSent', async () => {
    const http = bed();
    signInAs(['scheduling.view']);
    const { el } = await open(http, '/scheduling/pm/pm1', detailOf(PM({ allowedTransitions: [] })));
    disabledWithReason(el, controls(el, /^Edit$/)[0], 'Edit');
    disabledWithReason(el, controls(el, /^Suspend$/)[0], 'Suspend');
    http.expectNone((r) => r.method !== 'GET');
  });

  it('PMS13_GivenADraftRegulatedPmByItsAuthor_WhenActivate_ThenPostsActivateWithRowVersionAndShowsTheSeparationRefusal', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/pm2', detailOf(REG({ state: 'draft', createdBy: 'u-me', allowedTransitions: ['edit', 'activate', 'retire'] })));
    const activate = controls(el, /^Activate$/)[0];
    enabled(activate, 'Activate');
    activate.click();
    await settle(h);
    const confirm = document.querySelector('[role="dialog"], dialog');
    if (confirm && button(confirm, /^Activate/)) button(confirm, /^Activate/)!.click();
    await settle(h);
    const post = await request(http, `${PM_URL}/pm2/activate`, 'POST', h);
    expect(post.request.body).toEqual({ rowVersion: 9 });
    post.flush(refused(403, 'pm_separation_of_duties', 'A different person with approval rights must activate this regulated PM: you wrote it.'), forbidden);
    await settle(h);
    expect(text(document.body)).toContain('A different person with approval rights must activate this regulated PM: you wrote it.');
  });

  it('PMS14_GivenARetiredPm_WhenOpened_ThenItIsReadOnlyNoActionIsEnabled', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/pm/pm1', detailOf(PM({ state: 'retired', allowedTransitions: [], instances: [INSTANCE({ state: 'retired', nextDueLocalDate: null, effectiveDueLocalDate: null })] })));
    expect(text(el)).toMatch(/Retired/);
    for (const [, name] of ACTIONS) for (const c of controls(el, name)) expect(isOff(c), `${name} on a Retired PM`).toBe(true);
    expect(el.querySelector('form[data-ww-form="pm-form"]')).toBeNull();
  });
});

// ================================================================================================ scr-pm-suspend (PmSuspendDialog, from the detail)

const DIALOG_KEYS = ['pm-suspend', 'pm-resume', 'pm-retire'];

async function openDialog(el: HTMLElement, h: { detectChanges(): void }, action: RegExp): Promise<HTMLFormElement> {
  controls(el, action)[0]!.click();
  await settle(h);
  return form(el, ...DIALOG_KEYS);
}

/** The reason: a reason list (mockup) and/or a text; returns what the body must contain. */
function giveReason(f: HTMLFormElement, words: string): RegExp {
  const r = field(f, /^Reason/)!;
  expect(r, 'a Reason field').toBeTruthy();
  if (r.tagName === 'SELECT') {
    const o = [...(r as HTMLSelectElement).options].find((x) => x.value && !/^choose/i.test(text(x)))!;
    set(r, o.value);
    const more = f.querySelector('textarea') as HTMLTextAreaElement | null;
    if (more) set(more, words);
    return new RegExp(`${text(o).replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}|${o.value}`);
  }
  set(r, words);
  return new RegExp(words);
}

/** The dialog's button: in the form, else in its dialog container (MatDialog actions), else the form's submit button. */
const submitOf = (f: HTMLFormElement, name: RegExp) =>
  (buttons(f, name).pop() ?? buttons(f.closest('[role="dialog"], dialog, .cdk-overlay-pane, mat-dialog-container') ?? f, name).pop()
    ?? (f.querySelector('button[type="submit"]') as HTMLButtonElement));

describe('scr-pm-suspend (PmSuspendDialog, PMS-14)', () => {
  it('PMS14_AC1_GivenSuspend_WhenNoReason_ThenNothingIsSentAndWithAReasonAndEndDatePostsSuspend', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/pm1', detailOf(PM()));
    let f = await openDialog(el, h, /^Suspend$/);
    submitOf(f, /^Suspend/).click();
    await settle(h);
    none(http, `${PM_URL}/pm1/suspend`, 'POST');
    f = form(el, ...DIALOG_KEYS);
    const want = giveReason(f, 'Plant shutdown for the boiler refit');
    fill(f, /^(Resume on|End date|Until)/, '2027-01-04');
    await settle(h);
    submitOf(form(el, ...DIALOG_KEYS), /^Suspend/).click();
    await settle(h);
    const post = await request(http, `${PM_URL}/pm1/suspend`, 'POST', h);
    const body = post.request.body as { reason: string; until: string | null; rowVersion: number };
    expect(body.reason).toMatch(want);
    expect(body.until).toBe('2027-01-04');
    expect(body.rowVersion).toBe(4);
    post.flush(PM({ state: 'suspended', suspendCause: 'manual', suspendReasonText: body.reason, suspendUntil: '2027-01-04', rowVersion: 5, allowedTransitions: ['edit', 'propose', 'resume', 'retire'] }));
    await settle(h);
    expect(text(el)).toMatch(/Suspended/);
  });

  it('PMS14_GivenASuspendedPm_WhenResume_ThenPostsResumeWithRowVersion', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/pm1', detailOf(PM({ state: 'suspended', suspendCause: 'manual', suspendReasonText: 'Plant shutdown', allowedTransitions: ['edit', 'propose', 'resume', 'retire'] })));
    const f = await openDialog(el, h, /^Resume$/);
    submitOf(f, /^Resume/).click();
    await settle(h);
    const post = await request(http, `${PM_URL}/pm1/resume`, 'POST', h);
    expect((post.request.body as { rowVersion: number }).rowVersion).toBe(4);
  });

  it('PMS14_AC4_GivenOpenOrdersAndAClock_WhenRetire_ThenConfirmStaysDisabledUntilEveryRowIsDecidedAndTheDecisionsArePosted', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/pm1', detailOf(PM()));
    controls(el, /^Retire$/)[0]!.click();
    await settle(h);
    (await request(http, `${PM_URL}/pm1/retire-check`, 'GET', h)).flush({
      items: [
        { itemType: 'work_order', itemId: 'w1', label: 'WO-2026-000455 Quarterly lube, transfer pumps', status: 'open' },
        { itemType: 'clock', itemId: 'c1', label: 'Leak repair window on WO-2026-000455', status: 'running' },
      ],
      needsApprovedProposal: false,
    });
    await settle(h);
    const f = form(el, ...DIALOG_KEYS);
    const confirm = () => submitOf(form(el, ...DIALOG_KEYS), /^(Retire PM schedule|Confirm|Retire)$/);
    giveReason(f, 'Asset replaced by AST-000150');
    await settle(h);
    expect(confirm().disabled, 'Confirm before any decision').toBe(true);
    const row = (needle: string) => [...form(el, ...DIALOG_KEYS).querySelectorAll('tr, li, fieldset')].filter((r) => text(r).includes(needle)).pop() as HTMLElement;
    const decide = (r: HTMLElement, what: RegExp) => {
      const sel = r.querySelector('select') as HTMLSelectElement | null;
      if (sel) {
        const o = [...sel.options].find((x) => what.test(x.value) || what.test(text(x)))!;
        set(sel, o.value);
        return;
      }
      const label = [...r.querySelectorAll('label')].find((l) => what.test(text(l)))!;
      const input = (label.getAttribute('for') ? r.ownerDocument.getElementById(label.getAttribute('for')!) : label.querySelector('input')) as HTMLInputElement;
      input.click();
    };
    decide(row('WO-2026-000455 Quarterly'), /^cancel/i);
    await settle(h);
    expect(confirm().disabled, 'Confirm with one row undecided').toBe(true);
    decide(row('Leak repair window'), /^keep/i);
    await settle(h);
    expect(confirm().disabled, 'Confirm once every row is decided').toBe(false);
    confirm().click();
    await settle(h);
    const post = await request(http, `${PM_URL}/pm1/retire`, 'POST', h);
    const body = post.request.body as { reason: string; decisions: { itemType: string; itemId: string; decision: string }[]; rowVersion: number };
    expect(body.reason.length).toBeGreaterThan(0);
    expect(body.rowVersion).toBe(4);
    expect([...body.decisions].sort((a, b) => a.itemId.localeCompare(b.itemId))).toEqual([
      { itemType: 'clock', itemId: 'c1', decision: 'keep' },
      { itemType: 'work_order', itemId: 'w1', decision: 'cancel' },
    ]);
  });

  it('PMS14_AC4_GivenTheServerNamesUndecidedItems_WhenRetireIsRefused_ThenTheMessageShows', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/pm1', detailOf(PM()));
    controls(el, /^Retire$/)[0]!.click();
    await settle(h);
    (await request(http, `${PM_URL}/pm1/retire-check`, 'GET', h)).flush({ items: [], needsApprovedProposal: false });
    await settle(h);
    const f = form(el, ...DIALOG_KEYS);
    giveReason(f, 'No longer required');
    await settle(h);
    submitOf(form(el, ...DIALOG_KEYS), /^(Retire PM schedule|Confirm|Retire)$/).click();
    await settle(h);
    (await request(http, `${PM_URL}/pm1/retire`, 'POST', h)).flush(refused(409, 'pm_retire_decisions_required', 'Decide what happens to every open work order and clock of this PM first.', {
      items: [{ itemType: 'work_order', itemId: 'w7', label: 'WO-2026-000470 Quarterly lube', status: 'open' }],
    }), conflict);
    await settle(h);
    expect(text(document.body)).toContain('Decide what happens to every open work order and clock of this PM first.');
    expect(text(document.body)).toContain('WO-2026-000470');
  });

  it('PMS14_AC5_GivenARegulatedPm_WhenRetire_ThenNeedsAnApprovedRetireProposalAndProposeRetirePostsAProposalWithRetireReason', async () => {
    const http = bed();
    signInAs(ALL);
    const reg = REG();
    const { el, h } = await open(http, '/scheduling/pm/pm2', detailOf(reg));
    controls(el, /^Retire$/)[0]!.click();
    await settle(h);
    (await request(http, `${PM_URL}/pm2/retire-check`, 'GET', h)).flush({ items: [], needsApprovedProposal: true });
    await settle(h);
    expect(text(document.body)).toMatch(/needs an approved (retire )?proposal/i);
    const f = form(el, ...DIALOG_KEYS);
    for (const b of buttons(f, /^(Retire PM schedule|Confirm|Retire)$/)) expect(b.disabled, 'direct retire of a regulated PM').toBe(true);
    giveReason(f, 'Vessel removed from service');
    await settle(h);
    const pr = button(form(el, ...DIALOG_KEYS), /^Propose retire$/) ?? button(document.body, /^Propose retire$/);
    expect(pr, 'Propose retire').toBeTruthy();
    pr!.click();
    await settle(h);
    const post = await request(http, `${PM_URL}/pm2/proposals`, 'POST', h);
    const body = post.request.body as { schedule: { name: string; hardMaxValue: number; regulated: boolean }; reason: string; rowVersion: number };
    expect(body.reason).toMatch(/^Retire: \S/);
    expect(body.rowVersion).toBe(9);
    expect(body.schedule.name).toBe(reg.name);
    expect(body.schedule.hardMaxValue).toBe(12);
    expect(body.schedule.regulated).toBe(true);
    none(http, `${PM_URL}/pm2/retire`, 'POST');
  });
});

// ================================================================================================ scr-pm-change-review

const PROPOSALS = '/api/v1/scheduling/pm/proposals';
const snap = (o: Record<string, unknown>) => ({ number: 'PM-000019', state: 'active', version: 2, input: { name: 'Annual pressure vessel inspection', regulated: true, hardMaxValue: 12, hardMaxUnit: 'months', sourceCitation: CITATION, ...o } });
const PROPOSAL = (o: Record<string, unknown> = {}) => ({
  id: 'cp1', pmScheduleId: 'pm2', pmNumber: 'PM-000019', pmName: 'Annual pressure vessel inspection', state: 'proposed', baseVersion: 2, proposedBy: 'u-pat',
  proposedByName: 'Pat Planner', proposedAt: '2026-11-03T16:12:00Z', reason: 'Insurer asked for a tighter limit after the 2026 audit.', effectiveDate: null,
  current: snap({}), proposed: snap({ hardMaxValue: 18 }), changedAttributes: ['hardMaxValue'], decidedBy: null, decidedByName: null, decidedAt: null, decisionReason: null,
  affectedOpenOrders: 1, rowVersion: 1, ...o,
});

describe('scr-pm-change-review (PmChangeReview, PMS-13)', () => {
  it('PMS13_AC2_GivenAProposal_WhenTheQueueOpens_ThenWaitingAndDecidedAndARowLinkingToTheProposal', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/pm/changes', { [PROPOSALS]: { items: [PROPOSAL()] } });
    expect(text(el)).toMatch(/Waiting/);
    expect(text(el)).toMatch(/Decided/);
    const r = rowOf(el, 'PM-000019')!;
    expect(r, 'proposal row').toBeTruthy();
    expect(text(r)).toContain('Pat Planner');
    expect([...r.querySelectorAll('a[href]')].some((a) => a.getAttribute('href') === '/scheduling/pm/changes/cp1')).toBe(true);
  });

  it('PMS13_AC4_GivenAnotherPersonsProposal_WhenOpened_ThenSideBySideCurrentAndProposedReasonProposerAndApprovePostsDecide', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/changes/cp1', { [`${PROPOSALS}/cp1`]: PROPOSAL(), [PROPOSALS]: { items: [PROPOSAL()] } });
    const table = [...el.querySelectorAll('table')].find((t) => /Current/.test(text(t.querySelector('thead'))) && /Proposed/.test(text(t.querySelector('thead'))));
    expect(table, 'a Current / Proposed table').toBeTruthy();
    const heads = [...table!.querySelectorAll('thead th')].map((th) => text(th));
    const [, cur, pro] = inAnyOrder(heads, [/^Attribute/, /^Current/, /^Proposed/]);
    const row = [...table!.querySelectorAll('tbody tr')].find((r) => /18/.test(text(r)))!;
    expect(row, 'the changed attribute row').toBeTruthy();
    expect(text(row.querySelectorAll('td, th')[cur])).toMatch(/\b12\b/);
    expect(text(row.querySelectorAll('td, th')[pro])).toMatch(/\b18\b/);
    expect(text(el)).toContain('Insurer asked for a tighter limit after the 2026 audit.');
    expect(text(el)).toContain('Pat Planner');
    const approve = controls(el, /^Approve/)[0];
    enabled(approve, 'Approve');
    approve.click();
    await settle(h);
    const ok = document.querySelector('[role="dialog"], dialog');
    if (ok && button(ok, /^Approve/)) button(ok, /^Approve/)!.click();
    await settle(h);
    const post = await request(http, `${PROPOSALS}/cp1/decide`, 'POST', h);
    expect((post.request.body as { approve: boolean }).approve).toBe(true);
  });

  it('PMS13_AC5_GivenReject_WhenNoReason_ThenNothingIsSentAndWithADecisionNotePostsRejectWithTheReason', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/changes/cp1', { [`${PROPOSALS}/cp1`]: PROPOSAL(), [PROPOSALS]: { items: [PROPOSAL()] } });
    controls(el, /^Reject/)[0]!.click();
    await settle(h);
    none(http, `${PROPOSALS}/cp1/decide`, 'POST');
    const f = form(el, 'pm-change-review');
    fill(f, /^(Decision note|Reason)/, 'Keep 12 months until the insurer confirms in writing');
    await settle(h);
    controls(document.body, /^Reject/).pop()!.click();
    await settle(h);
    const post = await request(http, `${PROPOSALS}/cp1/decide`, 'POST', h);
    expect(post.request.body).toEqual({ approve: false, reason: 'Keep 12 months until the insurer confirms in writing' });
  });

  it('PMS13_AC3_GivenTheProposer_WhenOpened_ThenApproveIsDisabledWithYouProposedThisChangeAndWithdrawPostsWithdraw', async () => {
    const http = bed();
    signInAs(ALL, 'u-pat');
    const { el, h } = await open(http, '/scheduling/pm/changes/cp1', { [`${PROPOSALS}/cp1`]: PROPOSAL(), [PROPOSALS]: { items: [PROPOSAL()] } });
    const why = disabledWithReason(el, controls(el, /^Approve/)[0], 'Approve');
    expect(why).toContain('You proposed this change');
    const w = controls(el, /^Withdraw/)[0];
    enabled(w, 'Withdraw');
    w.click();
    await settle(h);
    const ok = document.querySelector('[role="dialog"], dialog');
    if (ok && button(ok, /^Withdraw/)) button(ok, /^Withdraw/)!.click();
    await settle(h);
    await request(http, `${PROPOSALS}/cp1/withdraw`, 'POST', h);
    none(http, `${PROPOSALS}/cp1/decide`, 'POST');
  });

  it('PMS13_AC3_GivenTheServerRefusesTheOwnApproval_WhenItAnswers403_ThenTheMessageShows', async () => {
    const http = bed();
    signInAs(ALL, 'u-other-approver');
    const { el, h } = await open(http, '/scheduling/pm/changes/cp1', { [`${PROPOSALS}/cp1`]: PROPOSAL(), [PROPOSALS]: { items: [PROPOSAL()] } });
    controls(el, /^Approve/)[0]!.click();
    await settle(h);
    const ok = document.querySelector('[role="dialog"], dialog');
    if (ok && button(ok, /^Approve/)) button(ok, /^Approve/)!.click();
    await settle(h);
    (await request(http, `${PROPOSALS}/cp1/decide`, 'POST', h)).flush(refused(403, 'pm_separation_of_duties', 'A different person must decide this change: you proposed it.'), forbidden);
    await settle(h);
    expect(text(document.body)).toContain('A different person must decide this change: you proposed it.');
  });

  it('PMS13_AC5_GivenARejectedProposal_WhenOpened_ThenTheDecisionShowsAndItCannotBeApprovedAgain', async () => {
    const http = bed();
    signInAs(ALL);
    const rejected = PROPOSAL({ state: 'rejected', decidedBy: 'u-sam', decidedByName: 'Sam Supervisor', decidedAt: '2026-11-03T20:30:00Z', decisionReason: 'Keep 12 months until the insurer confirms' });
    const { el } = await open(http, '/scheduling/pm/changes/cp1', { [`${PROPOSALS}/cp1`]: rejected, [PROPOSALS]: { items: [rejected] } });
    expect(text(el)).toMatch(/Rejected/);
    expect(text(el)).toContain('Keep 12 months until the insurer confirms');
    for (const c of [...controls(el, /^Approve/), ...controls(el, /^Reject/)]) expect(isOff(c), 'no decision on a decided proposal').toBe(true);
    http.expectNone((r) => r.method !== 'GET');
  });
});
