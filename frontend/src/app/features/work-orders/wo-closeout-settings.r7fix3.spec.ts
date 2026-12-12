import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Session } from '../../core/session';
import { AppDialog, LeaveChoice } from '../../shell/app-dialog';
import { WoCloseoutSettings } from './wo-closeout-settings';

/**
 * Run 7 Gate 4 fix loop, item 41 part (QA qa19, red first). On the closeout settings screen an approve answered 422 with value errors
 * (reopenWindowDays, failureFieldsMax, lowRiskExcludedRankMax) shows each message by its field (FIX2_28) and ALSO a draft-specific failure
 * message inside the pending draft region (section[aria-labelledby="cs-draft-h"]); the Developer's text is "The change could not be
 * approved. Correct the values shown and save the change again." (asserted on "could not be approved"). Helpers follow
 * wo-closeout-settings.r7fix2.spec.ts.
 */

const URL = '/api/v1/work-orders/settings/closeout';
const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };
const ADMIN_PERMS = ['work_orders.view', 'work_orders.administer'];
const REJECT_FORM = 'form[data-ww-form="wom-closeout-draft-reject"]';
const NOT_APPROVED = /could not be approved/i;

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

const view = (pendingDraft: Record<string, unknown> | null) => ({ ...IN_FORCE, pendingDraft });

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

const valueErrors = {
  type: 'urn:wrenchwell:problem:validation', title: 'Validation failed', status: 422, detail: 'One or more fields are invalid.',
  errors: { reopenWindowDays: ['The reopen window must be between 1 and 365 days.'], failureFieldsMax: ['Show between 1 and 10 failure fields.'] },
};

describe('FIX3_41 closeout settings: an approve 422 with value errors also shows a draft-specific failure message', () => {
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
    return { el: f.nativeElement as HTMLElement, http, settle };
  }

  const region = (el: HTMLElement) => el.querySelector('section[aria-labelledby="cs-draft-h"]') as HTMLElement | null;

  it('FIX3_41 GivenApprove422WithValueErrors_WhenApproved_ThenTheDraftRegionShowsCouldNotBeApproved', async () => {
    const { el, http, settle } = await open(view(draft()));
    expect(text(region(el)), 'precondition: no failure message before the approve').not.toMatch(NOT_APPROVED);
    button(region(el)!, /^Approve change$/)!.click();
    await settle();
    (await request(http, `${URL}/d-0001/approve`, 'POST')).flush(valueErrors, { status: 422, statusText: 'Unprocessable Entity' });
    await settle();
    expect(region(el), 'the pending draft region stays').not.toBeNull();
    expect(text(region(el)), 'a draft-specific failure message in the pending draft region').toMatch(NOT_APPROVED);
    // the field messages of FIX2_28 stay
    expect(text(el.querySelector('#cs-reopen-e'))).toBe('The reopen window must be between 1 and 365 days.');
    expect(text(el.querySelector('#cs-fields-e'))).toBe('Show between 1 and 10 failure fields.');
  });

  it('FIX3_41 sibling GivenReject422WithReasonError_WhenRejected_ThenNoCouldNotBeApprovedMessage (pin)', async () => {
    const { el, http, settle } = await open(view(draft()));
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
    expect(text(el.querySelector('#cs-draft-reason-e'))).toBe('Give a longer reason.');
    expect(text(region(el))).not.toMatch(NOT_APPROVED);
  });
});
