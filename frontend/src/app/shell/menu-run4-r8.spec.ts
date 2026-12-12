import { Route, Routes } from '@angular/router';
import { MENU } from './menu';
import { routes } from '../app.routes';

/**
 * Run 4 R8 (QA, red first; fork K151; Functional Spec Projects v1 section 10 and ruling R-J7): the Work orders group gains exactly ONE inline
 * item "Projects" (/projects, projects.view). Nothing else is added (every earlier item of every group is kept, the whole menu grows by 1, no
 * new group: MenuGroup is not widened). The project screens live inside ONE lazy parent 'projects' (loadChildren, no eager component) of
 * app.routes: '' (scr-prj-list), 'new' (scr-prj-form), ':id' (scr-prj-detail), each guarded (canActivate on the child, or canActivate /
 * canMatch on the parent). An extra ':id/edit' child (spec 10 names /projects/:id/edit) is allowed, not required.
 * API (for the record; asserted in features/projects/prj-r8.spec.ts): GET/POST /api/v1/projects, GET/PUT /projects/{id}, POST
 * /projects/{id}/transition { to, reason }, POST /projects/{id}/orders { workOrderIds[] }, POST /projects/{id}/orders/remove { workOrderIds[] },
 * GET /projects/{id}/rollup, GET /projects/{id}/progress.
 * The lazy table is loaded inside the tests (a missing file or route fails the test, not the suite).
 * Mockup difference: the mockups' breadcrumb says "Planned work"; the shell data-group is "workorders" and the brief puts the item in Work
 * orders: the Work orders group is asserted.
 * Earlier menu files are left unchanged (QA rule: never modify an existing passing test).
 */

/** Every menu route before R8, per group, in order (snapshot of shell/menu.ts at the start of R8, after R7b's Automation). */
const BEFORE: Record<string, string[]> = {
  requests: ['/requests', '/requests/new', '/requests/mine', '/settings/requests/intake', '/admin/requests/categories', '/admin/requests/routing'],
  work_orders: ['/work-orders', '/work/my'],
  assets: ['/assets', '/locations', '/assets/classes', '/assets/transfers', '/assets/custody', '/assets/data-quality', '/assets/labels', '/assets/scan', '/imports'],
  scheduling: ['/scheduling/pm', '/scheduling/pm/changes', '/scheduling/pm/lookahead', '/scheduling/pm/compliance', '/scheduling/inspections',
    '/planning/calendar-exclusions', '/scheduling/time-zone', '/scheduling/board', '/scheduling/availability', '/scheduling/freeze',
    '/scheduling/backlog', '/scheduling/print', '/scheduling/my-day'],
  admin: ['/admin/users', '/admin/roles', '/admin/teams', '/admin/qualification-types', '/admin/service-accounts', '/admin/delegations', '/admin/sites',
    '/admin/settings', '/admin/config-changes', '/admin/notifications/delivery', '/admin/jobs', '/audit/events', '/audit/security', '/audit/chain',
    '/records/retention', '/records/status', '/records/holds', '/records/purge', '/records/exports', '/admin/work-order-types', '/admin/work-order-reasons',
    '/admin/work-order-priorities', '/clocks/templates', '/admin/automation'],
};
const BEFORE_TOTAL = Object.values(BEFORE).reduce((n, l) => n + l.length, 0);
const CHILDREN = ['', 'new', ':id'];

/** Every route declared at 'projects' anywhere in app.routes. */
function parents(list: Routes = routes, out: Route[] = []): Route[] {
  for (const r of list) {
    if (r.path === 'projects') out.push(r);
    if (r.children) parents(r.children, out);
  }
  return out;
}

/** Every route path of the whole app tree (eager), to prove no project route is declared eagerly elsewhere. */
function allPaths(list: Routes = routes, prefix = '', out: string[] = []): string[] {
  for (const r of list) {
    const full = [prefix, r.path ?? ''].filter(Boolean).join('/');
    out.push(full);
    if (r.children) allPaths(r.children, full, out);
  }
  return out;
}

