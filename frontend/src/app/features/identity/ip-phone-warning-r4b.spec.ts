import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { TeamFormPage } from './teams';
import { UserIpRangesSection } from './user-sections';

/**
 * Run 8 R4b WEB (QA, red first): PLT-19-R8-AC1 as ruled by K8-52 - the phone warning is shown WHERE the allow-list is set, on the teams and the
 * users IP-range sections: the sentence "Phones on mobile data will be refused if this list is set" plus a link to the device settings
 * (/admin/devices/settings). The device settings screen states the effect read-only (asserted in features/devices/devices-r4b.spec.ts).
 * Spec-accuracy note: PLT-19-R8-AC1 also says "requires a confirmation" before saving; K8-52 rules a warning plus a link and names no
 * confirmation step, so no confirmation is asserted here (flagged for the Orchestrator; the existing own-lockout "Save anyway" confirmation
 * of the range form is unchanged and still covered by identity.spec.ts).
 */

const WARNING = 'Phones on mobile data will be refused if this list is set';
const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };
const ADMIN = ['teams.view', 'teams.create', 'teams.edit', 'teams.administer', 'users.view', 'users.administer', 'roles.view'];

beforeEach(() => {
  document.cookie = 'XSRF-TOKEN=spec; path=/';
});

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Ada Admin', email: 'admin@acme.test' }, organization: ORG, permissions, sites: [],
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

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

/** The warning sits in the IP-range section (next to the list being set), and the section links to the device settings. */
function expectWarning(section: Element): void {
  expect(text(section), 'the phone warning, in the IP-range section').toContain(WARNING);
  const link = section.querySelector('a[href="/admin/devices/settings"]');
  expect(link, 'a link to the device settings').toBeTruthy();
  expect(text(link).length, 'the link has a readable name').toBeGreaterThan(0);
}

const RANGE = { id: 'r1', appliesTo: 'team', userId: null, teamId: 't1', range: '203.0.113.0/24', description: 'Office', active: true, addedByName: 'Ada Admin', addedAt: '2026-04-10T12:00:00Z' };

describe('IP allow-list phone warning (PLT-19-R8-AC1, K8-52)', () => {
  it('R8R4B_IP_GivenTheTeamRecord_WhenItsIpRangesAreShown_ThenThePhoneWarningAndTheDeviceSettingsLink', async () => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'admin/teams/:id', component: TeamFormPage }])] });
    const http = TestBed.inject(HttpTestingController);
    signInAs(ADMIN);
    const harness = await RouterTestingHarness.create();
    const nav = harness.navigateByUrl('/admin/teams/t1');
    (await request(http, '/api/v1/sites')).flush([{ id: 's1', name: 'Northgate Plant', shortCode: 'NG1' }]);
    (await request(http, '/api/v1/teams/t1')).flush({ id: 't1', name: 'Riverside Maintenance', description: 'crew', siteId: 's1', status: 'active', rowVersion: 2,
      members: [], roles: [], ipRanges: [RANGE] });
    (await request(http, '/api/v1/users')).flush({ items: [], total: 0, pageNumber: 1, pageSize: 100 });
    (await request(http, '/api/v1/roles')).flush([]);
    await nav;
    await settle(harness.fixture);
    const el = harness.routeNativeElement as HTMLElement;
    const section = el.querySelector('#tm-ip-h')?.closest('section') ?? el;
    expectWarning(section);
  });

  it('R8R4B_IP_GivenTheUserRecord_WhenItsIpRangesAreShown_ThenThePhoneWarningAndTheDeviceSettingsLink', async () => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
    const http = TestBed.inject(HttpTestingController);
    signInAs(ADMIN);
    const f = TestBed.createComponent(UserIpRangesSection);
    f.componentRef.setInput('userId', 'u2');
    f.detectChanges();
    (await request(http, '/api/v1/users/u2/ip-ranges')).flush([{ ...RANGE, appliesTo: 'user', userId: 'u2', teamId: null }]);
    await settle(f);
    expectWarning(f.nativeElement as HTMLElement);
  });

  it('R8R4B_IP_GivenNoRangeYet_WhenAnAdministratorCanAddOne_ThenTheWarningIsAlreadyShownBeforeTheFirstRangeIsSet', async () => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
    const http = TestBed.inject(HttpTestingController);
    signInAs(ADMIN);
    const f = TestBed.createComponent(UserIpRangesSection);
    f.componentRef.setInput('userId', 'u2');
    f.detectChanges();
    (await request(http, '/api/v1/users/u2/ip-ranges')).flush([]);
    await settle(f);
    expectWarning(f.nativeElement as HTMLElement);
  });
});
