import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Component } from '@angular/core';
import { Session } from '../../core/session';
import { Api } from '../../core/api';
import { Preferences } from '../../shell/preferences';
import { ConnectionBanner } from '../../shell/connection-banner';
import { technicianRoutes } from './technician.routes';

/**
 * Run 4 R6b frontend, My day (PLN-07; spec 7.9; fork K122; QA, red first). The Run 3 page scr-wom-my-work at /work/my (reached through the
 * LAZY technician routes, no component class is imported) is extended, not replaced: GET /api/v1/scheduling/my-day?order=time|location answers
 * today's (site-local) orders assigned to the caller plus overdue ones, PM orders only inside their lead window; the order choice is remembered
 * per person in the shell's preference store (key scheduling.myday.order, PUT /me/preferences/scheduling.myday.order).
 * ACs: PLN-07 AC1 (time order with the zone named), AC2 (location order asked and remembered), AC3 (reassigned-away notice after refresh),
 * AC5 (connection loss: the banner and "Not up to date", a reload message rather than stale data; the 320 px half is the E2E @phone);
 * spec 7.9 rows (asset, location, title, start with zone, priority, safety badge, status), on-hold dimmed, PM rows only as returned, empty
 * state sentence; the Run 3 accessible names stay. PLN-07 AC4 (404 for another person's order) is a server rule (backend).
 * Contract gaps (one line each):
 * - my-day answer (QA proposal; K122 names no fields): { siteTzId, localDate, order, items[{ workOrderId, id, number, title, assetTag, assetName,
 *   locationName, building, floor, scheduledStart, siteTzId, priorityLabel, safety, status, statusLabel, onHold, overdue, source, pmScheduleNumber,
 *   rowVersion }], reassignedAway[{ workOrderId, number, title }] }.
 * - the reassigned notice: the server's reassignedAway list, or the page's own diff of the previous list; either passes (both are given).
 * - the Run 3 tabs keep GET /work/my?tab= (answered with an empty list here).
 * Mockup-vs-spec differences (rulings F30-F35):
 * - mockup route /my-day and h1 "My day"; spec 9 / K122: /work/my extends scr-wom-my-work and its accessible names are kept: /work/my asserted,
 *   the h1 may read "My work" or "My day".
 * - mockup day switch Yesterday / Today / Tomorrow (form pln-myday-nav); spec 9 controls Order toggle (Time, Location), Open, Refresh: the spec
 *   asserted; the day switch is not asserted.
 * - mockup draws no offline, reassigned or on-hold state; spec 7.9 does: the spec asserted.
 * QA assumptions (one line each):
 * - the My day list shows on opening /work/my (the Assigned to me view) or behind a control named My day / Today, which is pressed if present.
 * - the toggle is radios labelled Time / Location or buttons with those names; Refresh is a button named Refresh (or Reload / Try again).
 * - "dimmed": a class with dim, muted, hold, fade or inactive on the row (or its card), or an opacity below 1.
 */

const SITE = { id: 's1', name: 'Northgate Plant', shortCode: 'NG1', city: 'Springfield', country: 'US', timeZone: 'America/Chicago', status: 'active' };
const TECH = ['work_orders.view', 'scheduling.view'];

function signInAs(permissions: string[] = TECH): void {
  TestBed.inject(Session).me.set({
    user: { id: 'u-tess', name: 'Tess Technician', email: 'tess@acme.test' },
    organization: { id: 'o1', code: 'acme', name: 'Acme Facilities', defaultTimeZone: 'America/Chicago' },
    permissions, sites: [SITE],
    session: { idleExpiresAt: new Date(Date.now() + 3600_000).toISOString(), absoluteExpiresAt: new Date(Date.now() + 7200_000).toISOString(), warningSeconds: 120 },
  });
}

const path = (r: { url: string }) => r.url.split('?')[0];
const tick = (ms = 0) => new Promise((r) => setTimeout(r, ms));

function param(req: TestRequest, key: string): string | null {
  return req.request.params.get(key) ?? new URLSearchParams(req.request.urlWithParams.split('?')[1] ?? '').get(key);
}

