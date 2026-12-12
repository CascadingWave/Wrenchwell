import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';
import { ClkWoPanel } from './clk-wo-panel';

/**
 * Run 9 R1 frontend (QA, red first): the clock screens of Module K R1. Existing components gain fields (ClkWoPanel: pause history, Pause and
 * Resume, the due instant with its zone, the earliest close, the source run link; ClkTemplateForm: unit Hours, warning and escalation hours, the
 * pause rule, the minimum wait and early close, the start event and its repeat policy; Try it shows the due instant in the site zone) and one new
 * screen (scr-clk-version-change-list at /clocks/version-changes, clocks.view; Approve and Reject). The new screen is reached through the app's
 * own lazy 'clocks' parent, so while it is missing the test lands on the blank page and fails on its own assertion.
 * API shapes: the Developer brief (camelCase): deadline view adds dueAt, dueLocal, remainingSeconds, earliestCloseAt, earlyCloseMode, subjectKind,
 * sourceRunId, pausedTotalDays, pauses[{ pausedAt, resumedAt, reason, daysShifted, pausedByName }]; POST /work-orders/{id}/clocks/{clockId}/pause
 * and /resume { reason } with X-Client-Operation-Id; GET /clocks/version-changes -> [{ id, clockId, clockLabel, fromVersion, toVersion, dueBefore,
 * dueAfter, shortens, state, proposedByName, proposedByYou }]; POST /clocks/version-changes/{id}/approve { note, acceptShortening } and /reject { note }.
 * QA assumptions (one line each):
 * - a clock is found by its template name; its verb buttons are inside the smallest element holding that name (row, card or section).
 * - the pause dialog is form[data-ww-form="clk-pause"] with a Reason field and a Pause submit.
 * - the pause history is a table or list whose caption, heading or aria-label is "Pause history".
 * - the source run link points at /admin/calculations/runs/<runId>.
 * - the template form keeps form keys clk-template-form and clk-template-try (Run 4); Try it of an hours rule shows a "Start time" field.
 */

