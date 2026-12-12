import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';
import { PackSwitchesPage } from '../config/packs';

/**
 * Run 15 R1 frontend (Pack D signature foundation; spec R1 sections 4.1, 4.2, 4.5, 4.6, 4.11 and 11), written red first.
 * - REC-08 / REC-09: the record-level Sign dialog reads GET /pack-records/{id}/signature-policy; the meaning is a select of its active
 *   meanings [{code, label}]; the signer's name ("will be recorded"), the record version, title, content summary and the statement (only when
 *   the policy answers one) are shown before the password field. The slot dialog shows the same lines from its slot policy.
 * - REC-07: the print page lists every signature of signatures[] (slot order), and keeps the single signer of an older answer.
 * - REC-01: the lazy route /regulated-records/settings (loadComponent under a lazy parent; nothing in the main bundle) renders the settings read;
 *   a 404 shows the not-available state.
 * - REC-04: the switch-off reason dialog shows the offStatements of GET /packs/{id}/switch-blockers before its confirm button.
 * Synthetic data only.
 */

const SITE = { id: 's1', name: 'Plant 1', shortCode: 'P1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Dana Whitfield', email: 'dana@acme.test' },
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

function form(root: ParentNode, key: string): HTMLFormElement {
  const f = root.querySelector(`form[data-ww-form="${key}"]`) ?? document.querySelector(`form[data-ww-form="${key}"]`);
  if (!f) throw new Error(`no form ${key}`);
  return f as HTMLFormElement;
}

/** True when `a` comes before `b` in document order. */
const before = (a: Node, b: Node) => !!(a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING);

@Component({ template: '' })
class Blank {}

/** The app route that loads code whose full path pattern covers `url` (a loadChildren parent that is a prefix, or a loadComponent route). */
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
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

// ------------------------------------------------------------------------------------------------ fixtures

const TYPE = {
  code: 'rr_test_action', name: 'Corrective action (test pack)', regulated: true, levelNow: 'simple', packCode: 'test_pack',
  statuses: [{ code: 'open', label: 'Open', closing: false }, { code: 'closed', label: 'Closed', closing: true }],
  fields: [{ code: 'root_cause', label: 'Root cause', kind: 'text', required: true, scale: null, choices: null }],
};
const RECORD = {
  id: 'pr1', recordTypeCode: TYPE.code, recordTypeName: TYPE.name, siteId: 's1', siteName: 'Plant 1', assetId: null, title: 'RR-4', status: 'open',
  fields: { root_cause: 'worn seal on line 2' }, recordVersion: 3, rowVersion: 4, closedAt: null, closedByName: null, sealedRegulated: false, addenda: [], signatures: [],
  updatedAt: '2027-01-18T15:00:00Z',
};
const STATEMENT = { code: 'rr_signing_statement', version: 2, text: 'I have reviewed this record and my signature is binding.' };
const POLICY = (o: Record<string, unknown> = {}) => ({
  level: 'simple', requires: ['credential'], componentsRequired: 1, stepUpMode: 'session_relaxed', firstInSession: false,
  signerName: 'Dana Whitfield', recordVersion: 3, recordTitle: 'RR-4',
  contentSummary: { recordTypeLabel: 'Corrective action (test pack)', status: 'open', statusLabel: 'Open', fieldCount: 1, entryCount: 2 },
  statement: STATEMENT,
  meanings: [{ code: 'authored', label: 'Authored' }, { code: 'approved', label: 'Approved' }],
  ...o,
});
const POLICY_URL = '/api/v1/pack-records/pr1/signature-policy';
const URL1 = `/records/pack/${TYPE.code}/pr1`;
const SIGNER = ['pack_records.view', 'pack_records.sign'];
const LEGACY = (policy: unknown) => ({
  '/api/v1/pack-records/types': [TYPE], '/api/v1/sites': [SITE], '/api/v1/pack-records/pr1': RECORD,
  '/api/v1/pack-records/pr1/signature-slots': { items: [] }, '/api/v1/pack-records/pr1/signatures': { items: [] }, '/api/v1/pack-records/pr1/signatures/pending': { items: [] },
  [POLICY_URL]: policy,
});
const SLOTTED = (policy: unknown) => ({
  ...LEGACY(policy),
  '/api/v1/pack-records/pr1/signature-slots': { items: [
    { slotNo: 1, label: 'Author', meaning: 'authored', meaningLabel: 'Authored', signerMode: 'single', state: 'open', reasonCode: null, reason: null, allowOverride: false, signatures: [] },
  ] },
});

