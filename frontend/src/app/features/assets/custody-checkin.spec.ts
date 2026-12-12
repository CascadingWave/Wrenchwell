import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { AppDialog, LeaveChoice } from '../../shell/app-dialog';
import { DirtyTracker } from '../../shell/dirty';
import { CustodyCheckInPage } from './custody-checkin';

/**
 * Run 2 Round E, scr-ast-custody-checkin (SCR-AST-021; AST-30 / INV-29). Mockup design/ui-spec/scr-ast-custody-checkin.html, form
 * data-ww-form="ast-custody-checkin". Route /assets/custody/:id/check-in. Contract: GET /api/v1/custody/{id} (record view), POST
 * /api/v1/custody/{id}/check-in { conditionIn, conditionInNote?, setOutOfService?, returnReason?, rowVersion }.
 * Acceptance (spec 8): a record summary and Condition now (required); "Also take this item out of service" offered when the
 * condition is Damaged, disabled with the reason without assets.edit; Reason required on the administrator path (custody.administer,
 * neither holder nor checker nor custody.edit); an already returned record says who and when; Cancel clears the unsaved key.
 * Mockup and spec differ on the out-of-service control (mockup: "Report damage" checkbox + "Take the asset out of service" select;
 * spec/brief: "Also take this item out of service"): the helpers accept either (label /take (this item|the asset) out of service/i).
 * Red until custody-checkin.ts exports CustodyCheckInPage (red by compile).
 */

@Component({ template: '<p>landed</p>' })
class Landed {}

// ---------------------------------------------------------------------------------------------- helpers (shared text)
const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };

/** Baseline Technician plus the custody grants of spec 4.7 (view, create for self). */
const TECHNICIAN = ['locations.view', 'assets.view', 'assets.create', 'documents.view', 'meters.view', 'meters.create', 'labels.view', 'transfers.view', 'sites.view',
  'custody.view', 'custody.create'];
/** Baseline Supervisor with custody (spec 4.7: view, create, edit, administer) and assets.edit. */
const SUPERVISOR = ['locations.view', 'assets.view', 'assets.edit', 'transfers.view', 'sites.view', 'custody.view', 'custody.create', 'custody.edit', 'custody.administer'];

