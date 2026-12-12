import { Route } from '@angular/router';
import { MENU } from './menu';
import { schedulingRoutes } from '../features/scheduling/scheduling.routes';
import { technicianRoutes } from '../features/work-orders/technician.routes';

/**
 * Run 4 R6b (QA, red first; brief qa_r6bb file 3; fork K118; Functional Spec Planning 9): the Scheduling group gains exactly three inline
 * items - "Backlog" (/scheduling/backlog, scheduling.view), "Print" (/scheduling/print, scheduling.view) and "My day" (/work/my, work_orders.view
 * or scheduling.view: K118 names no permission; spec 8 gives the Technician scheduling.view own orders and Run 3 guards /work/my with
 * work_orders.view, so either is accepted). Nothing else is added to the menu (every earlier item of every group is kept, the total grows by 3).
 * backlog and print are lazy, guarded routes of schedulingRoutes (mounted under /scheduling); /work/my stays the lazy Run 3 route.
 * Mockup difference: the mockups' routes are /planning/backlog, /planning/print and /my-day; the brief's routes are asserted.
 * Note for the builder: "My work" (Work orders group) and "My day" (Scheduling group) share /work/my; the favorites map and activeItem key on
 * the route, so the active item for /work/my is whichever comes first (not asserted here; a design note).
 * The R2b-R6a menu files are left unchanged (QA rule: never modify an existing passing test).
 */

type Flat = { path: string; lazy: boolean; order: number; guarded: boolean };

function flatten(list: Route[], prefix = '', lazyParent = false, out: Flat[] = []): Flat[] {
  for (const r of list) {
    const full = [prefix, r.path ?? ''].filter(Boolean).join('/');
    const lazy = lazyParent || !!r.loadComponent || !!r.loadChildren;
    out.push({ path: full, lazy, order: out.length, guarded: (r.canActivate ?? []).length > 0 });
    if (r.children) flatten(r.children, full, lazy, out);
  }
  return out;
}

/** Every menu route before R6b, per group, in order (snapshot of shell/menu.ts at the start of R6b). */
const BEFORE: Record<string, string[]> = {
  requests: ['/requests', '/requests/new', '/requests/mine', '/settings/requests/intake', '/admin/requests/categories', '/admin/requests/routing'],
  work_orders: ['/work-orders', '/work/my'],
  assets: ['/assets', '/locations', '/assets/classes', '/assets/transfers', '/assets/custody', '/assets/data-quality', '/assets/labels', '/assets/scan', '/imports'],
  scheduling: ['/scheduling/pm', '/scheduling/pm/changes', '/scheduling/pm/lookahead', '/scheduling/pm/compliance', '/scheduling/inspections',
    '/planning/calendar-exclusions', '/scheduling/time-zone', '/scheduling/board', '/scheduling/availability', '/scheduling/freeze'],
  admin: ['/admin/users', '/admin/roles', '/admin/teams', '/admin/qualification-types', '/admin/service-accounts', '/admin/delegations', '/admin/sites',
    '/admin/settings', '/admin/config-changes', '/admin/notifications/delivery', '/admin/jobs', '/audit/events', '/audit/security', '/audit/chain',
    '/records/retention', '/records/status', '/records/holds', '/records/purge', '/records/exports', '/admin/work-order-types', '/admin/work-order-reasons',
    '/admin/work-order-priorities', '/clocks/templates'],
};
const BEFORE_TOTAL = Object.values(BEFORE).reduce((n, l) => n + l.length, 0);

describe('scheduling.routes, Run 4 R6b backlog and print', () => {
  const flat = flatten(schedulingRoutes);

  it('R6B_ROUTES_GivenBacklogAndPrint_WhenResolved_ThenEachExistsOnceIsLazyAndGuarded', () => {
    for (const p of ['backlog', 'print']) {
      const all = flat.filter((f) => f.path === p);
      expect(all.length, `exactly one route for /scheduling/${p}`).toBe(1);
      expect(all[0].lazy, `/scheduling/${p} is lazy`).toBe(true);
      expect(all[0].guarded, `/scheduling/${p} has a canActivate guard`).toBe(true);
      const r = schedulingRoutes.find((x) => x.path === p)!;
      expect(r.component, `/scheduling/${p}: no eager component`).toBeUndefined();
    }
  });

  it('R6B_ROUTES_GivenTheEarlierRoutes_WhenResolved_ThenTheyAreKept', () => {
    for (const p of ['time-zone', 'pm', 'pm/new', 'pm/changes', 'pm/changes/:id', 'pm/lookahead', 'pm/compliance', 'pm/import', 'pm/:id/edit', 'pm/:id',
      'inspections', 'inspections/preuse/:cycleId', 'inspections/:id', 'routes/new', 'routes/:id', 'board', 'schedule/:workOrderId', 'availability', 'freeze'])
      expect(flat.some((f) => f.path === p), p).toBe(true);
  });

  it('R6B_ROUTES_GivenMyDay_WhenResolved_ThenWorkMyIsStillTheOneLazyTechnicianRoute', () => {
    const my = flatten(technicianRoutes).filter((f) => f.path === 'my');
    expect(my.length, 'exactly one /work/my').toBe(1);
    expect(my[0].lazy).toBe(true);
    expect(my[0].guarded).toBe(true);
  });
});

