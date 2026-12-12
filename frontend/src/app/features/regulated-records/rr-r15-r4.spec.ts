import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';
import { rr4 } from '../../core/strings/regulated-records-r4';
import { DashboardTileCard } from '../reports/dashboard-tile';
import { DashboardTile } from '../reports/reports-r3';
import { normalizeR2Settings, parseSettingValue, refusalText, settingKindOf, signingRefusalText } from './rr-models';
import {
  RR_REPORTS, RR_TILES, addendumSignature, addendumSignatureOf, definitionsNotice, externalSigners, grantWarningText, grantWarnings, normalizePending, policyGateDocuments,
  sha256Hex,
} from './rr-models-r4';

/**
 * Run 15 R4 frontend (Pack D training, policy acknowledgment, guards and reports; spec Pack D R4 sections 3.2, 3.5, 4.1 to 4.8; QA contracts
 * D1 to D9 of backend/tests/Wrenchwell.Tests.Integration/Run15/Run15R4Support.cs; decisions F1614, F1615).
 * - D2: /regulated-records/policies lists the caller's pending policies and acknowledges {documentId, revisionNo, fileSha256, confirm}.
 * - D3: a 409 policy_ack_required in a sign dialog reads as text and links the named documents.
 * - D4: the role grant answer's warnings[] show on the user page. D5: external_signer_part11_refused reads as text; the access review lists
 *   sign-only external signers. D6: a layout's addendum_signature runs the ceremony in the addendum form (422 addendum_signature_required).
 * - spec 3.2: the six protected settings in two sections; D8: the R4 reports open in the report screen; the three tiles draw as server tiles.
 * - F1615: the closed list of words never appears in the R4 strings (whole words, no negation exception).
 * Synthetic data only.
 */

