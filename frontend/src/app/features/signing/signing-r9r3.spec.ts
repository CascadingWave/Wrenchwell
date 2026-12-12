import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Router, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';
import { MENU } from '../../shell/menu';

/**
 * Run 9 R3 frontend (QA, red first: the screens do not exist yet). Signatures, identity and sign-off, Functional Spec R3 section 6 with the
 * rulings K519-K526 (D33-D36 govern the spec). New screens are reached through the app routes, found at run time by URL (no import of a file
 * that does not exist yet; the calc-r9 / pack-records-r9 pattern): while a route is missing, every test lands on the blank page and fails on its
 * own assertion.
 * Screens of this file and the QA readings (the Developer's markup must match or Gate 4 names the difference):
 * - scr-sig-verify '/audit/signatures/:kind/:id' (kind 'work-order' -> /api/v1/signatures/{id}; kind 'record' -> /api/v1/record-signatures/{id}),
 *   guard needs('audit.view') (D38: verify and as-signed use audit.view). On open: GET .../as-signed -> { signedContent (object | null),
 *   recordVersion, hashAlg, notice }. Button "Verify" -> POST .../verify -> { result, hash, hashAlg, recordVersion, signerName, meaning, signedAt }.
 *   Result labels: verified "Verified", changed_after_signing "Changed after signing", stored_content_altered "Stored content altered",
 *   superseded_stored_only "Superseded (stored content checked)", content_not_stored "Content not stored" (K521: never "Verified" or "Valid").
 *   Tabs "Verification" and "As signed"; the legacy notice reads "As-signed content not stored (signed before Run 9)."
 * - scr-sig-slots '/admin/signing/slots' needs('pack_records.view') (K525): GET /api/v1/signing/slot-rules (array or { items }); read only.
 * - scr-sig-stepup '/admin/signing/step-up' needs('pack_records.administer'): GET|POST /api/v1/signing/step-up-settings { recordTypeCode,
 *   stepUpMode, effectiveFrom, reason } (form data-ww-form="step-up"); draft rows carry the banner "Draft: another administrator must approve";
 *   POST .../{id}/approve; POST .../{id}/withdraw { reason }. Refusals show the server sentence (problem "detail").
 * - Menu items (shell/menu.ts MENU) with the same permission as the guard: '/admin/signing/slots' pack_records.view, '/admin/signing/step-up'
 *   pack_records.administer. The verify screen has no menu item (reached from a signature).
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

// ------------------------------------------------------------------------------------------------ fixtures (synthetic; spec 5)

const AS_SIGNED_RECORD = {
  signatureId: 'rs1', recordVersion: 4, hashAlg: 'sha256-jcs', notice: null,
  signedContent: { schema: 1, recordTypeCode: 'test_pack_slotted_action', recordVersion: 4, status: 'open', fields: { root_cause: 'worn seal' }, slotNo: 1, meaningCode: 'authored',
    meaningLabel: 'Authored', signerName: 'Dana Whitfield', signedAt: '2026-11-16T15:30:00Z' },
};
const AS_SIGNED_LEGACY = { signatureId: 'ws1', recordVersion: null, hashAlg: 'sha256-jcs', signedContent: null, notice: 'As-signed content not stored (signed before Run 9).' };
const VERIFY = (result: string, o: Record<string, unknown> = {}) => ({
  result, hash: '3f9a0c51e2b7d48a6c0e1f2a3b4c5d6e7f8091a2b3c4d5e6f708192a3b4c5d6e', hashAlg: 'sha256-jcs', recordVersion: 4, signerName: 'Dana Whitfield', meaning: 'Authored',
  signedAt: '2026-11-16T15:30:00Z', ...o,
});
const REC_URL = '/audit/signatures/record/rs1';
const WO_URL = '/audit/signatures/work-order/ws1';
const REC_TABLE = { '/api/v1/record-signatures/rs1/as-signed': AS_SIGNED_RECORD };
const WO_TABLE = { '/api/v1/signatures/ws1/as-signed': AS_SIGNED_LEGACY };

async function verifyAs(url: string, table: Record<string, unknown>, api: string, answer: object) {
  const o = await open(url, ['audit.view'], table);
  button(o.el, /^Verify$/)!.click();
  await settle(o.h);
  (await request(o.http, api, 'POST', o.h)).flush(answer);
  await settle(o.h);
  return o;
}

// ================================================================================================ scr-sig-verify (PEN-19, K521)

describe('scr-sig-verify (PEN-19-AC2/AC3/AC4, K521; /audit/signatures/:kind/:id)', () => {
  it('SIG_VERIFY_PEN19_AC2_GivenRecordSignature_WhenVerifiedAndChanged_ThenChangedAfterSigningWithAlgorithmAndVersion', async () => {
    const { el } = await verifyAs(REC_URL, REC_TABLE, '/api/v1/record-signatures/rs1/verify', VERIFY('changed_after_signing'));
    const all = text(el);
    expect(all).toContain('Changed after signing');
    expect(all).not.toMatch(/\bVerified\b/);
    expect(all).toContain('sha256-jcs');
    expect(all).toContain('Dana Whitfield');
    expect(all).toContain('3f9a0c51e2b7'); // the 12-hex hash prefix shown
  });

  it('SIG_VERIFY_PEN19_AC2_GivenUnchangedRecord_WhenVerified_ThenVerifiedLabel', async () => {
    const { el } = await verifyAs(REC_URL, REC_TABLE, '/api/v1/record-signatures/rs1/verify', VERIFY('verified'));
    expect(text(el)).toContain('Verified');
    expect(text(el)).not.toContain('Changed after signing');
  });

  it('SIG_VERIFY_PEN19_AC3_GivenAlteredStoredContent_WhenVerified_ThenStoredContentAlteredNotChanged', async () => {
    const { el } = await verifyAs(REC_URL, REC_TABLE, '/api/v1/record-signatures/rs1/verify', VERIFY('stored_content_altered'));
    expect(text(el)).toContain('Stored content altered');
    expect(text(el)).not.toContain('Changed after signing');
  });

  it('SIG_VERIFY_K521_GivenLegacyWorkOrderSignature_WhenVerified_ThenContentNotStoredNeverVerified', async () => {
    const { el } = await verifyAs(WO_URL, WO_TABLE, '/api/v1/signatures/ws1/verify', VERIFY('content_not_stored', { recordVersion: null }));
    const all = text(el);
    expect(all).toContain('Content not stored');
    expect(all).not.toMatch(/\b(Verified|Valid)\b/);
  });

  it('SIG_VERIFY_PEN19_AC2_GivenRecordSignature_WhenAsSignedTabOpened_ThenSignedFieldValueAndRecordVersionShown', async () => {
    const { el, h } = await open(REC_URL, ['audit.view'], REC_TABLE);
    button(el, /^As signed$/)!.click();
    await settle(h);
    const all = text(el);
    expect(all).toContain('worn seal');
    expect(all).not.toContain('operator error');
    const version = [...el.querySelectorAll('dt, th, .ww-label, label')].find((x) => /Record version/i.test(text(x)));
    expect(version, 'a "Record version" label').toBeTruthy();
    expect(text(version!.nextElementSibling ?? version!.parentElement)).toContain('4');
  });

  it('SIG_VERIFY_PEN19_AC4_GivenLegacyWorkOrderSignature_WhenAsSignedTabOpened_ThenTheNotStoredNotice', async () => {
    const { el, h } = await open(WO_URL, ['audit.view'], WO_TABLE);
    const tab = button(el, /^As signed$/);
    expect(tab, 'the As signed tab').toBeTruthy();
    tab!.click();
    await settle(h);
    expect(text(el)).toContain('As-signed content not stored (signed before Run 9).');
  });

  it('SIG_VERIFY_D38_GivenNoAuditView_WhenOpened_ThenDeniedAndNoSignatureRead', async () => {
    const { el, http, router } = await open(REC_URL, ['pack_records.view', 'pack_records.sign'], REC_TABLE);
    expect(router.url).toBe('/denied');
    expect(text(el)).not.toContain('worn seal');
    http.expectNone((r) => path(r).startsWith('/api/v1/record-signatures/'));
    expect(routeFor(REC_URL)?.route.canActivate?.length ?? 0, 'the screen route exists with a guard').toBeGreaterThan(0);
  });

  it('SIG_VERIFY_GivenVerify_WhenClicked_ThenOnePostAndNoEditOrDeleteOffered', async () => {
    const { el, h, http } = await open(REC_URL, ['audit.view', 'audit.export'], REC_TABLE);
    expect(button(el, /^Verify$/), 'a Verify button').toBeTruthy();
    expect(button(el, /^(Edit|Delete|Re-sign)$/)).toBeUndefined();
    button(el, /^Verify$/)!.click();
    await settle(h);
    expect(http.match((r) => path(r) === '/api/v1/record-signatures/rs1/verify' && r.method === 'POST').length).toBe(1);
  });
});

// ================================================================================================ scr-sig-slots (PEN-20, PEN-26, PEN-27)

const SLOT_RULES = {
  items: [
    { id: 'sr1', recordTypeCode: 'test_pack_slotted_action', recordTypeName: 'Slotted action (test pack)', slotNo: 1, label: 'Author', meaning: 'authored', signerRole: 'completer',
      signerMode: 'single', minSigners: null, excludedSets: [], allowOverride: false, requireIdentityAttestation: false, signOnlyMaxDays: null },
    { id: 'sr2', recordTypeCode: 'test_pack_slotted_action', recordTypeName: 'Slotted action (test pack)', slotNo: 2, label: 'Reviewer', meaning: 'reviewed', signerRole: 'verifier',
      signerMode: 'single', minSigners: null, excludedSets: ['earlier_signer'], allowOverride: true, requireIdentityAttestation: true, signOnlyMaxDays: null },
    { id: 'sr3', recordTypeCode: 'test_pack_extension_request', recordTypeName: 'Extension request (test pack)', slotNo: 2, label: 'Company official', meaning: 'approved',
      signerRole: 'approver', signerMode: 'single', minSigners: null, excludedSets: [], allowOverride: false, requireIdentityAttestation: false, signOnlyMaxDays: 7 },
    { id: 'sr4', recordTypeCode: 'test_pack_safety_meeting', recordTypeName: 'Safety meeting (test pack)', slotNo: 1, label: 'Attendees', meaning: 'acknowledged',
      signerRole: 'acknowledger', signerMode: 'group', minSigners: 2, excludedSets: [], allowOverride: false, requireIdentityAttestation: false, signOnlyMaxDays: null },
  ],
};

describe('scr-sig-slots (PEN-20, PEN-26, PEN-27; /admin/signing/slots, read only)', () => {
  it('SIG_SLOTS_PEN20_GivenRules_WhenOpened_ThenEachSlotWithLabelMeaningRoleModeAndFlags', async () => {
    const { el } = await open('/admin/signing/slots', ['pack_records.view'], { '/api/v1/signing/slot-rules': SLOT_RULES });
    const reviewer = rowWith(el, 'Reviewer');
    expect(reviewer, 'the Reviewer slot row').toBeTruthy();
    for (const v of ['reviewed', 'earlier_signer']) expect(text(reviewer)).toContain(v);
    const official = rowWith(el, 'Company official');
    expect(text(official)).toContain('7'); // the sign-only cap in days
    const group = rowWith(el, 'Attendees');
    expect(text(group)).toMatch(/group/i);
    expect(text(group)).toContain('acknowledged');
    expect(text(el)).toContain('Slotted action (test pack)');
  });

  it('SIG_SLOTS_PEN20_GivenRules_WhenOpened_ThenNoCreateEditOrDelete', async () => {
    const { el } = await open('/admin/signing/slots', ['pack_records.view', 'pack_records.administer'], { '/api/v1/signing/slot-rules': SLOT_RULES });
    expect(text(el)).toContain('Author');
    expect(button(el, /^(New|New slot rule|Add|Edit|Delete|Save)$/)).toBeUndefined();
  });

  it('SIG_SLOTS_K525_GivenNoPackRecordsView_WhenOpened_ThenDenied', async () => {
    const { router, http } = await open('/admin/signing/slots', ['records.view'], { '/api/v1/signing/slot-rules': SLOT_RULES });
    expect(router.url).toBe('/denied');
    http.expectNone((r) => path(r) === '/api/v1/signing/slot-rules');
    expect(routeFor('/admin/signing/slots'), 'the screen route exists').toBeTruthy();
  });
});

// ================================================================================================ scr-sig-stepup (PEN-21, K523)

const SETTINGS = {
  items: [
    { id: 'st1', recordTypeCode: 'test_pack_slotted_action', recordTypeName: 'Slotted action (test pack)', stepUpMode: 'session_relaxed', status: 'draft',
      effectiveFrom: '2026-11-16', reason: 'Long review sessions at the plant', draftedBy: ME, draftedByName: 'Priya Okafor', approvedByName: null, approvedAt: null },
    { id: 'st2', recordTypeCode: 'test_pack_extension_request', recordTypeName: 'Extension request (test pack)', stepUpMode: 'strict', status: 'approved',
      effectiveFrom: '2026-11-01', reason: 'Default kept', draftedBy: 'u-b', draftedByName: 'Ben Ashby', approvedByName: 'Priya Okafor', approvedAt: '2026-11-01T15:00:00Z' },
  ],
};
const STEPUP_TABLE = { '/api/v1/signing/step-up-settings': SETTINGS, '/api/v1/pack-records/types': [
  { code: 'test_pack_slotted_action', name: 'Slotted action (test pack)' }, { code: 'test_pack_extension_request', name: 'Extension request (test pack)' }] };

describe('scr-sig-stepup (PEN-21-AC6, K523; /admin/signing/step-up)', () => {
  it('SIG_STEPUP_PEN21_AC6_GivenDraftRow_WhenOpened_ThenTheDraftBannerAndModeShown', async () => {
    const { el } = await open('/admin/signing/step-up', ['pack_records.view', 'pack_records.administer'], STEPUP_TABLE);
    expect(text(el)).toContain('Draft: another administrator must approve');
    const draft = rowWith(el, 'Slotted action (test pack)');
    expect(text(draft)).toMatch(/relaxed/i);
    const strict = rowWith(el, 'Extension request (test pack)');
    expect(text(strict)).toMatch(/strict/i);
  });

  it('SIG_STEPUP_PEN21_AC6_GivenDraft_WhenSaved_ThenPostsTypeModeDateAndReason', async () => {
    const { el, h, http } = await open('/admin/signing/step-up', ['pack_records.view', 'pack_records.administer'], STEPUP_TABLE);
    const f = form(el, 'step-up');
    choose(f, /^Record type/, /test_pack_extension_request|Extension request/);
    choose(f, /^Mode/, /session_relaxed|relaxed/i);
    fill(f, /^Effective from/, '2026-11-20');
    fill(f, /^Reason/, 'Two-step review at the dock');
    await settle(h);
    button(f, /^(Save draft|Save)$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/signing/step-up-settings', 'POST', h);
    const body = req.request.body as { recordTypeCode: string; stepUpMode: string; effectiveFrom: string; reason: string };
    expect(body.recordTypeCode).toBe('test_pack_extension_request');
    expect(body.stepUpMode).toBe('session_relaxed');
    expect(body.effectiveFrom).toBe('2026-11-20');
    expect(body.reason).toBe('Two-step review at the dock');
  });

  it('SIG_STEPUP_PEN21_AC6_GivenOwnDraft_WhenApproveRefused403_ThenTheServerSentenceShown', async () => {
    const { el, h, http } = await open('/admin/signing/step-up', ['pack_records.view', 'pack_records.administer'], STEPUP_TABLE);
    const draft = rowWith(el, 'Slotted action (test pack)')!;
    const approve = button(draft, /^Approve$/) ?? button(el, /^Approve$/);
    expect(approve, 'an Approve action on the draft').toBeTruthy();
    approve!.click();
    await settle(h);
    await fail(http, '/api/v1/signing/step-up-settings/st1/approve', 'POST', h, 403, 'step_up_same_approver', 'You drafted this setting; another administrator must approve it.');
    expect(text(el)).toContain('You drafted this setting; another administrator must approve it.');
  });

  it('SIG_STEPUP_PEN21_AC6_GivenWorkOrderType_WhenRefused422_ThenStepUpModeNotSupportedShown', async () => {
    const { el, h, http } = await open('/admin/signing/step-up', ['pack_records.view', 'pack_records.administer'], STEPUP_TABLE);
    const f = form(el, 'step-up');
    choose(f, /^Record type/, /test_pack_slotted_action|Slotted action/);
    choose(f, /^Mode/, /session_relaxed|relaxed/i);
    fill(f, /^Effective from/, '2026-11-20');
    fill(f, /^Reason/, 'Try relaxing');
    await settle(h);
    button(f, /^(Save draft|Save)$/)!.click();
    await settle(h);
    await fail(http, '/api/v1/signing/step-up-settings', 'POST', h, 422, 'step_up_mode_not_supported', 'Relaxed step-up is not available for this record type.');
    expect(text(el)).toContain('Relaxed step-up is not available for this record type.');
  });

  it('SIG_STEPUP_PEN21_GivenDraft_WhenWithdrawn_ThenPostsTheReason', async () => {
    const { el, h, http } = await open('/admin/signing/step-up', ['pack_records.view', 'pack_records.administer'], STEPUP_TABLE);
    const draft = rowWith(el, 'Slotted action (test pack)')!;
    (button(draft, /^Withdraw$/) ?? button(el, /^Withdraw$/))!.click();
    await settle(h);
    const f = form(el, 'step-up-withdraw');
    fill(f, /^Reason/, 'Counsel asked to keep strict');
    await settle(h);
    button(f, /^Withdraw$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/signing/step-up-settings/st1/withdraw', 'POST', h);
    expect((req.request.body as { reason: string }).reason).toBe('Counsel asked to keep strict');
  });

  it('SIG_STEPUP_K523_GivenViewOnly_WhenOpened_ThenDenied', async () => {
    const { router } = await open('/admin/signing/step-up', ['pack_records.view'], STEPUP_TABLE);
    expect(router.url).toBe('/denied');
    expect(routeFor('/admin/signing/step-up'), 'the screen route exists').toBeTruthy();
  });
});

// ================================================================================================ menu (spec 6: same permission as the guard)

describe('R3 menu items (spec 6)', () => {
  const items = MENU.flatMap((g) => g.items);
  for (const [route, permission] of [
    ['/admin/signing/slots', 'pack_records.view'],
    ['/admin/signing/step-up', 'pack_records.administer'],
    ['/admin/people/sign-only', 'users.view'],
    ['/records/certifications', 'pack_records.view'],
  ] as const) {
    it(`MENU_R3_${route}_IsListedWith_${permission}`, () => {
      const item = items.find((i) => i.route === route);
      expect(item, `a menu item for ${route}`).toBeTruthy();
      expect(item!.permission).toBe(permission);
    });
  }
});