const ME = 'u-me';

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: ME, name: 'Avery Admin', email: 'admin@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions,
    sites: [{ id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' }],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = () => new Promise((r) => setTimeout(r, 0));

async function request(http: HttpTestingController, url: string, method = 'GET', h?: { detectChanges(): void }): Promise<TestRequest> {
  for (let i = 0; i < 80; i++) {
    const found = http.match((r) => path(r) === url && r.method === method);
    if (found.length) return found[found.length - 1];
    await tick();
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
const buttons = (root: ParentNode, name: RegExp) => [...root.querySelectorAll('button')].filter((b) => name.test(b.getAttribute('aria-label') || text(b))) as HTMLButtonElement[];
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

function choose(root: ParentNode, label: RegExp, option: RegExp): void {
  const s = field(root, label) as HTMLSelectElement | null;
  if (!s || s.tagName !== 'SELECT') throw new Error(`no select labelled ${label}`);
  const o = [...s.options].find((x) => option.test(x.value) || option.test(text(x)));
  if (!o) throw new Error(`no option ${option} in ${label}`);
  s.value = o.value;
  s.dispatchEvent(new Event('change', { bubbles: true }));
}

function form(root: ParentNode, key: string): HTMLFormElement {
  const f = root.querySelector(`form[data-ww-form="${key}"]`) ?? document.querySelector(`form[data-ww-form="${key}"]`);
  if (!f) throw new Error(`no form ${key}`);
  return f as HTMLFormElement;
}

/** The smallest row / card / section holding the needle. */
const lineOf = (root: ParentNode, needle: string) =>
  ([...root.querySelectorAll('tr, li, article, .ww-card, section')].filter((r) => text(r).includes(needle)).sort((a, b) => text(a).length - text(b).length)[0] as HTMLElement | undefined);

const visible = (el: Element) => `${text(el)} ${text(document.querySelector('[role="dialog"], dialog, .cdk-overlay-container'))}`;

// ------------------------------------------------------------------------------------------------ fixtures (synthetic)

const CLOCK = (o: Record<string, unknown> = {}) => ({
  id: 'c1', templateId: 't1', templateCode: 'fire_watch_10h', templateName: 'Fire watch 10 h', version: 1, startEventRef: 'manual:1', startedAt: '2027-06-01T14:00:00Z',
  startLocalDate: '2027-06-01', siteTzId: 'America/Chicago', dueLocalDate: '2027-06-01', capLocalDate: null, completeBefore: null, status: 'running', regulated: false,
  linkIndex: 0, chainParentClockId: null, explanation: ['Started 2027-06-01 09:00 CDT, plus 10 hours of real time, due 2027-06-01 19:00 CDT'], satisfiedAt: null, late: false,
  closedReasonText: null, daysRemaining: 0, rowVersion: 1, extensions: [], corrections: [], kind: 'duration', length: 10, unit: 'hours',
  dueAt: '2027-06-02T00:00:00Z', dueLocal: '2027-06-01 19:00 CDT', remainingSeconds: 21600, earliestCloseAt: null, earlyCloseMode: null, subjectKind: 'work_order',
  subjectId: 'w1', siteId: 's1', sourceRunId: null, lateEntry: false, pausedTotalDays: 0, pauses: [], ...o,
});

const PAUSED = CLOCK({
  id: 'c2', templateName: 'Repair window 30 d', unit: 'days', length: 30, dueAt: null, dueLocal: null, dueLocalDate: '2027-03-31', status: 'paused', daysRemaining: 20,
  pauses: [{ pausedAt: '2027-03-11T16:00:00Z', resumedAt: null, reason: 'Appliance mothballed', daysShifted: null, pausedByName: 'Avery Admin' }],
});
const RESUMED = CLOCK({
  id: 'c3', templateName: 'Leak repair 30 d', unit: 'days', length: 30, dueAt: null, dueLocal: null, dueLocalDate: '2027-04-10', status: 'running', daysRemaining: 20, pausedTotalDays: 10,
  explanation: ['Paused 10 days (2027-03-11 to 2027-03-21); due moved from 2027-03-31 to 2027-04-10'],
  pauses: [{ pausedAt: '2027-03-11T16:00:00Z', resumedAt: '2027-03-21T16:00:00Z', reason: 'Appliance mothballed', daysShifted: 10, pausedByName: 'Avery Admin' }],
});
const WAIT = CLOCK({ id: 'c4', templateName: 'Fire watch hot work', earliestCloseAt: '2027-06-10T20:30:00Z', earlyCloseMode: 'block', dueAt: '2027-06-11T19:30:00Z', dueLocal: '2027-06-11 14:30 CDT' });
const FROM_RUN = CLOCK({ id: 'c5', templateName: 'Leak repair from rate', subjectKind: 'work_order', sourceRunId: 'r1', unit: 'days', dueAt: null, dueLocal: null, dueLocalDate: '2027-04-14' });

const PANEL = { response: null, deadlines: [CLOCK(), PAUSED, RESUMED, WAIT, FROM_RUN] };

function panelBed(): HttpTestingController {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
  return TestBed.inject(HttpTestingController);
}

async function mountPanel(http: HttpTestingController, body: unknown = PANEL) {
  const fixture = TestBed.createComponent(ClkWoPanel);
  fixture.componentRef.setInput('workOrderId', 'w1');
  fixture.detectChanges();
  (await request(http, '/api/v1/work-orders/w1/clocks')).flush(body as object);
  await settle(fixture);
  return { el: fixture.nativeElement as HTMLElement, f: fixture };
}

afterEach(() => vi.restoreAllMocks());

// ================================================================================================ clock card on the work order (ClkWoPanel)

describe('clock card R9 (ClkWoPanel: PEN-02, PEN-03, PEN-04, PEN-07)', () => {
  it('CLK_R9_PEN02_GivenHourClock_WhenShown_ThenDueInstantWithZoneAbbreviation', async () => {
    const http = panelBed();
    signInAs(['work_orders.view']);
    const { el } = await mountPanel(http);
    const row = lineOf(el, 'Fire watch 10 h')!;
    expect(row, 'the hour clock').toBeTruthy();
    expect(text(row)).toContain('2027-06-01 19:00 CDT');
  });

  it('CLK_R9_PEN04_AC1_GivenResumedClock_WhenShown_ThenPauseHistoryWithReasonDaysAndExplanation', async () => {
    const http = panelBed();
    signInAs(['work_orders.view']);
    const { el } = await mountPanel(http);
    const all = text(el);
    expect(all).toMatch(/Pause history/);
    const hist = lineOf(el, 'Appliance mothballed');
    expect(hist, 'a pause history row with the reason').toBeTruthy();
    expect(all).toContain('Paused 10 days (2027-03-11 to 2027-03-21); due moved from 2027-03-31 to 2027-04-10');
    expect(all).toMatch(/Avery Admin/); // who paused (SME: an unexplained shift is a finding)
  });

  it('CLK_R9_PEN04_GivenRunningClockAndApprove_WhenPauseWithReason_ThenPostsPauseWithOperationId', async () => {
    const http = panelBed();
    signInAs(['work_orders.view', 'work_orders.approve']);
    const { el, f } = await mountPanel(http, { response: null, deadlines: [CLOCK({ templateName: 'Pausable repair', unit: 'days', dueAt: null, dueLocal: null })] });
    const row = lineOf(el, 'Pausable repair')!;
    button(row, /^Pause$/)!.click();
    await settle(f);
    const pf = form(document, 'clk-pause');
    fill(pf, /^Reason/, 'Appliance mothballed');
    await settle(f);
    button(pf, /^Pause$/)!.click();
    await settle(f);
    const req = await request(http, '/api/v1/work-orders/w1/clocks/c1/pause', 'POST', f);
    expect((req.request.body as { reason: string }).reason).toBe('Appliance mothballed');
    expect(req.request.headers.get('X-Client-Operation-Id'), 'an operation id for idempotent retries').toBeTruthy();
  });

  it('CLK_R9_PEN04_GivenPausedClock_WhenShown_ThenResumeOfferedAndPauseNot', async () => {
    const http = panelBed();
    signInAs(['work_orders.view', 'work_orders.approve']);
    const { el, f } = await mountPanel(http);
    const row = lineOf(el, 'Repair window 30 d')!;
    expect(text(row)).toMatch(/Paused/);
    expect(button(row, /^Pause$/), 'no Pause on a paused clock').toBeUndefined();
    button(row, /^Resume$/)!.click();
    await settle(f);
    const pf = document.querySelector('form[data-ww-form="clk-pause"]');
    if (pf) button(pf, /^Resume$/)?.click();
    await settle(f);
    await request(http, '/api/v1/work-orders/w1/clocks/c2/resume', 'POST', f);
  });

  it('CLK_R9_PEN04_AC3_GivenServerRefusesPause_WhenShown_ThenMessageVisible', async () => {
    const http = panelBed();
    signInAs(['work_orders.view', 'work_orders.approve']);
    const { el, f } = await mountPanel(http, { response: null, deadlines: [CLOCK({ templateName: 'Regulated leak', regulated: true, unit: 'days', dueAt: null, dueLocal: null })] });
    button(lineOf(el, 'Regulated leak')!, /^Pause$/)!.click();
    await settle(f);
    fill(form(document, 'clk-pause'), /^Reason/, 'Appliance mothballed');
    button(form(document, 'clk-pause'), /^Pause$/)!.click();
    await settle(f);
    (await request(http, '/api/v1/work-orders/w1/clocks/c1/pause', 'POST', f)).flush(
      { type: 'about:blank', title: 'Conflict', status: 409, code: 'clk_pause_not_allowed', detail: "This clock's rule does not allow a pause" }, { status: 409, statusText: 'Conflict' });
    await settle(f);
    expect(visible(el)).toContain("This clock's rule does not allow a pause");
  });

  it('CLK_R9_PEN03_GivenMinimumWait_WhenShown_ThenEarliestCloseInSiteZone', async () => {
    const http = panelBed();
    signInAs(['work_orders.view', 'work_orders.close']);
    const { el } = await mountPanel(http);
    const row = lineOf(el, 'Fire watch hot work')!;
    expect(text(row)).toMatch(/Earliest close/i);
    expect(text(row)).toContain('2027-06-10 15:30 CDT');
  });

  it('CLK_R9_PEN07_AC1_GivenClockFromARun_WhenShown_ThenLinksToTheRunDetail', async () => {
    const http = panelBed();
    signInAs(['work_orders.view', 'calculations.view']);
    const { el } = await mountPanel(http);
    const link = [...lineOf(el, 'Leak repair from rate')!.querySelectorAll('a')].find((a) => /\/admin\/calculations\/runs\/r1$/.test(a.getAttribute('href') ?? ''));
    expect(link, 'a link to the source run').toBeTruthy();
  });
});

// ================================================================================================ routed screens (clock template form, version changes)

@Component({ template: '' })
class Blank {}

function parentOf(p: string, list: Routes = appRoutes): Route | undefined {
  for (const r of list) {
    if (r.path === p && r.loadChildren) return r;
    const inner = r.children ? parentOf(p, r.children) : undefined;
    if (inner) return inner;
  }
  return undefined;
}

function routedBed(): HttpTestingController {
  const parent = parentOf('clocks');
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      ...(parent ? [{ path: 'clocks', loadChildren: parent.loadChildren, canActivate: parent.canActivate } as Route] : []),
      { path: '**', component: Blank },
    ])],
  });
  return TestBed.inject(HttpTestingController);
}

