import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { cfg } from '../../core/strings/config';
import { when, whenIn, setDisplayZone } from '../records/common';
import { zoneAbbr } from './common';
import { Session } from '../../core/session';
import { SiteAddPage, SiteDetailPage, SiteListPage, emptySite, parseCoordinates, patternSummary, validatePattern, validateSite } from './sites';

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' }, organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [],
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
  for (let i = 0; i < 5; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

function type(el: HTMLElement, selector: string, value: string): void {
  const input = el.querySelector(selector) as HTMLInputElement;
  input.value = value;
  input.dispatchEvent(new Event('input'));
  input.dispatchEvent(new Event('change'));
}

describe('whenIn: site-local time with the zone named (PLT-39, C5)', () => {
  it('is correct on both sides of the spring daylight-saving change (America/Chicago 2026-03-08)', () => {
    expect(whenIn('2026-03-08T07:59:00Z', 'America/Chicago')).toBe('2026-03-08 01:59 CST');
    expect(whenIn('2026-03-08T08:00:00Z', 'America/Chicago')).toBe('2026-03-08 03:00 CDT');
  });

  it('is correct on both sides of the autumn change (America/Chicago 2026-11-01), the repeated hour told apart by its zone', () => {
    expect(whenIn('2026-11-01T06:30:00Z', 'America/Chicago')).toBe('2026-11-01 01:30 CDT');
    expect(whenIn('2026-11-01T07:30:00Z', 'America/Chicago')).toBe('2026-11-01 01:30 CST');
  });

  it('names each zone for the same instant, and when() keeps its output in the organization zone', () => {
    expect(whenIn('2026-10-30T15:00:00Z', 'America/New_York', true)).toBe('2026-10-30 11:00:00 EDT');
    expect(whenIn(null, 'America/Chicago')).toBe('—');
    setDisplayZone('America/Chicago');
    expect(when('2026-10-30T15:00:00Z')).toBe(whenIn('2026-10-30T15:00:00Z', 'America/Chicago'));
    expect(zoneAbbr('America/Chicago', '2026-01-15T12:00:00Z')).toBe('CST');
    expect(zoneAbbr('America/Chicago', '2026-07-15T12:00:00Z')).toBe('CDT');
  });
});

describe('site form rules', () => {
  const ok = { ...emptySite(), name: 'Harbor Annex', addressLine1: '1 Sample Street', city: 'Springfield', country: 'US', timeZone: 'America/Chicago' };

  it('a site without a time zone is refused at that field only', () => {
    expect(validateSite(ok)).toEqual({});
    expect(validateSite({ ...ok, timeZone: '' })).toEqual({ timeZone: 'Choose a time zone' });
    expect(validateSite({ ...ok, name: '  ' })).toEqual({ name: 'Enter a site name' });
    expect(validateSite({ ...ok, shortCode: 'x'.repeat(41), country: 'USA', coordinates: '95, 10' })).toEqual({
      shortCode: 'Use 40 characters or fewer.', country: cfg.siteForm.countryInvalid, coordinates: cfg.siteForm.coordinatesInvalid,
    });
  });

  it('coordinates parse from one box into two numbers', () => {
    expect(parseCoordinates('39.7817, -89.6501')).toEqual({ latitude: 39.7817, longitude: -89.6501 });
    expect(parseCoordinates('')).toBeNull();
    expect(parseCoordinates('north')).toBeUndefined();
  });

  it('the working pattern needs an end after its start (PLT-39 AC5) and summarises grouped days', () => {
    expect(validatePattern([{ weekday: 1, working: true, start: '14:30', end: '06:00' }])).toEqual({ day1: cfg.calendar.endAfterStart });
    expect(validatePattern([{ weekday: 1, working: true, start: '06:00', end: '06:00' }])).toEqual({ day1: cfg.calendar.endAfterStart });
    expect(validatePattern([{ weekday: 2, working: false, start: '14:30', end: '06:00' }])).toEqual({});
    const week = [1, 2, 3, 4, 5].map((weekday) => ({ weekday, start: '06:00', end: '14:30' }));
    expect(patternSummary(week)).toEqual(['Mon-Fri 06:00-14:30']);
  });
});

const SITE_A = {
  id: 's1', name: 'Northgate Plant', shortCode: 'NG1', addressLine1: '100 Example Way', addressLine2: null, city: 'Springfield', region: 'IL', postalCode: null, country: 'US',
  latitude: 39.7817, longitude: -89.6501, timeZone: 'America/Chicago', contactName: 'Sam Supervisor', contactDetails: null, status: 'active', rowVersion: 4, updatedAt: '2026-10-29T14:02:00Z',
};
const SITE_B = { ...SITE_A, id: 's2', name: 'Riverside Depot', shortCode: 'RD2', timeZone: 'America/New_York' };

function bed(): HttpTestingController {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      { path: 'admin/sites', component: SiteListPage },
      { path: 'admin/sites/new', component: SiteAddPage },
      { path: 'admin/sites/:id', component: SiteDetailPage },
    ])],
  });
  return TestBed.inject(HttpTestingController);
}

