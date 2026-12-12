import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Router, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';

/**
 * Run 9 R4-FIX2 frontend (QA, red first): ruling K650 option (b), certification dialog half (RS signatures). The server answers a client
 * operation id already used for a different request with 422 and the problem shape of ClientOperationMiddleware.ReplayAsync (a
 * ValidationException on "operationId": type urn:wrenchwell:problem:validation, title "Validation failed", no code; detail and
 * errors.operationId "This client operation id was already used for a different request. Send a new id for a new operation."). It happens
 * when a retry after an answer that was not definitive (the kept id, R3-FIX2 Z1) carries a changed body: the first attempt may have been
 * recorded. QA readings (the Developer's markup must match or Gate 4 names the difference):
 * - on that 422 scr-cert-list reads the certifications again (GET /api/v1/certifications, or /api/v1/certifications/for-subject for the
 *   subject), shows the reloaded rows, and shows a sentence telling the person to check the list (it matches /\bcheck\b.*\blist\b/i);
 * - any other 422 (signature_factor_required) neither reloads nor shows that sentence (guard).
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

/** The app route that loads code (loadChildren or loadComponent) whose full path pattern covers `url` (as in signing-r3fix2.spec.ts). */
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

const problem = (status: number, code: string, detail: string) => ({ type: `urn:wrenchwell:problem:${code}`, title: 'Refused', status, code, detail });

/** The server's 422 for a client operation id reused with a different request (ClientOperationMiddleware.ReplayAsync). */
const REUSED_TEXT = 'This client operation id was already used for a different request. Send a new id for a new operation.';
const REUSED = {
  type: 'urn:wrenchwell:problem:validation', title: 'Validation failed', status: 422, detail: REUSED_TEXT, traceId: 'qa-trace-0001',
  errors: { operationId: [REUSED_TEXT] },
};
const CHECK_LIST = /\bcheck\b.*\blist\b/i;

// ------------------------------------------------------------------------------------------------ fixtures (synthetic)

const SIG = { id: 'rs9', signerName: 'Eli Marsh', meaningLabel: 'Certified', meaning: 'certified', signedAt: '2026-11-16T20:10:00Z', recordVersion: 1, hashAlg: 'sha256-jcs',
  hashPrefix: '7c1e44b09a3d', level: 'part11' };
const CERT = { id: 'c1', certificationTypeCode: 'repair_certification', certificationTypeLabel: 'Repair certification', subjectType: 'asset', subjectId: 'a14',
  subjectLabel: 'Truck 14', outcome: 'repair_unnecessary', certifierName: 'Eli Marsh', certifiedAt: '2026-11-16T20:10:00Z',
  reason: 'Reported noise was a loose mud flap, reattached', effective: true, supersedesCertificationId: null, signature: SIG };
/** The certification the first attempt recorded (its answer was lost): certified by the signed-in person. */
const MINE = { ...CERT, id: 'c2', certifierName: 'Priya Okafor', certifiedAt: '2026-11-17T14:05:00Z', effective: true, supersedesCertificationId: 'c1',
  signature: { ...SIG, id: 'rs10', signerName: 'Priya Okafor', signedAt: '2026-11-17T14:05:00Z' } };
const CERTS = { '/api/v1/certifications': { items: [CERT] }, '/api/v1/assets': { items: [{ id: 'a14', name: 'Truck 14', tag: 'TRK-14' }], total: 1 } };
const CERTIFIER = ['pack_records.view', 'pack_records.sign'];
const LIST_READS = ['/api/v1/certifications', '/api/v1/certifications/for-subject'];
type Opened = { el: HTMLElement; h: { detectChanges(): void }; http: HttpTestingController };

async function openCertDialog(o: Opened) {
  button(o.el, /^New certification$/)!.click();
  await settle(o.h);
  await pump(o.http, CERTS, 6);
  await settle(o.h);
}

