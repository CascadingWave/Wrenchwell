import { Route } from '@angular/router';
import { MENU } from './menu';
import { schedulingRoutes } from '../features/scheduling/scheduling.routes';

/**
 * Run 4 R6a (QA, red first; brief qa_r6ab file 2; forks K107; Functional Spec Planning 9): the Scheduling group gains "Schedule board"
 * (/scheduling/board, scheduling.view), "Availability" (/scheduling/availability, scheduling.availability) and "Frozen week"
 * (/scheduling/freeze, scheduling.view), each once. The planning screens are lazy routes of schedulingRoutes (mounted under /scheduling):
 * board, schedule/:workOrderId, availability, freeze; each carries a canActivate guard like every other scheduling route, and the board
 * (with its @angular/cdk/drag-drop import) is a lazy chunk (the initial bundle is at its budget). Earlier menu items and routes are kept.
 * Mockup difference: the mockups' routes are /planning/board, /planning/schedule/:workOrderId, /planning/availability, /planning/freeze and the
 * shell's active labels "Board" / "Freeze"; the brief's routes and labels (above) are asserted.
 * The R2b-R5b menu files are left unchanged (QA rule: never modify an existing passing test).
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

describe('scheduling.routes, Run 4 R6a planning screens', () => {
  const flat = flatten(schedulingRoutes);
  const find = (p: string) => flat.find((f) => f.path === p);

  it('R6A_ROUTES_GivenThePlanningScreens_WhenResolved_ThenEachExistsOnceIsLazyAndGuarded', () => {
    for (const p of ['board', 'schedule/:workOrderId', 'availability', 'freeze']) {
      const all = flat.filter((f) => f.path === p);
      expect(all.length, `exactly one route for /scheduling/${p}`).toBe(1);
      expect(all[0].lazy, `/scheduling/${p} is lazy`).toBe(true);
      expect(all[0].guarded, `/scheduling/${p} has a canActivate guard`).toBe(true);
    }
  });

  it('R6A_ROUTES_GivenTheBoard_WhenResolved_ThenItIsALoadComponentRouteNotAnEagerComponent', () => {
    const r = schedulingRoutes.find((x) => x.path === 'board');
    expect(r, 'the board route').toBeTruthy();
    expect(!!r!.loadComponent || !!r!.loadChildren, 'the board (and cdk drag-drop) load lazily').toBe(true);
    expect(r!.component, 'no eager component').toBeUndefined();
  });

  it('R6A_ROUTES_GivenTheEarlierRoutes_WhenResolved_ThenTheyAreKeptInTheirOrder', () => {
    for (const p of ['time-zone', 'pm', 'pm/new', 'pm/changes', 'pm/changes/:id', 'pm/lookahead', 'pm/compliance', 'pm/import', 'pm/:id/edit', 'pm/:id',
      'inspections', 'inspections/preuse/:cycleId', 'inspections/:id', 'routes/new', 'routes/:id']) expect(!!find(p), p).toBe(true);
    expect(find('pm/import')!.order, 'pm/import still before pm/:id').toBeLessThan(find('pm/:id')!.order);
    expect(find('pm/lookahead')!.order, 'pm/lookahead still before pm/:id').toBeLessThan(find('pm/:id')!.order);
    expect(find('inspections/preuse/:cycleId')!.order, 'inspections/preuse/:cycleId still before inspections/:id').toBeLessThan(find('inspections/:id')!.order);
    expect(find('routes/new')!.order, 'routes/new still before routes/:id').toBeLessThan(find('routes/:id')!.order);
  });
});

describe('MENU, Run 4 R6a Schedule board, Availability, Frozen week', () => {
  const all = () => MENU.flatMap((g) => g.items.map((i) => ({ ...i, group: g.id as string })));

  it('R6A_MENU_GivenTheMenu_WhenRead_ThenTheThreeEntriesAreInSchedulingOnceWithTheirPermissions', () => {
    const cases: [string, string, string][] = [
      ['Schedule board', '/scheduling/board', 'scheduling.view'],
      ['Availability', '/scheduling/availability', 'scheduling.availability'],
      ['Frozen week', '/scheduling/freeze', 'scheduling.view'],
    ];
    for (const [label, route, permission] of cases) {
      const items = all().filter((i) => i.route === route);
      expect(items.length, `exactly one item for ${route}`).toBe(1);
      expect(items[0].label).toBe(label);
      expect(items[0].group, `${label} is in the Scheduling group`).toBe('scheduling');
      expect(items[0].permission, `${label} permission`).toBe(permission);
      expect(all().filter((i) => i.label === label).length, `the label "${label}" once`).toBe(1);
    }
  });

  it('R6A_MENU_GivenTheSchedulingGroup_WhenRead_ThenTheEarlierItemsAreKept', () => {
    const group = MENU.find((g) => (g.id as string) === 'scheduling')!;
    for (const r of ['/scheduling/pm', '/scheduling/pm/changes', '/scheduling/pm/lookahead', '/scheduling/pm/compliance', '/scheduling/inspections',
      '/planning/calendar-exclusions', '/scheduling/time-zone']) {
      expect(group.items.some((i) => i.route === r), r).toBe(true);
    }
  });

  it('R6A_MENU_GivenTheNewItems_WhenRead_ThenNoneIsOfferedToARouteThatDoesNotExist', () => {
    const paths = flatten(schedulingRoutes).map((f) => `/scheduling/${f.path}`);
    for (const r of ['/scheduling/board', '/scheduling/availability', '/scheduling/freeze']) expect(paths, `${r} resolves`).toContain(r);
  });
});
