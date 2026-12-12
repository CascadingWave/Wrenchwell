import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { WorkOrderDetailPage } from './wo-detail';

/**
 * Run 4 R2b (QA, red first): the PM origin chip on scr-wom-detail (PMS-01; PM spec 10.1 "PM origin chip (number, cycle due date, link to
 * scr-pm-detail)"; brief qa_r2b: a chip "PM-000123 name" linking to /scheduling/pm/:id when pmScheduleNumber is set, with the cycle due
 * date when set). The scr-wom-detail mockup draws no chip, so its wording is the contract's. The page is rendered whole (the chip may
 * live in the page or in one of its child components); only the order and its history are answered, every other request stays pending
 * (the asset-detail-r6 pattern). Existing accessible names stay (no new Start/Close/Approve/Complete/Cancel button: builder rule 4).
 * QA assumptions: the chip is a link whose text holds the PM number and name; the cycle due date is ISO or "d Mon yyyy" with the site zone.
 */

const SITE = { id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };

function signInAs(permissions: string[]): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

/** A synthetic work order view (WorkOrderView, camelCase) with the Run 4 R2 PM fields. */
function VIEW(o: Record<string, unknown> = {}) {
  return {
    id: 'w1', number: 'WO-2026-000455', title: 'Quarterly lube, transfer pump 2', description: null, status: 'approved', statusLabel: 'Approved', priorStatus: null,
    typeId: 't-pm', typeLabel: 'Routine PM', closeoutLevel: 'routine', priorityId: 'p-routine', priorityLabel: 'Routine', siteId: 's1', siteName: 'Northgate Plant',
    siteTimeZone: 'America/Chicago', locationId: 'l1', locationName: 'Pump room', locationPath: 'Northgate Plant / Pump room', assets: [], safetyFlag: false,
    safetyFlagOverridden: false, safetyFlagOverrideReason: null, plannedWork: true, source: 'pm', requestId: null, pmScheduleId: 'pm1', generated: true, imported: false,
    kpiExcluded: false, dueDate: '2026-11-30', scheduledStart: null, scheduledEnd: null, estimatedHours: 1.5, contactUserId: null, contactUserName: null, requesterUserId: null,
    qrCode: 'WO-2026-000455', createdAt: '2026-11-02T14:00:00Z', createdBy: 'u-system', createdByName: 'PM generator', rowVersion: 3, allowedTransitions: [],
    clock: null, customFields: [], assignees: [], approval: null,
    pmScheduleNumber: 'PM-000012', pmScheduleName: 'Quarterly lube, transfer pumps', pmCycleDueDate: '2026-11-30', ...o,
  };
}

async function openOrder(view: object, permissions = ['work_orders.view', 'scheduling.view']): Promise<HTMLElement> {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'work-orders/:id', component: WorkOrderDetailPage }])] });
  const http = TestBed.inject(HttpTestingController);
  signInAs(permissions);
  const h = await RouterTestingHarness.create();
  await h.navigateByUrl('/work-orders/w1');
  for (let i = 0; i < 10; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
    for (const req of http.match((r) => r.method === 'GET' && (r.url === '/api/v1/work-orders/w1' || r.url === '/api/v1/work-orders/w1/history'))) {
      req.flush(req.request.url.endsWith('/history') ? [] : view);
    }
  }
  return h.routeNativeElement as HTMLElement;
}

const pmLinks = (el: HTMLElement) => [...el.querySelectorAll('a[href]')].filter((a) => /^\/scheduling\/pm\//.test(a.getAttribute('href') ?? '')) as HTMLAnchorElement[];

describe('scr-wom-detail PM origin chip (Run 4 R2b, PMS-01)', () => {
  it('PMS01_ORIGIN_GivenAnOrderFromAPm_WhenOpened_ThenAChipWithThePmNumberAndNameLinksToThePmDetail', async () => {
    const el = await openOrder(VIEW());
    expect(text(el.querySelector('h1'))).toContain('WO-2026-000455');
    const links = pmLinks(el);
    expect(links.length, 'one PM origin link').toBe(1);
    expect(links[0].getAttribute('href')).toBe('/scheduling/pm/pm1');
    expect(text(links[0])).toContain('PM-000012');
    expect(text(links[0]) + ' ' + text(links[0].parentElement)).toContain('Quarterly lube, transfer pumps');
  });

  it('PMS01_ORIGIN_GivenACycleDueDate_WhenOpened_ThenTheChipShowsTheCycleDueDateWithTheSiteZone', async () => {
    const el = await openOrder(VIEW({ dueDate: '2026-12-04', pmCycleDueDate: '2026-11-30' }));
    const chip = pmLinks(el)[0];
    expect(chip, 'the PM origin link').toBeTruthy();
    const around = text(chip.closest('.ww-chip, dd, li, p, div, span') ?? chip.parentElement);
    expect(around).toMatch(/2026-11-30|\b30 Nov 2026\b/);
  });

  it('PMS01_ORIGIN_GivenAManualOrder_WhenOpened_ThenNoPmChipOrLink', async () => {
    const el = await openOrder(VIEW({ source: 'manual', pmScheduleId: null, generated: false, pmScheduleNumber: null, pmScheduleName: null, pmCycleDueDate: null }));
    expect(text(el.querySelector('h1'))).toContain('WO-2026-000455');
    expect(pmLinks(el).length).toBe(0);
    expect(text(el)).not.toContain('PM-000012');
  });

  it('PMS01_ORIGIN_GivenAPmIdWithoutANumber_WhenOpened_ThenNoChipLink', async () => {
    // an older server answer (pmScheduleId only): the chip needs pmScheduleNumber (brief: "when pmScheduleNumber is set")
    const el = await openOrder(VIEW({ pmScheduleNumber: null, pmScheduleName: null, pmCycleDueDate: null }));
    expect(pmLinks(el).length).toBe(0);
  });

  it('PMS01_ORIGIN_GivenTheChip_WhenShown_ThenNoNewButtonStartsWithStartCloseApproveCompleteOrCancel', async () => {
    const withChip = await openOrder(VIEW());
    const names = [...withChip.querySelectorAll('button')].map((b) => text(b));
    TestBed.resetTestingModule();
    const without = await openOrder(VIEW({ source: 'manual', pmScheduleId: null, generated: false, pmScheduleNumber: null, pmScheduleName: null, pmCycleDueDate: null }));
    const before = [...without.querySelectorAll('button')].map((b) => text(b));
    const added = names.filter((n) => !before.includes(n));
    for (const n of added) expect(n, 'a button added by the chip').not.toMatch(/^(Start|Close|Approve|Complete|Cancel)/);
  });
});
