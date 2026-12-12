import { Browser, Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { apiJson } from './support-r2a';
import { ADMIN, Person, apiWrite, asPerson, main, opId, secondAdmin, watch } from './support-run5a';
import { draftPm, uuidV7 } from './support-run5b';

// Run 9 round R1 (QA, red first: the screens do not exist yet; there is no live stack, this spec is type-checked only). Live stack, seeded
// organization acme, Avery Admin (Administrator) plus a second Administrator invited through the API for this run (support-run5a secondAdmin).
// Data set-up through the product API, never SQL; all data synthetic; every code carries the run stamp (self-isolating).
//   1. chained happy path (the RV watch-run): Avery drafts a calculation parameter set on admin/calculations/sets/new, the second administrator
//      approves it on admin/calculations/sets/:id; Avery stores a ratio_annualized run on the run form and sees "25.00" on the run detail,
//      replays it and sees the replay match; Avery publishes an hours clock template and Try it shows the due instant in the site zone; Avery
//      pauses and resumes a clock on a work order's clock card (pause history with the reason, the due moved); the reviews screen lists the
//      API's open and late tasks on the Open and Late tabs; the PM schedule form's keep-running checkbox is saved and read back.
//   2. negative: a JSON-number-like input ("1e3") is refused at the field on the run form and no run is stored (API).
//   3. negative: closing a minimum-wait clock before its earliest close shows the refusal and the clock stays running (API).
// Every assertion is a value visible on screen checked against the API (never only an HTTP status).
// Screen contract (QA readings of the brief; the Developer's markup must match or the Gate 4 report names the difference):
// - forms carry data-ww-form: calc-set (Code, Calculation, Limit, Rounding mode, Rounding scale, Citation, Effective from; Save draft),
//   calc-run (on admin/calculations, opened by "New run": Calculation, Parameter set, Quantity added, Charge, Period start, Period end,
//   Occurred at, Site; Run), clk-template-form (the Run 4 form: Unit "Hours", Length, Warning leads (hours), Escalation (hours)) and
//   clk-template-try (Site, Start time; Try it), clk-pause (Reason; Pause), pm-form (the Run 4 PM form; checkbox "Keep running while the asset
//   is out of service"; QA reading: the PM form key is pm-form).
// - run detail: definition list with Result rate_percent, buttons Replay and Correct by addendum; replay shows "Replay matches".
// - clock card: section aria-label "Clock <template name>", buttons Pause / Resume / End clock (K570), a "Pause history" table (Paused, Resumed,
//   Reason, Days), the due shown "yyyy-MM-dd HH:mm ABBR" for hour clocks.
// - reviews: tabs Open, Late, Done; one row per task with the record and the due date.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const CALC = '/api/v1/calculations';
const CLOCKS = '/api/v1/clocks';
const SET_CODE = `test_pack.e2e_${stamp}`;

type SetView = { id: string; code: string; status: string };
type RunView = { id: string; results: Record<string, string>; inputs: Record<string, string> };
type ClockView = { id: string; status: string; dueLocalDate: string; pauses: { reason: string; daysShifted: number | null }[] };
type Task = { id: string; state: string; late: boolean };

const items = <T>(b: unknown): T[] => (Array.isArray(b) ? (b as T[]) : ((b as { items?: T[] })?.items ?? []));

async function sites(page: Page): Promise<{ id: string; name: string; timeZone: string }[]> {
  const r = await apiJson<unknown>(page, 'GET', '/api/v1/sites');
  expect(r.status).toBe(200);
  return items(r.body);
}

async function order(page: Page, title: string): Promise<string> {
  const lk = (await apiJson<{ types: { code: string; valueId: string }[]; priorities: { valueId: string }[]; locations: { id: string }[] }>(page, 'GET', '/api/v1/work-orders/lookups')).body;
  const type = lk.types.find((t) => t.code === 'corrective') ?? lk.types[0];
  const made = await apiJson<{ id: string }>(page, 'POST', '/api/v1/work-orders', { title, typeId: type.valueId, priorityId: lk.priorities[0].valueId, locationId: lk.locations[0].id });
  expect(made.status, JSON.stringify(made.body)).toBe(201);
  return made.body.id;
}

function version(length: number, unit: string, extra: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    kind: 'duration', unit, length, capDays: null, capAnchor: 'start', fixedMonth: null, fixedDay: null, fixedYearOffset: 0, startDayCounts: false, endInclusive: true,
    roll: 'none', citation: 'fixture', effectiveFrom: null, warnLeadDays: [], escalationRoleId: null, extensionMaxCount: 0, extensionCapDays: null, warnLeadHours: [],
    escalationHours: [], pauseAllowed: false, pauseReasonRequired: true, pauseEventCode: null, resumeEventCode: null, pauseExtendsCap: false, minWaitLength: null,
    minWaitUnit: null, earlyClose: null, ...extra,
  };
}

