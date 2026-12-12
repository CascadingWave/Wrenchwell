import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Router, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';
import { MENU } from '../../shell/menu';
import { AppDialog, LeaveChoice } from '../../shell/app-dialog';
import { UserQualificationsSection } from './user-sections';

/**
 * Run 9 R4 frontend (QA, red first: the new screens do not exist yet). People, roles and access (PEN-29, PEN-30, PEN-32, PEN-33; Functional
 * Spec R4 section 6; K526 external accounts are ONE table with kind external_read). New screens are reached through the app routes, found at
 * run time by URL (no import of a file that does not exist yet): while a route is missing, a test lands on the blank page and fails on its own
 * assertion. The existing qualification form (UserQualificationsSection, an existing file) is rendered directly.
 * QA readings (the Developer's markup must match or Gate 4 names the difference):
 * - scr-idn-qualified-on '/admin/identity/qualified-on' needs('qualifications.view'). Filters labelled Scope kind (select: document | pack_record |
 *   asset_class), Target, Revision, State (qualified | retraining), As of; a button Show (or Search / Apply / Apply filters); the URL query
 *   (?scopeKind&scopeRefId&revision&asOf&state) opens the list directly. GET /api/v1/qualifications/by-scope with those parameters answers an
 *   array or { items } of { qualificationId, userId, name, roleCode, status, expiresOn, scopeRevision, retrainingForRevision }. Role labels
 *   Authorized / Affected / Other; status labels Valid / Expiring / Expired / Ended; a flagged row shows "Retraining needed (revision N)".
 * - existing qualification form (data-ww-form="qualification-form") gains Scope kind, Target, Revision, Role, Assessor, Ended on; POST
 *   /api/v1/users/{id}/qualifications and PUT /api/v1/qualifications/{id} carry scopeKind, scopeRefId, scopeRevision (number), roleCode,
 *   assessorUserId, endedOn (and basis, attestations). A row action "End" opens a form data-ww-form="qualification-end" (Ended on, Reason) that
 *   POSTs /api/v1/qualifications/{id}/end { endedOn, reason }. Status "ended" shows "Ended". A 422 shows the server detail.
 * - scr-idn-qual-requirements '/admin/identity/qualification-requirements' (+ /new, /:id) needs('qualifications.view'); writes need
 *   qualifications.administer. GET /api/v1/qualification-requirements (array or { items }); detail GET /api/v1/qualification-requirements/{id}.
 *   Form data-ww-form="qualification-requirement" (Subject kind, Subject, Qualification type, Enforcement, Reason). Labels Warn / Block /
 *   Retired. Block needs a reason (no PUT without one). Retire POSTs .../{id}/retire. Button "New requirement".
 * - scr-idn-visibility-rules '/admin/identity/visibility-rules' (+ /new, /:id) needs('roles.view'); writes need roles.administer. Form
 *   data-ww-form="visibility-rule" (Kind, Record type, Field, Role, Effect). Effect labels "Visible only to" / "Hidden from". Button "New rule".
 * - scr-idn-external-list '/admin/identity/external-accounts' and scr-idn-external-detail '/admin/identity/external-accounts/:id' needs('users.view');
 *   /new needs users.administer. Form data-ww-form="external-account" (Name, Email, Role, Sites, Record types, Records from, Records to,
 *   Expires on); extend form data-ww-form="external-extend" (New expiry, Reason). Button "New external account"; detail actions Extend, End now.
 * - Menu items (shell/menu.ts MENU) with the same permission as the guard.
 */

const ME = 'u-me';
const SITE = { id: 's1', name: 'Houma Plant', shortCode: 'HP', city: 'Houma', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const SITE2 = { id: 's2', name: 'Raceland Yard', shortCode: 'RY', city: 'Raceland', country: 'US', timeZone: 'America/Chicago', status: 'active' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: ME, name: 'Priya Okafor', email: 'priya@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions,
    sites: [SITE, SITE2],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  } as never);
}

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = () => new Promise((r) => setTimeout(r, 0));

/** The query parameters of a request (HttpParams or the URL's own query string). */
function params(r: TestRequest): URLSearchParams {
  const q = new URLSearchParams(r.request.urlWithParams.split('?')[1] ?? '');
  for (const k of r.request.params.keys()) if (!q.has(k)) q.set(k, r.request.params.get(k) ?? '');
  return q;
}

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
const buttons = (root: ParentNode, name: RegExp) =>
  [...root.querySelectorAll('button, [role="tab"], a.ww-btn')].filter((b) => name.test(b.getAttribute('aria-label') || text(b))) as HTMLButtonElement[];
const button = (root: ParentNode, name: RegExp) => buttons(root, name)[0];

