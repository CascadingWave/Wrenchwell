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
import { PmLookahead } from './pm-lookahead';

/**
 * Run 4 R4b frontend (QA, red first: the new fields, panel, tab and buttons do not exist yet, so failing assertions are the expected red).
 * Contract: brief qa_r4b, forks r4_forks.md K52, K53, K57-K62; PmR4Contracts.cs, PmContracts.cs (PmScheduleInput/View gain parentPmScheduleId,
 * parentPmNumber, exclusionRoll, partLines, importBatchId), PmGenerationContracts.cs (PmCycleFact). API (all /api/v1, camelCase):
 * GET /scheduling/pm/{id}/meter-forecast -> { items: PmMeterForecast[] }; GET /scheduling/pm/parts-forecast?days= -> PmPartsForecast;
 * GET /scheduling/pm/export?<list filters> -> text/csv (scheduling.export); POST /scheduling/pm/cycles/{cycleId}/skip-group { reason } ->
 * PmScheduleView (dialog data-ww-form="pm-skip-group"); the PM form keeps data-ww-form="pm-form" and its trigger editor "pm-trigger".
 * Mockups (the only UI source): scr-pm-form, scr-pm-detail (section/tab "Meter forecast"; Cycles tab), scr-pm-lookahead ("Parts forecast"),
 * scr-pm-list ("Import CSV"). Spec: PM 5.2, 5.3, 5.4, 7.10, 7.11, 7.12, 10.
 * ACs: PMS-04 AC2 (forecast labelled, never the due test), PMS-05 (event code from the allow-list only), PMS-08 AC3 (skip a task group; parent
 * PM on the form), PMS-17 AC1 (90-day demand; stock "Not tracked", never zero), PMS-18 (export with the list filters; import link), PLN-08
 * (exclusion roll on the form), PMS-20 (flagged readings count on the panel).
 * Mockup-vs-contract differences resolved here (one line each):
 * - form: the mockup draws only the "Add trigger: Calendar / Meter / Event" choice and no meter or event fields; per F30-F35 the binding fields
 *   (meter, interval, count from, lead value, suppress while open; event code) are asserted inside the trigger editor (nearest section).
 * - form: the mockup has no parent PM, exclusion roll or part lines; asserted in the form by label (parent "Parent PM", roll by its legend or
 *   label naming the exclusion / closed day, part lines in a section whose legend or heading starts "Parts").
 * - detail: the mockup draws "Meter forecast" as a tab; spec 10 puts the panel in the Triggers tab: either tab is opened, the panel is found by
 *   its meter name.
 * - detail meter forecast: the mockup shows "+/- 3 days" and a confidence line; the contract has neither: not asserted.
 * - look-ahead parts tab: mockup columns Part / Needed by / Qty needed / On hand / Shortfall; contract itemCode / description / unit / quantity /
 *   cycles / firstDue with stock "not_tracked": the contract values are asserted; "On hand" reads "Not tracked"; no shortfall is asserted
 *   (there is no stock to compare).
 * - list: mockup "Import CSV" (link, no Export on the list mockup; the look-ahead mockup has "Download CSV"); spec 10 "Import" and
 *   "Export CSV": either wording is accepted.
 * QA assumptions (one line each):
 * - the trigger kind is a select labelled Kind / Trigger kind / Add trigger, or radios labelled Calendar / Meter / Event in the editor.
 * - the meter choices come from GET /assets/{assetId}/meters of the PM's asset targets (AssetMeters.meters[]; contract gap: no PM-specific
 *   meter lookup is named).
 * - trigger params keys may be camelCase (meterId, intervalValue, countFrom, leadValue, suppressWhileOpen, eventCode) or the spec's snake_case
 *   (meter_id, interval_value, ...): both are accepted (contract gap: PmTriggerInput.Params is an untyped JsonObject).
 * - parent PM candidates come from GET /scheduling/pm (PmScheduleSummary.regulated) and exclude the PM itself and regulated PMs.
 * - a "consolidated child cycle with an open parent order" = PmCycleFact outcome "consolidated", a workOrderId and no completedLocalDate on a
 *   PM with parentPmScheduleId (contract gap: the fact carries neither consolidatedIntoCycleId nor the parent order's state).
 * - the meter history link is /assets/{assetId}/meters/{meterId} (assetId from the PM instance; contract gap: PmMeterForecast has no assetId).
 * - "disabled with a reason" = disabled (or aria-disabled) and aria-describedby names an element with text (UX1 rule 9.4); an absent control
 *   is accepted where the permission is missing.
 */

const SITE = { id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const ALL = ['scheduling.view', 'scheduling.create', 'scheduling.edit', 'scheduling.approve', 'scheduling.suspend', 'scheduling.administer', 'scheduling.generate',
  'scheduling.export', 'meters.view'];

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

async function pump(http: HttpTestingController, table: Record<string, unknown>, rounds = 8): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) r.flush(table[path(r.request)] as object);
    for (const r of http.match((x) => x.method === 'POST' && path(x) === PREVIEW)) r.flush({ siteTimeZone: 'America/Chicago', dues: [] });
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

type Control = HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement;

/** Every control labelled by a matching label (for= or wrapped). */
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

/** A group of radios whose legend (or aria-label) matches. */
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

/** Picks `value` in a select labelled `label`, else in a radio group whose legend matches; option matched by value or by its text. */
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

/** The value chosen in a select or radio group (the option's value). */
function chosen(root: ParentNode, label: RegExp): string | null {
  const s = selectField(root, label);
  if (s) return s.value;
  return radioGroup(root, label).find((x) => x.checked)?.value ?? null;
}

function describedText(c: HTMLElement, root: ParentNode): string {
  const ids = (c.getAttribute('aria-describedby') ?? '').split(/\s+/).filter(Boolean);
  return ids.map((id) => text(root.querySelector(`[id="${id}"]`) ?? c.ownerDocument.getElementById(id))).join(' ');
}

function enabled(c: HTMLElement | undefined | null, what: string): void {
  expect(c, `${what} is shown`).toBeTruthy();
  expect(isOff(c!), `${what} is enabled`).toBe(false);
}

/** Absent, or disabled with a reason. */
function notOffered(root: ParentNode, c: HTMLElement | undefined | null, what: string): void {
  if (!c) return;
  expect(isOff(c), `${what} is not enabled`).toBe(true);
  expect(describedText(c, root).length, `${what} names its reason`).toBeGreaterThan(0);
}

