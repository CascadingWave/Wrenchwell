import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Session } from '../../core/session';
import { w6 } from '../../core/strings/work-orders-r6a';
import { AppDialog, LeaveChoice } from '../../shell/app-dialog';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { WoCloseoutSettings } from './wo-closeout-settings';

/**
 * Run 7 R1b CO-R7-3 (F114, QA, red first): the Closeout settings tab of scr-wom-type-list shows the organization's open draft and lets a
 * SECOND administrator approve it (AC1 screen part, AC7 "the screen states that a second administrator must approve"). Backend done in
 * f41d5fa: GET/PUT /api/v1/work-orders/settings/closeout answer the settings in force plus pendingDraft { id, version, reopenWindowDays,
 * verifierMayBeCreator, failureFieldsMax, lowRiskExcludedRankMax, effectiveFrom, draftedById, draftedByName, draftedAt, draftedByYou };
 * a second PUT while a draft is open is 409 closeout_settings_draft_open; POST .../closeout/{draftId}/approve {} (another administrator);
 * POST .../closeout/{draftId}/reject { reason } (the drafter withdraws, another administrator rejects).
 * Screen contract (Developer, R1b): inside the organization settings card, a region section[aria-labelledby="cs-draft-h"] with h3
 * "Change waiting for approval"; the drafter's name and "takes effect from <effectiveFrom>"; the proposed values as a dl (dt = the field
 * labels, dd = values, booleans Yes/No). draftedByYou: "Another administrator must approve this change before it takes effect." and
 * "Withdraw change" only; otherwise "Approve change" and "Reject change". Withdraw/Reject open form[data-ww-form="wom-closeout-draft-reject"]
 * with a required textarea "Reason", a submit of the opener's name and "Cancel" (closes, clears the dirty key); an empty reason shows
 * "Give a reason." and sends nothing. Save keeps its name; success toast "Change sent for approval." with the draft region shown and the
 * in-force inputs unchanged; a 409 shows the server detail in the error banner (role="alert"). Approve: toast "Change approved.", values in
 * force updated, region gone. Withdraw/Reject: toast "Change withdrawn.", region gone. Red until the Developer builds the region.
 */

const URL = '/api/v1/work-orders/settings/closeout';
const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };
const ADMIN_PERMS = ['work_orders.view', 'work_orders.administer'];
const HINT = 'Another administrator must approve this change before it takes effect.';
const REJECT_FORM = 'form[data-ww-form="wom-closeout-draft-reject"]';

const IN_FORCE = {
  reopenWindowDays: 30, verifierMayBeCreator: false, failureFieldsMax: 4, lowRiskExcludedRankMax: 2, autoCloseDays: null,
  version: 3, source: 'organization', effectiveFrom: '2026-11-01', citation: null, rowVersion: 5, pendingDraft: null as Record<string, unknown> | null,
};

function draft(over: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    id: 'd-0001', version: 4, reopenWindowDays: 45, verifierMayBeCreator: true, failureFieldsMax: 4, lowRiskExcludedRankMax: 2,
    effectiveFrom: '2026-11-12', draftedById: 'u-avery', draftedByName: 'Avery Admin', draftedAt: '2026-11-11T10:00:00Z', draftedByYou: true, ...over,
  };
}

const view = (pendingDraft: Record<string, unknown> | null, over: Record<string, unknown> = {}) => ({ ...IN_FORCE, ...over, pendingDraft });

function signInAs(permissions: string[], user = { id: 'u-avery', name: 'Avery Admin', email: 'admin@acme.test' }): void {
  TestBed.inject(Session).me.set({
    user, organization: ORG, permissions, allSitesPermissions: permissions, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  } as never);
}

