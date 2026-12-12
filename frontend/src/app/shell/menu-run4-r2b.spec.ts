import { Route } from '@angular/router';
import { MENU } from './menu';
import { schedulingRoutes } from '../features/scheduling/scheduling.routes';

/**
 * Run 4 R2b (QA, red first; brief qa_r2b "Menu"): the Scheduling group gains "PM schedules" (/scheduling/pm, scheduling.view) and
 * "PM changes" (/scheduling/pm/changes, scheduling.view); every PM route is lazy (loadComponent) inside the lazy scheduling route table
 * (app.routes 'scheduling' -> loadChildren), with the routes of Functional Spec PM 10: /scheduling/pm, /scheduling/pm/new,
 * /scheduling/pm/:id/edit, /scheduling/pm/:id, /scheduling/pm/changes, /scheduling/pm/changes/:id.
 * File name: shell/menu-r2b.spec.ts already holds the Run 3 R2b menu tests (requests); that passing file is left unchanged and this round's
 * menu tests live here (QA Engineer rule: never modify an existing passing test).
 * QA assumption: "PM changes" must be matched before ":id" ('pm/changes' resolves to the change review, not to a PM detail with id
 * "changes"), so it is declared before 'pm/:id' in the same table.
 */

const PM_ROUTES = ['pm', 'pm/new', 'pm/:id/edit', 'pm/:id', 'pm/changes', 'pm/changes/:id'];

type Flat = { path: string; lazy: boolean; order: number };

function flatten(list: Route[], prefix = '', lazyParent = false, out: Flat[] = []): Flat[] {
  for (const r of list) {
    const full = [prefix, r.path ?? ''].filter(Boolean).join('/');
    const lazy = lazyParent || !!r.loadComponent || !!r.loadChildren;
    out.push({ path: full, lazy, order: out.length });
    if (r.children) flatten(r.children, full, lazy, out);
  }
  return out;
}

const segs = (p: string) => p.split('/').filter(Boolean);
const same = (a: string, b: string) => a === b || (a.startsWith(':') && b.startsWith(':'));
const matches = (route: string, target: string) => segs(route).length === segs(target).length && segs(route).every((s, i) => same(s, segs(target)[i]));

describe('MENU, Run 4 R2b PM schedules and PM changes (Scheduling group)', () => {
  const group = () => MENU.find((g) => (g.id as string) === 'scheduling')!;

  it('R2B_MENU_GivenTheSchedulingGroup_WhenRead_ThenPmSchedulesAtSchedulingPmNeedsSchedulingView', () => {
    const item = group().items.find((i) => i.route === '/scheduling/pm');
    expect(item?.label).toBe('PM schedules');
    expect(item?.permission).toBe('scheduling.view');
  });

  it('R2B_MENU_GivenTheSchedulingGroup_WhenRead_ThenPmChangesAtSchedulingPmChangesNeedsSchedulingView', () => {
    const item = group().items.find((i) => i.route === '/scheduling/pm/changes');
    expect(item?.label).toBe('PM changes');
    expect(item?.permission).toBe('scheduling.view');
  });

  it('R2B_MENU_GivenTheNewItems_WhenRead_ThenEachOnceNoForbiddenWordAndTheR1cItemsKept', () => {
    const all = MENU.flatMap((g) => g.items);
    for (const r of ['/scheduling/pm', '/scheduling/pm/changes']) expect(all.filter((i) => i.route === r).length, r).toBe(1);
    for (const i of group().items.filter((x) => x.route.startsWith('/scheduling/pm'))) expect(i.label).not.toMatch(/\b(Cancel|Hold|Delete|Save)\b/);
    for (const r of ['/planning/calendar-exclusions', '/scheduling/time-zone']) expect(group().items.some((i) => i.route === r), r).toBe(true);
  });
});

describe('scheduling.routes, Run 4 R2b PM routes are lazy and ordered', () => {
  const flat = flatten(schedulingRoutes);

  for (const target of PM_ROUTES) {
    it(`R2B_ROUTES_Given${target.replace(/[^a-z]/gi, '_')}_WhenResolved_ThenItExistsAndIsLazy`, () => {
      const exact = flat.filter((f) => matches(f.path, target) && segs(f.path).every((s, i) => s.startsWith(':') === segs(target)[i].startsWith(':')));
      expect(exact.length, `a route for /scheduling/${target}`).toBeGreaterThan(0);
      for (const f of exact) expect(f.lazy, `/scheduling/${target} is lazy`).toBe(true);
    });
  }

  it('R2B_ROUTES_GivenPmChanges_WhenDeclared_ThenItComesBeforePmId', () => {
    const changes = flat.find((f) => f.path === 'pm/changes');
    const detail = flat.find((f) => segs(f.path).length === 2 && segs(f.path)[0] === 'pm' && segs(f.path)[1].startsWith(':'));
    expect(changes, 'pm/changes').toBeTruthy();
    expect(detail, 'pm/:id').toBeTruthy();
    expect(changes!.order).toBeLessThan(detail!.order);
  });

  it('R2B_ROUTES_GivenTheR1cRoute_WhenResolved_ThenTimeZoneIsKept', () => {
    expect(flat.some((f) => f.path === 'time-zone')).toBe(true);
  });
});
