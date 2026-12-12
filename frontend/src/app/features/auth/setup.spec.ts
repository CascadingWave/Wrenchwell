import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { CODES_SHOWN_KEY, InvitationPage, SignInPage, setupSteps } from './sign-in';

// Run 2 C-16: a page opened from an emailed link primes the XSRF cookie with GET /auth/xsrf only when the cookie is
// missing; these specs model a browser that already holds it, so the requests under test come first.
beforeEach(() => {
  document.cookie = 'XSRF-TOKEN=spec; path=/';
});

// UX1 Round B: first-time account setup as one 3-step flow (Standard 10.9: 1 Set name and password, 2 Enrol MFA,
// 3 Save recovery codes; contract B: enrolment ticket cookie, pending check, cancel; Orchestrator ruling 4).

const ME = {
  user: { id: 'u-new', name: 'Sam Setup', email: 'sam@acme.test' }, organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
  permissions: [], sites: [],
  session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
};

async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 100; i++) {
    const found = http.match((r) => r.url === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

function type(el: HTMLElement, selector: string, value: string): void {
  const input = el.querySelector(selector) as HTMLInputElement;
  input.value = value;
  input.dispatchEvent(new Event('input'));
}

function button(el: HTMLElement, text: string): HTMLButtonElement | undefined {
  return [...el.querySelectorAll('button')].find((x) => x.textContent?.trim() === text) as HTMLButtonElement | undefined;
}

const current = (el: HTMLElement) => el.querySelector('li.wz-step[aria-current="step"]')?.textContent ?? '';
const words = (el: HTMLElement) => [...el.querySelectorAll('li.wz-step .wz-word')].map((w) => w.textContent?.trim());

@Component({ selector: 'ww-stub', template: '<p>home</p>' })
class Home {}

function bed(): HttpTestingController {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      { path: 'sign-in', component: SignInPage },
      { path: 'invitation/:token', component: InvitationPage },
      { path: 'account', component: Home },
      { path: '', component: Home },
    ])],
  });
  return TestBed.inject(HttpTestingController);
}

/** Opens sign-in and answers the organization and SSO reads. */
async function openSignIn(http: HttpTestingController, url: string): Promise<RouterTestingHarness> {
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  (await request(http, '/api/v1/auth/organization')).flush({ name: 'Acme Facilities' });
  (await request(http, '/api/v1/auth/sso/status')).flush({ enabled: false, allowLocalSignin: true, providerName: null });
  await nav;
  return h;
}


/** F24: after a refresh at step 2 the page shows the sign-in form with the setup progress; signing in again continues at step 2. */
async function resumeToStep2(http: HttpTestingController, h: RouterTestingHarness): Promise<HTMLElement> {
  (await request(http, '/api/v1/auth/mfa/enrol/pending')).flush({ pending: true });
  await settle(h);
  const el = h.routeNativeElement as HTMLElement;
  expect(el.textContent).toContain('sign in with your password again to continue');
  expect(words(el)).toEqual(['Done', 'Current', 'Upcoming']);
  http.expectNone('/api/v1/auth/mfa/enrol/start');
  type(el, '#email', 'sam@acme.test');
  type(el, '#password', 'A-long-pass-123');
  button(el, 'Sign in')!.click();
  (await request(http, '/api/v1/auth/sign-in', 'POST')).flush({ status: 'mfa_enrolment_required', ticket: 't-2' });
  const start = await request(http, '/api/v1/auth/mfa/enrol/start', 'POST');
  expect(start.request.body).toEqual({ ticket: 't-2' });
  start.flush({ enrolmentId: 'e1', manualKey: 'ABCDEF', otpAuthUri: 'otpauth://x', qrSvg: '<svg></svg>' });
  await settle(h);
  return el;
}

