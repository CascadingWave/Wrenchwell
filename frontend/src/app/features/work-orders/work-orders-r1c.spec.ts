import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { WorkOrderBulkPage } from './wo-bulk';
import { WorkOrderCloseoutPage } from './wo-closeout';

/**
 * Run 4 R1c frontend (QA, red first). Contract: brief qa_r1c - the existing bulk page (wo-bulk.ts, scr-wom-bulk) gains the action
 * "Change due date" (form data-ww-form="wom-bulk-due": date, reason; Apply disabled with a reason until both are valid; result
 * "n changed, m not changed" with each refused order's reason), and the closeout view shows the verification mode with the words
 * "set at start" once work started (CO-2-AC3). API: POST /work-orders/bulk { operation: 'change_due_date', ids, params: { dueDate,
 * reason }, clientId } -> BulkResponse { bulkOperationId, operation, results: [{ id, outcome, code, reason, number }] }.
 * ACs: CO-5-AC2 (per-order results, 10 changed and 2 not changed), CO-5-AC3 (empty or impossible date, or no reason: Apply stays
 * disabled with a reason, nothing sent), CO-2-AC3.
 * QA assumptions (one line each):
 * - the action is chosen in the existing Action select (#b-act); its option text is "Change due date" (value change_due_date).
 * - the due date is an <input type="date"> and the reason a textarea or text input inside the wom-bulk-due form (selected by type,
 *   not id); jsdom empties an impossible date such as 2026-04-31, the same as the browser.
 * - "disabled with a reason" = disabled and aria-describedby names an element with text (UX1 rule 9.4).
 * - CO-2 (Developer ruling R1c-6): work started = status in_progress, on_hold or completed; the line contains "set at start" (any case).
 */

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Pat Planner', email: 'planner@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const path = (r: { url: string }) => r.url.split('?')[0];

async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 60; i++) {
    const found = http.match((r) => path(r) === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function pump(http: HttpTestingController, table: Record<string, unknown>, rounds = 8): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) r.flush(table[path(r.request)] as object);
    await new Promise((r) => setTimeout(r, 0));
  }
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
const buttons = (root: ParentNode, name: RegExp) => [...root.querySelectorAll('button')].filter((b) => name.test(text(b))) as HTMLButtonElement[];

function set(c: HTMLInputElement | HTMLTextAreaElement | HTMLSelectElement, value: string): void {
  c.value = value;
  c.dispatchEvent(new Event('input', { bubbles: true }));
  c.dispatchEvent(new Event('change', { bubbles: true }));
}

function disabledWithReason(root: ParentNode, b: HTMLButtonElement | undefined | null, what: string): void {
  expect(b, `${what} is shown`).toBeTruthy();
  expect(b!.disabled, `${what} is disabled`).toBe(true);
  const ids = (b!.getAttribute('aria-describedby') ?? '').split(/\s+/).filter(Boolean);
  const why = ids.map((id) => text(root.querySelector(`[id="${id}"]`) ?? b!.ownerDocument.getElementById(id))).join(' ');
  expect(why.length, `${what} names its reason`).toBeGreaterThan(0);
}

// ================================================================================================ bulk Change due date (CO-5)

const SELECTION = [
  { id: 'w1', number: 'WO-2026-000501', title: 'Pump seal', status: 'approved', statusLabel: 'Approved' },
  { id: 'w2', number: 'WO-2026-000502', title: 'Belt guard', status: 'in_progress', statusLabel: 'In progress' },
  { id: 'w3', number: 'WO-2026-000503', title: 'Old leak', status: 'closed', statusLabel: 'Closed' },
];
const LOOKUPS = { types: [], priorities: [], locations: [], holdReasons: [], cancelReasons: [] };

function bulkBed(): HttpTestingController {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      { path: 'work-orders', children: [] },
      { path: 'work-orders/bulk', component: WorkOrderBulkPage },
      { path: 'work-orders/:id/closeout', component: WorkOrderCloseoutPage },
    ])],
  });
  return TestBed.inject(HttpTestingController);
}

