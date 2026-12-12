import { Locator, Page, expect, test } from '@playwright/test';
import { readFileSync } from 'node:fs';
import { signIn, answeredOk } from './support';
import { apiJson } from './support-r2a';
import { firstSite, items, selectByText } from './support-r2b';
import { ADMIN, TECH, main, userId } from './support-r4b';
import { order } from './support-r5a';

// Run 4 round R7 (automation: rule list with templates and the kill switch, rule form, dry run, run log with CSV) on the live stack, seeded
// organization acme. The seeded administrator Avery Admin (all automation verbs, spec 8) does everything; orders are at North Plant.
// Items: PLT-55 (AC1 a template creates a disabled draft; AC2 no action refused at the field; AC3 an edit is a new version), PLT-58 (AC3 the
// dry run changes nothing), PLT-59 (enable), PLT-61 (AC1 the kill switch: banner on the four screens, pause and resume audited by the API),
// PLT-57 (AC1 the run row; the CSV download), PLT-56 (AC1 an emergency order created through the UI makes a run, when the worker runs).
//   1. chained happy path (RV watch-run, one browser session): rule list -> Start from a template "emergency work order created, notify a
//      role" (out-of-band: a new rule, state draft, not enabled) -> rule form: rename it (Save; out-of-band: version 2, still not enabled) ->
//      Test: dry run on an API-made order (aut-test; "Dry run: nothing was changed"; out-of-band: the order unchanged, the rule's runs are
//      dry_run only) -> Enable (out-of-band: enabled) -> an Emergency work order through the Add form (wom-add) -> the run log API is polled
//      for up to 90 s for a run on that order (the worker job host on 5411 runs the engine; E2E cannot start it: when no run arrives the
//      dry-run path alone is asserted and a note is attached) -> Pause all rules (aut-pause with a reason; out-of-band: paused) -> the banner
//      "Automation is paused" on the list, the form, the test page and the run log -> Resume (out-of-band: running; no banner) -> run log:
//      the rule's rows -> Download CSV (a .csv file naming the rule). Clean-up: the rule is disabled and the engine resumed through the API.
//   Every page counts failed requests; the count must be 0 except the expected refusals named per test.
// Negative (second category, excluded from the RV watch-run): a new rule with an event and no action is refused at the field and nothing
// is saved (out-of-band: no rule with that name).
// Selectors: design/ui-spec/scr-aut-rule-list.html ("Automation rules", "New rule"), scr-aut-rule-form.html ("Rule name", "Event", "Site",
// "Add condition", "Add action", "Remove action", "Save rule (disabled)"), scr-aut-rule-test.html ("Test rule (dry run)", "Sample record",
// "Run test"), scr-aut-run-log.html ("Automation run log", "Filter: rule", "Filter: outcome"); brief: forms aut-rule, aut-test, aut-pause,
// routes /admin/automation, /admin/automation/rules/:id(/test), /admin/automation/runs, the banner "Automation is paused", "Dry run: nothing
// was changed", spec 9 "Start from a template", "Pause all rules" / "Resume", "Download CSV".
// QA assumptions (one line each): GET /automation/templates answers [{ code, name }] (or { items }); the emergency template's name or code
// says emergency; GET /automation/rules answers { items[{ id, code, name, state, currentVersion, enabledVersion }] }; GET /automation/engine
// answers { paused } (or { state: 'paused' }); POST /automation/engine takes { paused, reason } (action pause|resume also sent); GET
// /automation/runs?ruleId= answers { items[{ id, subjectId, subjectLabel, outcome }] }; POST /rules/{id}/disable takes { reason }; the
// template gallery is behind a "Start from a template" control on the list; a template rule name is unique, so a leftover of an earlier
// failed run is renamed first (best effort).

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const API = '/api/v1/automation';
const PAUSED = 'Automation is paused';
const DRY_RUN = /Dry run: nothing was changed/i;
const LOCATION = 'North Plant / Building A / Floor 1 / Pump room';
const SAVE = /^Save( rule)?( \(disabled\)| as draft| disabled)?$/i;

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

const esc = (s: string) => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

const action = (scope: Locator, name: string | RegExp) =>
  scope.getByRole('button', { name, exact: typeof name === 'string' }).or(scope.getByRole('link', { name, exact: typeof name === 'string' }))
    .or(scope.getByRole('menuitem', { name, exact: typeof name === 'string' })).or(scope.getByRole('switch', { name, exact: typeof name === 'string' })).first();

