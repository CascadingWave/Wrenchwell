import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';
import { SignInPage } from '../auth/sign-in';
import { normalizeR2Settings, normalizeRequest, parseSettingValue, refusalText } from './rr-models';

/**
 * Run 15 R2 frontend (Pack D ceremony, identity and authority; spec R2 sections 4.1 to 4.6; QA contracts C1 to C5 of
 * backend/tests/Wrenchwell.Tests.Integration/Run15/Run15R2Support.cs; Developer forks F1602, F1603, F1605), written red first.
 * - F1605 / C4 / C5: /regulated-records/settings drafts a signing setting per key (value, reason, effective date), a second administrator
 *   approves, a draft is withdrawn with a reason; the device check is off by default; the step-up modes per record type, the signers without
 *   an identity check and the certification letter show.
 * - F1602 / C2: /regulated-records/credential-requests (lazy, users.administer): list, create, detail with approve, reject, withdraw
 *   (requester only); the named refusals show as readable text.
 * - C5 / REC-20: the user page shows identityAttestation; the MFA reset's 409 credential_request_required shows the message and links the
 *   credential requests screen.
 * - C5 / C1 / REC-27: a slot whose callerMaySign is false offers no sign action and names its requiredTemplates; the signing refusals are
 *   readable text.
 * - C3 / F1603: a password_expired answer (must change) leads to the change-password step.
 * Synthetic data only.
 */