/** Fills the certification dialog and submits it; the POST request. */
async function submitCert(o: Opened, reason = 'Reported noise was a loose mud flap, reattached'): Promise<TestRequest> {
  const f = form(o.el, 'certification');
  choose(f, /^Certification type/, /repair_certification|Repair certification/);
  choose(f, /^Subject type/, /asset/i);
  choose(f, /^Subject/, /a14|Truck 14/);
  choose(f, /^Outcome/, /repair_unnecessary|Repair unnecessary/);
  fill(f, /^Reason/, reason);
  fill(f, /^Password/, 'not-a-real-password');
  if (field(f, /^Authenticator code/)) fill(f, /^Authenticator code/, '123456');
  await settle(o.h);
  button(f, /^(Sign and record|Certify|Sign)$/)!.click();
  await settle(o.h);
  return request(o.http, '/api/v1/certifications', 'POST', o.h);
}

/** The pending read of the certifications (the list, or the subject's), waited for a few rounds; undefined when none comes. */
async function listRead(o: Opened): Promise<TestRequest | undefined> {
  for (let i = 0; i < 40; i++) {
    const found = o.http.match((r) => r.method === 'GET' && LIST_READS.includes(path(r)));
    if (found.length) return found[found.length - 1];
    await tick();
    o.h.detectChanges();
  }
  return undefined;
}

const pageText = (o: { el: HTMLElement }) => `${text(o.el)} ${text(document.body)}`;

// ================================================================================================ K650 (b): the certification dialog on a reused operation id

describe('scr-cert-list: operation id already used for a different request (R4-FIX2 K650 option b, RS signatures)', () => {
  it('K650_CERT_GivenRetryAfter504WithChangedReason_WhenAnswered422OperationIdReused_ThenTheCertificationsAreReadAgainAndTheListSentenceShown', async () => {
    const o = await open('/records/certifications', CERTIFIER, CERTS);
    await openCertDialog(o);
    const first = await submitCert(o);
    first.flush(problem(504, 'timeout', 'The server did not answer in time.'), { status: 504, statusText: 'Gateway Timeout' });
    await settle(o.h);
    const second = await submitCert(o, 'Reported noise was a loose mud flap, reattached and torqued');
    expect(second.request.headers.get('X-Client-Operation-Id'), 'set-up control: the retry keeps the id (R3-FIX2 Z1)').toBe(first.request.headers.get('X-Client-Operation-Id'));
    second.flush(REUSED, { status: 422, statusText: 'Unprocessable Entity' });
    await settle(o.h);
    const reload = await listRead(o);
    expect(reload, 'the reused-id 422 reads the certifications again').toBeTruthy();
    reload!.flush({ items: [MINE, CERT] });
    await settle(o.h);
    expect(pageText(o), 'the reloaded list shows the certification the first attempt recorded').toContain('Priya Okafor');
    expect(pageText(o), 'a sentence tells the person to check the list').toMatch(CHECK_LIST);
  });

  it('K650_CERT_GivenFirstAttempt_WhenAnswered422OperationIdReused_ThenReadAgainAndTheListSentenceShown', async () => {
    const o = await open('/records/certifications', CERTIFIER, CERTS);
    await openCertDialog(o);
    const first = await submitCert(o);
    first.flush(REUSED, { status: 422, statusText: 'Unprocessable Entity' });
    await settle(o.h);
    const reload = await listRead(o);
    expect(reload, 'the reused-id 422 reads the certifications again').toBeTruthy();
    reload!.flush({ items: [CERT] });
    await settle(o.h);
    expect(pageText(o)).toMatch(CHECK_LIST);
  });

  it('K650_CERT_Guard_GivenOrdinary422_WhenAnswered_ThenNoReloadAndNoListSentence', async () => {
    const o = await open('/records/certifications', CERTIFIER, CERTS);
    await openCertDialog(o);
    const first = await submitCert(o);
    first.flush(problem(422, 'signature_factor_required', 'A Part 11 style signature needs your password and an authenticator code.'), { status: 422, statusText: 'Refused' });
    await settle(o.h);
    expect(o.http.match((r) => r.method === 'GET' && LIST_READS.includes(path(r))).length, 'an ordinary refusal does not reload the list').toBe(0);
    expect(pageText(o)).toContain('A Part 11 style signature needs your password and an authenticator code.');
    expect(pageText(o)).not.toMatch(CHECK_LIST);
  });
});
