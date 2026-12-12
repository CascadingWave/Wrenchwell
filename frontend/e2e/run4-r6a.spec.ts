import { Locator, Page, expect, test } from '@playwright/test';
import { randomBytes } from 'node:crypto';
import { signIn, answeredOk } from './support';
import { apiJson } from './support-r2a';
import { firstSite, fitsWidth, items, selectByText } from './support-r2b';
import { ADMIN, as, main, userId } from './support-r4b';
import { order } from './support-r5a';
import { invited } from './support-r6b';

// Run 4 round R6a (planning: schedule board, Schedule-to dialog, availability, frozen week) on the live stack, seeded organization acme, as
// the seeded administrator Avery Admin. A Technician is invited once per run (support-r6b.invited) so the working-hours template and the
// leave day belong to a fresh person (working hours never overlap for one person and site: a fixed seeded person would collide on rerun).
// Orders are API set-up (support-r5a.order: Approved, unscheduled, on CWP-01 at North Plant, estimate 3 h).
// Items: PLN-01 (AC2 keyboard path: tray card focused, Enter, dialog, Save -> the card on the grid; AC5 @phone per-day list), PLN-02 (AC2 a
// later move needs a reason; AC5 history lists both rows), PLN-03 (working hours and leave through the availability screen; AC2 a schedule onto
// the leave day asks for confirmation), PLN-04 (AC5 a site without a freeze rule: the screen says so).
//   1. chained happy path (RV watch-run, one browser session): board (site North Plant) -> the tray card of order A, focused, Enter ->
//      pln-schedule: the invited Technician, D1 (a weekday 3+ days ahead, site-local), 08:00, duration from the estimate -> Save -> the card is
//      on the grid in D1's week (out-of-band: Scheduled, start = D1 08:00 site-local, the Technician assigned, one history row moveKind dialog)
//      -> Schedule to... on the card -> D2 (the next weekday) -> Reason appears -> reason given -> Save (out-of-band: start on D2, two history
//      rows, the second with the reason) -> the dialog route lists both rows -> Availability: Mon-Fri 07:00-15:30 for the Technician (pln-hours)
//      and a leave day D3 (pln-leave) (out-of-band: one working_hours entry and one leave entry, active) -> order B through the dialog onto D3
//      for the Technician -> "on leave" shown -> confirm -> saved (out-of-band: Scheduled on D3; the history guards hold leave_overlap_confirmed)
//      -> Frozen week (North Plant): "No freeze rule is set for this site".
//   Every page counts failed requests; the count must be 0, except the expected 409 schedule_confirm_required of the leave step.
// Negative (second category, excluded from the RV watch-run): an order scheduled through the API on D1; a later move in the dialog without a
//   reason is refused at the field; out-of-band the start and the history are unchanged.
// @phone (Pixel 7 at 320 px): the board is a per-day list (no grid cells), fits without sideways scroll, no drag, Schedule to... offered.
// Drag: not driven here. The board uses @angular/cdk/drag-drop; cdk drops depend on pointer-geometry hit tests of the live layout, which
//   Playwright mouse moves reproduce only flakily on a CSS grid whose cells are not known before the build; the drag is covered by the vitest
//   (pln-r6a.spec.ts) and the keyboard path here calls the same command (spec 7.4).
// Selectors: design/ui-spec/scr-pln-board.html ("Schedule board", radios Day/Week/Month and People/Crews/Locations, "Site", "Week starting",
// "Schedule to..."), scr-pln-schedule-dialog.html ("Schedule to (person)", "Date", "Start time", "Estimated hours", "Reason", "Schedule"),
// scr-pln-availability.html ("Person", "Save hours", "From", "To", "Type", "Save leave"), scr-pln-freeze.html; brief: forms pln-schedule,
// pln-hours, pln-leave, pln-thaw (mockup keys pln-schedule-dialog, pln-availability-hours, pln-availability-leave accepted), routes /scheduling/...
// QA assumptions (one line each): the board's tray card is focusable (tabindex) and Enter opens the dialog; the board's date navigator is a
// date input ("Week starting" / "Date") or Previous / Next buttons; the hours form has a row (or labelled inputs) per weekday with a start and
// an end time; the dialog's people include the invited Technician (active users); POST /scheduling/work-orders/{id}/schedule and the
// schedule-history route answer as K102 (history: an array or { items }); GET /scheduling/availability?userId= answers an array or { items }.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const SCHED = (id: string) => `/api/v1/scheduling/work-orders/${id}/schedule`;
const HISTORY = (id: string) => `/api/v1/scheduling/work-orders/${id}/schedule-history`;
const AVAIL = '/api/v1/scheduling/availability';
const PERSON = /^(Schedule to|Person|Assignee|Person or crew)/;
const SAVE = /^(Save|Schedule|Schedule as break-in)$/;

