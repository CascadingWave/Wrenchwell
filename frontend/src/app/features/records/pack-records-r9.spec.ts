import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component, Type } from '@angular/core';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';
import { PolicyDetailPage, PolicyListPage, StampListPage } from './retention';

/**
 * Run 9 R2 frontend (QA, red first: the new screens do not exist yet; the extended ones exist without the R2 parts). Spec section 6.
 * New screens are reached through the app routes, found at run time (no import of a file that does not exist yet; the calc-r9 pattern):
 * - Pack record list 'records/pack/:typeCode' and detail 'records/pack/:typeCode/:id' (scr-pack-record-list, scr-pack-record-detail) under ONE lazy
 *   parent the app declares at 'records/pack' (loadChildren, needs('pack_records.view')).
 * - Acknowledgments report 'admin/records/acknowledgments' (scr-retention-acknowledgments; a loadComponent route at that path or a lazy parent
 *   'admin/records' with loadChildren, needs('records.view')).
 * Extended screens are the existing components (PolicyListPage = SCR-AUD-005 records/retention, PolicyDetailPage = type detail
 * records/retention/:id, StampListPage = SCR-AUD-007 records/status).
 * API (R2PackSupport P3, spec 5; camelCase): GET /pack-records/types -> [{ code, name, regulated, levelNow, statuses: [{code,label,closing}],
 * fields: [{code,label,kind,scale,required,choices}] }]; GET /pack-records?type= -> { items, total }; GET /pack-records/{id} -> record (id,
 * recordTypeCode, title, status, fields, recordVersion, rowVersion, closedAt, sealedRegulated, addenda[], signatures[]); PATCH /pack-records/{id}
 * { fields, rowVersion }; POST .../status { toStatus }; POST .../sign { meaning, password, secondFactorCode }; POST .../addenda { fieldCode,
 * newValue, reason }; POST .../reopen { reason }; GET|POST /records/record-types/{code}/signature-levels, POST .../{id}/approve;
 * GET /records/retention/acknowledgments; GET /records/retention/pending-anchors; POST /records/proposals (adds acknowledgment {reason},
 * anchorKind, anchorEvent, anchorEventB, anchorLinkRelation). RecordTypeView adds packCode, regulated, levelNow, floorValue, floorUnit,
 * floorCitation, acknowledgment { byName, at, setValue, setUnit } | null.
 * Screen contract (QA readings; the Developer's markup must match or Gate 4 names the difference):
 * - forms carry data-ww-form: pack-record-new (Title, Site, then one control per field labelled by its label), pack-record (the detail form,
 *   one control per field; Save), pack-status (New status; Change status), pack-sign (Meaning, Password, Authenticator code only at Part 11;
 *   Sign), pack-addendum (Field, New value, Reason; Add addendum), pack-reopen (Reason; Reopen), signature-level (Level, Effective from,
 *   Reason; Save level), retention-propose (existing, adds Anchor, Anchor event, Second event, Link relation) and retention-ack (Reason; Save
 *   with acknowledgment).
 * - decimals are typed as text with the declared scale; "12.345" for scale 2 is refused at the field with "<label> allows 2 decimal places".
 * - a closed record shows "Closed" and has no Save; regulated closed records offer no Reopen.
 */

