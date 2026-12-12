import { Locator, Page, expect, test } from '@playwright/test';
import { randomBytes } from 'node:crypto';
import { signIn, answeredOk } from './support';
import { apiJson } from './support-r2a';
import { firstSite, fitsWidth, items, selectByText, woType } from './support-r2b';
import { ADMIN, as, main } from './support-r4b';
import { cwp01, move, publishedTemplate, record, step, steps } from './support-r4a';
import { closeoutForm, sigDialog } from './support-r6a';

// Run 4 round R3 (PM generation, completion, skip, look-ahead, compliance facts) on the live stack, seeded organization acme, as the seeded
// administrator Avery Admin. The worker sweep is not part of the E2E: generation is through "Generate now".
// Items: PMS-10 (AC3 generate now once, AC6 look-ahead), PMS-11 (AC1 lateness shown as "on time"), PMS-12 (AC4 skip with a reason), PMS-16
// (AC1-AC3 the finding on the closeout), PLN-14 (AC1 the fact listed on the compliance screen), PLN-10 / PMS-22 (pm_overdue_regulated is
// always on in the existing notification preferences).
//   1. chained happy path (RV watch-run, one browser session): a published job plan and a non-regulated monthly PM on CWP-01 whose first due
//      is inside the lead window (anchor today + 3 days in the site zone, lead 14) created and activated through the API (the PM form itself
//      is the R2 chain) -> the look-ahead lists it with its due date -> Generate now makes ONE order (out-of-band: one cycle, one order) ->
//      the second press shows the same order -> open the order -> started through the API (approve when needed, start, steps passed) ->
//      the closeout with finding Minor and a note -> the cycle is completed with finding minor (out-of-band) -> the PM detail Cycles tab
//      shows the completed cycle with "Minor" -> the compliance screen lists the fact "on time" -> skip the next cycle with a reason (the
//      instance advances or the cycle is recorded skipped, out-of-band).
//   Every page of the chain counts failed requests; the count must be 0.
// Negative (second category, excluded from the RV watch-run): Skip this cycle without a reason is refused at the field and nothing changes.
// @phone (320 x 640): the look-ahead fits without sideways scroll and lists the cycle with its due date.
// Selectors: design/ui-spec/scr-pm-lookahead.html ("Horizon"), scr-pm-detail.html (tabs Instances / Cycles), scr-pm-compliance.html,
// scr-wom-closeout.html (form "wom-closeout", "Mark Completed"); contract (brief qa_r3b): "Generate now", "Skip this cycle" (dialog form
// "pm-skip", "Reason"), the PM finding "Nothing found" / "Minor" / "Major", the note for Minor and Major, routes /scheduling/pm/lookahead and
// /scheduling/pm/compliance.
// QA assumptions (one line each): the PM finding group is the fieldset / radiogroup holding "Minor" and "Major"; the existing Run 3 finding
// (Nothing found / Found something) is answered "Nothing found" when it is still shown; the finding note is the text field inside the PM
// group or labelled "Note" / "Finding note"; the skip dialog's submit is "Skip this cycle", "Skip" or "Confirm"; a zone label is the IANA id
// or its short name; the order link in the look-ahead row is a link to /work-orders/{id}.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const PM = '/api/v1/scheduling/pm';

/** A version 7 UUID (time-ordered), as the API requires for client ids (frontend builder R3b: crypto.randomUUID() is v4 and is refused 422; copy of run4-r1's helper). */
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

type PmView = { id: string; number: string; name: string; state: string; rowVersion: number; instances: { id: string; assetId: string; nextDueLocalDate: string | null; siteTzId: string }[] };
type Fact = { id: string; instanceId: string; workOrderId: string | null; workOrderNumber: string | null; outcome: string; onTime: boolean; findingLevel: string | null; dueLocalDate: string };

