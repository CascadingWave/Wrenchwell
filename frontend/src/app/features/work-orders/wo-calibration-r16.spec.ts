import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { WorkOrderDetailPage } from './wo-detail';

/**
 * Run 16 R5 (FX16-45; spec R5 4.14), written red first. Synthetic data only. The work order view gains
 *   calibrationJob: { kind, procedureText, instruments: [{ assetId, tag }] } | null
 * (server contract: Run16RoundR5CalibrationJobTests; null without inventory.view at the site). CONTRACT of the detail page (exact):
 * - For each instrument of calibrationJob, on an OPEN order (status not closed, cancelled or declined) and for a caller holding inventory.create,
 *   one link <a data-testid="wo-record-calibration" [attr.data-asset-id]="assetId"> whose text starts with "Record calibration" (the tag may follow
 *   in the text or the aria-label), routed to /parts/calibration/new with the query assetId, sourceWorkOrderId (the order id) and procedureText
 *   (calibrationJob.procedureText; omitted when null).
 * - No link when calibrationJob is null or absent (an older server), on a closed order, or without inventory.create.
 */

const SITE = { id: 's1', name: 'North Plant', shortCode: 'NP1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const PERMS = ['work_orders.view', 'work_orders.execute', 'assets.view', 'inventory.view', 'inventory.create'];

const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
const tick = () => new Promise((r) => setTimeout(r, 0));

const LINE = (o: Record<string, unknown> = {}) => ({
  lineId: 'l1', assetId: 'a7', name: 'Pressure gauge', tag: 'GA-7', shortCode: 'GA-7', safetyCritical: false, outcome: null, failureOccurredAt: null,
  failureTimeUnknown: false, notes: null, rowVersion: 1, ...o,
});

const JOB = { kind: 'calibration', procedureText: 'SOP-12 rev 3', instruments: [{ assetId: 'a7', tag: 'GA-7' }] };

function VIEW(o: Record<string, unknown> = {}) {
  return {
    id: 'w1', number: 'WO-000510', title: 'GA-7 calibration', description: null, status: 'in_progress', statusLabel: 'In progress', priorStatus: null,
    typeId: 't-pm', typeLabel: 'Routine PM', closeoutLevel: 'routine', priorityId: 'p-routine', priorityLabel: 'Routine', siteId: 's1', siteName: 'North Plant',
    siteTimeZone: 'America/Chicago', locationId: 'loc1', locationName: 'Lab', locationPath: 'North Plant / Lab', assets: [LINE()],
    safetyFlag: false, safetyFlagOverridden: false, safetyFlagOverrideReason: null, plannedWork: true, source: 'pm', requestId: null, pmScheduleId: 'pm9',
    generated: true, imported: false, kpiExcluded: false, dueDate: '2026-11-06', scheduledStart: null, scheduledEnd: null, estimatedHours: 1, contactUserId: null,
    contactUserName: null, requesterUserId: null, qrCode: 'WO-000510', createdAt: '2026-11-05T12:00:00Z', createdBy: 'u-system', createdByName: 'PM generator',
    rowVersion: 3, allowedTransitions: [], clock: null, customFields: [], assignees: [], approval: null,
    pmScheduleNumber: 'PM-000061', pmScheduleName: 'GA-7 calibration', pmCycleDueDate: '2026-11-06', pmScheduleKind: 'maintenance', calibrationJob: JOB, ...o,
  };
}

let http: HttpTestingController;
let harness: RouterTestingHarness;

async function openOrder(view: object, permissions = PERMS): Promise<HTMLElement> {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'work-orders/:id', component: WorkOrderDetailPage }])] });
  http = TestBed.inject(HttpTestingController);
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  } as never);
  harness = await RouterTestingHarness.create();
  await harness.navigateByUrl('/work-orders/w1');
  for (let i = 0; i < 10; i++) {
    await tick();
    harness.detectChanges();
    for (const req of http.match((r) => r.method === 'GET' && (r.url === '/api/v1/work-orders/w1' || r.url === '/api/v1/work-orders/w1/history'))) {
      req.flush(req.request.url.endsWith('/history') ? [] : view);
    }
  }
  return harness.routeNativeElement as HTMLElement;
}

const links = (el: ParentNode) => [...el.querySelectorAll('a[data-testid="wo-record-calibration"]')] as HTMLAnchorElement[];

describe('Run 16 R5 work order detail: Record calibration (FX16-45)', () => {
  it('FX16_45_AC1_GivenACalibrationJobOnAnOpenOrder_ThenOneLinkPerInstrumentWithThePrefill', async () => {
    const el = await openOrder(VIEW());
    const a = links(el);
    expect(a, 'one Record calibration link for GA-7').toHaveLength(1);
    expect(text(a[0])).toMatch(/^Record calibration/);
    expect(a[0].getAttribute('data-asset-id')).toBe('a7');
    const href = new URL('http://x' + (a[0].getAttribute('href') ?? ''));
    expect(href.pathname).toBe('/parts/calibration/new');
    expect(href.searchParams.get('assetId')).toBe('a7');
    expect(href.searchParams.get('sourceWorkOrderId')).toBe('w1');
    expect(href.searchParams.get('procedureText')).toBe('SOP-12 rev 3');
  });

  it('FX16_45_AC1_GivenTwoInstruments_ThenTwoLinks', async () => {
    const el = await openOrder(VIEW({
      assets: [LINE(), LINE({ lineId: 'l2', assetId: 'a8', name: 'Thermometer', tag: 'TH-8', shortCode: 'TH-8' })],
      calibrationJob: { ...JOB, instruments: [{ assetId: 'a7', tag: 'GA-7' }, { assetId: 'a8', tag: 'TH-8' }] },
    }));
    expect(links(el).map((a) => a.getAttribute('data-asset-id'))).toEqual(['a7', 'a8']);
  });

  it('FX16_45_AC2_GivenNoCalibrationJob_ThenNoLink', async () => {
    expect(links(await openOrder(VIEW({ calibrationJob: null })))).toHaveLength(0);
  });

  it('FX16_45_AC2_GivenAnOlderServerWithoutTheMember_ThenNoLink', async () => {
    const v = VIEW() as Record<string, unknown>;
    delete v['calibrationJob'];
    expect(links(await openOrder(v))).toHaveLength(0);
  });

  it('FX16_45_AC2_GivenAClosedOrder_ThenNoLink', async () => {
    expect(links(await openOrder(VIEW({ status: 'closed', statusLabel: 'Closed' })))).toHaveLength(0);
  });

  it('FX16_45_AC2_GivenNoInventoryCreate_ThenNoLink', async () => {
    expect(links(await openOrder(VIEW(), ['work_orders.view', 'assets.view', 'inventory.view']))).toHaveLength(0);
  });

  it('FX16_45_AC1_GivenNoProcedureText_ThenTheLinkOmitsIt', async () => {
    const el = await openOrder(VIEW({ calibrationJob: { ...JOB, procedureText: null } }));
    const href = new URL('http://x' + (links(el)[0]?.getAttribute('href') ?? ''));
    expect(href.searchParams.get('assetId')).toBe('a7');
    expect(href.searchParams.has('procedureText')).toBe(false);
  });
});
