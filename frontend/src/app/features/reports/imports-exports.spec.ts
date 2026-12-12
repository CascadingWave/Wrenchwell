import { Opened, controls, fill, links, open, path, rowOf, seen, step, text } from './reports-spec-kit';
import { IMPEXP_URL, importsExports } from './reports-spec-kit-r3';

/**
 * Run 6 R3b (QA, red first) scr-imp-catalog "Imports and exports" at /reports/imports-exports (lazy child of the ONE 'reports' parent;
 * kickoff route wins over the digest's /reports/imports; mockup scr-imp-catalog.html; PLT-31-AC1/AC8). API (built): GET
 * /reports/imports-exports -> ImportExportCatalogView { imports: ImportExportEntryView[], exports: ImportExportEntryView[], asOf } where each
 * entry carries code, title, direction, area, verb, permission, alsoRequires, allowed (the CALLER's), limitRule, limit (the rule value in
 * force), seam, route, note.
 * Binding UI decisions: every entry is the server's (no client permission logic); each row shows its permission and its effective row limit
 * (the server number, thousands comma allowed); "allowed" false reads as a needs-permission state, never hidden and never a working action;
 * the PM schedules seam row states its own path and links it; the page carries the as-of; no users template (PLT-31-AC8).
 * QA assumptions: tabs or sections "Imports" and "Exports"; columns per the mockup (Name, Kind, Area, Permission needed, Row limit, For you);
 * "For you" reads "Available" or "Needs permission"; a "Search" filter over the server list.
 */

afterEach(() => { seen.length = 0; });

const URL = '/reports/imports-exports';

async function all(o: Opened): Promise<string> {
  const parts = [text(o.el)];
  for (const t of ['Imports', 'Exports']) {
    const c = controls(o.el, new RegExp(`^${t}( \\(\\d+\\))?$`));
    if (c.length) {
      c[0].click();
      await step(o);
      parts.push(text(o.el));
    }
  }
  return parts.join(' ');
}

describe('scr-imp-catalog (PLT-31)', () => {
  it('PLT31_AC1_GivenTheCatalog_WhenOpened_ThenH1EveryServerEntryWithItsPermissionAndLimit', async () => {
    const o = await open(URL, { [IMPEXP_URL]: importsExports() });
    expect(text(o.el.querySelector('h1'))).toBe('Imports and exports');
    expect(seen.some((r) => path(r.request) === IMPEXP_URL)).toBe(true);
    const page = await all(o);
    for (const t of ['Parts', 'KPI targets', 'Budgets', 'PM schedules', 'Stock ledger', 'Any report']) expect(page, t).toContain(t);
    expect(page).toContain('inventory.export');
    expect(page, 'the limit in force').toMatch(/5,?000/);
    expect(page).toMatch(/50,?000/);
    expect(page, 'the as-of').toMatch(/As of 2026-11-09/);
    expect(page, 'PLT-31-AC8: no users template').not.toMatch(/\bUsers\b.*template/i);
  });

  it('PLT31_AC1_GivenAnEntryTheCallerMayNotRun_WhenListed_ThenNeedsPermissionAndNoWorkingAction', async () => {
    const o = await open(URL, { [IMPEXP_URL]: importsExports() });
    const row = rowOf(o.el, 'Budgets')!;
    expect(row, 'listed').toBeTruthy();
    expect(text(row)).toMatch(/Needs permission/i);
    expect(text(row)).toContain('reports.administer');
    expect(controls(row, /^(Open|Start import|Download template|Export now)$/).filter((c) => !(c as HTMLButtonElement).disabled && c.getAttribute('aria-disabled') !== 'true')).toEqual([]);
    expect(text(rowOf(o.el, 'KPI targets'))).toMatch(/Available/i);
  });

  it('PLT31_AC1_GivenThePmSeam_WhenListed_ThenItsOwnImportPathIsStatedAndLinked', async () => {
    const o = await open(URL, { [IMPEXP_URL]: importsExports() });
    const row = rowOf(o.el, 'PM schedules')!;
    expect(text(row)).toMatch(/own (import )?path/i);
    expect(links(row, /^\/scheduling\/pm\/import$/).length).toBeGreaterThan(0);
  });

  it('R6R3_IMP_GivenSearch_WhenFiltered_ThenOnlyMatchingEntriesAndNoExtraRequest', async () => {
    const o = await open(URL, { [IMPEXP_URL]: importsExports() });
    const n = seen.filter((r) => path(r.request) === IMPEXP_URL).length;
    fill(o.el, /^Search/, 'ledger');
    const apply = [...o.el.querySelectorAll('form[role="search"] button[type="submit"]')] as HTMLButtonElement[];
    if (apply.length) apply[0].click();
    await step(o);
    const page = await all(o);
    expect(page).toContain('Stock ledger');
    expect(page).not.toContain('KPI targets');
    expect(seen.filter((r) => path(r.request) === IMPEXP_URL).length).toBe(n);
  });
});
