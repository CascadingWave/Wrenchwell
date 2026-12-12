import { TestBed } from '@angular/core/testing';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';
import { CLIENT_OFFSET_HEADER, CLIENT_TIME_HEADER, SIGNING_ROUTE_PATTERNS, clientClockInterceptor, isSigningRoute, resetServerDate } from '../../core/client-clock';
import { rr3 } from '../../core/strings/regulated-records-r3';
import { CREDENTIAL_KINDS, POLICY_KEYS, normalizePolicySettings, normalizeR2Settings, parseSettingValue, refusalText, signingRefusalText } from './rr-models';
import { inspectionSetBody, normalizeCheck, normalizeLock, packetCompleteness, verifyResult } from './rr-models-r3';

/**
 * Run 15 R3 frontend (Pack D credentials, copies, retention and validation; spec R3 sections 4.1 to 4.8; QA contracts E1 to E11 of
 * backend/tests/Wrenchwell.Tests.Integration/Run15/Run15R3Support.cs; decision F1649), written red first.
 * - F1649 / E2: the four credential and access review policy values are protected regulated_records pack settings (PUT
 *   /regulated-records/settings/{key}); a bool and three whole numbers of days.
 * - E3: credential requests offer factor_deauthorize (a factor of the person), recovery_codes_void and signing_unlock (an open lock).
 * - E4: /regulated-records/signing-locks list and detail; signature_disabled_pending_reset is readable text in the sign dialogs.
 * - E5: My account "Test my authenticator" (POST /account/credential-check {checkId, code}); the administrator list of checks.
 * - E6: /regulated-records/access-review starts a review (POST /access-reviews) and opens the pack record.
 * - E7 / E8: the inspection copy request (entityType inspection_set with a filter) and the packet verify action; counts and codes only.
 * - E9: the audit search filter relatedToRecordId. E10: /regulated-records/signatures (the signed-record search) and its copy hand-off.
 * - REC-41: X-Client-Time and X-Client-Clock-Offset-Ms on the signing POSTs only (one pinned list).
 * Synthetic data only.
 */

const SITE = { id: 's1', name: 'Plant 1', shortCode: 'P1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const U2 = '0190a5f2-1111-7000-8000-000000000002';
const REC = '0190a5f2-2222-7000-8000-000000000009';

function signInAs(permissions: string[], userId = 'u-me'): void {
  TestBed.inject(Session).me.set({
    user: { id: userId, name: 'Dana Whitfield', email: 'dana@acme.test' },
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
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) {
      const v = table[path(r.request)];
      if (v instanceof Refusal) r.flush(v.body, { status: v.status, statusText: 'Refused' });
      else r.flush(v as object);
    }
    await tick();
  }
}

class Refusal {
  constructor(readonly status: number, readonly body: object) {}
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await tick();
    h.detectChanges();
  }
}

const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
const button = (root: ParentNode, name: RegExp) =>
  ([...root.querySelectorAll('button')].filter((b) => name.test(b.getAttribute('aria-label') || text(b))) as HTMLButtonElement[])[0];

function field(root: ParentNode, label: RegExp): HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement | null {
  for (const l of [...root.querySelectorAll('label')]) {
    if (!label.test(text(l))) continue;
    const id = l.getAttribute('for');
    const c = id ? (root.querySelector(`[id="${id}"]`) ?? l.ownerDocument.getElementById(id)) : l.querySelector('input, select, textarea');
    if (c) return c as HTMLInputElement;
  }
  return null;
}

function set(el: HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement | null, value: string): void {
  if (!el) throw new Error('no field');
  el.value = value;
  el.dispatchEvent(new Event('input', { bubbles: true }));
  el.dispatchEvent(new Event('change', { bubbles: true }));
}

function form(root: ParentNode, key: string): HTMLFormElement {
  const f = root.querySelector(`form[data-ww-form="${key}"]`) ?? document.querySelector(`form[data-ww-form="${key}"]`);
  if (!f) throw new Error(`no form ${key}`);
  return f as HTMLFormElement;
}

const submit = (f: HTMLFormElement) => f.dispatchEvent(new Event('submit', { cancelable: true }));
const BANNED = /\bcompliant\b|\bcertified\b|audit ready|\bvalidated\b/i;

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