async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 100; i++) {
    const found = http.match((r) => r.url === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

const pending = (http: HttpTestingController, method: string, url: RegExp) => http.match((r) => r.method === method && url.test(r.url));

function text(root: Element | null): string {
  return (root?.textContent ?? '').replace(/\s+/g, ' ').trim();
}

function button(root: Element, name: RegExp): HTMLButtonElement | null {
  return (Array.from(root.querySelectorAll('button')).find((b) => name.test(text(b))) as HTMLButtonElement | undefined) ?? null;
}

function field<T extends HTMLElement = HTMLInputElement>(root: Element, label: RegExp): T | null {
  for (const l of Array.from(root.querySelectorAll('label'))) {
    if (!label.test(text(l))) continue;
    const id = l.getAttribute('for');
    const control = id ? root.querySelector(`[id="${id}"]`) : l.querySelector('input, select, textarea');
    if (control) return control as T;
  }
  return null;
}

function typeInto(control: HTMLElement | null, value: string): void {
  if (!control) throw new Error('no control to type into');
  (control as HTMLInputElement).value = value;
  control.dispatchEvent(new Event('input', { bubbles: true }));
  control.dispatchEvent(new Event('change', { bubbles: true }));
}

/** dt text -> dd text of the draft region's description list. */
function terms(region: Element): Record<string, string> {
  const out: Record<string, string> = {};
  for (const dt of Array.from(region.querySelectorAll('dt'))) {
    let dd = dt.nextElementSibling;
    while (dd && dd.tagName !== 'DD') dd = dd.nextElementSibling;
    out[text(dt)] = text(dd);
  }
  return out;
}

/** The tracker follows forms of the signed-in shells only (.ww-app main). */
function mountInApp(host: HTMLElement): HTMLElement {
  const app = document.createElement('div');
  app.className = 'ww-app';
  const main = document.createElement('main');
  app.appendChild(main);
  document.body.appendChild(app);
  main.appendChild(host);
  return app;
}

describe('CO-R7-3 closeout settings: the open draft and a second administrator (F114, AC1 screen, AC7)', () => {
  let app: HTMLElement | undefined;

  afterEach(() => {
    app?.remove();
    app = undefined;
  });

  async function open(first: object): Promise<{ el: HTMLElement; http: HttpTestingController; settle: () => Promise<void> }> {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(),
        { provide: AppDialog, useValue: { confirmLeave: vi.fn(async (): Promise<LeaveChoice> => 'keep') } }],
    });
    signInAs(ADMIN_PERMS);
    const http = TestBed.inject(HttpTestingController);
    const f = TestBed.createComponent(WoCloseoutSettings);
    app = mountInApp(f.nativeElement as HTMLElement);
    f.detectChanges();
    const settle = async () => {
      for (let i = 0; i < 6; i++) {
        await new Promise((r) => setTimeout(r, 0));
        f.detectChanges();
      }
    };
    (await request(http, URL)).flush(first);
    await settle();
    return { el: f.nativeElement as HTMLElement, http, settle };
  }

  const orgCard = (el: HTMLElement) => el.querySelector('section[aria-labelledby="cs-org-h"]') as HTMLElement;
  const region = (el: HTMLElement) => orgCard(el).querySelector('section[aria-labelledby="cs-draft-h"]') as HTMLElement | null;
  const toastText = () => TestBed.inject(Toast).current()?.text ?? '';

  it('CO-R7-3-AC1 GivenOpenDraft_WhenOpened_ThenDraftRegionListsProposedValuesDrafterAndStartWhileInputsShowValuesInForce', async () => {
    const { el } = await open(view(draft()));
    const r = region(el);
    expect(r, 'the draft region inside the organization settings card').not.toBeNull();
    const h = r!.querySelector('#cs-draft-h');
    expect(h?.tagName).toBe('H3');
    expect(text(h)).toBe('Change waiting for approval');
    expect(text(r)).toContain('Avery Admin');
    expect(text(r)).toContain('takes effect from 2026-11-12');
    expect(terms(r!)).toEqual({
      [w6.settings.lowRisk]: '2',
      [w6.settings.creator]: 'Yes',
      [w6.settings.reopen]: '45',
      [w6.settings.fieldsMax]: '4',
    });
    // the inputs keep the values in force (nothing takes effect before approval)
    expect((field(orgCard(el), /^Reopen window \(days\)/) as HTMLInputElement).value).toBe('30');
    expect((el.querySelector('#cs-creator') as HTMLInputElement).checked).toBe(false);
  });

  it('CO-R7-3-AC1 GivenNoDraft_WhenOpened_ThenNoDraftRegion', async () => {
    const { el } = await open(view(null));
    expect(region(el)).toBeNull();
    expect(button(el, /^Save settings$/)).not.toBeNull();
  });

  it('CO-R7-3-AC7 GivenDraftedByYou_WhenOpened_ThenHintAndWithdrawOnlyNoApproveOrReject', async () => {
    const { el } = await open(view(draft({ draftedByYou: true })));
    const r = region(el)!;
    expect(Array.from(r.querySelectorAll('p')).some((p) => text(p) === HINT), 'the second-administrator hint').toBe(true);
    expect(button(r, /^Withdraw change$/)).not.toBeNull();
    expect(button(el, /^Approve change$/)).toBeNull();
    expect(button(el, /^Reject change$/)).toBeNull();
  });

  it('CO-R7-3-AC2 GivenDraftOfAnotherAdministrator_WhenApproved_ThenToastValuesInForceUpdatedAndRegionGone', async () => {
    const { el, http, settle } = await open(view(draft({ draftedByYou: false })));
    const r = region(el)!;
    expect(button(r, /^Withdraw change$/)).toBeNull();
    expect(button(r, /^Reject change$/)).not.toBeNull();
    const approve = button(r, /^Approve change$/)!;
    expect(approve).not.toBeNull();
    approve.click();
    await settle();
    const post = await request(http, `${URL}/d-0001/approve`, 'POST');
    expect(post.request.body ?? {}).toEqual({});
    post.flush(view(null, { reopenWindowDays: 45, verifierMayBeCreator: true, version: 4, effectiveFrom: '2026-11-12', rowVersion: 6 }));
    await settle();
    expect(toastText()).toBe('Change approved.');
    expect(region(el)).toBeNull();
    expect((field(orgCard(el), /^Reopen window \(days\)/) as HTMLInputElement).value).toBe('45');
    expect((el.querySelector('#cs-creator') as HTMLInputElement).checked).toBe(true);
  });

  it('CO-R7-3-AC3 GivenDraftOfAnotherAdministrator_WhenRejectedWithEmptyReason_ThenFieldErrorAndNothingSent_ThenWithReasonRegionGone', async () => {
    const { el, http, settle } = await open(view(draft({ draftedByYou: false })));
    button(region(el)!, /^Reject change$/)!.click();
    await settle();
    const form = el.querySelector(REJECT_FORM) as HTMLFormElement;
    expect(form, 'the inline reject form').not.toBeNull();
    const reason = field<HTMLTextAreaElement>(form, /^Reason/);
    expect(reason?.tagName).toBe('TEXTAREA');
    const submit = button(form, /^Reject change$/)!;
    expect(submit).not.toBeNull();
    expect(button(form, /^Cancel$/)).not.toBeNull();
    submit.click();
    await settle();
    expect(text(form)).toContain('Give a reason.');
    expect(pending(http, 'POST', /\/reject$/).length, 'nothing sent').toBe(0);
    typeInto(reason, '   ');
    button(form, /^Reject change$/)!.click();
    await settle();
    expect(text(el.querySelector(REJECT_FORM))).toContain('Give a reason.');
    expect(pending(http, 'POST', /\/reject$/).length, 'whitespace only: nothing sent').toBe(0);
    typeInto(field<HTMLTextAreaElement>(el.querySelector(REJECT_FORM)!, /^Reason/), 'Creator verification stays off this quarter');
    button(el.querySelector(REJECT_FORM)!, /^Reject change$/)!.click();
    await settle();
    const post = await request(http, `${URL}/d-0001/reject`, 'POST');
    expect((post.request.body as { reason?: string }).reason).toBe('Creator verification stays off this quarter');
    post.flush(view(null));
    await settle();
    expect(toastText()).toBe('Change withdrawn.');
    expect(region(el)).toBeNull();
    expect(el.querySelector(REJECT_FORM)).toBeNull();
    expect((field(orgCard(el), /^Reopen window \(days\)/) as HTMLInputElement).value).toBe('30');
  });

  it('CO-R7-3-AC3 GivenDrafter_WhenWithdrawOpenedTypedAndCancelled_ThenFormClosesDirtyKeyClearedNothingSent', async () => {
    const { el, http, settle } = await open(view(draft({ draftedByYou: true })));
    button(region(el)!, /^Withdraw change$/)!.click();
    await settle();
    const form = el.querySelector(REJECT_FORM) as HTMLFormElement;
    expect(form).not.toBeNull();
    expect(button(form, /^Withdraw change$/), 'the submit carries the opener name').not.toBeNull();
    typeInto(field<HTMLTextAreaElement>(form, /^Reason/), 'Wrong value');
    await settle();
    const dirty = TestBed.inject(DirtyTracker);
    expect(dirty.isDirty('wom-closeout-draft-reject')).toBe(true);
    button(form, /^Cancel$/)!.click();
    await settle();
    expect(el.querySelector(REJECT_FORM)).toBeNull();
    expect(dirty.isDirty('wom-closeout-draft-reject')).toBe(false);
    expect(pending(http, 'POST', /\/reject$/).length).toBe(0);
    expect(region(el), 'the draft stays').not.toBeNull();
  });

  it('CO-R7-3-AC3 GivenDrafter_WhenWithdrawnWithReason_ThenToastWithdrawnAndRegionGone', async () => {
    const { el, http, settle } = await open(view(draft({ draftedByYou: true })));
    button(region(el)!, /^Withdraw change$/)!.click();
    await settle();
    const form = el.querySelector(REJECT_FORM) as HTMLFormElement;
    typeInto(field<HTMLTextAreaElement>(form, /^Reason/), 'Drafted the wrong window');
    button(form, /^Withdraw change$/)!.click();
    await settle();
    const post = await request(http, `${URL}/d-0001/reject`, 'POST');
    expect((post.request.body as { reason?: string }).reason).toBe('Drafted the wrong window');
    post.flush(view(null));
    await settle();
    expect(toastText()).toBe('Change withdrawn.');
    expect(region(el)).toBeNull();
  });

  it('CO-R7-3-AC1 GivenNoDraft_WhenSaved_ThenToastSentForApprovalDraftRegionShownAndInputsKeepValuesInForce', async () => {
    const { el, http, settle } = await open(view(null));
    typeInto(field(orgCard(el), /^Reopen window \(days\)/), '45');
    await settle();
    button(el, /^Save settings$/)!.click();
    await settle();
    const put = await request(http, URL, 'PUT');
    expect((put.request.body as { reopenWindowDays?: number }).reopenWindowDays).toBe(45);
    put.flush(view(draft({ verifierMayBeCreator: false })));
    await settle();
    expect(toastText()).toBe('Change sent for approval.');
    const r = region(el);
    expect(r).not.toBeNull();
    expect(terms(r!)[w6.settings.reopen]).toBe('45');
    expect(text(r)).toContain(HINT);
    expect((field(orgCard(el), /^Reopen window \(days\)/) as HTMLInputElement).value, 'the value in force').toBe('30');
  });

  it('CO-R7-3-AC3 GivenDraftOpenOnServer_WhenSaved_Then409DetailShownInErrorBanner', async () => {
    const { el, http, settle } = await open(view(null));
    typeInto(field(orgCard(el), /^Reopen window \(days\)/), '60');
    button(el, /^Save settings$/)!.click();
    await settle();
    const detail = 'A change to the closeout settings is already waiting for approval. Approve, reject or withdraw it before drafting another.';
    (await request(http, URL, 'PUT')).flush(
      { type: 'about:blank', title: 'Conflict', status: 409, detail, code: 'closeout_settings_draft_open', draft: draft({ draftedByYou: false }) },
      { status: 409, statusText: 'Conflict' },
    );
    await settle();
    const alert = orgCard(el).querySelector('[role="alert"]');
    expect(text(alert)).toContain(detail);
    expect(toastText()).not.toBe('Change sent for approval.');
  });
  // ---- Run 7 review fix round 1 (qa10, red first): items 7 and 8 of fixitems_r1a (independent review of R1b at 2f346e0) ----
  const PASSED = 'The start date of this change has passed. Withdraw it and draft the change again.';
  const reasonErrorText = (el: HTMLElement) => text(el.querySelector('#cs-draft-reason-e'));

  it('FIX-R1-7 GivenApprove422WithEffectiveFromErrorAndGenericDetail_WhenApproved_ThenEffectiveFromMessageShownInFailureBanner', async () => {
    // the multi-field ValidationException body: detail is the generic "One or more fields are invalid.", the message is only under errors
    const { el, http, settle } = await open(view(draft({ draftedByYou: false })));
    button(region(el)!, /^Approve change$/)!.click();
    await settle();
    (await request(http, `${URL}/d-0001/approve`, 'POST')).flush(
      { type: 'urn:wrenchwell:problem:validation', title: 'Validation failed', status: 422, detail: 'One or more fields are invalid.', errors: { effectiveFrom: [PASSED] } },
      { status: 422, statusText: 'Unprocessable Entity' },
    );
    await settle();
    const alert = orgCard(el).querySelector('[role="alert"]');
    expect(alert, 'the failure banner').not.toBeNull();
    expect(text(alert), 'RED today: decide() maps only errors.reason, so the effectiveFrom message is lost').toContain(PASSED);
    expect(toastText()).not.toBe('Change approved.');
  });

  it('FIX-R1-7 GivenApprove422WithEffectiveFromErrorAndDetailEqualToMessage_WhenApproved_ThenMessageShownInFailureBanner (pin, the single-field body of today)', async () => {
    const { el, http, settle } = await open(view(draft({ draftedByYou: false })));
    button(region(el)!, /^Approve change$/)!.click();
    await settle();
    (await request(http, `${URL}/d-0001/approve`, 'POST')).flush(
      { type: 'urn:wrenchwell:problem:validation', title: 'Validation failed', status: 422, detail: PASSED, errors: { effectiveFrom: [PASSED] } },
      { status: 422, statusText: 'Unprocessable Entity' },
    );
    await settle();
    expect(text(orgCard(el).querySelector('[role="alert"]'))).toContain(PASSED);
  });

  it('FIX-R1-7 sibling GivenReject422WithReasonError_WhenRejected_ThenMessageUnderReasonFieldNotInBanner (pin)', async () => {
    const { el, http, settle } = await open(view(draft({ draftedByYou: false })));
    button(region(el)!, /^Reject change$/)!.click();
    await settle();
    typeInto(field<HTMLTextAreaElement>(el.querySelector(REJECT_FORM)!, /^Reason/), 'x');
    button(el.querySelector(REJECT_FORM)!, /^Reject change$/)!.click();
    await settle();
    (await request(http, `${URL}/d-0001/reject`, 'POST')).flush(
      { type: 'urn:wrenchwell:problem:validation', title: 'Validation failed', status: 422, detail: 'One or more fields are invalid.', errors: { reason: ['Give a longer reason.'] } },
      { status: 422, statusText: 'Unprocessable Entity' },
    );
    await settle();
    expect(reasonErrorText(el)).toBe('Give a longer reason.');
    expect(orgCard(el).querySelector('[role="alert"]'), 'a field error is not repeated in the banner').toBeNull();
    expect(el.querySelector(REJECT_FORM), 'the reject form stays open').not.toBeNull();
  });

  for (const status of [404, 409]) {
    it(`FIX-R1-8 GivenApproveAnswers${status}_WhenApproved_ThenScreenReloadsAndStaleDraftRegionGone`, async () => {
      const { el, http, settle } = await open(view(draft({ draftedByYou: false })));
      button(region(el)!, /^Approve change$/)!.click();
      await settle();
      (await request(http, `${URL}/d-0001/approve`, 'POST')).flush(
        { type: 'about:blank', title: status === 404 ? 'Not found' : 'Conflict', status, detail: status === 404 ? 'The record was not found.' : 'This change was already decided.' },
        { status, statusText: status === 404 ? 'Not Found' : 'Conflict' },
      );
      await settle();
      const reload = await request(http, URL); // RED today: no reload, the stale draft keeps dead buttons
      reload.flush(view(null, { reopenWindowDays: 45, version: 4, rowVersion: 6 }));
      await settle();
      expect(region(el), 'the stale draft region is gone after the reload').toBeNull();
      expect((field(orgCard(el), /^Reopen window \(days\)/) as HTMLInputElement).value, 'the reloaded values in force').toBe('45');
    });

    it(`FIX-R1-8 GivenRejectAnswers${status}_WhenRejected_ThenScreenReloadsAndStaleDraftRegionGone`, async () => {
      const { el, http, settle } = await open(view(draft({ draftedByYou: false })));
      button(region(el)!, /^Reject change$/)!.click();
      await settle();
      typeInto(field<HTMLTextAreaElement>(el.querySelector(REJECT_FORM)!, /^Reason/), 'Not this quarter');
      button(el.querySelector(REJECT_FORM)!, /^Reject change$/)!.click();
      await settle();
      (await request(http, `${URL}/d-0001/reject`, 'POST')).flush(
        { type: 'about:blank', title: status === 404 ? 'Not found' : 'Conflict', status, detail: status === 404 ? 'The record was not found.' : 'This change was already decided.' },
        { status, statusText: status === 404 ? 'Not Found' : 'Conflict' },
      );
      await settle();
      (await request(http, URL)).flush(view(null));
      await settle();
      expect(region(el), 'the stale draft region is gone after the reload').toBeNull();
      expect(el.querySelector(REJECT_FORM), 'no reject form left for a decided draft').toBeNull();
    });
  }
});
