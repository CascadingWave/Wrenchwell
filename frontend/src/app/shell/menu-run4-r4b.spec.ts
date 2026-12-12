import { Route } from '@angular/router';
import { MENU } from './menu';
import { schedulingRoutes } from '../features/scheduling/scheduling.routes';

/**
 * Run 4 R4b (QA, red first; brief qa_r4b file 3): the PM import wizard route /scheduling/pm/import is lazy (loadComponent) and declared before
 * 'pm/:id' so it never reads as a PM with the id "import"; it is guarded (canActivate, scheduling.create per spec 10 scr-pm-import).
 * Menu: Functional Spec PM 10.1 lists the Scheduling group as PM schedules, Look-ahead, Compliance; the import is reached from the PM list
 * ("Import", scr-pm-list). The menu is therefore not required to change; IF an Import item is added it must sit in the Scheduling group,
 * once, at /scheduling/pm/import, with scheduling.create (the brief's "Import under Scheduling, scheduling.create").
 * The R2b and R3b menu files are left unchanged (QA rule: never modify an existing passing test).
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

const segs = (p: string) => p.split('/').filter(Boolean);

describe('scheduling.routes, Run 4 R4b PM import route', () => {
  const flat = flatten(schedulingRoutes);
  const detail = () => flat.find((f) => segs(f.path).length === 2 && segs(f.path)[0] === 'pm' && segs(f.path)[1].startsWith(':'));

  it('R4B_ROUTES_GivenPmImport_WhenResolved_ThenItExistsIsLazyGuardedAndIsDeclaredBeforePmId', () => {
    const r = flat.find((f) => f.path === 'pm/import');
    expect(r, 'a route for /scheduling/pm/import').toBeTruthy();
    expect(r!.lazy, '/scheduling/pm/import is lazy').toBe(true);
    expect(r!.guarded, '/scheduling/pm/import has a canActivate guard').toBe(true);
    expect(detail(), 'pm/:id').toBeTruthy();
    expect(r!.order, 'pm/import before pm/:id').toBeLessThan(detail()!.order);
  });

  it('R4B_ROUTES_GivenTheEarlierRoutes_WhenResolved_ThenTheyAreKept', () => {
    for (const p of ['pm', 'pm/new', 'pm/changes', 'pm/lookahead', 'pm/compliance', 'pm/:id/edit', 'pm/:id']) expect(flat.some((f) => f.path === p), p).toBe(true);
  });
});

describe('MENU, Run 4 R4b (Import, only if the menu changes)', () => {
  const all = () => MENU.flatMap((g) => g.items.map((i) => ({ ...i, group: g.id as string })));

  it('R4B_MENU_GivenAnImportItem_WhenPresent_ThenItIsInSchedulingOnceAtTheImportRouteWithSchedulingCreate', () => {
    const items = all().filter((i) => i.route === '/scheduling/pm/import');
    expect(items.length, 'at most one import item').toBeLessThanOrEqual(1);
    for (const i of items) {
      expect(i.group).toBe('scheduling');
      expect(i.permission).toBe('scheduling.create');
    }
  });

  it('R4B_MENU_GivenTheSchedulingGroup_WhenRead_ThenTheEarlierItemsAreKept', () => {
    const group = MENU.find((g) => (g.id as string) === 'scheduling')!;
    for (const r of ['/scheduling/pm', '/scheduling/pm/changes', '/scheduling/pm/lookahead', '/scheduling/pm/compliance']) {
      expect(group.items.some((i) => i.route === r), r).toBe(true);
    }
  });
});