function field(root: ParentNode, label: RegExp): HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement | null {
  for (const l of [...root.querySelectorAll('label, legend')]) {
    if (!label.test(text(l))) continue;
    const id = l.getAttribute('for');
    const c = id ? (root.querySelector(`[id="${id}"]`) ?? l.ownerDocument.getElementById(id)) : (l.querySelector('input, select, textarea') ?? l.parentElement?.querySelector('input, select, textarea'));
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

/** A select (option by value or text) or a text input (the value typed) labelled `label`. */
function pick(root: ParentNode, label: RegExp, value: string, option?: RegExp): void {
  const c = field(root, label);
  if (!c) throw new Error(`no field labelled ${label}`);
  if (c.tagName === 'SELECT') {
    const s = c as HTMLSelectElement;
    const o = [...s.options].find((x) => x.value === value || (option ?? /^\0$/).test(text(x)));
    if (!o) throw new Error(`no option ${value} / ${option} in ${label}`);
    if (s.multiple) o.selected = true;
    else s.value = o.value;
    s.dispatchEvent(new Event('change', { bubbles: true }));
    return;
  }
  fill(root, label, value);
}

/** Ticks the checkbox whose label matches `option` inside the group labelled `group`, or selects the option of a (multi) select labelled `group`. */
function tickOrSelect(root: ParentNode, group: RegExp, value: string, option: RegExp): void {
  const box = [...root.querySelectorAll('input[type="checkbox"]')].find((i) => {
    const l = i.id ? root.querySelector(`label[for="${i.id}"]`) : i.closest('label');
    return option.test(text(l)) || (i as HTMLInputElement).value === value;
  }) as HTMLInputElement | undefined;
  if (box) {
    if (!box.checked) box.click();
    return;
  }
  pick(root, group, value, option);
}

function form(root: ParentNode, key: string): HTMLFormElement {
  const f = root.querySelector(`form[data-ww-form="${key}"]`) ?? document.querySelector(`form[data-ww-form="${key}"]`);
  if (!f) throw new Error(`no form ${key}`);
  return f as HTMLFormElement;
}

/** The row whose text holds every one of `parts` (never the first row by position). */
const rowWith = (root: ParentNode, ...parts: string[]) =>
  [...root.querySelectorAll('tbody tr, [role="row"], li, .ww-card')].find((r) => parts.every((p) => text(r).includes(p))) as HTMLElement | undefined;

@Component({ template: '' })
class Blank {}

function routeFor(url: string, list: Routes = appRoutes, prefix: string[] = []): { full: string; route: Route } | undefined {
  const segs = url.split('?')[0].split('/').filter((s) => s !== '');
  for (const r of list) {
    const own = (r.path ?? '').split('/').filter((s) => s !== '');
    const full = [...prefix, ...own];
    const fits = full.length <= segs.length && full.every((p, i) => p.startsWith(':') || p === segs[i]);
    if (!fits) continue;
    if (r.loadChildren && full.length > 0) return { full: full.join('/'), route: r };
    if (r.loadComponent && full.length === segs.length) return { full: full.join('/'), route: r };
    const inner = r.children ? routeFor(url, r.children, full) : undefined;
    if (inner) return inner;
  }
  return undefined;
}

const dialog = { confirmLeave: vi.fn(async (): Promise<LeaveChoice> => 'keep'), confirm: vi.fn(async () => true) };

async function open(url: string, permissions: string[], table: Record<string, unknown> = {}) {
  const hit = routeFor(url);
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      ...(hit ? [{ path: hit.full, loadChildren: hit.route.loadChildren, loadComponent: hit.route.loadComponent, canActivate: hit.route.canActivate } as Route] : []),
      { path: '**', component: Blank },
    ])],
  });
  const http = TestBed.inject(HttpTestingController);
  signInAs(permissions);
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await pump(http, table);
  await nav;
  await settle(h);
  await pump(http, table, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http, router: TestBed.inject(Router) };
}

async function fail(http: HttpTestingController, url: string, method: string, h: { detectChanges(): void }, status: number, code: string, detail: string) {
  (await request(http, url, method, h)).flush({ type: `urn:wrenchwell:problem:${code}`, status, code, detail }, { status, statusText: 'Refused' });
  await settle(h);
}

async function click(root: ParentNode, name: RegExp, h: { detectChanges(): void }): Promise<void> {
  const b = button(root, name);
  if (!b) throw new Error(`no button ${name}`);
  b.click();
  await settle(h);
}

/** Confirms a dialog the action may open (the last enabled button named `name` anywhere in the document), else nothing. */
async function confirmIfAsked(name: RegExp, h: { detectChanges(): void }): Promise<void> {
  const all = buttons(document, name).filter((b) => !b.disabled);
  if (all.length > 1) all[all.length - 1].click();
  await settle(h);
}

// ------------------------------------------------------------------------------------------------ shared fixtures (synthetic)

const DOC = { id: 'd1', name: 'Press 4 manual', title: 'Press 4 manual', currentRevisionNo: 3, revisions: [{ revisionNo: 1 }, { revisionNo: 2 }, { revisionNo: 3 }] };
const PROC = { id: 'pr1', title: 'LOTO-Press-4', recordTypeCode: 'test_pack_corrective_action', recordVersion: 3 };
const CLASS = { id: 'ac1', name: 'Walk-in cooler', status: 'active' };
const QTYPES = [
  { id: 'qt1', name: 'Refrigerant handling, Type II', issuerGuidance: null, requiresExpiry: false, requiresEvidence: false, status: 'active', inUse: 0, rowVersion: 1 },
  { id: 'qt2', name: 'Lockout authorized', issuerGuidance: null, requiresExpiry: false, requiresEvidence: false, status: 'active', inUse: 0, rowVersion: 1 },
];
const CARLA = { id: 'u-carla', name: 'Carla Dupre', email: 'carla.dupre@acme.test', status: 'active' };
const LOOKUPS: Record<string, unknown> = {
  '/api/v1/documents': { items: [DOC] }, '/api/v1/pack-records': { items: [PROC] }, '/api/v1/asset-classes': { items: [CLASS] },
  '/api/v1/asset-classes/selectable': [CLASS], '/api/v1/qualification-types': QTYPES, '/api/v1/users': { items: [CARLA], total: 1 },
  '/api/v1/pack-records/types': { items: [{ code: 'test_pack_corrective_action', name: 'Corrective action (test pack)' }, { code: 'test_pack_safety_incident', name: 'Safety incident (test pack)' }] },
  '/api/v1/sites': [SITE, SITE2],
};

