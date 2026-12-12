import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Me, Session, siteKey } from './core/session';
import { StaffShell } from './shell/staff-shell';
import { SignInPage } from './features/auth/sign-in';
import { PackContentPage } from './features/config/packs';

// Round R6d: site switcher (PLT-11 AC4), password aging step (PLT-12 AC4), loaded pack content (PLT-37 AC7).

const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };
const SITE = (id: string, name: string, shortCode: string) => ({ id, name, shortCode, city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' });
const TWO_SITES = [SITE('s1', 'Northgate Plant', 'NG1'), SITE('s2', 'Riverside Depot', 'RD2')];

function me(sites = TWO_SITES, permissions: string[] = []): Me {
  return {
    user: { id: 'u-me', name: 'Pat Planner', email: 'pat@acme.test' }, organization: ORG, permissions, sites,
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  };
}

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

describe('top-bar site switcher (PLT-11 AC4)', () => {
  let http: HttpTestingController;
  let session: Session;

  beforeEach(() => {
    localStorage.removeItem(siteKey(me()));
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
    http = TestBed.inject(HttpTestingController);
    session = TestBed.inject(Session);
  });

  afterEach(() => {
    session.clear();
    localStorage.removeItem(siteKey(me()));
  });

  async function load(value: Me): Promise<void> {
    const p = session.load();
    http.expectOne('/api/v1/auth/me').flush(value);
    await p;
  }

  it('PLT-11 AC4: remembers the chosen site and only ever accepts one of the user\'s own sites (never widens)', async () => {
    await load(me());
    expect(session.siteId()).toBe('');
    session.setSite('s2');
    expect(session.siteId()).toBe('s2');
    expect(localStorage.getItem(siteKey(me()))).toBe('s2');
    session.setSite('site-of-another-scope');
    expect(session.siteId()).toBe(''); // not one of mine: back to all of my sites, never to the foreign site
    session.setSite('s1');
    await load(me()); // a new page load restores the remembered choice
    expect(session.siteId()).toBe('s1');
    localStorage.setItem(siteKey(me()), 'gone');
    await load(me([SITE('s2', 'Riverside Depot', 'RD2')])); // a remembered site outside the scope is dropped; a single site is chosen
    expect(session.siteId()).toBe('s2');
  });

  it('PLT-11 AC4: a multi-site user is offered "All my sites" and each site; a single-site user sees no cross-site option', async () => {
    session.me.set(me());
    const f = TestBed.createComponent(StaffShell);
    f.detectChanges();
    const select = (f.nativeElement as HTMLElement).querySelector('#ww-site') as HTMLSelectElement;
    expect((f.nativeElement as HTMLElement).querySelector('label[for="ww-site"]')?.textContent).toContain('Site');
    expect([...select.options].map((o) => o.textContent?.trim())).toEqual(['All my sites', 'Northgate Plant (NG1)', 'Riverside Depot (RD2)']);
    select.value = 's2';
    select.dispatchEvent(new Event('change'));
    expect(session.siteId()).toBe('s2');
    f.destroy();

    session.me.set(me([SITE('s1', 'Northgate Plant', 'NG1')]));
    const g = TestBed.createComponent(StaffShell);
    g.detectChanges();
    const single = (g.nativeElement as HTMLElement).querySelector('#ww-site') as HTMLSelectElement;
    expect([...single.options].map((o) => o.textContent?.trim())).toEqual(['Northgate Plant (NG1)']);
    g.destroy();
  });
});

describe('scr-idn-signin password aging (PLT-12 AC4)', () => {
  it('PLT-12 AC4: an expired password asks for a new one, refuses a mismatch without sending, then asks to sign in again (no session from the change)', async () => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'sign-in', component: SignInPage }])] });
    const http = TestBed.inject(HttpTestingController);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/sign-in?org=acme');
    (await request(http, '/api/v1/auth/organization')).flush({ name: 'Acme Facilities' });
    (await request(http, '/api/v1/auth/sso/status')).flush({ enabled: false, allowLocalSignin: true, providerName: null });
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    document.cookie = 'XSRF-TOKEN=spec; path=/'; // Run 15 G4 (disclosed amendment, RG-7): the cookie the answered GETs set in a browser; sign-in now checks for it before posting
    type(el, '#email', 'toni@acme.test');
    type(el, '#password', 'Old-Pass-123456!');
    (el.querySelector('form') as HTMLFormElement).dispatchEvent(new Event('submit'));
    (await request(http, '/api/v1/auth/sign-in', 'POST')).flush({ status: 'password_expired', ticket: 't-aging', needsCode: true });
    await settle(h);
    expect(el.textContent).toContain('Your password has expired');
    expect(el.querySelector('#agc')).not.toBeNull(); // the second factor is asked for

    type(el, '#np', 'New-Pass-987654!');
    type(el, '#np2', 'Different-Pass-1!');
    type(el, '#agc', '123456');
    (el.querySelector('form') as HTMLFormElement).dispatchEvent(new Event('submit'));
    await settle(h);
    expect(el.textContent).toContain('The two passwords do not match.');
    http.expectNone('/api/v1/auth/password-expired');

    type(el, '#np2', 'New-Pass-987654!');
    (el.querySelector('form') as HTMLFormElement).dispatchEvent(new Event('submit'));
    const change = await request(http, '/api/v1/auth/password-expired', 'POST');
    expect(change.request.body).toEqual({ ticket: 't-aging', newPassword: 'New-Pass-987654!', code: '123456' });
    change.flush({ status: 'password_changed' });
    await settle(h);
    expect(el.querySelector('[data-testid="aging-changed"]')?.textContent).toContain('Sign in again with your new password');
    expect(el.querySelector('#password')).not.toBeNull(); // back at the credentials step: re-authentication
    http.expectNone('/api/v1/auth/me');
  });
});

describe('ref-plt-pack-content loaded rule data (PLT-37 AC7)', () => {
  it('PLT-37 AC7: core shows its loaded rule sets read only with citations; other packs show "No content installed"', async () => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'admin/packs/content', component: PackContentPage }])] });
    const http = TestBed.inject(HttpTestingController);
    TestBed.inject(Session).me.set(me([], ['configuration.view']));
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/admin/packs/content');
    (await request(http, '/api/v1/packs/content')).flush([
      { packId: 'core', code: 'core', name: 'Core', installedVersion: '1', activeForOrganization: true, versions: [], flags: [],
        ruleSets: [{ name: 'platform.security_defaults', version: 1, sourceCitation: 'Wrenchwell platform default (company policy)', effectiveFrom: '2026-01-01', effectiveTo: null,
          values: [{ key: 'password.min_length', value: '12', unit: 'characters', citation: 'Wrenchwell platform default (company policy)', effectiveFrom: '2026-01-01', effectiveTo: null }] }] },
      { packId: 'food', code: 'food', name: 'Food', installedVersion: null, activeForOrganization: false, versions: [], flags: [], ruleSets: [] },
    ]);
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    const core = el.querySelector('[data-pack="core"]')!;
    expect(core.querySelector('.ww-empty')).toBeNull();
    const table = core.querySelector('[data-ruleset="platform.security_defaults"]')!;
    expect(table.querySelector('caption')?.textContent).toContain('Wrenchwell platform default (company policy)');
    expect(table.querySelector('tbody tr')?.textContent).toContain('password.min_length');
    expect(table.querySelector('tbody tr')?.textContent).toContain('12');
    expect(core.querySelectorAll('button, input:not([type="hidden"]), textarea').length).toBe(0); // read only
    expect(el.querySelector('[data-pack="food"] .ww-empty')?.textContent).toContain('No content installed');
  });
});