function maybeForm(root: ParentNode, key: string): HTMLFormElement | null {
  return (root.querySelector(`form[data-ww-form="${key}"]`) ?? document.querySelector(`form[data-ww-form="${key}"]`)) as HTMLFormElement | null;
}

function form(root: ParentNode, key: string): HTMLFormElement {
  const f = maybeForm(root, key);
  if (!f) throw new Error(`no form ${key}`);
  return f;
}

const submitOf = (f: HTMLFormElement, name: RegExp) =>
  (buttons(f, name).pop() ?? buttons(f.closest('[role="dialog"], dialog, .cdk-overlay-pane') ?? f, name).pop()
    ?? (f.querySelector('button[type="submit"]') as HTMLButtonElement));

const date = (iso: string) => {
  const [y, m, d] = iso.split('-').map(Number);
  const mon = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'][m - 1];
  return new RegExp(`${iso}|\\b${d} ${mon} ${y}\\b`);
};

const rowOf = (root: ParentNode, needle: string) =>
  ([...root.querySelectorAll('tbody tr, li, .ww-card')].filter((r) => text(r).includes(needle)).sort((a, b) => text(a).length - text(b).length)[0] as HTMLElement | undefined);

/** The smallest element whose text holds every `must` and none of `mustNot`. */
function cardWith(root: ParentNode, must: (string | RegExp)[], mustNot: string[] = []): HTMLElement | undefined {
  const ok = (t: string) => must.every((m) => (typeof m === 'string' ? t.includes(m) : m.test(t))) && mustNot.every((n) => !t.includes(n));
  return ([...root.querySelectorAll('*')] as HTMLElement[]).filter((e) => ok(text(e))).sort((a, b) => text(a).length - text(b).length)[0];
}

/** A trigger param by its camelCase or snake_case key. */
const p = (params: Record<string, unknown> | null | undefined, camel: string, snake: string) => params?.[camel] ?? params?.[snake];

// ------------------------------------------------------------------------------------------------ fixtures (synthetic)

const PM_URL = '/api/v1/scheduling/pm';
const PREVIEW = `${PM_URL}/preview`;
const CY_URL = `${PM_URL}/cycles`;
const WS_URL = `${PM_URL}/worker-status`;
const LA_URL = `${PM_URL}/lookahead`;
const PF_URL = `${PM_URL}/parts-forecast`;
const EXPORT_URL = `${PM_URL}/export`;
const METERS_A1 = '/api/v1/assets/a1/meters';

const EVENT_CODES = ['asset_status_changed', 'work_order_completed', 'checklist_step_failed', 'request_converted'];

const CAL = (o: Record<string, unknown> = {}) => ({
  intervalN: 1, intervalUnit: 'months', mode: 'fixed', anchorDate: '2026-11-16', anchorDayOfMonth: 16, weekdays: null, nthWeekday: null, nthWeekdayDay: null,
  windowMinDays: null, windowMaxDays: null, ...o,
});
const TARGET = (o: Record<string, unknown> = {}) => ({
  id: 'tg1', targetType: 'asset', assetId: 'a1', assetLabel: 'CWP-01 Cooling water pump 1', assetClassId: null, assetClassName: null, locationId: null, locationName: null,
  siteId: 's1', siteName: 'Northgate Plant', ...o,
});
const INSTANCE = (o: Record<string, unknown> = {}) => ({
  id: 'i1', assetId: 'a1', assetLabel: 'CWP-01 Cooling water pump 1', siteId: 's1', siteTzId: 'America/Chicago', state: 'waiting', nextDueLocalDate: '2026-11-16',
  hardMaxDueLocalDate: null, effectiveDueLocalDate: '2026-11-16', lastCompletionLocalDate: '2026-10-16', cycleCounter: 3, openOrderCount: 0, ...o,
});
const PART = (o: Record<string, unknown> = {}) => ({ id: 'pl1', lineNo: 1, itemCode: 'GR-200', description: 'Grease cartridge', quantity: 1, unit: 'each', ...o });

function PM(o: Record<string, unknown> = {}) {
  return {
    id: 'pm1', number: 'PM-000012', name: 'Quarterly lube, cooling water pumps', description: null, state: 'draft', kind: 'maintenance', workOrderTypeId: 't-pm',
    priorityId: 'p-routine', checklistTemplateId: 'ck1', checklistTemplateVersion: 3, workOrderTemplateId: null, procedureRevision: 'Rev A', estimatedHours: 1.5,
    assigneeTeamId: null, leadTimeDays: 14, autoApprove: 'follow_type', openOrderPolicy: 'create_new', seasonMonths: null, activeFrom: null, activeTo: null, regulated: false,
    hardMaxValue: null, hardMaxUnit: null, earliestAllowedValue: null, earliestAllowedUnit: null, sourceCitation: null, intervalEffectiveDate: null, hardMaxAction: 'block',
    earlyCompletionRule: 'from_previous_due', modeFloating: false, suspendCause: null, suspendReasonText: null, suspendUntil: null, version: 1, createdBy: 'u-pat',
    rowVersion: 4, targets: [TARGET()], triggers: [{ id: 't1', kind: 'calendar', sequence: 1, calendar: CAL(), params: null, active: true }],
    instances: [INSTANCE()], versions: [], proposals: [], allowedTransitions: ['edit', 'activate', 'retire'],
    parentPmScheduleId: null, parentPmNumber: null, exclusionRoll: 'forward', partLines: [], importBatchId: null, ...o,
  };
}

const SUMMARY = (o: Record<string, unknown> = {}) => ({
  id: 'pm1', number: 'PM-000012', name: 'Quarterly lube, cooling water pumps', state: 'draft', kind: 'maintenance', regulated: false, targetCount: 1,
  triggerSummary: 'Every 1 month (fixed)', nextDue: '2026-11-16', latestAllowed: null, nextDueTimeZone: 'America/Chicago', openOrders: 0, ...o,
});
const LIST = {
  items: [
    SUMMARY(),
    SUMMARY({ id: 'pm2', number: 'PM-000019', name: 'Annual pressure vessel inspection', state: 'active', regulated: true }),
    SUMMARY({ id: 'pm4', number: 'PM-000030', name: 'Semi-annual pump overhaul', state: 'active' }),
  ],
};

