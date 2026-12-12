import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { MENU } from '../../shell/menu';
import { packRecordRoutes } from '../pack-records/pack.routes';
import { certifyMissing, codedFieldErrors, layoutFields, shownFields } from '../pack-records/pack-models';
import { safetyRoutes } from './safety.routes';
import { certificateTarget } from './inspections';

/**
 * Run 12 R3 (SAF-25 to SAF-33; spec R3 section 6; F727, F744): the periodic inspection screens on the R3 API shapes (synthetic fixtures,
 * structure only): the inspection register in the Safety sub-nav (RPT-16 through the report runner, never asked without siteId), the generic
 * pack record detail of a lockout_inspection (required_when fields, the certify refusal per field, the acknowledgment after the lock, the
 * deviations panel, the eligible inspectors), the marker's approver refusal per field and the certificate page with its QR target. The shell
 * menu does not grow (F727).
 */

const S1 = { id: 's1', name: 'Houma Plant', shortCode: 'HP', city: 'Houma', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const S2 = { id: 's2', name: 'Thibodaux Yard', shortCode: 'TY', city: 'Thibodaux', country: 'US', timeZone: 'America/Denver', status: 'active' };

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

function submit(root: ParentNode, key: string): void {
  const f = root.querySelector(`form[data-ww-form="${key}"]`) as HTMLFormElement | null;
  if (!f) throw new Error(`no form ${key}`);
  f.dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
}

@Component({ template: '' })
class Blank {}

async function open(url: string, permissions: string[], table: Record<string, unknown>, shellSite = 's1', sites: unknown[] = [S1, S2]) {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      { path: 'records/pack', children: packRecordRoutes }, { path: 'safety', children: safetyRoutes }, { path: '**', component: Blank },
    ])],
  });
  const http = TestBed.inject(HttpTestingController);
  const session = TestBed.inject(Session);
  session.me.set({
    user: { id: 'u-me', name: 'Dana Whitfield', email: 'dana@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites,
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  } as never);
  session.siteId.set(shellSite);
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await pump(http, table);
  await nav;
  await settle(h);
  await pump(http, table, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

// ------------------------------------------------------------------------------------------------ fixtures (synthetic, structure only)

const NOTICE = {
  packId: 'p1', packCode: 'safety_energy_control', packName: 'Energy control', code: 'energy_control_applicability', version: 1, effectiveFrom: '2026-11-16',
  citation: 'none stated', textStatus: 'placeholder', body: 'Notice text supplied by the licensee or counsel.', confirmed: true, statements: [],
};

/** The lockout_inspection layout as the API answers it (camelCase; the shipped structure, labels synthetic where the test reads them). */
const INSPECTION_LAYOUT = {
  layoutVersion: 1,
  fields: [
    { code: 'procedure', label: 'Procedure', kind: 'document_ref', required: true },
    { code: 'occurred_at', label: 'Date of inspection', kind: 'datetime', required: true },
    { code: 'performed_by', label: 'Performed by', kind: 'user_ref', required: true },
    { code: 'method', label: 'Method used', kind: 'choice', choices: ['demonstration', 'random_audit', 'walk_through', 'other'], requiredAt: 'certify' },
    { code: 'method_note', label: 'Method note', kind: 'text', maxLength: 1000, requiredWhen: { fieldKey: 'method', in: ['other'] } },
    { code: 'deviations_found', label: 'Deviations found', kind: 'choice', choices: ['yes', 'no'], requiredAt: 'certify' },
    { code: 'result', label: 'Result', kind: 'choice', choices: ['satisfactory', 'not_satisfactory', 'deviations_found'], requiredAt: 'certify' },
    { code: 'uses_tagout', label: 'Procedure uses tags only at some point', kind: 'bool', hidden: true, derived: true },
    { code: 'tag_topic_a', label: 'Tag topic A', kind: 'choice', choices: ['covered', 'not_covered'], requiredWhen: { fieldKey: 'uses_tagout', in: ['true'] } },
  ],
  entryKinds: [{
    code: 'deviation', label: 'Deviation or inadequacy',
    fields: [
      { code: 'description', label: 'Description', kind: 'text', required: true, maxLength: 1000 },
      { code: 'category', label: 'Category', kind: 'choice', required: true, choices: ['procedure_inadequacy', 'employee_knowledge_or_use', 'other'] },
      { code: 'employee', label: 'Employee', kind: 'user_ref' },
    ],
    statuses: [{ code: 'open', closing: false, transitions: ['closed', 'accepted'] }, { code: 'closed', closing: true, transitions: [] }, { code: 'accepted', closing: true, transitions: [] }],
    postLock: true, requiredWhen: { fieldKey: 'deviations_found', in: ['yes'] },
  }],
  statuses: [{ code: 'open', label: 'Open', closing: false, requiresVerb: null }, { code: 'locked', label: 'Certified', closing: true, requiresVerb: null }],
  lockOnSigning: true, starter: true,
};
const INSPECTION_TYPE = { code: 'lockout_inspection', name: 'Lockout inspection', regulated: true, levelNow: 'simple', packCode: 'safety_energy_control',
  statuses: [{ code: 'open', label: 'Open', closing: false }, { code: 'locked', label: 'Certified', closing: true }], fields: [], layout: INSPECTION_LAYOUT };
const INSPECTION = (over: Record<string, unknown> = {}) => ({
  id: 'i1', recordTypeCode: 'lockout_inspection', recordTypeName: 'Lockout inspection', siteId: 's1', siteName: 'Houma Plant', assetId: null, title: 'Inspection of LOTO-PRESS-3',
  status: 'open', fields: { procedure: 'd1', occurred_at: '2026-11-17T15:00:00Z', performed_by: 'u-ins', method: 'demonstration', uses_tagout: 'false' },
  recordVersion: 1, rowVersion: 3, closedAt: null, sealedRegulated: false, addenda: [], signatures: [], lockedAt: null, warnings: [], layoutVersion: 1, layout: INSPECTION_LAYOUT,
  ...over,
});
const SLOTS = (slot1 = 'open', slot2 = 'open') => [
  { slotNo: 1, label: 'Responsibility review', meaning: 'acknowledged', meaningLabel: 'Acknowledged', signerMode: 'group', state: slot1, reason: null, allowOverride: false, signatures: [] },
  { slotNo: 2, label: 'Certified by', meaning: 'certified', meaningLabel: 'Certified', signerMode: 'single', state: slot2, reason: null, allowOverride: false, signatures: [] },
];
const PEOPLE = { items: [{ id: 'u-me', fullName: 'Dana Whitfield' }, { id: 'u-ins', fullName: 'Sam Ortiz' }, { id: 'u-emp', fullName: 'Lee Park' }] };
const DEV_ENTRY = (over: Record<string, unknown> = {}) => ({
  id: 'e1', entryKind: 'deviation', seq: 1, fields: { description: 'Step 4 skipped', category: 'employee_knowledge_or_use', employee: 'u-emp' }, status: 'open', ...over,
});
const DETAIL_TABLE = (record: object, extra: Record<string, unknown> = {}) => ({
  '/api/v1/pack-records/types': { items: [INSPECTION_TYPE, MARKER_TYPE] },
  '/api/v1/pack-records/i1': record,
  '/api/v1/pack-records/i1/signature-slots': { items: SLOTS() },
  '/api/v1/pack-records/i1/signatures': { items: [] },
  '/api/v1/pack-records/i1/signatures/pending': { items: [] },
  '/api/v1/pack-records/i1/links': { items: [] },
  '/api/v1/pack-records/i1/entries': { items: [] },
  '/api/v1/pack-records/i1/eligible-inspectors': { items: [{ userId: 'u-ins', name: 'Sam Ortiz' }], count: 1, excluded: [{ userId: 'u-emp', name: 'Lee Park', reasonSet: 'authorized_employee' }] },
  '/api/v1/pack-records/i1/signature-policy': { level: 'simple', requires: ['password'], componentsRequired: 1 },
  '/api/v1/users': PEOPLE,
  // Run 12 R6b (disclosed amendment, F1017): the person fields read the record-scoped people route, never GET /users; the same people served there
  '/api/v1/pack-records/i1/people': { items: PEOPLE.items.map((p) => ({ id: p.id, name: p.fullName })) },
  '/api/v1/procedures': { items: [] },
  ...extra,
});

const MARKER_LAYOUT = {
  layoutVersion: 1,
  fields: [
    { code: 'procedure', label: 'Procedure', kind: 'document_ref', required: true },
    { code: 'marker_kind', label: 'Marker', kind: 'choice', choices: ['rarely_used'], required: true },
    { code: 'reason', label: 'Reason', kind: 'text', required: true, maxLength: 1000 },
    { code: 'approver', label: 'Approver', kind: 'user_ref', required: true },
    { code: 'effective_on', label: 'Effective on', kind: 'date', required: true },
  ],
  statuses: [{ code: 'proposed', label: 'Proposed', closing: false }, { code: 'active', label: 'Active', closing: false }, { code: 'ended', label: 'Ended', closing: true, requiresVerb: 'approve' }],
  slotSigners: { '1': 'approver' },
  userRefRequiresVerb: [{ field: 'approver', verb: 'approve', code: 'marker_approver_not_permitted', message: 'The approver must hold the approve permission for pack records at the record\'s site.' }],
};
const MARKER_TYPE = { code: 'procedure_inspection_marker', name: 'Procedure inspection marker', regulated: true, levelNow: 'simple', packCode: 'safety_energy_control',
  statuses: MARKER_LAYOUT.statuses, fields: [], layout: MARKER_LAYOUT };

const REGISTER_ROWS = [
  { id: 'd1', siteId: 's1', siteName: 'Houma Plant', procedureIdentifier: 'LOTO-PRESS-3', status: 'overdue', lastInspectionDate: '2025-10-01', nextDue: '2026-10-01', hardMaximumDate: '2026-10-01', inspector: 'Sam Ortiz', openDeviations: 2 },
  { id: 'd2', siteId: 's1', siteName: 'Houma Plant', procedureIdentifier: 'LOTO-SAW-1', status: 'never_inspected', lastInspectionDate: null, nextDue: '2027-03-31', hardMaximumDate: '2027-03-31', inspector: null, openDeviations: 0 },
  { id: 'd3', siteId: 's1', siteName: 'Houma Plant', procedureIdentifier: 'LOTO-PUMP-2', status: 'due_soon', lastInspectionDate: '2026-01-05', nextDue: '2027-01-05', hardMaximumDate: '2027-01-05', inspector: 'Sam Ortiz', openDeviations: 0 },
  { id: 'd4', siteId: 's1', siteName: 'Houma Plant', procedureIdentifier: 'LOTO-KILN-9', status: 'event_triggered', lastInspectionDate: '2026-06-01', nextDue: 'when used, maximum 2027-06-01', hardMaximumDate: '2027-06-01', inspector: 'Sam Ortiz', openDeviations: 0 },
  { id: 'd5', siteId: 's1', siteName: 'Houma Plant', procedureIdentifier: 'LOTO-FAN-4', status: 'current', lastInspectionDate: '2026-09-01', nextDue: '2027-09-01', hardMaximumDate: '2027-09-01', inspector: 'Lee Park', openDeviations: 0 },
];
const REGISTER_RUN = { code: 'cmp_lockout_inspections', title: 'Lockout inspection certificates', available: true, live: true, siteId: 's1', columns: [], rows: REGISTER_ROWS,
  total: 5, truncated: false, page: 1, pageSize: 0, maxRows: 5000, summary: { overdue: 1, neverInspected: 1, dueSoon: 1, eventTriggered: 1, current: 1, openDeviations: 2 }, emptyText: null };

// ------------------------------------------------------------------------------------------------ menu and routes (F727)

describe('Run 12 R3 inspections: no new shell menu item, a Safety sub-nav entry and lazy routes (F727, F744)', () => {
  it('R3F_MENU_GivenTheShellMenu_WhenRead_ThenItsCountIsUnchangedAndNoItemOpensTheInspections', () => {
    const all = MENU.flatMap((g) => g.items);
    expect(all.length, 'the shell menu does not grow in Run 12 R3 (F727): the count before R3').toBe(MENU_COUNT_BEFORE_R3);
    expect(all.filter((i) => i.label === 'Safety').length, 'the one Safety menu literal (F536)').toBe(1);
    expect(all.some((i) => i.route.startsWith('/safety/inspections') || (i.also ?? []).some((a) => a.startsWith('/safety/inspections'))),
      'no shell menu item for the register (the scheduling Inspections item is the regulated-inspection board, older than R3)').toBe(false);
    expect(all.filter((i) => i.label === 'Inspections').map((i) => i.route), 'the one Inspections item stays the scheduling board').toEqual(['/scheduling/inspections']);
  });

  it('R3F_ROUTES_GivenTheSafetyTree_WhenRead_ThenTheRegisterAndCertificateAreLazyWithTitleVerbAndLeaveGuard', () => {
    const reg = safetyRoutes.find((r) => r.path === 'inspections');
    const cert = safetyRoutes.find((r) => r.path === 'inspections/:id/certificate');
    for (const r of [reg, cert]) {
      expect(r, 'route declared').toBeTruthy();
      expect(r!.title).toMatch(/ - Wrenchwell$/);
      expect(r!.canActivate?.length).toBe(1);
      expect(r!.canDeactivate?.length).toBe(1);
      expect(typeof r!.loadComponent).toBe('function');
    }
  });

  it('R3F_SUBNAV_GivenAReportsViewer_WhenTheRegisterOpens_ThenTheSubNavLinksInspections', async () => {
    const o = await open('/safety/inspections', ['reports.view', 'pack_records.view'], { '/api/v1/packs/notices': NOTICE, '/api/v1/reports/compliance/cmp_lockout_inspections': REGISTER_RUN });
    const nav = o.el.querySelector('nav[aria-label="Safety screens"]');
    const link = [...(nav?.querySelectorAll('a') ?? [])].find((a) => text(a) === 'Inspections');
    expect(link?.getAttribute('href')).toBe('/safety/inspections');
  });
});

// The count of shell menu items before Run 12 R3 (F727: R3 adds none).
const MENU_COUNT_BEFORE_R3 = 98 + 1 + 1 + 1 + 1 + 1; // Run 16 R2 (disclosed amendment, F1841): + Vendor invoices (Parts, the INV-25d cross-order invoice list) // Run 15 R5 (disclosed amendment, F1679): + Food (Assets, the one Food menu literal of the lazy parent food, shown where the pack is on) // Run 13b R1 (disclosed amendment, F1530): + Healthcare (the one Healthcare menu literal of the lazy parent healthcare) // Run 14 R1 (disclosed amendment, F1313): + Refrigerant (Assets, the one Refrigerant menu literal) // MENU at head 082b0023 (shell/menu.ts unchanged by R3) // Run 13 R1 (disclosed amendment, F1241): + Fleet (Assets, the one Fleet menu literal of the lazy parent fleet)

// ------------------------------------------------------------------------------------------------ scr-saf-inspections (RPT-16)

describe('Run 12 R3 inspection register (SAF-33, RPT-16)', () => {
  it('R3F_REG_GivenTheShellOnAllSites_WhenOpened_ThenTheReportRequestCarriesThePersonsFirstSite', async () => {
    const o = await open('/safety/inspections', ['reports.view', 'pack_records.view', 'pack_records.create'], { '/api/v1/packs/notices': NOTICE }, '');
    const r = await request(o.http, '/api/v1/reports/compliance/cmp_lockout_inspections', 'GET', o.h);
    expect(r.request.params.get('siteId'), 'never asked without siteId (D2)').toBe('s1');
    r.flush(REGISTER_RUN);
    await settle(o.h);
    const rows = [...o.el.querySelectorAll('tr[data-ww-register]')];
    expect(rows.length).toBe(5);
    expect(rows.map((x) => text(x.querySelector('.ww-badge, ww-status-badge')))).toEqual(['Overdue', 'Never inspected', 'Due soon', 'When used', 'Current']);
    expect(text(rows[0])).toContain('2025-10-01');
    expect(text(rows[0])).toContain('Sam Ortiz');
    expect(text(rows[3])).toContain('when used, maximum 2027-06-01');
    expect(rows[0].querySelector('a.ww-rec')?.getAttribute('href'), 'the row opens the procedure').toBe('/safety/procedures/d1');
    const add = [...rows[1].querySelectorAll('a')].find((a) => text(a) === 'New inspection');
    const href = add?.getAttribute('href') ?? '';
    expect(href.split('?')[0], 'New inspection opens the generic new form of the inspection type').toBe('/records/pack/lockout_inspection/new');
    const q = new URLSearchParams(href.split('?')[1]);
    expect([q.get('procedure'), q.get('siteId')]).toEqual(['d2', 's1']);
    expect(text(o.el)).toContain('1 overdue, 1 never inspected, 1 due soon, 2 open deviations');
  });

  it('R3F_REG_GivenTheSiteSwitcherOnTheSecondSite_WhenOpened_ThenThatSiteIsAsked', async () => {
    const o = await open('/safety/inspections', ['reports.view'], { '/api/v1/packs/notices': NOTICE }, 's2');
    const r = await request(o.http, '/api/v1/reports/compliance/cmp_lockout_inspections', 'GET', o.h);
    expect(r.request.params.get('siteId')).toBe('s2');
    r.flush({ ...REGISTER_RUN, rows: [] });
    await settle(o.h);
    expect(text(o.el)).toContain('No procedure inspections at this site');
    expect(o.el.querySelector('tr[data-ww-register]')).toBeNull();
  });

  it('R3F_REG_GivenAPersonWithoutSites_WhenOpened_ThenNoReportRequestIsSent', async () => {
    const o = await open('/safety/inspections', ['reports.view'], { '/api/v1/packs/notices': NOTICE }, '', []);
    await settle(o.h);
    expect(o.http.match((r) => path(r) === '/api/v1/reports/compliance/cmp_lockout_inspections').length).toBe(0);
    expect(text(o.el)).toContain('You have no site');
  });

  it('R3F_REG_GivenThePackOff_WhenOpened_ThenNotSetUpIsShownNotAnError', async () => {
    const o = await open('/safety/inspections', ['reports.view'], { '/api/v1/packs/notices': NOTICE });
    (await request(o.http, '/api/v1/reports/compliance/cmp_lockout_inspections', 'GET', o.h)).flush(
      { code: 'report_not_available', detail: 'The energy control pack is not on for this organization.', status: 422 }, { status: 422, statusText: 'Unprocessable' });
    await settle(o.h);
    expect(text(o.el)).toContain('The inspection register is not set up');
  });
});

// ------------------------------------------------------------------------------------------------ the inspection detail

describe('Run 12 R3 lockout inspection detail (SAF-27 to SAF-32)', () => {
  const EDITOR = ['pack_records.view', 'pack_records.edit', 'pack_records.sign', 'pack_records.create'];

  it('R3F_FORM_GivenARequiredWhenField_WhenItsConditionHolds_ThenItIsDrawnAndMarkedNeededToCertify', async () => {
    const o = await open('/records/pack/lockout_inspection/i1', EDITOR, DETAIL_TABLE(INSPECTION()));
    expect(field(o.el, /^Method note/), 'method_note is drawn only while method is other').toBeNull();
    expect(field(o.el, /^Tag topic A/), 'a tag topic is drawn only while the procedure uses tags only').toBeNull();
    expect(field(o.el, /^Procedure uses tags only/), 'a hidden derived field is never drawn').toBeNull();
    expect(text(o.el.querySelector('label[for="pf-method"]'))).toContain('Needed to certify');
    fill(o.el, /^Method used/, 'other');
    await settle(o.h);
    expect(field(o.el, /^Method note/), 'drawn once method is other').not.toBeNull();
    expect(text(o.el.querySelector('label[for="pf-method_note"]'))).toContain('Needed to certify');
    expect((field(o.el, /^Date of inspection/) as HTMLInputElement).type).toBe('datetime-local');
  });

  it('R3F_ZONE_GivenADatetimeField_WhenShownAndChanged_ThenItReadsOnTheSitesWallClockWithTheZoneNamedAndIsSentAsAnInstant_F755', async () => {
    const o = await open('/records/pack/lockout_inspection/i1', EDITOR, DETAIL_TABLE(INSPECTION()));
    const at = field(o.el, /^Date of inspection/) as HTMLInputElement;
    expect(at.value, '15:00Z is 09:00 at the Houma Plant (America/Chicago, CST)').toBe('2026-11-17T09:00');
    expect(text(o.el.querySelector('#pf-occurred_at-z'))).toBe('Time in the site time zone (America/Chicago).');
    expect(at.getAttribute('aria-describedby')).toBe('pf-occurred_at-z');
    fill(o.el, /^Date of inspection/, '2026-11-17T10:30');
    submit(o.el, 'pack-record');
    const patch = await request(o.http, '/api/v1/pack-records/i1', 'PATCH', o.h);
    expect(patch.request.body.fields, 'read in the site zone, sent as an instant with Z').toEqual({ occurred_at: '2026-11-17T16:30:00.000Z' });
  });

  it('R3F_ZONE_GivenAnUnchangedDatetime_WhenAnotherFieldIsSaved_ThenTheInstantIsNotSent_F755', async () => {
    const o = await open('/records/pack/lockout_inspection/i1', EDITOR, DETAIL_TABLE(INSPECTION({ siteId: 's2' })));
    expect((field(o.el, /^Date of inspection/) as HTMLInputElement).value, 'the record site zone, not the shell site').toBe('2026-11-17T08:00');
    expect(text(o.el.querySelector('#pf-occurred_at-z'))).toContain('America/Denver');
    fill(o.el, /^Method used/, 'walk_through');
    submit(o.el, 'pack-record');
    const patch = await request(o.http, '/api/v1/pack-records/i1', 'PATCH', o.h);
    expect(patch.request.body.fields).toEqual({ method: 'walk_through' });
  });

  it('R3F_FORM_GivenTheStoredTagFact_WhenOpened_ThenTheTagTopicsAreDrawn', async () => {
    const o = await open('/records/pack/lockout_inspection/i1', EDITOR, DETAIL_TABLE(INSPECTION({ fields: { ...INSPECTION().fields, uses_tagout: 'true' } })));
    expect(field(o.el, /^Tag topic A/)).not.toBeNull();
  });

  it('R3F_CERTIFY_GivenRequiredFieldsMissing_WhenTheInspectorCertifies_ThenEachNamedFieldShowsItsErrorAndTheListNamesThem', async () => {
    const o = await open('/records/pack/lockout_inspection/i1', EDITOR, DETAIL_TABLE(INSPECTION(), { '/api/v1/pack-records/i1/signature-slots': { items: SLOTS('open', 'open') } }));
    const certify = button(o.el, /^Certify/);
    expect(certify, 'slot 2 (meaning certified) offers Certify').toBeTruthy();
    expect(button(o.el, /^Acknowledge/), 'slot 1 (meaning acknowledged) offers Acknowledge').toBeTruthy();
    certify!.click();
    await settle(o.h);
    await pump(o.http, DETAIL_TABLE(INSPECTION()), 2);
    fill(o.el, /^Password/, 'pw');
    submit(o.el, 'pack-sign');
    const post = await request(o.http, '/api/v1/pack-records/i1/signatures', 'POST', o.h);
    expect(post.request.body.slotNo).toBe(2);
    post.flush({ code: 'required_fields_missing', detail: 'Complete these before certifying: deviations_found, result, deviation.', fields: ['deviations_found', 'result', 'deviation'], status: 422 },
      { status: 422, statusText: 'Unprocessable' });
    await settle(o.h);
    expect(o.el.querySelector('form[data-ww-form="pack-sign"]'), 'the dialog closes').toBeNull();
    expect(text(o.el.querySelector('#pf-deviations_found-e'))).toBe('Needed to certify.');
    expect(text(o.el.querySelector('#pf-result-e'))).toBe('Needed to certify.');
    expect(o.el.querySelector('#pf-method-e'), 'a field the refusal does not name carries no error').toBeNull();
    const list = text(o.el.querySelector('[data-testid="pack-certify-missing"]'));
    expect(list).toContain('Deviations found');
    expect(list).toContain('Result');
    expect(list, 'an entry kind needed at certify is named by its label').toContain('Deviation or inadequacy');
  });

  it('R3F_INSPECTOR_GivenAnIneligibleInspector_WhenSaved_ThenTheRefusalShowsUnderPerformedBy', async () => {
    const o = await open('/records/pack/lockout_inspection/i1', EDITOR, DETAIL_TABLE(INSPECTION()));
    fill(o.el, /^Performed by/, 'u-emp');
    submit(o.el, 'pack-record');
    const patch = await request(o.http, '/api/v1/pack-records/i1', 'PATCH', o.h);
    expect(patch.request.body.fields).toEqual({ performed_by: 'u-emp' });
    patch.flush({ code: 'inspector_not_eligible', detail: 'This person cannot be the inspector of this procedure: they use it or are authorized on it.', field: 'performed_by',
      reason_set: 'authorized_employee', status: 409 }, { status: 409, statusText: 'Conflict' });
    await settle(o.h);
    expect(text(o.el.querySelector('#pf-performed_by-e'))).toContain('cannot be the inspector');
    expect(button(o.el, /^Read it again/), 'not a concurrent-save conflict').toBeUndefined();
  });

  it('R3F_ACK_GivenALockedInspection_WhenARosterMemberAcknowledges_ThenSlot1IsSignedAndTheReviewReadsAfterCertification', async () => {
    const locked = INSPECTION({ status: 'locked', lockedAt: '2026-11-17T16:00:00Z', closedAt: '2026-11-17T16:00:00Z', sealedRegulated: true, eligibleInspectorsApplicable: true }); /* Run 12 RF-D (disclosed amendment, O-1): fixture gains eligibleInspectorsApplicable true (the certificate link follows the inspectors read); no assertion changed */
    const table = DETAIL_TABLE(locked, {
      '/api/v1/pack-records/i1/signature-slots': { items: SLOTS('open', 'signed') },
      '/api/v1/pack-records/i1/signatures/pending': { items: [
        { slotNo: 1, userId: 'u-me', name: 'Dana Whitfield', state: 'pending', signedAt: null },
        { slotNo: 1, userId: 'u-emp', name: 'Lee Park', state: 'signed', signedAt: '2026-11-17T18:30:00Z' },
        { slotNo: 1, userId: 'u-ins', name: 'Sam Ortiz', state: 'signed', signedAt: '2026-11-17T15:30:00Z' },
      ] },
    });
    const o = await open('/records/pack/lockout_inspection/i1', EDITOR, table);
    expect(o.el.querySelector('[data-testid="pack-locked"]'), 'the locked banner').not.toBeNull();
    expect(o.el.querySelector('form[data-ww-form="pack-record"] button[type="submit"]'), 'no edit of a locked record').toBeNull();
    const roster = [...o.el.querySelectorAll('table')].find((t) => /Lee Park/.test(text(t)));
    expect(text(roster), 'a review after the lock').toContain('Reviewed after certification');
    expect(text(roster), 'me on the roster').toContain('Dana Whitfield (you)');
    expect((text(roster).match(/Reviewed after certification/g) ?? []).length, 'a review before the lock reads as signed').toBe(1);
    const ack = button(o.el, /^Acknowledge/);
    expect(ack, 'slot 1 is still acknowledged after the lock (allow_after_lock)').toBeTruthy();
    expect(button(o.el, /^Certify/), 'slot 2 is signed').toBeUndefined();
    ack!.click();
    await settle(o.h);
    await pump(o.http, table, 2);
    fill(o.el, /^Password/, 'pw');
    submit(o.el, 'pack-sign');
    const post = await request(o.http, '/api/v1/pack-records/i1/signatures', 'POST', o.h);
    expect(post.request.body.slotNo).toBe(1);
    expect(post.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
    post.flush({ id: 'sig9' });
    await settle(o.h);
    expect(o.el.querySelector('form[data-ww-form="pack-sign"]')).toBeNull();
    expect(o.el.querySelector('[data-testid="pack-inspectors"]'), 'no eligible-inspector choice after the certification').toBeNull();
    expect(o.el.querySelector('a[href="/safety/inspections/i1/certificate"]'), 'the certificate of a certified inspection').not.toBeNull();
  });

  it('R3F_INSPECTORS_GivenAnEditor_WhenOpened_ThenEligibleNamesAndExcludedWithReasonsAreShown', async () => {
    const o = await open('/records/pack/lockout_inspection/i1', EDITOR, DETAIL_TABLE(INSPECTION({ eligibleInspectorsApplicable: true }))); /* Run 12 RF-D (disclosed amendment, O-1): fixture gains eligibleInspectorsApplicable true; no assertion changed */
    const panel = o.el.querySelector('[data-testid="pack-inspectors"]');
    expect(text(panel)).toContain('Sam Ortiz');
    expect(text(panel)).toContain('1 eligible');
    const cells = [...(panel?.querySelectorAll('[data-testid="pack-inspectors-excluded"] tbody td') ?? [])].map((c) => text(c));
    expect(cells).toEqual(['Lee Park', 'Authorized on this procedure']);
  });

  it('R3F_INSPECTORS_GivenAnyTypeCodeWhoseRecordAnswersTheRead_WhenOpened_ThenThePanelIsShown_F750', async () => {
    const other = INSPECTION({ recordTypeCode: 'site_audit_x', recordTypeName: 'Synthetic audit', eligibleInspectorsApplicable: true }); /* Run 12 RF-D (disclosed amendment, O-1): fixture gains eligibleInspectorsApplicable true; no assertion changed */
    const o = await open('/records/pack/site_audit_x/i1', EDITOR, DETAIL_TABLE(other));
    expect(text(o.el.querySelector('[data-testid="pack-inspectors"]')), 'data-driven: no record type is named in the detail').toContain('Sam Ortiz');
  });

  it('R3F_INSPECTORS_GivenAViewOnlyPerson_WhenOpened_ThenNoExcludedNamesAreShown', async () => {
    const o = await open('/records/pack/lockout_inspection/i1', ['pack_records.view'], DETAIL_TABLE(INSPECTION({ eligibleInspectorsApplicable: true }))); /* Run 12 RF-D (disclosed amendment, O-1): fixture gains eligibleInspectorsApplicable true; no assertion changed */
    const panel = o.el.querySelector('[data-testid="pack-inspectors"]');
    expect(text(panel)).toContain('Sam Ortiz');
    expect(panel?.querySelector('[data-testid="pack-inspectors-excluded"]'), 'excluded names only for editors').toBeNull();
  });
});

// ------------------------------------------------------------------------------------------------ deviations (SAF-31)

describe('Run 12 R3 deviations panel (SAF-31)', () => {
  const EDITOR = ['pack_records.view', 'pack_records.edit', 'pack_records.approve'];
  const locked = () => INSPECTION({ status: 'locked', lockedAt: '2026-11-17T16:00:00Z', closedAt: '2026-11-17T16:00:00Z', sealedRegulated: true });

  it('R3F_DEV_GivenAnOpenDeviation_WhenResolvedAccepted_ThenThePostCarriesOutcomeAndReason', async () => {
    const o = await open('/records/pack/lockout_inspection/i1', EDITOR, DETAIL_TABLE(locked(), { '/api/v1/pack-records/i1/entries': { items: [DEV_ENTRY()] } }));
    const panel = o.el.querySelector('[data-testid="pack-deviations"]') as HTMLElement;
    expect(text(panel)).toContain('Step 4 skipped');
    expect(text(panel)).toContain('Lee Park');
    expect(o.el.querySelectorAll('[data-entry-kind="deviation"]').length, 'the generic entries panel does not draw deviations again').toBe(0);
    button(panel, /^Resolve deviation 1/)!.click();
    await settle(o.h);
    submit(o.el, 'pack-deviation-resolve');
    await settle(o.h);
    expect(text(o.el.querySelector('#pd-outcome-e'))).toBe('Choose the outcome.');
    expect(o.http.match((r) => r.method === 'POST').length, 'nothing sent before the dialog is complete').toBe(0);
    fill(o.el, /^Outcome/, 'accepted');
    fill(o.el, /^Reason/, 'Accepted by the safety person');
    submit(o.el, 'pack-deviation-resolve');
    const post = await request(o.http, '/api/v1/pack-records/i1/deviations/e1/resolve', 'POST', o.h);
    expect(post.request.body).toEqual({ outcome: 'accepted', reason: 'Accepted by the safety person' });
    expect(post.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
    post.flush({ ...DEV_ENTRY(), status: 'accepted' });
    await settle(o.h);
    (await request(o.http, '/api/v1/pack-records/i1/entries', 'GET', o.h)).flush({ items: [DEV_ENTRY({ status: 'accepted', statusReason: 'Accepted by the safety person' })] });
    await settle(o.h);
    expect(text(o.el.querySelector('[data-testid="pack-deviations"]'))).toContain('Accepted');
  });

  it('R3F_DEV_GivenAPersonWithoutApprove_WhenResolving_ThenOnlyClosedIsOfferedAndAShortReasonIsRefused', async () => {
    const o = await open('/records/pack/lockout_inspection/i1', ['pack_records.view', 'pack_records.edit'], DETAIL_TABLE(INSPECTION(), { '/api/v1/pack-records/i1/entries': { items: [DEV_ENTRY()] } }));
    button(o.el, /^Resolve deviation 1/)!.click();
    await settle(o.h);
    const options = [...(field(o.el, /^Outcome/) as unknown as HTMLSelectElement).options].map((x) => x.value).filter(Boolean);
    expect(options).toEqual(['closed']);
    fill(o.el, /^Outcome/, 'closed');
    fill(o.el, /^Reason/, 'ok');
    submit(o.el, 'pack-deviation-resolve');
    await settle(o.h);
    expect(text(o.el.querySelector('#pd-reason-e'))).toBe('Give a reason of 3 to 500 characters.');
    expect(o.http.match((r) => r.method === 'POST').length).toBe(0);
  });

  it('R3F_DEV_GivenALockedInspection_WhenADeviationIsRecordedAndARetrainingFollowUpMade_ThenBothPostTheirBodies', async () => {
    const o = await open('/records/pack/lockout_inspection/i1', EDITOR, DETAIL_TABLE(locked(), { '/api/v1/pack-records/i1/entries': { items: [DEV_ENTRY()] } }));
    button(o.el, /^Record deviation/)!.click();
    await settle(o.h);
    fill(o.el, /^Description/, 'Tag missing on valve 2');
    fill(o.el, /^Category/, 'procedure_inadequacy');
    submit(o.el, 'pack-deviation');
    const rec = await request(o.http, '/api/v1/pack-records/i1/deviations', 'POST', o.h);
    expect(rec.request.body).toEqual({ description: 'Tag missing on valve 2', category: 'procedure_inadequacy', employee: null });
    rec.flush({ id: 'e2' }, { status: 201, statusText: 'Created' });
    await settle(o.h);
    (await request(o.http, '/api/v1/pack-records/i1/entries', 'GET', o.h)).flush({ items: [DEV_ENTRY()] });
    await settle(o.h);
    button(o.el, /^Follow-up for deviation 1/)!.click();
    await settle(o.h);
    fill(o.el, /^Follow-up/, 'retraining');
    await settle(o.h);
    submit(o.el, 'pack-deviation-follow');
    await settle(o.h);
    expect(text(o.el.querySelector('#pd-assignee-e'))).toBe('Choose the person who gives the retraining.');
    fill(o.el, /^Retraining given by/, 'u-ins');
    submit(o.el, 'pack-deviation-follow');
    const fu = await request(o.http, '/api/v1/pack-records/i1/deviations/e1/follow-up', 'POST', o.h);
    expect(fu.request.body).toEqual({ kind: 'retraining', assigneeUserId: 'u-ins' });
    fu.flush({ entryId: 'e1', kind: 'retraining', workOrderId: null, reviewTaskId: 't1', linkId: 'l1' }, { status: 201, statusText: 'Created' });
    await settle(o.h);
    expect(text(o.el.querySelector('[data-testid="pack-deviations"]'))).toContain('Retraining task created.');
  });

  it('R3F_DEV_GivenAnEmployeeDeviationWithoutEmployee_WhenRefused_ThenTheMessageShowsUnderEmployee', async () => {
    const o = await open('/records/pack/lockout_inspection/i1', EDITOR, DETAIL_TABLE(INSPECTION({ fields: { ...INSPECTION().fields, deviations_found: 'yes' } })));
    button(o.el, /^Record deviation/)!.click();
    await settle(o.h);
    fill(o.el, /^Description/, 'Did not try out the start button');
    fill(o.el, /^Category/, 'employee_knowledge_or_use');
    submit(o.el, 'pack-deviation');
    (await request(o.http, '/api/v1/pack-records/i1/deviations', 'POST', o.h)).flush(
      { code: 'fields_invalid', detail: "Name the employee for a deviation in an employee's knowledge or use of the procedure.", field: 'employee', status: 422 },
      { status: 422, statusText: 'Unprocessable' });
    await settle(o.h);
    expect(text(o.el.querySelector('#pd-emp-e'))).toContain('Name the employee');
    expect(o.el.querySelector('form[data-ww-form="pack-deviation"]'), 'the dialog stays open with the entries').not.toBeNull();
  });
});

// ------------------------------------------------------------------------------------------------ marker (SAF-26)

describe('Run 12 R3 procedure inspection marker (SAF-26)', () => {
  it('R3F_MARKER_GivenAnApproverWithoutApprove_WhenCreated_ThenTheRefusalShowsUnderApprover', async () => {
    const o = await open('/records/pack/procedure_inspection_marker/new?procedure=d1&siteId=s1', ['pack_records.view', 'pack_records.create'],
      { '/api/v1/pack-records/types': { items: [INSPECTION_TYPE, MARKER_TYPE] }, '/api/v1/users': PEOPLE });
    expect((field(o.el, /^Procedure/) as HTMLInputElement).value, 'the link names the procedure').toBe('d1');
    fill(o.el, /^Title/, 'LOTO-KILN-9 rarely used');
    fill(o.el, /^Marker/, 'rarely_used');
    fill(o.el, /^Reason/, 'Used twice a year');
    fill(o.el, /^Approver/, 'u-emp');
    fill(o.el, /^Effective on/, '2026-11-18');
    submit(o.el, 'pack-record-new');
    const post = await request(o.http, '/api/v1/pack-records', 'POST', o.h);
    expect(post.request.body.recordTypeCode).toBe('procedure_inspection_marker');
    expect(post.request.body.siteId).toBe('s1');
    expect(post.request.body.fields).toEqual({ procedure: 'd1', marker_kind: 'rarely_used', reason: 'Used twice a year', approver: 'u-emp', effective_on: '2026-11-18' });
    post.flush({ code: 'marker_approver_not_permitted', detail: "The approver must hold the approve permission for pack records at the record's site.", status: 422 },
      { status: 422, statusText: 'Unprocessable' });
    await settle(o.h);
    expect(text(o.el.querySelector('#nf-approver-e'))).toContain('must hold the approve permission');
    expect((field(o.el, /^Reason/) as HTMLInputElement).value, 'the entries are kept').toBe('Used twice a year');
  });

  it('R3F_MARKER_GivenAProposedMarker_WhenOpened_ThenSlot1OffersApprove', async () => {
    const marker = { ...INSPECTION({ id: 'i1', recordTypeCode: 'procedure_inspection_marker', recordTypeName: 'Procedure inspection marker', status: 'proposed',
      fields: { procedure: 'd1', marker_kind: 'rarely_used', reason: 'Used twice a year', approver: 'u-me', effective_on: '2026-11-18' }, layout: MARKER_LAYOUT }) };
    const table: Record<string, unknown> = DETAIL_TABLE(marker, {
      '/api/v1/pack-records/i1/signature-slots': { items: [{ slotNo: 1, label: 'Approved by', meaning: 'approved', meaningLabel: 'Approved', signerMode: 'single', state: 'open', reason: null, allowOverride: false, signatures: [] }] },
    });
    delete table['/api/v1/pack-records/i1/eligible-inspectors'];
    const o = await open('/records/pack/procedure_inspection_marker/i1', ['pack_records.view', 'pack_records.sign'], table);
    /* Run 12 RF-D (disclosed amendment, O-1): a record without eligibleInspectorsApplicable is never asked for eligible inspectors
       (RFD_O1 pins that no request is made), so the 404 flush of the F750 design is removed; every assertion below is kept. */
    await settle(o.h);
    expect(button(o.el, /^Approve/)).toBeTruthy();
    expect(o.el.querySelector('[data-testid="pack-inspectors"]'), 'no panel when the eligible-inspectors read answers 404').toBeNull();
    expect(text(o.el), 'a 404 there is not an error of the page').not.toContain('The change was not saved');
    expect(o.el.querySelector('[data-testid="pack-deviations"]')).toBeNull();
  });
});

// ------------------------------------------------------------------------------------------------ certificate (SAF-32-AC4)

describe('Run 12 R3 inspection certificate (SAF-32-AC4)', () => {
  const CERT = {
    recordId: 'i1', procedureIdentifier: 'LOTO-PRESS-3', revisionNo: 2, equipment: ['P-3 Press 3'], inspectionDate: '2026-11-17', employees: ['Lee Park'], pendingCount: 1,
    performedBy: 'Sam Ortiz', method: 'demonstration', result: 'satisfactory', openDeviationsAtCertification: 0, signerName: 'Sam Ortiz', meaning: 'certified', level: 'simple',
    hash: 'abcdef012345', hashAlg: 'sha256', layoutVersion: 1, signedAt: '2026-11-17T16:00:00Z', status: 'locked',
  };

  it('R3F_CERT_GivenTheRecordId_WhenTheQrTargetIsBuilt_ThenItOpensTheInspectionRecord', () => {
    expect(certificateTarget('https://ww.example.test/', 'i1')).toBe('https://ww.example.test/records/pack/lockout_inspection/i1');
  });

  it('R3F_CERT_GivenACertifiedInspection_WhenOpened_ThenTheCertificateAndItsQrAreShown', async () => {
    const o = await open('/safety/inspections/i1/certificate', ['pack_records.view'], { '/api/v1/pack-records/i1/certificate': CERT });
    for (let i = 0; i < 10 && !o.el.querySelector('svg[role="img"]'); i++) await settle(o.h);
    expect(text(o.el)).toContain('Inspection certificate');
    expect(text(o.el)).toContain('LOTO-PRESS-3');
    expect(text(o.el)).toContain('Sam Ortiz');
    expect(text(o.el)).toContain('1 still to acknowledge');
    expect(text(o.el)).toContain('abcdef012345');
    expect(text(o.el), 'never a compliance statement').not.toMatch(/compliant|complies/i);
    const qr = o.el.querySelector('svg[role="img"]');
    expect(qr?.getAttribute('aria-label')).toBe('QR code for LOTO-PRESS-3');
    expect(o.el.querySelector('a[href="/records/pack/lockout_inspection/i1"]'), 'back to the record').not.toBeNull();
  });

  it('R3F_CERT_GivenAnInspectionNotCertified_WhenOpened_ThenItSaysSoNotAnError', async () => {
    const o = await open('/safety/inspections/i1/certificate', ['pack_records.view'], {});
    (await request(o.http, '/api/v1/pack-records/i1/certificate', 'GET', o.h)).flush(
      { code: 'record_not_certified', detail: 'This inspection is not certified yet.', status: 409 }, { status: 409, statusText: 'Conflict' });
    await settle(o.h);
    expect(text(o.el)).toContain('This inspection is not certified yet');
  });
});

// ------------------------------------------------------------------------------------------------ helpers (pure)

describe('Run 12 R3 layout helpers (B-11, F503)', () => {
  it('R3F_HELPERS_GivenTheInspectionLayout_WhenDrawn_ThenHiddenFieldsAreDroppedAndConditionsHold', () => {
    const fields = layoutFields(INSPECTION_LAYOUT as never, null);
    expect(fields.map((f) => f.code)).not.toContain('uses_tagout');
    expect(fields.find((f) => f.code === 'method')?.certify).toBe(true);
    expect(fields.find((f) => f.code === 'method_note')?.when).toEqual({ fieldKey: 'method', in: ['other'] });
    expect(shownFields(fields, { method: 'demonstration' }).map((f) => f.code)).not.toContain('method_note');
    expect(shownFields(fields, { method: 'other' }).map((f) => f.code)).toContain('method_note');
    expect(shownFields(fields, {}, { tag_topic_a: 'x' }).map((f) => f.code), 'a field a refusal names is drawn').toContain('tag_topic_a');
  });

  it('R3F_HELPERS_GivenCodedRefusals_WhenRead_ThenTheFieldsAreNamed', () => {
    const fields = layoutFields(MARKER_LAYOUT as never, null);
    const marker = { status: 422, body: { code: 'marker_approver_not_permitted', detail: 'No approve right.' } };
    expect(codedFieldErrors(marker, fields, MARKER_LAYOUT as never)).toEqual({ approver: 'No approve right.' });
    expect(codedFieldErrors({ status: 409, body: { code: 'other', detail: 'x' } }, fields, MARKER_LAYOUT as never)).toEqual({});
    expect(certifyMissing({ status: 422, body: { code: 'required_fields_missing', fields: ['result', 3] } })).toEqual(['result']);
    expect(certifyMissing({ status: 422, body: { code: 'fields_invalid', fields: ['result'] } })).toEqual([]);
  });
});
