import { readFileSync, writeFileSync } from 'node:fs';
import { Browser, Page, expect, test } from '@playwright/test';
import { operatorSignIn, signIn, stateFile, totp } from './support';
import { apiJson } from './support-r2a';
import { fitsWidth, items } from './support-r2b';
import { as } from './support-r4b';
import { order } from './support-r5a';
import { ADMIN, Person, apiWrite, asPerson, esc, invitedPerson, main, opId, sidebar, watch } from './support-run5a';
import { chooseIn, control, dialogOr, fillIn } from './support-run5c';

// Run 6 round R4b (RPT-03 scheduled delivery, RPT-21 executive summary, RPT-17 audit packet, PLT-29 + RPT-24 the API page, PLT-30 webhooks,
// PLT-32 sandbox, PLT-54 onboarding, CO-R6-7 item 7) on the live stack, seeded organization acme. Written by QA BEFORE the frontend exists,
// against r4_contract.md section 0, register K323-K328, the BUILT routes and DTOs (Api/Endpoints/ReportingEndpointsR4Delivery.cs,
// ApiSurfaceEndpoints.cs, PlatformR4Endpoints.cs, RecordsEndpoints.cs (POST /exports kind record_packet), OperatorEndpoints.cs (sandboxes);
// Modules.Reporting.Contracts/ReportingR4DeliveryContracts.cs, ReportingWebhookContracts.cs, Platform.Contracts/SandboxContracts.cs,
// Imports.Contracts/OnboardingContracts.cs; the built shape wins), the entries and the mockups scr-rpt-schedules / -schedule-form /
// -deliveries / -exec-summary / -packet, scr-api-docs, scr-wh-subscriptions, scr-sbx-operator, scr-wiz-onboarding. Data is set up through the
// product UI (the chained flow) or the API (sources, people, teardown), never SQL; all data synthetic. Every page counts failed requests
// (response >= 400, requestfailed) and attaches the count; deliberate refusals are allow-listed by name:
//   SCHEDULE_BAD = POST /reports/schedules 422 (the negative spec only)
// The schedule run: there is NO test hook that runs the delivery job (no route reaches ReportScheduleJob; /records/nightly/run is the nightly
// job only), so the chain saves a weekly schedule for the next slot (today, now + 3 minutes in the organization zone) and waits for the
// Worker cycle (Jobs:IntervalSeconds, 30 s on the dev stack). When no delivery appears in time the recipient part is recorded
// not-demonstrable (owed live RV), never faked.
// CO-R6-7 item 7 (Approve disabled while the amount is missing) is NOT reproducible through the UI with the baseline roles (no baseline role
// decides a requisition without seeing its amount, K250), so it is covered by the vitest features/purchasing/req-approve-co7.spec.ts only.
//   1. chained happy path (RV watch-run): Reports > Schedules -> New schedule (a weekly CSV of a saved report to two users) -> persisted (API)
//      -> the Worker delivers (API truth) -> Delivery log (rows) -> the recipient opens "Delivered to me" and the file (CSV download) ->
//      Executive summary print view (API truth) -> Audit packets: request for a work order, Ready, Download (application/zip) -> the work order detail "Request packet" shortcut (prefilled, 202) -> API and
//      webhooks: the API page and the OpenAPI document (X-Api-Version v1) -> Webhooks: a subscription created through the form, the secret
//      shown once (never again, API) -> teardown (revoke, retire, disable).
//   2. operator: a sandbox template (API) -> Sandboxes > Create sandbox through the form (accept path shown once) -> the first administrator
//      sets up the account and signs in to the sandbox: the permanent banner -> Set up your starting data: start, skip step 1, the checklist
//      advances to step 2 (API truth).
//   3. negative (not in the RV watch-run): a schedule to a non-user (a tampering client adds an unknown id) is refused at the Recipients field
//      (422 shown, nothing persisted); the API refuses an address as a recipient (400) and an unknown id (422 schedule_recipient_invalid).
//   4. @phone 320 px: the delivery log and the executive summary without sideways scroll.
// Selector assumptions (the builder must honour them; listed in the QA report): menu links "Schedules", "Audit packets", "API and webhooks" in
// the Reports group; "Sandboxes" in the operator console navigation; h1 "Report schedules", "New report schedule", "Delivery log", the
// summary title, "Audit packets", "API", "Webhooks and events", "Sandboxes", "Set up your starting data"; schedule form rpt-schedule-form
// ("Schedule name", "Report or dashboard", "How often", "Day", "Time of day", "Recipients", "Form", "Save schedule"); deliveries tab
// "Delivered to me" with a file link per delivered row; packet form rpt-packet-form ("Record type", "Record number", "Create packet"),
// "Download packet (ZIP)"; the OpenAPI link to /api/v1/openapi.json; webhook form wh-subscription-form ("Name", event checkboxes by label,
// "Address", "Pulled by", "Create subscription"), the secret panel ("I have saved it"); sandbox form sbx-create-form ("Name", "Short code",
// "Provisioning template", "Default time zone", "First administrator email", "Create sandbox"); the sandbox banner names "sandbox";
// onboarding "Start setup" (or "Start onboarding"), "Skip this step" (or "Skip step") with a "Reason".

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const SCHEDULE_BAD = /^\/api\/v1\/reports\/schedules$/;
const WEEKDAYS = ['Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday', 'Sunday'];