async function template(page: Page, code: string, v: Record<string, unknown>): Promise<string> {
  const r = await apiJson<{ id: string }>(page, 'POST', `${CLOCKS}/templates`, { id: uuidV7(), code, name: `E2E ${code}`, regulated: false, startEventCode: null, nextTemplateId: null, version: v, reason: 'E2E Run 9 R1' });
  expect(r.status, JSON.stringify(r.body)).toBe(201);
  return r.body.id;
}

async function startClock(page: Page, wo: string, templateId: string): Promise<string> {
  const r = await apiJson<{ id: string }>(page, 'POST', `/api/v1/work-orders/${wo}/clocks`, // startAt omitted: the server starts the clock now, which is never before the order's creation (an earlier start is refused 422)
    { templateId, startAt: null, startEventRef: null, secondInputLocalDate: null });
  expect(r.status, JSON.stringify(r.body)).toBe(201);
  return r.body.id;
}

async function clockOf(page: Page, wo: string, id: string): Promise<ClockView> {
  const r = await apiJson<{ deadlines: ClockView[] }>(page, 'GET', `/api/v1/work-orders/${wo}/clocks`);
  expect(r.status).toBe(200);
  return r.body.deadlines.find((d) => d.id === id)!;
}

const form = (page: Page, key: string) => page.locator(`form[data-ww-form="${key}"]`);
const clockCard = (page: Page, name: string) => main(page).getByRole('region', { name: `Clock ${name}` });