const METER = (o: Record<string, unknown> = {}) => ({
  id: 'm1', assetId: 'a1', name: 'Running hours', kind: 'cumulative', unitValueId: 'u-h', unitCode: 'hours', unitLabel: 'Hours', source: 'manual', rolloverValue: null,
  plausibleMin: null, plausibleMax: null, status: 'active', currentEpochNo: 1, current: { value: 4310.5 }, needsReasonCount: 0, latestNeedsReasonId: null,
  latestNeedsReasonValue: null, hasReadings: true, rowVersion: 1, ...o,
});
const ASSET_METERS = {
  assetId: 'a1', assetLabel: 'CWP-01 Cooling water pump 1', timeZone: 'America/Chicago', permissions: { canCreate: true, canRecord: true },
  meters: [METER(), METER({ id: 'm2', name: 'Starts', unitCode: 'count', unitLabel: 'Count' })],
};

const LOOKUPS = {
  '/api/v1/work-orders/lookups': {
    types: [{ valueId: 't-pm', code: 'routine_pm', label: 'Routine PM', closeoutLevel: 'routine' }],
    priorities: [{ valueId: 'p-routine', code: 'routine', label: 'Routine', rank: 3, emergency: false }],
    holdReasons: [], cancelReasons: [], declineReasons: [], sites: [{ id: 's1', name: 'Northgate Plant' }], locations: [],
  },
  '/api/v1/checklists/templates': { items: [{ id: 'ck1', name: 'JP-014 Pump bearing lubrication', kind: 'checklist', status: 'active', currentVersion: 3 }], total: 1 },
  '/api/v1/sites': [{ ...SITE }],
  '/api/v1/teams': { items: [], total: 0 },
  '/api/v1/asset-classes/selectable': [],
  '/api/v1/assets/a1': { id: 'a1', siteId: 's1', siteName: 'Northgate Plant', siteTimeZone: 'America/Chicago' },
  [METERS_A1]: ASSET_METERS,
  [WS_URL]: { lastSweepAt: '2026-11-05T09:15:00Z', stale: false, staleAfterMinutes: 30 },
};

@Component({ template: '' })
class Blank {}

