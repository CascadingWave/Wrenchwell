import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { ExportListPage } from './exports';
import { PolicyDetailPage } from './retention';

/**
 * Run 13 R5, FX13-4 (QA, red first) frontend items:
 * - AC9 (retention hint): a holder of retention.acknowledge_floor on SOME sites only sees no acknowledge control and the hint
 *   "You can acknowledge a lower period only when you hold this right at every site." (retention.ts:368 shows nothing today); an all-sites
 *   holder sees the control and no hint; a non-holder sees neither.
 * - AC6 (F1112): GET /exports answers {items, truncated, truncatedAt} (contract r5_contract.md item 9; SA-65 the cap is 200 rows); with
 *   truncated true the list shows "List cut at 200 rows; narrow the filter" and the rows; with truncated false no cut message.
 * Fixture pattern: retention-r6.spec.ts (signInAs with allSitesPermissions, pump of the GET table). Values synthetic.
 */

const SITE = { id: 's1', name: 'Plant 1', shortCode: 'P1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const HINT = 'You can acknowledge a lower period only when you hold this right at every site.';

function signInAs(permissions: string[], allSitesPermissions: string[] = []): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Luis Ortega', email: 'luis@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions,
    allSitesPermissions,
    sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = () => new Promise((r) => setTimeout(r, 0));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

// Run 13 Gate 4 (relay item 3, disclosed existing-test change): a path may also carry response headers (the exports list tells its cut in
// X-Truncated and X-Truncated-At, its body a bare array)
async function pump(http: HttpTestingController, table: Record<string, unknown>, rounds = 8, headers: Record<string, Record<string, string>> = {}): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) r.flush(table[path(r.request)] as object, { headers: headers[path(r.request)] ?? {} });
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

const RT = {
  id: 'rt-veh', code: 'fleet_vehicle_file', name: 'Vehicle file', owningModule: 'records', tableName: 'app.pack_record', triggerEvent: 'closed',
  purgeSupported: false, description: 'Vehicle file records', regulated: true, packCode: 'fleet', levelNow: 'simple',
  floorValue: 12, floorUnit: 'month', floorCitation: 'Test source (QA)', acknowledgment: null,
};
const RET_TABLE = {
  '/api/v1/records/record-types': [RT], '/api/v1/records/policies': [], '/api/v1/records/proposals': [], '/api/v1/records/record-types/fleet_vehicle_file/signature-levels': [],
};

async function openRetention(permissions: string[], allSitesPermissions: string[] = []) {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'records/retention/:id', component: PolicyDetailPage }, { path: '**', component: Blank }])] });
  const http = TestBed.inject(HttpTestingController);
  signInAs(permissions, allSitesPermissions);
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl('/records/retention/rt-veh');
  await pump(http, RET_TABLE);
  await nav;
  await settle(h);
  await pump(http, RET_TABLE, 4);
  await settle(h);
  return h.routeNativeElement as HTMLElement;
}

describe('Run 13 R5 FX13-4-AC9: the one-site acknowledge-floor holder sees the hint', () => {
  it('a holder on Plant 1 only: no holder form, the hint is shown (red today)', async () => {
    const el = await openRetention(['records.view', 'retention.acknowledge_floor'], []);
    expect(el.querySelector('form[data-ww-form="retention-holder-ack"]')).toBeNull();
    expect(text(el)).toContain(HINT);
  });

  it('a holder on all sites: the holder form and no hint (guard)', async () => {
    const el = await openRetention(['records.view', 'retention.acknowledge_floor'], ['retention.acknowledge_floor']);
    expect(el.querySelector('form[data-ww-form="retention-holder-ack"]')).not.toBeNull();
    expect(text(el)).not.toContain(HINT);
  });

  it('a non-holder: neither form nor hint (guard)', async () => {
    const el = await openRetention(['records.view', 'records.administer'], ['records.administer']);
    expect(el.querySelector('form[data-ww-form="retention-holder-ack"]')).toBeNull();
    expect(text(el)).not.toContain(HINT);
  });
});

function exportRow(i: number) {
  return {
    id: `x${i}`, reference: `EXP-${String(i).padStart(4, '0')}`, kind: 'tenant_full', scopeSummary: 'Whole organization', requestedByName: 'Dana Whitfield',
    requestedAt: '2026-11-20T15:00:00Z', completedAt: null, schemaVersion: '1', rowCount: null, fileCount: null, formats: ['electronic'], chainResult: 'pending',
    retentionSummary: null, deliveredTo: null, outputFileId: null, jobStatus: 'queued', jobId: null,
  };
}

async function openExports(body: unknown, headers: Record<string, string> = {}) {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'records/exports', component: ExportListPage }, { path: '**', component: Blank }])] });
  const http = TestBed.inject(HttpTestingController);
  signInAs(['records.view', 'records.export'], ['records.export']);
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl('/records/exports');
  const table = { '/api/v1/exports': body };
  const hdrs = { '/api/v1/exports': headers };
  await pump(http, table, 8, hdrs);
  await nav;
  await settle(h);
  await pump(http, table, 4, hdrs);
  await settle(h);
  return h.routeNativeElement as HTMLElement;
}

describe('Run 13 R5 FX13-4-AC6 (F1112): a cut export list says it is cut', () => {
  it('truncated true: the cut message with the count and the rows (red today)', async () => {
    // Run 13 Gate 4 (relay item 3): the bare array with the cut in the headers (was {items, truncated: true, truncatedAt: 200})
    const el = await openExports(Array.from({ length: 3 }, (_, i) => exportRow(i + 1)), { 'X-Truncated': 'true', 'X-Truncated-At': '200' });
    expect(text(el)).toContain('List cut at 200 rows; narrow the filter');
    expect(text(el)).toContain('EXP-0001');
  });

  it('truncated false: no cut message and the rows (red today: the object answer is not read)', async () => {
    // Run 13 Gate 4 (relay item 3): the bare array, X-Truncated false (was {items, truncated: false, truncatedAt: null})
    const el = await openExports([exportRow(1)], { 'X-Truncated': 'false' });
    expect(text(el)).not.toContain('narrow the filter');
    expect(text(el)).toContain('EXP-0001');
  });
});
