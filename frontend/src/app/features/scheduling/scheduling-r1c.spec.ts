import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Session } from '../../core/session';
import { PlnSiteTimezone } from './pln-site-timezone';
import { PlnCalendarExclusions } from './pln-calendar-exclusions';

/**
 * Run 4 R1c frontend (QA, red first; the components do not exist yet, so an import error is the expected red).
 * Contract: brief qa_r1c (PlnSiteTimezone, PlnCalendarExclusions); API: SchedulingSiteEndpoints.cs, SiteScheduleContracts.cs (camelCase).
 * Mockups: scr-pln-site-timezone (form "pln-site-timezone", "Change time zone", confirm dialog), scr-pln-calendar-exclusions
 * ("Site calendar exceptions", form "pln-calendar-exception", "Add exception", "Remove").
 * ACs: PLN-09-AC4 (history row, open-clock warning), AC5 (inline zone error), AC6 (scheduling.view only: disabled with a reason);
 * PLN-08-AC1 (add a range and remove it with a reason; zone label on the dates), AC4 (affected orders listed), AC5 (inline date
 * error from the server), AC6 (no administer: no add).
 * Developer ruling R1c (mockups are the sole UI source): time zone history table "Time zone history" (Changed / From / To / Reason / By);
 * form fields Site, New time zone, Effective from (local date), Reason; buttons Cancel / Change time zone; a confirm naming the
 * open-clock count from the preview; fork K30: the change takes effect today (Effective from defaults to GET siteToday; another date is a
 * server 422 on effectiveDate); PUT { timeZone, reason, effectiveDate, rowVersion }. Exceptions table Date / Name / Effect / Site /
 * Actions ("from" or "from to to" + zone label; Effect "No work scheduled" = generation_and_capacity, "Reduced hours" = capacity_only);
 * add form Date, Name, Effect plus To date and Type (PLN-08-AC1).
 * QA assumptions (one line each):
 * - "disabled with a reason" = disabled and aria-describedby names an element with text (UX1 rule 9.4).
 * - the preview may be asked by a Preview button or by the Change time zone step itself; both are answered.
 * - a zone label is the IANA id or its abbreviation (America/Chicago, CST, CT).
 * - the exclusion page with a single site in reach picks it (Session.siteId rule); the picker is not driven here.
 * - the add form may be inline (mockup) or opened by the main "Add exception" button; both are handled.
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

const path = (r: { url: string }) => r.url.split('?')[0];

async function request(http: HttpTestingController, url: string, method = 'GET'): Promise<TestRequest> {
  for (let i = 0; i < 60; i++) {
    const found = http.match((r) => path(r) === url && r.method === method);
    if (found.length) return found[0];
    await new Promise((r) => setTimeout(r, 0));
  }
  throw new Error(`no ${method} request to ${url}`);
}

async function pump(http: HttpTestingController, table: Record<string, unknown>, rounds = 8): Promise<void> {
  for (let i = 0; i < rounds; i++) {
    for (const r of http.match((x) => x.method === 'GET' && path(x) in table)) r.flush(table[path(r.request)] as object);
    await new Promise((r) => setTimeout(r, 0));
  }
}

async function settle(h: { detectChanges(): void }): Promise<void> {
  for (let i = 0; i < 6; i++) {
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
}

const text = (el: Element | null | undefined) => (el?.textContent ?? '').replace(/\s+/g, ' ').trim();
const buttons = (root: ParentNode, name: RegExp) => [...root.querySelectorAll('button')].filter((b) => name.test(text(b))) as HTMLButtonElement[];
const button = (root: ParentNode, name: RegExp) => buttons(root, name)[0];

function field(root: ParentNode, label: RegExp): HTMLInputElement | HTMLSelectElement | HTMLTextAreaElement | null {
  for (const l of [...root.querySelectorAll('label')]) {
    if (!label.test(text(l))) continue;
    const id = l.getAttribute('for');
    const c = id ? (root.querySelector(`[id="${id}"]`) ?? l.ownerDocument.getElementById(id)) : l.querySelector('input, select, textarea');
    if (c) return c as HTMLInputElement;
  }
  return null;
}

function fill(root: ParentNode, label: RegExp, value: string): void {
  const c = field(root, label);
  if (!c) throw new Error(`no field labelled ${label}`);
  c.value = value;
  c.dispatchEvent(new Event('input', { bubbles: true }));
  c.dispatchEvent(new Event('change', { bubbles: true }));
}

function choose(root: ParentNode, label: RegExp, option: RegExp): void {
  const s = field(root, label) as HTMLSelectElement | null;
  if (!s || s.tagName !== 'SELECT') throw new Error(`no select labelled ${label}`);
  const o = [...s.options].find((x) => option.test(x.value) || option.test(text(x)));
  if (!o) throw new Error(`no option ${option} in ${label}`);
  s.value = o.value;
  s.dispatchEvent(new Event('change', { bubbles: true }));
}

function disabledWithReason(root: ParentNode, b: HTMLButtonElement | undefined | null, what: string): void {
  expect(b, `${what} is shown`).toBeTruthy();
  expect(b!.disabled, `${what} is disabled`).toBe(true);
  const ids = (b!.getAttribute('aria-describedby') ?? '').split(/\s+/).filter(Boolean);
  const why = ids.map((id) => text(root.querySelector(`[id="${id}"]`) ?? b!.ownerDocument.getElementById(id))).join(' ');
  expect(why.length, `${what} names its reason`).toBeGreaterThan(0);
}

function maybeForm(root: ParentNode, key: string): HTMLFormElement | null {
  return (root.querySelector(`form[data-ww-form="${key}"]`) ?? document.querySelector(`form[data-ww-form="${key}"]`)) as HTMLFormElement | null;
}

function form(root: ParentNode, key: string): HTMLFormElement {
  const f = maybeForm(root, key);
  if (!f) throw new Error(`no form ${key}`);
  return f;
}

const CHICAGO = /America\/Chicago|\bC[SD]?T\b/;
const date = (iso: string) => {
  const [y, m, d] = iso.split('-').map(Number);
  const mon = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'][m - 1];
  return new RegExp(`${iso}|\\b${d} ${mon} ${y}\\b`);
};
const problem = (errors: Record<string, string[]>) => ({ type: 'about:blank', title: 'One or more validation errors occurred.', status: 422, errors });
const unprocessable = { status: 422, statusText: 'Unprocessable Entity' };

function bed(): HttpTestingController {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([
      { path: 'sites/:siteId/time-zone', component: PlnSiteTimezone },
      { path: 'scheduling/time-zone', component: PlnSiteTimezone },
      { path: 'planning/calendar-exclusions', component: PlnCalendarExclusions },
    ])],
  });
  return TestBed.inject(HttpTestingController);
}

async function open(http: HttpTestingController, url: string, table: Record<string, unknown>): Promise<{ el: HTMLElement; h: RouterTestingHarness }> {
  const all = { '/api/v1/sites': [{ ...SITE, addressLine1: '100 Example Way', region: 'IL' }], '/api/v1/time-zones': ZONES, ...table };
  const h = await RouterTestingHarness.create();
  const nav = h.navigateByUrl(url);
  await pump(http, all);
  await nav;
  await settle(h);
  await pump(http, all, 3);
  await settle(h);
  return { el: h.routeNativeElement as HTMLElement, h };
}

// ================================================================================================ scr-pln-site-timezone

const ZONES = ['America/Chicago', 'America/Denver', 'Pacific/Auckland'];
const TZ_URL = '/api/v1/scheduling/sites/s1/time-zone';
const TZ = {
  siteId: 's1', siteName: 'Northgate Plant', timeZone: 'America/Chicago', confirmed: false, rowVersion: 7, siteToday: '2026-11-05',
  history: [{ id: 'h1', tzId: 'America/Chicago', previousTzId: null, effectiveFrom: '2026-03-01T06:00:00Z', reason: 'Initial zone at site creation', changedBy: 'u-me', changedByName: 'Avery Admin' }],
};

/** Answers the preview the screen asks for (by a Preview button or as part of the confirm step); returns its body. */
async function answerPreview(http: HttpTestingController, h: { detectChanges(): void }, count: number): Promise<unknown> {
  let body: unknown = null;
  for (let i = 0; i < 20; i++) {
    for (const r of http.match((x) => x.method === 'POST' && path(x) === `${TZ_URL}/preview`)) {
      body = r.request.body;
      r.flush({ valid: true, openDeadlineClocks: count, note: 'Open clocks keep their instants and due dates.' });
    }
    await new Promise((r) => setTimeout(r, 0));
    h.detectChanges();
  }
  return body;
}

