import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { AppDialog, LeaveChoice } from '../shell/app-dialog';
import { Me, Session } from './session';

/**
 * Run 7 R2b, CO-R7-18 AC8 (row 33, UX1 minor list): the asset list remembers the last location in localStorage
 * (features/assets/asset-list.ts LAST_LOCATION_KEY 'ww.assets.lastLocation', today not user-keyed). Contract: signOut() and
 * clear() remove 'ww.assets.lastLocation' and the per-user key 'ww.assets.lastLocation.<userId>', so the next person on the same
 * browser starts with no remembered location (RED before the fix: the first user's chain persists). Reached through localStorage
 * only, so the file compiles today.
 */
@Component({ template: '' })
class Blank {}

const me = (user = 'u1', org = 'o1'): Me => ({
  user: { id: user, name: 'Ada Admin', email: 'admin@acme.test' },
  organization: { id: org, code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
  permissions: ['assets.view'], sites: [],
  session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
});

async function request(http: HttpTestingController, url: string, method: string): Promise<TestRequest> {
  for (let i = 0; i < 50; i++) {
    const found = http.match((r) => r.url === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

const SHARED = 'ww.assets.lastLocation';
const PER_USER = 'ww.assets.lastLocation.u1';

describe('CO-R7-18 AC8 sign-out clears the remembered asset location', () => {
  beforeEach(() => {
    localStorage.clear();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(), provideHttpClientTesting(),
        provideRouter([{ path: 'sign-in', component: Blank }, { path: '**', component: Blank }]),
        { provide: AppDialog, useValue: { confirmLeave: vi.fn(async (): Promise<LeaveChoice> => 'discard') } },
      ],
    });
  });

  afterEach(() => localStorage.clear());

  it('CO_R7_18_AC8_GivenRememberedLocation_WhenSignedOut_ThenSharedAndPerUserKeysGone', async () => {
    const session = TestBed.inject(Session);
    const http = TestBed.inject(HttpTestingController);
    session.me.set(me());
    localStorage.setItem(SHARED, JSON.stringify(['root-1', 'bldg-2']));
    localStorage.setItem(PER_USER, JSON.stringify(['root-1', 'bldg-2']));

    const done = session.signOut();
    (await request(http, '/api/v1/auth/sign-out', 'POST')).flush({});
    await done;

    expect(localStorage.getItem(SHARED), 'the shared remembered location is removed on sign-out').toBeNull();
    expect(localStorage.getItem(PER_USER), 'the per-user remembered location is removed on sign-out').toBeNull();
  });

  it('CO_R7_18_AC8_GivenRememberedLocation_WhenSessionCleared_ThenKeysGone', () => {
    const session = TestBed.inject(Session);
    session.me.set(me());
    localStorage.setItem(SHARED, JSON.stringify(['root-1']));
    localStorage.setItem(PER_USER, JSON.stringify(['root-1']));

    session.clear();

    expect(localStorage.getItem(SHARED)).toBeNull();
    expect(localStorage.getItem(PER_USER)).toBeNull();
  });
});
