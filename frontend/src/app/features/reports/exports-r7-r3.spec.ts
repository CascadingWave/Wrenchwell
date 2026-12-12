import { TestRequest } from '@angular/common/http/testing';
import { ACCESS_ADMIN, Access, Opened, controls, open, path, seen, step, text, tick, visible } from './reports-spec-kit';
import { AUDIENCES_URL, CATALOG_URL, EXPORT_URL, ROLES, ROLES_URL, RUN_URL, SAVED_ACTION_URL, SAVED_URL, catalog, runResult, savedList } from './reports-spec-kit-r3';

/**
 * Run 7 R3 (QA qa12, red first), ONB-R7-8 queued report exports on scr-rpt-viewer, scr-rpt-saved and scr-rpt-catalog. Contract
 * frontend/e2e/run7-r3-contract.md section 11. The catalog and saved export routes stream at or under queue_rows and answer 202 with a
 * ReportExportView {id, state, title, rowCount, requestedAt, finishedAt, expiresAt, failureCode, message, fileLink} above it
 * (ReportingEndpointsR7Exports.Accepted). On 202 no file is saved: a status banner "Export queued" with the row count, the state word
 * (Queued, Being prepared, Ready, Failed, Cancelled, Expired), "Check status" (GET /reports/exports/{id}), "Cancel export" while queued
 * (POST /reports/exports/{id}/cancel) and "Download export" when ready (GET /reports/exports/{id}/file) with "Available until <date>".
 * The old "need a queued export, which is not offered yet" text is gone. The catalog lists "My exports" (GET /reports/exports) when the
 * export flag is on.
 */

afterEach(() => { seen.length = 0; });

const EXPORTS_URL = '/api/v1/reports/exports';
const ONE_URL = (id: string) => `${EXPORTS_URL}/${id}`;
const ACCESS_EXPORT = { ...ACCESS_ADMIN, exportCsv: true } as Access;
const OLD_TEXT = /not offered yet|not available yet/i;

function exportView(o: Record<string, unknown> = {}) {
  return {
    id: 'x1', state: 'queued', reportKind: 'catalog', reportCode: 'RW-WO-01', savedReportId: null, title: 'Open work orders by status and age', rowCount: 12000,
    requestedAt: '2026-11-11T15:00:00Z', finishedAt: null, expiresAt: null, failureCode: null, message: null, fileLink: null, ...o,
  };
}

function asType(r: TestRequest, body: string): unknown {
  const t = r.request.responseType;
  if (t === 'blob') return new Blob([body], { type: 'application/json' });
  if (t === 'arraybuffer') return new TextEncoder().encode(body).buffer;
  if (t === 'json') { try { return JSON.parse(body); } catch { return body; } }
  return body;
}

async function request(o: Opened, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 100; i++) {
    const found = o.http.match((r) => path(r) === url && r.method === method);
    if (found.length) return found[found.length - 1];
    await tick(i < 20 ? 0 : 20);
    o.h.detectChanges();
  }
  throw new Error(`no ${method} request to ${url}`);
}

const queuedBanner = (el: HTMLElement) => [...el.querySelectorAll('[role="status"]')].find((b) => [...b.querySelectorAll('h2, h3')].some((h) => text(h) === 'Export queued')) as HTMLElement | undefined;

async function queueFromViewer(): Promise<Opened> {
  const o = await open('/reports/catalog/RW-WO-01', { [RUN_URL('RW-WO-01')]: runResult(), [CATALOG_URL]: catalog() }, undefined, ACCESS_EXPORT);
  controls(o.el, /^Download CSV$/)[0].click();
  const r = await request(o, EXPORT_URL('RW-WO-01'));
  r.flush(asType(r, JSON.stringify(exportView())) as Blob, { status: 202, statusText: 'Accepted' });
  await step(o);
  return o;
}

