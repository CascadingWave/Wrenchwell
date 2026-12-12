import { Locator, Page, expect, test } from '@playwright/test';
import { randomBytes } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { signIn, answeredOk } from './support';
import { apiJson } from './support-r2a';
import { fitsWidth, items, selectByText } from './support-r2b';
import { ADMIN, as, main } from './support-r4b';
import { cwp01, publishedTemplate, step } from './support-r4a';

// Run 4 round R4b (meter triggers and forecast, part lines and the parts forecast, CSV export and import) on the live stack, seeded
// organization acme, as the seeded administrator Avery Admin. The worker sweep is not part of the E2E.
// Items: PMS-04 (AC2 the forecast labelled "Forecast" on the PM detail), PMS-20 (readings feed the forecast), PMS-17 (AC1 the part in the
// look-ahead parts forecast, stock "Not tracked"), PMS-18 (AC1 dry run shows the bad row and writes nothing; AC2 commit; export with the list
// filters, file .csv).
//   1. chained happy path (RV watch-run, one browser session): a published job plan (API set-up) -> the PM form: a new PM on the seeded asset
//      CWP-01 with a METER trigger on its seeded meter "Running hours" (every 50 hours) and one PART LINE -> Save as Draft -> Activate on the
//      detail -> two readings posted on the meter (API, newer than the current reading) -> the PM detail shows the meter forecast panel
//      (meter name, next due value, "Forecast" with a date or "Not enough data", per the API) -> the look-ahead "Parts forecast" tab (90
//      days) lists the part with "Not tracked" -> the PM list filtered by the PM name -> Export CSV (a download, file name .csv, holding the
//      PM) -> Import -> a CSV built from the export with one new row and one bad row: the preview shows the bad line, Commit is not
//      available, nothing is written -> a corrected file (the new row only) -> preview -> Commit -> the new PM is listed (Draft; out-of-band
//      importBatchId set).
//   Every page of the chain counts failed requests; the count must be 0.
// Negative (second category, excluded from the RV watch-run): a preview with a bad row commits nothing (no PM with that name exists after).
// @phone (320 x 640): the PM detail meter forecast panel fits without sideways scroll and names the meter.
// Selectors: design/ui-spec/scr-pm-form.html (form "pm-form", "Add trigger", Calendar / Meter / Event), scr-pm-detail.html (section "Meter
// forecast"), scr-pm-lookahead.html ("Horizon", tab "Parts forecast", "On hand"), scr-pm-list.html ("Import CSV"), scr-pm-import.html (steps,
// "Preview", "Commit N rows", "Back"); contract (brief qa_r4b): wizard form "pm-import", Export CSV, routes /scheduling/pm/import.
// QA assumptions (one line each): the trigger kind is a select (Kind / Add trigger) or radios Calendar / Meter / Event in the trigger editor;
// meter fields "Meter" (select), "Every" or "Interval"; part lines in a section whose legend or heading starts "Parts", with "Add part line"
// and fields "Item code", "Description", "Quantity", "Unit"; the export's columns are found by header name (number / name, any case); a new
// row has an empty number (natural key name + site) and a bad row has an empty name; the phone test creates its meter PM through the API
// with camelCase params (meterId, intervalValue, countFrom, leadValue, suppressWhileOpen) when no active meter PM exists (contract gap:
// PmTriggerInput.Params is untyped).

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const PM = '/api/v1/scheduling/pm';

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
  page.on('requestfailed', async (r) => {
    if (answered.has(r) && r.failure()?.errorText === 'net::ERR_ABORTED') return;
    if (/favicon/.test(r.url()) || r.url().startsWith('blob:')) return;
    // Developer, Gate 4 full regression (disclosed edit, cause): a CSV fetched as a blob and handed to a download link can be reported
    // by Chromium as net::ERR_ABORTED AFTER its 2xx response arrived; such a GET did not fail (the server answered, the file was saved)
    const res = await r.response().catch(() => null);
    if (r.method() === 'GET' && res && res.status() < 400 && /ERR_ABORTED/.test(r.failure()?.errorText ?? '')) return;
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

function dateShown(iso: string): RegExp {
  const [y, m, d] = iso.split('-').map(Number);
  const mon = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'][m - 1];
  return new RegExp(`${iso}|\\b${d} ${mon} ${y}\\b`);
}

/** A number as the screen may show it (1234.5 or 1,234.5). */
function numberShown(n: number): RegExp {
  const plain = String(n);
  const grouped = n.toLocaleString('en-US', { maximumFractionDigits: 3 });
  const esc = (s: string) => s.replace(/[.,]/g, (c) => `\\${c}`);
  return new RegExp(`${esc(plain)}|${esc(grouped)}`);
}

type PmView = { id: string; number: string; name: string; state: string; rowVersion: number; importBatchId?: string | null;
  triggers: { kind: string; active: boolean; params: Record<string, unknown> | null }[]; partLines?: { itemCode: string | null; quantity: number }[];
  instances: { id: string; assetId: string }[] };
type Forecast = { meterId: string; meterName: string; unit: string; nextDueValue: number; currentValue: number | null; forecastDate: string | null; enoughData: boolean };
type MeterSummary = { id: string; name: string; current: { value: number } | null };

async function pmView(page: Page, id: string): Promise<PmView> {
  const r = await apiJson<PmView>(page, 'GET', `${PM}/${id}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

async function pmsNamed(page: Page, name: string): Promise<{ id: string; number: string; name: string; state: string }[]> {
  const r = await apiJson<unknown>(page, 'GET', `${PM}?q=${encodeURIComponent(name)}`);
  expect(r.status).toBe(200);
  return items<{ id: string; number: string; name: string; state: string }>(r.body).filter((x) => x.name === name);
}

async function runningHours(page: Page, assetId: string): Promise<MeterSummary> {
  const r = await apiJson<{ meters: MeterSummary[] }>(page, 'GET', `/api/v1/assets/${assetId}/meters`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  const m = r.body.meters.find((x) => x.name === 'Running hours');
  expect(m, 'the seeded meter "Running hours" on CWP-01 (DevSeed.Meters)').toBeTruthy();
  return m!;
}

async function postReading(page: Page, meterId: string, value: number, minutesAgo: number): Promise<void> {
  const r = await apiJson<unknown>(page, 'POST', `/api/v1/meters/${meterId}/readings`, {
    value, observedAt: new Date(Date.now() - minutesAgo * 60_000).toISOString(), sourceRef: `e2e-r4-${stamp}-${value}`, note: null, clientTime: null, deviceId: null,
  });
  expect(r.status, JSON.stringify(r.body)).toBeLessThan(300);
}

async function forecast(page: Page, pmId: string): Promise<Forecast[]> {
  const r = await apiJson<{ items: Forecast[] }>(page, 'GET', `${PM}/${pmId}/meter-forecast`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body.items;
}

const pmForm = (page: Page) => page.locator('form[data-ww-form="pm-form"]');
const editor = (page: Page) => page.locator('form[data-ww-form="pm-trigger"]');
const wizard = (page: Page) => page.locator('form[data-ww-form="pm-import"]');
const action = (scope: Locator, name: string | RegExp) =>
  scope.getByRole('button', { name, exact: typeof name === 'string' }).or(scope.getByRole('link', { name, exact: typeof name === 'string' })).first();

async function pickAsset(page: Page, tag: string): Promise<void> {
  const f = pmForm(page);
  const search = f.getByLabel(/^(Add an asset|Asset|Search assets|Find asset)/).first();
  await search.fill(tag);
  await search.press('Enter');
  const results = f.getByLabel(/^(Matching assets|Results)/).first();
  if (await results.count()) {
    await expect(results.locator('option').filter({ hasText: tag }).first()).toBeAttached();
    await selectByText(results, new RegExp(tag));
  } else {
    await f.getByRole('option', { name: new RegExp(tag) }).or(f.getByRole('button', { name: new RegExp(tag) })).first().click();
  }
  await expect(f).toContainText(tag);
}

/** Opens the trigger editor for a new meter trigger (kind select or radio) and fills it. */
async function meterTrigger(page: Page, meterName: string, every: string): Promise<void> {
  const outside = pmForm(page).getByLabel(/^Add trigger/);
  if ((await outside.count()) && (await outside.first().evaluate((e) => e.tagName)) === 'SELECT') await selectByText(outside.first(), /^Meter$/);
  else if (!(await editor(page).count())) await main(page).getByRole('button', { name: 'Add trigger', exact: true }).click();
  const ed = editor(page);
  await expect(ed).toBeVisible();
  const kind = ed.getByLabel(/^(Kind|Trigger kind|Type|Add trigger)/);
  if ((await kind.count()) && (await kind.first().evaluate((e) => e.tagName)) === 'SELECT') await selectByText(kind.first(), /^Meter$/);
  else if (await ed.getByRole('radio', { name: 'Meter', exact: true }).count()) await ed.getByRole('radio', { name: 'Meter', exact: true }).check();
  const meter = ed.locator('select').filter({ has: page.locator('option', { hasText: meterName }) }).first();
  await expect(meter).toBeVisible();
  await selectByText(meter, new RegExp(meterName));
  await ed.getByLabel(/^(Every|Interval)/).first().fill(every);
  const b = ed.getByRole('button', { name: /^(Apply|Add|Add trigger|Save trigger|Done|Keep trigger)$/ });
  if (await b.count()) await b.last().click();
}

/** Adds one part line in the parts section (legend or heading starting "Parts"). */
async function partLine(page: Page, line: { code: string; description: string; quantity: string; unit: string }): Promise<void> {
  const sec = main(page).locator('fieldset, section').filter({ has: page.locator('legend, h2, h3').filter({ hasText: /^Parts?\b/i }) }).last();
  await action(main(page), /^Add (a )?part( line)?$/i).click();
  await sec.getByLabel(/^Item( code)?/).last().fill(line.code);
  await sec.getByLabel(/^Description/).last().fill(line.description);
  await sec.getByLabel(/^(Quantity|Qty)/).last().fill(line.quantity);
  const unit = sec.getByLabel(/^Unit/).last();
  if ((await unit.evaluate((e) => e.tagName)) === 'SELECT') {
    const values = await unit.locator('option').evaluateAll((os) => os.map((o) => (o as HTMLOptionElement).value).filter(Boolean));
    await unit.selectOption(values.find((v) => /each|ea|piece/i.test(v)) ?? values[0]);
  } else await unit.fill(line.unit);
}

async function savedId(page: Page): Promise<string> {
  await expect(page).toHaveURL(/\/scheduling\/pm\/[0-9a-f-]{36}(\/edit)?$/);
  return page.url().match(/\/scheduling\/pm\/([0-9a-f-]{36})/)![1];
}

async function confirmIfAsked(page: Page, name: RegExp): Promise<void> {
  const d = page.getByRole('dialog').filter({ has: page.getByRole('button', { name }) });
  if (await d.count()) await d.getByRole('button', { name }).last().click();
}

async function openTab(page: Page, name: string | RegExp): Promise<boolean> {
  const exact = typeof name === 'string';
  const t = main(page).getByRole('tab', { name, exact }).or(main(page).getByRole('link', { name, exact })).first();
  await t.waitFor({ state: 'visible', timeout: 5_000 }).catch(() => undefined);
  if (!(await t.count())) return false;
  await t.click();
  return true;
}

/** The meter forecast panel: on the page, or behind the "Meter forecast" or "Triggers" tab. */
async function forecastPanel(page: Page, meterName: string): Promise<Locator> {
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
  const heading = main(page).getByRole('heading', { name: /Meter forecast/i });
  if (!(await heading.count())) {
    if (!(await openTab(page, 'Meter forecast'))) await openTab(page, 'Triggers');
  }
  const panel = main(page).locator('section, article, .ww-card, li, dl').filter({ hasText: meterName }).filter({ hasText: /Forecast|Not enough data/i }).last();
  await expect(panel).toBeVisible();
  return panel;
}

// ------------------------------------------------------------------------------------------------ CSV helpers (RFC 4180, small)

function parseCsv(src: string): string[][] {
  const rows: string[][] = [];
  let row: string[] = [];
  let cell = '';
  let q = false;
  const s = src.replace(/^﻿/, '');
  for (let i = 0; i < s.length; i++) {
    const c = s[i];
    if (q) {
      if (c === '"' && s[i + 1] === '"') { cell += '"'; i++; } else if (c === '"') q = false; else cell += c;
    } else if (c === '"') q = true;
    else if (c === ',') { row.push(cell); cell = ''; }
    else if (c === '\n' || c === '\r') {
      if (c === '\r' && s[i + 1] === '\n') i++;
      row.push(cell); rows.push(row); row = []; cell = '';
    } else cell += c;
  }
  if (cell.length || row.length) { row.push(cell); rows.push(row); }
  return rows.filter((r) => r.some((x) => x.length));
}

const toCsv = (rows: string[][]) => rows.map((r) => r.map((c) => (/[",\r\n]/.test(c) ? `"${c.replace(/"/g, '""')}"` : c)).join(',')).join('\r\n') + '\r\n';

/** Header indexes of the PM identity columns. */
function columns(header: string[]): { name: number; keys: number[] } {
  const norm = header.map((h) => h.trim().toLowerCase().replace(/[\s-]+/g, '_'));
  const name = norm.findIndex((h) => h === 'name' || h === 'pm_name');
  expect(name, `a name column in ${header.join(', ')}`).toBeGreaterThanOrEqual(0);
  const keys = norm.map((h, i) => (/^(id|pm_id|number|pm_number|pm_schedule_number|import_batch_id)$/.test(h) ? i : -1)).filter((i) => i >= 0);
  return { name, keys };
}

/** A copy of `row` as a NEW PM (identity cleared, a new name). */
function asNew(header: string[], row: string[], name: string): string[] {
  const c = columns(header);
  const out = [...row];
  for (const k of c.keys) out[k] = '';
  out[c.name] = name;
  return out;
}

async function exportedCsv(page: Page): Promise<{ file: string; rows: string[][] }> {
  const [download] = await Promise.all([page.waitForEvent('download'), action(main(page), /^(Export CSV|Download CSV|Export)$/).click()]);
  expect(download.suggestedFilename(), 'the export file name').toMatch(/\.csv$/i);
  const p = await download.path();
  expect(p, 'the downloaded file').toBeTruthy();
  const file = readFileSync(p!, 'utf8');
  return { file, rows: parseCsv(file) };
}

async function chooseCsv(page: Page, name: string, content: string): Promise<void> {
  let input = wizard(page).locator('input[type="file"]');
  if (!(await input.count())) {
    await action(main(page), 'Back').click();
    input = wizard(page).locator('input[type="file"]');
  }
  await input.setInputFiles({ name, mimeType: 'text/csv', buffer: Buffer.from(content, 'utf8') });
}

async function preview(page: Page): Promise<void> {
  const go = main(page).getByRole('button', { name: /^(Preview|Next|Upload and preview|Upload|Preview again)$/ }).last();
  await go.click();
  await expect(main(page).locator('li.wz-step[aria-current="step"]')).toContainText('Preview');
}

/** The commit control (on the preview step, else after Next). */
async function commitControl(page: Page): Promise<Locator> {
  const commit = main(page).getByRole('button', { name: /^Commit( \d+ (rows?|schedules?))?$/ }).last();
  if (await commit.count()) return commit;
  const next = main(page).getByRole('button', { name: 'Next', exact: true }).last();
  if (await next.isEnabled()) {
    await next.click();
    return main(page).getByRole('button', { name: /^Commit( \d+ (rows?|schedules?))?$/ }).last();
  }
  return next;
}

/** The bad-row line in the preview: a row or item starting with its line number, or "Line n" / "Row n". */
const errorLine = (page: Page, line: number) =>
  main(page).locator('tbody tr, li').filter({ hasText: new RegExp(`^\\s*((Line|Row) )?${line}\\b|\\b(Line|Row) ${line}\\b`) }).first();

// ================================================================================================ 1. chained happy path

test('Run 4 R4 chain: meter-trigger PM with a part line through the form -> activate -> two readings -> meter forecast panel -> look-ahead parts forecast -> export CSV -> import with a bad row (nothing written) -> corrected file -> commit -> new PM listed', async ({ page }) => {
  test.setTimeout(900_000);
  const net = watch(page);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const asset = await cwp01(page);
  const meter = await runningHours(page, asset.id);
  const planName = `E2E R4 plan ${stamp}`;
  await publishedTemplate(page, planName, 'checklist', [step('check', 'Bearing temperature normal')]);
  const name = `E2E R4 meter PM ${stamp}`;
  const part = { code: `E2E-GR-${stamp}`, description: `E2E grease cartridge ${stamp}`, quantity: '2', unit: 'each' };

  // ---- PMS-04 / PMS-17: a new PM through the form with a meter trigger and a part line ----
  await page.goto('/scheduling/pm');
  await expect(page.getByRole('heading', { name: 'PM schedules', level: 1 })).toBeVisible();
  await action(main(page), /^(Add|New) PM schedule$/).click();
  await expect(page).toHaveURL(/\/scheduling\/pm\/new$/);
  const f = pmForm(page);
  await f.getByLabel(/^Name/).fill(name);
  await f.getByLabel(/^Description/).first().fill(`E2E synthetic PM ${stamp}`);
  await selectByText(f.getByLabel(/^Work order type/), /Routine PM/);
  await selectByText(f.getByLabel(/^Priority/), /Routine/);
  await selectByText(page.getByLabel(/^(Job plan|Checklist)/).first(), new RegExp(planName));
  await pickAsset(page, asset.tag);
  await meterTrigger(page, 'Running hours', '50');
  await partLine(page, part);
  await pmForm(page).getByRole('button', { name: /^Save as [Dd]raft$/ }).click();
  const id = await savedId(page);
  let v = await pmView(page, id);
  expect(v.name).toBe(name);
  const mt = v.triggers.find((t) => t.kind === 'meter' && t.active);
  expect(mt, 'the meter trigger is stored').toBeTruthy();
  expect(mt!.params?.['meterId'] ?? mt!.params?.['meter_id']).toBe(meter.id);
  expect(v.partLines?.map((l) => l.itemCode), 'the part line is stored').toContain(part.code);
  net.check('PM form (meter trigger, part line)');

  // ---- activate on the detail ----
  await page.goto(`/scheduling/pm/${id}`);
  await expect(page.getByRole('heading', { level: 1 })).toContainText(name);
  await action(main(page), 'Activate').click();
  await confirmIfAsked(page, /^Activate/);
  await expect.poll(async () => (await pmView(page, id)).state).toBe('active');
  v = await pmView(page, id);
  expect(v.instances.some((i) => i.assetId === asset.id), 'an instance on CWP-01').toBe(true);
  net.check('PM detail (activate)');

  // ---- PMS-20: two accepted readings on the meter (API set-up, newer and higher than the current reading) ----
  const base = Number(meter.current?.value ?? 0);
  await postReading(page, meter.id, base + 5, 2);
  await postReading(page, meter.id, base + 12, 1);

  // ---- PMS-04-AC2: the meter forecast panel on the detail, labelled "Forecast" (or "Not enough data") ----
  const fc = (await forecast(page, id)).find((x) => x.meterId === meter.id);
  expect(fc, 'the API forecast for the meter trigger').toBeTruthy();
  await page.goto(`/scheduling/pm/${id}`);
  const panel = await forecastPanel(page, 'Running hours');
  await expect(panel).toContainText(numberShown(fc!.nextDueValue));
  if (fc!.enoughData && fc!.forecastDate) {
    await expect(panel).toContainText(/Forecast/);
    await expect(panel).toContainText(dateShown(fc!.forecastDate));
  } else await expect(panel).toContainText(/Not enough data/i);
  if (fc!.currentValue !== null) await expect(panel).toContainText(numberShown(fc!.currentValue));
  await expect(panel.locator(`a[href$="/meters/${meter.id}"]`).first(), 'the meter history link').toBeVisible();
  net.check('PM detail (meter forecast)');

  // ---- PMS-17-AC1: the look-ahead "Parts forecast" tab, 90 days, lists the part; stock "Not tracked" ----
  const pf = await apiJson<{ items: { itemCode: string | null; quantity: number }[]; stock: string }>(page, 'GET', `${PM}/parts-forecast?days=90`);
  expect(pf.status, JSON.stringify(pf.body)).toBe(200);
  expect(pf.body.stock).toBe('not_tracked');
  expect(pf.body.items.some((x) => x.itemCode === part.code), 'the part is in the 90-day demand (API)').toBe(true);
  await page.goto('/scheduling/pm/lookahead');
  await expect(page.getByRole('heading', { level: 1 })).toContainText(/look-?ahead/i);
  const horizon = main(page).getByLabel(/^Horizon/).first();
  if ((await horizon.evaluate((e) => e.tagName)) === 'SELECT') await selectByText(horizon, /90/);
  else await main(page).getByLabel(/^90/).first().check();
  expect(await openTab(page, 'Parts forecast'), 'a Parts forecast tab').toBe(true);
  const partRow = main(page).locator('tbody tr, li').filter({ hasText: part.code }).first();
  await expect(partRow).toBeVisible();
  await expect(partRow).toContainText(/Not tracked/i);
  await expect(main(page)).toContainText(/Forecast/);
  net.check('Look-ahead (parts forecast)');

  // ---- PMS-18: the PM list filtered by the name -> Export CSV (download, .csv, holds the PM) ----
  await page.goto('/scheduling/pm');
  await main(page).getByLabel(/^Search/).fill(name);
  await main(page).getByLabel(/^Search/).press('Enter');
  await expect(main(page).locator('tbody tr').filter({ hasText: v.number }).first()).toBeVisible();
  const exp = await exportedCsv(page);
  expect(exp.file, 'the export holds the PM').toContain(name);
  const header = exp.rows[0];
  const mine = exp.rows.find((r) => r.includes(name));
  expect(mine, 'the PM row in the export').toBeTruthy();
  net.check('PM list (export)');

  // ---- PMS-18-AC1: import a file with one new row and one bad row: the preview shows the bad line, nothing is written ----
  const newName = `E2E R4 imported PM ${stamp}`;
  const good = asNew(header, mine!, newName);
  const bad = asNew(header, mine!, '');
  await action(main(page), /^(Import|Import CSV)$/).click();
  await expect(page).toHaveURL(/\/scheduling\/pm\/import$/);
  await expect(wizard(page)).toBeVisible();
  await chooseCsv(page, `pm-import-bad-${stamp}.csv`, toCsv([header, good, bad]));
  await preview(page);
  await expect(errorLine(page, 3), 'the bad row (line 3) with its reason').toBeVisible();
  const blocked = await commitControl(page);
  await expect(blocked, 'commit is not available while errors exist').toBeDisabled();
  expect(await pmsNamed(page, newName), 'the dry run wrote nothing').toHaveLength(0);
  net.check('Import (preview with a bad row)');

  // ---- a corrected file (the new row only) -> preview -> Commit -> the new PM is listed ----
  await chooseCsv(page, `pm-import-${stamp}.csv`, toCsv([header, good]));
  await preview(page);
  await expect(errorLine(page, 3), 'the corrected file has no line 3 error').toHaveCount(0);
  const commit = await commitControl(page);
  await expect(commit).toBeEnabled();
  await commit.click();
  await confirmIfAsked(page, /^Commit/);
  await expect.poll(async () => (await pmsNamed(page, newName)).length, { message: 'the imported PM exists' }).toBe(1);
  const imported = (await pmsNamed(page, newName))[0];
  const iv = await pmView(page, imported.id);
  expect(iv.importBatchId, 'stamped with the import batch').toBeTruthy();
  expect(iv.state, 'imported PMs arrive as Draft').toBe('draft');
  await page.goto('/scheduling/pm');
  await main(page).getByLabel(/^Search/).fill(newName);
  await main(page).getByLabel(/^Search/).press('Enter');
  await expect(main(page).locator('tbody tr').filter({ hasText: newName }).first()).toBeVisible();
  net.check('Import (commit) and list');
});

// ================================================================================================ negative (not in the watch-run)

test('negative PMS-18-AC1: an import preview with a bad row commits nothing', async ({ page }) => {
  test.setTimeout(240_000);
  const net = watch(page);
  net.allow('POST', /\/api\/v1\/scheduling\/pm\/import\/preview$/, [400, 422]);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  await page.goto('/scheduling/pm');
  await expect(page.getByRole('heading', { name: 'PM schedules', level: 1 })).toBeVisible();
  const [download] = await Promise.all([page.waitForEvent('download'), action(main(page), /^(Export CSV|Download CSV|Export)$/).click()]);
  const rows = parseCsv(readFileSync((await download.path())!, 'utf8'));
  expect(rows.length, 'the export has a header and at least one PM').toBeGreaterThan(1);
  const header = rows[0];
  const goodName = `E2E R4 never imported ${stamp}`;
  const file = toCsv([header, asNew(header, rows[1], goodName), asNew(header, rows[1], '')]);
  await action(main(page), /^(Import|Import CSV)$/).click();
  await expect(wizard(page)).toBeVisible();
  await chooseCsv(page, `pm-import-negative-${stamp}.csv`, file);
  await preview(page);
  await expect(errorLine(page, 3)).toBeVisible();
  const c = await commitControl(page);
  await expect(c).toBeDisabled();
  await c.click({ force: true }).catch(() => undefined);
  expect(await pmsNamed(page, goodName), 'nothing was written by the dry run, not even the valid row').toHaveLength(0);
  net.check('Import (negative)');
});

// ================================================================================================ @phone

test('@phone PMS-04-AC2 at 320 px: the PM detail meter forecast panel fits without sideways scroll and names the meter', async ({ browser }) => {
  test.setTimeout(240_000);
  const { ctx, page } = await as(browser, ADMIN, 320);
  try {
    const net = watch(page);
    const asset = await cwp01(page);
    const meter = await runningHours(page, asset.id);
    // an active PM with a meter trigger on the meter, else one made through the API (set-up only; the form is the desktop chain)
    let id: string | undefined;
    const list = await apiJson<unknown>(page, 'GET', `${PM}?state=active&q=${encodeURIComponent('E2E R4')}`);
    for (const s of items<{ id: string }>(list.body)) {
      const v = await pmView(page, s.id);
      if (v.state === 'active' && v.triggers.some((t) => t.kind === 'meter' && t.active)) { id = v.id; break; }
    }
    if (!id) {
      const plan = await publishedTemplate(page, `E2E R4 phone plan ${stamp}`, 'checklist', [step('check', 'Bearing temperature normal')]);
      const lk = await apiJson<{ types: { valueId: string; label: string }[]; priorities: { valueId: string; code: string }[] }>(page, 'GET', '/api/v1/work-orders/lookups');
      const detail = await apiJson<{ siteId: string }>(page, 'GET', `/api/v1/assets/${asset.id}`);
      const schedule = {
        name: `E2E R4 phone meter PM ${stamp}`, description: 'E2E synthetic PM', kind: 'maintenance',
        workOrderTypeId: (lk.body.types.find((t) => /Routine PM/.test(t.label)) ?? lk.body.types[0]).valueId,
        priorityId: (lk.body.priorities.find((p) => p.code === 'routine') ?? lk.body.priorities[0]).valueId, checklistTemplateId: plan.id, workOrderTemplateId: null,
        procedureRevision: 'Rev A', estimatedHours: 1, assigneeTeamId: null, leadTimeDays: 7, autoApprove: null, openOrderPolicy: 'create_new', seasonMonths: null,
        activeFrom: null, activeTo: null, regulated: false, hardMaxValue: null, hardMaxUnit: null, earliestAllowedValue: null, earliestAllowedUnit: null, sourceCitation: null,
        intervalEffectiveDate: null, hardMaxAction: null, earlyCompletionRule: null,
        targets: [{ targetType: 'asset', assetId: asset.id, assetClassId: null, locationId: null, siteId: detail.body.siteId }],
        triggers: [{ id: null, kind: 'meter', calendar: null, params: { meterId: meter.id, intervalValue: 50, countFrom: 'actual_reading', leadValue: 7, suppressWhileOpen: true }, active: true }],
        parentPmScheduleId: null, exclusionRoll: 'forward', partLines: [],
      };
      const made = await apiJson<{ id: string; rowVersion: number }>(page, 'POST', PM, { id: uuidV7(), schedule });
      expect(made.status, JSON.stringify(made.body)).toBeLessThan(300);
      const act = await apiJson<unknown>(page, 'POST', `${PM}/${made.body.id}/activate`, { rowVersion: made.body.rowVersion });
      expect(act.status, JSON.stringify(act.body)).toBe(200);
      id = made.body.id;
    }
    await page.goto(`/scheduling/pm/${id}`);
    const panel = await forecastPanel(page, 'Running hours');
    await expect(panel).toContainText(/Forecast|Not enough data/i);
    await page.waitForLoadState('networkidle');
    await fitsWidth(page, 'PM detail meter forecast at 320 px');
    net.check('PM detail meter forecast (phone)');
  } finally {
    await ctx.close();
  }
});