async function pmView(page: Page, id: string): Promise<PmView> {
  const r = await apiJson<PmView>(page, 'GET', `${PM}/${id}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

async function facts(page: Page, pmId: string): Promise<Fact[]> {
  const r = await apiJson<unknown>(page, 'GET', `${PM}/cycles?pmScheduleId=${pmId}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return items<Fact>(r.body);
}

/** A non-regulated monthly fixed PM on one asset, created and activated through the API (lead 14 days). */
async function activePm(page: Page, name: string, asset: { id: string }, siteId: string, planId: string, anchor: string): Promise<PmView> {
  const lk = await apiJson<{ priorities: { valueId: string; code: string }[] }>(page, 'GET', '/api/v1/work-orders/lookups');
  const priorityId = lk.body.priorities.find((p) => p.code === 'routine')?.valueId ?? lk.body.priorities[0].valueId;
  const schedule = {
    name, description: `E2E synthetic PM ${stamp}`, kind: 'maintenance', workOrderTypeId: await woType(page, /Routine PM/), priorityId, checklistTemplateId: planId,
    workOrderTemplateId: null, procedureRevision: 'Rev A', estimatedHours: 1, assigneeTeamId: null, leadTimeDays: 14, autoApprove: null, openOrderPolicy: 'create_new',
    seasonMonths: null, activeFrom: null, activeTo: null, regulated: false, hardMaxValue: null, hardMaxUnit: null, earliestAllowedValue: null, earliestAllowedUnit: null,
    sourceCitation: null, intervalEffectiveDate: null, hardMaxAction: null, earlyCompletionRule: null,
    targets: [{ targetType: 'asset', assetId: asset.id, assetClassId: null, locationId: null, siteId }],
    triggers: [{ id: null, kind: 'calendar', calendar: { intervalN: 1, intervalUnit: 'months', mode: 'fixed', anchorDate: anchor }, params: null, active: true }],
  };
  const made = await apiJson<PmView>(page, 'POST', PM, { id: uuidV7(), schedule });
  expect(made.status, JSON.stringify(made.body)).toBeLessThan(300);
  const act = await apiJson<PmView>(page, 'POST', `${PM}/${made.body.id}/activate`, { rowVersion: made.body.rowVersion });
  expect(act.status, JSON.stringify(act.body)).toBe(200);
  return pmView(page, made.body.id);
}

/** Drives an order to In progress (approve when needed, start) and passes every pending check step (R3Support.ReadyAsync, through the API). */
async function ready(page: Page, id: string): Promise<void> {
  const status = async () => (await apiJson<{ status: string }>(page, 'GET', `/api/v1/work-orders/${id}`)).body.status;
  if (['draft', 'pending_approval'].includes(await status())) await move(page, id, 'approve');
  if (['approved', 'planned', 'scheduled'].includes(await status())) await move(page, id, 'start');
  expect(await status()).toBe('in_progress');
  for (const s of (await steps(page, id)).all) {
    if (s.result && s.result !== 'pending') continue;
    await record(page, id, s, s.stepType === 'check' ? 'passed' : 'done', s.stepType === 'number' ? '1' : s.stepType === 'text' ? 'ok' : null);
  }
}

const action = (scope: Locator, name: string | RegExp) =>
  scope.getByRole('button', { name, exact: typeof name === 'string' }).or(scope.getByRole('link', { name, exact: typeof name === 'string' })).first();

async function openTab(page: Page, name: string): Promise<void> {
  const t = main(page).getByRole('tab', { name, exact: true }).or(main(page).getByRole('link', { name, exact: true })).first();
  // frontend builder R3b: wait for the lazy page to draw its tabs; count() right after goto saw none and skipped the click
  await t.waitFor({ state: 'visible', timeout: 10_000 }).catch(() => undefined);
  if (await t.count()) await t.click();
}

/** The PM finding group on the closeout (holds Minor and Major). */
const pmFinding = (page: Page) =>
  closeoutForm(page).locator('fieldset, [role="radiogroup"], [role="group"]')
    .filter({ has: page.getByText('Minor', { exact: true }) }).filter({ has: page.getByText('Major', { exact: true }) }).last();

const pick = (scope: Locator, name: string) => scope.getByRole('radio', { name, exact: true }).or(scope.getByRole('button', { name, exact: true })).first();

/** Answers the existing Run 3 finding ("Nothing found" / "Found something") when it is still shown beside the PM finding. */
async function answerExistingFinding(page: Page): Promise<void> {
  const base = closeoutForm(page).locator('fieldset').filter({ hasText: 'Found something' }).filter({ hasNotText: 'Major' });
  if (await base.count()) await base.first().getByRole('radio', { name: 'Nothing found', exact: true }).check();
}

/** The skip dialog form. */
const skipForm = (page: Page) => page.locator('form[data-ww-form="pm-skip"]').first();

async function giveSkipReason(page: Page, words: string): Promise<void> {
  const f = skipForm(page);
  const reason = f.getByLabel(/^Reason/).first();
  if ((await reason.evaluate((e) => e.tagName)) === 'SELECT') {
    const values = await reason.locator('option').evaluateAll((os) => os.map((o) => (o as HTMLOptionElement).value).filter(Boolean));
    expect(values.length, 'a skip reason in the list').toBeGreaterThan(0);
    await reason.selectOption(values[0]);
    const more = f.locator('textarea');
    if (await more.count()) await more.first().fill(words);
  } else await reason.fill(words);
}

const skipSubmit = (page: Page) =>
  skipForm(page).getByRole('button', { name: /^(Skip this cycle|Skip cycle|Skip|Confirm)$/ })
    .or(page.getByRole('dialog').getByRole('button', { name: /^(Skip this cycle|Skip cycle|Skip|Confirm)$/ })).last();

// ================================================================================================ 1. chained happy path

test('Run 4 R3 chain: PM in the lead window -> look-ahead -> Generate now makes one order (twice) -> start -> closeout with finding Minor -> Cycles tab -> compliance "on time" -> skip the next cycle with a reason', async ({ page }) => {
  test.setTimeout(600_000);
  const net = watch(page);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const north = await firstSite(page);
  const tz = (await apiJson<{ timeZone: string }>(page, 'GET', `/api/v1/scheduling/sites/${north.id}/time-zone`)).body.timeZone;
  const asset = await cwp01(page);
  const assetSite = (await apiJson<{ siteId?: string }>(page, 'GET', `/api/v1/assets/${asset.id}`)).body.siteId ?? north.id;
  const plan = await publishedTemplate(page, `E2E R3 plan ${stamp}`, 'checklist', [step('check', 'Belt tension ok')]);
  const anchor = localDate(tz, 3);
  const name = `E2E R3 PM ${stamp}`;
  const pm = await activePm(page, name, asset, assetSite, plan.id, anchor);
  const inst = pm.instances.find((i) => i.assetId === asset.id)!;
  expect(inst, 'the instance on CWP-01').toBeTruthy();

  // ---- PMS-10-AC6: the look-ahead (default 30 days) lists the cycle with its due date ----
  await page.goto('/scheduling/pm/lookahead');
  await expect(page.getByRole('heading', { level: 1 })).toContainText(/look-?ahead/i);
  await expect(main(page).getByLabel(/^Horizon/).first()).toBeVisible();
  const row = main(page).locator('tbody tr, li').filter({ hasText: pm.number }).first();
  await expect(row).toBeVisible();
  await expect(row).toContainText(dateShown(anchor));
  await expect(row).toContainText(asset.tag);
  net.check('Look-ahead');

  // ---- PMS-10-AC3: Generate now makes ONE order; the second press shows the same order ----
  await action(row, 'Generate now').click();
  // frontend builder R3b: the live number is "WO-" and 6 digits (numbering sequence, baseline-config); the year form is the unit fixtures'
  await expect(main(page)).toContainText(/WO-(\d{4}-)?\d{6}/);
  let cyc = await facts(page, pm.id);
  const generated = cyc.filter((c) => c.instanceId === inst.id && c.workOrderId);
  expect(generated, 'one generated cycle with its order').toHaveLength(1);
  const wo = { id: generated[0].workOrderId!, number: generated[0].workOrderNumber! };
  await expect(main(page)).toContainText(wo.number);
  const again = row.getByRole('button', { name: 'Generate now', exact: true });
  if ((await again.count()) && (await again.isEnabled())) {
    await again.click();
    await expect(main(page)).toContainText(wo.number);
  }
  cyc = await facts(page, pm.id);
  expect(cyc.filter((c) => c.instanceId === inst.id && c.workOrderId).map((c) => c.workOrderId), 'still one order').toEqual([wo.id]);
  net.check('Generate now');

  // ---- open the order from the look-ahead; start it (API set-up: approve when needed, start, steps passed) ----
  await main(page).locator(`a[href$="/work-orders/${wo.id}"]`).first().click();
  await expect(page).toHaveURL(new RegExp(`/work-orders/${wo.id}$`));
  await expect(page.getByRole('heading', { level: 1 })).toContainText(wo.number);
  await ready(page, wo.id);
  net.check('Work order detail');

  // ---- PMS-16: the closeout asks the finding (none chosen); Minor with a note ----
  await page.goto(`/work-orders/${wo.id}/closeout`);
  const group = pmFinding(page);
  await expect(group).toBeVisible();
  for (const n of ['Nothing found', 'Minor', 'Major']) {
    const c = pick(group, n);
    await expect(c).toBeVisible();
    const on = (await c.getAttribute('aria-pressed')) === 'true' || (await c.getAttribute('aria-checked')) === 'true'
      || ((await c.getAttribute('type')) === 'radio' && (await c.isChecked()));
    expect(on, `${n} is not preselected`).toBe(false);
  }
  await answerExistingFinding(page);
  const before = await closeoutForm(page).locator('textarea, input[type="text"]').evaluateAll((xs) => xs.map((x) => x.id));
  await pick(group, 'Minor').click();
  const note = `E2E bearing slightly noisy ${stamp}`;
  const inGroup = group.locator('textarea, input[type="text"]');
  if (await inGroup.count()) await inGroup.first().fill(note);
  else {
    const now = await closeoutForm(page).locator('textarea, input[type="text"]').evaluateAll((xs) => xs.map((x) => x.id));
    const fresh = now.find((id) => id && !before.includes(id));
    expect(fresh, 'a finding note appears for Minor').toBeTruthy();
    await page.locator(`[id="${fresh}"]`).fill(note);
  }
  await closeoutForm(page).getByRole('button', { name: /^(Confirm|Mark complete(d)?)$/i }).last().click();
  const sig = sigDialog(page);
  if (await sig.isVisible().catch(() => false)) await sig.getByRole('button', { name: /^Sign$/ }).click();
  await expect(page).not.toHaveURL(/\/closeout$/, { timeout: 30_000 });
  await expect.poll(async () => (await facts(page, pm.id)).find((c) => c.workOrderId === wo.id)?.outcome).toBe('completed');
  const done = (await facts(page, pm.id)).find((c) => c.workOrderId === wo.id)!;
  expect(done.findingLevel).toBe('minor');
  expect(done.onTime).toBe(true);
  net.check('Closeout with finding');

  // ---- the PM detail Cycles tab shows the completed cycle with the finding ----
  await page.goto(`/scheduling/pm/${pm.id}`);
  await openTab(page, 'Cycles');
  const cycleRow = main(page).locator('tbody tr, li').filter({ hasText: wo.number }).first();
  await expect(cycleRow).toBeVisible();
  await expect(cycleRow).toContainText(/Completed/i);
  await expect(cycleRow).toContainText('Minor');
  await expect(cycleRow).toContainText(dateShown(done.dueLocalDate));
  net.check('PM detail Cycles');

  // ---- PLN-14-AC1 / PMS-11-AC1: the compliance screen lists the fact "on time"; never "compliant" ----
  await page.goto('/scheduling/pm/compliance');
  const fact = main(page).locator('tbody tr, li').filter({ hasText: wo.number }).first();
  await expect(fact).toBeVisible();
  await expect(fact).toContainText(/on time/i);
  await expect(fact).toContainText('Minor');
  await expect(main(page)).toContainText('Completed by due date');
  expect(await main(page).textContent(), 'never "compliant"').not.toMatch(/\bcompliant\b/i);
  net.check('Compliance');

  // ---- PMS-12-AC4: skip the next cycle of this non-regulated PM with a reason ----
  const due0 = (await pmView(page, pm.id)).instances.find((i) => i.id === inst.id)!.nextDueLocalDate;
  await page.goto(`/scheduling/pm/${pm.id}`);
  await openTab(page, 'Instances');
  const instRow = main(page).locator('tbody tr').filter({ hasText: asset.tag }).first();
  const skip = (await instRow.count()) ? action(instRow, 'Skip this cycle') : action(main(page), 'Skip this cycle');
  await skip.click();
  await expect(skipForm(page)).toBeVisible();
  await giveSkipReason(page, `E2E line refit ${stamp}`);
  await skipSubmit(page).click();
  await expect(skipForm(page)).toBeHidden();
  await expect.poll(async () => {
    const due = (await pmView(page, pm.id)).instances.find((i) => i.id === inst.id)!.nextDueLocalDate;
    const skipped = (await facts(page, pm.id)).some((c) => c.instanceId === inst.id && c.outcome === 'skipped');
    return due !== due0 || skipped;
  }, { message: 'the cycle is skipped (instance advanced or a skipped cycle recorded)' }).toBe(true);
  net.check('Skip this cycle');
});

// ================================================================================================ PLN-10 / PMS-22: regulated overdue cannot be muted

test('PLN-10-AC3: the notification preferences show "Regulated preventive maintenance overdue" as always on, with no switch', async ({ page }) => {
  const net = watch(page);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const prefs = await apiJson<{ types: { typeCode: string; typeName: string; emergency: boolean }[] }>(page, 'GET', '/api/v1/notifications/preferences');
  expect(prefs.status).toBe(200);
  const t = prefs.body.types.find((x) => x.typeCode === 'pm_overdue_regulated');
  expect(t, 'pm_overdue_regulated is a notification type').toBeTruthy();
  expect(t!.emergency, 'pm_overdue_regulated cannot be muted').toBe(true);
  await page.goto('/account/notifications');
  const row = main(page).locator('tbody tr').filter({ hasText: t!.typeName }).first();
  await expect(row).toBeVisible();
  await expect(row).toContainText('Always on');
  await expect(row.getByRole('checkbox')).toHaveCount(0);
  net.check('Notification preferences');
});

// ================================================================================================ negative (not in the watch-run)

test('negative PMS-12-AC4: Skip this cycle without a reason is refused at the field and the instance does not change', async ({ page }) => {
  const net = watch(page);
  net.allow('POST', /\/api\/v1\/scheduling\/pm\/instances\/[^/]+\/skip$/, [400, 422]);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const north = await firstSite(page);
  const tz = (await apiJson<{ timeZone: string }>(page, 'GET', `/api/v1/scheduling/sites/${north.id}/time-zone`)).body.timeZone;
  const asset = await cwp01(page);
  const assetSite = (await apiJson<{ siteId?: string }>(page, 'GET', `/api/v1/assets/${asset.id}`)).body.siteId ?? north.id;
  const plan = await publishedTemplate(page, `E2E R3 neg plan ${stamp}`, 'checklist', [step('check', 'Guard in place')]);
  const pm = await activePm(page, `E2E R3 PM skip negative ${stamp}`, asset, assetSite, plan.id, localDate(tz, 40));
  const inst = pm.instances.find((i) => i.assetId === asset.id)!;
  await page.goto(`/scheduling/pm/${pm.id}`);
  await openTab(page, 'Instances');
  const instRow = main(page).locator('tbody tr').filter({ hasText: asset.tag }).first();
  await ((await instRow.count()) ? action(instRow, 'Skip this cycle') : action(main(page), 'Skip this cycle')).click();
  await expect(skipForm(page)).toBeVisible();
  await skipSubmit(page).click();
  await expect(skipForm(page).locator('.ww-error').first()).toBeVisible();
  await expect(skipForm(page)).toContainText(/reason/i);
  const after = await pmView(page, pm.id);
  expect(after.instances.find((i) => i.id === inst.id)!.nextDueLocalDate, 'the instance is unchanged').toBe(inst.nextDueLocalDate);
  expect((await facts(page, pm.id)).filter((c) => c.outcome === 'skipped'), 'nothing skipped').toHaveLength(0);
  net.check('Skip (negative)');
});

// ================================================================================================ @phone

test('@phone PMS-10-AC6 at 320 px: the look-ahead fits without sideways scroll and lists cycles with their due date', async ({ browser }) => {
  test.setTimeout(240_000);
  const { ctx, page } = await as(browser, ADMIN, 320);
  try {
    const net = watch(page);
    const la = await apiJson<unknown>(page, 'GET', `${PM}/lookahead?days=90`);
    expect(la.status).toBe(200);
    const list = items<{ pmNumber: string; due: string }>(la.body);
    await page.goto('/scheduling/pm/lookahead');
    await expect(page.getByRole('heading', { level: 1 })).toContainText(/look-?ahead/i);
    const horizon = main(page).getByLabel(/^Horizon/).first();
    if ((await horizon.evaluate((e) => e.tagName)) === 'SELECT') await selectByText(horizon, /90/);
    else await main(page).getByLabel(/^90/).first().check();
    await page.waitForLoadState('networkidle');
    await fitsWidth(page, 'Look-ahead at 320 px');
    const one = list[0];
    if (one) {
      const card = main(page).locator('tbody tr, li, .ww-card').filter({ hasText: one.pmNumber }).first();
      await expect(card).toBeVisible();
      await expect(main(page)).toContainText(dateShown(one.due));
    }
    net.check('Look-ahead (phone)');
  } finally {
    await ctx.close();
  }
});
