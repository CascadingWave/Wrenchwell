import { Component } from '@angular/core';
import { Location } from '@angular/common';
import { TestBed } from '@angular/core/testing';
import { HttpInterceptorFn, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { InvitationPage } from './sign-in';
import { identityPublicRoutes } from '../identity/identity.routes';

// Run 2 C-16: a page opened from an emailed link primes the XSRF cookie with GET /auth/xsrf only when the cookie is
// missing; these specs model a browser that already holds it, so the requests under test come first.
beforeEach(() => {
  document.cookie = 'XSRF-TOKEN=spec; path=/';
});

/**
 * Run 2 Round A, C-16 (tokens out of URL paths), the pages. The invitation page and the password-reset page take the
 * token from the fragment (or from the old path form), clean the address bar with Location.replaceState BEFORE the first
 * HTTP request, and send the token only in a POST body (POST /auth/invitations/peek|accept,
 * POST /auth/password-reset/peek|complete). Nothing holding the token is written to session or local storage.
 * A page opened with no token says "This link needs to be opened again from your email." and calls nothing.
 *
 * Routes here: /invitation and /invitation/:token both show InvitationPage (the app must add the bare /invitation
 * route); /password-reset uses the app's own identityPublicRoutes children, so the fragment form reaching the
 * complete page is part of what is tested.
 */
const NEEDS_EMAIL = 'This link needs to be opened again from your email.';
const VIEW = { organizationCode: 'acme', organizationName: 'Acme Facilities', email: 'sam@acme.test', fullName: 'Sam Setup', passwordMinLength: 12 };
const PEEK_RESET = { organizationName: 'Acme Facilities', expiresAt: '2026-10-30T15:00:00Z', passwordMinLength: 12 };

@Component({ selector: 'ww-stub', template: '<p>home</p>' })
class Home {}

/** The order of address-bar cleaning and HTTP calls, as the page performed them. */
let log: string[] = [];
const recordHttp: HttpInterceptorFn = (req, next) => {
  log.push(`http:${req.method} ${req.url}`);
  return next(req);
};

function bed(): HttpTestingController {
  log = [];
  TestBed.configureTestingModule({
    providers: [provideHttpClient(withInterceptors([recordHttp])), provideHttpClientTesting(), provideRouter([
      { path: 'invitation', component: InvitationPage },
      { path: 'invitation/:token', component: InvitationPage },
      { path: 'password-reset', children: identityPublicRoutes },
      { path: 'sign-in', component: Home },
      { path: '', component: Home },
    ])],
  });
  const loc = TestBed.inject(Location);
  const real = loc.replaceState.bind(loc);
  vi.spyOn(loc, 'replaceState').mockImplementation((path: string, query?: string, state?: unknown) => {
    log.push(`replace:${path}${query ? '?' + query : ''}`);
    real(path, query, state);
  });
  return TestBed.inject(HttpTestingController);
}

async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 100; i++) {
    const found = http.match((r) => r.url === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}; seen: ${log.join(', ')}`);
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
  input.dispatchEvent(new Event('change'));
}

function button(el: HTMLElement, text: string): HTMLButtonElement {
  const b = [...el.querySelectorAll('button')].find((x) => x.textContent?.trim() === text) as HTMLButtonElement | undefined;
  if (!b) throw new Error(`no button "${text}"`);
  return b;
}

/** Opens the URL as the browser would: the address bar already holds it when the app starts routing. */
async function open(url: string): Promise<RouterTestingHarness> {
  history.replaceState(null, '', url);
  const h = await RouterTestingHarness.create();
  void h.navigateByUrl(url);
  return h;
}

function cleanedBeforeFirstHttp(path: string): void {
  const cleaned = log.indexOf(`replace:${path}`);
  const firstHttp = log.findIndex((l) => l.startsWith('http:'));
  expect(cleaned, `Location.replaceState('${path}') was not called; order: ${log.join(', ')}`).toBeGreaterThanOrEqual(0);
  expect(firstHttp, 'an HTTP request was expected').toBeGreaterThanOrEqual(0);
  expect(cleaned, `the address bar must be cleaned before the first request; order: ${log.join(', ')}`).toBeLessThan(firstHttp);
}

function storageHolds(fragment: string): string[] {
  const hits: string[] = [];
  for (const store of [sessionStorage, localStorage]) {
    for (let i = 0; i < store.length; i++) {
      const k = store.key(i)!;
      if (k.includes(fragment) || (store.getItem(k) ?? '').includes(fragment)) hits.push(k);
    }
  }
  return hits;
}

function addressHasNoToken(token: string): void {
  const loc = TestBed.inject(Location);
  expect(loc.path(true)).not.toContain('#');
  expect(loc.path(true)).not.toContain(token);
  expect(window.location.href).not.toContain(token);
}

describe('C-16 invitation page: token from the fragment, sent only in a POST body', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    history.replaceState(null, '', '/');
  });

  it('C16_AC1_GivenInvitationHash_WhenOpened_ThenAddressCleanedFirstThenPeekPostAndAcceptPostWithBodyToken', async () => {
    const http = bed();
    const token = '0123456789abcdef0123456789abcdef.tokSecretInv1';
    const h = await open(`/invitation#${token}`);
    const peek = await request(http, '/api/v1/auth/invitations/peek', 'POST');
    expect(peek.request.body).toEqual({ token });
    peek.flush(VIEW);
    await settle(h);
    cleanedBeforeFirstHttp('/invitation');
    expect(log.filter((l) => l.startsWith('http:') && l.includes(token))).toEqual([]); // never in a URL
    addressHasNoToken(token);

    const el = h.routeNativeElement as HTMLElement;
    expect(el.textContent).toContain('You were invited to Acme Facilities as sam@acme.test.');
    type(el, '#pw', 'A-long-pass-123');
    type(el, '#pw2', 'A-long-pass-123');
    button(el, 'Next').click();
    const accept = await request(http, '/api/v1/auth/invitations/accept', 'POST');
    expect(accept.request.body).toEqual({ token, password: 'A-long-pass-123', fullName: 'Sam Setup' });
    accept.flush({ accepted: true });
    await settle(h);
    expect(storageHolds(token)).toEqual([]);
    expect(storageHolds('tokSecretInv1')).toEqual([]);
  });

  it('C16_AC1_GivenNoHashAndNoPathToken_WhenOpened_ThenNeedsEmailStateAndNoRequest', async () => {
    const http = bed();
    const h = await open('/invitation');
    await settle(h);
    expect((h.routeNativeElement as HTMLElement).textContent).toContain(NEEDS_EMAIL);
    expect(http.match((r) => r.url.startsWith('/api/v1/auth/invitations'))).toEqual([]);
  });

  it('C16_AC1_GivenOldPathForm_WhenOpened_ThenAddressCleanedToInvitationThenPeekPost', async () => {
    const http = bed();
    const h = await open('/invitation/tok-1');
    const peek = await request(http, '/api/v1/auth/invitations/peek', 'POST');
    expect(peek.request.body).toEqual({ token: 'tok-1' });
    peek.flush(VIEW);
    await settle(h);
    cleanedBeforeFirstHttp('/invitation');
    expect(http.match((r) => r.url === '/api/v1/auth/invitations/tok-1')).toEqual([]);
    addressHasNoToken('tok-1');
    expect((h.routeNativeElement as HTMLElement).querySelector('#pw')).not.toBeNull();
  });
});