// ================================================================================================ scr-idn-qualified-on (PEN-29)

const BEN = { qualificationId: 'q-ben', userId: 'u-ben', name: 'Ben Cormier', roleCode: 'authorized', status: 'valid', expiresOn: null, scopeRevision: 3, retrainingForRevision: null };
const ANA = { qualificationId: 'q-ana', userId: 'u-ana', name: 'Ana Broussard', roleCode: 'authorized', status: 'valid', expiresOn: '2027-03-10', scopeRevision: 2, retrainingForRevision: 3 };
const QV = ['qualifications.view'];

describe('scr-idn-qualified-on (PEN-29-AC1/AC2; /admin/identity/qualified-on)', () => {
  it('QON_PEN29_AC1_GivenDeepLinkRevision3_WhenOpened_ThenAsksByScopeWithTheFiltersAndShowsBen', async () => {
    const { el, h, http } = await open('/admin/identity/qualified-on?scopeKind=pack_record&scopeRefId=pr1&revision=3&asOf=2026-11-12&state=qualified', QV, LOOKUPS);
    const req = await request(http, '/api/v1/qualifications/by-scope', 'GET', h);
    const q = params(req);
    expect(q.get('scopeKind')).toBe('pack_record');
    expect(q.get('scopeRefId')).toBe('pr1');
    expect(q.get('revision')).toBe('3');
    expect(q.get('asOf')).toBe('2026-11-12');
    req.flush({ items: [BEN] });
    await settle(h);
    const row = rowWith(el, 'Ben Cormier');
    expect(row, 'the Ben Cormier row').toBeTruthy();
    expect(text(row)).toContain('Authorized');
    expect(text(row)).toContain('Valid');
    expect(text(row)).toContain('3');
    expect(rowWith(el, 'Ana Broussard'), 'revision 3 lists Ben only').toBeUndefined();
  });

  it('QON_PEN29_AC1_GivenFilterForm_WhenRevision2Asked_ThenAnaListed', async () => {
    const { el, h, http } = await open('/admin/identity/qualified-on', QV, LOOKUPS);
    pick(el, /^Scope kind/, 'pack_record', /pack record|procedure/i);
    await settle(h);
    await pump(http, LOOKUPS, 3);
    await settle(h);
    pick(el, /^Target/, 'pr1', /LOTO-Press-4/);
    fill(el, /^Revision/, '2');
    fill(el, /^As of/, '2026-11-12');
    await settle(h);
    await click(el, /^(Show|Search|Apply|Apply filters)$/, h);
    const req = await request(http, '/api/v1/qualifications/by-scope', 'GET', h);
    expect(params(req).get('revision')).toBe('2');
    expect(params(req).get('scopeRefId')).toBe('pr1');
    req.flush([ANA]);
    await settle(h);
    expect(text(rowWith(el, 'Ana Broussard'))).toContain('Authorized');
  });

  it('QON_PEN29_AC2_GivenRetrainingState_WhenListed_ThenFlagShownAndQualificationStillValid', async () => {
    const { el, h, http } = await open('/admin/identity/qualified-on?scopeKind=pack_record&scopeRefId=pr1&revision=2&state=retraining', QV, LOOKUPS);
    const req = await request(http, '/api/v1/qualifications/by-scope', 'GET', h);
    expect(params(req).get('state')).toBe('retraining');
    req.flush({ items: [ANA] });
    await settle(h);
    const row = rowWith(el, 'Ana Broussard');
    expect(text(row)).toContain('Retraining needed (revision 3)');
    expect(text(row)).toContain('Valid'); // the flag informs, it removes nothing
  });

  it('QON_PEN29_GivenNoQualificationsView_WhenOpened_ThenDeniedAndNoQuery', async () => {
    const { router, http } = await open('/admin/identity/qualified-on', ['users.view'], LOOKUPS);
    expect(routeFor('/admin/identity/qualified-on'), 'the screen route exists').toBeTruthy();
    expect(router.url).toBe('/denied');
    http.expectNone((r) => path(r) === '/api/v1/qualifications/by-scope');
  });
});

// ================================================================================================ existing qualification form (PEN-29, AM-04-AC2)

const QROW = {
  id: 'q1', userId: 'u2', qualificationTypeId: 'qt2', typeName: 'Lockout authorized', certificateNumber: 'LA-0042', issuer: 'Plant safety office', issuedOn: '2026-03-10',
  expiresOn: '2027-03-10', verifiedByName: 'Ada Admin', verifiedOn: '2026-03-11', status: 'valid', daysToExpiry: 120, rowVersion: 4, evidenceFile: null,
  scopeKind: 'document', scopeRefId: 'd1', scopeRefName: 'Press 4 manual', scopeRevision: 3, roleCode: 'authorized', assessorUserId: 'u-carla', assessorName: 'Carla Dupre',
  basis: { method: 'practical' }, attestations: [{ code: 'read_procedure', text: 'Read the procedure', ticked: true, tickedAt: '2026-03-10T15:00:00Z' }], endedOn: null, retrainingForRevision: null,
};
const QENDED = { ...QROW, id: 'q2', typeName: 'Refrigerant handling, Type II', qualificationTypeId: 'qt1', status: 'ended', endedOn: '2026-12-31' };

