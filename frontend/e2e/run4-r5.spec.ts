import { Browser, Locator, Page, expect, test } from '@playwright/test';
import { randomBytes } from 'node:crypto';
import { signIn, answeredOk } from './support';
import { apiJson } from './support-r2a';
import { fitsWidth, items, selectByText, woType } from './support-r2b';
import { ADMIN, as, main } from './support-r4b';
import { cwp01, move, publishedTemplate, step } from './support-r4a';
import { asPerson, supervisor } from './support-r6a';

// Run 4 round R5 (inspections: tracker, result and seal, existing certificates, pre-use checks, routes) on the live stack, seeded organization
// acme, as the seeded administrator Avery Admin; a Supervisor/Approver invited once per run (support-r6a.supervisor) activates the regulated
// PMs (separation of duties, PM3). The worker sweep is not part of the E2E: generation is through "Generate now" (look-ahead) or, for set-up
// only, POST /scheduling/pm/instances/{id}/generate.
// Items: WOM-50 (tracker instance, pass with certificate -> Passed -> sealed by a second person with Valid through; add existing certificate), PMS-22 (AC5 an entered
// certificate is tracked), PMS-23 (pre-use check with one fail -> exactly one defect order linked), PMS-24 (route with 2 stops through the
// route form, one order, a stop skipped with a reason on the order).
//   1. chained happy path (RV watch-run, one browser session; the Supervisor in a second context for activation only): a published job plan
//      (API set-up) -> a REGULATORY inspection PM (inspection_periodic, regulated, 12-month hard maximum, certificate required) on CWP-01 due in
//      3 days, lead 14 (API set-up; the PM form is the R2 chain) -> the Supervisor activates it -> look-ahead "Generate now" (UI) -> Inspections:
//      the Tracker row with the instance number, Due -> open it -> ins-result: Pass, performed today, contractor name and company, certificate
//      number, expiry in a year, certificate file uploaded -> Save result -> Passed (K97; the recorder has no enabled Seal) -> the invited
//      Supervisor/Approver (second context) opens the item and presses Seal -> Sealed and "Valid through" with the server's derived date
//      (out-of-band: sealed, certificate file id and number stored) -> Add existing certificate (ins-existing) for another seeded asset ->
//      the Tracker lists it Sealed (out-of-band: source entered) -> a pre-use PM (inspection_preuse, API set-up) on CWP-01 -> today's check on the
//      Pre-use checks tab -> Open -> ins-preuse: Pass, Fail ("A work order will be created"), Not applicable -> Submit -> the defect order shown
//      (out-of-band: one submission, all_pass false, ONE defect order that exists) -> New route (route form pm-route) with 2 stops (CWP-01 and
//      the other asset, each with the checklist) -> Save (out-of-band: kind route, 2 stops in order) -> activate -> "Generate now" -> the order
//      -> Skip stop on the second stop with a reason (wo-stop-skip) -> the line shows the reason and the header "1 stop(s) skipped"
//      (out-of-band: the line's outcome not_applicable with the reason).
//   Every page of the chain counts failed requests; the count must be 0 (no refusal is expected in the chain).
// Negative (second category, excluded from the RV watch-run): a pass without the required certificate is refused at the field and the
//   instance stays Due (out-of-band).
// @phone (320 x 640): the pre-use submit screen fits without sideways scroll; an all-pass submit makes no work order.
// Selectors: design/ui-spec/scr-ins-tracker-list.html ("Inspection tracker"), scr-ins-tracker-detail.html (form "ins-result": "Result",
// "Performed on", "New certificate number", "New expiry date", "Certificate file", "Save result"), scr-pm-route-form.html ("Route name",
// "Add stop", "Up" / "Down" / "Remove", "Save route"), scr-chk-inspection-record.html (Pass / Fail / Not applicable); contract (brief qa_r5b):
// forms ins-result, ins-existing, ins-addendum, ins-preuse, pm-route, wo-stop-skip; tabs Tracker / Pre-use checks / Routes; "Skip stop".
// QA assumptions (one line each): the regulated PM and the pre-use PM are API set-up (camelCase PmScheduleInput with certificateRequired and,
// for pre-use, a daily calendar trigger: contract gap, the per-working-day cadence has no input of its own); today's pre-use cycle is made by
// the sweep, else by the instance's generate route (contract gap: no on-demand cycle route is named); the result form's labels accept the
// mockup's "New certificate number" / "New expiry date" and the contract's "Certificate number" / "Certificate expiry"; the route form's key is
// "pm-route" (brief) or "pm-route-form" (mockup); the route form reuses the PM trigger editor (form "pm-trigger"); the route order is
// started (approve, start through the API) before a stop is skipped; another seeded asset is the first asset-search hit that is not CWP-01.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const PM = '/api/v1/scheduling/pm';
const INS = '/api/v1/scheduling/inspections';
const pdf = (t: string) => Buffer.from(`%PDF-1.4\n1 0 obj << /Type /Catalog >> endobj\n% ${t}\ntrailer << /Root 1 0 R >>\n%%EOF\n`, 'ascii');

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