describe('C-16 password reset page: token from the fragment, sent only in a POST body', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    history.replaceState(null, '', '/');
  });

  it('C16_AC1_GivenResetHash_WhenOpened_ThenAddressCleanedFirstThenPeekPostAndCompletePostWithBodyToken', async () => {
    const http = bed();
    const token = '0123456789abcdef0123456789abcdef.tokSecretRst1';
    const h = await open(`/password-reset#${token}`);
    const peek = await request(http, '/api/v1/auth/password-reset/peek', 'POST');
    expect(peek.request.body).toEqual({ token });
    peek.flush(PEEK_RESET);
    await settle(h);
    cleanedBeforeFirstHttp('/password-reset');
    expect(log.filter((l) => l.startsWith('http:') && l.includes(token))).toEqual([]);
    addressHasNoToken(token);

    const el = h.routeNativeElement as HTMLElement;
    expect(el.textContent).toContain('At least 12 characters');
    type(el, '#rs-pw', 'a-much-better-passphrase');
    type(el, '#rs-pw2', 'a-much-better-passphrase');
    button(el, 'Set new password').click();
    const complete = await request(http, '/api/v1/auth/password-reset/complete', 'POST');
    expect(complete.request.body).toEqual({ token, password: 'a-much-better-passphrase' });
    complete.flush({ reset: true });
    await settle(h);
    expect(storageHolds(token)).toEqual([]);
    expect(storageHolds('tokSecretRst1')).toEqual([]);
  });

  it('C16_AC1_GivenOldResetPathForm_WhenOpened_ThenAddressCleanedThenPeekPost', async () => {
    const http = bed();
    const h = await open('/password-reset/tok.abc');
    const peek = await request(http, '/api/v1/auth/password-reset/peek', 'POST');
    expect(peek.request.body).toEqual({ token: 'tok.abc' });
    peek.flush(PEEK_RESET);
    await settle(h);
    cleanedBeforeFirstHttp('/password-reset');
    expect(http.match((r) => r.url === '/api/v1/auth/password-reset/tok.abc')).toEqual([]);
    addressHasNoToken('tok.abc');
  });
});

describe('RF1-03 a malformed fragment never stays in the address', () => {
  // A browser cannot open these pages with '#abc%': Angular's DefaultUrlSerializer decodes the fragment, throws URIError, and its
  // malformedUri handling navigates to '/' and replaces the address. So the page (and its cleanAddress) never runs here; the
  // 'replace:/invitation' / 'replace:/password-reset' and "needs your email" expectations of the first version were dropped.
  // What is asserted is the security property: the token-looking fragment is gone from the address, and no token request was made.
  // The address is read through Angular's Location: TestBed runs the router on a mocked platform location, so the router's replace
  // to '/' does not reach window.location here (the open() helper wrote the URL there itself); in a browser it does.
  afterEach(() => {
    vi.restoreAllMocks();
    history.replaceState(null, '', '/');
  });

  it('RF1_03_GivenMalformedInvitationFragment_WhenOpened_ThenAddressHasNoFragmentAndNoTokenRequest', async () => {
    const http = bed();
    const h = await open('/invitation#abc%');
    await settle(h);
    expect(TestBed.inject(Location).path(true)).not.toContain('#');
    expect(TestBed.inject(Location).path(true)).not.toContain('abc%');
    expect(http.match((r) => r.url.startsWith('/api/v1/auth/invitations'))).toEqual([]);
  });

  it('RF1_03_GivenMalformedResetFragment_WhenOpened_ThenAddressHasNoFragmentAndNoTokenRequest', async () => {
    const http = bed();
    const h = await open('/password-reset#abc%');
    await settle(h);
    expect(TestBed.inject(Location).path(true)).not.toContain('#');
    expect(TestBed.inject(Location).path(true)).not.toContain('abc%');
    expect(http.match((r) => r.url.startsWith('/api/v1/auth/password-reset'))).toEqual([]);
  });
});
