import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import * as cal from './cal-r6';
import { partRoutes } from './parts.routes';

/**
 * Run 16 R5 frontend, written red first. Synthetic data only.
 *
 * FX16-44 (RS-R5-5; spec R5 4.13): the procedure document-revision picker on the calibration record form (a draft or a new record at a profile site).
 * CONTRACT (exact; the Developer builds to it):
 * - Markup inside the form's profile fields: a search input id="cr-mdoc-q" name="methodDocumentQuery" whose <label for="cr-mdoc-q"> text starts with
 *   "Method document"; the search runs on the input's change event (Enter or leaving the field; not on page open: LAZY), as
 *   GET /api/v1/documents?q=<text> (the existing pick list, {items: [{id, title, currentRevisionNo, ...}]}).
 * - A select id="cr-mdoc" name="methodDocumentId" listing the found documents (option value = document id, text = title); choosing one runs
 *   GET /api/v1/documents/{id} (DocumentDetailView {title, revisions: [{id, revisionNo, state, ...}]}).
 * - A select id="cr-mrev" name="procedureDocumentRevisionId" listing ONLY the revisions with state "approved", newest first; option value = revision
 *   id, option text exactly "{title}, revision {n}". The chosen id is sent as extension.procedureDocumentRevisionId on POST and PUT
 *   (extensionBody reads ExtForm.procedureDocumentRevisionId; blank = null). A draft that already stores one keeps sending it (show() maps it).
 * - The saved (approved) view shows the method document as a link to /documents/{procedureDocumentId} with the text "{title}, revision {n}" from the
 *   view's extension.procedureDocumentTitle and extension.procedureDocumentRevisionNo (server contract, Run16RoundR5ProcedureRevisionTests).
 * - Pure helpers in cal-r6.ts (looked up by name): approvedRevisions(detail) -> [{id, revisionNo}] approved only, newest first;
 *   revisionSummary(title, n) -> "{title}, revision {n}".
 *
 * FX16-46 / FX16-47 (spec R5 4.15): the APPROVED calibration view mounts <ww-food-source-offers sourceKind="calibration" [sourceId]="record id"
 * [offers]="offers"> for a caller with pack_records.view, the offers read from GET /api/v1/pack-records/offers?kind=calibration&id=<id> ({items:
 * [{recordTypeCode, label, draftFromUrl}]}); the component itself reads GET /api/v1/pack-records/by-source?kind=calibration&id=<id>. Nothing is
 * created on open (no POST). No pack_records.view: neither read is made and no panel shows. A draft record makes neither read.
 */
type Fn = (...args: unknown[]) => unknown;
const h = cal as unknown as Record<string, Fn | undefined>;
const fn = (name: string) => (h[name] ?? (() => { throw new Error(`${name} is not built`); })) as Fn;

@Component({ template: '' })
class Blank {}

