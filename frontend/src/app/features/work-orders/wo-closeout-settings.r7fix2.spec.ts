import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Session } from '../../core/session';
import { AppDialog, LeaveChoice } from '../../shell/app-dialog';
import { DirtyTracker } from '../../shell/dirty';
import { WoCloseoutSettings } from './wo-closeout-settings';

/**
 * Run 7 review fix round 2, item 28 (frontend part; QA qa14, red first). The closeout settings screen (wo-closeout-settings.ts):
 *  (a) an approve answered 422 with field errors for reopenWindowDays, failureFieldsMax and lowRiskExcludedRankMax shows each message by its
 *      own field (#cs-reopen-e, #cs-fields-e, #cs-rank-e, the input aria-invalid), as save() already does; not only a banner;
 *  (b) a 404 or 409 that makes the screen reload calls closeReject (the existing method that closes the reject/withdraw form, clears its
 *      dirty key and its reason), not only rejecting.set(false), so no dirty key or stale reason survives the reload.
 * Helpers follow wo-closeout-settings-r7.spec.ts (HttpTestingController, a signed-in administrator, the .ww-app main mount for the tracker).
 */

const URL = '/api/v1/work-orders/settings/closeout';
const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };
const ADMIN_PERMS = ['work_orders.view', 'work_orders.administer'];
const REJECT_FORM = 'form[data-ww-form="wom-closeout-draft-reject"]';
const DRAFT_KEY = 'wom-closeout-draft-reject';

const IN_FORCE = {
  reopenWindowDays: 30, verifierMayBeCreator: false, failureFieldsMax: 4, lowRiskExcludedRankMax: 2, autoCloseDays: null,
  version: 3, source: 'organization', effectiveFrom: '2026-11-01', citation: null, rowVersion: 5, pendingDraft: null as Record<string, unknown> | null,
};

function draft(over: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    id: 'd-0001', version: 4, reopenWindowDays: 45, verifierMayBeCreator: true, failureFieldsMax: 4, lowRiskExcludedRankMax: 2,
    effectiveFrom: '2026-11-12', draftedById: 'u-blake', draftedByName: 'Blake Admin', draftedAt: '2026-11-11T10:00:00Z', draftedByYou: false, ...over,
  };
}

const view = (pendingDraft: Record<string, unknown> | null, over: Record<string, unknown> = {}) => ({ ...IN_FORCE, ...over, pendingDraft });

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-avery', name: 'Avery Admin', email: 'admin@acme.test' }, organization: ORG, permissions, allSitesPermissions: permissions, sites: [],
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

const text = (root: Element | null) => (root?.textContent ?? '').replace(/\s+/g, ' ').trim();

function button(root: Element, name: RegExp): HTMLButtonElement | null {
  return (Array.from(root.querySelectorAll('button')).find((b) => name.test(text(b))) as HTMLButtonElement | undefined) ?? null;
}

function typeInto(control: Element | null, value: string): void {
  if (!control) throw new Error('no control to type into');
  (control as HTMLTextAreaElement).value = value;
  control.dispatchEvent(new Event('input', { bubbles: true }));
  control.dispatchEvent(new Event('change', { bubbles: true }));
}

function mountInApp(host: HTMLElement): HTMLElement {
  const app = document.createElement('div');
  app.className = 'ww-app';
  const main = document.createElement('main');
  app.appendChild(main);
  document.body.appendChild(app);
  main.appendChild(host);
  return app;
}