async function openSite(http: HttpTestingController, site: typeof SITE_A, query = '', existing?: RouterTestingHarness): Promise<{ el: HTMLElement; h: RouterTestingHarness }> {
  const h = existing ?? (await RouterTestingHarness.create());
  const nav = h.navigateByUrl(`/admin/sites/${site.id}${query}`);
  (await request(http, `/api/v1/sites/${site.id}`)).flush(site);
  if (!existing) (await request(http, '/api/v1/time-zones')).flush(['America/Chicago', 'America/New_York']);
  await nav;
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h };
}

describe('scr-plt-site-add', () => {
  it('refuses a site without a time zone at the field and sends no POST', async () => {
    const http = bed();
    signInAs(['sites.view', 'sites.create']);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/admin/sites/new');
    (await request(http, '/api/v1/time-zones')).flush(['America/Chicago', 'America/New_York']);
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    expect(el.querySelector('label[for="tz"]')?.textContent).toContain('(required)');
    expect(el.querySelector('fieldset legend')?.textContent).toBe('Address');
    type(el, '#sn', 'Harbor Annex');
    type(el, '#sa1', '1 Sample Street');
    type(el, '#sci', 'Springfield');
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    await settle(h);
    expect(el.querySelector('[role="alert"]')?.textContent).toContain('Fix 1 fields before saving');
    expect(el.querySelector('#tz-e')?.textContent).toBe('Choose a time zone');
    expect(el.querySelector('#tz')?.getAttribute('aria-describedby')).toBe('tz-e');
    expect(el.querySelector('#sn-e')).toBeNull();
    http.expectNone((r) => r.method === 'POST');
  });
});

