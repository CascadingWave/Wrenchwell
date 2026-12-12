import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { AboutPage } from './about';

/**
 * Run 2 Round A, C-15 (key protection): the About page states whether the Data Protection key ring is encrypted with a
 * certificate (GET /api/v1/about field secretsProtectedAtRest).
 */
async function request(http: HttpTestingController, url: string): Promise<TestRequest> {
  for (let i = 0; i < 100; i++) {
    const found = http.match((r) => r.url === url);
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

const ABOUT = { productVersion: '1.0.0', build: 'b1', licenseeName: 'Acme Facilities', deploymentMode: 'Licensee-operated', installedAt: null, profileSource: 'default' };

async function openAbout(secretsProtectedAtRest: boolean): Promise<HTMLElement> {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'about', component: AboutPage }])] });
  const http = TestBed.inject(HttpTestingController);
  TestBed.inject(Session).me.set({
    user: { id: 'u1', name: 'Theo Tech', email: 'tech@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions: [], sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  } as never);
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl('/about');
  (await request(http, '/api/v1/about')).flush({ ...ABOUT, secretsProtectedAtRest });
  await nav;
  await settle(h);
  return h.routeNativeElement as HTMLElement;
}

describe('C-15 About page shows the key ring protection', () => {
  it('C15_AC2_GivenKeyRingNotEncrypted_WhenAboutOpened_ThenKeyRingNotEncryptedShown', async () => {
    const el = await openAbout(false);
    expect(el.textContent).toContain('1.0.0'); // control: the page loaded
    expect(el.textContent).toContain('Key ring not encrypted');
    expect(el.textContent).not.toContain('Encrypted with a certificate');
  });

  it('C15_AC2_GivenKeyRingEncrypted_WhenAboutOpened_ThenEncryptedWithCertificateShown', async () => {
    const el = await openAbout(true);
    expect(el.textContent).toContain('Encrypted with a certificate');
    expect(el.textContent).not.toContain('Key ring not encrypted');
  });
});