function dateShown(iso: string): RegExp {
  const [y, m, d] = iso.split('-').map(Number);
  const mon = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'][m - 1];
  return new RegExp(`${iso}|\\b${d} ${mon} ${y}\\b`);
}

function localDate(tz: string, days = 0): string {
  const parts = new Intl.DateTimeFormat('en-CA', { timeZone: tz, year: 'numeric', month: '2-digit', day: '2-digit' }).formatToParts(new Date(Date.now() + days * 86_400_000));
  const v = (t: string) => parts.find((p) => p.type === t)!.value;
  return `${v('year')}-${v('month')}-${v('day')}`;
}

const action = (scope: Locator, name: string | RegExp) =>
  scope.getByRole('button', { name, exact: typeof name === 'string' }).or(scope.getByRole('link', { name, exact: typeof name === 'string' })).first();

async function openTab(page: Page, name: string): Promise<void> {
  const t = main(page).getByRole('tab', { name, exact: true }).or(main(page).getByRole('button', { name, exact: true }))
    .or(main(page).getByRole('link', { name, exact: true })).first();
  await t.waitFor({ state: 'visible', timeout: 10_000 });
  await t.click();
}

// ------------------------------------------------------------------------------------------------ API views

type PmView = { id: string; number: string; name: string; state: string; kind: string; rowVersion: number; certificateRequired?: boolean;
  instances: { id: string; assetId: string; siteTzId: string }[];
  stops?: { sequence: number; assetId: string | null; locationId: string | null; checklistTemplateId: string | null }[] };
type InsItem = { id: string; number: string; state: string; pmScheduleId: string | null; assetId: string | null; requirementName: string | null; source: string;
  validThroughLocalDate: string | null };
type InsView = InsItem & { certificateNumber: string | null; certificateFileId: string | null; certificateExpiryLocalDate: string | null; result: string | null };
type PreuseDue = { cycleId: string; pmScheduleId: string; assetId: string; dayLocalDate: string; status: string; submissionId: string | null;
  defectWorkOrderId: string | null; defectWorkOrderNumber: string | null };
type PreuseView = { cycleId: string; submissionId: string | null; allPass: boolean | null; defectWorkOrderId: string | null; defectWorkOrderNumber: string | null };
type Fact = { instanceId: string; workOrderId: string | null; workOrderNumber: string | null };
type WoLine = { lineId: string; assetId: string; outcome: string | null; skipReason?: string | null };

