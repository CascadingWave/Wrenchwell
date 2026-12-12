import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Route, Router, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Component } from '@angular/core';
import { Session } from '../../core/session';
import { Toast } from '../../shell/toast';
import { routes as appRoutes } from '../../app.routes';

/**
 * Run 4 R7b frontend, automation screens (QA, red first: the screens do not exist yet). Every screen is reached through the ONE lazy parent the
 * app declares at 'admin/automation' (app.routes, loadChildren; brief qa_r7b, fork K142), found at run time: while it is missing every test lands
 * on the blank page and fails on its own assertion (no import of a file that does not exist yet, no component class name guessed).
 * Routes: /admin/automation (scr-aut-rule-list), /admin/automation/rules/new and /rules/:id (scr-aut-rule-form), /rules/:id/test (scr-aut-rule-test),
 * /admin/automation/runs (scr-aut-run-log). Forms (data-ww-form): aut-rule, aut-test, aut-pause.
 * API (all /api/v1, camelCase; K141; no C# DTOs exist yet, so the fixtures follow the K132/K141 field lists - QA proposals marked below):
 *   GET /automation/rules -> { items[{ id, code, name, description, state draft|enabled|disabled|retired, triggerEvent, triggerEventLabel, siteIds,
 *     siteNames, currentVersion, enabledVersion, lastRunOutcome, lastRunAt, needsAttention, rowVersion }], total }
 *   POST /automation/rules { name, description, siteIds, triggerEvent, conditions[{ field, op, value }], actions[{ kind, params }], cooldownMinutes,
 *     includeImports } or { templateCode, params } -> 201 the rule (state draft); GET/PUT /automation/rules/{id} (PUT carries rowVersion);
 *   POST /automation/rules/{id}/enable | /disable | /retire; GET /automation/rules/{id}/versions -> [{ version, createdAt, createdByName, enabled }]
 *   POST /automation/rules/{id}/test { eventAuditId } | { sample{ subjectType, subjectId } } -> { runId, outcome dry_run, wouldFire, reasonCode,
 *     conditions[{ label, matched }], actions[{ index, kind, description }] } (K139)
 *   GET /automation/templates -> [{ code, name, description, triggerEvent }]; GET /automation/catalog -> { events[{ code, label, synthetic }],
 *     conditionFields[{ field, label, operators[], values[{ code, label }] }], operators[{ op, label }], actions[{ kind, label }], settableFields[],
 *     notifyRecipients[{ kind, label }], assignTargets[{ kind team|queue, label }] }
 *   GET/POST /automation/engine { paused, pausedAt, pausedByName, reason } / { paused, reason } (K136 kill switch, automation.administer)
 *   GET /automation/runs?ruleId&outcome&from&to&siteId -> { items[{ id, ruleId, ruleCode, ruleName, ruleVersion, triggerEventLabel, subjectType,
 *     subjectId, subjectLabel, siteId, siteName, siteTzId, outcome, reasonCode, attempts, startedAt, finishedAt }], total };
 *   GET /automation/runs/{id} (with actions[{ index, kind, state, label, result }]); GET /automation/runs/export.csv?<filters>
 * ACs: PLT-55 AC1 (a template creates a disabled draft), AC2 (no action refused at the field, a fourth action not offered), AC3 (edit = a new
 * version, versions listed); PLT-56 AC3 (no named person, no webhook or status action offered; a 422 shown at the field); PLT-57 AC1 (row:
 * rule, version, record, outcome, time in the site zone), AC4 (no delete control); PLT-58 AC3 (dry run says nothing was changed, would-be
 * actions shown); PLT-59 (Enable / Disable with automation.enable only); PLT-61 AC1 (kill switch banner on all four screens), AC5 (no
 * administer: the switch is absent or disabled with a reason). Server-only ACs (loops, caps, retries, isolation, audit) are backend tests.
 * Contract gaps (one line each):
 * - the rule detail carries the CURRENT version's fields flat (triggerEvent, conditions, actions, cooldownMinutes, includeImports) (QA proposal).
 * - lastRunOutcome / lastRunAt on the list row (QA proposal; K141 names no list fields).
 * - templates answer a bare array (an { items } wrapper is also tolerated by the builder's code, not by this fixture).
 * - catalog field names (conditionFields, operators, actions, notifyRecipients, assignTargets) are QA proposals (K141: "events, condition
 *   fields/ops, actions, settable fields").
 * - engine POST body { paused, reason } (an { action: 'pause'|'resume' } form is accepted by the assertions).
 * - the dry run "past event" path needs a list of past events (no K141 route): only the choice being offered is asserted.
 * - the run detail opens in place (a panel or dialog) or on /admin/automation/runs/:id; either is accepted (brief names five routes).
 * - reason codes shown in words: engine_paused "paused", denied_regulated "regulated", conditions_false "condition(s) not met" (QA words).
 * Mockup-vs-spec differences resolved here (one line each; rulings F30-F35: mockup layout wins, binding fields from the brief / forks):
 * - mockup routes /admin/automation/rules (list) and /rules/:ruleId; the brief's /admin/automation and /admin/automation/rules/:id asserted.
 * - mockup form key aut-rule-form and test key aut-rule-test; the brief's aut-rule and aut-test asserted.
 * - mockup list has no Code column, no templates, no kill switch; brief/spec 9 code column, templates and the switch asserted.
 * - mockup shows a Tested state; brief/K132 states draft|enabled|disabled|retired: the four words asserted (Tested not required).
 * - mockup condition row has field + "is" (a value list, no operator); K134 field / operator / value asserted.
 * - mockup action types Send notice / Set priority / Assign to team / Add comment; K135 notify / assign (team or queue) / set_field /
 *   create_work_order asserted (no Add comment, the mockup's comment action is not in the catalog).
 * - mockup test page picks a rule and a sample record; the brief's past event or record on /rules/:id/test asserted.
 * - mockup run log filters rule / outcome / from; the brief's rule, outcome, from, to, site asserted; mockup has no CSV: brief asserted.
 * - mockup outcome word "Loop-blocked", brief "Loop blocked": either accepted; "Dry-run" / "Dry run" either accepted.
 * QA assumptions (one line each):
 * - the session's sites are Northgate Plant (s1) and Eastside Depot (s2); the scope control is a select or checkboxes named by site.
 * - an action block is a fieldset / group whose legend (or aria-label) starts "Action <n>"; its first select is the action kind.
 * - "disabled with a reason" = disabled plus aria-describedby / title / nearby text naming the permission.
 * - a confirmation dialog after Enable / Disable / Resume is answered when shown (its Reason filled), never required.
 */