describe('first-time setup steps (UX1 Round B)', () => {
  beforeEach(() => sessionStorage.removeItem(CODES_SHOWN_KEY));
  afterEach(() => sessionStorage.removeItem(CODES_SHOWN_KEY));

  it('the indicator states per step: 1 Current; 2 with 1 Done; 3 with 1-2 Done; Needs attention after a failed Next', () => {
    expect(setupSteps(1).map((s) => s.state)).toEqual(['current', 'upcoming', 'upcoming']);
    expect(setupSteps(2).map((s) => s.state)).toEqual(['done', 'current', 'upcoming']);
    expect(setupSteps(3).map((s) => s.state)).toEqual(['done', 'done', 'current']);
    expect(setupSteps(1, true).map((s) => s.state)).toEqual(['attention', 'upcoming', 'upcoming']);
    expect(setupSteps(1).map((s) => s.label)).toEqual(['Set name and password', 'Enrol MFA', 'Save recovery codes']);
  });

  it('step 1 (invitation): Set up your account, step 1 Current; Next checks the step at the fields and in the summary, then accepts, signs in and opens step 2 in sign-in', async () => {
    const http = bed();
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/invitation/tok-1');
    (await request(http, '/api/v1/auth/invitations/peek', 'POST')).flush({ organizationCode: 'acme', organizationName: 'Acme Facilities', email: 'sam@acme.test', fullName: 'Sam Setup', passwordMinLength: 12 });
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    expect(el.querySelector('h1')?.textContent).toBe('Set up your account');
    expect(el.textContent).toContain('You were invited to Acme Facilities as sam@acme.test.');
    expect(current(el)).toContain('Set name and password');
    expect(words(el)).toEqual(['Current', 'Upcoming', 'Upcoming']);
    expect((el.querySelector('#fn') as HTMLInputElement).value).toBe('Sam Setup');
    expect(button(el, 'Back')).toBeUndefined();

    type(el, '#fn', 'Sam Setup Jr');
    type(el, '#pw', 'A-long-pass-123');
    type(el, '#pw2', 'Different-123');
    button(el, 'Next')!.click();
    await settle(h);
    expect(el.querySelector('#pw2-e')?.textContent).toBe('The passwords do not match.');
    expect(el.querySelector('.wz-errsum li')?.textContent).toBe('Confirm new password: The passwords do not match.');
    expect(words(el)).toContain('Needs attention');
    expect(el.querySelectorAll('[role="alert"]').length).toBe(1);
    http.expectNone('/api/v1/auth/invitations/accept'); // Run 2 C-16: the token travels in POST bodies (peek, accept)

    type(el, '#pw2', 'A-long-pass-123');
    button(el, 'Next')!.click();
    const accept = await request(http, '/api/v1/auth/invitations/accept', 'POST');
    expect(accept.request.body).toEqual({ token: 'tok-1', password: 'A-long-pass-123', fullName: 'Sam Setup Jr' });
    accept.flush({});
    const signIn = await request(http, '/api/v1/auth/sign-in', 'POST');
    expect(signIn.request.body).toEqual({ organization: 'acme', email: 'sam@acme.test', password: 'A-long-pass-123' });
    signIn.flush({ status: 'mfa_enrolment_required', ticket: 't-1' });
    // F24 (Developer, CSE-UX1-01): sign-in opens at step 2 with the ticket handed over in navigation state (no cookie use)
    (await request(http, '/api/v1/auth/organization')).flush({ name: 'Acme Facilities' });
    (await request(http, '/api/v1/auth/sso/status')).flush({ enabled: false, allowLocalSignin: true, providerName: null });
    http.expectNone('/api/v1/auth/mfa/enrol/pending');
    const start = await request(http, '/api/v1/auth/mfa/enrol/start', 'POST');
    expect(start.request.body).toEqual({ ticket: 't-1' });
    start.flush({ enrolmentId: 'e1', manualKey: 'ABCDEF', otpAuthUri: 'otpauth://x', qrSvg: '<svg></svg>' });
    await settle(h);
    expect(TestBed.inject(Router).url).toBe('/sign-in?org=acme&setup=2');
    const s2 = h.routeNativeElement as HTMLElement;
    expect(s2.textContent).toContain('Your password is set.');
    expect(words(s2)).toEqual(['Done', 'Current', 'Upcoming']);
  });

  it('step 2 after a refresh (?setup=2, pending): the password is asked again (F24), then step 2; Verify code shows step 3 with no Back and sets the marker', async () => {
    const http = bed();
    const h = await openSignIn(http, '/sign-in?org=acme&setup=2');
    const el = await resumeToStep2(http, h);
    expect(el.querySelector('h1')?.textContent).toBe('Set up multi-factor sign-in');
    expect(current(el)).toContain('Enrol MFA');
    expect(el.querySelector('[data-testid="manual-key"]')?.textContent).toBe('ABCDEF');
    expect(el.querySelector('label[for="enrol-code"]')?.textContent).toContain('Verification code');
    expect(el.querySelector('li.wz-step button')).not.toBeNull(); // step 1 Done is a button (read-only step 1)

    type(el, '#enrol-code', '123456');
    button(el, 'Verify code')!.click();
    const confirm = await request(http, '/api/v1/auth/mfa/enrol/confirm', 'POST');
    expect(confirm.request.body).toEqual({ ticket: 't-2', enrolmentId: 'e1', code: '123456' });
    confirm.flush({ recoveryCodes: ['c1', 'c2', 'c3', 'c4', 'c5', 'c6', 'c7', 'c8', 'c9', 'c10'], signedIn: true });
    await settle(h);
    expect(el.querySelectorAll('[data-testid="recovery-codes"] li').length).toBe(10);
    expect(current(el)).toContain('Save recovery codes');
    expect(words(el)).toEqual(['Done', 'Done', 'Current']);
    expect(el.querySelectorAll('li.wz-step button').length).toBe(0);
    expect(button(el, 'Back')).toBeUndefined();
    expect(button(el, 'I have saved them')).toBeDefined();
    expect(sessionStorage.getItem(CODES_SHOWN_KEY)).toBe('1');
    expect(TestBed.inject(Router).url).toBe('/sign-in?org=acme&setup=3');

    button(el, 'I have saved them')!.click();
    (await request(http, '/api/v1/auth/me')).flush(ME);
    await settle(h);
    expect(sessionStorage.getItem(CODES_SHOWN_KEY)).toBeNull();
    expect(TestBed.inject(Router).url).toBe('/');
  });

  it('review M3: entering step 3 focuses its heading and announces "Step 3 of 3: Save recovery codes"', async () => {
    const http = bed();
    const h = await openSignIn(http, '/sign-in?org=acme&setup=2');
    const el = await resumeToStep2(http, h);
    document.body.appendChild(el); // focus needs the page in the document
    type(el, '#enrol-code', '123456');
    button(el, 'Verify code')!.click();
    (await request(http, '/api/v1/auth/mfa/enrol/confirm', 'POST')).flush({ recoveryCodes: ['c1', 'c2'], signedIn: true });
    await settle(h);
    await settle(h);
    expect(document.activeElement?.id).toBe('wz-step-h');
    expect(document.activeElement?.textContent).toContain('Save recovery codes');
    expect(el.querySelector('.su-live')?.getAttribute('aria-live')).toBe('polite');
    expect(el.querySelector('.su-live')?.textContent?.trim()).toBe('Step 3 of 3: Save recovery codes');
    el.remove();
  });

  it('a wrong code: the error at the field and in the summary; step 2 needs attention', async () => {
    const http = bed();
    const h = await openSignIn(http, '/sign-in?org=acme&setup=2');
    const el = await resumeToStep2(http, h);
    type(el, '#enrol-code', '000000');
    button(el, 'Verify code')!.click();
    (await request(http, '/api/v1/auth/mfa/enrol/confirm', 'POST')).flush(
      { type: 'x', title: 'Validation', status: 422, detail: 'Invalid', errors: { code: ['The code was not accepted.'] } }, { status: 422, statusText: 'Unprocessable' });
    await settle(h);
    expect(el.querySelector('#enrol-code-e')?.textContent).toBe('The code was not accepted.');
    expect(el.querySelector('.wz-errsum li')?.textContent).toBe('Verification code: The code was not accepted.');
    expect(words(el)).toContain('Needs attention');
    expect(sessionStorage.getItem(CODES_SHOWN_KEY)).toBeNull();
  });

  it('Cancel at step 2 = Sign out: ends the pending enrolment and shows the credentials form', async () => {
    const http = bed();
    const h = await openSignIn(http, '/sign-in?org=acme&setup=2');
    const el = await resumeToStep2(http, h);
    button(el, 'Cancel')!.click();
    (await request(http, '/api/v1/auth/mfa/enrol/cancel', 'POST')).flush(null, { status: 204, statusText: 'No Content' });
    await settle(h);
    expect(el.querySelector('#email')).not.toBeNull();
    expect(el.querySelector('li.wz-step')).toBeNull();
    expect(TestBed.inject(Router).url).toBe('/sign-in?org=acme');
  });

  it('?setup=2 with no pending enrolment shows the credentials form', async () => {
    const http = bed();
    const h = await openSignIn(http, '/sign-in?org=acme&setup=2');
    (await request(http, '/api/v1/auth/mfa/enrol/pending')).flush({ pending: false });
    await settle(h);
    expect((h.routeNativeElement as HTMLElement).querySelector('#email')).not.toBeNull();
    http.expectNone('/api/v1/auth/mfa/enrol/start');
  });

  it('plain /sign-in never checks for a pending enrolment (the credentials form, as in Run 1)', async () => {
    const http = bed();
    const h = await openSignIn(http, '/sign-in?org=acme');
    await settle(h);
    expect((h.routeNativeElement as HTMLElement).querySelector('#email')).not.toBeNull();
    http.expectNone('/api/v1/auth/mfa/enrol/pending');
  });

  it('a refresh at step 3 (marker and a session): the codes are not shown again; the page says why and links to My account', async () => {
    const http = bed();
    sessionStorage.setItem(CODES_SHOWN_KEY, '1');
    const h = await openSignIn(http, '/sign-in?org=acme&setup=3');
    (await request(http, '/api/v1/auth/me')).flush(ME);
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    expect(el.textContent).toContain('Your recovery codes were shown once. To make new ones, remove and add your authenticator in My account.');
    expect(el.querySelector('a[href="/account"]')).not.toBeNull();
    expect(el.querySelector('[data-testid="recovery-codes"]')).toBeNull();
    expect(current(el)).toContain('Save recovery codes');
    expect(button(el, 'Back')).toBeUndefined();
  });

  it('a marker without a session is dropped and the credentials form shows', async () => {
    const http = bed();
    sessionStorage.setItem(CODES_SHOWN_KEY, '1');
    const h = await openSignIn(http, '/sign-in?org=acme&setup=3');
    (await request(http, '/api/v1/auth/me')).flush({ type: 'x', title: 'Unauthorized', status: 401, detail: 'Sign in.' }, { status: 401, statusText: 'Unauthorized' });
    await settle(h);
    expect((h.routeNativeElement as HTMLElement).querySelector('#email')).not.toBeNull();
    expect(sessionStorage.getItem(CODES_SHOWN_KEY)).toBeNull();
  });
});
