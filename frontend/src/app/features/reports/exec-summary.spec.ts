import { BARE_ZERO, buttons, flushProblem, links, open, param, path, request, seen, step, text, visible } from './reports-spec-kit';
import { EXEC_NOTE, EXEC_TITLE, EXEC_URL, NO_SNAPSHOT, execSummary } from './reports-spec-kit-r4';
import { tileOf } from './reports-spec-kit-r3';

/**
 * Run 6 R4b (QA, red first) scr-rpt-exec-summary "Monthly executive summary" print view at /reports/exec-summary (binding route; lazy child of
 * the ONE 'reports' parent; mockup scr-rpt-exec-summary.html, data-active "Dashboards"; RPT-21-AC1/AC3/AC5). API (built,
 * ReportingEndpointsR4Delivery.cs + ExecSummaryBuilder): GET /reports/executive-summary?month=YYYY-MM&siteId= -> ExecSummaryView { month,
 * title ("Monthly executive summary: October 2026"), scopeLabel, asOf, asOfText, tiles [{ code, name, unit, value, definitionVersion, asOf,
 * reason, notice, restricted, snapshotId, link }], printLink, note }; the month defaults to the previous month; 422 for a bad month; 403 without
 * reports.export. The figures are the month-end snapshot rows only (never recomputed in the browser).
 * Binding UI decisions: a print view (the browser's print) and CSV; NO PDF anywhere; a restricted tile is never a number.
 * Built gap (flagged): the server's printLink is "/reports/executive-summary?month=..." while the binding route is "/reports/exec-summary";
 * there is no "Send now" / recorded-send route yet (K327), so the page offers no send.
 * QA assumptions (flagged): a "Print" button calls window.print(); the page chrome carries ww-noprint.
 */

afterEach(() => { seen.length = 0; vi.restoreAllMocks(); });

const URL = '/reports/exec-summary';

describe('scr-rpt-exec-summary (RPT-21)', () => {
  it('RPT21_AC1_GivenTheMonthSummary_WhenOpened_ThenH1IsTheServerTitleAndTheSnapshotValuesAsOfAndScope', async () => {
    const o = await open(URL, { [EXEC_URL]: execSummary() });
    expect(seen.some((r) => path(r.request) === EXEC_URL)).toBe(true);
    expect(text(o.el.querySelector('h1'))).toBe(EXEC_TITLE);
    expect(text(o.el)).toContain('As of 2026-11-01 08:00 UTC');
    expect(text(o.el)).toContain('All sites');
    expect(text(tileOf(o.el, 'Open work order backlog'))).toMatch(/(?<![\d.,])84(?![\d.,])/);
    expect(text(tileOf(o.el, 'Overdue work orders'))).toMatch(/(?<![\d.,])17(?![\d.,])/);
    expect(text(tileOf(o.el, 'PM compliance'))).toMatch(/91\.4/);
    expect(text(o.el), 'the server note verbatim').toContain(EXEC_NOTE);
  });

  it('RPT21_AC3_GivenARestrictedCostTile_WhenRendered_ThenNotAvailableAndNeverANumber', async () => {
    const o = await open(URL, { [EXEC_URL]: execSummary() });
    const t = tileOf(o.el, 'Downtime cost')!;
    expect(text(t)).toContain('Not available for your role');
    expect(text(t)).not.toMatch(BARE_ZERO);
    expect(text(t)).not.toMatch(/\$|USD\s*\d/);
  });

  it('RPT21_AC5_GivenAMissingSnapshot_WhenRendered_ThenTheServerNoticeAndNoZero', async () => {
    const o = await open(URL, { [EXEC_URL]: execSummary() });
    const t = tileOf(o.el, 'Schedule compliance')!;
    expect(text(t)).toContain(NO_SNAPSHOT);
    expect(text(t)).not.toMatch(BARE_ZERO);
  });

  it('RPT21_AC2_GivenThePrintView_WhenPrintIsPressed_ThenTheBrowserPrintsAndNoPdfIsOffered', async () => {
    const print = vi.spyOn(window, 'print').mockImplementation(() => undefined);
    const o = await open(URL, { [EXEC_URL]: execSummary() });
    buttons(o.el, /^Print( view| this page)?$/)[0].click();
    expect(print).toHaveBeenCalledTimes(1);
    expect(visible(o.el)).not.toMatch(/\bPDF\b(?! is produced)/);
    expect(links(o.el, /\.pdf($|\?)/i)).toEqual([]);
    expect(o.el.querySelector('.ww-noprint, .ww-actions'), 'the page chrome is hidden in print (ww.css @media print)').toBeTruthy();
  });

  it('RPT21_GivenAMonthInTheUrl_WhenOpened_ThenThatMonthIsAsked', async () => {
    await open(`${URL}?month=2026-09`, { [EXEC_URL]: execSummary({ month: '2026-09', title: 'Monthly executive summary: September 2026' }) });
    expect(seen.some((r) => path(r.request) === EXEC_URL && param(r, 'month') === '2026-09')).toBe(true);
  });

  it('RPT21_AC8_GivenTheServerRefuses_WhenOpened_ThenItsMessageShowsAndNoTile', async () => {
    const o = await open(URL, {});
    flushProblem(await request(o, EXEC_URL), 403, 'forbidden', {}, 'The executive summary needs reports.view and reports.export.');
    await step(o);
    expect(visible(o.el)).toContain('The executive summary needs reports.view and reports.export.');
    expect(tileOf(o.el, 'Open work order backlog')).toBeUndefined();
  });
});
