import { Route } from '@angular/router';
import { MENU } from './menu';
import { schedulingRoutes } from '../features/scheduling/scheduling.routes';

/**
 * Run 4 R5b (QA, red first; brief qa_r5b file 3; forks K87; Functional Spec Inspections 10 and 10.1): the menu gains "Inspections" in the
 * Scheduling group at /scheduling/inspections with scheduling.view (once). The inspection and route screens are lazy routes of
 * schedulingRoutes (mounted under /scheduling): inspections, inspections/preuse/:cycleId, inspections/:id, routes/new, routes/:id; the
 * literal segments are declared before the parameter routes so "preuse" never reads as an inspection id and "new" never as a route id.
 * Every route carries a canActivate guard like every other scheduling route. Earlier menu items and routes are kept.
 * The R2b, R3b and R4b menu files are left unchanged (QA rule: never modify an existing passing test).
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

describe('scheduling.routes, Run 4 R5b inspections and routes', () => {
  const flat = flatten(schedulingRoutes);
  const find = (p: string) => flat.find((f) => f.path === p);

  it('R5B_ROUTES_GivenTheInspectionScreens_WhenResolved_ThenEachExistsIsLazyAndGuarded', () => {
    for (const p of ['inspections', 'inspections/preuse/:cycleId', 'inspections/:id', 'routes/new', 'routes/:id']) {
      const r = find(p);
      expect(r, `a route for /scheduling/${p}`).toBeTruthy();
      expect(r!.lazy, `/scheduling/${p} is lazy`).toBe(true);
      expect(r!.guarded, `/scheduling/${p} has a canActivate guard`).toBe(true);
    }
  });

  it('R5B_ROUTES_GivenTheParameterRoutes_WhenResolved_ThenPreuseIsDeclaredBeforeInspectionIdAndNewBeforeRouteId', () => {
    expect(find('inspections/preuse/:cycleId')!.order, 'inspections/preuse/:cycleId before inspections/:id').toBeLessThan(find('inspections/:id')!.order);
    expect(find('routes/new')!.order, 'routes/new before routes/:id').toBeLessThan(find('routes/:id')!.order);
  });

  it('R5B_ROUTES_GivenTheEarlierRoutes_WhenResolved_ThenTheyAreKept', () => {
    for (const p of ['time-zone', 'pm', 'pm/new', 'pm/changes', 'pm/lookahead', 'pm/compliance', 'pm/import', 'pm/:id/edit', 'pm/:id']) expect(!!find(p), p).toBe(true);
    expect(find('pm/import')!.order, 'pm/import still before pm/:id').toBeLessThan(find('pm/:id')!.order);
  });
});

describe('MENU, Run 4 R5b Inspections', () => {
  const all = () => MENU.flatMap((g) => g.items.map((i) => ({ ...i, group: g.id as string })));

  it('R5B_MENU_GivenTheMenu_WhenRead_ThenInspectionsIsInSchedulingOnceWithSchedulingView', () => {
    const items = all().filter((i) => i.route === '/scheduling/inspections');
    expect(items.length, 'exactly one Inspections item').toBe(1);
    expect(items[0].label).toBe('Inspections');
    expect(items[0].group).toBe('scheduling');
    expect(items[0].permission).toBe('scheduling.view');
    expect(all().filter((i) => i.label === 'Inspections').length, 'the label once').toBe(1);
  });

  it('R5B_MENU_GivenTheSchedulingGroup_WhenRead_ThenTheEarlierItemsAreKept', () => {
    const group = MENU.find((g) => (g.id as string) === 'scheduling')!;
    for (const r of ['/scheduling/pm', '/scheduling/pm/changes', '/scheduling/pm/lookahead', '/scheduling/pm/compliance', '/planning/calendar-exclusions',
      '/scheduling/time-zone']) {
      expect(group.items.some((i) => i.route === r), r).toBe(true);
    }
  });
});
