import { Locator, Page, expect, test } from '@playwright/test';
import { readFileSync } from 'node:fs';
import { signIn, answeredOk } from './support';
import { apiJson } from './support-r2a';
import { firstSite, fitsWidth, items, selectByText } from './support-r2b';
import { ADMIN, TECH, as, main, tapTargets, userId } from './support-r4b';
import { order } from './support-r5a';

// Run 4 round R6b (planning: backlog, readiness panel and force ready, print and CSV, My day) on the live stack, seeded organization acme.
// The seeded administrator Avery Admin plans; the seeded technician Toni Tech (ops@x.test, North Plant) opens My day. Orders are API set-up
// (support-r5a.order: Approved, unscheduled, assigned to Toni, on CWP-01 at North Plant, estimate 3 h).
// Items: PLN-05 (AC1 Ready / Planned counts; a forced order lists under Ready), PLN-06 (AC2 "Parts not checked"; force ready with a reason, K121),
// PLN-11 (AC1 the CSV of the filtered week: a .csv file with the zone and UTC columns and the order; AC5 the print view), PLN-07 (AC1 the order
// with its zone in My day; AC5 @phone 320 px without sideways scroll and with 44 px controls).
//   1. chained happy path (RV watch-run, one browser session plus the technician's context): backlog -> the Ready and Planned tabs show the
//      server's counts -> work order A's detail: the Readiness panel says "Parts not checked" -> Force ready (pln-force-ready) with a reason
//      (out-of-band: readiness forced, overall ready; the backlog ready count grew by one) -> backlog Ready tab: A's row -> Schedule to... ->
//      Toni, today (site-local), the next full hour -> Save (out-of-band: Scheduled today, assigned Toni) -> Print with the week filter ->
//      Download CSV (a .csv file; header with a zone column and a UTC column; A's number in a row) -> My day as Toni: A's row with its zone.
//   Every page counts failed requests; the count must be 0 except an expected 409 schedule_confirm_required on the schedule POST.
// Negative (second category, excluded from the RV watch-run): Force ready without a reason is refused at the field; out-of-band not forced.
// @phone (320 px): My day as Toni fits without sideways scroll, controls at least 44 px.
// Selectors: design/ui-spec/scr-pln-backlog.html ("Backlog", "Schedule to...", "Next"), scr-pln-readiness.html ("Readiness", "Parts"),
// scr-pln-print.html ("Print schedule", "Week starting", "Print", "Export CSV"), scr-pln-myday.html; brief: forms pln-force-ready and
// pln-backlog-view, routes /scheduling/backlog, /scheduling/print, /work/my; spec 9 tabs Ready / Planned / On hold, "Download CSV".
// QA assumptions (one line each): GET /scheduling/backlog?tab=&page=&pageSize= answers K120 (counts{ ready, planned, onHold }); GET
// /scheduling/work-orders/{id}/readiness answers K121 ({ overall, forced, components }); a scheduled order may leave the backlog (not relied
// on); the readiness panel is on the work order detail (/work-orders/:id) under a heading "Readiness"; the print view's week field is labelled
// "Week starting" (or "Week" / "Date"); the CSV download is a browser download (Content-Disposition or a blob link); My day shows on /work/my
// (or behind a control named My day / Today); a start at least one hour ahead today is accepted (if the site-local hour is 23 the start is
// 23:30, the one timing risk of this file).

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const BACKLOG = '/api/v1/scheduling/backlog';
const READY = (id: string) => `/api/v1/scheduling/work-orders/${id}/readiness`;
const PERSON = /^(Schedule to|Person|Assignee|Person or crew)/;
const SAVE = /^(Save|Schedule|Schedule as break-in)$/;
const FORCE_SUBMIT = /^(Force ready|Save|Confirm|Mark ready)$/;
const ZONE = (tz: string) => new RegExp(`${tz.replace(/\//g, '\\/')}|\\bCT\\b|\\bCST\\b|\\bCDT\\b`);

type Failure = { url: string; status: number; method: string };

