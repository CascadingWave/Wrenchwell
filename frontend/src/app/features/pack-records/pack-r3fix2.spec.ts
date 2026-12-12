import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Router, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';

/**
 * Run 9 R3-FIX2 frontend (QA, red first): the extra R3 frontend items Z1 to Z4 of r3fix2_r4fix_items.md on the pack record detail
 * ('records/pack/:typeCode/:id'; pack-detail.ts), reached through the app routes by URL. QA readings (the Developer's markup must match or Gate 4
 * names the difference):
 * - Z1 (RS signatures): POST /api/v1/pack-records/{id}/signatures carries X-Client-Operation-Id. After an answer that is not definitive (no answer
 *   at all, status 0; 504; 5xx) the retry from the same dialog sends the SAME id (the server replays or completes the one operation); after a
 *   definitive 4xx, a success, or a new opening of the dialog, a NEW id.
 * - Z2: the legacy "Sign" button (slot-less types, POST .../sign) is offered only once GET .../signature-slots answered with an empty list
 *   (canSign && slots() !== null && slots().length === 0): not while that call is pending, not when it failed, never for a slotted type.
 * - Z3: a 422 whose problem carries errors { password, secondFactorCode, overrideReason } (server field names, QA contract) shows each message
 *   under the dialog field it names (Password, Authenticator code, Override reason; aria-invalid="true"); a 409 reads the record again
 *   (GET /api/v1/pack-records/{id}) and the server sentence stays visible.
 * - Z4: the slots, signatures and roster reads are tied to the record id they were asked for: an answer for a record the route has left is
 *   ignored.
 */

const ME = 'u-me';
const SITE = { id: 's1', name: 'Houma Plant', shortCode: 'HP', city: 'Houma', country: 'US', timeZone: 'America/Chicago', status: 'active' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: ME, name: 'Priya Okafor', email: 'priya@acme.test' },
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
const buttons = (root: ParentNode, name: RegExp) =>
  [...root.querySelectorAll('button, [role="tab"]')].filter((b) => name.test(b.getAttribute('aria-label') || text(b))) as HTMLButtonElement[];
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

function form(root: ParentNode, key: string): HTMLFormElement {
  const f = root.querySelector(`form[data-ww-form="${key}"]`) ?? document.querySelector(`form[data-ww-form="${key}"]`);
  if (!f) throw new Error(`no form ${key}`);
  return f as HTMLFormElement;
}

@Component({ template: '' })
class Blank {}

/**
 * The app route that loads code (loadChildren or loadComponent) whose full path pattern covers `url`: a loadChildren parent whose pattern is a
 * prefix of the URL, or a loadComponent route matching it whole (':x' segments match any value). Found at run time, so a missing screen
 * compiles and lands on the blank page.
 */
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



// ------------------------------------------------------------------------------------------------ fixtures (synthetic)

