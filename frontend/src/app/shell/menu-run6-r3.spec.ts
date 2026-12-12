import { Component, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { Session } from '../core/session';
import { leaveGuard } from './dirty';
import { REPORTS_ROUTES } from '../features/reports/reports.routes';
import { MENU, SideMenu, activeItem } from './menu';
import { Preferences } from './preferences';
import { Toast } from './toast';

/**
 * Run 6 R3b (QA, red first; R 20, D23, C-06, binding UI decisions): the Reports group gains "Dashboards" (/reports/dashboards), "Report
 * catalog" (/reports/catalog), "Report builder" (/reports/builder, reports.create), "Saved reports" (/reports/saved) and "Imports and
 * exports" (/reports/imports-exports), in the order of the screen design's shell (design/ui-spec/assets/shell.js lines 128-133: Dashboards,
 * Report catalog, Report builder, Saved reports, KPI library, Targets, [Schedules R4], Data quality, Compliance, [Audit packets, API and
 * webhooks R4], Imports and exports). Active item (mockups' data-active): the operations page, a dashboard and its editor highlight
 * Dashboards; the viewer and its print view highlight Report catalog; KPI alerts highlight Targets (C-06). The R3 children are lazy under
 * the ONE 'reports' parent, leave-guarded and titled "<screen> - Wrenchwell". Later-round items stay out.
 * QA assumption (flagged): the group still follows the server's decision; a Technician (catalog false, dashboards true) sees no catalog,
 * builder, saved-report, imports-and-exports or operations link (whether the group shows "Dashboards" alone is the Developer's call).
 */
@Component({ template: '' })
class Blank {}

const ACCESS_URL = '/api/v1/reports/access';
// Run 6 K331: Schedules, Audit packets and API and webhooks are built in R4b (menu-run6-r4.spec.ts)
const LATER = ['Budgets', 'KPI alerts', 'Operations overview'];

class FakePreferences {
  readonly store = signal<Record<string, unknown>>({});
  readonly set = vi.fn((key: string, value: unknown) => this.store.update((s) => ({ ...s, [key]: value })));
  readonly load = vi.fn(async () => undefined);
  get<T>(key: string, fallback: T): T {
    const v = this.store()[key];
    return v === undefined ? fallback : (v as T);
  }
}

type Fs = { readdirSync(p: string, o: { recursive: true }): string[]; readFileSync(p: string, enc: 'utf8'): string; existsSync(p: string): boolean };
const proc = (globalThis as unknown as { process: { cwd(): string; getBuiltinModule(m: string): unknown } }).process;
const fs = proc.getBuiltinModule('node:fs') as Fs;
function appDir(): string {
  for (const p of [`${proc.cwd()}/src/app`, `${proc.cwd()}/frontend/src/app`]) if (fs.existsSync(`${p}/features`)) return p;
  throw new Error(`src/app folder not found from ${proc.cwd()}`);
}

const settle = async () => { for (let i = 0; i < 6; i++) await new Promise((r) => setTimeout(r, 0)); };
const group = () => MENU.find((g) => (g.id as string) === 'reports')!;

const R3_ITEMS: [string, string, string][] = [
  ['Dashboards', '/reports/dashboards', 'reports.view'],
  ['Report catalog', '/reports/catalog', 'reports.view'],
  ['Report builder', '/reports/builder', 'reports.create'],
  ['Saved reports', '/reports/saved', 'reports.view'],
  ['KPI library', '/reports/kpi', 'reports.view'],
  ['Targets', '/reports/kpi/targets', 'reports.view'],
  ['Schedules', '/reports/schedules', 'reports.view'], // Run 6 K331: R4b item
  ['Data quality', '/reports/data-quality', 'reports.view'],
  ['Compliance', '/reports/compliance', 'reports.view'],
  ['Audit packets', '/reports/packets', 'records.export'], // Run 6 K331: R4b item
  ['API and webhooks', '/reports/api', 'reports.view'], // Run 6 K331: R4b item
  ['Imports and exports', '/reports/imports-exports', 'reports.view'],
];

describe('MENU, Run 6 R3 Reports group', () => {
  it('R6R3_MENU_GivenTheMenu_WhenRead_ThenTheNineItemsInTheShellOrder', () => {
    expect(group().items.map((i) => [i.label, i.route, i.permission])).toEqual(R3_ITEMS);
  });

  it('R6R3_MENU_GivenTheGroup_WhenRead_ThenNoLaterRoundItemAndRoutesStayUnique', () => {
    const labels = group().items.map((i) => i.label);
    for (const l of LATER) expect(labels, l).not.toContain(l);
    const all = MENU.flatMap((g) => g.items.map((i) => i.route));
    expect(new Set(all).size).toBe(all.length);
    expect(MENU.map((g) => g.id)).toEqual(['requests', 'work_orders', 'assets', 'scheduling', 'parts', 'reports', 'admin']);
  });

  it('R6R3_MENU_GivenR3Urls_WhenActiveItemIsResolved_ThenTheMockupsDataActive', () => {
    expect(activeItem('/reports/dashboards')?.label).toBe('Dashboards');
    expect(activeItem('/reports/dashboards/d-1')?.label).toBe('Dashboards');
    expect(activeItem('/reports/dashboards/d-1/edit')?.label).toBe('Dashboards');
    expect(activeItem('/reports/operations')?.label, 'scr-rpt-ops-leader data-active="Dashboards"').toBe('Dashboards');
    expect(activeItem('/reports/catalog')?.label).toBe('Report catalog');
    expect(activeItem('/reports/catalog/RW-WO-01')?.label, 'scr-rpt-viewer data-active="Report catalog"').toBe('Report catalog');
    expect(activeItem('/reports/catalog/RW-WO-01/print')?.label).toBe('Report catalog');
    expect(activeItem('/reports/builder')?.label).toBe('Report builder');
    expect(activeItem('/reports/saved')?.label).toBe('Saved reports');
    expect(activeItem('/reports/alerts')?.label, 'scr-kpi-alerts data-active="Targets" (C-06)').toBe('Targets');
    expect(activeItem('/reports/imports-exports')?.label).toBe('Imports and exports');
    // R1 / R2 unchanged
    expect(activeItem('/reports/budgets')?.label).toBe('Targets');
    expect(activeItem('/reports/kpi/settings')?.label).toBe('KPI library');
    expect(activeItem('/reports/compliance/cmp_pm')?.label).toBe('Compliance');
    // the Run 3 imports screens keep their own item (no capture by the reports item)
    expect(activeItem('/imports')?.route ?? '').not.toBe('/reports/imports-exports');
  });
});

describe('SideMenu, Run 6 R3 Reports links (server decision, A11)', () => {
  let f: ComponentFixture<SideMenu>;
  let el: HTMLElement;

  async function open(permissions: string[], catalog: boolean): Promise<void> {
    const prefs = new FakePreferences();
    prefs.store.set({ 'menu.groups': MENU.map((g) => g.id) });
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: '**', component: Blank }]),
        { provide: Preferences, useValue: prefs }, { provide: Toast, useValue: { show: vi.fn() } }],
    });
    const http = TestBed.inject(HttpTestingController);
    TestBed.inject(Session).me.set({
      user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' }, organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
      permissions, sites: [],
      session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
    });
    await TestBed.inject(Router).navigateByUrl('/');
    f = TestBed.createComponent(SideMenu);
    el = f.nativeElement;
    document.body.appendChild(el);
    f.detectChanges();
    for (let i = 0; i < 4; i++) {
      await settle();
      for (const r of http.match((x) => x.url === '/api/v1/me/recents')) r.flush({ items: [] });
      for (const r of http.match((x) => x.url.split('?')[0] === ACCESS_URL)) {
        r.flush({ dashboards: true, catalog, draftKpi: catalog, approveKpi: catalog, editTargets: catalog, export: catalog, viewCosts: catalog ? 'all' : 'none' });
      }
      f.detectChanges();
    }
  }

  afterEach(() => el?.remove());
  const reportLinks = () => [...el.querySelectorAll('a[href^="/reports"]')].map((a) => a.getAttribute('href'));

  it('R6R3_MENU_GivenTheServerSaysCatalog_WhenRendered_ThenTheNineReportsLinksInOrder', async () => {
    await open(['reports.view', 'reports.create', 'reports.administer', 'reports.approve'], true);
    // Run 6 K331: no Audit packets link without records.export
    expect(reportLinks()).toEqual(R3_ITEMS.map(([, r]) => r).filter((r) => r !== '/reports/packets'));
  });

  it('R6R3_MENU_GivenNoReportsCreate_WhenRendered_ThenNoReportBuilderLink', async () => {
    await open(['reports.view', 'reports.export'], true);
    expect(reportLinks()).not.toContain('/reports/builder');
    expect(reportLinks()).toContain('/reports/catalog');
  });

  it('RPT20_AC6_A11_GivenATechnician_WhenRendered_ThenNoCatalogBuilderSavedImportsOrOperationsLink', async () => {
    await open(['reports.view', 'work_orders.view'], false);
    for (const h of ['/reports/catalog', '/reports/builder', '/reports/saved', '/reports/imports-exports', '/reports/operations', '/reports/kpi']) {
      expect(reportLinks(), h).not.toContain(h);
    }
  });
});

