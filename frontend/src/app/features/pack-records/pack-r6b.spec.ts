import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';

/**
 * Run 12 R6b fix slice (QA28, red first): the R6 runtime validation defects on the generic pack record screens
 * (dev_scratch\r6\runtime_validation_r6.md; rulings F1016, F1017 in dev_status.md R6). A test type shaped like the incident (user_ref
 * investigator, close_requires with a message, approval slot 1); synthetic data. Existing specs are not changed.
 * - R6-D2 / F1016 (RS privacy): a record answered with ownerView true (the creator reading through the owner-visible exception; the types
 *   read leaves the hidden type out) is shown read-only on its own fields: the status shows the record's statusLabel (never the raw code),
 *   and the page asks NONE of signature-slots, signatures, signatures/pending, entries, links, retention (the server keeps them the
 *   unknown-id 404; no "not found" panels). Sibling: a normal reader (ownerView false) still gets every panel.
 * - R6-D3 / F1017 (RS identity): a user_ref field takes its people from the pack record people reads, never GET /users (users.view): on an
 *   existing record the record-scoped GET /pack-records/{id}/people; on the new record form GET /pack-records/people?siteId=&recordType=
 *   for the chosen site. Each answers { items: [{ id, name }] } and the field becomes a choice of those names.
 * - O-2: after a successful slot signature the earlier "This record cannot close yet" list is gone (it described the record before the
 *   signature); a status chosen after the reload is the one posted (sibling).
 * Cross-org and other-site refusals of these reads are backend (INT Run12 R6bFixTests).
 */

const ME = 'u-tom';
const SITE = { id: 's1', name: 'Plant 2', shortCode: 'P2', city: 'Albany', country: 'US', timeZone: 'America/New_York', status: 'active' };
const SITE2 = { id: 's2', name: 'Plant 1', shortCode: 'P1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };

function signInAs(permissions: string[], sites = [SITE]): void {
  TestBed.inject(Session).me.set({
    user: { id: ME, name: 'Tom Ware', email: 'tom@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions,
    sites,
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

/** Every request made so far (method and path), flushed or not, kept across pumps. */
type Seen = { method: string; path: string; params: Record<string, string> }[];

async function pump(http: HttpTestingController, table: Record<string, unknown>, seen: Seen, rounds = 8): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match(() => true)) {
      const p = path(r.request);
      const params: Record<string, string> = {};
      for (const k of r.request.params.keys()) params[k] = r.request.params.get(k) ?? '';
      seen.push({ method: r.request.method, path: p, params });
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

const button = (root: ParentNode, label: RegExp) => [...root.querySelectorAll('button')].find((b) => label.test(text(b))) as HTMLButtonElement | undefined;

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

const TYPE_CODE = 'test_incident';
const STATUSES = [{ code: 'open', label: 'Open', closing: false }, { code: 'investigating', label: 'Investigating', closing: false }, { code: 'closed', label: 'Closed', closing: true }];
const LAYOUT = {
  layoutVersion: 1, lockOnSigning: false, statuses: STATUSES,
  fields: [
    { code: 'what_happened', label: 'What happened', kind: 'text', maxLength: 2000, detailOnly: true },
    { code: 'investigator', label: 'Investigator', kind: 'user_ref' },
  ],
  closeRequires: [{ kind: 'slots_signed', slots: [1], message: 'The incident needs its approval signature before it closes.' }],
};
const TYPE = { code: TYPE_CODE, name: 'Incident (test)', regulated: true, levelNow: 'simple', packCode: 'test_pack', statuses: STATUSES, layout: LAYOUT, fields: [] };
const RECORD = (o: Record<string, unknown> = {}) => ({
  id: 'inc1', recordTypeCode: TYPE_CODE, recordTypeName: 'Incident (test)', siteId: 's1', assetId: null, title: 'INC-0011', status: 'open',
  fields: { what_happened: 'Press cycled during die change', investigator: null },
  recordVersion: 1, rowVersion: 1, closedAt: null, sealedRegulated: false, addenda: [], signatures: [], layoutVersion: 1, lockedAt: null, layout: LAYOUT, ...o,
});
const SLOT = (state = 'open') => ({ slotNo: 1, label: 'Approved by', meaning: 'approved', meaningLabel: 'Approved', signerMode: 'single', state, reasonCode: null, reason: null, allowOverride: false, signatures: [] });
const PEOPLE = { items: [{ id: 'u-lee', name: 'Lee Park' }, { id: 'u-dana', name: 'Dana Ortiz' }] };
const COMMON: Record<string, unknown> = {
  '/api/v1/pack-records/types': [TYPE], '/api/v1/pack-records/inc1': RECORD(), '/api/v1/sites': [SITE],
  '/api/v1/pack-records/inc1/signature-slots': [SLOT()], '/api/v1/pack-records/inc1/signatures': [], '/api/v1/pack-records/inc1/signatures/pending': [],
  '/api/v1/pack-records/inc1/links': [], '/api/v1/pack-records/inc1/entries': [],
  '/api/v1/pack-records/inc1/retention': { recordId: 'inc1', recordTypeCode: TYPE_CODE, retainUntil: null, status: 'keep', text: 'No period stated by the source; kept until you set one' },
  '/api/v1/pack-records/inc1/people': PEOPLE, '/api/v1/pack-records/people': PEOPLE,
};
/** The Authorized Employee verbs and the Safety Coordinator's: pack_records view, create, edit, sign, approve - and NO users.view. */
const NO_USERS_VIEW = ['pack_records.view', 'pack_records.create', 'pack_records.edit', 'pack_records.sign', 'pack_records.approve'];

async function open(url: string, permissions = NO_USERS_VIEW, table: Record<string, unknown> = {}, sites = [SITE]) {
  const hit = routeAt(['records/pack']);
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      ...(hit ? [{ path: hit.full, loadChildren: hit.route.loadChildren, canActivate: hit.route.canActivate } as Route] : []),
      { path: '**', component: Blank },
    ])],
  });
  const http = TestBed.inject(HttpTestingController);
  signInAs(permissions, sites);
  const all = { ...COMMON, ...table };
  const seen: Seen = [];
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await pump(http, all, seen);
  await nav;
  await settle(h);
  await pump(http, all, seen, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http, all, seen, more: async () => { await pump(http, all, seen, 4); await settle(h); } };
}

