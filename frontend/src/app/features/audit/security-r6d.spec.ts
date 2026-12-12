import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { en } from '../../core/i18n';
import { SecurityEventsPage } from './audit';

const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Auditor', email: 'auditor@acme.test' }, organization: ORG, permissions, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

/** Waits for the screen to issue a request (navigation and loading are asynchronous), then returns it. */
async function request(http: HttpTestingController, url: string): Promise<TestRequest> {
  for (let i = 0; i < 50; i++) {
    const found = http.match((r) => r.url === url);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no request to ${url}`);
}

async function settle(h: RouterTestingHarness): Promise<void> {
  for (let i = 0; i < 5; i++) await new Promise((r) => setTimeout(r, 0));
  h.detectChanges();
}

const EMPTY_REPORT = {
  asOf: '2026-10-31T12:00:00Z', from: '2026-10-25', to: '2026-10-31',
  countsByKind: { failed_sign_in: 0, permission_denied: 0, lockout: 0, admin_change: 0 }, days: [], events: [],
};

describe('scr-aud-security-events with an unreadable source (PLT-26 AC3)', () => {
  let http: HttpTestingController;
  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'audit/security', component: SecurityEventsPage }])],
    });
    http = TestBed.inject(HttpTestingController);
    signInAs(['audit.view', 'audit.export']);
  });

  async function open(answer: (r: TestRequest) => void): Promise<HTMLElement> {
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/audit/security');
    answer(await request(http, '/api/v1/audit/security'));
    await nav;
    await settle(h);
    return h.routeNativeElement as HTMLElement;
  }

  it('shows unavailable, not none recorded, when the security-event source answers 503 (PLT-26 AC3)', async () => {
    const el = await open((r) => r.flush({ type: 'x', title: 'Service unavailable', status: 503, detail: 'down' }, { status: 503, statusText: 'Unavailable' }));
    const banner = el.querySelector('.ww-banner--unavailable');
    expect(banner).not.toBeNull();
    expect(banner?.textContent).toContain(en.security.unavailableTitle);
    expect(banner?.textContent).toContain(en.security.unavailableBody);
    // nothing reads as an empty period or a zero count
    expect(el.textContent).not.toContain(en.security.empty);
    expect(el.querySelectorAll('[data-testid^="count-"]').length).toBe(0);
    expect(el.querySelector('table')).toBeNull();
    // the export of a report that could not be read is not offered; a retry is
    expect([...el.querySelectorAll('button')].map((b) => b.textContent?.trim())).not.toContain(en.security.exportCsv);
    expect([...el.querySelectorAll('button')].map((b) => b.textContent?.trim())).toContain(en.common.retry);
  });

  it('shows unavailable when the source cannot be reached at all (status 0) (PLT-26 AC3)', async () => {
    const el = await open((r) => r.error(new ProgressEvent('error'), { status: 0, statusText: 'Unknown Error' }));
    expect(el.querySelector('.ww-banner--unavailable')?.textContent).toContain(en.security.unavailableTitle);
    expect(el.textContent).not.toContain(en.security.empty);
  });

  it('control: a readable source with no events says none recorded with the period, never unavailable (PLT-26 AC3)', async () => {
    const el = await open((r) => r.flush(EMPTY_REPORT));
    expect(el.textContent).toContain(en.security.empty);
    expect(el.textContent).toContain('2026-10-25');
    expect(el.textContent).toContain('2026-10-31');
    expect(el.querySelector('.ww-banner--unavailable')).toBeNull();
    expect(el.textContent).not.toContain(en.security.unavailableTitle);
  });
});
