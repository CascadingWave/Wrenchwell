import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { INVENTORY_FORMS } from './parts-models';
import { partRoutes } from './parts.routes';

/**
 * Run 6 R2b (QA, red first) CO-R6-5 on the calibration screens (r2_contract.md section 5; K306; RS11):
 * - scr-cal-list keeps the SERVER's order (GET /inventory/calibration answers headline rows per instrument first: Overdue or Never, then due
 *   soon, then current by the instrument's CURRENT next due, history rows after): no client re-sort (the R4 byNextDue call in cal-list.ts:102
 *   goes, with a register entry; parts-r4.spec.ts:96 asserts the old helper and is amended by the Developer, listed in the QA report);
 * - the list answers a bare array with the headers X-Total-Rows and X-Truncated; X-Truncated "true" shows a notice "more than 2000 rows"
 *   (the cap of rule reporting.query.max_rows / the calibration list cap) and no notice otherwise;
 * - scr-cal-record shows the Next due hint "Leave empty when the calibration fails; the server decides from the points";
 * - a field error clears when the person edits that field (a server 422 at Next due, a client error at Standard used).
 * QA assumptions (named in the report): the notice is a role="status" / .ww-banner or a .ww-hint near the table whose text names "more than
 * 2000" (a thousands comma allowed) and, when the server sends it, the total; the hint is bound to the Next due input by aria-describedby or
 * sits inside its .ww-field.
 */

@Component({ template: '' })
class Blank {}

const SITE = { id: 's1', name: 'North Plant', shortCode: 'NP1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const ALL = ['inventory.view', 'inventory.create', 'inventory.edit', 'inventory.export', 'assets.view'];
const LIST_URL = '/api/v1/inventory/calibration';
const REC_URL = '/api/v1/inventory/calibration/r1';
const HINT = 'Leave empty when the calibration fails; the server decides from the points';

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = (ms = 0) => new Promise((r) => setTimeout(r, ms));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

/** CalibrationListRow (GET /inventory/calibration), in the SERVER's order (K306): a later-due overdue instrument BEFORE an earlier-due current one. */
const ROW = (id: string, tag: string, nextDue: string | null, status: string, rowKind = 'record') => ({
  id, rowKind, number: rowKind === 'record' ? `CAL-${id}` : null, state: rowKind === 'record' ? 'approved' : null, assetId: `a-${tag}`, assetName: 'Gauge', assetTag: tag,
  siteId: 's1', siteName: 'North Plant', className: null, performedOn: nextDue ? '2025-10-01' : null, result: rowKind === 'record' ? 'pass' : null, nextDue, status,
  followUpWorkOrderId: null,
});
const SERVER_ORDER = [
  ROW('a1', 'PG-30', '2026-11-01', 'overdue'),
  ROW('a-TW-07', 'TW-07', null, 'never', 'instrument'),
  ROW('a2', 'SC-02', '2026-11-12', 'due_soon'),
  ROW('a3', 'PG-11', '2027-03-01', 'current'),
  ROW('h1', 'PG-30', '2025-11-01', 'overdue'), // a history row of PG-30 after the headlines
];

const DRAFT = (o: Record<string, unknown> = {}) => ({
  id: 'r1', number: 'CAL-000101', state: 'draft', assetId: 'a-PG-30', assetName: 'Gauge', assetTag: 'PG-30', siteId: 's1', performedOn: '2026-11-08', performedByUserId: null,
  performedByName: null, provider: null, standardUsed: 'Deadweight tester DW-1', standardCertificateRef: null, certificateFileId: null, result: 'fail', nextDue: '2027-11-08',
  approvedAt: null, approvedBy: null, approvedByName: null, correctsRecordId: null, followUpWorkOrderId: null, followUpWorkOrderNumber: null, note: null,
  createdAt: '2026-11-08T15:00:00Z', createdBy: 'u-me', createdByName: 'Avery Admin', instrumentStatus: 'overdue',
  points: [{ id: 'p1', pointNo: 1, nominalValue: 10, unit: 'bar', asFoundValue: 10.4, asLeftValue: null, tolerancePlus: 0.05, toleranceMinus: 0.05, foundInTolerance: false, leftInTolerance: null }],
  impactedWorkOrders: null, impactNote: null, allowedActions: [], rowVersion: 3, ...o,
});

type Opened = { el: HTMLElement; h: RouterTestingHarness; http: HttpTestingController };
type Answer = { body: unknown; headers?: Record<string, string> };

async function pump(http: HttpTestingController, table: Record<string, Answer>, rounds = 8): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) {
      const a = table[path(r.request)];
      r.flush(a.body as object, { headers: a.headers ?? {} });
    }
    await tick();
  }
}

async function settle(h: RouterTestingHarness): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await tick();
    h.detectChanges();
  }
}