async function request(http: HttpTestingController, url: string, method = 'GET', h?: { detectChanges(): void }): Promise<TestRequest> {
  for (let i = 0; i < 100; i++) {
    const found = http.match((r) => path(r) === url && r.method === method);
    if (found.length) return found[found.length - 1];
    await tick(i < 20 ? 0 : 25);
    h?.detectChanges();
  }
  throw new Error(`no ${method} request to ${url}`);
}

const seen: TestRequest[] = [];

async function pump(http: HttpTestingController, table: Record<string, unknown>, rounds = 8): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) {
      seen.push(r);
      r.flush(table[path(r.request)] as object);
    }
    await tick();
  }
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await tick();
    h.detectChanges();
  }
}

const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
const nameOf = (b: Element) => b.getAttribute('aria-label') || text(b);
const controls = (root: ParentNode, name: RegExp) =>
  [...root.querySelectorAll('button, a, [role="tab"], [role="menuitem"]')].filter((b) => name.test(nameOf(b))) as HTMLElement[];
const labelOf = (c: HTMLElement) => text(c.id ? c.ownerDocument.querySelector(`label[for="${c.id}"]`) : null) || text(c.closest('label'));

/** A radio whose label matches, else a button / tab with that name; returns the control or null. */
function toggle(root: ParentNode, name: RegExp): HTMLElement | null {
  const radio = ([...root.querySelectorAll('input[type="radio"]')] as HTMLInputElement[]).find((r) => name.test(labelOf(r)));
  if (radio) {
    radio.click();
    radio.dispatchEvent(new Event('change', { bubbles: true }));
    return radio;
  }
  const b = controls(root, name)[0];
  if (b) b.click();
  return b ?? null;
}

/** The radio or toggle button named `name` is the chosen one. */
function chosen(root: ParentNode, name: RegExp): boolean {
  const radio = ([...root.querySelectorAll('input[type="radio"]')] as HTMLInputElement[]).find((r) => name.test(labelOf(r)));
  if (radio) return radio.checked;
  const b = controls(root, name)[0];
  return !!b && (b.getAttribute('aria-pressed') === 'true' || b.getAttribute('aria-selected') === 'true' || b.getAttribute('aria-current') === 'true');
}

const rowOf = (root: ParentNode, needle: string) =>
  ([...root.querySelectorAll('li, tbody tr, .ww-card, .ww-mw-row, article')].filter((r) => text(r).includes(needle)).sort((a, b) => text(a).length - text(b).length)[0] as HTMLElement | undefined);

const ZONE = /America\/Chicago|\bCT\b|\bCST\b|\bCDT\b/;

function dimmed(e: HTMLElement | undefined): boolean {
  for (let x: HTMLElement | null | undefined = e, i = 0; x && i < 3; x = x.parentElement, i++) {
    if (/dim|muted|hold|fade|inactive/i.test(x.className || '')) return true;
    const op = Number(getComputedStyle(x).opacity || x.style.opacity || '1');
    if (op < 1) return true;
  }
  return false;
}

// ------------------------------------------------------------------------------------------------ fixtures (synthetic)

const MYDAY_URL = '/api/v1/scheduling/my-day';
const WORK_MY_URL = '/api/v1/work/my';
const PREFS_URL = '/api/v1/me/preferences';
const ORDER_KEY = 'scheduling.myday.order';

const MD = (o: Record<string, unknown> = {}) => ({
  workOrderId: 'w11', id: 'w11', number: 'WO-000501', title: 'Replace seal on transfer pump 2', assetTag: 'AST-000142', assetName: 'Transfer pump 2',
  locationName: 'Building A / Floor 1 / Line 2', locationPath: 'Northgate Plant / Building A / Floor 1 / Line 2', building: 'Building A', floor: 'Floor 1',
  scheduledStart: '2026-11-06T13:00:00Z', scheduledEnd: '2026-11-06T16:00:00Z', siteTzId: 'America/Chicago', siteName: 'Northgate Plant',
  priorityLabel: 'Urgent', priority: 'Urgent', safety: true, safetyFlag: true, status: 'scheduled', statusLabel: 'Scheduled', onHold: false, overdue: false,
  source: 'manual', pmScheduleNumber: null, rowVersion: 3, ...o,
});

