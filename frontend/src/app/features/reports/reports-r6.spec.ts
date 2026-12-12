import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { HomeDashboard } from './home-switch';
import { PacketsPage } from './packets';

/**
 * Run 12 R6 screens (B30, red first):
 * - SAF-70 (S22, D12, F541, F917): Home answers the pack page safety_compliance (kind pack_page) to a Safety Coordinator: the eleven tiles in
 *   the server's order, a tile without a source reads "Not set up" with no number (never 0), every tile is a link, the page says what it is,
 *   and it offers no copy or edit.
 * - SAF-69 (S24, F531): the packets page offers the five pack record kinds; a record handed over by its screen
 *   (?record=pack_record:<id>&label=<title>) is requested as that kind without reading the record (a read-audited type writes a viewed row on
 *   a read); a kind chosen only from its record says so instead of looking up a typed number.
 */

const SITE = { id: 's1', name: 'Plant 1', shortCode: 'P1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-dana', name: 'Dana Ortiz', email: 'dana@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions,
    sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = () => new Promise((r) => setTimeout(r, 0));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
const button = (root: ParentNode, label: RegExp) => [...root.querySelectorAll('button')].find((b) => label.test(text(b))) as HTMLButtonElement | undefined;

async function request(http: HttpTestingController, url: string, method = 'GET', h?: { detectChanges(): void }): Promise<TestRequest> {
  for (let i = 0; i < 80; i++) {
    const found = http.match((r) => path(r) === url && r.method === method);
    if (found.length) return found[found.length - 1];
    await tick();
    h?.detectChanges();
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function pump(http: HttpTestingController, table: Record<string, unknown>, rounds = 8): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) r.flush(table[path(r.request)] as object);
    await tick();
  }
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await tick();
    h.detectChanges();
  }
}

@Component({ template: '' })
class Blank {}

