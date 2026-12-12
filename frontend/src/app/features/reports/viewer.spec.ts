import { TestRequest } from '@angular/common/http/testing';
import { Opened, choose, controls, flushProblem, open, param, path, routerUrl, seen, step, text, visible } from './reports-spec-kit';
import { CATALOG_URL, COST_HIDDEN, EMPTY_RUN, EXPORT_URL, RUN_URL, catalog, runResult } from './reports-spec-kit-r3';

/**
 * Run 6 R3b (QA, red first) scr-rpt-viewer at /reports/catalog/:code and the print view at /reports/catalog/:code/print (lazy children of the
 * ONE 'reports' parent; mockup scr-rpt-viewer.html; RPT-01-AC2/AC3/AC5/AC6, RPT-02-AC6, RPT-23-AC1/AC4/AC6). API (built):
 * GET /reports/catalog/{code}/run?siteId=&page=&pageSize=&<column>=<value> -> ReportRunResult { code, title, available, live, siteId,
 * columns [{ key, label, type, cost, price }], rows, total, truncated, page, pageSize (server max 200), maxRows (rule 2000), emptyText,
 * notice ("Cost columns hidden for your role") }; 404 out-of-site site; 422 report_not_available { reason "Not set up: ..." };
 * GET /reports/catalog/{code}/export (same query) -> a streamed CSV, or 422 export_too_large { rowCount, maxRows } before any byte, or 422
 * export_queue_required { rowCount, queueRows } (K316: no queued job built).
 * Binding UI decisions: columns are the SERVER's (cost columns absent, never a blank or 0 column); "Export CSV" and "Print view" (no PDF);
 * the print view is the route catalog/:code/print showing at most the print cap (rule reporting.print max_rows 1000; the built run has no
 * print mode and a page size cap of 200: the print view pages up to 1000 rows; flagged) with the notice "Printing the first 1000 of N rows;
 * export CSV for all" (RPT-23-AC6) when there are more.
 * QA assumptions: the export goes through the API client (so a refusal is shown on the page, the mockup's "This export is too large" state)
 * and saves the file; the button is "Export CSV" (kickoff; the mockup says "Download CSV": both names accepted); the Site filter is in the
 * role="search" form; the as-of label is "Live" for a live report (the built run carries no asOf for a snapshot report: flagged).
 */

afterEach(() => { seen.length = 0; });

const URL = '/reports/catalog/RW-WO-01';
const base = (run: unknown = runResult()) => ({ [RUN_URL('RW-WO-01')]: run, [CATALOG_URL]: catalog() });
const runs = () => seen.filter((r) => path(r.request) === RUN_URL('RW-WO-01'));
const EXPORT = /^(Export CSV|Download CSV)$/;
/** A body in the response type the client asked for (blob, text, arraybuffer or json). */
function asType(r: TestRequest, body: string): unknown {
  const t = r.request.responseType;
  if (t === 'blob') return new Blob([body]);
  if (t === 'arraybuffer') return new TextEncoder().encode(body).buffer;
  if (t === 'json') { try { return JSON.parse(body); } catch { return body; } }
  return body;
}

async function exportRequest(o: Opened): Promise<TestRequest> {
  controls(o.el, EXPORT)[0].click();
  for (let i = 0; i < 60; i++) {
    await step(o);
    const r = o.http.match((x) => path(x) === EXPORT_URL('RW-WO-01'));
    if (r.length) return r[0];
  }
  throw new Error('no export request through the API client');
}

describe('scr-rpt-viewer (RPT-01, RPT-02-AC6)', () => {
  it('RPT01_AC2_GivenARun_WhenOpened_ThenTheServerTitleColumnsAndRowsAndTheLiveLabel', async () => {
    const o = await open(URL, base());
    expect(text(o.el.querySelector('h1'))).toBe('Open work orders by status and age');
    expect(runs().length).toBeGreaterThan(0);
    expect([...o.el.querySelectorAll('thead th')].map((t) => text(t))).toEqual(['Number', 'Site', 'Status', 'Due', 'Age (days)']);
    const first = o.el.querySelector('tbody tr')!;
    expect(text(first)).toContain('WO-1042');
    expect(text(first)).toContain('Northgate Plant');
    expect(o.el.querySelectorAll('tbody tr').length).toBe(3);
    expect(text(o.el)).toMatch(/\bLive\b/);
  });

  it('RPT01_AC3_GivenTheServerHidCostColumns_WhenShown_ThenItsNoticeVerbatimAndNoCostColumn', async () => {
    const o = await open(URL, base(runResult({ notice: COST_HIDDEN })));
    expect(text(o.el)).toContain(COST_HIDDEN);
    expect([...o.el.querySelectorAll('thead th')].map((t) => text(t)).filter((t) => /cost|USD/i.test(t))).toEqual([]);
  });

  it('RPT02_AC6_GivenATruncatedRun_WhenShown_ThenShowingMaxOfTotalAndNarrowTheFilterOrExport', async () => {
    const o = await open(URL, base(runResult({ total: 5400, truncated: true })));
    expect(text(o.el)).toMatch(/2,?000 of 5,?400/);
    expect(text(o.el)).toMatch(/narrow the filter/i);
  });

  it('RPT01_AC5_GivenNoRows_WhenShown_ThenTheServerEmptyTextAndNoTableRows', async () => {
    const o = await open(URL, base(runResult({ rows: [], total: 0, emptyText: EMPTY_RUN })));
    expect(text(o.el)).toContain(EMPTY_RUN);
    expect(o.el.querySelectorAll('tbody tr td').length === 0 || text(o.el.querySelector('tbody')).includes(EMPTY_RUN)).toBe(true);
  });

  it('RPT01_AC6_GivenANotSetUpReport_WhenOpened_ThenTheReasonAndNoTable', async () => {
    const o = await open('/reports/catalog/RW-CM-06', { [CATALOG_URL]: catalog() });
    const r = o.http.match((x) => path(x) === RUN_URL('RW-CM-06'));
    expect(r.length, 'the run is asked').toBeGreaterThan(0);
    flushProblem(r[0], 422, 'report_not_available', {}, 'Not set up: Safety pack (Module K)');
    await step(o);
    expect(visible(o.el)).toContain('Not set up');
    expect(o.el.querySelector('tbody tr'), 'no table').toBeNull();
  });

  it('RPT01_AC2_GivenTheSiteFilter_WhenChosen_ThenTheRunIsAskedWithSiteIdAndA404IsTheMissingRecordState', async () => {
    const o = await open(URL, base());
    delete o.table[RUN_URL('RW-WO-01')]; // the filtered run is answered by the test
    choose(o.el.querySelector('form[role="search"]') ?? o.el, /^Site/, 's2', /Riverside Depot/);
    const apply = [...o.el.querySelectorAll('form[role="search"] button[type="submit"]')] as HTMLButtonElement[];
    if (apply.length) apply[0].click();
    await step(o);
    const pendingRun = o.http.match((x) => path(x) === RUN_URL('RW-WO-01'));
    expect(pendingRun.length, 'the filtered run').toBeGreaterThan(0);
    const asked = pendingRun[pendingRun.length - 1];
    expect(param(asked, 'siteId')).toBe('s2');
    flushProblem(asked, 404, 'not_found', {}, 'Site was not found.');
    await step(o);
    expect(visible(o.el)).toMatch(/not found|could not be found|does not exist/i);
    expect(text(o.el)).not.toContain('WO-1042');
  });
});

