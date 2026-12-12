import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Component } from '@angular/core';
import { Session } from '../../core/session';
import { schedulingRoutes } from './scheduling.routes';

/**
 * Run 4 R5b frontend, inspections (QA, red first: the screens do not exist yet; a route that is not declared lands on the blank page and
 * every assertion on it is the expected red). The screens are reached through the LAZY scheduling routes (brief qa_r5b; forks K87), so no
 * component class name is guessed: /scheduling/inspections (scr-ins-tracker-list), /scheduling/inspections/:id (scr-ins-tracker-detail),
 * /scheduling/inspections/preuse/:cycleId (pre-use submit, scr-chk-inspection-record layout), /scheduling/routes/new and /scheduling/routes/:id
 * (scr-pm-route-form).
 * Contract: InspectionContracts.cs (InspectionList, InspectionView, RecordInspectionResult, InspectionAddendumInput, ExistingCertificateInput,
 * PreuseCheckDue, PreuseCheckView, SubmitPreuseCheck, PmRouteStopInput/View), PmContracts.cs (PmScheduleInput.Stops, CertificateRequired).
 * API (all /api/v1, camelCase): GET /scheduling/inspections?tab=&state=&authority=&tier=&assetId=&dueWithin=&expiringWithin= -> InspectionList;
 * GET /scheduling/inspections/{id} -> InspectionView; POST .../{id}/result; POST .../{id}/addenda; POST /scheduling/inspections/existing;
 * GET /scheduling/inspections/export (csv, scheduling.export); GET /scheduling/inspections/preuse -> { items: PreuseCheckDue[] };
 * GET/POST /scheduling/inspections/preuse/{cycleId}[/submit]; route PMs: POST/PUT /scheduling/pm with kind route and Stops.
 * Forms (data-ww-form): ins-result, ins-existing, ins-addendum, ins-preuse, pm-route.
 * ACs: WOM-50 (tracker, result, seal, addenda, follow-up), PMS-22 (AC5 entered certificates, AC6 the tracker list with the 90-day filter;
 * reminders count), PMS-23 (pre-use rows due / done / not done / defect; one submit; a fail makes a work order), PMS-24 (ordered stops with
 * a checklist each; posts kind route with Stops in order).
 * Mockup-vs-contract differences resolved here (one line each; rulings F30-F35: mockup layout wins, binding spec fields in the nearest section):
 * - list: the mockup draws no tabs and no tiles; spec 10 / K87 add tabs Tracker / Pre-use checks / Routes and the 30/60/90 tiles: asserted.
 * - list: the mockup's State filter lists "Expired" and its State column shows "Due (5 days)" / "Expired"; the brief: flags are words with
 *   icons, never states: the State filter values must be states only and the flag is a separate word with an icon.
 * - list: the mockup's main action "Add inspection"; spec 10 "New requirement" + "Add existing certificate" (ins-existing): the dialog is asserted.
 * - detail: the mockup's Result select preselects "Passed"; spec 7.2 "no preselected value": no default is asserted.
 * - detail: the mockup's labels "New certificate number", "New expiry date", "Certificate file", "Findings"; the contract adds performed by
 *   (internal / contractor + company), finding level, qualification: both wordings accepted (label regexes).
 * - detail: the mockup has no Valid through; spec 7.1/10 "Valid through (derived)": asserted by its label.
 * - route form: the mockup's form key is "pm-route-form" and buttons "Up" / "Down" / "Remove"; the brief's key is "pm-route" and spec 10
 *   "Move up / Move down / Remove stop": either key and either wording accepted.
 * - route form: the mockup has Location and Default crew and per-stop Expected / Minutes; the contract has none of those: not asserted.
 * - pre-use: the scr-chk-inspection-record mockup has one Result radio group for the whole record; the pre-use check has one per step
 *   (PreuseCheckStep): one group per step, legend = the step label, radios Pass / Fail / Not applicable.
 * QA assumptions (one line each):
 * - the inspection routes live in schedulingRoutes (mounted under /scheduling), like the PM routes.
 * - the Pre-use checks tab reads GET /scheduling/inspections/preuse ({ items }); the Routes tab reads GET /scheduling/pm (route summaries).
 * - AllowedActions codes are not enumerated in the contract: the fixtures carry record_result / result, add_addendum / addendum, correction,
 *   schedule (contract gap).
 * - the "recorder" for the correction separation rule is InspectionView.recordedBy (K88); the sealer (sealedBy) is a different person (K97).
 * R5c (K97 two-person seal, K98 pre-use instance): a pass shows Passed; "Seal" (allowed action seal) posts POST .../{id}/seal { rowVersion }
 * (a confirm dialog is accepted if the screen asks); the recorder sees Seal disabled with a reason; the submitted pre-use view links
 * "Inspection record" to /scheduling/inspections/{inspectionId}; "Schedule" (allowed action schedule) opens data-ww-form="ins-schedule"
 * (start, end after start, optional reason) and posts .../{id}/schedule.
 * - result values are pass / fail (contract); pre-use result values pass / fail / na (contract).
 * - "disabled with a reason" = disabled (or aria-disabled) and a visible or aria-describedby reason; an absent control is accepted where
 *   the permission is missing.
 */

