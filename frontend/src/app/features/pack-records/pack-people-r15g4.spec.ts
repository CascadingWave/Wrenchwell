import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';

/**
 * Run 15 Gate 4 (demo walkthrough D18, red first): the pack record page asked GET /pack-records/{id}/people for an external read-only
 * account ("Ravi Menon (external)": pack_records.view, inventory.view, assets.view), and the server answers the unknown-id 404 because the
 * people read needs a write right on the record (pack_records.edit, create or sign; PackRecordService.PeopleRecordWithTypeAsync).
 * - A viewer without any of those rights never asks for the record's people; the record still shows read-only.
 * - Siblings: each one of edit, create, sign alone still asks for them (the person field keeps its choice of names).
 * Synthetic data; the shape follows pack-r6b.spec.ts (that spec is not changed).
 */

const SITE = { id: 's1', name: 'Plant 1', shortCode: 'P1', city: 'Cedar Valley', country: 'US', timeZone: 'America/Chicago', status: 'active' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-ravi', name: 'Ravi Menon (external)', email: 'ravi@cedarvalley.test' },
    organization: { id: 'o1', code: 'cvf', name: 'Cedar Valley Foods', defaultTimeZone: 'America/Chicago' },
    permissions,
    sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = () => new Promise((r) => setTimeout(r, 0));
type Seen = { method: string; path: string }[];

async function pump(http: HttpTestingController, table: Record<string, unknown>, seen: Seen, rounds = 8): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match(() => true)) {
      const p = path(r.request);
      seen.push({ method: r.request.method, path: p });
      if (r.request.method === 'GET' && p in table) r.flush(table[p] as object);
      else if (r.request.method === 'GET') r.flush({ code: 'not_found', detail: 'The record was not found.' }, { status: 404, statusText: 'Not Found' });
    }
    await tick();
  }
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await tick();
    h.detectChanges();
  }
}

const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

@Component({ template: '' })
class Blank {}

function routeAt(paths: string[], list: Routes = appRoutes, prefix = ''): { full: string; route: Route } | undefined {
  for (const r of list) {
    const full = [prefix, r.path ?? ''].filter((x) => x !== '').join('/');
    if (paths.includes(full) && (r.loadChildren || r.loadComponent)) return { full, route: r };
    const inner = r.children ? routeAt(paths, r.children, full) : undefined;
    if (inner) return inner;
  }
  return undefined;
}

const TYPE_CODE = 'fda_corrective_action';
const STATUSES = [{ code: 'open', label: 'Open', closing: false }, { code: 'closed', label: 'Closed', closing: true }];
const LAYOUT = {
  layoutVersion: 1, lockOnSigning: false, statuses: STATUSES,
  fields: [
    { code: 'what_happened', label: 'What happened', kind: 'text', maxLength: 2000 },
    { code: 'decision_by', label: 'Decision recorded by', kind: 'user_ref' },
  ],
};
const TYPE = { code: TYPE_CODE, name: 'Corrective action (test)', regulated: true, levelNow: 'simple', packCode: 'food', statuses: STATUSES, layout: LAYOUT, fields: [] };
const RECORD = {
  id: 'ca1', recordTypeCode: TYPE_CODE, recordTypeName: 'Corrective action (test)', siteId: 's1', assetId: null, title: 'CA-0001', status: 'open',
  fields: { what_happened: 'Probe read out of tolerance', decision_by: null },
  recordVersion: 1, rowVersion: 1, closedAt: null, sealedRegulated: false, addenda: [], signatures: [], layoutVersion: 1, lockedAt: null, layout: LAYOUT, ownerView: false,
};
const TABLE: Record<string, unknown> = {
  '/api/v1/pack-records/types': [TYPE], '/api/v1/pack-records/ca1': RECORD, '/api/v1/sites': [SITE],
  '/api/v1/pack-records/ca1/signature-slots': [], '/api/v1/pack-records/ca1/signatures': [], '/api/v1/pack-records/ca1/signatures/pending': [],
  '/api/v1/pack-records/ca1/links': [], '/api/v1/pack-records/ca1/entries': [],
  '/api/v1/pack-records/ca1/retention': { recordId: 'ca1', recordTypeCode: TYPE_CODE, retainUntil: null, status: 'keep', text: 'Kept' },
  '/api/v1/pack-records/ca1/people': { items: [{ id: 'u-aisha', name: 'Aisha Khan' }] },
};

async function open(permissions: string[]) {
  const hit = routeAt(['records/pack']);
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      ...(hit ? [{ path: hit.full, loadChildren: hit.route.loadChildren, canActivate: hit.route.canActivate } as Route] : []),
      { path: '**', component: Blank },
    ])],
  });
  const http = TestBed.inject(HttpTestingController);
  signInAs(permissions);
  const seen: Seen = [];
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(`/records/pack/${TYPE_CODE}/ca1`);
  await pump(http, TABLE, seen);
  await nav;
  await settle(h);
  await pump(http, TABLE, seen, 6);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, seen };
}

const peopleAsked = (seen: Seen) => seen.filter((s) => s.method === 'GET' && s.path === '/api/v1/pack-records/ca1/people').length;
const EXTERNAL = ['pack_records.view', 'inventory.view', 'assets.view'];

describe('Run 15 Gate 4 (D18): the record people are asked only with a write right on the record', () => {
  it('R15G4_D18_GivenAReadOnlyExternalViewer_WhenTheRecordOpens_ThenThePeopleAreNotAskedAndTheRecordShows', async () => {
    const { el, seen } = await open(EXTERNAL);
    expect(text(el.querySelector('h1'))).toBe('CA-0001');
    expect(peopleAsked(seen), 'GET /pack-records/ca1/people is not asked without edit, create or sign').toBe(0);
    expect(text(el)).not.toContain('The record was not found.');
  });

  for (const right of ['pack_records.edit', 'pack_records.create', 'pack_records.sign']) {
    it(`R15G4_D18_SIBLING_GivenOnly_${right}_WhenTheRecordOpens_ThenThePeopleAreAsked`, async () => {
      const { seen } = await open([...EXTERNAL, right]);
      expect(peopleAsked(seen), `GET /pack-records/ca1/people is asked with ${right}`).toBeGreaterThan(0);
    });
  }
});