describe('qualification form scope fields (PEN-29-AC3/AC4/AC6, AM-04-AC2)', () => {
  let app: HTMLElement | undefined;
  let http: HttpTestingController;
  afterEach(() => app?.remove());

  async function render(list: unknown[] = []): Promise<ComponentFixture<UserQualificationsSection>> {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([]), { provide: AppDialog, useValue: dialog }],
    });
    http = TestBed.inject(HttpTestingController);
    signInAs(['users.view', 'qualifications.view', 'qualifications.create', 'qualifications.edit']);
    app = document.createElement('div');
    app.className = 'ww-app';
    const main = document.createElement('main');
    app.appendChild(main);
    document.body.appendChild(app);
    const f = TestBed.createComponent(UserQualificationsSection);
    main.appendChild(f.nativeElement);
    f.componentRef.setInput('userId', 'u2');
    f.componentRef.setInput('userName', 'Ana Broussard');
    f.detectChanges();
    (await request(http, '/api/v1/users/u2/qualifications')).flush(list);
    await settle(f);
    return f;
  }

  async function addForm(f: ComponentFixture<UserQualificationsSection>): Promise<HTMLFormElement> {
    void f.componentInstance.startAdd();
    await pump(http, LOOKUPS, 4);
    await settle(f);
    return form(f.nativeElement as HTMLElement, 'qualification-form');
  }

  it('QF_PEN29_AM04_AC2_GivenScopeRoleAssessorEnded_WhenSaved_ThenPostedWithTheNewFields', async () => {
    const f = await render();
    const qf = await addForm(f);
    pick(qf, /^Qualification type|^Type/, 'qt2', /Lockout authorized/);
    pick(qf, /^Scope kind/, 'document', /document/i);
    await settle(f);
    await pump(http, LOOKUPS, 3);
    await settle(f);
    pick(qf, /^Target/, 'd1', /Press 4 manual/);
    fill(qf, /^Revision/, '3');
    pick(qf, /^Role/, 'authorized', /^Authorized$/);
    pick(qf, /^Assessor/, 'u-carla', /Carla Dupre/);
    fill(qf, /^Ended on/, '2026-12-31');
    await settle(f);
    (button(qf, /^Save qualification$/) as HTMLButtonElement).click();
    await settle(f);
    const req = await request(http, '/api/v1/users/u2/qualifications', 'POST', f);
    const body = (req.request.body instanceof FormData ? JSON.parse(String(req.request.body.get('data'))) : req.request.body) as Record<string, unknown>;
    expect(body['scopeKind']).toBe('document');
    expect(body['scopeRefId']).toBe('d1');
    expect(Number(body['scopeRevision'])).toBe(3);
    expect(body['roleCode']).toBe('authorized');
    expect(body['assessorUserId']).toBe('u-carla');
    expect(body['endedOn']).toBe('2026-12-31');
  });

  it('QF_PEN29_AC3_GivenUnknownRevision_WhenRefused422_ThenTheServerSentenceShown', async () => {
    const f = await render();
    const qf = await addForm(f);
    pick(qf, /^Qualification type|^Type/, 'qt2', /Lockout authorized/);
    pick(qf, /^Scope kind/, 'document', /document/i);
    await settle(f);
    await pump(http, LOOKUPS, 3);
    pick(qf, /^Target/, 'd1', /Press 4 manual/);
    fill(qf, /^Revision/, '9');
    await settle(f);
    (button(qf, /^Save qualification$/) as HTMLButtonElement).click();
    await settle(f);
    await fail(http, '/api/v1/users/u2/qualifications', 'POST', f, 422, 'qualification_scope_revision_unknown', "Document 'Press 4 manual' has no revision 9.");
    expect(text(f.nativeElement as HTMLElement)).toContain("Document 'Press 4 manual' has no revision 9.");
  });

  it('QF_PEN29_AC6_GivenScopedQualification_WhenListed_ThenScopeRevisionRoleAndAssessorShownApartFromVerifier', async () => {
    const f = await render([QROW]);
    const row = rowWith(f.nativeElement as HTMLElement, 'Lockout authorized');
    expect(text(row)).toContain('Press 4 manual');
    expect(text(row)).toContain('Authorized');
    expect(text(row)).toContain('Carla Dupre');
    expect(text(row)).toContain('Ada Admin'); // the verifier stays a separate value
  });

  it('QF_PEN29_AC4_GivenEndedQualification_WhenListed_ThenEndedLabelAndDate', async () => {
    const f = await render([QENDED]);
    const row = rowWith(f.nativeElement as HTMLElement, 'Refrigerant handling, Type II');
    expect(text(row)).toContain('Ended');
    expect(text(row)).not.toContain('Revoked');
  });

  it('QF_PEN29_AC4_GivenValidQualification_WhenEnded_ThenPostsEndedOnAndReason', async () => {
    const f = await render([QROW]);
    const root = f.nativeElement as HTMLElement;
    await click(root, /^End( qualification)?(: Lockout authorized)?$/, f);
    const ef = form(root, 'qualification-end');
    fill(ef, /^Ended on/, '2026-12-31');
    fill(ef, /^Reason/, 'Moved to the paint line');
    await settle(f);
    await click(ef, /^(End|End qualification|Save)$/, f);
    const req = await request(http, '/api/v1/qualifications/q1/end', 'POST', f);
    expect(req.request.body).toEqual(expect.objectContaining({ endedOn: '2026-12-31', reason: 'Moved to the paint line' }));
  });

  it('QF_PEN29_GivenScopedQualification_WhenEdited_ThenPutKeepsScope', async () => {
    const f = await render([QROW]);
    const root = f.nativeElement as HTMLElement;
    void f.componentInstance.startEdit(QROW as never);
    await pump(http, LOOKUPS, 4);
    await settle(f);
    const qf = form(root, 'qualification-form');
    expect((field(qf, /^Revision/) as HTMLInputElement).value).toBe('3');
    (button(qf, /^Save qualification$/) as HTMLButtonElement).click();
    await settle(f);
    const req = await request(http, '/api/v1/qualifications/q1', 'PUT', f);
    const body = (req.request.body instanceof FormData ? JSON.parse(String(req.request.body.get('data'))) : req.request.body) as Record<string, unknown>;
    expect(body['scopeKind']).toBe('document');
    expect(Number(body['scopeRevision'])).toBe(3);
    expect(body['assessorUserId']).toBe('u-carla');
  });
});

