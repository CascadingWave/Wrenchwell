import { Route, Routes } from '@angular/router';
import { routes as appRoutes } from '../../app.routes';
import { MENU } from '../../shell/menu';
import { partRoutes } from '../parts/parts.routes';
import {
  PURCHASING_FORMS, approveState, hasMoney, heldTotal, money, poAction, price, reasonText, receivePreview, referenceOk, stepOf,
} from './pur-models';
import { pur } from './pur-strings';

/**
 * Run 5 R3b purchasing, the pure logic of the screens (r3_design.md section 5): the receive preview at tolerance 0 (10 ordered, 12 counted:
 * 10 accepted and 2 held; a price other than the order price holds the whole line; 6 of 10 leaves a backorder of 4), the Approve control from
 * the server's decision (disabled with "You raised this requisition"), the PO actions from allowedActions and blockedReasons, money that is
 * absent renders as nothing (never 0), the send reference is never an email address, the copy rule ("Recorded as sent"; never "sent to the
 * vendor"), the form keys, the menu entries and the lazy routes.
 */

function find(list: Routes, path: string): Route | undefined {
  for (const r of list) {
    if (r.path === path) return r;
    const inner = r.children ? find(r.children, path) : undefined;
    if (inner) return inner;
  }
  return undefined;
}

const deepStrings = (o: unknown): string[] =>
  typeof o === 'string' ? [o] : Array.isArray(o) ? o.flatMap(deepStrings) : o && typeof o === 'object' ? Object.values(o).flatMap(deepStrings) : [];