/** Chooses the zone, enters the reason and presses Change time zone (Preview first when the screen has one). */
async function startChange(el: HTMLElement, h: { detectChanges(): void }, http: HttpTestingController, zone: RegExp, count = 3): Promise<{ preview: unknown; dialog: Element | null }> {
  const f = form(el, 'pln-site-timezone');
  choose(f, /^New time zone/, zone);
  fill(f, /^Reason/, 'Plant moved to the mountain time region');
  await settle(h);
  let preview: unknown = null;
  const pv = button(el, /^Preview$/);
  if (pv) {
    pv.click();
    preview = await answerPreview(http, h, count);
  }
  buttons(f, /^Change time zone$/).pop()!.click();
  await settle(h);
  preview = (await answerPreview(http, h, count)) ?? preview;
  await settle(h);
  return { preview, dialog: document.querySelector('[role="dialog"], dialog') };
}

function inOrder(heads: string[], want: string[]): number[] {
  const idx = want.map((x) => heads.findIndex((t) => t.startsWith(x)));
  for (let i = 0; i < want.length; i++) expect(idx[i], `column ${want[i]}`).toBeGreaterThanOrEqual(0);
  expect([...idx].sort((a, b) => a - b), `columns in the order ${want.join(', ')}`).toEqual(idx);
  return idx;
}