async function openRecordSign(policy: unknown) {
  const o = await open(URL1, SIGNER, LEGACY(policy));
  const b = button(o.el, /^Sign$/);
  expect(b, 'the record-level Sign action').toBeTruthy();
  b!.click();
  await settle(o.h);
  await pump(o.http, LEGACY(policy), 6);
  await settle(o.h);
  return { ...o, f: form(o.el, 'pack-sign') };
}

async function openSlotSign(policy: unknown) {
  const o = await open(URL1, SIGNER, SLOTTED(policy));
  const b = button(o.el, /^Sign slot 1$/);
  expect(b, 'the slot action').toBeTruthy();
  b!.click();
  await settle(o.h);
  await pump(o.http, SLOTTED(policy), 6);
  await settle(o.h);
  return { ...o, f: form(o.el, 'pack-sign') };
}

// ================================================================================================ REC-08 / REC-09 signing dialogs

describe('Run 15 R1 signing dialog (REC-08, REC-09)', () => {
  it('R15_REC09_AC1_GivenRecordPolicy_WhenSignOpened_ThenNameVersionTitleSummaryStatementBeforePassword', async () => {
    const { f } = await openRecordSign(POLICY());
    const manifest = f.querySelector('[data-testid="sign-manifest"]') as HTMLElement;
    expect(manifest, 'the signing manifest').toBeTruthy();
    const t = text(manifest);
    expect(t).toContain('Dana Whitfield');
    expect(t).toContain('will be recorded');
    expect(t).toContain('RR-4');
    expect(t).toContain('3');
    expect(t).toContain('Corrective action (test pack)');
    expect(t).toContain('Open');
    expect(t).not.toContain('worn seal on line 2');
    const st = f.querySelector('[data-testid="sign-statement"]') as HTMLElement;
    expect(st, 'the statement line').toBeTruthy();
    expect(text(st)).toContain(STATEMENT.text);
    const pw = field(f, /^Password/)!;
    expect(before(manifest, pw), 'the manifest is before the password field').toBe(true);
    expect(before(st, pw), 'the statement is before the password field').toBe(true);
    expect(before(field(f, /^Meaning/)!, pw), 'the meaning is before the password field').toBe(true);
  });

  it('R15_REC08_AC1_GivenRecordPolicyMeanings_WhenSignOpened_ThenMeaningIsASelectOfTheListAndPostsTheCode', async () => {
    const { f, h, http } = await openRecordSign(POLICY());
    const m = field(f, /^Meaning/) as HTMLSelectElement;
    expect(m.tagName, 'the meaning is a select').toBe('SELECT');
    const labels = [...m.options].map((x) => text(x));
    expect(labels).toContain('Authored');
    expect(labels).toContain('Approved');
    m.value = 'approved';
    m.dispatchEvent(new Event('change', { bubbles: true }));
    const pw = field(f, /^Password/)!;
    pw.value = 'not-a-real-password';
    pw.dispatchEvent(new Event('input', { bubbles: true }));
    await settle(h);
    button(f, /^Sign$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/pack-records/pr1/sign', 'POST', h);
    expect((req.request.body as { meaning: string }).meaning).toBe('approved');
  });

  it('R15_REC09_AC2_GivenStatementNull_WhenSignOpened_ThenNoStatementLine', async () => {
    const { f } = await openRecordSign(POLICY({ statement: null }));
    expect(f.querySelector('[data-testid="sign-manifest"]'), 'the manifest still shows').toBeTruthy();
    expect(f.querySelector('[data-testid="sign-statement"]'), 'no statement line').toBeNull();
    expect(text(f)).not.toMatch(/statement/i);
  });

  it('R15_REC09_AC1_GivenSlotPolicy_WhenSlotDialogOpened_ThenNameVersionSummaryStatementBeforePassword', async () => {
    const { f } = await openSlotSign(POLICY());
    const manifest = f.querySelector('[data-testid="sign-manifest"]') as HTMLElement;
    expect(manifest, 'the slot dialog shows the manifest').toBeTruthy();
    expect(text(manifest)).toContain('Dana Whitfield');
    expect(text(manifest)).toContain('RR-4');
    const st = f.querySelector('[data-testid="sign-statement"]') as HTMLElement;
    expect(text(st)).toContain(STATEMENT.text);
    expect(before(st, field(f, /^Password/)!)).toBe(true);
  });
});

// ================================================================================================ REC-07 print

describe('Run 15 R1 print page (REC-07)', () => {
  const PAGE = (o: Record<string, unknown> = {}) => ({
    kind: 'print', recordId: 'pr1', recordTypeCode: TYPE.code, title: 'RR-3', inspectionDate: null, followUpDates: [], entityName: null, entityAddress: null,
    companyNumber: null, serialNumber: null, statement: null, validThrough: null, signed: true, qrSvg: '<svg></svg>', note: null, components: [],
    signerName: 'Owen Price', signedAt: '2027-01-18T17:00:00Z', ...o,
  });
  const SIGS = [
    { slotNo: 2, signerName: 'Lena Morales', meaningLabel: 'Reviewed', meaning: 'reviewed', signedAt: '2027-01-18T16:00:00Z', level: 'simple', recordVersion: 3, versionCurrent: true },
    { slotNo: 1, signerName: 'Dana Whitfield', meaningLabel: 'Authored', meaning: 'authored', signedAt: '2027-01-18T15:00:00Z', level: 'simple', recordVersion: 3, versionCurrent: true },
    { slotNo: 3, signerName: 'Owen Price', meaningLabel: 'Approved', meaning: 'approved', signedAt: '2027-01-18T17:00:00Z', level: 'part11', recordVersion: 2, versionCurrent: false },
  ];

  it('R15_REC07_AC1_GivenThreeSignatures_WhenPrinted_ThenThreeBlocksInSlotOrder', async () => {
    const { el } = await open('/records/pack/pr1/print', ['pack_records.view'], { '/api/v1/pack-records/pr1/print': PAGE({ signatures: SIGS }) });
    const blocks = [...el.querySelectorAll('[data-testid="print-signature"]')];
    expect(blocks.length, 'one block per signature').toBe(3);
    expect(text(blocks[0])).toContain('Dana Whitfield');
    expect(text(blocks[0])).toContain('Authored');
    expect(text(blocks[1])).toContain('Lena Morales');
    expect(text(blocks[1])).toContain('Reviewed');
    expect(text(blocks[2])).toContain('Owen Price');
    expect(text(blocks[2])).toContain('Approved');
    expect(text(blocks[2])).toMatch(/Part 11/i);
    expect(text(blocks[2])).toMatch(/not the current version/i);
  });

  it('R15_REC07_AC1_GivenAnOlderAnswerWithoutTheList_WhenPrinted_ThenTheSingleSignerStillShows', async () => {
    const { el } = await open('/records/pack/pr1/print', ['pack_records.view'], { '/api/v1/pack-records/pr1/print': PAGE() });
    expect(el.querySelectorAll('[data-testid="print-signature"]').length).toBe(0);
    expect(text(el)).toContain('Owen Price');
  });
});

// ================================================================================================ REC-01 settings

const SETTINGS = {
  notice: {
    code: 'regulated_records.scope', version: 1, effectiveFrom: '2027-01-01', citation: '21 CFR Part 11 (reference only)', textStatus: 'placeholder', body: null,
    statements: [
      { code: 'rr_scope_records', text: 'Validation of the system is the licensee’s own responsibility.', counselToConfirm: true, group: 'statement' },
      { code: 'rr_scope_off', text: 'Switching off keeps every signature readable.', counselToConfirm: true, group: 'switch_off' },
    ],
    turnsOn: [{ code: 'signature_manifestation', label: 'Signature manifestation' }, { code: 'view_as_signed', label: 'View as signed' }],
  },
  contentVersion: { id: 'cv1', version: '1.0.0', citation: '21 CFR 11.50', effectiveFrom: '2027-01-01', contentStatus: 'unverified' },
  confirmedNotices: [{ code: 'regulated_records.scope', version: 1 }],
  switch: { state: 'on', reason: 'Start validation pilot' },
};
const SETTINGS_URL = '/api/v1/regulated-records/settings';

describe('Run 15 R1 regulated records settings (REC-01)', () => {
  it('R15_REC01_GivenAppRoutes_ThenSettingsIsALazyLoadComponentRouteWithConfigurationView', async () => {
    const hit = routeFor('/regulated-records/settings');
    expect(hit, 'a lazy route covers /regulated-records/settings').toBeTruthy();
    let leaf: Route | undefined = hit!.route;
    if (leaf.loadChildren) {
      const loaded = (await (leaf.loadChildren as () => Promise<unknown>)()) as Routes | { default: Routes };
      const children = Array.isArray(loaded) ? loaded : loaded.default;
      leaf = children.find((r) => r.path === 'settings');
    }
    expect(leaf?.loadComponent, 'the settings screen is a loadComponent route').toBeTruthy();
    expect(leaf?.component, 'no eager component').toBeUndefined();
    expect(leaf?.canActivate?.length, 'the route is guarded (configuration.view)').toBeGreaterThan(0);
  });

  it('R15_REC01_AC1_GivenPackOn_WhenSettingsOpened_ThenNoticeBehavioursVersionAndSwitch', async () => {
    const { el } = await open('/regulated-records/settings', ['configuration.view'], { [SETTINGS_URL]: SETTINGS });
    const t = text(el);
    for (const s of ['regulated_records.scope', '2027-01-01', '21 CFR Part 11 (reference only)', 'placeholder', 'Validation of the system is the licensee',
      'Signature manifestation', 'View as signed', '1.0.0', '21 CFR 11.50', 'Start validation pilot']) expect(t, s).toContain(s);
    expect(t).toMatch(/version 1/i);
    expect(t).not.toMatch(/\bcompliant\b|\bcertified\b|audit ready|meets Part 11/i);
  });

  it('R15_REC01_AC2_GivenPackOff_WhenSettingsAnswers404_ThenNotAvailable', async () => {
    const hit = routeFor('/regulated-records/settings');
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
        ...(hit ? [{ path: hit.full, loadChildren: hit.route.loadChildren, loadComponent: hit.route.loadComponent } as Route] : []),
        { path: '**', component: Blank },
      ])],
    });
    const http = TestBed.inject(HttpTestingController);
    signInAs(['configuration.view']);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/regulated-records/settings');
    (await request(http, SETTINGS_URL, 'GET', h)).flush({ status: 404, title: 'Not found' }, { status: 404, statusText: 'Not Found' });
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    expect(el.querySelector('[data-testid="rr-unavailable"]'), 'the not-available state').toBeTruthy();
    expect(text(el)).not.toContain('Start validation pilot');
  });
});

