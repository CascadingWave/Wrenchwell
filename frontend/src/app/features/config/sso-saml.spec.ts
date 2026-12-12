import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { SignInPage } from '../auth/sign-in';
import { SSO_REDIRECT } from './common';
import { SsoProvidersPage } from './sso';

// Run 2 Round D, C-01 (Identity addendum 2.2, 2.5, 2.6): the provider screen ref-idn-idp-config (/admin/sso, form data-ww-form
// "sso-save", the key on disk, unchanged) offers a protocol choice "OpenID Connect" / "SAML 2.0". With SAML chosen it shows an
// "IdP metadata" textarea and a "Read metadata" button that POSTs /api/v1/identity-providers/saml/parse-metadata {metadataXml}
// and fills the IdP entityID and SSO URL fields and shows the certificate fingerprints read-only; Save POSTs
// /api/v1/identity-providers with protocol "saml2". Editing a SAML provider shows the SP block (ACS URL, SP entityID) read-only
// from GET /api/v1/identity-providers/{id}/saml-sp-info. The sign-in page shows "Sign in with <name>" for an enabled provider and
// the neutral SAML failure texts for sso=refused and sso=failed.

const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };
const FP = '3a:5f:00:11:22:33:44:55:66:77:88:99:aa:bb:cc:dd:ee:ff:00:11:22:33:44:55:66:77:88:99:aa:bb:cc:dd';
const METADATA = '<md:EntityDescriptor xmlns:md="urn:oasis:names:tc:SAML:2.0:metadata" entityID="https://idp.qa.test/saml"></md:EntityDescriptor>';
const PREVIEW = {
  entityId: 'https://idp.qa.test/saml', ssoUrl: 'https://idp.qa.test/sso',
  certificates: [{ fingerprintSha256: FP, notAfter: '2028-11-02T00:00:00Z' }], nameIdFormats: ['urn:oasis:names:tc:SAML:2.0:nameid-format:persistent'],
};
const SAML_ROW = {
  id: 'p-saml', name: 'Contoso SAML', protocol: 'saml2', issuer: 'https://idp.qa.test/saml', authorizationEndpoint: 'https://idp.qa.test/sso', tokenEndpoint: '',
  jwksUri: '', clientId: 'https://ww.example.test/saml/acme', secretSet: true, scopes: '', emailClaim: 'email', linkByVerifiedEmail: true, enabled: false,
  allowLocalSignin: true, rowVersion: 3, updatedAt: '2026-11-01T10:00:00Z', samlMetadataXml: METADATA, samlNameIdFormat: 'urn:oasis:names:tc:SAML:2.0:nameid-format:persistent',
  samlClockSkewSeconds: 120, samlCertificates: [{ fingerprintSha256: FP, notAfter: '2028-11-02T00:00:00Z' }],
};
const SP_INFO = { acsUrl: 'https://ww.example.test/api/v1/auth/sso/saml/acs', spEntityId: 'https://ww.example.test/saml/acme', metadataUrl: '/api/v1/auth/sso/saml/metadata?org=acme' };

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

/** The control whose label starts with the given text (selectors follow the markup's labels). */
function byLabel<T extends HTMLElement = HTMLInputElement>(el: HTMLElement, text: string): T | null {
  const label = [...el.querySelectorAll('label')].find((l) => l.textContent?.trim().startsWith(text));
  if (!label) return null;
  const id = label.getAttribute('for');
  return (id ? el.querySelector(`#${CSS.escape(id)}`) : label.querySelector('input, textarea, select')) as T | null;
}

function type(control: HTMLInputElement | HTMLTextAreaElement, value: string): void {
  control.value = value;
  control.dispatchEvent(new Event('input'));
  control.dispatchEvent(new Event('change'));
}

/** The protocol choice: a radio labelled with the protocol name, or a select with an option of that text. */
function chooseProtocol(el: HTMLElement, label: 'SAML 2.0' | 'OpenID Connect'): void {
  const radio = byLabel(el, label);
  if (radio && radio.type === 'radio') {
    radio.click();
    radio.dispatchEvent(new Event('change'));
    return;
  }
  const select = [...el.querySelectorAll('select')].find((s) => [...s.options].some((o) => o.textContent?.trim() === label));
  if (!select) throw new Error(`no protocol choice "${label}" (radio or select option)`);
  select.value = [...select.options].find((o) => o.textContent?.trim() === label)!.value;
  select.dispatchEvent(new Event('change'));
}

function protocolOptions(el: HTMLElement): string[] {
  const radios = [...el.querySelectorAll('input[type="radio"]')].map((r) => el.querySelector(`label[for="${r.id}"]`)?.textContent?.trim() ?? '');
  const options = [...el.querySelectorAll('select option')].map((o) => o.textContent?.trim() ?? '');
  return [...radios, ...options].filter((t) => t === 'SAML 2.0' || t === 'OpenID Connect');
}

/** Text that is visible on the page but not inside an editable control. */
function readOnlyText(el: HTMLElement, value: string): boolean {
  const editable = [...el.querySelectorAll('input, textarea')].some((c) => (c as HTMLInputElement).value?.includes(value) && !(c as HTMLInputElement).readOnly && !(c as HTMLInputElement).disabled);
  const shown = (el.textContent ?? '').includes(value) || [...el.querySelectorAll('input[readonly], textarea[readonly]')].some((c) => (c as HTMLInputElement).value.includes(value));
  return shown && !editable;
}

async function openProviders(rows: unknown[]): Promise<{ http: HttpTestingController; h: RouterTestingHarness; el: HTMLElement }> {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'admin/sso', component: SsoProvidersPage }])],
  });
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' }, organization: ORG, permissions: ['organization.view', 'organization.administer'], sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  } as never);
  const http = TestBed.inject(HttpTestingController);
  const h = await RouterTestingHarness.create();
  await h.navigateByUrl('/admin/sso');
  (await request(http, '/api/v1/identity-providers')).flush(rows);
  await settle(h);
  return { http, h, el: h.routeNativeElement as HTMLElement };
}