const SITES = [{ id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' }];
const CHANGES = [
  { id: 'vc1', clockId: 'c1', clockLabel: 'Leak repair on WO-1042', fromVersion: 1, toVersion: 2, dueBefore: '2027-04-11', dueAfter: '2027-04-26', shortens: false, state: 'proposed', proposedByName: 'Bea Approver', proposedByYou: false },
  { id: 'vc2', clockId: 'c9', clockLabel: 'Leak repair on WO-1043', fromVersion: 2, toVersion: 3, dueBefore: '2027-04-26', dueAfter: '2027-04-01', shortens: true, state: 'proposed', proposedByName: 'Avery Admin', proposedByYou: true },
];
const COMMON = { '/api/v1/sites': SITES, '/api/v1/clocks/templates': { items: [] }, '/api/v1/clocks/version-changes': CHANGES, '/api/v1/time-zones': ['America/Chicago'] };

async function open(url: string, permissions: string[]) {
  const http = routedBed();
  signInAs(permissions);
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await pump(http, COMMON);
  await nav;
  await settle(h);
  await pump(http, COMMON, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

describe('scr-clk-template-form R9 (PEN-02, PEN-03, PEN-04, PEN-07)', () => {
  it('CLK_R9_FORM_GivenNewTemplate_WhenOpened_ThenHoursPauseMinimumWaitAndStartEventFields', async () => {
    const { el } = await open('/clocks/templates/new', ['clocks.view', 'clocks.administer']);
    const f = form(el, 'clk-template-form');
    const unit = field(f, /^Unit/) as HTMLSelectElement;
    expect([...unit.options].map((o) => text(o))).toContain('Hours');
    choose(f, /^Unit/, /^hours$|^Hours$/);
    for (const l of [/^Warning leads? \(hours\)/, /^Escalation \(hours\)/, /^Minimum wait/, /^Early close/, /^Start event/, /^Repeat/]) expect(field(f, l), `field ${l}`).toBeTruthy();
    expect(field(f, /Pause allowed|Allow a pause/), 'the pause rule').toBeTruthy();
  });

  it('CLK_R9_FORM_PEN02_GivenHoursRule_WhenTryIt_ThenPostsStartAtAndShowsTheInstantInTheSiteZone', async () => {
    const { el, h, http } = await open('/clocks/templates/new', ['clocks.view', 'clocks.administer']);
    const f = form(el, 'clk-template-form');
    fill(f, /^Code/, 'fire_watch_10h');
    fill(f, /^Name/, 'Fire watch 10 h');
    choose(f, /^Kind/, /^duration$|Duration/);
    choose(f, /^Unit/, /^hours$|^Hours$/);
    fill(f, /^Length/, '10');
    await settle(h);
    const t = form(el, 'clk-template-try');
    choose(t, /^Site/, /s1|Northgate/);
    fill(t, /^Start time/, '2027-11-06T23:00');
    await settle(h);
    button(t, /^(Calculate|Try it)$/)!.click();
    await settle(h);
    const tr = await request(http, '/api/v1/clocks/templates/try', 'POST', h);
    const body = tr.request.body as { startAt?: string; version: { unit: string; length: number } };
    expect(body.version.unit).toBe('hours');
    expect(body.startAt, 'the start instant is sent').toBeTruthy();
    tr.flush({ due: '2027-11-07', dueAt: '2027-11-07T14:00:00Z', dueLocal: '2027-11-07 08:00 CST', cap: null, capWon: false, completeBefore: null, siteTimeZone: 'America/Chicago',
      calendarAssumed: false, explanation: ['Started 2027-11-06 23:00 CDT, plus 10 hours of real time, due 2027-11-07 08:00 CST'], notice: 'Not saved. This does not create a clock.' });
    await settle(h);
    expect(text(el)).toContain('2027-11-07 08:00 CST');
  });

  it('CLK_R9_FORM_PEN02_AC4_GivenServerRefusesHoursOnFixedDate_WhenSaved_ThenMessageAtTheUnitField', async () => {
    const { el, h, http } = await open('/clocks/templates/new', ['clocks.view', 'clocks.administer']);
    const f = form(el, 'clk-template-form');
    fill(f, /^Code/, 'bad_hours');
    fill(f, /^Name/, 'Bad hours');
    choose(f, /^Unit/, /^hours$|^Hours$/);
    fill(f, /^Length/, '10');
    await settle(h);
    button(f, /^Save$/)!.click();
    await settle(h);
    (await request(http, '/api/v1/clocks/templates', 'POST', h)).flush(
      { type: 'about:blank', title: 'One or more validation errors occurred.', status: 422, errors: { 'version.unit': ['Hours are allowed only for duration templates'] } },
      { status: 422, statusText: 'Unprocessable Entity' });
    await settle(h);
    const unit = field(f, /^Unit/)!;
    expect(unit.getAttribute('aria-invalid')).toBe('true');
    expect(text(el)).toContain('Hours are allowed only for duration templates');
  });
});

describe('scr-clk-version-change-list (PEN-05)', () => {
  it('CLK_R9_VC_GivenProposals_WhenOpened_ThenColumnsAndShortensFlag', async () => {
    const { el } = await open('/clocks/version-changes', ['clocks.view', 'clocks.administer']);
    const heads = [...el.querySelectorAll('thead th')].map((t) => text(t));
    for (const h of ['Clock', 'From', 'To', 'Due before', 'Due after', 'Shortens', 'State']) expect(heads.some((x) => x.startsWith(h)), `column ${h}`).toBe(true);
    expect(text(lineOf(el, 'WO-1042'))).toContain('2027-04-26');
    expect(text(lineOf(el, 'WO-1043'))).toMatch(/Shortens|Yes/);
  });

  it('CLK_R9_VC_PEN05_AC4_GivenOwnProposal_WhenShown_ThenNoApproveForTheProposer', async () => {
    const { el } = await open('/clocks/version-changes', ['clocks.view', 'clocks.administer']);
    const own = lineOf(el, 'WO-1043')!;
    const approve = button(own, /^Approve$/);
    expect(!approve || approve.disabled, 'the proposer cannot approve').toBe(true);
  });

  it('CLK_R9_VC_PEN05_AC3_GivenAnotherProposal_WhenApproved_ThenPostsApproveWithANote', async () => {
    const { el, h, http } = await open('/clocks/version-changes', ['clocks.view', 'clocks.administer']);
    button(lineOf(el, 'WO-1042')!, /^Approve$/)!.click();
    await settle(h);
    const d = document.querySelector('[role="dialog"], dialog') ?? el;
    const note = field(d, /^Note/);
    if (note) fill(d, /^Note/, 'Checked against the pack bulletin');
    await settle(h);
    button(d, /^Approve( change)?$/)?.click();
    await settle(h);
    const req = await request(http, '/api/v1/clocks/version-changes/vc1/approve', 'POST', h);
    expect((req.request.body as { note: string }).note).toBe('Checked against the pack bulletin');
  });

  it('CLK_R9_VC_GivenClocksViewOnly_WhenOpened_ThenNoApproveOrReject', async () => {
    const { el } = await open('/clocks/version-changes', ['clocks.view']);
    expect(text(el)).toContain('WO-1042');
    for (const b of [...buttons(el, /^Approve$/), ...buttons(el, /^Reject$/)]) expect(b.disabled).toBe(true);
  });
});