function bed(): HttpTestingController {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      { path: 'scheduling/pm', component: PmList },
      { path: 'scheduling/pm/new', component: PmForm },
      { path: 'scheduling/pm/lookahead', component: PmLookahead },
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

async function openTab(el: HTMLElement, h: { detectChanges(): void }, name: RegExp, http?: HttpTestingController, table?: Record<string, unknown>): Promise<boolean> {
  const t = [...el.querySelectorAll('[role="tab"], button, a')].find((x) => name.test(text(x))) as HTMLElement | undefined;
  if (t) {
    t.click();
    await settle(h);
  }
  if (http && table) {
    await pump(http, { ...LOOKUPS, ...table }, 4);
    await settle(h);
  }
  return !!t;
}

// ================================================================================================ scr-pm-form (PmForm): R4 fields

const saveButton = (el: ParentNode) => buttons(el, /^(Save as [Dd]raft|Save changes|Save)$/).pop();

/** Opens the trigger editor for a new trigger and picks its kind (select "Kind" / "Add trigger", or a radio labelled with the kind). */
async function newTrigger(el: HTMLElement, h: { detectChanges(): void }, kind: 'meter' | 'event', http: HttpTestingController, table: Record<string, unknown>): Promise<HTMLFormElement> {
  const words = kind === 'meter' ? /^Meter$/ : /^Event$/;
  const outside = selectField(el, /^Add trigger/);
  if (outside && !maybeForm(el, 'pm-trigger')) chooseValue(el, /^Add trigger/, kind, words);
  else if (!maybeForm(el, 'pm-trigger')) buttons(el, /^Add trigger$/)[0]?.click();
  await settle(h);
  await pump(http, { ...LOOKUPS, ...table }, 3);
  const t = form(el, 'pm-trigger');
  const kindSelect = selectField(t, /^(Kind|Trigger kind|Type|Add trigger)/);
  if (kindSelect) chooseValue(t, /^(Kind|Trigger kind|Type|Add trigger)/, kind, words);
  else {
    const radio = fields(t, words).find((c) => (c as HTMLInputElement).type === 'radio') as HTMLInputElement | undefined;
    if (radio) radio.click();
    else if (!outside) throw new Error(`no trigger kind choice for ${kind}`);
  }
  await settle(h);
  await pump(http, { ...LOOKUPS, ...table }, 3);
  await settle(h);
  return form(el, 'pm-trigger');
}

async function applyEditor(el: HTMLElement, h: { detectChanges(): void }): Promise<void> {
  const t = maybeForm(el, 'pm-trigger');
  if (t) buttons(t, /^(Apply|Add|Add trigger|Save trigger|Done|Keep trigger)$/).pop()?.click();
  await settle(h);
}

async function savedPut(el: HTMLElement, h: { detectChanges(): void }, http: HttpTestingController, id = 'pm1') {
  saveButton(el)!.click();
  await settle(h);
  const put = await request(http, `${PM_URL}/${id}`, 'PUT', h);
  return put;
}

type Body = { schedule: { triggers: { id: string | null; kind: string; params: Record<string, unknown> | null; active: boolean | null }[];
  parentPmScheduleId?: string | null; exclusionRoll?: string | null; partLines?: { id: string | null; itemCode: string | null; description: string | null; quantity: number | string | null; unit: string | null }[] } };

/** The part lines section (legend or heading starting "Parts" / "Part lines"). */
function partsSection(root: ParentNode): HTMLElement {
  const s = ([...root.querySelectorAll('fieldset, section')] as HTMLElement[])
    .filter((x) => /^Parts?\b/i.test(text(x.querySelector('legend, h2, h3, caption'))))
    .sort((a, b) => text(a).length - text(b).length)[0];
  if (!s) throw new Error('no part lines section');
  return s;
}

describe('scr-pm-form R4 fields (PmForm, PMS-04, PMS-05, PMS-08, PMS-17, PLN-08)', () => {
  const table = { [`${PM_URL}/pm1`]: PM(), [PM_URL]: LIST };

  it('PMS04_FORM_GivenAMeterTrigger_WhenFilled_ThenTheEditorAsksMeterIntervalCountFromLeadAndSuppressAndTheSaveCarriesTheParams', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/pm1/edit', table);
    const t = await newTrigger(el, h, 'meter', http, table);
    const meter = selectField(t, /^Meter\b/);
    expect(meter, 'a Meter select in the trigger editor').toBeTruthy();
    const names = [...meter!.options].map((o) => text(o));
    expect(names.some((n) => n.includes('Running hours')), `the asset's meters are offered (${names.join(' | ')})`).toBe(true);
    chooseValue(t, /^Meter\b/, 'm1', /Running hours/);
    fill(t, /^(Every|Interval)/, '500');
    expect(chosen(t, /^Count( the next)? from/) ?? 'actual_reading', 'count from defaults to the actual reading').toMatch(/actual_reading|actual/i);
    chooseValue(t, /^Count( the next)? from/, 'due_value', /due value|due reading/i);
    fill(t, /^Lead/, '7');
    const suppress = fields(t, /(Suppress|Do not generate|No new|Skip).*open/i).find((c) => (c as HTMLInputElement).type === 'checkbox') as HTMLInputElement | undefined;
    expect(suppress, 'a "suppress while an order is open" checkbox').toBeTruthy();
    expect(suppress!.checked, 'suppress while open is on by default (spec 5.2)').toBe(true);
    await settle(h);
    await applyEditor(el, h);
    const put = await savedPut(el, h, http);
    const body = put.request.body as Body;
    const m = body.schedule.triggers.find((x) => x.kind === 'meter');
    expect(m, 'the meter trigger is saved').toBeTruthy();
    expect(p(m!.params, 'meterId', 'meter_id')).toBe('m1');
    expect(Number(p(m!.params, 'intervalValue', 'interval_value'))).toBe(500);
    expect(p(m!.params, 'countFrom', 'count_from')).toBe('due_value');
    expect(Number(p(m!.params, 'leadValue', 'lead_value'))).toBe(7);
    expect(p(m!.params, 'suppressWhileOpen', 'suppress_while_open')).toBe(true);
    expect(body.schedule.triggers.find((x) => x.id === 't1'), 'the calendar trigger is kept').toBeTruthy();
  });

  it('PMS04_FORM_GivenAMeterTriggerWithoutAMeter_WhenApplied_ThenTheMeterFieldShowsAnErrorOrTheServerMessageShowsAtIt', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/pm1/edit', table);
    const t = await newTrigger(el, h, 'meter', http, table);
    fill(t, /^(Every|Interval)/, '500');
    await settle(h);
    await applyEditor(el, h);
    const still = maybeForm(el, 'pm-trigger');
    if (still && selectField(still, /^Meter\b/)?.getAttribute('aria-invalid') === 'true') {
      http.expectNone((r) => r.method === 'PUT');
      return;
    }
    saveButton(el)!.click();
    await settle(h);
    const put = await request(http, `${PM_URL}/pm1`, 'PUT', h);
    put.flush({ type: 'about:blank', title: 'One or more validation errors occurred.', status: 422, errors: { 'triggers[1].params.meterId': ['Choose a meter of a target asset.'], triggers: ['Choose a meter of a target asset.'] } },
      { status: 422, statusText: 'Unprocessable Entity' });
    await settle(h);
    expect(text(el)).toContain('Choose a meter of a target asset.');
  });

  it('PMS05_FORM_GivenAnEventTrigger_WhenOpened_ThenTheEventCodeIsASelectOfExactlyTheAllowListWithNoFreeTextAndTheSaveCarriesTheCode', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/pm1/edit', table);
    const t = await newTrigger(el, h, 'event', http, table);
    const ev = selectField(t, /^Event\b/);
    expect(ev, 'an Event select').toBeTruthy();
    const opts = [...ev!.options].filter((o) => o.value);
    expect(opts.map((o) => o.value).sort(), 'exactly the allow-list (PmEventCodes)').toEqual([...EVENT_CODES].sort());
    for (const o of opts) {
      expect(text(o).length, `a label for ${o.value}`).toBeGreaterThan(0);
      expect(text(o), `a human label for ${o.value}, not the code`).not.toContain('_');
    }
    expect(t.querySelectorAll('input[type="text"], input:not([type]), textarea, input[list]').length, 'no free-text event field').toBe(0);
    chooseValue(t, /^Event\b/, 'work_order_completed', /Work order completed/i);
    await settle(h);
    await applyEditor(el, h);
    const body = (await savedPut(el, h, http)).request.body as Body;
    const e = body.schedule.triggers.find((x) => x.kind === 'event');
    expect(e, 'the event trigger is saved').toBeTruthy();
    expect(p(e!.params, 'eventCode', 'event_code')).toBe('work_order_completed');
  });

  it('PMS08_FORM_GivenTheParentPmSelect_WhenOpened_ThenItOffersOtherNonRegulatedPmsOnlyAndTheSaveCarriesTheParent', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/pm1/edit', table);
    const parent = selectField(el, /^Parent( PM| schedule)?/);
    expect(parent, 'a Parent PM select').toBeTruthy();
    const values = [...parent!.options].map((o) => o.value);
    expect(values, 'a non-regulated PM is offered').toContain('pm4');
    expect(values, 'never itself').not.toContain('pm1');
    expect(values, 'never a regulated PM (spec 5.4)').not.toContain('pm2');
    expect(values.some((v) => v === ''), 'a "no parent" choice').toBe(true);
    expect(parent!.value, 'no parent yet').toBe('');
    set(parent!, 'pm4');
    await settle(h);
    const body = (await savedPut(el, h, http)).request.body as Body;
    expect(body.schedule.parentPmScheduleId).toBe('pm4');
  });

  it('PMS08_FORM_GivenAChildPm_WhenEdited_ThenTheParentIsPreselectedAndClearingItSavesNull', async () => {
    const http = bed();
    signInAs(ALL);
    const t2 = { [`${PM_URL}/pm1`]: PM({ parentPmScheduleId: 'pm4', parentPmNumber: 'PM-000030' }), [PM_URL]: LIST };
    const { el, h } = await open(http, '/scheduling/pm/pm1/edit', t2);
    const parent = selectField(el, /^Parent( PM| schedule)?/)!;
    expect(parent.value).toBe('pm4');
    set(parent, '');
    await settle(h);
    const body = (await savedPut(el, h, http)).request.body as Body;
    expect(body.schedule.parentPmScheduleId ?? null).toBeNull();
  });

  it('PLN08_FORM_GivenTheExclusionRoll_WhenBackIsChosen_ThenForwardWasTheDefaultAndTheSaveCarriesBack', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/pm1/edit', table);
    const ROLL = /(Exclusion|closed day|Calendar exception|Non-working day|Holiday)/i;
    expect(chosen(el, ROLL), 'forward is the default').toBe('forward');
    const values = selectField(el, ROLL) ? [...selectField(el, ROLL)!.options].map((o) => o.value) : radioGroup(el, ROLL).map((r) => r.value);
    for (const v of ['forward', 'back', 'none']) expect(values, `roll ${v} offered`).toContain(v);
    chooseValue(el, ROLL, 'back', /back|previous|earlier/i);
    await settle(h);
    const body = (await savedPut(el, h, http)).request.body as Body;
    expect(body.schedule.exclusionRoll).toBe('back');
  });

  it('PMS17_FORM_GivenTwoPartLines_WhenOneIsRemovedAndOneAdded_ThenTheSaveCarriesTheKeptLineByIdAndTheNewLineWithoutAnId', async () => {
    const http = bed();
    signInAs(ALL);
    const two = PM({ partLines: [PART(), PART({ id: 'pl2', lineNo: 2, itemCode: 'BS-35', description: 'Bearing seal', quantity: 2 })] });
    const { el, h } = await open(http, '/scheduling/pm/pm1/edit', { [`${PM_URL}/pm1`]: two, [PM_URL]: LIST });
    const sec = partsSection(el);
    const codes = fields(sec, /^Item( code)?/).map((c) => c.value);
    expect(codes, 'the existing lines are shown').toEqual(expect.arrayContaining(['GR-200', 'BS-35']));
    // remove the bearing seal line
    const seal = fields(sec, /^Item( code)?/).find((c) => c.value === 'BS-35')!;
    let box: HTMLElement | null = seal.parentElement;
    while (box && box !== sec && !buttons(box, /^Remove/).length) box = box.parentElement;
    const remove = box ? buttons(box, /^Remove/)[0] : undefined;
    expect(remove, 'Remove on the part line').toBeTruthy();
    remove!.click();
    await settle(h);
    // add a gasket kit
    const add = buttons(el, /^Add (a )?part( line)?$/i)[0];
    expect(add, 'Add part line').toBeTruthy();
    add.click();
    await settle(h);
    const sec2 = partsSection(el);
    const last = (re: RegExp) => fields(sec2, re).pop()!;
    set(last(/^Item( code)?/), 'GK-9');
    set(last(/^Description/), 'Gasket kit');
    set(last(/^(Quantity|Qty)/), '2');
    const unit = last(/^Unit/);
    if (unit.tagName === 'SELECT') {
      const o = [...(unit as HTMLSelectElement).options].find((x) => x.value)!;
      set(unit, o.value);
    } else set(unit, 'each');
    await settle(h);
    const body = (await savedPut(el, h, http)).request.body as Body;
    const lines = body.schedule.partLines ?? [];
    expect(lines.map((l) => l.id ?? null), 'kept line by id, removed line omitted, new line without id').toEqual(['pl1', null]);
    const fresh = lines.find((l) => !l.id)!;
    expect(fresh.itemCode).toBe('GK-9');
    expect(fresh.description).toBe('Gasket kit');
    expect(Number(fresh.quantity)).toBe(2);
    expect(String(fresh.unit ?? '').length).toBeGreaterThan(0);
  });

  it('PMS17_FORM_GivenAPartLineWithQuantityZero_WhenTheServerRefuses_ThenTheMessageShowsAtTheLine', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/pm1/edit', { [`${PM_URL}/pm1`]: PM({ partLines: [PART()] }), [PM_URL]: LIST });
    set(fields(partsSection(el), /^(Quantity|Qty)/)[0], '0');
    await settle(h);
    saveButton(el)!.click();
    await settle(h);
    const puts = http.match((r) => r.method === 'PUT' && path(r) === `${PM_URL}/pm1`);
    for (const r of puts) {
      r.flush({ type: 'about:blank', title: 'One or more validation errors occurred.', status: 422, errors: { 'partLines[0].quantity': ['Enter a quantity above 0.'], partLines: ['Enter a quantity above 0.'] } },
        { status: 422, statusText: 'Unprocessable Entity' });
    }
    await settle(h);
    // refused in the form (no PUT) or by the server: either way the message is at the parts section
    expect(text(partsSection(el))).toMatch(puts.length ? /Enter a quantity above 0\./ : /(above 0|greater than 0|more than 0|at least)/i);
  });
});

