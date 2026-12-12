import { MENU } from './menu';

/**
 * Run 9 R2 (Functional Spec Pack enablement R2 section 6: a menu item and a needs() key per new route): the two new menu items of the round,
 * each with its route and permission key, in the Administration group after Exports, exactly once. "Pack records" (/records/pack,
 * pack_records.view) opens the pack record types, each opening its list; "Retention acknowledgments" (/admin/records/acknowledgments,
 * records.view) is the floor acknowledgments report. The pack record list and detail, the Attributes tab, the Pending anchors tab and the
 * signature level panel are reached from existing screens and have no item of their own.
 */
const group = (id: string) => MENU.find((g) => (g.id as string) === id)!;
const all = () => MENU.flatMap((g) => g.items);

const NEW_ITEMS: [string, string, string, string][] = [
  ['admin', 'Pack records', '/records/pack', 'pack_records.view'],
  ['admin', 'Retention acknowledgments', '/admin/records/acknowledgments', 'records.view'],
];

describe('MENU, Run 9 R2 new items', () => {
  it('R9R2_MENU_GivenTheMenu_WhenRead_ThenEachNewItemIsInItsGroupWithItsRouteAndPermission', () => {
    for (const [g, label, route, permission] of NEW_ITEMS) {
      const hit = group(g).items.filter((i) => i.label === label);
      expect(hit.length, `${label} once in ${g}`).toBe(1);
      expect([hit[0].label, hit[0].route, hit[0].permission]).toEqual([label, route, permission]);
    }
  });

  it('R9R2_MENU_GivenTheMenu_WhenRead_ThenEachNewRouteAppearsOnceInTheWholeMenu', () => {
    for (const [, label, route] of NEW_ITEMS) {
      expect(all().filter((i) => i.route === route).length, `${route} once`).toBe(1);
      expect(all().filter((i) => i.label === label).length, `"${label}" once`).toBe(1);
    }
  });

  it('R9R2_MENU_GivenAdministration_WhenRead_ThenTheNewItemsFollowExportsInOrder', () => {
    const routes = group('admin').items.map((i) => i.route);
    const at = routes.indexOf('/records/exports');
    expect(routes.slice(at + 1, at + 3)).toEqual(['/records/pack', '/admin/records/acknowledgments']);
  });
});