const SITE = { id: 's1', name: 'North Plant', shortCode: 'NP1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const INV = ['inventory.view', 'inventory.create', 'inventory.edit', 'inventory.export', 'assets.view', 'documents.view'];
const PACK = ['pack_records.view', 'pack_records.create'];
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
const VIEW = (over: Record<string, unknown> = {}, ext: Record<string, unknown> = {}) => ({
  id: 'c1', number: 'CAL-0001', state: 'draft', assetId: 'a1', assetName: 'Gauge', assetTag: 'GA-7', siteId: 's1', performedOn: '2026-11-20', performedByUserId: null,
  performedByName: null, provider: 'Lab A', standardUsed: 'RP-09 Reference probe', standardCertificateRef: null, certificateFileId: null, result: 'pass', nextDue: '2027-11-20',
  approvedAt: null, approvedBy: null, approvedByName: null, correctsRecordId: null, followUpWorkOrderId: null, followUpWorkOrderNumber: null, note: null,
  createdAt: '2026-11-20T16:00:00Z', createdBy: 'u-me', createdByName: 'Avery Admin', instrumentStatus: 'current', points: [POINT], impactedWorkOrders: null, impactNote: null,
  allowedActions: [], rowVersion: 1, correctedByRecordIds: [], pmCycleId: null, extension: EXT(ext), ...over,
});
const APPROVED = (result: string, ext: Record<string, unknown> = {}) => VIEW({ state: 'approved', result, approvedByName: 'Sam Lead', approvedAt: '2026-11-21T10:00:00Z' }, ext);

const PICK = { items: [{ id: 'd12', title: 'SOP-12 Gauge calibration', currentRevisionNo: 4, ownerKind: 'asset', assetId: 'a2', assetClassId: null }] };
const REV = (id: string, n: number, state: string) => ({ id, revisionNo: n, state, approvedByUserId: null, approvedByName: null, approvedAt: null, effectiveDate: null,
  supersededAt: null, fileObjectId: 'f' + n, fileName: 'sop.pdf', uploadedByUserId: 'u1', uploadedByName: 'Avery', uploadedAt: '2026-10-01T00:00:00Z', revisionNote: null });
// revision 2 approved (an older approved row), revision 3 approved, revision 4 draft, revision 1 superseded: the list offers 3 then 2
const DETAIL = { id: 'd12', title: 'SOP-12 Gauge calibration', ownerKind: 'asset', assetId: 'a2', assetClassId: null, controlledDocumentId: null, status: 'active',
  approvalRequired: true, currentRevisionNo: 3, revisions: [REV('r1', 1, 'superseded'), REV('r2', 2, 'approved'), REV('r4', 4, 'draft'), REV('r3', 3, 'approved')],
  links: [], canApprove: false, rowVersion: 2 };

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

async function open(url: string, table: Record<string, Answer>, perms = INV): Promise<{ el: HTMLElement; urls: string[] }> {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'parts', children: partRoutes }, { path: '**', component: Blank }])],
  });
  http = TestBed.inject(HttpTestingController);
  const urls = track();
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions: perms, allSitesPermissions: perms, sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  } as never);
  harness = await RouterTestingHarness.create();
  const nav = harness.navigateByUrl(url);
  await pump(table);
  await nav;
  for (let i = 0; i < 6; i++) await pump(table, 2);
  return { el: harness.routeNativeElement as HTMLElement, urls };
}

const BASE = (view: unknown, extra: Record<string, Answer> = {}): Record<string, Answer> => ({
  '/api/v1/inventory/calibration': { body: [] },
  '/api/v1/inventory/calibration/c1': { body: view },
  '/api/v1/inventory/calibration/profile': { body: PROFILE },
  '/api/v1/assets/a1': { body: { id: 'a1', tag: 'GA-7', name: 'Gauge', siteTimeZone: 'America/Chicago' } },
  ...extra,
});

/**
 * Records every request the page makes: wraps HttpTestingController.match (used by pump and expectOne) so each open request is logged as
 * "METHOD url-with-params" when first seen; requests the caller's predicate does not take are kept open (put back for a later match).
 */
function track(): string[] {
  held.length = 0;
  logged.clear();
  const urls: string[] = [];
  const orig = http.match.bind(http);
  (http as unknown as { match: typeof http.match }).match = ((m: Parameters<typeof http.match>[0]) => {
    const all = [...held.splice(0), ...orig(() => true)];
    for (const r of all) if (!logged.has(r)) { logged.add(r); urls.push(`${r.request.method} ${r.request.urlWithParams}`); }
    const keep = all.filter((r) => (typeof m === 'function' ? (m as (x: unknown) => boolean)(r.request) : true));
    held.push(...all.filter((x) => !keep.includes(x)));
    return keep;
  }) as typeof http.match;
  return urls;
}
const held: TestRequest[] = [];
const logged = new Set<TestRequest>();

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