// ================================================================================================ scr-idn-qual-requirements (PEN-30)

const REQ1 = { id: 'r1', subjectKind: 'asset_class', subjectId: 'ac1', subjectCode: null, subjectName: 'Walk-in cooler', qualificationTypeId: 'qt1', typeName: 'Refrigerant handling, Type II',
  scopeKind: null, scopeRefId: null, scopeRevision: null, roleCode: null, slotCode: null, checkAt: ['assignment', 'signing'], enforcement: 'warn', retiredAt: null, rowVersion: 1 };
const REQ2 = { ...REQ1, id: 'r2', subjectKind: 'record_type', subjectId: null, subjectCode: 'test_pack_corrective_action', subjectName: 'Corrective action (test pack)',
  qualificationTypeId: 'qt2', typeName: 'Lockout authorized', enforcement: 'block' };
const REQ3 = { ...REQ1, id: 'r3', subjectName: 'Ice machine', typeName: 'Refrigerant handling, Type II', retiredAt: '2026-11-20T15:00:00Z' };
const RT: Record<string, unknown> = { ...LOOKUPS, '/api/v1/qualification-requirements': { items: [REQ1, REQ2, REQ3] }, '/api/v1/qualification-requirements/r1': REQ1 };
const QADMIN = ['qualifications.view', 'qualifications.administer'];

describe('scr-idn-qual-requirements (PEN-30; /admin/identity/qualification-requirements)', () => {
  it('QRQ_PEN30_GivenRows_WhenListed_ThenSubjectTypeAndEnforcementLabels', async () => {
    const { el } = await open('/admin/identity/qualification-requirements', QV, RT);
    expect(text(rowWith(el, 'Walk-in cooler', 'Refrigerant handling, Type II'))).toContain('Warn');
    expect(text(rowWith(el, 'Corrective action (test pack)', 'Lockout authorized'))).toContain('Block');
    expect(text(rowWith(el, 'Ice machine'))).toContain('Retired');
  });

  it('QRQ_PEN30_AC2_GivenNewForm_WhenSaved_ThenPostsAssetClassSubjectTypeAndWarn', async () => {
    const { el, h, http } = await open('/admin/identity/qualification-requirements/new', QADMIN, RT);
    const f = form(el, 'qualification-requirement');
    pick(f, /^Subject kind/, 'asset_class', /asset class/i);
    await settle(h);
    await pump(http, RT, 3);
    await settle(h);
    pick(f, /^Subject$/, 'ac1', /Walk-in cooler/);
    pick(f, /^Qualification type/, 'qt1', /Refrigerant handling, Type II/);
    await settle(h);
    await click(f, /^(Save|Create|Save requirement|Create requirement)$/, h);
    const req = await request(http, '/api/v1/qualification-requirements', 'POST', h);
    expect(req.request.body).toEqual(expect.objectContaining({ subjectKind: 'asset_class', subjectId: 'ac1', qualificationTypeId: 'qt1' }));
    expect((req.request.body as { enforcement?: string }).enforcement ?? 'warn').toBe('warn'); // PK2: warn by default
  });

  it('QRQ_PEN30_AC4_GivenDetail_WhenSetToBlockWithReason_ThenPutCarriesBlockReasonAndRowVersion', async () => {
    const { el, h, http } = await open('/admin/identity/qualification-requirements/r1', QADMIN, RT);
    const f = form(el, 'qualification-requirement');
    pick(f, /^Enforcement/, 'block', /^Block/);
    await settle(h);
    fill(f, /^Reason/, 'Pack rule 4.2');
    await settle(h);
    await click(f, /^(Save|Save requirement)$/, h);
    const req = await request(http, '/api/v1/qualification-requirements/r1', 'PUT', h);
    expect(req.request.body).toEqual(expect.objectContaining({ enforcement: 'block', reason: 'Pack rule 4.2', rowVersion: 1 }));
  });

  it('QRQ_PEN30_AC4_GivenBlockWithoutReason_WhenSaved_ThenNoPutAndTheReasonAsked', async () => {
    const { el, h, http } = await open('/admin/identity/qualification-requirements/r1', QADMIN, RT);
    const f = form(el, 'qualification-requirement');
    pick(f, /^Enforcement/, 'block', /^Block/);
    await settle(h);
    await click(f, /^(Save|Save requirement)$/, h);
    expect(http.match((r) => path(r) === '/api/v1/qualification-requirements/r1' && r.method === 'PUT')).toHaveLength(0);
    expect(text(el)).toMatch(/reason/i);
  });

  it('QRQ_PEN30_AC6_GivenConcurrentChange_WhenRefused409_ThenTheServerSentenceShown', async () => {
    const { el, h, http } = await open('/admin/identity/qualification-requirements/r1', QADMIN, RT);
    const f = form(el, 'qualification-requirement');
    pick(f, /^Enforcement/, 'block', /^Block/);
    fill(f, /^Reason/, 'Pack rule 4.2');
    await settle(h);
    await click(f, /^(Save|Save requirement)$/, h);
    await fail(http, '/api/v1/qualification-requirements/r1', 'PUT', h, 409, 'concurrent_update', 'Someone else changed this requirement. Reload it and try again.');
    expect(text(el)).toContain('Someone else changed this requirement. Reload it and try again.');
  });

  it('QRQ_PEN30_AC2_GivenDetail_WhenRetired_ThenPostsRetire', async () => {
    const { el, h, http } = await open('/admin/identity/qualification-requirements/r1', QADMIN, RT);
    await click(el, /^Retire( requirement)?$/, h);
    await confirmIfAsked(/^Retire( requirement)?$/, h);
    await request(http, '/api/v1/qualification-requirements/r1/retire', 'POST', h);
  });

  it('QRQ_PEN30_GivenViewOnly_WhenListed_ThenNoNewRequirementAction', async () => {
    const { el } = await open('/admin/identity/qualification-requirements', QV, RT);
    expect(text(el)).toContain('Walk-in cooler');
    const b = button(el, /^New requirement$/);
    expect(!b || b.disabled).toBe(true);
  });
});

