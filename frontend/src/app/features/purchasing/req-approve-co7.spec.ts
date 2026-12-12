import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { ReqApprove } from './req-approve';
import { pur } from './pur-strings';

/**
 * Run 6 R4b (QA, red first) CO-R6-7 item 7 on scr-req-approve (/purchasing/requisitions/:id/approve): POST .../approve needs rowVersion AND
 * amountUsd (422 when missing; 409 stale_amount when the amount changed; idempotent replay). The server exposes why Approve cannot be sent:
 * RequisitionView.approveBlockedReason = "amount_unavailable" (the caller may decide but is not shown the amount Approve must send; K325).
 * Binding UI decision: the page DISABLES Approve with the server's approveBlockedReason as the reason text (never computes it) and never sends a
 * null amount. The existing behaviour (canDecide false -> disabled with the decision reason) is unchanged (purchasing-r3.spec.ts).
 * QA assumption (flagged): pur.decisionReasons gains an "amount_unavailable" text mentioning the amount.
 */

const URL_RQ = '/api/v1/purchasing/requisitions/rq-1';
const tick = (ms = 0) => new Promise((r) => setTimeout(r, ms));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

function view(o: Record<string, unknown> = {}) {
  return {
    id: 'rq-1', number: 'REQ-000921', kind: 'stock', source: 'manual', state: 'submitted', siteId: 's1', siteName: 'Northgate Plant', requesterUserId: 'u-req',
    requesterName: 'Rey Requester', vendorId: 'v1', vendorName: 'Acme Bearings', vendorInsuranceStatus: 'valid', workOrderId: null, workOrderNumber: null, requiredBy: null,
    justification: 'Stock up', splitFlag: false, splitSiblingCount: 0, insuranceOverrideReason: null, rejectedReason: null, cancelledReason: null,
    createdAt: '2026-11-08T15:00:00Z', submittedAt: '2026-11-08T15:05:00Z', approvedAt: null, approvedByName: null,
    lines: [{ id: 'l1', lineNo: 1, partId: 'p1', partNumber: 'BRG-6204', description: 'Bearing 6204', quantity: 10, purchaseUnitId: null, purchaseUnitCode: null,
      conversionFactor: 1, unitText: 'each', categoryId: null, storeroomId: 'r1', storeroomCode: 'MAIN', neededBy: null, suggestedByReorder: false, removed: false,
      removedByApprover: false, orderedPoLineId: null, orderedPoNumber: null }],
    decisions: [], orders: [], linesOrdered: 0, decision: { canDecide: true, reasonCode: null, requiredLevel: 'site', split: { count: 0, acknowledgeRequired: false } },
    allowedActions: ['approve', 'change', 'reject'], rowVersion: 7, ...o,
  };
}

async function openApprove(v: unknown): Promise<{ el: HTMLElement; h: RouterTestingHarness; http: HttpTestingController }> {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'purchasing/requisitions/:id/approve', component: ReqApprove }])],
  });
  const http = TestBed.inject(HttpTestingController);
  const h = await RouterTestingHarness.create();
  const app = document.createElement('div');
  app.className = 'ww-app';
  const main = document.createElement('main');
  app.appendChild(main);
  document.body.appendChild(app);
  main.appendChild(h.fixture.nativeElement);
  const nav = h.navigateByUrl('/purchasing/requisitions/rq-1/approve');
  for (let i = 0; i < 10; i++) {
    for (const r of http.match((x) => x.method === 'GET' && x.url === URL_RQ)) r.flush(v as object);
    await tick();
  }
  await nav;
  for (let i = 0; i < 6; i++) { await tick(); h.detectChanges(); }
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

const approveButton = (el: HTMLElement) => [...el.querySelectorAll('button')].find((b) => text(b) === pur.approve.approve) as HTMLButtonElement;
const reasonOf = (b: HTMLElement) => (b.getAttribute('aria-describedby') ?? '').split(/\s+/).filter(Boolean).map((id) => text(document.getElementById(id))).join(' ');

async function posted(http: HttpTestingController, h: RouterTestingHarness): Promise<TestRequest | null> {
  for (let i = 0; i < 40; i++) {
    const f = http.match((r) => r.method === 'POST' && r.url.endsWith('/purchasing/requisitions/rq-1/approve'));
    if (f.length) return f[0];
    await tick();
    h.detectChanges();
  }
  return null;
}

afterEach(() => { for (const a of [...document.querySelectorAll('.ww-app')]) a.remove(); });

describe('scr-req-approve, CO-R6-7 item 7 (approve needs the amount)', () => {
  it('CO7_ITEM7_GivenTheServerSaysAmountUnavailable_WhenOpened_ThenApproveIsDisabledWithTheServerReasonAndNothingIsSent', async () => {
    const { el, h, http } = await openApprove(view({ approveBlockedReason: 'amount_unavailable' }));
    const b = approveButton(el);
    expect(b, 'the Approve button').toBeTruthy();
    expect(b.disabled, 'disabled by the server decision').toBe(true);
    const why = reasonOf(b);
    expect(why, 'a reason text, not the bare code').toMatch(/amount/i);
    expect(why).not.toBe('amount_unavailable');
    (el.querySelector('form') as HTMLFormElement).dispatchEvent(new Event('submit'));
    expect(await posted(http, h), 'never a null amount').toBeNull();
  });

  it('CO7_ITEM7_GivenTheAmountIsShown_WhenApproved_ThenRowVersionAndAmountUsdAreSent', async () => {
    const { el, h, http } = await openApprove(view({ totalUsd: 1257.5, lines: [{ ...view().lines[0], estimatedUnitPriceUsd: 125.75, lineTotalUsd: 1257.5 }], approveBlockedReason: null }));
    const b = approveButton(el);
    expect(b.disabled).toBe(false);
    b.click();
    const r = await posted(http, h);
    expect(r, 'POST approve').not.toBeNull();
    const body = r!.request.body as { rowVersion: number; amountUsd: number | null };
    expect([body.rowVersion, body.amountUsd]).toEqual([7, 1257.5]);
  });

  it('CO7_ITEM7_GivenAStaleAmount_WhenTheServerRefuses409_ThenTheServerMessageShows', async () => {
    const { el, h, http } = await openApprove(view({ totalUsd: 1257.5, approveBlockedReason: null }));
    approveButton(el).click();
    const r = await posted(http, h);
    const detail = 'The amount changed since you opened this requisition. Reload it and review the new amount.';
    r!.flush({ status: 409, title: 'Conflict', code: 'stale_amount', detail, errors: {} }, { status: 409, statusText: 'Conflict' });
    for (let i = 0; i < 6; i++) { await tick(); h.detectChanges(); }
    expect(text(el)).toContain(detail);
  });

  it('CO7_ITEM7_GivenNoBlockedReasonButCanDecideFalse_WhenOpened_ThenTheExistingDecisionReasonStays', async () => {
    const { el } = await openApprove(view({ decision: { canDecide: false, reasonCode: 'requester_cannot_approve', requiredLevel: 'site', split: { count: 0, acknowledgeRequired: false } } }));
    const b = approveButton(el);
    expect(b.disabled).toBe(true);
    expect(reasonOf(b)).toBe('You raised this requisition');
  });
});
