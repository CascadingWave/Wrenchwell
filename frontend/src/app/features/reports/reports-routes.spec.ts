import { Route, Routes } from '@angular/router';
import { routes } from '../../app.routes';
import { leaveGuard } from '../../shell/dirty';
import { HomePage } from '../admin/users';
import { REPORTS_ROUTES } from './reports.routes';
import { KpiLibraryPage } from './kpi-library';
import { KpiSettingsPage } from './kpi-settings';
import { KpiTargetsPage } from './kpi-targets';
import { KpiTrendPage } from './kpi-trend';
import { KpiVersionPage } from './kpi-version';

/**
 * Run 6 R1b (QA, red first): the reporting screens sit under ONE lazy parent 'reports' of app.routes (loadChildren, guarded; the initial
 * bundle is at its budget, R 2.10), every child lazy (loadComponent), literal segments ('kpi/settings', 'kpi/targets') before 'kpi/:code/...',
 * every child behind the leave guard (UX1 9.10), titles "<screen> - Wrenchwell" (Developer binding list), and the reports strings module is
 * imported by lazy files only (never by menu.ts, app.routes or any eager file). Home is not changed in R1.
 */

type Fs = { readdirSync(p: string, o: { recursive: true }): string[]; readFileSync(p: string, enc: 'utf8'): string; existsSync(p: string): boolean };
const proc = (globalThis as unknown as { process: { cwd(): string; getBuiltinModule(m: string): unknown } }).process;
const fs = proc.getBuiltinModule('node:fs') as Fs;

function appDir(): string {
  for (const p of [`${proc.cwd()}/src/app`, `${proc.cwd()}/frontend/src/app`]) if (fs.existsSync(`${p}/features`)) return p;
  throw new Error(`src/app folder not found from ${proc.cwd()}`);
}

function parents(list: Routes = routes, out: Route[] = []): Route[] {
  for (const r of list) {
    if (r.path === 'reports') out.push(r);
    if (r.children) parents(r.children, out);
  }
  return out;
}

function allPaths(list: Routes = routes, prefix = '', out: string[] = []): string[] {
  for (const r of list) {
    const full = [prefix, r.path ?? ''].filter(Boolean).join('/');
    out.push(full);
    if (r.children) allPaths(r.children, full, out);
  }
  return out;
}

const EXPECTED: [string, string, unknown][] = [
  ['kpi', 'KPI library - Wrenchwell', KpiLibraryPage],
  ['kpi/settings', 'Report settings - Wrenchwell', KpiSettingsPage],
  ['kpi/targets', 'KPI targets - Wrenchwell', KpiTargetsPage],
  ['kpi/:code/versions', 'KPI version - Wrenchwell', KpiVersionPage],
  ['kpi/:code/trend', 'KPI trend - Wrenchwell', KpiTrendPage],
];

describe('app.routes, Run 6 R1b reports parent', () => {
  it('R6R1_ROUTES_GivenAppRoutes_WhenResolved_ThenReportsIsOneGuardedLazyParentWithNoEagerChild', async () => {
    const p = parents();
    expect(p.length, "exactly one 'reports' route").toBe(1);
    expect(!!p[0].loadChildren, 'loadChildren').toBe(true);
    expect(p[0].component).toBeUndefined();
    expect((p[0].canActivate ?? p[0].canMatch ?? []).length, 'the parent is guarded (reports.view)').toBeGreaterThan(0);
    expect(allPaths().filter((x) => x.startsWith('reports/')), 'no eager reports child').toEqual([]);
    const loaded = (await (p[0].loadChildren as () => Promise<unknown>)()) as Routes;
    expect(loaded, 'the parent loads REPORTS_ROUTES').toBe(REPORTS_ROUTES);
  });

  it('R6R1_ROUTES_GivenHome_WhenRead_ThenUnchangedInR1', async () => {
    const shell = routes.find((r) => r.path === '' && !!r.children)!;
    const home = shell.children!.find((r) => r.path === '' && r.pathMatch === 'full')!;
    expect(home.title).toBe('Home - Wrenchwell');
    // Run 6 K321: Home is the R3 switch (home-switch.spec.ts); the card page HomePage stays reachable at home/links
    const links = shell.children!.find((r) => r.path === 'home/links')!;
    expect(await (links.loadComponent as () => Promise<unknown>)()).toBe(HomePage);
  });
});