// ================================================================================================ scr-idn-visibility-rules (PEN-32)

const RULE1 = { id: 'v1', subjectKind: 'record_type', subjectCode: 'test_pack_safety_incident', fieldCode: null, roleId: 'role-sl', roleName: 'Safety Lead', effect: 'visible_only',
  source: 'admin', retiredAt: null, rowVersion: 1 };
const RULE2 = { id: 'v2', subjectKind: 'field', subjectCode: 'test_pack_safety_incident', fieldCode: 'injured_party_name', roleId: 'role-tech', roleName: 'Technician', effect: 'hide',
  source: 'pack', retiredAt: null, rowVersion: 1 };
const ROLES = [{ id: 'role-sl', name: 'Safety Lead', status: 'active' }, { id: 'role-tech', name: 'Technician', status: 'active' }, { id: 'role-aud', name: 'Read-only/Auditor', status: 'active' }];
const VT: Record<string, unknown> = { ...LOOKUPS, '/api/v1/visibility-rules': { items: [RULE1, RULE2] }, '/api/v1/visibility-rules/v1': RULE1, '/api/v1/roles': ROLES };
const RADMIN = ['roles.view', 'roles.administer'];

describe('scr-idn-visibility-rules (PEN-32; /admin/identity/visibility-rules)', () => {
  it('VIS_PEN32_GivenRules_WhenListed_ThenSubjectRoleAndEffectLabels', async () => {
    const { el } = await open('/admin/identity/visibility-rules', ['roles.view'], VT);
    expect(text(rowWith(el, 'Safety Lead'))).toContain('Visible only to');
    const hide = rowWith(el, 'injured_party_name');
    expect(text(hide)).toContain('Hidden from');
    expect(text(hide)).toContain('Technician');
  });

  it('VIS_PEN32_AC1_GivenNewForm_WhenSaved_ThenPostsRecordTypeRoleAndVisibleOnly', async () => {
    const { el, h, http } = await open('/admin/identity/visibility-rules/new', RADMIN, VT);
    const f = form(el, 'visibility-rule');
    pick(f, /^Kind/, 'record_type', /record type/i);
    await settle(h);
    pick(f, /^Record type/, 'test_pack_safety_incident', /Safety incident/);
    pick(f, /^Role/, 'role-sl', /^Safety Lead$/);
    pick(f, /^Effect/, 'visible_only', /^Visible only to/);
    await settle(h);
    await click(f, /^(Save|Create|Save rule|Create rule)$/, h);
    const req = await request(http, '/api/v1/visibility-rules', 'POST', h);
    expect(req.request.body).toEqual(expect.objectContaining({ subjectKind: 'record_type', subjectCode: 'test_pack_safety_incident', roleId: 'role-sl', effect: 'visible_only' }));
  });

  it('VIS_PEN32_AC7_GivenRuleWithoutRole_WhenRefused422_ThenTheServerSentenceShown', async () => {
    const { el, h, http } = await open('/admin/identity/visibility-rules/new', RADMIN, VT);
    const f = form(el, 'visibility-rule');
    pick(f, /^Kind/, 'record_type', /record type/i);
    await settle(h);
    pick(f, /^Record type/, 'test_pack_safety_incident', /Safety incident/);
    pick(f, /^Effect/, 'visible_only', /^Visible only to/);
    await settle(h);
    await click(f, /^(Save|Create|Save rule|Create rule)$/, h);
    const posted = http.match((r) => path(r) === '/api/v1/visibility-rules' && r.method === 'POST');
    if (posted.length) {
      posted[0].flush({ type: 'urn:wrenchwell:problem:visibility_rule_needs_role', status: 422, code: 'visibility_rule_needs_role', detail: 'A visible-only rule must name a role.' },
        { status: 422, statusText: 'Refused' });
      await settle(h);
      expect(text(el)).toContain('A visible-only rule must name a role.');
    } else {
      expect(text(el), 'the form asks for the role before sending').toMatch(/role/i);
    }
  });

  it('VIS_PEN32_GivenRule_WhenRetired_ThenPostsRetire', async () => {
    const { el, h, http } = await open('/admin/identity/visibility-rules/v1', RADMIN, VT);
    expect(text(el)).toContain('Safety Lead');
    await click(el, /^Retire( rule)?$/, h);
    await confirmIfAsked(/^Retire( rule)?$/, h);
    await request(http, '/api/v1/visibility-rules/v1/retire', 'POST', h);
  });

  it('VIS_PEN32_GivenNoRolesView_WhenOpened_ThenDenied', async () => {
    const { router, http } = await open('/admin/identity/visibility-rules', ['users.view'], VT);
    expect(routeFor('/admin/identity/visibility-rules'), 'the screen route exists').toBeTruthy();
    expect(router.url).toBe('/denied');
    http.expectNone((r) => path(r) === '/api/v1/visibility-rules');
  });
});

