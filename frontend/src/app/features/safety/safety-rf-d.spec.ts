import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { packRecordRoutes } from '../pack-records/pack.routes';
import { safetyRoutes } from './safety.routes';

/**
 * Run 12 review fix cluster D, Developer item O-1 (QA, red first; head a41a6eaa). GET /pack-records/{id} carries eligibleInspectorsApplicable
 * (true only when a slot of the record's type excludes the procedure-user set / requires a qualification; backend half in
 * backend/tests/Wrenchwell.Tests.Integration/Run12/RF_DTests.cs RDO1). The generic pack record detail asks GET
 * /pack-records/{id}/eligible-inspectors ONLY when that flag is true: a marker detail (flag false) makes no such request at all (today it
 * always asks and relies on the 404, F750); an inspection detail (flag true) asks and draws the panel. No record type is named in the
 * detail: the flag decides. Cross-org is not applicable to a frontend unit (the API answers the 404; RF_DTests covers it).
 * Ruling (Developer, O-1 conflict): a MISSING flag is treated as "do not ask" (the backend always sends it after the fix); safety-r3.spec.ts
 * fixtures that need the read carry the flag true (disclosed amendment "Run 12 RF-D (disclosed amendment, O-1)").
 * Also the R3 delta Low (inspections.ts certificate page): load() resets the shown certificate at its start, so navigating from one id to
 * another never shows the previous certificate while the new response is pending (RFD_CERT).
 * Synthetic fixtures (structure only), the harness of safety-r3.spec.ts.
 */

const S1 = { id: 's1', name: 'Houma Plant', shortCode: 'HP', city: 'Houma', country: 'US', timeZone: 'America/Chicago', status: 'active' };

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = () => new Promise((r) => setTimeout(r, 0));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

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