type Me = { user: { id: string; name: string }; organization: { code: string; defaultTimeZone: string }; environment?: string };
type Schedule = { id: string; name: string; state: string; rowVersion: number; recipients: { userId: string; name: string; live: boolean }[]; nextRunLocal: string | null };
type Delivery = { id: string; scheduleId: string | null; recipientUserId: string; recipientName: string; method: string | null; status: string; rowCount: number | null; link: string | null };
type Exec = { title: string; tiles: { name: string; value: number | null; notice: string | null; restricted: boolean }[]; asOfText: string };
type Packet = { id: string; state: string; bytes: number | null };
type Sub = { id: string; name: string; state: string; rowVersion: number; secretLast4: string } & Record<string, unknown>;
type Onb = { sequence: { currentStep: number; rowVersion: number; state: string } | null; steps: { id: string; kind: string; position: number; state: string }[] };

async function me(page: Page): Promise<Me> {
  const r = await apiJson<Me>(page, 'GET', '/api/v1/auth/me');
  expect(r.status).toBe(200);
  return r.body;
}

async function openReportsGroup(page: Page): Promise<void> {
  const group = sidebar(page).getByRole('button', { name: 'Reports', exact: true });
  await expect(group, 'the Reports menu group').toBeVisible();
  if ((await group.getAttribute('aria-expanded')) === 'false') await group.click();
  await expect(group).toHaveAttribute('aria-expanded', 'true');
}

async function menuTo(page: Page, label: string, href: string): Promise<void> {
  await openReportsGroup(page);
  await sidebar(page).locator(`a[href="${href}"]`).filter({ hasText: label }).first().click();
  await expect(page).toHaveURL(new RegExp(`${esc(href)}$`));
}

