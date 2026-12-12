import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { cfg } from '../../core/strings/config';
import { SignInPage } from '../auth/sign-in';
import { PrintPreview, topBarValue } from './branding';
import { SSO_REDIRECT } from './common';
import { ConfigChangeListPage } from './config-changes';
import { PackContentPage, PackSwitchesPage, regulatedOn } from './packs';
import { SettingsPage, validatePolicy } from './settings';

const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' }, organization: ORG, permissions, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

/** Waits for the screen to issue a request (navigation and loading are asynchronous), then returns it. */
async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 50; i++) {
    const found = http.match((r) => r.url === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function settle(h: RouterTestingHarness): Promise<void> {
  for (let i = 0; i < 5; i++) {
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

const SETTINGS = {
  id: 'cfg1', organization: { ...ORG, status: 'active' }, licenseeDisplayName: 'Acme Facilities Inc.',
  branding: { licenseeDisplayName: 'Acme Facilities Inc.', topBar: 'brand', hasLogo: false, logoName: null, logoContentType: null },
  policy: { passwordMinLength: 12, passwordHistoryDepth: 5, passwordAgingDays: null, lockoutThreshold: 5, lockoutMinutes: 15, sessionIdleMinutes: 30, sessionAbsoluteMinutes: 720, importDraftDays: 30 },
  diagnosticsOptIn: false, ssoEnabled: false, creatorCannotApprove: true, mailSecretSet: false, rowVersion: 7,
  platformDefaults: [{ key: 'session.idle_minutes', number: 30, bool: null, unit: 'minutes', citation: 'Platform security baseline', version: 1, effectiveFrom: '2026-01-01' }],
  topBarPalette: ['brand', 'tint', 'info'], updatedAt: '2026-10-29T14:02:00Z', updatedByName: 'Ada Admin',
};

function settingsBed(): HttpTestingController {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'admin/settings', component: SettingsPage }])],
  });
  return TestBed.inject(HttpTestingController);
}

async function openSettings(http: HttpTestingController, url: string, mail: 'ok' | 404 = 'ok'): Promise<HTMLElement> {
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  (await request(http, '/api/v1/settings')).flush(SETTINGS);
  const m = await request(http, '/api/v1/settings/mail');
  if (mail === 'ok') m.flush({ host: 'smtp.example.test', port: 587, security: 'starttls', senderName: 'Wrenchwell', senderAddress: 'ww@example.test', accountName: 'ww', secretSet: true, rowVersion: 3 });
  else m.flush({ type: 't', title: 'Not found', status: 404, detail: 'Not found' }, { status: 404, statusText: 'Not Found' });
  await nav;
  await settle(h);
  return Object.assign(h.routeNativeElement as HTMLElement, { harness: h });
}

