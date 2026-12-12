import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { JobsPage } from './jobs';

/**
 * Run 7 fix round 3, FR-R7-5 (QA qa24, red first). GET /api/v1/jobs carries runtime { version, minimum, status: 'ok' | 'warn' }. The
 * Background jobs page (jobs.ts) shows one status line "Runtime {version} (minimum 10.0.15)"; when warn, "Update the .NET runtime to
 * 10.0.15 or newer." in a warning banner (an element of class ww-banner); when ok, no such banner. Seam: the page reads runtime from the
 * same /jobs answer it already loads (no other request is answered here).
 */

const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };
const UPDATE = 'Update the .NET runtime to 10.0.15 or newer.';

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' }, organization: ORG, permissions, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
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
  for (let i = 0; i < 5; i++) await new Promise((r) => setTimeout(r, 0));
  h.detectChanges();
}

const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

const row = { id: 'j1', kind: 'nightly_records', status: 'succeeded', queuedAt: '2026-11-12T02:00:00Z', startedAt: '2026-11-12T02:00:01Z', finishedAt: '2026-11-12T02:00:09Z',
  attempts: 1, failureDetail: null, alertRaised: false, canRetry: false, canCancel: false };

async function openJobs(runtime: Record<string, string>): Promise<HTMLElement> {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'admin/jobs', component: JobsPage }])] });
  const http = TestBed.inject(HttpTestingController);
  signInAs(['organization.view', 'organization.administer']);
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl('/admin/jobs');
  (await request(http, '/api/v1/jobs')).flush({ items: [row], total: 1, pageNumber: 1, pageSize: 25, runtime });
  await nav;
  await settle(h);
  await settle(h);
  return h.routeNativeElement as HTMLElement;
}

const banners = (el: HTMLElement) => [...el.querySelectorAll('.ww-banner')] as HTMLElement[];

describe('FR_R7_5 scr-plt-jobs-list runtime status', () => {
  it('FR_R7_5_GivenRuntimeWarn_WhenJobsShown_ThenRuntimeLineAndUpdateWarningBanner', async () => {
    const el = await openJobs({ version: '10.0.14', minimum: '10.0.15', status: 'warn' });
    expect(text(el)).toContain('Runtime 10.0.14 (minimum 10.0.15)');
    const warn = banners(el).filter((b) => text(b).includes(UPDATE));
    expect(warn.length, 'one warning banner naming the update').toBe(1);
    expect(warn[0].className, 'a warning, not an error or success banner').not.toMatch(/ww-banner--(error|success)/);
  });

  it('FR_R7_5_GivenRuntimeOk_WhenJobsShown_ThenRuntimeLineAndNoWarningBanner', async () => {
    const el = await openJobs({ version: '10.0.16', minimum: '10.0.15', status: 'ok' });
    expect(text(el)).toContain('Runtime 10.0.16 (minimum 10.0.15)');
    expect(text(el)).not.toContain(UPDATE);
    expect(banners(el).some((b) => /runtime/i.test(text(b))), 'no runtime banner when ok').toBe(false);
  });
});