// ================================================================================================ scr-pm-detail: meter forecast panel (PMS-04, PMS-20)

const FC = (o: Record<string, unknown> = {}) => ({
  triggerId: 'tm1', meterId: 'm1', meterName: 'Running hours', unit: 'hours', instanceId: 'i1', assetLabel: 'CWP-01 Cooling water pump 1', lastCompletionValue: 4000,
  interval: 500, nextDueValue: 4500, currentValue: 4310.5, currentAt: '2026-11-04T18:00:00Z', ratePerDay: 8, forecastDate: '2026-11-29', siteTzId: 'America/Chicago',
  enoughData: true, flaggedReadings: 2, epochNo: 1, ...o,
});
const FORECAST = {
  items: [
    FC(),
    FC({ triggerId: 'tm2', meterId: 'm2', meterName: 'Starts', unit: 'count', interval: 200, lastCompletionValue: null, nextDueValue: 200, currentValue: 12,
      ratePerDay: null, forecastDate: null, enoughData: false, flaggedReadings: 0 }),
  ],
};
const METER_PM = PM({
  id: 'pm3', number: 'PM-000023', name: 'Pump 500 h service', state: 'active', allowedTransitions: ['edit', 'suspend', 'retire'],
  triggers: [
    { id: 'tm1', kind: 'meter', sequence: 1, calendar: null, params: { meterId: 'm1', intervalValue: 500, countFrom: 'actual_reading', leadValue: 7, suppressWhileOpen: true }, active: true },
    { id: 'tm2', kind: 'meter', sequence: 2, calendar: null, params: { meterId: 'm2', intervalValue: 200, countFrom: 'actual_reading', leadValue: 7, suppressWhileOpen: true }, active: true },
  ],
});
const FC_URL = `${PM_URL}/pm3/meter-forecast`;
const meterTable = { [`${PM_URL}/pm3`]: METER_PM, [FC_URL]: FORECAST, [CY_URL]: { items: [] } };

