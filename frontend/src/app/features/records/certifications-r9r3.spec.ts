import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Router, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';

/**
 * Run 9 R3 frontend (QA, red first): certifications (PEN-28; D12; K525: pack_records area). Reached through the app routes by URL at run time.
 * - scr-cert-list '/records/certifications' needs('pack_records.view'): GET /api/v1/certifications (array or { items }) rows { id,
 *   certificationTypeCode, certificationTypeLabel, subjectType, subjectId, subjectLabel, outcome ('certified'|'repair_unnecessary'|
 *   'not_certified'), certifierName, certifiedAt, reason, effective }; outcome labels "Certified", "Repair unnecessary", "Not certified";
 *   each row links to its detail. "New certification" (pack_records.sign) opens the signing dialog form data-ww-form="certification"
 *   (Certification type, Subject type, Subject, Outcome, Reason, Password, Authenticator code when the level asks for it) and POSTs
 *   /api/v1/certifications { certificationTypeCode, subjectType, subjectId, outcome, reason, password, secondFactorCode } with an
 *   X-Client-Operation-Id; the subject picker for assets reads GET /api/v1/assets (items { id, name, tag }).
 * - scr-cert-detail '/records/certifications/:id' needs('pack_records.view'): GET /api/v1/certifications/{id} -> the row plus signature { id,
 *   signerName, meaningLabel, signedAt, recordVersion, hashAlg, hashPrefix, level } and supersedesCertificationId; the signature block shows
 *   printed name, meaning, record version, "sha256-jcs" and the 12-hex hash prefix; an "Effective" flag on the effective certification,
 *   "Superseded" otherwise. No Edit or Delete (append-only; a correction is a new certification).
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

/** The table row whose text holds every one of `parts` (never the first row by position). */
const rowWith = (root: ParentNode, ...parts: string[]) => [...root.querySelectorAll('tbody tr, [role="row"], li')].find((r) => parts.every((p) => text(r).includes(p))) as HTMLElement | undefined;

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

async function fail(http: HttpTestingController, url: string, method: string, h: { detectChanges(): void }, status: number, code: string, detail: string) {
  (await request(http, url, method, h)).flush({ type: `urn:wrenchwell:problem:${code}`, status, code, detail }, { status, statusText: 'Refused' });
  await settle(h);
}


// ------------------------------------------------------------------------------------------------ fixtures (synthetic; PEN-28)

const SIG = { id: 'rs9', signerName: 'Eli Marsh', meaningLabel: 'Certified', meaning: 'certified', signedAt: '2026-11-16T20:10:00Z', recordVersion: 1, hashAlg: 'sha256-jcs',
  hashPrefix: '7c1e44b09a3d', level: 'part11' };
const CERT = { id: 'c1', certificationTypeCode: 'repair_certification', certificationTypeLabel: 'Repair certification', subjectType: 'asset', subjectId: 'a14',
  subjectLabel: 'Truck 14', outcome: 'repair_unnecessary', certifierName: 'Eli Marsh', certifiedAt: '2026-11-16T20:10:00Z',
  reason: 'Reported noise was a loose mud flap, reattached', effective: true, supersedesCertificationId: null, signature: SIG };
const OLD = { ...CERT, id: 'c0', outcome: 'not_certified', reason: 'Brake line weeping at the rear axle', effective: false, certifiedAt: '2026-11-10T20:10:00Z',
  signature: { ...SIG, id: 'rs8', hashPrefix: '0b2d9e61f4a7' } };
const TABLE = { '/api/v1/certifications': { items: [OLD, CERT] }, '/api/v1/certifications/c1': CERT, '/api/v1/certifications/c0': OLD,
  '/api/v1/assets': { items: [{ id: 'a14', name: 'Truck 14', tag: 'TRK-14' }], total: 1 } };