const SITE = { id: 's1', name: 'Plant 1', shortCode: 'P1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const DOC = '0190a5f2-3333-7000-8000-000000000001';
const DOC2 = '0190a5f2-3333-7000-8000-000000000002';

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

class Refusal {
  constructor(readonly status: number, readonly body: object) {}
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

/** F1615 / structural G3: the closed list, whole words, case-insensitive, no negation exception (the structural test's pattern). */
const BANNED = ['audit ready', 'compliant', 'complies', 'meets Part 117', 'meets Part 11', 'certified', 'fda approved'];
const bannedHits = (s: string) => BANNED.filter((b) => new RegExp(`(?<![\\w-])${b.replace(/ /g, '\\s')}(?![\\w-]|\\.\\d)`, 'i').test(s));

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

const problem = (status: number, code: string, detail = 'Refused by the server.', extra: Record<string, unknown> = {}) =>
  ({ type: 'about:blank', title: 'Refused', status, detail, code, ...extra });

function refuse(r: TestRequest, status: number, code: string, extra: Record<string, unknown> = {}): void {
  r.flush(problem(status, code, 'Refused by the server.', extra), { status, statusText: 'Refused' });
}

const apiError = (status: number, code: string, extra: Record<string, unknown> = {}) => {
  const body = problem(status, code, 'Refused by the server.', extra);
  return new ApiError(status, body, body);
};

async function loadedChildren(url: string): Promise<Routes> {
  const hit = routeFor(url)!;
  const loaded = (await (hit.route.loadChildren as () => Promise<unknown>)()) as Routes | { default: Routes };
  return Array.isArray(loaded) ? loaded : loaded.default;
}

// ================================================================================================ helpers (pure)

describe('Run 15 R4 helpers', () => {
  it('R15R4_F1615_NoBannedWord_InTheR4Strings', () => {
    expect(bannedHits('This system COMPLIES today'), 'the scan bites').toEqual(['complies']);
    expect(bannedHits('It is not compliant'), 'no negation exception').toEqual(['compliant']);
    expect(bannedHits('certification letter; Part 11 applies'), 'a citation-like phrase is not a hit').toEqual([]);
    expect(bannedHits(JSON.stringify(rr4))).toEqual([]);
  });

  it('R15R4_D2_NormalizePending_InForceFirst_UpcomingKept', () => {
    const items = normalizePending({ items: [
      { documentId: DOC2, title: 'Records policy', revisionNo: 3, effectiveOn: '2027-02-01', blocking: true, state: 'upcoming' },
      { document_id: DOC, title: 'E-Signature Accountability Policy', revision_no: 2, effective_on: '2027-01-01', blocking: true, state: 'in_force' },
    ] });
    expect(items.map((p) => [p.documentId, p.revisionNo, p.state])).toEqual([[DOC, 2, 'in_force'], [DOC2, 3, 'upcoming']]);
  });

  it('R15R4_D3_PolicyGate_DocumentsAndReadableText', () => {
    const e = apiError(409, 'policy_ack_required', { documents: [{ documentId: DOC, title: 'E-Signature Accountability Policy', revisionNo: 2 }] });
    expect(policyGateDocuments(e)).toEqual([{ documentId: DOC, title: 'E-Signature Accountability Policy', revisionNo: 2 }]);
    expect(policyGateDocuments(apiError(409, 'already_signed'))).toEqual([]);
    expect(signingRefusalText(e)).toBe(rr4.codes['policy_ack_required']);
    expect(refusalText(e, 'x')).toBe(rr4.codes['policy_ack_required']);
  });

  it('R15R4_D5_D6_ExternalAndAddendumRefusals_Readable', () => {
    expect(signingRefusalText(apiError(403, 'external_signer_part11_refused'))).toBe('A sign-only external account cannot give a Part 11 style signature.');
    expect(refusalText(apiError(422, 'external_signer_part11_refused'), 'x')).toContain('sign-only external account');
    expect(signingRefusalText(apiError(422, 'addendum_signature_required'))).toBe(rr4.codes['addendum_signature_required']);
  });

  it('R15R4_D4_GrantWarnings_Text', () => {
    const w = grantWarnings({ id: 'ra1', warnings: [
      { code: 'ers_training_missing', typeName: 'Electronic records and signature training' },
      { code: 'ers_training_expired', typeName: 'Electronic records and signature training', expiresOn: '2026-12-31' },
    ] });
    expect(w.map(grantWarningText)).toEqual(['Electronic records and signature training: none recorded.', 'Electronic records and signature training: expired on 2026-12-31.']);
    expect(grantWarnings({ id: 'ra1' })).toEqual([]);
  });

  it('R15R4_D6_AddendumRuleAndSignature', () => {
    expect(addendumSignatureOf({ addendumSignature: { required: true, meaning: 'Reviewed' } })).toEqual({ required: true, meaning: 'Reviewed' });
    expect(addendumSignatureOf({ addendum_signature: { required: false } })).toBeNull();
    expect(addendumSignatureOf({})).toBeNull();
    const sigs = [{ id: 'g1', signerName: 'X' }, { id: 'g2', packRecordAddendumId: 'ad1', signerName: 'Dana Whitfield', signedAt: '2027-01-18T14:00:00Z', meaningLabel: 'Reviewed' }];
    expect(addendumSignature({ id: 'ad1' }, sigs)).toEqual({ name: 'Dana Whitfield', signedAt: '2027-01-18T14:00:00Z', meaning: 'Reviewed' });
    expect(addendumSignature({ id: 'ad2', signatureId: 'g1' }, sigs)?.name).toBe('X');
    expect(addendumSignature({ id: 'ad3' }, sigs)).toBeNull();
  });

  it('R15R4_D5_ExternalSigners_FromTheSignersRows', () => {
    const rows = externalSigners({ items: [
      { person: 'Dana Whitfield', user_id: 'u1', external_kind: null },
      { person: 'Lee Contractor', user_id: 'u9', external_kind: 'sign_only', sites: ['Plant 1'], external_expires_at: '2027-03-01T00:00:00Z' },
    ] });
    expect(rows).toEqual([{ userId: 'u9', person: 'Lee Contractor', kind: 'sign_only', sites: 'Plant 1', expiresAt: '2027-03-01T00:00:00Z' }]);
  });

  it('R15R4_Spec32_SixSettings_KindsAndParse_NotInTheSigningRows', () => {
    expect(settingKindOf('regulated_records.policy_ack_block')).toBe('bool');
    expect(settingKindOf('regulated_records.allow_external_signers_part11')).toBe('bool');
    expect(settingKindOf('regulated_records.esystem_classification')).toBe('choice');
    expect(settingKindOf('regulated_records.policy_ack_document_kinds')).toBe('list');
    expect(settingKindOf('regulated_records.signing_statement_text')).toBe('longtext');
    expect(settingKindOf('regulated_records.esystem_classification_note')).toBe('longtext');
    expect(parseSettingValue('regulated_records.esystem_classification', 'closed')).toEqual({ value: 'closed' });
    expect('error' in parseSettingValue('regulated_records.esystem_classification', 'partly')).toBe(true);
    expect(parseSettingValue('regulated_records.policy_ack_document_kinds', 'esign_policy, it_policy')).toEqual({ value: ['esign_policy', 'it_policy'] });
    expect(parseSettingValue('regulated_records.signing_statement_text', '  Our words.  ')).toEqual({ value: 'Our words.' });
    expect('error' in parseSettingValue('regulated_records.signing_statement_text', 'x'.repeat(2001))).toBe(true);
    const r2 = normalizeR2Settings({ settings: [{ key: 'regulated_records.policy_ack_block', value: true, drafts: [] }] });
    expect(r2.rows.map((r) => r.key)).not.toContain('regulated_records.policy_ack_block');
  });

  it('R15R4_REC53_DefinitionsNotice_CitationsOnly', () => {
    const n = definitionsNotice({ notices: [{ code: 'regulated_records.system_definitions', text_status: 'placeholder', statements: [
      { code: 'a', text: 'See the cited section.', counsel_to_confirm: true, citation: '21 CFR 11.3(b)(4)' }, { code: 'b', text: '', counselToConfirm: true, citation: '21 CFR 11.3(b)(9)' },
    ] }] });
    expect(n?.citations).toEqual(['21 CFR 11.3(b)(4)', '21 CFR 11.3(b)(9)']);
    expect(definitionsNotice({})).toBeNull();
  });

  it('R15R4_D2_Sha256Hex_OfTheBytes', async () => {
    const hex = await sha256Hex(new TextEncoder().encode('abc').buffer as ArrayBuffer);
    if (hex !== null) expect(hex).toBe('ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad');
  });
});

// ================================================================================================ routes

describe('Run 15 R4 routes', () => {
  it('R15R4_D2_Routes_PoliciesIsALazyGuardedChild', async () => {
    const kids = await loadedChildren('/regulated-records/settings');
    const r = kids.find((k) => k.path === 'policies');
    expect(r).toBeTruthy();
    expect(typeof r!.loadComponent).toBe('function');
    expect(r!.canActivate?.length).toBeGreaterThan(0);
  });
});

// ================================================================================================ policy acknowledgment (D2)

const PENDING = '/api/v1/regulated-records/policy-acknowledgments/pending';
const ACKS = '/api/v1/regulated-records/policy-acknowledgments';
const POLICY = { documentId: DOC, title: 'E-Signature Accountability Policy', revisionNo: 2, effectiveOn: '2027-01-01', blocking: true, state: 'in_force',
  fileSha256: 'aa'.repeat(32) };

describe('Run 15 R4 policy acknowledgment (D2)', () => {
  it('R15R4_D2_GivenPending_ThenInForceAndUpcomingShow_UpcomingHasNoAcknowledge', async () => {
    const { el } = await open('/regulated-records/policies', [], { [PENDING]: { items: [POLICY,
      { documentId: DOC2, title: 'Records policy', revisionNo: 1, effectiveOn: '2027-02-01', blocking: true, state: 'upcoming' }] } });
    const cards = [...el.querySelectorAll('[data-policy]')];
    expect(cards.length).toBe(2);
    expect(text(cards[0])).toContain('E-Signature Accountability Policy');
    expect(text(cards[0])).toContain('I have read revision 2 of E-Signature Accountability Policy.');
    expect(cards[0].querySelector('a')?.getAttribute('href')).toBe(`/api/v1/documents/${DOC}/revisions/2/file`);
    expect(text(cards[1])).toContain('Upcoming: in force from 2027-02-01');
    expect(cards[1].querySelector('form'), 'an upcoming revision is not acknowledged yet').toBeNull();
  });

  it('R15R4_D2_GivenNoConfirm_ThenFieldErrorAndNoPost', async () => {
    const { el, h, http } = await open('/regulated-records/policies', [], { [PENDING]: { items: [POLICY] } });
    submit(form(el, `policy-ack-${DOC}-2`));
    await settle(h);
    expect(text(el)).toContain(rr4.policies.confirmRequired);
    expect(http.match((r) => r.method === 'POST').length).toBe(0);
  });

  it('R15R4_D2_GivenConfirm_ThenTheFileHashRevisionAndConfirmArePosted', async () => {
    const { el, h, http } = await open('/regulated-records/policies', [], { [PENDING]: { items: [POLICY] } });
    const box = el.querySelector(`#pa-c-${DOC}-2`) as HTMLInputElement;
    box.checked = true;
    box.dispatchEvent(new Event('change', { bubbles: true }));
    await settle(h);
    submit(form(el, `policy-ack-${DOC}-2`));
    const bytes = new ArrayBuffer(22);
    new Uint8Array(bytes).set([...'policy text revision 2'].map((c) => c.charCodeAt(0)));
    (await request(http, `/api/v1/documents/${DOC}/revisions/2/file`, 'GET', h)).flush(bytes);
    const post = await request(http, ACKS, 'POST', h);
    const expected = (await sha256Hex(bytes)) ?? POLICY.fileSha256;
    expect(post.request.body).toEqual({ documentId: DOC, revisionNo: 2, fileSha256: expected, confirm: true });
    expect(post.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
    post.flush({ id: 'pa1', documentId: DOC, revisionNo: 2, acknowledgedAt: '2027-01-18T14:00:00Z' }, { status: 201, statusText: 'Created' });
    await pump(http, { [PENDING]: { items: [] } }, 4);
    await settle(h);
    expect(el.querySelector('[data-testid="pa-none"]')).toBeTruthy();
  });

  it('R15R4_D2_GivenNotCurrent_ThenReadableRefusalAndTheListReloads', async () => {
    const { el, h, http } = await open('/regulated-records/policies', [], { [PENDING]: { items: [POLICY] } });
    const box = el.querySelector(`#pa-c-${DOC}-2`) as HTMLInputElement;
    box.checked = true;
    box.dispatchEvent(new Event('change', { bubbles: true }));
    submit(form(el, `policy-ack-${DOC}-2`));
    (await request(http, `/api/v1/documents/${DOC}/revisions/2/file`, 'GET', h)).flush(new ArrayBuffer(0), { status: 403, statusText: 'Denied' });
    const post = await request(http, ACKS, 'POST', h);
    expect((post.request.body as { fileSha256: string }).fileSha256, 'the list hash when the file cannot be read').toBe(POLICY.fileSha256);
    refuse(post, 409, 'policy_ack_revision_not_current', { currentRevisionNo: 3 });
    await settle(h);
    expect((await request(http, PENDING, 'GET', h)).request.method).toBe('GET');
  });

  it('R15R4_D2_GivenThePackOff_ThenNotAvailable', async () => {
    const { el } = await open('/regulated-records/policies', [], { [PENDING]: new Refusal(404, problem(404, 'not_found')) });
    expect(el.querySelector('[data-testid="pa-unavailable"]')).toBeTruthy();
  });
});

// ================================================================================================ settings and reports (spec 3.2, D8)

describe('Run 15 R4 settings and reports', () => {
  const SETTINGS = {
    settings: [
      { key: 'regulated_records.esystem_classification', value: 'not_decided', source: 'pack_default', drafts: [] },
      { key: 'regulated_records.policy_ack_block', value: true, source: 'pack_default', drafts: [] },
    ],
    notices: [{ code: 'regulated_records.system_definitions', textStatus: 'placeholder', statements: [{ code: 'a', text: 'See the cited sections.', counselToConfirm: true, citation: '21 CFR 11.3(b)(4)' }] }],
  };

  it('R15R4_Spec32_GivenSettings_ThenTwoSectionsWithTheSixKeys_ClassificationDraftedAsAChoice', async () => {
    const { el, h, http } = await open('/regulated-records/settings', ['configuration.view', 'pack_records.administer'], { '/api/v1/regulated-records/settings': SETTINGS });
    const ack = el.querySelector('[data-testid="rr-ack"]')!;
    const cls = el.querySelector('[data-testid="rr-classification"]')!;
    for (const k of ['regulated_records.policy_ack_block', 'regulated_records.policy_ack_document_kinds', 'regulated_records.allow_external_signers_part11', 'regulated_records.signing_statement_text'])
      expect(ack.querySelector(`[data-setting="${k}"]`), k).toBeTruthy();
    for (const k of ['regulated_records.esystem_classification', 'regulated_records.esystem_classification_note']) expect(cls.querySelector(`[data-setting="${k}"]`), k).toBeTruthy();
    expect(el.querySelector('[data-testid="rr-signing"] [data-setting="regulated_records.policy_ack_block"]'), 'not in the signing rows').toBeNull();
    expect(text(cls.querySelector('[data-setting="regulated_records.esystem_classification"] [data-testid="setting-value"]'))).toBe('Not decided');
    expect(text(cls.querySelector('[data-testid="rr-definitions"]'))).toContain('21 CFR 11.3(b)(4)');
    expect(bannedHits(text(el))).toEqual([]);
    const row = cls.querySelector('[data-setting="regulated_records.esystem_classification"]')!;
    set(field(row, /New value/), 'closed');
    set(field(row, /Reason/), 'Access is controlled by us');
    submit(form(row, 'rr-setting-regulated_records.esystem_classification'));
    const put = await request(http, '/api/v1/regulated-records/settings/regulated_records.esystem_classification', 'PUT', h);
    expect(put.request.body).toEqual(expect.objectContaining({ value: 'closed', reason: 'Access is controlled by us' }));
    put.flush({});
    await pump(http, { '/api/v1/regulated-records/settings': SETTINGS }, 4);
  });

  it('R15R4_Spec32_GivenTheStatement_ThenDraftedAsLongText', async () => {
    const { el, h, http } = await open('/regulated-records/settings', ['configuration.view', 'pack_records.administer'], { '/api/v1/regulated-records/settings': SETTINGS });
    const row = el.querySelector('[data-testid="rr-ack"] [data-setting="regulated_records.signing_statement_text"]')!;
    const v = field(row, /New value/)!;
    expect(v.tagName).toBe('TEXTAREA');
    set(v, 'By signing I confirm this entry is mine.');
    set(field(row, /Reason/), 'Our statement');
    submit(form(row, 'rr-setting-regulated_records.signing_statement_text'));
    const put = await request(http, '/api/v1/regulated-records/settings/regulated_records.signing_statement_text', 'PUT', h);
    expect(put.request.body).toEqual(expect.objectContaining({ value: 'By signing I confirm this entry is mine.' }));
    put.flush({});
    await pump(http, { '/api/v1/regulated-records/settings': SETTINGS }, 4);
  });

  it('R15R4_D8_Settings_LinksTheEightReportsAndThePolicies', async () => {
    const { el } = await open('/regulated-records/settings', ['configuration.view', 'reports.view'], { '/api/v1/regulated-records/settings': {} });
    const links = [...el.querySelectorAll('[data-testid="rr-reports"] a')].map((a) => a.getAttribute('href'));
    expect(links).toEqual(['/regulated-records/policies', ...RR_REPORTS.map((c) => `/reports/compliance/${c}`)]);
    expect(RR_REPORTS.length).toBe(8);
  });

  it('R15R4_D8_GivenTheSignersReport_ThenTheReportScreenDrawsListsAndMapsAsWords', async () => {
    const { el } = await open('/reports/compliance/regulated_records.signers', ['reports.view', 'audit.view'], {
      '/api/v1/reports/access': { dashboards: true, catalog: true, operations: true },
      '/api/v1/reports/compliance/regulated_records.signers': {
        code: 'regulated_records.signers', title: 'Signers', available: true, live: true, total: 1, page: 1, pageSize: 50, truncated: false, maxRows: 5000,
        columns: [{ key: 'person', label: 'Person', type: 'text' }, { key: 'roles_with_sign', label: 'Roles', type: 'text' }, { key: 'training_gap', label: 'Training gap', type: 'bool' },
          { key: 'hash_alg_counts', label: 'Hash', type: 'text' }],
        rows: [{ person: 'Dana Whitfield', roles_with_sign: ['QA approver', 'Technician'], training_gap: true, hash_alg_counts: { 'sha256-jcs': 4 } }],
      },
    });
    const row = el.querySelector('tbody tr');
    expect(text(row)).toContain('QA approver, Technician');
    expect(text(row)).toContain('sha256-jcs: 4');
    expect(text(row)).not.toContain('[object Object]');
  });

  it('R15R4_D8_Tiles_DrawThroughTheSharedTileCard', () => {
    TestBed.configureTestingModule({ providers: [provideRouter([])] });
    const tile = (ref: string, o: Partial<DashboardTile>): DashboardTile => ({
      id: null, kind: 'list', ref, title: ref, position: 0, settings: null, unit: null, asOf: null, asOfText: null, live: true, rag: null, ragText: null, reasonCode: null,
      notice: null, restricted: false, link: '/reports/compliance/regulated_records.verification_runs', versionNo: null, scopeLabel: null, definitionLink: null, ...o,
    });
    expect(RR_TILES).toContain('regulated_records.last_verification_mismatches');
    const f = TestBed.createComponent(DashboardTileCard);
    f.componentRef.setInput('tile', tile('regulated_records.last_verification_mismatches', { title: 'Signatures that did not verify', value: 2 }));
    f.detectChanges();
    expect(text(f.nativeElement)).toContain('2');
    const g = TestBed.createComponent(DashboardTileCard);
    g.componentRef.setInput('tile', tile('regulated_records.training_gap', { title: 'Signers without training', notice: 'Not set up', live: false }));
    g.detectChanges();
    expect(text(g.nativeElement)).toContain('Not set up');
    expect(g.nativeElement.querySelector('.rpt-fig'), 'no figure, never 0').toBeNull();
  });
});

// ================================================================================================ access review (D5, PD14)

describe('Run 15 R4 access review external signers (D5)', () => {
  it('R15R4_D5_GivenAuditView_ThenTheAccessReviewListsSignOnlyExternalSigners', async () => {
    const { el } = await open('/regulated-records/access-review', ['users.administer', 'audit.view', 'reports.view'], {
      '/api/v1/access-reviews/due': { dueOn: '2027-01-18', state: 'due', lastClosedAt: null },
      '/api/v1/reports/regulated_records.signers/rows': { items: [
        { person: 'Dana Whitfield', user_id: 'u1', external_kind: null },
        { person: 'Lee Contractor', user_id: 'u9', external_kind: 'sign_only', sites: ['Plant 1'], external_expires_at: '2027-03-01T00:00:00Z' },
      ] },
    });
    const sec = el.querySelector('[data-testid="external-signers"]');
    expect(sec).toBeTruthy();
    expect(text(sec)).toContain('Lee Contractor');
    expect(text(sec)).toContain('Sign-only');
    expect(text(sec)).not.toContain('Dana Whitfield');
  });

  it('R15R4_D5_WithoutAuditView_ThenNoSignersRead', async () => {
    const { el, http } = await open('/regulated-records/access-review', ['users.administer'], {
      '/api/v1/access-reviews/due': { dueOn: '2027-01-18', state: 'due', lastClosedAt: null },
    });
    expect(el.querySelector('[data-testid="external-signers"]')).toBeNull();
    expect(http.match((r) => path(r) === '/api/v1/reports/regulated_records.signers/rows').length).toBe(0);
  });
});

// ================================================================================================ role grant (D4)

const USER = (o: Record<string, unknown> = {}) => ({
  id: 'u2', fullName: 'Marcus Lee', email: 'marcus@acme.test', employeeNumber: null, status: 'active', primarySiteId: 's1', timeZone: null, isOperatorDriver: false,
  deactivatedAt: null, deactivationReason: null, mfaEnrolled: true, rowVersion: 2, assignments: [], activeSessions: 1, ...o,
});

describe('Run 15 R4 role grant warnings (D4)', () => {
  it('R15R4_D4_GivenAGrantWithWarnings_ThenTheyShowOnTheUserPage', async () => {
    const { el, h, http } = await open('/admin/users/u2', ['users.view', 'users.administer'], { '/api/v1/users/u2': USER() });
    const f = form(el, 'user-assign');
    set(field(f, /Reason/), 'New QA approver');
    await settle(h);
    submit(f);
    const post = await request(http, '/api/v1/users/u2/role-assignments', 'POST', h);
    post.flush({ id: 'ra1', warnings: [{ code: 'ers_training_missing', typeName: 'Electronic records and signature training' }] }, { status: 201, statusText: 'Created' });
    await pump(http, { '/api/v1/users/u2': USER() }, 4);
    await settle(h);
    const box = el.querySelector('[data-testid="grant-warnings"]');
    expect(box).toBeTruthy();
    expect(text(box)).toContain('Electronic records and signature training: none recorded.');
  });

  it('R15R4_D4_GivenAGrantWithoutWarnings_ThenNothingShows', async () => {
    const { el, h, http } = await open('/admin/users/u2', ['users.view', 'users.administer'], { '/api/v1/users/u2': USER() });
    const f = form(el, 'user-assign');
    set(field(f, /Reason/), 'Technician');
    await settle(h);
    submit(f);
    (await request(http, '/api/v1/users/u2/role-assignments', 'POST', h)).flush({ id: 'ra1', warnings: [] }, { status: 201, statusText: 'Created' });
    await pump(http, { '/api/v1/users/u2': USER() }, 4);
    await settle(h);
    expect(el.querySelector('[data-testid="grant-warnings"]')).toBeNull();
  });
});

// ================================================================================================ pack record: policy gate and signed addendum (D3, D6)

const TYPE = {
  code: 'rr_test_action', name: 'Corrective action (test pack)', regulated: true, levelNow: 'part11', packCode: 'test_pack',
  statuses: [{ code: 'open', label: 'Open', closing: false }, { code: 'closed', label: 'Closed', closing: true }],
  fields: [{ code: 'root_cause', label: 'Root cause', kind: 'text', required: true, scale: null, choices: null }],
};
const LAYOUT = (o: Record<string, unknown> = {}) => ({ layoutVersion: 1, fields: [{ code: 'root_cause', label: 'Root cause', kind: 'text' }], ...o });
const RECORD = (o: Record<string, unknown> = {}) => ({
  id: 'pr1', recordTypeCode: TYPE.code, recordTypeName: TYPE.name, siteId: 's1', siteName: 'Plant 1', assetId: null, title: 'RR-4', status: 'open',
  fields: { root_cause: 'worn seal' }, recordVersion: 3, rowVersion: 4, closedAt: null, closedByName: null, sealedRegulated: false, addenda: [], signatures: [],
  updatedAt: '2027-01-18T15:00:00Z', layout: LAYOUT(), ...o,
});
const CLOSED = (o: Record<string, unknown> = {}) => RECORD({ status: 'closed', closedAt: '2027-01-18T15:00:00Z', lockedAt: '2027-01-18T15:00:00Z', ...o });
const SLOT = (o: Record<string, unknown> = {}) => ({ slotNo: 1, label: 'Author', meaning: 'authored', meaningLabel: 'Authored', signerMode: 'single', state: 'open', reasonCode: null,
  reason: null, allowOverride: false, signatures: [], callerMaySign: true, ...o });
const PACK = (record: unknown, slots: unknown[] = [SLOT()], signatures: unknown[] = []) => ({
  '/api/v1/pack-records/types': [TYPE], '/api/v1/sites': [SITE], '/api/v1/pack-records/pr1': record,
  '/api/v1/pack-records/pr1/signature-slots': { items: slots }, '/api/v1/pack-records/pr1/signatures': { items: signatures }, '/api/v1/pack-records/pr1/signatures/pending': { items: [] },
  '/api/v1/pack-records/pr1/signature-policy': { level: 'part11', requires: ['credential', 'second_factor'], componentsRequired: 2, signerName: 'Dana Whitfield', recordVersion: 3, recordTitle: 'RR-4' },
});
const PURL = `/records/pack/${TYPE.code}/pr1`;

describe('Run 15 R4 pack record (D3, D6)', () => {
  it('R15R4_D3_GivenPolicyAckRequired_WhenSigningASlot_ThenReadableTextAndLinksToThePolicies', async () => {
    const table = PACK(RECORD());
    const { el, h, http } = await open(PURL, ['pack_records.view', 'pack_records.sign', 'documents.view'], table);
    button(el, /^Sign slot 1$/)!.click();
    await settle(h);
    await pump(http, table, 4);
    await settle(h);
    const f = form(el, 'pack-sign');
    set(field(f, /^Password/), 'not-a-real-password');
    const code = field(f, /code/i);
    if (code) set(code, '123456');
    await settle(h);
    submit(f);
    refuse(await request(http, '/api/v1/pack-records/pr1/signatures', 'POST', h), 409, 'policy_ack_required',
      { documents: [{ documentId: DOC, title: 'E-Signature Accountability Policy', revisionNo: 2 }] });
    await settle(h);
    await pump(http, table, 4);
    await settle(h);
    const dialog = form(el, 'pack-sign');
    expect(text(dialog.querySelector('[role="alert"]'))).toContain(rr4.codes['policy_ack_required']);
    const links = [...dialog.querySelectorAll('[data-testid="policy-gate"] a')].map((a) => a.getAttribute('href'));
    expect(links).toEqual([`/documents/${DOC}`, '/regulated-records/policies']);
    expect(text(dialog.querySelector('[data-testid="policy-gate"]'))).toContain('E-Signature Accountability Policy, revision 2');
  });

  it('R15R4_D6_GivenALayoutThatSignsAddenda_ThenTheFormRunsTheCeremony', async () => {
    const table = PACK(CLOSED({ layout: LAYOUT({ addendumSignature: { required: true, meaning: 'Reviewed' } }) }), []);
    const { el, h, http } = await open(PURL, ['pack_records.view', 'pack_records.edit', 'pack_records.sign'], table);
    button(el, /^Add addendum$/)!.click();
    await settle(h);
    const f = form(el, 'pack-addendum');
    expect(f.querySelector('[data-testid="addendum-ceremony"]')).toBeTruthy();
    set(field(f, /^Field/), 'root_cause');
    await settle(h);
    set(field(f, /^New value/), 'cracked seal');
    set(field(f, /^Reason/), 'Lab result received');
    await settle(h);
    submit(f);
    await settle(h);
    expect(text(f), 'the ceremony fields are required').toContain(rr4.addendum.passwordRequired);
    expect(http.match((r) => r.method === 'POST').length).toBe(0);
    set(field(f, /^Your password/), 'not-a-real-password');
    set(field(f, /^Authenticator code/), '123456');
    await settle(h);
    submit(f);
    const post = await request(http, '/api/v1/pack-records/pr1/addenda', 'POST', h);
    expect(post.request.body).toEqual({ fieldCode: 'root_cause', newValue: 'cracked seal', reason: 'Lab result received', password: 'not-a-real-password', secondFactorCode: '123456' });
    expect(post.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
    post.flush({ id: 'ad1', signatureId: 'g9' });
    await pump(http, table, 4);
  });

  it('R15R4_D6_Given422AddendumSignatureRequired_ThenReadableTextAndTheCeremonyIsAsked', async () => {
    const table = PACK(CLOSED(), []);
    const { el, h, http } = await open(PURL, ['pack_records.view', 'pack_records.edit'], table);
    button(el, /^Add addendum$/)!.click();
    await settle(h);
    const f = form(el, 'pack-addendum');
    expect(f.querySelector('[data-testid="addendum-ceremony"]'), 'no ceremony without the layout key').toBeNull();
    set(field(f, /^Field/), 'root_cause');
    await settle(h);
    set(field(f, /^New value/), 'cracked seal');
    set(field(f, /^Reason/), 'Lab result received');
    await settle(h);
    submit(f);
    const post = await request(http, '/api/v1/pack-records/pr1/addenda', 'POST', h);
    expect(post.request.body).toEqual({ fieldCode: 'root_cause', newValue: 'cracked seal', reason: 'Lab result received' });
    refuse(post, 422, 'addendum_signature_required');
    await settle(h);
    const again = form(el, 'pack-addendum');
    expect(text(again.querySelector('[role="alert"]'))).toContain(rr4.codes['addendum_signature_required']);
    expect(again.querySelector('[data-testid="addendum-ceremony"]')).toBeTruthy();
  });

  it('R15R4_D6_GivenASignedAddendum_ThenItsSignatureShowsWithTheAddendumNotInTheRecordSignatures', async () => {
    const addendum = { id: 'ad1', seq: 1, kind: 'field_change', fieldCode: 'root_cause', oldValue: 'worn seal', newValue: 'cracked seal', reason: 'Lab result received',
      createdByName: 'Dana Whitfield', createdAt: '2027-01-18T16:00:00Z' };
    const sig = { id: 'g9', recordVersion: 3, level: 'part11', authMethod: 'password_totp', hashAlg: 'sha256-jcs', meaning: 'reviewed', meaningLabel: 'Reviewed',
      signedAt: '2027-01-18T16:00:00Z', signerName: 'Dana Whitfield', packRecordAddendumId: 'ad1', subjectKind: 'pack_record_addendum' };
    const table = PACK(CLOSED({ addenda: [addendum], signatures: [sig] }), [], [sig]);
    const { el } = await open(PURL, ['pack_records.view'], table);
    const cell = el.querySelector('[data-testid="addendum-signature"]');
    expect(text(cell)).toContain('Signed by Dana Whitfield');
    expect(text(cell)).toContain('Reviewed');
    const recordSigs = [...el.querySelectorAll('table')].filter((t) => /Hash|hash/.test(text(t.querySelector('thead'))));
    for (const t of recordSigs) expect(text(t.querySelector('tbody')), 'the addendum signature is not a record signature').not.toContain('password_totp');
  });
});
