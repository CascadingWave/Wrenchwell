import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { Session } from '../../core/session';
import { SafetyNav } from './safety-nav';
import { safetyRoutes } from './safety.routes';

/**
 * Run 12 R6 screens (B30, red first; F514, F727, F1009): the R6 entry points of the lazy safety tree, safety/incidents (the incident log: a
 * redirect to the generic pack record list of the incident type) and safety/dashboard (the safety and compliance page: a redirect to Home,
 * which answers the pack page to a Safety Coordinator), are reached from the Safety sub-nav as the R3 and R5 screens are (never a shell menu
 * item), each shown by the verb its target needs (pack_records.view; reports.view). REL-R7-2-AC4 (every route reachable) needs the link.
 */

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-dana', name: 'Dana Ortiz', email: 'dana@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions,
    sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

function links(permissions: string[]): Record<string, string | null> {
  TestBed.configureTestingModule({ providers: [provideRouter([])] });
  signInAs(permissions);
  const fx = TestBed.createComponent(SafetyNav);
  fx.detectChanges();
  return Object.fromEntries([...(fx.nativeElement as HTMLElement).querySelectorAll('a')].map((a) => [(a.textContent ?? '').trim(), a.getAttribute('href')]));
}

describe('Run 12 R6 screens: the Safety sub-nav reaches the incident log and the safety and compliance page (F727, F1009)', () => {
  it('a Safety Coordinator (pack_records.view and reports.view) sees Incidents and Safety and compliance', () => {
    const l = links(['pack_records.view', 'reports.view']);
    expect(l['Incidents']).toBe('/safety/incidents');
    expect(l['Safety and compliance']).toBe('/safety/dashboard');
  });

  it('each entry needs its target verb', () => {
    const l = links(['pack_records.view']);
    expect(l['Incidents']).toBe('/safety/incidents');
    expect(l['Safety and compliance']).toBeUndefined();
  });

  it('both targets stay redirects inside the lazy safety tree (no component, no notice: F922)', () => {
    for (const p of ['incidents', 'dashboard']) {
      const r = safetyRoutes.find((x) => x.path === p);
      expect(r?.redirectTo, p).toBeTruthy();
      expect(r?.data?.['noticeCode'], p).toBeUndefined();
    }
  });
});