describe('scr-plt-orgsettings-detail', () => {
  it('renders the settings values, with Save enabled for an editor', async () => {
    const http = settingsBed();
    signInAs(['organization.view', 'organization.edit']);
    const el = await openSettings(http, '/admin/settings');
    expect(el.querySelector('h1')?.textContent).toContain('Organization settings');
    expect((el.querySelector('#on') as HTMLInputElement).value).toBe('Acme Facilities');
    expect((el.querySelector('#oz') as HTMLInputElement).value).toBe('America/Chicago');
    expect((el.querySelector('#lic') as HTMLInputElement).value).toBe('Acme Facilities Inc.');
    expect(el.querySelector('label[for="lic"]')?.textContent).toContain('(required)');
    const save = [...el.querySelectorAll('button')].find((b) => b.textContent?.includes('Save settings'))!;
    expect(save.disabled).toBe(false);
    // PLT-45 AC5: no custom domain field anywhere
    expect(el.textContent).not.toMatch(/domain/i);
    // the tabs exactly as the mockup, the active one marked
    const tabs = [...el.querySelectorAll('.ww-tabs a')].map((a) => a.textContent?.trim());
    expect(tabs).toEqual(['Organization', 'Branding', 'Mail', 'Password and session policy', 'Diagnostics']);
    expect(el.querySelector('.ww-tabs a[aria-current="page"]')?.textContent).toBe('Organization');
  });

  it('is read only for an auditor: locked banner, no enabled Save, controls disabled', async () => {
    const http = settingsBed();
    signInAs(['organization.view']);
    const el = await openSettings(http, '/admin/settings');
    expect(el.querySelector('.ww-banner--locked')?.textContent).toContain('Read only');
    const saves = [...el.querySelectorAll('button')].filter((b) => b.textContent?.includes('Save'));
    expect(saves.length).toBeGreaterThan(0);
    for (const b of saves) expect(b.disabled).toBe(true);
    expect((el.querySelector('#lic') as HTMLInputElement).disabled).toBe(true);
    expect((el.querySelector('#cca') as HTMLInputElement).disabled).toBe(true);
  });

  it('refuses a blank idle timeout and an absolute timeout shorter than the idle one, and sends nothing', async () => {
    const base = { passwordMinLength: '12', passwordHistoryDepth: '5', passwordAgingDays: '', lockoutThreshold: '5', lockoutMinutes: '15', sessionIdleMinutes: '30', sessionAbsoluteMinutes: '720', importDraftDays: '30' }; // UX1: draft lifetime
    expect(validatePolicy(base)).toEqual({});
    expect(validatePolicy({ ...base, sessionIdleMinutes: '' })).toEqual({ sessionIdleMinutes: cfg.settings.idleRequired });
    expect(validatePolicy({ ...base, sessionAbsoluteMinutes: '10' })).toEqual({ sessionAbsoluteMinutes: cfg.settings.absoluteOrder });
    expect(validatePolicy({ ...base, passwordMinLength: '0', lockoutMinutes: '1.5' })).toEqual({ passwordMinLength: cfg.common.wholeNumber, lockoutMinutes: cfg.common.wholeNumber });

    const http = settingsBed();
    signInAs(['organization.view', 'organization.edit']);
    const el = await openSettings(http, '/admin/settings?tab=policy');
    const h = (el as unknown as { harness: RouterTestingHarness }).harness;
    expect(el.querySelector('#p-sessionIdleMinutes-d')?.textContent).toContain('Platform default: 30 minutes (Platform security baseline, version 1, effective from 2026-01-01)');
    type(el, '#p-sessionIdleMinutes', '');
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    await settle(h);
    expect(el.querySelector('[role="alert"]')?.textContent).toContain('Fix 1 fields before saving');
    expect(el.querySelector('#p-sessionIdleMinutes-e')?.textContent).toBe(cfg.settings.idleRequired);
    expect(el.querySelector('#p-sessionIdleMinutes')?.getAttribute('aria-describedby')).toContain('p-sessionIdleMinutes-e');

    type(el, '#p-sessionIdleMinutes', '60');
    type(el, '#p-sessionAbsoluteMinutes', '30');
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    await settle(h);
    expect(el.querySelector('#p-sessionAbsoluteMinutes-e')?.textContent).toBe(cfg.settings.absoluteOrder);
    http.expectNone((r) => r.url === '/api/v1/settings/policy');
  });

  it('shows the mail not-available banner on 404 while the rest of the page works', async () => {
    const http = settingsBed();
    signInAs(['organization.view', 'organization.edit']);
    const el = await openSettings(http, '/admin/settings?tab=mail', 404);
    const banner = el.querySelector('[data-testid="mail-missing"]')!;
    expect(banner.textContent).toContain('Mail settings are not available in this build yet');
    expect(banner.classList).toContain('ww-banner--info');
    expect(el.querySelector('.ww-banner--error')).toBeNull();
    expect(el.querySelectorAll('.ww-tabs a').length).toBe(5);
    expect(el.querySelector('h1')?.textContent).toContain('Organization settings');
  });

  it('never prefills the mail secret and says when one is set', async () => {
    const http = settingsBed();
    signInAs(['organization.view', 'organization.edit']);
    const el = await openSettings(http, '/admin/settings?tab=mail');
    expect((el.querySelector('#mk') as HTMLInputElement).type).toBe('password');
    expect((el.querySelector('#mk') as HTMLInputElement).value).toBe('');
    expect(el.querySelector('[data-testid="mail-secret-state"]')?.textContent).toBe('Secret is set');
  });
});

describe('branding (PLT-38)', () => {
  it('the print preview falls back to the name alone without a logo, and names the licensee in the logo alt text', () => {
    TestBed.configureTestingModule({});
    const f = TestBed.createComponent(PrintPreview);
    f.componentRef.setInput('name', 'Acme Facilities Inc.');
    f.componentRef.setInput('hasLogo', false);
    f.detectChanges();
    const el = f.nativeElement as HTMLElement;
    expect(el.querySelector('img')).toBeNull();
    expect(el.querySelector('[data-testid="preview-name"]')?.textContent).toBe('Acme Facilities Inc.');
    f.componentRef.setInput('hasLogo', true);
    f.componentRef.setInput('rowVersion', 9);
    f.detectChanges();
    expect(el.querySelector('img')?.getAttribute('alt')).toBe('Logo of Acme Facilities Inc.');
    expect(el.querySelector('img')?.getAttribute('src')).toBe('/api/v1/branding/logo?v=9');
  });

  it('palette keys map to tokens only, with the brand token as the default', () => {
    expect(topBarValue('info')).toBe('var(--ww-chip-info-bg)');
    expect(topBarValue(null)).toBe('var(--ww-brand)');
    expect(topBarValue('#ff0000')).toBe('var(--ww-brand)');
  });
});

