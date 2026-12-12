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
 * Run 6 R4b (QA, red first; R 20, D23, C-06, binding UI decisions): the Reports group gains "Schedules" (/reports/schedules, reports.view),
 * "Audit packets" (/reports/packets) and "API and webhooks" (/reports/api, reports.view) in the order of the screen design's shell
 * (design/ui-spec/assets/shell.js lines 128-133: Dashboards, Report catalog, Report builder, Saved reports, KPI library, Targets, Schedules,
 * Data quality, Compliance, Audit packets, API and webhooks, Imports and exports). Active item (mockups' data-active): the schedule form, a
 * schedule and the delivery log highlight Schedules; the executive summary highlights Dashboards; the webhooks page highlights API and
 * webhooks; the onboarding wizard highlights Imports and exports. The R4 children are lazy under the ONE 'reports' parent, leave-guarded and
 * titled "<screen> - Wrenchwell"; literal segments (schedules/new, schedules/deliveries) come before schedules/:id.
 * QA assumption (flagged): the Audit packets item carries permission records.export (the mockup: records.export on all sites; the server
 * also asks reports.export and all sites at the request), so a person without records.export sees no link.
 */
@Component({ template: '' })
class Blank {}

const ACCESS_URL = '/api/v1/reports/access';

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

const R4_ITEMS: [string, string, string][] = [
  ['Dashboards', '/reports/dashboards', 'reports.view'],
  ['Report catalog', '/reports/catalog', 'reports.view'],
  ['Report builder', '/reports/builder', 'reports.create'],
  ['Saved reports', '/reports/saved', 'reports.view'],
  ['KPI library', '/reports/kpi', 'reports.view'],
  ['Targets', '/reports/kpi/targets', 'reports.view'],
  ['Schedules', '/reports/schedules', 'reports.view'],
  ['Data quality', '/reports/data-quality', 'reports.view'],
  ['Compliance', '/reports/compliance', 'reports.view'],
  ['Audit packets', '/reports/packets', 'records.export'],
  ['API and webhooks', '/reports/api', 'reports.view'],
  ['Imports and exports', '/reports/imports-exports', 'reports.view'],
];

describe('MENU, Run 6 R4 Reports group', () => {
  it('R6R4_MENU_GivenTheMenu_WhenRead_ThenTheTwelveItemsInTheShellOrder', () => {
    expect(group().items.map((i) => [i.label, i.route, i.permission])).toEqual(R4_ITEMS);
  });

  it('R6R4_MENU_GivenTheMenu_WhenRead_ThenRoutesStayUniqueAndTheGroupsUnchanged', () => {
    const all = MENU.flatMap((g) => g.items.map((i) => i.route));
    expect(new Set(all).size).toBe(all.length);
    expect(MENU.map((g) => g.id)).toEqual(['requests', 'work_orders', 'assets', 'scheduling', 'parts', 'reports', 'admin']);
    expect(MENU.flatMap((g) => g.items.map((i) => i.label)), 'Sandboxes is an operator console item only').not.toContain('Sandboxes');
  });

  it('R6R4_MENU_GivenR4Urls_WhenActiveItemIsResolved_ThenTheMockupsDataActive', () => {
    expect(activeItem('/reports/schedules')?.label).toBe('Schedules');
    expect(activeItem('/reports/schedules/new')?.label).toBe('Schedules');
    expect(activeItem('/reports/schedules/sc-1')?.label).toBe('Schedules');
    expect(activeItem('/reports/schedules/deliveries')?.label, 'scr-rpt-deliveries data-active="Schedules"').toBe('Schedules');
    expect(activeItem('/reports/exec-summary')?.label, 'scr-rpt-exec-summary data-active="Dashboards"').toBe('Dashboards');
    expect(activeItem('/reports/packets')?.label).toBe('Audit packets');
    expect(activeItem('/reports/api')?.label).toBe('API and webhooks');
    expect(activeItem('/reports/webhooks')?.label, 'scr-wh-subscriptions data-active="API and webhooks"').toBe('API and webhooks');
    expect(activeItem('/reports/imports-exports/onboarding')?.label, 'scr-wiz-onboarding data-active="Imports and exports"').toBe('Imports and exports');
    // R1 to R3 unchanged
    expect(activeItem('/reports/operations')?.label).toBe('Dashboards');
    expect(activeItem('/reports/alerts')?.label).toBe('Targets');
    expect(activeItem('/reports/catalog/RW-WO-01/print')?.label).toBe('Report catalog');
    // the PM schedules of the Scheduling group keep their own item
    expect(activeItem('/scheduling/pm')?.route ?? '').not.toBe('/reports/schedules');
  });
});

describe('SideMenu, Run 6 R4 Reports links (server decision, A11)', () => {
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

  it('R6R4_MENU_GivenEveryReportsVerbAndRecordsExport_WhenRendered_ThenTheTwelveLinksInOrder', async () => {
    await open(['reports.view', 'reports.create', 'reports.export', 'reports.administer', 'reports.approve', 'records.export'], true);
    expect(reportLinks()).toEqual(R4_ITEMS.map(([, r]) => r));
  });

  it('R6R4_MENU_GivenNoRecordsExport_WhenRendered_ThenNoAuditPacketsLinkButSchedulesAndApi', async () => {
    await open(['reports.view', 'reports.export'], true);
    expect(reportLinks()).not.toContain('/reports/packets');
    expect(reportLinks()).toContain('/reports/schedules');
    expect(reportLinks()).toContain('/reports/api');
  });

  it('R6R4_MENU_GivenATechnician_WhenRendered_ThenNoR4Link', async () => {
    await open(['reports.view', 'work_orders.view'], false);
    for (const h of ['/reports/schedules', '/reports/packets', '/reports/api']) expect(reportLinks(), h).not.toContain(h);
  });
});

describe('REPORTS_ROUTES, Run 6 R4 children (binding UI decisions)', () => {
  const R4: [string, RegExp][] = [
    ['schedules', /^Report schedules - Wrenchwell$/],
    ['schedules/new', /^New report schedule - Wrenchwell$/],
    ['schedules/deliveries', /^Delivery log - Wrenchwell$/],
    ['schedules/:id', /- Wrenchwell$/],
    ['exec-summary', /executive summary.* - Wrenchwell$/i],
    ['packets', /^Audit packets - Wrenchwell$/],
    ['api', /^API - Wrenchwell$/],
    ['webhooks', /^Webhooks and events - Wrenchwell$/],
    ['imports-exports/onboarding', /^Set up your starting data - Wrenchwell$/],
  ];

  it('R6R4_ROUTES_GivenTheTable_WhenRead_ThenTheNineR4ChildrenAreLazyLeaveGuardedAndTitled', () => {
    for (const [p, title] of R4) {
      const r = REPORTS_ROUTES.filter((x) => x.path === p);
      expect(r.length, `exactly one '${p}'`).toBe(1);
      expect(r[0].component, `${p} is not eager`).toBeUndefined();
      expect(typeof r[0].loadComponent, `${p} loadComponent`).toBe('function');
      expect(String(r[0].title ?? ''), `${p} title`).toMatch(title);
      expect(r[0].canDeactivate ?? [], `${p} leave guard`).toContain(leaveGuard);
      expect((r[0].canActivate ?? []).length, `${p} is guarded (reports.view at the parent; the server decision here)`).toBeGreaterThan(0);
    }
  });

  it('R6R4_ROUTES_GivenTheTable_WhenRead_ThenLiteralSegmentsBeforeTheScheduleIdAndOnboardingBeforeNothingElse', () => {
    const paths = REPORTS_ROUTES.map((r) => r.path ?? '');
    const id = paths.indexOf('schedules/:id');
    expect(paths.indexOf('schedules/new'), 'new before :id').toBeLessThan(id);
    expect(paths.indexOf('schedules/deliveries'), 'deliveries before :id').toBeLessThan(id);
    expect(paths.indexOf('schedules'), 'the list before :id').toBeLessThan(id);
    expect(paths.filter((p) => /pdf/i.test(p)), 'no PDF route').toEqual([]);
  });

  it('R6R4_ROUTES_GivenEveryR4Child_WhenLoaded_ThenAComponentClassResolves', async () => {
    for (const [p] of R4) {
      const r = REPORTS_ROUTES.find((x) => x.path === p)!;
      const c = await (r.loadComponent as () => Promise<unknown>)();
      expect(typeof c, `${p} resolves a component`).toBe('function');
    }
  });
});
