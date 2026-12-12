import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { partRoutes } from './parts.routes';

/**
 * Run 7 R2b (QA, red first), CO-R7-17 AC3: the calibration cap notice takes the cap from the server's X-Row-Cap header (CalibrationService.ScreenCap)
 * formatted with Intl.NumberFormat ("More than {cap} rows match ..."), never the literal 2,000; with the header absent (an older server) the
 * notice reads "More rows match than the list shows ({total} in total)" and invents no number.
 */

@Component({ template: '' })
class Blank {}

const SITE = { id: 's1', name: 'North Plant', shortCode: 'NP1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const ALL = ['inventory.view', 'inventory.create', 'inventory.edit', 'inventory.export', 'assets.view'];
const LIST_URL = '/api/v1/inventory/calibration';

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = (ms = 0) => new Promise((r) => setTimeout(r, ms));
const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();

/** CalibrationListRow (GET /inventory/calibration), in the SERVER's order (K306): a later-due overdue instrument BEFORE an earlier-due current one. */
const ROW = (id: string, tag: string, nextDue: string | null, status: string, rowKind = 'record') => ({
  id, rowKind, number: rowKind === 'record' ? `CAL-${id}` : null, state: rowKind === 'record' ? 'approved' : null, assetId: `a-${tag}`, assetName: 'Gauge', assetTag: tag,
  siteId: 's1', siteName: 'North Plant', className: null, performedOn: nextDue ? '2025-10-01' : null, result: rowKind === 'record' ? 'pass' : null, nextDue, status,
  followUpWorkOrderId: null,
});
const SERVER_ORDER = [
  ROW('a1', 'PG-30', '2026-11-01', 'overdue'),
  ROW('a-TW-07', 'TW-07', null, 'never', 'instrument'),
  ROW('a2', 'SC-02', '2026-11-12', 'due_soon'),
  ROW('a3', 'PG-11', '2027-03-01', 'current'),
  ROW('h1', 'PG-30', '2025-11-01', 'overdue'), // a history row of PG-30 after the headlines
];

type Opened = { el: HTMLElement; h: RouterTestingHarness; http: HttpTestingController };
type Answer = { body: unknown; headers?: Record<string, string> };

async function pump(http: HttpTestingController, table: Record<string, Answer>, rounds = 8): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) {
      const a = table[path(r.request)];
      r.flush(a.body as object, { headers: a.headers ?? {} });
    }
    await tick();
  }
}

async function settle(h: RouterTestingHarness): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await tick();
    h.detectChanges();
  }
}

async function open(url: string, table: Record<string, Answer>, permissions = ALL): Promise<Opened> {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([{ path: 'parts', children: partRoutes }, { path: '**', component: Blank }])],
  });
  const http = TestBed.inject(HttpTestingController);
  TestBed.inject(Session).me.set({
    user: { id: 'u-me', name: 'Avery Admin', email: 'admin@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, allSitesPermissions: permissions, sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await pump(http, table);
  await nav;
  await settle(h);
  await pump(http, table, 4);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h, http };
}

describe('scr-cal-list cap notice from X-Row-Cap (CO-R7-17 AC3)', () => {
  it('CO_R7_17_AC3_GivenXRowCap1500_WhenTruncated_ThenTheNoticeNamesTheServerCapFormatted', async () => {
    const { el } = await open('/parts/calibration', { [LIST_URL]: { body: SERVER_ORDER, headers: { 'X-Total-Rows': '2350', 'X-Truncated': 'true', 'X-Row-Cap': '1500' } } });
    expect(text(el), 'the cap the server sent (RED today: the literal 2,000)').toMatch(/More than 1,500 rows match/);
    expect(text(el)).not.toMatch(/2,000/);
    expect(text(el), 'the total').toMatch(/2,350 in total/);
  });

  it('CO_R7_17_AC3_GivenNoXRowCap_WhenTruncated_ThenTheFallbackWordingAndNoInventedNumber', async () => {
    const { el } = await open('/parts/calibration', { [LIST_URL]: { body: SERVER_ORDER, headers: { 'X-Total-Rows': '2350', 'X-Truncated': 'true' } } });
    expect(text(el)).toMatch(/More rows match than the list shows \(2,350 in total\)/);
    expect(text(el), 'no cap number invented').not.toMatch(/More than [\d,]+ rows/);
  });

  it('CO_R7_17_AC3_GivenNotTruncated_WhenShown_ThenNoNotice', async () => {
    const { el } = await open('/parts/calibration', { [LIST_URL]: { body: SERVER_ORDER, headers: { 'X-Total-Rows': '5', 'X-Truncated': 'false', 'X-Row-Cap': '2000' } } });
    expect(text(el)).not.toMatch(/rows match/i);
  });
});
