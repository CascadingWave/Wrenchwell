import { TestRequest } from '@angular/common/http/testing';
import { ACCESS_ADMIN, Access, Opened, controls, open, path, seen, step, text, tick } from './reports-spec-kit';
import { AUDIENCES_URL, CATALOG_URL, EXPORT_URL, ROLES, ROLES_URL, RUN_URL, SAVED_ACTION_URL, SAVED_URL, catalog, runResult, savedList } from './reports-spec-kit-r3';

/**
 * Run 7 fix round 3, FR-R7-7 (QA qa24, red first). The GET catalog and saved export routes no longer queue: above queue_rows they answer 422
 * export_queue_required (detail names POST /reports/exports) whatever the headers. The report viewer (viewer.ts) and saved reports
 * (saved.ts) "Download CSV" then POST /api/v1/reports/exports with { reportCode | savedReportId, siteId, filter } and an
 * X-Client-Operation-Id header, and show the existing "Export queued" status from the 202 answer. A 200 stream still downloads (no POST).
 * Seam: the POST body's filter carries the viewer's query values by name (status=approved here).
 */

afterEach(() => { seen.length = 0; });

const EXPORTS_URL = '/api/v1/reports/exports';
const ACCESS_EXPORT = { ...ACCESS_ADMIN, exportCsv: true } as Access;
const OP_HEADER = 'X-Client-Operation-Id';
const QUEUE_DETAIL = 'This export has 12000 rows, more than 10000: request it with POST /reports/exports.';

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

function exportView(o: Record<string, unknown> = {}) {
  return {
    id: 'x-fr7', state: 'queued', reportKind: 'catalog', reportCode: 'RW-WO-01', savedReportId: null, title: 'Open work orders by status and age', rowCount: 12000,
    requestedAt: '2026-11-12T15:00:00Z', finishedAt: null, expiresAt: null, failureCode: null, message: null, fileLink: null, ...o,
  };
}

function queueRequired(r: TestRequest): void {
  r.flush(asType(r, JSON.stringify({ status: 422, title: 'Refused', code: 'export_queue_required', detail: QUEUE_DETAIL, rowCount: 12000, queueRows: 10000, errors: {} })) as string,
    { status: 422, statusText: 'Refused' });
}

const queuedBanner = (el: HTMLElement) => [...el.querySelectorAll('[role="status"]')].find((b) => [...b.querySelectorAll('h2, h3')].some((h) => text(h) === 'Export queued')) as HTMLElement | undefined;

describe('FR_R7_7 scr-rpt-viewer: export_queue_required queues through POST /reports/exports', () => {
  it('FR_R7_7_GivenViewerExportAboveQueueRows_WhenGetAnswers422QueueRequired_ThenPostsReportExportsWithOperationIdAndShowsExportQueued', async () => {
    const o = await open('/reports/catalog/RW-WO-01?status=approved', { [RUN_URL('RW-WO-01')]: runResult(), [CATALOG_URL]: catalog() }, undefined, ACCESS_EXPORT);
    controls(o.el, /^Download CSV$/)[0].click();
    queueRequired(await request(o, EXPORT_URL('RW-WO-01')));

    const post = await request(o, EXPORTS_URL, 'POST');
    const body = post.request.body as Record<string, unknown>;
    expect(body?.['reportCode'], 'the POST names the catalog report').toBe('RW-WO-01');
    expect(body && 'siteId' in body, 'the POST carries siteId (null when none chosen)').toBe(true);
    expect((body?.['filter'] as Record<string, unknown> | undefined)?.['status'], 'the viewer filter travels in filter').toBe('approved');
    expect(post.request.headers.get(OP_HEADER), 'an operation id header').toBeTruthy();
    post.flush(exportView(), { status: 202, statusText: 'Accepted' });
    await step(o);

    expect(queuedBanner(o.el), 'the existing "Export queued" status').toBeTruthy();
    expect(text(queuedBanner(o.el))).toContain('12,000');
    expect(o.el.querySelector('[role="alert"]'), 'a queued export is not an error').toBeNull();
  });

  it('FR_R7_7 sibling GivenViewerExportAtOrBelowQueueRows_WhenGetStreams200_ThenNoPostToReportExports', async () => {
    const o = await open('/reports/catalog/RW-WO-01', { [RUN_URL('RW-WO-01')]: runResult(), [CATALOG_URL]: catalog() }, undefined, ACCESS_EXPORT);
    controls(o.el, /^Download CSV$/)[0].click();
    const r = await request(o, EXPORT_URL('RW-WO-01'));
    r.flush(asType(r, '﻿Number,Site\r\nWO-1042,Northgate Plant\r\n') as string);
    await step(o);
    expect(o.http.match((x) => path(x) === EXPORTS_URL && x.method === 'POST').length, 'no queued request for a streamed export').toBe(0);
    expect(queuedBanner(o.el)).toBeUndefined();
  });
});

describe('FR_R7_7 scr-rpt-saved: export_queue_required queues through POST /reports/exports', () => {
  it('FR_R7_7_GivenSavedExportAboveQueueRows_WhenGetAnswers422QueueRequired_ThenPostsReportExportsWithSavedReportIdAndShowsExportQueued', async () => {
    const o = await open('/reports/saved', { [SAVED_URL]: savedList(), [ROLES_URL]: ROLES, [AUDIENCES_URL]: [] }, undefined, ACCESS_EXPORT);
    controls(o.el, /^Download CSV$/)[0].click();
    queueRequired(await request(o, SAVED_ACTION_URL('sr-1', 'export')));

    const post = await request(o, EXPORTS_URL, 'POST');
    const body = post.request.body as Record<string, unknown>;
    expect(body?.['savedReportId'], 'the POST names the saved report').toBe('sr-1');
    expect(post.request.headers.get(OP_HEADER), 'an operation id header').toBeTruthy();
    post.flush(exportView({ reportKind: 'saved', reportCode: null, savedReportId: 'sr-1', title: 'Assets by site', rowCount: 15000 }), { status: 202, statusText: 'Accepted' });
    await step(o);

    expect(text(queuedBanner(o.el))).toContain('This export has 15,000 rows');
    expect(o.el.querySelector('[role="alert"]'), 'a queued export is not an error').toBeNull();
  });

  it('FR_R7_7 sibling GivenSavedExportAtOrBelowQueueRows_WhenGetStreams200_ThenNoPostToReportExports', async () => {
    const o = await open('/reports/saved', { [SAVED_URL]: savedList(), [ROLES_URL]: ROLES, [AUDIENCES_URL]: [] }, undefined, ACCESS_EXPORT);
    controls(o.el, /^Download CSV$/)[0].click();
    const r = await request(o, SAVED_ACTION_URL('sr-1', 'export'));
    r.flush(asType(r, '﻿Asset,Site\r\nPUMP-1,Northgate Plant\r\n') as string);
    await step(o);
    expect(o.http.match((x) => path(x) === EXPORTS_URL && x.method === 'POST').length, 'no queued request for a streamed export').toBe(0);
  });
});
