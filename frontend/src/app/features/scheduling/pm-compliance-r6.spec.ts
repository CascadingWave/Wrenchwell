import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { PmCompliance } from './pm-compliance';

/**
 * Run 6 R2b (QA, red first) scr-pm-compliance at /scheduling/pm/compliance (PmCompliance), RPT-15 / R 14.1 and 20.4 (r2_contract.md
 * section 4, C-12: no Scheduling behaviour change): the screen shows the COMPUTED percentage of the KPI pm.compliance under the definition
 * version in force, read from GET /reports/kpis/pm.compliance/live (KpiLiveView: value, numerator, denominator, versionNo, excludedText), with a
 * link to the compliance report /reports/compliance/cmp_pm - only when the server's GET /reports/access says catalog. Without reports.view no
 * access request and no live request (no 403 in the failed-request counter); a value the server does not give (restricted, no_data, a
 * refusal) shows NO percentage and never 0. The existing cycle-fact table is unchanged (pm-r3b.spec.ts); the screen never says "compliant".
 * QA assumptions (named in the report): the percentage is printed with one decimal and "%" (75.0%), with the version ("v1" or "version 1")
 * and the server's numerator and denominator ("6 of 8") nearby; the link text names the compliance report.
 */

@Component({ template: '' })
class Blank {}

const SITE = { id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const SCHED = ['scheduling.view'];
const REPORTS = ['reports.view', 'reports.create'];
const ACCESS_URL = '/api/v1/reports/access';
const LIVE_URL = '/api/v1/reports/kpis/pm.compliance/live';

const FACT = {
  id: 'c1', pmScheduleId: 'pm1', pmNumber: 'PM-000012', pmName: 'Quarterly lube, transfer pumps', instanceId: 'i1', assetId: 'a1', assetLabel: 'AST-000142 Transfer pump 2',
  siteId: 's1', siteTzId: 'America/Chicago', cycleKey: '2026-10-12', triggerKind: 'calendar', dueLocalDate: '2026-10-12', hardMaxLocalDate: null,
  generatedAt: '2026-09-29T14:00:00Z', generatedLocalDate: '2026-09-29', workOrderId: 'w31', workOrderNumber: 'WO-2026-000431', completedLocalDate: '2026-10-10',
  outcome: 'completed', regulated: false, onTime: true, lateDays: 0, graceDaysApplied: 3, findingLevel: 'nothing', kpiDefinitionVersion: 1, plannedFlag: true,
  breakInFlag: false, source: 'pm', skipState: null,
};
const KPI = { version: 1, graceDaysRegulated: 0, graceDaysNonRegulated: 3, countCancelled: 'not_completed', countSkipped: 'excluded', countSuspended: 'excluded',
  countConsolidated: 'completed_if_survivor_on_time', effectiveFrom: '2026-01-01', formulaText: 'Completed by due date: cycles completed on or before the due date plus grace.',
  createdBy: 'u-sam', createdAt: '2026-01-01T12:00:00Z' };
const BASE: Record<string, unknown> = {
  '/api/v1/scheduling/pm/cycles': { items: [FACT] },
  '/api/v1/scheduling/pm/kpi-definitions': { items: [KPI] },
  '/api/v1/scheduling/pm': { items: [] },
  '/api/v1/work-orders/lookups': { types: [], priorities: [], holdReasons: [], cancelReasons: [], declineReasons: [], sites: [{ id: 's1', name: 'Northgate Plant' }], locations: [] },
  '/api/v1/sites': [SITE],
};
const ACCESS = (catalog: boolean) => ({ dashboards: true, catalog, draftKpi: false, approveKpi: false, editTargets: false, export: catalog, viewCosts: 'none', recompute: false, exportCsv: catalog });
/** KpiLiveView of pm.compliance (RPT-15-AC1: 6 of 8 = 75.0 percent under version 1; 4 excluded). */
const LIVE = (o: Record<string, unknown> = {}) => ({ code: 'pm.compliance', siteId: null, value: 75.0, numerator: 6, denominator: 8, reasonCode: null, versionNo: 1,
  excluded: { cancelled: 2, consolidated: 1, skipped: 1 }, excludedText: '4 cycles excluded (cancelled 2, consolidated 1, skipped 1)', scopeLabel: 'All sites', live: true,
  computedAt: '2026-11-09T16:00:00Z', ...o });

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = (ms = 0) => new Promise((r) => setTimeout(r, ms));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

type Opened = { el: HTMLElement; http: HttpTestingController; asked: (url: string) => number };

async function open(permissions: string[], extra: Record<string, unknown | ((r: unknown) => unknown)> = {}, live?: { status: number }): Promise<Opened> {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'scheduling/pm/compliance', component: PmCompliance }, { path: '**', component: Blank }])],
  });
  const http = TestBed.inject(HttpTestingController);
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
  const counts: Record<string, number> = {};
  const table = { ...BASE, ...extra };
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl('/scheduling/pm/compliance');
  for (let i = 0; i < 14; i++) {
    for (const r of http.match((x) => x.method === 'GET' && (path(x) in table || path(x) === LIVE_URL))) {
      const p = path(r.request);
      counts[p] = (counts[p] ?? 0) + 1;
      if (p === LIVE_URL && live) r.flush({ status: live.status, title: 'Refused', code: 'report_source_forbidden', detail: 'Refused.', errors: {}, traceId: '00-qa' }, { status: live.status, statusText: 'Refused' });
      else if (p === LIVE_URL && !(LIVE_URL in table)) r.flush(LIVE());
      else r.flush(table[p] as object);
    }
    await tick();
    if (i === 6) await nav;
    h.detectChanges();
  }
  return { el: h.routeNativeElement as HTMLElement, http, asked: (u) => counts[u] ?? 0 };
}

