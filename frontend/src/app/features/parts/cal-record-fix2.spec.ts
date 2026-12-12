import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { partRoutes } from './parts.routes';

/**
 * Run 16 review fix round 2 (orchestrator review R5 at a8e11da8), the calibration record form's method document revision picker (cal-record.ts at
 * b74ea50c). Red first; synthetic fixtures (the cal-record-r16.spec.ts shapes and harness, copied: existing specs are not edited).
 * OR26 (cal-record.ts:622-625) a stored revision the reader cannot see (the view's extension carries procedureDocumentRevisionId but no
 *      procedureDocumentTitle / procedureDocumentRevisionNo) leaves storedMethod null, so methodLine() is null: no marker and no Clear control, and
 *      the hidden id is sent on every save (the server answers 422). CONTRACT: whenever ext.procedureDocumentRevisionId is set, the marker
 *      [data-testid="cal-method-chosen"] shows (a generic text when there is no title) with a button inside it; clicking that button and saving
 *      sends extension.procedureDocumentRevisionId null on the PUT.
 * OR27 (cal-record.ts:462 pickDoc) choosing another document in #cr-mdoc keeps the old procedureDocumentRevisionId: the screen shows nothing chosen
 *      but the save stores a revision of the document the person moved away from. CONTRACT: choosing another document clears the chosen revision
 *      (the PUT sends null) unless a revision of the new document is then picked (the PUT sends that one).
 */
@Component({ template: '' })
class Blank {}

const SITE = { id: 's1', name: 'North Plant', shortCode: 'NP1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const INV = ['inventory.view', 'inventory.create', 'inventory.edit', 'inventory.export', 'assets.view', 'documents.view'];
const path = (r: { url: string }) => r.url.split('?')[0];
const tick = (ms = 0) => new Promise((r) => setTimeout(r, ms));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

const PROFILE = {
  applies: true, profileCode: 'food.instrument_calibration', version: '1.0.2', kinds: ['calibration', 'accuracy_check'],
  requiredFields: { calibration: ['occurred_at', 'procedure'], accuracy_check: ['occurred_at'] }, environmentRequired: false,
  toleranceModes: ['absolute', 'percent_of_reading', 'percent_of_span'], roundingSet: null, returnRequiresPass: true,
};
const POINT = {
  id: 'p1', pointNo: 1, nominalValue: 100, unit: 'C', asFoundValue: 100.2, asLeftValue: 100.2, tolerancePlus: 0.5, toleranceMinus: 0.5, foundInTolerance: true, leftInTolerance: true,
  toleranceMode: 'absolute', toleranceInput: 0.5, span: null, foundLimit: 0.5, leftLimit: 0.5, foundRunId: null, leftRunId: null, foundFormulaText: null, leftFormulaText: null,
};
const EXT = (over: Record<string, unknown> = {}) => ({
  recordKind: 'calibration', occurredAt: '2026-11-20T15:30:00Z', lateEntry: false, lateReason: null, procedureDocumentRevisionId: null, procedureText: 'SOP-12 rev 3',
  standardAssetId: null, standardAssetTag: null, standardCertExpiry: null, environmentText: null, adjustmentMade: false, correctionReason: null, sourceWorkOrderId: null,
  pmCycleId: null, profileCode: 'food.instrument_calibration', profileVersion: '1.0.2', ...over,
});
const VIEW = (ext: Record<string, unknown> = {}) => ({
  id: 'c1', number: 'CAL-0001', state: 'draft', assetId: 'a1', assetName: 'Gauge', assetTag: 'GA-7', siteId: 's1', performedOn: '2026-11-20', performedByUserId: null,
  performedByName: null, provider: 'Lab A', standardUsed: 'RP-09 Reference probe', standardCertificateRef: null, certificateFileId: null, result: 'pass', nextDue: '2027-11-20',
  approvedAt: null, approvedBy: null, approvedByName: null, correctsRecordId: null, followUpWorkOrderId: null, followUpWorkOrderNumber: null, note: null,
  createdAt: '2026-11-20T16:00:00Z', createdBy: 'u-me', createdByName: 'Avery Admin', instrumentStatus: 'current', points: [POINT], impactedWorkOrders: null, impactNote: null,
  allowedActions: [], rowVersion: 1, correctedByRecordIds: [], pmCycleId: null, extension: EXT(ext),
});

const PICK = { items: [
  { id: 'd12', title: 'SOP-12 Gauge calibration', currentRevisionNo: 3, ownerKind: 'asset', assetId: 'a2', assetClassId: null },
  { id: 'd13', title: 'SOP-13 Thermometer check', currentRevisionNo: 2, ownerKind: 'asset', assetId: 'a2', assetClassId: null },
] };
const REV = (id: string, n: number, state: string) => ({ id, revisionNo: n, state, approvedByUserId: null, approvedByName: null, approvedAt: null, effectiveDate: null,
  supersededAt: null, fileObjectId: 'f' + id, fileName: 'sop.pdf', uploadedByUserId: 'u1', uploadedByName: 'Avery', uploadedAt: '2026-10-01T00:00:00Z', revisionNote: null });
const DETAIL = (id: string, title: string, revisions: unknown[]) => ({ id, title, ownerKind: 'asset', assetId: 'a2', assetClassId: null, controlledDocumentId: null,
  status: 'active', approvalRequired: true, currentRevisionNo: 3, revisions, links: [], canApprove: false, rowVersion: 2 });
const D12 = DETAIL('d12', 'SOP-12 Gauge calibration', [REV('r2', 2, 'approved'), REV('r3', 3, 'approved')]);
const D13 = DETAIL('d13', 'SOP-13 Thermometer check', [REV('s1', 1, 'superseded'), REV('s2', 2, 'approved')]);

type Answer = { body: unknown; status?: number };
let http: HttpTestingController;
let harness: RouterTestingHarness;

async function pump(table: Record<string, Answer>, rounds = 8, ms = 0): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) {
      const a = table[path(r.request)];
      if (a.status && a.status >= 400) r.flush(a.body as object, { status: a.status, statusText: 'x' });
      else r.flush(a.body as object);
    }
    await tick(ms);
    harness.detectChanges();
  }
}

