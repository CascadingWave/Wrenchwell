import { randomBytes } from 'node:crypto';
import { Locator, Page, expect, test } from '@playwright/test';
import { signIn, answeredOk } from './support';
import { apiJson } from './support-r2a';
import { firstSite, fitsWidth, selectByText } from './support-r2b';
import { ADMIN, as, main, userId } from './support-r4b';
import { asPerson, orderOn, supervisor } from './support-r6a';

// Run 4 round R1 on the live stack (scripts/dev/stack.ps1), seeded organization acme: Avery Admin (administrator) does the round;
// a Supervisor/Approver invited once per run (support-r6a.supervisor) is the second person who decides an extension.
// Items: PEN-01 (AC12 Try it, AC13), PMS-21 (AC2-AC6 clock panel), PLN-09 (AC4-AC6 site time zone), PLN-08 (AC1, AC4, AC5 exceptions),
// CO-5 (AC2, AC3 bulk Change due date).
//   1. chained happy path (RV watch-run, one browser session): create a clock template through the form (code unique per run) ->
//      Calculate (Try it) shows the due date, zone and "Not saved. This does not create a clock." and nothing is saved (out-of-band) -> Save
//      template -> Save as new version with a reason (2 versions) -> open a work order, Start clock with that template -> the due date
//      shows with the site zone label -> Request extension (Avery) -> Avery sees Approve disabled with a reason or not at all -> the
//      Supervisor approves -> Extended -> site time zone: Preview (open-clock warning) and Change time zone with a reason on a SECOND
//      site when the seed has one (otherwise North Plant, changed back at the end) -> calendar exceptions: add a 3-day shutdown, listed
//      with the zone label, "No generated orders on these dates", Remove with a reason -> bulk Change due date on two orders: "2
//      changed, 0 not changed", both dates persisted (out-of-band).
//   Every page of the chain counts failed requests (status >= 400, or failed in the browser) other than the expected 4xx of a negative
//   step; the count must be 0.
// Negative (second category, excluded from the RV watch-run): an exception whose end is before its start is refused at the date field
//   and nothing is stored; the bulk Apply stays disabled with a reason without a reason text.
// @phone (320 x 640): the clock panel of an order with a running clock and the calendar exceptions list fit without sideways scroll.
// Selectors: design/ui-spec/scr-clk-template-list.html, scr-clk-template-form.html (forms "clk-template-form", "clk-template-try"),
// scr-clk-wo-panel.html ("Clocks"), scr-pln-site-timezone.html (form "pln-site-timezone", "Change time zone", confirm dialog),
// scr-pln-calendar-exclusions.html ("Site calendar exceptions", form "pln-calendar-exception", "Add exception", "Remove"), scr-wom-bulk;
// Developer ruling R1c (mockups win): "Add template", "Save" (new), "Save as new version" (reason), "Calculate" (or "Try it"), panel
// table "Clocks on this work order" with the CK-C2 buttons ("Start clock", "Request extension", "Approve") under it, "Time zone history"
// table, zone change effective today (K30), exception form Date / To date / Name / Effect / Type, rows "from to to" + "No work
// scheduled"; data-ww-form clk-start, clk-extension, clk-decide, pln-calendar-exception-remove, wom-bulk-due.
// QA assumptions: a zone label is the IANA id or its short name (CST, CT); the create redirects to /clocks/templates/:id; the
// template form's "Extensions allowed" is a count (or a checkbox) and "Extension limit days" a number.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);

/** A version 7 UUID (time-ordered), as the API requires for client ids (Developer fix). */
function uuidV7(): string {
  const b = randomBytes(16);
  const ms = BigInt(Date.now());
  for (let i = 0; i < 6; i++) b[i] = Number((ms >> BigInt(8 * (5 - i))) & 0xffn);
  b[6] = (b[6] & 0x0f) | 0x70;
  b[8] = (b[8] & 0x3f) | 0x80;
  const h = b.toString('hex');
  return `${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`;
}
const NOTICE = 'Not saved. This does not create a clock.';
const NO_AFFECTED = 'No generated orders on these dates';

