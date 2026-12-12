import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { PmDetail } from './pm-detail';

/**
 * Run 6 R4b (QA, red first; RPT-17 shortcut, digest R4.3, P 14 row 52): the PM schedule detail (/scheduling/pm/:id) offers "Request packet"
 * ONLY when the server's PmScheduleView.canRequestPacket (being added by the backend builder) is true; a link to
 * /reports/packets?record=pm_schedule:<id> (the packets page prefill). PM schedule packets answer 422 packet_record_unsupported today (K327,
 * PARTIAL), so the backend is expected to send false until they exist; the test pins the screen rule only.
 * QA assumptions (flagged): top-level boolean; name "Request packet" (or "Request audit packet"); the colon may be URL-encoded.
 */

const SITE = { id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const PERMS = ['scheduling.view', 'records.export', 'reports.view', 'reports.export'];
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
const path = (u: string) => u.split('?')[0];

function PM(o: Record<string, unknown> = {}) {
  return {
    id: 'pm1', number: 'PMS-0031', name: 'Quarterly lube, cooling water pumps', description: null, state: 'active', kind: 'maintenance', workOrderTypeId: 't-pm',
    priorityId: 'p-routine', checklistTemplateId: null, checklistTemplateVersion: null, workOrderTemplateId: null, procedureRevision: null, estimatedHours: 1.5,
    assigneeTeamId: null, leadTimeDays: 14, autoApprove: 'follow_type', openOrderPolicy: 'create_new', seasonMonths: null, activeFrom: null, activeTo: null, regulated: false,
    hardMaxValue: null, hardMaxUnit: null, earliestAllowedValue: null, earliestAllowedUnit: null, sourceCitation: null, intervalEffectiveDate: null, hardMaxAction: 'block',
    earlyCompletionRule: 'from_previous_due', modeFloating: false, suspendCause: null, suspendReasonText: null, suspendUntil: null, version: 1, createdBy: 'u-pat',
    rowVersion: 4,
    targets: [{ id: 'tg1', targetType: 'asset', assetId: 'a1', assetLabel: 'CWP-01 Cooling water pump 1', assetClassId: null, assetClassName: null, locationId: null,
      locationName: null, siteId: 's1', siteName: 'Northgate Plant' }],
    triggers: [{ id: 't1', kind: 'calendar', sequence: 1, active: true, params: null, calendar: { intervalN: 3, intervalUnit: 'months', mode: 'fixed', anchorDate: '2026-11-16',
      anchorDayOfMonth: 16, weekdays: null, nthWeekday: null, nthWeekdayDay: null, windowMinDays: null, windowMaxDays: null } }],
    instances: [{ id: 'i1', assetId: 'a1', assetLabel: 'CWP-01 Cooling water pump 1', siteId: 's1', siteTzId: 'America/Chicago', state: 'waiting', nextDueLocalDate: '2026-11-16',
      hardMaxDueLocalDate: null, effectiveDueLocalDate: '2026-11-16', lastCompletionLocalDate: '2026-08-16', cycleCounter: 3, openOrderCount: 0 }],
    versions: [], proposals: [], allowedTransitions: [], parentPmScheduleId: null, parentPmNumber: null, exclusionRoll: 'forward', partLines: [], importBatchId: null, ...o,
  };
}

async function openPm(view: object): Promise<HTMLElement> {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'scheduling/pm/:id', component: PmDetail }])] });
  const http = TestBed.inject(HttpTestingController);
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' }, organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions: PERMS, sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
  const table: Record<string, unknown> = {
    '/api/v1/scheduling/pm/pm1': view, '/api/v1/scheduling/pm/cycles': { items: [] }, '/api/v1/scheduling/pm/pm1/meter-forecast': { items: [] }, '/api/v1/sites': [SITE],
  };
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl('/scheduling/pm/pm1');
  for (let i = 0; i < 12; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x.url) in table)) r.flush(table[path(r.request.url)] as object);
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
  await nav;
  for (let i = 0; i < 4; i++) { await new Promise((r) => setTimeout(r, 0)); h.detectChanges(); }
  return h.routeNativeElement as HTMLElement;
}

const packetLinks = (el: HTMLElement) => [...el.querySelectorAll('a')].filter((a) => /^Request (audit )?packet$/.test(a.getAttribute('aria-label') || text(a))) as HTMLAnchorElement[];

describe('scr-pms-detail, Request packet (RPT-17 shortcut)', () => {
  it('RPT17_SHORTCUT_GivenCanRequestPacket_WhenOpened_ThenALinkToThePacketsPageWithThePmSchedulePrefilled', async () => {
    const a = packetLinks(await openPm(PM({ canRequestPacket: true })));
    expect(a.length).toBe(1);
    expect(decodeURIComponent(a[0].getAttribute('href') ?? '')).toBe('/reports/packets?record=pm_schedule:pm1');
  });

  it('RPT17_SHORTCUT_GivenCanRequestPacketFalse_WhenOpened_ThenNoShortcut', async () => {
    expect(packetLinks(await openPm(PM({ canRequestPacket: false })))).toEqual([]);
  });

  it('RPT17_SHORTCUT_GivenNoFlag_WhenOpened_ThenNoShortcutAndNoClientRule', async () => {
    expect(packetLinks(await openPm(PM()))).toEqual([]);
  });
});
