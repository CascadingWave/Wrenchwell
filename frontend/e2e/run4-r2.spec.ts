import { Locator, Page, expect, test } from '@playwright/test';
import { signIn, answeredOk } from './support';
import { apiJson } from './support-r2a';
import { firstSite, fitsWidth, selectByText } from './support-r2b';
import { ADMIN, as, main } from './support-r4b';
import { cwp01, publishedTemplate, step } from './support-r4a';
import { asPerson, supervisor } from './support-r6a';

// Run 4 round R2 (PM core) on the live stack, seeded organization acme: Avery Admin (administrator) authors the PMs; a Supervisor/Approver
// invited once per run (support-r6a.supervisor) is the second person who activates the regulated PM and approves its change.
// Items: PMS-01 (AC1, AC2, AC3, AC7), PMS-02 (AC1), PMS-03 (AC5), PMS-07 (two triggers), PMS-09 (instance list), PMS-13 (AC2-AC4),
// PMS-14 (AC1, retire with no open orders); asset detail "PM" tab.
//   1. chained happy path (RV watch-run, one browser session; the Supervisor in a second context): a published job plan (API set-up) ->
//      New PM schedule through the form on CWP-01 with a monthly fixed trigger anchored on a 31st (the preview shows the month-end clamp
//      and the site zone) -> Save as Draft (persisted, out-of-band) -> Activate -> the instance shows its next due with the zone label ->
//      Edit adds a second trigger (direct, no proposal) -> a regulated PM (hard maximum, citation, effective date) by Avery -> Avery
//      cannot activate it (Activate disabled with a reason, or the 403 separation refusal) -> the Supervisor activates it -> Avery changes
//      the hard maximum: the normal save is refused (409) or the form proposes, a proposal with a reason is sent and nothing applies ->
//      the Supervisor approves on the change review page -> the PM is version 2 with the new maximum (Versions shows v2) -> suspend the
//      first PM with a reason, resume it -> retire it (no open orders: confirm directly) -> the asset detail PM tab lists the PMs.
//   Every page of the chain counts failed requests other than the expected 403/409 of a negative step; the count must be 0.
// Negative (second category, excluded from the RV watch-run): Save as Draft on an empty PM form is refused at the fields and nothing is
//   stored.
// @phone (320 x 640): the PM list fits without sideways scroll and shows name, next due with the zone label and the status chip.
// Selectors: design/ui-spec/scr-pm-list.html ("PM schedules", "Add PM schedule"), scr-pm-form.html (form "pm-form"; "Name", "Work order
// type", "Priority of generated work orders", "Job plan", "Every", "From a fixed start date (fixed)", "First due date", "This schedule is
// regulated", "Regulation reference", "Maximum interval", "Save as Draft", "Activate", "Propose change"), scr-pm-detail.html (tabs Overview /
// Instances / Versions; Edit, Suspend, Resume, Retire), scr-pm-suspend.html (forms pm-suspend / pm-resume / pm-retire), scr-pm-change-review.html
// ("Approve change", "Reject change", form "pm-change-review"); routes per Functional Spec PM 10 (/scheduling/pm/changes/:id).
// QA assumptions (one line each): the contract's "New PM schedule" is accepted beside the mockup's "Add PM schedule"; the target picker is the
// work order asset picker ("Add an asset" search + "Matching assets"), or a field labelled Asset; the trigger editor is form "pm-trigger";
// a zone label is the IANA id or its short name; the new form redirects to the PM detail or its edit page after Save as Draft.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const PM = '/api/v1/scheduling/pm';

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

function localDate(tz: string, days = 0): string {
  const parts = new Intl.DateTimeFormat('en-CA', { timeZone: tz, year: 'numeric', month: '2-digit', day: '2-digit' }).formatToParts(new Date(Date.now() + days * 86_400_000));
  const v = (t: string) => parts.find((p) => p.type === t)!.value;
  return `${v('year')}-${v('month')}-${v('day')}`;
}

const pad = (n: number) => String(n).padStart(2, '0');
const lastDay = (y: number, m: number) => new Date(Date.UTC(y, m, 0)).getUTCDate(); // m 1..12

