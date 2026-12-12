import { Route, Routes } from '@angular/router';
import { MENU } from './menu';
import { routes } from '../app.routes';

/**
 * Run 4 R7b (QA, red first; brief qa_r7b file 2; fork K142; Functional Spec Automation 9): the Administration group gains exactly ONE inline
 * item "Automation" (/admin/automation, automation.view). Nothing else is added (every earlier item of every group is kept, the total grows
 * by 1, no new group: the spec's "new group Automation" is superseded by K142's one inline item). The five automation routes live inside ONE
 * lazy parent 'admin/automation' (loadChildren, no eager component) of app.routes: '' (list), 'rules/new', 'rules/:id', 'rules/:id/test',
 * 'runs', each guarded (canActivate on the child, or canActivate / canMatch on the parent).
 * The lazy table is loaded inside the tests (a missing file or route fails the test, not the suite).
 * Mockup difference: the mockups' list route is /admin/automation/rules; the brief's /admin/automation is asserted.
 * Earlier menu files are left unchanged (QA rule: never modify an existing passing test).
 */

/** Every menu route before R7b, per group, in order (snapshot of shell/menu.ts at the start of R7b). */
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
    '/admin/work-order-priorities', '/clocks/templates'],
};
const BEFORE_TOTAL = Object.values(BEFORE).reduce((n, l) => n + l.length, 0);
const CHILDREN = ['', 'rules/new', 'rules/:id', 'rules/:id/test', 'runs'];

/** Every route declared at 'admin/automation' anywhere in app.routes. */
function parents(list: Routes = routes, out: Route[] = []): Route[] {
  for (const r of list) {
    if (r.path === 'admin/automation') out.push(r);
    if (r.children) parents(r.children, out);
  }
  return out;
}

/** Every route path of the whole app tree (eager), to prove no automation route is declared eagerly elsewhere. */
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
  if (!p) throw new Error("no lazy route 'admin/automation' (loadChildren) in app.routes");
  const loaded = (await (p.loadChildren as () => Promise<unknown>)()) as Routes | { default?: Routes; routes?: Routes };
  const list = Array.isArray(loaded) ? loaded : (loaded.default ?? loaded.routes);
  if (!Array.isArray(list)) throw new Error('admin/automation loadChildren did not answer a route table');
  return list;
}

describe('app.routes, Run 4 R7b automation (K142)', () => {
  it('R7B_ROUTES_GivenAppRoutes_WhenResolved_ThenAdminAutomationIsOneLazyParentWithNoEagerComponent', () => {
    const p = parents();
    expect(p.length, "exactly one 'admin/automation' route").toBe(1);
    expect(!!p[0].loadChildren, 'it loads its children lazily').toBe(true);
    expect(p[0].component, 'no eager component').toBeUndefined();
    expect(p[0].loadComponent, 'a parent of children, not a single lazy page').toBeUndefined();
    const eager = allPaths().filter((x) => x.startsWith('admin/automation/'));
    expect(eager, 'no automation child declared eagerly in app.routes').toEqual([]);
  });

  it('R7B_ROUTES_GivenTheLazyTable_WhenLoaded_ThenTheFiveScreensExistOnceAndAreGuarded', async () => {
    const parent = parents()[0];
    const parentGuarded = (parent?.canActivate ?? []).length > 0 || (parent?.canMatch ?? []).length > 0;
    const list = await lazyChildren();
    for (const c of CHILDREN) {
      const all = list.filter((r) => (r.path ?? '') === c);
      expect(all.length, `exactly one route '${c}' under /admin/automation`).toBe(1);
      const r = all[0];
      expect(!!r.loadComponent || !!r.component || !!r.redirectTo || !!r.children, `'${c}' renders a page`).toBe(true);
      expect(parentGuarded || (r.canActivate ?? []).length > 0 || (r.canMatch ?? []).length > 0, `'${c}' is guarded`).toBe(true);
    }
    expect(list.findIndex((r) => r.path === 'rules/new'), "'rules/new' is matched before 'rules/:id'").toBeLessThan(list.findIndex((r) => r.path === 'rules/:id'));
  });
});