const SITE = { id: 's1', name: 'Plant 1', shortCode: 'P1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };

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
const BANNED = /\bcompliant\b|\bcertified\b|audit ready|meets Part 11/i;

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
  await pump(http, table);
  await nav;
  await settle(h);
  await pump(http, table, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

const problem = (status: number, code: string, detail = 'Refused by the server.') => ({ type: 'about:blank', title: 'Refused', status, detail, code });

async function refuse(r: TestRequest, status: number, code: string, detail?: string): Promise<void> {
  r.flush(problem(status, code, detail), { status, statusText: 'Refused' });
}

async function loadedChildren(url: string): Promise<Routes> {
  const hit = routeFor(url)!;
  const loaded = (await (hit.route.loadChildren as () => Promise<unknown>)()) as Routes | { default: Routes };
  return Array.isArray(loaded) ? loaded : loaded.default;
}

// ================================================================================================ helpers (pure)

describe('Run 15 R2 helpers', () => {
  it('R15R2_Refusals_GivenNamedCodes_ThenReadableTextSnakeOrKebab', () => {
    const e = (code: string) => new ApiError(409, { type: 'x', title: 'x', status: 409, detail: 'raw detail' }, { code, detail: 'raw detail' });
    expect(refusalText(e('request_already_pending'), 'f')).toMatch(/already waiting/);
    expect(refusalText(e('second-administrator-required'), 'f')).toMatch(/second administrator must approve/i);
    expect(refusalText(e('credential_self_target'), 'f')).toMatch(/for yourself/);
    expect(refusalText(e('signature_identity_unverified'), 'f')).toMatch(/identity check/);
    expect(refusalText(e('something_else'), 'f')).toBe('raw detail');
    expect(refusalText(new Error('x'), 'fallback')).toBe('fallback');
  });

  it('R15R2_F1605_GivenSettingsWithoutRows_ThenDeviceCheckOffByDefaultAndRangesParsed', () => {
    const s = normalizeR2Settings({});
    expect(s.rows.map((r) => r.key)).toEqual(['regulated_records.signing_device_check', 'regulated_records.signing_ranges']);
    expect(s.rows[0].value).toBe('off');
    expect(s.letter).toBeNull();
    expect(parseSettingValue('regulated_records.signing_ranges', '10.20.0.0/16\n192.168.1.0/24')).toEqual({ value: ['10.20.0.0/16', '192.168.1.0/24'] });
    expect('error' in parseSettingValue('regulated_records.signing_ranges', 'not a range')).toBe(true);
    expect(parseSettingValue('regulated_records.signing_device_check', 'ranges')).toEqual({ value: 'ranges' });
  });

  it('R15R2_C2_GivenARequestAnswer_ThenTheC2FieldsAreRead', () => {
    const r = normalizeRequest({ id: 'cr1', status: 'pending', kind: 'password_recall', targetUserId: 'u2', targetIsSigner: true, singleAdministrator: false });
    expect(r).toEqual(expect.objectContaining({ id: 'cr1', status: 'pending', kind: 'password_recall', targetUserId: 'u2', targetIsSigner: true, singleAdministrator: false }));
  });
});

// ================================================================================================ settings (F1605, C4, C5)

const SETTINGS_URL = '/api/v1/regulated-records/settings';
const SETTINGS = {
  packCode: 'regulated_records', packName: 'Regulated electronic records',
  notice: { code: 'regulated_records.scope', version: 1, effectiveFrom: '2027-01-01', citation: '21 CFR Part 11 (reference only)', textStatus: 'placeholder', statements: [] },
  contentVersion: { id: 'cv1', version: '1.1.0', citation: '21 CFR 11.50', effectiveFrom: '2027-01-01', status: null },
  confirmedNotices: [],
  switch: { state: 'on', reason: 'Start validation pilot', changedAt: '2027-01-04T15:00:00Z', siteIds: [] },
  settings: [
    { key: 'regulated_records.signing_device_check', value: 'off', source: 'pack_default', drafts: [
      { id: 'd1', value: 'ranges', reason: 'Shop floor only', effectiveFrom: '2027-02-01', status: 'draft', draftedByName: 'Mara Admin' },
    ] },
    { key: 'regulated_records.signing_ranges', value: [], source: 'pack_default', drafts: [] },
  ],
  stepUpModes: [{ recordTypeCode: 'rr_test_action', recordTypeName: 'Corrective action (test pack)', mode: 'session_relaxed', effectiveFrom: '2027-01-10' }],
  signersWithoutAttestation: [{ userId: 'u-marcus', name: 'Marcus Lee' }],
  certificationLetter: { documentId: 'doc-1', effectiveDate: '2027-01-02', holderNote: 'Filed with the agency' },
};
const ADMIN = ['configuration.view', 'pack_records.view', 'pack_records.administer', 'users.view'];

describe('Run 15 R2 regulated records settings (F1605, C4, C5)', () => {
  it('R15R2_C5_GivenSettings_WhenOpened_ThenModesUnattestedSignersAndLetterShow', async () => {
    const { el } = await open('/regulated-records/settings', ADMIN, { [SETTINGS_URL]: SETTINGS });
    const modes = el.querySelector('[data-testid="rr-stepup"]') as HTMLElement;
    expect(modes, 'the step-up section').toBeTruthy();
    expect(text(modes)).toContain('Corrective action (test pack)');
    expect(text(modes)).toContain('Password only after the first signing in a session');
    expect(text(modes)).toContain('Every signing asks for both components unless a type is set otherwise');
    const un = el.querySelector('[data-testid="rr-unattested"]') as HTMLElement;
    expect(text(un)).toContain('Marcus Lee');
    expect(un.querySelector('a[href="/admin/users/u-marcus"]'), 'links the person').toBeTruthy();
    const letter = el.querySelector('[data-testid="rr-letter"]') as HTMLElement;
    expect(text(letter)).toContain('2027-01-02');
    expect(text(letter)).toContain('Filed with the agency');
    const dev = el.querySelector('[data-setting="regulated_records.signing_device_check"]') as HTMLElement;
    expect(text(dev.querySelector('[data-testid="setting-value"]'))).toBe('Off');
    expect(text(dev)).toContain('An address list stops phones on cellular networks from signing');
    expect(text(el)).not.toMatch(BANNED);
  });

  it('R15R2_C4_GivenAnAdministrator_WhenDeviceCheckDrafted_ThenPutWithValueReasonAndEffectiveDate', async () => {
    const { el, h, http } = await open('/regulated-records/settings', ADMIN, { [SETTINGS_URL]: SETTINGS });
    const f = form(el, 'rr-setting-regulated_records.signing_device_check');
    set(field(f, /^New value/), 'registered_devices');
    set(field(f, /^Reason/), 'Only company tablets sign');
    set(field(f, /^Effective from/), '2027-03-01');
    await settle(h);
    submit(f);
    const put = await request(http, '/api/v1/regulated-records/settings/regulated_records.signing_device_check', 'PUT', h);
    expect(put.request.body).toEqual(expect.objectContaining({ value: 'registered_devices', reason: 'Only company tablets sign', effectiveFrom: '2027-03-01' }));
    expect(put.request.headers.has('X-Client-Operation-Id')).toBe(true);
    put.flush({ id: 'd2', status: 'draft' });
    await settle(h);
    await request(http, SETTINGS_URL, 'GET', h);
  });

  it('R15R2_C4_GivenRanges_WhenDrafted_ThenTheListIsSent', async () => {
    const { el, h, http } = await open('/regulated-records/settings', ADMIN, { [SETTINGS_URL]: SETTINGS });
    const f = form(el, 'rr-setting-regulated_records.signing_ranges');
    set(field(f, /^New value/), '10.20.0.0/16\n10.30.0.0/16');
    set(field(f, /^Reason/), 'Two plant networks');
    await settle(h);
    submit(f);
    const put = await request(http, '/api/v1/regulated-records/settings/regulated_records.signing_ranges', 'PUT', h);
    expect((put.request.body as { value: unknown }).value).toEqual(['10.20.0.0/16', '10.30.0.0/16']);
  });

  it('R15R2_C4_GivenADraft_WhenApprovedBySameAdmin_ThenTheRefusalShows', async () => {
    const { el, h, http } = await open('/regulated-records/settings', ADMIN, { [SETTINGS_URL]: SETTINGS });
    const draft = el.querySelector('[data-draft="d1"]') as HTMLElement;
    expect(text(draft)).toContain('Shop floor only');
    button(draft, /^Approve$/)!.click();
    const post = await request(http, '/api/v1/regulated-records/settings/d1/approve', 'POST', h);
    await refuse(post, 409, 'approver_must_differ');
    await settle(h);
    expect(text(el.querySelector('[data-draft="d1"]'))).toContain('A different administrator must approve this change.');
  });

  it('R15R2_C4_GivenADraft_WhenWithdrawnWithAReason_ThenPostWithdraw', async () => {
    const { el, h, http } = await open('/regulated-records/settings', ADMIN, { [SETTINGS_URL]: SETTINGS });
    const draft = el.querySelector('[data-draft="d1"]') as HTMLElement;
    button(draft, /^Withdraw$/)!.click();
    await settle(h);
    const f = form(el, 'rr-setting-withdraw-d1');
    set(field(f, /^Reason for withdrawing/), 'Not needed yet');
    await settle(h);
    submit(f);
    const post = await request(http, '/api/v1/regulated-records/settings/d1/withdraw', 'POST', h);
    expect(post.request.body).toEqual({ reason: 'Not needed yet' });
  });

  it('R15R2_C4_GivenViewOnly_WhenOpened_ThenNoDraftForms', async () => {
    const { el } = await open('/regulated-records/settings', ['configuration.view'], { [SETTINGS_URL]: SETTINGS });
    expect(el.querySelector('form[data-ww-form^="rr-setting-"]')).toBeNull();
    expect(button(el, /^Approve$/)).toBeUndefined();
  });
});

// ================================================================================================ credential requests (F1602, C2)

const REQS_URL = '/api/v1/credential-requests';
const USERS_URL = '/api/v1/users';
const USERS = { items: [
  { id: 'u-me', fullName: 'Dana Whitfield', email: 'dana@acme.test', status: 'active', roles: [], lastSignInAt: null },
  { id: 'u2', fullName: 'Marcus Lee', email: 'marcus@acme.test', status: 'active', roles: [], lastSignInAt: null },
], total: 2, pageNumber: 1, pageSize: 100 };
const REQ = (o: Record<string, unknown> = {}) => ({
  id: 'cr1', status: 'pending', kind: 'second_factor_reset', targetUserId: 'u2', targetName: 'Marcus Lee', targetIsSigner: true, singleAdministrator: false,
  reason: 'Lost phone', requestedBy: 'u-other', requestedByName: 'Mara Admin', requestedAt: '2027-01-18T14:00:00Z', expiresAt: '2027-01-21T14:00:00Z', ...o,
});
const UADMIN = ['users.view', 'users.administer'];

describe('Run 15 R2 credential requests (F1602, C2)', () => {
  it('R15R2_F1602_GivenTheRoutes_ThenCredentialRequestsAreLazyAndGuarded', async () => {
    const children = await loadedChildren('/regulated-records/credential-requests');
    for (const p of ['credential-requests', 'credential-requests/:id']) {
      const r = children.find((x) => x.path === p);
      expect(r?.loadComponent, p + ' is a loadComponent route').toBeTruthy();
      expect(r?.component).toBeUndefined();
      expect(r?.canActivate?.length, p + ' is guarded').toBeGreaterThan(0);
    }
  });

  it('R15R2_C2_GivenRequests_WhenListOpened_ThenStatusSingleAdministratorAndExpiryShow', async () => {
    const { el } = await open('/regulated-records/credential-requests', UADMIN, {
      [REQS_URL]: { items: [REQ(), REQ({ id: 'cr2', status: 'applied', kind: 'password_recall', singleAdministrator: true })] }, [USERS_URL]: USERS,
    });
    const t = text(el.querySelector('table'));
    expect(t).toContain('Marcus Lee');
    expect(t).toContain('Pending');
    expect(t).toContain('Applied');
    expect(t).toContain('Second factor reset');
    expect(t).toContain('Password recall');
    expect(t).toContain('2027-01-21');
    expect(t).toContain('Applied by a single administrator');
    expect(el.querySelector('a[href="/regulated-records/credential-requests/cr1"]')).toBeTruthy();
  });

  it('R15R2_C2_GivenTheCreateForm_WhenSubmitted_ThenPostTargetKindReasonWithOperationId', async () => {
    const { el, h, http } = await open('/regulated-records/credential-requests', UADMIN, { [REQS_URL]: { items: [] }, [USERS_URL]: USERS });
    const f = form(el, 'credential-request-create');
    const target = field(f, /^Person/) as HTMLSelectElement;
    expect([...target.options].map((o) => o.value)).not.toContain('u-me');
    set(target, 'u2');
    set(field(f, /^Kind/), 'password_recall');
    set(field(f, /^Reason/), 'Forgot the password');
    await settle(h);
    submit(f);
    const post = await request(http, REQS_URL, 'POST', h);
    expect(post.request.body).toEqual({ targetUserId: 'u2', kind: 'password_recall', reason: 'Forgot the password' });
    expect(post.request.headers.has('X-Client-Operation-Id')).toBe(true);
  });

  it('R15R2_C2_GivenAPendingRequest_WhenCreatedAgain_ThenTheRefusalBannerShows', async () => {
    const { el, h, http } = await open('/regulated-records/credential-requests?targetUserId=u2&kind=second_factor_reset', UADMIN, { [REQS_URL]: { items: [] }, [USERS_URL]: USERS });
    const f = form(el, 'credential-request-create');
    expect((field(f, /^Person/) as HTMLSelectElement).value, 'prefilled from the link').toBe('u2');
    expect((field(f, /^Kind/) as HTMLSelectElement).value).toBe('second_factor_reset');
    set(field(f, /^Reason/), 'Lost phone');
    await settle(h);
    submit(f);
    await refuse(await request(http, REQS_URL, 'POST', h), 409, 'request_already_pending');
    await settle(h);
    expect(text(el.querySelector('[role="alert"]'))).toContain('A request of this kind is already waiting for this person.');
  });

  it('R15R2_C2_GivenTheRequesterOpensTheDetail_WhenApproving_ThenSecondAdministratorRequiredShowsAndWithdrawIsOffered', async () => {
    const { el, h, http } = await open('/regulated-records/credential-requests/cr1', UADMIN, { [`${REQS_URL}/cr1`]: REQ({ requestedBy: 'u-me', requestedByName: 'Dana Whitfield' }) });
    expect(text(el)).toContain('Lost phone');
    expect(text(el)).toContain('2027-01-21');
    expect(button(el, /^Withdraw$/), 'the requester may withdraw').toBeTruthy();
    button(el, /^Approve$/)!.click();
    await refuse(await request(http, `${REQS_URL}/cr1/approve`, 'POST', h), 409, 'second_administrator_required');
    await settle(h);
    expect(text(el.querySelector('[role="alert"]'))).toContain('A second administrator must approve this request.');
  });

  it('R15R2_C2_GivenAnotherAdministrator_WhenRejectingWithAReason_ThenPostRejectAndNoWithdraw', async () => {
    const { el, h, http } = await open('/regulated-records/credential-requests/cr1', UADMIN, { [`${REQS_URL}/cr1`]: REQ() });
    expect(button(el, /^Withdraw$/), 'only the requester withdraws').toBeUndefined();
    button(el, /^Reject$/)!.click();
    await settle(h);
    const f = form(el, 'credential-request-reject');
    set(field(f, /^Reason for rejecting/), 'Not verified by phone');
    await settle(h);
    submit(f);
    const post = await request(http, `${REQS_URL}/cr1/reject`, 'POST', h);
    expect(post.request.body).toEqual({ reason: 'Not verified by phone' });
  });

  it('R15R2_C2_GivenAnotherAdministrator_WhenApproving_ThenPostApprove', async () => {
    const { el, h, http } = await open('/regulated-records/credential-requests/cr1', UADMIN, { [`${REQS_URL}/cr1`]: REQ() });
    button(el, /^Approve$/)!.click();
    const post = await request(http, `${REQS_URL}/cr1/approve`, 'POST', h);
    expect(post.request.body).toEqual({});
    post.flush({ id: 'cr1', status: 'applied' });
    await settle(h);
  });
});

// ================================================================================================ user detail (C5, REC-20)

const USER = (o: Record<string, unknown> = {}) => ({
  id: 'u2', fullName: 'Marcus Lee', email: 'marcus@acme.test', employeeNumber: null, status: 'active', primarySiteId: 's1', timeZone: null, isOperatorDriver: false,
  deactivatedAt: null, deactivationReason: null, mfaEnrolled: true, rowVersion: 2, assignments: [], activeSessions: 1, ...o,
});

describe('Run 15 R2 user detail (C5, REC-20, REC-25)', () => {
  it('R15R2_C5_GivenAnAttestation_WhenUserOpened_ThenMethodDateVerifierAndStatusShow', async () => {
    const { el } = await open('/admin/users/u2', UADMIN, { '/api/v1/users/u2': USER({ identityAttestation: {
      methodCode: 'in_person_photo_id', methodLabel: 'In person, photo ID', verifiedOn: '2027-01-10', verifiedByName: 'Mara Admin', status: 'active' } }) });
    const a = el.querySelector('[data-testid="identity-attestation"]') as HTMLElement;
    expect(a, 'the identity check section').toBeTruthy();
    for (const s of ['In person, photo ID', '2027-01-10', 'Mara Admin', 'Recorded']) expect(text(a), s).toContain(s);
  });

  it('R15R2_C5_GivenNoAttestation_WhenUserOpened_ThenNoneRecorded', async () => {
    const { el } = await open('/admin/users/u2', UADMIN, { '/api/v1/users/u2': USER({ identityAttestation: null }) });
    expect(text(el.querySelector('[data-testid="identity-attestation"]'))).toContain('No identity check is recorded.');
  });

  it('R15R2_REC20_GivenASigner_WhenMfaResetAnswers409CredentialRequestRequired_ThenMessageAndLinkToTheRequestScreen', async () => {
    const { el, h, http } = await open('/admin/users/u2', UADMIN, { '/api/v1/users/u2': USER() });
    button(el, /^Reset MFA|^Reset/)!.click();
    await settle(h);
    const dialog = document.querySelector('ww-confirm') as HTMLElement;
    const reason = dialog.querySelector('textarea, input') as HTMLTextAreaElement;
    set(reason, 'Lost phone');
    await settle(h);
    ([...dialog.querySelectorAll('button')].filter((b) => /reset/i.test(text(b))).pop() as HTMLButtonElement).click();
    await settle(h);
    await refuse(await request(http, '/api/v1/users/u2/mfa-reset', 'POST', h), 409, 'credential_request_required', 'This person holds a signing right: use a credential request.');
    await settle(h);
    const box = el.querySelector('[data-testid="credential-request-needed"]') as HTMLElement;
    expect(box, 'the credential request message').toBeTruthy();
    expect(text(box), 'the server sentence').toContain('This person holds a signing right: use a credential request.');
    const link = box.querySelector('a') as HTMLAnchorElement;
    expect(link.getAttribute('href')).toBe('/regulated-records/credential-requests?targetUserId=u2&kind=second_factor_reset');
  });
});

// ================================================================================================ slot signing (C5, C1, REC-27)

const TYPE = {
  code: 'rr_test_action', name: 'Corrective action (test pack)', regulated: true, levelNow: 'part11', packCode: 'test_pack',
  statuses: [{ code: 'open', label: 'Open', closing: false }, { code: 'closed', label: 'Closed', closing: true }],
  fields: [{ code: 'root_cause', label: 'Root cause', kind: 'text', required: true, scale: null, choices: null }],
};
const RECORD = {
  id: 'pr1', recordTypeCode: TYPE.code, recordTypeName: TYPE.name, siteId: 's1', siteName: 'Plant 1', assetId: null, title: 'RR-4', status: 'open',
  fields: { root_cause: 'worn seal' }, recordVersion: 3, rowVersion: 4, closedAt: null, closedByName: null, sealedRegulated: false, addenda: [], signatures: [],
  updatedAt: '2027-01-18T15:00:00Z',
};
const SLOT = (o: Record<string, unknown>) => ({ slotNo: 1, label: 'Author', meaning: 'authored', meaningLabel: 'Authored', signerMode: 'single', state: 'open', reasonCode: null,
  reason: null, allowOverride: false, signatures: [], ...o });
const PACK = (slots: unknown[]) => ({
  '/api/v1/pack-records/types': [TYPE], '/api/v1/sites': [SITE], '/api/v1/pack-records/pr1': RECORD,
  '/api/v1/pack-records/pr1/signature-slots': { items: slots }, '/api/v1/pack-records/pr1/signatures': { items: [] }, '/api/v1/pack-records/pr1/signatures/pending': { items: [] },
  '/api/v1/pack-records/pr1/signature-policy': { level: 'part11', requires: ['credential', 'second_factor'], componentsRequired: 2, signerName: 'Dana Whitfield', recordVersion: 3, recordTitle: 'RR-4' },
});
const PURL = `/records/pack/${TYPE.code}/pr1`;
const SIGNER = ['pack_records.view', 'pack_records.sign'];

describe('Run 15 R2 slot signing (C5, C1, REC-27)', () => {
  it('R15R2_C5_GivenCallerMaySignFalse_WhenRecordOpened_ThenNoSignActionAndTheTemplatesShow', async () => {
    const { el } = await open(PURL, SIGNER, PACK([
      SLOT({ callerMaySign: true, requiredTemplates: [] }),
      SLOT({ slotNo: 2, label: 'Approver', meaning: 'reviewed', meaningLabel: 'Reviewed', callerMaySign: false, requiredTemplates: ['qa_approver', 'plant_manager'] }),
    ]));
    expect(button(el, /^Sign slot 1$/), 'slot 1 can be signed').toBeTruthy();
    expect(button(el, /^Sign slot 2$/), 'slot 2 cannot').toBeUndefined();
    const row = [...el.querySelectorAll('tr')].find((r) => text(r).includes('Approver'))!;
    expect(text(row)).toContain('You cannot sign this slot');
    expect(text(row)).toContain('qa_approver');
    expect(text(row)).toContain('plant_manager');
  });

  it('R15R2_C1_GivenABadgeSession_WhenSigningIsRefused_ThenTheReadableTextShows', async () => {
    const { el, h, http } = await open(PURL, SIGNER, PACK([SLOT({ callerMaySign: true })]));
    button(el, /^Sign slot 1$/)!.click();
    await settle(h);
    await pump(http, PACK([SLOT({ callerMaySign: true })]), 4);
    await settle(h);
    const f = form(el, 'pack-sign');
    set(field(f, /^Password/), 'not-a-real-password');
    const code = field(f, /code/i);
    if (code) set(code, '123456');
    await settle(h);
    submit(f);
    await refuse(await request(http, '/api/v1/pack-records/pr1/signatures', 'POST', h), 403, 'signature-badge-session-not-allowed', 'raw');
    await settle(h);
    expect(text(form(el, 'pack-sign').querySelector('[role="alert"]'))).toContain('A badge sign-in cannot give this signature.');
  });
});

// ================================================================================================ sign-in must change (C3, F1603)

describe('Run 15 R2 sign-in must change (C3, F1603)', () => {
  it('R15R2_C3_GivenMustChange_WhenSignInAnswersPasswordExpired_ThenTheChangeStepAsksANewPassword', async () => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'sign-in', component: SignInPage }])] });
    const http = TestBed.inject(HttpTestingController);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/sign-in?org=acme');
    (await request(http, '/api/v1/auth/organization')).flush({ name: 'Acme Facilities' });
    (await request(http, '/api/v1/auth/sso/status')).flush({ enabled: false, allowLocalSignin: true, providerName: null });
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    document.cookie = 'XSRF-TOKEN=spec; path=/'; // Run 15 G4 (disclosed amendment, RG-7): the cookie the answered GETs set in a browser; sign-in now checks for it before posting
    set(el.querySelector('#email'), 'marcus@acme.test');
    set(el.querySelector('#password'), 'Old-Pass-123456!');
    submit(el.querySelector('form') as HTMLFormElement);
    (await request(http, '/api/v1/auth/sign-in', 'POST')).flush({ status: 'password_expired', ticket: 't-recall', needsCode: false, reason: 'must_change' });
    await settle(h);
    expect(text(el)).toContain('An administrator asked you to set a new password');
    set(el.querySelector('#np'), 'Harbor-Lantern-Quay-2027!');
    set(el.querySelector('#np2'), 'Harbor-Lantern-Quay-2027!');
    submit(el.querySelector('form') as HTMLFormElement);
    const change = await request(http, '/api/v1/auth/password-expired', 'POST');
    expect(change.request.body).toEqual({ ticket: 't-recall', newPassword: 'Harbor-Lantern-Quay-2027!', code: null });
  });
});