describe('scr-pln-site-timezone (PlnSiteTimezone, PLN-09)', () => {
  it('PLN09_GivenAnUnconfirmedZone_WhenOpened_ThenTitleCurrentZoneUnconfirmedChipAndTheHistoryTableInMockupColumns', async () => {
    const http = bed();
    signInAs(['scheduling.view', 'scheduling.administer']);
    const { el } = await open(http, '/sites/s1/time-zone', { [TZ_URL]: TZ });
    expect(text(el.querySelector('h1'))).toBe('Site time zone');
    expect(text(el)).toContain('America/Chicago');
    expect(text(el)).toMatch(/Unconfirmed/);
    const table = [...el.querySelectorAll('table')].find((t) => text(t.querySelector('caption')) === 'Time zone history' || t.getAttribute('aria-label') === 'Time zone history');
    expect(table, 'table "Time zone history"').toBeTruthy();
    inOrder([...table!.querySelectorAll('thead th')].map((th) => text(th)), ['Changed', 'From', 'To', 'Reason', 'By']);
    const row = text(table!.querySelector('tbody tr'));
    expect(row).toContain('Initial zone at site creation');
    expect(row).toContain('Avery Admin');
  });

  it('PLN09_GivenAConfirmedZone_WhenOpened_ThenNoUnconfirmedChip', async () => {
    const http = bed();
    signInAs(['scheduling.view', 'scheduling.administer']);
    const { el } = await open(http, '/sites/s1/time-zone', { [TZ_URL]: { ...TZ, confirmed: true } });
    expect(text(el)).not.toMatch(/Unconfirmed/);
  });

  it('PLN09_K30_GivenTheForm_WhenOpened_ThenTheMockupFieldsAndEffectiveFromDefaultsToTheSiteToday', async () => {
    const http = bed();
    signInAs(['scheduling.view', 'scheduling.administer']);
    const { el } = await open(http, '/sites/s1/time-zone', { [TZ_URL]: TZ });
    const f = form(el, 'pln-site-timezone');
    expect(field(f, /^Site/), 'Site').toBeTruthy();
    expect(field(f, /^New time zone/), 'New time zone').toBeTruthy();
    expect(field(f, /^Reason/), 'Reason').toBeTruthy();
    expect((field(f, /^Effective from/) as HTMLInputElement).value).toBe('2026-11-05');
    expect(button(f, /^Cancel$/), 'Cancel').toBeTruthy();
    expect(button(f, /^Change time zone$/), 'Change time zone').toBeTruthy();
  });

  it('PLN09_AC4_GivenZoneAndReason_WhenChangeTimeZone_ThenAConfirmNamesTheOpenClockCountThenOnePutWithEffectiveDateAndRowVersionAndTheNewHistoryRow', async () => {
    const http = bed();
    signInAs(['scheduling.view', 'scheduling.administer']);
    const { el, h } = await open(http, '/sites/s1/time-zone', { [TZ_URL]: TZ });
    const { preview, dialog } = await startChange(el, h, http, /^America\/Denver$/, 3);
    expect(preview).toEqual({ timeZone: 'America/Denver' });
    // a confirm comes first and names the open-clock count; nothing is sent until it is accepted
    http.expectNone((r) => r.method === 'PUT');
    expect(dialog, 'confirm dialog').toBeTruthy();
    expect(text(dialog)).toContain('America/Denver');
    expect(text(dialog)).toMatch(/\b3\b[^.]*clock/i);
    buttons(dialog!, /^Change time zone$/).pop()!.click();
    await settle(h);
    const put = await request(http, TZ_URL, 'PUT');
    const body = put.request.body as { timeZone: string; reason: string; effectiveDate: string; rowVersion: number };
    expect(body.timeZone).toBe('America/Denver');
    expect(body.reason).toBe('Plant moved to the mountain time region');
    expect(body.effectiveDate).toBe('2026-11-05');
    expect(body.rowVersion).toBe(7);
    put.flush({
      ...TZ, timeZone: 'America/Denver', confirmed: true, rowVersion: 8,
      history: [{ id: 'h2', tzId: 'America/Denver', previousTzId: 'America/Chicago', effectiveFrom: '2026-11-05T06:00:00Z', reason: 'Plant moved to the mountain time region', changedBy: 'u-me', changedByName: 'Avery Admin' }, ...TZ.history],
    });
    await settle(h);
    const rows = [...el.querySelectorAll('tbody tr')].map((r) => text(r));
    expect(rows.some((r) => r.includes('America/Denver') && r.includes('America/Chicago') && r.includes('Plant moved to the mountain time region'))).toBe(true);
  });

  it('PLN09_AC5_GivenAnUnknownZone_WhenTheServerRefuses_ThenTheErrorShowsAtTheZoneField', async () => {
    const http = bed();
    signInAs(['scheduling.view', 'scheduling.administer']);
    const { el, h } = await open(http, '/sites/s1/time-zone', { [TZ_URL]: TZ });
    const { dialog } = await startChange(el, h, http, /^Pacific\/Auckland$/);
    if (dialog) buttons(dialog, /^Change time zone$/).pop()!.click();
    await settle(h);
    (await request(http, TZ_URL, 'PUT')).flush(problem({ timeZone: ['Choose a time zone from the list (IANA id).'] }), unprocessable);
    await settle(h);
    const f2 = form(el, 'pln-site-timezone');
    expect(text(f2)).toContain('Choose a time zone from the list (IANA id).');
    expect(field(f2, /^New time zone/)!.getAttribute('aria-invalid')).toBe('true');
  });

  it('PLN09_K30_GivenAnotherEffectiveDate_WhenTheServerRefuses_ThenTheMessageShowsAtEffectiveFrom', async () => {
    const http = bed();
    signInAs(['scheduling.view', 'scheduling.administer']);
    const { el, h } = await open(http, '/sites/s1/time-zone', { [TZ_URL]: TZ });
    fill(form(el, 'pln-site-timezone'), /^Effective from/, '2026-12-01');
    const { dialog } = await startChange(el, h, http, /^America\/Denver$/);
    if (dialog) buttons(dialog, /^Change time zone$/).pop()!.click();
    await settle(h);
    const put = await request(http, TZ_URL, 'PUT');
    expect((put.request.body as { effectiveDate: string }).effectiveDate).toBe('2026-12-01');
    put.flush(problem({ effectiveDate: ['The change takes effect today (2026-11-05) in this release.'] }), unprocessable);
    await settle(h);
    const f2 = form(el, 'pln-site-timezone');
    expect(text(f2)).toContain('The change takes effect today (2026-11-05) in this release.');
    expect(field(f2, /^Effective from/)!.getAttribute('aria-invalid')).toBe('true');
  });

  it('PLN09_AC6_GivenSchedulingViewOnly_WhenOpened_ThenChangeTimeZoneIsDisabledWithAReasonNamingSchedulingAdministerAndNothingIsSent', async () => {
    const http = bed();
    signInAs(['scheduling.view']);
    const { el } = await open(http, '/sites/s1/time-zone', { [TZ_URL]: TZ });
    disabledWithReason(el, buttons(el, /^Change time zone$/)[0], 'Change time zone');
    expect(text(el)).toMatch(/scheduling\.administer/);
    http.expectNone((r) => r.method !== 'GET');
  });
});