describe('Run 16 R5 calibration helpers (FX16-44)', () => {
  it('FX16_44_GivenADocumentDetail_ThenApprovedRevisionsNewestFirst', () => {
    expect(fn('approvedRevisions')(DETAIL)).toEqual([{ id: 'r3', revisionNo: 3 }, { id: 'r2', revisionNo: 2 }]);
    expect(fn('approvedRevisions')({ revisions: [] })).toEqual([]);
    expect(fn('approvedRevisions')(null)).toEqual([]);
  });

  it('FX16_44_GivenATitleAndNumber_ThenTheSummaryLine', () => {
    expect(fn('revisionSummary')('SOP-12 Gauge calibration', 3)).toBe('SOP-12 Gauge calibration, revision 3');
  });

  it('FX16_44_GivenAChosenRevision_ThenTheExtensionBodyCarriesIt', () => {
    const b = fn('extensionBody')({ recordKind: 'calibration', occurredAt: '', procedureDocumentRevisionId: 'r3' }, 'UTC') as Record<string, unknown>;
    expect(b['procedureDocumentRevisionId']).toBe('r3');
    const none = fn('extensionBody')({ recordKind: 'calibration', occurredAt: '', procedureDocumentRevisionId: ' ' }, 'UTC') as Record<string, unknown>;
    expect(none['procedureDocumentRevisionId']).toBeNull();
  });
});