function watch(page: Page) {
  const failures: Failure[] = [];
  const allowed: { method: string; path: RegExp; status: number[] }[] = [];
  let csvAbortSeen = false;
  page.on('response', (r) => {
    if (r.status() < 400) return;
    const url = r.url();
    const method = r.request().method();
    if (allowed.some((a) => a.method === method && a.path.test(new URL(url).pathname) && a.status.includes(r.status()))) return;
    failures.push({ url, status: r.status(), method });
  });
  const answered = answeredOk(page); // Run 17 (F1950): a request Chrome reports cancelled AFTER a successful answer (an observation artifact of no-store fetches) is not a failed request
  page.on('requestfailed', (r) => {
    if (answered.has(r) && r.failure()?.errorText === 'net::ERR_ABORTED') return;
    if (/favicon/.test(r.url()) || r.url().startsWith('blob:')) return;
    // Run 7 (disclosed amendment, narrowed in fix round 2 item 24): the ONE schedule CSV download (GET .../scheduling/print.csv)
    // ends as a download, which Chromium reports as net::ERR_ABORTED; the file itself is asserted by the download step. Only that
    // request, only once, only with that error; every other aborted request is still a failure.
    if (!csvAbortSeen && r.method() === 'GET' && /\/scheduling\/print\.csv$/.test(new URL(r.url()).pathname)
      && r.failure()?.errorText === 'net::ERR_ABORTED') { csvAbortSeen = true; return; }
    failures.push({ url: r.url(), status: 0, method: r.method() });
  });
  return {
    allow: (method: string, path: RegExp, status: number[]) => allowed.push({ method, path, status }),
    check: (where: string) => {
      const list = failures.splice(0);
      console.log(`${where}: ${list.length} failed requests`);
      expect(list, `${where}: failed requests`).toEqual([]);
    },
  };
}

const esc = (s: string) => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