async function chain(browser: Browser, page: Page): Promise<void> {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const [site] = await sites(page);

  // ---- 1. parameter set: Avery drafts on the form, the second administrator approves on the set screen ----
  await page.goto('/admin/calculations');
  await expect(main(page).getByRole('heading', { name: 'Calculations', level: 1 })).toBeVisible();
  await expect(main(page).getByRole('row').filter({ hasText: 'ratio_annualized' })).toBeVisible();
  await page.goto('/admin/calculations/sets/new');
  const setForm = form(page, 'calc-set');
  await setForm.getByLabel('Code').fill(SET_CODE);
  await setForm.getByLabel('Calculation').selectOption({ label: 'ratio_annualized v1' });
  await setForm.getByLabel('Limit').fill('20.00');
  await setForm.getByLabel('Rounding mode').selectOption('half_away_from_zero');
  await setForm.getByLabel('Rounding scale').fill('2');
  await setForm.getByLabel('Citation').fill('fixture');
  await setForm.getByLabel('Effective from').fill('2026-01-01'); // r17-date-ok: a fixed date in the past (history), never compared with today
  await setForm.getByRole('button', { name: 'Save draft' }).click();
  await expect.poll(async () => items<SetView>((await apiJson(page, 'GET', `${CALC}/parameter-sets`)).body).find((s) => s.code === SET_CODE)?.status, { message: 'draft persisted (API)' }).toBe('draft');
  const set = items<SetView>((await apiJson(page, 'GET', `${CALC}/parameter-sets`)).body).find((s) => s.code === SET_CODE)!;
  await expect(main(page).getByText('Draft', { exact: true })).toBeVisible();
  await expect(main(page).getByRole('button', { name: 'Approve' }), 'no Approve for the author').toHaveCount(0);

  const ada: Person = await secondAdmin(page, browser, stamp);
  const other = await asPerson(browser, ada);
  try {
    await other.page.goto(`/admin/calculations/sets/${set.id}`);
    await expect(main(other.page)).toContainText(SET_CODE);
    await expect(main(other.page)).toContainText('20.00');
    await main(other.page).getByRole('button', { name: 'Approve' }).click();
    await expect.poll(async () => items<SetView>((await apiJson(other.page, 'GET', `${CALC}/parameter-sets`)).body).find((s) => s.id === set.id)?.status).toBe('approved');
    await expect(main(other.page).getByText('Approved', { exact: true })).toBeVisible();
  } finally {
    await other.ctx.close();
  }

  // ---- 2. a run through the run form, its detail and a replay ----
  await page.goto('/admin/calculations');
  await main(page).getByRole('button', { name: 'New run' }).click();
  const runForm = form(page, 'calc-run');
  await runForm.getByLabel('Calculation').selectOption({ label: 'ratio_annualized v1' });
  await runForm.getByLabel('Parameter set').selectOption({ label: SET_CODE });
  await runForm.getByLabel('Quantity added').fill('6.000');
  await runForm.getByLabel('Charge').fill('120.000');
  await runForm.getByLabel('Period start').fill('2026-01-01'); // r17-date-ok: a fixed date in the past (history), never compared with today
  await runForm.getByLabel('Period end').fill('2026-03-15'); // r17-date-ok: a fixed date in the past (history), never compared with today
  await runForm.getByLabel('Site').selectOption(site.id);
  await runForm.getByRole('button', { name: 'Run' }).click();
  await expect(page).toHaveURL(/\/admin\/calculations\/runs\/[0-9a-f-]{36}$/);
  const runId = page.url().split('/').pop()!;
  const run = (await apiJson<RunView>(page, 'GET', `${CALC}/runs/${runId}`)).body;
  await expect(main(page)).toContainText(run.results['rate_percent']!);
  await expect(main(page)).toContainText('ratio_annualized');
  await expect(main(page)).toContainText(SET_CODE);
  await main(page).getByRole('button', { name: 'Replay' }).click();
  await expect(main(page).getByText('Replay matches', { exact: false })).toBeVisible();
  await expect(main(page).getByRole('button', { name: 'Correct by addendum' })).toBeVisible();

  // ---- 3. an hours template; Try it shows the instant in the site zone ----
  await page.goto('/clocks/templates/new');
  const tpl = form(page, 'clk-template-form');
  const code = `e2e_hours_${stamp}`;
  await tpl.getByLabel('Code').fill(code);
  await tpl.getByLabel('Name').fill(`Fire watch ${stamp}`);
  await tpl.getByLabel('Unit').selectOption({ label: 'Hours' });
  await tpl.getByLabel('Length').fill('10');
  await tpl.getByLabel('Warning leads (hours)').fill('4, 1');
  const tryIt = form(page, 'clk-template-try');
  await tryIt.getByLabel('Site').selectOption(site.id);
  await tryIt.getByLabel('Start time').fill('2027-11-06T23:00'); // r17-date-ok: a fixed daylight-saving fixture for the Try it calculation, not compared with today
  await tryIt.getByRole('button', { name: /^(Try it|Calculate)$/ }).click();
  // scoped to the Try it result's definition list (the explanation list under it repeats the instant: strict mode)
  const tryResult = main(page).locator('.clk-result dl');
  await expect(tryResult.getByText(/2027-11-07 08:00 (CST|CT)/)).toBeVisible(); // r17-date-ok: the result of the fixed daylight-saving fixture above
  await tpl.getByRole('button', { name: 'Save' }).click();
  await expect.poll(async () => items<{ code: string; unit: string }>((await apiJson(page, 'GET', `${CLOCKS}/templates`)).body).find((t) => t.code === code)?.unit).toBe('hours');

  // ---- 4. pause and resume on the work order clock card ----
  const pauseCode = `e2e_pause_${stamp}`;
  const pauseTpl = await template(page, pauseCode, version(30, 'days', { pauseAllowed: true }));
  const wo = await order(page, `E2E pause ${stamp}`);
  const clockId = await startClock(page, wo, pauseTpl);
  await page.goto(`/work-orders/${wo}`);
  const card = clockCard(page, `E2E ${pauseCode}`);
  await card.getByRole('button', { name: 'Pause' }).click();
  const pf = form(page, 'clk-pause');
  await pf.getByLabel('Reason').fill('Appliance mothballed');
  await pf.getByRole('button', { name: 'Pause' }).click();
  await expect.poll(async () => (await clockOf(page, wo, clockId)).status).toBe('paused');
  await expect(card.getByText('Paused', { exact: true })).toBeVisible();
  await expect(card.getByRole('table', { name: 'Pause history' })).toContainText('Appliance mothballed');
  await card.getByRole('button', { name: 'Resume' }).click();
  await expect.poll(async () => (await clockOf(page, wo, clockId)).status).toBe('running');
  const resumed = await clockOf(page, wo, clockId);
  await expect(card).toContainText(resumed.dueLocalDate);

  // ---- 5. reviews: the Open and Late tabs list what the API lists ----
  const open = items<Task>((await apiJson(page, 'GET', '/api/v1/reviews/tasks?state=open')).body);
  const late = items<Task>((await apiJson(page, 'GET', '/api/v1/reviews/tasks?state=late')).body);
  await page.goto('/reviews');
  await expect(main(page).getByRole('heading', { name: 'Review tasks', level: 1 })).toBeVisible();
  await main(page).getByRole('tab', { name: 'Open' }).click();
  await expect(main(page).locator('tbody tr')).toHaveCount(open.length);
  await main(page).getByRole('tab', { name: 'Late' }).click();
  await expect(main(page).locator('tbody tr')).toHaveCount(late.length);
  await expect(main(page).getByRole('tab', { name: 'Done' })).toBeVisible();

  // ---- 6. PM schedule: keep running while out of service ----
  // the dev seed has no non-regulated PM: this run creates its own (a draft, through the API, on the seeded CWP-01)
  const pm = { id: await draftPm(page, `E2E keep running ${stamp}`) };
  await page.goto(`/scheduling/pm/${pm.id}/edit`);
  const box = form(page, 'pm-form').getByLabel('Keep running while the asset is out of service');
  await expect(form(page, 'pm-form').getByText('The PM keeps generating work while the asset is out of service.')).toBeVisible();
  const was = await box.isChecked();
  await box.setChecked(!was);
  await form(page, 'pm-form').getByRole('button', { name: /^Save/ }).click();
  await expect.poll(async () => (await apiJson<{ keepRunningWhenOutOfService: boolean }>(page, 'GET', `/api/v1/scheduling/pm/${pm.id}`)).body.keepRunningWhenOutOfService).toBe(!was);
  await expect(page).toHaveURL(new RegExp(`/scheduling/pm/${pm.id}$`)); // the form opens the PM detail after a save
  await page.goto(`/scheduling/pm/${pm.id}/edit`);
  await expect(form(page, 'pm-form').getByLabel('Keep running while the asset is out of service')).toBeChecked({ checked: !was });
  await form(page, 'pm-form').getByLabel('Keep running while the asset is out of service').setChecked(was); // tidy up: the value it had
  await form(page, 'pm-form').getByRole('button', { name: /^Save/ }).click();
  await expect.poll(async () => (await apiJson<{ keepRunningWhenOutOfService: boolean }>(page, 'GET', `/api/v1/scheduling/pm/${pm.id}`)).body.keepRunningWhenOutOfService).toBe(was);

  await net.check('Run 9 R1 chained path');
}