describe('Run 16 R5 calibration record screen: method document picker (FX16-44)', () => {
  it('FX16_44_AC1_GivenADraft_WhenOpened_ThenThePickerIsLazy', async () => {
    const { el, urls } = await open('/parts/calibration/c1', BASE(VIEW()));
    const label = el.querySelector('label[for="cr-mdoc-q"]');
    expect(label, 'label for #cr-mdoc-q').not.toBeNull();
    expect(text(label)).toMatch(/^Method document/);
    expect(urls.filter((u) => u.startsWith('GET /api/v1/documents')), 'no document read before the person searches').toEqual([]);
  });

  it('FX16_44_AC1_GivenASearchAndADocument_ThenOnlyApprovedRevisionsNewestFirstAndThePutSendsTheChoice', async () => {
    const table = BASE(VIEW(), { '/api/v1/documents': { body: PICK }, '/api/v1/documents/d12': { body: DETAIL } });
    const { el } = await open('/parts/calibration/c1', table);
    await search(el, 'SOP-12', table);
    const docs = el.querySelector('#cr-mdoc') as HTMLSelectElement | null;
    expect(docs, 'the document select #cr-mdoc').not.toBeNull();
    expect([...docs!.options].map((o) => text(o))).toContain('SOP-12 Gauge calibration');
    await choose(el, '#cr-mdoc', 'd12', table);
    const revs = el.querySelector('#cr-mrev') as HTMLSelectElement | null;
    expect(revs, 'the revision select #cr-mrev').not.toBeNull();
    const offered = [...revs!.options].filter((o) => o.value);
    expect(offered.map((o) => o.value)).toEqual(['r3', 'r2']);
    expect(offered.map((o) => text(o))).toEqual(['SOP-12 Gauge calibration, revision 3', 'SOP-12 Gauge calibration, revision 2']);
    expect(revs!.getAttribute('name')).toBe('procedureDocumentRevisionId');
    await choose(el, '#cr-mrev', 'r3', table);

    (el.querySelector('form.cr-form') as HTMLFormElement).dispatchEvent(new Event('submit'));
    await tick();
    const put = http.expectOne((r) => r.method === 'PUT' && path(r) === '/api/v1/inventory/calibration/c1');
    expect((put.request.body as { extension: Record<string, unknown> }).extension['procedureDocumentRevisionId']).toBe('r3');
    put.flush(VIEW({}, { procedureDocumentRevisionId: 'r3', procedureDocumentId: 'd12', procedureDocumentTitle: 'SOP-12 Gauge calibration', procedureDocumentRevisionNo: 3 }));
  });

  it('FX16_44_AC1_GivenADraftThatStoresARevision_WhenSavedUntouched_ThenTheRevisionIsKept', async () => {
    const stored = { procedureDocumentRevisionId: 'r3', procedureDocumentId: 'd12', procedureDocumentTitle: 'SOP-12 Gauge calibration', procedureDocumentRevisionNo: 3 };
    const { el } = await open('/parts/calibration/c1', BASE(VIEW({}, stored)));
    expect(text(el)).toContain('SOP-12 Gauge calibration, revision 3');
    (el.querySelector('form.cr-form') as HTMLFormElement).dispatchEvent(new Event('submit'));
    await tick();
    const put = http.expectOne((r) => r.method === 'PUT' && path(r) === '/api/v1/inventory/calibration/c1');
    expect((put.request.body as { extension: Record<string, unknown> }).extension['procedureDocumentRevisionId']).toBe('r3');
    put.flush(VIEW({}, stored));
  });

  it('FX16_44_AC1_GivenANewRecord_ThenThePickerIsOfferedAndLazy', async () => {
    const { el, urls } = await open('/parts/calibration/new?assetId=a1', BASE(VIEW()));
    expect(el.querySelector('#cr-mdoc-q'), 'the picker is on the new record form too').not.toBeNull();
    expect(urls.filter((u) => u.startsWith('GET /api/v1/documents'))).toEqual([]);
  });

  it('FX16_44_AC1_GivenAnApprovedRecordWithARevision_ThenTheTitleAndNumberAreALinkToTheDocument', async () => {
    const { el } = await open('/parts/calibration/c1', BASE(APPROVED('pass', {
      procedureDocumentRevisionId: 'r3', procedureDocumentId: 'd12', procedureDocumentTitle: 'SOP-12 Gauge calibration', procedureDocumentRevisionNo: 3,
    })));
    const link = el.querySelector('a[href="/documents/d12"]');
    expect(link, 'a link to /documents/d12').not.toBeNull();
    expect(text(link)).toBe('SOP-12 Gauge calibration, revision 3');
    expect(text(el)).toContain('SOP-12 rev 3'); // the free text method stays
  });

  it('FX16_44_AC2_GivenTheServerRefusesTheRevision_ThenItsSentenceIsShownOnTheField', async () => {
    const table = BASE(VIEW(), { '/api/v1/documents': { body: PICK }, '/api/v1/documents/d12': { body: DETAIL } });
    const { el } = await open('/parts/calibration/c1', table);
    await search(el, 'SOP', table);
    await choose(el, '#cr-mdoc', 'd12', table);
    await choose(el, '#cr-mrev', 'r3', table);
    (el.querySelector('form.cr-form') as HTMLFormElement).dispatchEvent(new Event('submit'));
    await tick();
    http.expectOne((r) => r.method === 'PUT' && path(r) === '/api/v1/inventory/calibration/c1').flush(
      { code: 'procedure_revision_invalid', detail: 'Choose an approved revision of a document you can see.', errors: { 'extension.procedureDocumentRevisionId': ['Choose an approved revision of a document you can see.'] } },
      { status: 422, statusText: 'x' });
    for (let i = 0; i < 4; i++) { await tick(); harness.detectChanges(); }
    expect(text(el)).toContain('Choose an approved revision of a document you can see.');
  });
});