async function open(table: Record<string, Answer>): Promise<HTMLElement> {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'parts', children: partRoutes }, { path: '**', component: Blank }])],
  });
  http = TestBed.inject(HttpTestingController);
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions: INV, allSitesPermissions: INV, sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  } as never);
  harness = await RouterTestingHarness.create();
  const nav = harness.navigateByUrl('/parts/calibration/c1');
  await pump(table);
  await nav;
  for (let i = 0; i < 6; i++) await pump(table, 2);
  return harness.routeNativeElement as HTMLElement;
}

const BASE = (view: unknown, extra: Record<string, Answer> = {}): Record<string, Answer> => ({
  '/api/v1/inventory/calibration': { body: [] },
  '/api/v1/inventory/calibration/c1': { body: view },
  '/api/v1/inventory/calibration/profile': { body: PROFILE },
  '/api/v1/assets/a1': { body: { id: 'a1', tag: 'GA-7', name: 'Gauge', siteTimeZone: 'America/Chicago' } },
  ...extra,
});

async function search(el: HTMLElement, q: string, table: Record<string, Answer>): Promise<void> {
  const box = el.querySelector('#cr-mdoc-q') as HTMLInputElement | null;
  expect(box, 'the search input #cr-mdoc-q').not.toBeNull();
  box!.value = q;
  box!.dispatchEvent(new Event('input'));
  box!.dispatchEvent(new Event('change'));
  await pump(table, 8, 50);
}

async function choose(el: HTMLElement, selector: string, value: string, table: Record<string, Answer>): Promise<void> {
  const s = el.querySelector(selector) as HTMLSelectElement | null;
  expect(s, `the select ${selector}`).not.toBeNull();
  s!.value = value;
  s!.dispatchEvent(new Event('change'));
  await pump(table, 6);
}

/** Submits the form and answers the PUT; the extension.procedureDocumentRevisionId sent. */
async function savedRevision(el: HTMLElement): Promise<unknown> {
  (el.querySelector('form.cr-form') as HTMLFormElement).dispatchEvent(new Event('submit'));
  await tick();
  const put = http.expectOne((r) => r.method === 'PUT' && path(r) === '/api/v1/inventory/calibration/c1');
  const sent = (put.request.body as { extension: Record<string, unknown> }).extension['procedureDocumentRevisionId'];
  put.flush(VIEW());
  return sent;
}