/** Opens the bulk page with the ticked orders in the router state (never the URL), as the list does. */
async function openBulk(http: HttpTestingController): Promise<{ el: HTMLElement; h: RouterTestingHarness; due: () => HTMLFormElement }> {
  const h = await RouterTestingHarness.create();
  history.replaceState({ ...(history.state ?? {}), wwBulk: SELECTION }, '');
  const nav = TestBed.inject(Router).navigateByUrl('/work-orders/bulk', { state: { wwBulk: SELECTION } });
  await pump(http, { '/api/v1/work-orders/lookups': LOOKUPS, '/api/v1/users': { items: [] }, '/api/v1/teams': { items: [] } });
  await nav;
  await settle(h);
  const el = h.routeNativeElement as HTMLElement;
  const act = el.querySelector('#b-act') as HTMLSelectElement;
  expect(act, 'the Action select').toBeTruthy();
  const opt = [...act.options].find((o) => text(o) === 'Change due date');
  expect(opt, 'the action Change due date is offered').toBeTruthy();
  set(act, opt!.value);
  await settle(h);
  const due = () => {
    const f = (el.querySelector('form[data-ww-form="wom-bulk-due"]') ?? document.querySelector('form[data-ww-form="wom-bulk-due"]')) as HTMLFormElement | null;
    if (!f) throw new Error('no form wom-bulk-due');
    return f;
  };
  return { el, h, due };
}

const dateInput = (f: HTMLFormElement) => f.querySelector('input[type="date"]') as HTMLInputElement;
const reasonInput = (f: HTMLFormElement) => (f.querySelector('textarea') ?? f.querySelector('input[type="text"]')) as HTMLTextAreaElement;
const applyButton = (f: HTMLFormElement) => buttons(f, /^Apply/)[0];

describe('scr-wom-bulk Change due date (CO-5)', () => {
  it('CO5_GivenTheAction_WhenListed_ThenChangeDueDateIsOfferedWithItsOperationCode', async () => {
    const http = bulkBed();
    signInAs(['work_orders.view', 'work_orders.edit']);
    const { el } = await openBulk(http);
    const opt = [...(el.querySelector('#b-act') as HTMLSelectElement).options].find((o) => text(o) === 'Change due date')!;
    expect(opt.value).toBe('change_due_date');
  });

  it('CO5_AC3_GivenNoDateOrNoReason_WhenFilling_ThenApplyStaysDisabledWithAReasonUntilBothAreValid', async () => {
    const http = bulkBed();
    signInAs(['work_orders.view', 'work_orders.edit']);
    const { h, due } = await openBulk(http);
    expect(dateInput(due()), 'a date field').toBeTruthy();
    expect(reasonInput(due()), 'a reason field').toBeTruthy();
    disabledWithReason(due(), applyButton(due()), 'Apply with nothing entered');

    set(dateInput(due()), '2026-11-30');
    await settle(h);
    disabledWithReason(due(), applyButton(due()), 'Apply without a reason');

    set(reasonInput(due()), '   ');
    await settle(h);
    disabledWithReason(due(), applyButton(due()), 'Apply with a whitespace reason');

    set(dateInput(due()), '2026-04-31'); // impossible: the field reads empty
    set(reasonInput(due()), 'Shutdown moved the work');
    await settle(h);
    disabledWithReason(due(), applyButton(due()), 'Apply with an impossible date');

    set(dateInput(due()), '2026-11-30');
    await settle(h);
    expect(applyButton(due()).disabled).toBe(false);
    http.expectNone((r) => r.method === 'POST');
  });

  it('CO5_AC2_GivenDateAndReason_WhenApply_ThenOnePostChangeDueDateAndTheResultSaysChangedAndNotChangedWithEachReason', async () => {
    const http = bulkBed();
    signInAs(['work_orders.view', 'work_orders.edit']);
    const { el, h, due } = await openBulk(http);
    set(dateInput(due()), '2026-11-30');
    set(reasonInput(due()), '  Shutdown moved the work  ');
    await settle(h);
    applyButton(due()).click();
    await settle(h);
    const post = await request(http, '/api/v1/work-orders/bulk', 'POST');
    const body = post.request.body as { operation: string; ids: string[]; params: { dueDate: string; reason: string }; clientId: string };
    expect(body.operation).toBe('change_due_date');
    expect(body.ids).toEqual(['w1', 'w2', 'w3']);
    expect(body.params.dueDate).toBe('2026-11-30');
    expect(body.params.reason.trim()).toBe('Shutdown moved the work');
    expect(typeof body.clientId).toBe('string');
    post.flush({
      bulkOperationId: 'b1', operation: 'change_due_date', results: [
        { id: 'w1', outcome: 'applied', code: null, reason: null, number: 'WO-2026-000501' },
        { id: 'w2', outcome: 'applied', code: null, reason: null, number: 'WO-2026-000502' },
        { id: 'w3', outcome: 'refused', code: 'wo_invalid_transition', reason: 'Closed work orders cannot be changed', number: 'WO-2026-000503' },
      ],
    });
    await settle(h);
    expect(text(el)).toMatch(/2 changed, 1 not changed/);
    const refused = [...el.querySelectorAll('tr, li')].find((r) => text(r).includes('WO-2026-000503'));
    expect(refused, 'the refused order is listed').toBeTruthy();
    expect(text(refused)).toContain('Closed work orders cannot be changed');
  });

  it('CO5_AC3_GivenTheServerRefusesTheInput_WhenApplied_ThenTheMessageShowsAndNothingIsReportedChanged', async () => {
    const http = bulkBed();
    signInAs(['work_orders.view', 'work_orders.edit']);
    const { el, h, due } = await openBulk(http);
    set(dateInput(due()), '2026-11-30');
    set(reasonInput(due()), 'Shutdown moved the work');
    await settle(h);
    applyButton(due()).click();
    await settle(h);
    (await request(http, '/api/v1/work-orders/bulk', 'POST')).flush(
      { type: 'about:blank', title: 'One or more validation errors occurred.', status: 422, errors: { dueDate: ['Enter a real date (yyyy-MM-dd).'] } },
      { status: 422, statusText: 'Unprocessable Entity' },
    );
    await settle(h);
    expect(text(el)).toContain('Enter a real date (yyyy-MM-dd).');
    expect(text(el)).not.toMatch(/\d+ changed/);
  });
});