// ================================================================================================ scr-pln-calendar-exclusions

const EX_URL = '/api/v1/scheduling/sites/s1/exclusions';
const EXCLUSION = (o: Record<string, unknown>) => ({
  id: 'e1', rangeId: null, name: 'Thanksgiving', exclusionKind: 'holiday', affects: 'generation_and_capacity', fromDate: '2026-11-26', toDate: '2026-11-26',
  repeatsYearly: false, note: null, state: 'active', retiredAt: null, ...o,
});
const LIST = {
  timeZone: 'America/Chicago',
  items: [
    EXCLUSION({}),
    EXCLUSION({ id: 'e2', rangeId: 'r2', name: 'Winter shutdown', exclusionKind: 'shutdown', fromDate: '2026-12-24', toDate: '2026-12-26' }),
    EXCLUSION({ id: 'e4', name: 'Christmas Eve', affects: 'capacity_only', fromDate: '2026-12-24', toDate: '2026-12-24' }),
  ],
};

/** The add form: inline (mockup), or opened by the main action. */
async function addForm(el: HTMLElement, h: { detectChanges(): void }): Promise<HTMLFormElement> {
  let f = maybeForm(el, 'pln-calendar-exception');
  if (!f) {
    button(el, /^Add exception$/)!.click();
    await settle(h);
    f = form(el, 'pln-calendar-exception');
  }
  return f;
}