function signInAs(permissions: string[], user = { id: 'u-me', name: 'Tess Technician', email: 'tess.technician@acme.test' }): void {
  TestBed.inject(Session).me.set({
    user, organization: ORG, permissions, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 100; i++) {
    const found = http.match((r) => r.url === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

/** Pending requests to a URL (any method) without waiting. */
function pending(http: HttpTestingController, url: string, method?: string): TestRequest[] {
  return http.match((r) => r.url === url && (!method || r.method === method));
}

async function settle(h: { detectChanges(): void }, rounds = 6): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

/** The control a visible label names (label[for] or a control inside the label), matched on the label's text. */
function field<T extends HTMLElement = HTMLInputElement>(root: HTMLElement, label: RegExp): T | null {
  for (const l of Array.from(root.querySelectorAll('label'))) {
    if (!label.test((l.textContent ?? '').replace(/\s+/g, ' ').trim())) continue;
    const id = l.getAttribute('for');
    const control = id ? root.querySelector(`[id="${id}"]`) : l.querySelector('input, select, textarea');
    if (control) return control as T;
  }
  return null;
}

/** The visible value of a control: an input's value or a select's chosen option text. */
function shown(control: HTMLElement | null): string {
  if (!control) return '';
  if (control instanceof HTMLSelectElement) return (control.selectedOptions[0]?.textContent ?? '').trim();
  return ((control as HTMLInputElement).value ?? '').trim();
}

function typeInto(control: HTMLElement | null, value: string): void {
  if (!control) throw new Error('no control to type into');
  (control as HTMLInputElement).value = value;
  control.dispatchEvent(new Event('input', { bubbles: true }));
  control.dispatchEvent(new Event('change', { bubbles: true }));
}

/** Chooses the option whose text matches (a select), dispatching change. */
function chooseOption(control: HTMLElement | null, text: RegExp): void {
  if (!(control instanceof HTMLSelectElement)) throw new Error('not a select');
  const option = Array.from(control.options).find((o) => text.test((o.textContent ?? '').trim()));
  if (!option) throw new Error(`no option ${text} in ${Array.from(control.options).map((o) => o.textContent).join(' | ')}`);
  control.value = option.value;
  control.dispatchEvent(new Event('change', { bubbles: true }));
}

function button(root: HTMLElement, name: RegExp): HTMLButtonElement | null {
  return (Array.from(root.querySelectorAll('button')).find((b) => name.test((b.textContent ?? '').replace(/\s+/g, ' ').trim())) as HTMLButtonElement | undefined) ?? null;
}

function link(root: HTMLElement, name: RegExp): HTMLAnchorElement | null {
  return (Array.from(root.querySelectorAll('a')).find((a) => name.test((a.textContent ?? '').replace(/\s+/g, ' ').trim())) as HTMLAnchorElement | undefined) ?? null;
}

function text(root: HTMLElement | null): string {
  return (root?.textContent ?? '').replace(/\s+/g, ' ');
}

/** The asset detail's / check-in form's "take out of service" control: a checkbox (spec "Also take this item out of service") or the mockup's select. */
function outOfServiceControl(root: HTMLElement): HTMLInputElement | HTMLSelectElement | null {
  return field<HTMLInputElement | HTMLSelectElement>(root, /take (this item|the asset) out of service/i);
}

/** Turns the out-of-service option on, whichever control the screen uses. */
function turnOnOutOfService(control: HTMLInputElement | HTMLSelectElement): void {
  if (control instanceof HTMLSelectElement) chooseOption(control, /^Yes/);
  else if (!control.checked) control.click();
}

/** A record view (contract of GET /custody/{id}); open, held by Tess, checked out by Sam. */
function record(over: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    id: 'r1', assetId: 'a1', assetShortCode: 'AST-000231', assetTag: 'AST-000231', assetName: 'Torque wrench 3/4 in', className: 'Hand tools', siteId: 's1', siteName: 'North Plant',
    siteTimeZone: 'America/Chicago', holderUserId: 'u-me', holderName: 'Tess Technician', checkedOutBy: 'u-sam', checkedOutByName: 'Sam Supervisor',
    checkedOutAt: '2026-10-30T14:00:00Z', dueBackAt: '2026-11-06T22:00:00Z', conditionOut: 'good', conditionOutNote: null, status: 'out', overdue: false, overdueFlaggedAt: null,
    daysOverdue: null, checkedInAt: null, checkedInBy: null, checkedInByName: null, conditionIn: null, conditionInNote: null, returnReason: null, outOfServiceSet: null,
    mine: true, canCheckIn: true, canChangeDue: true, rowVersion: 3, ...over,
  };
}

/** GET /custody/conditions (active values of custody_condition). */
const CONDITIONS = [
  { id: 'v-good', code: 'good', label: 'Good' }, { id: 'v-fair', code: 'fair', label: 'Fair' },
  { id: 'v-worn', code: 'worn', label: 'Worn' }, { id: 'v-damaged', code: 'damaged', label: 'Damaged' },
];

/** The tracker follows forms of the signed-in shells only (.ww-app main): mounts the harness root there. Returns the wrapper to remove. */
function mountInApp(host: HTMLElement): HTMLElement {
  const app = document.createElement('div');
  app.className = 'ww-app';
  const main = document.createElement('main');
  app.appendChild(main);
  document.body.appendChild(app);
  main.appendChild(host);
  return app;
}

/** Condition Damaged; ticks the mockup's "Report damage" when the screen needs it before it offers the out-of-service option. */
async function chooseDamaged(el: HTMLElement, h: { detectChanges(): void }): Promise<void> {
  chooseOption(field<HTMLSelectElement>(el, /^Condition now/), /^Damaged/);
  await settle(h);
  if (!outOfServiceControl(el)) {
    const report = field<HTMLInputElement>(el, /^Report damage/);
    if (report && !report.checked) report.click();
    await settle(h);
  }
}

describe('scr-ast-custody-checkin: check in with condition (AST-30, INV-29)', () => {
  let app: HTMLElement | undefined;
  let confirmLeave: ReturnType<typeof vi.fn>;

  afterEach(() => app?.remove());

  async function open(rec: Record<string, unknown>, permissions: string[], user?: { id: string; name: string; email: string }):
    Promise<{ el: HTMLElement; h: RouterTestingHarness; http: HttpTestingController }> {
    confirmLeave = vi.fn(async (): Promise<LeaveChoice> => 'keep');
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(),
        provideRouter([{ path: 'assets/custody/:id/check-in', component: CustodyCheckInPage }, { path: 'assets/custody', component: Landed }, { path: 'assets/:id', component: Landed }]),
        { provide: AppDialog, useValue: { confirmLeave } }],
    });
    const http = TestBed.inject(HttpTestingController);
    signInAs(permissions, user);
    const h = await RouterTestingHarness.create();
    app = mountInApp(h.fixture.nativeElement);
    const nav = h.navigateByUrl(`/assets/custody/${String(rec['id'])}/check-in`);
    (await request(http, `/api/v1/custody/${String(rec['id'])}`)).flush(rec);
    await nav;
    for (let i = 0; i < 10; i++) {
      await settle(h, 1);
      for (const c of pending(http, '/api/v1/custody/conditions')) c.flush(CONDITIONS);
    }
    return { el: h.routeNativeElement as HTMLElement, h, http };
  }

  it('Custody_CheckIn_GivenOpenRecord_WhenHolderChecksInGood_ThenSummaryShownAndCheckInPosted', async () => {
    const { el, h, http } = await open(record(), TECHNICIAN);
    const form = el.querySelector('form[data-ww-form="ast-custody-checkin"]') as HTMLFormElement;
    expect(form).not.toBeNull();
    expect(text(form)).toContain('AST-000231 Torque wrench 3/4 in');
    expect(text(form)).toContain('Tess Technician');
    expect(text(form)).toContain('2026-10-30'); // checked out (site date)
    expect(text(form)).toContain('2026-11-06'); // due back
    expect(field(form, /^Reason/)).toBeNull(); // the holder needs no reason
    chooseOption(field<HTMLSelectElement>(form, /^Condition now/), /^Good/);
    await settle(h);
    expect(outOfServiceControl(form)).toBeNull(); // offered only for Damaged
    button(form, /^Check in$/)!.click();
    await settle(h);
    const post = await request(http, '/api/v1/custody/r1/check-in', 'POST');
    const body = post.request.body as Record<string, unknown>;
    expect(body['conditionIn']).toBe('good');
    expect(body['rowVersion']).toBe(3);
    expect(body['setOutOfService'] ?? false).toBe(false);
  });

  it('Custody_CheckIn_GivenDamagedAndAssetsEdit_WhenOutOfServiceChosen_ThenPostedWithSetOutOfService', async () => {
    const { el, h, http } = await open(record({ holderUserId: 'u-me', holderName: 'Sam Supervisor' }), SUPERVISOR, { id: 'u-me', name: 'Sam Supervisor', email: 'sam@acme.test' });
    await chooseDamaged(el, h);
    const oos = outOfServiceControl(el);
    expect(oos).not.toBeNull();
    expect(oos!.disabled).toBe(false);
    turnOnOutOfService(oos!);
    typeInto(field<HTMLTextAreaElement>(el, /^Notes?/), 'Cracked housing');
    await settle(h);
    button(el, /^Check in$/)!.click();
    await settle(h);
    const body = (await request(http, '/api/v1/custody/r1/check-in', 'POST')).request.body as Record<string, unknown>;
    expect(body['conditionIn']).toBe('damaged');
    expect(body['setOutOfService']).toBe(true);
    expect(body['conditionInNote']).toBe('Cracked housing');
  });

  it('Custody_CheckIn_GivenDamagedWithoutAssetsEdit_WhenOffered_ThenOutOfServiceOptionDisabledWithReason', async () => {
    const { el, h } = await open(record(), TECHNICIAN); // TEC: no assets.edit
    await chooseDamaged(el, h);
    const oos = outOfServiceControl(el);
    expect(oos).not.toBeNull(); // shown, but disabled with the reason (spec 8)
    expect(oos!.disabled).toBe(true);
    const container = (oos!.closest('.ww-field, .ww-check') ?? oos!.parentElement) as HTMLElement;
    const described = oos!.getAttribute('aria-describedby');
    const reason = described ? text(el.querySelector(`[id="${described.split(' ')[0]}"]`) as HTMLElement) : text(container);
    expect(reason.length).toBeGreaterThan(10);
  });

  // Custody_CheckIn_GivenAdministratorPath_WhenOpened_ThenReasonRequiredBeforePosting removed: obsolete under the RF2 ruling (the client no longer blocks a blank reason; RF2_02 covers the server's 422).

  it('RF1_02_GivenThirdPartyWithOrgWideCustodyEdit_WhenOpened_ThenReasonFieldShownButNotForHolderOrChecker', async () => {
    // custody.edit in the session is an org-wide grant; the server checks it per site and decides whether a reason is required,
    // so a person who is neither the holder nor the checker is always offered the Reason field
    const third = { id: 'u-pat', name: 'Pat Planner', email: 'pat@acme.test' };
    const { el } = await open(record({ holderUserId: 'u-tess', checkedOutBy: 'u-sam' }), SUPERVISOR, third);
    expect(field(el, /^Reason/)).not.toBeNull();
    TestBed.resetTestingModule();
    app?.remove();

    const holder = { id: 'u-tess', name: 'Tess Technician', email: 'tess@acme.test' };
    const asHolder = await open(record({ holderUserId: 'u-tess', checkedOutBy: 'u-sam' }), SUPERVISOR, holder);
    expect(field(asHolder.el, /^Reason/)).toBeNull();
    TestBed.resetTestingModule();
    app?.remove();

    const checker = { id: 'u-sam', name: 'Sam Supervisor', email: 'sam@acme.test' };
    const asChecker = await open(record({ holderUserId: 'u-tess', checkedOutBy: 'u-sam' }), SUPERVISOR, checker);
    expect(field(asChecker.el, /^Reason/)).toBeNull();
  });

  it('RF2_01_GivenNonPartyEditor_WhenSubmittingBlankReason_ThenPostedWithNullReason', async () => {
    // RF2 (Orchestrator ruling): the client never blocks a blank reason; the server decides (custody_reason_required)
    const third = { id: 'u-pat', name: 'Pat Planner', email: 'pat@acme.test' };
    const { el, h, http } = await open(record({ holderUserId: 'u-tess', checkedOutBy: 'u-sam' }), SUPERVISOR, third);
    expect(field(el, /^Reason/)).not.toBeNull(); // control: the field is offered to a non-party
    chooseOption(field<HTMLSelectElement>(el, /^Condition now/), /^Good/);
    await settle(h);
    button(el, /^Check in$/)!.click();
    await settle(h);
    const posts = pending(http, '/api/v1/custody/r1/check-in', 'POST');
    expect(posts.length).toBe(1);
    expect(posts[0].request.body['returnReason'] ?? null).toBeNull();
    expect(el.querySelector('[aria-invalid="true"]')).toBeNull(); // no client-side error
  });

  it('RF2_02_GivenAdministerOnlyPerson_WhenServerAnswers422ReasonRequired_ThenErrorOnVisibleReasonField', async () => {
    const admin = { id: 'u-cody', name: 'Cody Custodian', email: 'cody@acme.test' };
    const { el, h, http } = await open(record({ holderUserId: 'u-tess', checkedOutBy: 'u-sam' }), ['assets.view', 'custody.view', 'custody.administer'], admin);
    chooseOption(field<HTMLSelectElement>(el, /^Condition now/), /^Good/);
    await settle(h);
    button(el, /^Check in$/)!.click();
    await settle(h);
    (await request(http, '/api/v1/custody/r1/check-in', 'POST')).flush(
      { title: 'Validation failed', status: 422, code: 'custody_reason_required', detail: 'Give a reason for checking in on behalf of someone else.' },
      { status: 422, statusText: 'Unprocessable Entity' });
    await settle(h);
    const reason = field<HTMLTextAreaElement>(el, /^Reason/);
    expect(reason).not.toBeNull(); // the field stays visible
    expect(reason!.getAttribute('aria-invalid')).toBe('true');
    const container = (reason!.closest('.ww-field') ?? reason!.parentElement) as HTMLElement;
    expect(text(container)).toContain('Give a reason for checking in on behalf of someone else.');
  });

  it('RF2_03_GivenPartyOrNonParty_WhenOpened_ThenNoRequiredMarkerOnReason', async () => {
    const holder = { id: 'u-tess', name: 'Tess Technician', email: 'tess@acme.test' };
    const asHolder = await open(record({ holderUserId: 'u-tess', checkedOutBy: 'u-sam' }), TECHNICIAN, holder);
    expect(field(asHolder.el, /^Reason/)).toBeNull();
    TestBed.resetTestingModule();
    app?.remove();

    const third = { id: 'u-pat', name: 'Pat Planner', email: 'pat@acme.test' };
    const { el } = await open(record({ holderUserId: 'u-tess', checkedOutBy: 'u-sam' }), SUPERVISOR, third);
    const reason = field(el, /^Reason/)!;
    expect(reason).not.toBeNull();
    const label = text(el.querySelector(`label[for="${reason.id}"]`) as HTMLElement);
    expect(label).toContain('(optional)');
    expect(label).not.toContain('(required)');
  });

  it('Custody_CheckIn_GivenReturnedRecord_WhenOpened_ThenNotCheckedOutWithWhoAndWhen', async () => {
    const { el } = await open(record({ status: 'returned', checkedInAt: '2026-11-01T13:10:00Z', checkedInBy: 'u-sam', checkedInByName: 'Sam Supervisor', conditionIn: 'good', rowVersion: 4 }), TECHNICIAN);
    expect(text(el)).toContain('This asset is not checked out');
    expect(text(el)).toContain('Sam Supervisor');
    expect(text(el)).toContain('2026-11-01');
    expect(button(el, /^Check in$/)).toBeNull();
  });

  it('Custody_CheckIn_GivenServerSaysAlreadyReturned_WhenSubmitted_ThenConflictStateShown', async () => {
    const { el, h, http } = await open(record(), TECHNICIAN);
    chooseOption(field<HTMLSelectElement>(el, /^Condition now/), /^Good/);
    button(el, /^Check in$/)!.click();
    await settle(h);
    (await request(http, '/api/v1/custody/r1/check-in', 'POST')).flush({ title: 'Conflict', status: 409, code: 'custody_not_open', detail: 'Checked in by Sam Supervisor.' },
      { status: 409, statusText: 'Conflict' });
    await settle(h);
    for (const r of pending(http, '/api/v1/custody/r1')) r.flush(record({ status: 'returned', checkedInAt: '2026-11-01T13:10:00Z', checkedInByName: 'Sam Supervisor', conditionIn: 'good' }));
    await settle(h);
    expect(text(el)).toMatch(/not checked out|already checked in/i);
  });

  it('Custody_CheckIn_GivenDirtyForm_WhenCancelPressed_ThenUnsavedKeyClearedWithoutLeavePrompt', async () => {
    const { el, h } = await open(record(), TECHNICIAN);
    const tracker = TestBed.inject(DirtyTracker);
    typeInto(field<HTMLTextAreaElement>(el, /^Notes?/), 'Returned with the case');
    await settle(h);
    expect(tracker.dirty()).toBe(true);
    const cancel = (button(el, /^Cancel$/) ?? link(el, /^Cancel$/))!;
    expect(cancel).not.toBeNull();
    cancel.click();
    await settle(h);
    expect(tracker.dirty()).toBe(false);
    expect(confirmLeave).not.toHaveBeenCalled();
  });
});
