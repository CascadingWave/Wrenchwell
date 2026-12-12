import { Browser, Page, expect, test } from '@playwright/test';
import { devPassword, signIn, answeredOk } from './support';
import { apiJson, xsrf } from './support-r2a';
import { firstSite } from './support-r2b';
import { ADMIN, asPerson, invitedPerson, main, opId, secondAdmin } from './support-run5a';
import { narrate } from './support-demo';
import { ensureRefrigerantSite } from './support-run14';

// Run 14 FX14-12: the walkthrough demo script contract (appliance to packet, zero unexpected failed requests). The script is the demo and the
// Gate 4 smoke test; it runs against a FRESH database after migrations and seed-dev, serially, one chain in ten steps:
//   1 pack on, content loaded, demo parameter set approved   2 RTU-4 created by Maria (minimal path, incomplete), completed by Dev (data-quality clears)
//   3 quick add on a phone viewport (CYL-0031, 18 lb 0 oz, "exceeds"), replayed five times with ONE X-Client-Operation-Id
//   4 exceedance record, one clock chain, one unassigned work order, the clock board   5 follow-up verification test, inspection schedule at the test date
//   6 the plan view; Priya signs as authorized official; Hannah's attempt is the deliberate 403   7 the appliance packet and its measured time
//   8 history import (3 rows): "not yet accepted", Sam accepts one, the restated result (polled, never slept)   9 reports ref_appliance_rates and
//   ref_data_quality with their formula and no ranking   10 named negatives (technician full-charge edit 403, Bravo read of RTU-4 404).
// Counting: every browser response from /api/ and every request this script makes through call() is counted per step. A 4xx or 5xx is EXPECTED only
// when the step names it (call(..., { expect })); anything else, a console error or an unhandled page error is an UNEXPECTED failure and the test
// ends with "unexpected failures: 0" or fails. The set-up inside ensureRefrigerantSite (support-run14.ts, API calls through its own helper) is not
// counted. Demo values: every parameter set, cylinder and amount here is "demo only, not for compliance use"; the product records and reminds, it
// files nothing. No external host is called (PLT-04): the only origin used is the app under test.
// Spec fix: the baseline role is named 'Planner/Scheduler' (BaselineRoles), not 'Planner'.
// Seeded people vs the entry: Dev Patel = the seeded administrator; Hannah Pruitt = the seeded planner (Pat Planner); Maria Ortega, Priya Nair and
// Sam Rivera are invited for this run (Technician, Planner with the authorized_company_official template, Administrator with the
// refrigerant_history_approver template), named by this script; the person names on screen are therefore the invitation names.

test.describe.configure({ mode: 'serial' });
test.use({ actionTimeout: 15_000 });

const stamp = Date.now().toString(36);
const PHONE = { width: 390, height: 844 };
const DEMO = 'demo only, not for compliance use';
const items = <T>(b: unknown): T[] => (Array.isArray(b) ? (b as T[]) : ((b as { items?: T[] })?.items ?? []));
const today = () => new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Chicago', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());
const yesterday = () => new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Chicago' }).format(new Date(Date.now() - 86_400_000));
const FORBIDDEN = /\bcompliant\b|\bcertified\b|approved by (the )?EPA/i;

// ------------------------------------------------------------------------------------------------ the counting (summary table)

type StepRow = { step: number; name: string; requests: number; failedExpected: number; failedUnexpected: number; notes: string[] };
let current: StepRow = { step: 0, name: 'set-up (sign-ins, people)', requests: 0, failedExpected: 0, failedUnexpected: 0, notes: [] };
const table: StepRow[] = [current];
let unhandled = 0;

function begin(step: number, name: string): void {
  current = { step, name, requests: 0, failedExpected: 0, failedUnexpected: 0, notes: [] };
  table.push(current);
}

/** Counts every API response a page receives; console errors (other than the resource-load line of a counted response) and page errors are failures. */
function track(page: Page): void {
  page.on('response', (r) => {
    if (!new URL(r.url()).pathname.startsWith('/api/')) return;
    current.requests += 1;
    if (r.status() >= 400) {
      current.failedUnexpected += 1;
      current.notes.push(`${r.request().method()} ${new URL(r.url()).pathname} ${r.status()}`);
    }
  });
  const answered = answeredOk(page); // Run 17 (F1950): a request Chrome reports cancelled AFTER a successful answer (an observation artifact of no-store fetches) is not a failed request
  page.on('requestfailed', (r) => {
    if (answered.has(r) && r.failure()?.errorText === 'net::ERR_ABORTED') return;
    if (/favicon/.test(r.url()) || r.url().startsWith('blob:') || r.url().startsWith('data:')) return;
    current.failedUnexpected += 1;
    current.notes.push(`requestfailed ${r.method()} ${r.url()}`);
  });
  page.on('console', (m) => {
    if (m.type() !== 'error' || /Failed to load resource/.test(m.text())) return;
    current.failedUnexpected += 1;
    current.notes.push(`console error: ${m.text().slice(0, 160)}`);
  });
  page.on('pageerror', (e) => {
    unhandled += 1;
    current.failedUnexpected += 1;
    current.notes.push(`unhandled: ${e.message.slice(0, 160)}`);
  });
}

