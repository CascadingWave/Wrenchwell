import { KpiLibraryPage } from './kpi-library';
import {
  ACCESS_SUPERVISOR, ACCESS_TECH, ACCESS_URL, BARE_ZERO, DEFINITION_ONLY, KPIS_URL, NOT_AVAILABLE, SUPERVISOR_PERMS, TECH_PERMS, controls, isOff, kpiList, links, open, param,
  path, routerUrl, rowOf, seen, step, text,
} from './reports-spec-kit';

/**
 * Run 6 R1b (QA, red first) scr-kpi-library at /reports/kpi (KpiLibraryPage; mockup scr-kpi-library.html; RPT-08-AC1, RPT-14-AC2,
 * RPT-05-AC3 cost hidden, R1.7). API: GET /reports/kpis[?family=&pending=true] -> KpiListItem[] (built shape). h1 "KPI library".
 * QA assumptions (named in the report):
 * - a row per KPI shows name, code, version in force "v<n>" and its effective date, direction words "Higher is better" / "Lower is better".
 * - computed=false -> "Definition only, not yet computed" (never a 0); a cost KPI (needsCost) with access.viewCosts "none" -> "Not available
 *   for your role" (restricted wins over definition-only), never a 0.
 * - no target -> "No target set", no RAG word; a target -> the server's ragText ("Off target") with an icon.
 * - pending draft -> "Draft v2 awaiting approval"; a "Pending approval" filter control carries the count (1).
 * - search narrows by name (client side: the built route has no q parameter); family filter: a select labelled "Family" (by value).
 * - links: versions /reports/kpi/<code>/versions, trend /reports/kpi/<code>/trend.
 */

const lib = () => kpiList();
const table = (body: unknown = lib()) => ({ [KPIS_URL]: (r: { request: { urlWithParams: string } }) => {
  const q = new URLSearchParams(r.request.urlWithParams.split('?')[1] ?? '');
  let list = body as ReturnType<typeof kpiList>;
  if (q.get('family')) list = list.filter((k) => k.family === q.get('family'));
  if (q.get('pending') === 'true') list = list.filter((k) => !!k.pendingDraft);
  return list;
} });

afterEach(() => { seen.length = 0; });