const SITE = { id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const SITE2 = { id: 's2', name: 'Eastside Depot', shortCode: 'ED1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const ALL = ['automation.view', 'automation.create', 'automation.edit', 'automation.enable', 'automation.administer', 'work_orders.view', 'teams.view', 'sites.view'];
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
  [...root.querySelectorAll('button, a, [role="tab"], [role="menuitem"], [role="switch"]')].filter((b) => name.test(nameOf(b))) as HTMLElement[];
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

const isPlaceholder = (o: HTMLOptionElement) => o.value === '' || o.disabled || /^(Choose|Select|Pick|-+|Any)\b/i.test(text(o));
const realOptions = (s: HTMLSelectElement) => [...s.options].filter((o) => !isPlaceholder(o));

function chooseIn(s: HTMLSelectElement, value: string, words: RegExp): void {
  const o = [...s.options].find((x) => x.value === value) ?? [...s.options].find((x) => words.test(text(x)));
  if (!o) throw new Error(`no option ${value} in ${labelOf(s)}`);
  s.value = o.value;
  s.dispatchEvent(new Event('change', { bubbles: true }));
}

function chooseValue(root: ParentNode, label: RegExp, value: string, words: RegExp): void {
  const s = selectField(root, label);
  if (s) return chooseIn(s, value, words);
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

/** The error text bound to a control: its aria-describedby, or the .ww-error inside its field / fieldset. */
function errorAt(c: Element | null | undefined): string {
  if (!c) return '';
  const own = describedText(c as HTMLElement, document);
  const box = c.closest('.ww-field, fieldset, [role="group"], section');
  return `${own} ${[...(box?.querySelectorAll('.ww-error, [role="alert"]') ?? [])].map((e) => text(e)).join(' ')}`.trim();
}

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

const routerUrl = () => TestBed.inject(Router).url;
const ZONE = /America\/Chicago|\bCT\b|\bCST\b|\bCDT\b/;
const PAUSED = 'Automation is paused';

/** Everything the person can read, the routed page plus a dialog or toast outside it. */
const visible = (el: Element) => `${text(el)} ${text(document.querySelector('[role="dialog"], dialog, .cdk-overlay-container'))} ${TestBed.inject(Toast).current()?.text ?? ''}`;

// ------------------------------------------------------------------------------------------------ fixtures (synthetic)

const API = '/api/v1/automation';
const RULES_URL = `${API}/rules`;
const RULE_URL = (id = 'r1') => `${RULES_URL}/${id}`;
const VERSIONS_URL = (id = 'r1') => `${RULES_URL}/${id}/versions`;
const TEST_URL = (id = 'r1') => `${RULES_URL}/${id}/test`;
const ENABLE_URL = (id = 'r1') => `${RULES_URL}/${id}/enable`;
const DISABLE_URL = (id = 'r1') => `${RULES_URL}/${id}/disable`;
const TEMPLATES_URL = `${API}/templates`;
const CATALOG_URL = `${API}/catalog`;
const ENGINE_URL = `${API}/engine`;
const RUNS_URL = `${API}/runs`;
const RUN_URL = (id = 'run1') => `${RUNS_URL}/${id}`;
const CSV_URL = `${RUNS_URL}/export.csv`;

const CATALOG = {
  events: [
    { code: 'workorders.workorder.created', label: 'Work order created', synthetic: false },
    { code: 'workorders.workorder.completed', label: 'Work order completed', synthetic: false },
    { code: 'scheduling.inspection.failed', label: 'Inspection failed', synthetic: false },
    { code: 'synthetic.workorder.overdue', label: 'Work order overdue', synthetic: true },
  ],
  conditionFields: [
    { field: 'workorder.priority', label: 'Priority', type: 'code', operators: ['eq', 'ne', 'in', 'not_in'],
      values: [{ code: 'emergency', label: 'Emergency' }, { code: 'urgent', label: 'Urgent' }, { code: 'routine', label: 'Routine' }] },
    { field: 'workorder.safety', label: 'Safety flag', type: 'bool', operators: ['eq'], values: [{ code: 'true', label: 'Yes' }, { code: 'false', label: 'No' }] },
    { field: 'workorder.overdue_days', label: 'Overdue days', type: 'number', operators: ['gt', 'gte', 'lt', 'lte'], values: [] },
  ],
  operators: [
    { op: 'eq', label: 'is' }, { op: 'ne', label: 'is not' }, { op: 'in', label: 'is one of' }, { op: 'not_in', label: 'is none of' },
    { op: 'gt', label: 'more than' }, { op: 'gte', label: 'at least' }, { op: 'lt', label: 'less than' }, { op: 'lte', label: 'at most' },
    { op: 'is_null', label: 'is empty' }, { op: 'is_not_null', label: 'is not empty' },
  ],
  actions: [
    { kind: 'notify', label: 'Notify' }, { kind: 'assign', label: 'Assign to a team or queue' },
    { kind: 'set_field', label: 'Set a field' }, { kind: 'create_work_order', label: 'Create a work order' },
  ],
  settableFields: [{ field: 'priority', label: 'Priority' }],
  notifyRecipients: [{ kind: 'role', label: 'A role at the record site' }, { kind: 'team', label: 'A team' },
    { kind: 'assignee', label: 'The order assignee' }, { kind: 'supervisors', label: 'The record supervisors' }],
  assignTargets: [{ kind: 'team', label: 'A team' }, { kind: 'queue', label: 'Leave in the site queue' }],
};

const COND = [{ field: 'workorder.priority', op: 'eq', value: 'emergency' }];
const ACTS = [{ kind: 'notify', params: { recipientKind: 'team', teamId: 't-b', template: 'Emergency work order {number} at {site}' } }];

const R = (o: Record<string, unknown> = {}) => ({
  id: 'r1', code: 'R-0001', name: 'Emergency work order alert', description: 'Tell the mechanical crew about emergencies', state: 'enabled', priority: 100,
  triggerEvent: 'workorders.workorder.created', triggerEventLabel: 'Work order created', siteIds: ['s1'], siteNames: ['Northgate Plant'],
  currentVersion: 1, enabledVersion: 1, lastRunOutcome: 'executed', lastRunAt: '2026-11-04T14:41:00Z', needsAttention: false, rowVersion: 3,
  conditions: COND, actions: ACTS, cooldownMinutes: 0, includeImports: false, createdByName: 'Avery Admin', createdAt: '2026-11-01T15:00:00Z', ...o,
});

const RULES = {
  items: [
    R(),
    R({ id: 'r2', code: 'R-0002', name: 'Overdue escalation to supervisor', state: 'draft', triggerEvent: 'synthetic.workorder.overdue',
      triggerEventLabel: 'Work order overdue', currentVersion: 1, enabledVersion: null, lastRunOutcome: null, lastRunAt: null, rowVersion: 1 }),
    R({ id: 'r3', code: 'R-0003', name: 'Inspection failure notice', state: 'disabled', triggerEvent: 'scheduling.inspection.failed',
      triggerEventLabel: 'Inspection failed', lastRunOutcome: 'throttled', lastRunAt: '2026-10-20T12:00:00Z', rowVersion: 5 }),
    R({ id: 'r4', code: 'R-0004', name: 'Old close-out reminder', state: 'retired', triggerEvent: 'workorders.workorder.completed',
      triggerEventLabel: 'Work order completed', lastRunOutcome: 'skipped', lastRunAt: '2026-06-01T14:00:00Z', rowVersion: 9 }),
  ],
  total: 4,
};

const TEMPLATES = [
  { code: 'overdue_notify_supervisor', name: 'Overdue 2 days, notify supervisor', description: 'When an order is 2 days past due, notify the supervisors.',
    triggerEvent: 'synthetic.workorder.overdue' },
  { code: 'emergency_created_notify_role', name: 'Emergency work order created, notify a role', description: 'When an Emergency order is created, notify a role at the site.',
    triggerEvent: 'workorders.workorder.created' },
];

const ENGINE = (paused = false) => ({ paused, pausedAt: paused ? '2026-11-05T15:00:00Z' : null, pausedByName: paused ? 'Avery Admin' : null,
  reason: paused ? 'Investigating duplicate notices' : null });

const VERSIONS = [
  { version: 2, createdAt: '2026-11-05T15:00:00Z', createdByName: 'Avery Admin', enabled: false, triggerEvent: 'workorders.workorder.created' },
  { version: 1, createdAt: '2026-11-01T15:00:00Z', createdByName: 'Avery Admin', enabled: true, triggerEvent: 'workorders.workorder.created' },
];

const RUN = (o: Record<string, unknown> = {}) => ({
  id: 'run1', ruleId: 'r1', ruleCode: 'R-0001', ruleName: 'Emergency work order alert', ruleVersion: 1, triggerEvent: 'workorders.workorder.created',
  triggerEventLabel: 'Work order created', subjectType: 'work_order', subjectId: 'w4', subjectLabel: 'WO-000452', subjectNumber: 'WO-000452',
  siteId: 's1', siteName: 'Northgate Plant', siteTzId: 'America/Chicago', outcome: 'executed', reasonCode: null, attempts: 1,
  startedAt: '2026-11-04T14:41:00Z', finishedAt: '2026-11-04T14:41:02Z', ...o,
});

const RUNS = {
  items: [
    RUN(),
    RUN({ id: 'run2', subjectId: 'w5', subjectLabel: 'WO-000460', subjectNumber: 'WO-000460', outcome: 'throttled', reasonCode: 'rate_cap' }),
    RUN({ id: 'run3', subjectId: 'w6', subjectLabel: 'WO-000454', subjectNumber: 'WO-000454', outcome: 'loop_blocked', reasonCode: 'loop_chain' }),
    RUN({ id: 'run4', subjectId: 'w7', subjectLabel: 'WO-000470', subjectNumber: 'WO-000470', outcome: 'skipped', reasonCode: 'engine_paused' }),
    RUN({ id: 'run5', subjectId: 'w8', subjectLabel: 'WO-000471', subjectNumber: 'WO-000471', outcome: 'skipped', reasonCode: 'denied_regulated' }),
    RUN({ id: 'run6', subjectId: 'w9', subjectLabel: 'WO-000472', subjectNumber: 'WO-000472', outcome: 'skipped', reasonCode: 'conditions_false' }),
    RUN({ id: 'run7', subjectId: 'w10', subjectLabel: 'WO-000473', subjectNumber: 'WO-000473', outcome: 'failed', reasonCode: 'recipient_inactive', attempts: 3 }),
    RUN({ id: 'run8', subjectId: 'w11', subjectLabel: 'WO-000474', subjectNumber: 'WO-000474', outcome: 'dry_run', reasonCode: null }),
  ],
  total: 8,
};

const RUN_DETAIL = {
  ...RUN(),
  actions: [
    { index: 0, kind: 'notify', state: 'done', label: 'Notify team Crew B (mechanical)', result: { recipients: 3 } },
    { index: 1, kind: 'assign', state: 'done', label: 'Assign to team Crew B (mechanical)', result: { teamId: 't-b' } },
  ],
};

const WORK_ORDERS = { items: [
  { id: 'w4', number: 'WO-000452', title: 'Replace seal on transfer pump 2', status: 'approved', siteId: 's1' },
  { id: 'w5', number: 'WO-000460', title: 'Annual pressure vessel inspection, boiler 1', status: 'approved', siteId: 's1' },
], total: 2, page: 1, pageSize: 25 };

const COMMON: Record<string, unknown> = {
  '/api/v1/sites': [{ ...SITE }, { ...SITE2 }],
  '/api/v1/users': { items: [{ id: 'u-tess', fullName: 'Tess Technician', name: 'Tess Technician', status: 'active' },
    { id: 'u-marco', fullName: 'Marco Reyes', name: 'Marco Reyes', status: 'active' }], total: 2 },
  '/api/v1/teams': { items: [{ id: 't-b', name: 'Crew B (mechanical)', status: 'active', siteId: 's1' }], total: 1 },
  '/api/v1/roles': { items: [{ id: 'role-sup', name: 'Supervisor', code: 'SUP' }, { id: 'role-pln', name: 'Planner', code: 'PLN' }], total: 2 },
  '/api/v1/work-orders': WORK_ORDERS,
  '/api/v1/work-orders/lookups': { types: [], priorities: [{ valueId: 'p-em', code: 'emergency', label: 'Emergency', rank: 0, emergency: true }],
    holdReasons: [], cancelReasons: [], declineReasons: [], sites: [{ id: 's1', name: 'Northgate Plant' }], locations: [] },
  '/api/v1/config/lists': [],
  [CATALOG_URL]: CATALOG,
  [TEMPLATES_URL]: TEMPLATES,
  [RULES_URL]: RULES,
  [RULE_URL('r1')]: R(),
  [RULE_URL('r2')]: RULES.items[1],
  [VERSIONS_URL('r1')]: VERSIONS,
  [VERSIONS_URL('r2')]: [VERSIONS[1]],
  [RUNS_URL]: RUNS,
  [RUN_URL('run1')]: RUN_DETAIL,
};

const withEngine = (paused: boolean, t: Record<string, unknown> = {}) => ({ [ENGINE_URL]: ENGINE(paused), ...t });

@Component({ template: '' })
class Blank {}

/** The one lazy parent the app declares for automation ('admin/automation' with loadChildren), wherever it sits in app.routes. */
function automationParent(list: Routes = appRoutes): Route | undefined {
  for (const r of list) {
    if (r.path === 'admin/automation' && r.loadChildren) return r;
    const inner = r.children ? automationParent(r.children) : undefined;
    if (inner) return inner;
  }
  return undefined;
}

function bed(): HttpTestingController {
  const parent = automationParent();
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      ...(parent ? [{ path: 'admin/automation', loadChildren: parent.loadChildren, canMatch: parent.canMatch, canActivate: parent.canActivate } as Route] : []),
      { path: '**', component: Blank },
    ])],
  });
  return TestBed.inject(HttpTestingController);
}