describe('C-01 SAML 2.0 on the single sign-on provider screen (ref-idn-idp-config)', () => {
  it('offers OpenID Connect and SAML 2.0, and no longer says SAML is not available', async () => {
    const { h, el } = await openProviders([]);
    expect(el.textContent).not.toContain('SAML 2.0 is not available');
    button(el, 'Add provider')!.click();
    await settle(h);
    expect(el.querySelector('form[data-ww-form="sso-save"]')).not.toBeNull();
    expect(protocolOptions(el).sort()).toEqual(['OpenID Connect', 'SAML 2.0']);
  });

  it('with SAML chosen, "Read metadata" previews the IdP entityID, SSO URL and certificate fingerprints, saving nothing', async () => {
    const { http, h, el } = await openProviders([]);
    button(el, 'Add provider')!.click();
    await settle(h);
    chooseProtocol(el, 'SAML 2.0');
    await settle(h);
    const meta = byLabel<HTMLTextAreaElement>(el, 'IdP metadata');
    expect(meta?.tagName).toBe('TEXTAREA');
    type(meta!, METADATA);
    await settle(h);
    button(el, 'Read metadata')!.click();
    const parse = await request(http, '/api/v1/identity-providers/saml/parse-metadata', 'POST');
    expect(parse.request.body).toEqual({ metadataXml: METADATA });
    parse.flush(PREVIEW);
    await settle(h);
    expect(byLabel(el, 'IdP entityID')?.value).toBe('https://idp.qa.test/saml');
    expect(byLabel(el, 'SSO URL')?.value).toBe('https://idp.qa.test/sso');
    expect(readOnlyText(el, FP)).toBe(true);
    // the preview saves nothing
    expect(http.match((r) => r.url === '/api/v1/identity-providers' && r.method === 'POST')).toHaveLength(0);
  });

  it('Save sends protocol saml2 with the metadata, entityID and SSO URL', async () => {
    const { http, h, el } = await openProviders([]);
    button(el, 'Add provider')!.click();
    await settle(h);
    chooseProtocol(el, 'SAML 2.0');
    await settle(h);
    type(byLabel(el, 'Name')!, 'Contoso SAML');
    type(byLabel<HTMLTextAreaElement>(el, 'IdP metadata')!, METADATA);
    await settle(h);
    button(el, 'Read metadata')!.click();
    (await request(http, '/api/v1/identity-providers/saml/parse-metadata', 'POST')).flush(PREVIEW);
    await settle(h);
    (el.querySelector('form[data-ww-form="sso-save"]') as HTMLFormElement).dispatchEvent(new Event('submit'));
    await settle(h);
    const save = await request(http, '/api/v1/identity-providers', 'POST');
    expect(save.request.body.protocol).toBe('saml2');
    expect(save.request.body.name).toBe('Contoso SAML');
    expect(save.request.body.samlMetadataXml).toBe(METADATA);
    expect(save.request.body.issuer).toBe('https://idp.qa.test/saml');
    expect(save.request.body.authorizationEndpoint).toBe('https://idp.qa.test/sso');
    expect(save.request.body.clientSecret ?? null).toBeNull(); // no client secret for SAML
  });

  it('editing a SAML provider shows the SP block (ACS URL and SP entityID) read only', async () => {
    const { http, h, el } = await openProviders([SAML_ROW]);
    expect(el.querySelector('tbody')?.textContent).toContain('saml2');
    button(el, 'Edit')!.click();
    await settle(h);
    (await request(http, '/api/v1/identity-providers/p-saml/saml-sp-info')).flush(SP_INFO);
    await settle(h);
    expect(readOnlyText(el, SP_INFO.acsUrl)).toBe(true);
    expect(readOnlyText(el, SP_INFO.spEntityId)).toBe(true);
  });
});

describe('C-01 SAML on the sign-in page (scr-idn-signin)', () => {
  function bed(): HttpTestingController {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'sign-in', component: SignInPage }]), { provide: SSO_REDIRECT, useValue: (_: string) => undefined }],
    });
    return TestBed.inject(HttpTestingController);
  }

  async function open(http: HttpTestingController, url: string, status: object): Promise<HTMLElement> {
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl(url);
    (await request(http, '/api/v1/auth/organization')).flush({ name: 'Acme Facilities' });
    (await request(http, '/api/v1/auth/sso/status')).flush(status);
    await nav;
    await settle(h);
    return h.routeNativeElement as HTMLElement;
  }

  const ENABLED = { enabled: true, providerName: 'Contoso SAML', allowLocalSignin: true };

  // Developer ruling (Round D): the company-account button is unchanged for SAML (spec 2.6), as for OIDC
  it('shows the company-account button for an enabled SAML provider (unchanged label)', async () => {
    const el = await open(bed(), '/sign-in?org=acme', ENABLED);
    expect(button(el, 'Sign in with company account')).toBeDefined();
  });

  it('shows the neutral text for sso=refused', async () => {
    const el = await open(bed(), '/sign-in?org=acme&sso=refused', ENABLED);
    expect(el.querySelector('.ww-banner--error')?.textContent).toContain('We could not sign you in with your company account. Ask your administrator.');
  });

  it('shows the neutral text for sso=failed', async () => {
    const el = await open(bed(), '/sign-in?org=acme&sso=failed', ENABLED);
    expect(el.querySelector('.ww-banner--error')?.textContent).toContain('Single sign-on did not complete. Please try again or contact your administrator.');
  });
});