describe('scr-kpi-library (RPT-08, RPT-14, RPT-05)', () => {
  it('R6R1_LIB_GivenTheLibrary_WhenOpened_ThenEveryKpiWithVersionInForceAndDirection', async () => {
    const { el, h } = await open('/reports/kpi', table());
    expect(h.routeDebugElement?.componentInstance, 'the routed page').toBeInstanceOf(KpiLibraryPage);
    expect(text(el.querySelector('h1'))).toBe('KPI library');
    expect(seen.some((r) => path(r.request) === KPIS_URL), 'GET /reports/kpis').toBe(true);
    for (const k of lib()) {
      const r = rowOf(el, k.name);
      expect(r, `row of ${k.name}`).toBeTruthy();
      expect(text(r)).toContain(k.code);
      expect(text(r), `${k.code} version in force`).toMatch(/\bv1\b/);
      expect(text(r)).toContain('2026-11-09');
    }
    expect(text(rowOf(el, 'Overdue work orders'))).toContain('Lower is better');
    expect(text(rowOf(el, 'Schedule compliance'))).toContain('Higher is better');
  });

  it('RPT08_AC1_GivenAKpiWithoutCalculator_WhenListed_ThenDefinitionOnlyAndNeverZero', async () => {
    const { el } = await open('/reports/kpi', table());
    const r = rowOf(el, 'Schedule compliance')!;
    expect(text(r)).toContain(DEFINITION_ONLY);
    expect(text(r).replace(/2026-\d\d-\d\d|v\d+/g, ''), 'no 0 shown as a value').not.toMatch(BARE_ZERO);
  });

  it('RPT05_AC3_GivenACostKpiAndNoCostAccess_WhenListed_ThenNotAvailableForYourRoleNeverZero', async () => {
    const { el } = await open('/reports/kpi', table(), SUPERVISOR_PERMS, ACCESS_SUPERVISOR);
    for (const name of ['Downtime cost', 'Stock value']) {
      const r = rowOf(el, name)!;
      expect(text(r), name).toContain(NOT_AVAILABLE);
      expect(text(r).replace(/2026-\d\d-\d\d|v\d+/g, ''), `${name}: no 0`).not.toMatch(BARE_ZERO);
    }
    expect(text(rowOf(el, 'Overdue work orders')), 'a non-cost KPI is not hidden').not.toContain(NOT_AVAILABLE);
  });

  it('RPT14_AC2_GivenNoTarget_WhenListed_ThenNoTargetSetAndNoRag', async () => {
    const { el } = await open('/reports/kpi', table());
    const none = rowOf(el, 'Open work order backlog')!;
    expect(text(none)).toContain('No target set');
    expect(text(none)).not.toMatch(/On target|Near target|Off target/);
    const withTarget = rowOf(el, 'Overdue work orders')!;
    expect(text(withTarget), 'the server RAG text').toContain('Off target');
    expect(withTarget.querySelector('svg, .ww-ico, [class*="icon"]'), 'icon plus word').toBeTruthy();
  });

  it('R6R1_LIB_GivenAPendingDraft_WhenListed_ThenTheRowSaysSoAndThePendingFilterCountsIt', async () => {
    const o = await open('/reports/kpi', table());
    expect(text(rowOf(o.el, 'Schedule compliance'))).toMatch(/Draft v2 awaiting approval/);
    const f = controls(o.el, /^Pending approval/)[0] ?? (o.el.querySelector('input[type="checkbox"]') as HTMLElement | null);
    expect(f, 'a Pending approval filter').toBeTruthy();
    expect(text(f!.closest('label') ?? f) + (f!.getAttribute('aria-label') ?? ''), 'the count chip').toMatch(/\b1\b/);
    f!.click();
    const el = await step(o);
    expect(rowOf(el, 'Schedule compliance'), 'the pending KPI stays').toBeTruthy();
    expect(rowOf(el, 'Open work order backlog'), 'others are filtered out').toBeFalsy();
  });

  it('R6R1_LIB_GivenSearchAndFamily_WhenApplied_ThenOnlyMatchingKpisShow', async () => {
    const o = await open('/reports/kpi', table());
    const search = [...o.el.querySelectorAll('input[type="search"], input[type="text"]')][0] as HTMLInputElement;
    expect(search, 'a search box').toBeTruthy();
    search.value = 'overdue';
    search.dispatchEvent(new Event('input', { bubbles: true }));
    let el = await step(o);
    const apply = controls(el, /^Apply$/)[0];
    if (apply) { apply.click(); el = await step(o); }
    expect(rowOf(el, 'Overdue work orders')).toBeTruthy();
    expect(rowOf(el, 'Open work order backlog')).toBeFalsy();
    // family (a select labelled Family; the option value is the family code)
    search.value = '';
    search.dispatchEvent(new Event('input', { bubbles: true }));
    const fam = [...el.querySelectorAll('select')].find((s) => /Family/.test(text(s.closest('label') ?? el.querySelector(`label[for="${s.id}"]`)))) as HTMLSelectElement;
    expect(fam, 'a Family select').toBeTruthy();
    expect([...fam.options].map((x) => x.value)).toEqual(expect.arrayContaining(['work', 'cost', 'inventory']));
    fam.value = 'cost';
    fam.dispatchEvent(new Event('change', { bubbles: true }));
    el = await step(o);
    const apply2 = controls(el, /^Apply$/)[0];
    if (apply2) { apply2.click(); el = await step(o); }
    expect(rowOf(el, 'Downtime cost')).toBeTruthy();
    expect(rowOf(el, 'Overdue work orders')).toBeFalsy();
    const famReq = seen.filter((r) => path(r.request) === KPIS_URL).map((r) => param(r, 'family'));
    expect(famReq.every((f) => f === null || f === 'cost'), 'family sent as the code when sent').toBe(true);
  });

  it('R6R1_LIB_GivenARow_WhenRead_ThenItLinksToVersionsAndTrend', async () => {
    const { el } = await open('/reports/kpi', table());
    const r = rowOf(el, 'Overdue work orders')!;
    expect(links(r, /\/reports\/kpi\/wo\.overdue_count\/versions$/).length, 'versions link').toBeGreaterThan(0);
    expect(links(r, /\/reports\/kpi\/wo\.overdue_count\/trend$/).length, 'trend link').toBeGreaterThan(0);
  });

  it('R6R1_LIB_GivenNoMatch_WhenFiltered_ThenNoKpisMatchWithClearFilters', async () => {
    const o = await open('/reports/kpi', table());
    const search = o.el.querySelector('input[type="search"], input[type="text"]') as HTMLInputElement;
    search.value = 'forklift';
    search.dispatchEvent(new Event('input', { bubbles: true }));
    let el = await step(o);
    const apply = controls(el, /^Apply$/)[0];
    if (apply) { apply.click(); el = await step(o); }
    expect(text(el)).toContain('No KPIs match');
    expect(controls(el, /^Clear (filters|all)$/).length).toBeGreaterThan(0);
  });

  it('R6R1_LIB_GivenNoDefinitions_WhenOpened_ThenTheEmptyStateNeverAZero', async () => {
    const { el } = await open('/reports/kpi', table([]));
    expect(text(el)).toContain('No KPI definitions found');
  });

  it('A11_GivenTheServerSaysNoCatalog_WhenOpened_ThenNoLibraryReadAndDeniedOrRedirected', async () => {
    const { el } = await open('/reports/kpi', table(), TECH_PERMS, ACCESS_TECH);
    expect(seen.some((r) => path(r.request) === ACCESS_URL), 'the server decision was asked').toBe(true);
    expect(seen.some((r) => path(r.request) === KPIS_URL), 'no library read').toBe(false);
    expect(/do not have access to the KPI library/.test(text(el)) || /\/denied/.test(routerUrl()), 'denied state or /denied').toBe(true);
  });

  it('R6R1_LIB_GivenNoExportRight_WhenOpened_ThenExportIsAbsentOrDisabled', async () => {
    const { el } = await open('/reports/kpi', table(), SUPERVISOR_PERMS.filter((p) => p !== 'reports.export'), { ...ACCESS_SUPERVISOR, export: false });
    for (const c of controls(el, /^(Export|Download) CSV$/)) expect(isOff(c), 'export off without reports.export').toBe(true);
  });
});
