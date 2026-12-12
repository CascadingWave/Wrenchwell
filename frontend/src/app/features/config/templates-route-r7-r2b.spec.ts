import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { ActivatedRouteSnapshot, CanActivateFn, Router, RouterStateSnapshot, UrlTree, provideRouter } from '@angular/router';
import { Session } from '../../core/session';
import { configRoutes } from './config.routes';

/**
 * Run 7 R2b, CO-R7-18 AC6 (row 23, lead E1): the notification templates page is guarded by organization.view while its API
 * (NotificationEndpoints.cs:49, notifications.view) needs notifications.view, so a person with organization.view only enters
 * and then gets a 403. Contract: the route 'admin/settings/templates' is guarded by notifications.view: without it the guard
 * answers the no-access page (/denied) before any API call; with it the guard lets the person in.
 */
@Component({ template: '' })
class Blank {}

const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' }, organization: ORG, permissions, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

async function runGuards(): Promise<(boolean | UrlTree)[]> {
  const route = configRoutes.find((r) => r.path === 'admin/settings/templates');
  expect(route, 'the templates route exists').toBeTruthy();
  const guards = (route!.canActivate ?? []) as CanActivateFn[];
  expect(guards.length, 'the templates route is guarded').toBeGreaterThan(0);
  const out: (boolean | UrlTree)[] = [];
  for (const g of guards) {
    const r = await TestBed.runInInjectionContext(() => g({} as ActivatedRouteSnapshot, { url: '/admin/settings/templates' } as RouterStateSnapshot));
    out.push(r as boolean | UrlTree);
  }
  return out;
}

describe('CO-R7-18 AC6 templates route guard', () => {
  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: '**', component: Blank }])],
    });
  });

  it('CO_R7_18_AC6_GivenOrganizationViewWithoutNotificationsView_WhenOpeningTemplates_ThenNoAccessPage', async () => {
    signInAs(['organization.view']);
    const results = await runGuards();
    const denied = results.find((r) => r instanceof UrlTree) as UrlTree | undefined;
    expect(denied, 'the guard refuses a person without notifications.view (RED today: organization.view lets them in)').toBeTruthy();
    expect(TestBed.inject(Router).serializeUrl(denied!)).toBe('/denied');
  });

  it('CO_R7_18_AC6_GivenNotificationsViewAndOrganizationView_WhenOpeningTemplates_ThenAllowed', async () => {
    signInAs(['organization.view', 'notifications.view']);
    const results = await runGuards();
    expect(results.every((r) => r === true)).toBe(true);
  });

  it('CO_R7_18_AC6_GivenNotificationsViewOnly_WhenOpeningTemplates_ThenAllowed', async () => {
    signInAs(['notifications.view']);
    const results = await runGuards();
    expect(results.every((r) => r === true), 'notifications.view alone reaches the table (the API rule; RED today)').toBe(true);
  });
});
