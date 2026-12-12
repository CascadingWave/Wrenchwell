import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component } from '@angular/core';
import { Route, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { routes as appRoutes } from '../../app.routes';

/**
 * Run 12 R6 screens (B30, red first): the generic pack record screens for the R6 types (SAF-11, SAF-65, SAF-66, SAF-68; S33; F909, F912,
 * F920, F980; F1006). A test type shaped like the incident (layout field kinds list and detail_only, close_requires, statuses open,
 * investigating, closed); synthetic data, no pack literal needed for the generic behaviour.
 * - A list field chooses from the values its layout carries (F1006): the active ones; a held value that is no longer offered stays shown.
 * - A detail-only text field states its cap ("Up to N characters.") and refuses longer text with the server's wording; the list search never
 *   offers it as a field.
 * - Create corrective work order (open record, pack_records.edit and work_orders.create): POST /pack-records/{id}/corrective-work-orders with
 *   X-Client-Operation-Id; 409 record_sealed is shown in the dialog with the entries kept; not offered on a closed record.
 * - A refused close (409 close_requirements_open) lists each item; the record's retention line (GET /pack-records/{id}/retention).
 */

const ME = 'u-me';
const SITE = { id: 's1', name: 'Plant 2', shortCode: 'P2', city: 'Albany', country: 'US', timeZone: 'America/New_York', status: 'active' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: ME, name: 'Dana Ortiz', email: 'dana@acme.test' },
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

const button = (root: ParentNode, label: RegExp) => [...root.querySelectorAll('button')].find((b) => label.test(text(b))) as HTMLButtonElement | undefined;

@Component({ template: '' })
class Blank {}

function routeAt(paths: string[], list: Routes = appRoutes, prefix = ''): { full: string; route: Route } | undefined {
  for (const r of list) {
    const full = [prefix, r.path ?? ''].filter((x) => x !== '').join('/');
    if (paths.includes(full) && (r.loadChildren || r.loadComponent)) return { full, route: r };
    const inner = r.children ? routeAt(paths, r.children, full) : undefined;
    if (inner) return inner;
  }
  return undefined;
}

const TYPE_CODE = 'test_incident';
const STATUSES = [{ code: 'open', label: 'Open', closing: false }, { code: 'investigating', label: 'Investigating', closing: false }, { code: 'closed', label: 'Closed', closing: true }];
const LAYOUT = {
  layoutVersion: 1, lockOnSigning: false, statuses: STATUSES,
  fields: [
    { code: 'incident_type', label: 'Incident type', kind: 'list', list: 'test_incident_type', required: true,
      values: [{ code: 'near_miss', label: 'Near miss', active: true }, { code: 'unsafe_condition', label: 'Unsafe condition', active: true }, { code: 'other', label: 'Other', active: false }] },
    { code: 'occurred_at', label: 'Occurred at', kind: 'datetime', required: true },
    { code: 'what_happened', label: 'What happened', kind: 'text', maxLength: 2000, detailOnly: true },
  ],
  closeRequires: [{ kind: 'slots_signed', slots: [1], message: 'The incident needs its approval signature before it closes.' }],
};
const TYPE = {
  code: TYPE_CODE, name: 'Incident (test)', regulated: true, levelNow: 'simple', packCode: 'test_pack', statuses: STATUSES, layout: LAYOUT,
  fields: [
    { code: 'incident_type', label: 'Incident type', kind: 'list', required: true },
    { code: 'what_happened', label: 'What happened', kind: 'text', required: false, maxLength: 2000 },
  ],
};
const RECORD = (o: Record<string, unknown> = {}) => ({
  id: 'inc1', recordTypeCode: TYPE_CODE, siteId: 's1', assetId: 'a-press4', title: 'INC-0007', status: 'open',
  fields: { incident_type: 'near_miss', occurred_at: '2027-05-13T01:40:00Z', what_happened: 'Press cycled during die change' },
  recordVersion: 1, rowVersion: 1, closedAt: null, sealedRegulated: false, addenda: [], signatures: [], layoutVersion: 1, lockedAt: null, layout: LAYOUT, ...o,
});
const RETENTION = { recordId: 'inc1', recordTypeCode: TYPE_CODE, retainUntil: null, status: 'keep', text: 'No period stated by the source; kept until you set one' };
const COMMON: Record<string, unknown> = {
  '/api/v1/pack-records/types': [TYPE], '/api/v1/pack-records': { items: [RECORD()], total: 1 }, '/api/v1/pack-records/inc1': RECORD(), '/api/v1/sites': [SITE],
  '/api/v1/pack-records/inc1/signature-slots': [], '/api/v1/pack-records/inc1/signatures': [], '/api/v1/pack-records/inc1/signatures/pending': [],
  '/api/v1/pack-records/inc1/links': [], '/api/v1/pack-records/inc1/entries': [], '/api/v1/pack-records/inc1/retention': RETENTION, '/api/v1/users': { items: [] },
  '/api/v1/work-orders/lookups': { priorities: [{ valueId: 'p-high', label: 'High', rank: 1 }, { valueId: 'p-low', label: 'Low', rank: 3 }] },
};
const ALL = ['pack_records.view', 'pack_records.create', 'pack_records.edit', 'pack_records.sign', 'work_orders.create', 'records.export', 'reports.export'];

async function open(url: string, permissions = ALL, table: Record<string, unknown> = {}) {
  const hit = routeAt(['records/pack']);
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      ...(hit ? [{ path: hit.full, loadChildren: hit.route.loadChildren, canActivate: hit.route.canActivate } as Route] : []),
      { path: '**', component: Blank },
    ])],
  });
  const http = TestBed.inject(HttpTestingController);
  signInAs(permissions);
  const all = { ...COMMON, ...table };
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await pump(http, all);
  await nav;
  await settle(h);
  await pump(http, all, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http, all };
}