describe('FIX2_28 closeout settings: approve 422 field errors by their fields; closeReject on a 404/409 reload', () => {
  let app: HTMLElement | undefined;

  afterEach(() => {
    app?.remove();
    app = undefined;
  });

  async function open(first: object) {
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
    return { el: f.nativeElement as HTMLElement, cmp: f.componentInstance, http, settle };
  }

  const region = (el: HTMLElement) => el.querySelector('section[aria-labelledby="cs-draft-h"]') as HTMLElement | null;
  const problem = (status: number) => ({
    type: 'about:blank', title: status === 404 ? 'Not found' : 'Conflict', status, detail: status === 404 ? 'The record was not found.' : 'This change was already decided.',
  });
  const statusText = (status: number) => (status === 404 ? 'Not Found' : 'Conflict');

  it('FIX2_28 GivenApprove422WithReopenFailureFieldsAndRankErrors_WhenApproved_ThenEachMessageShownByItsField', async () => {
    const { el, http, settle } = await open(view(draft()));
    button(region(el)!, /^Approve change$/)!.click();
    await settle();
    (await request(http, `${URL}/d-0001/approve`, 'POST')).flush(
      {
        type: 'urn:wrenchwell:problem:validation', title: 'Validation failed', status: 422, detail: 'One or more fields are invalid.',
        errors: {
          reopenWindowDays: ['The reopen window must be between 1 and 365 days.'],
          failureFieldsMax: ['Show between 1 and 10 failure fields.'],
          lowRiskExcludedRankMax: ['The rank must be between 1 and 5.'],
        },
      },
      { status: 422, statusText: 'Unprocessable Entity' },
    );
    await settle();
    expect(text(el.querySelector('#cs-reopen-e')), 'reopenWindowDays by the Reopen window field').toBe('The reopen window must be between 1 and 365 days.');
    expect(text(el.querySelector('#cs-fields-e')), 'failureFieldsMax by the failure fields field').toBe('Show between 1 and 10 failure fields.');
    expect(text(el.querySelector('#cs-rank-e')), 'lowRiskExcludedRankMax by the low-risk rank field').toBe('The rank must be between 1 and 5.');
    expect(el.querySelector('#cs-reopen')!.getAttribute('aria-invalid')).toBe('true');
    expect(el.querySelector('#cs-fields')!.getAttribute('aria-invalid')).toBe('true');
    expect(el.querySelector('#cs-rank')!.getAttribute('aria-invalid')).toBe('true');
  });

  it('FIX2_28 GivenApprove422WithOnlyReopenError_WhenApproved_ThenReopenMessageByItsFieldAndOtherFieldsClean', async () => {
    const { el, http, settle } = await open(view(draft()));
    button(region(el)!, /^Approve change$/)!.click();
    await settle();
    (await request(http, `${URL}/d-0001/approve`, 'POST')).flush(
      { type: 'urn:wrenchwell:problem:validation', title: 'Validation failed', status: 422, detail: 'One or more fields are invalid.', errors: { reopenWindowDays: ['Too long.'] } },
      { status: 422, statusText: 'Unprocessable Entity' },
    );
    await settle();
    expect(text(el.querySelector('#cs-reopen-e'))).toBe('Too long.');
    expect(el.querySelector('#cs-fields-e')).toBeNull();
    expect(el.querySelector('#cs-rank-e')).toBeNull();
  });

  for (const status of [404, 409]) {
    it(`FIX2_28 GivenRejectTypedThenAnswers${status}_WhenReloaded_ThenCloseRejectRanDirtyKeyAndReasonCleared`, async () => {
      // the reload brings a NEW open draft, so the region stays and a stale reason or dirty key would be visible
      const { el, cmp, http, settle } = await open(view(draft()));
      const spy = vi.spyOn(cmp, 'closeReject');
      button(region(el)!, /^Reject change$/)!.click();
      await settle();
      typeInto(el.querySelector(`${REJECT_FORM} textarea`), 'Not this quarter');
      await settle();
      const dirty = TestBed.inject(DirtyTracker);
      expect(dirty.isDirty(DRAFT_KEY), 'precondition: the reject form is dirty').toBe(true);
      button(el.querySelector(REJECT_FORM)!, /^Reject change$/)!.click();
      await settle();
      (await request(http, `${URL}/d-0001/reject`, 'POST')).flush(problem(status), { status, statusText: statusText(status) });
      await settle();
      (await request(http, URL)).flush(view(draft({ id: 'd-0002', version: 5 })));
      await settle();
      expect(spy, 'closeReject is called on the 404/409 reload').toHaveBeenCalled();
      expect(dirty.isDirty(DRAFT_KEY), 'no dirty key left for a form that is gone').toBe(false);
      expect(cmp.reason(), 'the stale reason is cleared').toBe('');
      expect(el.querySelector(REJECT_FORM), 'the reject form is closed').toBeNull();
    });

    it(`FIX2_28 GivenApproveAnswers${status}_WhenReloaded_ThenCloseRejectCalled`, async () => {
      const { el, cmp, http, settle } = await open(view(draft()));
      const spy = vi.spyOn(cmp, 'closeReject');
      button(region(el)!, /^Approve change$/)!.click();
      await settle();
      (await request(http, `${URL}/d-0001/approve`, 'POST')).flush(problem(status), { status, statusText: statusText(status) });
      await settle();
      (await request(http, URL)).flush(view(null));
      await settle();
      expect(spy, 'closeReject is called on the 404/409 reload').toHaveBeenCalled();
    });
  }

  it('FIX2_28 sibling GivenReject422WithReasonError_WhenRejected_ThenCloseRejectNotCalledAndFormStaysOpen (pin)', async () => {
    const { el, cmp, http, settle } = await open(view(draft()));
    const spy = vi.spyOn(cmp, 'closeReject');
    button(region(el)!, /^Reject change$/)!.click();
    await settle();
    typeInto(el.querySelector(`${REJECT_FORM} textarea`), 'x');
    button(el.querySelector(REJECT_FORM)!, /^Reject change$/)!.click();
    await settle();
    (await request(http, `${URL}/d-0001/reject`, 'POST')).flush(
      { type: 'urn:wrenchwell:problem:validation', title: 'Validation failed', status: 422, detail: 'One or more fields are invalid.', errors: { reason: ['Give a longer reason.'] } },
      { status: 422, statusText: 'Unprocessable Entity' },
    );
    await settle();
    expect(spy).not.toHaveBeenCalled();
    expect(el.querySelector(REJECT_FORM)).not.toBeNull();
  });
});
