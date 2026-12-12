import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { WorkOrderDetailPage } from './wo-detail';

/**
 * Run 6 R4b (QA, red first; RPT-17, digest R4.3 "Shortcut link Request audit packet on WO, asset, PM detail screens", P 14 row 52): the work order
 * detail offers "Request packet" ONLY when the server's WorkOrderView.canRequestPacket is true (being added by the backend builder: records.export
 * on all sites + reports.export + the record visible; never computed in the browser). It is a link to the packets page with the record
 * prefilled: /reports/packets?record=work_order:<id> (orchestrator option "packets page prefill" chosen by QA; the page does the POST /exports).
 * QA assumptions (flagged): the flag is a top-level boolean of the record view; the accessible name is "Request packet" (or "Request audit
 * packet"); the colon may be URL-encoded (%3A). The page is rendered whole; only the order and its history are answered (the r2b pattern).
 */

const SITE = { id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const PERMS = ['work_orders.view', 'work_orders.execute', 'work_orders.edit', 'records.export', 'reports.view', 'reports.export'];
const tick = () => new Promise((r) => setTimeout(r, 0));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

function VIEW(o: Record<string, unknown> = {}) {
  return {
    id: 'w1', number: 'WO-2026-000445', title: 'Replace drive belt on conveyor 4', description: null, status: 'closed', statusLabel: 'Closed', priorStatus: null,
    typeId: 't-cm', typeLabel: 'Corrective', closeoutLevel: 'routine', priorityId: 'p-routine', priorityLabel: 'Routine', siteId: 's1', siteName: 'Northgate Plant',
    siteTimeZone: 'America/Chicago', locationId: 'l1', locationName: 'Line 2', locationPath: 'Northgate Plant / Line 2',
    assets: [{ lineId: 'l1', assetId: 'a1', name: 'Conveyor 4', tag: 'CNV-04', shortCode: 'AST-000004', safetyCritical: false, outcome: null, failureOccurredAt: null,
      failureTimeUnknown: false, notes: null, rowVersion: 1, skipReason: null }],
    safetyFlag: false, safetyFlagOverridden: false, safetyFlagOverrideReason: null, plannedWork: false, source: 'manual', requestId: null, pmScheduleId: null,
    generated: false, imported: false, kpiExcluded: false, dueDate: '2026-11-06', scheduledStart: null, scheduledEnd: null, estimatedHours: 2, contactUserId: null,
    contactUserName: null, requesterUserId: null, qrCode: 'WO-2026-000445', createdAt: '2026-11-05T12:00:00Z', createdBy: 'u-me', createdByName: 'Avery Admin',
    rowVersion: 9, allowedTransitions: [], clock: null, customFields: [], assignees: [], approval: null, pmScheduleNumber: null, pmScheduleName: null,
    pmCycleDueDate: null, pmScheduleKind: null, ...o,
  };
}

async function openOrder(view: object): Promise<HTMLElement> {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'work-orders/:id', component: WorkOrderDetailPage }])] });
  const http = TestBed.inject(HttpTestingController);
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' }, organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions: PERMS, sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
  const h = await RouterTestingHarness.create();
  await h.navigateByUrl('/work-orders/w1');
  for (let i = 0; i < 12; i++) {
    await tick();
    h.detectChanges();
    for (const req of http.match((r) => r.method === 'GET' && (r.url === '/api/v1/work-orders/w1' || r.url === '/api/v1/work-orders/w1/history'))) {
      req.flush(req.request.url.endsWith('/history') ? [] : view);
    }
  }
  return h.routeNativeElement as HTMLElement;
}

const packetLinks = (el: HTMLElement) => [...el.querySelectorAll('a')].filter((a) => /^Request (audit )?packet$/.test(a.getAttribute('aria-label') || text(a))) as HTMLAnchorElement[];

describe('scr-wom-detail, Request packet (RPT-17 shortcut)', () => {
  it('RPT17_SHORTCUT_GivenCanRequestPacket_WhenOpened_ThenALinkToThePacketsPageWithTheRecordPrefilled', async () => {
    const a = packetLinks(await openOrder(VIEW({ canRequestPacket: true })));
    expect(a.length, 'Request packet').toBe(1);
    expect(decodeURIComponent(a[0].getAttribute('href') ?? '')).toBe('/reports/packets?record=work_order:w1');
  });

  it('RPT17_SHORTCUT_GivenCanRequestPacketFalse_WhenOpened_ThenNoShortcut', async () => {
    expect(packetLinks(await openOrder(VIEW({ canRequestPacket: false })))).toEqual([]);
  });

  it('RPT17_SHORTCUT_GivenAnOlderServerWithoutTheFlag_WhenOpened_ThenNoShortcutAndNoClientRule', async () => {
    // the permissions above would allow it; the screen follows the server's flag only
    expect(packetLinks(await openOrder(VIEW()))).toEqual([]);
  });
});