// ------------------------------------------------------------------------------------------------ API views

type Rule = { id: string; code: string; name: string; state: string; currentVersion: number; enabledVersion: number | null; rowVersion: number } & Record<string, unknown>;
type Run = { id: string; ruleId: string; subjectId: string; subjectLabel?: string; subjectNumber?: string; outcome: string; reasonCode?: string | null };
type Template = { code: string; name: string };

async function rules(page: Page): Promise<Rule[]> {
  const r = await apiJson<unknown>(page, 'GET', `${API}/rules?pageSize=200`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return items<Rule>(r.body);
}

async function rule(page: Page, id: string): Promise<Rule> {
  const r = await apiJson<Rule>(page, 'GET', `${API}/rules/${id}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

async function runs(page: Page, ruleId: string): Promise<Run[]> {
  const r = await apiJson<unknown>(page, 'GET', `${API}/runs?ruleId=${ruleId}&pageSize=200`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return items<Run>(r.body);
}

async function paused(page: Page): Promise<boolean> {
  const r = await apiJson<{ paused?: boolean; state?: string }>(page, 'GET', `${API}/engine`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body.paused === true || r.body.state === 'paused';
}

async function resumeViaApi(page: Page): Promise<void> {
  if (!(await paused(page))) return;
  await apiJson(page, 'POST', `${API}/engine`, { paused: false, action: 'resume', reason: `E2E R7 clean-up ${stamp}` });
}

type WoView = { id: string; number: string; status: string; priorityId: string; rowVersion: number };

async function wo(page: Page, id: string): Promise<WoView> {
  const r = await apiJson<WoView>(page, 'GET', `/api/v1/work-orders/${id}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

/** The emergency starter template (spec 6.9 template 2). */
async function emergencyTemplate(page: Page): Promise<Template> {
  const r = await apiJson<unknown>(page, 'GET', `${API}/templates`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  const t = items<Template>(r.body).find((x) => /emergenc/i.test(`${x.code} ${x.name}`));
  expect(t, 'an emergency starter template').toBeTruthy();
  return t!;
}

/** A leftover rule of an earlier failed run that still holds the template's name is renamed (best effort; the name is unique). */
async function freeTemplateName(page: Page, name: string): Promise<void> {
  for (const r of (await rules(page)).filter((x) => x.name === name && x.state !== 'retired')) {
    const full = await rule(page, r.id);
    if (full.state === 'enabled') await apiJson(page, 'POST', `${API}/rules/${r.id}/disable`, { reason: `E2E R7 leftover ${stamp}` });
    const again = await rule(page, r.id);
    await apiJson(page, 'PUT', `${API}/rules/${r.id}`, { ...again, name: `${name} (E2E leftover ${stamp})`, rowVersion: again.rowVersion });
  }
}

// ------------------------------------------------------------------------------------------------ screens

const ruleForm = (page: Page) => page.locator('form[data-ww-form="aut-rule"]');
const testForm = (page: Page) => page.locator('form[data-ww-form="aut-test"]');
const pauseForm = (page: Page) => page.locator('form[data-ww-form="aut-pause"]');

async function openList(page: Page): Promise<void> {
  await page.goto('/admin/automation');
  await expect(page.getByRole('heading', { level: 1 })).toContainText(/Automation/);
  await page.waitForLoadState('networkidle');
}

/** Answers a confirmation dialog when one is shown (Reason filled), else nothing. */
async function confirmIfAsked(page: Page, name: RegExp): Promise<void> {
  const d = page.getByRole('dialog').filter({ visible: true }).first();
  await page.waitForTimeout(300);
  if (!(await d.count())) return;
  const reason = d.getByLabel(/^Reason/).first();
  if (await reason.count()) await reason.fill(`E2E R7 ${stamp}`);
  await d.getByRole('button', { name }).last().click();
}

/** A message on the page or in a toast / status region. */
const said = (page: Page, re: RegExp) => page.locator('main, [role="status"], [role="alert"]').filter({ hasText: re }).first();

const actionBlocks = (f: Locator) => f.locator('fieldset, [role="group"]').filter({ has: f.page().locator('legend, [aria-label]').filter({ hasText: /^Action \d+/ }) });

// ================================================================================================ 1. chained happy path

test('Run 4 R7 chain: template -> disabled draft -> edit (version 2) -> dry run changes nothing -> enable -> emergency order through the UI -> run (when the worker runs) -> pause (banner on four screens) -> resume -> run log -> CSV', async ({ page }) => {
  test.setTimeout(900_000);
  const net = watch(page);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  await resumeViaApi(page);
  const tpl = await emergencyTemplate(page);
  await freeTemplateName(page, tpl.name);
  const before = new Set((await rules(page)).map((r) => r.id));
  let ruleId: string | null = null;
  try {
    // ---- PLT-55-AC1: Start from a template -> a disabled draft ----
    await openList(page);
    const start = action(main(page), /^(Start from a template|Templates|Use a template)/i);
    if (await start.count()) await start.click();
    await expect(page.getByText(tpl.name, { exact: true }).first(), 'the gallery shows the template').toBeVisible(); // Developer fix (R7b): wait for the gallery render
    const card = page.locator('li, .ww-card, tr, article, [role="listitem"]').filter({ hasText: tpl.name }).last();
    const named = page.getByRole('button', { name: new RegExp(esc(tpl.name)) }).first();
    const use = action(card, /^(Use|Use template|Start|Choose|Create|Create rule|Use this template)\b/i);
    if ((await card.count()) && (await use.count())) await use.click();
    else await named.click();
    await confirmIfAsked(page, /^(Create|Create rule|Use template|Save|Confirm)/i);
    await expect.poll(async () => (await rules(page)).filter((r) => !before.has(r.id)).length, { message: 'one new rule from the template' }).toBe(1);
    const made = (await rules(page)).find((r) => !before.has(r.id))!;
    ruleId = made.id;
    const v1 = await rule(page, made.id);
    expect(v1.state, 'the template rule is a draft').toBe('draft');
    expect(v1.enabledVersion ?? null, 'nothing enabled').toBeNull();
    await expect(said(page, /Draft|disabled/i), 'the screen says the rule is a disabled draft').toBeVisible();
    net.check('Rule list (template)');

    // ---- PLT-55-AC3: edit = a new version, still not enabled ----
    const newName = `E2E R7 emergency ${stamp}`;
    await page.goto(`/admin/automation/rules/${made.id}`);
    const f = ruleForm(page);
    await expect(f).toBeVisible();
    await expect(f.getByLabel(/^(Rule name|Name)/).first()).toHaveValue(tpl.name);
    await f.getByLabel(/^(Rule name|Name)/).first().fill(newName);
    await f.getByRole('button', { name: SAVE }).last().click();
    await expect.poll(async () => (await rule(page, made.id)).name, { message: 'the rename is saved' }).toBe(newName);
    const v2 = await rule(page, made.id);
    expect(v2.currentVersion, 'version 2').toBe(v1.currentVersion + 1);
    expect(v2.state, 'still not enabled').not.toBe('enabled');
    await expect(said(page, /disabled/i), 'the save message says it stays disabled').toBeVisible();
    const versions = await apiJson<unknown>(page, 'GET', `${API}/rules/${made.id}/versions`);
    expect(versions.status).toBe(200);
    expect(items(versions.body).length, 'two versions').toBe(2);
    net.check('Rule form (edit)');

    // ---- PLT-58-AC3: the dry run on a record changes nothing ----
    const toni = await userId(page, TECH.name);
    const sample = await order(page, `E2E R7 sample ${stamp}`, toni, 1);
    const s0 = await wo(page, sample.id);
    await page.goto(`/admin/automation/rules/${made.id}/test`);
    await expect(page.getByRole('heading', { level: 1 })).toContainText(/Test/);
    const tf = testForm(page);
    await expect(tf).toBeVisible();
    const recordRadio = tf.getByRole('radio', { name: /record/i }).first();
    if (await recordRadio.count()) await recordRadio.check();
    const rec = tf.getByLabel(/record/i).and(page.locator('select, input:not([type="radio"])')).first();
    if ((await rec.evaluate((e) => e.tagName)) === 'SELECT') await selectByText(rec, new RegExp(esc(sample.number)));
    else {
      await rec.fill(sample.number);
      const opt = page.getByRole('option', { name: new RegExp(esc(sample.number)) }).first();
      await page.waitForLoadState('networkidle');
      if (await opt.count()) await opt.click();
    }
    await tf.getByRole('button', { name: /^(Run test|Run dry run|Test)$/i }).last().click();
    await expect(main(page)).toContainText(DRY_RUN);
    await expect.poll(async () => (await runs(page, made.id)).length, { message: 'a dry run row' }).toBeGreaterThan(0);
    expect((await runs(page, made.id)).every((r) => r.outcome === 'dry_run'), 'only dry_run rows').toBe(true);
    const s1 = await wo(page, sample.id);
    expect(s1.rowVersion, 'the order is unchanged').toBe(s0.rowVersion);
    expect(s1.priorityId).toBe(s0.priorityId);
    expect(s1.status).toBe(s0.status);
    net.check('Rule test (dry run)');

    // ---- PLT-59: Enable ----
    await page.goto(`/admin/automation/rules/${made.id}`);
    await expect(ruleForm(page)).toBeVisible();
    const enable = action(main(page), /^Enable( rule)?$/i);
    await expect(enable).toBeEnabled();
    await enable.click();
    await confirmIfAsked(page, /^(Enable( rule)?|Confirm|Yes)$/i);
    await expect.poll(async () => (await rule(page, made.id)).state, { message: 'the rule is enabled' }).toBe('enabled');
    net.check('Rule form (enable)');

    // ---- PLT-56-AC1: an Emergency work order through the UI; the run arrives after the next worker cycle ----
    const title = `E2E R7 emergency order ${stamp}`;
    await page.goto('/work-orders/new');
    await expect(page.getByRole('heading', { name: 'Add work order', level: 1 })).toBeVisible();
    const add = page.locator('form[data-ww-form="wom-add"]');
    await add.getByLabel(/^Title/).fill(title);
    await selectByText(add.getByLabel(/^Type/), /Corrective/);
    await selectByText(add.getByLabel(/^Priority/), /Emergency/);
    await selectByText(add.getByLabel(/^Location/), new RegExp(esc(LOCATION)));
    await add.getByRole('radio', { name: 'Unplanned work' }).check();
    await add.getByRole('button', { name: 'Save as Draft' }).click();
    const heading = page.getByRole('heading', { level: 1, name: new RegExp(`^WO-\\d{6} ${esc(title)}$`) });
    await expect(heading).toBeVisible();
    const emNumber = ((await heading.textContent()) ?? '').trim().split(' ')[0];
    const emId = new URL(page.url()).pathname.split('/').pop()!;
    net.check('Work order add (emergency)');
    let fired: Run | undefined;
    for (const until = Date.now() + 90_000; Date.now() < until && !fired; ) {
      fired = (await runs(page, made.id)).find((r) => r.subjectId === emId && r.outcome !== 'dry_run');
      if (!fired) await page.waitForTimeout(5_000);
    }
    if (fired) {
      console.log(`run ${fired.id} on ${emNumber}: ${fired.outcome} ${fired.reasonCode ?? ''}`);
      expect(['executed', 'failed', 'skipped', 'throttled'], 'a real outcome').toContain(fired.outcome);
    } else {
      const note = `no automation run for ${emNumber} within 90 s (the worker on 5411 did not run a cycle): the dry-run path alone is asserted`;
      console.log(note);
      test.info().annotations.push({ type: 'note', description: note });
    }

    // ---- PLT-61-AC1: pause; the banner on the four screens; resume ----
    await openList(page);
    await expect(main(page)).not.toContainText(PAUSED);
    await action(main(page), /^Pause( all rules| automation| the engine)?$/i).click();
    const pf = pauseForm(page);
    await expect(pf).toBeVisible();
    await pf.getByLabel(/^Reason/).first().fill(`E2E R7 pause ${stamp}`);
    await pf.getByRole('button', { name: /^(Pause( all rules| automation)?|Confirm)$/i }).last().click();
    await expect.poll(async () => paused(page), { message: 'the engine is paused' }).toBe(true);
    for (const url of ['/admin/automation', `/admin/automation/rules/${made.id}`, `/admin/automation/rules/${made.id}/test`, '/admin/automation/runs']) {
      await page.goto(url);
      await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
      await expect(main(page), `${url} banner`).toContainText(PAUSED);
    }
    net.check('Kill switch (paused, four screens)');
    await openList(page);
    await action(main(page), /^Resume( all rules| automation| the engine)?$/i).click();
    if (await pauseForm(page).isVisible().catch(() => false)) {
      const rr = pauseForm(page).getByLabel(/^Reason/).first();
      if (await rr.count()) await rr.fill(`E2E R7 resume ${stamp}`);
      await pauseForm(page).getByRole('button', { name: /^(Resume( all rules| automation)?|Confirm)$/i }).last().click();
    } else await confirmIfAsked(page, /^(Resume|Confirm|Yes)/i);
    await expect.poll(async () => paused(page), { message: 'the engine is running' }).toBe(false);
    await page.reload();
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
    await page.waitForLoadState('networkidle');
    await expect(main(page)).not.toContainText(PAUSED);
    net.check('Kill switch (resumed)');

    // ---- PLT-57-AC1: the run log and the CSV ----
    await page.goto('/admin/automation/runs');
    await expect(page.getByRole('heading', { level: 1 })).toContainText(/run log/i);
    const ruleFilter = main(page).getByLabel(/rule/i).and(page.locator('select')).first();
    if (await ruleFilter.count()) {
      await selectByText(ruleFilter, new RegExp(esc(newName)));
      const apply = main(page).getByRole('button', { name: /^Apply( filters)?$/i }).first();
      if (await apply.count()) await apply.click();
    }
    await page.waitForLoadState('networkidle');
    const sampleRow = main(page).locator('tbody tr, [role="row"], li').filter({ hasText: sample.number }).first();
    await expect(sampleRow, 'the dry run row of the sample order').toBeVisible();
    await expect(sampleRow).toContainText(/Dry[- ]run/i);
    if (fired) {
      const emRow = main(page).locator('tbody tr, [role="row"], li').filter({ hasText: emNumber }).first();
      await expect(emRow, 'the run of the emergency order').toBeVisible();
      await expect(emRow).toContainText(/Executed|Failed|Skipped|Throttled/);
    }
    const dl = page.waitForEvent('download');
    await action(main(page), /^(Download CSV|Export CSV)$/i).click();
    const file = await dl;
    expect(file.suggestedFilename(), 'a .csv file').toMatch(/\.csv$/i);
    const csv = readFileSync((await file.path())!, 'utf8').replace(/^﻿/, '');
    expect(csv.split(/\r?\n/)[0], 'a header row').toMatch(/outcome/i);
    expect(csv, 'the rule is in the export').toMatch(new RegExp(`${esc(made.code)}|${esc(newName)}`));
    expect(csv, 'the sample order is in the export').toContain(sample.number);
    net.check('Run log and CSV');
  } finally {
    await resumeViaApi(page);
    if (ruleId && (await rule(page, ruleId)).state === 'enabled')
      await apiJson(page, 'POST', `${API}/rules/${ruleId}/disable`, { reason: `E2E R7 clean-up ${stamp}` });
  }
});

// ================================================================================================ negative (not in the watch-run)

test('negative PLT-55-AC2: a new rule with an event and no action is refused at the field and nothing is saved', async ({ page }) => {
  test.setTimeout(300_000);
  const net = watch(page);
  net.allow('POST', /\/api\/v1\/automation\/rules$/, [400, 422]);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const north = await firstSite(page);
  const name = `E2E R7 no action ${stamp}`;
  await page.goto('/admin/automation/rules/new');
  const f = ruleForm(page);
  await expect(f).toBeVisible();
  await f.getByLabel(/^(Rule name|Name)/).first().fill(name);
  await selectByText(f.getByLabel(/^(Event|When|Trigger)/).and(page.locator('select')).first(), /Work order created/i);
  const site = f.getByLabel(/^(Site|Sites|Scope)/).first();
  if ((await site.count()) && (await site.evaluate((e) => e.tagName)) === 'SELECT') await selectByText(site, new RegExp(esc(north.name)));
  else if (await f.getByRole('checkbox', { name: north.name }).count()) await f.getByRole('checkbox', { name: north.name }).check();
  // Developer fix (R7b): wait for each removal to render before counting again (the old loop re-resolved a Remove button the render was detaching)
  for (let i = 0, n = await actionBlocks(f).count(); i < 4 && n > 0; i++, n = await actionBlocks(f).count()) {
    await actionBlocks(f).first().getByRole('button', { name: /^Remove/i }).first().click();
    await expect(actionBlocks(f)).toHaveCount(n - 1);
  }
  await expect(actionBlocks(f)).toHaveCount(0);
  await f.getByRole('button', { name: SAVE }).last().click();
  await expect(f.locator('.ww-error, [role="alert"]').filter({ hasText: /action/i }).first(), 'refused at the actions field').toBeVisible();
  await expect(page).toHaveURL(/\/admin\/automation\/rules\/new$/);
  expect((await rules(page)).some((r) => r.name === name), 'nothing saved').toBe(false);
  net.check('Rule form (negative)');
});

