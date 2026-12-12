import { MENU } from './menu';

/**
 * Run 3 R4b (QA, red first; R4b contract F66, MOB-26 test notes "unit: menu items per role in menu.spec.ts"): the technician menu
 * entry. Only existing exports are imported, so this file compiles before the round; it is red until the builder adds the entry.
 * - The Work orders group gains "My work" at /work/my (scr-wom-my-work), guarded by a work_orders permission every technician holds
 *   (view or execute), so a Technician sees it; the label is the one allowed eager string of the round.
 * - MenuGroup ids stay unchanged (contract F66) and the Work orders list entry keeps its route and permission.
 * - The execute screen (/work/:id) is opened from a row, never a menu entry; no planning, rule, rate or cost entry is added to the
 *   Work orders group for the technician (MOB-26-AC2: such entries need a permission the Technician does not hold).
 * - No label contains Cancel, Hold, Delete or Save (R1 close).
 */
const workOrders = () => MENU.find((g) => g.id === 'work_orders')!;
const allItems = () => MENU.flatMap((g) => g.items);
// spec 8 / TenantProvisioning: the Technician's work order grants
const TECHNICIAN = new Set(['work_orders.view', 'work_orders.create', 'work_orders.sign', 'work_orders.pick', 'work_orders.execute']);

describe('MENU definition, Run 3 R4b technician surface (contract F66; MOB-26)', () => {
  it('MOB26_GivenWorkOrdersGroup_WhenRead_ThenMyWorkAtWorkMyVisibleToTechnician', () => {
    const item = workOrders().items.find((i) => i.route === '/work/my');
    expect(item).toBeTruthy();
    expect(item!.label).toBe('My work');
    expect(TECHNICIAN.has(item!.permission)).toBe(true);
  });

  it('MOB26_GivenMenu_WhenRead_ThenGroupIdsUnchangedAndWorkOrdersListKept', () => {
    // Run 4 R1c (disclosed edit): the Scheduling group (tile t4) is added deliberately after Assets (UI Standard 9.1 order)
    // Run 5 R1 disclosed edit (K197): the Parts group (3 items) is added deliberately
    expect(MENU.map((g) => g.id)).toEqual(['requests', 'work_orders', 'assets', 'scheduling', 'parts', 'reports', 'admin']); // Run 6 K293: reports group
    expect(workOrders().items.some((i) => i.route === '/work-orders' && i.permission === 'work_orders.view')).toBe(true);
  });

  it('MOB26_AC2_GivenMenu_WhenRead_ThenNoExecuteRouteEntryAndNoCostOrRuleEntryForTechnician', () => {
    expect(allItems().some((i) => /^\/work\/(?!my$)/.test(i.route))).toBe(false);
    const forTechnician = workOrders().items.filter((i) => i.permission === '' || TECHNICIAN.has(i.permission));
    for (const i of forTechnician) expect(i.label).not.toMatch(/\b(cost|costs|rate|rates|rule|rules)\b/i);
  });

  it('MOB26_GivenMenu_WhenRead_ThenNoLabelWithCancelHoldDeleteOrSave', () => {
    for (const item of allItems()) expect(item.label).not.toMatch(/\b(Cancel|Hold|Delete|Save)\b/);
  });
});
