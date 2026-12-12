import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Router, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';

/**
 * Run 9 R4-FIX2 frontend (QA, red first): ruling K650 option (b), slot sign dialog half (RS signatures). The slot signing
 * (POST /api/v1/pack-records/{id}/signatures) carries X-Client-Operation-Id and keeps it after an answer that is not definitive (R3-FIX2 Z1),
 * so a retry with a changed body (another password, code or override reason) can meet the server's 422 for an operation id already used for a
 * different request (ClientOperationMiddleware.ReplayAsync: type urn:wrenchwell:problem:validation, title "Validation failed", no code; detail
 * and errors.operationId "This client operation id was already used for a different request. Send a new id for a new operation."). QA
 * readings (the Developer's markup must match or Gate 4 names the difference):
 * - on that 422 the record is read again (GET /api/v1/pack-records/{id}; its slots follow), the reloaded slot state is shown, and a sentence
 *   tells the person to check the record (it matches /\bcheck\b[^.]*\b(record|signatures?|slots?|list)\b/i);
 * - any other 422 (signature_factor_required) neither reads the record again nor shows that sentence (guard).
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

/** The app route that loads code (loadChildren or loadComponent) whose full path pattern covers `url` (as in pack-r3fix2.spec.ts). */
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
const RECORD = (o: Record<string, unknown> = {}) => ({
  id: 'pr1', recordTypeCode: TYPE.code, recordTypeName: TYPE.name, siteId: 's1', siteName: 'Houma Plant', assetId: null, title: 'SA-0001', status: 'open',
  fields: { root_cause: 'worn seal' }, recordVersion: 4, rowVersion: 5, closedAt: null, closedByName: null, sealedRegulated: false, addenda: [], signatures: [],
  updatedAt: '2026-11-16T15:00:00Z', ...o,
});
const SLOT = (slotNo: number, label: string, state = 'open', o: Record<string, unknown> = {}) => ({
  slotNo, label, meaning: 'reviewed', meaningLabel: 'Reviewed', signerMode: 'single', state, reasonCode: null, reason: null, allowOverride: false, signatures: [], ...o,
});
const SLOTS_PR1 = { items: [SLOT(1, 'Author', 'signed'), SLOT(2, 'Reviewer'), SLOT(3, 'Approver', 'blocked')] };
/** The slots after the first attempt was recorded (its answer was lost): slot 2 signed by the signed-in person. */
const SLOTS_SIGNED = {
  items: [SLOT(1, 'Author', 'signed'), SLOT(2, 'Reviewer', 'signed', { signatures: [{ signerName: 'Priya Okafor', signedAt: '2026-11-16T15:40:00Z' }] }), SLOT(3, 'Approver', 'blocked')],
};
const POLICY = { level: 'part11', requires: ['credential', 'second_factor'], stepUpMode: 'strict', firstInSession: true, componentsRequired: 2, meanings: [], subjectMeaning: null };
const RECORD_URL = '/api/v1/pack-records/pr1';
const SLOTS_URL = '/api/v1/pack-records/pr1/signature-slots';
const SIG_URL = '/api/v1/pack-records/pr1/signatures';
const BASE: Record<string, unknown> = {
  '/api/v1/pack-records/types': [TYPE], '/api/v1/sites': [{ id: 's1', name: 'Houma Plant' }],
  [RECORD_URL]: RECORD(), [SIG_URL]: { items: [] }, [SLOTS_URL]: SLOTS_PR1,
  '/api/v1/pack-records/pr1/signatures/pending': { items: [] }, '/api/v1/pack-records/pr1/signature-policy': POLICY,
};
const SIGNER = ['pack_records.view', 'pack_records.sign'];
const URL1 = '/records/pack/test_pack_slotted_action/pr1';
type Opened = { el: HTMLElement; h: { detectChanges(): void }; http: HttpTestingController };

async function openSlot(n: number): Promise<Opened> {
  const o = await open(URL1, SIGNER, BASE);
  const b = button(o.el, new RegExp(`^Sign slot ${n}$`));
  expect(b, `a "Sign slot ${n}" action`).toBeTruthy();
  b!.click();
  await settle(o.h);
  await pump(o.http, BASE, 6);
  await settle(o.h);
  return o;
}

/** Fills the slot dialog's factors and submits it; the POST request. */
async function submitSlot(o: Opened, password = 'not-a-real-password'): Promise<TestRequest> {
  const f = form(o.el, 'pack-sign');
  fill(f, /^Password/, password);
  if (field(f, /^Authenticator code/)) fill(f, /^Authenticator code/, '123456');
  await settle(o.h);
  button(f, /^Sign$/)!.click();
  await settle(o.h);
  return request(o.http, SIG_URL, 'POST', o.h);
}

