import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { packRecordRoutes } from './pack.routes';
import { safetyRoutes } from '../safety/safety.routes';

/**
 * Run 12 R1f (F629, F630; QA, red first): the pack record detail and the procedure header form draw the layout the API answers
 * (GET /pack-records/{id} `layout` = the record's own layout version; GET /pack-records/types `layout` = the layout in force), never the
 * hand copy pack-layouts.ts. The fixtures use field and entry-kind codes and labels that exist in NO hand copy (synthetic, structure only),
 * so a screen can only show them by reading the API's layout. The record's own layout (version 1) wins over the type's layout in force
 * (version 2). The absence of pack-layouts.ts itself is checked by the structural test Run12RoundR1fTests (backend), which scans frontend/src.
 * API layout shape (camelCase): {layoutVersion, fields[{code, label, kind, required, requiredAt, maxLength, choices, notRequiredWhen}],
 * entryKinds[{code, label, fields, statuses[{code, closing, transitions}], uniqueField, postLock, minCountAtCertify}], statuses, lockOnSigning, ...}.
 */

const SITE = { id: 's1', name: 'Houma Plant', shortCode: 'HP', city: 'Houma', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const path = (r: { url: string }) => r.url.split('?')[0];
const tick = () => new Promise((r) => setTimeout(r, 0));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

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

@Component({ template: '' })
class Blank {}

async function open(url: string, permissions: string[], table: Record<string, unknown>) {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      { path: 'records/pack', children: packRecordRoutes }, { path: 'safety', children: safetyRoutes }, { path: '**', component: Blank },
    ])],
  });
  const http = TestBed.inject(HttpTestingController);
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Dana Whitfield', email: 'dana@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
  TestBed.inject(Session).siteId.set('s1');
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await pump(http, table);
  await nav;
  await settle(h);
  await pump(http, table, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

const ACTIVE_WITHDRAWN = [{ code: 'active', closing: false, transitions: ['withdrawn'] }, { code: 'withdrawn', closing: true, transitions: [] }];

// ------------------------------------------------------------------------------------------------ generic pack record detail

/** The exception claim's layout 1 as the API answers it (synthetic codes and labels found in no hand copy). */
const EXC_LAYOUT_V1 = {
  layoutVersion: 1,
  fields: [
    { code: 'summary', label: 'Claim summary (API layout 1)', kind: 'text', required: true, maxLength: 400 },
    { code: 'torque_check', label: 'Torque check (API layout 1)', kind: 'text', required: false, maxLength: 80 },
    { code: 'decider', label: 'Decision maker (API layout 1)', kind: 'user_ref', required: false, requiredAt: 'certify' },
  ],
  entryKinds: [
    { code: 'calibration_point', label: 'Calibration point', fields: [{ code: 'ref', label: 'Calibration reference', kind: 'text', required: true, maxLength: 40 }],
      statuses: ACTIVE_WITHDRAWN, uniqueField: 'ref', postLock: false },
  ],
  statuses: [{ code: 'open', label: 'Open', closing: false, requiresVerb: null }, { code: 'closed', label: 'Closed', closing: true, requiresVerb: null }],
  lockOnSigning: true, slotSigners: { '1': 'decider' }, distinctFields: [], warningRules: [],
};
/** The layout in force for the type (version 2): a record made under version 1 must NOT be drawn with it. */
const EXC_LAYOUT_V2 = {
  ...EXC_LAYOUT_V1, layoutVersion: 2,
  fields: [...EXC_LAYOUT_V1.fields, { code: 'second_check', label: 'Second check (API layout 2 only)', kind: 'text', required: false, maxLength: 80 }],
};
const EXC_TYPE = { code: 'energy_exception', name: 'Energy control exception claim', regulated: true, levelNow: 'simple', packCode: 'safety_energy_control',
  statuses: [{ code: 'open', label: 'Open', closing: false }, { code: 'closed', label: 'Closed', closing: true }], fields: [], layout: EXC_LAYOUT_V2 };
const EXC_RECORD = {
  id: 'x1', recordTypeCode: 'energy_exception', recordTypeName: EXC_TYPE.name, siteId: 's1', siteName: 'Houma Plant', assetId: null, title: 'EX-0007', status: 'open',
  fields: { summary: 'Single source, locked at the plug', torque_check: 'Checked at 40 Nm' }, recordVersion: 1, rowVersion: 2, closedAt: null, sealedRegulated: false,
  addenda: [], signatures: [], lockedAt: null, warnings: [], layoutVersion: 1, layout: EXC_LAYOUT_V1,
};
const EXC_TABLE: Record<string, unknown> = {
  '/api/v1/pack-records/types': { items: [EXC_TYPE] }, '/api/v1/pack-records/x1': EXC_RECORD, '/api/v1/pack-records/x1/signatures': { items: [] },
  '/api/v1/pack-records/x1/signatures/pending': { items: [] }, '/api/v1/pack-records/x1/signature-slots': { items: [] }, '/api/v1/pack-records/x1/links': { items: [] },
  '/api/v1/pack-records/x1/entries': { items: [] }, '/api/v1/users': { items: [{ id: 'u2', fullName: 'Sam Ortiz' }] },
  // Run 12 R6b (disclosed amendment, F1017): the person fields read the record-scoped people route, never GET /users; the same people served there
  '/api/v1/pack-records/x1/people': { items: [{ id: 'u2', name: 'Sam Ortiz' }] },
};
const PACK_EDITOR = ['pack_records.view', 'pack_records.edit', 'pack_records.sign'];

describe('R1f pack record detail draws the API layout (F629, F630)', () => {
  it('F629_DETAIL_GivenARecordWithItsOwnLayout_WhenOpened_ThenTheFieldsAreThoseOfTheRecordsLayoutVersion', async () => {
    const o = await open('/records/pack/energy_exception/x1', PACK_EDITOR, EXC_TABLE);
    expect(field(o.el, /^Claim summary \(API layout 1\)/)?.value, 'the label and value come from the record\'s own layout').toBe('Single source, locked at the plug');
    expect(field(o.el, /^Torque check \(API layout 1\)/)?.value).toBe('Checked at 40 Nm');
    expect(field(o.el, /^Decision maker \(API layout 1\)/)?.tagName, 'a user_ref of the layout is chosen from the people').toBe('SELECT');
    expect(field(o.el, /^Second check/), 'the type\'s newer layout (version 2) is not drawn for a version 1 record').toBeNull();
    expect(field(o.el, /^Condition 1/), 'no field of a hand copy is drawn').toBeNull();
  });

  it('F629_DETAIL_GivenAnEntryKindOnlyInTheApiLayout_WhenOpened_ThenItIsOfferedWithItsFields', async () => {
    const o = await open('/records/pack/energy_exception/x1', PACK_EDITOR, EXC_TABLE);
    const add = button(o.el, /^Add calibration point$/);
    expect(add, 'the entry kind of the record\'s layout is offered though no entry of it exists yet').toBeTruthy();
    add!.click();
    await settle(o.h);
    expect(field(o.el, /^Calibration reference/), 'the entry kind\'s fields come from the layout').toBeTruthy();
  });
});

// ------------------------------------------------------------------------------------------------ procedure header form

const PROC_LAYOUT = {
  layoutVersion: 2,
  fields: [
    { code: 'identifier', label: 'Procedure identifier', kind: 'text', required: true, maxLength: 40 },
    { code: 'form', label: 'Form', kind: 'choice', required: false, choices: ['structured', 'attached'] },
    { code: 'approver', label: 'Approver', kind: 'user_ref', required: false, requiredAt: 'certify' },
    { code: 'torque_steps', label: 'Torque sequence (API layout)', kind: 'text', required: false, maxLength: 4000, requiredAt: 'certify', notRequiredWhen: { form: 'attached' } },
  ],
  entryKinds: [
    { code: 'hydraulic_accumulator', label: 'Hydraulic accumulator', fields: [{ code: 'tag', label: 'Accumulator tag', kind: 'text', required: true, maxLength: 40 }],
      statuses: ACTIVE_WITHDRAWN, uniqueField: 'tag', postLock: false, minCountAtCertify: 1 },
  ],
  statuses: [{ code: 'draft', label: 'Draft', closing: false, requiresVerb: null }, { code: 'approved', label: 'Approved', closing: true, requiresVerb: 'approve' }],
  lockOnSigning: true,
};
const REV = (n: number, state: string, header: string) => ({
  id: `r${n}`, revisionNo: n, state, headerRecordId: header, effectiveDate: state === 'draft' ? null : '2026-11-10', approvedBy: null, approvedByName: null,
  createdBy: 'u2', minorEdit: false, revisionNote: n > 1 ? 'Guard moved' : null,
});
const PROC_VIEW = {
  id: 'd1', identifier: 'LOTO-PRESS-3', title: 'Press 3', kind: 'energy_control_procedure', siteId: 's1', status: 'approved', currentRevisionNo: 1,
  revisions: [REV(1, 'approved', 'h1'), REV(2, 'draft', 'h2')],
  header: { identifier: 'LOTO-PRESS-3', form: 'structured', torque_steps: 'Torque the guard bolts last.' }, entries: [], links: [],
};
const PROC_HEADER = {
  id: 'h2', recordTypeCode: 'energy_control_procedure', recordTypeName: 'Energy control procedure (header)', siteId: 's1', assetId: null, title: 'LOTO-PRESS-3', status: 'draft',
  fields: { identifier: 'LOTO-PRESS-3', form: 'structured', torque_steps: 'Torque the guard bolts last.' }, recordVersion: 3, rowVersion: 7, closedAt: null,
  sealedRegulated: false, addenda: [], signatures: [], lockedAt: null, layoutVersion: 2, layout: PROC_LAYOUT,
};
const PROC_TYPE = { code: 'energy_control_procedure', name: 'Energy control procedure (header)', regulated: true, levelNow: 'simple', packCode: 'safety_energy_control',
  statuses: [{ code: 'draft', label: 'Draft', closing: false }, { code: 'approved', label: 'Approved', closing: true }], fields: [], layout: PROC_LAYOUT };
const PROC_TABLE: Record<string, unknown> = {
  '/api/v1/procedures/d1': PROC_VIEW, '/api/v1/pack-records/h2': PROC_HEADER, '/api/v1/pack-records/types': { items: [PROC_TYPE] },
  '/api/v1/pack-records/h2/entries': { items: [] }, '/api/v1/users': { items: [{ id: 'u2', fullName: 'Sam Ortiz' }] },
};
const PROC_EDITOR = ['documents.view', 'documents.edit', 'documents.approve', 'pack_records.view', 'pack_records.edit'];

describe('R1f procedure header form draws the API layout (F629, F630)', () => {
  it('F629_HEADER_GivenTheHeadersLayout_WhenOpened_ThenTheHeaderFieldsAreTheLayoutsAndNoMirroredSection', async () => {
    const o = await open('/safety/procedures/d1', PROC_EDITOR, PROC_TABLE);
    expect(field(o.el, /^Procedure identifier/)?.value).toBe('LOTO-PRESS-3');
    expect(field(o.el, /^Torque sequence \(API layout\)/)?.value, 'a section that exists only in the API layout is drawn with its value').toBe('Torque the guard bolts last.');
    expect(field(o.el, /^Approver/)?.tagName, 'the approver (user_ref) is chosen from the people').toBe('SELECT');
    expect(field(o.el, /^Shutdown/), 'no section of a hand copy is drawn').toBeNull();
    expect(field(o.el, /^Equipment covered/), 'no field of a hand copy is drawn').toBeNull();
  });

  it('F629_HEADER_GivenAnEntryKindOnlyInTheApiLayout_WhenOpened_ThenItIsOfferedAndNoMirroredKind', async () => {
    const o = await open('/safety/procedures/d1', PROC_EDITOR, PROC_TABLE);
    expect(button(o.el, /^Add hydraulic accumulator$/), 'the header layout\'s entry kind is offered').toBeTruthy();
    expect(button(o.el, /^Add energy source$/), 'no entry kind of a hand copy is offered').toBeUndefined();
    expect(button(o.el, /^Add isolation point$/), 'no entry kind of a hand copy is offered').toBeUndefined();
  });
});
