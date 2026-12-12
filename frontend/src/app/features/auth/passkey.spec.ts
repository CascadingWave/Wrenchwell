import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { SignInPage } from './sign-in';

// Run 2 Round C, C-02: the second-factor step offers "Use a passkey" when the sign-in answer's methods include "passkey"
// AND the browser has WebAuthn (window.PublicKeyCredential); the click asks POST /auth/mfa/passkey/options {ticket}, calls
// navigator.credentials.get (stubbed here), then POST /auth/mfa/passkey/verify {ticket, challengeToken, assertion} with
// every binary field serialized base64url. A browser without WebAuthn gets the fallback text. The v1 text
// "Passkeys are not available in this version" never appears.

beforeEach(() => {
  document.cookie = 'XSRF-TOKEN=spec; path=/';
});

const NO_WEBAUTHN = 'This browser cannot use passkeys. Use your authenticator code or a recovery code.';
const ME = {
  user: { id: 'u1', name: 'Pia Passkey', email: 'pia@acme.test' }, organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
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

const bytes = (...b: number[]) => new Uint8Array(b).buffer;
const b64url = (buf: ArrayBuffer) => btoa(String.fromCharCode(...new Uint8Array(buf))).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');

@Component({ selector: 'ww-stub', template: '<p>home</p>' })
class Home {}

function bed(): HttpTestingController {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      { path: 'sign-in', component: SignInPage },
      { path: '', component: Home },
    ])],
  });
  return TestBed.inject(HttpTestingController);
}

/** Opens sign-in, enters the password, answers mfa_required with the given methods: the second-factor step is on screen. */
async function toSecondStep(http: HttpTestingController, methods: string[]): Promise<{ h: RouterTestingHarness; el: HTMLElement }> {
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl('/sign-in?org=acme');
  (await request(http, '/api/v1/auth/organization')).flush({ name: 'Acme Facilities' });
  (await request(http, '/api/v1/auth/sso/status')).flush({ enabled: false, allowLocalSignin: true, providerName: null });
  await nav;
  await settle(h);
  const el = h.routeNativeElement as HTMLElement;
  type(el, '#email', 'pia@acme.test');
  type(el, '#password', 'A-long-pass-123');
  button(el, 'Sign in')!.click();
  (await request(http, '/api/v1/auth/sign-in', 'POST')).flush({ status: 'mfa_required', ticket: 'mfa-t1', methods });
  await settle(h);
  expect(el.textContent).toContain('Enter authenticator code');
  return { h, el };
}

const realCredentials = Object.getOwnPropertyDescriptor(navigator, 'credentials');
function withWebAuthn(get: (o: CredentialRequestOptions) => Promise<unknown>): void {
  (window as unknown as Record<string, unknown>)['PublicKeyCredential'] = function PublicKeyCredential() {};
  Object.defineProperty(navigator, 'credentials', { configurable: true, value: { get, create: vi.fn() } });
}
function withoutWebAuthn(): void {
  delete (window as unknown as Record<string, unknown>)['PublicKeyCredential'];
  Object.defineProperty(navigator, 'credentials', { configurable: true, value: undefined });
}

