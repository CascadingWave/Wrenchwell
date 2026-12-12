import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { AccountPage } from './account';

// Run 2 Round C, C-02 on My account (scr-idn-account, Multi-factor section): passkeys are listed with label, added and
// last used; "Add a passkey" (with the name typed in the field labelled "Passkey name") asks POST
// /account/mfa/passkey/register/options, calls navigator.credentials.create (stubbed) and POSTs register/confirm with
// {challengeToken, attestation (base64url fields), label}; recovery codes returned by confirm are shown once; Remove asks
// for confirmation in a dialog before POST /account/mfa/{id}/remove.

beforeEach(() => {
  document.cookie = 'XSRF-TOKEN=spec; path=/';
});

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

function button(root: ParentNode, text: string): HTMLButtonElement | undefined {
  return [...root.querySelectorAll('button')].find((x) => x.textContent?.trim() === text) as HTMLButtonElement | undefined;
}

/** The input whose label starts with the given text (selectors follow the markup's labels). */
function byLabel(el: HTMLElement, text: string): HTMLInputElement | null {
  const label = [...el.querySelectorAll('label')].find((l) => l.textContent?.trim().startsWith(text));
  if (!label) return null;
  const id = label.getAttribute('for');
  return (id ? el.querySelector(`#${CSS.escape(id)}`) : label.querySelector('input')) as HTMLInputElement | null;
}

const bytes = (...b: number[]) => new Uint8Array(b).buffer;
const b64url = (buf: ArrayBuffer) => btoa(String.fromCharCode(...new Uint8Array(buf))).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');

const FACTORS = [
  { id: 'f-app', kind: 'authenticator_app', label: 'Authenticator app', enrolledAt: '2026-10-01T10:00:00Z', lastUsedAt: '2026-10-30T09:00:00Z' },
  { id: 'f-pk', kind: 'passkey', label: 'Work laptop', enrolledAt: '2026-10-20T10:00:00Z', lastUsedAt: '2026-10-31T08:00:00Z' },
];

@Component({ selector: 'ww-stub', template: '<p>home</p>' })
class Home {}

async function openAccount(factors: unknown[]): Promise<{ http: HttpTestingController; h: RouterTestingHarness; el: HTMLElement }> {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'account', component: AccountPage }, { path: '', component: Home }])],
  });
  const http = TestBed.inject(HttpTestingController);
  const h = await RouterTestingHarness.create();
  await h.navigateByUrl('/account');
  (await request(http, '/api/v1/account/sessions')).flush([]);
  (await request(http, '/api/v1/account/mfa')).flush(factors);
  await settle(h);
  return { http, h, el: h.routeNativeElement as HTMLElement };
}

const realCredentials = Object.getOwnPropertyDescriptor(navigator, 'credentials');