const A = MD();
const PM = MD({ workOrderId: 'w12', id: 'w12', number: 'WO-000502', title: 'Monthly lubrication, press 4', assetTag: 'AST-000150', assetName: 'Press 4',
  locationName: 'Building C / Floor 2 / Press bay', locationPath: 'Northgate Plant / Building C / Floor 2 / Press bay', building: 'Building C', floor: 'Floor 2',
  scheduledStart: '2026-11-06T15:30:00Z', scheduledEnd: '2026-11-06T17:00:00Z', priorityLabel: 'Routine', priority: 'Routine', safety: false, safetyFlag: false,
  source: 'pm', pmScheduleNumber: 'PM-000031' });
const HOLD = MD({ workOrderId: 'w13', id: 'w13', number: 'WO-000503', title: 'Check guard on conveyor 3', assetTag: 'AST-000160', assetName: 'Conveyor 3',
  locationName: 'Building B / Floor 1 / Line 3', locationPath: 'Northgate Plant / Building B / Floor 1 / Line 3', building: 'Building B', floor: 'Floor 1',
  scheduledStart: '2026-11-06T18:00:00Z', scheduledEnd: '2026-11-06T19:00:00Z', priorityLabel: 'Routine', priority: 'Routine', safety: false, safetyFlag: false,
  status: 'on_hold', statusLabel: 'On hold', onHold: true });

const MYDAY = (items: object[] = [A, PM, HOLD], o: Record<string, unknown> = {}) =>
  ({ siteTzId: 'America/Chicago', localDate: '2026-11-06', order: 'time', items, total: items.length, reassignedAway: [], ...o });

@Component({ template: '' })
class Blank {}

function bed(): HttpTestingController {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      { path: 'work', children: technicianRoutes },
      { path: '**', component: Blank },
    ])],
  });
  return TestBed.inject(HttpTestingController);
}

const lastMyDay = () => [...seen].reverse().find((r) => path(r.request) === MYDAY_URL);

async function openMyDay(http: HttpTestingController, myday: object = MYDAY()): Promise<{ el: HTMLElement; h: RouterTestingHarness; table: Record<string, unknown> }> {
  const table: Record<string, unknown> = { [MYDAY_URL]: myday, [WORK_MY_URL]: { items: [], total: 0 }, '/api/v1/sites': [{ ...SITE }] };
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl('/work/my');
  await pump(http, table);
  await nav;
  await settle(h);
  await pump(http, table, 4);
  await settle(h);
  const el = h.routeNativeElement as HTMLElement;
  if (!lastMyDay()) {
    const c = controls(el, /^(My day|Today)$/)[0];
    if (c) {
      c.click();
      await settle(h);
      await pump(http, table, 6);
      await settle(h);
    }
  }
  return { el, h, table };
}

async function loadPrefs(http: HttpTestingController, items: { key: string; value: unknown; version: number }[] = []): Promise<void> {
  const done = TestBed.inject(Preferences).load();
  (await request(http, PREFS_URL)).flush({ items });
  await done;
}

async function refresh(el: HTMLElement, h: RouterTestingHarness): Promise<void> {
  const r = controls(el, /^(Refresh|Reload|Try again)$/)[0];
  expect(r, 'a Refresh control').toBeTruthy();
  r.click();
  await settle(h);
}

afterEach(() => {
  seen.length = 0;
});

// ================================================================================================ scr-pln-myday (/work/my)

