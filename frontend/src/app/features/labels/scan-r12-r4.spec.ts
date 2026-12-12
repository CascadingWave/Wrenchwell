import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { whenIn } from '../records/common';
import { ScanPage } from './scan';

/**
 * Run 12 R4 (SAF-58-AC1; spec 6: the existing scan screen, no new screen; Builder B19). GET /scan/resolve adds outOfServiceReason and
 * outOfServiceSince. An out-of-service asset does not open at once: the banner "OUT OF SERVICE: <reason>" is first on the page with the
 * since in the asset's site zone (named), read from GET /assets/{id}; Open asset sits in the banner. An asset in service still opens at once.
 */
@Component({ template: '<p>asset page</p>' })
class Stub {}

const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/New_York' };
const SINCE = '2027-03-08T12:10:00Z';
const OOS = { assetId: 'a14', shortCode: 'A00014', tag: 'T-014', name: 'Forklift', status: 'out_of_service', locationPath: 'Plant 1 / Yard', matchedBy: 'short_code',
  reprintRecommended: false, holds: [], procedures: [], outOfServiceReason: 'Failed pre-use: Overheating', outOfServiceSince: SINCE };

async function request(http: HttpTestingController, url: string): Promise<TestRequest> {
  for (let i = 0; i < 60; i++) {
    const found = http.match((r) => r.urlWithParams === url || r.url === url);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no request to ${url}`);
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

async function scan(code: string): Promise<{ el: HTMLElement; h: RouterTestingHarness; http: HttpTestingController }> {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      { path: 'assets/scan', component: ScanPage }, { path: 'a/:code', component: ScanPage }, { path: 'assets/:id', component: Stub }, { path: 'requests/new', component: Stub },
    ])],
  });
  const http = TestBed.inject(HttpTestingController);
  TestBed.inject(Session).me.set({
    user: { id: 'u-luc', name: 'Luc Arceneaux', email: 'luc@acme.test' }, organization: ORG, permissions: ['assets.view'], sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
  const h = await RouterTestingHarness.create();
  void h.navigateByUrl(`/a/${code}`);
  return { el: h.fixture.nativeElement as HTMLElement, h, http };
}

describe('Run 12 R4: scan banner of an out-of-service asset (SAF-58-AC1)', () => {
  it('shows "OUT OF SERVICE: <reason>" first with the since in the site zone (named), stays on the scan page and offers Open asset', async () => {
    const { el, h, http } = await scan('A00014');
    (await request(http, '/api/v1/scan/resolve?code=A00014')).flush(OOS);
    await settle(h);
    (await request(http, '/api/v1/assets/a14')).flush({ id: 'a14', siteTimeZone: 'America/Chicago' });
    await settle(h);
    expect(TestBed.inject(Router).url).toBe('/a/A00014');
    const banner = el.querySelector('[data-testid="scan-oos"]') as HTMLElement;
    expect(banner.getAttribute('role')).toBe('alert');
    expect(text(banner.querySelector('h2'))).toBe('OUT OF SERVICE: Failed pre-use: Overheating');
    const since = text(el.querySelector('[data-testid="scan-oos-since"]'));
    expect(since).toBe(`Out of service since ${whenIn(SINCE, 'America/Chicago')}.`);
    expect(since).toMatch(/2027-03-08 06:10 (CST|GMT-6)/);
    // first on the page: before the scanner and the typed-code form
    const all = [...el.querySelectorAll('[data-testid="scan-oos"], .ww-scan')];
    expect(all[0]).toBe(banner);
    const open = [...banner.querySelectorAll('a')].find((a) => text(a) === 'Open asset');
    expect(open?.getAttribute('href')).toBe('/assets/a14');
    expect(text(el)).not.toContain('Opening the asset.');
  });

  it('the since falls back to the organization zone (still named) when the asset read fails; no reason reads "reason not recorded"', async () => {
    const { el, h, http } = await scan('A00014');
    (await request(http, '/api/v1/scan/resolve?code=A00014')).flush({ ...OOS, outOfServiceReason: null });
    await settle(h);
    (await request(http, '/api/v1/assets/a14')).flush({ title: 'x', status: 503 }, { status: 503, statusText: 'Unavailable' });
    await settle(h);
    expect(text(el.querySelector('[data-testid="scan-oos"] h2'))).toBe('OUT OF SERVICE: reason not recorded');
    expect(text(el.querySelector('[data-testid="scan-oos-since"]'))).toBe(`Out of service since ${whenIn(SINCE, 'America/New_York')}.`);
  });

  it('negative control: an asset in service opens at once and shows no banner', async () => {
    const { el, h, http } = await scan('A00015');
    (await request(http, '/api/v1/scan/resolve?code=A00015')).flush({ ...OOS, assetId: 'a15', status: 'in_service', outOfServiceReason: null, outOfServiceSince: null });
    await settle(h);
    expect(TestBed.inject(Router).url).toBe('/assets/a15');
    expect(el.querySelector('[data-testid="scan-oos"]')).toBeNull();
    expect(http.match((r) => r.url === '/api/v1/assets/a15').length).toBe(0);
  });
});