async function forecastPanel(http: HttpTestingController): Promise<{ el: HTMLElement; h: RouterTestingHarness }> {
  const { el, h } = await open(http, '/scheduling/pm/pm3', meterTable);
  if (!text(el).includes('Running hours') || !/Meter forecast/i.test(text(el))) {
    if (!(await openTab(el, h, /^Meter forecast/, http, meterTable))) await openTab(el, h, /^Triggers/, http, meterTable);
  }
  await pump(http, { ...LOOKUPS, ...meterTable }, 3);
  await settle(h);
  return { el, h };
}

describe('scr-pm-detail meter forecast panel (PmDetail, scr-pm-meter-forecast, PMS-04 AC2, PMS-20)', () => {
  it('PMS04_AC2_GivenAMeterTrigger_WhenThePanelOpens_ThenItAsksTheForecastForThisPm', async () => {
    const http = bed();
    signInAs(ALL);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/scheduling/pm/pm3');
    await pump(http, { ...LOOKUPS, [`${PM_URL}/pm3`]: METER_PM, [CY_URL]: { items: [] } });
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    if (!http.match((r) => path(r) === FC_URL).length) {
      if (!(await openTab(el, h, /^Meter forecast/))) await openTab(el, h, /^Triggers/);
    }
    (await request(http, FC_URL, 'GET', h)).flush(FORECAST);
    await settle(h);
    expect(text(el)).toContain('Running hours');
  });

  it('PMS04_AC2_GivenEnoughReadings_WhenThePanelShows_ThenLastCompletionIntervalNextDueCurrentRateAndTheDateLabelledForecastWithTheZone', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await forecastPanel(http);
    expect(text(el)).toMatch(/Meter forecast/i);
    const card = cardWith(el, ['Running hours', /Forecast/, date('2026-11-29')], ['Starts']);
    expect(card, 'one panel holds the meter, the Forecast label and the date').toBeTruthy();
    const t = text(card);
    expect(t).toMatch(/4,?500/); // next due value
    expect(t).toMatch(/4,?310\.5/); // current reading
    expect(t).toMatch(/4,?000/); // last completion reading
    expect(t).toMatch(/\b500\b/); // interval
    expect(t).toMatch(/\b8(\.0)?\b/); // usage rate per day
    expect(t, 'values carry the unit').toMatch(/hours|\bh\b/i);
    expect(t, 'the forecast date names the site zone').toMatch(/America\/Chicago|\bC[SD]?T\b/);
    // the label sits on the date, never a bare due date: "Forecast" precedes or labels the date
    expect(t).toMatch(new RegExp(`Forecast[^.]{0,40}(${date('2026-11-29').source})`, 'i'));
  });

  it('PMS20_GivenFlaggedReadings_WhenThePanelShows_ThenTheCountOfFlaggedReadingsAwaitingReviewIsShown', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await forecastPanel(http);
    const card = cardWith(el, ['Running hours', /Forecast/], ['Starts'])!;
    expect(text(card)).toMatch(/\b2\b[^.]{0,40}(flagged|review)|(flagged|review)[^.]{0,40}\b2\b/i);
  });

  it('PMS04_AC2_GivenTooFewReadings_WhenThePanelShows_ThenNotEnoughDataAndNoForecastDate', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await forecastPanel(http);
    const card = cardWith(el, ['Starts', /Not enough data/i], ['Running hours']);
    expect(card, 'the Starts panel says "Not enough data"').toBeTruthy();
    expect(text(card)).not.toMatch(/\d{4}-\d{2}-\d{2}|\b\d{1,2} (Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec) \d{4}\b/);
  });

  it('PMS04_GivenTheMeter_WhenThePanelShows_ThenItLinksToTheMeterHistory', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await forecastPanel(http);
    const links = [...el.querySelectorAll('a[href]')].filter((a) => /\/meters\/m1$/.test(a.getAttribute('href') ?? ''));
    expect(links.length, 'a link to the meter history').toBeGreaterThan(0);
    expect(links[0].getAttribute('href')).toMatch(/^\/assets\/a1\/meters\/m1$/);
  });
});

// ================================================================================================ scr-pm-detail Cycles tab: Skip task group (PMS-08 AC3)

const FACT = (o: Record<string, unknown> = {}) => ({
  id: 'c20', pmScheduleId: 'pmc', pmNumber: 'PM-000041', pmName: 'Coupling check (child)', instanceId: 'ic1', assetId: 'a1', assetLabel: 'CWP-01 Cooling water pump 1',
  siteId: 's1', siteTzId: 'America/Chicago', cycleKey: '2026-11-16', triggerKind: 'calendar', dueLocalDate: '2026-11-16', hardMaxLocalDate: null,
  generatedAt: '2026-11-02T14:00:00Z', generatedLocalDate: '2026-11-02', workOrderId: 'w40', workOrderNumber: 'WO-2026-000440', completedLocalDate: null,
  outcome: 'consolidated', regulated: false, onTime: false, lateDays: null, graceDaysApplied: 3, findingLevel: null, kpiDefinitionVersion: 1, plannedFlag: true,
  breakInFlag: false, source: 'pm', skipState: null, ...o,
});
const CHILD = PM({
  id: 'pmc', number: 'PM-000041', name: 'Coupling check (child)', state: 'active', parentPmScheduleId: 'pm1', parentPmNumber: 'PM-000012',
  instances: [INSTANCE({ id: 'ic1', openOrderCount: 1 })], allowedTransitions: ['edit', 'suspend', 'retire'],
});
const CHILD_CYCLES = {
  items: [
    FACT(),
    FACT({ id: 'c21', cycleKey: '2026-10-16', dueLocalDate: '2026-10-16', workOrderId: 'w31', workOrderNumber: 'WO-2026-000431', completedLocalDate: '2026-10-15', outcome: 'completed', onTime: true }),
    FACT({ id: 'c22', cycleKey: '2026-09-16', dueLocalDate: '2026-09-16', workOrderId: 'w22', workOrderNumber: 'WO-2026-000322', completedLocalDate: '2026-09-17', outcome: 'consolidated', onTime: true }),
  ],
};
const childTable = { [`${PM_URL}/pmc`]: CHILD, [CY_URL]: CHILD_CYCLES, [`${PM_URL}/pmc/meter-forecast`]: { items: [] } };
const SKIP_GROUP = /^Skip task group$/;