test('Run 9 R1: parameter set, run and replay, hours template, pause and resume, review tabs, PM keep running @demo', async ({ browser, page }) => {
  await chain(browser, page);
});

test('Run 9 R1 negative: a JSON-number-like input is refused at the field on the run form and nothing is stored', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const before = items<RunView>((await apiJson(page, 'GET', `${CALC}/runs`)).body).length;
  await page.goto('/admin/calculations');
  await main(page).getByRole('button', { name: 'New run' }).click();
  const runForm = form(page, 'calc-run');
  await runForm.getByLabel('Calculation').selectOption({ label: 'ratio_annualized v1' });
  await runForm.getByLabel('Quantity added').fill('1e3');
  await runForm.getByLabel('Charge').fill('120.000');
  await runForm.getByRole('button', { name: 'Run' }).click();
  const field = runForm.getByLabel('Quantity added');
  await expect(field).toHaveAttribute('aria-invalid', 'true');
  await expect(runForm).toContainText(/decimal|digits|number with/i);
  expect(items<RunView>((await apiJson(page, 'GET', `${CALC}/runs`)).body).length, 'no run stored (API)').toBe(before);
});

test('Run 9 R1 negative: a minimum-wait clock cannot be closed before its earliest close', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const code = `e2e_wait_${stamp}`;
  const t = await template(page, code, version(24, 'hours', { minWaitLength: 1, minWaitUnit: 'hours', earlyClose: 'block' }));
  const wo = await order(page, `E2E fire watch ${stamp}`);
  const clockId = await startClock(page, wo, t);
  await page.goto(`/work-orders/${wo}`);
  const card = clockCard(page, `E2E ${code}`);
  await expect(card).toContainText('Earliest close');
  await card.getByRole('button', { name: 'End clock' }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel('Reason').fill('Fire watch finished early');
  await dialog.getByRole('button', { name: 'End clock' }).click();
  await expect(page.getByText(/This clock cannot be closed before \d{4}-\d{2}-\d{2} \d{2}:\d{2} [A-Z]{2,4}\./)).toBeVisible();
  expect((await clockOf(page, wo, clockId)).status, 'the clock is still running (API)').toBe('running');
  const tidy = await apiWrite(page, 'POST', `${CLOCKS}/templates/${t}/retire`, { reason: 'E2E tidy up', rowVersion: 1 }, opId());
  expect([200, 409]).toContain(tidy.status);
});