const asked = (seen: Seen, p: string) => seen.filter((s) => s.method === 'GET' && s.path === p);
const PANEL_READS = ['signature-slots', 'signatures', 'signatures/pending', 'entries', 'links', 'retention'];

describe('Run 12 R6b: the owner view of a hidden-type record (R6-D2, F1016)', () => {
  const OWNER = { '/api/v1/pack-records/types': [], '/api/v1/pack-records/inc1': RECORD({ ownerView: true, statusLabel: 'Open' }) };

  it('R6B_D2_GivenOwnerView_WhenTheDetailOpens_ThenNoPanelReadIsAskedAndNoNotFoundPanelShows', async () => {
    const { el, seen, more } = await open(`/records/pack/${TYPE_CODE}/inc1`, NO_USERS_VIEW, OWNER);
    await more();
    expect(text(el.querySelector('h1'))).toBe('INC-0011');
    for (const sub of PANEL_READS) expect(asked(seen, `/api/v1/pack-records/inc1/${sub}`).length, `GET .../${sub} is not asked in an owner view`).toBe(0);
    expect(text(el)).not.toContain('The record was not found.');
    expect(text(el)).not.toContain('This record does not exist or was removed');
    expect(text(el)).toContain('Press cycled during die change');
  });

  it('R6B_D2_GivenOwnerView_WhenTheStatusShows_ThenTheRecordStatusLabelNotTheCode', async () => {
    const { el } = await open(`/records/pack/${TYPE_CODE}/inc1`, NO_USERS_VIEW, OWNER);
    const status = text(el.querySelector('.pk-status'));
    expect(status).toContain('Open');
    expect(status).not.toMatch(/\bopen\b/);
  });

  it('R6B_D2_GivenOwnerView_WhenShown_ThenReadOnlyOnItsOwnFields (no save, no status change, no signing action)', async () => {
    const { el } = await open(`/records/pack/${TYPE_CODE}/inc1`, NO_USERS_VIEW, OWNER);
    expect(el.querySelector('form[data-ww-form="pack-status"]')).toBeNull();
    expect(button(el, /^Save$/)).toBeUndefined();
    expect(button(el, /^(Approve|Sign slot 1|Sign)$/)).toBeUndefined();
    expect(button(el, /^Create corrective work order$/)).toBeUndefined();
  });

  it('R6B_D2_SIBLING_GivenANamedReader_WhenTheDetailOpens_ThenEveryPanelIsAskedAsBefore', async () => {
    const { seen, more } = await open(`/records/pack/${TYPE_CODE}/inc1`, NO_USERS_VIEW, { '/api/v1/pack-records/inc1': RECORD({ ownerView: false, statusLabel: 'Open' }) });
    await more();
    for (const sub of PANEL_READS) expect(asked(seen, `/api/v1/pack-records/inc1/${sub}`).length, `GET .../${sub} is asked for a named reader`).toBeGreaterThan(0);
  });
});