const SITE = { id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const ALL = ['scheduling.view', 'scheduling.create', 'scheduling.edit', 'scheduling.approve', 'scheduling.export', 'scheduling.move', 'scheduling.generate',
  'checklists.view', 'checklists.execute'];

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

/** Every pending request to url (method), without waiting. */
const pending = (http: HttpTestingController, url: string, method = 'POST') => http.match((r) => path(r) === url && r.method === method);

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
const nameOf = (b: Element) => b.getAttribute('aria-label') || text(b);
const buttons = (root: ParentNode, name: RegExp) => [...root.querySelectorAll('button')].filter((b) => name.test(nameOf(b))) as HTMLButtonElement[];
const controls = (root: ParentNode, name: RegExp) => [...root.querySelectorAll('button, a, [role="tab"]')].filter((b) => name.test(nameOf(b))) as HTMLElement[];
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

/** The value chosen in a select or radio group ('' or null = nothing chosen). */
function chosen(root: ParentNode, label: RegExp): string | null {
  const s = selectField(root, label);
  if (s) return s.value;
  return radioGroup(root, label).find((x) => x.checked)?.value ?? null;
}

function describedText(c: HTMLElement, root: ParentNode): string {
  const ids = (c.getAttribute('aria-describedby') ?? '').split(/\s+/).filter(Boolean);
  return ids.map((id) => text(root.querySelector(`[id="${id}"]`) ?? c.ownerDocument.getElementById(id))).join(' ');
}

/** Every visible error text in root (field errors, alerts, invalid fields). */
const errorsText = (root: ParentNode) =>
  [...root.querySelectorAll('.ww-error, [role="alert"], .is-invalid, [aria-invalid="true"]')].map((e) => text(e) || describedText(e as HTMLElement, document)).join(' | ');

function maybeForm(root: ParentNode, ...keys: string[]): HTMLFormElement | null {
  for (const key of keys) {
    const f = (root.querySelector(`form[data-ww-form="${key}"]`) ?? document.querySelector(`form[data-ww-form="${key}"]`)) as HTMLFormElement | null;
    if (f) return f;
  }
  return null;
}

function form(root: ParentNode, ...keys: string[]): HTMLFormElement {
  const f = maybeForm(root, ...keys);
  if (!f) throw new Error(`no form ${keys.join(' / ')}`);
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

function cardWith(root: ParentNode, must: (string | RegExp)[]): HTMLElement | undefined {
  const ok = (t: string) => must.every((m) => (typeof m === 'string' ? t.includes(m) : m.test(t)));
  return ([...root.querySelectorAll('*')] as HTMLElement[]).filter((e) => ok(text(e))).sort((a, b) => text(a).length - text(b).length)[0];
}

/** The smallest element whose text is exactly the word (a flag or chip). */
function wordEl(root: ParentNode, word: RegExp): HTMLElement | undefined {
  return ([...root.querySelectorAll('span, b, strong, em, li, td, div, p')] as HTMLElement[]).filter((e) => word.test(text(e))).sort((a, b) => text(a).length - text(b).length)[0];
}

const hasIcon = (e: Element | undefined | null) => !!e && !!(e.querySelector('svg, .ww-ico, [class*="icon"], [class*="ico"], img') ?? e.parentElement?.querySelector(':scope > svg, :scope > .ww-ico'));

// ------------------------------------------------------------------------------------------------ fixtures (synthetic)

const INS_URL = '/api/v1/scheduling/inspections';
const EXPORT_URL = `${INS_URL}/export`;
const EXISTING_URL = `${INS_URL}/existing`;
const PREUSE_URL = `${INS_URL}/preuse`;
const PM_URL = '/api/v1/scheduling/pm';
const STATES = ['due', 'scheduled', 'performed', 'passed', 'failed', 'sealed'];

const ITEM = (o: Record<string, unknown> = {}) => ({
  id: 'ins1', number: 'INS-000123', tier: 'periodic', state: 'due', pmScheduleId: 'pm2', pmNumber: 'PM-000019', requirementName: 'Annual pressure vessel',
  authority: 'State boiler board', assetId: 'a10', assetLabel: 'AST-000310 Boiler B-1', locationId: null, locationName: null, siteId: 's1', siteTzId: 'America/Chicago',
  dueLocalDate: '2026-11-09', hardMaxLocalDate: '2026-11-30', performedLocalDate: null, result: null, certificateExpiryLocalDate: '2026-11-09',
  validThroughLocalDate: null, overdue: false, expiring: false, expired: false, source: 'generated', ...o,
});

const TILES = { due30: 2, due60: 3, due90: 5, expiring30: 1, expiring60: 2, expiring90: 4,
  formulaText: 'Counted in site-local dates: due date or certificate expiry within N days of today.' };

const LIST = {
  items: [
    ITEM({ overdue: true }),
    ITEM({ id: 'ins2', number: 'INS-000124', state: 'sealed', requirementName: 'Fire pump flow test', authority: 'Fire marshal', assetId: 'a11',
      assetLabel: 'AST-000350 Fire pump FP-1', result: 'pass', performedLocalDate: '2025-12-02', certificateExpiryLocalDate: '2026-12-02',
      validThroughLocalDate: '2026-12-02', expiring: true }),
    ITEM({ id: 'ins3', number: 'INS-000125', state: 'sealed', requirementName: 'Pressure test', assetId: 'a12', assetLabel: 'AST-000312 Receiver tank T-1',
      result: 'pass', performedLocalDate: '2025-10-01', certificateExpiryLocalDate: '2026-10-01', validThroughLocalDate: '2026-10-01', expired: true, source: 'entered',
      pmScheduleId: null, pmNumber: null }),
  ],
  tiles: TILES,
};

const ADDENDUM = (o: Record<string, unknown> = {}) => ({
  id: 'ad1', kind: 'certificate_attached', effectiveLocalDate: '2026-11-21', reason: 'Inspector sent the signed copy a day later', fileId: 'f9',
  fileName: 'certificate_SB-2026-90114.pdf', actorId: 'u-pat', actorName: 'Pat Planner', recordedAt: '2026-11-21T15:02:00Z', before: null, after: null, ...o,
});

function INSPECTION(o: Record<string, unknown> = {}) {
  return {
    id: 'ins1', number: 'INS-000123', tier: 'periodic', state: 'due', source: 'generated', pmScheduleId: 'pm2', pmNumber: 'PM-000019',
    requirementName: 'Annual pressure vessel', requirementVersion: 2, authority: 'State boiler board', requirementText: 'Annual internal and external inspection.',
    citation: 'Synthetic boiler rule 4.2 (not a real authority)', certificateRequired: false, assetId: 'a10', assetLabel: 'AST-000310 Boiler B-1', locationId: null,
    locationName: null, siteId: 's1', siteTzId: 'America/Chicago', pmCycleId: 'cy1', workOrderId: 'w7', workOrderNumber: 'WO-000468', dueLocalDate: '2026-11-09',
    hardMaxLocalDate: '2026-11-30', scheduledStart: null, scheduledEnd: null, performedLocalDate: null, performedAt: null, performedByKind: null, inspectorUserId: null,
    inspectorName: null, inspectorCompany: null, inspectorQualificationRef: null, result: null, certificateNumber: null, certificateFileId: null,
    certificateFileName: null, certificateExpiryLocalDate: null, validThroughLocalDate: null, nextDueLocalDate: null, expiresBeforeNextDue: false, sealedAt: null,
    sealedBy: null, findingLevel: null, failFinding: null, followUpWorkOrderId: null, followUpWorkOrderNumber: null, retestInstanceId: null,
    outOfServiceRequested: false, overdue: false, expired: false, expiredAt: null, remindersSent: 0, addenda: [],
    allowedActions: ['record_result', 'result', 'schedule'], rowVersion: 5, ...o,
  };
}

const SEALED = (o: Record<string, unknown> = {}) => INSPECTION({
  state: 'sealed', performedLocalDate: '2026-11-20', performedAt: '2026-11-20T16:00:00Z', performedByKind: 'contractor', inspectorName: 'Jo Inspector',
  inspectorCompany: 'Synthetic Boiler Services', result: 'pass', certificateNumber: 'SB-2026-90114', certificateFileId: 'f8',
  certificateFileName: 'certificate_SB-2026-90114.pdf', certificateExpiryLocalDate: '2027-11-20', validThroughLocalDate: '2027-11-20',
  nextDueLocalDate: '2027-11-20', sealedAt: '2026-11-20T16:05:00Z', sealedBy: 'u-sup', recordedBy: 'u-me', recordedByName: 'Avery Admin', remindersSent: 3,
  addenda: [ADDENDUM()], allowedActions: ['add_addendum', 'addendum', 'correction'], ...o,
});

/** K97: a pass recorded by u-rec (Rory Recorder), not yet sealed; valid through and next due are derived at the seal. */
const PASSED = (o: Record<string, unknown> = {}) => SEALED({
  state: 'passed', sealedAt: null, sealedBy: null, validThroughLocalDate: null, nextDueLocalDate: null, recordedBy: 'u-rec', recordedByName: 'Rory Recorder',
  addenda: [], remindersSent: 0, allowedActions: ['seal', 'add_addendum', 'addendum'], ...o,
});

const PREUSE = (o: Record<string, unknown> = {}) => ({
  cycleId: 'c1', pmScheduleId: 'pm5', pmNumber: 'PM-000040', pmName: 'Forklift daily pre-use check', assetId: 'a20', assetLabel: 'AST-000231 Forklift 2',
  siteId: 's1', siteTzId: 'America/Chicago', dayLocalDate: '2026-11-05', status: 'due', submissionId: null, defectWorkOrderId: null, defectWorkOrderNumber: null, ...o,
});

const PREUSE_LIST = {
  items: [
    PREUSE(),
    PREUSE({ cycleId: 'c2', assetId: 'a21', assetLabel: 'AST-000232 Forklift 3', status: 'done', submissionId: 'sb2' }),
    PREUSE({ cycleId: 'c3', assetId: 'a22', assetLabel: 'AST-000233 Forklift 4', status: 'not_done', dayLocalDate: '2026-11-04' }),
    PREUSE({ cycleId: 'c4', assetId: 'a23', assetLabel: 'AST-000234 Forklift 5', status: 'defect', submissionId: 'sb4', defectWorkOrderId: 'w9',
      defectWorkOrderNumber: 'WO-000470' }),
  ],
};

const STEPS = [
  { stepId: 'st1', sequence: 1, label: 'Horn works', safety: false },
  { stepId: 'st2', sequence: 2, label: 'Brakes hold on the ramp', safety: true },
  { stepId: 'st3', sequence: 3, label: 'Forks free of cracks', safety: false },
];

const CHECK = (o: Record<string, unknown> = {}) => ({
  cycleId: 'c1', pmNumber: 'PM-000040', pmName: 'Forklift daily pre-use check', assetId: 'a20', assetLabel: 'AST-000231 Forklift 2', siteId: 's1',
  siteTzId: 'America/Chicago', dayLocalDate: '2026-11-05', steps: STEPS, submissionId: null, submittedBy: null, submittedByName: null, submittedAt: null,
  allPass: null, results: null, defectWorkOrderId: null, defectWorkOrderNumber: null, ...o,
});

const SUBMITTED = CHECK({
  submissionId: 'sb1', submittedBy: 'u-op', submittedByName: 'Olu Operator', submittedAt: '2026-11-05T13:10:00Z', allPass: false,
  results: [
    { stepId: 'st1', label: 'Horn works', result: 'pass', note: null },
    { stepId: 'st2', label: 'Brakes hold on the ramp', result: 'fail', note: 'Rolls back on the ramp' },
    { stepId: 'st3', label: 'Forks free of cracks', result: 'na', note: null },
  ],
  defectWorkOrderId: 'w9', defectWorkOrderNumber: 'WO-000470',
});

const ROUTE_SUMMARY = (o: Record<string, unknown> = {}) => ({
  id: 'pm9', number: 'PM-000050', name: 'Line 1 morning round', state: 'active', kind: 'route', regulated: false, targetCount: 3, triggerSummary: 'Every 1 day',
  nextDue: '2026-11-06', latestAllowed: null, nextDueTimeZone: 'America/Chicago', openOrders: 0, ...o,
});
const PM_LIST = { items: [ROUTE_SUMMARY(), ROUTE_SUMMARY({ id: 'pm1', number: 'PM-000012', name: 'Quarterly lube, cooling water pumps', kind: 'maintenance' })] };

const STOP = (o: Record<string, unknown> = {}) => ({
  targetId: 'tg1', sequence: 1, assetId: 'a1', assetLabel: 'AST-000100 Pump skid 1', locationId: null, locationName: null, checklistTemplateId: 'ck1',
  checklistTemplateName: 'Vibration and leaks', assetRetired: false, ...o,
});

function ROUTE_PM(o: Record<string, unknown> = {}) {
  return {
    id: 'pm9', number: 'PM-000050', name: 'Line 1 morning round', description: null, state: 'draft', kind: 'route', workOrderTypeId: 't-pm', priorityId: 'p-routine',
    checklistTemplateId: null, checklistTemplateVersion: null, workOrderTemplateId: null, procedureRevision: null, estimatedHours: null, assigneeTeamId: null,
    leadTimeDays: 1, autoApprove: 'follow_type', openOrderPolicy: 'create_new', seasonMonths: null, activeFrom: null, activeTo: null, regulated: false,
    hardMaxValue: null, hardMaxUnit: null, earliestAllowedValue: null, earliestAllowedUnit: null, sourceCitation: null, intervalEffectiveDate: null,
    hardMaxAction: 'block', earlyCompletionRule: 'from_previous_due', modeFloating: false, suspendCause: null, suspendReasonText: null, suspendUntil: null,
    version: 1, createdBy: 'u-me', rowVersion: 2,
    targets: [], triggers: [{ id: 't1', kind: 'calendar', sequence: 1, active: true, params: null,
      calendar: { intervalN: 1, intervalUnit: 'days', mode: 'fixed', anchorDate: '2026-11-06', anchorDayOfMonth: null, weekdays: null, nthWeekday: null,
        nthWeekdayDay: null, windowMinDays: null, windowMaxDays: null } }],
    instances: [], versions: [], proposals: [], allowedTransitions: ['edit', 'activate', 'retire'], parentPmScheduleId: null, parentPmNumber: null,
    exclusionRoll: 'forward', partLines: [], importBatchId: null, certificateRequired: false,
    stops: [
      STOP(),
      STOP({ targetId: 'tg2', sequence: 2, assetId: 'a2', assetLabel: 'AST-000142 Transfer pump 2', checklistTemplateId: 'ck2', checklistTemplateName: 'Seal and coupling guard' }),
      STOP({ targetId: 'tg3', sequence: 3, assetId: 'a3', assetLabel: 'AST-000220 Compressor C-2', checklistTemplateId: 'ck3', checklistTemplateName: 'Oil level and hour meter' }),
    ],
    ...o,
  };
}

const TEMPLATES = { items: [
  { id: 'ck1', name: 'Vibration and leaks', kind: 'checklist', status: 'active', currentVersion: 1 },
  { id: 'ck2', name: 'Seal and coupling guard', kind: 'checklist', status: 'active', currentVersion: 1 },
  { id: 'ck3', name: 'Oil level and hour meter', kind: 'checklist', status: 'active', currentVersion: 1 },
], total: 3 };

const LOOKUPS: Record<string, unknown> = {
  '/api/v1/work-orders/lookups': {
    types: [{ valueId: 't-pm', code: 'routine_pm', label: 'Routine PM', closeoutLevel: 'routine' }],
    priorities: [{ valueId: 'p-routine', code: 'routine', label: 'Routine', rank: 3, emergency: false }],
    holdReasons: [], cancelReasons: [], declineReasons: [], sites: [{ id: 's1', name: 'Northgate Plant' }], locations: [],
  },
  '/api/v1/checklists/templates': TEMPLATES,
  '/api/v1/sites': [{ ...SITE }],
  '/api/v1/teams': { items: [], total: 0 },
  '/api/v1/work-orders/asset-search': [
    { id: 'a1', name: 'Pump skid 1', tag: 'AST-000100', shortCode: 'AST-000100' },
    { id: 'a2', name: 'Transfer pump 2', tag: 'AST-000142', shortCode: 'AST-000142' },
  ],
  [`${PM_URL}/worker-status`]: { lastSweepAt: '2026-11-05T09:15:00Z', stale: false, staleAfterMinutes: 30 },
};

@Component({ template: '' })
class Blank {}

function bed(): HttpTestingController {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      { path: 'scheduling', children: schedulingRoutes },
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
  await pump(http, all, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h };
}

async function openTab(el: HTMLElement, h: { detectChanges(): void }, name: RegExp, http: HttpTestingController, table: Record<string, unknown>): Promise<boolean> {
  const t = controls(el, name)[0];
  if (t) t.click();
  await settle(h);
  await pump(http, { ...LOOKUPS, ...table }, 4);
  await settle(h);
  return !!t;
}

const listTable = { [INS_URL]: LIST, [PREUSE_URL]: PREUSE_LIST, [PM_URL]: PM_LIST };

// ================================================================================================ scr-ins-tracker-list

describe('scr-ins-tracker-list (WOM-50, PMS-22 AC5/AC6, PMS-23)', () => {
  it('WOM50_LIST_GivenTheTracker_WhenOpened_ThenTabsTrackerPreuseAndRoutesAndTheRowsWithTheirStateAndLink', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/inspections', listTable);
    expect(text(el.querySelector('h1')), 'the page heading').toMatch(/Inspection/);
    for (const t of [/^Tracker$/, /^Pre-use checks$/, /^Routes$/]) expect(controls(el, t).length, `tab ${t}`).toBeGreaterThan(0);
    const row = rowOf(el, 'INS-000123') ?? rowOf(el, 'AST-000310');
    expect(row, 'the instance row').toBeTruthy();
    expect(text(row)).toContain('Annual pressure vessel');
    expect(text(row)).toContain('State boiler board');
    expect(text(row)).toMatch(/\bDue\b/);
    const link = row!.querySelector('a[href="/scheduling/inspections/ins1"]');
    expect(link, 'the row opens the inspection item').toBeTruthy();
  });

  it('WOM50_LIST_GivenTheTiles_WhenShown_ThenDueAndExpiringIn30_60_90WithCountsAndTheFormulaText', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/inspections', listTable);
    for (const [label, n] of [[/Due in 30/, '2'], [/Due in 60/, '3'], [/Due in 90/, '5'], [/Expiring in 30/, '1'], [/Expiring in 60/, '2'], [/Expiring in 90/, '4']] as const) {
      const tile = cardWith(el, [label, new RegExp(`\\b${n}\\b`)]);
      expect(tile, `tile ${label} with ${n}`).toBeTruthy();
    }
    expect(text(el), 'the formula text').toContain(TILES.formulaText);
  });

  it('PMS22_AC6_GivenTheDueWithinFilter_WhenSetTo90_ThenTheListIsReQueriedWithDueWithin90', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/inspections', listTable);
    const s = selectField(el, /^Due( within| in)/);
    if (s) chooseValue(el, /^Due( within| in)/, '90', /90/);
    else {
      const tile = controls(el, /Due in 90/)[0];
      expect(tile, 'a "Due within" filter or a clickable "Due in 90 days" tile').toBeTruthy();
      tile.click();
    }
    await settle(h);
    const req = await request(http, INS_URL, 'GET', h);
    expect(param(req, 'dueWithin')).toBe('90');
    req.flush({ items: [LIST.items[0]], tiles: TILES });
    await settle(h);
    expect(text(el)).toContain('INS-000123');
  });

  it('WOM50_LIST_GivenTheStateFilter_WhenChanged_ThenReQueriedAndItsValuesAreStatesOnly', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/inspections', listTable);
    const s = selectField(el, /^State/);
    expect(s, 'a State filter').toBeTruthy();
    const values = [...s!.options].map((o) => o.value).filter(Boolean);
    for (const v of values) expect(STATES, `State filter value "${v}" is a state (flags are never states)`).toContain(v);
    for (const o of [...s!.options]) expect(text(o), 'no flag offered as a state').not.toMatch(/^(Overdue|Expiring|Expired)$/);
    chooseValue(el, /^State/, 'sealed', /^Sealed$/);
    await settle(h);
    const req = await request(http, INS_URL, 'GET', h);
    expect(param(req, 'state')).toBe('sealed');
  });

  it('WOM50_LIST_GivenFlags_WhenShown_ThenOverdueExpiringExpiredAreWordsWithIconsBesideTheState', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/inspections', listTable);
    const cases: [string, RegExp, RegExp][] = [['INS-000123', /^Overdue$/, /\bDue\b/], ['INS-000124', /^Expiring$/, /\bSealed\b/], ['INS-000125', /^Expired$/, /\bSealed\b/]];
    for (const [num, flag, state] of cases) {
      const row = rowOf(el, num);
      expect(row, `row ${num}`).toBeTruthy();
      expect(text(row), `${num} keeps its state`).toMatch(state);
      const f = wordEl(row!, flag);
      expect(f, `${num} shows the flag ${flag} as a word`).toBeTruthy();
      expect(hasIcon(f), `${num} flag ${flag} has an icon`).toBe(true);
    }
    const sealedRow = rowOf(el, 'INS-000125')!;
    expect(text(sealedRow), 'Valid through is shown').toMatch(date('2026-10-01'));
  });

  it('PMS22_AC5_GivenAddExistingCertificate_WhenSubmittedWithoutAssetOrLocation_ThenRefusedAndNothingPosted', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/inspections', listTable);
    const add = controls(el, /^Add existing certificate$/)[0];
    expect(add, 'Add existing certificate').toBeTruthy();
    add.click();
    await settle(h);
    await pump(http, LOOKUPS, 3);
    const f = form(el, 'ins-existing');
    for (const l of [/Certificate (number|no)/i, /(Expiry|Expires)/i]) expect(field(f, l), `field ${l}`).toBeTruthy();
    const num = field(f, /Certificate (number|no)/i);
    if (num) set(num, 'SB-2025-77001');
    const exp = field(f, /(Expiry|Expires)/i);
    if (exp) set(exp, '2027-03-15');
    await settle(h);
    submitOf(f, /^(Add certificate|Save|Add|Save certificate|Add existing certificate)$/).click();
    await settle(h);
    expect(pending(http, EXISTING_URL).length, 'nothing is posted without an asset or location').toBe(0);
    expect(errorsText(el) + ' ' + errorsText(document), 'the asset-or-location message').toMatch(/asset|location/i);
  });

  it('WOM50_LIST_GivenExport_WhenTheUserHasSchedulingExport_ThenOfferedAndItCallsTheExport', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/inspections', listTable);
    const ex = controls(el, /^(Export CSV|Export|Download CSV)$/)[0];
    expect(ex, 'Export').toBeTruthy();
    expect(isOff(ex)).toBe(false);
    const href = ex.getAttribute('href') ?? '';
    if (!href.includes('/scheduling/inspections/export')) {
      ex.click();
      await settle(h);
      const req = await request(http, EXPORT_URL, 'GET', h);
      expect(req.request.method).toBe('GET');
    }
  });

  it('WOM50_LIST_GivenNoSchedulingExport_WhenOpened_ThenExportIsAbsentOrDisabledWithAReason', async () => {
    const http = bed();
    signInAs(ALL.filter((p) => p !== 'scheduling.export'));
    const { el } = await open(http, '/scheduling/inspections', listTable);
    const ex = controls(el, /^(Export CSV|Export|Download CSV)$/)[0];
    if (ex) {
      expect(isOff(ex), 'Export is not enabled').toBe(true);
      expect(describedText(ex, el).length, 'Export names its reason').toBeGreaterThan(0);
    }
  });

  it('PMS23_LIST_GivenThePreuseTab_WhenOpened_ThenRowsShowDueDoneNotDoneAndDefectWithTheOpenLink', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/inspections', listTable);
    expect(await openTab(el, h, /^Pre-use checks$/, http, listTable), 'Pre-use checks tab').toBe(true);
    const due = rowOf(el, 'AST-000231');
    expect(due, 'the due row').toBeTruthy();
    expect(text(due)).toMatch(/\bDue\b/);
    expect(due!.querySelector('a[href="/scheduling/inspections/preuse/c1"]'), 'the due check opens the submit screen').toBeTruthy();
    expect(text(rowOf(el, 'AST-000232'))).toMatch(/\bDone\b/);
    const missed = rowOf(el, 'AST-000233');
    expect(text(missed), 'a missed day reads "Not done"').toMatch(/Not done/);
    const defect = rowOf(el, 'AST-000234');
    expect(text(defect)).toMatch(/Defect/i);
    expect(defect!.querySelector('a[href="/work-orders/w9"]'), 'the defect order link').toBeTruthy();
    expect(text(defect)).toContain('WO-000470');
  });

  it('PMS24_LIST_GivenTheRoutesTab_WhenOpened_ThenTheRoutePmIsListedAndNewRouteOpensTheRouteForm', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/inspections', listTable);
    expect(await openTab(el, h, /^Routes$/, http, listTable), 'Routes tab').toBe(true);
    expect(text(el)).toContain('Line 1 morning round');
    const nw = [...el.querySelectorAll('a')].find((a) => a.getAttribute('href') === '/scheduling/routes/new');
    expect(nw, 'New route links to /scheduling/routes/new').toBeTruthy();
    expect(el.querySelector('a[href="/scheduling/routes/pm9"]'), 'the route opens its form').toBeTruthy();
  });
});