const problem = (status: number, code: string, detail: string) => ({ type: `urn:wrenchwell:problem:${code}`, title: 'Refused', status, code, detail });

/** The server's 422 for a client operation id reused with a different request (ClientOperationMiddleware.ReplayAsync). */
const REUSED_TEXT = 'This client operation id was already used for a different request. Send a new id for a new operation.';
const REUSED = {
  type: 'urn:wrenchwell:problem:validation', title: 'Validation failed', status: 422, detail: REUSED_TEXT, traceId: 'qa-trace-0002',
  errors: { operationId: [REUSED_TEXT] },
};
const CHECK_RECORD = /\bcheck\b[^.]*\b(record|signatures?|slots?|list)\b/i;

/** The pending GET of the record, waited for a few rounds; undefined when none comes. */
async function recordRead(o: Opened): Promise<TestRequest | undefined> {
  for (let i = 0; i < 40; i++) {
    const found = o.http.match((r) => r.method === 'GET' && path(r) === RECORD_URL);
    if (found.length) return found[found.length - 1];
    await tick();
    o.h.detectChanges();
  }
  return undefined;
}

const pageText = (o: { el: HTMLElement }) => `${text(o.el)} ${text(document.body)}`;

// ================================================================================================ K650 (b): the slot sign dialog on a reused operation id

describe('pack record detail: slot signing operation id already used for a different request (R4-FIX2 K650 option b, RS signatures)', () => {
  it('K650_PACK_GivenRetryAfter504WithChangedPassword_WhenAnswered422OperationIdReused_ThenTheRecordIsReadAgainAndTheCheckSentenceShown', async () => {
    const o = await openSlot(2);
    const first = await submitSlot(o);
    first.flush(problem(504, 'timeout', 'The server did not answer in time.'), { status: 504, statusText: 'Gateway Timeout' });
    await settle(o.h);
    const second = await submitSlot(o, 'another-not-real-password');
    expect(second.request.headers.get('X-Client-Operation-Id'), 'set-up control: the retry keeps the id (R3-FIX2 Z1)').toBe(first.request.headers.get('X-Client-Operation-Id'));
    second.flush(REUSED, { status: 422, statusText: 'Unprocessable Entity' });
    await settle(o.h);
    const reload = await recordRead(o);
    expect(reload, 'the reused-id 422 reads the record again').toBeTruthy();
    reload!.flush(RECORD({ recordVersion: 4, rowVersion: 6 }));
    await settle(o.h);
    await pump(o.http, { ...BASE, [SLOTS_URL]: SLOTS_SIGNED }, 6);
    await settle(o.h);
    expect(button(o.el, /^Sign slot 2$/), 'the reloaded slots show slot 2 signed (no sign action)').toBeUndefined();
    expect(pageText(o), 'a sentence tells the person to check the record').toMatch(CHECK_RECORD);
  });

  it('K650_PACK_GivenFirstAttempt_WhenAnswered422OperationIdReused_ThenReadAgainAndTheCheckSentenceShown', async () => {
    const o = await openSlot(2);
    const first = await submitSlot(o);
    first.flush(REUSED, { status: 422, statusText: 'Unprocessable Entity' });
    await settle(o.h);
    const reload = await recordRead(o);
    expect(reload, 'the reused-id 422 reads the record again').toBeTruthy();
    reload!.flush(RECORD());
    await settle(o.h);
    await pump(o.http, BASE, 6);
    await settle(o.h);
    expect(pageText(o)).toMatch(CHECK_RECORD);
  });

  it('K650_PACK_Guard_GivenOrdinary422_WhenAnswered_ThenNoRecordReadAndNoCheckSentence', async () => {
    const o = await openSlot(2);
    const first = await submitSlot(o);
    first.flush(problem(422, 'signature_factor_required', 'A Part 11 style signature needs your password and an authenticator code.'), { status: 422, statusText: 'Refused' });
    await settle(o.h);
    expect(o.http.match((r) => r.method === 'GET' && path(r) === RECORD_URL).length, 'an ordinary refusal does not read the record again').toBe(0);
    expect(pageText(o)).toContain('A Part 11 style signature needs your password and an authenticator code.');
    expect(pageText(o)).not.toMatch(CHECK_RECORD);
  });
});
