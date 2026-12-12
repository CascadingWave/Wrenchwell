import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { safetyRoutes } from './safety.routes';
import { safetyAdminRoutes } from './safety-admin.routes';

/**
 * Run 12 R1e (SAF-16, SAF-17, SAF-19, SAF-21, SAF-22, SAF-24, SAF-34, SAF-35; spec R1 section 6): the Safety screens on the R1 API shapes
 * (synthetic fixtures; no procedure text). The library lists and creates; the detail draws the header from the layout, approves with the
 * signing ceremony (the body as posted) and maps the server's refusals under the fields they name; the print page shows the revision, the
 * effective date, the newer-revision banner and the notice; the lists and the admin pages render and post their bodies.
 */

const SITE = { id: 's1', name: 'Houma Plant', shortCode: 'HP', city: 'Houma', country: 'US', timeZone: 'America/Chicago', status: 'active' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Dana Whitfield', email: 'dana@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = () => new Promise((r) => setTimeout(r, 0));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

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

function button(root: ParentNode, name: RegExp): HTMLButtonElement | undefined {
  return [...root.querySelectorAll('button')].find((b) => name.test(b.getAttribute('aria-label') || text(b))) as HTMLButtonElement | undefined;
}

function field(root: ParentNode, label: RegExp): HTMLInputElement | null {
  for (const l of [...root.querySelectorAll('label')]) {
    if (!label.test(text(l))) continue;
    const id = l.getAttribute('for');
    const c = id ? root.querySelector(`[id="${id}"]`) : null;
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

function check(root: ParentNode, label: RegExp): void {
  const c = field(root, label);
  if (!c) throw new Error(`no checkbox labelled ${label}`);
  c.checked = true;
  c.dispatchEvent(new Event('change', { bubbles: true }));
}

function submit(root: ParentNode, key: string): void {
  const f = root.querySelector(`form[data-ww-form="${key}"]`) as HTMLFormElement | null;
  if (!f) throw new Error(`no form ${key}`);
  f.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
}

@Component({ template: '' })
class Blank {}

const NO_NOTICE = { type: 'urn:wrenchwell:problem:not-found', status: 404, title: 'Not found', detail: 'Site was not found.' };

async function open(url: string, permissions: string[], table: Record<string, unknown> = {}) {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      { path: 'safety', children: safetyRoutes }, { path: 'admin', children: safetyAdminRoutes }, { path: '**', component: Blank },
    ])],
  });
  const http = TestBed.inject(HttpTestingController);
  signInAs(permissions);
  TestBed.inject(Session).siteId.set('s1'); // the site switcher's choice (one site)
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await pump(http, table);
  await nav;
  await settle(h);
  await pump(http, table, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

const notice = (http: HttpTestingController) => http.match((r) => path(r) === '/api/v1/packs/notices');

// ------------------------------------------------------------------------------------------------ fixtures (synthetic, structure only)

const NOTICE = {
  packId: 'p1', packCode: 'safety_energy_control', packName: 'Energy control', code: 'energy_control_applicability', version: 1, effectiveFrom: '2026-11-16',
  citation: 'none stated', textStatus: 'placeholder', body: 'Notice text supplied by the licensee or counsel.', confirmed: true, statements: [],
};
const LIST = { items: [
  { id: 'd1', identifier: 'LOTO-PRESS-3', title: 'Press 3', kind: 'energy_control_procedure', siteId: 's1', currentRevisionNo: 2, effectiveDate: '2026-11-10', status: 'approved' },
  { id: 'd2', identifier: 'LOTO-SAW-1', title: 'Saw 1', kind: 'energy_control_procedure', siteId: 's1', currentRevisionNo: null, effectiveDate: null, status: 'draft' },
] };
const REV = (n: number, state: string, header: string, extra: Record<string, unknown> = {}) => ({
  id: `r${n}`, revisionNo: n, state, headerRecordId: header, effectiveDate: state === 'draft' ? null : '2026-11-10', approvedBy: null, approvedByName: state === 'draft' ? null : 'Sam Ortiz',
  createdBy: 'u2', minorEdit: false, revisionNote: n > 1 ? 'Guard moved' : null, ...extra,
});
const VIEW = {
  id: 'd1', identifier: 'LOTO-PRESS-3', title: 'Press 3', kind: 'energy_control_procedure', siteId: 's1', status: 'approved', currentRevisionNo: 1,
  revisions: [REV(1, 'approved', 'h1'), REV(2, 'draft', 'h2')],
  header: { identifier: 'LOTO-PRESS-3', form: 'structured', shutdown_steps: 'Written by the site.' },
  entries: [{ id: 'e1', entryKind: 'isolation_point', seq: 1, fields: { code: 'IP-1', location_text: 'East wall' }, status: 'active' }],
  links: [{ id: 'l1', documentId: 'd1', targetKind: 'asset', targetId: 'a1', targetLabel: 'PRS-3 Press 3', createdAt: '2026-11-10T15:00:00Z', createdByName: 'Sam', endedAt: null,
    endedByName: null, linkType: 'specific', locationText: 'Bay 4' }],
};
// Run 12 R1f (disclosed amendment, F647): the header form and the entries panel draw the layout the API answers (F629, F630; the hand copy
// pack-layouts.ts is retired), so the header record and the type carry `layout` (camelCase keys of the shipped structure, layout 2). The
// assertions are unchanged.
const ENERGY_TYPES = ['electrical', 'pneumatic', 'hydraulic', 'mechanical', 'thermal', 'chemical', 'gravity', 'other'];
const STATUS_MOVES = [{ code: 'active', closing: false, transitions: ['withdrawn'] }, { code: 'withdrawn', closing: true, transitions: [] }];
const SECTIONS = [['shutdown_steps', 'Shutdown'], ['isolation_steps', 'Isolation'], ['device_steps', 'Lockout or tagout devices'], ['stored_energy_steps', 'Stored energy'],
  ['verification_steps', 'Verification'], ['release_steps', 'Release from lockout']];
const PROC_LAYOUT = {
  layoutVersion: 2,
  fields: [
    { code: 'identifier', label: 'Procedure identifier', kind: 'text', required: true, maxLength: 40 },
    { code: 'intended_use', label: 'Intended use (written by your safety person)', kind: 'text', maxLength: 400 },
    { code: 'equipment_covered', label: 'Equipment covered', kind: 'text', maxLength: 400 },
    { code: 'form', label: 'Form', kind: 'choice', choices: ['structured', 'attached'], default: 'structured' },
    { code: 'approver', label: 'Approver', kind: 'user_ref', requiredAt: 'certify' },
    ...SECTIONS.map(([code, label]) => ({ code, label: `${label} (written by your safety person)`, kind: 'text', maxLength: 4000, requiredAt: 'certify', notRequiredWhen: { form: 'attached' } })),
  ],
  entryKinds: [
    { code: 'energy_source', label: 'Energy source', statuses: STATUS_MOVES, postLock: false, minCountAtCertify: 1,
      fields: [{ code: 'energy_type', label: 'Energy type', kind: 'choice', required: true, choices: ENERGY_TYPES }, { code: 'magnitude', label: 'Magnitude', kind: 'text', maxLength: 100 }] },
    { code: 'isolation_point', label: 'Isolation point', statuses: STATUS_MOVES, uniqueField: 'code', postLock: false, minCountAtCertify: 1,
      fields: [{ code: 'code', label: 'Point code', kind: 'text', required: true, maxLength: 40 }, { code: 'energy_type', label: 'Energy type', kind: 'choice', choices: ENERGY_TYPES },
        { code: 'location_text', label: 'Location', kind: 'text', maxLength: 200 }, { code: 'device', label: 'Isolating device', kind: 'text', maxLength: 100 },
        { code: 'lock_capability', label: 'Lock capability', kind: 'choice', choices: ['lockable', 'tag_only'] }] },
  ],
  statuses: [{ code: 'draft', label: 'Draft', closing: false, requiresVerb: null }, { code: 'approved', label: 'Approved', closing: true, requiresVerb: 'approve' }],
  lockOnSigning: true,
};
const HEADER = {
  id: 'h2', recordTypeCode: 'energy_control_procedure', recordTypeName: 'Energy control procedure (header)', siteId: 's1', assetId: null, title: 'LOTO-PRESS-3', status: 'draft',
  fields: { identifier: 'LOTO-PRESS-3', form: 'structured', shutdown_steps: 'Written by the site.' }, recordVersion: 3, rowVersion: 7, closedAt: null, sealedRegulated: false,
  addenda: [], signatures: [], lockedAt: null, layoutVersion: 2, layout: PROC_LAYOUT, // Run 12 R1f (disclosed amendment, F647): layout
};
const TYPES = [{ code: 'energy_control_procedure', name: 'Energy control procedure (header)', regulated: true, levelNow: 'part11', packCode: 'safety_energy_control',
  statuses: [{ code: 'draft', label: 'Draft', closing: false }, { code: 'approved', label: 'Approved', closing: true }], fields: [], layout: PROC_LAYOUT }];
const DETAIL_TABLE: Record<string, unknown> = {
  '/api/v1/procedures/d1': VIEW, '/api/v1/pack-records/h2': HEADER, '/api/v1/pack-records/types': TYPES, '/api/v1/users': { items: [{ id: 'u2', fullName: 'Sam Ortiz' }] },
};
const EDITOR = ['documents.view', 'documents.edit', 'documents.approve', 'pack_records.view', 'pack_records.edit'];

// ================================================================================================ procedure library

describe('R1e procedure library (/safety/procedures)', () => {
  it('SAF16_LIST_GivenProcedures_WhenOpened_ThenRowsWithRevisionStatusAndTheNotice', async () => {
    const o = await open('/safety/procedures', ['documents.view'], { '/api/v1/procedures': LIST });
    for (const r of notice(o.http)) r.flush([NOTICE]);
    await settle(o.h);
    const rows = [...o.el.querySelectorAll('tbody tr')].map(text);
    expect(rows.length).toBe(2);
    expect(rows[0]).toContain('LOTO-PRESS-3');
    expect(rows[0]).toContain('2026-11-10');
    expect(rows[0]).toContain('Approved');
    expect(rows[1]).toContain('None approved yet');
    expect(o.el.querySelector('[data-testid="pack-notice"]'), 'the applicability notice is on the library').toBeTruthy();
    expect(button(o.el, /^New procedure$/), 'no New without documents.create and pack_records.create').toBeUndefined();
  });

  it('SAF16_CREATE_GivenStructuredForm_WhenCreated_ThenPostedWithOperationIdAndOpened', async () => {
    const o = await open('/safety/procedures', ['documents.view', 'documents.create', 'pack_records.create'], { '/api/v1/procedures': { items: [] } });
    for (const r of notice(o.http)) r.flush(NO_NOTICE, { status: 404, statusText: 'Not Found' });
    button(o.el, /^New procedure$/)!.click();
    await settle(o.h);
    submit(o.el, 'procedure-new');
    await settle(o.h);
    expect(text(o.el)).toContain('Give the identifier.');
    expect(o.http.match((r) => r.method === 'POST').length, 'nothing posted while fields are missing').toBe(0);
    fill(o.el, /^Identifier/, 'LOTO-PRESS-3');
    fill(o.el, /^Title/, 'Press 3');
    submit(o.el, 'procedure-new');
    const post = await request(o.http, '/api/v1/procedures', 'POST', o.h);
    expect(post.request.body).toEqual({ title: 'Press 3', identifier: 'LOTO-PRESS-3', kind: 'energy_control_procedure', form: 'structured', siteId: 's1', intendedUse: null });
    expect(post.request.headers.get('X-Client-Operation-Id')).toMatch(/^[0-9a-f-]{36}$/);
    post.flush({ id: 'd9', headerRecordId: 'h9', revisionNo: 1, identifier: 'LOTO-PRESS-3' }, { status: 201, statusText: 'Created' });
    await settle(o.h);
    expect(await request(o.http, '/api/v1/procedures/d9', 'GET', o.h), 'the new draft is opened').toBeTruthy();
  });

  it('SAF16_CREATE_GivenServerRefusesAField_WhenCreated_ThenTheMessageIsUnderThatFieldAndEntriesKept', async () => {
    const o = await open('/safety/procedures', ['documents.view', 'documents.create', 'pack_records.create'], { '/api/v1/procedures': { items: [] } });
    button(o.el, /^New procedure$/)!.click();
    await settle(o.h);
    fill(o.el, /^Identifier/, 'LOTO-PRESS-3');
    fill(o.el, /^Title/, 'Press 3');
    submit(o.el, 'procedure-new');
    (await request(o.http, '/api/v1/procedures', 'POST', o.h)).flush(
      { type: 'urn:wrenchwell:problem:validation', title: 'Invalid', status: 422, detail: 'Check the identifier.', errors: { identifier: ['LOTO-PRESS-3 is already used.'] } },
      { status: 422, statusText: 'Unprocessable' });
    await settle(o.h);
    expect(text(o.el.querySelector('#pn-id-e'))).toBe('LOTO-PRESS-3 is already used.');
    expect((field(o.el, /^Title/) as HTMLInputElement).value, 'the entries stay').toBe('Press 3');
  });
});

// ================================================================================================ procedure detail

describe('R1e procedure detail (/safety/procedures/:id)', () => {
  it('SAF16_DETAIL_GivenALayoutHeader_WhenOpened_ThenFieldsFromTheLayoutEntriesRevisionsLinksAndNotice', async () => {
    const o = await open('/safety/procedures/d1', EDITOR, DETAIL_TABLE);
    for (const r of notice(o.http)) r.flush([NOTICE]);
    await settle(o.h);
    expect(o.el.querySelector('[data-testid="pack-notice"]'), 'the notice is on the detail').toBeTruthy();
    expect(field(o.el, /^Procedure identifier/)?.value).toBe('LOTO-PRESS-3');
    expect(field(o.el, /^Shutdown \(written by your safety person\)/)?.tagName, 'a section is long text').toBe('TEXTAREA');
    expect(field(o.el, /^Shutdown/)?.value).toBe('Written by the site.');
    expect(field(o.el, /^Approver/)?.tagName, 'the approver is chosen from the people').toBe('SELECT');
    expect(text(o.el.querySelector('[data-entry-kind="isolation_point"]'))).toContain('IP-1');
    expect(button(o.el, /^Add energy source$/)).toBeTruthy();
    expect(text(o.el)).toContain('Bay 4');
    expect(text(o.el)).toContain('Specific (this asset)');
    expect(button(o.el, /^Approve revision 2$/), 'the draft revision is offered for approval').toBeTruthy();
  });

  it('SAF16_HEADER_GivenAChangedSection_WhenSaved_ThenOnlyTheChangedFieldWithTheRowVersion', async () => {
    const o = await open('/safety/procedures/d1', EDITOR, DETAIL_TABLE);
    fill(o.el, /^Isolation \(written/, 'Open the main disconnect.');
    submit(o.el, 'procedure-header');
    const patch = await request(o.http, '/api/v1/pack-records/h2', 'PATCH', o.h);
    expect(patch.request.body).toEqual({ fields: { isolation_steps: 'Open the main disconnect.' }, rowVersion: 7 });
    patch.flush({ type: 'urn:wrenchwell:problem:validation', title: 'Invalid', status: 422, detail: 'Check the fields.', errors: { 'fields.isolation_steps': ['Keep it to 4000 characters.'] } },
      { status: 422, statusText: 'Unprocessable' });
    await settle(o.h);
    expect(text(o.el.querySelector('#sp-isolation_steps-e'))).toBe('Keep it to 4000 characters.');
    expect(field(o.el, /^Isolation \(written/)?.value, 'the typed text stays').toBe('Open the main disconnect.');
  });

  it('SAF19_APPROVE_GivenTheCeremony_WhenApproved_ThenTheBodyIsPostedWithTheWaiver', async () => {
    const o = await open('/safety/procedures/d1', EDITOR, DETAIL_TABLE);
    button(o.el, /^Approve revision 2$/)!.click();
    await settle(o.h);
    submit(o.el, 'procedure-approve');
    await settle(o.h);
    expect(text(o.el)).toContain('Enter your password.');
    expect(text(o.el), 'the Part 11 style level asks the code').toContain('Enter the 6-digit code from your authenticator.');
    fill(o.el, /^Your password/, 'pw-1');
    fill(o.el, /^Authenticator code/, '123456');
    check(o.el, /^No retraining needed/);
    await settle(o.h);
    fill(o.el, /^Why no retraining is needed/, 'Wording only, no change to the steps.');
    submit(o.el, 'procedure-approve');
    const post = await request(o.http, '/api/v1/documents/d1/revisions/2/approve', 'POST', o.h);
    expect(post.request.body).toEqual({ meaning: null, password: 'pw-1', secondFactorCode: '123456', noRetraining: { reason: 'Wording only, no change to the steps.' } });
    post.flush({});
    await settle(o.h);
    await pump(o.http, DETAIL_TABLE, 4);
    await settle(o.h);
    expect(text(o.el)).toContain('Revision 2 approved and signed.');
    expect(o.el.querySelector('form[data-ww-form="procedure-approve"]'), 'the dialog closed').toBeNull();
  });

  it('SAF19_APPROVE_GivenRefusals_WhenApproved_ThenPasswordUnderItsFieldAndMissingSectionsMarked', async () => {
    const o = await open('/safety/procedures/d1', EDITOR, DETAIL_TABLE);
    button(o.el, /^Approve revision 2$/)!.click();
    await settle(o.h);
    fill(o.el, /^Your password/, 'wrong');
    fill(o.el, /^Authenticator code/, '123456');
    submit(o.el, 'procedure-approve');
    (await request(o.http, '/api/v1/documents/d1/revisions/2/approve', 'POST', o.h)).flush(
      { type: 'urn:wrenchwell:problem:validation', title: 'Invalid', status: 422, detail: 'The signing was not accepted.', errors: { password: ['The password is not right.'] } },
      { status: 422, statusText: 'Unprocessable' });
    await settle(o.h);
    expect(text(o.el.querySelector('#sa-password-e'))).toBe('The password is not right.');
    submit(o.el, 'procedure-approve');
    (await request(o.http, '/api/v1/documents/d1/revisions/2/approve', 'POST', o.h)).flush(
      { code: 'required_fields_missing', detail: 'Complete these sections before approval: release_steps.', fields: ['release_steps'], status: 422 },
      { status: 422, statusText: 'Unprocessable' });
    await settle(o.h);
    expect(text(o.el)).toContain('Complete these sections before approval: release_steps.');
    expect(text(o.el.querySelector('#sp-release_steps-e')), 'the missing section is marked in the header').toBe('Needed before approval.');
  });

  it('SAF19_LOCKED_GivenAnApprovedNewestRevision_WhenOpened_ThenHeaderReadOnlyAndNewRevisionOffered', async () => {
    const view = { ...VIEW, revisions: [REV(1, 'approved', 'h1')] };
    const header = { ...HEADER, id: 'h1', status: 'approved', lockedAt: '2026-11-10T15:00:00Z', closedAt: '2026-11-10T15:00:00Z' };
    const o = await open('/safety/procedures/d1', EDITOR, { ...DETAIL_TABLE, '/api/v1/procedures/d1': view, '/api/v1/pack-records/h1': header });
    expect(text(o.el)).toContain('This revision is approved and locked.');
    expect(button(o.el, /^Save header$/), 'no save on a locked header').toBeUndefined();
    expect(button(o.el, /^Add /), 'no entry add on a locked header').toBeUndefined();
    expect(button(o.el, /^Approve/)).toBeUndefined();
    button(o.el, /^New revision$/)!.click();
    await settle(o.h);
    fill(o.el, /^Reason for change/, 'Guard moved');
    check(o.el, /^Minor edit/);
    submit(o.el, 'procedure-revision');
    const post = await request(o.http, '/api/v1/procedures/d1/revisions', 'POST', o.h);
    expect(post.request.body).toEqual({ revisionNote: 'Guard moved', minorEdit: true });
  });
});

// ================================================================================================ print page

describe('R1e procedure print page (/safety/procedures/:id/print)', () => {
  it('SAF22_PRINT_GivenARevision_WhenOpened_ThenRevisionEffectiveBannerEntriesAndNotice', async () => {
    const print = {
      documentId: 'd1', identifier: 'LOTO-PRESS-3', title: 'Press 3', revisionNo: 1, state: 'superseded', effectiveDate: '2026-11-10',
      energySources: [{ energy_type: 'electrical', magnitude: '480 V' }], isolationPoints: [{ code: 'IP-1', location_text: 'East wall' }],
      sections: { shutdown_steps: 'Written by the site.' }, header: {}, banner: 'A newer revision (2, effective 2026-11-12) has been approved', workOrderId: 'w1',
      printedAt: '2026-11-12T15:00:00Z',
    };
    const o = await open('/safety/procedures/d1/print?rev=1&workOrderId=w1', ['documents.view'], {});
    const get = await request(o.http, '/api/v1/documents/d1/revisions/1/print', 'GET', o.h);
    expect(get.request.params.get('workOrderId')).toBe('w1');
    get.flush(print);
    await settle(o.h);
    for (const r of notice(o.http)) r.flush([NOTICE]);
    await settle(o.h);
    expect(text(o.el.querySelector('[data-testid="print-revision"]'))).toBe('Revision 1 - Effective 2026-11-10');
    expect(text(o.el.querySelector('[data-testid="print-banner"]'))).toContain('A newer revision (2, effective 2026-11-12) has been approved');
    expect(text(o.el)).toContain('480 V');
    expect(text(o.el)).toContain('East wall');
    expect(o.el.querySelector('[data-testid="pack-notice"]'), 'the notice is on the print page').toBeTruthy();
    expect(o.el.querySelector('a[download]')?.getAttribute('href')).toBe('/api/v1/documents/d1/revisions/1/export');
  });
});

// ================================================================================================ lists

describe('R1e Safety lists', () => {
  it('SAF17_NOPROC_GivenFlaggedAssets_WhenOpened_ThenAssetSiteFlaggedByAndCount', async () => {
    const o = await open('/safety/no-procedure', ['assets.view'], {
      '/api/v1/assets/no-procedure': { items: [{ assetId: 'a1', name: 'Press 3', tag: 'PRS-3', siteId: 's1', flaggedBy: 'u2', flaggedAt: '2026-11-10T15:00:00Z' }], count: 1 },
      '/api/v1/users': { items: [{ id: 'u2', fullName: 'Sam Ortiz' }] },
    });
    const row = text(o.el.querySelector('tbody tr'));
    expect(row).toContain('PRS-3 Press 3');
    expect(row).toContain('Houma Plant');
    expect(row).toContain('Sam Ortiz');
    expect(text(o.el)).toContain('1 assets');
  });

  it('SAF21_RETRAIN_GivenAnOpenTask_WhenCompleted_ThenTrainerDateAndRevisionArePosted', async () => {
    const task = { id: 't1', userId: 'u3', userName: 'Lee Park', documentId: 'd1', revisionNo: 2, headerRecordId: 'h2', dueOn: '2026-12-10', state: 'open',
      triggerKind: 'revision_approved', reason: null, createdAt: '2026-11-10T15:00:00Z', completedAt: null, qualificationId: null };
    const o = await open('/safety/retraining', ['qualifications.view', 'qualifications.create'], {
      '/api/v1/retraining-tasks': { items: [task] }, '/api/v1/procedures': LIST, '/api/v1/users': { items: [{ id: 'u2', fullName: 'Sam Ortiz' }] },
    });
    const row = text(o.el.querySelector('tbody tr'));
    expect(row).toContain('Lee Park');
    expect(row).toContain('LOTO-PRESS-3');
    expect(row).toContain('2026-12-10');
    expect(row).toContain('Open');
    button(o.el, /^Complete retraining of Lee Park$/)!.click();
    await settle(o.h);
    fill(o.el, /^Trainer \(a person here\)/, 'u2');
    fill(o.el, /^Trained on/, '2026-11-12');
    submit(o.el, 'retraining-complete');
    const post = await request(o.http, '/api/v1/retraining-tasks/t1/complete', 'POST', o.h);
    expect(post.request.body).toEqual({ trainerUserId: 'u2', trainerName: null, trainedOn: '2026-11-12', revisionNo: 2 });
    post.flush({ code: 'training_revision_mismatch', detail: 'Revision 2 is not the revision in force.', status: 422 }, { status: 422, statusText: 'Unprocessable' });
    await settle(o.h);
    expect(text(o.el)).toContain('Revision 2 is not the revision in force.');
    expect(o.el.querySelector('form[data-ww-form="retraining-complete"]'), 'the dialog stays open on a refusal').toBeTruthy();
  });

  it('SAF35_WARN_GivenWarnings_WhenFiltered_ThenRowsAndTheSiteAndDatesAreSent', async () => {
    const o = await open('/safety/authorization-warnings', ['qualifications.view'], { '/api/v1/procedures': LIST });
    (await request(o.http, '/api/v1/qualifications/warnings', 'GET', o.h)).flush({ items: [{ shownAt: '2026-11-12T15:00:00Z', userId: 'u3', userName: 'Lee Park', workOrderId: 'w1',
      documentId: 'd1', codes: ['not_authorized', 'retraining_due'], checkAt: 'assignment', acknowledged: true, overrideReason: 'Supervisor present' }] });
    await settle(o.h);
    const row = text(o.el.querySelector('tbody tr'));
    expect(row).toContain('Lee Park');
    expect(row).toContain('LOTO-PRESS-3');
    expect(row).toContain('Not recorded as authorized, Retraining due');
    expect(row).toContain('Supervisor present');
    fill(o.el, /^Site$/, 's1');
    fill(o.el, /^From$/, '2026-11-01');
    fill(o.el, /^To$/, '2026-11-30');
    (o.el.querySelector('form[role="search"]') as HTMLFormElement).dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    const again = await request(o.http, '/api/v1/qualifications/warnings', 'GET', o.h);
    expect(again.request.params.get('siteId')).toBe('s1');
    expect(again.request.params.get('from')).toBe('2026-11-01');
    expect(again.request.params.get('to')).toBe('2026-11-30');
  });
});

// ================================================================================================ admin

describe('R1e Safety admin screens', () => {
  it('SAF34_RECORD_GivenAQualification_WhenOpened_ThenTheTrainingRecordSheet', async () => {
    const o = await open('/admin/identity/qualifications/q1/print', ['qualifications.view'], {
      '/api/v1/qualifications/q1/certificate': { qualificationId: 'q1', heading: 'Training record', employeeName: 'Lee Park', roleCode: 'authorized', typeName: 'Energy control authorized employee',
        documentId: 'd1', procedureIdentifier: 'LOTO-PRESS-3', procedureTitle: 'Press 3', revisionNo: 2, issuedOn: '2026-11-12', endedOn: null, trainerName: 'Sam Ortiz',
        evidenceName: 'sheet.pdf', printedAt: '2026-11-12T15:00:00Z' },
    });
    expect(text(o.el.querySelector('h1'))).toBe('Training record');
    const sheet = text(o.el.querySelector('[data-testid="training-record"]'));
    expect(sheet).toContain('Lee Park');
    expect(sheet).toContain('Authorized');
    expect(sheet).toContain('LOTO-PRESS-3: Press 3');
    expect(sheet).toContain('Sam Ortiz');
    expect(text(o.el)).not.toMatch(/certif/i);
  });

  it('SAF24_TEMPLATES_GivenTemplates_WhenInstantiated_ThenUserSiteReasonPostedWithOperationId', async () => {
    const o = await open('/admin/access/role-templates', ['roles.view', 'roles.administer'], {
      '/api/v1/role-templates': { items: [{ code: 'safety_coordinator', label: 'Safety Coordinator', family: 'safety', perSite: true,
        grants: [{ area: 'pack_records', verb: 'approve' }], instances: [] }] },
      '/api/v1/users': { items: [{ id: 'u2', fullName: 'Sam Ortiz' }] },
    });
    expect(text(o.el)).toContain('pack_records.approve');
    button(o.el, /^Instantiate Safety Coordinator$/)!.click();
    await settle(o.h);
    fill(o.el, /^Person/, 'u2');
    fill(o.el, /^Reason/, 'Site safety lead');
    submit(o.el, 'role-template-instance');
    const post = await request(o.http, '/api/v1/role-templates/safety_coordinator/instances', 'POST', o.h);
    expect(post.request.body).toEqual({ userId: 'u2', siteId: 's1', reason: 'Site safety lead' });
    expect(post.request.headers.get('X-Client-Operation-Id')).toMatch(/^[0-9a-f-]{36}$/);
  });

  it('SAF24_TEMPLATES_GivenOnlyRolesView_WhenOpened_ThenNoInstantiate', async () => {
    const o = await open('/admin/access/role-templates', ['roles.view'], {
      '/api/v1/role-templates': { items: [{ code: 'safety_coordinator', label: 'Safety Coordinator', family: 'safety', perSite: true, grants: [], instances: [] }] },
    });
    expect(button(o.el, /^Instantiate/)).toBeUndefined();
  });
});

describe('R1e Safety routes', () => {
  it('R1E_ROUTES_GivenTheSafetyAndAdminChildren_WhenRead_ThenEachIsLazyTitledGuardedAndLeaveGuarded', () => {
    for (const r of [...safetyRoutes, ...safetyAdminRoutes].filter((x) => !x.redirectTo)) {
      expect(typeof r.loadComponent, `${r.path} is lazy`).toBe('function');
      expect(r.title, `${r.path} has a title`).toMatch(/ - Wrenchwell$/);
      expect(r.canActivate?.length, `${r.path} needs a verb`).toBeGreaterThan(0);
      expect(r.canDeactivate?.length, `${r.path} has the leave guard`).toBeGreaterThan(0);
    }
    expect(safetyRoutes.map((r) => r.path)).toEqual(expect.arrayContaining(['no-procedure', 'retraining', 'authorization-warnings']));
  });
});