describe('Run 16 review fix round 2: the method document revision picker (OR26, OR27)', () => {
  afterEach(() => { try { TestBed.inject(HttpTestingController).match(() => true); } catch { /* not configured */ } });

  // Expected red (b74ea50c): storedMethod is null without a title, methodLine() is null, so [data-testid="cal-method-chosen"] (and its Clear button) is absent.
  it('OR26_GivenAStoredRevisionTheReaderCannotSee_WhenTheDraftOpens_ThenAMarkerWithAClearControlShows', async () => {
    const el = await open(BASE(VIEW({ procedureDocumentRevisionId: 'rx', procedureDocumentId: null, procedureDocumentTitle: null, procedureDocumentRevisionNo: null })));
    const marker = el.querySelector('[data-testid="cal-method-chosen"]');
    expect(marker, 'a chosen-method marker for the hidden stored revision').not.toBeNull();
    expect(text(marker).length, 'the marker has a text').toBeGreaterThan(0);
    expect(marker!.querySelector('button'), 'a Clear control inside the marker').not.toBeNull();
  });

  // Expected red (b74ea50c): there is no Clear control to click (the marker is absent), so the hidden id 'rx' is sent again.
  it('OR26_GivenAHiddenStoredRevision_WhenClearedAndSaved_ThenThePutSendsNull', async () => {
    const el = await open(BASE(VIEW({ procedureDocumentRevisionId: 'rx', procedureDocumentId: null, procedureDocumentTitle: null, procedureDocumentRevisionNo: null })));
    const clear = el.querySelector('[data-testid="cal-method-chosen"] button') as HTMLButtonElement | null;
    expect(clear, 'the Clear control of the hidden stored revision').not.toBeNull();
    clear!.click();
    harness.detectChanges();
    expect(el.querySelector('[data-testid="cal-method-chosen"]'), 'nothing chosen after Clear').toBeNull();
    expect(await savedRevision(el)).toBeNull();
  });

  // Expected red (b74ea50c): pickDoc('d13') leaves procedureDocumentRevisionId 'r3' (document SOP-12), so the PUT sends 'r3'.
  it('OR27_GivenARevisionOfOneDocument_WhenAnotherDocumentIsChosenWithoutARevision_ThenThePutSendsNull', async () => {
    const table = BASE(VIEW(), { '/api/v1/documents': { body: PICK }, '/api/v1/documents/d12': { body: D12 }, '/api/v1/documents/d13': { body: D13 } });
    const el = await open(table);
    await search(el, 'SOP', table);
    await choose(el, '#cr-mdoc', 'd12', table);
    await choose(el, '#cr-mrev', 'r3', table);
    expect(text(el.querySelector('[data-testid="cal-method-chosen"]'))).toContain('SOP-12 Gauge calibration, revision 3'); // set-up control
    await choose(el, '#cr-mdoc', 'd13', table);
    expect(el.querySelector('[data-testid="cal-method-chosen"]'), 'nothing chosen after the document changed').toBeNull();
    expect(await savedRevision(el)).toBeNull();
  });

  // Pin (green at b74ea50c): after the document change, picking a revision of the new document sends that revision.
  it('OR27_GivenAnotherDocument_WhenItsRevisionIsPicked_ThenThePutSendsThatRevision', async () => {
    const table = BASE(VIEW(), { '/api/v1/documents': { body: PICK }, '/api/v1/documents/d12': { body: D12 }, '/api/v1/documents/d13': { body: D13 } });
    const el = await open(table);
    await search(el, 'SOP', table);
    await choose(el, '#cr-mdoc', 'd12', table);
    await choose(el, '#cr-mrev', 'r3', table);
    await choose(el, '#cr-mdoc', 'd13', table);
    await choose(el, '#cr-mrev', 's2', table);
    expect(text(el.querySelector('[data-testid="cal-method-chosen"]'))).toContain('SOP-13 Thermometer check, revision 2');
    expect(await savedRevision(el)).toBe('s2');
  });
});