async function open(url: string, table: Record<string, Answer>, permissions = ALL): Promise<Opened> {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'parts', children: partRoutes }, { path: '**', component: Blank }])],
  });
  const http = TestBed.inject(HttpTestingController);
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, allSitesPermissions: permissions, sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await pump(http, table);
  await nav;
  await settle(h);
  await pump(http, table, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

async function request(o: Opened, url: string, method: string): Promise<TestRequest> {
  for (let i = 0; i < 80; i++) {
    const found = o.http.match((r) => path(r) === url && r.method === method);
    if (found.length) return found[0];
    await tick(i < 20 ? 0 : 25);
    o.h.detectChanges();
  }
  throw new Error(`no ${method} ${url}`);
}

const tags = (el: HTMLElement) => [...el.querySelectorAll('tbody tr')].map((tr) => (text(tr.querySelector('td')).match(/[A-Z]{2}-\d{2}/) ?? [''])[0]);
const form = () => document.querySelector(`form[data-ww-form="${INVENTORY_FORMS.calibration}"]`) as HTMLFormElement;
const input = (id: string) => document.getElementById(id) as HTMLInputElement;
function described(c: HTMLElement): string {
  const ids = (c.getAttribute('aria-describedby') ?? '').split(/\s+/).filter(Boolean);
  return `${ids.map((id) => text(document.getElementById(id))).join(' ')} ${text(c.closest('.ww-field'))}`;
}
function errorOf(c: HTMLElement): string {
  return [...(c.closest('.ww-field')?.querySelectorAll('.ww-error') ?? [])].map((e) => text(e)).join(' ');
}
function type(c: HTMLInputElement, v: string): void {
  c.value = v;
  c.dispatchEvent(new Event('input', { bubbles: true }));
  c.dispatchEvent(new Event('change', { bubbles: true }));
}

describe('scr-cal-list, CO-R6-5 (server order and the cap notice)', () => {
  it('CO_R6_5_GivenTheServerOrder_WhenTheListIsShown_ThenRowsKeepItExactlyNoClientReSort', async () => {
    const { el } = await open('/parts/calibration', { [LIST_URL]: { body: SERVER_ORDER, headers: { 'X-Total-Rows': '5', 'X-Truncated': 'false' } } });
    expect(tags(el), 'the server order (a by-next-due re-sort gives TW-07, PG-30, PG-30, SC-02, PG-11)').toEqual(['PG-30', 'TW-07', 'SC-02', 'PG-11', 'PG-30']);
  });

  it('CO_R6_5_GivenXTruncatedTrue_WhenShown_ThenTheMoreThan2000RowsNotice', async () => {
    // CO-R7-17 AC3 (disclosed edit): the server now sends X-Row-Cap; without it the notice uses the fallback wording, so the cap is supplied here
    const { el } = await open('/parts/calibration', { [LIST_URL]: { body: SERVER_ORDER, headers: { 'X-Total-Rows': '2350', 'X-Truncated': 'true', 'X-Row-Cap': '2000' } } });
    expect(text(el)).toMatch(/more than 2,?000 rows/i);
    expect(text(el), 'the total from X-Total-Rows').toMatch(/2,?350/);
  });

  it('CO_R6_5_GivenNoTruncation_WhenShown_ThenNoNotice', async () => {
    let r = await open('/parts/calibration', { [LIST_URL]: { body: SERVER_ORDER, headers: { 'X-Total-Rows': '5', 'X-Truncated': 'false' } } });
    expect(text(r.el)).not.toMatch(/more than 2,?000 rows/i);
    TestBed.resetTestingModule();
    r = await open('/parts/calibration', { [LIST_URL]: { body: SERVER_ORDER } });
    expect(text(r.el), 'an older server without the headers').not.toMatch(/more than 2,?000 rows/i);
    expect(tags(r.el).length).toBe(5);
  });
});

describe('scr-cal-record, CO-R6-5 (Next due hint, errors clear on edit)', () => {
  const TABLE = (): Record<string, Answer> => ({ [LIST_URL]: { body: SERVER_ORDER }, [REC_URL]: { body: DRAFT() }, '/api/v1/assets/a-PG-30': { body: { id: 'a-PG-30', tag: 'PG-30', name: 'Gauge' } } });

  it('CO_R6_5_GivenTheNewRecordForm_WhenShown_ThenTheNextDueHintIsBoundToTheField', async () => {
    await open('/parts/calibration/new', TABLE());
    const due = input('cr-due');
    expect(due, 'the Next due input').toBeTruthy();
    expect(described(due)).toContain(HINT);
  });

  it('CO_R6_5_GivenAServerErrorAtNextDue_WhenThePersonEditsNextDue_ThenTheErrorClears', async () => {
    const o = await open('/parts/calibration/r1', TABLE());
    form().dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    const put = await request(o, REC_URL, 'PUT');
    put.flush({ status: 422, title: 'Refused', code: 'next_due_not_allowed_on_fail', detail: 'A failed calibration has no next due date.',
      errors: { nextDue: ['A failed calibration has no next due date; leave it empty.'] }, traceId: '00-qa' }, { status: 422, statusText: 'Refused' });
    await settle(o.h);
    const due = input('cr-due');
    expect(errorOf(due)).toMatch(/failed calibration has no next due date/i);
    expect(due.getAttribute('aria-invalid')).toBe('true');
    type(due, '');
    await settle(o.h);
    expect(errorOf(input('cr-due')), 'the error clears on edit').toBe('');
    expect(input('cr-due').getAttribute('aria-invalid')).not.toBe('true');
  });

  it('CO_R6_5_GivenAClientErrorAtStandardUsed_WhenThePersonTypes_ThenTheErrorClearsAndOtherErrorsStay', async () => {
    const o = await open('/parts/calibration/r1', TABLE());
    type(input('cr-std'), ' ');
    type(input('cr-on'), '');
    await settle(o.h);
    form().dispatchEvent(new Event('submit', { bubbles: true, cancelable: true }));
    await settle(o.h);
    expect(errorOf(input('cr-std'))).toMatch(/standard used/i);
    expect(errorOf(input('cr-on'))).toMatch(/calibration date/i);
    type(input('cr-std'), 'Deadweight tester DW-1');
    await settle(o.h);
    expect(errorOf(input('cr-std')), 'cleared on edit').toBe('');
    expect(errorOf(input('cr-on')), 'an untouched field keeps its error').toMatch(/calibration date/i);
    expect(o.http.match((r) => r.method === 'PUT').length, 'nothing sent while invalid').toBe(0);
  });
});