describe('Run 5 R3b purchasing logic', () => {
  it('R5R3_RCV_GivenTenOrderedTwelveCounted_WhenPreviewed_ThenTenAcceptedTwoHeld', () => {
    const p = receivePreview([{ poLineId: 'l1', open: 10, count: 12, orderedPrice: 2, slipPrice: 2 }]);
    expect(p).toEqual([{ poLineId: 'l1', accepted: 10, held: 2, backorderAfter: 0, priceHeld: false }]);
    expect(heldTotal(p)).toBe(2);
  });

  it('R5R3_RCV_GivenAPartialCount_WhenPreviewed_ThenTheBalanceIsBackorderAndNothingHeld', () => {
    const p = receivePreview([{ poLineId: 'l1', open: 10, count: 6 }, { poLineId: 'l2', open: 4, count: null }]);
    expect(p.map((x) => [x.accepted, x.held, x.backorderAfter])).toEqual([[6, 0, 4], [0, 0, 4]]);
    expect(heldTotal(p)).toBe(0);
  });

  it('R5R3_RCV_GivenAnotherPriceOnTheSlip_WhenPreviewed_ThenTheWholeLineIsHeld', () => {
    const [x] = receivePreview([{ poLineId: 'l1', open: 10, count: 5, orderedPrice: 18.5, slipPrice: 19.4 }]);
    expect([x.accepted, x.held, x.priceHeld]).toEqual([0, 5, true]);
    const [y] = receivePreview([{ poLineId: 'l1', open: 10, count: 5, orderedPrice: 18.5, slipPrice: null }]);
    expect([y.accepted, y.held, y.priceHeld]).toEqual([5, 0, false]);
  });

  it('R5R3_REQ_GivenTheServerDecision_WhenTheApproveControlIsComputed_ThenOnlyCanDecideEnablesIt', () => {
    expect(approveState({ canDecide: false, reasonCode: 'requester_cannot_approve' })).toEqual({ enabled: false, why: 'You raised this requisition' });
    expect(approveState({ canDecide: true, reasonCode: null })).toEqual({ enabled: true, why: null });
    expect(approveState({ canDecide: false, reasonCode: 'something_new' }).why).toBe('something_new');
    expect(approveState(null).enabled).toBe(false);
    expect(reasonText(null)).toBeNull();
  });

  it('R5R3_PO_GivenAllowedAndBlockedActions_WhenAsked_ThenAllowedEnabledBlockedDisabledWithTheReasonOthersHidden', () => {
    const v = { allowedActions: ['send', 'csv'], blockedReasons: { receive: 'Record the send first' } };
    expect(poAction(v, 'send')).toEqual({ show: true, enabled: true, why: null });
    expect(poAction(v, 'receive')).toEqual({ show: true, enabled: false, why: 'Record the send first' });
    expect(poAction(v, 'close')).toEqual({ show: false, enabled: false, why: null });
  });

  it('R5R3_COST_GivenAbsentMoney_WhenRendered_ThenNothingNeverZero', () => {
    expect(money(undefined)).toBe('');
    expect(money(null)).toBe('');
    expect(price(undefined)).toBe('');
    expect(money(0)).toBe('0.00');
    expect(money(1257.5)).toBe('1,257.50');
    expect(price(18.5)).toBe('18.5000');
    expect(hasMoney(undefined)).toBe(false);
  });

  it('R5R3_SEND_GivenTheCopyRule_WhenTheStringsAreRead_ThenRecordedAsSentAndNeverSentToTheVendor', () => {
    expect(pur.order.sendIntro).toBe('This records that you sent it. Wrenchwell does not send anything to the vendor.');
    expect(pur.poStates['sent']).toBe('Recorded as sent');
    expect(pur.order.recordSend).toBe('Record send');
    expect(pur.order.methods['printed']).toBe('Printed');
    expect(deepStrings(pur).filter((s) => /sent to the vendor/i.test(s))).toEqual([]);
    expect(referenceOk('Handed to the counter')).toBe(true);
    expect(referenceOk('buyer@vendor.example')).toBe(false);
  });

  it('R5R3_WIZ_GivenTheStepRoute_WhenRead_ThenOneToFiveElseOneAndTheStepNames', () => {
    expect([stepOf('3'), stepOf('9'), stepOf('x'), stepOf(null)]).toEqual([3, 1, 1, 1]);
    expect(pur.wizard.steps).toEqual(['Find the order', 'Count what arrived', 'Check differences', 'Put away', 'Review and receive']);
    expect(pur.wizard.overHeld).toMatch(/^Over-receipt/);
  });

  it('R5R3_FORMS_GivenThePurchasingForms_WhenRead_ThenTheStableKeysAreThereAndUnique', () => {
    const v = Object.values(PURCHASING_FORMS);
    for (const k of ['ven-form', 'req-form', 'req-approve-form', 'po-form', 'po-send-form', 'po-cancel-form', 'rcv-wizard', 'rcv-hold-form', 'rcv-return-form']) expect(v, k).toContain(k);
    expect(new Set(v).size).toBe(v.length);
  });

  it('R5R3_MENU_GivenTheMenu_WhenRead_ThenThePartsGroupHasThePurchasingItemsAndReorder', () => {
    const g = MENU.find((x) => (x.id as string) === 'parts')!;
    const items = g.items.map((i) => [i.label, i.route, i.permission]);
    for (const row of [
      ['Vendors', '/purchasing/vendors', 'purchasing.view'], ['Requisitions', '/purchasing/requisitions', 'purchasing.view'],
      ['Purchase orders', '/purchasing/orders', 'purchasing.view'], ['Receiving', '/purchasing/receiving', 'purchasing.view'],
      ['Reorder', '/parts/stock/reorder', 'inventory.view'],
    ]) expect(items, row[0]).toContainEqual(row);
    const labels = g.items.map((i) => i.label);
    expect(labels.indexOf('Reorder')).toBe(labels.indexOf('Stock') + 1);
  });

  it('R5R3_ROUTES_GivenTheAppRoutes_WhenRead_ThenPurchasingIsOneLazyParentAndReorderSitsUnderParts', async () => {
    const parent = find(appRoutes, 'purchasing');
    expect(parent?.loadChildren, 'lazy purchasing parent').toBeTruthy();
    const children = (await (parent!.loadChildren as () => Promise<Routes>)()) as Routes;
    const paths = children.map((r) => r.path);
    for (const p of ['vendors', 'vendors/new', 'vendors/:id', 'requisitions', 'requisitions/new', 'requisitions/:id', 'requisitions/:id/approve', 'orders', 'orders/:id',
      'orders/:id/print', 'receiving', 'receiving/new/step/:n']) expect(paths, p).toContain(p);
    expect(paths.indexOf('requisitions/:id/approve')).toBeLessThan(paths.indexOf('requisitions/:id'));
    expect(partRoutes.map((r) => r.path)).toContain('stock/reorder');
  });
});