describe('MENU, Run 4 R6b Backlog, Print, My day (K118)', () => {
  const all = () => MENU.flatMap((g) => g.items.map((i) => ({ ...i, group: g.id as string })));
  const scheduling = () => MENU.find((g) => (g.id as string) === 'scheduling')!;

  it('R6B_MENU_GivenTheSchedulingGroup_WhenRead_ThenTheThreeEntriesAreThereOnceWithTheirLabelsAndPermissions', () => {
    const cases: [string, string, string[]][] = [
      ['Backlog', '/scheduling/backlog', ['scheduling.view']],
      ['Print', '/scheduling/print', ['scheduling.view']],
      ['My day', '/scheduling/my-day', ['work_orders.view', 'scheduling.view']], // Developer edit (K130): own menu route, lazy redirect to /work/my
    ];
    for (const [label, route, permissions] of cases) {
      const items = scheduling().items.filter((i) => i.route === route);
      expect(items.length, `exactly one Scheduling item for ${route}`).toBe(1);
      expect(items[0].label).toBe(label);
      expect(permissions, `${label} permission`).toContain(items[0].permission);
      expect(all().filter((i) => i.label === label).length, `the label "${label}" once in the menu`).toBe(1);
    }
  });

  it('R6B_MENU_GivenTheMenu_WhenRead_ThenNothingElseIsAddedAndEveryEarlierItemIsKeptInItsGroup', () => {
    for (const [group, routes] of Object.entries(BEFORE)) {
      const g = MENU.find((x) => (x.id as string) === group);
      expect(g, `group ${group}`).toBeTruthy();
      for (const r of routes) expect(g!.items.some((i) => i.route === r), `${group} keeps ${r}`).toBe(true);
    }
    expect(scheduling().items.length, 'Scheduling grows by exactly three').toBe(BEFORE['scheduling'].length + 3);
    // R7 disclosed edit (Run 4 file): the whole menu grows by the three R6b items plus the one R7 Administration item (Automation); Scheduling growth above is unchanged
    // Run 9 R1 (disclosed amendment, register K571): new menu items (+1 Review tasks in Work orders, +3 Clock version changes, Calculations, Review templates in Administration)
    // Run 9 R2 (disclosed amendment, register K602): new menu items (+2 Pack records, Retention acknowledgments in Administration)
    // Run 9 R3 (disclosed amendment, register K616): new menu items (+4 Signature slots, Step-up settings, Sign-only accounts, Certifications in Administration)
    // Run 9 R4 (disclosed amendment, register K640): new menu items (+4 Qualified on, Qualification requirements, Visibility rules, External accounts in Administration)
    expect(all().length, 'the whole menu grows by exactly three in R6b (+1 Automation in R7)').toBe(BEFORE_TOTAL + 3 + 1 + 1 + 3 + 1 + 5 + 2 + 2 + 2 + 5 + 3 + 4 + 2 + 4 + 4 + 4 + 1 + 1 + 1 + 1 + 1 + 1 + 1); // Run 16 R2 (disclosed amendment, F1841): + Vendor invoices (Parts, the INV-25d cross-order invoice list) // Run 15 R5 (disclosed amendment, F1679): + Food (Assets, the one Food menu literal of the lazy parent food, shown where the pack is on) // Run 13b R1 (disclosed amendment, F1530): + Healthcare (Assets, the one Healthcare menu literal of the lazy parent healthcare, shown where the pack is on) // Run 14 R1 (disclosed amendment, F1313): + Refrigerant (Assets, the one Refrigerant menu literal of the lazy parent refrigerant, shown where the pack is on) // Run 13 R1 (disclosed amendment, F1241): + Fleet (Assets, the one Fleet menu literal of the lazy parent fleet) // Run 12 R2d (disclosed amendment, F701): + Permits (Work orders, the one F536 permit menu literal) // Run 12 R1b (disclosed amendment, F561): + Safety (Work orders) // Run 9 R4 +4 (K640) // Run 8 K8-50/K8-62 disclosed edit (R4b QA): + Devices, Mobile settings, Held entries, Sync conflicts (Admin) // Run 6 K331: + Schedules, Audit packets, API and webhooks (R4b) // Run 6 K321: + Dashboards, Report catalog, Report builder, Saved reports, Imports and exports // Run 5 R4 disclosed edit (K246): + Counts, Calibration // Run 5 R3 disclosed edit (K225): + Reorder, Vendors, Requisitions, Purchase orders, Receiving // Run 5 R2 disclosed edit (K215): + Parts to review // R8 disclosed edit: + the R8 Projects item; Run 5 R1 (K197): + the 3 Parts items // Run 6 K293: reports group (+ KPI library, Targets) // Run 6 K310: + Data quality, Compliance (R2b)
    const wo = MENU.find((x) => (x.id as string) === 'work_orders')!;
    expect(wo.items.find((i) => i.route === '/work/my')?.label, 'the Run 3 "My work" item is kept').toBe('My work');
    // Run 5 R1 disclosed edit (K197): the Parts group (3 items) is added deliberately
    expect(MENU.map((g) => g.id), 'no new group').toEqual(['requests', 'work_orders', 'assets', 'scheduling', 'parts', 'reports', 'admin']); // Run 6 K293: reports group
    expect(scheduling().tile, 'the Planned work tile is the Scheduling group (t4)').toBe('t4');
  });

  it('R6B_MENU_GivenTheNewItems_WhenRead_ThenEachResolvesToADeclaredRoute', () => {
    const sched = flatten(schedulingRoutes).map((f) => `/scheduling/${f.path}`);
    for (const r of ['/scheduling/backlog', '/scheduling/print']) expect(sched, `${r} resolves`).toContain(r);
    expect(flatten(technicianRoutes).map((f) => `/work/${f.path}`)).toContain('/work/my');
  });
});
