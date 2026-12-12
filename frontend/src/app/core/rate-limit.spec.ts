import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Api, ApiError, Problem } from './api';
import { StateBanner } from '../shell/ui';
import { SignInPage } from '../features/auth/sign-in';

/**
 * Run 2 Round A, C-14 (credential rate limiting), frontend: a 429 is its own kind ('rate-limited') with the wait taken
 * from Retry-After (seconds or an HTTP date; missing or unreadable -> 60), the Api client hands the header to ApiError,
 * the shared state banner says how long to wait and holds its retry button until the wait is over, and the sign-in page
 * shows the same sentence instead of the generic failure.
 *
 * Contract: ApiError gains a 4th constructor parameter `retryAfter?: string | null` (the raw header) and a
 * `retryAfterSeconds` property. Until it exists the constructor and the property are reached through a loose type, so
 * this file compiles and the tests fail at run time (red), not at build time.
 */
type LooseApiError = ApiError & { retryAfterSeconds?: number };
const ApiErrorCtor = ApiError as unknown as new (status: number, problem: Problem | null, body: unknown, retryAfter?: string | null) => LooseApiError;

const RATE_PROBLEM: Problem = { type: 'urn:wrenchwell:problem:rate-limited', title: 'Too many attempts', status: 429, detail: 'Too many attempts.' };
const GOING_TOO_FAST_20 = 'You are going too fast. Try again in 20 seconds.';

function rateLimited(retryAfter: string | null | undefined): LooseApiError {
  return new ApiErrorCtor(429, RATE_PROBLEM, RATE_PROBLEM, retryAfter);
}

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

describe('C-14 rate-limited answers (ApiError)', () => {
  it('C14_AC5_Given429WithRetryAfterSeconds_WhenClassified_ThenKindRateLimitedAndSecondsParsed', () => {
    const e = rateLimited('20');
    expect(e.kind as string).toBe('rate-limited');
    expect(e.retryAfterSeconds).toBe(20);
  });

  it('C14_AC5_Given429WithRetryAfterHttpDate_WhenClassified_ThenSecondsUntilThatTime', () => {
    const date = new Date(Date.now() + 30_000).toUTCString();
    const e = rateLimited(date);
    expect(e.kind as string).toBe('rate-limited');
    expect(e.retryAfterSeconds).toBeGreaterThanOrEqual(28);
    expect(e.retryAfterSeconds).toBeLessThanOrEqual(31);
  });

  it('C14_AC5_Given429WithoutOrWithUnreadableRetryAfter_WhenClassified_ThenSixtySeconds', () => {
    expect(rateLimited(null).retryAfterSeconds).toBe(60);
    expect(rateLimited(undefined).retryAfterSeconds).toBe(60);
    expect(rateLimited('soon').retryAfterSeconds).toBe(60);
    expect(rateLimited('').retryAfterSeconds).toBe(60);
  });

  it('C14_AC5_GivenOtherStatuses_WhenClassified_ThenKindsUnchanged', () => {
    // control: the existing kinds keep their meaning
    expect(new ApiError(412, null, null).kind).toBe('conflict');
    expect(new ApiError(503, null, null).kind).toBe('unavailable');
    expect(new ApiError(500, null, null).kind).toBe('error');
  });
});

describe('C-14 Api client passes Retry-After', () => {
  it('C14_AC5_GivenServerAnswers429WithRetryAfter_WhenApiPosts_ThenApiErrorCarriesTheWait', async () => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    const http = TestBed.inject(HttpTestingController);
    const api = TestBed.inject(Api);
    const call = api.post('/auth/sign-in', { organization: 'acme', email: 'a@acme.test', password: 'x' }).then(
      () => null,
      (e: unknown) => e as LooseApiError,
    );
    http.expectOne('/api/v1/auth/sign-in').flush(RATE_PROBLEM, { status: 429, statusText: 'Too Many Requests', headers: { 'Retry-After': '20' } });
    const err = await call;
    expect(err).toBeInstanceOf(ApiError);
    expect(err!.kind as string).toBe('rate-limited');
    expect(err!.retryAfterSeconds).toBe(20);
  });
});

describe('C-14 shared rate-limited notice (ww-state)', () => {
  afterEach(() => vi.useRealTimers());

  it('C14_AC5_GivenRateLimitedError_WhenShown_ThenStatusSaysWaitAndRetryHeldUntilZero', () => {
    vi.useFakeTimers();
    TestBed.configureTestingModule({});
    const f = TestBed.createComponent(StateBanner);
    f.componentRef.setInput('error', rateLimited('20'));
    f.detectChanges();
    const el = f.nativeElement as HTMLElement;
    const status = el.querySelector('[role="status"]');
    expect(status).not.toBeNull();
    expect(status!.textContent).toContain(GOING_TOO_FAST_20);
    const retry = el.querySelector('button') as HTMLButtonElement | null;
    expect(retry).not.toBeNull();
    expect(retry!.disabled).toBe(true);

    vi.advanceTimersByTime(10_000);
    f.detectChanges();
    expect((el.querySelector('button') as HTMLButtonElement).disabled).toBe(true); // still counting down

    vi.advanceTimersByTime(10_000);
    f.detectChanges();
    expect((el.querySelector('button') as HTMLButtonElement).disabled).toBe(false); // the wait is over
  });
});

@Component({ selector: 'ww-stub', template: '<p>home</p>' })
class Home {}

describe('C-14 sign-in page on 429', () => {
  it('C14_AC5_GivenSignInAnswers429RetryAfter20_WhenSubmitted_ThenPageSaysGoingTooFastNotGenericFailure', async () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'sign-in', component: SignInPage }, { path: '', component: Home }])],
    });
    const http = TestBed.inject(HttpTestingController);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/sign-in?org=acme');
    (await request(http, '/api/v1/auth/organization')).flush({ name: 'Acme Facilities' });
    (await request(http, '/api/v1/auth/sso/status')).flush({ enabled: false, allowLocalSignin: true, providerName: null });
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    for (const [sel, v] of [['#email', 'ada@acme.test'], ['#password', 'A-long-pass-123']]) {
      const input = el.querySelector(sel) as HTMLInputElement;
      input.value = v;
      input.dispatchEvent(new Event('input'));
    }
    ([...el.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Sign in') as HTMLButtonElement).click();
    // Run 16 (disclosed amendment, F1842): since Run 15 G4 (F1732) the page primes the XSRF cookie with GET /auth/xsrf when it is absent
    // when the XSRF-TOKEN cookie is absent (another spec in the same jsdom may have set it) before the POST; answer it when it is sent
    let post: TestRequest | undefined;
    for (let i = 0; i < 100 && !post; i++) {
      for (const x of http.match((r) => r.url === '/api/v1/auth/xsrf' && r.method === 'GET')) x.flush({});
      post = http.match((r) => r.url === '/api/v1/auth/sign-in' && r.method === 'POST')[0];
      if (!post) await new Promise((r) => setTimeout(r, 0));
    }
    if (!post) throw new Error('no POST request to /api/v1/auth/sign-in');
    post.flush(RATE_PROBLEM, { status: 429, statusText: 'Too Many Requests', headers: { 'Retry-After': '20' } });
    await settle(h);
    expect(el.textContent).toContain(GOING_TOO_FAST_20);
    expect(el.textContent).not.toContain('Too many attempts.');
  });
});