type Failure = { url: string; status: number; method: string };

/** Counts failed requests on a page; expected statuses of a negative step are allowed by method + path pattern. */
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
    if (/favicon/.test(r.url())) return;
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

function zoneLabel(tz: string, at = new Date()): RegExp {
  const short = new Intl.DateTimeFormat('en-US', { timeZone: tz, timeZoneName: 'short' }).formatToParts(at).find((p) => p.type === 'timeZoneName')?.value ?? tz;
  const generic = /^[A-Z][SD]T$/.test(short) ? `${short[0]}T` : short;
  const esc = (s: string) => s.replace(/[.*+?^${}()|[\]\\/]/g, '\\$&');
  return new RegExp(`${esc(tz)}|\\b${esc(short)}\\b|\\b${esc(generic)}\\b`);
}

function dateShown(iso: string): RegExp {
  const [y, m, d] = iso.split('-').map(Number);
  const mon = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'][m - 1];
  return new RegExp(`${iso}|\\b${d} ${mon} ${y}\\b`);
}

/** The local date (yyyy-MM-dd) and minute (yyyy-MM-ddTHH:mm) in a zone, offset by days. */
function local(tz: string, days = 0, at = Date.now()): { date: string; minute: string } {
  const parts = new Intl.DateTimeFormat('en-CA', { timeZone: tz, year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' })
    .formatToParts(new Date(at + days * 86_400_000));
  const v = (t: string) => parts.find((p) => p.type === t)!.value;
  return { date: `${v('year')}-${v('month')}-${v('day')}`, minute: `${v('year')}-${v('month')}-${v('day')}T${v('hour')}:${v('minute')}` };
}

const addDays = (iso: string, n: number) => new Date(Date.parse(`${iso}T12:00:00Z`) + n * 86_400_000).toISOString().slice(0, 10);

/** Fills a count field or ticks a checkbox, whichever the label names. */
async function setCount(scope: Locator, label: RegExp, value: string): Promise<void> {
  const c = scope.getByLabel(label).first();
  if ((await c.getAttribute('type')) === 'checkbox') await c.check();
  else await c.fill(value);
}

const dialogOr = (page: Page, key: string) => page.locator(`form[data-ww-form="${key}"]`).first();

type ClockPanel = { deadlines: { id: string; templateCode: string; templateName: string; dueLocalDate: string; siteTzId: string; status: string }[] };
type SiteTz = { siteId: string; siteName: string; timeZone: string; rowVersion: number; siteToday?: string };

let template = { id: '', code: `e2e${stamp}`.toLowerCase().slice(0, 20), // Developer fix: codes are lowercase slugs (server ^[a-z][a-z0-9_]{2,59}$)
  name: `E2E repair window ${stamp}` };

// ================================================================================================ 1. chained happy path

test('Run 4 R1 chain: clock template with Try it -> new version -> deadline clock with zone label -> extension decided by another person -> site zone -> calendar shutdown -> bulk due date', async ({ page, browser }) => {
  test.setTimeout(600_000);
  const net = watch(page);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const north = await firstSite(page);
  const northTz = (await apiJson<SiteTz>(page, 'GET', `/api/v1/scheduling/sites/${north.id}/time-zone`)).body.timeZone;
  const today = local(northTz).date;

  // ---- PEN-01: the template list and a new template through the form ----
  await page.goto('/clocks/templates');
  await expect(page.getByRole('heading', { name: 'Clock templates', level: 1 })).toBeVisible();
  await main(page).getByRole('link', { name: 'Add template', exact: true }).or(main(page).getByRole('button', { name: 'Add template', exact: true })).first().click();
  await expect(page).toHaveURL(/\/clocks\/templates\/new$/);
  await expect(page.getByRole('heading', { name: 'Clock template', level: 1 })).toBeVisible();
  const f = page.locator('form[data-ww-form="clk-template-form"]');
  await f.getByLabel(/^Code/).fill(template.code);
  await f.getByLabel(/^Name/).fill(template.name);
  await selectByText(f.getByLabel(/^Kind/), /Duration/i);
  await f.getByLabel(/^Length/).fill('30');
  await selectByText(f.getByLabel(/^Unit/), /^\s*(Calendar )?days\s*$/i);
  const eff = f.getByLabel(/^Effective from/);
  if (!(await eff.inputValue())) await eff.fill(addDays(today, -2));
  await setCount(f, /^Extensions allowed/, '1');
  await f.getByLabel(/^Extension limit days/).fill('120'); // Developer fix: the limit must lie beyond the due date (about day 45) for an extension to be possible
  net.check('Clock template form');

  // ---- PEN-01-AC12: Try it shows the result and saves nothing ----
  const t = page.locator('form[data-ww-form="clk-template-try"]');
  await selectByText(t.getByLabel(/^Site/), new RegExp(north.name));
  await t.getByLabel(/^Start date/).fill(today);
  await t.getByRole('button', { name: /^(Calculate|Try it)$/ }).click();
  const tryPanel = page.locator('.ww-card', { has: t }).or(t).first();
  await expect(tryPanel.getByText(NOTICE)).toBeVisible();
  await expect(tryPanel).toContainText(zoneLabel(northTz));
  await expect(tryPanel).toContainText(/Due/);
  const listed = await apiJson<{ items: { code: string }[] }>(page, 'GET', '/api/v1/clocks/templates?includeRetired=true');
  expect(listed.body.items.some((x) => x.code === template.code), 'Try it saved no template').toBe(false);

  // ---- save, then publish version 2 with a reason (PMS-21-AC5) ----
  await f.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page).toHaveURL(/\/clocks\/templates\/[0-9a-f-]{36}$/);
  template = { ...template, id: page.url().split('/').pop()! };
  const saved = await apiJson<{ code: string; current: { version: number } }>(page, 'GET', `/api/v1/clocks/templates/${template.id}`);
  expect(saved.status).toBe(200);
  expect(saved.body.code).toBe(template.code);
  expect(saved.body.current.version).toBe(1);

  await page.locator('form[data-ww-form="clk-template-form"]').getByLabel(/^Length/).fill('45');
  await page.getByRole('button', { name: 'Save as new version', exact: true }).click();
  await page.getByLabel(/^Reason/).last().fill(`E2E longer window ${stamp}`);
  await page.getByRole('button', { name: /^(Save( as new version)?|Publish)$/ }).last().click();
  const versions = main(page).getByRole('table').filter({ has: page.getByRole('columnheader', { name: /^Version/ }) }).first();
  await expect(versions.locator('tbody tr')).toHaveCount(2);
  await expect(versions).toContainText(`E2E longer window ${stamp}`);
  expect((await apiJson<{ current: { version: number } }>(page, 'GET', `/api/v1/clocks/templates/${template.id}`)).body.current.version).toBe(2);
  net.check('Clock template saved and versioned');

  // ---- PMS-21: start a deadline clock on a work order; the due date carries the site zone label ----
  const adminId = await userId(page, ADMIN.name);
  const order = await orderOn(page, `E2E R1 clock ${stamp}`, adminId);
  await page.goto(`/work-orders/${order.id}`);
  const panel = main(page).locator('section, .ww-card').filter({ has: page.getByRole('heading', { name: 'Clocks', exact: true }) }).first();
  await expect(panel).toBeVisible();
  await panel.getByRole('button', { name: 'Add clock', exact: true }).click(); // Developer rename: a /^Start/ button on the detail page is the order's Start (Run 3 WOM-04)
  const start = dialogOr(page, 'clk-start');
  await selectByText(start.getByLabel(/^Template/), new RegExp(template.name));
  // Developer fix: the start is left empty (the server uses now); a time before the order's creation is refused by design
  await start.getByRole('button', { name: /^Add clock$/ }).last().click();
  await expect(panel).toContainText(template.name);
  const clocks = await apiJson<ClockPanel>(page, 'GET', `/api/v1/work-orders/${order.id}/clocks`);
  const clock = clocks.body.deadlines.find((d) => d.templateCode === template.code);
  expect(clock, 'the clock is stored').toBeTruthy();
  const table = panel.getByRole('table', { name: 'Clocks on this work order' });
  await expect(table).toBeVisible();
  const line = table.locator('tbody tr').filter({ hasText: template.name }).last();
  await expect(line).toContainText(dateShown(clock!.dueLocalDate));
  // the zone label sits in the Due header or in the cell (mockup: "Due (NG1, America/Chicago)")
  await expect(table.locator('thead').or(line).filter({ hasText: zoneLabel(clock!.siteTzId) }).first()).toBeVisible();
  await expect(line).toContainText(/Running/);

  // ---- PMS-21-AC3: Avery requests an extension; the requester cannot approve; the Supervisor approves ----
  // CK-C2 buttons sit in a row-actions area under the table (Developer ruling R1c-2); a row button is used when there is one
  await line.getByRole('button', { name: 'Request extension', exact: true }).or(panel.getByRole('button', { name: 'Request extension', exact: true })).first().click();
  const ext = dialogOr(page, 'clk-extension');
  const pick = ext.getByLabel(/^Clock/);
  if (await pick.count()) await selectByText(pick, new RegExp(template.name));
  const newDue = addDays(clock!.dueLocalDate, 5);
  await ext.getByLabel(/^New due date/).fill(newDue);
  await ext.getByLabel(/^Reason/).fill(`E2E parts on order ${stamp}`);
  await ext.getByRole('button', { name: /Request|Send|Save/ }).last().click();
  await expect(panel).toContainText(`E2E parts on order ${stamp}`);
  const ownApprove = panel.getByRole('button', { name: 'Approve', exact: true });
  if (await ownApprove.count()) {
    await expect(ownApprove.first(), 'the requester cannot approve their own request').toBeDisabled();
    const why = await ownApprove.first().getAttribute('aria-describedby');
    expect(why, 'Approve names its reason').toBeTruthy();
    await expect(page.locator(`[id="${why!.split(' ')[0]}"]`)).not.toHaveText('');
  }
  net.check('Work order clock panel (Avery)');

  const sup = await supervisor(page, browser, stamp);
  const s = await asPerson(browser, sup);
  try {
    const supNet = watch(s.page);
    await s.page.goto(`/work-orders/${order.id}`);
    const sPanel = main(s.page).locator('section, .ww-card').filter({ has: s.page.getByRole('heading', { name: 'Clocks', exact: true }) }).first();
    const sLine = sPanel.getByRole('table', { name: 'Clocks on this work order' }).locator('tbody tr').filter({ hasText: template.name }).last();
    await sLine.getByRole('button', { name: 'Approve', exact: true }).or(sPanel.getByRole('button', { name: 'Approve', exact: true })).first().click();
    const decide = dialogOr(s.page, 'clk-decide');
    // Developer fix (R2 full-run flake): wait for the dialog's Reason field and the decide response before reading the panel
    const reason = decide.getByLabel(/^Reason/);
    await expect(reason).toBeVisible();
    await reason.fill('Vendor date confirmed');
    const decided = s.page.waitForResponse((r) => r.url().includes('/decide') && r.request().method() === 'POST');
    await decide.getByRole('button', { name: /^Approve/ }).last().click();
    expect((await decided).status()).toBe(200);
    await expect(sLine).toContainText(/Extended/);
    await expect(sLine).toContainText(dateShown(newDue));
    supNet.check('Work order clock panel (Supervisor)');
  } finally {
    await s.ctx.close();
  }
  const after = (await apiJson<ClockPanel>(page, 'GET', `/api/v1/work-orders/${order.id}/clocks`)).body.deadlines.find((d) => d.id === clock!.id)!;
  expect(after.status).toBe('extended');
  expect(after.dueLocalDate).toBe(newDue);

  // ---- PLN-09-AC4: site time zone on a second site (or North Plant, changed back) ----
  const sites = await apiJson<{ id: string; name: string; status?: string }[]>(page, 'GET', '/api/v1/sites');
  const second = sites.body.find((x) => x.name !== north.name && (x.status ?? 'active') === 'active');
  const target = second ?? north;
  const before = (await apiJson<SiteTz>(page, 'GET', `/api/v1/scheduling/sites/${target.id}/time-zone`)).body;
  const newZone = before.timeZone === 'America/Denver' ? 'America/Phoenix' : 'America/Denver';
  try {
    await page.goto(`/sites/${target.id}/time-zone`);
    await expect(page.getByRole('heading', { name: 'Site time zone', level: 1 })).toBeVisible();
    await expect(main(page)).toContainText(before.timeZone);
    const z = page.locator('form[data-ww-form="pln-site-timezone"]');
    const sitePick = z.getByLabel(/^Site/);
    if (await sitePick.count()) await selectByText(sitePick, new RegExp(target.name));
    await z.getByLabel(/^New time zone/).selectOption(newZone);
    // fork K30: the change takes effect today; the field defaults to the site's today
    if (before.siteToday) await expect(z.getByLabel(/^Effective from/)).toHaveValue(before.siteToday);
    await z.getByLabel(/^Reason/).fill(`E2E zone check ${stamp}`);
    const preview = main(page).getByRole('button', { name: 'Preview', exact: true });
    if (await preview.count()) await preview.click();
    await z.getByRole('button', { name: 'Change time zone', exact: true }).click();
    const confirm = page.getByRole('dialog');
    await expect(confirm).toContainText(newZone);
    await expect(confirm).toContainText(/\d+[^.]*clock/i); // the open-clock count from the preview
    await confirm.getByRole('button', { name: 'Change time zone', exact: true }).click();
    const history = main(page).getByRole('table', { name: 'Time zone history' });
    await expect(history.locator('tbody tr').filter({ hasText: `E2E zone check ${stamp}` })).toContainText(newZone);
    expect((await apiJson<SiteTz>(page, 'GET', `/api/v1/scheduling/sites/${target.id}/time-zone`)).body.timeZone).toBe(newZone);
    net.check('Site time zone');
  } finally {
    // never leave a site in a different zone: change it back (UI-independent teardown)
    const now = (await apiJson<SiteTz>(page, 'GET', `/api/v1/scheduling/sites/${target.id}/time-zone`)).body;
    if (now.timeZone !== before.timeZone) {
      const back = await apiJson(page, 'PUT', `/api/v1/scheduling/sites/${target.id}/time-zone`, { timeZone: before.timeZone, reason: `E2E restore ${stamp}`, effectiveDate: now.siteToday ?? local(now.timeZone).date, rowVersion: now.rowVersion });
      expect(back.status, JSON.stringify(back.body)).toBe(200);
    }
  }

  // ---- PLN-08-AC1/AC4: a 3-day shutdown at North Plant, listed with the zone label, then removed with a reason ----
  const year = 2031 + (Date.now() % 40);
  const name = `E2E shutdown ${stamp}`;
  await page.goto('/planning/calendar-exclusions');
  await expect(page.getByRole('heading', { name: 'Site calendar exceptions', level: 1 })).toBeVisible();
  const picker = main(page).getByLabel(/^Site$|^Site \(/).first();
  // Developer, Gate 4 full regression (disclosed edit): the list re-renders after its sites load and could reset the picker to the first
  // site (an earlier spec's "E2E Site ..." sorts first), so the choice is re-made until the picker holds North Plant
  // Run 17 R1 (FX17-5, F1920): the root cause of the order effect: picker.count() does not wait and the picker renders only after the
  // async site load, so the selection was skipped and the screen kept the first site in sort order (another spec's "E2E Site ..." after
  // config-r3). acme always has two sites, so the picker is awaited unconditionally before the choice
  await expect(picker).toBeVisible();
  await expect(async () => {
    await selectByText(picker, new RegExp(north.name));
    await expect(picker).toHaveValue(north.id, { timeout: 1000 });
  }).toPass({ timeout: 15_000 });
  let add = page.locator('form[data-ww-form="pln-calendar-exception"]');
  if (!(await add.count())) {
    await main(page).getByRole('button', { name: 'Add exception', exact: true }).first().click();
    add = page.locator('form[data-ww-form="pln-calendar-exception"]');
  }
  await add.getByLabel(/^Date/).fill(`${year}-02-10`);
  await add.getByLabel(/^To date/).fill(`${year}-02-12`);
  await add.getByLabel(/^Name/).fill(name);
  await selectByText(add.getByLabel(/^Effect/), /No work scheduled/);
  await selectByText(add.getByLabel(/^Type/), /Shutdown/);
  await add.getByRole('button', { name: 'Add exception', exact: true }).click();
  await expect(main(page).getByText(NO_AFFECTED)).toBeVisible();
  const row = main(page).locator('tbody tr').filter({ hasText: name });
  await expect(row).toContainText('No work scheduled');
  await expect(row).toContainText(north.name);
  await expect(row).toContainText(new RegExp(`(${year}-02-10|10 Feb ${year}) to (${year}-02-12|12 Feb ${year})`));
  await expect(row).toContainText(zoneLabel(northTz, new Date(`${year}-02-10T12:00:00Z`)));
  type Ex = { items: { id: string; name: string | null; state: string; fromDate: string; toDate: string }[] };
  const stored = (await apiJson<Ex>(page, 'GET', `/api/v1/scheduling/sites/${north.id}/exclusions`)).body.items.find((x) => x.name === name);
  expect(stored, 'the exception is stored').toBeTruthy();
  expect([stored!.fromDate, stored!.toDate]).toEqual([`${year}-02-10`, `${year}-02-12`]);

  await row.getByRole('button', { name: 'Remove', exact: true }).click();
  const rm = dialogOr(page, 'pln-calendar-exception-remove');
  await rm.getByLabel(/^Reason/).fill(`E2E shutdown cancelled ${stamp}`);
  await rm.getByRole('button', { name: /^Remove/ }).last().click();
  await expect(main(page).locator('tbody tr').filter({ hasText: name }).filter({ hasNotText: /Removed|Retired/ })).toHaveCount(0);
  const gone = (await apiJson<Ex>(page, 'GET', `/api/v1/scheduling/sites/${north.id}/exclusions?includeRetired=true`)).body.items.find((x) => x.name === name);
  expect(gone?.state, 'removed, history kept').not.toBe('active');
  net.check('Calendar exceptions');

  // ---- CO-5-AC2: bulk Change due date on two orders ----
  const a = await orderOn(page, `E2E R1 bulk A ${stamp}`, adminId);
  const b = await orderOn(page, `E2E R1 bulk B ${stamp}`, adminId);
  const due = addDays(today, 21);
  await page.goto('/work-orders');
  await main(page).getByLabel(/^Search/).fill(`E2E R1 bulk`);
  await main(page).getByRole('button', { name: 'Apply filters' }).click();
  await main(page).getByRole('checkbox', { name: new RegExp(a.number) }).check();
  await main(page).getByRole('checkbox', { name: new RegExp(b.number) }).check();
  await main(page).getByRole('button', { name: /Bulk actions/ }).or(main(page).getByRole('link', { name: /Bulk actions/ })).click();
  await selectByText(main(page).getByLabel(/^Action/), /Change due date/);
  const bulk = dialogOr(page, 'wom-bulk-due');
  await bulk.locator('input[type="date"]').fill(due);
  await bulk.locator('textarea, input[type="text"]').first().fill(`E2E shutdown moved the work ${stamp}`);
  await bulk.getByRole('button', { name: /^Apply/ }).click();
  await expect(main(page)).toContainText(/2 changed, 0 not changed/);
  for (const o of [a, b]) expect((await apiJson<{ dueDate: string }>(page, 'GET', `/api/v1/work-orders/${o.id}`)).body.dueDate).toBe(due);
  net.check('Bulk Change due date');
});

// ================================================================================================ negative (not in the watch-run)

test('negative PLN-08-AC5: an exception whose end is before its start is refused at the date field and nothing is stored', async ({ page }) => {
  const net = watch(page);
  net.allow('POST', /\/api\/v1\/scheduling\/sites\/[^/]+\/exclusions$/, [400, 422]);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const north = await firstSite(page);
  const name = `E2E bad range ${stamp}`;
  await page.goto('/planning/calendar-exclusions');
  const picker = main(page).getByLabel(/^Site$|^Site \(/).first();
  // Developer, Gate 4 full regression (disclosed edit): the list re-renders after its sites load and could reset the picker to the first
  // site (an earlier spec's "E2E Site ..." sorts first), so the choice is re-made until the picker holds North Plant
  // Run 17 R1 (FX17-5, F1920): the root cause of the order effect: picker.count() does not wait and the picker renders only after the
  // async site load, so the selection was skipped and the screen kept the first site in sort order (another spec's "E2E Site ..." after
  // config-r3). acme always has two sites, so the picker is awaited unconditionally before the choice
  await expect(picker).toBeVisible();
  await expect(async () => {
    await selectByText(picker, new RegExp(north.name));
    await expect(picker).toHaveValue(north.id, { timeout: 1000 });
  }).toPass({ timeout: 15_000 });
  let add = page.locator('form[data-ww-form="pln-calendar-exception"]');
  if (!(await add.count())) {
    await main(page).getByRole('button', { name: 'Add exception', exact: true }).first().click();
    add = page.locator('form[data-ww-form="pln-calendar-exception"]');
  }
  await add.getByLabel(/^Name/).fill(name);
  await selectByText(add.getByLabel(/^Effect/), /No work scheduled/);
  await selectByText(add.getByLabel(/^Type/), /Shutdown/);
  await add.getByLabel(/^Date/).fill('2032-03-12');
  await add.getByLabel(/^To date/).fill('2032-03-10');
  await add.getByRole('button', { name: 'Add exception', exact: true }).click();
  await expect(add.locator('.ww-error').first()).toBeVisible();
  await expect(add.locator('[aria-invalid="true"]').first()).toBeVisible();
  const list = await apiJson<{ items: { name: string | null }[] }>(page, 'GET', `/api/v1/scheduling/sites/${north.id}/exclusions?includeRetired=true`);
  expect(list.body.items.some((x) => x.name === name), 'nothing stored').toBe(false);
  net.check('Calendar exceptions (negative)');
});

test('negative CO-5-AC3: the bulk Change due date Apply stays disabled with a reason until date and reason are entered; nothing changes', async ({ page }) => {
  const net = watch(page);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const adminId = await userId(page, ADMIN.name);
  const o = await orderOn(page, `E2E R1 bulk neg ${stamp}`, adminId);
  const before = (await apiJson<{ dueDate: string | null }>(page, 'GET', `/api/v1/work-orders/${o.id}`)).body.dueDate;
  await page.goto('/work-orders');
  await main(page).getByLabel(/^Search/).fill(`E2E R1 bulk neg ${stamp}`);
  await main(page).getByRole('button', { name: 'Apply filters' }).click();
  await main(page).getByRole('checkbox', { name: new RegExp(o.number) }).check();
  await main(page).getByRole('button', { name: /Bulk actions/ }).or(main(page).getByRole('link', { name: /Bulk actions/ })).click();
  await selectByText(main(page).getByLabel(/^Action/), /Change due date/);
  const bulk = dialogOr(page, 'wom-bulk-due');
  const apply = bulk.getByRole('button', { name: /^Apply/ });
  await expect(apply).toBeDisabled();
  await bulk.locator('input[type="date"]').fill('2031-05-30');
  await expect(apply).toBeDisabled();
  const why = await apply.getAttribute('aria-describedby');
  expect(why, 'Apply names its reason').toBeTruthy();
  await expect(page.locator(`[id="${why!.split(' ')[0]}"]`)).not.toHaveText('');
  expect((await apiJson<{ dueDate: string | null }>(page, 'GET', `/api/v1/work-orders/${o.id}`)).body.dueDate).toBe(before);
  net.check('Bulk Change due date (negative)');
});

// ================================================================================================ @phone

test('@phone PMS-21 / PLN-08 at 320 px: the clock panel and the calendar exceptions list fit without sideways scroll', async ({ browser }) => {
  test.setTimeout(240_000);
  const { ctx, page } = await as(browser, ADMIN, 320);
  try {
    const net = watch(page);
    const north = await firstSite(page);
    const tz = (await apiJson<SiteTz>(page, 'GET', `/api/v1/scheduling/sites/${north.id}/time-zone`)).body.timeZone;
    // set-up through the API: a template and an order with a running clock
    const code = `e2ep${stamp}`.toLowerCase().slice(0, 20); // Developer fix: lowercase slug
    const made = await apiJson<{ id: string }>(page, 'POST', '/api/v1/clocks/templates', {
      // Developer fix: the server requires a version 7 id
      id: uuidV7(), code, name: `E2E phone window ${stamp}`, regulated: false, startEventCode: null, nextTemplateId: null, reason: 'E2E phone set-up',
      version: { kind: 'duration', unit: 'days', length: 30, capDays: null, capAnchor: 'start', fixedMonth: null, fixedDay: null, fixedYearOffset: 0, startDayCounts: false,
        endInclusive: true, roll: 'forward', citation: null, effectiveFrom: addDays(local(tz).date, -2), warnLeadDays: [], escalationRoleId: null, extensionMaxCount: 0, extensionCapDays: null },
    });
    expect(made.status, JSON.stringify(made.body)).toBe(201);
    const order = await orderOn(page, `E2E R1 phone ${stamp}`, await userId(page, ADMIN.name));
    const started = await apiJson(page, 'POST', `/api/v1/work-orders/${order.id}/clocks`, { templateId: made.body.id, startAt: null, // Developer fix: now (a start before the order's creation is refused)
      startEventRef: null, secondInputLocalDate: null });
    expect([200, 201], JSON.stringify(started.body)).toContain(started.status);

    await page.goto(`/work-orders/${order.id}`);
    const panel = main(page).locator('section, .ww-card').filter({ has: page.getByRole('heading', { name: 'Clocks', exact: true }) }).first();
    await panel.scrollIntoViewIfNeeded();
    await expect(panel).toContainText(`E2E phone window ${stamp}`);
    await expect(panel).toContainText(zoneLabel(tz));
    await fitsWidth(page, 'Work order clock panel at 320 px');
    net.check('Clock panel (phone)');

    await page.goto('/planning/calendar-exclusions');
    await expect(page.getByRole('heading', { name: 'Site calendar exceptions', level: 1 })).toBeVisible();
    await page.waitForLoadState('networkidle');
    await fitsWidth(page, 'Calendar exceptions at 320 px');
    net.check('Calendar exceptions (phone)');
  } finally {
    await ctx.close();
  }
});