describe('REPORTS_ROUTES, Run 6 R3 children (binding UI decisions)', () => {
  const R3: [string, RegExp, boolean][] = [
    ['dashboards', /^Dashboards - Wrenchwell$/, false],
    ['dashboards/:id', /- Wrenchwell$/, false],
    ['dashboards/:id/edit', /^Edit dashboard - Wrenchwell$/, false],
    ['operations', /^Operations overview - Wrenchwell$/, false],
    ['catalog', /^Report catalog - Wrenchwell$/, true],
    ['catalog/:code', /- Wrenchwell$/, true],
    ['catalog/:code/print', /- Wrenchwell$/, true],
    ['builder', /^Report builder - Wrenchwell$/, true],
    ['saved', /^Saved reports - Wrenchwell$/, true],
    ['alerts', /^KPI alerts - Wrenchwell$/, false],
    ['imports-exports', /^Imports and exports - Wrenchwell$/, false],
  ];

  it('R6R3_ROUTES_GivenTheTable_WhenRead_ThenTheElevenR3ChildrenAreLazyLeaveGuardedAndTitled', () => {
    for (const [p, title, catalogGuarded] of R3) {
      const r = REPORTS_ROUTES.filter((x) => x.path === p);
      expect(r.length, `exactly one '${p}'`).toBe(1);
      expect(r[0].component, `${p} is not eager`).toBeUndefined();
      expect(typeof r[0].loadComponent, `${p} loadComponent`).toBe('function');
      expect(String(r[0].title ?? ''), `${p} title`).toMatch(title);
      expect(r[0].canDeactivate ?? [], `${p} leave guard`).toContain(leaveGuard);
      if (catalogGuarded) expect((r[0].canActivate ?? []).length, `${p} asks the server's catalog decision (A11, K315)`).toBeGreaterThan(0);
    }
  });

  it('R6R3_ROUTES_GivenTheTable_WhenRead_ThenNoLaterRoundChildAndLiteralSegmentsBeforeParameters', () => {
    const paths = REPORTS_ROUTES.map((r) => r.path ?? '');
    // Run 6 K331: schedules, packets, api and webhooks are R4b children (menu-run6-r4.spec.ts); the executive summary route is exec-summary
    for (const later of ['deliveries', 'executive-summary']) expect(paths.some((p) => p.startsWith(later)), later).toBe(false);
    expect(paths.indexOf('dashboards'), 'the list before the id').toBeLessThan(paths.indexOf('dashboards/:id'));
    expect(paths.indexOf('catalog'), 'the catalog before a code').toBeLessThan(paths.indexOf('catalog/:code'));
  });

  it('R6R3_CHART_GivenTheReportsSources_WhenScanned_ThenNoPieChartAndNoPdfLibrary', () => {
    const dir = appDir();
    const files = fs.readdirSync(`${dir}/features/reports`, { recursive: true }).map((x) => x.replace(/\\/g, '/')).filter((x) => x.endsWith('.ts') && !x.endsWith('.spec.ts'))
      .filter((x) => !x.startsWith('reports-spec-kit'));
    for (const file of files) {
      const src = fs.readFileSync(`${dir}/features/reports/${file}`, 'utf8');
      expect(src, `${file}: no pie chart (PARTIAL by ruling)`).not.toMatch(/\bpie\b/i);
      expect(src, `${file}: no PDF generation (print view and CSV only)`).not.toMatch(/jspdf|pdfmake|html2pdf|application\/pdf/i);
    }
  });
});