const PACKS = [
  { packId: 'p-reg', code: 'regulated_records', name: 'Regulated records', organizationState: 'off', organizationReason: null, changedAt: null, changedByName: null, hasContent: false,
    sites: [{ siteId: 's1', siteName: 'Northgate Plant', override: null, effective: false }] },
  { packId: 'p-food', code: 'food', name: 'Food', organizationState: 'off', organizationReason: null, changedAt: null, changedByName: null, hasContent: false, sites: [] },
];

describe('ref-plt-pack-switches', () => {
  let http: HttpTestingController;
  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'admin/packs', component: PackSwitchesPage }])],
    });
    http = TestBed.inject(HttpTestingController);
    signInAs(['configuration.view', 'configuration.edit']);
  });

  it('switching without a reason sends nothing', async () => {
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/admin/packs');
    (await request(http, '/api/v1/packs/switches')).flush(PACKS);
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    const turnOn = [...el.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Turn pack on')!;
    turnOn.click();
    await settle(h);
    const dialog = document.querySelector('ww-confirm') as HTMLElement;
    expect(dialog.textContent).toContain('Reason for change');
    const confirm = [...dialog.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Turn pack on')!;
    confirm.click();
    await settle(h);
    expect(dialog.textContent).toContain('Give a reason.');
    http.expectNone((r) => r.method === 'POST');
    [...dialog.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Cancel')!.click();
    await settle(h);
    http.expectNone((r) => r.method === 'POST');
  });

  // Run 9 R3 (disclosed amendment, register K524): AM-05 makes password aging default-on with the Regulated records pack
  // (aging is available to every tenant; the notice no longer says aging "becomes active" with the pack, it says it is on by default)
  it('shows the Regulated records notice only when that pack is on (PLT-12 AC4, amended by AM-05)', async () => {
    expect(regulatedOn(PACKS[0] as never)).toBe(false);
    const on = [{ ...PACKS[0], organizationState: 'off', sites: [{ siteId: 's1', siteName: 'Northgate Plant', override: 'on', effective: true }] }, { ...PACKS[1], organizationState: 'on' }];
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/admin/packs');
    (await request(http, '/api/v1/packs/switches')).flush(on);
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    const notices = el.querySelectorAll('[data-testid="regulated-notice"]');
    expect(notices.length).toBe(1);
    expect(notices[0].closest('[data-pack]')?.getAttribute('data-pack')).toBe('regulated_records');
    expect(notices[0].textContent).toContain('password aging is on by default'); // K524 (was: '... behaviours become active')
    expect(notices[0].textContent).not.toContain('become active');
  });
});

describe('ref-plt-pack-content', () => {
  it('a pack without versions shows "No content installed", not an error (PLT-12 AC5)', async () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'admin/packs/content', component: PackContentPage }])],
    });
    const http = TestBed.inject(HttpTestingController);
    signInAs(['configuration.view']);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/admin/packs/content');
    (await request(http, '/api/v1/packs/content')).flush([
      { packId: 'core', code: 'core', name: 'Core', installedVersion: '1', activeForOrganization: true,
        versions: [{ id: 'v1', version: '1', sourceCitation: 'Wrenchwell core content', effectiveFrom: '2026-01-01', effectiveTo: null, releasedOn: '2026-01-01', status: 'active', contentsSummary: 'Lists' }],
        flags: [{ code: 'lockout_required', name: 'Lockout required', meaning: 'Work needs lockout', sourceCitation: 'Core flags' }] },
      { packId: 'food', code: 'food', name: 'Food', installedVersion: null, activeForOrganization: false, versions: [], flags: [] },
    ]);
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    const food = el.querySelector('[data-pack="food"]')!;
    expect(food.querySelector('.ww-empty')?.textContent).toContain('No content installed');
    expect(el.querySelector('.ww-banner--error')).toBeNull();
    expect(el.querySelector('[data-pack="core"]')?.textContent).toContain('Lockout required');
  });
});