describe('C-02 passkeys on My account', () => {
  afterEach(() => {
    delete (window as unknown as Record<string, unknown>)['PublicKeyCredential'];
    if (realCredentials) Object.defineProperty(navigator, 'credentials', realCredentials);
    else delete (navigator as unknown as Record<string, unknown>)['credentials'];
    document.querySelectorAll('dialog, [role="dialog"], [role="alertdialog"]').forEach((d) => d.remove());
  });

  it('lists every factor with its label, added and last used (a passkey row included)', async () => {
    const { el } = await openAccount(FACTORS);
    const rows = [...el.querySelectorAll('table tbody tr')].map((r) => r.textContent ?? '');
    const pk = rows.find((r) => r.includes('Work laptop'));
    expect(pk).toBeDefined();
    const headers = [...el.querySelectorAll('table th')].map((t) => t.textContent?.trim() ?? '');
    expect(headers.some((t) => t.startsWith('Added'))).toBe(true);
    expect(headers.some((t) => t.startsWith('Last used'))).toBe(true);
    const cells = [...el.querySelectorAll('table tbody tr')].find((r) => r.textContent?.includes('Work laptop'))!.querySelectorAll('time');
    expect([...cells].map((t) => t.getAttribute('datetime'))).toEqual(['2026-10-20T10:00:00Z', '2026-10-31T08:00:00Z']);
  });

  it('Add a passkey: register options -> navigator.credentials.create -> confirm with the name; codes shown once when returned', async () => {
    const create = vi.fn(async (o: CredentialCreationOptions) => {
      const pk = o.publicKey!;
      expect(new Uint8Array(pk.challenge as ArrayBuffer)).toEqual(new Uint8Array([1, 2, 3]));
      expect(new Uint8Array(pk.user.id as ArrayBuffer)).toEqual(new Uint8Array([5, 6]));
      expect(pk.rp.id).toBe('localhost');
      expect(pk.excludeCredentials!.map((c) => [...new Uint8Array(c.id as ArrayBuffer)])).toEqual([[9, 8, 7]]);
      return {
        id: 'BAUG', rawId: bytes(4, 5, 6), type: 'public-key', authenticatorAttachment: 'platform',
        response: { attestationObject: bytes(160, 1), clientDataJSON: bytes(123, 125), getTransports: () => ['internal'] },
        getClientExtensionResults: () => ({}),
      };
    });
    (window as unknown as Record<string, unknown>)['PublicKeyCredential'] = function PublicKeyCredential() {};
    Object.defineProperty(navigator, 'credentials', { configurable: true, value: { create, get: vi.fn() } });
    const { http, h, el } = await openAccount([FACTORS[0]]);

    const name = byLabel(el, 'Passkey name');
    expect(name).not.toBeNull();
    name!.value = 'Phone';
    name!.dispatchEvent(new Event('input'));
    button(el, 'Add a passkey')!.click();
    (await request(http, '/api/v1/account/mfa/passkey/register/options', 'POST')).flush({
      options: { challenge: 'AQID', rp: { id: 'localhost', name: 'Wrenchwell' }, user: { id: 'BQY', name: 'pia@acme.test', displayName: 'Pia' },
        pubKeyCredParams: [{ type: 'public-key', alg: -7 }], excludeCredentials: [{ type: 'public-key', id: 'CQgH' }],
        authenticatorSelection: { userVerification: 'required', residentKey: 'discouraged' }, attestation: 'none', timeout: 60000 },
      challengeToken: 'reg-1',
    });
    const confirm = await request(http, '/api/v1/account/mfa/passkey/register/confirm', 'POST');
    expect(create).toHaveBeenCalledTimes(1);
    const body = confirm.request.body as { challengeToken: string; label: string; attestation: { id: string; rawId: string; type: string; response: Record<string, unknown> } };
    expect(body.challengeToken).toBe('reg-1');
    expect(body.label).toBe('Phone');
    expect(body.attestation.rawId).toBe(b64url(bytes(4, 5, 6)));
    expect(body.attestation.type).toBe('public-key');
    expect(body.attestation.response['attestationObject']).toBe(b64url(bytes(160, 1)));
    expect(body.attestation.response['clientDataJSON']).toBe(b64url(bytes(123, 125)));
    confirm.flush({ factorId: 'f-new', recoveryCodes: ['AAAA-BBBB', 'CCCC-DDDD'] });
    (await request(http, '/api/v1/account/sessions')).flush([]);
    (await request(http, '/api/v1/account/mfa')).flush([FACTORS[0], { id: 'f-new', kind: 'passkey', label: 'Phone', enrolledAt: '2026-11-01T10:00:00Z', lastUsedAt: null }]);
    await settle(h);
    expect(el.textContent).toContain('AAAA-BBBB');
    expect(el.textContent).toContain('CCCC-DDDD');
    expect(el.textContent).toContain('Phone');
  });

  it('Add a passkey with recoveryCodes null: no recovery codes section', async () => {
    (window as unknown as Record<string, unknown>)['PublicKeyCredential'] = function PublicKeyCredential() {};
    Object.defineProperty(navigator, 'credentials', { configurable: true, value: { get: vi.fn(), create: vi.fn(async () => ({
      id: 'BAUG', rawId: bytes(4, 5, 6), type: 'public-key', response: { attestationObject: bytes(1), clientDataJSON: bytes(2), getTransports: () => [] }, getClientExtensionResults: () => ({}),
    })) } });
    const { http, h, el } = await openAccount(FACTORS);
    const name = byLabel(el, 'Passkey name')!;
    name.value = 'Spare';
    name.dispatchEvent(new Event('input'));
    button(el, 'Add a passkey')!.click();
    (await request(http, '/api/v1/account/mfa/passkey/register/options', 'POST')).flush({ options: { challenge: 'AQID', rp: { id: 'localhost', name: 'W' }, user: { id: 'BQY', name: 'p', displayName: 'P' }, pubKeyCredParams: [] }, challengeToken: 'reg-2' });
    (await request(http, '/api/v1/account/mfa/passkey/register/confirm', 'POST')).flush({ factorId: 'f-2', recoveryCodes: null });
    (await request(http, '/api/v1/account/sessions')).flush([]);
    (await request(http, '/api/v1/account/mfa')).flush(FACTORS);
    await settle(h);
    expect(el.textContent).not.toContain('Recovery codes (shown once)');
  });

  it('Remove asks for confirmation first; confirming posts the remove route', async () => {
    const { http, h, el } = await openAccount(FACTORS);
    const row = [...el.querySelectorAll('table tbody tr')].find((r) => r.textContent?.includes('Work laptop'))!;
    button(row, 'Remove factor')!.click();
    await settle(h);
    http.expectNone('/api/v1/account/mfa/f-pk/remove');
    const dialog = document.querySelector('dialog[open], [role="dialog"], [role="alertdialog"]');
    expect(dialog).not.toBeNull();
    expect(dialog!.textContent).toContain('Work laptop');
    const ok = [...dialog!.querySelectorAll('button')].find((b) => /^Remove/.test(b.textContent?.trim() ?? ''));
    expect(ok).toBeDefined();
    ok!.click();
    await settle(h);
    (await request(http, '/api/v1/account/mfa/f-pk/remove', 'POST')).flush(null, { status: 204, statusText: 'No Content' });
  });

  it('the v1 "Passkeys are not available in this version" text does not appear', async () => {
    const { el } = await openAccount(FACTORS);
    expect(el.textContent).not.toContain('Passkeys are not available in this version');
  });
});
