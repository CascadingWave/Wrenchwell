import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { packRecordRoutes } from './pack.routes';

/**
 * Run 12 R1e (SAF-18, SAF-23; S5b, S5c, S5f, S42; spec R1 section 6): the generic pack record detail for the exception claims (type
 * energy_exception, synthetic fixtures). A shipped type answers no fields_schema, so the fields are drawn from its layout (F630); the
 * layout's warnings[] are shown; a signed and locked record (lockedAt) shows the lock and offers no edit action (no save, no status
 * change, no entry or link add); an open record saves only the changed fields and posts links and entries with a client operation id.
 */

const SITE = { id: 's1', name: 'Houma Plant', shortCode: 'HP', city: 'Houma', country: 'US', timeZone: 'America/Chicago', status: 'active' };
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

const button = (root: ParentNode, name: RegExp) =>
  [...root.querySelectorAll('button')].find((b) => name.test(b.getAttribute('aria-label') || text(b))) as HTMLButtonElement | undefined;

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

const submit = (root: ParentNode, key: string) =>
  (root.querySelector(`form[data-ww-form="${key}"]`) as HTMLFormElement).dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));

@Component({ template: '' })
class Blank {}

async function open(permissions: string[], table: Record<string, unknown>) {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'records/pack', children: packRecordRoutes }, { path: '**', component: Blank }])],
  });
  const http = TestBed.inject(HttpTestingController);
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Dana Whitfield', email: 'dana@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl('/records/pack/energy_exception/x1');
  await pump(http, table);
  await nav;
  await settle(h);
  await pump(http, table, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

// Run 12 R1f (disclosed amendment, F647): the screens draw the layout the API answers (F629, F630; the hand copy pack-layouts.ts is retired),
// so the record fixtures carry `layout` as GET /pack-records/{id} answers it (camelCase keys of the shipped structure, content version 2).
// The assertions are unchanged.
const STATUS_MOVES = [{ code: 'active', closing: false, transitions: ['withdrawn'] }, { code: 'withdrawn', closing: true, transitions: [] }];
const EXC_LAYOUT = {
  layoutVersion: 1,
  fields: [
    { code: 'summary', label: 'Summary', kind: 'text', required: true, maxLength: 400 }, { code: 'equipment', label: 'Equipment', kind: 'asset_ref' },
    ...[1, 2, 3, 4, 5, 6, 7, 8].map((n) => ({ code: `c${n}`, label: `Condition ${n} (wording supplied by the licensee or counsel)`, kind: 'bool', requiredAt: 'certify' })),
    { code: 'decider', label: 'Decided by', kind: 'user_ref', requiredAt: 'certify' }, { code: 'reviewer', label: 'Reviewed by', kind: 'user_ref', requiredAt: 'certify' },
    { code: 'decided_on', label: 'Decided on', kind: 'date', requiredAt: 'certify' }, { code: 'withdrawn', label: 'Withdrawn (changed by addendum)', kind: 'bool' },
  ],
  statuses: [{ code: 'open', label: 'Open', closing: false, requiresVerb: null }, { code: 'closed', label: 'Closed', closing: true, requiresVerb: null }],
  lockOnSigning: true, slotSigners: { '1': 'decider', '2': 'reviewer' },
};
const PROC_LAYOUT = {
  layoutVersion: 2,
  fields: [{ code: 'identifier', label: 'Procedure identifier', kind: 'text', required: true, maxLength: 40 }],
  entryKinds: [
    { code: 'isolation_point', label: 'Isolation point', uniqueField: 'code', postLock: false, minCountAtCertify: 1, statuses: STATUS_MOVES,
      fields: [{ code: 'code', label: 'Point code', kind: 'text', required: true, maxLength: 40 }, { code: 'lock_capability', label: 'Lock capability', kind: 'choice', choices: ['lockable', 'tag_only'] }] },
  ],
  lockOnSigning: true,
};

const TYPE = { code: 'energy_exception', name: 'Energy control exception claim', regulated: true, levelNow: 'simple', packCode: 'safety_energy_control',
  statuses: [{ code: 'open', label: 'Open', closing: false }, { code: 'closed', label: 'Closed', closing: true }], fields: [] };
const RECORD = {
  id: 'x1', recordTypeCode: 'energy_exception', recordTypeName: TYPE.name, siteId: 's1', siteName: 'Houma Plant', assetId: 'a1', title: 'EX-0001', status: 'open',
  fields: { summary: 'Single source, locked at the plug', c1: 'true' }, recordVersion: 2, rowVersion: 3, closedAt: null, sealedRegulated: false, addenda: [], signatures: [],
  lockedAt: null, warnings: [{ code: 'incident_on_asset', occurredOn: '2026-10-02', message: 'An incident of unexpected energization was recorded on this asset on 2026-10-02.' }],
  layoutVersion: 1, layout: EXC_LAYOUT, // Run 12 R1f (disclosed amendment, F647)
};
const table = (record: unknown): Record<string, unknown> => ({
  '/api/v1/pack-records/types': [TYPE], '/api/v1/pack-records/x1': record, '/api/v1/pack-records/x1/signatures': { items: [] },
  '/api/v1/pack-records/x1/signatures/pending': { items: [] }, '/api/v1/pack-records/x1/signature-slots': { items: [] }, '/api/v1/pack-records/x1/links': { items: [] },
  '/api/v1/pack-records/x1/entries': { items: [] }, '/api/v1/users': { items: [{ id: 'u2', fullName: 'Sam Ortiz' }] },
  // Run 12 R6b (disclosed amendment, F1017): the person fields read the record-scoped people route, never GET /users; the same people served there
  '/api/v1/pack-records/x1/people': { items: [{ id: 'u2', name: 'Sam Ortiz' }] },
});
const EDITOR = ['pack_records.view', 'pack_records.edit', 'pack_records.sign'];

describe('R1e generic pack record detail: exception claim, links and entries', () => {
  it('SAF18_DETAIL_GivenALayoutTypeWithWarnings_WhenOpened_ThenLayoutFieldsAndTheWarningsAreShown', async () => {
    const o = await open(EDITOR, table(RECORD));
    expect(field(o.el, /^Summary/)?.value, 'the layout fields are drawn without a fields_schema').toBe('Single source, locked at the plug');
    expect((field(o.el, /^Condition 1/) as HTMLInputElement).checked).toBe(true);
    expect(field(o.el, /^Decided by/)?.tagName, 'a person reference is chosen from the people').toBe('SELECT');
    expect(text(o.el.querySelector('[data-testid="pack-warnings"]'))).toContain('An incident of unexpected energization was recorded on this asset on 2026-10-02.');
    expect(o.el.querySelector('[data-testid="pack-locked"]')).toBeNull();
    expect(button(o.el, /^Add link$/)).toBeTruthy();
  });

  it('SAF23_LOCKED_GivenALockedRecord_WhenOpened_ThenTheLockIsShownAndNoEditActionIsOffered', async () => {
    const locked = { ...RECORD, status: 'locked', closedAt: '2026-11-12T15:00:00Z', lockedAt: '2026-11-12T15:00:00Z' };
    const o = await open(EDITOR, table(locked));
    expect(text(o.el.querySelector('[data-testid="pack-locked"]'))).toContain('locked when it was signed on 2026-11-12');
    expect(button(o.el, /^Save$/), 'no save').toBeUndefined();
    expect(o.el.querySelector('form[data-ww-form="pack-status"]'), 'no status change').toBeNull();
    expect(button(o.el, /^Add link$/), 'no link add').toBeUndefined();
    expect(button(o.el, /^Add (isolation point|energy source)$/), 'no entry add').toBeUndefined();
    expect(button(o.el, /^Add addendum$/), 'a dated addendum with a reason stays the way to change it').toBeTruthy();
    expect((field(o.el, /^Summary/) as HTMLInputElement).readOnly).toBe(true);
  });

  it('SAF23_SAVE_GivenAMirroredLayout_WhenSaved_ThenOnlyTheChangedFieldsAreSent', async () => {
    const o = await open(EDITOR, table(RECORD));
    fill(o.el, /^Decided on/, '2026-11-12');
    submit(o.el, 'pack-record');
    const patch = await request(o.http, '/api/v1/pack-records/x1', 'PATCH', o.h);
    expect(patch.request.body).toEqual({ fields: { decided_on: '2026-11-12' }, rowVersion: 3 });
  });

  it('SAF23_LINKS_GivenALink_WhenAdded_ThenKindTargetRevisionRoleArePostedWithAnOperationId', async () => {
    const o = await open(EDITOR, table(RECORD));
    button(o.el, /^Add link$/)!.click();
    await settle(o.h);
    submit(o.el, 'pack-link');
    await settle(o.h);
    expect(text(o.el)).toContain('Give the id of the record to link.');
    fill(o.el, /^Linked to/, 'work_order');
    fill(o.el, /^Record id/, '01890a5d-ac96-774b-bcce-b302099a8057');
    fill(o.el, /^Role/, 'covers');
    submit(o.el, 'pack-link');
    const post = await request(o.http, '/api/v1/pack-records/x1/links', 'POST', o.h);
    expect(post.request.body).toEqual({ linkKind: 'work_order', targetId: '01890a5d-ac96-774b-bcce-b302099a8057', targetRevisionNo: null, role: 'covers' });
    expect(post.request.headers.get('X-Client-Operation-Id')).toMatch(/^[0-9a-f-]{36}$/);
    post.flush({ code: 'link_exists', detail: 'This record is already linked to that record. End the open link first.', status: 409 }, { status: 409, statusText: 'Conflict' });
    await settle(o.h);
    expect(text(o.el)).toContain('This record is already linked to that record.');
    expect((field(o.el, /^Role/) as HTMLInputElement).value, 'the entries stay').toBe('covers');
  });

  it('SAF16_ENTRIES_GivenAProcedureHeader_WhenAnIsolationPointIsAddedAndWithdrawn_ThenBodiesArePosted', async () => {
    const header = { ...RECORD, id: 'x1', recordTypeCode: 'energy_control_procedure', fields: { identifier: 'LOTO-PRESS-3' }, warnings: [],
      layoutVersion: 2, layout: PROC_LAYOUT }; // Run 12 R1f (disclosed amendment, F647)
    const t = table(header);
    t['/api/v1/pack-records/x1/entries'] = { items: [{ id: 'e1', entryKind: 'isolation_point', seq: 1, fields: { code: 'IP-1' }, status: 'active' }] };
    const o = await open(EDITOR, t);
    button(o.el, /^Add isolation point$/)!.click();
    await settle(o.h);
    fill(o.el, /^Point code/, 'IP-2');
    fill(o.el, /^Lock capability/, 'tag_only');
    submit(o.el, 'pack-entry');
    const post = await request(o.http, '/api/v1/pack-records/x1/entries', 'POST', o.h);
    expect(post.request.body).toEqual({ entryKind: 'isolation_point', fields: { code: 'IP-2', lock_capability: 'tag_only' }, occurredAt: null, refEntryId: null });
    expect(post.request.headers.get('X-Client-Operation-Id')).toMatch(/^[0-9a-f-]{36}$/);
    post.flush({ type: 'urn:wrenchwell:problem:validation', title: 'Invalid', status: 422, detail: 'Isolation point IP-2 already exists in this procedure.', errors: { 'fields.code': ['Isolation point IP-2 already exists in this procedure.'] } },
      { status: 422, statusText: 'Unprocessable' });
    await settle(o.h);
    expect(text(o.el.querySelector('#pe-code-e'))).toBe('Isolation point IP-2 already exists in this procedure.');
    button(o.el, /^Cancel$/)!.click();
    await settle(o.h);
    button(o.el, /^Withdraw isolation point 1$/)!.click();
    await settle(o.h);
    fill(o.el, /^Reason/, 'Valve removed');
    submit(o.el, 'pack-entry-status');
    const patch = await request(o.http, '/api/v1/pack-records/x1/entries/e1/status', 'PATCH', o.h);
    expect(patch.request.body).toEqual({ status: 'withdrawn', reason: 'Valve removed', occurredAt: null });
  });
});