// ================================================================================================ scr-ins-tracker-detail

const RESULT_URL = `${INS_URL}/ins1/result`;
const ADDENDA_URL = `${INS_URL}/ins1/addenda`;
const saveResult = (f: HTMLFormElement) => submitOf(f, /^(Save result|Record result|Save)$/);

/** Performed by a contractor (E13: free-text name and company, no user needed); returns the re-read form. */
async function contractor(el: HTMLElement, h: { detectChanges(): void }, company = 'Synthetic Boiler Services'): Promise<HTMLFormElement> {
  chooseValue(form(el, 'ins-result'), /^(Performed by|Inspector)/, 'contractor', /Contractor/);
  await settle(h);
  const f = form(el, 'ins-result');
  fill(f, /(Inspector name|^Name|Contractor name)/, 'Jo Inspector');
  if (company) fill(f, /(Company|Contractor company)/, company);
  await settle(h);
  return form(el, 'ins-result');
}

describe('scr-ins-tracker-detail (WOM-50, PMS-22)', () => {
  it('WOM50_DETAIL_GivenADueItem_WhenOpened_ThenTheSummaryShowsRequirementAuthorityCitationAssetDueHardMaxAndState', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/inspections/ins1', { [`${INS_URL}/ins1`]: INSPECTION() });
    expect(text(el.querySelector('h1'))).toContain('INS-000123');
    const t = text(el);
    for (const s of ['Annual pressure vessel', 'State boiler board', 'Synthetic boiler rule 4.2', 'AST-000310', 'PM-000019']) expect(t, s).toContain(s);
    expect(t, 'due date').toMatch(date('2026-11-09'));
    expect(t, 'hard maximum').toMatch(date('2026-11-30'));
    expect(t).toMatch(/\bDue\b/);
    expect(el.querySelector('a[href="/scheduling/pm/pm2"]'), 'PM link').toBeTruthy();
  });

  it('WOM50_DETAIL_GivenTheResultForm_WhenOpened_ThenResultHasNoDefault', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/inspections/ins1', { [`${INS_URL}/ins1`]: INSPECTION() });
    const f = form(el, 'ins-result');
    const v = chosen(f, /^Result/);
    expect(v === null || v === '', `Result has no preselected value (got "${v}")`).toBe(true);
    for (const l of [/^Performed on/, /Certificate (number|no)/i, /(expiry|Expires)/i]) expect(field(f, l), `field ${l}`).toBeTruthy();
    expect(f.querySelector('input[type="file"]'), 'certificate upload').toBeTruthy();
  });

  it('WOM50_DETAIL_GivenAContractorInspector_WhenSavedWithoutCompany_ThenRefusedAtTheField', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/inspections/ins1', { [`${INS_URL}/ins1`]: INSPECTION() });
    const f = await contractor(el, h, '');
    chooseValue(f, /^Result/, 'pass', /^Pass(ed)?$/);
    fill(f, /^Performed on/, '2026-11-04');
    fill(f, /Certificate (number|no)/i, 'SB-2026-90114');
    fill(f, /(expiry|Expires)/i, '2027-11-04');
    await settle(h);
    saveResult(f).click();
    await settle(h);
    expect(pending(http, RESULT_URL).length, 'nothing posted without the company').toBe(0);
    expect(errorsText(el), 'the company message').toMatch(/company/i);
  });

  it('WOM50_DETAIL_GivenCertificateRequired_WhenAPassIsSavedWithoutACertificate_ThenTheCertificateRequiredMessage', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/inspections/ins1', { [`${INS_URL}/ins1`]: INSPECTION({ certificateRequired: true }) });
    const f = await contractor(el, h);
    chooseValue(f, /^Result/, 'pass', /^Pass(ed)?$/);
    fill(f, /^Performed on/, '2026-11-04');
    await settle(h);
    saveResult(f).click();
    await settle(h);
    expect(pending(http, RESULT_URL).length, 'nothing posted without the required certificate').toBe(0);
    expect(errorsText(el), 'the certificate required message').toMatch(/certificate/i);
  });

  it('WOM50_DETAIL_GivenAFail_WhenSavedWithoutFindingLevelAndNote_ThenRefused_AndWithThemItPostsTheFail', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/inspections/ins1', { [`${INS_URL}/ins1`]: INSPECTION() });
    let f = await contractor(el, h);
    chooseValue(f, /^Result/, 'fail', /^Fail(ed)?$/);
    fill(f, /^Performed on/, '2026-11-04');
    await settle(h);
    saveResult(form(el, 'ins-result')).click();
    await settle(h);
    expect(pending(http, RESULT_URL).length, 'a fail needs its finding').toBe(0);
    expect(errorsText(el), 'finding messages').toMatch(/finding|level|note|describe/i);
    f = form(el, 'ins-result');
    chooseValue(f, /(Finding level|^Level|Severity)/, 'major', /^Major$/);
    fill(f, /(Finding note|^Findings?|Failure report|What failed)/, 'Pressure relief valve out of tolerance');
    await settle(h);
    saveResult(f).click();
    await settle(h);
    const post = await request(http, RESULT_URL, 'POST', h);
    const b = post.request.body as Record<string, unknown>;
    expect(b['result']).toBe('fail');
    expect(b['findingLevel']).toBe('major');
    expect(b['findingNote']).toBe('Pressure relief valve out of tolerance');
    expect(b['performedLocalDate']).toBe('2026-11-04');
    expect(b['rowVersion']).toBe(5);
    // R5b builder fix: request() takes the post it found (HttpTestingController.match removes it), so "one post" is "no second post left"
    expect(pending(http, RESULT_URL).length, 'one post (no second post besides the one taken above)').toBe(0);
  });

  it('WOM50_DETAIL_GivenAPass_WhenSaved_ThenItPostsTheResultAndShowsPassedAwaitingTheSeal', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/inspections/ins1', { [`${INS_URL}/ins1`]: INSPECTION() });
    const f = await contractor(el, h);
    chooseValue(f, /^Result/, 'pass', /^Pass(ed)?$/);
    fill(f, /^Performed on/, '2026-11-20');
    fill(f, /Certificate (number|no)/i, 'SB-2026-90114');
    fill(f, /(expiry|Expires)/i, '2027-11-20');
    await settle(h);
    saveResult(f).click();
    await settle(h);
    const post = await request(http, RESULT_URL, 'POST', h);
    const b = post.request.body as Record<string, unknown>;
    expect(b['result']).toBe('pass');
    expect(b['certificateNumber']).toBe('SB-2026-90114');
    expect(b['certificateExpiryLocalDate']).toBe('2027-11-20');
    expect(b['performedLocalDate']).toBe('2026-11-20');
    expect(b['performedByKind']).toBe('contractor');
    expect(b['inspectorName']).toBe('Jo Inspector');
    expect(b['inspectorCompany']).toBe('Synthetic Boiler Services');
    // K97: the pass answers Passed (recorded by me); the seal is a second person's step
    const passed = PASSED({ recordedBy: 'u-me', recordedByName: 'Avery Admin', allowedActions: ['add_addendum', 'addendum'] });
    post.flush(passed);
    await settle(h);
    await pump(http, { [`${INS_URL}/ins1`]: passed }, 3);
    await settle(h);
    expect(text(el)).toMatch(/\bPassed\b/);
    expect(text(el)).not.toMatch(/\bSealed\b/);
    expect(maybeForm(el, 'ins-result'), 'a Passed item shows no result form').toBeNull();
  });

  // ---------------------------------------------------------------------------------------- K97 two-person seal

  it('WOM50_AC2_GivenAPassedItemAndAnotherApprover_WhenSealIsPressed_ThenItPostsTheSealAndShowsSealedWithValidThroughDerived', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/inspections/ins1', { [`${INS_URL}/ins1`]: PASSED() });
    expect(text(el), 'Passed is shown as a state word').toMatch(/\bPassed\b/);
    const seal = buttons(el, /^Seal( inspection)?$/)[0];
    expect(seal, 'a Seal button').toBeTruthy();
    expect(isOff(seal), 'Seal is enabled for another approver').toBe(false);
    seal.click();
    await settle(h);
    const confirm = document.querySelector('[role="dialog"], dialog');
    if (confirm) buttons(confirm, /^(Seal|Seal inspection|Confirm|Yes)$/).pop()?.click();
    await settle(h);
    const post = await request(http, `${INS_URL}/ins1/seal`, 'POST', h);
    expect((post.request.body as Record<string, unknown> | null)?.['rowVersion']).toBe(5);
    expect(pending(http, `${INS_URL}/ins1/seal`).length, 'one seal post').toBe(0);
    const sealedView = SEALED({ addenda: [], remindersSent: 0, recordedBy: 'u-rec', recordedByName: 'Rory Recorder', sealedBy: 'u-me' });
    post.flush(sealedView);
    await settle(h);
    await pump(http, { [`${INS_URL}/ins1`]: sealedView }, 3);
    await settle(h);
    expect(text(el)).toMatch(/\bSealed\b/);
    const vt = cardWith(el, [/Valid through/, /\(derived\)|derived/i]);
    expect(vt, 'the "Valid through (derived)" label').toBeTruthy();
    expect(text(el)).toMatch(date('2027-11-20'));
    expect(buttons(el, /^Seal( inspection)?$/).filter((b) => !isOff(b)).length, 'no enabled Seal on a sealed item').toBe(0);
  });

  it('WOM50_AC2_GivenThePassedItemsRecorder_WhenOpened_ThenSealIsDisabledWithAReasonAndNothingIsPosted', async () => {
    const http = bed();
    signInAs(ALL, 'u-rec');
    const { el, h } = await open(http, '/scheduling/inspections/ins1', { [`${INS_URL}/ins1`]: PASSED({ allowedActions: ['add_addendum', 'addendum'] }) });
    expect(text(el)).toMatch(/\bPassed\b/);
    const seal = buttons(el, /^Seal( inspection)?$/)[0];
    expect(seal, 'Seal is shown to the recorder').toBeTruthy();
    expect(isOff(seal), 'Seal is disabled for the recorder').toBe(true);
    const why = `${describedText(seal, el)} ${seal.getAttribute('title') ?? ''}`; // UX1 9.4: the reason is named by aria-describedby
    expect(why, 'the reason names the separation of duties').toMatch(/recorded|different person|another (person|approver)|someone else/i);
    seal.click();
    await settle(h);
    expect(pending(http, `${INS_URL}/ins1/seal`).length, 'nothing is posted').toBe(0);
  });

  // ---------------------------------------------------------------------------------------- schedule dialog (allowed action schedule)

  it('WOM50_DETAIL_GivenTheScheduleAction_WhenEndIsBeforeStart_ThenRefused_AndWithAValidWindowItPostsTheSchedule', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/inspections/ins1', { [`${INS_URL}/ins1`]: INSPECTION() });
    const open1 = controls(el, /^Schedule( inspection)?$/)[0];
    expect(open1, 'a Schedule action').toBeTruthy();
    open1.click();
    await settle(h);
    let f = form(el, 'ins-schedule');
    expect(field(f, /^(Scheduled )?[Ss]tart/), 'start').toBeTruthy();
    expect(field(f, /^(Scheduled )?[Ee]nd/), 'end').toBeTruthy();
    expect(field(f, /^Reason/), 'an optional reason').toBeTruthy();
    const startEl = field(f, /^(Scheduled )?[Ss]tart/)!;
    const asValue = (iso: string) => (startEl.getAttribute('type') === 'date' ? iso.slice(0, 10) : iso);
    fill(f, /^(Scheduled )?[Ss]tart/, asValue('2026-11-12T11:00'));
    fill(f, /^(Scheduled )?[Ee]nd/, asValue('2026-11-12T09:00'));
    await settle(h);
    submitOf(f, /^(Schedule|Save|Save schedule|Schedule inspection)$/).click();
    await settle(h);
    expect(pending(http, `${INS_URL}/ins1/schedule`).length, 'an end before the start is refused').toBe(0);
    expect(errorsText(el) + ' ' + errorsText(document), 'the end-after-start message').toMatch(/end|after|start/i);
    f = form(el, 'ins-schedule');
    fill(f, /^(Scheduled )?[Ss]tart/, asValue('2026-11-12T09:00'));
    fill(f, /^(Scheduled )?[Ee]nd/, asValue('2026-11-12T11:00'));
    fill(f, /^Reason/, 'Booked with the contractor');
    await settle(h);
    submitOf(f, /^(Schedule|Save|Save schedule|Schedule inspection)$/).click();
    await settle(h);
    const post = await request(http, `${INS_URL}/ins1/schedule`, 'POST', h);
    const b = post.request.body as { scheduledStart: string; scheduledEnd: string; reason: string | null };
    expect(b.scheduledStart, 'a start').toBeTruthy();
    expect(new Date(b.scheduledEnd).getTime() - new Date(b.scheduledStart).getTime(), 'end two hours after start').toBe(2 * 3600_000);
    expect(b.reason).toBe('Booked with the contractor');
  });

  it('WOM50_DETAIL_GivenNoScheduleAction_WhenOpened_ThenTheScheduleActionIsHidden', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/inspections/ins1', { [`${INS_URL}/ins1`]: INSPECTION({ allowedActions: ['record_result', 'result'] }) });
    expect(controls(el, /^Schedule( inspection)?$/).length, 'no Schedule action without the allowed action').toBe(0);
    expect(maybeForm(el, 'ins-schedule')).toBeNull();
  });

  it('WOM50_DETAIL_GivenASealedItem_WhenOpened_ThenNoResultFormAndAddAddendumOnly', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/inspections/ins1', { [`${INS_URL}/ins1`]: SEALED() });
    expect(maybeForm(el, 'ins-result'), 'a sealed item shows no result form').toBeNull();
    const rec = controls(el, /^(Record result|Save result)$/)[0];
    if (rec) expect(isOff(rec), 'no enabled Record result on a sealed item').toBe(true);
    expect(controls(el, /^Add addendum$/).length, 'Add addendum').toBeGreaterThan(0);
    expect(controls(el, /^Cancel( inspection)?$/).filter((c) => !isOff(c)).length, 'nobody can cancel an inspection').toBe(0);
    expect(text(el)).toContain('SB-2026-90114');
    expect(cardWith(el, [/Valid through/, date('2027-11-20')]), 'valid through with its date').toBeTruthy();
  });

  it('WOM50_DETAIL_GivenAddenda_WhenOpened_ThenTheyAreListedWithKindDateReasonAndActor', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/inspections/ins1', { [`${INS_URL}/ins1`]: SEALED() });
    const a = cardWith(el, ['Inspector sent the signed copy a day later']);
    expect(a, 'the addendum reason').toBeTruthy();
    const around = text(a!.closest('tr, li, .ww-card, section') ?? a);
    expect(around).toMatch(/Certificate attached|certificate_attached|Certificate/i);
    expect(around).toMatch(date('2026-11-21'));
    expect(around).toContain('Pat Planner');
  });

  it('WOM50_DETAIL_GivenTheAddendumDialog_WhenSubmittedWithoutReason_ThenRefused_CorrectionDisabledForTheRecorder_AndANoteIsPosted', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/inspections/ins1', { [`${INS_URL}/ins1`]: SEALED() });
    controls(el, /^Add addendum$/)[0].click();
    await settle(h);
    let f = form(el, 'ins-addendum');
    // correction: the recorder (sealedBy = me) may not correct their own record; disabled with a reason
    const s = selectField(f, /^(Kind|Type|Addendum kind)/);
    const scope = f.closest('[role="dialog"], dialog, .cdk-overlay-pane') ?? f;
    if (s) {
      const o = [...s.options].find((x) => x.value === 'correction' || /^Correction/.test(text(x)));
      expect(o, 'a Correction kind').toBeTruthy();
      expect(o!.disabled, 'Correction is disabled for the recorder').toBe(true);
    } else {
      const r = radioGroup(f, /^(Kind|Type|Addendum kind)/).find((x) => x.value === 'correction' || /^Correction/.test(labelOf(x)));
      expect(r, 'a Correction kind').toBeTruthy();
      expect(r!.disabled, 'Correction is disabled for the recorder').toBe(true);
    }
    expect(text(scope), 'the reason correction is disabled').toMatch(/recorded|different person|another person|someone else/i);
    chooseValue(f, /^(Kind|Type|Addendum kind)/, 'note', /^Note$/);
    await settle(h);
    f = form(el, 'ins-addendum');
    submitOf(f, /^(Add addendum|Save|Add|Save addendum)$/).click();
    await settle(h);
    expect(pending(http, ADDENDA_URL).length, 'no addendum without a reason').toBe(0);
    expect(errorsText(el) + ' ' + errorsText(document)).toMatch(/reason/i);
    f = form(el, 'ins-addendum');
    fill(f, /^Reason/, 'Inspector name spelled wrongly on the certificate');
    await settle(h);
    submitOf(f, /^(Add addendum|Save|Add|Save addendum)$/).click();
    await settle(h);
    const post = await request(http, ADDENDA_URL, 'POST', h);
    const b = post.request.body as Record<string, unknown>;
    expect(b['kind']).toBe('note');
    expect(b['reason']).toBe('Inspector name spelled wrongly on the certificate');
  });

  it('WOM50_DETAIL_GivenAFailedItem_WhenOpened_ThenTheFollowUpWorkOrderLinkAndReadOnly', async () => {
    const http = bed();
    signInAs(ALL);
    const failed = INSPECTION({ state: 'failed', result: 'fail', performedLocalDate: '2026-10-30', findingLevel: 'major', failFinding: 'Relief valve out of tolerance',
      followUpWorkOrderId: 'wf1', followUpWorkOrderNumber: 'WO-000471', retestInstanceId: 'ins9', allowedActions: ['add_addendum', 'addendum'] });
    const { el } = await open(http, '/scheduling/inspections/ins1', { [`${INS_URL}/ins1`]: failed });
    const link = el.querySelector('a[href="/work-orders/wf1"]');
    expect(link, 'the follow-up work order link').toBeTruthy();
    expect(text(link!.closest('p, li, dd, div, section') ?? link)).toContain('WO-000471');
    expect(maybeForm(el, 'ins-result'), 'a failed item renders read-only').toBeNull();
    expect(text(el)).toContain('Relief valve out of tolerance');
  });

  it('PMS22_DETAIL_GivenRemindersSent_WhenOpened_ThenTheRemindersSectionShowsTheCount', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/inspections/ins1', { [`${INS_URL}/ins1`]: INSPECTION({ remindersSent: 3 }) });
    const sec = ([...el.querySelectorAll('section, .ww-card, dl, div')] as HTMLElement[])
      .filter((s) => /Reminders?/.test(text(s.querySelector('h2, h3, dt, legend, caption') ?? s)) && /\b3\b/.test(text(s)))
      .sort((a, b) => text(a).length - text(b).length)[0];
    expect(sec, 'a Reminders section with the count 3').toBeTruthy();
  });

  it('WOM50_DETAIL_GivenNoSchedulingEdit_WhenOpened_ThenRecordResultIsAbsentOrDisabledWithAReason', async () => {
    const http = bed();
    signInAs(['scheduling.view']);
    const { el } = await open(http, '/scheduling/inspections/ins1', { [`${INS_URL}/ins1`]: INSPECTION({ allowedActions: [] }) });
    const f = maybeForm(el, 'ins-result');
    if (f) {
      const b = saveResult(f);
      expect(isOff(b), 'Save result is not enabled').toBe(true);
      expect(describedText(b, el).length + text(f).length, 'it names its reason').toBeGreaterThan(0);
    }
  });
});

