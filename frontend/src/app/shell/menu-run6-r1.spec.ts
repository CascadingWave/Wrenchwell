import { Component, signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Router, provideRouter } from '@angular/router';
import { Session } from '../core/session';
import { MENU, SideMenu, activeItem } from './menu';
import { Preferences } from './preferences';
import { Toast } from './toast';

/**
 * Run 6 R1b (QA, red first; R 20, D23, C-06, digest R1.1): the menu gains the group 'reports' (the closed MenuGroup.id union widened on
 * purpose, a register entry), label "Reports", tile t6 (UI Standard 9.1: Parts t5, Reports t6, Admin t1), placed after Parts and before
 * Admin. In R1 it lists ONLY the items whose screens exist: "KPI library" (/reports/kpi) and "Targets" (/reports/kpi/targets), both
 * reports.view. The group is shown only when the SERVER's decision GET /api/v1/reports/access says catalog true (A11; the client never
 * re-derives it): a Technician (reports.view only) does not see it; a person without reports.view causes no access request at all.
 * Active item (C-06): settings, versions and trend highlight KPI library; targets highlights Targets.
 */
@Component({ template: '' })
class Blank {}

const ACCESS_URL = '/api/v1/reports/access';
// Run 6 K310: 'Data quality' and 'Compliance' are built in R2b (menu-run6-r2.spec.ts) and leave the later-round list
// Run 6 K321: Dashboards, Report catalog, Report builder, Saved reports and Imports and exports are built in R3b (menu-run6-r3.spec.ts)
// Run 6 K331: Schedules, Audit packets and API and webhooks are built in R4b (menu-run6-r4.spec.ts); no later-round item is left
const LATER: string[] = [];

class FakePreferences {
  readonly store = signal<Record<string, unknown>>({});
  readonly set = vi.fn((key: string, value: unknown) => this.store.update((s) => ({ ...s, [key]: value })));
  readonly load = vi.fn(async () => undefined);
  get<T>(key: string, fallback: T): T {
    const v = this.store()[key];
    return v === undefined ? fallback : (v as T);
  }
}

const settle = async () => { for (let i = 0; i < 6; i++) await new Promise((r) => setTimeout(r, 0)); };
const group = () => MENU.find((g) => (g.id as string) === 'reports');

describe('MENU, Run 6 R1b Reports group', () => {
  it('R6R1_MENU_GivenTheMenu_WhenRead_ThenAReportsGroupTileT6WithExactlyKpiLibraryAndTargets', () => {
    const g = group();
    expect(g, 'the reports group').toBeTruthy();
    expect(g!.label).toBe('Reports');
    expect(g!.tile).toBe('t6');
    expect(g!.items.map((i) => [i.label, i.route, i.permission])).toEqual([
      ['Dashboards', '/reports/dashboards', 'reports.view'], // Run 6 K321: R3b items in the shell order
      ['Report catalog', '/reports/catalog', 'reports.view'],
      ['Report builder', '/reports/builder', 'reports.create'],
      ['Saved reports', '/reports/saved', 'reports.view'],
      ['KPI library', '/reports/kpi', 'reports.view'],
      ['Targets', '/reports/kpi/targets', 'reports.view'],
      ['Schedules', '/reports/schedules', 'reports.view'], // Run 6 K331: R4b item
      ['Data quality', '/reports/data-quality', 'reports.view'], // Run 6 K310: R2b item
      ['Compliance', '/reports/compliance', 'reports.view'], // Run 6 K310: R2b item
      ['Audit packets', '/reports/packets', 'records.export'], // Run 6 K331: R4b item
      ['API and webhooks', '/reports/api', 'reports.view'], // Run 6 K331: R4b item
      ['Imports and exports', '/reports/imports-exports', 'reports.view'], // Run 6 K321: R3b item
    ]);
  });

  it('R6R1_MENU_GivenTheGroupOrder_WhenRead_ThenReportsSitsBetweenPartsAndAdmin', () => {
    expect(MENU.map((g) => g.id)).toEqual(['requests', 'work_orders', 'assets', 'scheduling', 'parts', 'reports', 'admin']);
  });

  it('R6R1_MENU_GivenTheReportsGroup_WhenRead_ThenNoLinkToALaterRoundScreenAndRoutesStayUnique', () => {
    const labels = group()!.items.map((i) => i.label);
    for (const l of LATER) expect(labels, l).not.toContain(l);
    const all = MENU.flatMap((g) => g.items.map((i) => i.route));
    expect(new Set(all).size).toBe(all.length);
    for (const i of group()!.items) expect(i.label).not.toMatch(/\b(Cancel|Hold|Delete|Save)\b/);
  });

  it('R6R1_MENU_GivenReportsUrls_WhenActiveItemIsResolved_ThenSettingsVersionsAndTrendHighlightKpiLibrary', () => {
    expect(activeItem('/reports/kpi')?.label).toBe('KPI library');
    expect(activeItem('/reports/kpi/settings')?.label).toBe('KPI library');
    expect(activeItem('/reports/kpi/wo.overdue_count/versions')?.label).toBe('KPI library');
    expect(activeItem('/reports/kpi/wo.overdue_count/trend')?.label).toBe('KPI library');
    expect(activeItem('/reports/kpi/targets')?.label).toBe('Targets');
  });
});