describe('scr-cert-list (PEN-28-AC1; /records/certifications)', () => {
  it('CERT_LIST_PEN28_AC1_GivenCertifications_WhenOpened_ThenTypeSubjectOutcomeAndCertifier', async () => {
    const { el } = await open('/records/certifications', ['pack_records.view'], TABLE);
    const row = rowWith(el, 'Truck 14', 'Repair unnecessary');
    expect(row, 'the Truck 14 repair-unnecessary row').toBeTruthy();
    expect(text(row)).toContain('Repair certification');
    expect(text(row)).toContain('Eli Marsh');
    expect(text(rowWith(el, 'Truck 14', 'Not certified'))).toContain('Repair certification');
    expect([...row!.querySelectorAll('a')].some((a) => /\/records\/certifications\/c1$/.test(a.getAttribute('href') ?? '')), 'a link to the detail').toBe(true);
  });

  it('CERT_LIST_PEN28_AC1_GivenSigner_WhenCertifying_ThenTheDialogAsksTheFactorsAndPostsWithOperationId', async () => {
    const { el, h, http } = await open('/records/certifications', ['pack_records.view', 'pack_records.sign'], TABLE);
    button(el, /^New certification$/)!.click();
    await settle(h);
    await pump(http, TABLE, 6);
    await settle(h);
    const f = form(el, 'certification');
    choose(f, /^Certification type/, /repair_certification|Repair certification/);
    choose(f, /^Subject type/, /asset/i);
    choose(f, /^Subject/, /a14|Truck 14/);
    choose(f, /^Outcome/, /repair_unnecessary|Repair unnecessary/);
    fill(f, /^Reason/, 'Reported noise was a loose mud flap, reattached');
    fill(f, /^Password/, 'not-a-real-password');
    expect(field(f, /^Authenticator code/), 'the authenticator code is asked (Part 11 style level)').not.toBeNull();
    fill(f, /^Authenticator code/, '123456');
    await settle(h);
    button(f, /^(Sign and record|Certify|Sign)$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/certifications', 'POST', h);
    const body = req.request.body as Record<string, string>;
    expect(body['certificationTypeCode']).toBe('repair_certification');
    expect(body['subjectType']).toBe('asset');
    expect(body['subjectId']).toBe('a14');
    expect(body['outcome']).toBe('repair_unnecessary');
    expect(body['reason']).toBe('Reported noise was a loose mud flap, reattached');
    expect(req.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
  });

  it('CERT_LIST_PEN28_AC5_GivenPasswordOnlyRefused_WhenSigned_ThenTheServerSentenceShown', async () => {
    const { el, h, http } = await open('/records/certifications', ['pack_records.view', 'pack_records.sign'], TABLE);
    button(el, /^New certification$/)!.click();
    await settle(h);
    const f = form(el, 'certification');
    choose(f, /^Certification type/, /repair_certification|Repair certification/);
    choose(f, /^Outcome/, /^certified$|^Certified$/);
    fill(f, /^Password/, 'not-a-real-password');
    await settle(h);
    button(f, /^(Sign and record|Certify|Sign)$/)!.click();
    await settle(h);
    await fail(http, '/api/v1/certifications', 'POST', h, 422, 'signature_factor_required', 'A Part 11 style signature needs your password and an authenticator code.');
    expect(text(el)).toContain('A Part 11 style signature needs your password and an authenticator code.');
  });

  it('CERT_LIST_K525_GivenViewOnly_WhenOpened_ThenNoNewCertification', async () => {
    const { el } = await open('/records/certifications', ['pack_records.view'], TABLE);
    expect(text(el)).toContain('Truck 14');
    const b = button(el, /^New certification$/);
    expect(!b || b.disabled).toBe(true);
  });

  it('CERT_LIST_K525_GivenNoPackRecordsView_WhenOpened_ThenDenied', async () => {
    const { router, http } = await open('/records/certifications', ['records.view'], TABLE);
    expect(router.url).toBe('/denied');
    http.expectNone((r) => path(r) === '/api/v1/certifications');
    expect(routeFor('/records/certifications'), 'the screen route exists').toBeTruthy();
  });
});

describe('scr-cert-detail (PEN-28-AC1/AC4; /records/certifications/:id)', () => {
  it('CERT_DETAIL_PEN28_AC1_GivenCertification_WhenOpened_ThenOutcomeReasonSignatureBlockAndEffective', async () => {
    const { el } = await open('/records/certifications/c1', ['pack_records.view'], TABLE);
    const all = text(el);
    for (const v of ['Repair unnecessary', 'Reported noise was a loose mud flap, reattached', 'Truck 14', 'Repair certification', 'Eli Marsh', 'sha256-jcs', '7c1e44b09a3d']) {
      expect(all).toContain(v);
    }
    expect(all).toMatch(/\bEffective\b/);
    const version = [...el.querySelectorAll('dt, th, .ww-label, label')].find((x) => /Record version/i.test(text(x)));
    expect(version, 'a "Record version" label in the signature block').toBeTruthy();
  });

  it('CERT_DETAIL_PEN28_AC4_GivenSupersededCertification_WhenOpened_ThenNotEffectiveAndNoEditOrDelete', async () => {
    const { el } = await open('/records/certifications/c0', ['pack_records.view', 'pack_records.sign'], TABLE);
    expect(text(el)).toContain('Not certified');
    expect(text(el)).toContain('Superseded');
    expect(text(el)).not.toMatch(/\bEffective\b/);
    expect(button(el, /^(Edit|Delete)$/)).toBeUndefined();
  });
});
