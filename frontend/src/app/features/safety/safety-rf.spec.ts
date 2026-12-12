import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { saf } from '../../core/strings/safety';
import { safetyRoutes } from './safety.routes';

/**
 * Run 12 review fix cluster A (QA, red first; work\fixitems_r1b.txt item (c)): the site-scoped Safety lists (/safety/no-procedure,
 * /safety/authorization-warnings) for a person with NO site of their own. Contract: no list request is sent (R1g D2, unchanged) and the page
 * shows an explanatory empty state that says the person has no site (the text names "site"), not the ordinary "nothing found" state
 * (saf.noProcedure.none / saf.warnings.none), which would read as "there is nothing to fix". Sibling: a person with a site and an empty
 * answer still gets the ordinary empty state. Synthetic fixtures.
 */

const S1 = { id: 's1', name: 'Houma Plant', shortCode: 'HP', city: 'Houma', country: 'US', timeZone: 'America/Chicago', status: 'active' };

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = () => new Promise((r) => setTimeout(r, 0));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

@Component({ template: '' })
class Blank {}

async function open(url: string, permissions: string[], sites: unknown[], answers: Record<string, unknown>) {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'safety', children: safetyRoutes }, { path: '**', component: Blank }])],
  });
  const http = TestBed.inject(HttpTestingController);
  const session = TestBed.inject(Session);
  session.me.set({
    user: { id: 'u-me', name: 'Dana Whitfield', email: 'dana@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites,
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  } as never);
  session.siteId.set('');
  const asked: string[] = [];
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  const round = async () => {
    for (const r of http.match((x) => x.method === 'GET')) {
      const p = path(r.request);
      if (p in answers) {
        if (p !== '/api/v1/users' && p !== '/api/v1/procedures') asked.push(p);
        r.flush(answers[p] as object);
      }
    }
    await tick();
    h.detectChanges();
  };
  for (let i = 0; i < 8; i++) await round();
  await nav;
  for (let i = 0; i < 12; i++) await round();
  return { el: h.routeNativeElement as HTMLElement, asked };
}

const PEOPLE = { items: [{ id: 'u2', fullName: 'Sam Ortiz' }] };
const NONE = { items: [], count: 0 };
const TABLE = { '/api/v1/users': PEOPLE, '/api/v1/procedures': { items: [] }, '/api/v1/assets/no-procedure': NONE, '/api/v1/qualifications/warnings': { items: [] } };

describe('Run 12 RF r1b (c): Safety lists explain an empty state when the person has no site', () => {
  it('RF_R1B_C_NOPROC_GivenNoSites_WhenOpened_ThenNoRequestAndAnEmptyStateNamingTheSite', async () => {
    const o = await open('/safety/no-procedure', ['assets.view'], [], TABLE);
    expect(o.asked, 'never asked without a site').toEqual([]);
    const empty = o.el.querySelector('ww-empty-state');
    expect(empty, 'an empty state is shown').not.toBeNull();
    expect(text(empty)).not.toContain(saf.noProcedure.none);
    expect(text(empty), 'the empty state explains that the person has no site').toMatch(/site/i);
  });

  it('RF_R1B_C_WARN_GivenNoSites_WhenOpened_ThenNoRequestAndAnEmptyStateNamingTheSite', async () => {
    const o = await open('/safety/authorization-warnings', ['qualifications.view'], [], TABLE);
    expect(o.asked, 'never asked without a site').toEqual([]);
    const empty = o.el.querySelector('ww-empty-state');
    expect(empty, 'an empty state is shown').not.toBeNull();
    expect(text(empty)).not.toContain(saf.warnings.none);
    expect(text(empty), 'the empty state explains that the person has no site').toMatch(/site/i);
  });

  it('RF_R1B_C_SIBLING_GivenASiteAndNoRows_WhenOpened_ThenTheOrdinaryEmptyState', async () => {
    const o = await open('/safety/no-procedure', ['assets.view'], [S1], TABLE);
    expect(o.asked).toContain('/api/v1/assets/no-procedure');
    expect(text(o.el.querySelector('ww-empty-state'))).toContain(saf.noProcedure.none);
  });
});