describe('SideMenu, Run 6 R1b Reports visibility (server decision, A11)', () => {
  let http: HttpTestingController;
  let f: ComponentFixture<SideMenu>;
  let el: HTMLElement;
  let asked = 0;

  async function open(permissions: string[], catalog: boolean | 'error'): Promise<void> {
    const prefs = new FakePreferences();
    prefs.store.set({ 'menu.groups': MENU.map((g) => g.id) });
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: '**', component: Blank }]),
        { provide: Preferences, useValue: prefs }, { provide: Toast, useValue: { show: vi.fn() } }],
    });
    http = TestBed.inject(HttpTestingController);
    asked = 0;
    TestBed.inject(Session).me.set({
      user: { id: 'u-me', name: 'Toni Tech', email: 'ops@x.test' }, organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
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
        asked++;
        if (catalog === 'error') r.flush({ status: 503, code: 'unavailable' }, { status: 503, statusText: 'Unavailable' });
        else r.flush({ dashboards: true, catalog, draftKpi: catalog, approveKpi: catalog, editTargets: catalog, export: catalog, viewCosts: catalog ? 'all' : 'none' });
      }
      f.detectChanges();
    }
  }

  afterEach(() => el?.remove());

  const header = () => [...el.querySelectorAll('button[aria-expanded]')].find((b) => (b.textContent ?? '').trim().startsWith('Reports'));
  const reportLinks = () => [...el.querySelectorAll('a[href^="/reports"]')].map((a) => a.getAttribute('href'));

  it('R6R1_MENU_GivenTheServerSaysCatalog_WhenRendered_ThenReportsWithKpiLibraryAndTargets', async () => {
    await open(['reports.view', 'reports.administer', 'reports.approve'], true);
    expect(header(), 'the Reports group').toBeTruthy();
    // Run 6 K310: + the R2b items; Run 6 K321: + the R3b items (no Report builder without reports.create); Run 6 K331: + Schedules and API and
    // webhooks (no Audit packets without records.export)
    expect(reportLinks()).toEqual(['/reports/dashboards', '/reports/catalog', '/reports/saved', '/reports/kpi', '/reports/kpi/targets', '/reports/schedules', '/reports/data-quality',
      '/reports/compliance', '/reports/api', '/reports/imports-exports']);
  });

  it('A11_GivenATechnicianWithReportsViewOnly_WhenRendered_ThenNoReportsGroup', async () => {
    await open(['reports.view', 'work_orders.view'], false);
    // Run 6 K321: the server's dashboards decision shows the group with Dashboards only; no catalog item
    expect(header(), 'the Reports group with Dashboards only').toBeTruthy();
    expect(reportLinks()).toEqual(['/reports/dashboards']);
    expect([...el.querySelectorAll('a[href="/work-orders"]')].length, 'other groups unaffected').toBeGreaterThan(0);
  });

  it('A11_GivenCreateAndExportKeysButTheServerSaysNo_WhenRendered_ThenNoReportsGroup', async () => {
    await open(['reports.view', 'reports.create', 'reports.export'], false);
    expect(reportLinks(), 'Run 6 K321: Dashboards only (the server says catalog false)').toEqual(['/reports/dashboards']);
  });

  it('R6R1_MENU_GivenNoReportsView_WhenRendered_ThenNoAccessRequestAndNoGroup', async () => {
    await open(['work_orders.view'], true);
    expect(asked, 'no GET /reports/access (no 403 in the failed-request counter)').toBe(0);
    expect(header()).toBeFalsy();
  });

  it('R6R1_MENU_GivenTheAccessAnswerFails_WhenRendered_ThenTheGroupIsHiddenAndTheMenuStillRenders', async () => {
    await open(['reports.view', 'reports.administer', 'work_orders.view'], 'error');
    expect(header()).toBeFalsy();
    expect([...el.querySelectorAll('a[href="/work-orders"]')].length).toBeGreaterThan(0);
  });
});