/** The first 31st after `from` whose next month is shorter (the month-end clamp), and that clamped date. */
function anchor31(from: string): { anchor: string; clamp: string } {
  let [y, m] = from.split('-').map(Number);
  for (let i = 0; i < 24; i++) {
    const a = `${y}-${pad(m)}-31`;
    const ny = m === 12 ? y + 1 : y;
    const nm = m === 12 ? 1 : m + 1;
    if (lastDay(y, m) === 31 && a > from && lastDay(ny, nm) < 31) return { anchor: a, clamp: `${ny}-${pad(nm)}-${pad(lastDay(ny, nm))}` };
    y = ny;
    m = nm;
  }
  throw new Error('no 31st found');
}

type PmView = {
  id: string; number: string; name: string; state: string; version: number; rowVersion: number; regulated: boolean; hardMaxValue: number | null;
  triggers: { id: string; active: boolean; calendar: { intervalN: number; intervalUnit: string; mode: string; anchorDate: string | null } | null }[];
  instances: { assetId: string; nextDueLocalDate: string | null; siteTzId: string; state: string }[];
  versions: { version: number }[]; proposals: { id: string; state: string }[]; allowedTransitions: string[];
};

async function pmView(page: Page, id: string): Promise<PmView> {
  const r = await apiJson<PmView>(page, 'GET', `${PM}/${id}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

async function pmByName(page: Page, name: string): Promise<{ id: string; number: string } | undefined> {
  const r = await apiJson<{ items: { id: string; number: string; name: string }[] }>(page, 'GET', `${PM}?state=&q=${encodeURIComponent(name)}`);
  expect(r.status).toBe(200);
  return r.body.items.find((x) => x.name === name);
}

const pmForm = (page: Page) => page.locator('form[data-ww-form="pm-form"]');
const dialogForm = (page: Page) => page.locator('form[data-ww-form="pm-suspend"], form[data-ww-form="pm-resume"], form[data-ww-form="pm-retire"]').first();
const action = (scope: Locator, name: string | RegExp) =>
  scope.getByRole('button', { name, exact: typeof name === 'string' }).or(scope.getByRole('link', { name, exact: typeof name === 'string' })).first();

/** Picks the asset into the PM targets (the work order asset picker, or a field labelled Asset). */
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

/** Opens the trigger editor (form pm-trigger) and fills one calendar trigger. */
async function fillTrigger(page: Page, t: { every: string; unit: RegExp; anchor: string }): Promise<Locator> {
  let editor = page.locator('form[data-ww-form="pm-trigger"]');
  if (!(await editor.getByLabel(/^Every/).count())) {
    const kind = pmForm(page).getByLabel(/^Add trigger/);
    if (await kind.count() && (await kind.evaluate((e) => e.tagName)) === 'SELECT') await selectByText(kind, /Calendar/);
    else await main(page).getByRole('button', { name: 'Add trigger', exact: true }).click();
    editor = page.locator('form[data-ww-form="pm-trigger"]');
  }
  await editor.getByLabel(/^Every/).last().fill(t.every);
  const unit = editor.getByLabel(/^(Unit|Interval unit|Every unit|Period)/);
  if (await unit.count()) await selectByText(unit.last(), t.unit);
  const fixed = editor.getByLabel(/fixed/i);
  if (await fixed.count()) {
    if ((await fixed.first().getAttribute('type')) === 'radio') await fixed.first().check();
    else await selectByText(fixed.first(), /fixed/i);
  }
  await editor.getByLabel(/^(First due date|Anchor)/).last().fill(t.anchor);
  return editor;
}

/** Commits the trigger editor when it has its own button (Add / Apply / Save trigger / Done). */
async function commitTrigger(editor: Locator): Promise<void> {
  const b = editor.getByRole('button', { name: /^(Add|Add trigger|Apply|Save trigger|Done|Keep trigger)$/ });
  if (await b.count()) await b.last().click();
}

/** The common definition fields of a new PM. */
async function definition(page: Page, name: string, jobPlan: string, tag: string): Promise<void> {
  const f = pmForm(page);
  await f.getByLabel(/^Name/).fill(name);
  await f.getByLabel(/^Description/).fill(`E2E synthetic PM ${stamp}`);
  await selectByText(f.getByLabel(/^Work order type/), /Routine PM/);
  await selectByText(f.getByLabel(/^Priority/), /Routine/);
  await selectByText(page.getByLabel(/^(Job plan|Checklist)/).first(), new RegExp(jobPlan));
  await pickAsset(page, tag);
}

async function confirmIfAsked(page: Page, name: RegExp): Promise<void> {
  const d = page.getByRole('dialog').filter({ has: page.getByRole('button', { name }) });
  if (await d.count()) await d.getByRole('button', { name }).last().click();
}

async function openTab(page: Page, name: string): Promise<void> {
  const t = main(page).getByRole('tab', { name, exact: true }).or(main(page).getByRole('link', { name, exact: true })).first();
  if (await t.count()) await t.click();
}

async function savedId(page: Page): Promise<string> {
  await expect(page).toHaveURL(/\/scheduling\/pm\/[0-9a-f-]{36}(\/edit)?$/);
  return page.url().match(/\/scheduling\/pm\/([0-9a-f-]{36})/)![1];
}

// ================================================================================================ 1. chained happy path

test('Run 4 R2 chain: PM through the form with month-end preview -> activate -> instance with zone -> second trigger -> regulated PM activated by another person -> hard maximum change proposed and approved (v2) -> suspend, resume, retire -> asset PM tab', async ({ page, browser }) => {
  test.setTimeout(900_000);
  const net = watch(page);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const north = await firstSite(page);
  const tz = (await apiJson<{ timeZone: string }>(page, 'GET', `/api/v1/scheduling/sites/${north.id}/time-zone`)).body.timeZone;
  const today = localDate(tz);
  const asset = await cwp01(page);
  const planName = `E2E PM plan ${stamp}`;
  await publishedTemplate(page, planName, 'checklist', [step('check', 'Belt tension ok'), step('check', 'Guard in place')]);
  const name = `E2E PM ${stamp}`;
  const { anchor, clamp } = anchor31(localDate(tz, 3));

  // ---- PMS-01 / PMS-02-AC1: the list, then a new PM through the form; the preview shows the month-end clamp with the zone ----
  await page.goto('/scheduling/pm');
  await expect(page.getByRole('heading', { name: 'PM schedules', level: 1 })).toBeVisible();
  await action(main(page), /^(Add|New) PM schedule$/).click();
  await expect(page).toHaveURL(/\/scheduling\/pm\/new$/);
  await definition(page, name, planName, asset.tag);
  const t1 = await fillTrigger(page, { every: '1', unit: /^Months?$/i, anchor });
  await expect(main(page)).toContainText(/Next 6 due dates/i);
  await expect(main(page)).toContainText(dateShown(anchor));
  await expect(main(page)).toContainText(dateShown(clamp)); // 31st -> last day of the shorter month
  const preview = main(page).locator('section, fieldset, div').filter({ hasText: /Next 6 due dates/i }).last();
  await expect(preview).toContainText(dateShown(clamp));
  await expect(preview).toContainText(zoneLabel(tz, new Date(`${clamp}T12:00:00Z`)));
  await commitTrigger(t1);
  await pmForm(page).getByRole('button', { name: /^Save as [Dd]raft$/ }).click();
  const id = await savedId(page);
  let v = await pmView(page, id);
  expect(v.name).toBe(name);
  expect(v.state).toBe('draft');
  expect(v.triggers.filter((t) => t.active)).toHaveLength(1);
  expect(v.triggers[0].calendar).toMatchObject({ intervalN: 1, intervalUnit: 'months', mode: 'fixed', anchorDate: anchor });
  net.check('PM form (new)');

  // ---- activate; the instance shows its next due with the zone label (PMS-09 instances) ----
  await page.goto(`/scheduling/pm/${id}`);
  await expect(page.getByRole('heading', { level: 1 })).toContainText(name);
  await action(main(page), 'Activate').click();
  await confirmIfAsked(page, /^Activate/);
  await expect(main(page)).toContainText(/Active/);
  v = await pmView(page, id);
  expect(v.state).toBe('active');
  const inst = v.instances.find((i) => i.assetId === asset.id)!;
  expect(inst, 'an instance on CWP-01').toBeTruthy();
  await openTab(page, 'Instances');
  const instRow = main(page).locator('tbody tr').filter({ hasText: asset.tag }).first();
  await expect(instRow).toContainText(dateShown(inst.nextDueLocalDate!));
  await expect(instRow.locator('xpath=ancestor::table[1]')).toContainText(zoneLabel(inst.siteTzId, new Date(`${inst.nextDueLocalDate}T12:00:00Z`)));
  net.check('PM detail (activate)');

  // ---- PMS-07 / PMS-13-AC1: Edit adds a second trigger, applied directly (non-regulated) ----
  await action(main(page), 'Edit').click();
  await expect(page).toHaveURL(new RegExp(`/scheduling/pm/${id}/edit$`));
  const t2 = await fillTrigger(page, { every: '2', unit: /^Weeks?$/i, anchor: localDate(tz, 10) });
  await commitTrigger(t2);
  await pmForm(page).getByRole('button', { name: /^(Save|Save changes)$/ }).click();
  await expect(page).not.toHaveURL(/\/edit$/);
  v = await pmView(page, id);
  expect(v.triggers.filter((t) => t.active), 'two active triggers').toHaveLength(2);
  expect(v.state).toBe('active');
  expect(v.proposals.filter((p) => p.state === 'proposed'), 'no proposal for a non-regulated edit').toHaveLength(0);
  net.check('PM edit (second trigger)');

  // ---- PMS-01-AC2: a regulated PM with its three attributes, by Avery ----
  const regName = `E2E regulated PM ${stamp}`;
  await page.goto('/scheduling/pm/new');
  await definition(page, regName, planName, asset.tag);
  const t3 = await fillTrigger(page, { every: '1', unit: /^Months?$/i, anchor: localDate(tz, 5) });
  await commitTrigger(t3);
  const f = pmForm(page);
  await page.getByLabel(/This schedule is regulated|^Regulated/i).first().check();
  await page.getByLabel(/^(Maximum interval|Hard maximum(?!: never))/).first().fill('12');
  const hmUnit = page.getByLabel(/^(Hard maximum unit|Maximum interval unit|Unit of the hard maximum)/);
  if (await hmUnit.count()) await selectByText(hmUnit.first(), /^Months?$/i);
  await page.getByLabel(/(Citation|Regulation reference)/i).first().fill(`E2E synthetic rule ${stamp} (not a real authority)`);
  await page.getByLabel(/effective/i).first().fill(today);
  await f.getByRole('button', { name: /^Save as [Dd]raft$/ }).click();
  const regId = await savedId(page);
  let r = await pmView(page, regId);
  expect(r.regulated).toBe(true);
  expect(r.hardMaxValue).toBe(12);
  expect(r.version).toBe(1);
  net.check('PM form (regulated)');

  // ---- separation of duties: Avery cannot activate the PM he wrote ----
  net.allow('POST', new RegExp(`/api/v1/scheduling/pm/${regId}/activate$`), [403]);
  await page.goto(`/scheduling/pm/${regId}`);
  const own = action(main(page), 'Activate');
  if (await own.isDisabled()) {
    const why = await own.getAttribute('aria-describedby');
    expect(why, 'Activate names its reason').toBeTruthy();
  } else {
    await own.click();
    await confirmIfAsked(page, /^Activate/);
    await expect(page.getByText(/different person/i).first()).toBeVisible();
  }
  expect((await pmView(page, regId)).state).toBe('draft');
  net.check('Regulated PM (author)');

  // ---- the Supervisor activates it ----
  const sup = await supervisor(page, browser, stamp);
  const s = await asPerson(browser, sup);
  try {
    const supNet = watch(s.page);
    await s.page.goto(`/scheduling/pm/${regId}`);
    await action(main(s.page), 'Activate').click();
    await confirmIfAsked(s.page, /^Activate/);
    await expect(main(s.page)).toContainText(/Active/);
    supNet.check('Regulated PM (Supervisor activates)');
  } finally {
    await s.ctx.close();
  }
  r = await pmView(page, regId);
  expect(r.state).toBe('active');

  // ---- PMS-03-AC5 / PMS-13-AC2: Avery changes the hard maximum: no direct change, a proposal with a reason ----
  net.allow('PUT', new RegExp(`/api/v1/scheduling/pm/${regId}$`), [409]);
  await page.goto(`/scheduling/pm/${regId}/edit`);
  await page.getByLabel(/^(Maximum interval|Hard maximum(?!: never))/).first().fill('18');
  const reasonNow = page.getByLabel(/^Reason/);
  if (!(await reasonNow.count())) {
    const early = pmForm(page).getByRole('button', { name: 'Propose change', exact: true });
    if ((await early.count()) && (await early.isEnabled())) await early.click();
  }
  if (!(await page.getByLabel(/^Reason/).count())) {
    await pmForm(page).getByRole('button', { name: /^(Save|Save changes)$/ }).click();
    await expect(page.getByRole('button', { name: 'Propose change', exact: true }).first()).toBeVisible();
  }
  await page.getByLabel(/^Reason/).first().fill(`E2E insurer bulletin ${stamp}`);
  await page.getByRole('button', { name: 'Propose change', exact: true }).last().click();
  await expect(page.getByText(/proposed|waiting for approval/i).first()).toBeVisible();
  r = await pmView(page, regId);
  expect(r.hardMaxValue, 'the maximum in force is unchanged').toBe(12);
  const proposal = r.proposals.find((p) => p.state === 'proposed');
  expect(proposal, 'a proposed change').toBeTruthy();
  net.check('Regulated PM (propose)');

  // ---- PMS-13-AC4: the Supervisor approves on the change review page; version 2 ----
  const s2 = await asPerson(browser, sup);
  try {
    const supNet = watch(s2.page);
    await s2.page.goto('/scheduling/pm/changes');
    const row = main(s2.page).locator('tbody tr, li').filter({ hasText: r.number }).first();
    await expect(row).toBeVisible();
    await row.getByRole('link').first().click();
    await expect(s2.page).toHaveURL(new RegExp(`/scheduling/pm/changes/${proposal!.id}$`));
    await expect(main(s2.page)).toContainText(`E2E insurer bulletin ${stamp}`);
    await expect(main(s2.page).getByRole('table').filter({ hasText: /Proposed/ }).first()).toContainText('18');
    await action(main(s2.page), /^Approve/).click();
    await confirmIfAsked(s2.page, /^Approve/);
    await expect(main(s2.page)).toContainText(/Approved/);
    supNet.check('Change review (Supervisor approves)');
  } finally {
    await s2.ctx.close();
  }
  r = await pmView(page, regId);
  expect(r.version).toBe(2);
  expect(r.hardMaxValue).toBe(18);
  await page.goto(`/scheduling/pm/${regId}`);
  await openTab(page, 'Versions');
  await expect(main(page)).toContainText(/\bv2\b|Version 2/);
  await expect(main(page)).toContainText(/\bv1\b|Version 1/);
  net.check('Regulated PM (versions)');

  // ---- PMS-14-AC1: suspend the first PM with a reason, then resume ----
  await page.goto(`/scheduling/pm/${id}`);
  await action(main(page), 'Suspend').click();
  let d = dialogForm(page);
  const reason = d.getByLabel(/^Reason/).first();
  if ((await reason.evaluate((e) => e.tagName)) === 'SELECT') await selectByText(reason, /Plant shutdown|Other/);
  else await reason.fill(`E2E refit ${stamp}`);
  const more = d.locator('textarea');
  if (await more.count()) await more.first().fill(`E2E refit ${stamp}`);
  await page.getByRole('button', { name: 'Suspend', exact: true }).last().click();
  await expect(main(page)).toContainText(/Suspended/);
  expect((await pmView(page, id)).state).toBe('suspended');
  await action(main(page), 'Resume').click();
  d = dialogForm(page);
  const rr = d.getByLabel(/^Reason/);
  if ((await rr.count()) && (await rr.first().evaluate((e) => e.tagName)) !== 'SELECT') await rr.first().fill(`E2E refit done ${stamp}`);
  await page.getByRole('button', { name: 'Resume', exact: true }).last().click();
  await expect.poll(async () => (await pmView(page, id)).state).toBe('active');
  net.check('Suspend and resume');

  // ---- PMS-14: retire the first PM (no open orders: confirm directly) ----
  await page.reload();
  await action(main(page), 'Retire').click();
  d = dialogForm(page);
  await expect(d.or(page.getByRole('dialog')).first()).toBeVisible();
  const rt = page.getByRole('dialog').getByLabel(/^Reason/).first();
  if ((await rt.evaluate((e) => e.tagName)) === 'SELECT') await selectByText(rt, /No longer required|Other/);
  else await rt.fill(`E2E no longer required ${stamp}`);
  await page.getByRole('dialog').getByRole('button', { name: /^(Retire PM schedule|Confirm|Retire)$/ }).last().click();
  await expect.poll(async () => (await pmView(page, id)).state).toBe('retired');
  await page.reload();
  await expect(main(page)).toContainText(/Retired/);
  const edit = main(page).getByRole('button', { name: 'Edit', exact: true }).or(main(page).getByRole('link', { name: 'Edit', exact: true }));
  if (await edit.count()) expect((await edit.first().isDisabled()) || (await edit.first().getAttribute('aria-disabled')) === 'true', 'no edit on a Retired PM').toBe(true);
  net.check('Retire');

  // ---- asset detail: the PM tab lists the PMs of CWP-01 ----
  await page.goto(`/assets/${asset.id}`);
  const pmTab = main(page).locator('nav.ww-tabs').getByRole('link', { name: 'PM', exact: true }).or(main(page).getByRole('tab', { name: 'PM', exact: true })).first();
  await pmTab.click();
  await expect(main(page).locator('tbody tr, li').filter({ hasText: regName }).first()).toBeVisible();
  await expect(main(page).locator('tbody tr, li').filter({ hasText: regName }).first()).toContainText(r.number);
  net.check('Asset detail PM tab');
});

// ================================================================================================ negative (not in the watch-run)

test('negative PMS-01-AC1: Save as Draft on an empty PM form is refused at the fields and nothing is stored', async ({ page }) => {
  const net = watch(page);
  net.allow('POST', /\/api\/v1\/scheduling\/pm$/, [400, 422]);
  net.allow('POST', /\/api\/v1\/scheduling\/pm\/preview$/, [400, 422]);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const name = `E2E PM empty ${stamp}`;
  await page.goto('/scheduling/pm/new');
  await pmForm(page).getByLabel(/^Name/).fill(name);
  await pmForm(page).getByRole('button', { name: /^Save as [Dd]raft$/ }).click();
  await expect(pmForm(page).locator('.ww-error').first()).toBeVisible();
  await expect(main(page)).toContainText(/trigger/i);
  await expect(main(page)).toContainText(/target/i);
  await expect(page).toHaveURL(/\/scheduling\/pm\/new$/);
  expect(await pmByName(page, name), 'nothing stored').toBeUndefined();
  net.check('PM form (negative)');
});

// ================================================================================================ @phone

test('@phone PMS-01-AC7 at 320 px: the PM list shows name, next due with the zone label and the status chip without sideways scroll', async ({ browser }) => {
  test.setTimeout(240_000);
  const { ctx, page } = await as(browser, ADMIN, 320);
  try {
    const net = watch(page);
    const north = await firstSite(page);
    const tz = (await apiJson<{ timeZone: string }>(page, 'GET', `/api/v1/scheduling/sites/${north.id}/time-zone`)).body.timeZone;
    const list = await apiJson<{ items: { name: string; state: string; nextDue: string | null }[] }>(page, 'GET', `${PM}?state=active`);
    expect(list.status).toBe(200);
    await page.goto('/scheduling/pm');
    await expect(page.getByRole('heading', { name: 'PM schedules', level: 1 })).toBeVisible();
    await page.waitForLoadState('networkidle');
    await fitsWidth(page, 'PM list at 320 px');
    await expect(action(main(page), /^(Add|New) PM schedule$/)).toBeVisible();
    const one = list.body.items.find((x) => x.nextDue);
    if (one) {
      const card = main(page).locator('tbody tr, li, .ww-card').filter({ hasText: one.name }).first();
      await expect(card).toBeVisible();
      await expect(card).toContainText(dateShown(one.nextDue!));
      const around = `${(await card.textContent()) ?? ''} ${(await main(page).locator('thead').allTextContents()).join(' ')}`;
      expect(around, 'the zone label in the card or the header').toMatch(zoneLabel(tz, new Date(`${one.nextDue}T12:00:00Z`)));
      await expect(card).toContainText(/Active/);
    }
    net.check('PM list (phone)');
  } finally {
    await ctx.close();
  }
});
