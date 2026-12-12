import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { PmList } from './pm-list';

/**
 * Run 7 R2b (QA, red first), CO-R7-16 AC8: the worker-status answer already carries unresolvableZoneSiteIds (G4-A6, server); the PM list shows
 * a second warning banner "<n> site(s) have a time zone the PM engine cannot resolve" with the count and a link to the site time zone screen
 * (/scheduling/time-zone) when the list is non-empty, and nothing when it is empty; the stale banner is unchanged.
 * QA assumptions: the banner is a [role="alert"] / [role="status"] / .ww-banner element whose text names the count and "time zone"; the link is
 * an <a> whose href starts with /scheduling/time-zone (or /sites/.../time-zone).
 */
@Component({ template: '' })
class Blank {}

const SITE = { id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const PM_URL = '/api/v1/scheduling/pm';
const WS_URL = `${PM_URL}/worker-status`;
const LIST = {
  items: [{
    id: 'pm1', number: 'PM-000012', name: 'Quarterly lube, transfer pumps', state: 'active', kind: 'maintenance', regulated: false, targetCount: 1,
    triggerSummary: 'Every 1 month (fixed)', nextDue: '2026-11-16', latestAllowed: null, nextDueTimeZone: 'America/Chicago', openOrders: 0,
  }],
};
const LOOKUPS = {
  '/api/v1/work-orders/lookups': { types: [], priorities: [], holdReasons: [], cancelReasons: [], declineReasons: [], sites: [{ id: 's1', name: 'Northgate Plant' }], locations: [] },
  '/api/v1/sites': [{ ...SITE }],
};

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = (ms = 0) => new Promise((r) => setTimeout(r, ms));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

async function open(ws: Record<string, unknown>, permissions = ['scheduling.view', 'scheduling.create', 'scheduling.edit']): Promise<HTMLElement> {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'scheduling/pm', component: PmList }, { path: '**', component: Blank }])],
  });
  const http = TestBed.inject(HttpTestingController);
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Pat Planner', email: 'pat@acme.test' }, organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
  const table: Record<string, unknown> = { ...LOOKUPS, [PM_URL]: LIST, [WS_URL]: ws };
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl('/scheduling/pm');
  for (let round = 0; round < 3; round++) {
    for (let i = 0; i < 8; i++) {
      for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) r.flush(table[path(r.request)] as object);
      await tick();
    }
    if (round === 0) await nav;
    for (let i = 0; i < 6; i++) { await tick(); h.detectChanges(); }
  }
  return h.routeNativeElement as HTMLElement;
}

const banners = (el: HTMLElement) => [...el.querySelectorAll('[role="alert"], [role="status"], .ww-banner')];
const zoneBanner = (el: HTMLElement) => banners(el).find((b) => /time zone/i.test(text(b)) && /cannot resolve|can ?not be resolved|unresolv/i.test(text(b)));

describe('scr-pm-list unresolvable-zone banner (PmList, CO-R7-16 AC8)', () => {
  it('CO_R7_16_AC8_GivenTwoUnresolvableZoneSites_WhenTheListOpens_ThenABannerWithTheCountAndALink', async () => {
    const el = await open({ lastSweepAt: '2026-11-10T09:15:00Z', stale: false, staleAfterMinutes: 180, unresolvableZoneSiteIds: ['s1', 's9'] });
    const b = zoneBanner(el);
    expect(b, 'the unresolvable-zone banner (RED today: none)').toBeTruthy();
    expect(text(b)).toMatch(/\b2\b/);
    const link = b?.querySelector('a');
    expect(link?.getAttribute('href') ?? '', 'a link to the site time zone screen').toMatch(/time-zone/);
    expect(text(el), 'the stale banner stays absent for a fresh heartbeat').not.toMatch(/PM generation has not run/);
  });

  it('CO_R7_16_AC8_GivenAnEmptyList_WhenTheListOpens_ThenNoZoneBanner', async () => {
    const el = await open({ lastSweepAt: '2026-11-10T09:15:00Z', stale: false, staleAfterMinutes: 180, unresolvableZoneSiteIds: [] });
    expect(zoneBanner(el)).toBeUndefined();
  });

  it('CO_R7_16_AC8_GivenStaleAndZones_WhenTheListOpens_ThenBothBannersAndTheStaleOneUnchanged', async () => {
    const el = await open({ lastSweepAt: '2026-11-04T09:15:00Z', stale: true, staleAfterMinutes: 30, unresolvableZoneSiteIds: ['s1'] });
    expect(banners(el).some((b) => /PM generation has not run since/.test(text(b))), 'the stale banner (unchanged)').toBe(true);
    expect(zoneBanner(el), 'the zone banner beside it').toBeTruthy();
  });
});