type Res<T> = { status: number; body: T };

/** One counted API call through the page's session. A status >= 400 is expected only when it equals opts.expect (a NAMED negative step). */
async function call<T = unknown>(page: Page, method: 'GET' | 'POST' | 'PUT', url: string, data?: unknown, opts: { op?: string; expect?: number } = {}): Promise<Res<T>> {
  const headers: Record<string, string> = { ...(await xsrf(page)) };
  if (opts.op) headers['X-Client-Operation-Id'] = opts.op;
  const res = await page.request.fetch(url, { method, data, headers });
  const text = await res.text();
  current.requests += 1;
  if (res.status() >= 400) {
    if (res.status() === opts.expect) current.failedExpected += 1;
    else {
      current.failedUnexpected += 1;
      current.notes.push(`${method} ${url.split('?')[0]} ${res.status()}`);
    }
  } else if (opts.expect) {
    current.failedUnexpected += 1;
    current.notes.push(`${method} ${url.split('?')[0]} answered ${res.status()}, the named negative expected ${opts.expect}`);
  }
  let body: unknown = null;
  try { body = text ? JSON.parse(text) : null; } catch { body = text; }
  return { status: res.status(), body: body as T };
}

/** AC5: no screen the script visits says "compliant", "certified" or "approved by EPA". */
async function labels(page: Page): Promise<void> {
  // Run 15 K FX15-16 (Owner OK 2026-12-01 21:20 CST): on /refrigerant/plans only, the plan list items (customer record data: title and
  // status, data-testid="ref-plan-list") are not product wording; everything else on that page and every other page is scanned in full
  const path = new URL(page.url()).pathname;
  const data = path === PLANS_PATH ? await page.locator('[data-testid="ref-plan-list"] > li').allInnerTexts() : [];
  expect(scannedText(path, await page.locator('body').innerText(), data), `forbidden wording on ${page.url()}`).not.toMatch(FORBIDDEN);
}

/** FX15-16: the text AC5 scans. Only on exactly /refrigerant/plans are the plan list item texts removed (one occurrence each); any other path is unchanged. */
const PLANS_PATH = '/refrigerant/plans';
export function scannedText(path: string, body: string, dataTexts: string[]): string {
  if (path !== PLANS_PATH) return body;
  let out = body;
  for (const d of dataTexts) { const t = d.trim(); if (t) { const i = out.indexOf(t); if (i >= 0) out = out.slice(0, i) + out.slice(i + t.length); } }
  return out;
}

/** F1448: no saved form leaves a "Leave this page?" dialog behind (recorded by a DOM observer, asserted at the end of the test). */
const leaveGuards = new WeakMap<Page, string[]>();
async function recordLeaveGuards(page: Page): Promise<void> {
  const seen: string[] = [];
  leaveGuards.set(page, seen);
  await page.exposeFunction('__wwLeaveGuardSeen', (url: string) => { seen.push(url); });
  const observe = function self(): void {
    const w = window as unknown as { __wwLeaveGuardSeen?: (u: string) => void; __wwLeaveObs?: boolean };
    if (w.__wwLeaveObs) return;
    w.__wwLeaveObs = true;
    // spec fix: an init script runs before the document element exists; observe only once it does
    if (!document.documentElement) { document.addEventListener('DOMContentLoaded', () => { w.__wwLeaveObs = false; self(); }, { once: true }); return; }
    const marked = new WeakSet<Element>();
    const scan = () => document.querySelectorAll('[role="alertdialog"]').forEach((el) => {
      if (marked.has(el) || !(el.textContent ?? '').includes('Leave this page?')) return;
      marked.add(el);
      w.__wwLeaveGuardSeen?.(location.href);
    });
    new MutationObserver(scan).observe(document.documentElement, { childList: true, subtree: true });
    scan();
  };
  await page.addInitScript(observe);
  await page.evaluate(observe);
  page.on('dialog', (d) => {
    if (d.type() !== 'beforeunload') return;
    seen.push(`beforeunload at ${page.url()}`);
    void d.accept();
  });
}
const expectNoLeaveGuard = (page: Page): void => expect(leaveGuards.get(page) ?? [], 'no "Leave this page?" dialog after a saved form').toEqual([]);

/** The signing dialog (ww-sig-dialog): the password, then Sign; waits for the signature response, then for the dialog to close. */
async function signDialog(page: Page): Promise<void> {
  const dlg = page.getByRole('dialog');
  await expect(dlg).toBeVisible();
  await dlg.locator('#sig-pw, #sig-secret').first().fill(devPassword());
  const signed = page.waitForResponse((r) => r.request().method() === 'POST' && /\/signatures(\?|$)/.test(new URL(r.url()).pathname));
  await dlg.getByRole('button', { name: 'Sign', exact: true }).click();
  await signed;
  await expect(dlg).toBeHidden();
}