describe('scr-pm-detail Skip task group (PmDetail, dialog pm-skip-group, PMS-08 AC3)', () => {
  it('PMS08_AC3_GivenAChildPm_WhenTheDetailOpens_ThenTheParentPmIsNamedAndLinked', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/pm/pmc', childTable);
    expect(text(el)).toContain('PM-000012');
    expect([...el.querySelectorAll('a[href]')].some((a) => /\/scheduling\/pm\/pm1$/.test(a.getAttribute('href') ?? '')), 'a link to the parent PM').toBe(true);
  });

  it('PMS08_AC3_GivenCycles_WhenTheCyclesTabOpens_ThenSkipTaskGroupIsOfferedOnlyOnTheConsolidatedCycleWhoseParentOrderIsOpen', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/pmc', childTable);
    await openTab(el, h, /^Cycles/, http, childTable);
    const open1 = rowOf(el, '2026-11-16') ?? ([...el.querySelectorAll('tbody tr, li')].find((r) => date('2026-11-16').test(text(r))) as HTMLElement | undefined);
    expect(open1, 'the consolidated cycle row').toBeTruthy();
    enabled(controls(open1!, SKIP_GROUP)[0], 'Skip task group on the open consolidated cycle');
    const done = [...el.querySelectorAll('tbody tr, li')].find((r) => date('2026-10-16').test(text(r)))!;
    const doneConsolidated = [...el.querySelectorAll('tbody tr, li')].find((r) => date('2026-09-16').test(text(r)))!;
    expect(controls(done, SKIP_GROUP).filter((c) => !isOff(c)), 'not on a completed cycle').toHaveLength(0);
    expect(controls(doneConsolidated, SKIP_GROUP).filter((c) => !isOff(c)), 'not once the parent order is completed').toHaveLength(0);
  });

  it('PMS08_AC3_GivenSkipTaskGroup_WhenSubmittedWithoutAReason_ThenTheReasonShowsAnErrorAndNothingIsSent', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/pmc', childTable);
    await openTab(el, h, /^Cycles/, http, childTable);
    controls(el, SKIP_GROUP).find((c) => !isOff(c))!.click();
    await settle(h);
    const f = form(el, 'pm-skip-group');
    submitOf(f, /^(Skip task group|Skip group|Skip|Confirm)$/).click();
    await settle(h);
    http.expectNone((r) => r.method === 'POST');
    expect(f.querySelector('.ww-error, [aria-invalid="true"]'), 'an inline error').toBeTruthy();
    expect(text(f)).toMatch(/reason/i);
  });

  it('PMS08_AC3_GivenAReason_WhenSkipTaskGroupIsConfirmed_ThenItPostsSkipGroupForTheCycleAndSaysTheNextDueStays', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/pmc', childTable);
    await openTab(el, h, /^Cycles/, http, childTable);
    controls(el, SKIP_GROUP).find((c) => !isOff(c))!.click();
    await settle(h);
    const f = form(el, 'pm-skip-group');
    const around = text(f.closest('[role="dialog"], dialog') ?? f);
    expect(around, 'the dialog says the next due does not move (AC3)').toMatch(/next due/i);
    const reason = field(f, /^Reason/) ?? (f.querySelector('textarea, input[type="text"], select') as Control);
    if (reason.tagName === 'SELECT') {
      set(reason, [...(reason as HTMLSelectElement).options].find((o) => o.value)!.value);
      const more = f.querySelector('textarea') as HTMLTextAreaElement | null;
      if (more) set(more, 'Coupling replaced last week');
    } else set(reason, 'Coupling replaced last week');
    await settle(h);
    submitOf(f, /^(Skip task group|Skip group|Skip|Confirm)$/).click();
    await settle(h);
    const post = await request(http, `${PM_URL}/cycles/c20/skip-group`, 'POST', h);
    expect(String((post.request.body as { reason?: string }).reason ?? '').length).toBeGreaterThan(0);
    post.flush(CHILD);
    await settle(h);
    await pump(http, { ...childTable, [CY_URL]: { items: [FACT({ outcome: 'skipped', workOrderId: null, workOrderNumber: null }), ...CHILD_CYCLES.items.slice(1)] } }, 3);
    await settle(h);
    expect(maybeForm(el, 'pm-skip-group'), 'the dialog closes').toBeNull();
  });

  it('PMS08_AC3_GivenNoSchedulingEdit_WhenTheCyclesTabOpens_ThenSkipTaskGroupIsNotOffered', async () => {
    const http = bed();
    signInAs(['scheduling.view']);
    const t = { ...childTable, [`${PM_URL}/pmc`]: { ...CHILD, allowedTransitions: [] } };
    const { el, h } = await open(http, '/scheduling/pm/pmc', t);
    await openTab(el, h, /^Cycles/, http, t);
    notOffered(el, controls(el, SKIP_GROUP)[0], 'Skip task group');
    http.expectNone((r) => r.method === 'POST');
  });
});

// ================================================================================================ scr-pm-lookahead: Parts forecast tab (PMS-17)

const PARTS = {
  items: [
    { itemCode: 'GR-200', description: 'Grease cartridge', unit: 'each', quantity: 4, cycles: 2, firstDue: '2026-11-16' },
    { itemCode: null, description: 'Shop rags, bundle', unit: 'bundle', quantity: 1.5, cycles: 3, firstDue: '2026-11-23' },
  ],
  stock: 'not_tracked', days: 30,
};

async function partsTab(http: HttpTestingController, el: HTMLElement, h: RouterTestingHarness): Promise<TestRequest> {
  expect([...el.querySelectorAll('[role="tab"], button, a')].some((x) => /^Parts forecast/.test(text(x))), 'a Parts forecast tab').toBe(true);
  await openTab(el, h, /^Parts forecast/);
  return request(http, PF_URL, 'GET', h);
}