describe('scr-pln-myday on /work/my (PLN-07, K122)', () => {
  it('PLN07_MYDAY_GivenATechnician_WhenWorkMyIsOpened_ThenMyDayIsAskedInTimeOrder', async () => {
    const http = bed();
    signInAs();
    const { el } = await openMyDay(http);
    expect(text(el.querySelector('h1'))).toMatch(/My (work|day)/);
    const req = lastMyDay();
    expect(req, 'GET /scheduling/my-day').toBeTruthy();
    expect(param(req!, 'order') ?? 'time', 'time order by default').toBe('time');
  });

  it('PLN07_AC1_GivenRows_WhenShown_ThenAssetLocationTitleStartWithZonePrioritySafetyAndStatus', async () => {
    const http = bed();
    signInAs();
    const { el } = await openMyDay(http);
    const r = rowOf(el, 'WO-000501');
    expect(r, 'the row of WO-000501').toBeTruthy();
    for (const t of ['AST-000142', 'Transfer pump 2', 'Building A', 'Replace seal on transfer pump 2', 'Urgent', 'Scheduled']) expect(text(r), t).toContain(t);
    expect(text(r), 'start 07:00 site-local (13:00Z, CST)').toMatch(/\b0?7:00\b/);
    expect(text(r), 'the zone beside the time').toMatch(ZONE);
    expect(text(r), 'the safety badge').toMatch(/Safety/);
    expect(text(rowOf(el, 'WO-000502')), 'no safety badge on a plain order').not.toMatch(/Safety/);
    expect(text(rowOf(el, 'WO-000502')), 'PM row start 09:30').toMatch(/\b0?9:30\b/);
  });

  it('PLN07_AC1_GivenTimeOrder_WhenShown_ThenTheRowsKeepTheServerStartOrder', async () => {
    const http = bed();
    signInAs();
    const { el } = await openMyDay(http);
    const all = text(el);
    const [a, b, c] = ['WO-000501', 'WO-000502', 'WO-000503'].map((n) => all.indexOf(n));
    expect(a).toBeGreaterThanOrEqual(0);
    expect(a).toBeLessThan(b);
    expect(b).toBeLessThan(c);
  });

  it('PLN07_AC2_GivenTheLocationToggle_WhenChosen_ThenOrderLocationIsAskedAndTheChoiceIsSavedToThePreferenceStore', async () => {
    const http = bed();
    signInAs();
    await loadPrefs(http);
    const { el, h } = await openMyDay(http);
    expect(toggle(el, /^Location( order)?$/), 'a Location control').toBeTruthy();
    await settle(h);
    const req = await request(http, MYDAY_URL, 'GET', h);
    expect(param(req, 'order')).toBe('location');
    req.flush(MYDAY([A, HOLD, PM], { order: 'location' }));
    await settle(h);
    const all = text(el);
    expect(all.indexOf('Building A'), 'Building A first').toBeLessThan(all.indexOf('Building B'));
    expect(all.indexOf('Building B'), 'then Building B').toBeLessThan(all.indexOf('Building C'));
    await tick(450);
    const puts = http.match((r) => r.url === `${PREFS_URL}/${ORDER_KEY}` && r.method === 'PUT');
    expect(puts.length, `PUT /me/preferences/${ORDER_KEY}`).toBeGreaterThan(0);
    expect((puts[puts.length - 1].request.body as { value: unknown }).value).toBe('location');
  });

  it('PLN07_AC2_GivenLocationRemembered_WhenTheTechnicianReturns_ThenLocationOrderIsAskedAndShownChosen', async () => {
    const http = bed();
    signInAs();
    await loadPrefs(http, [{ key: ORDER_KEY, value: 'location', version: 2 }]);
    const { el } = await openMyDay(http, MYDAY([A, HOLD, PM], { order: 'location' }));
    const req = lastMyDay();
    expect(req, 'GET /scheduling/my-day').toBeTruthy();
    expect(param(req!, 'order'), 'the remembered order').toBe('location');
    expect(chosen(el, /^Location( order)?$/), 'Location shown chosen').toBe(true);
  });

  it('PLN07_MYDAY_GivenAnOnHoldOrder_WhenShown_ThenItIsDimmedAndSaysOnHold', async () => {
    const http = bed();
    signInAs();
    const { el } = await openMyDay(http);
    const r = rowOf(el, 'WO-000503')!;
    expect(text(r)).toMatch(/On hold/);
    expect(dimmed(r), 'the on-hold row is dimmed').toBe(true);
    expect(dimmed(rowOf(el, 'WO-000501')), 'a scheduled row is not dimmed').toBe(false);
  });

  it('PLN07_MYDAY_GivenPmOrders_WhenShown_ThenExactlyTheReturnedRowsShowNoneAddedOrDropped', async () => {
    const http = bed();
    signInAs();
    let o = await openMyDay(http);
    for (const n of ['WO-000501', 'WO-000502', 'WO-000503']) expect(text(o.el), n).toContain(n);
    TestBed.resetTestingModule();
    seen.length = 0;
    const http2 = bed();
    signInAs();
    o = await openMyDay(http2, MYDAY([A]));
    expect(text(o.el)).toContain('WO-000501');
    expect(text(o.el), 'a PM order outside its lead window is not shown (the server leaves it out)').not.toContain('WO-000502');
  });

  it('PLN07_MYDAY_GivenNothingToday_WhenOpened_ThenAnEmptyStateWithASentence', async () => {
    const http = bed();
    signInAs();
    const { el } = await openMyDay(http, MYDAY([]));
    const empty = el.querySelector('.ww-empty');
    expect(empty, 'an empty state').toBeTruthy();
    expect(text(empty), 'a sentence').toMatch(/Nothing (scheduled|assigned)|No work/i);
    expect(text(empty)).toMatch(/\w[^.]*\./);
  });

  it('PLN07_AC3_GivenAnOrderReassignedAway_WhenRefreshed_ThenItIsGoneAndANoticeSaysItWasReassigned', async () => {
    const http = bed();
    signInAs();
    const { el, h } = await openMyDay(http);
    expect(text(el)).toContain('WO-000501');
    await refresh(el, h);
    const req = await request(http, MYDAY_URL, 'GET', h);
    req.flush(MYDAY([PM, HOLD], { reassignedAway: [{ workOrderId: 'w11', number: 'WO-000501', title: 'Replace seal on transfer pump 2' }] }));
    await settle(h);
    const rows = [...el.querySelectorAll('li, tbody tr, .ww-mw-row')].filter((r) => text(r).includes('WO-000501') && !/reassigned/i.test(text(r)));
    expect(rows.length, 'WO-000501 is no longer a row').toBe(0);
    expect(text(el), 'a notice says it was reassigned').toMatch(/reassigned/i);
  });

  it('PLN07_AC5_GivenTheConnectionIsLost_WhenRefreshed_ThenTheBannerAndNotUpToDateShowAndNoStaleRowsAsCurrent', async () => {
    const http = bed();
    signInAs();
    const banner = TestBed.createComponent(ConnectionBanner);
    banner.detectChanges();
    const { el, h } = await openMyDay(http);
    expect(text(el)).toContain('WO-000501');
    await refresh(el, h);
    const req = await request(http, MYDAY_URL, 'GET', h);
    req.error(new ProgressEvent('error'), { status: 0, statusText: 'Unknown Error' });
    await settle(h);
    banner.detectChanges();
    expect(TestBed.inject(Api).down(), 'the connection is marked down').toBe(true);
    expect(text(banner.nativeElement as HTMLElement), 'the shell connection banner').toMatch(/offline/i);
    expect(text(el), 'the page says Not up to date').toContain('Not up to date');
    for (const n of ['WO-000501', 'WO-000502', 'WO-000503']) expect(text(el), `${n} is not shown as current`).not.toContain(n);
    expect(controls(el, /^(Refresh|Reload|Try again)$/).length, 'a reload message with its control').toBeGreaterThan(0);
  });

  it('PLN07_MYDAY_GivenTheExtension_WhenOpened_ThenTheRun3AccessibleNamesAreKept', async () => {
    const http = bed();
    signInAs();
    const { el } = await openMyDay(http);
    const names = [...el.querySelectorAll('button, a, [role="tab"]')].map((b) => nameOf(b));
    for (const n of ['Assigned to me', 'Unassigned for me', 'Recently done']) expect(names, `the Run 3 tab "${n}"`).toContain(n);
    expect(el.querySelector('[role="tablist"]')?.getAttribute('aria-label'), 'the tab list name').toBe('Show');
    const search = el.querySelector('form[data-ww-form="wom-my-work-filter"]');
    expect(search, 'the Run 3 filter form key').toBeTruthy();
    expect(search!.getAttribute('aria-label')).toBe('Find my work');
    expect(text(el.querySelector('label[for="mw-q"]'))).toMatch(/^Search/);
  });
});