/** Opens the URL; every GET of the table is answered, and every GET to eligible-inspectors is RECORDED (and answered from the table when present). */
async function open(url: string, permissions: string[], table: Record<string, unknown>) {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      { path: 'records/pack', children: packRecordRoutes }, { path: 'safety', children: safetyRoutes }, { path: '**', component: Blank },
    ])],
  });
  const http = TestBed.inject(HttpTestingController);
  const session = TestBed.inject(Session);
  session.me.set({
    user: { id: 'u-me', name: 'Dana Whitfield', email: 'dana@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [S1],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  } as never);
  session.siteId.set('s1');
  const eligibleAsked: string[] = [];
  const watch = async (rounds: number) => {
    for (let i = 0; i < rounds; i++) {
      for (const r of http.match((x) => path(x).endsWith('/eligible-inspectors'))) {
        eligibleAsked.push(`${r.request.method} ${path(r.request)}`);
        const answer = table[path(r.request)];
        if (answer !== undefined) r.flush(answer as object);
        else r.flush({ type: 'urn:wrenchwell:problem:not-found', status: 404, title: 'Not found', detail: 'Pack record was not found.' }, { status: 404, statusText: 'Not Found' });
      }
      await pump(http, table, 1);
    }
  };
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await watch(8);
  await nav;
  await settle(h);
  await watch(6);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http, eligibleAsked };
}

// ------------------------------------------------------------------------------------------------ fixtures (synthetic, structure only)

const INSPECTION_LAYOUT = {
  layoutVersion: 1,
  fields: [
    { code: 'procedure', label: 'Procedure', kind: 'document_ref', required: true },
    { code: 'occurred_at', label: 'Date of inspection', kind: 'datetime', required: true },
    { code: 'performed_by', label: 'Performed by', kind: 'user_ref', required: true },
  ],
  entryKinds: [],
  statuses: [{ code: 'open', label: 'Open', closing: false, requiresVerb: null }, { code: 'locked', label: 'Certified', closing: true, requiresVerb: null }],
  lockOnSigning: true, starter: true,
};
const MARKER_LAYOUT = {
  layoutVersion: 1,
  fields: [
    { code: 'procedure', label: 'Procedure', kind: 'document_ref', required: true },
    { code: 'marker_kind', label: 'Marker', kind: 'choice', choices: ['rarely_used'], required: true },
    { code: 'reason', label: 'Reason', kind: 'text', required: true, maxLength: 1000 },
    { code: 'approver', label: 'Approver', kind: 'user_ref', required: true },
    { code: 'effective_on', label: 'Effective on', kind: 'date', required: true },
  ],
  statuses: [{ code: 'proposed', label: 'Proposed', closing: false }, { code: 'active', label: 'Active', closing: false }, { code: 'ended', label: 'Ended', closing: true, requiresVerb: 'approve' }],
  slotSigners: { '1': 'approver' },
};
const INSPECTION_TYPE = { code: 'lockout_inspection', name: 'Lockout inspection', regulated: true, levelNow: 'simple', packCode: 'safety_energy_control',
  statuses: INSPECTION_LAYOUT.statuses, fields: [], layout: INSPECTION_LAYOUT };
const MARKER_TYPE = { code: 'procedure_inspection_marker', name: 'Procedure inspection marker', regulated: true, levelNow: 'simple', packCode: 'safety_energy_control',
  statuses: MARKER_LAYOUT.statuses, fields: [], layout: MARKER_LAYOUT };

const RECORD = (over: Record<string, unknown>) => ({
  id: 'i1', siteId: 's1', siteName: 'Houma Plant', assetId: null, recordVersion: 1, rowVersion: 3, closedAt: null, sealedRegulated: false, addenda: [], signatures: [],
  lockedAt: null, warnings: [], layoutVersion: 1, ...over,
});
const INSPECTION = RECORD({
  recordTypeCode: 'lockout_inspection', recordTypeName: 'Lockout inspection', title: 'Inspection of LOTO-PRESS-3', status: 'open', layout: INSPECTION_LAYOUT,
  fields: { procedure: 'd1', occurred_at: '2026-11-17T15:00:00Z', performed_by: 'u-ins' }, eligibleInspectorsApplicable: true,
});
const MARKER = RECORD({
  recordTypeCode: 'procedure_inspection_marker', recordTypeName: 'Procedure inspection marker', title: 'LOTO-KILN-9 rarely used', status: 'proposed', layout: MARKER_LAYOUT,
  fields: { procedure: 'd1', marker_kind: 'rarely_used', reason: 'Used twice a year', approver: 'u-me', effective_on: '2026-11-18' }, eligibleInspectorsApplicable: false,
});
const PEOPLE = { items: [{ id: 'u-me', fullName: 'Dana Whitfield' }, { id: 'u-ins', fullName: 'Sam Ortiz' }] };

const TABLE = (record: object, slots: unknown[], extra: Record<string, unknown> = {}) => ({
  '/api/v1/pack-records/types': { items: [INSPECTION_TYPE, MARKER_TYPE] },
  '/api/v1/pack-records/i1': record,
  '/api/v1/pack-records/i1/signature-slots': { items: slots },
  '/api/v1/pack-records/i1/signatures': { items: [] },
  '/api/v1/pack-records/i1/signatures/pending': { items: [] },
  '/api/v1/pack-records/i1/links': { items: [] },
  '/api/v1/pack-records/i1/entries': { items: [] },
  '/api/v1/pack-records/i1/signature-policy': { level: 'simple', requires: ['password'], componentsRequired: 1 },
  '/api/v1/users': PEOPLE,
  '/api/v1/procedures': { items: [] },
  ...extra,
});

// ------------------------------------------------------------------------------------------------ R3 delta Low: certificate page reset

const CERT = (id: string, identifier: string, performer: string) => ({
  recordId: id, procedureIdentifier: identifier, revisionNo: 2, equipment: ['P-3 Press 3'], inspectionDate: '2026-11-17', employees: ['Lee Park'], pendingCount: 0,
  performedBy: performer, method: 'demonstration', result: 'satisfactory', openDeviationsAtCertification: 0, signerName: performer, meaning: 'certified', level: 'simple',
  hash: 'abcdef012345', hashAlg: 'sha256', layoutVersion: 1, signedAt: '2026-11-17T16:00:00Z', status: 'locked',
});

describe('Run 12 RF cluster D R3 delta Low: the certificate page never shows the previous certificate under a new id', () => {
  it('RFD_CERT_GivenCertificateOfI1Shown_WhenNavigatingToI2WhileItsResponseIsPending_ThenI1IsNoLongerShown', async () => {
    const o = await open('/safety/inspections/i1/certificate', ['pack_records.view'], { '/api/v1/pack-records/i1/certificate': CERT('i1', 'LOTO-PRESS-3', 'Sam Ortiz') });
    expect(text(o.el), 'set-up: the i1 certificate is shown').toContain('LOTO-PRESS-3');
    const nav = o.h.navigateByUrl('/safety/inspections/i2/certificate');
    await settle(o.h);
    const pending = o.http.match((r) => path(r) === '/api/v1/pack-records/i2/certificate');
    expect(pending.length, 'the i2 certificate is asked').toBe(1);
    expect(text(o.el), 'while i2 is pending, the i1 certificate is not shown under i2').not.toContain('LOTO-PRESS-3');
    pending[0].flush(CERT('i2', 'LOTO-SAW-1', 'Lee Park'));
    await nav;
    await settle(o.h);
    expect(text(o.el), 'sibling: the i2 certificate once answered').toContain('LOTO-SAW-1');
    expect(text(o.el)).not.toContain('LOTO-PRESS-3');
  });
});

describe('Run 12 RF cluster D O-1: the detail asks for eligible inspectors only when the record says they apply', () => {
  it('RFD_O1_GivenAMarkerWithTheFlagFalse_WhenTheDetailOpens_ThenNoEligibleInspectorsRequestIsMade', async () => {
    const o = await open('/records/pack/procedure_inspection_marker/i1', ['pack_records.view', 'pack_records.sign'], TABLE(MARKER, [
      { slotNo: 1, label: 'Approved by', meaning: 'approved', meaningLabel: 'Approved', signerMode: 'single', state: 'open', reason: null, allowOverride: false, signatures: [] },
    ]));
    expect(text(o.el), 'the marker detail is drawn').toContain('LOTO-KILN-9 rarely used');
    expect(o.eligibleAsked, 'eligibleInspectorsApplicable false: no GET /pack-records/{id}/eligible-inspectors').toEqual([]);
    expect(o.el.querySelector('[data-testid="pack-inspectors"]')).toBeNull();
  });

  it('RFD_O1_GivenARecordWithoutTheFlag_WhenTheDetailOpens_ThenNoEligibleInspectorsRequestIsMade_Ruling', async () => {
    const { eligibleInspectorsApplicable: _drop, ...noFlag } = INSPECTION as Record<string, unknown>;
    const o = await open('/records/pack/lockout_inspection/i1', ['pack_records.view', 'pack_records.edit'], TABLE(noFlag, []));
    expect(text(o.el), 'the detail is drawn').toContain('Inspection of LOTO-PRESS-3');
    expect(o.eligibleAsked, 'a missing flag means do not ask (Developer ruling)').toEqual([]);
  });

  it('RFD_O1_Sibling_GivenAnInspectionWithTheFlagTrue_WhenTheDetailOpens_ThenItAsksOnceAndDrawsThePanel', async () => {
    const o = await open('/records/pack/lockout_inspection/i1', ['pack_records.view', 'pack_records.edit', 'pack_records.sign'], TABLE(INSPECTION, [
      { slotNo: 1, label: 'Responsibility review', meaning: 'acknowledged', meaningLabel: 'Acknowledged', signerMode: 'group', state: 'open', reason: null, allowOverride: false, signatures: [] },
      { slotNo: 2, label: 'Certified by', meaning: 'certified', meaningLabel: 'Certified', signerMode: 'single', state: 'open', reason: null, allowOverride: false, signatures: [] },
    ], { '/api/v1/pack-records/i1/eligible-inspectors': { items: [{ userId: 'u-ins', name: 'Sam Ortiz' }], count: 1, excluded: [] } }));
    expect(o.eligibleAsked).toEqual(['GET /api/v1/pack-records/i1/eligible-inspectors']);
    expect(text(o.el.querySelector('[data-testid="pack-inspectors"]'))).toContain('Sam Ortiz');
  });
});