// ================================================================================================ REC-04 switch-off statements

describe('Run 15 R1 switch-off statements (REC-04)', () => {
  it('R15_REC04_AC1_GivenOffStatements_WhenTurnOff_ThenTheStatementsShowBeforeTheConfirmButton', async () => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'admin/packs', component: PackSwitchesPage }])] });
    const http = TestBed.inject(HttpTestingController);
    signInAs(['configuration.view', 'configuration.edit']);
    const h = await RouterTestingHarness.create();
    const nav = h.navigateByUrl('/admin/packs');
    (await request(http, '/api/v1/packs/switches')).flush([{ packId: 'p-rr', code: 'regulated_records', name: 'Regulated electronic records', organizationState: 'on',
      organizationReason: 'Start validation pilot', changedAt: '2027-01-04T15:00:00Z', changedByName: 'Mara Admin', hasContent: true, sites: [] }]);
    await nav;
    await settle(h);
    const el = h.routeNativeElement as HTMLElement;
    button(el, /^Turn pack off$/)!.click();
    await settle(h);
    (await request(http, '/api/v1/packs/p-rr/switch-blockers')).flush({ message: null, items: [], truncated: false,
      offStatements: [{ code: 'rr_off_readable', text: 'Signatures already given stay readable and verifiable.', counselToConfirm: true }] });
    await settle(h);
    const dialog = document.querySelector('ww-confirm') as HTMLElement;
    expect(dialog, 'the reason dialog').toBeTruthy();
    expect(text(dialog)).toContain('Signatures already given stay readable and verifiable.');
    const li = [...dialog.querySelectorAll('li')].find((x) => text(x).includes('stay readable'))!;
    expect(before(li, button(dialog, /^Turn pack off$/)!)).toBe(true);
    http.expectNone((r) => r.method === 'POST');
  });
});