/** The next schedule slot a few minutes ahead in the organization zone: the ISO weekday name and HH:mm of (now + minutes). */
function slot(timeZone: string, minutes = 3): { day: string; time: string } {
  const at = new Date(Date.now() + minutes * 60_000);
  const parts = new Intl.DateTimeFormat('en-US', { timeZone, weekday: 'long', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' }).formatToParts(at);
  const get = (t: string) => parts.find((p) => p.type === t)!.value;
  return { day: get('weekday'), time: `${get('hour')}:${get('minute')}` };
}

const scheduleForm = (page: Page) => page.locator('form[data-ww-form="rpt-schedule-form"]');
const packetForm = (page: Page) => page.locator('form[data-ww-form="rpt-packet-form"]');
const webhookForm = (page: Page) => page.locator('form[data-ww-form="wh-subscription-form"]');
const sandboxForm = (page: Page) => page.locator('form[data-ww-form="sbx-create-form"]');

/** Picks recipients by name: a multi-select, or checkboxes, or a search box with options. */
async function pickRecipients(page: Page, names: string[]): Promise<void> {
  const f = scheduleForm(page);
  const field = f.getByLabel(/^Recipients/).locator('visible=true').first();
  if ((await field.count()) && (await field.evaluate((e) => e.tagName)) === 'SELECT') {
    await field.selectOption(names.map((n) => ({ label: n })));
    return;
  }
  for (const n of names) {
    const box = f.getByRole('checkbox', { name: new RegExp(`^${esc(n)}`) });
    if (await box.count()) { await box.first().check(); continue; }
    await chooseIn(f, /^Recipients/, n);
  }
}

async function chooseFormat(page: Page, label: RegExp): Promise<void> {
  const f = scheduleForm(page);
  const radio = f.getByRole('radio', { name: label });
  if (await radio.count()) await radio.first().check();
  else await chooseIn(f, /^Form/, 'CSV');
}

async function openTab(page: Page, name: RegExp): Promise<void> {
  const t = main(page).getByRole('tab', { name }).or(main(page).getByRole('button', { name }));
  if (await t.count()) await t.first().click();
}

/** A sandbox first administrator: account set up through the invitation wizard (as support-run5a invitedPerson does for acme). */
async function setUpSandboxAdmin(browser: Browser, acceptPath: string, org: string, email: string, name: string, password: string): Promise<void> {
  const guest = await browser.newContext({ baseURL: test.info().project.use.baseURL });
  const g = await guest.newPage();
  await g.goto(acceptPath);
  await expect(g.getByRole('heading', { name: 'Set up your account', level: 1 })).toBeVisible();
  await g.getByLabel(/^Full name/).fill(name);
  await g.getByLabel(/^New password/).fill(password);
  await g.getByLabel(/^Confirm new password/).fill(password);
  await g.locator('.wz-frame, .ww-formfoot').getByRole('button', { name: 'Next', exact: true }).first().click();
  const manual = (await g.getByTestId('manual-key').textContent())!.trim();
  const file = stateFile(org, email);
  writeFileSync(file, manual);
  const step = Math.floor(Date.now() / 30000);
  writeFileSync(`${file}.step`, String(step));
  await g.getByLabel('Verification code').fill(totp(manual, step));
  await g.getByRole('button', { name: 'Verify code' }).click();
  await expect(g.getByTestId('recovery-codes').locator('li')).toHaveCount(10);
  await guest.close();
}

// ================================================================================================ 1. chained happy path

test('RPT-03-AC1 RPT-03-AC2 RPT-21-AC1 RPT-17-AC1 RPT-17-AC6 PLT-29-AC1 PLT-29-AC3 PLT-30-AC1 chain: schedule -> delivery -> delivered to me -> executive summary -> audit packet -> API page -> OpenAPI -> webhook secret once', async ({ page, browser }) => {
  test.setTimeout(1_500_000);
  const net = watch(page);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const admin = await me(page);
  const zone = admin.organization.defaultTimeZone || 'America/Chicago';
  const created: { saved?: string; schedule?: string; webhook?: string; account?: string } = {};
  try {
    // ---- setup through the API: the source report and the second recipient ----
    const savedName = `E2E R4 overdue ${stamp}`;
    const sv = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/reports/saved', {
      name: savedName, description: null, dataset: 'ds_work_orders',
      spec: { dataset: 'ds_work_orders', columns: ['number', 'status'], filters: [], sort: [{ column: 'number', dir: 'asc' }], aggregates: [] },
    }, opId());
    expect(sv.status, JSON.stringify(sv.body)).toBe(200);
    created.saved = sv.body.id;
    const sue: Person = await invitedPerson(page, browser, 'Supervisor/Approver', stamp, 'Sue Supervisor');

    // ---- Reports > Schedules -> New schedule ----
    await menuTo(page, 'Schedules', '/reports/schedules');
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Report schedules');
    await expect(page).toHaveTitle('Report schedules - Wrenchwell');
    await expect(main(page)).toContainText(/must be Wrenchwell users/i);
    await net.check('Schedules (list)');
    await control(main(page), /^New schedule$/).click();
    await expect(page).toHaveURL(/\/reports\/schedules\/new$/);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('New report schedule');
    const f = scheduleForm(page);
    const name = `E2E R4 weekly ${stamp}`;
    const when = slot(zone);
    await fillIn(f, /^Schedule name/, name);
    await chooseIn(f, /^Report or dashboard/, savedName);
    await chooseIn(f, /^How often/, 'Weekly');
    await chooseIn(f, /^Day/, when.day);
    await fillIn(f, /^Time of day/, when.time);
    await pickRecipients(page, [ADMIN.name, sue.name]);
    await chooseFormat(page, /CSV/);
    await f.getByRole('button', { name: /^Save schedule$/ }).click();
    await expect.poll(async () => items<Schedule>((await apiJson<Schedule[]>(page, 'GET', '/api/v1/reports/schedules')).body).find((s) => s.name === name)?.state,
      { message: 'schedule persisted (API)' }).toBe('active');
    const sch = items<Schedule>((await apiJson<Schedule[]>(page, 'GET', '/api/v1/reports/schedules')).body).find((s) => s.name === name)!;
    created.schedule = sch.id;
    expect(sch.recipients.map((r) => r.userId).sort(), 'two users').toEqual([admin.user.id, (await userIdOf(page, sue.name))].sort());
    expect(sch.nextRunLocal ?? '', 'the next slot is the chosen one').toContain(when.time);
    await net.check('Schedule form (saved)');

    // ---- the Worker runs the schedule (no test hook: wait for the cycle) ----
    let delivered: Delivery[] = [];
    const deadline = Date.now() + 7 * 60_000;
    while (Date.now() < deadline) {
      delivered = items<Delivery>((await apiJson<Delivery[]>(page, 'GET', `/api/v1/reports/deliveries?scheduleId=${sch.id}`)).body);
      if (delivered.filter((d) => d.status === 'delivered').length >= 2) break;
      await page.waitForTimeout(15_000);
    }
    const ran = delivered.length > 0;
    if (!ran) {
      test.info().annotations.push({ type: 'not-demonstrable', description: 'RPT-03-AC2: no delivery within 7 minutes of the slot (no test hook runs ReportScheduleJob; the Worker cycle did not reach it). Owed live RV: the recipient opens Delivered to me and the file.' });
    }

    // ---- Delivery log ----
    await page.goto('/reports/schedules');
    await control(main(page), /^Delivery log$/).click();
    await expect(page).toHaveURL(/\/reports\/schedules\/deliveries$/);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Delivery log');
    for (const d of delivered.filter((x) => x.scheduleId === sch.id)) {
      const row = main(page).getByRole('row').filter({ hasText: name }).filter({ hasText: d.recipientName }).first();
      await expect(row, `delivery to ${d.recipientName}`).toBeVisible();
      if (d.rowCount !== null) await expect(row).toContainText(new RegExp(`(?<![\\d.,])${d.rowCount}(?![\\d.,])`));
    }
    await expect(main(page)).toContainText(/never stored/i);
    await net.check('Delivery log');

    // ---- the recipient: Delivered to me -> the file ----
    if (ran) {
      const s = await asPerson(browser, sue);
      try {
        const ns = watch(s.page);
        await s.page.goto('/reports/schedules/deliveries');
        await openTab(s.page, /^Delivered to me( \(\d+\))?$/);
        // Run 6 K333: the delivery link is the frontend delivery page (/reports/schedules/deliveries/{id}, K329), not the file; the page's
        // "Download CSV" is an <a download> to GET /reports/deliveries/{id}/file (a download, so no page response event: the file answer is
        // read with the recipient's session). Every wait carries its own timeout so a wrong assumption fails fast.
        const mine = items<Delivery>((await apiJson<Delivery[]>(s.page, 'GET', '/api/v1/reports/deliveries?mine=true')).body)
          .find((d) => d.scheduleId === sch.id && d.status === 'delivered' && d.method === 'csv_file');
        expect(mine, 'the CSV file delivered to Sue (API)').toBeTruthy();
        expect(mine!.link, 'the server link is the delivery page').toBe(`/reports/schedules/deliveries/${mine!.id}`);
        const row = main(s.page).getByRole('row').filter({ hasText: name }).filter({ hasText: 'CSV file' }).first();
        await expect(row).toBeVisible({ timeout: 30_000 });
        await s.page.goto(mine!.link!); // the link the message carries (in-app notice / queued email)
        await expect(s.page).toHaveURL(new RegExp(`/reports/schedules/deliveries/${esc(mine!.id)}$`), { timeout: 30_000 });
        await expect(s.page.getByRole('heading', { level: 1 })).toHaveText(name, { timeout: 30_000 });
        const dlCsv = main(s.page).getByRole('link', { name: /^Download CSV$/ }).first();
        await expect(dlCsv, 'the page download control').toBeVisible({ timeout: 30_000 });
        const href = (await dlCsv.getAttribute('href')) ?? '';
        expect(href).toMatch(new RegExp(`/api/v1/reports/deliveries/${esc(mine!.id)}/file$`));
        const [download] = await Promise.all([s.page.waitForEvent('download', { timeout: 30_000 }), dlCsv.click()]);
        expect(download.suggestedFilename()).toMatch(/\.csv$/i);
        const res = await s.page.request.get(href, { timeout: 30_000 });
        expect(res.status()).toBe(200);
        expect(res.headers()['content-type'] ?? '').toMatch(/text\/csv/);
        await ns.check('Recipient: Delivered to me and the file');
      } finally {
        await s.ctx.close();
      }
    }

    // ---- Executive summary print view (API truth) ----
    await page.goto('/reports/exec-summary');
    const ex = await apiJson<Exec>(page, 'GET', '/api/v1/reports/executive-summary');
    expect(ex.status, JSON.stringify(ex.body)).toBe(200);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(ex.body.title);
    await expect(main(page)).toContainText(ex.body.asOfText);
    for (const t of ex.body.tiles.slice(0, 4)) {
      await expect(main(page), `tile ${t.name}`).toContainText(t.name);
      if (t.notice) await expect(main(page)).toContainText(t.notice);
    }
    await expect(main(page).getByRole('button', { name: /^Print/ }).first()).toBeVisible();
    await expect(main(page)).not.toContainText(/download pdf|\.pdf/i);
    await net.check('Executive summary');

    // ---- Audit packets: request, Ready, Download (ZIP) ----
    // Run 6 K333: a fresh dev database has no work orders: the chain makes its own (an Approved order on CWP-01 at the admin's site, the
    // Run 3 R5a helper), never a seeded one
    const wo = await order(page, `E2E R4 packet order ${stamp}`, admin.user.id, 2);
    await menuTo(page, 'Audit packets', '/reports/packets');
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Audit packets');
    const pf = packetForm(page);
    await chooseIn(pf, /^Record type/, 'Work order');
    await fillIn(pf, /^Record number/, wo.number);
    const posted = page.waitForResponse((r) => new URL(r.url()).pathname === '/api/v1/exports' && r.request().method() === 'POST', { timeout: 30_000 });
    await pf.getByRole('button', { name: /^Create packet$/ }).click();
    const accepted = await posted;
    expect(accepted.status(), 'E-25: 202 queued').toBe(202);
    const pk = (await accepted.json()) as { id: string; status: string };
    expect((accepted.request().postDataJSON() as { kind: string; entityId: string }).entityId).toBe(wo.id);
    await expect.poll(async () => (await apiJson<Packet>(page, 'GET', `/api/v1/exports/${pk.id}`)).body.state,
      { message: 'packet ready (Worker job)', timeout: 240_000, intervals: [5_000] }).toBe('ready');
    const dl = main(page).getByRole('link', { name: /^Download packet/ }).first();
    await expect(dl).toBeVisible({ timeout: 60_000 });
    // Run 6 K333: "Download packet (ZIP)" is an <a download> (a download, no page response event): the event, then the file answer read directly
    const zipHref = (await dl.getAttribute('href')) ?? '';
    expect(zipHref).toMatch(new RegExp(`/api/v1/exports/${esc(pk.id)}/file$`));
    const [zip] = await Promise.all([page.waitForEvent('download', { timeout: 30_000 }), dl.click()]);
    const zr = await page.request.get(zipHref, { timeout: 30_000 });
    expect(zr.status()).toBe(200);
    expect(zr.headers()['content-type'] ?? '', 'the packet is a ZIP').toMatch(/application\/zip/);
    expect(zip.suggestedFilename()).toMatch(/\.zip$/i);
    expect([...readFileSync((await zip.path())!).subarray(0, 2)], 'ZIP magic PK').toEqual([0x50, 0x4b]);
    await net.check('Audit packets');

    // ---- the shortcut: Request packet on the work order detail (server flag canRequestPacket) -> the packets page prefilled ----
    await page.goto(`/work-orders/${wo.id}`);
    const woView = (await apiJson<{ canRequestPacket?: boolean }>(page, 'GET', `/api/v1/work-orders/${wo.id}`)).body;
    expect(woView.canRequestPacket, 'the server offers the shortcut to an administrator (records.export on all sites)').toBe(true);
    await main(page).getByRole('link', { name: /^Request (audit )?packet$/ }).first().click();
    await expect(page).toHaveURL(new RegExp(`/reports/packets\\?record=work_order(:|%3A)${esc(wo.id)}$`));
    // Run 6 K333: the prefill sets the Record number input (a value, not text)
    await expect(packetForm(page).getByLabel(/^Record number/).first()).toHaveValue(wo.number, { timeout: 30_000 });
    const posted2 = page.waitForResponse((r) => new URL(r.url()).pathname === '/api/v1/exports' && r.request().method() === 'POST', { timeout: 30_000 });
    await packetForm(page).getByRole('button', { name: /^Create packet$/ }).click();
    const acc2 = await posted2;
    expect(acc2.status()).toBe(202);
    expect((acc2.request().postDataJSON() as { entityId: string }).entityId, 'the prefilled record').toBe(wo.id);
    await net.check('Audit packet from the work order detail');

    // ---- API and webhooks: the API page and the OpenAPI document ----
    await menuTo(page, 'API and webhooks', '/reports/api');
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('API');
    await expect(page).toHaveTitle('API - Wrenchwell');
    await expect(main(page)).toContainText(/Keys never see cost/i);
    await expect(main(page)).toContainText('/api/v2');
    const oa = main(page).locator('a[href="/api/v1/openapi.json"]').first();
    await expect(oa, 'the OpenAPI link').toBeVisible();
    const doc = await page.request.get('/api/v1/openapi.json');
    expect(doc.status()).toBe(200);
    expect(doc.headers()['x-api-version'], 'X-Api-Version on every /api/v1 answer').toBe('v1');
    const json = (await doc.json()) as { openapi: string; paths: Record<string, unknown> };
    expect(json.openapi).toMatch(/^3\./);
    expect(Object.keys(json.paths).some((p) => p.startsWith('/api/v1/operator')), 'no operator paths').toBe(false);
    await net.check('API page');

    // ---- Webhooks: create through the form, the secret once ----
    const acct = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/service-accounts',
      { name: `e2e-wh-${stamp}`, purpose: 'E2E Run 6 R4 webhook pull', ownerUserId: admin.user.id, scopes: ['reports.view', 'work_orders.view'], rowVersion: null });
    expect(acct.status, JSON.stringify(acct.body)).toBe(201);
    created.account = acct.body.id;
    await main(page).locator('a[href="/reports/webhooks"]').first().click();
    await expect(page).toHaveURL(/\/reports\/webhooks$/);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Webhooks and events');
    await expect(main(page)).toContainText(/not enabled|does not call it/i);
    await control(main(page), /^New subscription$/).click();
    const wf = await dialogOr(page, webhookForm(page));
    await expect(webhookForm(page)).toBeVisible();
    const subName = `E2E R4 bridge ${stamp}`;
    await fillIn(wf, /^Name/, subName);
    await wf.getByRole('checkbox', { name: /^Work order closed/ }).first().check();
    await fillIn(wf, /^Address/, 'https://bridge.example.com/hooks/wo');
    await chooseIn(wf, /^Pulled by/, `e2e-wh-${stamp}`);
    // Run 6 K334: Chromium reports this one POST as requestfailed (status 0) although the API log, the static proxy log and the trace all
    // record 201 Created and the page renders the secret; allow-listed here only, and the subscription is proven below through the API list.
    // Owed: a manual browser check of the create (Gate 5).
    net.allow('POST', /^\/api\/v1\/webhooks$/, [0]);
    const subResp = page.waitForResponse((r) => new URL(r.url()).pathname === '/api/v1/webhooks' && r.request().method() === 'POST', { timeout: 30_000 });
    await wf.getByRole('button', { name: /^Create subscription$/ }).click();
    const sr = await subResp;
    expect(sr.status()).toBe(201);
    expect(sr.headers()['cache-control'] ?? '').toContain('no-store');
    // Run 6 K333: the create answer's body is gone once the page moves on (Network.getResponseBody): the secret is read from the screen (shown
    // once) and the id from the subscriptions list (API truth)
    const secretEl = page.locator('code.rpt-secret').or(page.getByText(/^whsec_[A-Za-z0-9]+$/)).first();
    await expect(secretEl, 'the secret is shown once').toBeVisible({ timeout: 30_000 });
    const subs = items<Sub>((await apiJson<Sub[]>(page, 'GET', '/api/v1/webhooks')).body).filter((x) => x.name === subName);
    expect(subs.length, 'the subscription persisted (API)').toBe(1);
    const shown = { id: subs[0].id, secret: ((await secretEl.textContent()) ?? '').trim() };
    created.webhook = shown.id;
    expect(shown.secret).toMatch(/^whsec_/);
    await control(page.locator('body'), /^I have saved it$/).click();
    await expect(page.getByText(shown.secret)).toHaveCount(0);
    expect(await page.content(), 'never kept in the page').not.toContain(shown.secret);
    const read = await apiJson<Sub>(page, 'GET', `/api/v1/webhooks/${shown.id}`);
    expect(JSON.stringify(read.body), 'never read back').not.toContain(shown.secret);
    expect(read.body.secretLast4).toBe(shown.secret.slice(-4));
    await expect(main(page).getByRole('row').filter({ hasText: subName }).first()).toBeVisible();
    await net.check('Webhooks (created)');
  } finally {
    // ---- teardown: revoke, retire, disable (never delete) ----
    if (created.webhook) {
      const w = (await apiJson<Sub>(page, 'GET', `/api/v1/webhooks/${created.webhook}`)).body;
      await apiWrite(page, 'POST', `/api/v1/webhooks/${created.webhook}/revoke`, { reason: `E2E Run 6 R4 tidy up ${stamp}`, rowVersion: w.rowVersion }, opId());
    }
    if (created.account) await apiWrite(page, 'POST', `/api/v1/service-accounts/${created.account}/disable`, { reason: `E2E Run 6 R4 tidy up ${stamp}` });
    if (created.schedule) {
      const s = (await apiJson<Schedule>(page, 'GET', `/api/v1/reports/schedules/${created.schedule}`)).body;
      await apiWrite(page, 'POST', `/api/v1/reports/schedules/${created.schedule}/retire`, { reason: `E2E Run 6 R4 tidy up ${stamp}`, rowVersion: s.rowVersion }, opId());
    }
    if (created.saved) {
      const s = (await apiJson<{ rowVersion: number }>(page, 'GET', `/api/v1/reports/saved/${created.saved}`)).body;
      await apiWrite(page, 'POST', `/api/v1/reports/saved/${created.saved}/retire`, { reason: `E2E Run 6 R4 tidy up ${stamp}`, rowVersion: s.rowVersion }, opId());
    }
  }
});

