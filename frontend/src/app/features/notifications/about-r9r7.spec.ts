import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { AboutPage } from './about';

/**
 * Run 9 R7 PEN-50 and PEN-51 (QA, red first): the existing About page (scr-plt-about) gains a "Release" section for every signed-in user
 * (GET /api/v1/about/releases) and, for configuration.view, an "Install checks" section (GET /api/v1/about/install-checks) and a "Server clock"
 * card (GET /api/v1/platform/clock-health); administrators (configuration.administer) get "Run install check" (POST /api/v1/about/install-check)
 * and "Check clock now" (POST /api/v1/platform/clock-health/check). Screen contract (stated for the Developer; existing list/detail pattern,
 * strings in a lazy strings file, the 600 kB initial budget never raised): headings "Release", "Install checks", "Server clock"; a last check
 * whose outcome is error reads "check could not run" (PEN-50-AC3, never "pass"); a latest clock check provider_unavailable reads "time source
 * not reachable" (PEN-51-AC3); an open drift episode shows [data-testid="clock-drift-banner"]. Contract: backend R7Support.cs T5, T6.
 */
async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 100; i++) {
    const found = http.match((r) => r.url === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 8; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

const ABOUT = { productVersion: '1.1.0', build: 'b2', licenseeName: 'Acme Facilities', deploymentMode: 'Licensee-operated', installedAt: null, profileSource: 'running build', secretsProtectedAtRest: true };

function releases(lastOutcome: string) {
  return {
    releases: [
      { version: '1.1.0', releasedOn: '2027-01-18', build: 'b2', changeList: [{ id: 'C-1', summary: 'Packet cover sheet from the pack list' }], migrationList: ['20261112000110_M110_PlatformExport'],
        previousVersion: '1.0.0', upgradeOutcome: 'succeeded', lastCheck: { outcome: lastOutcome, runAt: '2027-01-18T06:01:00Z' } },
      { version: '1.0.0', releasedOn: '2027-01-04', build: 'b1', changeList: [], migrationList: [], previousVersion: null, upgradeOutcome: null, lastCheck: null },
    ],
  };
}

const CHECKS = {
  results: [{ id: 'ic-1', releaseRecordId: 'rr-1', runAt: '2027-01-18T06:01:00Z', trigger: 'upgrade', outcome: 'pass',
    checks: [{ code: 'audit_chain', outcome: 'pass', detail: 'chain intact' }, { code: 'pack_content_signature', outcome: 'not_available', detail: null }] }],
};

function clock(latestOutcome: string, episode: boolean) {
  return {
    latest: { id: 'cc-2', checkedAt: '2027-03-15T15:00:00Z', outcome: latestOutcome, hostOffsetMs: 9000, providerName: 'none', toleranceMs: 5000 },
    openEpisode: episode ? { episodeId: 'ep-1', since: '2027-03-15T15:00:00Z' } : null,
    checks: [], settings: { toleranceSeconds: 5, checkIntervalMinutes: 60, provider: 'none' },
  };
}

async function openAbout(permissions: string[], lastOutcome = 'pass', clockOutcome = 'ok', episode = false): Promise<{ h: RouterTestingHarness; http: HttpTestingController; el: HTMLElement }> {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'about', component: AboutPage }])] });
  const http = TestBed.inject(HttpTestingController);
  TestBed.inject(Session).me.set({
    user: { id: 'u1', name: 'Ada Admin', email: 'ada@acme.test' }, organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  } as never);
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl('/about');
  (await request(http, '/api/v1/about')).flush(ABOUT);
  (await request(http, '/api/v1/about/releases')).flush(releases(lastOutcome));
  if (permissions.includes('configuration.view')) {
    (await request(http, '/api/v1/about/install-checks')).flush(CHECKS);
    (await request(http, '/api/v1/platform/clock-health')).flush(clock(clockOutcome, episode));
  }
  http.match((r) => r.url === '/api/v1/diagnostics/bundles').forEach((r) => r.flush([]));
  await nav;
  await settle(h);
  return { h, http, el: h.routeNativeElement as HTMLElement };
}

function heading(el: HTMLElement, text: string): boolean {
  return [...el.querySelectorAll('h2, h3')].some((x) => x.textContent?.trim() === text);
}

describe('PEN-50 / PEN-51 About: release record, install checks and server clock', () => {
  it('PEN50_AC1_GivenSignedInUser_WhenAboutOpened_ThenReleaseListShownWithoutAdministratorSections', async () => {
    const { el, http } = await openAbout([]);
    expect(heading(el, 'Release')).toBe(true);
    for (const text of ['1.1.0', '2027-01-18', 'Packet cover sheet from the pack list', '1.0.0']) expect(el.textContent).toContain(text);
    expect(heading(el, 'Install checks')).toBe(false);
    expect(heading(el, 'Server clock')).toBe(false);
    http.expectNone('/api/v1/about/install-checks');
    http.expectNone('/api/v1/platform/clock-health');
  });

  it('PEN50_AC2_GivenConfigurationView_WhenAboutOpened_ThenInstallChecksAndServerClockShown', async () => {
    const { el } = await openAbout(['configuration.view']);
    expect(heading(el, 'Install checks')).toBe(true);
    expect(heading(el, 'Server clock')).toBe(true);
    expect(el.textContent).toContain('audit_chain');
    expect(el.querySelector('[data-testid="clock-drift-banner"]')).toBeNull();
  });

  it('PEN50_AC3_GivenLastCheckError_WhenAboutOpened_ThenCheckCouldNotRunNeverPass', async () => {
    const { el } = await openAbout([], 'error');
    expect(el.textContent).toContain('check could not run');
  });

  it('PEN51_AC2_AC3_GivenOpenEpisodeOrUnreachableProvider_WhenAboutOpened_ThenBannerOrUnreachableShown', async () => {
    const { el } = await openAbout(['configuration.view'], 'pass', 'drift', true);
    expect(el.querySelector('[data-testid="clock-drift-banner"]')).toBeTruthy();
    TestBed.resetTestingModule();
    const second = await openAbout(['configuration.view'], 'pass', 'provider_unavailable', false);
    expect(second.el.textContent).toContain('time source not reachable');
  });

  it('PEN50_PEN51_GivenAdministrator_WhenActionsClicked_ThenInstallCheckAndClockCheckPosted', async () => {
    const { h, http, el } = await openAbout(['configuration.view', 'configuration.administer']);
    const click = (text: string) => ([...el.querySelectorAll('button')].find((b) => b.textContent?.trim() === text) as HTMLButtonElement).click();
    click('Run install check');
    await settle(h);
    (await request(http, '/api/v1/about/install-check', 'POST')).flush(CHECKS.results[0]);
    click('Check clock now');
    await settle(h);
    (await request(http, '/api/v1/platform/clock-health/check', 'POST')).flush(clock('ok', false).latest);
    await settle(h);
  });
});