describe('scr-rpt-viewer queued export (ONB-R7-8, Run 7 R3)', () => {
  it('ONB_R7_8_AC1_GivenTheExportIsQueued_WhenAnswered202_ThenExportQueuedWithRowsAndTheQueuedStateAndNoOldText', async () => {
    const o = await queueFromViewer();
    const b = queuedBanner(o.el);
    expect(b, 'the "Export queued" status').toBeTruthy();
    expect(text(b)).toContain('This export has 12,000 rows, so it is prepared in the background.');
    expect(text(o.el)).toContain('Queued');
    expect(controls(o.el, /^Cancel export$/).length).toBe(1);
    expect(controls(o.el, /^Check status$/).length).toBe(1);
    expect(controls(o.el, /^Download export$/).length, 'no download before ready').toBe(0);
    expect(visible(o.el)).not.toMatch(OLD_TEXT);
    expect(o.el.querySelector('[role="alert"]'), 'a queued export is not an error').toBeNull();
  });

  it('ONB_R7_8_AC1_GivenAQueuedExport_WhenCheckedAndReady_ThenDownloadExportAsksTheFileAndShowsTheExpiry', async () => {
    const o = await queueFromViewer();
    controls(o.el, /^Check status$/)[0].click();
    (await request(o, ONE_URL('x1'))).flush(exportView({ state: 'ready', finishedAt: '2026-11-11T15:02:00Z', expiresAt: '2026-12-11T15:02:00Z', fileLink: '/api/v1/reports/exports/x1/file' }));
    await step(o);
    expect(text(o.el)).toContain('Ready');
    expect(text(o.el)).toMatch(/Available until/);
    const d = controls(o.el, /^Download export$/)[0];
    expect(d, 'Download export when ready').toBeTruthy();
    expect(controls(o.el, /^Cancel export$/).length, 'no cancel once ready').toBe(0);
    d.click();
    const f = await request(o, `${ONE_URL('x1')}/file`);
    f.flush(asType(f, '﻿Number,Site\r\nWO-1042,Northgate Plant\r\n') as Blob);
  });

  it('ONB_R7_8_AC6_GivenAQueuedExport_WhenCancelled_ThenTheCancelPostAndTheCancelledState', async () => {
    const o = await queueFromViewer();
    controls(o.el, /^Cancel export$/)[0].click();
    const c = await request(o, `${ONE_URL('x1')}/cancel`, 'POST');
    c.flush(exportView({ state: 'cancelled', finishedAt: '2026-11-11T15:01:00Z' }));
    await step(o);
    expect(text(o.el)).toContain('Cancelled');
    expect(controls(o.el, /^Cancel export$/).length).toBe(0);
  });

  it('ONB_R7_8_AC3_GivenTheJobFailed_WhenChecked_ThenFailedWithTheServerReason', async () => {
    const o = await queueFromViewer();
    controls(o.el, /^Check status$/)[0].click();
    (await request(o, ONE_URL('x1'))).flush(exportView({ state: 'failed', failureCode: 'access_changed', message: 'Your access to a site in this report changed before the export ran. Export again.' }));
    await step(o);
    expect(text(o.el)).toContain('Failed');
    expect(text(o.el)).toContain('Your access to a site in this report changed before the export ran. Export again.');
  });
});

describe('scr-rpt-saved queued export (ONB-R7-8, Run 7 R3)', () => {
  it('ONB_R7_8_GivenASavedReportExportQueued_WhenAnswered202_ThenExportQueuedOnTheSavedList', async () => {
    const o = await open('/reports/saved', { [SAVED_URL]: savedList(), [ROLES_URL]: ROLES, [AUDIENCES_URL]: [] }, undefined, ACCESS_EXPORT);
    controls(o.el, /^Download CSV$/)[0].click();
    const r = await request(o, SAVED_ACTION_URL('sr-1', 'export'));
    r.flush(asType(r, JSON.stringify(exportView({ reportKind: 'saved', reportCode: null, savedReportId: 'sr-1', title: 'Assets by site', rowCount: 15000 }))) as Blob,
      { status: 202, statusText: 'Accepted' });
    await step(o);
    expect(text(queuedBanner(o.el))).toContain('This export has 15,000 rows');
    expect(visible(o.el)).not.toMatch(OLD_TEXT);
  });
});

describe('scr-rpt-catalog My exports (ONB-R7-8, Run 7 R3)', () => {
  const myExports = () => [
    exportView({ id: 'x2', state: 'ready', title: 'Overdue work orders', rowCount: 11000, finishedAt: '2026-11-11T14:10:00Z', expiresAt: '2026-12-11T14:10:00Z' }),
    exportView({ id: 'x1', state: 'queued' }),
  ];

  it('ONB_R7_8_GivenMyExports_WhenTheCatalogOpens_ThenMyExportsListsEachWithItsStateAndDownloadWhenReady', async () => {
    const o = await open('/reports/catalog', { [CATALOG_URL]: catalog(), [EXPORTS_URL]: myExports() }, undefined, ACCESS_EXPORT);
    const h2 = [...o.el.querySelectorAll('h2')].find((h) => text(h) === 'My exports');
    expect(h2, 'the "My exports" section').toBeTruthy();
    const t = [...o.el.querySelectorAll('table')].find((x) => text(x.querySelector('caption')) === 'My exports')!;
    expect(t, 'captioned My exports').toBeTruthy();
    const rows = [...t.querySelectorAll('tbody tr')] as HTMLElement[];
    expect(rows.length).toBe(2);
    expect(text(rows[0])).toContain('Overdue work orders');
    expect(text(rows[0])).toContain('Ready');
    expect(controls(rows[0], /^Download export$/).length).toBe(1);
    expect(text(rows[1])).toContain('Queued');
    expect(controls(rows[1], /^Cancel export$/).length).toBe(1);
  });

  it('ONB_R7_8_GivenNoExports_WhenTheCatalogOpens_ThenNoQueuedExportsText', async () => {
    const o = await open('/reports/catalog', { [CATALOG_URL]: catalog(), [EXPORTS_URL]: [] }, undefined, ACCESS_EXPORT);
    expect(text(o.el)).toContain('No queued exports.');
  });

  it('ONB_R7_8_GivenNoExportAccess_WhenTheCatalogOpens_ThenNoMyExportsAndNoRequest', async () => {
    const o = await open('/reports/catalog', { [CATALOG_URL]: catalog(), [EXPORTS_URL]: [] }, ['reports.view', 'work_orders.view'], { ...ACCESS_ADMIN, export: false, exportCsv: false } as Access);
    expect([...o.el.querySelectorAll('h2')].some((h) => text(h) === 'My exports')).toBe(false);
    expect(seen.filter((r) => path(r.request) === EXPORTS_URL).length).toBe(0);
  });
});