describe('scr-plt-site-detail', () => {
  it('two sites in two zones each show their own zone (PLT-39 AC1, AC2)', async () => {
    const http = bed();
    signInAs(['sites.view', 'sites.edit']);
    const a = await openSite(http, SITE_A);
    expect(a.el.querySelector('h1')?.textContent).toBe('Site: Northgate Plant (NG1)');
    expect(a.el.querySelector('[data-testid="zone-line"]')?.textContent).toMatch(/^Times for this site are shown in America\/Chicago \(C[DS]T\)\.$/);
    expect(a.el.querySelector('[data-testid="updated-line"]')?.textContent).toBe('Last changed 2026-10-29 09:02 CDT.');
    const b = await openSite(http, SITE_B, '', a.h);
    expect(b.el.querySelector('[data-testid="zone-line"]')?.textContent).toMatch(/America\/New_York \(E[DS]T\)/);
    expect(b.el.querySelector('[data-testid="updated-line"]')?.textContent).toBe('Last changed 2026-10-29 10:02 EDT.');
  });

  it('a closed site is locked: banner and disabled form, no Save', async () => {
    const http = bed();
    signInAs(['sites.view', 'sites.edit']);
    const { el } = await openSite(http, { ...SITE_A, status: 'closed' });
    expect(el.querySelector('.ww-banner--locked')?.textContent).toContain('This site is closed');
    await new Promise((r) => setTimeout(r, 0));
    expect((el.querySelector('#sn') as HTMLInputElement).disabled).toBe(true);
    expect([...el.querySelectorAll('button')].some((x) => x.textContent?.trim() === 'Save')).toBe(false);
  });

  it('review fix F7: on edit the time zone is read-only with a link to the time-zone screen, and Save sends the zone unchanged', async () => {
    const http = bed();
    signInAs(['sites.view', 'sites.edit']);
    const { el, h } = await openSite(http, SITE_A);
    const tz = el.querySelector('#tz') as HTMLInputElement;
    expect(tz.tagName).toBe('INPUT');
    expect(tz.readOnly).toBe(true);
    expect(tz.value).toBe('America/Chicago');
    expect(el.querySelector('select#tz')).toBeNull();
    const link = el.querySelector('[data-testid="zone-change-link"]') as HTMLAnchorElement;
    expect(link.textContent?.trim()).toBe(cfg.siteForm.zoneChangeLink);
    expect(link.getAttribute('href')).toBe('/sites/s1/time-zone');
    el.querySelector('form')!.dispatchEvent(new Event('submit'));
    await settle(h);
    const put = await request(http, '/api/v1/sites/s1', 'PUT');
    expect(put.request.body.timeZone).toBe('America/Chicago');
    put.flush(SITE_A);
    await settle(h);
  });

  it('refuses a working pattern whose end is before its start and sends nothing (PLT-39 AC5)', async () => {
    const http = bed();
    signInAs(['sites.view', 'sites.edit']);
    const { el, h } = await openSite(http, SITE_A, '?tab=calendar');
    (await request(http, '/api/v1/sites/s1/calendar')).flush({
      siteId: 's1', timeZone: 'America/Chicago', calendarId: 'cal1', effectiveFrom: '2026-01-01',
      pattern: [1, 2, 3, 4, 5].map((weekday) => ({ weekday, start: '06:00', end: '14:30' })),
      exceptions: [
        { id: 'x1', date: '2026-11-26', kind: 'closed', start: null, end: null, repeatsYearly: false, note: 'Thanksgiving', state: 'current', supersededById: null, enteredAt: '2026-09-02T15:00:00Z' },
        { id: 'x0', date: '2026-11-26', kind: 'closed', start: '12:00', end: '17:00', repeatsYearly: false, note: null, state: 'superseded', supersededById: 'x1', enteredAt: '2026-06-15T15:00:00Z' },
      ],
    });
    await settle(h);
    const rows = [...el.querySelectorAll('tbody tr')].map((r) => r.textContent ?? '');
    expect(rows[0]).toContain('Mon-Fri 06:00-14:30');
    expect(rows[1]).toContain('2026-11-26 closed (Thanksgiving)');
    expect(rows[1]).toContain('Current');
    expect(rows[2]).toContain('Superseded');
    [...el.querySelectorAll('button')].find((b) => b.textContent?.trim() === 'Set working pattern')!.click();
    await settle(h);
    type(el, '#we1', '05:00');
    await settle(h);
    [...el.querySelectorAll('form')].find((f) => f.textContent?.includes('Save working pattern'))!.dispatchEvent(new Event('submit'));
    await settle(h);
    expect(el.querySelector('#we1-e')?.textContent).toBe(cfg.calendar.endAfterStart);
    expect(el.querySelector('#we1')?.getAttribute('aria-describedby')).toBe('we1-e');
    http.expectNone((r) => r.method === 'PUT');
  });

  it('a site of another organization or out of scope reads as not found', async () => {
    const http = bed();
    signInAs(['sites.view']);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/admin/sites/other');
    (await request(http, '/api/v1/sites/other')).flush({ type: 't', title: 'Not found', status: 404, detail: 'x' }, { status: 404, statusText: 'Not Found' });
    await nav;
    await settle(h);
    expect((h.routeNativeElement as HTMLElement).querySelector('.ww-empty h2')?.textContent).toBe('This record does not exist or was removed');
  });
});

describe('scr-plt-site-list', () => {
  it('shows the no-site-scope state to a user who cannot add (PLT-11 AC1)', async () => {
    const http = bed();
    signInAs(['sites.view']);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/admin/sites');
    const req = await request(http, '/api/v1/sites');
    expect(req.request.params.get('status')).toBe('active');
    req.flush([]);
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    expect(el.querySelector('.ww-empty')?.textContent).toContain('No sites are assigned to you');
    expect(el.querySelector('.ww-empty')?.textContent).toContain('This is not an error.');
    // UX1 rule 9.4: the main action is shown disabled with the reason, never as a working Add site
    expect(el.querySelector('.ww-empty')?.textContent).not.toContain('Add site');
    expect(el.querySelector('a[href="/admin/sites/new"]')).toBeNull();
    expect((el.querySelector('.ww-mainaction button') as HTMLButtonElement | null)?.disabled).toBe(true);
  });

  it('names sites with their short code and offers no close action without sites.close', async () => {
    const http = bed();
    signInAs(['sites.view']);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/admin/sites');
    (await request(http, '/api/v1/sites')).flush([{ id: 's1', name: 'Northgate Plant', shortCode: 'NG1', addressLine1: '100 Example Way', city: 'Springfield', region: 'IL', country: 'US', timeZone: 'America/Chicago', status: 'active' }]);
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    const cells = [...el.querySelectorAll('tbody td')].map((c) => c.textContent?.trim());
    expect(cells.slice(0, 4)).toEqual(['Northgate Plant (NG1)', '100 Example Way, Springfield', 'America/Chicago', 'Open']);
    expect(el.textContent).not.toContain('Close site');
  });
});