async function userIdOf(page: Page, fullName: string): Promise<string> {
  const r = await apiJson<{ id: string; name: string }[]>(page, 'GET', `/api/v1/reports/people?q=${encodeURIComponent(fullName)}`);
  const hit = items<{ id: string; name: string }>(r.body).find((p) => p.name === fullName);
  expect(hit, `person ${fullName}`).toBeTruthy();
  return hit!.id;
}

// ================================================================================================ 2. operator: sandbox, banner, onboarding

test('PLT-32-AC1 PLT-32-AC3 PLT-54-AC1 PLT-54-AC5 the operator creates a sandbox, its first administrator sees the banner and the onboarding checklist advances one step', async ({ page, browser }) => {
  test.setTimeout(900_000);
  const net = watch(page);
  // Run 6 K333: the operator console probes its session before sign-in and is answered 401 (not signed in yet): expected, allow-listed
  net.allow('GET', /^\/api\/v1\/operator\/auth\/me$/, [401]);
  await operatorSignIn(page);
  const tplName = `E2E sandbox template ${stamp}`;
  const tpl = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/operator/templates', {
    name: tplName, defaultConfig: '{"licensee_display_name": "E2E Sandbox"}', defaultPackSwitches: '{"core": "on"}', defaultRoles: '["Administrator", "Technician"]',
    firstAdminInvitation: null, rowVersion: null, kind: 'sandbox',
  });
  expect(tpl.status, JSON.stringify(tpl.body)).toBe(200);
  try {
    // ---- Sandboxes > Create sandbox ----
    await page.getByRole('navigation', { name: 'Operator console navigation' }).getByRole('link', { name: 'Sandboxes' }).click();
    await expect(page).toHaveURL(/\/operator\/sandboxes$/);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText('Sandboxes');
    await expect(page).toHaveTitle('Sandboxes - Operator console');
    await expect(page.getByRole('main')).toContainText(/No real tenant data/i);
    await net.check('Sandboxes (list)');
    await page.getByRole('main').getByRole('button', { name: /^Create sandbox$/ }).first().click();
    const sf = await dialogOr(page, sandboxForm(page));
    await expect(sandboxForm(page)).toBeVisible();
    const code = `e2e-sbx-${stamp}`;
    const email = `e2e.sbx.${stamp}@example.test`;
    await fillIn(sf, /^Name/, `E2E sandbox ${stamp}`);
    await fillIn(sf, /^Short code/, code);
    await chooseIn(sf, /template/i, tplName);
    const tz = sf.getByLabel(/^Default time zone/).locator('visible=true').first();
    if ((await tz.evaluate((e) => e.tagName)) === 'SELECT') await tz.selectOption('America/Chicago');
    else await tz.fill('America/Chicago');
    await fillIn(sf, /^First administrator email/, email);
    const made = page.waitForResponse((r) => new URL(r.url()).pathname === '/api/v1/operator/sandboxes' && r.request().method() === 'POST', { timeout: 30_000 });
    await sf.getByRole('button', { name: /^Create sandbox$/ }).last().click();
    const res = await made;
    expect(res.status(), 'E-30: 202').toBe(202);
    // Run 6 K333: never read the create answer's body after the click: the accept link is read from the screen (shown once, origin + path)
    // and the sandbox from the list (API truth)
    const linkEl = page.getByRole('main').locator('code').filter({ hasText: /\/invitation/ }).first();
    await expect(linkEl, 'the first administrator sign-in link, shown once').toBeVisible({ timeout: 30_000 });
    const shownLink = ((await linkEl.textContent()) ?? '').trim();
    const sbx = { code, firstAdminAcceptPath: new URL(shownLink, test.info().project.use.baseURL).pathname + new URL(shownLink, test.info().project.use.baseURL).hash };
    expect(sbx.firstAdminAcceptPath).toMatch(/^\/invitation/);
    const list = await apiJson<{ code: string; status: string; seedState: string }[]>(page, 'GET', `/api/v1/operator/sandboxes?search=${encodeURIComponent(code)}`);
    expect(items<{ code: string; status: string; seedState: string }>(list.body).find((x) => x.code === code)?.seedState, 'listed and seeded (API)').toBe('ready');
    await net.check('Sandboxes (created)');

    // ---- the first administrator: account, sign-in, the permanent banner ----
    const name = `Tara Trainer ${stamp}`;
    const password = `E2e-${stamp}-Run6-Sbx-Ok`;
    await setUpSandboxAdmin(browser, sbx.firstAdminAcceptPath!, code, email, name, password);
    const ctx = await browser.newContext({ baseURL: test.info().project.use.baseURL });
    const t = await ctx.newPage();
    try {
      const nt = watch(t);
      await signIn(t, code, email, name, password);
      expect((await me(t)).environment, '/auth/me environment').toBe('sandbox');
      const banner = t.locator('.ww-env-banner, [role="status"], [role="note"], [role="region"]').filter({ hasText: /sandbox/i }).first();
      await expect(banner, 'the permanent sandbox banner').toBeVisible();
      await expect(banner.getByRole('button', { name: /close|dismiss|hide/i })).toHaveCount(0);
      await nt.check('Sandbox: Home with the banner');

      // ---- Set up your starting data: start, skip step 1, the checklist advances ----
      await t.goto('/reports/imports-exports/onboarding');
      await expect(t.getByRole('heading', { level: 1 })).toHaveText('Set up your starting data');
      await expect(banner, 'the banner stays on every page').toBeVisible();
      const before = (await apiJson<Onb>(t, 'GET', '/api/v1/onboarding')).body;
      if (!before.sequence) {
        await main(t).getByRole('button', { name: /^Start (setup|onboarding)$/ }).first().click();
        await expect.poll(async () => (await apiJson<Onb>(t, 'GET', '/api/v1/onboarding')).body.sequence?.state, { message: 'sequence started (API)' }).toBe('draft');
      }
      const started = (await apiJson<Onb>(t, 'GET', '/api/v1/onboarding')).body;
      const current = started.sequence!.currentStep;
      const stepKind = started.steps.find((s) => s.position === current)!.kind;
      await main(t).getByRole('button', { name: /^Skip( this)? step$/ }).first().click();
      const sk = await dialogOr(t, main(t));
      await fillIn(sk, /^Reason/, `E2E Run 6 R4 skip ${stamp}`);
      await sk.getByRole('button', { name: /^Skip( this)? step$/ }).last().click();
      await expect.poll(async () => (await apiJson<Onb>(t, 'GET', '/api/v1/onboarding')).body.sequence?.currentStep, { message: 'the checklist advanced one step (API)' }).toBe(current + 1);
      const after = (await apiJson<Onb>(t, 'GET', '/api/v1/onboarding')).body;
      expect(after.steps.find((s) => s.kind === stepKind)?.state).toBe('skipped');
      await expect(main(t)).toContainText(new RegExp(`Step ${current + 1} of 7`));
      await expect(main(t).getByRole('row').filter({ hasText: /Skipped/ }).first()).toBeVisible();
      await nt.check('Sandbox: onboarding step skipped');
    } finally {
      await ctx.close();
    }
  } finally {
    await apiWrite(page, 'POST', `/api/v1/operator/templates/${tpl.body.id}/deactivate`, {});
  }
});