/** Mockup fields Date (from), Name, Effect, plus To date and Type (PLN-08-AC1; Developer ruling R1c-3). */
function fillShutdown(f: HTMLFormElement): void {
  fill(f, /^Date/, '2027-01-04');
  fill(f, /^To date/, '2027-01-06');
  fill(f, /^Name/, 'Boiler shutdown');
  choose(f, /^Effect/, /No work scheduled|generation_and_capacity/);
  choose(f, /^Type/, /shutdown/i);
}

const submit = (f: HTMLFormElement) => (buttons(f, /^Add exception$/).pop() ?? (f.querySelector('button[type="submit"]') as HTMLButtonElement)).click();
const rowOf = (el: HTMLElement, name: string) => [...el.querySelectorAll('tbody tr')].find((r) => text(r).includes(name)) as HTMLElement | undefined;

describe('scr-pln-calendar-exclusions (PlnCalendarExclusions, PLN-08)', () => {
  it('PLN08_AC1_GivenExceptions_WhenListed_ThenMockupColumnsDateWithTheZoneLabelEffectWordsSiteAndRemove', async () => {
    const http = bed();
    signInAs(['scheduling.view', 'scheduling.administer']);
    const { el } = await open(http, '/planning/calendar-exclusions', { [EX_URL]: LIST });
    expect(text(el.querySelector('h1'))).toBe('Site calendar exceptions');
    const idx = inOrder([...el.querySelectorAll('thead th')].map((th) => text(th)), ['Date', 'Name', 'Effect', 'Site', 'Actions']);
    expect(el.querySelectorAll('tbody tr').length).toBe(3);
    // a range reads "from to to" with the zone label; a single day reads its date with the zone label
    const shut = rowOf(el, 'Winter shutdown')!;
    const dateCell = shut.querySelectorAll('td')[idx[0]];
    expect(text(dateCell)).toMatch(/(2026-12-24|24 Dec 2026) to (2026-12-26|26 Dec 2026)/);
    expect(text(dateCell)).toMatch(CHICAGO);
    const one = rowOf(el, 'Thanksgiving')!.querySelectorAll('td')[idx[0]];
    expect(text(one)).toMatch(date('2026-11-26'));
    expect(text(one)).not.toMatch(/ to /);
    expect(text(one)).toMatch(CHICAGO);
    expect(text(shut)).toContain('No work scheduled');
    expect(text(rowOf(el, 'Christmas Eve'))).toMatch(/Reduced hours/);
    expect(text(shut)).toContain('Northgate Plant');
    expect(button(shut, /^Remove$/), 'Remove per row').toBeTruthy();
  });

  it('PLN08_AC1_AC4_GivenARange_WhenAdded_ThenPostsFromDateToDateTypeAndEffectAndShowsTheEmptyAffectedOrdersText', async () => {
    const http = bed();
    signInAs(['scheduling.view', 'scheduling.administer']);
    const { el, h } = await open(http, '/planning/calendar-exclusions', { [EX_URL]: LIST });
    const f = await addForm(el, h);
    fillShutdown(f);
    await settle(h);
    submit(f);
    await settle(h);
    const post = await request(http, EX_URL, 'POST');
    const body = post.request.body as { name: string; exclusionKind: string; affects: string; fromDate: string; toDate: string };
    expect(body.name).toBe('Boiler shutdown');
    expect(body.exclusionKind).toBe('shutdown');
    expect(body.affects).toBe('generation_and_capacity');
    expect(body.fromDate).toBe('2027-01-04');
    expect(body.toDate).toBe('2027-01-06');
    const added = EXCLUSION({ id: 'e3', rangeId: 'r3', name: 'Boiler shutdown', exclusionKind: 'shutdown', fromDate: '2027-01-04', toDate: '2027-01-06' });
    post.flush({ exclusion: added, affectedOrders: [] }, { status: 201, statusText: 'Created' });
    await settle(h);
    await pump(http, { [EX_URL]: { ...LIST, items: [...LIST.items, added] } }, 3);
    await settle(h);
    expect(text(el)).toContain('No generated orders on these dates');
    expect(rowOf(el, 'Boiler shutdown'), 'the new exception is listed').toBeTruthy();
  });

  it('PLN08_GivenOneDay_WhenAddedWithoutToDate_ThenTheRangeIsThatOneDay', async () => {
    const http = bed();
    signInAs(['scheduling.view', 'scheduling.administer']);
    const { el, h } = await open(http, '/planning/calendar-exclusions', { [EX_URL]: LIST });
    const f = await addForm(el, h);
    fill(f, /^Date/, '2027-01-01');
    fill(f, /^Name/, 'New Year Day');
    choose(f, /^Effect/, /No work scheduled|generation_and_capacity/);
    choose(f, /^Type/, /holiday/i);
    await settle(h);
    submit(f);
    await settle(h);
    const body = (await request(http, EX_URL, 'POST')).request.body as { fromDate: string; toDate: string | null };
    expect(body.fromDate).toBe('2027-01-01');
    expect(body.toDate ?? body.fromDate).toBe('2027-01-01');
  });

  it('PLN08_AC4_GivenGeneratedOrdersOnTheDates_WhenAdded_ThenEachAffectedOrderIsListedAndNothingMoves', async () => {
    const http = bed();
    signInAs(['scheduling.view', 'scheduling.administer']);
    const { el, h } = await open(http, '/planning/calendar-exclusions', { [EX_URL]: LIST });
    const f = await addForm(el, h);
    fillShutdown(f);
    await settle(h);
    submit(f);
    await settle(h);
    (await request(http, EX_URL, 'POST')).flush({
      exclusion: EXCLUSION({ id: 'e3', name: 'Boiler shutdown', exclusionKind: 'shutdown', fromDate: '2027-01-04', toDate: '2027-01-06' }),
      affectedOrders: [{ id: 'w1', number: 'WO-2027-000101', dueDate: '2027-01-05' }, { id: 'w2', number: 'WO-2027-000102', dueDate: '2027-01-06' }],
    }, { status: 201, statusText: 'Created' });
    await settle(h);
    expect(text(el)).toContain('WO-2027-000101');
    expect(text(el)).toContain('WO-2027-000102');
    expect(text(el)).not.toContain('No generated orders on these dates');
    http.expectNone((r) => r.method === 'PATCH' || (r.method === 'POST' && /work-orders/.test(r.url)));
  });

  it('PLN08_AC5_GivenAnEndBeforeTheStart_WhenTheServerRefuses_ThenTheMessageShowsAtTheDateField', async () => {
    const http = bed();
    signInAs(['scheduling.view', 'scheduling.administer']);
    const { el, h } = await open(http, '/planning/calendar-exclusions', { [EX_URL]: LIST });
    const f = await addForm(el, h);
    fillShutdown(f);
    await settle(h);
    submit(f);
    await settle(h);
    (await request(http, EX_URL, 'POST')).flush(problem({ toDate: ['The end date is before the start date.'] }), unprocessable);
    await settle(h);
    const f2 = form(el, 'pln-calendar-exception');
    expect(text(f2)).toContain('The end date is before the start date.');
    expect(field(f2, /^To date/)!.getAttribute('aria-invalid')).toBe('true');
    expect(text(el)).not.toContain('No generated orders on these dates');
  });

  it('PLN08_AC1_GivenARow_WhenRemoveWithoutReason_ThenNothingIsSentAndWithAReasonPostsRetire', async () => {
    const http = bed();
    signInAs(['scheduling.view', 'scheduling.administer']);
    const { el, h } = await open(http, '/planning/calendar-exclusions', { [EX_URL]: LIST });
    button(rowOf(el, 'Winter shutdown')!, /^Remove$/)!.click();
    await settle(h);
    const d = form(el, 'pln-calendar-exception-remove');
    (buttons(d, /^Remove/).pop() ?? (d.querySelector('button[type="submit"]') as HTMLButtonElement)).click();
    await settle(h);
    http.expectNone((r) => r.method === 'POST' && /\/retire$/.test(path(r)));
    expect(text(form(el, 'pln-calendar-exception-remove'))).toMatch(/reason/i);
    fill(form(el, 'pln-calendar-exception-remove'), /^Reason/, 'Shutdown cancelled by the plant manager');
    await settle(h);
    buttons(form(el, 'pln-calendar-exception-remove'), /^Remove/).pop()!.click();
    await settle(h);
    const post = await request(http, `${EX_URL}/e2/retire`, 'POST');
    expect(post.request.body).toEqual({ reason: 'Shutdown cancelled by the plant manager' });
  });

  it('PLN08_AC6_GivenSchedulingViewOnly_WhenOpened_ThenAddExceptionIsDisabledWithAReasonAndNoRemoveIsOffered', async () => {
    const http = bed();
    signInAs(['scheduling.view']);
    const { el } = await open(http, '/planning/calendar-exclusions', { [EX_URL]: LIST });
    disabledWithReason(el, button(el, /^Add exception$/), 'Add exception');
    for (const r of buttons(el, /^Remove$/)) expect(r.disabled).toBe(true);
    http.expectNone((r) => r.method !== 'GET');
  });
});