describe('scr-plt-configchange-list', () => {
  it('renders rows with the zone named and a link to the audit event', async () => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'admin/config-changes', component: ConfigChangeListPage }])],
    });
    const http = TestBed.inject(HttpTestingController);
    signInAs(['configuration.view']);
    const { setDisplayZone } = await import('../records/common');
    setDisplayZone('America/Chicago');
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/admin/config-changes');
    const req = await request(http, '/api/v1/config-changes');
    expect(req.request.params.get('page')).toBe('1');
    expect(req.request.params.get('pageSize')).toBe('25');
    req.flush({ items: [
      { id: 'c1', at: '2026-10-29T19:02:00Z', byId: 'u1', byName: 'Ada Admin', itemType: 'numbering_sequence', itemId: 'n1', summary: 'Work order prefix changed', note: 'Aligned with site codes', auditEventId: 'ae-1' },
    ], total: 1, pageNumber: 1, pageSize: 25 });
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    const cells = [...el.querySelectorAll('tbody tr td')].map((td) => td.textContent?.trim());
    // UX1 rule 9.3: the time cell is friendly; the exact time with the zone is in its title
    expect(el.querySelector('tbody time')?.getAttribute('title')).toBe('2026-10-29 14:02 CDT');
    expect(cells.slice(1, 5)).toEqual(['Ada Admin', 'Numbering sequence', 'Work order prefix changed', 'Aligned with site codes']);
    const link = el.querySelector('tbody a') as HTMLAnchorElement;
    expect(link.textContent?.trim()).toBe('Open audit event');
    expect(link.getAttribute('href')).toBe('/audit/events/ae-1');
  });
});

describe('scr-idn-signin single sign-on (PLT-14)', () => {
  function bed(redirect = (_: string) => undefined): HttpTestingController {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'sign-in', component: SignInPage }]), { provide: SSO_REDIRECT, useValue: redirect }],
    });
    return TestBed.inject(HttpTestingController);
  }

  async function open(http: HttpTestingController, url: string, status: object | 'fail'): Promise<{ el: HTMLElement; h: RouterTestingHarness }> {
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl(url);
    (await request(http, '/api/v1/auth/organization')).flush({ name: 'Acme Facilities' });
    const s = await request(http, '/api/v1/auth/sso/status');
    expect(s.request.params.get('org')).toBe('acme');
    if (status === 'fail') s.flush(null, { status: 503, statusText: 'Unavailable' });
    else s.flush(status);
    await nav;
    await settle(h);
    return { el: h.routeNativeElement as HTMLElement, h };
  }

  const companyButton = (el: HTMLElement) => [...el.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Sign in with company account');

  it('shows the company-account button only when SSO is enabled', async () => {
    const http = bed();
    const off = await open(http, '/sign-in?org=acme', { enabled: false, providerName: null, allowLocalSignin: true });
    expect(companyButton(off.el)).toBeUndefined();
    expect(off.el.querySelector('#email')).not.toBeNull();
  });

  it('hides the button when the status call fails', async () => {
    const http = bed();
    const r = await open(http, '/sign-in?org=acme', 'fail');
    expect(companyButton(r.el)).toBeUndefined();
  });

  it('starts company sign-in and goes only to the configured provider; break-glass local form stays', async () => {
    const sent: string[] = [];
    const http = bed((u) => void sent.push(u));
    const { el, h } = await open(http, '/sign-in?org=acme', { enabled: true, providerName: 'Example SSO', allowLocalSignin: false });
    expect(el.textContent).toContain('Local sign-in is for break-glass administrators.');
    expect(el.querySelector('#email')).not.toBeNull();
    const btn = companyButton(el)!;
    expect(btn.classList).not.toContain('ww-btn--primary');
    btn.click();
    await settle(h);
    expect(el.textContent).toContain('You will be sent only to the identity provider your organization configured (Example SSO).');
    const start = await request(http, '/api/v1/auth/sso/start', 'POST');
    expect(start.request.body.organization).toBe('acme');
    start.flush({ redirectUrl: 'https://login.example.test/authorize?x=1' });
    await settle(h);
    expect(sent).toEqual(['https://login.example.test/authorize?x=1']);
  });

  it('shows the unavailable banner for ?sso=unavailable above the credentials form', async () => {
    const http = bed();
    const { el } = await open(http, '/sign-in?org=acme&sso=unavailable', { enabled: true, providerName: 'Example SSO', allowLocalSignin: true });
    const banner = el.querySelector('.ww-banner--unavailable')!;
    expect(banner.textContent).toContain('Company sign-in is unavailable');
    expect(banner.textContent).toContain('Example SSO did not respond. You can sign in with your email and password if your organization allows it.');
    expect(el.querySelector('#email')).not.toBeNull();
  });

  it('shows the refused wording for ?sso=refused', async () => {
    const http = bed();
    const { el } = await open(http, '/sign-in?org=acme&sso=refused', { enabled: true, providerName: 'Example SSO', allowLocalSignin: true });
    expect(el.querySelector('.ww-banner--error')?.textContent).toContain(cfg.signInSso.refused);
  });
});
