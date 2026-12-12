import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Component } from '@angular/core';
import { Session } from '../../core/session';
import { WorkOrderCloseoutPage } from './wo-closeout';

/**
 * Run 4 R3b (QA, red first): the PM finding control on the existing closeout page (scr-wom-closeout, wo-closeout.ts; PMS-16; PM spec 7.9,
 * 10.1). Contract (brief qa_r3b): for an order with pmScheduleNumber, three choices Nothing found / Minor / Major (buttons or radios), no
 * default, required; a note for Minor and Major; completing without a choice shows the field error (client side, and the server's 422
 * pm_finding_required); a Major shows "A follow-up corrective order will be created". API: POST /work-orders/{id}/closeout gains
 * pmFinding (nothing | minor | major) and pmFindingNote (brief qa_r3 "Route contract").
 * Mockup: scr-wom-closeout.html draws no PM finding (it predates Run 4): the words are the contract's and spec 7.9's.
 * ACs: PMS-16 AC1 (no preselection, inline error on submit, order stays open), AC2 ("Nothing found" is an explicit value, never blank),
 * AC3 (Major: the follow-up line; the one follow-up itself is server-side, backend PmCompletionTests), AC4 (safety steps never blocked:
 * the finding is asked only here, on closing; server-side in backend R3).
 * QA assumptions (one line each):
 * - the PM finding group is the smallest fieldset / radiogroup / group holding both a "Minor" and a "Major" control; "Nothing found" is
 *   the one inside that group (the existing Run 3 finding "Nothing found / Found something" stays as it is: existing accessible names
 *   unchanged); when the existing finding is still shown it is answered "Nothing found" first so only the PM finding is missing.
 * - a choice is selected when its radio is checked or its button has aria-pressed / aria-checked "true".
 * - the finding note is the text field that appears when Minor or Major is chosen (inside the group or new on the form).
 * - the routine level with a confirm-only signature policy completes without the signature dialog (existing behaviour, wo-closeout.ts).
 */

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Toni Tech', email: 'ops@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = () => new Promise((r) => setTimeout(r, 0));

async function request(http: HttpTestingController, url: string, method = 'GET', h?: { detectChanges(): void }): Promise<TestRequest> {
  for (let i = 0; i < 80; i++) {
    const found = http.match((r) => path(r) === url && r.method === method);
    if (found.length) return found[0];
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
const buttons = (root: ParentNode, name: RegExp) => [...root.querySelectorAll('button')].filter((b) => name.test(text(b))) as HTMLButtonElement[];

function set(c: HTMLInputElement | HTMLTextAreaElement, value: string): void {
  c.value = value;
  c.dispatchEvent(new Event('input', { bubbles: true }));
  c.dispatchEvent(new Event('change', { bubbles: true }));
}

/** A radio (by its label) or a button (by its text) inside root. */
function choice(root: ParentNode, name: RegExp): HTMLElement | null {
  for (const l of [...root.querySelectorAll('label')]) {
    if (!name.test(text(l))) continue;
    const id = l.getAttribute('for');
    const c = (id ? root.querySelector(`[id="${id}"]`) : l.querySelector('input')) as HTMLInputElement | null;
    if (c && c.type === 'radio') return c;
  }
  return buttons(root, name)[0] ?? ([...root.querySelectorAll('[role="radio"]')].find((r) => name.test(text(r))) as HTMLElement | undefined) ?? null;
}

const selected = (c: HTMLElement | null) =>
  !!c && ((c as HTMLInputElement).checked === true || c.getAttribute('aria-pressed') === 'true' || c.getAttribute('aria-checked') === 'true');

/** The PM finding group: the smallest group holding both Minor and Major. */
function pmGroup(root: ParentNode): HTMLElement | null {
  const all = [...root.querySelectorAll('fieldset, [role="radiogroup"], [role="group"]')] as HTMLElement[];
  return all.filter((g) => choice(g, /^Minor$/) && choice(g, /^Major$/)).sort((a, b) => text(a).length - text(b).length)[0] ?? null;
}

/** Answers the existing Run 3 finding ("Nothing found" outside the PM group) when it is still shown. */
function answerExistingFinding(el: HTMLElement): void {
  const g = pmGroup(el);
  const base = [...el.querySelectorAll('fieldset')].find((f) => f !== g && !f.contains(g) && !(g?.contains(f) ?? false) && choice(f, /^Found something$/));
  const n = base ? choice(base, /^Nothing found$/) : null;
  if (n && !selected(n)) n.click();
}

const completeButton = (el: HTMLElement) => buttons(el, /^(Mark Completed|Mark complete|Confirm)$/i).pop()!;

// ------------------------------------------------------------------------------------------------ fixtures (synthetic)

const ORDER = (o: Record<string, unknown> = {}) => ({
  id: 'w9', number: 'WO-2026-000900', title: 'PM-000012 Quarterly lube, transfer pumps', description: null, status: 'in_progress', statusLabel: 'In progress', priorStatus: 'approved',
  typeId: 't-pm', typeLabel: 'Routine PM', closeoutLevel: 'routine', priorityId: 'p1', priorityLabel: 'Routine', siteId: 's1', siteName: 'Northgate Plant',
  siteTimeZone: 'America/Chicago', locationId: 'l1', locationName: 'Pump room', locationPath: 'Northgate Plant / Pump room',
  assets: [{ lineId: 'al1', assetId: 'a1', name: 'Transfer pump 2', tag: 'AST-000142', shortCode: 'TP2', safetyCritical: false }],
  safetyFlag: false, safetyFlagOverridden: false, safetyFlagOverrideReason: null, plannedWork: true, source: 'pm', requestId: null, pmScheduleId: 'pm1', generated: true,
  imported: false, kpiExcluded: false, dueDate: '2026-11-16', scheduledStart: null, scheduledEnd: null, estimatedHours: 1.5, contactUserId: null, contactUserName: null,
  requesterUserId: null, qrCode: 'q9', createdAt: '2026-11-02T14:00:00Z', createdBy: 'u-system', createdByName: 'PM generator', rowVersion: 6, allowedTransitions: ['complete'],
  clock: null, customFields: [], assignees: [], approval: null, safety: null,
  pmScheduleNumber: 'PM-000012', pmScheduleName: 'Quarterly lube, transfer pumps', pmCycleDueDate: '2026-11-16', ...o,
});
const CLOSEOUT = {
  workOrderId: 'w9', status: 'in_progress', current: null, rounds: [], level: 'routine', failureRequired: false, failureLineIds: [], failureKinds: [],
  requiredFailureKinds: [], threeTapBlockers: [], mayComplete: true, mayVerifyRemote: false, mayReturn: false, mayClose: false, openEpisodes: [], rowVersion: 6,
  verificationMode: 'none', verificationReason: null, missing: [], threeTap: false, mayVerify: false, verifiers: [], signatureRequired: true,
};
const CLOSEOUT_URL = '/api/v1/work-orders/w9/closeout';

@Component({ template: '' })
class Blank {}

async function openCloseout(order = ORDER()): Promise<{ el: HTMLElement; h: RouterTestingHarness; http: HttpTestingController }> {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      { path: 'work-orders/:id/closeout', component: WorkOrderCloseoutPage },
      { path: '**', component: Blank },
    ])],
  });
  const http = TestBed.inject(HttpTestingController);
  signInAs(['work_orders.view', 'work_orders.execute', 'work_orders.edit', 'scheduling.view']);
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl('/work-orders/w9/closeout');
  const table = {
    '/api/v1/work-orders/w9': order, [CLOSEOUT_URL]: CLOSEOUT, '/api/v1/signature-policy': { requires: [] },
    '/api/v1/work-orders/w9/steps': { groups: [], progress: { done: 0, total: 0 } }, '/api/v1/work-orders/w9/time': { items: [] },
    '/api/v1/work-orders/w9/attachments': { items: [] }, '/api/v1/work-orders/failure-codes': { items: [] },
  };
  await pump(http, table);
  await nav;
  await settle(h);
  await pump(http, table, 3);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