// ================================================================================================ pre-use submit (scr-chk-inspection-record layout)

const CHECK_URL = `${PREUSE_URL}/c1`;
const SUBMIT_URL = `${PREUSE_URL}/c1/submit`;
const submitCheck = (f: HTMLFormElement) => submitOf(f, /^(Submit|Submit check|Save inspection|Save|Submit inspection)$/);

function answer(f: HTMLFormElement, step: string, value: 'pass' | 'fail' | 'na'): void {
  const words = value === 'pass' ? /^Pass$/ : value === 'fail' ? /^Fail$/ : /^(Not applicable|N\/A|NA)$/;
  const radios = radioGroup(f, new RegExp(`^${step}`));
  const r = radios.find((x) => x.value === value) ?? radios.find((x) => words.test(labelOf(x)));
  if (!r) throw new Error(`no ${value} choice for step ${step}`);
  r.click();
}

describe('pre-use check submit (PMS-23; /scheduling/inspections/preuse/:cycleId)', () => {
  it('PMS23_SUBMIT_GivenTheSteps_WhenOpened_ThenEachStepHasPassFailNaWithNothingChosen', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/inspections/preuse/c1', { [CHECK_URL]: CHECK() });
    const f = form(el, 'ins-preuse');
    expect(text(el)).toContain('AST-000231');
    for (const s of STEPS) {
      const radios = radioGroup(f, new RegExp(`^${s.label}`));
      expect(radios.length, `three choices for ${s.label}`).toBe(3);
      expect(radios.some((r) => r.checked), `${s.label} has no default`).toBe(false);
    }
  });

  it('PMS23_SUBMIT_GivenAnUnansweredStep_WhenSubmitted_ThenRefusedAndNothingPosted', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/inspections/preuse/c1', { [CHECK_URL]: CHECK() });
    const f = form(el, 'ins-preuse');
    answer(f, 'Horn works', 'pass');
    answer(f, 'Brakes hold on the ramp', 'pass');
    await settle(h);
    submitCheck(f).click();
    await settle(h);
    expect(pending(http, SUBMIT_URL).length, 'every step needs an answer').toBe(0);
    expect(errorsText(el)).toMatch(/choose|answer|result|required/i);
  });

  it('PMS23_SUBMIT_GivenAFail_WhenChosen_ThenAWorkOrderWillBeCreated_AndTheResultsArePostedOnceInOrder', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/inspections/preuse/c1', { [CHECK_URL]: CHECK() });
    const f = form(el, 'ins-preuse');
    expect(text(el)).not.toContain('A work order will be created');
    answer(f, 'Horn works', 'pass');
    answer(f, 'Brakes hold on the ramp', 'fail');
    answer(f, 'Forks free of cracks', 'na');
    await settle(h);
    expect(text(el), 'the fail warns before submit').toContain('A work order will be created');
    const b = submitCheck(form(el, 'ins-preuse'));
    b.click();
    b.click();
    await settle(h);
    const posts = pending(http, SUBMIT_URL);
    expect(posts.length, 'posted once (double tap)').toBe(1);
    const body = posts[0].request.body as { results: { stepId: string; result: string }[]; clientTime?: string | null };
    expect(body.results.map((r) => r.stepId)).toEqual(['st1', 'st2', 'st3']);
    expect(body.results.map((r) => r.result)).toEqual(['pass', 'fail', 'na']);
    posts[0].flush(SUBMITTED);
    await settle(h);
    expect(text(el), 'the defect order is shown').toContain('WO-000470');
  });

  it('PMS23_SUBMIT_GivenAnAlreadySubmittedCheck_WhenOpened_ThenReadOnlyWithTheRecordAndTheDefectOrder', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/inspections/preuse/c1', { [CHECK_URL]: SUBMITTED });
    const f = maybeForm(el, 'ins-preuse');
    if (f) {
      const radios = [...f.querySelectorAll('input[type="radio"]')] as HTMLInputElement[];
      expect(radios.every((r) => r.disabled), 'answers are read-only').toBe(true);
      const b = buttons(f, /^(Submit|Submit check|Save inspection|Save|Submit inspection)$/)[0];
      if (b) expect(isOff(b), 'no enabled submit').toBe(true);
    }
    const t = text(el);
    expect(t).toContain('Olu Operator');
    expect(t).toContain('Rolls back on the ramp');
    expect(el.querySelector('a[href="/work-orders/w9"]'), 'the defect order link').toBeTruthy();
  });

  it('PMS23_AC4_GivenASubmittedCheckWithItsInspection_WhenOpened_ThenInspectionRecordLinksToTheInstance', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/inspections/preuse/c1', { [CHECK_URL]: { ...SUBMITTED, inspectionId: 'ins7' } });
    const link = el.querySelector('a[href="/scheduling/inspections/ins7"]');
    expect(link, 'the link to the inspection instance (K98)').toBeTruthy();
    expect(text(link), 'the link reads "Inspection record"').toMatch(/^Inspection record$/);
  });
});