describe('MENU, Run 4 R7b Automation (K142)', () => {
  const all = () => MENU.flatMap((g) => g.items.map((i) => ({ ...i, group: g.id as string })));
  const admin = () => MENU.find((g) => (g.id as string) === 'admin')!;

  it('R7B_MENU_GivenTheAdministrationGroup_WhenRead_ThenAutomationIsThereOnceWithAutomationView', () => {
    const items = admin().items.filter((i) => i.route === '/admin/automation');
    expect(items.length, 'exactly one Administration item for /admin/automation').toBe(1);
    expect(items[0].label).toBe('Automation');
    expect(items[0].permission).toBe('automation.view');
    expect(all().filter((i) => i.label === 'Automation').length, 'the label "Automation" once in the menu').toBe(1);
    expect(all().filter((i) => i.route.startsWith('/admin/automation')).length, 'no second automation item (runs, rules)').toBe(1);
  });

  it('R7B_MENU_GivenTheMenu_WhenRead_ThenNothingElseIsAddedAndEveryEarlierItemIsKeptInItsGroup', () => {
    for (const [group, list] of Object.entries(BEFORE)) {
      const g = MENU.find((x) => (x.id as string) === group);
      expect(g, `group ${group}`).toBeTruthy();
      for (const r of list) expect(g!.items.some((i) => i.route === r), `${group} keeps ${r}`).toBe(true);
      // R8 disclosed edit: Work orders gains exactly one item (Projects) in R8
      // Run 9 R1 (disclosed amendment, register K571): new menu items (+1 Review tasks)
      if (group === 'work_orders') expect(g!.items.length, 'work_orders + Projects (R8) + Review tasks (Run 9 R1) + Safety (Run 12 R1b)').toBe(list.length + 1 + 1 + 1 + 1); // Run 12 R2d (disclosed amendment, F701): + Permits (Work orders, the one F536 permit menu literal) // Run 12 R1b (disclosed amendment, F561): + Safety (Work orders)
      else if (group === 'assets') expect(g!.items.length, 'assets + Fleet (Run 13 R1) + Refrigerant (Run 14 R1) + Healthcare (Run 13b R1) + Food (Run 15 R5)').toBe(list.length + 4); // Run 15 R5 (disclosed amendment, F1679): + Food (Assets, the one Food menu literal of the lazy parent food, shown where the pack is on) // Run 13b R1 (disclosed amendment, F1530): + Healthcare (Assets) // Run 14 R1 (disclosed amendment, F1313): + Refrigerant (Assets) // Run 13 R1 (disclosed amendment, F1241): + Fleet (Assets, the one Fleet menu literal of the lazy parent fleet)
      else if (group !== 'admin') expect(g!.items.length, `${group} unchanged`).toBe(list.length);
    }
    // Run 8 K8-50 disclosed edit (R4b QA): + the four device items (Devices, Mobile settings, Held entries, Sync conflicts; K8-62) in the Admin group
    // Run 9 R1 (disclosed amendment, register K571): new menu items (+3 Clock version changes, Calculations, Review templates)
    // Run 9 R2 (disclosed amendment, register K602): new menu items (+2 Pack records, Retention acknowledgments in Administration)
    // Run 9 R3 (disclosed amendment, register K616): new menu items (+4 Signature slots, Step-up settings, Sign-only accounts, Certifications in Administration)
    // Run 9 R4 (disclosed amendment, register K640): new menu items (+4 Qualified on, Qualification requirements, Visibility rules, External accounts in Administration)
    expect(admin().items.length, 'Administration grows by exactly one (+4 device items in Run 8; +3 in Run 9 R1, +2 in Run 9 R2, +4 in Run 9 R3, +4 in Run 9 R4)').toBe(BEFORE['admin'].length + 1 + 4 + 3 + 2 + 4 + 4); // Run 9 R4 +4 (K640)
    // R8 disclosed edit (Run 4 file): + the one R8 Work orders item (Projects)
    // Run 5 R1 disclosed edit (K197): the Parts group (3 items) is added deliberately
    // Run 9 R1 (disclosed amendment, register K571): new menu items (+4)
    // Run 9 R2 (disclosed amendment, register K602): new menu items (+2 Pack records, Retention acknowledgments in Administration)
    // Run 9 R3 (disclosed amendment, register K616): new menu items (+4 Signature slots, Step-up settings, Sign-only accounts, Certifications in Administration)
    // Run 9 R4 (disclosed amendment, register K640): new menu items (+4 Qualified on, Qualification requirements, Visibility rules, External accounts in Administration)
    expect(all().length, 'the whole menu grows by exactly one (+1 Projects in R8)').toBe(BEFORE_TOTAL + 1 + 1 + 3 + 1 + 5 + 2 + 2 + 2 + 5 + 3 + 4 + 2 + 4 + 4 + 4 + 1 + 1 + 1 + 1 + 1 + 1 + 1); // Run 16 R2 (disclosed amendment, F1841): + Vendor invoices (Parts, the INV-25d cross-order invoice list) // Run 15 R5 (disclosed amendment, F1679): + Food (Assets, the one Food menu literal of the lazy parent food, shown where the pack is on) // Run 13b R1 (disclosed amendment, F1530): + Healthcare (Assets) // Run 14 R1 (disclosed amendment, F1313): + Refrigerant (Assets) // Run 13 R1 (disclosed amendment, F1241): + Fleet (Assets, the one Fleet menu literal of the lazy parent fleet) // Run 12 R2d (disclosed amendment, F701): + Permits (Work orders, the one F536 permit menu literal) // Run 12 R1b (disclosed amendment, F561): + Safety (Work orders) // Run 9 R4 +4 (K640) // Run 8 K8-50/K8-62 disclosed edit (R4b QA): + Devices, Mobile settings, Held entries, Sync conflicts // Run 6 K331: + Schedules, Audit packets, API and webhooks (R4b) // Run 6 K321: + Dashboards, Report catalog, Report builder, Saved reports, Imports and exports // Run 5 R4 disclosed edit (K246): + Counts, Calibration // Run 5 R3 disclosed edit (K225): + Reorder, Vendors, Requisitions, Purchase orders, Receiving // Run 5 R2 disclosed edit (K215): + Parts to review // Run 6 K293: reports group (+ KPI library, Targets) // Run 6 K310: + Data quality, Compliance (R2b)
    // Run 5 R1 disclosed edit (K197): the Parts group (3 items) is added deliberately
    expect(MENU.map((g) => g.id), 'no new group').toEqual(['requests', 'work_orders', 'assets', 'scheduling', 'parts', 'reports', 'admin']); // Run 6 K293: reports group
  });

  it('R7B_MENU_GivenTheNewItem_WhenRead_ThenItResolvesToTheLazyListRoute', async () => {
    const list = await lazyChildren();
    expect(list.some((r) => (r.path ?? '') === ''), '/admin/automation resolves to the lazy list').toBe(true);
  });
});
