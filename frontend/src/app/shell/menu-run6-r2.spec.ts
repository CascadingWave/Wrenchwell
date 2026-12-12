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
 * Run 6 R2b (QA, red first; R 20, D23, C-06, binding UI decisions): the Reports group gains "Data quality" (/reports/data-quality) and
 * "Compliance" (/reports/compliance), both reports.view, after "KPI library" and "Targets" (the order of the screen design's shell). Budgets
 * have no menu item (reached from the KPI library and the cost KPI rows); the mockup scr-rpt-budgets draws the shell with data-active
 * "Targets", so /reports/budgets highlights Targets (the Developer's kickoff named KPI library "check the mockup and follow it": the mockup
 * wins; flagged in the QA report). A compliance report (/reports/compliance/<code>) highlights Compliance. The group is still shown only
 * on the server's catalog decision (A11). Later-round items stay out.
 */
@Component({ template: '' })
class Blank {}

const ACCESS_URL = '/api/v1/reports/access';
// Run 6 K321: Dashboards, Report catalog, Report builder, Saved reports and Imports and exports are built in R3b (menu-run6-r3.spec.ts)
// Run 6 K331: Schedules, Audit packets and API and webhooks are built in R4b (menu-run6-r4.spec.ts); Budgets still has no item of its own
const LATER = ['Budgets'];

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
const group = () => MENU.find((g) => (g.id as string) === 'reports')!;

describe('MENU, Run 6 R2 Reports group', () => {
  it('R6R2_MENU_GivenTheMenu_WhenRead_ThenKpiLibraryTargetsDataQualityAndComplianceInTheShellOrder', () => {
    // Run 6 K321: the R2 items keep their relative order; the R3b items join in the shell order
    expect(group().items.map((i) => [i.label, i.route, i.permission]).filter(([l]) => ['KPI library', 'Targets', 'Data quality', 'Compliance'].includes(l))).toEqual([
      ['KPI library', '/reports/kpi', 'reports.view'],
      ['Targets', '/reports/kpi/targets', 'reports.view'],
      ['Data quality', '/reports/data-quality', 'reports.view'],
      ['Compliance', '/reports/compliance', 'reports.view'],
    ]);
  });

  it('R6R2_MENU_GivenTheGroup_WhenRead_ThenNoLaterRoundItemNoBudgetsItemAndRoutesStayUnique', () => {
    const labels = group().items.map((i) => i.label);
    for (const l of LATER) expect(labels, l).not.toContain(l);
    const all = MENU.flatMap((g) => g.items.map((i) => i.route));
    expect(new Set(all).size).toBe(all.length);
    expect(MENU.map((g) => g.id)).toEqual(['requests', 'work_orders', 'assets', 'scheduling', 'parts', 'reports', 'admin']);
  });

  it('R6R2_MENU_GivenR2Urls_WhenActiveItemIsResolved_ThenDataQualityComplianceAndBudgetsFollowTheMockups', () => {
    expect(activeItem('/reports/data-quality')?.label).toBe('Data quality');
    expect(activeItem('/reports/compliance')?.label).toBe('Compliance');
    expect(activeItem('/reports/compliance/cmp_calibration')?.label).toBe('Compliance');
    expect(activeItem('/reports/budgets')?.label, 'scr-rpt-budgets data-active="Targets"').toBe('Targets');
    // R1 behaviour unchanged
    expect(activeItem('/reports/kpi/settings')?.label).toBe('KPI library');
    expect(activeItem('/reports/kpi/targets')?.label).toBe('Targets');
    // the assets data-quality list keeps its own item (no capture by the reports item)
    expect(activeItem('/assets/data-quality')?.route).not.toBe('/reports/data-quality');
  });
});

describe('SideMenu, Run 6 R2 Reports links (server decision, A11)', () => {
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

  it('R6R2_MENU_GivenTheServerSaysCatalog_WhenRendered_ThenTheFourReportsLinks', async () => {
    await open(['reports.view', 'reports.administer', 'reports.approve'], true);
    // Run 6 K321: + the R3b links (no Report builder without reports.create); Run 6 K331: + Schedules and API and webhooks (no Audit packets
    // without records.export)
    expect(reportLinks()).toEqual(['/reports/dashboards', '/reports/catalog', '/reports/saved', '/reports/kpi', '/reports/kpi/targets', '/reports/schedules', '/reports/data-quality',
      '/reports/compliance', '/reports/api', '/reports/imports-exports']);
  });

  it('A11_GivenATechnician_WhenRendered_ThenNoDataQualityOrComplianceLink', async () => {
    await open(['reports.view', 'work_orders.view', 'data_quality.view'], false);
    expect(reportLinks(), 'Run 6 K321: Dashboards only (the server says catalog false)').toEqual(['/reports/dashboards']);
  });
});