function localParts(tz: string, at = Date.now()): { date: string; hour: number; weekday: number } {
  const parts = new Intl.DateTimeFormat('en-CA', { timeZone: tz, year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', hourCycle: 'h23', weekday: 'short' })
    .formatToParts(new Date(at));
  const v = (t: string) => parts.find((p) => p.type === t)!.value;
  return { date: `${v('year')}-${v('month')}-${v('day')}`, hour: Number(v('hour')), weekday: ['Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat', 'Sun'].indexOf(v('weekday')) };
}

function localOf(instant: string, tz: string): string {
  const parts = new Intl.DateTimeFormat('en-CA', { timeZone: tz, year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' })
    .formatToParts(new Date(instant));
  const v = (t: string) => parts.find((p) => p.type === t)!.value;
  return `${v('year')}-${v('month')}-${v('day')} ${v('hour')}:${v('minute')}`;
}

const addDays = (iso: string, n: number) => new Date(Date.parse(`${iso}T12:00:00Z`) + n * 86_400_000).toISOString().slice(0, 10);

const action = (scope: Locator, name: string | RegExp) =>
  scope.getByRole('button', { name, exact: typeof name === 'string' }).or(scope.getByRole('link', { name, exact: typeof name === 'string' }))
    .or(scope.getByRole('menuitem', { name, exact: typeof name === 'string' })).first();

// ------------------------------------------------------------------------------------------------ API views

type WoView = { id: string; number: string; status: string; scheduledStart: string | null; rowVersion: number; assignees?: { userId?: string; id?: string }[] };
type Readiness = { overall: string; forced?: boolean; components?: { key: string; state: string; reason?: string | null }[] };
type Counts = { ready: number; planned: number; onHold: number };

async function wo(page: Page, id: string): Promise<WoView> {
  const r = await apiJson<WoView>(page, 'GET', `/api/v1/work-orders/${id}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

async function readiness(page: Page, id: string): Promise<Readiness> {
  const r = await apiJson<Readiness>(page, 'GET', READY(id));
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

async function counts(page: Page, siteId: string): Promise<Counts> {
  const r = await apiJson<{ counts: Counts }>(page, 'GET', `${BACKLOG}?tab=ready&site=${siteId}&siteId=${siteId}&page=1&pageSize=25`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body.counts;
}

async function siteTz(page: Page, siteId: string): Promise<string> {
  const r = await apiJson<{ timeZone: string }>(page, 'GET', `/api/v1/scheduling/sites/${siteId}/time-zone`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body.timeZone;
}

// ------------------------------------------------------------------------------------------------ screens

const scheduleForm = (page: Page) => page.locator('form[data-ww-form="pln-schedule"], form[data-ww-form="pln-schedule-dialog"]').first();
const forceForm = (page: Page) => page.locator('form[data-ww-form="pln-force-ready"]');
const saveOf = (page: Page) => page.locator('[role="dialog"]:visible, main').getByRole('button', { name: SAVE }).last();

async function pickSite(page: Page, name: string): Promise<void> {
  const s = main(page).getByLabel(/^Site/).first();
  if ((await s.count()) && (await s.evaluate((e) => e.tagName)) === 'SELECT') await selectByText(s, new RegExp(esc(name)));
}

const tab = (page: Page, name: RegExp) => main(page).getByRole('tab', { name }).or(main(page).getByRole('button', { name })).first();

/** The backlog row of an order on the current tab, paging with Next (server paged) until it shows. */
async function backlogRow(page: Page, number: string): Promise<Locator> {
  const row = main(page).locator('tbody tr, [role="row"], li').filter({ hasText: number }).first();
  for (let i = 0; i < 40; i++) {
    await page.waitForLoadState('networkidle');
    if (await row.count()) return row;
    const next = main(page).getByRole('button', { name: /^Next( page)?$/ }).first();
    if (!(await next.count()) || !(await next.isEnabled())) break;
    await next.click();
  }
  await expect(row, `the backlog row of ${number}`).toBeVisible();
  return row;
}

async function choosePerson(f: Locator, name: string): Promise<void> {
  const c = f.getByLabel(PERSON).first();
  if ((await c.count()) && (await c.evaluate((e) => e.tagName)) === 'SELECT') {
    await selectByText(c, new RegExp(esc(name)));
    return;
  }
  await f.getByRole('radio', { name: new RegExp(esc(name)) }).first().check();
}

/** The Readiness panel on the work order detail. */
async function readinessPanel(page: Page, id: string): Promise<Locator> {
  await page.goto(`/work-orders/${id}`);
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
  const h = main(page).getByRole('heading', { name: /^Readiness$/ }).first();
  await expect(h, 'the Readiness panel').toBeVisible();
  // builder fix (R6b): the inner locator of `has` is relative to the section, so it is not rooted at main
  return main(page).locator('section, .ww-card, aside, details').filter({ has: page.getByRole('heading', { name: /^Readiness$/ }) }).last();
}

async function openForce(page: Page, panel: Locator): Promise<Locator> {
  const a = action(panel, /^Force ready/).or(action(main(page), /^Force ready/)).first();
  await expect(a, 'Force ready').toBeEnabled();
  await a.click();
  const f = forceForm(page);
  await expect(f).toBeVisible();
  return f;
}

/** My day on /work/my (pressing a My day / Today control when the page has one). */
async function openMyDay(page: Page): Promise<void> {
  await page.goto('/work/my');
  await expect(page.getByRole('heading', { level: 1 })).toContainText(/My (work|day)/);
  const c = action(main(page), /^(My day|Today)$/);
  if (await c.count()) await c.click();
  await page.waitForLoadState('networkidle');
}

// ================================================================================================ 1. chained happy path

test('Run 4 R6b chain: backlog counts -> readiness says Parts not checked -> force ready with a reason -> Ready tab -> Schedule to today -> print week -> CSV with the zone column -> My day as the technician shows the order with its zone', async ({ page, browser }) => {
  test.setTimeout(900_000);
  const net = watch(page);
  net.allow('POST', /\/api\/v1\/scheduling\/work-orders\/[0-9a-f-]{36}\/schedule$/, [409]);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const north = await firstSite(page);
  const tz = await siteTz(page, north.id);
  const toni = await userId(page, TECH.name);
  const a = await order(page, `E2E R6b seal ${stamp}`, toni, 3);
  const now = localParts(tz);
  const today = now.date;
  const startAt = now.hour >= 23 ? '23:30' : `${String(now.hour + 1).padStart(2, '0')}:00`;
  const weekStart = addDays(today, -now.weekday);
  const before = await counts(page, north.id);

  // ---- PLN-05-AC1: the tabs carry the server's counts ----
  await page.goto('/scheduling/backlog');
  await expect(page.getByRole('heading', { level: 1 })).toContainText('Backlog');
  await pickSite(page, north.name);
  await page.waitForLoadState('networkidle');
  await expect(tab(page, /^Ready/)).toContainText(String(before.ready));
  await expect(tab(page, /^Planned/)).toContainText(String(before.planned));
  await expect(tab(page, /^On hold/)).toBeVisible();
  net.check('Backlog (counts)');

  // ---- PLN-06-AC2 and force ready (K121) on the work order detail ----
  const r0 = await readiness(page, a.id);
  expect(r0.overall, 'a fresh order is not ready (parts unknown)').not.toBe('ready');
  let panel = await readinessPanel(page, a.id);
  // Run 7 (disclosed amendment, tightened in fix round 2 item 24): since Run 6 CO-R6-2 an order with no part lines reads exactly
  // "No parts on this order" (not applicable). The order is still not ready (checklist).
  await expect(panel.getByText('No parts on this order', { exact: true }), 'the parts line reads exactly No parts on this order').toBeVisible();
  await expect(panel).toContainText(/Not ready|Needs attention|Blocked/);
  const why = `E2E: parts staged at the line ${stamp}`;
  const f = await openForce(page, panel);
  await f.getByLabel(/^Reason/).first().fill(why);
  await f.getByRole('button', { name: FORCE_SUBMIT }).last().click();
  await expect.poll(async () => (await readiness(page, a.id)).forced, { message: 'readiness forced' }).toBe(true);
  expect((await readiness(page, a.id)).overall, 'forced ready').toBe('ready');
  panel = await readinessPanel(page, a.id);
  await expect(panel).toContainText(/forced/i);
  net.check('Work order readiness (force ready)');

  // ---- PLN-05: the forced order is under Ready; Schedule to... from its row ----
  await expect.poll(async () => (await counts(page, north.id)).ready, { message: 'one more Ready order' }).toBe(before.ready + 1);
  const after = await counts(page, north.id);
  await page.goto('/scheduling/backlog');
  await expect(page.getByRole('heading', { level: 1 })).toContainText('Backlog');
  await pickSite(page, north.name);
  await tab(page, /^Ready/).click();
  await expect(tab(page, /^Ready/)).toContainText(String(after.ready));
  const row = await backlogRow(page, a.number);
  await expect(row.getByText(/^Ready$/).first(), 'the Ready chip').toBeVisible();
  await action(row, /^Schedule to/).click();
  const sf = scheduleForm(page);
  await expect(sf).toBeVisible();
  await choosePerson(sf, TECH.name);
  await sf.getByLabel(/^Date/).first().fill(today);
  await sf.getByLabel(/^Start/).first().fill(startAt);
  await page.waitForLoadState('networkidle');
  await saveOf(page).click();
  const confirm = page.getByRole('button', { name: /^(Schedule anyway|Confirm|Yes|Yes, schedule|Continue|Save anyway)$/ }).last();
  await expect.poll(async () => (await wo(page, a.id)).status === 'scheduled' || (await confirm.isVisible()), { message: 'scheduled (or a confirmation asked)' }).toBe(true);
  if ((await wo(page, a.id)).status !== 'scheduled') await confirm.click();
  await expect.poll(async () => (await wo(page, a.id)).status, { message: 'order A is Scheduled' }).toBe('scheduled');
  const va = await wo(page, a.id);
  expect(localOf(va.scheduledStart!, tz), 'today at the chosen time, site-local').toBe(`${today} ${startAt}`);
  expect((va.assignees ?? []).some((x) => x.userId === toni || x.id === toni), 'assigned to Toni').toBe(true);
  net.check('Backlog (Schedule to)');

  // ---- PLN-11-AC5 and AC1: print the week; the CSV ----
  await page.goto('/scheduling/print');
  await expect(page.getByRole('heading', { level: 1 })).toContainText(/Print/);
  await pickSite(page, north.name);
  const wk = main(page).getByLabel(/^(Week starting|Week|Date)/).and(page.locator('input')).first();
  await wk.fill(weekStart);
  await wk.press('Enter').catch(() => undefined);
  await page.waitForLoadState('networkidle');
  await expect(main(page)).toContainText(ZONE(tz));
  const dl = page.waitForEvent('download');
  await action(main(page), /^(Download CSV|Export CSV)$/).click();
  const file = await dl;
  expect(file.suggestedFilename(), 'a .csv file').toMatch(/\.csv$/i);
  const csv = readFileSync((await file.path())!, 'utf8').replace(/^﻿/, '');
  const header = csv.split(/\r?\n/)[0];
  expect(header, 'a zone column').toMatch(/zone|tz/i);
  expect(header, 'a UTC column').toMatch(/utc/i);
  expect(csv, 'the scheduled order is a visible row of the week').toContain(a.number);
  net.check('Print and CSV');

  // ---- PLN-07-AC1: My day as the seeded technician ----
  const { ctx, page: tp } = await as(browser, TECH);
  try {
    const tnet = watch(tp);
    await openMyDay(tp);
    // builder fix (R6b): My day sits above the Run 3 "Assigned to me" list, which lists the same order without a start time, so the first match is My day's row
    const mine = main(tp).locator('li, tbody tr, .ww-card, .ww-mw-row, article').filter({ hasText: a.number }).first();
    await expect(mine, 'order A in My day').toBeVisible();
    await expect(mine, 'the start time').toContainText(new RegExp(`\\b0?${Number(startAt.slice(0, 2))}:${startAt.slice(3)}\\b`));
    await expect(mine, 'the zone beside the time').toContainText(ZONE(tz));
    tnet.check('My day (technician)');
  } finally {
    await ctx.close();
  }
});

// ================================================================================================ negative (not in the watch-run)

test('negative PLN-06 force ready: without a reason it is refused at the field and the order stays not forced', async ({ page }) => {
  test.setTimeout(300_000);
  const net = watch(page);
  net.allow('POST', /\/api\/v1\/scheduling\/work-orders\/[0-9a-f-]{36}\/readiness\/force$/, [400, 422]);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const toni = await userId(page, TECH.name);
  const o = await order(page, `E2E R6b neg ${stamp}`, toni, 1);
  const panel = await readinessPanel(page, o.id);
  const f = await openForce(page, panel);
  await f.getByRole('button', { name: FORCE_SUBMIT }).last().click();
  await expect(page.locator('[role="dialog"]:visible, main').locator('.ww-error, [role="alert"]').filter({ hasText: /reason/i }).first()).toBeVisible();
  const r = await readiness(page, o.id);
  expect(r.forced ?? false, 'not forced').toBe(false);
  expect(r.overall, 'still not ready').not.toBe('ready');
  net.check('Force ready (negative)');
});

// ================================================================================================ @phone

test('@phone PLN-07-AC5 at 320 px: My day fits without sideways scroll and its controls are at least 44 px', async ({ browser }) => {
  test.setTimeout(300_000);
  const { ctx, page } = await as(browser, TECH, 320);
  try {
    const net = watch(page);
    await openMyDay(page);
    await expect(main(page)).toContainText(/My (work|day)/);
    await fitsWidth(page, 'My day at 320 px');
    await tapTargets(page, 'My day at 320 px');
    const list = await apiJson<unknown>(page, 'GET', '/api/v1/scheduling/my-day?order=time');
    expect(list.status, 'My day API for the technician').toBe(200);
    const first = items<{ number?: string }>(list.body)[0];
    if (first?.number) await expect(main(page)).toContainText(first.number);
    net.check('My day (phone)');
  } finally {
    await ctx.close();
  }
});
