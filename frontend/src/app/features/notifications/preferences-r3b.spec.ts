import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { PreferencesPage } from './preferences';
import { PreferencesView } from './models';

// Run 3 R3b (QA, red first): WOM-33-AC4 / contract F50 on the existing preference screen (no rename). The new work order types are
// listed like any other; the emergency one has no switch; the page states that Wrenchwell sends email and in-app notices only and
// that emergencies need a phone call (product copy in the client, not the server's pushNote); no push or SMS control exists.

const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };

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

describe('scr-ntf-preferences R3b work order types (WOM-33-AC4)', () => {
  let http: HttpTestingController;
  const VIEW: PreferencesView = {
    types: [
      { typeCode: 'work_order_emergency', typeName: 'Emergency work order', emergency: true, inApp: true, email: true, defaultChannels: ['in_app', 'email'] },
      { typeCode: 'work_order_assigned', typeName: 'Work order assigned to you', emergency: false, inApp: true, email: true, defaultChannels: ['in_app', 'email'] },
      { typeCode: 'work_order_overdue', typeName: 'Work order overdue', emergency: false, inApp: true, email: false, defaultChannels: ['in_app', 'email'] },
    ],
    quietHours: { start: null, end: null, days: [] }, digest: 'none', timeZone: 'America/Chicago', version: 1, locked: false,
    pushNote: 'Push notifications are not available in this version.',
  };

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'account/notifications', component: PreferencesPage }])] });
    http = TestBed.inject(HttpTestingController);
    TestBed.inject(Session).me.set({
      user: { id: 'u-me', name: 'Toni Tech', email: 'toni@acme.test' }, organization: ORG, permissions: [], sites: [],
      session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
    });
  });

  async function open(): Promise<HTMLElement> {
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/account/notifications');
    (await request(http, '/api/v1/notifications/preferences')).flush(VIEW);
    await nav;
    await settle(h);
    return h.routeNativeElement as HTMLElement;
  }

  it('lists the work order types; the emergency type has no switch', async () => {
    const el = await open();
    const rows = [...el.querySelectorAll('tbody tr')];
    const emergency = rows.find((r) => r.textContent?.includes('Emergency work order'));
    const assigned = rows.find((r) => r.textContent?.includes('Work order assigned to you'));
    expect(emergency).toBeTruthy();
    expect(assigned).toBeTruthy();
    expect(emergency!.querySelectorAll('input').length).toBe(0);
    expect(assigned!.querySelectorAll('input[type="checkbox"]').length).toBe(2);
  });

  it('states email and in-app only with a phone fallback for emergencies, and offers no push or SMS control', async () => {
    const el = await open();
    const text = el.textContent ?? '';
    expect(/email and in-app/i.test(text)).toBe(true);
    expect(/phone/i.test(text)).toBe(true);
    const labels = [...el.querySelectorAll('label')].map((l) => l.textContent ?? '');
    expect(labels.some((l) => /push|sms/i.test(l))).toBe(false);
  });
});