describe('scr-pm-lookahead Parts forecast tab (PmLookahead, PMS-17 AC1)', () => {
  it('PMS17_AC1_GivenTheTab_WhenOpened_ThenItAsksThePartsForecastWithTheHorizonAndListsItemDescriptionQuantityUnitAndCycles', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/lookahead', { [LA_URL]: { items: [] } });
    const req = await partsTab(http, el, h);
    expect(param(req, 'days')).toBe('30');
    req.flush(PARTS);
    await settle(h);
    const gr = rowOf(el, 'GR-200')!;
    expect(gr, 'the grease row').toBeTruthy();
    expect(text(gr)).toContain('Grease cartridge');
    expect(text(gr)).toMatch(/\b4\b/);
    expect(text(gr)).toMatch(/each/i);
    expect(text(gr)).toMatch(/\b2\b/);
    const rags = rowOf(el, 'Shop rags, bundle')!;
    expect(rags, 'a line without an item code is listed by its description').toBeTruthy();
    expect(text(rags)).toMatch(/1\.5/);
  });

  it('PMS17_AC1_GivenStockIsNotTracked_WhenListed_ThenEachRowSaysNotTrackedNeverZeroAndTheTableIsLabelledForecast', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/lookahead', { [LA_URL]: { items: [] } });
    (await partsTab(http, el, h)).flush(PARTS);
    await settle(h);
    for (const needle of ['GR-200', 'Shop rags, bundle']) {
      const row = rowOf(el, needle)!;
      expect(text(row), `${needle}: stock "Not tracked"`).toMatch(/Not tracked/i);
      const cells = [...row.querySelectorAll('td, th')].map((c) => text(c));
      const heads = [...(row.closest('table')?.querySelectorAll('thead th') ?? [])].map((th) => text(th));
      const stockCol = heads.findIndex((t) => /(On hand|Stock)/i.test(t));
      if (stockCol >= 0) expect(cells[stockCol], `${needle}: the stock cell`).toMatch(/Not tracked/i);
      expect(cells.filter((c) => /^0$/.test(c)), `${needle}: no zero stock`).toHaveLength(0);
    }
    const panel = el.querySelector('[role="tabpanel"]:not([hidden])') ?? el;
    expect(text(panel)).toMatch(/Forecast/);
  });

  it('PMS17_AC1_GivenNinetyDays_WhenThePartsTabOpens_ThenThePartsForecastIsAskedWithDays90', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/lookahead', { [LA_URL]: { items: [] } });
    const horizon = field(el, /^Horizon/) as HTMLSelectElement;
    expect(horizon, 'the Horizon control').toBeTruthy();
    const o = [...horizon.options].find((x) => /90/.test(`${x.value} ${text(x)}`))!;
    set(horizon, o.value);
    await settle(h);
    await pump(http, { [LA_URL]: { items: [] } }, 3);
    const req = await partsTab(http, el, h);
    expect(param(req, 'days')).toBe('90');
    req.flush({ ...PARTS, days: 90 });
    await settle(h);
    expect(rowOf(el, 'GR-200')).toBeTruthy();
  });

  it('PMS17_GivenNoPartLines_WhenTheTabOpens_ThenTheEmptyStateSaysSo', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm/lookahead', { [LA_URL]: { items: [] } });
    (await partsTab(http, el, h)).flush({ items: [], stock: 'not_tracked', days: 30 });
    await settle(h);
    expect(text(el)).toMatch(/No parts|No part lines|Nothing/i);
  });
});

// ================================================================================================ scr-pm-list: Export CSV and Import (PMS-18)

const EXPORT = /^(Export CSV|Download CSV|Export)$/;
const IMPORT = /^(Import|Import CSV)$/;

describe('scr-pm-list Export CSV and Import (PmList, PMS-18)', () => {
  let created: ReturnType<typeof vi.fn>;
  beforeEach(() => {
    created = vi.fn(() => 'blob:qa-export');
    (URL as unknown as { createObjectURL: unknown }).createObjectURL = created;
    (URL as unknown as { revokeObjectURL: unknown }).revokeObjectURL = vi.fn();
  });

  it('PMS18_GivenSchedulingExport_WhenExportCsvIsPressed_ThenTheExportIsAskedWithTheActiveFiltersAndTheFileIsSaved', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/pm', { [PM_URL]: LIST });
    set(field(el, /^Status/)!, 'active');
    await settle(h);
    await pump(http, { [PM_URL]: LIST }, 3);
    set(field(el, /^Search/)!, 'pump');
    await settle(h);
    await tick(400);
    await pump(http, { [PM_URL]: LIST }, 3);
    await settle(h);
    const exp = controls(el, EXPORT)[0];
    enabled(exp, 'Export CSV');
    exp.click();
    await settle(h);
    const req = await request(http, EXPORT_URL, 'GET', h);
    expect(param(req, 'state'), 'the status filter goes with the export').toBe('active');
    expect(param(req, 'q'), 'the search goes with the export').toBe('pump');
    req.flush(new Blob(['number,name\r\nPM-000012,Quarterly lube\r\n'], { type: 'text/csv' }), { headers: { 'Content-Disposition': 'attachment; filename="pm-schedules.csv"' } });
    await settle(h);
    await tick(20);
    expect(created, 'the file is handed to the browser').toHaveBeenCalled();
  });

  it('PMS18_GivenNoSchedulingExport_WhenTheListOpens_ThenExportCsvIsNotOfferedAndNothingIsAsked', async () => {
    const http = bed();
    signInAs(['scheduling.view', 'scheduling.create']);
    const { el } = await open(http, '/scheduling/pm', { [PM_URL]: LIST });
    notOffered(el, controls(el, EXPORT)[0], 'Export CSV');
    http.expectNone((r) => path(r) === EXPORT_URL);
  });

  it('PMS18_GivenSchedulingCreate_WhenTheListOpens_ThenImportLinksToTheImportWizard', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/pm', { [PM_URL]: LIST });
    const imp = [...el.querySelectorAll('a[href]')].find((a) => IMPORT.test(text(a))) as HTMLAnchorElement | undefined;
    expect(imp, 'an Import link').toBeTruthy();
    expect(imp!.getAttribute('href')).toBe('/scheduling/pm/import');
  });

  it('PMS18_GivenNoSchedulingCreate_WhenTheListOpens_ThenImportIsNotOffered', async () => {
    const http = bed();
    signInAs(['scheduling.view', 'scheduling.export']);
    const { el } = await open(http, '/scheduling/pm', { [PM_URL]: LIST });
    const imp = controls(el, IMPORT)[0];
    if (imp && imp.tagName === 'A' && !isOff(imp)) throw new Error('Import is an enabled link without scheduling.create');
    notOffered(el, imp, 'Import');
  });
});