async function pmView(page: Page, id: string): Promise<PmView> {
  const r = await apiJson<PmView>(page, 'GET', `${PM}/${id}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

async function tracker(page: Page, query = ''): Promise<InsItem[]> {
  const r = await apiJson<{ items: InsItem[] }>(page, 'GET', `${INS}?tab=tracker${query}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body.items;
}

async function insView(page: Page, id: string): Promise<InsView> {
  const r = await apiJson<InsView>(page, 'GET', `${INS}/${id}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

async function preuseList(page: Page): Promise<PreuseDue[]> {
  const r = await apiJson<unknown>(page, 'GET', `${INS}/preuse`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return items<PreuseDue>(r.body);
}

async function facts(page: Page, pmId: string): Promise<Fact[]> {
  const r = await apiJson<unknown>(page, 'GET', `${PM}/cycles?pmScheduleId=${pmId}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return items<Fact>(r.body);
}

async function siteOf(page: Page, assetId: string): Promise<{ siteId: string; tz: string }> {
  const d = await apiJson<{ siteId: string; siteTimeZone?: string }>(page, 'GET', `/api/v1/assets/${assetId}`);
  expect(d.status).toBe(200);
  let tz = d.body.siteTimeZone;
  if (!tz) tz = (await apiJson<{ timeZone: string }>(page, 'GET', `/api/v1/scheduling/sites/${d.body.siteId}/time-zone`)).body.timeZone;
  return { siteId: d.body.siteId, tz: tz! };
}

/** A seeded asset other than CWP-01 (the first asset-search hit that is not CWP-01). */
async function otherAsset(page: Page): Promise<{ id: string; tag: string }> {
  for (const q of ['CWP', 'Pump', 'AHU', 'Boiler', 'Fan', 'AST']) {
    const r = await apiJson<unknown>(page, 'GET', `/api/v1/work-orders/asset-search?q=${q}`);
    if (r.status !== 200) continue;
    const hit = items<{ id: string; tag: string }>(r.body).find((a) => a.tag !== 'CWP-01');
    if (hit) return { id: hit.id, tag: hit.tag };
  }
  throw new Error('no seeded asset other than CWP-01 found through the asset search');
}

/** A PM created through the API (set-up). kind inspection_periodic (regulated, certificate required) or inspection_preuse. */
async function apiPm(page: Page, o: { name: string; kind: string; assetId: string; siteId: string; planId: string; anchor: string; regulated: boolean;
  certificateRequired: boolean; intervalUnit: string; intervalN: number; effective?: string }): Promise<PmView> {
  const lk = await apiJson<{ priorities: { valueId: string; code: string }[] }>(page, 'GET', '/api/v1/work-orders/lookups');
  const priorityId = lk.body.priorities.find((p) => p.code === 'routine')?.valueId ?? lk.body.priorities[0].valueId;
  const schedule = {
    name: o.name, description: `E2E synthetic inspection PM ${stamp}`, kind: o.kind, workOrderTypeId: await woType(page, /Routine PM/), priorityId,
    checklistTemplateId: o.planId, workOrderTemplateId: null, procedureRevision: 'Rev A', estimatedHours: 1, assigneeTeamId: null, leadTimeDays: 14, autoApprove: null,
    openOrderPolicy: 'create_new', seasonMonths: null, activeFrom: null, activeTo: null, regulated: o.regulated,
    hardMaxValue: o.regulated ? 12 : null, hardMaxUnit: o.regulated ? 'months' : null, earliestAllowedValue: null, earliestAllowedUnit: null,
    sourceCitation: o.regulated ? `E2E synthetic rule ${stamp} (not a real authority)` : null, intervalEffectiveDate: o.regulated ? o.effective ?? o.anchor : null,
    hardMaxAction: null, earlyCompletionRule: null,
    targets: [{ targetType: 'asset', assetId: o.assetId, assetClassId: null, locationId: null, siteId: o.siteId }],
    triggers: [{ id: null, kind: 'calendar', calendar: { intervalN: o.intervalN, intervalUnit: o.intervalUnit, mode: 'fixed', anchorDate: o.anchor }, params: null, active: true }],
    certificateRequired: o.certificateRequired,
    // R5b builder fix (K89): PmScheduleInput carries Regulatory / Authority / RequirementText; instances are generated only for regulatory = true
    regulatory: o.regulated, authority: o.regulated ? 'E2E synthetic authority' : null, requirementText: o.regulated ? 'E2E synthetic requirement text' : null,
  };
  const made = await apiJson<PmView>(page, 'POST', PM, { id: uuidV7(), schedule });
  expect(made.status, JSON.stringify(made.body)).toBeLessThan(300);
  return made.body;
}

async function activate(page: Page, id: string): Promise<PmView> {
  const v = await pmView(page, id);
  const act = await apiJson<PmView>(page, 'POST', `${PM}/${id}/activate`, { rowVersion: v.rowVersion });
  expect(act.status, JSON.stringify(act.body)).toBe(200);
  return pmView(page, id);
}

/** The Supervisor (a second person) activates a regulated PM written by Avery. */
async function activateAsSupervisor(admin: Page, browser: Browser, id: string): Promise<void> {
  const sup = await supervisor(admin, browser, stamp);
  const s = await asPerson(browser, sup);
  try {
    await activate(s.page, id);
  } finally {
    await s.ctx.close();
  }
  await expect.poll(async () => (await pmView(admin, id)).state).toBe('active');
}

/** Today's pre-use check of the PM (made by the sweep, else through the instance's generate route; set-up only). */
async function todaysCheck(page: Page, pm: PmView, assetId: string, today: string): Promise<PreuseDue> {
  const find = async () => (await preuseList(page)).find((x) => x.pmScheduleId === pm.id && x.assetId === assetId && x.dayLocalDate === today);
  let row = await find();
  if (!row) {
    const inst = (await pmView(page, pm.id)).instances.find((i) => i.assetId === assetId);
    expect(inst, 'the pre-use PM instance').toBeTruthy();
    let g = await apiJson<unknown>(page, 'POST', `${PM}/instances/${inst!.id}/generate`, {});
    if (g.status === 409) {
      // Gate 4 (disclosed edit): on a weekend or holiday the site has no pre-use check due; the set-up adds a one-day extra working day for today
      // through the site calendar API (the product rule is unchanged), then generates again
      const { siteId } = await siteOf(page, assetId);
      const ex = await apiJson<unknown>(page, 'POST', `/api/v1/sites/${siteId}/calendar/exceptions`,
        { date: today, kind: 'extra_working_day', start: '07:00', end: '15:00', repeatsYearly: false, note: 'E2E set-up: today is a working day for the pre-use check' });
      expect(ex.status, `extra working day for ${today}: ${JSON.stringify(ex.body)}`).toBeLessThan(300);
      g = await apiJson<unknown>(page, 'POST', `${PM}/instances/${inst!.id}/generate`, {});
    }
    expect(g.status, JSON.stringify(g.body)).toBeLessThan(300);
    await expect.poll(async () => !!(await find()), { message: `today's (${today}) pre-use check exists; today must be a working day at the site`, timeout: 15_000 }).toBe(true);
    row = await find();
  }
  return row!;
}

// ------------------------------------------------------------------------------------------------ screens

const resultForm = (page: Page) => page.locator('form[data-ww-form="ins-result"]');
const existingForm = (page: Page) => page.locator('form[data-ww-form="ins-existing"]');
const preuseForm = (page: Page) => page.locator('form[data-ww-form="ins-preuse"]');
const routeForm = (page: Page) => page.locator('form[data-ww-form="pm-route"], form[data-ww-form="pm-route-form"]').first();
const skipForm = (page: Page) => page.locator('form[data-ww-form="wo-stop-skip"]');

async function choose(scope: Locator, label: RegExp, option: RegExp): Promise<void> {
  const c = scope.getByLabel(label).first();
  if ((await c.count()) && (await c.evaluate((e) => e.tagName)) === 'SELECT') {
    await selectByText(c, option);
    return;
  }
  const group = scope.locator('fieldset, [role="radiogroup"]').filter({ has: scope.page().locator('legend').filter({ hasText: label }) }).first();
  await group.getByRole('radio', { name: option }).first().check();
}

/** Performed by a contractor (E13) when the form asks who performed it. */
async function contractorInspector(f: Locator): Promise<void> {
  const by = f.getByLabel(/^Performed by/).first();
  const radio = f.getByRole('radio', { name: /Contractor/ }).first();
  if (await radio.count()) await radio.check();
  else if (await by.count()) await selectByText(by, /Contractor/);
  else return;
  await f.getByLabel(/(Inspector name|^Name|Contractor name)/).first().fill('Jo Inspector (synthetic)');
  await f.getByLabel(/Company/).first().fill('Synthetic Boiler Services');
}

/** Picks an asset in a picker inside scope (search field, then a results select or an option/button). */
async function pickAssetIn(scope: Locator, tag: string): Promise<void> {
  const search = scope.getByLabel(/(Asset|Search assets|Find asset|Add an asset|Stop)/).and(scope.locator('input')).last();
  await search.fill(tag);
  await search.press('Enter');
  const results = scope.locator('select').filter({ has: scope.page().locator('option', { hasText: tag }) }).last();
  await results.or(scope.getByRole('option', { name: new RegExp(tag) })).or(scope.getByRole('button', { name: new RegExp(tag) })).first().waitFor({ timeout: 10_000 });
  if (await results.count()) await selectByText(results, new RegExp(tag));
  else await scope.getByRole('option', { name: new RegExp(tag) }).or(scope.getByRole('button', { name: new RegExp(tag) })).first().click();
}

async function generateNow(page: Page, pmNumber: string): Promise<void> {
  await page.goto('/scheduling/pm/lookahead');
  await expect(page.getByRole('heading', { level: 1 })).toContainText(/look-?ahead/i);
  const row = main(page).locator('tbody tr, li').filter({ hasText: pmNumber }).first();
  await expect(row).toBeVisible();
  await action(row, 'Generate now').click();
  await expect(main(page)).toContainText(/WO-(\d{4}-)?\d{6}/);
}

async function answerStep(f: Locator, label: string, choice: RegExp): Promise<void> {
  const group = f.locator('fieldset, [role="radiogroup"]').filter({ has: f.page().locator('legend').filter({ hasText: label }) }).first();
  await group.getByRole('radio', { name: choice }).first().check();
}

const submitCheck = (f: Locator) => f.getByRole('button', { name: /^(Submit|Submit check|Save inspection|Save|Submit inspection)$/ }).last();

// ================================================================================================ 1. chained happy path

test('Run 4 R5 chain: regulatory PM -> Generate now -> tracker instance -> pass with certificate file -> Passed -> second person seals -> Sealed with Valid through -> add existing certificate -> pre-use check with one fail -> one defect order -> route with 2 stops -> Generate now -> skip a stop with a reason', async ({ page, browser }) => {
  test.setTimeout(900_000);
  const net = watch(page);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const asset = await cwp01(page);
  const other = await otherAsset(page);
  const { siteId, tz } = await siteOf(page, asset.id);
  const today = localDate(tz);
  const plan = await publishedTemplate(page, `E2E R5 plan ${stamp}`, 'checklist', [step('check', 'Relief valve tested'), step('check', 'Gauge readable')]);

  // ---- WOM-50: a regulatory inspection PM (certificate required), activated by a second person, generated now ----
  const reg = await apiPm(page, { name: `E2E R5 pressure vessel ${stamp}`, kind: 'inspection_periodic', assetId: asset.id, siteId, planId: plan.id,
    anchor: localDate(tz, 3), regulated: true, certificateRequired: true, intervalUnit: 'months', intervalN: 12, effective: today });
  expect(reg.certificateRequired, 'certificate required is stored').toBe(true);
  await activateAsSupervisor(page, browser, reg.id);
  await generateNow(page, reg.number);
  net.check('Look-ahead (Generate now, regulatory PM)');
  await expect.poll(async () => (await tracker(page, `&assetId=${asset.id}`)).filter((i) => i.pmScheduleId === reg.id).length,
    { message: 'one tracker instance for the generated cycle' }).toBe(1);
  const inst = (await tracker(page, `&assetId=${asset.id}`)).find((i) => i.pmScheduleId === reg.id)!;
  expect(['due', 'scheduled']).toContain(inst.state);

  // ---- the Tracker lists the instance; open it ----
  await page.goto('/scheduling/inspections');
  await expect(page.getByRole('heading', { level: 1 })).toContainText(/Inspection/);
  await expect(main(page).getByText(/Due in 30/).first()).toBeVisible();
  const row = main(page).locator('tbody tr, li').filter({ hasText: inst.number }).first();
  await expect(row).toBeVisible();
  await expect(row).toContainText(/\b(Due|Scheduled)\b/);
  await row.getByRole('link').filter({ hasText: new RegExp(`${inst.number}|${asset.tag}|pressure vessel`) }).first().click();
  await expect(page).toHaveURL(new RegExp(`/scheduling/inspections/${inst.id}$`));
  await expect(page.getByRole('heading', { level: 1 })).toContainText(inst.number);
  net.check('Inspection tracker');

  // ---- WOM-50: record a pass with certificate number, expiry and an uploaded certificate file -> Sealed with Valid through ----
  const certNo = `E2E-CERT-${stamp}`;
  const expiry = localDate(tz, 365);
  const f = resultForm(page);
  await expect(f).toBeVisible();
  await contractorInspector(f);
  await choose(f, /^Result/, /^Pass(ed)?$/);
  await f.getByLabel(/^Performed on/).first().fill(today);
  await f.getByLabel(/Certificate (number|no)/i).first().fill(certNo);
  await f.getByLabel(/(expiry|Expires)/i).first().fill(expiry);
  await f.locator('input[type="file"]').first().setInputFiles({ name: `certificate-${stamp}.pdf`, mimeType: 'application/pdf', buffer: pdf(`certificate ${stamp}`) });
  const reason = f.getByLabel(/^Reason/);
  if (await reason.count()) await reason.first().fill('E2E: inspection performed and passed');
  await f.getByRole('button', { name: /^(Save result|Record result|Save)$/ }).last().click();
  // K97: the pass leaves the instance Passed; the recorder (Avery) is never offered an enabled Seal
  await expect.poll(async () => (await insView(page, inst.id)).state, { message: 'the pass moves the instance to Passed' }).toBe('passed');
  await page.reload();
  await expect(main(page)).toContainText(/\bPassed\b/);
  const ownSeal = main(page).getByRole('button', { name: /^Seal/ });
  if (await ownSeal.count()) await expect(ownSeal.first(), 'the recorder cannot seal their own pass').toBeDisabled();
  net.check('Inspection detail (pass recorded)');

  // ---- WOM-50-AC2 / K97: the second person (the invited Supervisor/Approver) seals ----
  {
    const sup = await supervisor(page, browser, stamp);
    const s = await asPerson(browser, sup);
    try {
      const supNet = watch(s.page);
      await s.page.goto(`/scheduling/inspections/${inst.id}`);
      await expect(s.page.getByRole('heading', { level: 1 })).toContainText(inst.number);
      await expect(main(s.page)).toContainText(/\bPassed\b/);
      const seal = main(s.page).getByRole('button', { name: /^Seal/ }).first();
      await expect(seal).toBeEnabled();
      await seal.click();
      const confirm = s.page.getByRole('dialog').getByRole('button', { name: /^(Seal|Seal inspection|Confirm|Yes)$/ });
      if (await confirm.count()) await confirm.last().click();
      await expect(main(s.page)).toContainText(/\bSealed\b/);
      supNet.check('Inspection detail (seal by the second person)');
    } finally {
      await s.ctx.close();
    }
  }
  await expect.poll(async () => (await insView(page, inst.id)).state, { message: 'the second person sealed the instance' }).toBe('sealed');
  const sealed = await insView(page, inst.id);
  expect(sealed.result).toBe('pass');
  expect(sealed.certificateNumber).toBe(certNo);
  expect(sealed.certificateFileId, 'the uploaded certificate file is linked').toBeTruthy();
  expect(sealed.validThroughLocalDate, 'valid through is derived').toBeTruthy();
  await page.reload();
  await expect(main(page)).toContainText(/\bSealed\b/);
  await expect(main(page)).toContainText(certNo);
  await expect(main(page)).toContainText(/Valid through/);
  await expect(main(page)).toContainText(dateShown(sealed.validThroughLocalDate!));
  await expect(resultForm(page), 'a sealed item has no result form').toHaveCount(0);
  net.check('Inspection detail (pass, sealed)');

  // ---- PMS-22-AC5 / spec 4.3: add an existing certificate for another asset ----
  const enteredName = `E2E R5 entered certificate ${stamp}`;
  await page.goto('/scheduling/inspections');
  await action(main(page), 'Add existing certificate').click();
  const ex = existingForm(page);
  await expect(ex).toBeVisible();
  await pickAssetIn(ex, other.tag);
  await ex.getByLabel(/^(Requirement|Inspection|Requirement name)/).first().fill(enteredName);
  const auth = ex.getByLabel(/^Authority/);
  if (await auth.count()) await auth.first().fill('E2E synthetic authority');
  await ex.getByLabel(/^Performed on/).first().fill(localDate(tz, -30));
  const inspector = ex.getByLabel(/(Inspector name|^Inspector)/);
  if (await inspector.count()) await inspector.first().fill('Jo Inspector (synthetic)');
  const company = ex.getByLabel(/Company/);
  if (await company.count()) await company.first().fill('Synthetic Boiler Services');
  await ex.getByLabel(/Certificate (number|no)/i).first().fill(`${certNo}-X`);
  await ex.getByLabel(/(expiry|Expires)/i).first().fill(localDate(tz, 200));
  await ex.getByRole('button', { name: /^(Add certificate|Save|Add|Save certificate|Add existing certificate)$/ }).last().click();
  await expect.poll(async () => (await tracker(page, `&assetId=${other.id}`)).filter((i) => i.requirementName === enteredName).length,
    { message: 'the entered certificate is tracked' }).toBe(1);
  const entered = (await tracker(page, `&assetId=${other.id}`)).find((i) => i.requirementName === enteredName)!;
  // G4-A4 (K97, conservative): an entered certificate is Passed until a DIFFERENT person with scheduling.approve seals it
  expect(entered.state).toBe('passed');
  expect(entered.source).toBe('entered');
  expect(entered.pmScheduleId).toBeNull();
  await page.reload();
  const enteredRow = main(page).locator('tbody tr, li').filter({ hasText: enteredName }).first();
  await expect(enteredRow).toBeVisible();
  await expect(enteredRow).toContainText(/\bPassed\b/);
  await page.goto(`/scheduling/inspections/${entered.id}`);
  const ownEnteredSeal = main(page).getByRole('button', { name: /^Seal/ });
  if (await ownEnteredSeal.count()) await expect(ownEnteredSeal.first(), 'the person who entered it cannot seal it').toBeDisabled();
  net.check('Add existing certificate');

  // ---- G4-A4 / K97: the second person (the invited Supervisor/Approver) seals the entered certificate through the same seal route ----
  {
    const sup = await supervisor(page, browser, stamp);
    const s = await asPerson(browser, sup);
    try {
      const supNet = watch(s.page);
      await s.page.goto(`/scheduling/inspections/${entered.id}`);
      await expect(main(s.page)).toContainText(/\bPassed\b/);
      const seal = main(s.page).getByRole('button', { name: /^Seal/ }).first();
      await expect(seal).toBeEnabled();
      await seal.click();
      const confirm = s.page.getByRole('dialog').getByRole('button', { name: /^(Seal|Seal inspection|Confirm|Yes)$/ });
      if (await confirm.count()) await confirm.last().click();
      await expect(main(s.page)).toContainText(/\bSealed\b/);
      supNet.check('Inspection detail (entered certificate sealed by the second person)');
    } finally {
      await s.ctx.close();
    }
  }
  await expect.poll(async () => (await insView(page, entered.id)).state, { message: 'the second person sealed the entered certificate' }).toBe('sealed');

  // ---- PMS-23: a pre-use PM; today's check with one fail -> exactly one defect order ----
  const pPlan = await publishedTemplate(page, `E2E R5 pre-use ${stamp}`, 'checklist', [step('check', 'Horn works'), step('check', 'Brakes hold'), step('check', 'Lights work')]);
  let pre = await apiPm(page, { name: `E2E R5 pre-use ${stamp}`, kind: 'inspection_preuse', assetId: asset.id, siteId, planId: pPlan.id, anchor: today, regulated: false,
    certificateRequired: false, intervalUnit: 'days', intervalN: 1 });
  pre = await activate(page, pre.id);
  const due = await todaysCheck(page, pre, asset.id, today);
  await page.goto('/scheduling/inspections');
  await openTab(page, 'Pre-use checks');
  const preRow = main(page).locator('tbody tr, li').filter({ hasText: pre.number }).or(main(page).locator('tbody tr, li').filter({ hasText: pre.name })).first();
  await expect(preRow).toBeVisible();
  await expect(preRow).toContainText(/\bDue\b/);
  await preRow.locator(`a[href$="/scheduling/inspections/preuse/${due.cycleId}"]`).first().click();
  await expect(page).toHaveURL(new RegExp(`/scheduling/inspections/preuse/${due.cycleId}$`));
  const pf = preuseForm(page);
  await expect(pf).toBeVisible();
  await answerStep(pf, 'Horn works', /^Pass$/);
  await answerStep(pf, 'Brakes hold', /^Fail$/);
  await answerStep(pf, 'Lights work', /^(Not applicable|N\/A)$/);
  await expect(main(page)).toContainText('A work order will be created');
  await submitCheck(pf).click();
  await expect.poll(async () => (await apiJson<PreuseView>(page, 'GET', `${INS}/preuse/${due.cycleId}`)).body.submissionId, { message: 'submitted' }).toBeTruthy();
  const pv = (await apiJson<PreuseView>(page, 'GET', `${INS}/preuse/${due.cycleId}`)).body;
  expect(pv.allPass).toBe(false);
  expect(pv.defectWorkOrderId, 'one defect order linked to the submission').toBeTruthy();
  const defect = await apiJson<{ number: string }>(page, 'GET', `/api/v1/work-orders/${pv.defectWorkOrderId}`);
  expect(defect.status).toBe(200);
  const rows = (await preuseList(page)).filter((x) => x.cycleId === due.cycleId);
  expect(rows.map((x) => x.defectWorkOrderId), 'exactly one defect order for the check').toEqual([pv.defectWorkOrderId]);
  await expect(main(page)).toContainText(defect.body.number);
  net.check('Pre-use check (one fail)');

  // ---- PMS-24: a route with 2 stops through the route form ----
  const routeName = `E2E R5 route ${stamp}`;
  await page.goto('/scheduling/routes/new');
  const rf = routeForm(page);
  await expect(rf).toBeVisible();
  await rf.getByLabel(/^(Route name|Name)/).first().fill(routeName);
  const site = rf.getByLabel(/^Site/);
  if ((await site.count()) && (await site.first().evaluate((e) => e.tagName)) === 'SELECT') {
    const opts = await site.first().locator('option').evaluateAll((os) => os.map((o) => (o as HTMLOptionElement).value).filter(Boolean));
    await site.first().selectOption(opts.includes(siteId) ? siteId : opts[0]);
  }
  const wt = rf.getByLabel(/^Work order type/);
  if (await wt.count()) await selectByText(wt.first(), /Routine PM/);
  const pr = rf.getByLabel(/^Priority/);
  if (await pr.count()) await selectByText(pr.first(), /Routine/);
  for (const tag of [asset.tag, other.tag]) {
    await action(main(page), /^Add stop$/).click();
    await pickAssetIn(rf, tag);
    const stopRow = rf.locator('tbody tr, ol > li, ul > li').filter({ hasText: tag }).last();
    await expect(stopRow).toBeVisible();
    const ck = stopRow.locator('select').filter({ has: page.locator('option', { hasText: `E2E R5 plan ${stamp}` }) }).first();
    await selectByText(ck, new RegExp(`E2E R5 plan ${stamp}`));
  }
  // the PM trigger panel (REUSE): daily, first due tomorrow (inside the lead window)
  let editor = page.locator('form[data-ww-form="pm-trigger"]');
  if (!(await editor.getByLabel(/^Every/).count())) {
    const kind = rf.getByLabel(/^Add trigger/);
    if ((await kind.count()) && (await kind.first().evaluate((e) => e.tagName)) === 'SELECT') await selectByText(kind.first(), /Calendar/);
    else await action(main(page), 'Add trigger').click();
    editor = page.locator('form[data-ww-form="pm-trigger"]');
  }
  await editor.getByLabel(/^Every/).last().fill('1');
  const unit = editor.getByLabel(/^(Unit|Interval unit|Every unit|Period)/);
  if (await unit.count()) await selectByText(unit.last(), /^Days?$/i);
  const fixed = editor.getByLabel(/fixed/i);
  if (await fixed.count()) {
    if ((await fixed.first().getAttribute('type')) === 'radio') await fixed.first().check();
    else await selectByText(fixed.first(), /fixed/i);
  }
  await editor.getByLabel(/^(First due date|Anchor)/).last().fill(localDate(tz, 1));
  const keep = editor.getByRole('button', { name: /^(Add|Add trigger|Apply|Save trigger|Done|Keep trigger)$/ });
  if (await keep.count()) await keep.last().click();
  const lead = rf.getByLabel(/^Lead/);
  if (await lead.count()) await lead.first().fill('14');
  await rf.getByRole('button', { name: /^(Save route|Save|Save as [Dd]raft)$/ }).last().click();
  await expect(page).toHaveURL(/\/scheduling\/(routes|pm)\/[0-9a-f-]{36}/);
  const routeId = page.url().match(/\/scheduling\/(?:routes|pm)\/([0-9a-f-]{36})/)![1];
  let route = await pmView(page, routeId);
  expect(route.kind).toBe('route');
  expect(route.name).toBe(routeName);
  expect([...(route.stops ?? [])].sort((a, b) => a.sequence - b.sequence).map((s) => s.assetId), 'two stops in order').toEqual([asset.id, other.id]);
  expect((route.stops ?? []).every((s) => s.checklistTemplateId === plan.id), 'each stop has its checklist').toBe(true);
  net.check('Route form');

  // ---- activate, Generate now: one order with a line per stop; skip the second stop with a reason ----
  if (route.state !== 'active') route = await activate(page, routeId);
  await generateNow(page, route.number);
  const fact = (await facts(page, routeId)).find((x) => x.workOrderId);
  expect(fact, 'the route order').toBeTruthy();
  const woId = fact!.workOrderId!;
  const wo = await apiJson<{ status: string; assets: WoLine[] }>(page, 'GET', `/api/v1/work-orders/${woId}`);
  expect(wo.body.assets.map((l) => l.assetId).sort(), 'one line per stop').toEqual([asset.id, other.id].sort());
  if (['draft', 'pending_approval'].includes(wo.body.status)) await move(page, woId, 'approve');
  if (['approved', 'planned', 'scheduled'].includes((await apiJson<{ status: string }>(page, 'GET', `/api/v1/work-orders/${woId}`)).body.status)) await move(page, woId, 'start');
  net.check('Look-ahead (Generate now, route)');
  await page.goto(`/work-orders/${woId}`);
  await expect(page.getByRole('heading', { level: 1 })).toContainText(fact!.workOrderNumber!);
  const stop = main(page).locator('tbody tr, li').filter({ hasText: other.tag }).first();
  await stop.getByRole('button', { name: /^Skip stop/ }).click();
  const sf = skipForm(page);
  await expect(sf).toBeVisible();
  const skipReason = `E2E: area closed for painting ${stamp}`;
  await sf.getByLabel(/^Reason/).first().fill(skipReason);
  await sf.getByRole('button', { name: /^(Skip stop|Skip|Save|Confirm)$/ }).last().click();
  await expect(main(page).locator('tbody tr, li').filter({ hasText: other.tag }).first()).toContainText(skipReason);
  // Developer, Gate 4 full regression (disclosed edit): the text sits directly before the next button's text (no word boundary after it)
  await expect(main(page)).toContainText(/\b1 stops? skipped/);
  const line = (await apiJson<{ assets: WoLine[] }>(page, 'GET', `/api/v1/work-orders/${woId}`)).body.assets.find((l) => l.assetId === other.id)!;
  expect(line.outcome).toBe('not_applicable');
  expect(line.skipReason).toBe(skipReason);
  net.check('Work order (skip stop)');
});

// ================================================================================================ negative (not in the watch-run)

test('negative WOM-50: a pass without the required certificate is refused at the field and the instance stays Due', async ({ page, browser }) => {
  test.setTimeout(300_000);
  const net = watch(page);
  net.allow('POST', /\/api\/v1\/scheduling\/inspections\/[0-9a-f-]{36}\/result$/, [400, 409, 422]);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const asset = await cwp01(page);
  const { siteId, tz } = await siteOf(page, asset.id);
  const plan = await publishedTemplate(page, `E2E R5 neg plan ${stamp}`, 'checklist', [step('check', 'Relief valve tested')]);
  const pm = await apiPm(page, { name: `E2E R5 neg vessel ${stamp}`, kind: 'inspection_periodic', assetId: asset.id, siteId, planId: plan.id, anchor: localDate(tz, 2),
    regulated: true, certificateRequired: true, intervalUnit: 'months', intervalN: 12, effective: localDate(tz) });
  await activateAsSupervisor(page, browser, pm.id);
  const instId = (await pmView(page, pm.id)).instances.find((i) => i.assetId === asset.id)!.id;
  const g = await apiJson<unknown>(page, 'POST', `${PM}/instances/${instId}/generate`, {});
  expect(g.status, JSON.stringify(g.body)).toBeLessThan(300);
  await expect.poll(async () => (await tracker(page, `&assetId=${asset.id}`)).filter((i) => i.pmScheduleId === pm.id).length).toBe(1);
  const inst = (await tracker(page, `&assetId=${asset.id}`)).find((i) => i.pmScheduleId === pm.id)!;
  await page.goto(`/scheduling/inspections/${inst.id}`);
  const f = resultForm(page);
  await expect(f).toBeVisible();
  await contractorInspector(f);
  await choose(f, /^Result/, /^Pass(ed)?$/);
  await f.getByLabel(/^Performed on/).first().fill(localDate(tz));
  await f.getByRole('button', { name: /^(Save result|Record result|Save)$/ }).last().click();
  await expect(f.locator('.ww-error, [role="alert"]').filter({ hasText: /certificate/i }).first().or(
    page.getByRole('alert').filter({ hasText: /certificate/i }).first()).first()).toBeVisible(); // R5b builder fix: .or() of two matches needs .first() (strict mode)
  const after = await insView(page, inst.id);
  expect(['due', 'scheduled'], 'the instance is not sealed').toContain(after.state);
  expect(after.result).toBeNull();
  net.check('Inspection detail (negative)');
});

// ================================================================================================ @phone

test('@phone PMS-23 at 320 px: the pre-use submit fits without sideways scroll; an all-pass submit makes no work order', async ({ browser }) => {
  test.setTimeout(300_000);
  const { ctx, page } = await as(browser, ADMIN, 320);
  try {
    const net = watch(page);
    const other = await otherAsset(page);
    const { siteId, tz } = await siteOf(page, other.id);
    const today = localDate(tz);
    const plan = await publishedTemplate(page, `E2E R5 phone pre-use ${stamp}`, 'checklist', [step('check', 'Horn works'), step('check', 'Brakes hold')]);
    let pm = await apiPm(page, { name: `E2E R5 phone pre-use ${stamp}`, kind: 'inspection_preuse', assetId: other.id, siteId, planId: plan.id, anchor: today,
      regulated: false, certificateRequired: false, intervalUnit: 'days', intervalN: 1 });
    pm = await activate(page, pm.id);
    const due = await todaysCheck(page, pm, other.id, today);
    await page.goto(`/scheduling/inspections/preuse/${due.cycleId}`);
    const f = preuseForm(page);
    await expect(f).toBeVisible();
    await page.waitForLoadState('networkidle');
    await fitsWidth(page, 'Pre-use submit at 320 px');
    await answerStep(f, 'Horn works', /^Pass$/);
    await answerStep(f, 'Brakes hold', /^Pass$/);
    await expect(main(page)).not.toContainText('A work order will be created');
    await submitCheck(f).click();
    await expect.poll(async () => (await apiJson<PreuseView>(page, 'GET', `${INS}/preuse/${due.cycleId}`)).body.submissionId).toBeTruthy();
    const v = (await apiJson<PreuseView>(page, 'GET', `${INS}/preuse/${due.cycleId}`)).body;
    expect(v.allPass).toBe(true);
    expect(v.defectWorkOrderId, 'an all-pass check makes no work order').toBeNull();
    await fitsWidth(page, 'Pre-use submitted at 320 px');
    net.check('Pre-use submit (phone)');
  } finally {
    await ctx.close();
  }
});
