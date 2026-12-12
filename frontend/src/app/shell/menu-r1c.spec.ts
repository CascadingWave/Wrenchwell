import { Route } from '@angular/router';
import { MENU } from './menu';
import { routes } from '../app.routes';

/**
 * Run 4 R1c (QA, red first; brief qa_r1c "Menu"): a new group id 'scheduling' (label "Scheduling", tile t4; ui-spec section 13:
 * MenuGroup.id is a closed union, the new id is added deliberately) with "Calendar exceptions" (/planning/calendar-exclusions,
 * scheduling.view) and "Site time zone" (/scheduling/time-zone, scheduling.view); Admin gains "Clock templates" (/clocks/templates,
 * clocks.view; PEN-01-AC13: no clocks area, no menu item). Every new route is lazy (loadComponent, or under a loadChildren parent).
 * The label stays "Scheduling" (A5/registry) although the mockup shell calls the tile Planned work (Developer ruling R1c-5).
 * shell/menu-r4b.spec.ts pins the group ids to ['requests', 'work_orders', 'assets', 'admin']; the Developer discloses and edits it.
 */

const NEW_ROUTES = ['clocks/templates', 'clocks/templates/new', 'clocks/templates/:id', 'sites/:siteId/time-zone', 'scheduling/time-zone', 'planning/calendar-exclusions'];

type Flat = { path: string; lazy: boolean; viaChildren: boolean };

/** Every route with its full path; lazy = loadComponent or loadChildren on it or an ancestor. */
function flatten(list: Route[], prefix = '', lazyParent = false): Flat[] {
  const out: Flat[] = [];
  for (const r of list) {
    const full = [prefix, r.path ?? ''].filter(Boolean).join('/');
    const lazy = lazyParent || !!r.loadComponent || !!r.loadChildren;
    out.push({ path: full, lazy, viaChildren: !!r.loadChildren });
    if (r.children) out.push(...flatten(r.children, full, lazy));
  }
  return out;
}

const segs = (p: string) => p.split('/').filter(Boolean);
const same = (a: string, b: string) => a === b || (a.startsWith(':') && b.startsWith(':'));
const matches = (route: string, target: string) => segs(route).length === segs(target).length && segs(route).every((s, i) => same(s, segs(target)[i]));
const covers = (route: string, target: string) => segs(route).length <= segs(target).length && segs(route).every((s, i) => same(s, segs(target)[i]));

describe('MENU, Run 4 R1c scheduling group and clock templates (ui-spec 13)', () => {
  it('R1C_MENU_GivenTheMenu_WhenRead_ThenASchedulingGroupOnTileT4WithCalendarExceptionsAndSiteTimeZone', () => {
    const g = MENU.find((x) => (x.id as string) === 'scheduling');
    expect(g, "group 'scheduling'").toBeTruthy();
    expect(g!.label).toBe('Scheduling');
    expect(g!.tile).toBe('t4');
    const cal = g!.items.find((i) => i.route === '/planning/calendar-exclusions');
    expect(cal?.label).toBe('Calendar exceptions');
    expect(cal?.permission).toBe('scheduling.view');
    const tz = g!.items.find((i) => i.route === '/scheduling/time-zone');
    expect(tz?.label).toBe('Site time zone');
    expect(tz?.permission).toBe('scheduling.view');
  });

  it('R1C_MENU_PEN01_AC13_GivenAdmin_WhenRead_ThenClockTemplatesNeedsClocksView', () => {
    const admin = MENU.find((x) => x.id === 'admin')!;
    const item = admin.items.find((i) => i.route === '/clocks/templates');
    expect(item?.label).toBe('Clock templates');
    expect(item?.permission).toBe('clocks.view');
    // the clocks entry appears once, nowhere else
    expect(MENU.flatMap((x) => x.items).filter((i) => i.route === '/clocks/templates').length).toBe(1);
  });

  it('R1C_MENU_GivenTheMenu_WhenRead_ThenGroupIdsAreUniqueAndExistingGroupsKept', () => {
    const ids = MENU.map((x) => x.id as string);
    expect(new Set(ids).size).toBe(ids.length);
    for (const id of ['requests', 'work_orders', 'assets', 'admin', 'scheduling']) expect(ids).toContain(id);
  });

  it('R1C_MENU_GivenTheNewItems_WhenRead_ThenNoLabelWithCancelHoldDeleteOrSave', () => {
    const fresh = MENU.flatMap((x) => x.items).filter((i) => ['/planning/calendar-exclusions', '/scheduling/time-zone', '/clocks/templates'].includes(i.route));
    expect(fresh.length).toBe(3);
    for (const i of fresh) expect(i.label).not.toMatch(/\b(Cancel|Hold|Delete|Save)\b/);
  });
});

describe('app.routes, Run 4 R1c routes are lazy', () => {
  const flat = flatten(routes);

  for (const target of NEW_ROUTES) {
    it(`R1C_ROUTES_Given${target.replace(/[^a-z]/gi, '_')}_WhenResolved_ThenItExistsAndIsLazy`, () => {
      const exact = flat.filter((f) => matches(f.path, target));
      const lazyParent = flat.filter((f) => f.viaChildren && f.path && covers(f.path, target));
      expect(exact.length + lazyParent.length, `a route for /${target}`).toBeGreaterThan(0);
      for (const f of exact) expect(f.lazy, `/${target} is lazy`).toBe(true);
    });
  }

  it('R1C_ROUTES_GivenTheNewMenuItems_WhenResolved_ThenEachMenuRouteHasARoute', () => {
    for (const r of ['/planning/calendar-exclusions', '/scheduling/time-zone', '/clocks/templates']) {
      const t = r.slice(1);
      expect(flat.some((f) => matches(f.path, t) || (f.viaChildren && !!f.path && covers(f.path, t))), r).toBe(true);
    }
  });
});
