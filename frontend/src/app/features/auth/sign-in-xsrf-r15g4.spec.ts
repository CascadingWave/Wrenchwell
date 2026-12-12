import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { SignInPage } from './sign-in';

// Run 15 Gate 4 (RG-7, F1732): on a freshly started server the sign-in page's first API answers (organization, SSO status)
// can arrive after the person presses Sign in. The XSRF-TOKEN cookie the POST must echo (D20) is then missing and the API
// refuses the sign-in with 403 and no message. The page now makes sure the cookie exists (one GET /auth/xsrf, as the
// emailed-link pages do, C-16) before POST /auth/sign-in; nothing extra is sent when the cookie is already there.

@Component({ selector: 'ww-stub', template: '<p>home</p>' })
class Home {}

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

function signInButton(el: HTMLElement): HTMLButtonElement {
  return [...el.querySelectorAll('button')].find((x) => x.textContent?.trim() === 'Sign in') as HTMLButtonElement;
}

function bed(): HttpTestingController {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      { path: 'sign-in', component: SignInPage },
      { path: '', component: Home },
    ])],
  });
  return TestBed.inject(HttpTestingController);
}

function clearXsrf(): void {
  document.cookie = 'XSRF-TOKEN=; expires=Thu, 01 Jan 1970 00:00:00 GMT; path=/';
}

describe('Run 15 G4 RG-7: sign-in makes sure the XSRF cookie exists before it posts', () => {
  afterEach(() => clearXsrf());

  it('with no cookie, GET /auth/xsrf is sent and answered before POST /auth/sign-in', async () => {
    clearXsrf();
    const http = bed();
    const h = await RouterTestingHarness.create();
    await h.navigateByUrl('/sign-in?org=acme');
    await settle(h);
    // the organization and SSO lookups stay unanswered: the cold-server case
    const el = h.routeNativeElement as HTMLElement;
    type(el, '#email', 'pia@acme.test');
    type(el, '#password', 'A-long-pass-123');
    signInButton(el).click();
    await settle(h);
    expect(http.match((r) => r.url === '/api/v1/auth/sign-in' && r.method === 'POST')).toHaveLength(0);
    const xsrf = await request(http, '/api/v1/auth/xsrf');
    document.cookie = 'XSRF-TOKEN=fresh; path=/';
    xsrf.flush(null, { status: 204, statusText: 'No Content' });
    const post = await request(http, '/api/v1/auth/sign-in', 'POST');
    expect(post.request.body).toMatchObject({ organization: 'acme', email: 'pia@acme.test' });
  });

  it('with the cookie already there, no /auth/xsrf request is sent (control)', async () => {
    document.cookie = 'XSRF-TOKEN=spec; path=/';
    const http = bed();
    const h = await RouterTestingHarness.create();
    await h.navigateByUrl('/sign-in?org=acme');
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    type(el, '#email', 'pia@acme.test');
    type(el, '#password', 'A-long-pass-123');
    signInButton(el).click();
    await request(http, '/api/v1/auth/sign-in', 'POST');
    expect(http.match((r) => r.url === '/api/v1/auth/xsrf')).toHaveLength(0);
  });
});