function uuidV7(): string {
  const b = randomBytes(16);
  const ms = BigInt(Date.now());
  for (let i = 0; i < 6; i++) b[i] = Number((ms >> BigInt(8 * (5 - i))) & 0xffn);
  b[6] = (b[6] & 0x0f) | 0x70;
  b[8] = (b[8] & 0x3f) | 0x80;
  const h = b.toString('hex');
  return `${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`;
}

type Failure = { url: string; status: number; method: string };

function watch(page: Page) {
  const failures: Failure[] = [];
  const allowed: { method: string; path: RegExp; status: number[] }[] = [];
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

function dateShown(iso: string): RegExp {
  const [y, m, d] = iso.split('-').map(Number);
  const mon = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'][m - 1];
  return new RegExp(`${iso}|\\b${d} ${mon}( ${y})?\\b|\\b${mon} ${d}\\b|\\b${String(m).padStart(2, '0')}-${String(d).padStart(2, '0')}\\b`);
}

function localDate(tz: string, days = 0): string {
  const parts = new Intl.DateTimeFormat('en-CA', { timeZone: tz, year: 'numeric', month: '2-digit', day: '2-digit' }).formatToParts(new Date(Date.now() + days * 86_400_000));
  const v = (t: string) => parts.find((p) => p.type === t)!.value;
  return `${v('year')}-${v('month')}-${v('day')}`;
}

/** An instant as 'YYYY-MM-DD HH:mm' in the zone. */
function localOf(instant: string, tz: string): string {
  const parts = new Intl.DateTimeFormat('en-CA', { timeZone: tz, year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' })
    .formatToParts(new Date(instant));
  const v = (t: string) => parts.find((p) => p.type === t)!.value;
  return `${v('year')}-${v('month')}-${v('day')} ${v('hour')}:${v('minute')}`;
}

const isWeekday = (iso: string) => ![0, 6].includes(new Date(`${iso}T12:00:00Z`).getUTCDay());
const addDays = (iso: string, n: number) => new Date(Date.parse(`${iso}T12:00:00Z`) + n * 86_400_000).toISOString().slice(0, 10);

/** The first weekday on or after `from` (a local date). */
function weekdayFrom(from: string): string {
  let d = from;
  while (!isWeekday(d)) d = addDays(d, 1);
  return d;
}

const action = (scope: Locator, name: string | RegExp) =>
  scope.getByRole('button', { name, exact: typeof name === 'string' }).or(scope.getByRole('link', { name, exact: typeof name === 'string' }))
    .or(scope.getByRole('menuitem', { name, exact: typeof name === 'string' })).first();

// ------------------------------------------------------------------------------------------------ API views

type WoView = { id: string; number: string; status: string; scheduledStart: string | null; scheduledEnd: string | null; rowVersion: number; siteId: string;
  siteTimeZone?: string; assignees?: { userId?: string; id?: string }[] };
type Hist = { outcome?: string; moveKind?: string; reasonText?: string | null; reasonCode?: string | null; reason?: string | null; guards?: string[] | null;
  toStart?: string | null };
type Avail = { id: string; userId: string; kind: string; state: string; startsLocal?: string | null; effectiveFrom?: string | null };

async function wo(page: Page, id: string): Promise<WoView> {
  const r = await apiJson<WoView>(page, 'GET', `/api/v1/work-orders/${id}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

async function history(page: Page, id: string): Promise<Hist[]> {
  const r = await apiJson<unknown>(page, 'GET', HISTORY(id));
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return Array.isArray(r.body) ? (r.body as Hist[]) : items<Hist>(r.body);
}

async function availability(page: Page, uid: string): Promise<Avail[]> {
  const r = await apiJson<unknown>(page, 'GET', `${AVAIL}?userId=${uid}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return (Array.isArray(r.body) ? (r.body as Avail[]) : items<Avail>(r.body)).filter((a) => a.userId === uid);
}

const assigned = (v: WoView, uid: string) => (v.assignees ?? []).some((a) => a.userId === uid || a.id === uid);

async function siteTz(page: Page, siteId: string): Promise<string> {
  const r = await apiJson<{ timeZone: string }>(page, 'GET', `/api/v1/scheduling/sites/${siteId}/time-zone`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body.timeZone;
}

/** Schedules through the API (set-up for the negative): K102 body, moveKind dialog. */
async function scheduleViaApi(page: Page, id: string, assignee: string, start: string): Promise<void> {
  const v = await wo(page, id);
  const r = await apiJson(page, 'POST', SCHED(id), { clientOperationId: uuidV7(), assigneeUserId: assignee, assigneeTeamId: null, start, durationHours: 1,
    reason: null, reasonText: null, confirm: [], notifyAssignee: false, rowVersion: v.rowVersion, moveKind: 'dialog' });
  expect(r.status, JSON.stringify(r.body)).toBeLessThan(300);
}

/** The instant of a site-local date and time (via the zone's offset at that moment). */
function instantOf(iso: string, hhmm: string, tz: string): string {
  const guess = Date.parse(`${iso}T${hhmm}:00Z`);
  for (const offset of [-12, -11, -10, -9, -8, -7, -6, -5, -4, -3, -2, -1, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14]) {
    const at = new Date(guess - offset * 3_600_000).toISOString();
    if (localOf(at, tz) === `${iso} ${hhmm}`) return at;
  }
  throw new Error(`no instant for ${iso} ${hhmm} in ${tz}`);
}

// ------------------------------------------------------------------------------------------------ screens

const scheduleForm = (page: Page) => page.locator('form[data-ww-form="pln-schedule"], form[data-ww-form="pln-schedule-dialog"]').first();
const hoursForm = (page: Page) => page.locator('form[data-ww-form="pln-hours"], form[data-ww-form="pln-availability-hours"]').first();
const leaveForm = (page: Page) => page.locator('form[data-ww-form="pln-leave"], form[data-ww-form="pln-availability-leave"]').first();
const saveOf = (page: Page) => page.locator('[role="dialog"], main').getByRole('button', { name: SAVE }).last();
const reasonOf = (f: Locator) => f.page().locator('[role="dialog"], main').getByLabel(/^Reason/);

async function pickSite(page: Page, name: string): Promise<void> {
  const s = main(page).getByLabel(/^Site/).first();
  if ((await s.count()) && (await s.evaluate((e) => e.tagName)) === 'SELECT') await selectByText(s, new RegExp(esc(name)));
}

/** Shows the board week holding the local date (a date input, else Next up to 4 times). */
async function showWeekOf(page: Page, iso: string): Promise<void> {
  const input = main(page).getByLabel(/^(Week starting|Date|Go to date|Week of)/).and(page.locator('input')).first();
  if (await input.count()) {
    await input.fill(iso);
    await input.press('Enter').catch(() => undefined);
  } else {
    for (let i = 0; i < 4 && !dateShown(iso).test((await main(page).textContent()) ?? ''); i++) await action(main(page), /^Next( week)?$/).click();
  }
  await expect(main(page)).toContainText(dateShown(iso));
}

async function choosePerson(f: Locator, name: string): Promise<void> {
  const c = f.getByLabel(PERSON).first();
  if ((await c.count()) && (await c.evaluate((e) => e.tagName)) === 'SELECT') {
    await selectByText(c, new RegExp(esc(name)));
    return;
  }
  await f.getByRole('radio', { name: new RegExp(esc(name)) }).first().check();
}

async function fillSlot(page: Page, f: Locator, person: string, iso: string, hhmm = '08:00'): Promise<void> {
  await choosePerson(f, person);
  await f.getByLabel(/^Date/).first().fill(iso);
  await f.getByLabel(/^Start/).first().fill(hhmm);
  await page.waitForLoadState('networkidle');
}

async function giveReason(f: Locator, words: string): Promise<void> {
  const r = reasonOf(f);
  for (let i = 0; i < (await r.count()); i++) {
    const c = r.nth(i);
    if ((await c.evaluate((e) => e.tagName)) === 'SELECT') {
      const v = await c.locator('option').evaluateAll((os) => os.map((o) => (o as HTMLOptionElement).value).filter(Boolean));
      await c.selectOption(v[0]);
    } else await c.fill(words);
  }
}

/** After Save: confirms the guard when asked (a checkbox then Save, or a confirm button) and waits until the order is scheduled on `iso`. */
async function confirmUntilScheduled(page: Page, id: string, iso: string, tz: string): Promise<void> {
  const box = page.locator('[role="dialog"], main').getByRole('checkbox', { name: /anyway|leave|confirm/i }).first();
  const btn = page.getByRole('button', { name: /^(Schedule anyway|Confirm|Yes|Yes, schedule|Continue|Save anyway)$/ }).last();
  await expect.poll(async () => (await box.isVisible()) || (await btn.isVisible()) || localOf((await wo(page, id)).scheduledStart ?? '1970-01-01T00:00:00Z', tz).startsWith(iso),
    { message: 'a confirmation is asked (or the order is already scheduled)', timeout: 15_000 }).toBe(true);
  if (await box.isVisible()) {
    await box.check();
    await saveOf(page).click();
  } else if (await btn.isVisible()) await btn.click();
  await expect.poll(async () => localOf((await wo(page, id)).scheduledStart ?? '1970-01-01T00:00:00Z', tz).slice(0, 10), { message: `scheduled on ${iso}` }).toBe(iso);
}

async function timeRow(f: Locator, day: string): Promise<{ start: Locator; end: Locator }> {
  const start = f.getByLabel(new RegExp(`${day}.*(start|from)`, 'i'));
  if (await start.count()) return { start: start.first(), end: f.getByLabel(new RegExp(`${day}.*(end|to|until)`, 'i')).first() };
  const row = f.locator('tr, fieldset, li, [role="group"], [role="row"]').filter({ hasText: day }).first();
  const box = row.getByRole('checkbox');
  if ((await box.count()) && !(await box.first().isChecked())) await box.first().check();
  const times = row.locator('input[type="time"], input:not([type="checkbox"]):not([type="radio"]):not([type="hidden"])');
  return { start: times.nth(0), end: times.nth(1) };
}

// ================================================================================================ 1. chained happy path

test('Run 4 R6a chain: board -> keyboard path schedules a tray order -> card on the grid -> later move needs a reason -> history shows both -> working hours and a leave day -> scheduling onto the leave day asks for confirmation -> frozen week says no rule', async ({ page, browser }) => {
  test.setTimeout(900_000);
  const net = watch(page);
  net.allow('POST', /\/api\/v1\/scheduling\/work-orders\/[0-9a-f-]{36}\/schedule$/, [409]);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const north = await firstSite(page);
  const tz = await siteTz(page, north.id);
  const tia = await invited(page, browser, 'Technician', stamp, 'Tia Tech');
  const tiaId = await userId(page, tia.name);
  const toni = await userId(page, 'Toni Tech');
  const a = await order(page, `E2E R6a seal ${stamp}`, toni, 3);
  const b = await order(page, `E2E R6a belt ${stamp}`, toni, 2);
  const d1 = weekdayFrom(localDate(tz, 3));
  const d2 = weekdayFrom(addDays(d1, 1));
  const d3 = weekdayFrom(addDays(d2, 1));
  expect((await wo(page, a.id)).scheduledStart, 'order A starts unscheduled').toBeNull();

  // ---- PLN-01-AC2: the keyboard path from the tray ----
  await page.goto('/scheduling/board');
  await expect(page.getByRole('heading', { level: 1 })).toContainText('Schedule board');
  await pickSite(page, north.name);
  await expect(main(page)).toContainText(tz);
  await expect(main(page)).toContainText(/Unscheduled/i);
  const trayCard = main(page).locator('[tabindex]').filter({ hasText: a.number }).last();
  await expect(trayCard).toBeVisible();
  await trayCard.focus();
  await page.keyboard.press('Enter');
  let f = scheduleForm(page);
  await expect(f).toBeVisible();
  await expect(f.getByLabel(/^(Duration|Estimated hours|Hours)/).first()).toHaveValue(/^3(\.0+)?$/);
  await fillSlot(page, f, tia.name, d1);
  await expect(reasonOf(f), 'a first scheduling asks no reason').toHaveCount(0);
  await saveOf(page).click();
  await expect.poll(async () => (await wo(page, a.id)).status, { message: 'order A is Scheduled' }).toBe('scheduled');
  let va = await wo(page, a.id);
  expect(localOf(va.scheduledStart!, tz), 'start = D1 08:00 site-local').toBe(`${d1} 08:00`);
  expect(Date.parse(va.scheduledEnd!) - Date.parse(va.scheduledStart!), 'scheduled end = start + 3 h').toBe(3 * 3_600_000);
  expect(assigned(va, tiaId), 'assigned to the Technician').toBe(true);
  let h = await history(page, a.id);
  expect(h.length, 'one schedule_change row').toBe(1);
  expect(h[0].moveKind).toBe('dialog');
  await page.goto('/scheduling/board');
  await expect(page.getByRole('heading', { level: 1 })).toContainText('Schedule board'); // Developer fix (R6a E2E): wait for the screen before the count()-based site and date helpers
  await pickSite(page, north.name);
  await showWeekOf(page, d1);
  const gridCard = main(page).locator('[role="gridcell"], [role="cell"]').filter({ hasText: a.number }).first();
  await expect(gridCard, 'the card is on the grid').toBeVisible();
  await expect(main(page).locator('[role="gridcell"], [role="cell"]').filter({ hasText: tia.name }).or(main(page).getByText(tia.name)).first()).toBeVisible();
  net.check('Schedule board (keyboard path)');

  // ---- PLN-02-AC2: a later move through the dialog needs a reason ----
  let moveAction = action(gridCard, /^Schedule to/);
  if (!(await moveAction.count())) {
    await gridCard.locator('[aria-haspopup]').first().click();
    moveAction = action(page.locator('body'), /^Schedule to/);
  }
  await moveAction.click();
  f = scheduleForm(page);
  await expect(f).toBeVisible();
  await f.getByLabel(/^Date/).first().fill(d2);
  await page.waitForLoadState('networkidle');
  await expect(reasonOf(f).first(), 'the reason appears for a later move').toBeVisible();
  const reason = `E2E: seal kit arrives late ${stamp}`;
  await giveReason(f, reason);
  await saveOf(page).click();
  await expect.poll(async () => localOf((await wo(page, a.id)).scheduledStart ?? '1970-01-01T00:00:00Z', tz), { message: 'moved to D2 08:00' }).toBe(`${d2} 08:00`);
  h = await history(page, a.id);
  expect(h.length, 'two schedule_change rows').toBe(2);
  expect(h.some((x) => `${x.reasonText ?? ''}${x.reason ?? ''}${x.reasonCode ?? ''}`.length > 0), 'the later move carries its reason').toBe(true);
  net.check('Schedule-to dialog (later move with a reason)');

  // ---- PLN-02-AC5: the history panel lists both rows ----
  await page.goto(`/scheduling/schedule/${a.id}`);
  await expect(scheduleForm(page)).toBeVisible();
  await expect(main(page)).toContainText(/History/i);
  const rows = main(page).locator('tbody tr, li').filter({ hasText: ADMIN.name });
  await expect.poll(async () => rows.count(), { message: 'two history rows by Avery Admin' }).toBeGreaterThanOrEqual(2);
  if (h.some((x) => (x.reasonText ?? '') === reason)) await expect(main(page)).toContainText(reason);
  net.check('Schedule-to dialog (history)');

  // ---- PLN-03: working hours and a leave day for the Technician ----
  await page.goto('/scheduling/availability');
  await expect(page.getByRole('heading', { level: 1 })).toContainText('Availability');
  const top = main(page).getByLabel(/^Person/).first();
  if ((await top.count()) && (await top.evaluate((e) => e.tagName)) === 'SELECT') await selectByText(top, new RegExp(esc(tia.name)));
  const hf = hoursForm(page);
  await expect(hf).toBeVisible();
  const hp = hf.getByLabel(/^Person/);
  if ((await hp.count()) && (await hp.first().evaluate((e) => e.tagName)) === 'SELECT') await selectByText(hp.first(), new RegExp(esc(tia.name)));
  const eff = hf.getByLabel(/^Effective from/);
  if (await eff.count()) await eff.first().fill(localDate(tz));
  for (const day of ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday']) {
    const r = await timeRow(hf, day);
    await r.start.fill('07:00');
    await r.end.fill('15:30');
  }
  await hf.getByRole('button', { name: /^(Save hours|Save)$/ }).last().click();
  await expect.poll(async () => (await availability(page, tiaId)).filter((x) => x.kind === 'working_hours' && x.state === 'active').length,
    { message: 'one active working-hours template' }).toBe(1);
  const lf = leaveForm(page);
  await expect(lf).toBeVisible();
  const lp = lf.getByLabel(/^Person/);
  if ((await lp.count()) && (await lp.first().evaluate((e) => e.tagName)) === 'SELECT') await selectByText(lp.first(), new RegExp(esc(tia.name)));
  await lf.getByLabel(/^(From|Start)/).first().fill(d3);
  await lf.getByLabel(/^(To|End)/).first().fill(d3);
  const type = lf.getByLabel(/^(Type|Leave type)/).first();
  if ((await type.evaluate((e) => e.tagName)) === 'SELECT') await selectByText(type, /Vacation|Annual/i);
  await lf.getByRole('button', { name: /^(Save leave|Add leave|Save)$/ }).last().click();
  await expect.poll(async () => (await availability(page, tiaId)).filter((x) => x.kind === 'leave' && x.state === 'active').length,
    { message: 'one active leave entry' }).toBe(1);
  await expect(main(page).locator('tbody tr, li').filter({ hasText: /Vacation|Annual|leave/i }).filter({ hasText: dateShown(d3) }).first()).toBeVisible();
  net.check('Availability');

  // ---- PLN-03-AC2: scheduling onto the leave day asks for confirmation ----
  await page.goto(`/scheduling/schedule/${b.id}`);
  f = scheduleForm(page);
  await expect(f).toBeVisible();
  await fillSlot(page, f, tia.name, d3);
  // Developer fix (R6a E2E): ':visible' - the shell's hidden View options popover (role dialog) comes before main in the document
  await expect(page.locator('[role="dialog"]:visible, main').first()).toContainText(/on leave/i);
  await saveOf(page).click();
  await confirmUntilScheduled(page, b.id, d3, tz);
  const vb = await wo(page, b.id);
  expect(localOf(vb.scheduledStart!, tz)).toBe(`${d3} 08:00`);
  expect(assigned(vb, tiaId)).toBe(true);
  expect(JSON.stringify(await history(page, b.id)), 'the decision records the leave confirmation').toContain('leave_overlap_confirmed');
  net.check('Schedule-to dialog (leave day)');

  // ---- PLN-04-AC5: no freeze rule at the site ----
  await page.goto('/scheduling/freeze');
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible(); // Developer fix (R6a E2E): wait for the screen before pickSite's count()
  await pickSite(page, north.name);
  await expect(main(page)).toContainText('No freeze rule is set for this site');
  net.check('Frozen week');
  va = await wo(page, a.id);
  expect(localOf(va.scheduledStart!, tz), 'order A unchanged by the later steps').toBe(`${d2} 08:00`);
});

// ================================================================================================ negative (not in the watch-run)

test('negative PLN-02-AC2: a later move without a reason is refused at the field and nothing changes', async ({ page }) => {
  test.setTimeout(300_000);
  const net = watch(page);
  net.allow('POST', /\/api\/v1\/scheduling\/work-orders\/[0-9a-f-]{36}\/schedule$/, [400, 422]);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const north = await firstSite(page);
  const tz = await siteTz(page, north.id);
  const avery = await userId(page, ADMIN.name);
  const o = await order(page, `E2E R6a neg ${stamp}`, avery, 1);
  const d1 = weekdayFrom(localDate(tz, 4));
  const later = weekdayFrom(addDays(d1, 2));
  await scheduleViaApi(page, o.id, avery, instantOf(d1, '09:00', tz));
  const before = await wo(page, o.id);
  const hBefore = await history(page, o.id);
  expect(localOf(before.scheduledStart!, tz)).toBe(`${d1} 09:00`);
  await page.goto(`/scheduling/schedule/${o.id}`);
  const f = scheduleForm(page);
  await expect(f).toBeVisible();
  await f.getByLabel(/^Date/).first().fill(later);
  await page.waitForLoadState('networkidle');
  await expect(reasonOf(f).first()).toBeVisible();
  await saveOf(page).click();
  await expect(page.locator('[role="dialog"], main').locator('.ww-error, [role="alert"]').filter({ hasText: /reason/i }).first()).toBeVisible();
  const after = await wo(page, o.id);
  expect(after.scheduledStart, 'the start is unchanged').toBe(before.scheduledStart);
  expect(after.rowVersion, 'the order is unchanged').toBe(before.rowVersion);
  expect((await history(page, o.id)).filter((x) => (x.outcome ?? 'moved') === 'moved').length, 'no new moved row').toBe(hBefore.filter((x) => (x.outcome ?? 'moved') === 'moved').length);
  net.check('Schedule-to dialog (negative)');
});

// ================================================================================================ @phone

test('@phone PLN-01-AC5 at 320 px: the board is a per-day list with Schedule to... and no drag, without sideways scroll', async ({ browser }) => {
  test.setTimeout(300_000);
  const { ctx, page } = await as(browser, ADMIN, 320);
  try {
    const net = watch(page);
    const north = await firstSite(page);
    const toni = await userId(page, 'Toni Tech');
    await order(page, `E2E R6a phone ${stamp}`, toni, 1);
    await page.goto('/scheduling/board');
    await expect(page.getByRole('heading', { level: 1 })).toContainText('Schedule board');
    await pickSite(page, north.name);
    await page.waitForLoadState('networkidle');
    await expect(main(page).locator('[role="gridcell"]:visible, [role="cell"]:visible'), 'no grid below 760 px').toHaveCount(0);
    await expect(main(page).locator('h2, h3').first()).toBeVisible();
    await expect(main(page).locator('.cdk-drag:not(.cdk-drag-disabled), [draggable="true"]'), 'drag is off').toHaveCount(0);
    await expect(action(main(page), /^Schedule to/), 'the menu action is on').toBeVisible();
    await fitsWidth(page, 'Schedule board at 320 px');
    net.check('Schedule board (phone)');
  } finally {
    await ctx.close();
  }
});