async function lazyChildren(): Promise<Routes> {
  const p = parents().find((r) => !!r.loadChildren);
  if (!p) throw new Error("no lazy route 'projects' (loadChildren) in app.routes");
  const loaded = (await (p.loadChildren as () => Promise<unknown>)()) as Routes | { default?: Routes; routes?: Routes };
  const list = Array.isArray(loaded) ? loaded : (loaded.default ?? loaded.routes);
  if (!Array.isArray(list)) throw new Error('projects loadChildren did not answer a route table');
  return list;
}

describe('app.routes, Run 4 R8 projects (K151)', () => {
  it('R8_ROUTES_GivenAppRoutes_WhenResolved_ThenProjectsIsOneLazyParentWithNoEagerComponent', () => {
    const p = parents();
    expect(p.length, "exactly one 'projects' route").toBe(1);
    expect(!!p[0].loadChildren, 'it loads its children lazily').toBe(true);
    expect(p[0].component, 'no eager component').toBeUndefined();
    expect(p[0].loadComponent, 'a parent of children, not a single lazy page').toBeUndefined();
    const eager = allPaths().filter((x) => x.startsWith('projects/'));
    expect(eager, 'no project child declared eagerly in app.routes').toEqual([]);
  });

  it('R8_ROUTES_GivenTheLazyTable_WhenLoaded_ThenListNewAndDetailExistOnceAndAreGuarded', async () => {
    const parent = parents()[0];
    const parentGuarded = (parent?.canActivate ?? []).length > 0 || (parent?.canMatch ?? []).length > 0;
    const list = await lazyChildren();
    for (const c of CHILDREN) {
      const all = list.filter((r) => (r.path ?? '') === c);
      expect(all.length, `exactly one route '${c}' under /projects`).toBe(1);
      const r = all[0];
      expect(!!r.loadComponent || !!r.component || !!r.redirectTo || !!r.children, `'${c}' renders a page`).toBe(true);
      expect(parentGuarded || (r.canActivate ?? []).length > 0 || (r.canMatch ?? []).length > 0, `'${c}' is guarded`).toBe(true);
    }
    expect(list.findIndex((r) => r.path === 'new'), "'new' is matched before ':id'").toBeLessThan(list.findIndex((r) => r.path === ':id'));
  });
});