// ================================================================================================ scr-pm-route-form

const routeForm = (root: ParentNode) => form(root, 'pm-route', 'pm-route-form');
const saveRoute = (root: ParentNode) => buttons(root, /^(Save route|Save|Save changes|Save as [Dd]raft)$/).pop()!;

/** The stops rows (table body rows or list items holding an asset label), in order. */
function stopRows(root: ParentNode): HTMLElement[] {
  const rows = [...root.querySelectorAll('tbody tr, ol > li, ul > li')] as HTMLElement[];
  return rows.filter((r) => /AST-\d{6}/.test(text(r)) && buttons(r, /^(Remove( stop)?|Up|Move up|Down|Move down)\b/).length > 0);
}

describe('scr-pm-route-form (PMS-24)', () => {
  it('PMS24_ROUTE_GivenARoute_WhenOpened_ThenOrderedStopsWithTheirChecklistAndMoveUpDownRemove', async () => {
    const http = bed();
    signInAs(ALL);
    const { el } = await open(http, '/scheduling/routes/pm9', { [`${PM_URL}/pm9`]: ROUTE_PM() });
    routeForm(el);
    const rows = stopRows(el);
    expect(rows.length, 'three stops').toBe(3);
    expect(text(rows[0])).toContain('AST-000100');
    expect(text(rows[1])).toContain('AST-000142');
    expect(text(rows[2])).toContain('AST-000220');
    for (const r of rows) {
      expect(buttons(r, /^(Up|Move up)\b/).length, 'move up').toBe(1);
      expect(buttons(r, /^(Down|Move down)\b/).length, 'move down').toBe(1);
      expect(buttons(r, /^Remove( stop)?\b/).length, 'remove').toBe(1);
    }
    const ck = fields(rows[0], /(Checklist|Check)/)[0] as HTMLSelectElement | undefined;
    const shown = ck ? text(ck.selectedOptions?.[0]) : text(rows[0]);
    expect(shown, 'the stop checklist').toContain('Vibration and leaks');
  });

  it('PMS24_ROUTE_GivenMoveDownAndRemove_WhenSaved_ThenThePutCarriesKindRouteAndStopsInTheNewOrder', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/routes/pm9', { [`${PM_URL}/pm9`]: ROUTE_PM() });
    buttons(stopRows(el)[0], /^(Down|Move down)\b/)[0].click();
    await settle(h);
    expect(text(stopRows(el)[0]), 'stop 2 is first now').toContain('AST-000142');
    buttons(stopRows(el)[2], /^Remove( stop)?\b/)[0].click();
    await settle(h);
    const confirm = document.querySelector('[role="dialog"], dialog');
    if (confirm) buttons(confirm, /^(Remove( stop)?|Confirm|Yes)$/).pop()?.click();
    await settle(h);
    expect(stopRows(el).length, 'two stops left').toBe(2);
    saveRoute(el).click();
    await settle(h);
    const put = await request(http, `${PM_URL}/pm9`, 'PUT', h);
    const body = put.request.body as { schedule: { kind: string; stops: { assetId: string | null; locationId: string | null; checklistTemplateId: string | null; sequence: number }[] } };
    expect(body.schedule.kind).toBe('route');
    expect(body.schedule.stops.map((s) => s.assetId)).toEqual(['a2', 'a1']);
    expect(body.schedule.stops.map((s) => s.sequence)).toEqual([1, 2]);
    expect(body.schedule.stops.map((s) => s.checklistTemplateId)).toEqual(['ck2', 'ck1']);
  });

  it('PMS24_ROUTE_GivenANewRouteWithFewerThanTwoStops_WhenSaved_ThenRefusedAndNothingPosted', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/routes/new', {});
    const f = routeForm(el);
    fill(f, /^(Route name|Name)/, 'Line 1 morning round');
    await settle(h);
    saveRoute(el).click();
    await settle(h);
    expect(pending(http, PM_URL).length, 'no route without stops').toBe(0);
    expect(errorsText(el) + ' ' + text(el.querySelector('[role="alert"]')), 'the stops message').toMatch(/stop/i);
  });

  it('PMS24_ROUTE_GivenANewRoute_WhenTwoAssetStopsWithChecklistsAreAdded_ThenItPostsKindRouteWithStopsInOrder', async () => {
    const http = bed();
    signInAs(ALL);
    const { el, h } = await open(http, '/scheduling/routes/new', {});
    fill(routeForm(el), /^(Route name|Name)/, 'Line 1 morning round');
    for (const [tag, id, ck] of [['AST-000100', 'a1', 'ck1'], ['AST-000142', 'a2', 'ck2']] as const) {
      const add = controls(el, /^Add stop$/)[0];
      expect(add, 'Add stop').toBeTruthy();
      add.click();
      await settle(h);
      const q = fields(el, /(asset|stop)/i).filter((c) => c.tagName === 'INPUT' && (c as HTMLInputElement).type !== 'radio' && (c as HTMLInputElement).type !== 'checkbox').pop();
      expect(q, 'an asset search for the stop').toBeTruthy();
      set(q!, tag);
      q!.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
      await settle(h);
      await pump(http, LOOKUPS, 6);
      await settle(h);
      const sel = ([...el.querySelectorAll('select')] as HTMLSelectElement[]).find((s) => [...s.options].some((o) => o.value === id));
      if (sel) {
        sel.value = id;
        sel.dispatchEvent(new Event('change', { bubbles: true }));
      } else controls(el, new RegExp(tag)).filter((b) => b.tagName === 'BUTTON' || b.getAttribute('role') === 'option')[0]?.click();
      await settle(h);
      await pump(http, LOOKUPS, 3);
      const row = stopRows(el).find((r) => text(r).includes(tag));
      expect(row, `the stop ${tag}`).toBeTruthy();
      const ckSel = (fields(row!, /(Checklist|Check)/).find((c) => c.tagName === 'SELECT') as HTMLSelectElement | undefined)
        ?? ([...row!.querySelectorAll('select')] as HTMLSelectElement[]).find((s) => [...s.options].some((o) => o.value === ck));
      expect(ckSel, `a checklist choice for ${tag}`).toBeTruthy();
      ckSel!.value = ck;
      ckSel!.dispatchEvent(new Event('change', { bubbles: true }));
      await settle(h);
    }
    const kindSel = selectField(el, /^Work order type/);
    if (kindSel && !kindSel.value) chooseValue(el, /^Work order type/, 't-pm', /Routine PM/);
    const pri = selectField(el, /^Priority/);
    if (pri && !pri.value) chooseValue(el, /^Priority/, 'p-routine', /Routine/);
    await settle(h);
    saveRoute(el).click();
    await settle(h);
    const post = await request(http, PM_URL, 'POST', h);
    const body = post.request.body as { id: string; schedule: { kind: string; name: string; stops: { assetId: string | null; checklistTemplateId: string | null; sequence: number }[] } };
    expect(body.id, 'a client id').toBeTruthy();
    expect(body.schedule.kind).toBe('route');
    expect(body.schedule.name).toBe('Line 1 morning round');
    expect(body.schedule.stops.map((s) => s.assetId)).toEqual(['a1', 'a2']);
    expect(body.schedule.stops.map((s) => s.checklistTemplateId)).toEqual(['ck1', 'ck2']);
    expect(body.schedule.stops.map((s) => s.sequence)).toEqual([1, 2]);
  });
});