const TYPE = {
  code: 'test_pack_slotted_action', name: 'Slotted action (test pack)', regulated: true, levelNow: 'part11', packCode: 'test_pack',
  statuses: [{ code: 'open', label: 'Open', closing: false }, { code: 'closed', label: 'Closed', closing: true }],
  fields: [{ code: 'root_cause', label: 'Root cause', kind: 'text', required: true, scale: null, choices: null }],
};
const PLAIN = {
  code: 'test_pack_plain_note', name: 'Plain note (test pack)', regulated: false, levelNow: 'simple', packCode: 'test_pack',
  statuses: [{ code: 'open', label: 'Open', closing: false }, { code: 'closed', label: 'Closed', closing: true }],
  fields: [{ code: 'note', label: 'Note', kind: 'text', required: true, scale: null, choices: null }],
};
const RECORD = (o: Record<string, unknown> = {}) => ({
  id: 'pr1', recordTypeCode: TYPE.code, recordTypeName: TYPE.name, siteId: 's1', siteName: 'Houma Plant', assetId: null, title: 'SA-0001', status: 'open',
  fields: { root_cause: 'worn seal' }, recordVersion: 4, rowVersion: 5, closedAt: null, closedByName: null, sealedRegulated: false, addenda: [], signatures: [],
  updatedAt: '2026-11-16T15:00:00Z', ...o,
});
const SLOT = (slotNo: number, label: string, state = 'open', o: Record<string, unknown> = {}) => ({
  slotNo, label, meaning: 'reviewed', meaningLabel: 'Reviewed', signerMode: 'single', state, reasonCode: null, reason: null, allowOverride: false, signatures: [], ...o,
});
const SLOTS_PR1 = { items: [SLOT(1, 'Author', 'signed'), SLOT(2, 'Reviewer'), SLOT(3, 'Approver', 'blocked')] };
const POLICY = { level: 'part11', requires: ['credential', 'second_factor'], stepUpMode: 'strict', firstInSession: true, componentsRequired: 2, meanings: [], subjectMeaning: null };
const SLOTS_URL = '/api/v1/pack-records/pr1/signature-slots';
const SIG_URL = '/api/v1/pack-records/pr1/signatures';
const BASE: Record<string, unknown> = {
  '/api/v1/pack-records/types': [TYPE, PLAIN], '/api/v1/sites': [{ id: 's1', name: 'Houma Plant' }],
  '/api/v1/pack-records/pr1': RECORD(), '/api/v1/pack-records/pr1/signatures': { items: [] }, [SLOTS_URL]: SLOTS_PR1,
  '/api/v1/pack-records/pr1/signatures/pending': { items: [] }, '/api/v1/pack-records/pr1/signature-policy': POLICY,
};
const without = (t: Record<string, unknown>, ...keys: string[]) => Object.fromEntries(Object.entries(t).filter(([k]) => !keys.includes(k)));
const SIGNER = ['pack_records.view', 'pack_records.sign'];
const URL1 = '/records/pack/test_pack_slotted_action/pr1';

async function openSlot(n: number, table: Record<string, unknown> = BASE) {
  const o = await open(URL1, SIGNER, table);
  const b = button(o.el, new RegExp(`^Sign slot ${n}$`));
  expect(b, `a "Sign slot ${n}" action`).toBeTruthy();
  b!.click();
  await settle(o.h);
  await pump(o.http, table, 6);
  await settle(o.h);
  return o;
}

/** Fills the slot dialog's factors and submits it; the POST request. */
async function submitSlot(o: { el: HTMLElement; h: { detectChanges(): void }; http: HttpTestingController }): Promise<TestRequest> {
  const f = form(o.el, 'pack-sign');
  fill(f, /^Password/, 'not-a-real-password');
  if (field(f, /^Authenticator code/)) fill(f, /^Authenticator code/, '123456');
  await settle(o.h);
  button(f, /^Sign$/)!.click();
  await settle(o.h);
  return request(o.http, SIG_URL, 'POST', o.h);
}

const problem = (status: number, code: string, detail: string, errors?: Record<string, string[]>) =>
  ({ type: `urn:wrenchwell:problem:${code}`, title: 'Refused', status, code, detail, ...(errors ? { errors } : {}) });

/** The ways a sign attempt can end without a definitive answer: no answer at all (status 0), a gateway timeout, a server error. */
const UNSURE: [string, (r: TestRequest) => void][] = [
  ['network error (status 0)', (r) => r.error(new ProgressEvent('error'))],
  ['gateway timeout (504)', (r) => r.flush(problem(504, 'timeout', 'The server did not answer in time.'), { status: 504, statusText: 'Gateway Timeout' })],
  ['server error (500)', (r) => r.flush(problem(500, 'server', 'Something went wrong on our side.'), { status: 500, statusText: 'Server Error' })],
];

// ================================================================================================ Z1: the operation id of a slot signing

