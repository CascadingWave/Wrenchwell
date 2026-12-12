import { MENU } from './menu';

/**
 * Run 9 R3 (Functional Spec Pack enablement R3 section 6: a menu item with the same permission as the route guard): the four new menu items
 * of the round, each with its route and permission key, in the Administration group after Retention acknowledgments, exactly once.
 * "Signature slots" (/admin/signing/slots, pack_records.view, K525), "Step-up settings" (/admin/signing/step-up, pack_records.administer, K523),
 * "Sign-only accounts" (/admin/people/sign-only, users.view) and "Certifications" (/records/certifications, pack_records.view). The verify
 * screen (/audit/signatures/:kind/:id), the sign-only account detail and the certification detail are reached from other screens.
 */
const group = (id: string) => MENU.find((g) => (g.id as string) === id)!;
const all = () => MENU.flatMap((g) => g.items);

const NEW_ITEMS: [string, string, string, string][] = [
  ['admin', 'Signature slots', '/admin/signing/slots', 'pack_records.view'],
  ['admin', 'Step-up settings', '/admin/signing/step-up', 'pack_records.administer'],
  ['admin', 'Sign-only accounts', '/admin/people/sign-only', 'users.view'],
  ['admin', 'Certifications', '/records/certifications', 'pack_records.view'],
];

describe('MENU, Run 9 R3 new items', () => {
  it('R9R3_MENU_GivenTheMenu_WhenRead_ThenEachNewItemIsInItsGroupWithItsRouteAndPermission', () => {
    for (const [g, label, route, permission] of NEW_ITEMS) {
      const hit = group(g).items.filter((i) => i.label === label);
      expect(hit.length, `${label} once in ${g}`).toBe(1);
      expect([hit[0].label, hit[0].route, hit[0].permission]).toEqual([label, route, permission]);
    }
  });

  it('R9R3_MENU_GivenTheMenu_WhenRead_ThenEachNewRouteAppearsOnceInTheWholeMenu', () => {
    for (const [, label, route] of NEW_ITEMS) {
      expect(all().filter((i) => i.route === route).length, `${route} once`).toBe(1);
      expect(all().filter((i) => i.label === label).length, `"${label}" once`).toBe(1);
    }
  });

  it('R9R3_MENU_GivenAdministration_WhenRead_ThenTheNewItemsFollowRetentionAcknowledgmentsInOrder', () => {
    const routes = group('admin').items.map((i) => i.route);
    const at = routes.indexOf('/admin/records/acknowledgments');
    expect(routes.slice(at + 1, at + 5)).toEqual(['/admin/signing/slots', '/admin/signing/step-up', '/admin/people/sign-only', '/records/certifications']);
  });

  it('R9R3_MENU_GivenTheMenu_WhenRead_ThenNoVerifyOrDetailItem', () => {
    expect(all().filter((i) => i.route.startsWith('/audit/signatures')), 'the verify screen has no item').toEqual([]);
    expect(all().filter((i) => /^\/admin\/people\/sign-only\/|^\/records\/certifications\//.test(i.route)), 'no detail item').toEqual([]);
  });
});
