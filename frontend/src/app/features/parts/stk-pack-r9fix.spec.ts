import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { Session } from '../../core/session';
import { LedgerRow } from './parts-models';
import { StkLedger } from './stk-ledger';
import { StkPack } from './stk-pack';

/**
 * Run 9 R3-FIX X5 (QA, red first; Low): the pack transaction types on the parts screens (PEN-18).
 * - stk-ledger: a ledger row of a pack type whose reversalAllowed is false shows no Reverse button (the server refuses the reversal; QA reading:
 *   the ledger row carries reversalAllowed, absent or true = the existing Reverse button for a holder of inventory.adjust).
 * - stk-pack: the transaction type list offers only the types whose base-kind verb the user holds (issue: inventory.issue, receive:
 *   inventory.receive, adjust and scrap: inventory.adjust; the stock routes of InventoryEndpoints).
 * Synthetic data only.
 */

const ORG = { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Robin Storeroom', email: 'robin.storeroom@acme.test' }, organization: ORG, permissions, sites: [],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = () => new Promise((r) => setTimeout(r, 0));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

async function settle(h: { detectChanges(): void }, http: HttpTestingController, table: Record<string, unknown>): Promise<void> {
  for (let i = 0; i < 10; i++) {
    await tick();
    h.detectChanges();
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) r.flush(table[path(r.request)] as object);
  }
}

const ROW = (o: Partial<LedgerRow> & { reversalAllowed?: boolean }): LedgerRow => ({
  id: 't1', recordedAt: '2027-04-10T15:00:00Z', kind: 'receive', partId: 'p1', partNumber: 'SK-20', binId: 'b1', storeroomCode: 'MAIN-ST', binCode: 'A-03-2', siteId: 's1',
  quantityBase: 3, unitCode: 'LB', unitCostUsd: null, reason: 'Recovered from RTU-3', sourceType: 'manual', sourceId: null, workOrderId: null, actorUserId: 'u-me',
  actorName: 'Robin Storeroom', actorKind: 'user', negativeOverride: false, reversesTransactionId: null, reversedById: null, assetId: null, packTypeCode: null, packTypeLabel: null,
  ...o,
}) as LedgerRow;

function configure(): HttpTestingController {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([])] });
  return TestBed.inject(HttpTestingController);
}

describe('Run 9 R3-FIX X5: pack transaction types on the parts screens', () => {
  it('X5_LEDGER_GivenPackRowWithReversalNotAllowed_WhenListed_ThenNoReverseButtonOnThatRowOnly', async () => {
    const http = configure();
    signInAs(['inventory.view', 'inventory.adjust']);
    const rows = [
      ROW({ id: 't-recover', partNumber: 'SK-20', kind: 'receive', packTypeCode: 'test_pack_recover_from_appliance', packTypeLabel: 'Recover from appliance', reversalAllowed: false }),
      ROW({ id: 't-add', partNumber: 'SK-21', kind: 'issue', quantityBase: -2, packTypeCode: 'test_pack_add_to_appliance', packTypeLabel: 'Add to appliance', reversalAllowed: true }),
    ];
    const fixture = TestBed.createComponent(StkLedger);
    fixture.detectChanges();
    await settle(fixture, http, { '/api/v1/inventory/transactions': { items: rows }, '/api/v1/inventory/locations': { items: [] } });
    const el = fixture.nativeElement as HTMLElement;
    const reverse = fixture.componentInstance.s.reverse;
    const rowOf = (part: string) => [...el.querySelectorAll('tbody tr')].find((r) => text(r).includes(part)) as HTMLElement | undefined;
    const reverseButtons = (r: HTMLElement | undefined) => [...(r?.querySelectorAll('button') ?? [])].filter((b) => text(b) === reverse);
    expect(rowOf('SK-21'), 'the ledger lists both rows').toBeTruthy();
    expect(reverseButtons(rowOf('SK-21')).length, 'control: a reversible pack row keeps Reverse').toBe(1);
    expect(rowOf('SK-20'), 'the ledger lists both rows').toBeTruthy();
    expect(reverseButtons(rowOf('SK-20')).length, 'a pack type with reversalAllowed false shows no Reverse').toBe(0);
  });

  it('X5_STKPACK_GivenOnlyTheIssueVerb_WhenTypesLoaded_ThenOnlyIssueTypesAreOffered', async () => {
    const http = configure();
    signInAs(['inventory.view', 'inventory.issue']);
    const types = [
      { id: 'tt1', code: 'test_pack_add_to_appliance', label: 'Add to appliance', packCode: 'test_pack', baseKind: 'issue', targetKind: 'asset', requiresReason: true, reversalAllowed: true },
      { id: 'tt2', code: 'test_pack_recover_from_appliance', label: 'Recover from appliance', packCode: 'test_pack', baseKind: 'receive', targetKind: 'asset', requiresReason: true, reversalAllowed: false },
      { id: 'tt3', code: 'test_pack_charge_correction', label: 'Charge correction', packCode: 'test_pack', baseKind: 'adjust', targetKind: 'bin', requiresReason: true, reversalAllowed: true },
    ];
    const fixture = TestBed.createComponent(StkPack);
    fixture.componentRef.setInput('partId', 'p1');
    fixture.detectChanges();
    await settle(fixture, http, { '/api/v1/inventory/transaction-types': { items: types }, '/api/v1/parts/p1/stock': { items: [] } });
    const select = (fixture.nativeElement as HTMLElement).querySelector('#stk-pk-type') ?? document.querySelector('#stk-pk-type');
    expect(select, 'the transaction type select').toBeTruthy();
    const offered = [...select!.querySelectorAll('option')].filter((o) => (o as HTMLOptionElement).value).map((o) => text(o));
    expect(offered).toEqual(['Add to appliance']);
  });

  it('X5_STKPACK_Control_GivenEveryBaseKindVerb_WhenTypesLoaded_ThenAllTypesAreOffered', async () => {
    const http = configure();
    signInAs(['inventory.view', 'inventory.issue', 'inventory.receive', 'inventory.adjust']);
    const types = [
      { id: 'tt1', code: 'a', label: 'Add to appliance', packCode: 'test_pack', baseKind: 'issue', targetKind: 'asset', requiresReason: true, reversalAllowed: true },
      { id: 'tt2', code: 'r', label: 'Recover from appliance', packCode: 'test_pack', baseKind: 'receive', targetKind: 'asset', requiresReason: true, reversalAllowed: false },
      { id: 'tt3', code: 'c', label: 'Charge correction', packCode: 'test_pack', baseKind: 'adjust', targetKind: 'bin', requiresReason: true, reversalAllowed: true },
    ];
    const fixture = TestBed.createComponent(StkPack);
    fixture.componentRef.setInput('partId', 'p1');
    fixture.detectChanges();
    await settle(fixture, http, { '/api/v1/inventory/transaction-types': { items: types }, '/api/v1/parts/p1/stock': { items: [] } });
    const select = (fixture.nativeElement as HTMLElement).querySelector('#stk-pk-type') ?? document.querySelector('#stk-pk-type');
    const offered = [...select!.querySelectorAll('option')].filter((o) => (o as HTMLOptionElement).value).map((o) => text(o));
    expect(offered).toEqual(['Add to appliance', 'Recover from appliance', 'Charge correction']);
  });
});