const ME = 'u-me';
const SITE = { id: 's1', name: 'Plant 1', shortCode: 'P1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: ME, name: 'Avery Admin', email: 'admin@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions,
    sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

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

const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
const buttons = (root: ParentNode, name: RegExp) => [...root.querySelectorAll('button')].filter((b) => name.test(b.getAttribute('aria-label') || text(b))) as HTMLButtonElement[];
const button = (root: ParentNode, name: RegExp) => buttons(root, name)[0];

function field(root: ParentNode, label: RegExp): HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement | null {
  for (const l of [...root.querySelectorAll('label')]) {
    if (!label.test(text(l))) continue;
    const id = l.getAttribute('for');
    const c = id ? (root.querySelector(`[id="${id}"]`) ?? l.ownerDocument.getElementById(id)) : l.querySelector('input, select, textarea');
    if (c) return c as HTMLInputElement;
  }
  return null;
}

function fill(root: ParentNode, label: RegExp, value: string): void {
  const c = field(root, label);
  if (!c) throw new Error(`no field labelled ${label}`);
  c.value = value;
  c.dispatchEvent(new Event('input', { bubbles: true }));
  c.dispatchEvent(new Event('change', { bubbles: true }));
}

function choose(root: ParentNode, label: RegExp, option: RegExp): void {
  const s = field(root, label) as HTMLSelectElement | null;
  if (!s || s.tagName !== 'SELECT') throw new Error(`no select labelled ${label}`);
  const o = [...s.options].find((x) => option.test(x.value) || option.test(text(x)));
  if (!o) throw new Error(`no option ${option} in ${label}`);
  s.value = o.value;
  s.dispatchEvent(new Event('change', { bubbles: true }));
}

function form(root: ParentNode, key: string): HTMLFormElement {
  const f = root.querySelector(`form[data-ww-form="${key}"]`) ?? document.querySelector(`form[data-ww-form="${key}"]`);
  if (!f) throw new Error(`no form ${key}`);
  return f as HTMLFormElement;
}

@Component({ template: '' })
class Blank {}

/** The app route whose full path is one of `paths` and that loads code (loadChildren or loadComponent), with its full path. */
function routeAt(paths: string[], list: Routes = appRoutes, prefix = ''): { full: string; route: Route } | undefined {
  for (const r of list) {
    const full = [prefix, r.path ?? ''].filter((x) => x !== '').join('/');
    if (paths.includes(full) && (r.loadChildren || r.loadComponent)) return { full, route: r };
    const inner = r.children ? routeAt(paths, r.children, full) : undefined;
    if (inner) return inner;
  }
  return undefined;
}

// ------------------------------------------------------------------------------------------------ fixtures (synthetic, spec 5)

const CA_TYPE = {
  code: 'test_pack_corrective_action', name: 'Corrective action (test pack)', regulated: true, levelNow: 'simple', packCode: 'test_pack',
  statuses: [{ code: 'open', label: 'Open', closing: false }, { code: 'in_review', label: 'In review', closing: false }, { code: 'closed', label: 'Closed', closing: true }],
  fields: [
    { code: 'cause', label: 'Cause', kind: 'text', required: true, scale: null, choices: null },
    { code: 'due', label: 'Due', kind: 'date', required: false, scale: null, choices: null },
    { code: 'cost', label: 'Cost', kind: 'decimal', required: false, scale: 2, choices: null },
    { code: 'verified', label: 'Verified on site', kind: 'bool', required: false, scale: null, choices: null },
    { code: 'severity', label: 'Severity', kind: 'choice', required: false, scale: null, choices: ['minor', 'major'] },
  ],
};
const PART11_TYPE = { ...CA_TYPE, levelNow: 'part11' };
const RECORD = (o: Record<string, unknown> = {}) => ({
  id: 'pr1', recordTypeCode: CA_TYPE.code, recordTypeName: CA_TYPE.name, siteId: 's1', siteName: 'Plant 1', assetId: null, title: 'CA-0001', status: 'in_review',
  fields: { cause: 'Seal worn', due: '2027-03-15', cost: '12.50', verified: true, severity: 'major' }, recordVersion: 2, rowVersion: 3, closedAt: null, closedByName: null,
  sealedRegulated: false, addenda: [], signatures: [], updatedAt: '2027-03-02T15:00:00Z', ...o,
});
const CLOSED = RECORD({
  status: 'closed', closedAt: '2027-03-10T15:00:00Z', closedByName: 'Avery Admin', sealedRegulated: true,
  signatures: [{ id: 'sg1', recordVersion: 2, level: 'simple', authMethod: 'credential', hashAlg: 'sha256-jcs', meaning: 'approved', signerName: 'Avery Admin', signedAt: '2027-03-05T15:00:00Z' }],
  addenda: [{ id: 'ad1', seq: 1, kind: 'field_change', fieldCode: 'due', oldValue: '2027-03-15', newValue: '2027-04-15', reason: 'Due date corrected after supplier reply', addedByName: 'Avery Admin', addedAt: '2027-03-11T15:00:00Z' }],
});
const LIST = { items: [RECORD(), RECORD({ id: 'pr2', title: 'CA-0002', status: 'open', fields: { cause: 'Gasket cracked' } })], total: 2 };
const PACK_COMMON = { '/api/v1/pack-records/types': [CA_TYPE], '/api/v1/pack-records': LIST, '/api/v1/pack-records/pr1': RECORD(), '/api/v1/sites': [SITE],
  // Run 9 R3-FIX2 (disclosed amendment, register K651): the slots read answers empty (Z2 shows the legacy Sign only then)
  '/api/v1/pack-records/pr1/signature-slots': { items: [] } };
const PACK_ALL = ['pack_records.view', 'pack_records.create', 'pack_records.edit', 'pack_records.sign', 'pack_records.administer'];

async function openPack(url: string, permissions: string[], table: Record<string, unknown> = {}) {
  const hit = routeAt(['records/pack']);
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      ...(hit ? [{ path: hit.full, loadChildren: hit.route.loadChildren, canActivate: hit.route.canActivate } as Route] : []),
      { path: '**', component: Blank },
    ])],
  });
  return run(url, permissions, { ...PACK_COMMON, ...table });
}