type Opened = { el: HTMLElement; h: RouterTestingHarness; http: HttpTestingController };

async function open(url: string, table: Record<string, unknown> = {}, permissions = ALL): Promise<Opened> {
  const http = bed();
  signInAs(permissions);
  const all = { ...COMMON, [ENGINE_URL]: ENGINE(false), ...table };
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await pump(http, all);
  await nav;
  await settle(h);
  await pump(http, all, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

/** Answers the GETs a step makes after a click, then renders. */
async function step(o: Opened, table: Record<string, unknown> = {}): Promise<HTMLElement> {
  await settle(o.h);
  await pump(o.http, { ...COMMON, [ENGINE_URL]: ENGINE(false), ...table }, 4);
  await settle(o.h);
  o.el = o.h.routeNativeElement as HTMLElement;
  return o.el;
}

/** Answers a confirmation dialog when one is shown (Reason filled), else nothing. */
async function confirmIfAsked(o: Opened, name: RegExp): Promise<void> {
  const d = document.querySelector('[role="dialog"], dialog[open]');
  if (!d) return;
  const reason = field(d, /^Reason/);
  if (reason) set(reason, 'E2E unit: routine change');
  await settle(o.h);
  const b = buttons(d, name).pop();
  b?.click();
  await settle(o.h);
}

afterEach(() => {
  seen.length = 0;
  vi.restoreAllMocks();
});

// ------------------------------------------------------------------------------------------------ rule form helpers

const RULE_FORM = 'aut-rule';
const ruleForm = () => form(RULE_FORM);
const TRIGGER = /^(Event|When|Trigger)/i;
const C_FIELD = /^(Condition( \d+)?:? )?field\b/i;
const C_OP = /^(Condition( \d+)?:? )?(operator|comparison)\b/i;
const C_VALUE = /^(Condition( \d+)?:? )?value\b/i;
const SAVE = /^Save( rule)?( \(disabled\)| as draft| disabled)?$/i;

/** Action blocks: the outermost fieldset / group whose legend or aria-label starts "Action <n>". */
function actionBlocks(f: ParentNode): HTMLElement[] {
  const all = ([...f.querySelectorAll('fieldset, [role="group"], section, li, .ww-card')] as HTMLElement[]).filter((e) => {
    const head = text(e.querySelector(':scope > legend, :scope > h3, :scope > h4, :scope > .ww-legend')) || e.getAttribute('aria-label') || '';
    return /^Action \d+\b/i.test(head);
  });
  return all.filter((e) => !all.some((o) => o !== e && o.contains(e)));
}

const addAction = (f: ParentNode) => buttons(f, /^Add (an )?action$/i)[0];
const addCondition = (f: ParentNode) => buttons(f, /^Add (a )?condition$/i)[0];
const kindSelect = (b: HTMLElement) => (selectField(b, /type|kind|^Action/i) ?? b.querySelector('select')) as HTMLSelectElement | null;

async function ensureActions(o: Opened, n: number): Promise<HTMLElement[]> {
  for (let i = 0; i < 6 && actionBlocks(ruleForm()).length < n; i++) {
    const a = addAction(ruleForm());
    if (!a || isOff(a)) break;
    a.click();
    await step(o);
  }
  return actionBlocks(ruleForm());
}

/** Picks the first real option of every empty select, and fills every empty text / number input in scope (the action's own parameters). */
async function fillRest(o: Opened, scope: () => ParentNode): Promise<void> {
  for (let round = 0; round < 4; round++) {
    let changed = false;
    for (const s of [...scope().querySelectorAll('select')] as HTMLSelectElement[]) {
      if (s.value && !isPlaceholder(s.selectedOptions[0] ?? s.options[0])) continue;
      const first = realOptions(s)[0];
      if (!first) continue;
      s.value = first.value;
      s.dispatchEvent(new Event('change', { bubbles: true }));
      changed = true;
    }
    for (const i of [...scope().querySelectorAll('input:not([type]), input[type="text"], input[type="number"], textarea')] as (HTMLInputElement | HTMLTextAreaElement)[]) {
      if (i.value) continue;
      set(i, i.getAttribute('type') === 'number' ? '1' : 'Emergency work order {number}');
      changed = true;
    }
    await step(o);
    if (!changed) break;
  }
}

async function chooseKind(o: Opened, index: number, kind: string, words: RegExp): Promise<HTMLElement> {
  const s = kindSelect(actionBlocks(ruleForm())[index]);
  if (!s) throw new Error(`no action kind select in action ${index + 1}`);
  chooseIn(s, kind, words);
  await step(o);
  return actionBlocks(ruleForm())[index];
}

async function chooseScope(o: Opened): Promise<void> {
  const s = selectField(ruleForm(), /^(Site|Sites|Scope)/i);
  if (s) chooseIn(s, 's1', /Northgate Plant/);
  else {
    const box = ([...ruleForm().querySelectorAll('input[type="checkbox"], input[type="radio"]')] as HTMLInputElement[]).find((c) => /Northgate Plant/.test(labelOf(c)));
    if (!box) throw new Error('no site scope control naming Northgate Plant');
    if (!box.checked) box.click();
  }
  await step(o);
}

async function addPriorityCondition(o: Opened): Promise<void> {
  if (!selectField(ruleForm(), C_FIELD)) {
    addCondition(ruleForm())?.click();
    await step(o);
  }
  chooseValue(ruleForm(), C_FIELD, 'workorder.priority', /^Priority$/);
  await step(o);
  chooseValue(ruleForm(), C_OP, 'eq', /^is$/);
  await step(o);
  const v = field(ruleForm(), C_VALUE);
  if (!v) throw new Error('no condition value control');
  if (v.tagName === 'SELECT') chooseIn(v as HTMLSelectElement, 'emergency', /^Emergency$/);
  else set(v, 'emergency');
  await step(o);
}

// ================================================================================================ scr-aut-rule-list

describe('scr-aut-rule-list (PLT-55, PLT-59, PLT-61)', () => {
  it('AUT_LIST_GivenRules_WhenOpened_ThenEachRowShowsCodeNameStateWordWithIconTriggerAndLastRunOutcome', async () => {
    const { el } = await open('/admin/automation');
    expect(text(el.querySelector('h1'))).toMatch(/Automation/);
    expect(seen.some((r) => path(r.request) === RULES_URL), 'GET /automation/rules').toBe(true);
    const cases: [string, string, RegExp, string, RegExp | null][] = [
      ['R-0001', 'Emergency work order alert', /^Enabled$/, 'Work order created', /Executed/],
      ['R-0002', 'Overdue escalation to supervisor', /^Draft$/, 'Work order overdue', null],
      ['R-0003', 'Inspection failure notice', /^Disabled$/, 'Inspection failed', /Throttled/],
      ['R-0004', 'Old close-out reminder', /^Retired$/, 'Work order completed', /Skipped/],
    ];
    for (const [code, name, state, trigger, last] of cases) {
      const r = rowOf(el, code);
      expect(r, `the row of ${code}`).toBeTruthy();
      expect(text(r)).toContain(name);
      expect(text(r), `${code} trigger`).toContain(trigger);
      const w = wordEl(r!, state);
      expect(w, `${code} state word ${state}`).toBeTruthy();
      expect(hasIcon(w), `${code} state chip carries an icon`).toBe(true);
      if (last) expect(text(r), `${code} last run outcome`).toMatch(last);
    }
  });

  it('PLT55_AC1_GivenTheTemplates_WhenOneIsChosen_ThenItPostsTheTemplateCodeAndTheNewRuleIsADisabledDraft', async () => {
    const o = await open('/admin/automation');
    const start = controls(o.el, /^(Start from a template|Templates|Use a template|New from template)/i)[0];
    if (start) {
      start.click();
      await step(o);
    }
    const scope = () => document.body;
    expect(text(scope()), 'the gallery lists the starter templates').toContain('Overdue 2 days, notify supervisor');
    const card = ([...scope().querySelectorAll('li, .ww-card, tr, article, [role="listitem"], button')] as HTMLElement[])
      .filter((e) => text(e).includes('Overdue 2 days, notify supervisor')).sort((a, b) => text(a).length - text(b).length)[0];
    expect(card, 'the template card').toBeTruthy();
    const use = (card.tagName === 'BUTTON' ? card : controls(card, /^(Use|Use template|Start|Choose|Create|Create rule|Use this template)\b/i)[0]) as HTMLElement | undefined;
    expect(use, 'a control to use the template').toBeTruthy();
    use!.click();
    await settle(o.h);
    await confirmIfAsked(o, /^(Create|Create rule|Use template|Save|Confirm)/i);
    const posts = pending(o.http, RULES_URL);
    expect(posts.length, 'one POST /automation/rules').toBe(1);
    expect((posts[0].request.body as { templateCode?: string }).templateCode).toBe('overdue_notify_supervisor');
    posts[0].flush(R({ id: 'r9', code: 'R-0009', name: 'Overdue 2 days, notify supervisor', state: 'draft', enabledVersion: null, lastRunOutcome: null,
      triggerEvent: 'synthetic.workorder.overdue', triggerEventLabel: 'Work order overdue' }), { status: 201, statusText: 'Created' });
    await step(o, { [RULE_URL('r9')]: R({ id: 'r9', code: 'R-0009', name: 'Overdue 2 days, notify supervisor', state: 'draft', enabledVersion: null }),
      [VERSIONS_URL('r9')]: [VERSIONS[1]],
      [RULES_URL]: { items: [...RULES.items, R({ id: 'r9', code: 'R-0009', name: 'Overdue 2 days, notify supervisor', state: 'draft', enabledVersion: null })], total: 5 } });
    expect(pending(o.http, ENABLE_URL('r9')).length, 'nothing is enabled automatically').toBe(0);
    const shown = visible(o.el);
    expect(shown, 'the new rule is shown').toMatch(/R-0009|Overdue 2 days, notify supervisor/);
    expect(shown, 'it says the rule is a disabled draft').toMatch(/Draft|disabled/i);
  });

  it('AUT_LIST_GivenNoRules_WhenOpened_ThenTheEmptyStateOffersTheTemplates', async () => {
    const { el } = await open('/admin/automation', { [RULES_URL]: { items: [], total: 0 } });
    expect(text(el)).toMatch(/No automation rules yet|No rules/i);
    expect(text(el) + text(document.body), 'templates offered').toMatch(/template/i);
  });

  it('PLT61_AC1_GivenThePausedEngine_WhenEachOfTheFourScreensOpens_ThenTheBannerSaysAutomationIsPaused', async () => {
    for (const url of ['/admin/automation', '/admin/automation/rules/r1', '/admin/automation/rules/r1/test', '/admin/automation/runs']) {
      TestBed.resetTestingModule();
      const { el } = await open(url, withEngine(true));
      expect(seen.some((r) => path(r.request) === ENGINE_URL), `${url} asks the engine state`).toBe(true);
      expect(text(el), `${url} banner`).toContain(PAUSED);
    }
  });

  it('AUT_LIST_GivenARunningEngine_WhenOpened_ThenNoPausedBanner', async () => {
    const { el } = await open('/admin/automation', withEngine(false));
    expect(text(el)).not.toContain(PAUSED);
  });

  it('PLT61_KILL_GivenAdminister_WhenPauseWithoutThenWithAReason_ThenOnlyTheReasonedPausePostsAndTheDialogSaysEventsAreDropped', async () => {
    const o = await open('/admin/automation', withEngine(false));
    const p = controls(o.el, /^Pause( all rules| automation| the engine)?$/i)[0];
    expect(p, 'Pause control').toBeTruthy();
    expect(isOff(p)).toBe(false);
    p.click();
    await step(o);
    const f = form('aut-pause');
    expect(text(scopeOf(f)), 'the confirmation says events during a pause are dropped').toMatch(/dropped|not replayed|will not run later/i);
    expect(field(f, /^Reason/), 'a Reason field').toBeTruthy();
    submitOf(f, /^(Pause( all rules| automation)?|Confirm)$/i).click();
    await settle(o.h);
    expect(pending(o.http, ENGINE_URL).length, 'no POST without a reason').toBe(0);
    expect(errorsText(scopeOf(f)), 'refused at the field').toMatch(/reason/i);
    fill(f, /^Reason/, 'Investigating duplicate notices');
    submitOf(f, /^(Pause( all rules| automation)?|Confirm)$/i).click();
    await settle(o.h);
    const posts = pending(o.http, ENGINE_URL);
    expect(posts.length, 'one POST /automation/engine').toBe(1);
    const body = posts[0].request.body as { paused?: boolean; action?: string; reason?: string };
    expect(body.paused === true || body.action === 'pause', 'a pause').toBe(true);
    expect(body.reason).toBe('Investigating duplicate notices');
    posts[0].flush(ENGINE(true));
    await step(o, withEngine(true));
    expect(text(o.el), 'the banner after pausing').toContain(PAUSED);
  });

  it('PLT61_KILL_GivenAPausedEngine_WhenResume_ThenAResumePosts', async () => {
    const o = await open('/admin/automation', withEngine(true));
    const r = controls(o.el, /^Resume( all rules| automation| the engine)?$/i)[0];
    expect(r, 'Resume control').toBeTruthy();
    r.click();
    await settle(o.h);
    const f = maybeForm('aut-pause');
    if (f) {
      if (field(f, /^Reason/)) fill(f, /^Reason/, 'Duplicates fixed');
      submitOf(f, /^(Resume( all rules| automation)?|Confirm)$/i).click();
      await settle(o.h);
    } else await confirmIfAsked(o, /^(Resume|Confirm)/i);
    const posts = pending(o.http, ENGINE_URL);
    expect(posts.length, 'one POST /automation/engine').toBe(1);
    const body = posts[0].request.body as { paused?: boolean; action?: string };
    expect(body.paused === false || body.action === 'resume', 'a resume').toBe(true);
  });

  it('PLT61_AC5_GivenEnableButNoAdminister_WhenOpened_ThenThePauseControlIsAbsentOrDisabledWithAReason', async () => {
    const o = await open('/admin/automation', withEngine(false), without('automation.administer'));
    expect(text(o.el.querySelector('h1'))).toMatch(/Automation/);
    const p = controls(o.el, /^Pause( all rules| automation| the engine)?$/i)[0];
    if (p) {
      expect(isOff(p), 'disabled without automation.administer').toBe(true);
      const why = `${describedText(p, o.el)} ${p.getAttribute('title') ?? ''} ${text(o.el)}`;
      expect(why, 'the reason names the permission').toMatch(/automation\.administer|administer|permission/i);
      p.click();
      await settle(o.h);
    }
    expect(maybeForm('aut-pause'), 'no pause dialog').toBeNull();
    expect(pending(o.http, ENGINE_URL).length, 'no engine POST').toBe(0);
  });

  it('PLT57_AC4_GivenNoAutomationView_WhenTheListIsRouted_ThenItIsDeniedAndNoRuleIsAsked', async () => {
    const o = await open('/admin/automation', {}, ['work_orders.view']);
    expect(routerUrl(), 'not on the automation list').not.toBe('/admin/automation');
    expect(seen.some((r) => path(r.request) === RULES_URL), 'no GET /automation/rules').toBe(false);
    expect(text(o.el)).not.toContain('Emergency work order alert');
  });
});

// ================================================================================================ scr-aut-rule-form

describe('scr-aut-rule-form (PLT-55, PLT-56, PLT-59, PLT-60)', () => {
  it('AUT_FORM_GivenTheCatalog_WhenNewRuleOpens_ThenOneGuidedPageWhoseTriggerOptionsAreExactlyTheCatalogEvents', async () => {
    const o = await open('/admin/automation/rules/new');
    expect(seen.some((r) => path(r.request) === CATALOG_URL), 'GET /automation/catalog drives the form').toBe(true);
    const f = ruleForm();
    expect(buttons(f, /^Next$/).length, 'one guided page, not a wizard').toBe(0);
    const t = selectField(f, TRIGGER);
    expect(t, 'a trigger select').toBeTruthy();
    expect(realOptions(t!).map((x) => text(x)).sort(), 'the trigger options are the catalog events only').toEqual(CATALOG.events.map((e) => e.label).sort());
    expect(field(f, /^(Rule name|Name)/), 'a Name field').toBeTruthy();
    expect(text(f), 'the sections When / Only if / Then').toMatch(/When[\s\S]*Only if[\s\S]*Then/i);
  });

  it('PLT56_COND_GivenAConditionRow_WhenAFieldIsChosen_ThenOperatorsAndValuesComeFromTheCatalogAndThereIsNoOrControl', async () => {
    const o = await open('/admin/automation/rules/new');
    if (!selectField(ruleForm(), C_FIELD)) {
      const add = addCondition(ruleForm());
      expect(add, 'Add condition').toBeTruthy();
      add!.click();
      await step(o);
    }
    const fs = selectField(ruleForm(), C_FIELD);
    expect(fs, 'a condition field select').toBeTruthy();
    expect(realOptions(fs!).map((x) => text(x)).sort(), 'fields from the catalog').toEqual(CATALOG.conditionFields.map((c) => c.label).sort());
    chooseIn(fs!, 'workorder.priority', /^Priority$/);
    await step(o);
    const op = selectField(ruleForm(), C_OP);
    expect(op, 'an operator select').toBeTruthy();
    const opLabels = CATALOG.operators.filter((x) => CATALOG.conditionFields[0].operators.includes(x.op)).map((x) => x.label).sort();
    expect(realOptions(op!).map((x) => text(x)).sort(), 'the operators the catalog allows for Priority').toEqual(opLabels);
    const v = selectField(ruleForm(), C_VALUE);
    expect(v, 'a value select for a code field').toBeTruthy();
    expect(realOptions(v!).map((x) => text(x)).sort(), 'values from the catalog').toEqual(['Emergency', 'Routine', 'Urgent']);
    const f = ruleForm();
    expect(controls(f, /\bOR\b/).length + controls(f, /^Any of|match any|any condition/i).length, 'no OR control').toBe(0);
    for (const s of [...f.querySelectorAll('select')] as HTMLSelectElement[])
      expect([...s.options].some((x) => /^(OR|Any|Match any)$/i.test(text(x)) && !isPlaceholder(x)), `no OR choice in ${labelOf(s)}`).toBe(false);
    expect(/all (conditions )?(must )?match|all of\b/i.test(text(f)) || /\bAND\b/.test(text(f)), 'all conditions must match (AND)').toBe(true);
  });

  it('PLT55_AC2_GivenActions_WhenThreeAreAdded_ThenAddActionIsDisabledAndTheKindsAreTheFourCatalogActionsOnly', async () => {
    const o = await open('/admin/automation/rules/new');
    const blocks = await ensureActions(o, 3);
    expect(blocks.length, 'three action blocks').toBe(3);
    const add = addAction(ruleForm());
    expect(add, 'Add action is still shown').toBeTruthy();
    expect(isOff(add!), 'Add action disabled at 3').toBe(true);
    add!.click();
    await step(o);
    expect(actionBlocks(ruleForm()).length, 'no fourth action').toBe(3);
    const kinds = realOptions(kindSelect(blocks[0])!);
    expect(kinds.length, 'four action kinds').toBe(4);
    const t = kinds.map((x) => text(x)).join(' | ');
    for (const w of [/notif|notice/i, /assign/i, /set|field/i, /create.*work order/i]) expect(t, `kind ${w}`).toMatch(w);
    expect(t, 'no webhook, status, comment or script').not.toMatch(/webhook|status|comment|script|approve|close|\bsign/i); // QA fix (Developer, R7b): \b so "Assign" (asserted above) is not read as "sign"
    expect(buttons(blocks[0], /^Remove( action)?( 1)?$/i).length, 'each action can be removed').toBeGreaterThan(0);
  });

  it('PLT56_AC3_GivenAssign_WhenChosen_ThenATeamOrTheQueueIsOfferedAndNeverAPerson', async () => {
    const o = await open('/admin/automation/rules/new');
    await ensureActions(o, 1);
    const b = await chooseKind(o, 0, 'assign', /assign/i);
    const t = text(b);
    expect(t, 'a team is offered').toContain('Crew B (mechanical)');
    expect(t, 'the queue is offered').toMatch(/queue/i);
    expect(t, 'no person offered').not.toMatch(/Tess Technician|Marco Reyes|Avery Admin/);
    expect(fields(b, /person|user|technician|assignee/i).length, 'no person picker').toBe(0);
  });

  it('PLT55_SAVE_GivenAValidNewRule_WhenSaved_ThenThePostCarriesEventConditionsActionsAndSitesAndTheMessageSaysItStaysDisabled', async () => {
    const o = await open('/admin/automation/rules/new');
    fill(ruleForm(), /^(Rule name|Name)/, 'Emergency to mechanical crew');
    chooseValue(ruleForm(), TRIGGER, 'workorders.workorder.created', /^Work order created$/);
    await step(o);
    await chooseScope(o);
    await addPriorityCondition(o);
    await ensureActions(o, 1);
    await chooseKind(o, 0, 'notify', /notif|notice/i);
    await fillRest(o, () => actionBlocks(ruleForm())[0]);
    submitOf(ruleForm(), SAVE).click();
    await settle(o.h);
    const posts = pending(o.http, RULES_URL);
    expect(posts.length, `one POST /automation/rules (errors: ${errorsText(ruleForm())})`).toBe(1);
    const body = posts[0].request.body as { name: string; triggerEvent: string; siteIds: string[] | null; conditions: { field: string; op: string; value: unknown }[];
      actions: { kind: string; params: unknown }[] };
    expect(body.name).toBe('Emergency to mechanical crew');
    expect(body.triggerEvent).toBe('workorders.workorder.created');
    expect(body.siteIds, 'site scope').toContain('s1');
    expect(body.conditions.length).toBe(1);
    expect(body.conditions[0].field).toBe('workorder.priority');
    expect(body.conditions[0].op).toBe('eq');
    expect(JSON.stringify(body.conditions[0].value)).toContain('emergency');
    expect(body.actions.length).toBe(1);
    expect(body.actions[0].kind).toBe('notify');
    expect(JSON.stringify(body), 'no state or enable flag sent').not.toMatch(/"state":"enabled"|"enabled":true/);
    posts[0].flush(R({ id: 'r9', code: 'R-0009', name: 'Emergency to mechanical crew', state: 'draft', enabledVersion: null, lastRunOutcome: null }), { status: 201, statusText: 'Created' });
    await step(o, { [RULE_URL('r9')]: R({ id: 'r9', code: 'R-0009', name: 'Emergency to mechanical crew', state: 'draft', enabledVersion: null }),
      [VERSIONS_URL('r9')]: [VERSIONS[1]] });
    expect(pending(o.http, ENABLE_URL('r9')).length, 'not enabled by saving').toBe(0);
    expect(visible(o.el), 'the message says the rule stays disabled').toMatch(/disabled/i);
  });

  it('PLT55_AC2_GivenNoAction_WhenSaved_ThenItIsRefusedAtTheActionsFieldAndNothingIsSaved', async () => {
    const o = await open('/admin/automation/rules/new');
    fill(ruleForm(), /^(Rule name|Name)/, 'No action rule');
    chooseValue(ruleForm(), TRIGGER, 'workorders.workorder.created', /^Work order created$/);
    await step(o);
    await chooseScope(o);
    for (let i = 0; i < 4 && actionBlocks(ruleForm()).length; i++) {
      buttons(actionBlocks(ruleForm())[0], /^Remove/i)[0]?.click();
      await step(o);
    }
    expect(actionBlocks(ruleForm()).length, 'no action left').toBe(0);
    submitOf(ruleForm(), SAVE).click();
    await settle(o.h);
    const posts = pending(o.http, RULES_URL);
    if (posts.length) {
      posts[0].flush({ title: 'Validation failed', status: 422, code: 'actions_required', detail: 'Add at least one action.',
        errors: { actions: ['Add at least one action.'] } }, { status: 422, statusText: 'Unprocessable Entity' });
      await step(o);
    }
    expect(errorsText(ruleForm()), 'refused at the actions field').toMatch(/action/i);
    expect(routerUrl(), 'still on the new rule form').toBe('/admin/automation/rules/new');
  });

  it('PLT56_AC3_GivenAServerRefusal_WhenSaved_ThenThe422IsShownAtTheNameField', async () => {
    const o = await open('/admin/automation/rules/r1');
    fill(ruleForm(), /^(Rule name|Name)/, 'Overdue escalation to supervisor');
    submitOf(ruleForm(), SAVE).click();
    await settle(o.h);
    const put = await request(o.http, RULE_URL('r1'), 'PUT', o.h);
    put.flush({ title: 'Validation failed', status: 422, code: 'name_taken', detail: 'A rule with this name already exists.',
      errors: { name: ['A rule with this name already exists.'] } }, { status: 422, statusText: 'Unprocessable Entity' });
    await step(o);
    expect(errorAt(field(ruleForm(), /^(Rule name|Name)/)), 'the error at the Name field').toContain('A rule with this name already exists.');
  });

  it('PLT55_AC3_GivenAnEnabledRule_WhenEdited_ThenThePutCarriesTheRowVersionAndTheVersionsAreListed', async () => {
    const o = await open('/admin/automation/rules/r1');
    expect(seen.some((r) => path(r.request) === RULE_URL('r1')), 'GET the rule').toBe(true);
    expect((field(ruleForm(), /^(Rule name|Name)/) as HTMLInputElement).value).toBe('Emergency work order alert');
    expect(text(o.el), 'the versions list').toMatch(/Version 1|v1\b/i);
    fill(ruleForm(), /^(Rule name|Name)/, 'Emergency alert to crew B');
    submitOf(ruleForm(), SAVE).click();
    await settle(o.h);
    const put = await request(o.http, RULE_URL('r1'), 'PUT', o.h);
    const body = put.request.body as { name: string; rowVersion: number };
    expect(body.name).toBe('Emergency alert to crew B');
    expect(body.rowVersion).toBe(3);
    put.flush(R({ name: 'Emergency alert to crew B', currentVersion: 2, enabledVersion: 1, rowVersion: 4 }));
    await step(o, { [RULE_URL('r1')]: R({ name: 'Emergency alert to crew B', currentVersion: 2, enabledVersion: 1, rowVersion: 4 }), [VERSIONS_URL('r1')]: VERSIONS });
    const all = visible(o.el);
    expect(all, 'version 2 is listed').toMatch(/Version 2|v2\b/i);
    expect(all, 'version 1 still listed').toMatch(/Version 1|v1\b/i);
  });

  it('PLT59_ENABLE_GivenADraftAndAutomationEnable_WhenEnable_ThenItPostsEnable', async () => {
    const o = await open('/admin/automation/rules/r2');
    const e = controls(o.el, /^Enable( rule)?$/i)[0];
    expect(e, 'Enable').toBeTruthy();
    expect(isOff(e)).toBe(false);
    e.click();
    await settle(o.h);
    await confirmIfAsked(o, /^(Enable( rule)?|Confirm|Yes)$/i);
    expect(pending(o.http, ENABLE_URL('r2')).length, 'one POST .../enable').toBe(1);
  });

  it('PLT59_DISABLE_GivenAnEnabledRule_WhenDisable_ThenItPostsDisable', async () => {
    const o = await open('/admin/automation/rules/r1');
    const d = controls(o.el, /^Disable( rule)?$/i)[0];
    expect(d, 'Disable').toBeTruthy();
    d.click();
    await settle(o.h);
    await confirmIfAsked(o, /^(Disable( rule)?|Confirm|Yes)$/i);
    expect(pending(o.http, DISABLE_URL('r1')).length, 'one POST .../disable').toBe(1);
  });

  it('PLT59_ENABLE_GivenNoAutomationEnable_WhenOpened_ThenEnableIsAbsentOrDisabled', async () => {
    const o = await open('/admin/automation/rules/r2', {}, without('automation.enable', 'automation.administer'));
    const e = controls(o.el, /^Enable( rule)?$/i)[0];
    if (e) {
      expect(isOff(e), 'disabled without automation.enable').toBe(true);
      e.click();
      await settle(o.h);
    }
    expect(pending(o.http, ENABLE_URL('r2')).length, 'no enable POST').toBe(0);
  });
});

// ================================================================================================ scr-aut-rule-test

describe('scr-aut-rule-test (PLT-58 AC3, K139)', () => {
  async function pickRecord(o: Opened, f: HTMLFormElement): Promise<void> {
    const radio = ([...f.querySelectorAll('input[type="radio"]')] as HTMLInputElement[]).find((r) => /record/i.test(labelOf(r)));
    if (radio && !radio.checked) {
      radio.click();
      await step(o);
    }
    const notRadio = (x: Control) => (x as HTMLInputElement).type !== 'radio';
    const c = fields(form('aut-test'), /record/i).find(notRadio) ?? fields(form('aut-test'), /work order/i).find(notRadio);
    if (!c) throw new Error('no record control');
    if (c.tagName === 'SELECT') chooseIn(c as HTMLSelectElement, 'w4', /WO-000452/);
    else {
      set(c, 'WO-000452');
      await step(o);
      const opt = ([...document.querySelectorAll('[role="option"], .ww-option, li button')] as HTMLElement[]).find((x) => text(x).includes('WO-000452'));
      opt?.click();
    }
    await step(o);
  }

  it('PLT58_AC3_GivenARecord_WhenRunTest_ThenItPostsTheSampleAndShowsTheWouldBeActionsTheOutcomeAndThatNothingWasChanged', async () => {
    const o = await open('/admin/automation/rules/r1/test');
    const f = form('aut-test');
    await pickRecord(o, f);
    submitOf(form('aut-test'), /^(Run test|Run dry run|Test)$/i).click();
    await settle(o.h);
    const post = await request(o.http, TEST_URL('r1'), 'POST', o.h);
    const body = post.request.body as { sample?: { subjectType: string; subjectId: string }; eventAuditId?: string };
    expect(body.sample?.subjectId, 'the chosen record').toBe('w4');
    expect(body.sample?.subjectType).toMatch(/work_?order/i);
    post.flush({ runId: 'run-d1', outcome: 'dry_run', wouldFire: true, reasonCode: null,
      conditions: [{ label: 'Priority is Emergency', matched: true }],
      actions: [{ index: 0, kind: 'notify', description: 'Notify team Crew B (mechanical)' }, { index: 1, kind: 'assign', description: 'Assign to team Crew B (mechanical)' }] });
    await step(o);
    const t = text(o.el);
    expect(t).toMatch(/Dry run: nothing was changed/i);
    expect(t, 'would-be action 1').toContain('Notify team Crew B (mechanical)');
    expect(t, 'would-be action 2').toContain('Assign to team Crew B (mechanical)');
    expect(t, 'the outcome').toMatch(/would (run|fire)|Matched/i);
    expect(t, 'the condition').toContain('Priority is Emergency');
    expect(o.http.match((r) => r.method !== 'GET' && path(r) !== TEST_URL('r1')).length, 'no other write').toBe(0);
  });

  it('PLT58_AC3_GivenConditionsFalse_WhenRunTest_ThenTheOutcomeAndTheReasonAreShownInWords', async () => {
    const o = await open('/admin/automation/rules/r1/test');
    await pickRecord(o, form('aut-test'));
    submitOf(form('aut-test'), /^(Run test|Run dry run|Test)$/i).click();
    await settle(o.h);
    const post = await request(o.http, TEST_URL('r1'), 'POST', o.h);
    post.flush({ runId: 'run-d2', outcome: 'dry_run', wouldFire: false, reasonCode: 'conditions_false',
      conditions: [{ label: 'Priority is Emergency', matched: false }], actions: [] });
    await step(o);
    const t = text(o.el);
    expect(t).toMatch(/Dry run: nothing was changed/i);
    expect(t, 'would not run').toMatch(/would not (run|fire)|would be skipped|Skipped|Not matched/i);
    expect(t, 'the reason in words').toMatch(/condition/i);
    expect(t, 'no raw reason code').not.toContain('conditions_false');
  });

  it('PLT58_TEST_GivenTheTestForm_WhenOpened_ThenAPastEventOrARecordCanBeChosen', async () => {
    const { el } = await open('/admin/automation/rules/r1/test');
    const f = form('aut-test');
    expect(text(el), 'the rule under test').toContain('Emergency work order alert');
    const choices = `${text(f)} ${[...f.querySelectorAll('option')].map((x) => text(x)).join(' ')}`;
    expect(choices, 'a past event choice').toMatch(/past event/i);
    expect(choices, 'a record choice').toMatch(/record/i);
  });
});

// ================================================================================================ scr-aut-run-log

describe('scr-aut-run-log (PLT-57)', () => {
  it('PLT57_AC1_GivenRuns_WhenOpened_ThenRowsShowRuleVersionRecordOutcomeWordsReasonsInWordsAndTheZone', async () => {
    const { el } = await open('/admin/automation/runs');
    expect(text(el.querySelector('h1'))).toMatch(/run log/i);
    const r1 = rowOf(el, 'WO-000452');
    expect(r1, 'the executed row').toBeTruthy();
    expect(text(r1)).toMatch(/Emergency work order alert|R-0001/);
    expect(text(r1), 'the version').toMatch(/\bv?1\b|Version 1/);
    expect(text(r1)).toMatch(/Executed/);
    expect(text(r1), 'time in the site zone').toMatch(ZONE);
    expect(text(rowOf(el, 'WO-000460'))).toMatch(/Throttled/);
    expect(text(rowOf(el, 'WO-000454'))).toMatch(/Loop[- ]blocked/i);
    const paused = text(rowOf(el, 'WO-000470'));
    expect(paused).toMatch(/Skipped/);
    expect(paused, 'engine_paused in words').toMatch(/paused/i);
    const reg = text(rowOf(el, 'WO-000471'));
    expect(reg, 'denied_regulated in words').toMatch(/regulated/i);
    expect(text(rowOf(el, 'WO-000472')), 'conditions_false in words').toMatch(/condition/i);
    expect(text(rowOf(el, 'WO-000473'))).toMatch(/Failed/);
    expect(text(rowOf(el, 'WO-000474'))).toMatch(/Dry[- ]run/i);
    expect(text(el), 'no raw reason codes').not.toMatch(/engine_paused|denied_regulated|conditions_false|loop_blocked|dry_run/);
  });

  it('PLT57_FILTER_GivenTheFilters_WhenApplied_ThenTheQueryCarriesRuleOutcomeFromToAndSite', async () => {
    const o = await open('/admin/automation/runs');
    const scope = maybeForm('aut-run-filter') ?? o.el;
    chooseValue(scope, /rule/i, 'r1', /Emergency work order alert/);
    chooseValue(scope, /outcome|state/i, 'throttled', /^Throttled$/);
    fill(scope, /(^|: )From\b/i, '2026-11-01');
    fill(scope, /(^|: )To\b/, '2026-11-05');
    chooseValue(scope, /(^|: )Site\b/i, 's1', /Northgate Plant/);
    await settle(o.h);
    buttons(o.el, /^Apply( filters)?$/i)[0]?.click();
    await settle(o.h);
    const req = await request(o.http, RUNS_URL, 'GET', o.h);
    expect(param(req, 'ruleId')).toBe('r1');
    expect(param(req, 'outcome')).toBe('throttled');
    expect(param(req, 'from')).toMatch(/^2026-11-01/);
    expect(param(req, 'to')).toMatch(/^2026-11-05/);
    expect(param(req, 'siteId')).toBe('s1');
    req.flush({ items: [RUNS.items[1]], total: 1 });
  });

  it('PLT57_DETAIL_GivenARun_WhenOpened_ThenItsActionsAreShown', async () => {
    const o = await open('/admin/automation/runs');
    const r = rowOf(o.el, 'WO-000452')!;
    const c = controls(r, /^(Open|Open run|Details|View)( run)?$/i)[0] ?? (r.querySelector('a, button') as HTMLElement);
    expect(c, 'a control to open the run').toBeTruthy();
    c.click();
    await settle(o.h);
    await step(o);
    expect(seen.some((x) => path(x.request) === RUN_URL('run1')), 'GET /automation/runs/run1').toBe(true);
    const all = visible(o.el);
    expect(all).toContain('Notify team Crew B (mechanical)');
    expect(all).toContain('Assign to team Crew B (mechanical)');
  });

  it('PLT57_CSV_GivenTheLog_WhenDownloadCsv_ThenTheServerExportIsAskedWithTheFilters', async () => {
    const u = URL as unknown as { createObjectURL?: (b: Blob) => string; revokeObjectURL?: (s: string) => void };
    if (!u.createObjectURL) u.createObjectURL = () => 'blob:x';
    if (!u.revokeObjectURL) u.revokeObjectURL = () => undefined;
    const o = await open('/admin/automation/runs');
    const scope = maybeForm('aut-run-filter') ?? o.el;
    chooseValue(scope, /outcome|state/i, 'failed', /^Failed$/);
    await settle(o.h);
    buttons(o.el, /^Apply( filters)?$/i)[0]?.click();
    await step(o);
    const ex = controls(o.el, /^(Download CSV|Export CSV)$/i)[0];
    expect(ex, 'Download CSV').toBeTruthy();
    expect(isOff(ex)).toBe(false);
    const href = ex.getAttribute('href') ?? '';
    if (href.includes('/automation/runs/export.csv')) {
      expect(href).toMatch(/outcome=failed/);
      return;
    }
    ex.click();
    await settle(o.h);
    const req = await request(o.http, CSV_URL, 'GET', o.h);
    expect(param(req, 'outcome'), 'the filter goes with the export').toBe('failed');
    req.flush(new Blob(['Rule,Record,Outcome\n'], { type: 'text/csv' }));
  });

  it('PLT57_AC4_GivenTheLog_WhenOpened_ThenThereIsNoDeleteControl', async () => {
    const { el } = await open('/admin/automation/runs');
    expect(rowOf(el, 'WO-000452'), 'rows rendered').toBeTruthy();
    expect(controls(el, /delete|remove|purge|clear log/i).length, 'no delete control').toBe(0);
  });
});