describe('Run 12 R6 screens: list and detail-only fields of a pack record layout (S33, SAF-11 AC2, SAF-65 K-PRV2, F1006)', () => {
  it('the new record form draws a list field as a choice of its active values (an inactive value is not offered) and sends the code', async () => {
    const { el, h, http } = await open(`/records/pack/${TYPE_CODE}/new`);
    const sel = field(el, /^Incident type/) as HTMLSelectElement | null;
    expect(sel?.tagName, 'the list field is a select').toBe('SELECT');
    const options = [...sel!.options].map((o) => text(o));
    expect(options).toContain('Near miss');
    expect(options).toContain('Unsafe condition');
    expect(options.some((o) => /^Other/.test(o)), 'a deactivated value is not offered on a new record').toBe(false);
    const f = el.querySelector('form[data-ww-form="pack-record-new"]')!;
    fill(f, /^Title/, 'INC-0008');
    fill(f, /^Incident type/, 'unsafe_condition');
    fill(f, /^Occurred at/, '2027-05-12T21:40');
    await settle(h);
    button(f, /^Create$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/pack-records', 'POST', h);
    expect((req.request.body as { fields: Record<string, unknown> }).fields['incident_type']).toBe('unsafe_condition');
  });

  it('a record that holds a value no longer offered shows it by its label, marked, and keeps it selected', async () => {
    const { el } = await open(`/records/pack/${TYPE_CODE}/inc1`, ALL, { '/api/v1/pack-records/inc1': RECORD({ fields: { incident_type: 'other', occurred_at: '2027-05-13T01:40:00Z' } }) });
    const sel = field(el, /^Incident type/) as HTMLSelectElement;
    expect(sel.tagName).toBe('SELECT');
    expect(text(sel.selectedOptions[0])).toBe('Other (no longer offered)');
  });

  it('a detail-only text field states its cap and refuses longer text with the server wording (no create sent)', async () => {
    const { el, h, http } = await open(`/records/pack/${TYPE_CODE}/new`);
    const f = el.querySelector('form[data-ww-form="pack-record-new"]')!;
    expect(text(f)).toContain('Up to 2000 characters.');
    fill(f, /^Title/, 'INC-0009');
    fill(f, /^Incident type/, 'near_miss');
    fill(f, /^Occurred at/, '2027-05-12T21:40');
    fill(f, /^What happened/, 'x'.repeat(2001));
    await settle(h);
    button(f, /^Create$/)!.click();
    await settle(h);
    expect(text(f)).toContain('What happened allows up to 2000 characters.');
    expect(http.match((r) => path(r) === '/api/v1/pack-records' && r.method === 'POST').length).toBe(0);
  });

  it('the list search never offers a detail-only field (its text stays on the detail)', async () => {
    const { el } = await open(`/records/pack/${TYPE_CODE}`);
    const sel = el.querySelector('#pk-field') as HTMLSelectElement | null;
    expect(sel, 'the field search is offered').not.toBeNull();
    const options = [...sel!.options].map((o) => text(o));
    expect(options).toContain('Incident type');
    expect(options).not.toContain('What happened');
  });
});

describe('Run 12 R6 screens: incident actions on the pack record detail (SAF-66 AC1, F909, F920, F980)', () => {
  it('Create corrective work order posts title, priority and the record asset with X-Client-Operation-Id, then names the order', async () => {
    const { el, h, http } = await open(`/records/pack/${TYPE_CODE}/inc1`);
    button(el, /^Create corrective work order$/)!.click();
    await settle(h);
    await pump(http, COMMON, 3);
    await settle(h);
    const f = document.querySelector('form[data-ww-form="pack-corrective"]') as HTMLFormElement;
    expect(f, 'the corrective work order dialog').not.toBeNull();
    fill(f, /^Work order title/, 'Replace press 4 light curtain');
    fill(f, /^Priority/, 'p-high');
    await settle(h);
    button(f, /^Create work order$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/pack-records/inc1/corrective-work-orders', 'POST', h);
    expect(req.request.body).toEqual(expect.objectContaining({ title: 'Replace press 4 light curtain', priorityId: 'p-high', assetId: 'a-press4' }));
    expect(req.request.headers.get('X-Client-Operation-Id')).toBeTruthy();
    req.flush({ workOrderId: 'wo-9', workOrderNumber: 'WO-1101', linkId: 'l-1' }, { status: 201, statusText: 'Created' });
    await settle(h);
    expect(text(el.querySelector('[data-testid="pack-corrective-made"]'))).toContain('WO-1101');
  });

  it('409 record_sealed is shown in the dialog with the entries kept', async () => {
    const { el, h, http } = await open(`/records/pack/${TYPE_CODE}/inc1`);
    button(el, /^Create corrective work order$/)!.click();
    await settle(h);
    await pump(http, COMMON, 3);
    await settle(h);
    const f = document.querySelector('form[data-ww-form="pack-corrective"]') as HTMLFormElement;
    fill(f, /^Work order title/, 'Guard rail repair');
    fill(f, /^Priority/, 'p-low');
    await settle(h);
    button(f, /^Create work order$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/pack-records/inc1/corrective-work-orders', 'POST', h);
    req.flush({ code: 'record_sealed', detail: 'This record is closed. It takes addenda only.' }, { status: 409, statusText: 'Conflict' });
    await settle(h);
    await pump(http, COMMON, 3);
    await settle(h);
    const dlg = document.querySelector('form[data-ww-form="pack-corrective"]') as HTMLFormElement;
    expect(text(dlg)).toContain('This record is closed. It takes addenda only.');
    expect((field(dlg, /^Work order title/) as HTMLInputElement).value).toBe('Guard rail repair');
  });

  it('a closed record offers no corrective work order (addenda only)', async () => {
    const { el } = await open(`/records/pack/${TYPE_CODE}/inc1`, ALL, { '/api/v1/pack-records/inc1': RECORD({ status: 'closed', closedAt: '2027-05-20T15:00:00Z', sealedRegulated: true }) });
    expect(text(el.querySelector('h1'))).toBe('INC-0007');
    expect(button(el, /^Create corrective work order$/)).toBeUndefined();
  });

  it('a refused close lists each open item of close_requires (409 close_requirements_open)', async () => {
    const { el, h, http } = await open(`/records/pack/${TYPE_CODE}/inc1`);
    const f = el.querySelector('form[data-ww-form="pack-status"]')!;
    fill(f, /^New status/, 'closed');
    await settle(h);
    button(f, /^Change status$/)!.click();
    await settle(h);
    const req = await request(http, '/api/v1/pack-records/inc1/status', 'POST', h);
    req.flush({ code: 'close_requirements_open', detail: 'This record cannot close yet: Slot 1 is not signed.', items: ['Slot 1 (Approved by) is not signed.', 'The incident needs its approval signature before it closes.'] },
      { status: 409, statusText: 'Conflict' });
    await settle(h);
    const items = el.querySelector('[data-testid="pack-close-items"]');
    expect(text(items)).toContain('This record cannot close yet');
    expect([...(items?.querySelectorAll('li') ?? [])].map((li) => text(li))).toEqual(['Slot 1 (Approved by) is not signed.', 'The incident needs its approval signature before it closes.']);
  });

  it('the detail shows the record retention line (GET /pack-records/{id}/retention)', async () => {
    const { el } = await open(`/records/pack/${TYPE_CODE}/inc1`);
    expect(text(el.querySelector('[data-testid="pack-retention"]'))).toBe('No period stated by the source; kept until you set one');
  });

  it('the detail hands the record over to the packets page (pack_record kind, the title as its label)', async () => {
    const { el } = await open(`/records/pack/${TYPE_CODE}/inc1`);
    const a = [...el.querySelectorAll('a')].find((x) => text(x) === 'Request packet') as HTMLAnchorElement | undefined;
    expect(a, 'a Request packet link').toBeTruthy();
    expect(decodeURIComponent(a!.getAttribute('href') ?? '')).toContain('record=pack_record:inc1');
  });
});
