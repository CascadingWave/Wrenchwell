import { MENU } from './menu';

/**
 * Run 9 R1 (QA; register K571): the four new menu items of the round, each with its route and permission key, in its group, exactly once.
 * Work orders gains "Review tasks" (/reviews, reviews.view); Administration gains "Clock version changes" (/clocks/version-changes,
 * clocks.view), "Calculations" (/admin/calculations, calculations.view) and "Review templates" (/reviews/templates, reviews.administer).
 */
const group = (id: string) => MENU.find((g) => (g.id as string) === id)!;
const all = () => MENU.flatMap((g) => g.items);

const NEW_ITEMS: [string, string, string, string][] = [
  ['work_orders', 'Review tasks', '/reviews', 'reviews.view'],
  ['admin', 'Clock version changes', '/clocks/version-changes', 'clocks.view'],
  ['admin', 'Calculations', '/admin/calculations', 'calculations.view'],
  ['admin', 'Review templates', '/reviews/templates', 'reviews.administer'],
];

describe('MENU, Run 9 R1 new items', () => {
  it('R9R1_MENU_GivenTheMenu_WhenRead_ThenEachNewItemIsInItsGroupWithItsRouteAndPermission', () => {
    for (const [g, label, route, permission] of NEW_ITEMS) {
      const hit = group(g).items.filter((i) => i.label === label);
      expect(hit.length, `${label} once in ${g}`).toBe(1);
      expect([hit[0].label, hit[0].route, hit[0].permission]).toEqual([label, route, permission]);
    }
  });

  it('R9R1_MENU_GivenTheMenu_WhenRead_ThenEachNewRouteAppearsOnceInTheWholeMenu', () => {
    for (const [, label, route] of NEW_ITEMS) {
      expect(all().filter((i) => i.route === route).length, `${route} once`).toBe(1);
      expect(all().filter((i) => i.label === label).length, `"${label}" once`).toBe(1);
    }
  });

  it('R9R1_MENU_GivenAdministration_WhenRead_ThenTheNewItemsFollowAutomationInOrder', () => {
    // Run 9 R6-FIX (disclosed amendment, register K755): after the rebase Run 8's four device items sit right after Automation, so Run 9's three
    // items follow them and close the group (was: the three items right after Automation)
    const routes = group('admin').items.map((i) => i.route);
    const at = routes.indexOf('/admin/automation');
    expect(at, 'Automation is in Administration').toBeGreaterThanOrEqual(0);
    expect(routes.slice(at + 1, at + 5)).toEqual(['/admin/devices', '/admin/devices/settings', '/admin/devices/quarantine', '/admin/devices/conflicts']);
    expect(routes.slice(-3)).toEqual(['/clocks/version-changes', '/admin/calculations', '/reviews/templates']);
  });
});