// ================================================================================================ CO-2-AC3 "set at start"

const ORDER = {
  id: 'w9', number: 'WO-2026-000900', title: 'Quarterly boiler PM', description: null, status: 'in_progress', statusLabel: 'In progress', priorStatus: 'approved',
  typeId: 'ty1', typeLabel: 'Preventive', closeoutLevel: 'safety_critical', priorityId: 'p1', priorityLabel: 'Routine', siteId: 's1', siteName: 'Northgate Plant',
  siteTimeZone: 'America/Chicago', locationId: 'l1', locationName: 'Boiler room', locationPath: 'Northgate Plant / Boiler room',
  assets: [{ lineId: 'al1', assetId: 'a1', name: 'Boiler 1', tag: 'B-1', shortCode: 'B1', safetyCritical: false }],
  safetyFlag: true, safetyFlagOverridden: false, safetyFlagOverrideReason: null, plannedWork: true, source: 'pm', requestId: null, pmScheduleId: 'pm1', generated: true,
  imported: false, kpiExcluded: false, dueDate: '2026-11-20', scheduledStart: null, scheduledEnd: null, estimatedHours: null, contactUserId: null, contactUserName: null,
  requesterUserId: null, qrCode: 'q9', createdAt: '2026-11-01T14:00:00Z', createdBy: 'u-me', createdByName: 'Pat Planner', rowVersion: 6, allowedTransitions: ['complete'],
  clock: null, customFields: [], assignees: [], approval: null, safety: null,
};
const CLOSEOUT = {
  workOrderId: 'w9', status: 'in_progress', current: null, rounds: [], level: 'safety_critical', failureRequired: false, failureLineIds: [], failureKinds: [],
  requiredFailureKinds: [], threeTapBlockers: [], mayComplete: true, mayVerifyRemote: false, mayReturn: false, mayClose: false, openEpisodes: [], rowVersion: 6,
  verificationMode: 'separate_verifier', verificationReason: null, missing: [], threeTap: false, mayVerify: false, verifiers: [], signatureRequired: true,
};

describe('closeout verification mode (CO-2-AC3)', () => {
  // Developer ruling R1c-6: "work started" = status in_progress, on_hold or completed (the server rule)
  for (const status of ['in_progress', 'on_hold', 'completed']) it(`CO2_AC3_GivenAnOrderStartedInTheStricterMode_${status}_WhenTheCloseoutOpens_ThenTheModeShowsWithTheWordsSetAtStart`, async () => {
    const http = bulkBed();
    signInAs(['work_orders.view', 'work_orders.execute', 'work_orders.edit']);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/work-orders/w9/closeout');
    await pump(http, {
      '/api/v1/work-orders/w9': { ...ORDER, status }, '/api/v1/work-orders/w9/closeout': { ...CLOSEOUT, status }, '/api/v1/signature-policy': { fields: 'confirm' },
      '/api/v1/work-orders/w9/steps': { steps: [], progress: { done: 0, total: 0 } }, '/api/v1/work-orders/w9/time': { items: [] },
      '/api/v1/work-orders/w9/attachments': { items: [] }, '/api/v1/work-orders/failure-codes': { items: [] },
    });
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    const line = [...el.querySelectorAll('dd, p, li, span')].find((x) => /set at start/i.test(text(x)));
    expect(line, 'the verification mode carries "set at start"').toBeTruthy();
    expect(text(line!.closest('dl, section, div') ?? line)).toMatch(/verif/i);
  });
});