const posts = (http: HttpTestingController) => http.match((r) => r.method === 'POST' && path(r) === CLOSEOUT_URL);

describe('scr-wom-closeout PM finding (PMS-16)', () => {
  it('PMS16_AC1_GivenAPmOrder_WhenTheCloseoutOpens_ThenNothingFoundMinorAndMajorAreOfferedWithNothingPreselected', async () => {
    const { el } = await openCloseout();
    const g = pmGroup(el);
    expect(g, 'the PM finding group (Nothing found / Minor / Major)').toBeTruthy();
    const opts = [choice(g!, /^Nothing found$/), choice(g!, /^Minor$/), choice(g!, /^Major$/)];
    for (const o of opts) expect(o, 'each choice is a control').toBeTruthy();
    for (const o of opts) expect(selected(o), 'no default').toBe(false);
    // the existing Run 3 finding keeps its names
    expect(text(el)).toMatch(/Found something|Nothing found/);
  });

  it('PMS16_AC1_GivenNoPmFinding_WhenMarkCompletedIsPressed_ThenAnInlineErrorOnTheFindingAndNothingIsSent', async () => {
    const { el, h, http } = await openCloseout();
    answerExistingFinding(el);
    await settle(h);
    completeButton(el).click();
    await settle(h);
    expect(posts(http).length, 'nothing sent').toBe(0);
    const g = pmGroup(el)!;
    const errs = [...g.querySelectorAll('.ww-error')].map((e) => text(e)).join(' ')
      + ' ' + (g.getAttribute('aria-describedby') ?? '').split(/\s+/).filter(Boolean).map((id) => text(document.getElementById(id))).join(' ');
    expect(errs, 'the finding field names the missing choice').toMatch(/Nothing found|Minor|Major|finding/i);
    expect(g.classList.contains('is-invalid') || !!g.querySelector('.ww-error') || g.getAttribute('aria-invalid') === 'true', 'the field is marked').toBe(true);
  });

  it('PMS16_AC2_GivenNothingFoundChosen_WhenCompleted_ThenTheBodyCarriesPmFindingNothingAsAnExplicitValue', async () => {
    const { el, h, http } = await openCloseout();
    answerExistingFinding(el);
    choice(pmGroup(el)!, /^Nothing found$/)!.click();
    await settle(h);
    expect(selected(choice(pmGroup(el)!, /^Nothing found$/))).toBe(true);
    completeButton(el).click();
    await settle(h);
    const post = await request(http, CLOSEOUT_URL, 'POST', h);
    expect((post.request.body as Record<string, unknown>)['pmFinding']).toBe('nothing');
    post.flush({ order: { status: 'completed', number: 'WO-2026-000900' }, closeout: { state: 'completed' } });
    await settle(h);
  });

  it('PMS16_GivenMinor_WhenChosen_ThenANoteFieldAppearsAndTheBodyCarriesMinorAndTheNote', async () => {
    const { el, h, http } = await openCloseout();
    answerExistingFinding(el);
    const before = new Set([...el.querySelectorAll('textarea, input[type="text"]')]);
    choice(pmGroup(el)!, /^Minor$/)!.click();
    await settle(h);
    const g = pmGroup(el)!;
    const note = (g.querySelector('textarea, input[type="text"]') ?? [...el.querySelectorAll('textarea, input[type="text"]')].find((x) => !before.has(x))) as HTMLTextAreaElement | undefined;
    expect(note, 'a finding note appears for Minor').toBeTruthy();
    set(note!, 'Drive end bearing slightly noisy, monitor at next cycle');
    await settle(h);
    expect(text(el)).not.toContain('A follow-up corrective order will be created');
    completeButton(el).click();
    await settle(h);
    const post = await request(http, CLOSEOUT_URL, 'POST', h);
    const body = post.request.body as Record<string, unknown>;
    expect(body['pmFinding']).toBe('minor');
    expect(body['pmFindingNote']).toBe('Drive end bearing slightly noisy, monitor at next cycle');
    post.flush({ order: { status: 'completed', number: 'WO-2026-000900' }, closeout: { state: 'completed' } });
    await settle(h);
  });

  it('PMS16_AC3_GivenMajor_WhenChosen_ThenTheFormSaysAFollowUpCorrectiveOrderWillBeCreatedAndSendsMajor', async () => {
    const { el, h, http } = await openCloseout();
    answerExistingFinding(el);
    choice(pmGroup(el)!, /^Major$/)!.click();
    await settle(h);
    expect(text(el)).toContain('A follow-up corrective order will be created');
    const g = pmGroup(el)!;
    const note = g.querySelector('textarea, input[type="text"]') as HTMLTextAreaElement | null;
    if (note) set(note, 'Shaft scored; replace before next run');
    await settle(h);
    completeButton(el).click();
    await settle(h);
    const post = await request(http, CLOSEOUT_URL, 'POST', h);
    expect((post.request.body as Record<string, unknown>)['pmFinding']).toBe('major');
    post.flush({ order: { status: 'completed', number: 'WO-2026-000900' }, closeout: { state: 'completed' } });
    await settle(h);
  });

  it('PMS16_AC1_GivenTheServerAnswersPmFindingRequired_WhenCompleted_ThenTheRefusalIsShownAndTheOrderStaysOpen', async () => {
    const { el, h, http } = await openCloseout();
    answerExistingFinding(el);
    choice(pmGroup(el)!, /^Nothing found$/)!.click();
    await settle(h);
    completeButton(el).click();
    await settle(h);
    const post = await request(http, CLOSEOUT_URL, 'POST', h);
    post.flush(
      { type: 'urn:wrenchwell:problem:pm-finding-required', title: 'Request refused', status: 422, code: 'pm_finding_required',
        detail: 'Choose a finding for this PM order: Nothing found, Minor or Major.' },
      { status: 422, statusText: 'Unprocessable Entity' },
    );
    await settle(h);
    expect(text(el)).toContain('Choose a finding for this PM order: Nothing found, Minor or Major.');
    expect(completeButton(el), 'still on the closeout').toBeTruthy();
  });

  it('PMS16_GivenAnOrderNotFromAPm_WhenTheCloseoutOpens_ThenNoPmFindingControlAndNoPmFindingIsSent', async () => {
    const { el, h, http } = await openCloseout(ORDER({ source: 'manual', pmScheduleId: null, pmScheduleNumber: null, pmScheduleName: null, pmCycleDueDate: null, generated: false, plannedWork: false }));
    expect(pmGroup(el), 'no PM finding group').toBeNull();
    expect(choice(el, /^Minor$/)).toBeNull();
    expect(choice(el, /^Major$/)).toBeNull();
    answerExistingFinding(el);
    const n = choice(el, /^Nothing found$/);
    if (n && !selected(n)) n.click();
    await settle(h);
    completeButton(el).click();
    await settle(h);
    const post = await request(http, CLOSEOUT_URL, 'POST', h);
    expect((post.request.body as Record<string, unknown>)['pmFinding'] ?? null).toBeNull();
    post.flush({ order: { status: 'completed', number: 'WO-2026-000900' }, closeout: { state: 'completed' } });
    await settle(h);
  });
});