// ================================================================================================ scr-idn-external-list / detail (PEN-33)

const DANA = { id: 'x1', userId: 'u-dana', name: 'Dana Whitfield (State surveyor)', email: 'dana.whitfield@state.test', kind: 'external_read', siteIds: ['s1'], siteNames: ['Houma Plant'],
  recordTypeCodes: ['test_pack_corrective_action'], dateFrom: '2026-01-01', dateTo: '2026-11-30', expiresOn: '2026-12-12', status: 'active', extensionCount: 1, rowVersion: 2,
  extensions: [{ at: '2026-12-10T16:00:00Z', byName: 'Priya Okafor', oldExpiresOn: '2026-12-10', newExpiresOn: '2026-12-12', reason: 'Surveyor visit moved' }] };
const GONE = { ...DANA, id: 'x2', userId: 'u-lee', name: 'Lee Marsh (Insurer)', email: 'lee.marsh@insurer.test', status: 'deactivated', extensionCount: 0, extensions: [] };
const EXP = { ...DANA, id: 'x3', userId: 'u-kay', name: 'Kay Simon (Auditor)', email: 'kay.simon@audit.test', status: 'expired', extensionCount: 0, extensions: [] };
const XROLES = [{ id: 'role-ext', name: 'External Auditor (view only)', status: 'active' }, { id: 'role-tech', name: 'Technician', status: 'active' }];
const XT: Record<string, unknown> = { ...LOOKUPS, '/api/v1/external-accounts': { items: [DANA, GONE, EXP] }, '/api/v1/external-accounts/x1': DANA,
  '/api/v1/external-accounts/x2': GONE, '/api/v1/external-accounts/x3': EXP, '/api/v1/roles': XROLES };
const UADMIN = ['users.view', 'users.administer'];

describe('scr-idn-external-list (PEN-33; /admin/identity/external-accounts)', () => {
  it('EXT_LIST_PEN33_GivenAccounts_WhenListed_ThenNameSitesTypesExpiryAndStatus', async () => {
    const { el } = await open('/admin/identity/external-accounts', ['users.view'], XT);
    const row = rowWith(el, 'Dana Whitfield (State surveyor)');
    expect(row, 'the Dana row').toBeTruthy();
    expect(text(row)).toContain('Houma Plant');
    expect(text(row)).toMatch(/Corrective action|test_pack_corrective_action/);
    expect(text(row)).toContain('2026-12-12');
    expect(text(row)).toContain('Active');
    expect(text(rowWith(el, 'Lee Marsh (Insurer)'))).toContain('Deactivated');
    expect(text(rowWith(el, 'Kay Simon (Auditor)'))).toContain('Expired');
  });

  it('EXT_LIST_PEN33_GivenViewOnly_WhenListed_ThenNoNewAccountAction', async () => {
    const { el } = await open('/admin/identity/external-accounts', ['users.view'], XT);
    expect(text(el)).toContain('Dana Whitfield');
    const b = button(el, /^New external account$/);
    expect(!b || b.disabled).toBe(true);
  });

  it('EXT_LIST_PEN33_GivenNoUsersView_WhenOpened_ThenDenied', async () => {
    const { router, http } = await open('/admin/identity/external-accounts', ['roles.view'], XT);
    expect(routeFor('/admin/identity/external-accounts'), 'the screen route exists').toBeTruthy();
    expect(router.url).toBe('/denied');
    http.expectNone((r) => path(r) === '/api/v1/external-accounts');
  });
});