describe('MENU, Run 4 R8 Projects (K151)', () => {
  const all = () => MENU.flatMap((g) => g.items.map((i) => ({ ...i, group: g.id as string })));
  const workOrders = () => MENU.find((g) => (g.id as string) === 'work_orders')!;

  it('R8_MENU_GivenTheWorkOrdersGroup_WhenRead_ThenProjectsIsThereOnceWithProjectsView', () => {
    const items = workOrders().items.filter((i) => i.route === '/projects');
    expect(items.length, 'exactly one Work orders item for /projects').toBe(1);
    expect(items[0].label).toBe('Projects');
    expect(items[0].permission).toBe('projects.view');
    expect(all().filter((i) => i.label === 'Projects').length, 'the label "Projects" once in the menu').toBe(1);
    expect(all().filter((i) => i.route.startsWith('/projects')).length, 'no second project item (new, detail)').toBe(1);
  });

  it('R8_MENU_GivenTheMenu_WhenRead_ThenNothingElseIsAddedAndEveryEarlierItemIsKeptInItsGroup', () => {
    for (const [group, list] of Object.entries(BEFORE)) {
      const g = MENU.find((x) => (x.id as string) === group);
      expect(g, `group ${group}`).toBeTruthy();
      for (const r of list) expect(g!.items.some((i) => i.route === r), `${group} keeps ${r}`).toBe(true);
      // Run 8 K8-50 disclosed edit (R4b QA): the Admin group gains the four device items (Devices, Mobile settings, Held entries, Sync conflicts; K8-62)
      // Run 9 R1 (disclosed amendment, register K571): new menu items (Administration +3: Clock version changes, Calculations, Review templates)
      // Run 9 R2 (disclosed amendment, register K602): new menu items (+2 Pack records, Retention acknowledgments in Administration)
      // Run 9 R3 (disclosed amendment, register K616): new menu items (+4 Signature slots, Step-up settings, Sign-only accounts, Certifications in Administration)
      // Run 9 R4 (disclosed amendment, register K640): new menu items (+4 Qualified on, Qualification requirements, Visibility rules, External accounts in Administration)
      if (group === 'admin') expect(g!.items.length, 'admin + the four Run 8 device items').toBe(list.length + 4 + 3 + 2 + 4 + 4); // Run 9 R4 +4 (K640)
      else if (group === 'assets') expect(g!.items.length, 'assets + Fleet (Run 13 R1) + Refrigerant (Run 14 R1) + Healthcare (Run 13b R1) + Food (Run 15 R5)').toBe(list.length + 4); // Run 15 R5 (disclosed amendment, F1679): + Food (Assets, the one Food menu literal of the lazy parent food, shown where the pack is on) // Run 13b R1 (disclosed amendment, F1530): + Healthcare (Assets) // Run 14 R1 (disclosed amendment, F1313): + Refrigerant (Assets) // Run 13 R1 (disclosed amendment, F1241): + Fleet (Assets, the one Fleet menu literal of the lazy parent fleet)
      else if (group !== 'work_orders') expect(g!.items.length, `${group} unchanged`).toBe(list.length);
    }
    // Run 9 R1 (disclosed amendment, register K571): new menu items (+1 Review tasks)
    expect(workOrders().items.length, 'Work orders grows by exactly one').toBe(BEFORE['work_orders'].length + 1 + 1 + 1 + 1); // Run 12 R2d (disclosed amendment, F701): + Permits (Work orders, the one F536 permit menu literal) // Run 12 R1b (disclosed amendment, F561): + Safety (Work orders)
    // Run 5 R1 disclosed edit (K197): the Parts group (3 items) is added deliberately
    // Run 9 R1 (disclosed amendment, register K571): new menu items (+4)
    // Run 9 R2 (disclosed amendment, register K602): new menu items (+2 Pack records, Retention acknowledgments in Administration)
    // Run 9 R3 (disclosed amendment, register K616): new menu items (+4 Signature slots, Step-up settings, Sign-only accounts, Certifications in Administration)
    // Run 9 R4 (disclosed amendment, register K640): new menu items (+4 Qualified on, Qualification requirements, Visibility rules, External accounts in Administration)
    expect(all().length, 'the whole menu grows by exactly one').toBe(BEFORE_TOTAL + 1 + 3 + 1 + 5 + 2 + 2 + 2 + 5 + 3 + 4 + 2 + 4 + 4 + 4 + 1 + 1 + 1 + 1 + 1 + 1 + 1); // Run 16 R2 (disclosed amendment, F1841): + Vendor invoices (Parts, the INV-25d cross-order invoice list) // Run 15 R5 (disclosed amendment, F1679): + Food (Assets, the one Food menu literal of the lazy parent food, shown where the pack is on) // Run 13b R1 (disclosed amendment, F1530): + Healthcare (Assets) // Run 14 R1 (disclosed amendment, F1313): + Refrigerant (Assets) // Run 13 R1 (disclosed amendment, F1241): + Fleet (Assets, the one Fleet menu literal of the lazy parent fleet) // Run 12 R2d (disclosed amendment, F701): + Permits (Work orders, the one F536 permit menu literal) // Run 12 R1b (disclosed amendment, F561): + Safety (Work orders) // Run 9 R4 +4 (K640) // Run 8 K8-50/K8-62 disclosed edit (R4b QA): + Devices, Mobile settings, Held entries, Sync conflicts // Run 6 K331: + Schedules, Audit packets, API and webhooks (R4b) // Run 6 K321: + Dashboards, Report catalog, Report builder, Saved reports, Imports and exports // Run 5 R4 disclosed edit (K246): + Counts, Calibration // Run 5 R3 disclosed edit (K225): + Reorder, Vendors, Requisitions, Purchase orders, Receiving // Run 5 R2 disclosed edit (K215): + Parts to review // Run 6 K293: reports group (+ KPI library, Targets) // Run 6 K310: + Data quality, Compliance (R2b)
    // Run 5 R1 disclosed edit (K197): the Parts group (3 items) is added deliberately
    expect(MENU.map((g) => g.id), 'no new group').toEqual(['requests', 'work_orders', 'assets', 'scheduling', 'parts', 'reports', 'admin']); // Run 6 K293: reports group
  });

  it('R8_MENU_GivenTheNewItem_WhenRead_ThenItResolvesToTheLazyListRoute', async () => {
    const list = await lazyChildren();
    expect(list.some((r) => (r.path ?? '') === ''), '/projects resolves to the lazy list').toBe(true);
  });
});