type Lookups = { classes: { id: string; label: string; active: boolean }[]; locations: { id: string; siteId: string; open: boolean }[] };
type ApplianceRow = { id: string; tag: string; needsCompletion: boolean; missing?: string[] };
type ExClock = { clockId: string; templateCode: string; status: string; dueLocalDate: string; siteTzId: string };
type ExDetail = { id: string; clocks: ExClock[]; leaks: { id: string; location?: string; status: string }[]; tests: { id: string; kind?: string; status: string }[];
  workOrders: { id: string; role: string; assigneeId?: string | null }[]; outcome?: { state: string } };
type Schedule = { state: string; band: string; followUpTestDate?: string; nextDue?: string };
type PackRecord = { id: string; status: string; recordVersion?: number };
type Posted = { transaction: { id: string }; calculation?: { state?: string; runId?: string } | null };

const asset = (page: Page, body: Record<string, unknown>) => call<{ id: string }>(page, 'POST', '/api/v1/assets', {
  id: null, parentAssetId: null, description: null, manufacturer: null, model: null, serialNumber: null, criticalityLevelId: null, safetyCritical: false, installDate: null,
  purchaseDate: null, purchaseCost: null, replacementValue: null, supplierName: null, catchAll: false, quickCreate: false,
  acknowledgedWarnings: ['similar_name', 'duplicate_serial', 'naming_convention', 'parent_other_location'], clientTime: null, deviceId: null, ...body,
}, { op: opId() });

async function userId(page: Page, email: string): Promise<string> {
  const users = items<{ id: string; email?: string }>((await call(page, 'GET', '/api/v1/users?pageSize=200')).body);
  const u = users.find((x) => (x.email ?? '').toLowerCase() === email.toLowerCase());
  expect(u, `${email} is listed (API)`).toBeTruthy();
  return u!.id;
}

async function pollUntil<T>(what: string, read: () => Promise<T>, done: (v: T) => boolean, ms = 120_000): Promise<T> {
  const end = Date.now() + ms;
  let v = await read();
  while (!done(v) && Date.now() < end) {
    await new Promise((r) => setTimeout(r, 3_000));
    v = await read();
  }
  expect(done(v), `${what} (waited on the request itself, no fixed sleep)`).toBe(true);
  return v;
}

// ================================================================================================ the chain