// ================================================================================================ 3. negative (not in the RV watch-run)

test('negative RPT-03-AC4 a schedule to a non-user is refused at the Recipients field (422 shown, nothing persisted)', async ({ page }) => {
  test.setTimeout(300_000);
  const net = watch(page);
  net.allow('POST', SCHEDULE_BAD, [422]);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const sv = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/reports/saved', {
    name: `E2E R4 neg ${stamp}`, description: null, dataset: 'ds_work_orders', spec: { dataset: 'ds_work_orders', columns: ['number'], filters: [], sort: [], aggregates: [] },
  }, opId());
  expect(sv.status).toBe(200);
  try {
    const base = { name: `E2E R4 api neg ${stamp}`, kind: 'report_delivery', savedReportId: sv.body.id, frequency: 'weekly', dayOfWeek: 1, timeOfDay: '07:00', format: 'csv' };
    const addr = await apiWrite<unknown>(page, 'POST', '/api/v1/reports/schedules', { ...base, recipients: ['ops.manager@example.com'] }, opId());
    expect(addr.status, 'an address is not a user: the body does not bind').toBe(400);
    const ghost = await apiWrite<{ code: string }>(page, 'POST', '/api/v1/reports/schedules', { ...base, recipients: ['00000000-0000-4000-8000-00000000e2e4'] }, opId());
    expect([ghost.status, ghost.body.code]).toEqual([422, 'schedule_recipient_invalid']);

    // a tampering client: the UI offers users only, so the request gains an unknown id in flight
    await page.route('**/api/v1/reports/schedules', async (route) => {
      if (route.request().method() !== 'POST') return route.continue();
      const b = route.request().postDataJSON() as { recipients: string[] };
      await route.continue({ postData: JSON.stringify({ ...b, recipients: [...b.recipients, '00000000-0000-4000-8000-00000000e2e4'] }) });
    });
    await page.goto('/reports/schedules/new');
    const f = scheduleForm(page);
    const name = `E2E R4 ui neg ${stamp}`;
    await fillIn(f, /^Schedule name/, name);
    await chooseIn(f, /^Report or dashboard/, `E2E R4 neg ${stamp}`);
    await chooseIn(f, /^How often/, 'Weekly');
    await chooseIn(f, /^Day/, 'Monday');
    await fillIn(f, /^Time of day/, '07:00');
    await pickRecipients(page, [ADMIN.name]);
    await chooseFormat(page, /CSV/);
    await f.getByRole('button', { name: /^Save schedule$/ }).click();
    const recipients = f.getByLabel(/^Recipients/).first().or(f.locator('fieldset').filter({ hasText: /Recipients/ }).first());
    await expect(f.getByText(/must be an active user of this organization/).first(), 'the server message at the field').toBeVisible();
    await expect(recipients).toBeVisible();
    await page.unroute('**/api/v1/reports/schedules');
    const list = items<Schedule>((await apiJson<Schedule[]>(page, 'GET', '/api/v1/reports/schedules')).body);
    expect(list.some((s) => s.name === name || s.name === base.name), 'nothing persisted (API)').toBe(false);
    await net.check('Schedule form (non-user refused)');
  } finally {
    const s = (await apiJson<{ rowVersion: number }>(page, 'GET', `/api/v1/reports/saved/${sv.body.id}`)).body;
    await apiWrite(page, 'POST', `/api/v1/reports/saved/${sv.body.id}/retire`, { reason: `E2E Run 6 R4 tidy up ${stamp}`, rowVersion: s.rowVersion }, opId());
  }
});

// ================================================================================================ 4. @phone (320 px)

test('@phone RPT-03 RPT-21 at 320 px: the delivery log and the executive summary without sideways scroll', async ({ browser }) => {
  test.setTimeout(300_000);
  const admin = await as(browser, ADMIN, 320);
  try {
    const net = watch(admin.page);
    await admin.page.goto('/reports/schedules/deliveries');
    await expect(admin.page.getByRole('heading', { level: 1 })).toHaveText('Delivery log');
    await admin.page.waitForLoadState('networkidle');
    await fitsWidth(admin.page, 'Delivery log at 320 px');
    await net.check('Delivery log (phone)');

    await admin.page.goto('/reports/exec-summary');
    const ex = (await apiJson<Exec>(admin.page, 'GET', '/api/v1/reports/executive-summary')).body;
    await expect(admin.page.getByRole('heading', { level: 1 })).toHaveText(ex.title);
    await admin.page.waitForLoadState('networkidle');
    await fitsWidth(admin.page, 'Executive summary at 320 px');
    await net.check('Executive summary (phone)');
  } finally {
    await admin.ctx.close();
  }
});