describe('C-02 passkey as the second step (sign-in)', () => {
  afterEach(() => {
    delete (window as unknown as Record<string, unknown>)['PublicKeyCredential'];
    if (realCredentials) Object.defineProperty(navigator, 'credentials', realCredentials);
    else delete (navigator as unknown as Record<string, unknown>)['credentials'];
  });

  it('shows "Use a passkey" when methods include passkey and the browser has WebAuthn; never the v1 unavailable text', async () => {
    withWebAuthn(vi.fn());
    const http = bed();
    const { el } = await toSecondStep(http, ['totp', 'passkey', 'recovery']);
    expect(button(el, 'Use a passkey')).toBeDefined();
    expect(el.textContent).not.toContain('Passkeys are not available in this version');
    expect(el.textContent).not.toContain(NO_WEBAUTHN);
  });

  it('hides "Use a passkey" when methods have no passkey (WebAuthn present)', async () => {
    withWebAuthn(vi.fn());
    const http = bed();
    const { el } = await toSecondStep(http, ['totp', 'recovery']);
    expect(button(el, 'Use a passkey')).toBeUndefined();
    expect(el.textContent).not.toContain('Passkeys are not available in this version');
  });

  it('a browser without WebAuthn: no passkey button, the fallback text instead', async () => {
    withoutWebAuthn();
    const http = bed();
    const { el } = await toSecondStep(http, ['totp', 'passkey', 'recovery']);
    expect(button(el, 'Use a passkey')).toBeUndefined();
    expect(el.textContent).toContain(NO_WEBAUTHN);
    expect(el.textContent).not.toContain('Passkeys are not available in this version');
  });

  it('Use a passkey: options with the ticket, navigator.credentials.get with the challenge and allowed ids as bytes, verify with the base64url assertion, signed in', async () => {
    const get = vi.fn(async (o: CredentialRequestOptions) => {
      const pk = o.publicKey!;
      expect(new Uint8Array(pk.challenge as ArrayBuffer)).toEqual(new Uint8Array([1, 2, 3, 250]));
      expect(pk.rpId).toBe('localhost');
      expect(pk.userVerification).toBe('required');
      expect(pk.allowCredentials!.map((c) => [...new Uint8Array(c.id as ArrayBuffer)])).toEqual([[9, 8, 7]]);
      return {
        id: 'CQgH', rawId: bytes(9, 8, 7), type: 'public-key', authenticatorAttachment: 'platform',
        response: { authenticatorData: bytes(10, 11), clientDataJSON: bytes(123, 125), signature: bytes(48, 1, 255), userHandle: null },
        getClientExtensionResults: () => ({}),
      };
    });
    withWebAuthn(get);
    const http = bed();
    const { h, el } = await toSecondStep(http, ['totp', 'passkey']);
    button(el, 'Use a passkey')!.click();
    const opts = await request(http, '/api/v1/auth/mfa/passkey/options', 'POST');
    expect(opts.request.body).toEqual({ ticket: 'mfa-t1' });
    opts.flush({ options: { challenge: 'AQID-g', rpId: 'localhost', userVerification: 'required', timeout: 60000, allowCredentials: [{ type: 'public-key', id: 'CQgH' }] }, challengeToken: 'ct-1' });
    const verify = await request(http, '/api/v1/auth/mfa/passkey/verify', 'POST');
    expect(get).toHaveBeenCalledTimes(1);
    const body = verify.request.body as { ticket: string; challengeToken: string; assertion: { id: string; rawId: string; type: string; response: Record<string, string | null> } };
    expect(body.ticket).toBe('mfa-t1');
    expect(body.challengeToken).toBe('ct-1');
    expect(body.assertion.id).toBe('CQgH');
    expect(body.assertion.rawId).toBe(b64url(bytes(9, 8, 7)));
    expect(body.assertion.type).toBe('public-key');
    expect(body.assertion.response['authenticatorData']).toBe(b64url(bytes(10, 11)));
    expect(body.assertion.response['clientDataJSON']).toBe(b64url(bytes(123, 125)));
    expect(body.assertion.response['signature']).toBe(b64url(bytes(48, 1, 255)));
    expect(body.assertion.response['userHandle'] ?? null).toBeNull();
    verify.flush({ status: 'signed_in' });
    (await request(http, '/api/v1/auth/me')).flush(ME);
    await settle(h);
  });

  it('a refused passkey shows the neutral failure and stays on the second step', async () => {
    withWebAuthn(vi.fn(async () => ({
      id: 'CQgH', rawId: bytes(9, 8, 7), type: 'public-key',
      response: { authenticatorData: bytes(1), clientDataJSON: bytes(2), signature: bytes(3), userHandle: null }, getClientExtensionResults: () => ({}),
    })));
    const http = bed();
    const { h, el } = await toSecondStep(http, ['totp', 'passkey']);
    button(el, 'Use a passkey')!.click();
    (await request(http, '/api/v1/auth/mfa/passkey/options', 'POST')).flush({ options: { challenge: 'AQID', allowCredentials: [] }, challengeToken: 'ct' });
    (await request(http, '/api/v1/auth/mfa/passkey/verify', 'POST')).flush(
      { status: 'failed', ticket: 'mfa-t1', detail: 'We could not sign you in with those details. Check them and try again.' }, { status: 401, statusText: 'Unauthorized' });
    await settle(h);
    expect(el.textContent).toContain('We could not sign you in with those details. Check them and try again.');
    expect(el.textContent).toContain('Enter authenticator code');
    http.expectNone('/api/v1/auth/me');
  });
});