async function open(component: unknown, routePath: string, url: string, permissions: string[], table: Record<string, unknown>) {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: routePath, component: component as never }, { path: '**', component: Blank }])] });
  const http = TestBed.inject(HttpTestingController);
  signInAs(permissions);
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await pump(http, table);
  await nav;
  await settle(h);
  await pump(http, table, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

// the server's pack page (PackDashboardPage.ViewAsync): kind list tiles; a not-set-up tile has notice "Not set up" and no value
const TITLES: [string, string, number | null][] = [
  ['safety.inspections_overdue', 'Procedure inspections due', 2], ['safety.procedures_gaps', 'Machines without an approved procedure', 4],
  ['permit_board', 'Permits open or expired', 1], ['safety.open_lockouts', 'Open lockouts', 3], ['safety.trucks_cranes_out_of_service', 'Trucks and cranes out of service', 0],
  ['safety.crane_certifications_overdue', 'Crane certifications overdue', null], ['safety.certs_training_expiring', 'Certifications and training expiring', 5],
  ['safety.incidents_open', 'Open incidents', 1], ['safety.inspections_due_soon', 'Procedure inspections due soon', 6], ['safety.inspection_deviations', 'Open inspection deviations', null],
  ['safety.responsibility_reviews', 'Responsibility reviews pending', 2],
];
const LINKS = ['/safety/inspections', '/safety/no-procedure', '/permits', '/safety/lockout', '/assets?status=out_of_service', '/records/pack/crane_component_certification',
  '/reports/compliance/cmp_qualifications', '/safety/incidents', '/safety/inspections', '/safety/inspections', '/reviews'];
const PAGE = {
  id: '00000000-0000-0000-0000-000000000000', kind: 'pack_page', name: 'Safety compliance', description: null, visibility: 'private', state: 'active', rowVersion: 1,
  layout: {}, audience: { roles: [], siteIds: [] }, actions: { canEdit: false, canCopy: false, canShare: false, canRetire: false }, isHome: true, link: null, pageCode: 'safety_compliance',
  // the server answers in position order; shuffled here so the page's own ordering is what the test sees
  tiles: TITLES.map(([ref, title, value], i) => ({
    id: null, kind: 'list', ref, title, position: i, settings: {}, value: value ?? undefined, unit: null, asOf: null, asOfText: null, live: value !== null, rag: null, ragText: null,
    reasonCode: value === null ? 'not_set_up' : null, notice: value === null ? 'Not set up' : null, restricted: false, link: LINKS[i], versionNo: null, scopeLabel: null, definitionLink: null,
  })).reverse(),
};

describe('Run 12 R6 screens: the safety and compliance page on Home (SAF-70, F541, F917)', () => {
  it('the eleven tiles in order; Not set up with no number; every tile a link; the page says what it is and offers no copy or edit', async () => {
    const { el } = await open(HomeDashboard, '', '/', ['reports.view'], { '/api/v1/reports/dashboards/home': PAGE });
    const tiles = [...el.querySelectorAll('article.rpt-tile')];
    expect(tiles.map((t) => text(t.querySelector('h3')))).toEqual(TITLES.map((x) => x[1]));
    const crane = tiles[5];
    expect(text(crane)).toContain('Not set up');
    expect(crane.querySelector('.rpt-fig'), 'no number on a tile that is not set up').toBeNull();
    expect(text(tiles[4].querySelector('.rpt-fig'))).toBe('0');
    for (const [i, t] of tiles.entries()) expect(t.querySelector('a'), `tile ${i + 1} is a link`).not.toBeNull();
    expect(text(el)).toContain('The page your role opens with.');
    expect(button(el, /^Copy/)).toBeUndefined();
    expect([...el.querySelectorAll('a')].some((a) => /^Edit/.test(text(a)))).toBe(false);
  });
});

describe('Run 12 R6 screens: the five pack record packet kinds (SAF-69, F531)', () => {
  it('the kind list offers procedure, pack record, permit, certification and asset safety history', async () => {
    const { el } = await open(PacketsPage, 'reports/packets', '/reports/packets', ['reports.view', 'reports.export', 'records.export'], { '/api/v1/reports/packets': [] });
    const kinds = [...(el.querySelector('#pk-type') as HTMLSelectElement).options].map((o) => text(o));
    for (const k of ['Procedure', 'Pack record', 'Permit', 'Certification', 'Asset safety history']) expect(kinds).toContain(k);
  });

  it('a pack record handed over by its screen is requested as kind pack_record without reading the record', async () => {
    const { el, h, http } = await open(PacketsPage, 'reports/packets', '/reports/packets?record=pack_record:inc-7&label=INC-0007', ['reports.view', 'reports.export', 'records.export'],
      { '/api/v1/reports/packets': [] });
    expect((el.querySelector('#pk-type') as HTMLSelectElement).value).toBe('pack_record');
    expect((el.querySelector('#pk-num') as HTMLInputElement).value).toBe('INC-0007');
    expect(http.match((r) => path(r).startsWith('/api/v1/pack-records')).length, 'the record is not read here').toBe(0);
    button(el, /^(Request packet|Create packet|Request)$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/exports', 'POST', h);
    expect(req.request.body).toEqual(expect.objectContaining({ kind: 'record_packet', entityType: 'pack_record', entityId: 'inc-7' }));
  });

  it('a kind chosen only from its record says so for a typed number (no lookup, no request)', async () => {
    const { el, h, http } = await open(PacketsPage, 'reports/packets', '/reports/packets', ['reports.view', 'reports.export', 'records.export'], { '/api/v1/reports/packets': [] });
    const sel = el.querySelector('#pk-type') as HTMLSelectElement;
    sel.value = 'permit';
    sel.dispatchEvent(new Event('change', { bubbles: true }));
    const num = el.querySelector('#pk-num') as HTMLInputElement;
    num.value = 'CSE-0042';
    num.dispatchEvent(new Event('input', { bubbles: true }));
    await settle(h);
    button(el, /^(Request packet|Create packet|Request)$/)!.click();
    await settle(h);
    expect(text(el)).toContain('Open the record and choose Request packet there');
    expect(http.match((r) => r.method === 'POST').length).toBe(0);
  });
});