describe('pack record detail: slot signing operation id (R3-FIX2 Z1, RS signatures)', () => {
  for (const [what, answer] of UNSURE) {
    it(`Z1_PACK_GivenSlotSigning_WhenFirstAttemptEndsWith_${what.replace(/\W+/g, '_')}_ThenTheRetryKeepsTheOperationId`, async () => {
      const o = await openSlot(2);
      const first = await submitSlot(o);
      const id1 = first.request.headers.get('X-Client-Operation-Id');
      expect(id1, 'the first attempt carries an operation id').toBeTruthy();
      answer(first);
      await settle(o.h);
      const second = await submitSlot(o);
      expect(second.request.headers.get('X-Client-Operation-Id'), `the retry after a ${what} is the same operation`).toBe(id1);
    });
  }

  it('Z1_PACK_GivenSlotSigning_WhenRefusedDefinitively422_ThenTheRetryGetsANewOperationId', async () => {
    const o = await openSlot(2);
    const first = await submitSlot(o);
    const id1 = first.request.headers.get('X-Client-Operation-Id');
    first.flush(problem(422, 'signature_factor_required', 'A Part 11 style signature needs your password and an authenticator code.'), { status: 422, statusText: 'Refused' });
    await settle(o.h);
    const second = await submitSlot(o);
    expect(second.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
    expect(second.request.headers.get('X-Client-Operation-Id'), 'a definitive refusal ends the operation').not.toBe(id1);
  });

  it('Z1_PACK_GivenSlotSigned_WhenTheDialogIsOpenedAgain_ThenANewOperationId', async () => {
    const o = await openSlot(2);
    const first = await submitSlot(o);
    const id1 = first.request.headers.get('X-Client-Operation-Id');
    first.flush({ id: 'rs2', slotNo: 2 }, { status: 201, statusText: 'Created' });
    await settle(o.h);
    await pump(o.http, BASE, 6);
    await settle(o.h);
    button(o.el, /^Sign slot 2$/)!.click();
    await settle(o.h);
    await pump(o.http, BASE, 4);
    await settle(o.h);
    const second = await submitSlot(o);
    expect(second.request.headers.get('X-Client-Operation-Id'), 'a new signing after a success').not.toBe(id1);
  });
});

// ================================================================================================ Z2: the legacy Sign button waits for the slots answer

describe('pack record detail: legacy Sign button (R3-FIX2 Z2)', () => {
  it('Z2_PACK_GivenSlotsNotAnsweredYet_WhenOpened_ThenNoLegacySignButtonUntilTheSlotsAnswer', async () => {
    const o = await open(URL1, SIGNER, without(BASE, SLOTS_URL));
    expect(text(o.el)).toContain('SA-0001'); // the record itself is shown
    expect(button(o.el, /^Sign$/), 'no legacy Sign while the slots call has not answered').toBeUndefined();
    (await request(o.http, SLOTS_URL, 'GET', o.h)).flush(SLOTS_PR1);
    await settle(o.h);
    expect(button(o.el, /^Sign$/), 'a slotted type never offers the legacy Sign').toBeUndefined();
    expect(button(o.el, /^Sign slot 2$/)).toBeTruthy();
  });

  it('Z2_PACK_GivenSlotsReadFails_WhenOpened_ThenNoLegacySignButton', async () => {
    const o = await open(URL1, SIGNER, without(BASE, SLOTS_URL));
    (await request(o.http, SLOTS_URL, 'GET', o.h)).flush(problem(500, 'server', 'Something went wrong on our side.'), { status: 500, statusText: 'Server Error' });
    await settle(o.h);
    expect(button(o.el, /^Sign$/), 'without a slots answer the legacy Sign is not offered').toBeUndefined();
  });

  it('Z2_PACK_GivenTypeWithoutSlots_WhenTheSlotsAnswerEmpty_ThenTheLegacySignButtonIsOffered', async () => {
    const url = '/records/pack/test_pack_plain_note/pr9';
    const table = {
      ...BASE, '/api/v1/pack-records/pr9': RECORD({ id: 'pr9', recordTypeCode: PLAIN.code, recordTypeName: PLAIN.name, title: 'PN-0009', fields: { note: 'Gate latch loose' } }),
      '/api/v1/pack-records/pr9/signatures': { items: [] }, '/api/v1/pack-records/pr9/signatures/pending': { items: [] },
    };
    const o = await open(url, SIGNER, table);
    expect(button(o.el, /^Sign$/), 'not before the slots answer').toBeUndefined();
    (await request(o.http, '/api/v1/pack-records/pr9/signature-slots', 'GET', o.h)).flush({ items: [] });
    await settle(o.h);
    expect(button(o.el, /^Sign$/), 'a type without slots offers the legacy Sign').toBeTruthy();
  });
});

// ================================================================================================ Z3: a failed slot signing maps field errors; a 409 reloads

describe('pack record detail: failed slot signing (R3-FIX2 Z3)', () => {
  const fieldBox = (root: ParentNode, label: RegExp) => field(root, label)?.closest('.ww-field') as HTMLElement | null;

  it('Z3_PACK_GivenSlotSigningRefused422WithFieldErrors_WhenShown_ThenPasswordAndCodeErrorsUnderTheirFields', async () => {
    const o = await openSlot(2);
    const req = await submitSlot(o);
    req.flush(problem(422, 'validation', 'Check the highlighted fields.', { password: ['Re-enter your password (QA).'], secondFactorCode: ['Enter the 6-digit code from your app (QA).'] }),
      { status: 422, statusText: 'Refused' });
    await settle(o.h);
    const f = form(o.el, 'pack-sign');
    expect(text(fieldBox(f, /^Password/))).toContain('Re-enter your password (QA).');
    expect(field(f, /^Password/)!.getAttribute('aria-invalid')).toBe('true');
    expect(text(fieldBox(f, /^Authenticator code/))).toContain('Enter the 6-digit code from your app (QA).');
    expect(field(f, /^Authenticator code/)!.getAttribute('aria-invalid')).toBe('true');
  });

  it('Z3_PACK_GivenOverrideSlotRefused422WithOverrideError_WhenShown_ThenTheErrorUnderTheOverrideReason', async () => {
    const table = { ...BASE, [SLOTS_URL]: { items: [...SLOTS_PR1.items, SLOT(4, 'Inspector', 'blocked', { allowOverride: true, reason: 'You are authorized on this procedure and cannot sign this inspection.' })] } };
    const o = await openSlot(4, table);
    fill(form(o.el, 'pack-sign'), /^Override reason/, 'Only qualified inspector on shift');
    const req = await submitSlot(o);
    req.flush(problem(422, 'validation', 'Check the highlighted fields.', { overrideReason: ['Say why the separation of duties is overridden (QA).'] }), { status: 422, statusText: 'Refused' });
    await settle(o.h);
    expect(text(fieldBox(form(o.el, 'pack-sign'), /^Override reason/))).toContain('Say why the separation of duties is overridden (QA).');
  });

  it('Z3_PACK_GivenSlotSigningRefused409_WhenShown_ThenTheRecordIsReadAgain', async () => {
    const o = await openSlot(2);
    const req = await submitSlot(o);
    req.flush(problem(409, 'record_version_changed', 'The record changed since you opened it. Review it and sign again.'), { status: 409, statusText: 'Conflict' });
    await settle(o.h);
    const reload = await request(o.http, '/api/v1/pack-records/pr1', 'GET', o.h);
    expect(reload, 'a 409 reloads the record (a new record version)').toBeTruthy();
    reload.flush(RECORD({ recordVersion: 5 }));
    await settle(o.h);
    expect(text(o.el)).toContain('The record changed since you opened it. Review it and sign again.');
  });
});

// ================================================================================================ Z4: signing reads tied to the record shown

describe('pack record detail: stale signing reads (R3-FIX2 Z4)', () => {
  it('Z4_PACK_GivenRouteMovesToAnotherRecord_WhenTheFirstRecordsSlotsAnswerLate_ThenTheyAreIgnored', async () => {
    const o = await open(URL1, SIGNER, without(BASE, SLOTS_URL));
    const stale = await request(o.http, SLOTS_URL, 'GET', o.h); // pr1's slots: still unanswered
    const t2 = {
      ...without(BASE, SLOTS_URL), '/api/v1/pack-records/pr2': RECORD({ id: 'pr2', title: 'SA-0002', fields: { root_cause: 'cracked housing' } }),
      '/api/v1/pack-records/pr2/signatures': { items: [] }, '/api/v1/pack-records/pr2/signatures/pending': { items: [] },
      '/api/v1/pack-records/pr2/signature-slots': { items: [SLOT(1, 'Witness')] },
    };
    const nav = o.router.navigateByUrl('/records/pack/test_pack_slotted_action/pr2');
    await pump(o.http, t2);
    await nav;
    await settle(o.h);
    await pump(o.http, t2, 4);
    await settle(o.h);
    expect(text(o.el)).toContain('SA-0002');
    expect(text(o.el)).toContain('Witness');
    stale.flush(SLOTS_PR1); // pr1's answer arrives after pr2's
    await settle(o.h);
    expect(text(o.el)).toContain('Witness');
    expect(text(o.el), 'the late slots of the record left behind are not shown').not.toContain('Approver');
  });
});