async function run(url: string, permissions: string[], table: Record<string, unknown>) {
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

async function openPage(component: Type<unknown>, routePath: string, url: string, permissions: string[], table: Record<string, unknown>) {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: routePath, component }, { path: '**', component: Blank }])] });
  return run(url, permissions, table);
}

// ================================================================================================ pack record list (new)

describe('scr-pack-record-list (PEN-13, records/pack/:typeCode)', () => {
  it('PACK_LIST_GivenRecords_WhenOpened_ThenTitleStatusAndSiteOfEachRowAndTheTypeName', async () => {
    const { el } = await openPack('/records/pack/test_pack_corrective_action', ['pack_records.view']);
    expect(text(el.querySelector('h1'))).toContain('Corrective action (test pack)');
    const rows = [...el.querySelectorAll('tbody tr')];
    expect(rows.map((r) => text(r)).some((t) => t.includes('CA-0002') && t.includes('Open'))).toBe(true);
    expect(rows.map((r) => text(r)).some((t) => t.includes('CA-0001') && t.includes('In review') && t.includes('Plant 1'))).toBe(true);
  });

  it('PACK_LIST_GivenViewOnly_WhenOpened_ThenNewRecordDisabled', async () => {
    const { el } = await openPack('/records/pack/test_pack_corrective_action', ['pack_records.view']);
    expect(text(el)).toContain('CA-0001');
    for (const b of buttons(el, /^New record$/)) expect(b.disabled).toBe(true);
  });

  it('PACK_LIST_GivenTypeNotOnForTheOrganization_WhenOpened_ThenNotFoundAndNoRows', async () => {
    const { el, http, h } = await openPack('/records/pack/test_pack_vehicle_service', ['pack_records.view']);
    const req = http.match((r) => path(r) === '/api/v1/pack-records' && r.method === 'GET');
    for (const r of req) r.flush({ type: 'urn:wrenchwell:problem:not-found', title: 'Not found', status: 404 }, { status: 404, statusText: 'Not Found' });
    await settle(h);
    expect(el.querySelectorAll('tbody tr').length).toBe(0);
    expect(text(el)).toMatch(/not found|no longer exists|cannot be found/i);
  });

  it('PACK_NEW_PEN13_AC12_GivenDecimalWithTooManyPlaces_WhenCreated_ThenRefusedAtTheFieldAndNothingSent', async () => {
    const { el, h, http } = await openPack('/records/pack/test_pack_corrective_action/new', PACK_ALL);
    const f = form(el, 'pack-record-new');
    fill(f, /^Title/, 'CA-0003');
    fill(f, /^Cause/, 'Seal worn');
    fill(f, /^Cost/, '12.345');
    await settle(h);
    button(f, /^(Create|Save)$/)!.click();
    await settle(h);
    expect(field(f, /^Cost/)!.getAttribute('aria-invalid')).toBe('true');
    expect(text(f)).toContain('Cost allows 2 decimal places');
    http.expectNone((r) => r.method === 'POST' && path(r) === '/api/v1/pack-records');
  });

  it('PACK_NEW_PEN13_AC6_GivenValidFields_WhenCreated_ThenPostsStringsWithOperationId', async () => {
    const { el, h, http } = await openPack('/records/pack/test_pack_corrective_action/new', PACK_ALL);
    const f = form(el, 'pack-record-new');
    fill(f, /^Title/, 'CA-0001');
    choose(f, /^Site/, /Plant 1|s1/);
    fill(f, /^Cause/, 'Seal worn');
    fill(f, /^Due/, '2027-03-15');
    fill(f, /^Cost/, '12.50');
    choose(f, /^Severity/, /major/);
    await settle(h);
    button(f, /^(Create|Save)$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/pack-records', 'POST', h);
    const body = req.request.body as { recordTypeCode: string; siteId: string; title: string; fields: Record<string, unknown> };
    expect(body.recordTypeCode).toBe('test_pack_corrective_action');
    expect(body.siteId).toBe('s1');
    expect(body.fields['cost']).toBe('12.50'); // a string with the declared scale, never a JSON number (D3)
    expect(body.fields['due']).toBe('2027-03-15');
    expect(req.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
  });
});

// ================================================================================================ pack record detail (new)

describe('scr-pack-record-detail (PEN-13, PEN-14, records/pack/:typeCode/:id)', () => {
  it('PACK_DETAIL_GivenOpenRecord_WhenOpened_ThenOneControlPerFieldKindWithTheStoredValues', async () => {
    const { el } = await openPack('/records/pack/test_pack_corrective_action/pr1', PACK_ALL);
    const f = form(el, 'pack-record');
    expect((field(f, /^Cause/) as HTMLInputElement).value).toBe('Seal worn');
    expect((field(f, /^Due/) as HTMLInputElement).type).toBe('date');
    expect((field(f, /^Due/) as HTMLInputElement).value).toBe('2027-03-15');
    expect((field(f, /^Cost/) as HTMLInputElement).value).toBe('12.50');
    expect((field(f, /^Verified on site/) as HTMLInputElement).type).toBe('checkbox');
    expect((field(f, /^Verified on site/) as HTMLInputElement).checked).toBe(true);
    expect(field(f, /^Severity/)!.tagName).toBe('SELECT');
    expect(text(el)).toContain('In review');
  });

  it('PACK_DETAIL_GivenEditedField_WhenSaved_ThenPatchCarriesFieldsAndRowVersion', async () => {
    const { el, h, http } = await openPack('/records/pack/test_pack_corrective_action/pr1', PACK_ALL);
    const f = form(el, 'pack-record');
    fill(f, /^Cause/, 'Gasket worn');
    await settle(h);
    button(f, /^Save$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/pack-records/pr1', 'PATCH', h);
    const body = req.request.body as { fields: Record<string, unknown>; rowVersion: number };
    expect(body.fields['cause']).toBe('Gasket worn');
    expect(body.rowVersion).toBe(3);
  });

  it('PACK_DETAIL_PEN13_AC11_GivenConcurrentEdit_WhenSaveAnswers409_ThenTheConflictIsShownAndTheValueKept', async () => {
    const { el, h, http } = await openPack('/records/pack/test_pack_corrective_action/pr1', PACK_ALL);
    const f = form(el, 'pack-record');
    fill(f, /^Cause/, 'Gasket worn');
    await settle(h);
    button(f, /^Save$/)!.click();
    await settle(h);
    (await request(http, '/api/v1/pack-records/pr1', 'PATCH', h)).flush(
      { type: 'urn:wrenchwell:problem:conflict', title: 'Conflict', status: 409, code: 'concurrency', detail: 'Someone else saved this record. Reload to see their changes.', currentRowVersion: 4 },
      { status: 409, statusText: 'Conflict' });
    await settle(h);
    expect(text(el)).toMatch(/Someone else saved this record/);
    expect((field(f, /^Cause/) as HTMLInputElement).value).toBe('Gasket worn');
  });

  it('PACK_DETAIL_GivenStatusChange_WhenClosed_ThenPostsTheClosingStatus', async () => {
    const { el, h, http } = await openPack('/records/pack/test_pack_corrective_action/pr1', PACK_ALL);
    const f = form(el, 'pack-status');
    choose(f, /^New status/, /closed/i);
    await settle(h);
    button(f, /^Change status$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/pack-records/pr1/status', 'POST', h);
    expect((req.request.body as { toStatus: string }).toStatus).toBe('closed');
  });

  it('PACK_DETAIL_PEN13_AC6_GivenClosedRegulatedRecord_WhenOpened_ThenNoSaveNoReopenAddendumOfferedAndSignatureAndAddendumShown', async () => {
    const { el } = await openPack('/records/pack/test_pack_corrective_action/pr1', PACK_ALL, { '/api/v1/pack-records/pr1': CLOSED });
    expect(text(el)).toContain('Closed');
    expect(button(el, /^Save$/)).toBeUndefined();
    expect(button(el, /^Reopen$/)).toBeUndefined();
    expect(button(el, /^Add addendum$/)).toBeTruthy();
    const all = text(el);
    for (const v of ['Due date corrected after supplier reply', '2027-04-15', 'approved', 'Avery Admin', 'sha256-jcs']) expect(all).toContain(v);
    expect([...el.querySelectorAll('table')].some((t) => /Signatures/i.test(t.getAttribute('aria-label') ?? text(t.querySelector('caption'))))).toBe(true);
  });

  it('PACK_DETAIL_PEN13_AC6_GivenClosedRecord_WhenAddendumAdded_ThenPostsFieldValueAndReason', async () => {
    const { el, h, http } = await openPack('/records/pack/test_pack_corrective_action/pr1', PACK_ALL, { '/api/v1/pack-records/pr1': CLOSED });
    button(el, /^Add addendum$/)!.click();
    await settle(h);
    const f = form(el, 'pack-addendum');
    choose(f, /^Field/, /due/i);
    fill(f, /^New value/, '2027-04-15');
    fill(f, /^Reason/, 'Due date corrected after supplier reply');
    await settle(h);
    button(f, /^Add addendum$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/pack-records/pr1/addenda', 'POST', h);
    expect(req.request.body).toEqual(expect.objectContaining({ fieldCode: 'due', newValue: '2027-04-15', reason: 'Due date corrected after supplier reply' }));
  });

  it('PACK_DETAIL_GivenAddendumWithoutReason_WhenAdded_ThenRefusedAtTheFieldAndNothingSent', async () => {
    const { el, h, http } = await openPack('/records/pack/test_pack_corrective_action/pr1', PACK_ALL, { '/api/v1/pack-records/pr1': CLOSED });
    button(el, /^Add addendum$/)!.click();
    await settle(h);
    const f = form(el, 'pack-addendum');
    choose(f, /^Field/, /due/i);
    fill(f, /^New value/, '2027-04-15');
    await settle(h);
    button(f, /^Add addendum$/)!.click();
    await settle(h);
    expect(field(f, /^Reason/)!.getAttribute('aria-invalid')).toBe('true');
    http.expectNone((r) => r.method === 'POST' && path(r) === '/api/v1/pack-records/pr1/addenda');
  });

  it('PACK_DETAIL_GivenClosedNonRegulatedRecord_WhenAdministrator_ThenReopenOffered', async () => {
    const { el } = await openPack('/records/pack/test_pack_corrective_action/pr1', PACK_ALL, {
      '/api/v1/pack-records/types': [{ ...CA_TYPE, regulated: false }], '/api/v1/pack-records/pr1': { ...CLOSED, sealedRegulated: false },
    });
    expect(button(el, /^Reopen$/)).toBeTruthy();
  });

  it('PACK_DETAIL_PEN14_GivenSimpleLevel_WhenSigning_ThenPasswordOnlyAndPostsMeaning', async () => {
    const { el, h, http } = await openPack('/records/pack/test_pack_corrective_action/pr1', PACK_ALL);
    button(el, /^Sign$/)!.click();
    await settle(h);
    const f = form(el, 'pack-sign');
    expect(field(f, /^Authenticator code/)).toBeNull();
    fill(f, /^Meaning/, 'approved');
    fill(f, /^Password/, 'not-a-real-password');
    await settle(h);
    button(f, /^Sign$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/pack-records/pr1/sign', 'POST', h);
    expect((req.request.body as { meaning: string }).meaning).toBe('approved');
  });

  it('PACK_DETAIL_PEN14_AC2_GivenPart11Level_WhenSigning_ThenAuthenticatorCodeAskedAndTheRefusalShown', async () => {
    const { el, h, http } = await openPack('/records/pack/test_pack_corrective_action/pr1', PACK_ALL, { '/api/v1/pack-records/types': [PART11_TYPE] });
    button(el, /^Sign$/)!.click();
    await settle(h);
    const f = form(el, 'pack-sign');
    expect(field(f, /^Authenticator code/)).not.toBeNull();
    fill(f, /^Meaning/, 'approved');
    fill(f, /^Password/, 'not-a-real-password');
    fill(f, /^Authenticator code/, '123456');
    await settle(h);
    button(f, /^Sign$/)!.click();
    await settle(h);
    (await request(http, '/api/v1/pack-records/pr1/sign', 'POST', h)).flush(
      { status: 403, code: 'signature_credentials_required', detail: 'A Part 11 style signature needs your password and an authenticator code.' }, { status: 403, statusText: 'Forbidden' });
    await settle(h);
    expect(text(el)).toContain('A Part 11 style signature needs your password and an authenticator code.');
  });

  it('PACK_DETAIL_PEN13_AC7_GivenSealedEditRefused_WhenSaveAnswers409_ThenTheServerSentenceIsShown', async () => {
    const { el, h, http } = await openPack('/records/pack/test_pack_corrective_action/pr1', PACK_ALL);
    const f = form(el, 'pack-record');
    fill(f, /^Cause/, 'Gasket worn');
    await settle(h);
    button(f, /^Save$/)!.click();
    await settle(h);
    (await request(http, '/api/v1/pack-records/pr1', 'PATCH', h)).flush(
      { status: 409, code: 'record_sealed', detail: 'This record is closed. Add an addendum with a reason instead of editing it.' }, { status: 409, statusText: 'Conflict' });
    await settle(h);
    expect(text(el)).toContain('This record is closed. Add an addendum with a reason instead of editing it.');
  });

  it('PACK_DETAIL_GivenViewOnly_WhenOpened_ThenNoWriteActions', async () => {
    const { el } = await openPack('/records/pack/test_pack_corrective_action/pr1', ['pack_records.view']);
    expect(text(el)).toContain('CA-0001');
    for (const name of [/^Save$/, /^Sign$/, /^Change status$/, /^Add addendum$/, /^Reopen$/]) {
      const b = button(el, name);
      expect(!b || b.disabled, `${name} not offered to a viewer`).toBe(true);
    }
  });
});

// ================================================================================================ SCR-AUD-005 record types and the type detail (extended)

const RT = (o: Record<string, unknown> = {}) => ({
  id: 'rt-ca', code: 'test_pack_corrective_action', name: 'Corrective action (test pack)', owningModule: 'records', tableName: 'app.pack_record', triggerEvent: 'closed',
  purgeSupported: false, description: 'Corrective action records (app.pack_record)', regulated: true, packCode: 'test_pack', levelNow: 'part11',
  floorValue: 1, floorUnit: 'year', floorCitation: 'Test source 4.2(b)', acknowledgment: null, ...o,
});
const ACKED = RT({ acknowledgment: { byName: 'Ada Admin', at: '2027-02-01T15:00:00Z', setValue: 6, setUnit: 'month' } });
const LEVELS = [
  { id: 'l1', level: 'simple', effectiveFrom: '2027-01-04', reason: 'Pack default', proposedBy: 'u-sys', proposedByName: 'System', approvedBy: 'u-sys', approvedByName: 'System', approvedAt: '2027-01-04T15:00:00Z' },
  { id: 'l2', level: 'part11', effectiveFrom: '2027-04-01', reason: 'Customer audit', proposedBy: 'u-other', proposedByName: 'Bea Approver', approvedBy: 'u-other', approvedByName: 'Bea Approver', approvedAt: '2027-03-20T15:00:00Z' },
  { id: 'l3', level: 'simple', effectiveFrom: '2027-05-15', reason: 'Audit closed', proposedBy: 'u-other', proposedByName: 'Bea Approver', approvedBy: null, approvedByName: null, approvedAt: null },
];
const RET_TABLE = (type = RT()) => ({
  '/api/v1/records/record-types': [type], '/api/v1/records/policies': [], '/api/v1/records/proposals': [],
  '/api/v1/records/record-types/test_pack_corrective_action/signature-levels': LEVELS,
});
const REC_ALL = ['records.view', 'records.administer', 'records.approve', 'records.export'];

describe('SCR-AUD-005 record types (PEN-13, PEN-14, PEN-15, records/retention)', () => {
  it('RT_LIST_GivenPackType_WhenOpened_ThenPackRegulatedLevelNowAndFloorShown', async () => {
    const { el } = await openPage(PolicyListPage, 'records/retention', '/records/retention', REC_ALL, RET_TABLE());
    const row = [...el.querySelectorAll('tbody tr')].find((r) => text(r).includes('Corrective action (test pack)'));
    expect(row, 'the pack type is listed').toBeTruthy();
    const t = text(row);
    expect(t).toContain('test_pack');
    expect(t).toMatch(/Regulated/);
    expect(t).toMatch(/Part 11 style/);
    expect(t).toContain('1 year');
  });
});

describe('type detail: signature level panel, floor banner, propose with acknowledgment and anchors (records/retention/:id)', () => {
  const openDetail = (perms = REC_ALL, type = RT()) => openPage(PolicyDetailPage, 'records/retention/:id', '/records/retention/rt-ca', perms, RET_TABLE(type));

  it('LEVEL_PANEL_PEN14_GivenLevels_WhenOpened_ThenEachLevelWithEffectiveDateAndApproval', async () => {
    const { el } = await openDetail();
    const panel = [...el.querySelectorAll('section, .ww-card')].find((s) => /Signature level/.test(text(s.querySelector('h2'))));
    expect(panel, 'a "Signature level" panel').toBeTruthy();
    const t = text(panel);
    for (const v of ['2027-04-01', '2027-05-15', 'Part 11 style', 'Bea Approver']) expect(t).toContain(v);
    expect(t).toMatch(/Waiting for approval/i);
  });

  it('LEVEL_PANEL_PEN14_AC1_GivenRaise_WhenSaved_ThenPostsLevelDateAndReason', async () => {
    const { el, h, http } = await openDetail(REC_ALL, RT({ levelNow: 'simple' }));
    const f = form(el, 'signature-level');
    choose(f, /^Level/, /part11|Part 11/);
    fill(f, /^Effective from/, '2027-04-01');
    fill(f, /^Reason/, 'Customer audit asked for Part 11 style signing');
    await settle(h);
    button(f, /^(Save level|Raise level)$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/records/record-types/test_pack_corrective_action/signature-levels', 'POST', h);
    expect(req.request.body).toEqual(expect.objectContaining({ level: 'part11', effectiveFrom: '2027-04-01' }));
  });

  it('LEVEL_PANEL_PEN14_AC3_GivenLowering_WhenOpened_ThenTheFormSaysAnotherAdministratorMustApprove', async () => {
    const { el, h } = await openDetail();
    const f = form(el, 'signature-level');
    choose(f, /^Level/, /simple|Simple/);
    await settle(h);
    expect(text(f)).toMatch(/another administrator (must )?approve/i);
    expect(button(f, /^(Propose lowering|Save level)$/)).toBeTruthy();
  });

  it('LEVEL_PANEL_PEN14_AC3_GivenPendingLoweringByAnother_WhenApproved_ThenPostsApprove', async () => {
    const { el, h, http } = await openDetail();
    const row = [...el.querySelectorAll('tr')].find((r) => text(r).includes('2027-05-15'))!;
    button(row, /^Approve$/)!.click();
    await settle(h);
    const confirm = button(document.body, /^(Approve|Confirm)$/);
    if (confirm && !row.contains(confirm)) confirm.click();
    await settle(h);
    await request(http, '/api/v1/records/record-types/test_pack_corrective_action/signature-levels/l3/approve', 'POST', h);
  });

  it('LEVEL_PANEL_GivenOwnPendingProposal_WhenOpened_ThenApproveNotOfferedToTheProposer', async () => {
    const own = LEVELS.map((l) => (l.id === 'l3' ? { ...l, proposedBy: ME, proposedByName: 'Avery Admin' } : l));
    const { el } = await openPage(PolicyDetailPage, 'records/retention/:id', '/records/retention/rt-ca', REC_ALL,
      { ...RET_TABLE(), '/api/v1/records/record-types/test_pack_corrective_action/signature-levels': own });
    const row = [...el.querySelectorAll('tr')].find((r) => text(r).includes('2027-05-15'))!;
    const b = button(row, /^Approve$/);
    expect(!b || b.disabled).toBe(true);
  });

  it('FLOOR_PEN15_AC4_GivenAcknowledgedShorterSetting_WhenOpened_ThenBannerNamesWhoAndWhen', async () => {
    const { el } = await openDetail(REC_ALL, ACKED);
    expect(text(el)).toContain('Shorter than the source floor, acknowledged by Ada Admin on 2027-02-01');
    expect(text(el)).toContain('Test source 4.2(b)');
  });

  it('FLOOR_PEN15_AC1_GivenShorterThanFloor_WhenRefused_ThenAcknowledgmentAskedAndResentWithTheReason', async () => {
    const { el, h, http } = await openDetail();
    const f = form(el, 'retention-propose');
    fill(f, /^Set period/, '6');
    choose(f, /^Period unit/, /month/);
    await settle(h);
    button(f, /^Create new version$/)!.click();
    await settle(h);
    (await request(http, '/api/v1/records/proposals', 'POST', h)).flush(
      { status: 422, code: 'retention_below_floor', detail: 'This is shorter than the 1 year the source requires. Record why before saving a shorter period.' },
      { status: 422, statusText: 'Unprocessable Entity' });
    await settle(h);
    expect(text(document.body)).toContain('This is shorter than the 1 year the source requires. Record why before saving a shorter period.');
    const ack = form(el, 'retention-ack');
    fill(ack, /^Reason/, "Records are also kept in the customer's archive system");
    await settle(h);
    button(ack, /^Save with acknowledgment$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/records/proposals', 'POST', h);
    const body = req.request.body as { periodValue: number; periodUnit: string; acknowledgment?: { reason: string } };
    expect(body.periodValue).toBe(6);
    expect(body.periodUnit).toBe('month');
    expect(body.acknowledgment?.reason).toBe("Records are also kept in the customer's archive system");
  });

  it('FLOOR_PEN15_GivenAcknowledgmentReasonTooShort_WhenSaved_ThenRefusedAtTheFieldAndNothingSent', async () => {
    const { el, h, http } = await openDetail();
    const f = form(el, 'retention-propose');
    fill(f, /^Set period/, '6');
    choose(f, /^Period unit/, /month/);
    await settle(h);
    button(f, /^Create new version$/)!.click();
    await settle(h);
    (await request(http, '/api/v1/records/proposals', 'POST', h)).flush({ status: 422, code: 'retention_below_floor', detail: 'This is shorter than the 1 year the source requires. Record why before saving a shorter period.' }, { status: 422, statusText: 'Unprocessable Entity' });
    await settle(h);
    const ack = form(el, 'retention-ack');
    fill(ack, /^Reason/, 'Too short');
    await settle(h);
    button(ack, /^Save with acknowledgment$/)!.click();
    await settle(h);
    expect(field(ack, /^Reason/)!.getAttribute('aria-invalid')).toBe('true');
    expect(http.match((r) => r.method === 'POST' && path(r) === '/api/v1/records/proposals').length).toBe(0);
  });

  it('ANCHOR_PEN16_GivenLinkedAnchor_WhenProposed_ThenPostsKindEventAndRelation', async () => {
    const { el, h, http } = await openDetail();
    const f = form(el, 'retention-propose');
    fill(f, /^Set period/, '6');
    choose(f, /^Period unit/, /month/);
    choose(f, /^Anchor$/, /linked_record_event|Linked record/i);
    await settle(h);
    choose(f, /^Anchor event/, /asset\.disposed/);
    choose(f, /^Link relation/, /pack_record\.asset/);
    await settle(h);
    button(f, /^Create new version$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/records/proposals', 'POST', h);
    expect(req.request.body).toEqual(expect.objectContaining({ anchorKind: 'linked_record_event', anchorEvent: 'asset.disposed', anchorLinkRelation: 'pack_record.asset' }));
  });

  it('ANCHOR_PEN16_AC8_GivenLinkedAnchorWithoutRelation_WhenProposed_ThenRefusedAtTheFieldAndNothingSent', async () => {
    const { el, h, http } = await openDetail();
    const f = form(el, 'retention-propose');
    fill(f, /^Set period/, '6');
    choose(f, /^Anchor$/, /linked_record_event|Linked record/i);
    await settle(h);
    choose(f, /^Anchor event/, /asset\.disposed/);
    await settle(h);
    button(f, /^Create new version$/)!.click();
    await settle(h);
    expect(field(f, /^Link relation/)!.getAttribute('aria-invalid')).toBe('true');
    http.expectNone((r) => r.method === 'POST' && path(r) === '/api/v1/records/proposals');
  });
});

// ================================================================================================ SCR-AUD-007 pending anchors tab (extended)

describe('SCR-AUD-007 retention status: Pending anchors tab (PEN-16, records/status)', () => {
  const PENDING = [{ recordId: 'vs7', recordTypeCode: 'test_pack_vehicle_service', recordTypeName: 'Vehicle service (test pack)', recordTitle: 'VS-0007', missingAnchor: 'asset.disposed', policyId: 'pp1' }];
  const TABLE = { '/api/v1/records/record-types': [RT()], '/api/v1/records/stamps': { items: [], total: 0, page: 1, pageSize: 25 }, '/api/v1/records/retention/pending-anchors': PENDING };

  it('PENDING_PEN16_AC6_GivenRecordWithoutAnchor_WhenTabOpened_ThenRecordAndMissingAnchorListed', async () => {
    const { el, h, http } = await openPage(StampListPage, 'records/status', '/records/status', ['records.view'], TABLE);
    const tab = [...el.querySelectorAll('a, button, [role="tab"]')].find((t) => text(t) === 'Pending anchors') as HTMLElement | undefined;
    expect(tab, 'a "Pending anchors" tab').toBeTruthy();
    tab!.click();
    await settle(h);
    await pump(http, TABLE, 4);
    await settle(h);
    const row = [...el.querySelectorAll('tbody tr')].find((r) => text(r).includes('VS-0007'));
    expect(row).toBeTruthy();
    expect(text(row)).toContain('asset.disposed');
    expect(text(row)).toContain('Vehicle service (test pack)');
  });
});

// ================================================================================================ acknowledgments report (new)

describe('scr-retention-acknowledgments (PEN-15-AC4, admin/records/acknowledgments)', () => {
  const ACKS = [{
    id: 'ak1', recordTypeCode: 'test_pack_corrective_action', recordTypeName: 'Corrective action (test pack)', floorValue: 1, floorUnit: 'year', setValue: 6, setUnit: 'month',
    reason: "Records are also kept in the customer's archive system", acknowledgedBy: 'u-a', acknowledgedByName: 'Ada Admin', acknowledgedAt: '2027-02-01T15:00:00Z', effectiveFrom: '2027-03-01',
  }];

  async function openAcks(perms: string[]) {
    const hit = routeAt(['admin/records/acknowledgments', 'admin/records']);
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
        ...(hit ? [{ path: hit.full, loadChildren: hit.route.loadChildren, loadComponent: hit.route.loadComponent, canActivate: hit.route.canActivate } as Route] : []),
        { path: '**', component: Blank },
      ])],
    });
    return run('/admin/records/acknowledgments', perms, { '/api/v1/records/retention/acknowledgments': ACKS, '/api/v1/records/record-types': [RT()] });
  }

  it('ACKS_GivenAcknowledgment_WhenOpened_ThenTypeFloorSetPeriodWhoWhyAndWhen', async () => {
    const { el } = await openAcks(['records.view']);
    const row = [...el.querySelectorAll('tbody tr')].find((r) => text(r).includes('Corrective action (test pack)'));
    expect(row).toBeTruthy();
    const t = text(row);
    for (const v of ['1 year', '6 months', 'Ada Admin', "Records are also kept in the customer's archive system", '2027-02-01']) expect(t).toContain(v);
  });

  it('ACKS_GivenDateRange_WhenApplied_ThenTheFilterIsSentToTheApi', async () => {
    const { el, h, http } = await openAcks(['records.view', 'records.export']);
    fill(el, /^From/, '2027-03-01');
    fill(el, /^To/, '2027-03-31');
    await settle(h);
    button(el, /^Apply$/)!.click();
    await settle(h);
    const req = http.match((r) => path(r) === '/api/v1/records/retention/acknowledgments').pop();
    expect(req?.request.urlWithParams).toMatch(/from=2027-03-01/);
    expect(req?.request.urlWithParams).toMatch(/to=2027-03-31/);
    expect(button(el, /^Export list$/)).toBeTruthy();
  });
});
