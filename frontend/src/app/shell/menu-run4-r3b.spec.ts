import { Route } from '@angular/router';
import { MENU } from './menu';
import { schedulingRoutes } from '../features/scheduling/scheduling.routes';

/**
 * Run 4 R3b (QA, red first; brief qa_r3b "Menu"): the Scheduling group gains "Look-ahead" (/scheduling/pm/lookahead) and "Compliance"
 * (/scheduling/pm/compliance), both scheduling.view (Functional Spec PM 10.1 "PM schedules, Look-ahead, Compliance"); the two routes are
 * lazy (loadComponent) and declared before 'pm/:id' so neither reads as a PM with the id "lookahead" or "compliance".
 * Mockup-vs-contract: the mockups name /scheduling/lookahead and /scheduling/compliance; the Functional Spec (PM 10) and the brief use
 * /scheduling/pm/lookahead and /scheduling/pm/compliance: the spec routes are asserted.
 * The R2b menu file (menu-run4-r2b.spec.ts) is left unchanged (QA rule: never modify an existing passing test).
 */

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

describe('MENU, Run 4 R3b Look-ahead and Compliance (Scheduling group)', () => {
  const group = () => MENU.find((g) => (g.id as string) === 'scheduling')!;

  it('R3B_MENU_GivenTheSchedulingGroup_WhenRead_ThenLookAheadAtSchedulingPmLookaheadNeedsSchedulingView', () => {
    const item = group().items.find((i) => i.route === '/scheduling/pm/lookahead');
    expect(item?.label).toBe('Look-ahead');
    expect(item?.permission).toBe('scheduling.view');
  });

  it('R3B_MENU_GivenTheSchedulingGroup_WhenRead_ThenComplianceAtSchedulingPmComplianceNeedsSchedulingView', () => {
    const item = group().items.find((i) => i.route === '/scheduling/pm/compliance');
    expect(item?.label).toBe('Compliance');
    expect(item?.permission).toBe('scheduling.view');
  });

  it('R3B_MENU_GivenTheNewItems_WhenRead_ThenEachOnceNeverTheWordCompliantAndTheEarlierItemsKept', () => {
    const all = MENU.flatMap((g) => g.items);
    for (const r of ['/scheduling/pm/lookahead', '/scheduling/pm/compliance']) expect(all.filter((i) => i.route === r).length, r).toBe(1);
    for (const i of group().items) expect(i.label, 'spec 2 rule 9: screens never say "compliant"').not.toMatch(/\bcompliant\b/i);
    for (const r of ['/scheduling/pm', '/scheduling/pm/changes', '/planning/calendar-exclusions', '/scheduling/time-zone']) {
      expect(group().items.some((i) => i.route === r), r).toBe(true);
    }
  });
});

describe('scheduling.routes, Run 4 R3b look-ahead and compliance routes are lazy and come before pm/:id', () => {
  const flat = flatten(schedulingRoutes);
  const detail = () => flat.find((f) => segs(f.path).length === 2 && segs(f.path)[0] === 'pm' && segs(f.path)[1].startsWith(':'));

  for (const target of ['pm/lookahead', 'pm/compliance']) {
    it(`R3B_ROUTES_Given_${target.replace(/\W/g, '_')}_WhenResolved_ThenItExistsIsLazyAndIsDeclaredBeforePmId`, () => {
      const r = flat.find((f) => f.path === target);
      expect(r, `a route for /scheduling/${target}`).toBeTruthy();
      expect(r!.lazy, `/scheduling/${target} is lazy`).toBe(true);
      expect(detail(), 'pm/:id').toBeTruthy();
      expect(r!.order, `${target} before pm/:id`).toBeLessThan(detail()!.order);
    });
  }

  it('R3B_ROUTES_GivenTheR2bRoutes_WhenResolved_ThenTheyAreKept', () => {
    for (const p of ['pm', 'pm/new', 'pm/changes']) expect(flat.some((f) => f.path === p), p).toBe(true);
  });
});
