import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Router, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';

/**
 * Run 9 R3 frontend (QA, red first): the pack record detail (R2 screen 'records/pack/:typeCode/:id') gains the signature slots, the group
 * roster and the slot signing dialog (PEN-20, PEN-21, PEN-22 server half, PEN-26, PEN-27; spec 6 "scr-sig-dialog ... slot label, override
 * reason box when the rule allows it", "pack record detail (signature block with version and algorithm)"). QA readings (the Developer's markup
 * must match or Gate 4 names the difference):
 * - GET /api/v1/pack-records/{id}/signature-slots -> { items: [{ slotNo, label, meaning, meaningLabel, signerMode ('single'|'group'), state
 *   ('open'|'blocked'|'signed'|'complete'), reasonCode, reason, allowOverride, signatures: [...] }] }: a card "Signature slots" lists each slot
 *   with "Slot N", its label, meaning and state label ("Open", "Blocked", "Signed", "Complete") and, when blocked, the server's reason sentence.
 *   An open or blocked slot offers a button labelled "Sign slot N" (pack_records.sign).
 * - The dialog (form data-ww-form="pack-sign") names the slot ("Slot 2 - Reviewer") and asks the factors from
 *   GET /api/v1/pack-records/{id}/signature-policy?slotNo=N (Run 9 R3 (test fix K618): the dialog asks the pack-record policy route)
 *   -> { level, requires, stepUpMode, firstInSession, componentsRequired }:
 *   componentsRequired 2 -> Password and Authenticator code; 1 -> one re-entered component (Password), no code field; never zero fields at Part 11
 *   style. When the slot allows an override and the caller is blocked, an "Override reason" box is shown (never otherwise).
 *   Submit POSTs /api/v1/pack-records/{id}/signatures { slotNo, recordVersion, password, secondFactorCode, overrideReason } with an
 *   X-Client-Operation-Id; refusals show the server sentence.
 * - GET /api/v1/pack-records/{id}/signatures/pending -> { items: [{ slotNo, userId, name, state ('signed'|'pending'), signedAt }] }: a group slot
 *   shows each named person with "Signed" or "Pending".
 * - The signatures table (signature block) shows per signature the slot number, printed name, meaning, record version, the algorithm
 *   "sha256-jcs" and the 12-hex hash prefix (record signature view adds slotNo and hashPrefix).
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


// ------------------------------------------------------------------------------------------------ fixtures (synthetic)

const TYPE = {
  code: 'test_pack_slotted_action', name: 'Slotted action (test pack)', regulated: true, levelNow: 'part11', packCode: 'test_pack',
  statuses: [{ code: 'open', label: 'Open', closing: false }, { code: 'closed', label: 'Closed', closing: true }],
  fields: [{ code: 'root_cause', label: 'Root cause', kind: 'text', required: true, scale: null, choices: null }],
};
const MEETING = {
  code: 'test_pack_safety_meeting', name: 'Safety meeting (test pack)', regulated: false, levelNow: 'simple', packCode: 'test_pack',
  statuses: [{ code: 'open', label: 'Open', closing: false }, { code: 'closed', label: 'Closed', closing: true }],
  fields: [{ code: 'topic', label: 'Topic', kind: 'text', required: true, scale: null, choices: null }],
};
const SIGNED_1 = { id: 'rs1', slotNo: 1, recordVersion: 4, level: 'part11', authMethod: 'credential_and_second_factor', hashAlg: 'sha256-jcs', hashPrefix: '3f9a0c51e2b7',
  meaning: 'authored', meaningLabel: 'Authored', signerName: 'Dana Whitfield', signedAt: '2026-11-16T15:30:00Z', sessionId: 'sess-1', capturedOffline: false, clientTime: null };
const RECORD = (o: Record<string, unknown> = {}) => ({
  id: 'pr1', recordTypeCode: TYPE.code, recordTypeName: TYPE.name, siteId: 's1', siteName: 'Houma Plant', assetId: null, title: 'SA-0001', status: 'open',
  fields: { root_cause: 'worn seal' }, recordVersion: 4, rowVersion: 5, closedAt: null, closedByName: null, sealedRegulated: false, addenda: [], signatures: [SIGNED_1],
  updatedAt: '2026-11-16T15:00:00Z', ...o,
});
const SLOTS = (o: Record<string, unknown>[] = []) => ({ items: [
  { slotNo: 1, label: 'Author', meaning: 'authored', meaningLabel: 'Authored', signerMode: 'single', state: 'signed', reasonCode: null, reason: null, allowOverride: false, signatures: [SIGNED_1] },
  { slotNo: 2, label: 'Reviewer', meaning: 'reviewed', meaningLabel: 'Reviewed', signerMode: 'single', state: 'open', reasonCode: null, reason: null, allowOverride: false, signatures: [] },
  { slotNo: 3, label: 'Approver', meaning: 'approved', meaningLabel: 'Approved', signerMode: 'single', state: 'blocked', reasonCode: 'signature_slot_out_of_order',
    reason: 'Slot 2 (Reviewer, reviewed) must be signed first.', allowOverride: false, signatures: [] },
  ...o] });
const POLICY = (componentsRequired: number, firstInSession = true) => ({
  level: 'part11', requires: componentsRequired === 2 ? ['credential', 'second_factor'] : ['credential'], stepUpMode: componentsRequired === 2 ? 'strict' : 'session_relaxed',
  firstInSession, componentsRequired, meanings: [], subjectMeaning: null,
});
// Run 9 R3 (test fix K618): the dialog asks the pack-record policy route (GET /pack-records/{id}/signature-policy?slotNo=N under pack_records.sign)
const POLICY_URL = '/api/v1/pack-records/pr1/signature-policy';
const BASE = {
  '/api/v1/pack-records/types': [TYPE, MEETING], '/api/v1/sites': [{ id: 's1', name: 'Houma Plant' }],
  '/api/v1/pack-records/pr1': RECORD(), '/api/v1/pack-records/pr1/signatures': { items: [SIGNED_1] }, '/api/v1/pack-records/pr1/signature-slots': SLOTS(),
  '/api/v1/pack-records/pr1/signatures/pending': { items: [] },
  // Run 9 R3 (test fix K618): the dialog asks the pack-record policy route
  [POLICY_URL]: POLICY(2),
};
const SIGNER = ['pack_records.view', 'pack_records.sign'];
const URL1 = '/records/pack/test_pack_slotted_action/pr1';

async function openSlot(n: number, table: Record<string, unknown> = {}) {
  const o = await open(URL1, SIGNER, { ...BASE, ...table });
  const b = button(o.el, new RegExp(`^Sign slot ${n}$`));
  expect(b, `a "Sign slot ${n}" action`).toBeTruthy();
  b!.click();
  await settle(o.h);
  await pump(o.http, { ...BASE, ...table }, 6);
  await settle(o.h);
  return { ...o, f: form(o.el, 'pack-sign') };
}

describe('pack record detail: signature slots (PEN-20; records/pack/:typeCode/:id)', () => {
  it('PACK_SLOTS_PEN20_GivenThreeSlots_WhenOpened_ThenEachSlotLabelMeaningAndStateWithTheBlockedReason', async () => {
    const { el } = await open(URL1, SIGNER, BASE);
    const card = [...el.querySelectorAll('.ww-card, section')].find((c) => /Signature slots/.test(text(c.querySelector('h2, h3'))));
    expect(card, 'a "Signature slots" card').toBeTruthy();
    const s1 = rowWith(card!, 'Author');
    expect(text(s1)).toContain('Signed');
    expect(text(s1)).toContain('Dana Whitfield');
    expect(text(rowWith(card!, 'Reviewer'))).toContain('Open');
    const s3 = rowWith(card!, 'Approver');
    expect(text(s3)).toContain('Blocked');
    expect(text(s3)).toContain('Slot 2 (Reviewer, reviewed) must be signed first.');
  });

  it('PACK_SLOTS_PEN20_GivenViewOnly_WhenOpened_ThenNoSignSlotAction', async () => {
    const { el } = await open(URL1, ['pack_records.view'], BASE);
    expect(text(el)).toContain('Reviewer');
    expect(button(el, /^Sign slot \d+$/)).toBeUndefined();
  });

  it('PACK_SLOTS_PEN20_AC1_GivenOpenSlot_WhenSignedAndRefused409_ThenTheOrderSentenceShown', async () => {
    const { el, h, http, f } = await openSlot(2);
    fill(f, /^Password/, 'not-a-real-password');
    fill(f, /^Authenticator code/, '123456');
    await settle(h);
    button(f, /^Sign$/)!.click();
    await settle(h);
    await fail(http, '/api/v1/pack-records/pr1/signatures', 'POST', h, 409, 'signature_slot_out_of_order', 'Slot 1 (Author, authored) must be signed first.');
    expect(text(el)).toContain('Slot 1 (Author, authored) must be signed first.');
  });

  it('PACK_SLOTS_PEN20_AC2_GivenOpenSlot_WhenSigned_ThenPostsSlotRecordVersionAndFactorsWithOperationId', async () => {
    const { h, http, f } = await openSlot(2);
    expect(text(f)).toContain('Reviewer');
    fill(f, /^Password/, 'not-a-real-password');
    fill(f, /^Authenticator code/, '123456');
    await settle(h);
    button(f, /^Sign$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/pack-records/pr1/signatures', 'POST', h);
    const body = req.request.body as { slotNo: number; recordVersion: number; password: string; secondFactorCode: string };
    expect(Number(body.slotNo)).toBe(2);
    expect(Number(body.recordVersion)).toBe(4);
    expect(body.password).toBe('not-a-real-password');
    expect(body.secondFactorCode).toBe('123456');
    expect(req.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
  });
});

describe('pack record detail: slot signing dialog factors (PEN-21, K523)', () => {
  it('PACK_DIALOG_PEN21_AC1_GivenStrictPolicy_WhenDialogOpened_ThenPasswordAndAuthenticatorCodeAsked', async () => {
    // Run 9 R3 (test fix K618): the dialog asks the pack-record policy route
    const { f } = await openSlot(2, { [POLICY_URL]: POLICY(2) });
    expect(field(f, /^Password/)).not.toBeNull();
    expect(field(f, /^Authenticator code/)).not.toBeNull();
  });

  it('PACK_DIALOG_PEN21_AC2_GivenRelaxedLaterSigning_WhenDialogOpened_ThenOneComponentAndNoCodeField', async () => {
    // Run 9 R3 (test fix K618): the dialog asks the pack-record policy route
    const { f } = await openSlot(2, { [POLICY_URL]: POLICY(1, false) });
    expect(field(f, /^Password/)).not.toBeNull();
    expect(field(f, /^Authenticator code/)).toBeNull();
  });

  it('PACK_DIALOG_PEN21_GivenDialog_WhenOpened_ThenThePolicyIsAskedForThisRecordAndSlot', async () => {
    // Run 9 R3 (test fix K618): the dialog asks the pack-record policy route; the record is in the path, the slot in the query
    const { [POLICY_URL]: _policy, ...noPolicy } = BASE;
    expect(_policy).toBeTruthy();
    const o = await open(URL1, SIGNER, noPolicy);
    button(o.el, /^Sign slot 2$/)!.click();
    await settle(o.h);
    const req = await request(o.http, POLICY_URL, 'GET', o.h);
    expect(path(req.request)).toBe('/api/v1/pack-records/pr1/signature-policy');
    expect(req.request.params.get('slotNo') ?? new URL(req.request.urlWithParams, 'http://x').searchParams.get('slotNo') ?? '').toBe('2');
  });
});

describe('pack record detail: separation override (PEN-26-AC3)', () => {
  const blocked = (allowOverride: boolean) => ({ '/api/v1/pack-records/pr1/signature-slots': SLOTS([
    { slotNo: 4, label: 'Inspector', meaning: 'inspected', meaningLabel: 'Inspected', signerMode: 'single', state: 'blocked', reasonCode: 'procedure_user',
      reason: 'You are authorized on this procedure and cannot sign this inspection.', allowOverride, signatures: [] }]) });

  it('PACK_OVERRIDE_PEN26_AC3_GivenSlotAllowsOverride_WhenBlockedSignerSigns_ThenOverrideReasonAskedAndPosted', async () => {
    const { h, http, f } = await openSlot(4, blocked(true));
    expect(text(f)).toContain('You are authorized on this procedure and cannot sign this inspection.');
    fill(f, /^Override reason/, 'Only qualified inspector on shift');
    fill(f, /^Password/, 'not-a-real-password');
    fill(f, /^Authenticator code/, '123456');
    await settle(h);
    button(f, /^Sign$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/pack-records/pr1/signatures', 'POST', h);
    expect((req.request.body as { overrideReason: string }).overrideReason).toBe('Only qualified inspector on shift');
    expect(Number((req.request.body as { slotNo: number }).slotNo)).toBe(4);
  });

  it('PACK_OVERRIDE_PEN26_AC3_GivenSlotWithoutOverride_WhenBlocked_ThenNoOverrideBoxAndTheReasonShown', async () => {
    const { el } = await open(URL1, SIGNER, { ...BASE, ...blocked(false) });
    expect(text(rowWith(el, 'Inspector'))).toContain('You are authorized on this procedure and cannot sign this inspection.');
    const b = button(el, /^Sign slot 4$/);
    if (b && !b.disabled) {
      b.click();
      await new Promise((r) => setTimeout(r, 0));
    }
    expect(field(el, /^Override reason/)).toBeNull();
    expect(text(el)).not.toContain('Dana Whitfield-Cole'); // the refusal never names another person
  });
});

describe('pack record detail: group acknowledgment roster (PEN-27-AC1/AC2)', () => {
  const URL2 = '/records/pack/test_pack_safety_meeting/pr2';
  const MEET = { ...RECORD({ id: 'pr2', recordTypeCode: MEETING.code, recordTypeName: MEETING.name, title: 'SM-1116', fields: { topic: 'Ladder safety' }, signatures: [] }) };
  const TABLE2 = {
    ...BASE, '/api/v1/pack-records/pr2': MEET, '/api/v1/pack-records/pr2/signatures': { items: [] },
    '/api/v1/pack-records/pr2/signature-slots': { items: [
      { slotNo: 1, label: 'Attendees', meaning: 'acknowledged', meaningLabel: 'Acknowledged', signerMode: 'group', state: 'open', reasonCode: null, reason: null, allowOverride: false, signatures: [] },
      { slotNo: 2, label: 'Supervisor review', meaning: 'reviewed', meaningLabel: 'Reviewed', signerMode: 'single', state: 'blocked', reasonCode: 'signature_slot_out_of_order',
        reason: 'Slot 1 (Attendees, acknowledged) must be signed first.', allowOverride: false, signatures: [] }] },
    '/api/v1/pack-records/pr2/signatures/pending': { items: [
      { slotNo: 1, userId: 'u-dana', name: 'Dana Whitfield', state: 'signed', signedAt: '2026-11-16T12:58:00Z' },
      { slotNo: 1, userId: 'u-eli', name: 'Eli Marsh', state: 'signed', signedAt: '2026-11-16T13:01:00Z' },
      { slotNo: 1, userId: 'u-sam', name: 'Sam Ortega', state: 'pending', signedAt: null }] },
  };

  it('PACK_ROSTER_PEN27_AC2_GivenTwoOfThreeSigned_WhenOpened_ThenEachPersonSignedOrPending', async () => {
    const { el } = await open(URL2, ['pack_records.view'], TABLE2);
    const sam = rowWith(el, 'Sam Ortega');
    expect(sam, 'Sam Ortega on the roster').toBeTruthy();
    expect(text(sam)).toContain('Pending');
    expect(text(rowWith(el, 'Dana Whitfield'))).toContain('Signed');
    expect(text(rowWith(el, 'Eli Marsh'))).toContain('Signed');
    expect(rowWith(el, 'Dana Whitfield')!.querySelector('time')?.getAttribute('datetime')).toBe('2026-11-16T12:58:00Z');
    expect(text(rowWith(el, 'Supervisor review'))).toContain('Slot 1 (Attendees, acknowledged) must be signed first.');
  });
});

describe('pack record detail: signature block (PEN-19-AC7, PEN-22-AC2)', () => {
  it('PACK_SIGBLOCK_PEN19_AC7_GivenRecordSignature_WhenOpened_ThenSlotNameMeaningVersionAlgorithmAndHashPrefix', async () => {
    const { el } = await open(URL1, ['pack_records.view'], BASE);
    const table = [...el.querySelectorAll('table')].find((t) => /Signatures/i.test(t.getAttribute('aria-label') ?? ''));
    expect(table, 'the signatures table').toBeTruthy();
    const row = rowWith(table!, 'Dana Whitfield');
    for (const v of ['Authored', 'sha256-jcs', '3f9a0c51e2b7']) expect(text(row)).toContain(v);
    const headers = [...table!.querySelectorAll('th')].map((x) => text(x));
    expect(headers).toContain('Slot');
    expect(headers.some((x) => /Hash/.test(x))).toBe(true);
  });

  it('PACK_SIGBLOCK_PEN22_AC2_GivenOfflineCapturedSignature_WhenOpened_ThenServerTimeOfRecordAndClaimedCaptureTimeBoth', async () => {
    const offline = { ...SIGNED_1, id: 'rs2', slotNo: 2, signerName: 'Eli Marsh', meaningLabel: 'Reviewed', capturedOffline: true,
      clientTime: '2026-11-16T16:05:00Z', signedAt: '2026-11-16T16:42:00Z', hashPrefix: '9d0e8f7a6b5c' };
    const { el } = await open(URL1, ['pack_records.view'], { ...BASE, '/api/v1/pack-records/pr1': RECORD({ signatures: [SIGNED_1, offline] }),
      '/api/v1/pack-records/pr1/signatures': { items: [SIGNED_1, offline] } });
    const row = rowWith(el, 'Eli Marsh', '9d0e8f7a6b5c');
    expect(row, 'the offline-captured signature row').toBeTruthy();
    const times = [...row!.querySelectorAll('time')].map((t) => t.getAttribute('datetime'));
    expect(times).toContain('2026-11-16T16:42:00Z');
    expect(times).toContain('2026-11-16T16:05:00Z');
    expect(text(row)).toMatch(/Captured offline/i);
  });
});