describe('viewer export (RPT-23)', () => {
  it('RPT23_AC1_GivenExportCsv_WhenPressed_ThenTheExportIsAskedWithTheSameFilters', async () => {
    const o = await open(`${URL}?status=approved`, base());
    expect(controls(o.el, EXPORT).length, 'canExport: the export action').toBeGreaterThan(0);
    const r = await exportRequest(o);
    expect(param(r, 'status'), 'the viewer filter travels with the export').toBe('approved');
    r.flush(asType(r, '﻿Number,Site\r\nWO-1042,Northgate Plant\r\n') as string);
  });

  it('RPT23_AC4_GivenExportTooLarge_WhenRefused_ThenRowCountAndMaxRowsShowAndNoFile', async () => {
    const o = await open(URL, base());
    const r = await exportRequest(o);
    r.flush(asType(r, JSON.stringify({ status: 422, title: 'Refused', code: 'export_too_large', detail: 'This export has 62000 rows; the limit is 50000.', rowCount: 62000,
      maxRows: 50000, errors: {} })) as string, { status: 422, statusText: 'Refused' });
    await step(o);
    expect(visible(o.el)).toMatch(/too large|62,?000/i);
    expect(visible(o.el)).toMatch(/50,?000/);
  });

  it('RPT23_AC2_GivenNoExportRight_WhenTheViewerShows_ThenNoExportAction', async () => {
    const cat = catalog();
    cat.families[0].items[0].canExport = false;
    const o = await open(URL, { [RUN_URL('RW-WO-01')]: runResult(), [CATALOG_URL]: cat });
    expect(controls(o.el, EXPORT), 'the server canExport false').toEqual([]);
  });
});

describe('print view /reports/catalog/:code/print (RPT-23-AC6)', () => {
  it('RPT23_AC6_GivenPrintView_WhenPressed_ThenThePrintRouteWithTheSameFilters', async () => {
    const o = await open(`${URL}?status=approved`, base());
    controls(o.el, /^Print view$/)[0].click();
    await step(o);
    expect(routerUrl()).toMatch(/^\/reports\/catalog\/RW-WO-01\/print(\?.*status=approved.*)?$/);
  });

  it('RPT23_AC6_GivenMoreRowsThanThePrintCap_WhenPrinted_ThenAtMost1000RowsAreAskedAndTheNoticeShows', async () => {
    const page = (r: TestRequest) => {
      const size = Number(param(r, 'pageSize') ?? 50);
      const p = Number(param(r, 'page') ?? 1);
      const rows = Array.from({ length: Math.min(size, 200) }, (_, i) => ({ number: `WO-${p}-${i}`, site: 'Northgate Plant', status: 'approved', due_date: null, age_days: 1 }));
      return runResult({ rows, total: 3000, truncated: true, page: p, pageSize: Math.min(size, 200) });
    };
    const o = await open(`${URL}/print`, { [RUN_URL('RW-WO-01')]: page, [CATALOG_URL]: catalog() });
    await step(o);
    expect(text(o.el.querySelector('h1'))).toBe('Open work orders by status and age');
    for (const r of runs()) {
      const size = Number(param(r, 'pageSize') ?? 50);
      const p = Number(param(r, 'page') ?? 1);
      expect((p - 1) * size, 'never past the print cap').toBeLessThan(1000);
    }
    expect(text(o.el)).toMatch(/first 1,?000 (of 3,?000 )?rows; export CSV for all/i);
    expect(o.el.querySelectorAll('tbody tr').length).toBeLessThanOrEqual(1000);
    expect(text(o.el)).toMatch(/\bLive\b|As of/);
    expect(text(o.el)).not.toMatch(/\bPDF\b/);
  });
});
