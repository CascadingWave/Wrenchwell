import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { PermitNewPage } from './permit-new';
import { permitRoutes } from './permits.routes';

/**
 * Run 12 review fix cluster B (QA, red first; work\fixitems_r2.txt item 1, HIGH): scr-prm-new posts a permit on a LOCATION with the API's
 * subject kind value <c>location_node</c> (R5Values.SubjectLocation; the API accepts asset or location_node and answered 422 to "location").
 * The location is found by its search box (GET /locations?q=) and chosen in the location select; the POST /permits body then carries
 * subjectKind 'location_node' and subjectId the chosen location. Sibling: an asset permit still posts subjectKind 'asset'. The backend half
 * (the same body creates a permit, cross-org 404) is RF_R2Tests.RR1_*. Synthetic fixtures.
 */

const S1 = { id: 's1', name: 'Houma Plant', shortCode: 'HP', city: 'Houma', country: 'US', timeZone: 'America/Chicago', status: 'active' };

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = () => new Promise((r) => setTimeout(r, 0));

async function request(http: HttpTestingController, url: string, method = 'GET', h?: { detectChanges(): void }): Promise<TestRequest> {
  for (let i = 0; i < 80; i++) {
    const found = http.match((r) => path(r) === url && r.method === method);
    if (found.length) return found[found.length - 1];
    await tick();
    h?.detectChanges();
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function pump(http: HttpTestingController, table: Record<string, unknown>, rounds = 8, h?: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) r.flush(table[path(r.request)] as object);
    await tick();
    h?.detectChanges();
  }
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await tick();
    h.detectChanges();
  }
}

function set(c: Element | null, value: string): void {
  if (!c) throw new Error('no control');
  (c as HTMLInputElement).value = value;
  c.dispatchEvent(new Event('input', { bubbles: true }));
  c.dispatchEvent(new Event('change', { bubbles: true }));
}

function submit(root: ParentNode, key: string): void {
  const f = root.querySelector(`form[data-ww-form="${key}"]`) as HTMLFormElement | null;
  if (!f) throw new Error(`no form ${key}`);
  f.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
}

@Component({ template: '' })
class Blank {}

const FIELDS = [{ key: 'atmos', label: 'Atmosphere test', type: 'text', required: true }];
const TEMPLATE = { id: 'pt1', name: 'Confined space entry', versions: [{ id: 'v2', versionNo: 2, state: 'published', fieldsSchema: FIELDS, maxDurationMinutes: 480 }] };
const TABLE: Record<string, unknown> = {
  '/api/v1/users': { items: [{ id: 'u2', fullName: 'Sam Ortiz' }] },
  '/api/v1/checklists/permit-templates': { items: [{ id: 'pt1', name: 'Confined space entry', active: true }] },
  '/api/v1/checklists/permit-templates/pt1': TEMPLATE,
  '/api/v1/locations': { items: [{ id: 'loc-7', name: 'Tank farm', path: 'Houma Plant / Tank farm' }] },
};

async function ready() {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'permits', children: permitRoutes }, { path: '**', component: Blank }])],
  });
  const http = TestBed.inject(HttpTestingController);
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Dana Whitfield', email: 'dana@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions: ['work_orders.view', 'work_orders.execute'], sites: [S1],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
  TestBed.inject(Session).siteId.set('s1');
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl('/permits/new');
  await pump(http, TABLE);
  await nav;
  await settle(h);
  const el = h.routeNativeElement as HTMLElement;
  for (let i = 0; i < 20 && !el.querySelector('#pn-template option[value="pt1"]'); i++) await pump(http, TABLE, 1, h);
  set(el.querySelector('#pn-template'), 'pt1');
  for (let i = 0; i < 20 && !el.querySelector('#pn-f-atmos'); i++) await pump(http, TABLE, 1, h);
  await settle(h);
  set(el.querySelector('#pn-duration'), '90');
  set(el.querySelector('#pn-f-atmos'), 'O2 20.9');
  return { el, h, http };
}

describe('Run 12 RF r2 item 1: scr-prm-new posts a location permit with subjectKind location_node', () => {
  it('RF_R2_1_GivenALocationChosen_WhenSaved_ThenTheBodyCarriesLocationNodeAndTheLocation', async () => {
    const { el, h, http } = await ready();
    (el.querySelector('#pn-kind-l') as HTMLInputElement).click();
    await settle(h);
    set(el.querySelector('#pn-loc-q'), 'Tank');
    el.querySelector('#pn-loc-q')!.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true }));
    const search = await request(http, '/api/v1/locations', 'GET', h);
    expect(search.request.params.get('q')).toBe('Tank');
    search.flush(TABLE['/api/v1/locations'] as object);
    await settle(h);
    set(el.querySelector('#pn-loc'), 'loc-7');
    await settle(h);
    submit(el, 'prm-new');
    const post = await request(http, '/api/v1/permits', 'POST', h);
    expect(post.request.body.subjectKind, 'the API value of a location subject (item 1: "location" answered 422)').toBe('location_node');
    expect(post.request.body).toEqual(expect.objectContaining({ subjectId: 'loc-7', permitTemplateVersionId: 'v2', requestedDurationMinutes: 90 }));
  });

  it('RF_R2_1_SIBLING_GivenAnAssetChosen_WhenSaved_ThenTheBodyCarriesAsset', async () => {
    const { el, h, http } = await ready();
    (h.routeDebugElement!.componentInstance as PermitNewPage).asset.set({ id: 'a1', label: 'TK-4 Tank 4' });
    h.detectChanges();
    submit(el, 'prm-new');
    const post = await request(http, '/api/v1/permits', 'POST', h);
    expect(post.request.body).toEqual(expect.objectContaining({ subjectKind: 'asset', subjectId: 'a1' }));
  });
});
