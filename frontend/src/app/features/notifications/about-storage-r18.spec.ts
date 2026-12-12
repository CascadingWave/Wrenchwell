import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { AboutPage } from './about';

/**
 * Run 18 R2 (E1b C6, FX18-18, F1967): the About page names the active file and backup storage provider (GET /api/v1/about field
 * storageProvider: Local, AzureBlob or S3) and nothing else about the storage (no account, container, bucket or endpoint).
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

async function openAbout(storageProvider: string | undefined): Promise<HTMLElement> {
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
  (await request(http, '/api/v1/about')).flush(storageProvider === undefined ? ABOUT : { ...ABOUT, storageProvider });
  await nav;
  await settle(h);
  return h.routeNativeElement as HTMLElement;
}

describe('FX18-18 About page shows the storage provider', () => {
  it('FX18_18_AC1_GivenLocal_WhenAboutOpened_ThenLocalVolumeShown', async () => {
    const el = await openAbout('Local');
    expect(el.textContent).toContain('1.0.0'); // control: the page loaded
    expect(el.textContent).toContain('File storage');
    expect(el.textContent).toContain('Local volume');
  });

  it('FX18_18_AC1_GivenAzureBlob_WhenAboutOpened_ThenAzureBlobShown', async () => {
    const el = await openAbout('AzureBlob');
    expect(el.textContent).toContain('Azure Blob storage');
    expect(el.textContent).not.toContain('Local volume');
  });

  it('FX18_18_AC1_GivenS3_WhenAboutOpened_ThenS3Shown', async () => {
    const el = await openAbout('S3');
    expect(el.textContent).toContain('S3 object storage');
  });

  it('FX18_18_AC2_GivenOlderServerWithoutField_WhenAboutOpened_ThenNotRecordedShown', async () => {
    const el = await openAbout(undefined);
    expect(el.textContent).toContain('File storage');
    expect(el.textContent).not.toContain('Local volume');
  });
});