test('Run 14 walkthrough: appliance -> quick add -> exceedance -> clocks -> follow-up -> plan -> packet -> import -> reports, zero unexpected failures @demo', async ({ page, browser }: { page: Page; browser: Browser }) => {
  test.setTimeout(1_800_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  track(page);
  await recordLeaveGuards(page);
  const site = await firstSite(page);
  const dev = (u: string, d?: unknown, o?: { op?: string; expect?: number }) => call(page, d === undefined ? 'GET' : 'POST', u, d, o);

  // ---- people of the run (invitations are set-up, not counted) ----
  const mariaP = await invitedPerson(page, browser, 'Technician', stamp, 'Maria Ortega', null, 'maria');
  const priyaP = await invitedPerson(page, browser, 'Planner/Scheduler', stamp, 'Priya Nair', null, 'priya');
  const samP = await secondAdmin(page, browser, stamp); // Sam Rivera: Administrator plus the history-approver template (step 8)
  const maria = await asPerson(browser, mariaP, PHONE);
  const priya = await asPerson(browser, priyaP);
  const sam = await asPerson(browser, samP);
  const hannah = await browser.newContext({ baseURL: test.info().project.use.baseURL });
  const hannahPage = await hannah.newPage();
  await signIn(hannahPage, 'acme', 'planner@acme.test', 'Pat Planner'); // Hannah Pruitt: the seeded planner
  for (const p of [maria.page, priya.page, sam.page, hannahPage]) track(p);

  // ================================================================ 1. pack on, content, demo parameter set
  begin(1, 'Pack on, content loaded, demo parameter set approved');
  await ensureRefrigerantSite(page, browser, stamp);
  const switches = await dev('/api/v1/packs/switches');
  expect(JSON.stringify(switches.body), 'the hvac_refrigerant pack is loaded').toContain('hvac_refrigerant');
  const approved = items<{ code: string }>((await dev('/api/v1/calculations/parameter-sets?packCode=hvac_refrigerant&status=approved')).body);
  expect(approved.length, `an approved parameter set exists (${DEMO})`).toBeGreaterThan(0);
  const drafts = items<{ code: string }>((await dev('/api/v1/calculations/parameter-sets?packCode=hvac_refrigerant&status=draft')).body);
  current.notes.push(`${approved.length} approved sets, ${drafts.length} drafts left (${DEMO})`);
  await page.goto('/refrigerant/notice');
  await labels(page);
  await narrate(page, 'Walkthrough 1, the pack is on', `The refrigerant pack is on for ${site.name}; the parameter set Dev approved is ${DEMO}. The product records and reminds; it files nothing.`);

  // ================================================================ 2. RTU-4 by Maria (minimal path), completed by Dev
  begin(2, 'RTU-4 created incomplete by Maria, completed by Dev');
  const lookups = (await dev('/api/v1/assets/lookups')).body as Lookups;
  const eqClass = lookups.classes.find((c) => c.active && !/refrigerant|vehicle|leak detection|ald/i.test(c.label)) ?? lookups.classes[0];
  const appClass = lookups.classes.find((c) => /refrigerant appliance|refrigerant/i.test(c.label) && !/leak detection|ald/i.test(c.label));
  expect(appClass, 'the refrigerant appliance class is provisioned by the switch-on').toBeTruthy();
  const loc = lookups.locations.find((l) => l.siteId === site.id && l.open) ?? lookups.locations[0];
  const eq = await asset(page, { name: 'RTU-4 equipment', classId: eqClass.id, locationId: loc.id, tag: 'RTU-4-EQ' });
  expect(eq.status, 'the equipment asset').toBeLessThan(300);
  const made = await asset(maria.page, { name: 'RTU-4 circuit 1', classId: appClass!.id, locationId: loc.id, tag: 'RTU-4', parentAssetId: eq.body.id, quickCreate: true, installDate: '2020-01-01' });
  expect(made.status, `Maria creates RTU-4 by the minimal path: ${JSON.stringify(made.body)}`).toBeLessThan(300);
  const rtu4 = made.body.id;
  const rowOf = async () => items<ApplianceRow>((await dev('/api/v1/refrigerant/appliances')).body).find((a) => a.id === rtu4);
  expect((await rowOf())?.needsCompletion, 'RTU-4 is flagged incomplete').toBe(true);
  // Developer (R7 close): RTU-4 carries the refrigerant type of cylinder CYL-0031 (R-404A); quick add posts the appliance's type
  for (const [code, value] of [['ref_full_charge', '120.000'], ['ref_refrigerant_type', 'R-404A'], ['ref_rule_set', 'rule_84_106'], ['ref_category', 'comfort_cooling'], ['ref_charge_method', 'nameplate']]) { // spec fix: the register also needs the charge method (and an install date, set at creation) before the flag clears
    const r = await dev(`/api/v1/assets/${rtu4}/attributes/${code}`, { value, effectiveFrom: yesterday(), editKind: 'changed', reason: `Nameplate read on site (${DEMO})` }, { op: opId() });
    expect(r.status, `Dev sets ${code}: ${JSON.stringify(r.body)}`).toBeLessThan(300);
  }
  // spec fix: the incomplete flag clears when the person marks the asset complete (UpdateAsset.markComplete), as the asset screen's Mark complete does
  const det = (await dev(`/api/v1/assets/${rtu4}`)).body as Record<string, unknown>;
  const done = await call(page, 'PUT', `/api/v1/assets/${rtu4}`, { name: det['name'], classId: det['classId'], parentAssetId: det['parentAssetId'] ?? null, description: det['description'] ?? null,
    manufacturer: det['manufacturer'] ?? null, model: det['model'] ?? null, serialNumber: det['serialNumber'] ?? null, criticalityLevelId: det['criticalityLevelId'] ?? null,
    safetyCritical: det['safetyCritical'] ?? false, installDate: det['installDate'] ?? null, purchaseDate: det['purchaseDate'] ?? null, purchaseCost: det['purchaseCost'] ?? null,
    replacementValue: det['replacementValue'] ?? null, supplierName: det['supplierName'] ?? null, markComplete: true, acknowledgedWarnings: [], rowVersion: det['rowVersion'] }, { op: opId() });
  expect(done.status, `Dev marks RTU-4 complete: ${JSON.stringify(done.body)}`).toBeLessThan(300);
  expect((await rowOf())?.needsCompletion, `the incomplete flag clears: ${JSON.stringify(await rowOf())}`).toBe(false);
  const dq = (await dev(`/api/v1/reports/compliance/ref_data_quality?siteId=${site.id}`)).body as { rows?: Record<string, unknown>[] };
  expect((dq.rows ?? []).filter((r) => JSON.stringify(r).includes('RTU-4') && /missing_full_charge/.test(JSON.stringify(r))), 'no missing_full_charge item for RTU-4').toHaveLength(0);
  await page.goto(`/assets/${rtu4}`);
  await labels(page);

  // ================================================================ 3. quick add on a phone viewport, replayed
  begin(3, 'Quick add on a phone, CYL-0031, 18 lb 0 oz, replayed');
  const cyl = await dev('/api/v1/refrigerant/cylinders', { siteId: site.id, cylinderCode: 'CYL-0031', refrigerantType: 'R-404A', condition: 'virgin_purchased', containerClass: 'refillable',
    sizeLb: 30, tareLb: 10, binId: null, notes: DEMO }, { op: opId() });
  expect(cyl.status, `register CYL-0031: ${JSON.stringify(cyl.body)}`).toBeLessThan(300);
  const ph = maria.page;
  await ph.goto('/refrigerant/add/RTU-4'); // the QR route: the code resolves through the label resolver
  const m = main(ph);
  await expect(m.getByTestId('qa-appliance')).toContainText('RTU-4 circuit 1');
  await m.locator('#qa-cyl').selectOption({ label: 'CYL-0031' });
  await m.locator('#qa-lb').fill('18');
  await m.locator('#qa-oz').fill('0');
  await m.getByTestId('qa-reason').filter({ hasText: 'Leak service' }).click();
  const sent = ph.waitForRequest((r) => r.method() === 'POST' && /\/api\/v1\/refrigerant\/transactions$/.test(new URL(r.url()).pathname));
  const first = ph.waitForResponse((r) => r.request().method() === 'POST' && /\/api\/v1\/refrigerant\/transactions$/.test(new URL(r.url()).pathname));
  await m.getByRole('button', { name: 'Save', exact: true }).click();
  const req = await sent;
  const op = req.headers()['x-client-operation-id'];
  expect(op, 'the save carries X-Client-Operation-Id').toBeTruthy();
  const firstBody = (await (await first).json()) as Posted;
  const result = m.getByTestId('qa-result');
  await expect(result).toContainText('exceeds'); // demo parameters
  await expect(result.getByRole('link', { name: /formula/i })).toBeVisible();
  await labels(ph);
  // the replay: the same operation id and body five times (double tap, dropped connection); every answer carries the first transaction
  for (let i = 1; i <= 5; i++) {
    const again = await call<Posted>(ph, 'POST', '/api/v1/refrigerant/transactions', JSON.parse(req.postData() ?? '{}'), { op });
    expect(again.status, `replay ${i} is accepted as the first answer`).toBeLessThan(300);
    expect(again.body.transaction.id, `replay ${i} carries the first transaction`).toBe(firstBody.transaction.id);
    expect(again.body.calculation?.state, `replay ${i} carries the first result`).toBe(firstBody.calculation?.state);
  }
  const txs = items<{ id: string }>((await dev(`/api/v1/refrigerant/transactions?applianceId=${rtu4}`)).body);
  expect(txs, 'one transaction stored after one save and five replays').toHaveLength(1);
  expect(firstBody.calculation?.state, 'the stored result of the demo addition').toBe('exceeds');

  // ================================================================ 4. exceedance, one clock chain, one unassigned work order, the clock board
  begin(4, 'Exceedance, clocks, work order, clock board');
  const exRows = await pollUntil('one exceedance record for RTU-4', async () => items<{ id: string }>((await dev(`/api/v1/refrigerant/exceedances?assetId=${rtu4}`)).body), (v) => v.length >= 1);
  expect(exRows, 'one exceedance record (no duplicate from the replays)').toHaveLength(1);
  const exId = exRows[0].id;
  const exRead = async () => (await dev(`/api/v1/refrigerant/exceedances/${exId}`)).body as ExDetail;
  const ex = await pollUntil('the repair clock is listed', exRead, (v) => v.clocks.some((k) => k.templateCode === 'ref84.repair'));
  expect(ex.clocks.filter((k) => k.templateCode === 'ref84.repair'), 'one repair clock').toHaveLength(1);
  expect(ex.workOrders, 'one work order').toHaveLength(1);
  expect(ex.workOrders[0].assigneeId ?? null, 'the work order is unassigned').toBeNull();
  const board = (await dev(`/api/v1/refrigerant/appliances/${rtu4}/clocks`)).body as { items: { templateCode: string; dueLocalDate: string; siteTzId: string; status: string }[] };
  expect(board.items.some((k) => /^\d{4}-\d{2}-\d{2}$/.test(k.dueLocalDate) && k.siteTzId), 'the clock board lists a site-local due date and its zone').toBe(true);
  await page.goto(`/refrigerant/exceedances/${exId}`);
  await expect(main(page).getByTestId('ref-ex-clocks')).toContainText(ex.clocks[0].siteTzId);
  await expect(main(page).getByTestId('ref-ex-orders')).toContainText('Unassigned');
  await labels(page);
  await page.goto(`/refrigerant/appliances/${rtu4}/clocks`);
  await labels(page);

  // ================================================================ 5. follow-up verification test, schedule at the test date
  begin(5, 'Follow-up verification test and inspection schedule');
  await page.goto(`/refrigerant/exceedances/${exId}`);
  const e = main(page);
  const LEAK = `Condenser coil, row 3 return bend ${stamp.toUpperCase()}`;
  const leakForm = e.getByTestId('ref-ex-leak-form');
  await leakForm.locator('#ex-leak-location').fill(LEAK);
  await leakForm.locator('#ex-leak-component').selectOption({ index: 1 });
  await leakForm.getByRole('button', { name: 'Add leak' }).click();
  await expect(e.getByTestId('ref-ex-leaks')).toContainText(LEAK);
  await e.getByTestId('ref-ex-leaks').getByRole('row').filter({ hasText: LEAK }).getByRole('button', { name: 'Mark repaired' }).click();
  const dlg = page.getByRole('dialog');
  await dlg.locator('#ex-repaired-on').fill(today());
  await dlg.locator('#ex-status-reason').fill(`Brazed the return bend and pressure tested (${DEMO})`);
  await dlg.getByRole('button', { name: 'Save' }).click();
  await expect(dlg).toBeHidden();
  for (const kind of ['Initial verification test', 'Follow-up verification test'] as const) {
    if (kind === 'Follow-up verification test') {
      await pollUntil('the follow-up clock is listed (Worker cycle)', exRead, (v) => v.clocks.some((k) => k.templateCode === 'ref84.followup'));
      await page.reload();
    }
    const form = e.getByTestId('ref-ex-test-form');
    await form.locator('#ex-test-kind').selectOption({ label: kind });
    await form.locator('#ex-test-leak').selectOption({ label: LEAK });
    await form.locator('#ex-test-method').selectOption({ index: 1 });
    await form.locator('#ex-test-result').selectOption({ label: 'Held' });
    if (kind === 'Follow-up verification test') await form.locator('#ex-test-normal').check();
    await form.getByRole('button', { name: 'Record test' }).click();
    const tests = e.locator('section').filter({ has: page.getByRole('heading', { name: 'Verification tests', level: 2 }) });
    await expect(tests.getByRole('listitem').filter({ hasText: kind })).toContainText('Held');
  }
  expect((await exRead()).tests.filter((t) => t.status === 'held').length, 'both tests held (API)').toBeGreaterThanOrEqual(2);
  await page.goto(`/refrigerant/appliances/${rtu4}/inspections/start`);
  const start = main(page).getByTestId('ref-insp-start');
  await start.locator('#insp-exceedance').selectOption({ value: exId });
  await start.locator('#insp-followup').selectOption({ index: 1 });
  await start.getByRole('button', { name: 'Save and sign' }).click();
  await signDialog(page);
  await expect(page).toHaveURL(new RegExp(`/refrigerant/appliances/${rtu4}/inspections$`));
  const sched = (await dev(`/api/v1/assets/${rtu4}/inspection-schedule`)).body as Schedule;
  expect(sched.state, 'the schedule is active').toBe('active');
  expect(sched.followUpTestDate, 'the schedule starts at the follow-up test date (RR18)').toBe(today());
  await expect(main(page).getByTestId('ref-insp-panel')).toContainText('Active');
  await labels(page);
  expectNoLeaveGuard(page);

  // ================================================================ 6. the plan: Priya signs as official, Hannah's attempt is the deliberate 403
  begin(6, 'Plan view, authorized official signs, planner refused');
  const priyaId = await userId(page, priyaP.email);
  const tpl = await dev('/api/v1/role-templates/authorized_company_official/instances', { userId: priyaId, siteId: site.id, reason: `Named authorized official by the site director (${DEMO})` }, { op: opId() });
  expect(tpl.status, `assign the official template to Priya: ${JSON.stringify(tpl.body)}`).toBeLessThan(300);
  const plan = await dev('/api/v1/pack-records', {
    recordTypeCode: 'retrofit_retirement_plan', siteId: site.id, assetId: rtu4, title: `RTU-4 retirement plan (${DEMO})`,
    fields: { exceedance_record: exId, appliance: rtu4, option: 'retire', required_date: null, new_refrigerant_type: null, new_full_charge_lb: null,
      recovered_refrigerant_plan: 'Recover to a reclaimer cylinder', retired_appliance_plan: 'Dismantle and recycle the condensing unit', completion_target_date: null,
      leaks_repaired_commitment: true, authorized_official: priyaId, signature_mode: 'in_product', signed_copy: null },
  }, { op: opId() });
  expect(plan.status, `Dev drafts the plan: ${JSON.stringify(plan.body)}`).toBeLessThan(300);
  const planId = (plan.body as { id: string }).id;
  const version = async (p: Page) => ((await call<PackRecord>(p, 'GET', `/api/v1/pack-records/${planId}`)).body.recordVersion ?? 1);
  await page.goto('/refrigerant/plans');
  await expect(main(page)).toContainText('RTU-4');
  await labels(page);
  // the one deliberate 403 of the plan: a planner who is not the named official signs slot 1
  const refused = await call(hannahPage, 'POST', `/api/v1/pack-records/${planId}/signatures`, { slotNo: 1, recordVersion: await version(hannahPage), password: devPassword() }, { op: opId(), expect: 403 });
  expect(refused.status, "Hannah's sign-as-official is refused").toBe(403);
  const signedByPriya = await call(priya.page, 'POST', `/api/v1/pack-records/${planId}/signatures`, { slotNo: 1, recordVersion: await version(priya.page), password: priyaP.password }, { op: opId() });
  expect(signedByPriya.status, `Priya signs as authorized official: ${JSON.stringify(signedByPriya.body)}`).toBeLessThan(300);
  expect((await call<PackRecord>(page, 'GET', `/api/v1/pack-records/${planId}`)).body.status, 'the plan is signed and locked').not.toBe('draft');

  // ================================================================ 7. the appliance packet and its measured time
  begin(7, 'Appliance packet');
  await page.goto(`/assets/${rtu4}`);
  await main(page).getByRole('button', { name: 'Appliance packet' }).click();
  const pk = page.getByRole('dialog');
  await expect(pk).toContainText('Appliance file');
  const t0 = Date.now();
  await pk.getByRole('button', { name: 'Request', exact: true }).click();
  await expect(pk).toBeHidden();
  const jobs = async () => items<{ id: string; status: string; recordType: string; recordId: string }>((await dev('/api/v1/reports/packets')).body).filter((j) => j.recordType === 'appliance' && j.recordId === rtu4);
  const job = await pollUntil('the appliance packet job finishes', jobs, (v) => v.length === 1 && /ready|complete|succeeded|done|fail|error/i.test(v[0].status), 300_000);
  const packetMs = Date.now() - t0;
  expect(job[0].status, 'the packet did not fail').not.toMatch(/fail|error/i);
  current.notes.push(`packet ready in ${packetMs} ms (real-data budget owed, FX14-13)`);
  console.log(`appliance packet time: ${packetMs} ms (status ${job[0].status})`);
  expectNoLeaveGuard(page);

  // ================================================================ 8. history import: not yet accepted, accepted by Sam, restated
  begin(8, 'History import, acceptance, restated result');
  const samId = await userId(page, samP.email);
  const approver = await dev('/api/v1/role-templates/refrigerant_history_approver/instances', { userId: samId, siteId: site.id, reason: `History approver (${DEMO})` }, { op: opId() });
  expect(approver.status, `assign the history-approver template to Sam: ${JSON.stringify(approver.body)}`).toBeLessThan(300);
  // spec fix: the leak-rate method is chosen from today (ensureRefrigerantSite), so a row dated earlier cannot be counted (409 leak_rate_method_not_chosen): the demo rows are dated today
  const D1 = today();
  const csv = ['appliance_code,date,pounds,ounces,refrigerant_type,reason,cylinder_text,note',
    `RTU-4,${D1},18,0,R-404A,leak_service,,demo history one`, `RTU-4,${D1},4,8,R-404A,leak_service,,demo history two`, `RTU-4,${D1},2,0,R-404A,leak_service,,demo history three`].join('\n') + '\n';
  const up = await call<{ id: string }>(page, 'POST', '/api/v1/imports', { kind: 'refrigerant_history', fileName: 'refrigerant-history.csv', contentBase64: Buffer.from(csv).toString('base64') });
  expect(up.status, `Dev uploads the history file (F1468: the person who commits is not the one who accepts): ${JSON.stringify(up.body)}`).toBeLessThan(300);
  const batch = up.body.id;
  for (const stepName of ['dry-run', 'commit']) {
    const det = (await call<{ rowVersion: number }>(page, 'GET', `/api/v1/imports/${batch}`)).body;
    const r = await call(page, 'POST', `/api/v1/imports/${batch}/${stepName}`, { mode: 'create_only', skipBadRows: false, rowVersion: det.rowVersion });
    expect(r.status, `${stepName}: ${JSON.stringify(r.body)}`).toBeLessThan(300);
  }
  const staged = items<{ id: string; state: string; stateLabel?: string }>((await call(sam.page, 'GET', `/api/v1/refrigerant/imported-history?batchId=${batch}`)).body);
  expect(staged, 'three staged rows').toHaveLength(3);
  for (const r of staged) expect(`${r.state} ${r.stateLabel ?? ''}`, 'each row reads not yet accepted for calculation').toMatch(/not yet accepted for calculation/i);
  const resultsPath = `/api/v1/refrigerant/appliances/${rtu4}/results?includeSuperseded=true`;
  const before = items<unknown>((await dev(resultsPath)).body).length;
  const acc = await call(sam.page, 'POST', `/api/v1/refrigerant/imported-history/${staged[0].id}/accept`, { reason: 'Matches invoice 4471 (demo only)' }, { op: opId() });
  expect(acc.status, `Sam accepts one row: ${JSON.stringify(acc.body)}`).toBeLessThan(300);
  // F1472: the worker restates; wait on the recompute request of this appliance, then on the result itself (never a fixed sleep)
  await pollUntil('the recompute request of RTU-4 is done', async () => items<Record<string, unknown>>((await dev('/api/v1/calculations/recompute-requests')).body).filter((q) => JSON.stringify(q).includes(rtu4)),
    (v) => v.every((q) => !/pending|queued|running|claimed/i.test(String(q['state'] ?? q['status'] ?? ''))), 180_000);
  await pollUntil('the restated result appears after the recompute', async () => items<unknown>((await dev(resultsPath)).body).length, (n) => n > before, 180_000);
  await page.goto(`/refrigerant/appliances/${rtu4}/results`);
  await labels(page);
  const after = items<{ id: string; state: string; stateLabel?: string }>((await call(sam.page, 'GET', `/api/v1/refrigerant/imported-history?batchId=${batch}`)).body);
  expect(after.filter((r) => r.state === 'accepted'), 'exactly one row accepted').toHaveLength(1);

  // ================================================================ 9. reports show their formula, no ranking
  begin(9, 'Reports ref_appliance_rates and ref_data_quality');
  for (const code of ['ref_appliance_rates', 'ref_data_quality']) {
    await page.goto(`/reports/compliance/${code}`);
    await expect(main(page).getByTestId('report-formula')).toContainText(/Formula/);
    await expect(main(page).getByRole('columnheader', { name: /rank|score/i })).toHaveCount(0);
    const run = (await dev(`/api/v1/reports/compliance/${code}?siteId=${site.id}`)).body as { columns?: { key: string }[]; formulaText?: string };
    expect((run.columns ?? []).some((c) => /rank|score/i.test(c.key)), `${code} has no rank or score column`).toBe(false);
    expect(run.formulaText ?? '', `${code} carries its formula text`).not.toBe('');
    await labels(page);
  }

  // ================================================================ 10. the two named negatives
  begin(10, 'Negative controls: technician full-charge edit 403, Bravo read 404');
  const edit = await call(maria.page, 'POST', `/api/v1/assets/${rtu4}/attributes/ref_full_charge`, { value: '999.000', effectiveFrom: today(), editKind: 'changed', reason: 'Technician must not change the nameplate' }, { op: opId(), expect: 403 });
  expect(edit.status, 'a technician cannot edit the full charge').toBe(403);
  const bravo = await browser.newContext({ baseURL: test.info().project.use.baseURL });
  const bravoPage = await bravo.newPage();
  await signIn(bravoPage, 'birch', 'admin@birch.test', 'Blake Admin');
  track(bravoPage);
  const cross = await call<{ title?: string; type?: string }>(bravoPage, 'GET', `/api/v1/assets/${rtu4}`, undefined, { expect: 404 });
  const unknown = await call<{ title?: string; type?: string }>(bravoPage, 'GET', `/api/v1/assets/${'00000000-0000-7000-8000-000000000000'}`, undefined, { expect: 404 });
  expect(cross.status, "a Bravo user's read of RTU-4 is 404").toBe(404);
  expect({ title: cross.body?.title, type: cross.body?.type }, 'the cross-org body equals the unknown-id body').toEqual({ title: unknown.body?.title, type: unknown.body?.type });
  await bravo.close();

  // ================================================================ the summary table
  expectNoLeaveGuard(page);
  const unexpected = table.reduce((a, r) => a + r.failedUnexpected, 0);
  const lines = ['step | requests | failed expected | failed unexpected'];
  for (const r of table) lines.push(`${r.step}. ${r.name} | ${r.requests} | ${r.failedExpected} | ${r.failedUnexpected}${r.notes.length ? '  <- ' + r.notes.join('; ') : ''}`);
  lines.push(`unexpected failures: ${unexpected}`);
  console.log(lines.join('\n'));
  await test.info().attach('walkthrough summary', { body: lines.join('\n'), contentType: 'text/plain' });
  await narrate(page, 'Walkthrough 10, the chain is complete', `${DEMO}. Ten steps from RTU-4 to the packet; unexpected failures: ${unexpected}.`);
  expect(unhandled, 'no unhandled page errors').toBe(0);
  expect(unexpected, 'unexpected failures: 0').toBe(0);
  expect(table.reduce((a, r) => a + r.failedExpected, 0), 'exactly the named negatives (403 planner sign, 403 technician edit, 404 cross-org read and its unknown-id control)').toBe(4);
  for (const c of [maria.ctx, priya.ctx, sam.ctx, hannah]) await c.close();
});

// FX15-16 controls (no page, no stack): the exclusion is path-specific and never hides product wording
test('FX15-16 AC1-AC3: the plans data exclusion is narrow', () => {
  const lines = (...l: string[]) => l.join('\n');
  // AC1: a data status "certified" in a plan list item on /refrigerant/plans is not scanned
  expect(scannedText('/refrigerant/plans', lines('Plans and requests', 'Plan A certified', 'New plan'), ['Plan A certified'])).not.toMatch(FORBIDDEN);
  // AC2: product wording on the same page (a heading) still fails
  expect(scannedText('/refrigerant/plans', lines('Plans are compliant', 'Plan A certified'), ['Plan A certified'])).toMatch(FORBIDDEN);
  // AC3: the same data word in a cell on another path is scanned (only /refrigerant/plans is narrowed)
  expect(scannedText('/refrigerant/appliances', lines('Appliances', 'Unit 1 certified'), ['Unit 1 certified'])).toMatch(FORBIDDEN);
  expect(scannedText('/refrigerant/plans/123', 'Plan certified', ['Plan certified'])).toMatch(FORBIDDEN);
});