const crLinks = (el: HTMLElement) => [...el.querySelectorAll('a[href]')].filter((a) => /\/reports\/compliance\/cmp_pm(\?.*)?$/.test(a.getAttribute('href') ?? ''));
const NO_ZERO_PCT = /(?<![\d.])0(\.0+)?\s?%/;

describe('scr-pm-compliance, Run 6 R2 computed percentage (RPT-15, R 14.1, 20.4)', () => {
  it('RPT15_AC1_GivenTheCatalogDecision_WhenOpened_ThenTheLivePercentUnderTheVersionInForceAndALinkToTheReport', async () => {
    const { el, asked } = await open([...SCHED, ...REPORTS], { [ACCESS_URL]: ACCESS(true) });
    expect(asked(LIVE_URL), 'GET /reports/kpis/pm.compliance/live').toBeGreaterThan(0);
    expect(text(el)).toMatch(/75\.0\s?%/);
    expect(text(el)).toMatch(/\b6 of 8\b/);
    expect(text(el)).toMatch(/\b(v1|version 1|Version 1)\b/);
    expect(crLinks(el).length, 'link to the compliance report').toBe(1);
    expect(text(el)).not.toMatch(/\bcompliant\b/i);
    expect(text(el), 'the cycle facts are unchanged').toContain('WO-2026-000431');
  });

  it('R6R2_PMC_GivenNoReportsView_WhenOpened_ThenNoAccessNoLiveRequestNoPercentAndNoLink', async () => {
    const { el, asked } = await open(SCHED, { [ACCESS_URL]: ACCESS(true) });
    expect(asked(ACCESS_URL), 'no GET /reports/access').toBe(0);
    expect(asked(LIVE_URL), 'no live read').toBe(0);
    expect(text(el)).not.toMatch(/75\.0\s?%/);
    expect(text(el)).not.toMatch(NO_ZERO_PCT);
    expect(crLinks(el).length).toBe(0);
  });

  it('A11_GivenTheServerSaysNoCatalog_WhenOpened_ThenNoLiveRequestAndNoLink', async () => {
    const { el, asked } = await open([...SCHED, 'reports.view'], { [ACCESS_URL]: ACCESS(false) });
    expect(asked(ACCESS_URL)).toBe(1);
    expect(asked(LIVE_URL)).toBe(0);
    expect(crLinks(el).length).toBe(0);
    expect(text(el)).not.toMatch(NO_ZERO_PCT);
  });

  it('R6R2_PMC_GivenNoDataFromTheServer_WhenOpened_ThenNoPercentageAndNeverZero', async () => {
    const live = LIVE({ reasonCode: 'no_data' });
    delete (live as Record<string, unknown>)['value'];
    delete (live as Record<string, unknown>)['numerator'];
    delete (live as Record<string, unknown>)['denominator'];
    const { el } = await open([...SCHED, ...REPORTS], { [ACCESS_URL]: ACCESS(true), [LIVE_URL]: live });
    expect(text(el)).not.toMatch(NO_ZERO_PCT);
    expect(text(el)).not.toMatch(/\b0 of 0\b/);
    expect(text(el)).toContain('WO-2026-000431');
  });

  it('R6R2_PMC_GivenTheLiveReadIsRefused_WhenOpened_ThenThePageStillRendersWithoutAPercentage', async () => {
    const { el } = await open([...SCHED, ...REPORTS], { [ACCESS_URL]: ACCESS(true) }, { status: 403 });
    expect(text(el)).toContain('WO-2026-000431');
    expect(text(el)).not.toMatch(NO_ZERO_PCT);
    expect(text(el)).not.toMatch(/75\.0\s?%/);
  });
});
