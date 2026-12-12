import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Session } from '../../core/session';
import { PackNoticeComponent } from './pack-notice';
import { safetyRoutes } from './safety.routes';

/**
 * Run 12 R1b (SAF-12 AC3, AC6; S4): the applicability notice component (ww-pack-notice) of the Safety screens: it reads GET /packs/notices for
 * the site, shows the placeholder body, each statement marked counsel to confirm and the reference; a newer version not yet confirmed shows
 * "Notice version N effective D: confirm" to a person with configuration.edit and posts the confirmation; a person without it sees no button;
 * no notice in force (404) shows nothing. The safety routes each carry data.noticeCode.
 */
@Component({
  imports: [PackNoticeComponent],
  template: `<ww-pack-notice noticeCode="energy_control_applicability" [siteId]="site()" />`,
})
class Host {
  readonly site = signal<string | null>('s1');
}

const NOTICE = {
  packId: 'p1', packCode: 'safety_energy_control', packName: 'Energy control (lockout and tagout)', code: 'energy_control_applicability', version: 2,
  effectiveFrom: '2027-06-01', citation: '29 CFR 1910.147(a)(1)(ii)(A) to (E); counsel to confirm', textStatus: 'placeholder',
  body: 'Notice text supplied by the licensee or counsel.', confirmed: false,
  statements: [
    { code: 'excl_maritime', text: 'Maritime work', counselToConfirm: true },
    { code: 'records_not_certify', text: 'Wrenchwell records information and does not certify compliance or decide applicability', counselToConfirm: true },
  ],
};

async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 80; i++) {
    const found = http.match((r) => r.url === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function settle(fixture: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await new Promise((r) => setTimeout(r, 0));
    fixture.detectChanges();
  }
}

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Dana Whitfield', email: 'dana@acme.test' }, organization: { id: 'o1', code: 'acme', name: 'Acme', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

async function render(permissions: string[]) {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
  signInAs(permissions);
  const http = TestBed.inject(HttpTestingController);
  const fixture = TestBed.createComponent(Host);
  fixture.detectChanges();
  const get = await request(http, '/api/v1/packs/notices');
  expect(get.request.params.get('siteId')).toBe('s1');
  return { http, fixture, get, el: fixture.nativeElement as HTMLElement };
}

describe('SAF-12 ww-pack-notice', () => {
  it('SAF12_AC3_GivenNoticeInForce_WhenShown_ThenBodyStatementsCounselMarkAndReference', async () => {
    const { fixture, get, el } = await render(['configuration.view']);
    get.flush([NOTICE]);
    await settle(fixture);
    const box = el.querySelector('[data-testid="pack-notice"]') as HTMLElement;
    expect(box, 'the notice is shown').toBeTruthy();
    expect(box.textContent).toContain('Notice text supplied by the licensee or counsel.');
    expect(box.textContent).toContain('Maritime work');
    expect(box.querySelectorAll('.ww-chip').length).toBe(2);
    expect(box.textContent).toContain('Counsel to confirm');
    expect(box.textContent).toContain('Reference: 29 CFR 1910.147');
    expect(box.textContent).not.toMatch(/\bcompliant\b|\bcomplies\b/i);
    expect(box.querySelector('button'), 'no confirm button without configuration.edit').toBeNull();
  });

  it('SAF12_AC6_GivenNewerVersionAndEditVerb_WhenConfirmClicked_ThenPostedAndShownConfirmed', async () => {
    const { http, fixture, get, el } = await render(['configuration.view', 'configuration.edit']);
    get.flush([NOTICE]);
    await settle(fixture);
    const button = el.querySelector('[data-testid="pack-notice"] button') as HTMLButtonElement;
    expect(button.textContent?.trim()).toBe('Notice version 2 effective 2027-06-01: confirm');
    button.click();
    await settle(fixture);
    const post = await request(http, '/api/v1/packs/p1/notices/confirm', 'POST');
    expect(post.request.body).toEqual({ code: 'energy_control_applicability', version: 2, siteId: 's1' });
    post.flush({ ...NOTICE, confirmed: true });
    await settle(fixture);
    expect(el.querySelector('[data-testid="pack-notice"] button')).toBeNull();
    expect(el.textContent).toContain('Notice version 2 effective 2027-06-01 confirmed for this site.');
  });

  it('SAF12_AC3_GivenNoNoticeAtSite_When404_ThenNothingShown', async () => {
    const { fixture, get, el } = await render(['configuration.view']);
    get.flush({ type: 'urn:wrenchwell:problem:not-found', status: 404, detail: 'Site was not found.' }, { status: 404, statusText: 'Not Found' });
    await settle(fixture);
    expect(el.querySelector('[data-testid="pack-notice"]')).toBeNull();
    expect(el.textContent).not.toContain('Something went wrong');
  });

  it('SAF12_AC3_GivenSafetyRoutes_WhenRead_ThenEveryProcedureAndLockoutRouteCarriesTheNoticeCode', () => {
    const routed = safetyRoutes.filter((r) => r.path && (r.path.startsWith('procedures') || r.path.startsWith('lockout')));
    // Run 12 R5 (disclosed amendment, F854): the R5 lockout screens add lockout/skipped, lockout/exchange, lockout/exchange/:id and lockout/:id
    expect(routed.map((r) => r.path)).toEqual(['procedures', 'procedures/:id/print', 'procedures/:id', 'lockout', 'lockout/skipped', 'lockout/exchange', 'lockout/exchange/:id', 'lockout/:id']);
    for (const r of routed) expect(r.data?.['noticeCode'], r.path).toBe('energy_control_applicability');
    for (const r of routed) expect(typeof r.loadComponent, `${r.path} is lazy`).toBe('function');
  });
});