async function open(url: string, permissions: string[], table: Record<string, unknown> = {}, userId = 'u-me') {
  const hit = routeFor(url);
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      ...(hit ? [{ path: hit.full, loadChildren: hit.route.loadChildren, loadComponent: hit.route.loadComponent, canActivate: hit.route.canActivate } as Route] : []),
      { path: '**', component: Blank },
    ])],
  });
  const http = TestBed.inject(HttpTestingController);
  signInAs(permissions, userId);
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  // the screens are lazy loaded: keep answering requests until the navigation ends (a fixed number of rounds is not enough on a slow machine)
  let navEnded = false;
  nav.then(() => { navEnded = true; }, () => { navEnded = true; });
  for (let i = 0; i < 1500 && !navEnded; i++) {
    await pump(http, table, 2);
    await new Promise((r) => setTimeout(r, 10));
  }
  await nav;
  await settle(h);
  await pump(http, table, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

const problem = (status: number, code: string, detail = 'Refused by the server.') => ({ type: 'about:blank', title: 'Refused', status, detail, code });

async function loadedChildren(url: string): Promise<Routes> {
  const hit = routeFor(url)!;
  const loaded = (await (hit.route.loadChildren as () => Promise<unknown>)()) as Routes | { default: Routes };
  return Array.isArray(loaded) ? loaded : loaded.default;
}

// ================================================================================================ REC-41 device time

describe('Run 15 R3 REC-41 client time on signing calls', () => {
  it('R15R3_REC41_SigningRouteList_IsPinned', () => {
    expect([...SIGNING_ROUTE_PATTERNS]).toEqual([
      '^/pack-records/[^/]+/sign$',
      '^/pack-records/[^/]+/signatures$',
      '^/signatures$',
      '^/work-orders/[^/]+/closeout$',
      '^/work-orders/[^/]+/verify$',
      '^/work-orders/[^/]+/verify-remote$',
      '^/work-orders/[^/]+/return-to-service$',
      '^/work-orders/[^/]+/addenda$',
      '^/work-orders/[^/]+/correction-requests/[^/]+/file$',
      '^/certifications$',
      '^/fleet/dvir/[^/]+/certifications$',
      '^/permits/[^/]+/slots/[^/]+/sign$',
      // Run 15 G4 (disclosed amendment, OR37-4): the signing POSTs the list missed (traced from the backend signing services to the endpoint maps)
      '^/healthcare/impairments/[^/]+/sign-remote$',
      '^/pack-records/[^/]+/addenda$',
      '^/fleet/dvir$',
      '^/fleet/dvir/[^/]+/reviews$',
      '^/documents/[^/]+/revisions/[^/]+/approve$',
    ]);
    expect(isSigningRoute('POST', '/api/v1/pack-records/r1/signatures')).toBe(true);
    expect(isSigningRoute('POST', '/api/v1/permits/p1/slots/2/sign?x=1')).toBe(true);
    expect(isSigningRoute('GET', '/api/v1/pack-records/r1/signatures')).toBe(false);
    expect(isSigningRoute('POST', '/api/v1/pack-records')).toBe(false);
    expect(isSigningRoute('POST', '/api/v1/certifications/c1/withdraw')).toBe(false);
  });

  it('R15R3_REC41_GivenASigningPost_ThenClientTimeAndOffsetHeaders_OtherPostsNone', async () => {
    resetServerDate();
    TestBed.configureTestingModule({ providers: [provideHttpClient(withInterceptors([clientClockInterceptor])), provideHttpClientTesting()] });
    const api = TestBed.inject(Api);
    const http = TestBed.inject(HttpTestingController);
    const first = api.post('/pack-records/r1/sign', { meaning: 'review' });
    const r1 = http.expectOne('/api/v1/pack-records/r1/sign');
    expect(r1.request.headers.get(CLIENT_TIME_HEADER)).toMatch(/^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$/);
    expect(r1.request.headers.has(CLIENT_OFFSET_HEADER)).toBe(false);
    r1.flush({}, { headers: { Date: new Date(Date.now() - 5000).toUTCString() } });
    await first;
    const other = api.post('/pack-records', {});
    const r2 = http.expectOne('/api/v1/pack-records');
    expect(r2.request.headers.has(CLIENT_TIME_HEADER)).toBe(false);
    r2.flush({});
    await other;
    const again = api.post('/signatures', {});
    const r3 = http.expectOne('/api/v1/signatures');
    const off = Number(r3.request.headers.get(CLIENT_OFFSET_HEADER));
    expect(off).toBeGreaterThan(3000);
    expect(off).toBeLessThan(8000);
    r3.flush({});
    await again;
    resetServerDate();
  });
});

// ================================================================================================ helpers (pure)

describe('Run 15 R3 helpers', () => {
  it('R15R3_F1649_PolicyKeys_FourValuesInOrder_NotInTheSigningRows', () => {
    expect([...POLICY_KEYS]).toEqual([
      'regulated_records.credential_review_periodic', 'regulated_records.credential_check_interval_days',
      'regulated_records.credential_check_grace_days', 'regulated_records.access_review_interval_days',
    ]);
    const body = { settings: [{ key: 'regulated_records.credential_check_interval_days', value: 90, source: 'organization', drafts: [] }] };
    expect(normalizeR2Settings(body).rows.map((r) => r.key)).toEqual(['regulated_records.signing_device_check', 'regulated_records.signing_ranges']);
    const p = normalizePolicySettings(body);
    expect(p.map((r) => r.key)).toEqual([...POLICY_KEYS]);
    expect(p[1].value).toBe(90);
    expect(p[0].value).toBeNull();
  });

  it('R15R3_F1649_ParsePolicyValues_BoolAndWholeDays', () => {
    expect(parseSettingValue('regulated_records.credential_review_periodic', 'true')).toEqual({ value: true });
    expect(parseSettingValue('regulated_records.credential_review_periodic', 'false')).toEqual({ value: false });
    expect('error' in parseSettingValue('regulated_records.credential_review_periodic', '')).toBe(true);
    expect(parseSettingValue('regulated_records.credential_check_interval_days', '180')).toEqual({ value: 180 });
    expect(parseSettingValue('regulated_records.access_review_interval_days', '0')).toEqual({ value: 0 });
    expect('error' in parseSettingValue('regulated_records.credential_check_grace_days', '-1')).toBe(true);
    expect('error' in parseSettingValue('regulated_records.credential_check_grace_days', '2.5')).toBe(true);
    expect('error' in parseSettingValue('regulated_records.credential_check_grace_days', 'ten')).toBe(true);
  });

  it('R15R3_E3_CredentialKinds_IncludeTheR3Kinds', () => {
    expect([...CREDENTIAL_KINDS]).toEqual(['password_recall', 'second_factor_reset', 'factor_deauthorize', 'recovery_codes_void', 'signing_unlock']);
  });

  it('R15R3_E4_DisabledRefusal_ReadableInEverySignDialogHelper', () => {
    const e = new ApiError(403, { type: 'x', title: 'x', status: 403, detail: 'raw' }, { code: 'signature_disabled_pending_reset', detail: 'raw' });
    expect(refusalText(e, 'f')).toMatch(/signing is turned off/i);
    expect(signingRefusalText(e)).toMatch(/signing is turned off/i);
    expect(signingRefusalText(new ApiError(403, null, { code: 'other' }))).toBeNull();
  });

  it('R15R3_E4_E5_NormalizeLockAndCheck', () => {
    const l = normalizeLock({ id: 'l1', userId: U2, userName: 'Rosalie Ng', lockedAt: '2027-01-18T08:10:00Z', failures: 4, recordType: 'access_review', recordId: REC, clearedAt: null, clearedByRequestId: null });
    expect(l).toEqual(expect.objectContaining({ id: 'l1', userId: U2, failures: 4, recordId: REC, open: true }));
    expect(normalizeLock({ id: 'l2', user_id: U2, cleared_at: '2027-01-19T00:00:00Z' }).open).toBe(false);
    expect(normalizeCheck({ id: 'c1', dueOn: '2027-01-25', result: 'pending' })).toEqual(expect.objectContaining({ id: 'c1', dueOn: '2027-01-25', result: 'pending' }));
    expect(normalizeCheck({ id: null })).toBeNull();
  });

  it('R15R3_E7_E8_InspectionBodyCompletenessAndVerify', () => {
    const b = inspectionSetBody({ recordTypeCodes: ['access_review'], from: '2027-01-01', to: '2027-01-31', signerUserId: U2, meaning: '', status: 'valid', siteId: '' }, ['readable', 'electronic']);
    expect(b).toEqual({
      kind: 'record_packet', entityType: 'inspection_set', entityId: null, formats: ['readable', 'electronic'], from: '2027-01-01', to: '2027-01-31',
      filter: { recordTypeCodes: ['access_review'], from: '2027-01-01', to: '2027-01-31', signerUserId: U2, meaning: null, status: 'valid', siteId: null },
    });
    const c = packetCompleteness({ manifest: { counts: { records_included: 3, records_excluded: 2, signatures_included: 5 }, partial: true, excluded_reasons: ['record_type_hidden', 'files_withheld'] } });
    expect(c).toEqual({ included: 3, excluded: 2, signatures: 5, partial: true, reasons: ['record_type_hidden', 'files_withheld'] });
    expect(packetCompleteness({ state: 'ready' })).toBeNull();
    expect(verifyResult({ passed: false, filesChecked: 4, mismatches: [{ name: 'verify.json' }, 'record.json'] })).toEqual({ passed: false, filesChecked: 4, mismatches: ['verify.json', 'record.json'] });
  });

  it('R15R3_NoComplianceWording_InTheR3Strings', () => {
    expect(BANNED.test(JSON.stringify(rr3))).toBe(false);
  });
});

// ================================================================================================ routes

describe('Run 15 R3 routes', () => {
  it('R15R3_Routes_NewScreensAreLazyChildrenOfRegulatedRecords', async () => {
    const kids = await loadedChildren('/regulated-records/settings');
    for (const p of ['signing-locks', 'signing-locks/:id', 'credential-checks', 'access-review', 'signatures']) {
      const r = kids.find((k) => k.path === p);
      expect(r, p).toBeTruthy();
      expect(typeof r!.loadComponent).toBe('function');
      expect(r!.canActivate?.length, p).toBeGreaterThan(0);
    }
  });
});

// ================================================================================================ settings (F1649)

describe('Run 15 R3 settings', () => {

  it('R15R3_F1649_GivenSettings_ThenFourPolicyValuesDraftedThroughTheProtectedRoute', async () => {
    const { el, h, http } = await open('/regulated-records/settings', ['configuration.view', 'pack_records.administer'], {
      '/api/v1/regulated-records/settings': { settings: [{ key: 'regulated_records.credential_check_interval_days', value: 180, source: 'organization', drafts: [] }] },
    });
    const sec = el.querySelector('[data-testid="rr-policy"]')!;
    expect(sec).toBeTruthy();
    for (const k of POLICY_KEYS) expect(sec.querySelector(`[data-setting="${k}"]`), k).toBeTruthy();
    expect(text(sec.querySelector('[data-setting="regulated_records.credential_check_interval_days"] [data-testid="setting-value"]'))).toMatch(/180/);
    const row = sec.querySelector('[data-setting="regulated_records.credential_review_periodic"]')!;
    set(field(row, /New value/), 'true');
    set(field(row, /Reason/), 'Review instead of aging');
    submit(form(row, 'rr-setting-regulated_records.credential_review_periodic'));
    const put = await request(http, '/api/v1/regulated-records/settings/regulated_records.credential_review_periodic', 'PUT', h);
    expect(put.request.body).toEqual(expect.objectContaining({ value: true, reason: 'Review instead of aging' }));
    expect(put.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
    put.flush({});
    await pump(http, { '/api/v1/regulated-records/settings': {} }, 4);
  });

  it('R15R3_Settings_LinksTheR3Screens', async () => {
    const { el, http } = await open('/regulated-records/settings', ['configuration.view', 'users.administer', 'reports.view'], { '/api/v1/regulated-records/settings': {} });
    const links = [...el.querySelectorAll('[data-testid="rr-tools"] a')].map((a) => a.getAttribute('href'));
    expect(links).toEqual(expect.arrayContaining(['/regulated-records/signing-locks', '/regulated-records/credential-checks', '/regulated-records/access-review', '/regulated-records/signatures']));
    http.verify({ ignoreCancelled: true });
  });
});

// ================================================================================================ credential requests (E3)

describe('Run 15 R3 credential requests', () => {
  const USERS = { items: [{ id: U2, fullName: 'Rosalie Ng' }] };

  it('R15R3_E3_GivenFactorDeauthorize_ThenThePersonsFactorIsPickedAndSent', async () => {
    const { el, h, http } = await open('/regulated-records/credential-requests', ['users.administer'], {
      '/api/v1/users': USERS, '/api/v1/credential-requests': { items: [] }, '/api/v1/signing-locks': { items: [] },
    });
    set(field(el, /^Person/), U2);
    set(field(el, /^Kind/), 'factor_deauthorize');
    await settle(h);
    await pump(http, { [`/api/v1/users/${U2}`]: { id: U2, fullName: 'Rosalie Ng', factors: [{ id: 'f1', kind: 'authenticator_app', label: 'Phone' }] } }, 4);
    await settle(h);
    set(field(el, /^Factor/), 'f1');
    set(field(el, /^Reason/), 'Phone reported lost');
    submit(form(el, 'credential-request-create'));
    const post = await request(http, '/api/v1/credential-requests', 'POST', h);
    expect(post.request.body).toEqual({ targetUserId: U2, kind: 'factor_deauthorize', reason: 'Phone reported lost', targetFactorId: 'f1' });
    post.flush({ id: 'cr9', status: 'pending', kind: 'factor_deauthorize', targetUserId: U2 });
    await settle(h);
  });

  it('R15R3_E3_GivenFactorDeauthorizeWithoutAFactor_ThenFieldError', async () => {
    const { el, h, http } = await open('/regulated-records/credential-requests', ['users.administer'], {
      '/api/v1/users': USERS, '/api/v1/credential-requests': { items: [] }, '/api/v1/signing-locks': { items: [] },
    });
    set(field(el, /^Person/), U2);
    set(field(el, /^Kind/), 'factor_deauthorize');
    await settle(h);
    await pump(http, { [`/api/v1/users/${U2}`]: { id: U2, factors: [{ id: 'f1', label: 'Phone' }] } }, 4);
    set(field(el, /^Reason/), 'Phone reported lost');
    submit(form(el, 'credential-request-create'));
    await settle(h);
    expect(http.match((r) => r.method === 'POST').length).toBe(0);
    expect(text(el)).toMatch(/Choose the factor/);
  });

  it('R15R3_E3_GivenSigningUnlockFromALock_ThenTheOpenLockSetsThePerson', async () => {
    const { el, h, http } = await open(`/regulated-records/credential-requests?kind=signing_unlock&targetUserId=${U2}`, ['users.administer'], {
      '/api/v1/users': USERS, '/api/v1/credential-requests': { items: [] },
      '/api/v1/signing-locks': { items: [{ id: 'l1', userId: U2, userName: 'Rosalie Ng', lockedAt: '2027-01-18T08:10:00Z', failures: 4, clearedAt: null },
        { id: 'l0', userId: U2, lockedAt: '2027-01-02T08:10:00Z', failures: 4, clearedAt: '2027-01-03T08:00:00Z' }] },
    });
    const lock = field(el, /^Signing lock/) as HTMLSelectElement;
    expect(lock).toBeTruthy();
    expect([...lock.options].map((o) => o.value).filter((v) => v)).toEqual(['l1']);
    set(lock, 'l1');
    set(field(el, /^Reason/), 'Identity confirmed in person');
    submit(form(el, 'credential-request-create'));
    const post = await request(http, '/api/v1/credential-requests', 'POST', h);
    expect(post.request.body).toEqual({ targetUserId: U2, kind: 'signing_unlock', reason: 'Identity confirmed in person' });
    post.flush({ id: 'cr10', status: 'pending', kind: 'signing_unlock', targetUserId: U2 });
    await settle(h);
  });
});

// ================================================================================================ signing locks (E4)

describe('Run 15 R3 signing locks', () => {

  it('R15R3_E4_GivenOpenLocks_ThenListShowsWhoRecordTimeFailuresAndClearLink', async () => {
    const { el } = await open('/regulated-records/signing-locks', ['users.administer'], {
      '/api/v1/signing-locks': { items: [
        { id: 'l1', userId: U2, userName: 'Rosalie Ng', lockedAt: '2027-01-18T08:10:00Z', failures: 4, recordType: 'access_review', recordId: REC, clearedAt: null },
        { id: 'l0', userId: U2, userName: 'Rosalie Ng', lockedAt: '2027-01-02T08:10:00Z', failures: 4, recordType: 'work_order', recordId: REC, clearedAt: '2027-01-03T08:00:00Z', clearedByRequestId: 'cr1' },
      ] },
    });
    const open1 = el.querySelector('[data-lock="l1"]')!;
    expect(text(open1)).toMatch(/Rosalie Ng/);
    expect(text(open1)).toMatch(/4/);
    const clear = [...open1.querySelectorAll('a')].find((a) => /Clear/.test(text(a)))!;
    expect(clear.getAttribute('href')).toBe(`/regulated-records/credential-requests?targetUserId=${U2}&kind=signing_unlock`);
    const cleared = el.querySelector('[data-lock="l0"]')!;
    expect([...cleared.querySelectorAll('a')].some((a) => /Clear/.test(text(a)))).toBe(false);
  });

  it('R15R3_E4_GivenALockId_ThenDetailReadsIt', async () => {
    const { el } = await open('/regulated-records/signing-locks/l1', ['users.administer'], {
      '/api/v1/signing-locks/l1': { id: 'l1', userId: U2, userName: 'Rosalie Ng', lockedAt: '2027-01-18T08:10:00Z', failures: 4, windowMinutes: 15, recordType: 'access_review', recordId: REC, clearedAt: null },
    });
    expect(text(el.querySelector('h1'))).toMatch(/Rosalie Ng/);
    expect(text(el)).toMatch(/15/);
  });
});

// ================================================================================================ credential checks (E5)

describe('Run 15 R3 credential checks', () => {
  const ACCOUNT = { '/api/v1/account/sessions': [], '/api/v1/account/mfa': [] };

  it('R15R3_E5_GivenAnOpenCheck_ThenTestMyAuthenticatorPostsTheCode', async () => {
    const { el, h, http } = await open('/account', [], { ...ACCOUNT, '/api/v1/account/credential-check': { id: 'c1', dueOn: '2027-01-25', result: 'pending' },
      '/api/v1/account/signing-status': { disabled: false, since: null } });
    const card = el.querySelector('[data-testid="credential-check"]')!;
    expect(card).toBeTruthy();
    expect(text(card)).toMatch(/2027-01-25/);
    set(field(card, /Code from your authenticator/), '123456');
    submit(form(card, 'credential-check'));
    const post = await request(http, '/api/v1/account/credential-check', 'POST', h);
    expect(post.request.body).toEqual({ checkId: 'c1', code: '123456' });
    post.flush({ id: 'c1', result: 'passed', checkedAt: '2027-01-18T09:00:00Z' });
    await settle(h);
    await pump(http, { '/api/v1/account/credential-check': { id: null } }, 4);
    await settle(h);
    expect(text(el.querySelector('[data-testid="credential-check"]'))).toMatch(/Passed/);
  });

  it('R15R3_E5_GivenNotTestable_ThenNoCodeFormAndReasonShown', async () => {
    const { el } = await open('/account', [], { ...ACCOUNT, '/api/v1/account/credential-check': { id: 'c2', dueOn: '2027-01-25', result: 'not_testable', reasonCode: 'no_authenticator_app' },
      '/api/v1/account/signing-status': { disabled: true, since: '2027-01-18T08:10:00Z' } });
    const card = el.querySelector('[data-testid="credential-check"]')!;
    expect(text(card)).toMatch(/Cannot be tested/);
    expect(card.querySelector('form')).toBeNull();
    expect(text(el.querySelector('[data-testid="signing-status"]'))).toMatch(/turned off/i);
  });

  it('R15R3_E5_GivenAWrongCode_ThenReadableRefusal', async () => {
    const { el, h, http } = await open('/account', [], { ...ACCOUNT, '/api/v1/account/credential-check': { id: 'c1', dueOn: '2027-01-25', result: 'pending' },
      '/api/v1/account/signing-status': { disabled: false } });
    const card = el.querySelector('[data-testid="credential-check"]')!;
    set(field(card, /Code from your authenticator/), '000000');
    submit(form(card, 'credential-check'));
    const post = await request(http, '/api/v1/account/credential-check', 'POST', h);
    post.flush(problem(429, 'credential_check_throttled'), { status: 429, statusText: 'Too many' });
    await settle(h);
    expect(text(el.querySelector('[data-testid="credential-check"]'))).toMatch(/Too many tries/);
  });

  it('R15R3_E5_GivenThePackOff_ThenNoCheckCard', async () => {
    const { el } = await open('/account', [], { ...ACCOUNT, '/api/v1/account/credential-check': new Refusal(404, problem(404, 'not_found')),
      '/api/v1/account/signing-status': new Refusal(404, problem(404, 'not_found')) });
    expect(el.querySelector('[data-testid="credential-check"]')).toBeNull();
  });

  it('R15R3_E5_AdministratorList_FiltersByResult', async () => {
    const { el, h, http } = await open('/regulated-records/credential-checks', ['users.administer'], {
      '/api/v1/credential-checks': { items: [{ id: 'c1', userId: U2, userName: 'Rosalie Ng', result: 'lapsed', reasonCode: 'lapsed', dueOn: '2027-01-10' }] },
    });
    expect(text(el.querySelector('[data-check="c1"]'))).toMatch(/Rosalie Ng/);
    expect(text(el.querySelector('[data-check="c1"]'))).toMatch(/Lapsed/);
    set(field(el, /^Result/), 'failed');
    submit(el.querySelector('form[role="search"]') as HTMLFormElement);
    const r = await request(http, '/api/v1/credential-checks', 'GET', h);
    expect(r.request.params.get('result')).toBe('failed');
    r.flush({ items: [] });
  });
});

// ================================================================================================ access review (E6)

describe('Run 15 R3 access review', () => {

  it('R15R3_E6_GivenDue_ThenStartPostsAndOpensThePackRecord', async () => {
    const { el, h, http } = await open('/regulated-records/access-review', ['users.administer'], {
      '/api/v1/access-reviews/due': { dueOn: '2027-01-18', state: 'due', lastClosedAt: null },
    });
    expect(text(el.querySelector('[data-testid="review-due"]'))).toMatch(/2027-01-18/);
    expect(text(el.querySelector('[data-testid="review-due"]'))).toMatch(/Due/);
    button(el, /Start the access review/).click();
    const post = await request(http, '/api/v1/access-reviews', 'POST', h);
    expect(post.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
    post.flush({ id: REC });
    await settle(h);
    const router = TestBed.inject((await import('@angular/router')).Router);
    expect(router.url).toBe(`/records/pack/access_review/${REC}`);
  });

  it('R15R3_E6_GivenTooLarge_ThenReadableRefusal', async () => {
    const { el, h, http } = await open('/regulated-records/access-review', ['users.administer'], {
      '/api/v1/access-reviews/due': { dueOn: null, state: 'not_set', lastClosedAt: null },
    });
    expect(text(el.querySelector('[data-testid="review-due"]'))).toMatch(/No review interval is set/);
    button(el, /Start the access review/).click();
    const post = await request(http, '/api/v1/access-reviews', 'POST', h);
    post.flush(problem(422, 'review_too_large'), { status: 422, statusText: 'Too large' });
    await settle(h);
    expect(text(el)).toMatch(/more than 1000/i);
  });
});

// ================================================================================================ inspection copy and verify (E7, E8)

describe('Run 15 R3 inspection copy and verify', () => {
  const PACKETS = {
    '/api/v1/reports/access': { dashboards: true, catalog: true, operations: true },
    '/api/v1/reports/packets': { items: [{ id: 'p1', recordType: 'inspection_set', recordId: null, recordNumber: null, status: 'ready', requestedAt: '2027-01-18T08:00:00Z', expiresAt: null, downloadLink: null }] },
    '/api/v1/pack-records/types': { items: [{ code: 'access_review', name: 'Access review', regulated: true }] },
  };

  async function reveal(sec: Element, http: HttpTestingController, h: { detectChanges(): void }): Promise<void> {
    const d = sec.querySelector('details') as HTMLDetailsElement;
    d.open = true;
    d.dispatchEvent(new Event('toggle'));
    await pump(http, PACKETS, 4);
    await settle(h);
  }

  it('R15R3_E7_GivenAFilter_ThenInspectionCopyRequestPostsTheSetBody', async () => {
    const { el, h, http } = await open('/reports/packets', ['reports.view', 'records.export'], PACKETS);
    const sec = el.querySelector('[data-testid="inspection-copy"]')!;
    expect(sec).toBeTruthy();
    expect(http.match((r) => path(r).startsWith('/api/v1/pack-records')).length).toBe(0); // nothing of the pack records is read on load
    await reveal(sec, http, h);
    (sec.querySelector('input[type="checkbox"][value="access_review"]') as HTMLInputElement).click();
    set(field(sec, /^From/), '2027-01-01');
    set(field(sec, /^To/), '2027-01-31');
    set(field(sec, /^Signature status/), 'valid');
    submit(form(sec, 'inspection-copy'));
    const post = await request(http, '/api/v1/exports', 'POST', h);
    expect(post.request.body).toEqual(expect.objectContaining({ kind: 'record_packet', entityType: 'inspection_set', entityId: null, from: '2027-01-01', to: '2027-01-31',
      filter: expect.objectContaining({ recordTypeCodes: ['access_review'], status: 'valid' }) }));
    expect(post.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
    post.flush({ id: 'p2', status: 'queued' });
    await settle(h);
    const view = await request(http, '/api/v1/exports/p2', 'GET', h);
    view.flush({ id: 'p2', state: 'ready', bytes: 2048, manifest: { counts: { records_included: 3, records_excluded: 1, signatures_included: 4 }, partial: true, excluded_reasons: ['record_type_hidden'] } });
    await settle(h);
    const row = el.querySelector('[data-packet="p2"]')!;
    expect(text(row)).toMatch(/3 records included, 1 left out, 4 signatures/);
    expect(text(row)).toMatch(/record_type_hidden/);
  });

  it('R15R3_E7_GivenNoRecordType_ThenFieldErrorAndNoPost', async () => {
    const { el, h, http } = await open('/reports/packets', ['reports.view', 'records.export'], PACKETS);
    const sec = el.querySelector('[data-testid="inspection-copy"]')!;
    await reveal(sec, http, h);
    set(field(sec, /^From/), '2027-01-31');
    set(field(sec, /^To/), '2027-01-01');
    submit(form(sec, 'inspection-copy'));
    await settle(h);
    expect(http.match((r) => r.method === 'POST').length).toBe(0);
    expect(text(sec)).toMatch(/Choose at least one record type/);
    expect(text(sec)).toMatch(/on or after/);
  });

  it('R15R3_E8_GivenAReadyPacket_ThenVerifyShowsTheResult', async () => {
    const { el, h, http } = await open('/reports/packets', ['reports.view', 'records.export'], PACKETS);
    button(el.querySelector('[data-packet="p1"]')!, /Verify/).click();
    const post = await request(http, '/api/v1/packets/p1/verify', 'POST', h);
    post.flush({ passed: false, filesChecked: 6, mismatches: ['verify.json'] });
    await settle(h);
    const row = el.querySelector('[data-packet="p1"]')!;
    expect(text(row)).toMatch(/6 files checked/);
    expect(text(row)).toMatch(/verify\.json/);
  });

  it('R15R3_E8_GivenAnExpiredPacket_ThenReadableRefusal', async () => {
    const { el, h, http } = await open('/reports/packets', ['reports.view', 'records.export'], PACKETS);
    button(el.querySelector('[data-packet="p1"]')!, /Verify/).click();
    const post = await request(http, '/api/v1/packets/p1/verify', 'POST', h);
    post.flush(problem(410, 'packet_expired'), { status: 410, statusText: 'Gone' });
    await settle(h);
    expect(text(el.querySelector('[data-packet="p1"]'))).toMatch(/no longer kept/);
  });

  it('R15R3_E7_WithoutExport_ThenNoInspectionCopyNorVerify', async () => {
    const { el } = await open('/reports/packets', ['reports.view'], PACKETS);
    expect(el.querySelector('[data-testid="inspection-copy"]')).toBeNull();
    expect(button(el, /Verify/)).toBeUndefined();
  });
});

// ================================================================================================ signature search (E10) and audit filter (E9)

describe('Run 15 R3 signature search and audit filter', () => {
  const ROWS = { rows: [{ signature_id: 'g1', record_id: REC, record_type: 'access_review', title: 'Q1 review', signer_name_printed: 'Rosalie Ng', signer_user_id: U2,
    meaning: 'review', signed_at: '2027-01-18T09:00:00Z', status: 'content_changed' }] };

  it('R15R3_E10_GivenAName_ThenRowsBySignerWithStatus', async () => {
    const { el, h, http } = await open('/regulated-records/signatures', ['reports.view', 'records.export'], {
      '/api/v1/pack-records/types': { items: [{ code: 'access_review', name: 'Access review', regulated: true }] },
    });
    set(field(el, /^Printed name/), 'Rosalie');
    set(field(el, /^Status/), 'content_changed');
    set(field(el, /^From/), '2027-01-01');
    set(field(el, /^To/), '2027-01-31');
    submit(el.querySelector('form[role="search"]') as HTMLFormElement);
    const r = await request(http, '/api/v1/reports/regulated_records.signatures_by_signer/rows', 'GET', h);
    expect(r.request.params.get('signerName')).toBe('Rosalie');
    expect(r.request.params.get('status')).toBe('content_changed');
    expect(r.request.params.get('from')).toBe('2027-01-01');
    r.flush(ROWS);
    await settle(h);
    const row = el.querySelector('[data-signature="g1"]')!;
    expect(text(row)).toMatch(/Rosalie Ng/);
    expect(text(row)).toMatch(/Content changed after signing/);
    const link = row.querySelector('a')!;
    expect(link.getAttribute('href')).toBe(`/records/pack/access_review/${REC}`);
    button(el, /Copy these records/).click();
    const post = await request(http, '/api/v1/exports', 'POST', h);
    expect(post.request.body).toEqual(expect.objectContaining({ entityType: 'inspection_set',
      filter: expect.objectContaining({ from: '2027-01-01', to: '2027-01-31', status: 'content_changed' }) }));
    post.flush({ id: 'p9', status: 'queued' });
    await settle(h);
    expect(text(el)).toMatch(/Audit packets/);
  });

  it('R15R3_E10_GivenAnInvalidUserId_ThenFieldErrorAndNoCall', async () => {
    const { el, h, http } = await open('/regulated-records/signatures', ['reports.view'], { '/api/v1/pack-records/types': { items: [] } });
    set(field(el, /^Signer user id/), 'not-an-id');
    submit(el.querySelector('form[role="search"]') as HTMLFormElement);
    await settle(h);
    expect(http.match((r) => path(r) === '/api/v1/reports/regulated_records.signatures_by_signer/rows').length).toBe(0);
    expect(button(el, /Copy these records/)).toBeUndefined();
  });

  it('R15R3_E9_GivenRelatedToRecord_ThenAuditQueryCarriesIt', async () => {
    const { el, h, http } = await open('/audit/events', ['audit.view'], { '/api/v1/audit/events': { items: [], total: 0, pageNumber: 1, pageSize: 25 } });
    set(field(el, /^Related to record/), REC);
    submit(el.querySelector('form[role="search"]') as HTMLFormElement);
    await settle(h);
    const r = await request(http, '/api/v1/audit/events', 'GET', h);
    expect(r.request.params.get('relatedToRecordId')).toBe(REC);
    r.flush({ items: [], total: 0, pageNumber: 1, pageSize: 25 });
    await settle(h);
    expect(text(el)).toMatch(/Related to record/);
  });
});