describe('Run 16 R5 calibration view: offers and records opened from it (FX16-46, FX16-47)', () => {
  const OFFERS = { items: [{ recordTypeCode: 'fda_corrective_action', label: 'Corrective action', draftFromUrl: '/api/v1/pack-records/draft-from' }] };
  const OPENED = { items: [{ id: 'pr1', recordTypeCode: 'fda_corrective_action', recordTypeName: 'Corrective action', title: 'Cooler probe high', status: 'draft' }] };
  const reads = (kind: string) => (u: string) => u.startsWith(`GET /api/v1/pack-records/${kind}`);

  const view = (v: unknown, perms: string[], offers: Answer, opened: Answer) =>
    open('/parts/calibration/c1', BASE(v, { '/api/v1/pack-records/offers': offers, '/api/v1/pack-records/by-source': opened }), perms);

  it('FX16_46_AC1_GivenAnApprovedFail_ThenTheOffersOfTheCalibrationAreShownAndNothingIsCreated', async () => {
    const { el, urls } = await view(APPROVED('fail'), [...INV, ...PACK], { body: OFFERS }, { body: { items: [] } });
    expect(urls.filter(reads('offers')), 'GET /pack-records/offers').toHaveLength(1);
    const q = new URL('http://x' + urls.filter(reads('offers'))[0].slice(4)).searchParams;
    expect([q.get('kind'), q.get('id')]).toEqual(['calibration', 'c1']);
    expect(el.querySelector('ww-food-source-offers'), 'the offers component is mounted').not.toBeNull();
    expect(el.querySelector('[data-offer="fda_corrective_action"]'), 'the corrective action offer button').not.toBeNull();
    expect(text(el)).toContain('Start a corrective action');
    expect(urls.filter((u) => u.startsWith('POST ')), 'nothing is created on open').toEqual([]);
  });

  it('FX16_47_AC1_GivenARecordOpenedFromIt_ThenTheByCalibrationListLinksIt', async () => {
    const { el, urls } = await view(APPROVED('fail'), [...INV, ...PACK], { body: OFFERS }, { body: OPENED });
    const by = urls.filter(reads('by-source'));
    expect(by.length, 'GET /pack-records/by-source').toBeGreaterThanOrEqual(1);
    const q = new URL('http://x' + by[0].slice(4)).searchParams;
    expect([q.get('kind'), q.get('id')]).toEqual(['calibration', 'c1']);
    const list = el.querySelector('[data-testid="records-opened-from"]');
    expect(list, 'the records opened from this calibration').not.toBeNull();
    expect(text(list)).toContain('Records opened from this');
    expect(text(list)).toContain('Cooler probe high');
    expect(list!.querySelector('a[href="/records/pack/fda_corrective_action/pr1"]')).not.toBeNull();
  });

  it('FX16_46_AC2_GivenAnApprovedPassWithNoOffersAndNoRecords_ThenNoPanel', async () => {
    const { el } = await view(APPROVED('pass'), [...INV, ...PACK], { body: { items: [] } }, { body: { items: [] } });
    expect(el.querySelector('[data-offer]')).toBeNull();
    expect(el.querySelector('[data-testid="records-opened-from"]')).toBeNull();
    expect(text(el)).not.toContain('Records opened from this');
  });

  it('FX16_46_AC2_GivenADraftRecord_ThenNeitherReadIsMade', async () => {
    const { el, urls } = await view(VIEW(), [...INV, ...PACK], { body: OFFERS }, { body: OPENED });
    expect(urls.filter(reads('offers'))).toEqual([]);
    expect(el.querySelector('[data-offer]')).toBeNull();
  });

  it('FX16_47_AC2_GivenNoPackRecordsView_ThenNoReadAndNoPanel', async () => {
    const { el, urls } = await view(APPROVED('fail'), INV, { body: OFFERS }, { body: OPENED });
    expect(urls.filter(reads('offers')), 'no offers read without pack_records.view').toEqual([]);
    expect(urls.filter(reads('by-source')), 'no by-source read without pack_records.view').toEqual([]);
    expect(el.querySelector('[data-offer]')).toBeNull();
    expect(el.querySelector('[data-testid="records-opened-from"]')).toBeNull();
  });

  it('FX16_46_AC3_GivenTheOffersReadAnswers404_ThenThePageStillShowsTheRecord', async () => {
    const { el } = await view(APPROVED('fail'), [...INV, ...PACK], { body: { status: 404, detail: 'not found' }, status: 404 }, { body: { items: [] } });
    expect(text(el)).toContain('CAL-0001');
    expect(el.querySelector('[data-offer]')).toBeNull();
  });
});