describe('Run 12 R6b: person fields read the pack record people, never /users (R6-D3, F1017)', () => {
  it('R6B_D3_GivenAnExistingRecordAndNoUsersView_WhenTheDetailOpens_ThenTheRecordScopedPeopleReadAndNeverUsers', async () => {
    const { el, seen } = await open(`/records/pack/${TYPE_CODE}/inc1`);
    expect(asked(seen, '/api/v1/users').length, 'GET /users is never asked').toBe(0);
    expect(asked(seen, '/api/v1/pack-records/inc1/people').length, 'GET /pack-records/inc1/people is asked').toBeGreaterThan(0);
    const sel = field(el, /^Investigator/) as HTMLSelectElement | null;
    expect(sel?.tagName, 'the person field is a choice').toBe('SELECT');
    const options = [...sel!.options].map((o) => text(o));
    expect(options).toContain('Lee Park');
    expect(options).toContain('Dana Ortiz');
  });

  it('R6B_D3_GivenAnExistingRecord_WhenAPersonIsChosenAndSaved_ThenTheIdIsSent', async () => {
    const { el, h, http } = await open(`/records/pack/${TYPE_CODE}/inc1`);
    const f = el.querySelector('form[data-ww-form="pack-record"]')!;
    fill(f, /^Investigator/, 'u-lee');
    await settle(h);
    button(f, /^Save$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/pack-records/inc1', 'PATCH', h);
    expect((req.request.body as { fields: Record<string, unknown> }).fields['investigator']).toBe('u-lee');
  });

  it('R6B_D3_SIBLING_GivenAnotherRecord_WhenOpened_ThenItsOwnPeopleRouteIsAsked', async () => {
    const { seen } = await open(`/records/pack/${TYPE_CODE}/inc2`, NO_USERS_VIEW, {
      '/api/v1/pack-records/inc2': RECORD({ id: 'inc2', title: 'INC-0012' }), '/api/v1/pack-records/inc2/people': PEOPLE,
      '/api/v1/pack-records/inc2/signature-slots': [], '/api/v1/pack-records/inc2/signatures': [], '/api/v1/pack-records/inc2/signatures/pending': [],
      '/api/v1/pack-records/inc2/links': [], '/api/v1/pack-records/inc2/entries': [],
    });
    expect(asked(seen, '/api/v1/pack-records/inc2/people').length).toBeGreaterThan(0);
    expect(asked(seen, '/api/v1/pack-records/inc1/people').length).toBe(0);
    expect(asked(seen, '/api/v1/users').length).toBe(0);
  });

  it('R6B_D3_GivenTheNewRecordForm_WhenTheSiteIsKnown_ThenThePackPeopleReadForThatSiteAndTypeAndNeverUsers', async () => {
    const { el, seen } = await open(`/records/pack/${TYPE_CODE}/new`);
    expect(asked(seen, '/api/v1/users').length, 'GET /users is never asked').toBe(0);
    const reads = asked(seen, '/api/v1/pack-records/people');
    expect(reads.length, 'GET /pack-records/people is asked').toBeGreaterThan(0);
    expect(reads[reads.length - 1].params).toEqual(expect.objectContaining({ siteId: 's1', recordType: TYPE_CODE }));
    const sel = field(el, /^Investigator/) as HTMLSelectElement | null;
    expect(sel?.tagName).toBe('SELECT');
    expect([...sel!.options].map((o) => text(o))).toContain('Lee Park');
  });

  it('R6B_D3_SIBLING_GivenTwoSites_WhenAnotherSiteIsChosen_ThenThePeopleAreReadForThatSite', async () => {
    const { el, h, seen, more } = await open(`/records/pack/${TYPE_CODE}/new`, NO_USERS_VIEW, {}, [SITE, SITE2]);
    const f = el.querySelector('form[data-ww-form="pack-record-new"]')!;
    fill(f, /^Site/, 's2');
    await settle(h);
    await more();
    const reads = asked(seen, '/api/v1/pack-records/people');
    expect(reads.some((r) => r.params['siteId'] === 's2' && r.params['recordType'] === TYPE_CODE), JSON.stringify(reads)).toBe(true);
    expect(asked(seen, '/api/v1/users').length).toBe(0);
  });
});

describe('Run 12 R6b: the close refusal list after a signature (observation O-2)', () => {
  async function refusedThenSigned() {
    const o = await open(`/records/pack/${TYPE_CODE}/inc1`);
    const sf = o.el.querySelector('form[data-ww-form="pack-status"]')!;
    fill(sf, /^New status/, 'closed');
    await settle(o.h);
    button(sf, /^Change status$/)!.click();
    await settle(o.h);
    (await request(o.http, '/api/v1/pack-records/inc1/status', 'POST', o.h)).flush(
      { code: 'close_requirements_open', detail: 'This record cannot close yet: The incident needs its approval signature before it closes.', items: ['The incident needs its approval signature before it closes.'] },
      { status: 409, statusText: 'Conflict' });
    await settle(o.h);
    expect(o.el.querySelector('[data-testid="pack-close-items"]'), 'set-up: the refusal list shows').not.toBeNull();
    const sign = [...o.el.querySelectorAll('button')].find((b) => /^(Approve|Sign slot 1)$/.test(text(b))) as HTMLButtonElement | undefined;
    expect(sign, 'the approval slot action').toBeTruthy();
    sign!.click();
    await settle(o.h);
    await o.more();
    const dlg = document.querySelector('form[data-ww-form="pack-sign"]') as HTMLFormElement;
    expect(dlg, 'the slot dialog').not.toBeNull();
    fill(dlg, /^Password/, 'synthetic-pass');
    await settle(o.h);
    button(dlg, /^Sign$/)!.click();
    await settle(o.h);
    (await request(o.http, '/api/v1/pack-records/inc1/signatures', 'POST', o.h)).flush({ id: 'sig1', slotNo: 1 });
    o.all['/api/v1/pack-records/inc1/signature-slots'] = [SLOT('signed')];
    await settle(o.h);
    await o.more();
    await o.more();
    return o;
  }

  it('R6B_O2_GivenARefusedClose_WhenTheApprovalIsSigned_ThenTheRefusalListIsGone', async () => {
    const o = await refusedThenSigned();
    expect(text(o.el)).toContain('Slot 1 signed.');
    expect(o.el.querySelector('[data-testid="pack-close-items"]'), 'the stale close refusal list is cleared').toBeNull();
  });

  it('R6B_O2_SIBLING_GivenTheSignature_WhenClosedIsChosenAfterTheReload_ThenClosedIsPosted', async () => {
    const o = await refusedThenSigned();
    const sf = o.el.querySelector('form[data-ww-form="pack-status"]')!;
    fill(sf, /^New status/, 'closed');
    await settle(o.h);
    button(sf, /^Change status$/)!.click();
    await settle(o.h);
    const req = await request(o.http, '/api/v1/pack-records/inc1/status', 'POST', o.h);
    expect(req.request.body).toEqual(expect.objectContaining({ toStatus: 'closed' }));
  });
});