describe('scr-idn-external-detail (PEN-33-AC1/AC2/AC4)', () => {
  async function newForm(expires: string) {
    const o = await open('/admin/identity/external-accounts/new', UADMIN, XT);
    const f = form(o.el, 'external-account');
    fill(f, /^Name/, 'Dana Whitfield (State surveyor)');
    fill(f, /^Email/, 'dana.whitfield@state.test');
    pick(f, /^Role/, 'role-ext', /External Auditor \(view only\)/);
    tickOrSelect(f, /^Sites/, 's1', /Houma Plant/);
    tickOrSelect(f, /^Record types/, 'test_pack_corrective_action', /Corrective action/);
    fill(f, /^Records from/, '2026-01-01');
    fill(f, /^Records to/, '2026-11-30');
    fill(f, /^Expires on/, expires);
    await settle(o.h);
    await click(f, /^(Create|Create account|Save)$/, o.h);
    return o;
  }

  it('EXT_NEW_PEN33_AC1_GivenForm_WhenCreated_ThenPostsRoleSitesTypesDatesAndExpiry', async () => {
    const { h, http } = await newForm('2026-12-12');
    const req = await request(http, '/api/v1/external-accounts', 'POST', h);
    const b = req.request.body as Record<string, unknown>;
    expect(b['name']).toBe('Dana Whitfield (State surveyor)');
    expect(b['email']).toBe('dana.whitfield@state.test');
    expect(b['roleId']).toBe('role-ext');
    expect(b['siteIds']).toEqual(['s1']);
    expect(b['recordTypeCodes']).toEqual(['test_pack_corrective_action']);
    expect(b['dateFrom']).toBe('2026-01-01');
    expect(b['dateTo']).toBe('2026-11-30');
    expect(b['expiresOn']).toBe('2026-12-12');
  });

  it('EXT_NEW_PEN33_AC2_GivenSixteenDays_WhenRefused422_ThenTheExactSentenceShown', async () => {
    const { el, h, http } = await newForm('2026-12-16');
    await fail(http, '/api/v1/external-accounts', 'POST', h, 422, 'external_account_lifetime_exceeded', 'An external account can last at most 14 days. The latest allowed date is 2026-12-15.');
    expect(text(el)).toContain('An external account can last at most 14 days. The latest allowed date is 2026-12-15.');
  });

  it('EXT_NEW_PEN33_AC2_GivenRoleThatCanEdit_WhenRefused422_ThenTheServerSentenceShown', async () => {
    const { el, h, http } = await newForm('2026-12-12');
    await fail(http, '/api/v1/external-accounts', 'POST', h, 422, 'external_role_not_read_only', 'An external account can only hold view access. Remove: work_orders.edit.');
    expect(text(el)).toContain('An external account can only hold view access. Remove: work_orders.edit.');
  });

  it('EXT_DETAIL_PEN33_AC4_GivenActive_WhenOpened_ThenExtensionHistoryShown', async () => {
    const { el } = await open('/admin/identity/external-accounts/x1', ['users.view'], XT);
    expect(text(el)).toContain('Dana Whitfield (State surveyor)');
    const ext = rowWith(el, 'Surveyor visit moved');
    expect(ext, 'the extension row').toBeTruthy();
    expect(text(ext)).toContain('2026-12-10');
    expect(text(ext)).toContain('2026-12-12');
    expect(text(ext)).toContain('Priya Okafor');
  });

  it('EXT_DETAIL_PEN33_AC4_GivenActive_WhenExtended_ThenPostsNewExpiryReasonAndRowVersion', async () => {
    const { el, h, http } = await open('/admin/identity/external-accounts/x1', UADMIN, XT);
    await click(el, /^Extend$/, h);
    const f = form(el, 'external-extend');
    fill(f, /^New expiry/, '2026-12-20');
    fill(f, /^Reason/, 'Surveyor visit moved');
    await settle(h);
    await click(f, /^Extend$/, h);
    const req = await request(http, '/api/v1/external-accounts/x1/extend', 'POST', h);
    expect(req.request.body).toEqual(expect.objectContaining({ newExpiresOn: '2026-12-20', reason: 'Surveyor visit moved', rowVersion: 2 }));
  });

  it('EXT_DETAIL_PEN33_AC4_GivenBlankReason_WhenRefused_ThenReasonRequiredShown', async () => {
    const { el, h, http } = await open('/admin/identity/external-accounts/x1', UADMIN, XT);
    await click(el, /^Extend$/, h);
    const f = form(el, 'external-extend');
    fill(f, /^New expiry/, '2026-12-20');
    await settle(h);
    await click(f, /^Extend$/, h);
    const sent = http.match((r) => path(r) === '/api/v1/external-accounts/x1/extend' && r.method === 'POST');
    if (sent.length) {
      sent[0].flush({ type: 'urn:wrenchwell:problem:reason_required', status: 422, code: 'reason_required', detail: 'Give a reason for the extension.' }, { status: 422, statusText: 'Refused' });
      await settle(h);
      expect(text(el)).toContain('Give a reason for the extension.');
    } else {
      expect(text(f)).toMatch(/reason/i);
    }
  });

  it('EXT_DETAIL_PEN33_GivenActive_WhenEndedNow_ThenUsesTheUserDeactivateRoute', async () => {
    const { el, h, http } = await open('/admin/identity/external-accounts/x1', UADMIN, XT);
    await click(el, /^End now$/, h);
    const end = document.querySelector('form[data-ww-form="external-end"]') as HTMLFormElement | null;
    if (end) {
      fill(end, /^Reason/, 'Survey finished early');
      await settle(h);
      await click(end, /^(End now|Deactivate)$/, h);
    } else {
      await confirmIfAsked(/^(End now|Deactivate)$/, h);
    }
    await request(http, '/api/v1/users/u-dana/deactivate', 'POST', h);
  });

  it('EXT_DETAIL_PEN33_GivenDeactivated_WhenOpened_ThenNoExtend', async () => {
    const { el } = await open('/admin/identity/external-accounts/x2', UADMIN, XT);
    expect(text(el)).toContain('Lee Marsh (Insurer)');
    expect(text(el)).toContain('Deactivated');
    const b = button(el, /^Extend$/);
    expect(!b || b.disabled).toBe(true);
  });

  it('EXT_DETAIL_PEN33_AC4_GivenExpired_WhenOpened_ThenExtendOffered', async () => {
    const { el } = await open('/admin/identity/external-accounts/x3', UADMIN, XT);
    expect(text(el)).toContain('Expired');
    const b = button(el, /^Extend$/);
    expect(b && !b.disabled, 'an expired account can be extended (reactivates the same user)').toBe(true);
  });
});

// ================================================================================================ menu

describe('MENU (Run 9 R4: identity admin screens)', () => {
  const items = MENU.flatMap((g) => g.items);
  for (const [route, permission] of [
    ['/admin/identity/qualified-on', 'qualifications.view'],
    ['/admin/identity/qualification-requirements', 'qualifications.view'],
    ['/admin/identity/visibility-rules', 'roles.view'],
    ['/admin/identity/external-accounts', 'users.view'],
  ] as const) {
    it(`MENU_R4_${route}_IsListedOnceWith_${permission}`, () => {
      const hits = items.filter((i) => i.route === route);
      expect(hits, `one menu item for ${route}`).toHaveLength(1);
      expect(hits[0].permission).toBe(permission);
    });
  }
});
