import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Router, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';

/**
 * Run 9 R3-FIX2 frontend (QA, red first): the extra R3 frontend items Z1 (certification dialog half) and Z4 (scr-sig-verify half) of
 * r3fix2_r4fix_items.md, reached through the app routes by URL. QA readings (the Developer's markup must match or Gate 4 names the difference):
 * - Z1 (RS signatures): the "New certification" dialog (form data-ww-form="certification") POSTs /api/v1/certifications with an
 *   X-Client-Operation-Id. After an answer that is not definitive (no answer at all, status 0; 504; 5xx) the retry from the same dialog sends
 *   the SAME id; after a definitive 4xx, or a new opening of the dialog after a success, a NEW id.
 * - Z4: scr-sig-verify ('/audit/signatures/:kind/:id') ties the as-signed read to the signature it was asked for: when the route moves to another
 *   signature the previous content is cleared at once (never shown for the new id) and a late answer for the previous id is ignored; an unknown
 *   kind shows "This kind of signature cannot be shown here." with nothing of the previous signature and no read.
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



const problem = (status: number, code: string, detail: string) => ({ type: `urn:wrenchwell:problem:${code}`, title: 'Refused', status, code, detail });

/** The ways a signing can end without a definitive answer: no answer at all (status 0), a gateway timeout, a server error. */
const UNSURE: [string, (r: TestRequest) => void][] = [
  ['network error (status 0)', (r) => r.error(new ProgressEvent('error'))],
  ['gateway timeout (504)', (r) => r.flush(problem(504, 'timeout', 'The server did not answer in time.'), { status: 504, statusText: 'Gateway Timeout' })],
  ['server error (500)', (r) => r.flush(problem(500, 'server', 'Something went wrong on our side.'), { status: 500, statusText: 'Server Error' })],
];

// ------------------------------------------------------------------------------------------------ fixtures (synthetic)

const SIG = { id: 'rs9', signerName: 'Eli Marsh', meaningLabel: 'Certified', meaning: 'certified', signedAt: '2026-11-16T20:10:00Z', recordVersion: 1, hashAlg: 'sha256-jcs',
  hashPrefix: '7c1e44b09a3d', level: 'part11' };
const CERT = { id: 'c1', certificationTypeCode: 'repair_certification', certificationTypeLabel: 'Repair certification', subjectType: 'asset', subjectId: 'a14',
  subjectLabel: 'Truck 14', outcome: 'repair_unnecessary', certifierName: 'Eli Marsh', certifiedAt: '2026-11-16T20:10:00Z',
  reason: 'Reported noise was a loose mud flap, reattached', effective: true, supersedesCertificationId: null, signature: SIG };
const CERTS = { '/api/v1/certifications': { items: [CERT] }, '/api/v1/assets': { items: [{ id: 'a14', name: 'Truck 14', tag: 'TRK-14' }], total: 1 } };
const CERTIFIER = ['pack_records.view', 'pack_records.sign'];

async function openCertDialog(o: { el: HTMLElement; h: { detectChanges(): void }; http: HttpTestingController }) {
  button(o.el, /^New certification$/)!.click();
  await settle(o.h);
  await pump(o.http, CERTS, 6);
  await settle(o.h);
}

/** Fills the certification dialog and submits it; the POST request. */
async function submitCert(o: { el: HTMLElement; h: { detectChanges(): void }; http: HttpTestingController }): Promise<TestRequest> {
  const f = form(o.el, 'certification');
  choose(f, /^Certification type/, /repair_certification|Repair certification/);
  choose(f, /^Subject type/, /asset/i);
  choose(f, /^Subject/, /a14|Truck 14/);
  choose(f, /^Outcome/, /repair_unnecessary|Repair unnecessary/);
  fill(f, /^Reason/, 'Reported noise was a loose mud flap, reattached');
  fill(f, /^Password/, 'not-a-real-password');
  if (field(f, /^Authenticator code/)) fill(f, /^Authenticator code/, '123456');
  await settle(o.h);
  button(f, /^(Sign and record|Certify|Sign)$/)!.click();
  await settle(o.h);
  return request(o.http, '/api/v1/certifications', 'POST', o.h);
}

// ================================================================================================ Z1: the certification dialog's operation id