describe('REPORTS_ROUTES, Run 6 R1b', () => {
  it('R6R1_ROUTES_GivenTheTable_WhenRead_ThenTheFiveR1ScreensWithTheirTitles', () => {
    const paths = REPORTS_ROUTES.map((r) => r.path ?? '');
    for (const [p, title] of EXPECTED) {
      const r = REPORTS_ROUTES.filter((x) => x.path === p);
      expect(r.length, `exactly one '${p}'`).toBe(1);
      expect(r[0].title, `${p} title`).toBe(title);
    }
    // no route to a later round's screen (dashboards, catalog, builder, alerts, schedules ...)
    // Run 6 K310: the R2 children (budgets, data-quality, compliance, compliance/:code) are built in R2b (kpi-cards-r2.spec.ts checks them)
    const R2 = ['budgets', 'data-quality', 'compliance', 'compliance/:code',
      // Run 6 K321: the R3 children (menu-run6-r3.spec.ts checks them)
      'dashboards', 'dashboards/:id', 'dashboards/:id/edit', 'operations', 'catalog', 'catalog/:code', 'catalog/:code/print', 'builder', 'saved', 'saved/:id', 'alerts',
      'imports-exports',
      // Run 6 K331: the R4 children (menu-run6-r4.spec.ts checks them)
      'imports-exports/onboarding', 'schedules', 'schedules/new', 'schedules/deliveries', 'schedules/deliveries/:id', 'schedules/:id', 'exec-summary', 'packets', 'api', 'webhooks'];
    expect(paths.filter((x) => x !== '' && !EXPECTED.some(([p]) => p === x) && !R2.includes(x)), 'only the R1 and R2 screens (an empty redirect is allowed)').toEqual([]);
  });

  it('R6R1_ROUTES_GivenLiteralSegments_WhenRead_ThenTheyComeBeforeTheCodeParameter', () => {
    const paths = REPORTS_ROUTES.map((r) => r.path ?? '');
    const firstParam = paths.findIndex((x) => x.startsWith('kpi/:code'));
    for (const lit of ['kpi/settings', 'kpi/targets']) expect(paths.indexOf(lit), `${lit} before kpi/:code`).toBeLessThan(firstParam);
  });

  it('R6R1_ROUTES_GivenEveryChild_WhenLoaded_ThenLazyToTheNamedPageAndLeaveGuarded', async () => {
    for (const [p, , cls] of EXPECTED) {
      const r = REPORTS_ROUTES.find((x) => x.path === p)!;
      expect(r.component, `${p} is not eager`).toBeUndefined();
      expect(typeof r.loadComponent, `${p} loadComponent`).toBe('function');
      const loaded = await (r.loadComponent as () => Promise<unknown>)();
      expect(loaded, `${p} -> the named class`).toBe(cls);
      expect(r.canDeactivate ?? [], `${p} leave guard`).toContain(leaveGuard);
    }
  });

  it('R6R1_ROUTES_GivenCatalogScreens_WhenRead_ThenEachChildIsGuardedBeyondReportsView', () => {
    // A11: KPI library, version, settings, targets and trend need the catalog decision; the guard asks the server (ReportsAccess)
    for (const [p] of EXPECTED) expect((REPORTS_ROUTES.find((x) => x.path === p)!.canActivate ?? []).length, `${p} guarded`).toBeGreaterThan(0);
  });
});

describe('reports strings stay lazy (initial bundle, R 2.10)', () => {
  it('R6R1_BUNDLE_GivenTheSources_WhenScanned_ThenOnlyFilesUnderFeaturesReportsImportReportsStrings', () => {
    const dir = appDir();
    const files = fs.readdirSync(dir, { recursive: true }).map((f) => f.replace(/\\/g, '/')).filter((f) => f.endsWith('.ts') && !f.endsWith('.spec.ts'));
    expect(files).toContain('features/reports/reports-strings.ts');
    const importers = files.filter((f) => /from\s+['"][^'"]*reports-strings['"]/.test(fs.readFileSync(`${dir}/${f}`, 'utf8')));
    expect(importers.length, 'the strings are used').toBeGreaterThan(0);
    expect(importers.filter((f) => !f.startsWith('features/reports/')), 'no eager importer').toEqual([]);
    for (const eager of ['app.routes.ts', 'app.ts', 'app.config.ts', 'shell/menu.ts', 'shell/staff-shell.ts', 'features/reports/reports.routes.ts']) {
      if (!files.includes(eager)) continue;
      expect(fs.readFileSync(`${dir}/${eager}`, 'utf8'), `${eager} does not import reports-strings`).not.toMatch(/reports-strings/);
    }
  });

  it('R6R1_CHART_GivenThePackage_WhenRead_ThenNoChartLibraryIsADependency', () => {
    const pkgPath = [`${proc.cwd()}/package.json`, `${proc.cwd()}/frontend/package.json`].find((p) => fs.existsSync(p))!;
    const pkg = JSON.parse(fs.readFileSync(pkgPath, 'utf8')) as { dependencies?: Record<string, string>; devDependencies?: Record<string, string> };
    const deps = Object.keys({ ...pkg.dependencies, ...pkg.devDependencies });
    expect(deps.filter((d) => /chart|d3|echarts|highcharts|plotly|apexcharts|recharts|ngx-charts|vega/i.test(d)), 'hand-written SVG only').toEqual([]);
  });
});