describe('scr-cert-list: certification operation id (R3-FIX2 Z1, RS signatures)', () => {
  for (const [what, answer] of UNSURE) {
    it(`Z1_CERT_GivenCertification_WhenFirstAttemptEndsWith_${what.replace(/\W+/g, '_')}_ThenTheRetryKeepsTheOperationId`, async () => {
      const o = await open('/records/certifications', CERTIFIER, CERTS);
      await openCertDialog(o);
      const first = await submitCert(o);
      const id1 = first.request.headers.get('X-Client-Operation-Id');
      expect(id1, 'the first attempt carries an operation id').toBeTruthy();
      answer(first);
      await settle(o.h);
      const second = await submitCert(o);
      expect(second.request.headers.get('X-Client-Operation-Id'), `the retry after a ${what} is the same operation`).toBe(id1);
    });
  }

  it('Z1_CERT_GivenCertification_WhenRefusedDefinitively422_ThenTheRetryGetsANewOperationId', async () => {
    const o = await open('/records/certifications', CERTIFIER, CERTS);
    await openCertDialog(o);
    const first = await submitCert(o);
    const id1 = first.request.headers.get('X-Client-Operation-Id');
    first.flush(problem(422, 'signature_factor_required', 'A Part 11 style signature needs your password and an authenticator code.'), { status: 422, statusText: 'Refused' });
    await settle(o.h);
    const second = await submitCert(o);
    expect(second.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
    expect(second.request.headers.get('X-Client-Operation-Id'), 'a definitive refusal ends the operation').not.toBe(id1);
  });

  it('Z1_CERT_GivenCertificationRecorded_WhenTheDialogIsOpenedAgain_ThenANewOperationId', async () => {
    const o = await open('/records/certifications', CERTIFIER, CERTS);
    await openCertDialog(o);
    const first = await submitCert(o);
    const id1 = first.request.headers.get('X-Client-Operation-Id');
    first.flush({ ...CERT, id: 'c2' }, { status: 201, statusText: 'Created' });
    await settle(o.h);
    await pump(o.http, CERTS, 6);
    await settle(o.h);
    await openCertDialog(o);
    const second = await submitCert(o);
    expect(second.request.headers.get('X-Client-Operation-Id'), 'a new certification after a success').not.toBe(id1);
  });
});

// ================================================================================================ Z4: scr-sig-verify tied to the signature shown

const AS_SIGNED = (id: string, rootCause: string) => ({
  signatureId: id, recordVersion: 4, hashAlg: 'sha256-jcs', notice: null,
  signedContent: { schema: 1, recordTypeCode: 'test_pack_slotted_action', recordVersion: 4, status: 'open', fields: { root_cause: rootCause }, slotNo: 1, meaningCode: 'authored',
    meaningLabel: 'Authored', signerName: 'Dana Whitfield', signedAt: '2026-11-16T15:30:00Z' },
});
const RS1 = '/api/v1/record-signatures/rs1/as-signed';
const RS2 = '/api/v1/record-signatures/rs2/as-signed';

async function asSignedTab(o: { el: HTMLElement; h: { detectChanges(): void } }) {
  button(o.el, /^As signed$/)!.click();
  await settle(o.h);
}

describe('scr-sig-verify: stale as-signed reads (R3-FIX2 Z4)', () => {
  it('Z4_SIGVERIFY_GivenRouteMovesToAnotherSignature_WhenItsContentIsPending_ThenThePreviousContentIsNotShown', async () => {
    const o = await open('/audit/signatures/record/rs1', ['audit.view'], { [RS1]: AS_SIGNED('rs1', 'worn seal') });
    await asSignedTab(o);
    expect(text(o.el)).toContain('worn seal'); // control: rs1's content is shown
    const nav = o.router.navigateByUrl('/audit/signatures/record/rs2');
    await nav;
    await settle(o.h);
    await asSignedTab(o);
    expect(text(o.el), "rs1's content is never shown for rs2").not.toContain('worn seal');
  });

  it('Z4_SIGVERIFY_GivenRouteMovesToAnotherSignature_WhenThePreviousAnswerArrivesLate_ThenItIsIgnored', async () => {
    const o = await open('/audit/signatures/record/rs1', ['audit.view'], {});
    const stale = await request(o.http, RS1, 'GET', o.h); // rs1's content: still unanswered
    const nav = o.router.navigateByUrl('/audit/signatures/record/rs2');
    await pump(o.http, { [RS2]: AS_SIGNED('rs2', 'seized pump bearing') });
    await nav;
    await settle(o.h);
    stale.flush(AS_SIGNED('rs1', 'worn seal')); // rs1's answer arrives after rs2's
    await settle(o.h);
    await asSignedTab(o);
    expect(text(o.el)).toContain('seized pump bearing');
    expect(text(o.el), 'the late answer of the signature left behind is ignored').not.toContain('worn seal');
  });

  it('Z4_SIGVERIFY_GivenRouteMovesToAnUnknownKind_WhenShown_ThenTheKindMessageAndNothingOfThePreviousSignature', async () => {
    const o = await open('/audit/signatures/record/rs1', ['audit.view'], { [RS1]: AS_SIGNED('rs1', 'worn seal') });
    await asSignedTab(o);
    expect(text(o.el)).toContain('worn seal'); // control
    await o.router.navigateByUrl('/audit/signatures/bogus/x1');
    await settle(o.h);
    expect(text(o.el)).toContain('This kind of signature cannot be shown here.');
    expect(text(o.el)).not.toContain('worn seal');
    o.http.expectNone((r) => path(r).includes('/x1/'));
  });
});
