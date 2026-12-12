import { Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { apiJson } from './support-r2a';
import { firstSite } from './support-r2b';
import { ADMIN, apiWrite, main, opId, watch } from './support-run5a';
import { narrate } from './support-demo';
import { ensureRefrigerantSite } from './support-run14';

// Run 14 R4 E2E and runtime validation (QA H17, written red first BEFORE the R4 screens exist). Pack C refrigerant round R4: REF-41 (one
// exceedance record and one unassigned repair work order from the posting), REF-39 (the exceedance clocks panel: due date in the SITE zone,
// two-tap links), REF-42 (leaks one by one), REF-43 and REF-44 (initial and follow-up verification tests; the follow-up pass satisfies the
// repair and follow-up clocks), REF-45 (outcome verified). Live stack, seeded organization acme, the shipped hvac_refrigerant pack switched on
// at North Plant (run14-r1 chain first) and the R2 method and parameter sets approved there (run14-r2 chain). Selector contract (QA seams; the
// R4 markup does not exist yet, so the Developer builds to these or QA fixes them against the markup at Gate 4, as H8 did for R3):
//   list  /refrigerant/exceedances: table data-testid="ref-ex-list", one row per record naming the appliance, a link to the detail;
//   detail /refrigerant/exceedances/:id: data-testid="ref-ex-summary" (exceedance date, rule set, rate), links "Calculation" and "Transaction";
//         data-testid="ref-ex-clocks" (rows: template code, "<due> (<zone>)", status words Running | Satisfied | Overdue | Paused);
//         data-testid="ref-ex-orders" (the repair work order, "Unassigned"); data-testid="ref-ex-outcome" (Open | Verified | ...);
//   leak form data-testid="ref-ex-leak-form": #ex-leak-location, #ex-leak-component, #ex-leak-identified, button "Add leak"; errors in
//         data-testid="ref-ex-leak-error"; leak rows data-testid="ref-ex-leaks", each with button "Mark repaired" opening a dialog with
//         #ex-repaired-on, #ex-status-reason and button "Save";
//   test form data-testid="ref-ex-test-form": #ex-test-kind (Initial verification test | Follow-up verification test), #ex-test-leak,
//         #ex-test-method, #ex-test-result (Held | Failed), #ex-test-normal (checkbox, follow-up only), button "Record test".
//   1. chained happy path (the RV watch-run, @demo): API set-up -> post an exceeding addition (form) -> exceedance list -> detail (record,
//      unassigned work order, repair clock with its due date) -> add a leak (form) -> mark it repaired -> initial test held -> follow-up clock
//      (Worker cycle) -> follow-up test held -> both clocks satisfied, outcome verified;
//   2. negative: a leak without a location is refused on the form and nothing persisted (out-of-band API read).

test.describe.configure({ mode: 'serial' });
test.use({ actionTimeout: 15_000 });

const stamp = Date.now().toString(36);
const STAMP = stamp.toUpperCase();
const CIRCUIT = `RK-R4-${STAMP} circuit 1`;
const items = <T>(b: unknown): T[] => (Array.isArray(b) ? (b as T[]) : ((b as { items?: T[] })?.items ?? []));

type Lookups = { classes: { id: string; label: string; active: boolean }[]; locations: { id: string; path: string; siteId: string; open: boolean }[] };
type ExRow = { id: string; applianceId: string };
type ExClock = { clockId: string; templateCode: string; status: string; dueLocalDate: string; siteTzId: string };
type ExDetail = {
  id: string; exceedanceDate: string; repairWorkOrderId: string; calcRunId: string; transactionId: string;
  clocks: ExClock[]; leaks: { id: string; location?: string; status: string }[]; tests: { id: string; kind?: string; status: string }[];
  workOrders: { id: string; role: string; assigneeId?: string | null }[]; outcome?: { state: string };
};

const exceedances = async (page: Page, appliance: string) => items<ExRow>((await apiJson(page, 'GET', `/api/v1/refrigerant/exceedances?assetId=${appliance}`)).body);
const detail = async (page: Page, id: string) => (await apiJson<ExDetail>(page, 'GET', `/api/v1/refrigerant/exceedances/${id}`)).body;
const clockOf = (d: ExDetail, code: string) => d.clocks?.find((k) => k.templateCode === code);

/** Polls the detail until <code> has <status> (a Worker cycle starts the follow-up clock, R3 H6) or the wait ends. */
async function waitClock(page: Page, id: string, code: string, status: string, ms = 90_000): Promise<ExClock | undefined> {
  const end = Date.now() + ms;
  while (Date.now() < end) {
    const hit = clockOf(await detail(page, id), code);
    if (hit && hit.status === status) return hit;
    await page.waitForTimeout(5_000);
  }
  return undefined;
}

async function asset(page: Page, body: Record<string, unknown>): Promise<string> {
  const made = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/assets', {
    id: null, parentAssetId: null, description: null, manufacturer: null, model: null, serialNumber: null, criticalityLevelId: null, safetyCritical: false, installDate: null,
    purchaseDate: null, purchaseCost: null, replacementValue: null, supplierName: null, catchAll: false, quickCreate: false,
    acknowledgedWarnings: ['similar_name', 'duplicate_serial', 'naming_convention', 'parent_other_location'], clientTime: null, deviceId: null, ...body,
  }, opId());
  expect(made.status, `asset ${String(body.name)} (API set-up): ${JSON.stringify(made.body)}`).toBeLessThan(300);
  return made.body.id;
}

/** Equipment and one circuit through the API (100 lb, rule set 84.106, comfort cooling from yesterday); the circuit id. */
async function circuit(page: Page, name: string, tag: string): Promise<string> {
  const site = await firstSite(page);
  const lookups = (await apiJson<Lookups>(page, 'GET', '/api/v1/assets/lookups')).body;
  const cls = lookups.classes.find((c) => c.active && !/refrigerant|vehicle/i.test(c.label)) ?? lookups.classes[0];
  const appClass = lookups.classes.find((c) => /refrigerant/i.test(c.label));
  expect(appClass, 'the refrigerant appliance class is provisioned by the R1 switch-on (run14-r1 chain first)').toBeTruthy();
  const loc = lookups.locations.find((l) => l.siteId === site.id && l.open) ?? lookups.locations[0];
  const eq = await asset(page, { name: `${name} equipment`, classId: cls.id, locationId: loc.id, tag: `${tag}-EQ` });
  const id = await asset(page, { name, classId: appClass!.id, locationId: loc.id, parentAssetId: eq, tag, quickCreate: true });
  const yesterday = new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Chicago', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date(Date.now() - 86_400_000));
  for (const [code, value] of [['ref_full_charge', '100'], ['ref_rule_set', 'rule_84_106'], ['ref_category', 'comfort_cooling']]) {
    const r = await apiWrite(page, 'POST', `/api/v1/assets/${id}/attributes/${code}`, { value, effectiveFrom: yesterday, editKind: 'changed', reason: 'Nameplate read on site' }, opId());
    expect(r.status, `set ${code} (API set-up): ${JSON.stringify(r.body)}`).toBeLessThan(300);
  }
  return id;
}

/** The post form (R1/R3 markup, post-transaction.ts): a 12 lb leak-service addition on the circuit. */
async function postExceeding(page: Page, applianceId: string): Promise<void> {
  await page.goto(`/refrigerant/post?appliance=${applianceId}`);
  const m = main(page);
  await expect(m.locator('#rp-app')).toHaveValue(applianceId);
  await m.locator('#rp-dir').selectOption({ label: 'Add' });
  await m.locator('#rp-reason').selectOption({ label: 'Leak service' });
  await m.locator('#rp-lb').fill('12');
  await m.locator('#rp-tsel').selectOption({ label: 'R-404A' });
  await m.getByRole('button', { name: 'Post the transaction' }).click();
  await expect(m.getByTestId('ref-post-result')).toBeVisible();
}

async function recordTest(page: Page, kind: 'Initial verification test' | 'Follow-up verification test', leakLocation: string): Promise<void> {
  const form = main(page).getByTestId('ref-ex-test-form');
  await form.locator('#ex-test-kind').selectOption({ label: kind });
  await form.locator('#ex-test-leak').selectOption({ label: leakLocation });
  await form.locator('#ex-test-method').selectOption({ index: 1 });
  await form.locator('#ex-test-result').selectOption({ label: 'Held' });
  if (kind === 'Follow-up verification test') await form.locator('#ex-test-normal').check();
  await form.getByRole('button', { name: 'Record test' }).click();
  // QA H8: wait for the save (the button is disabled while saving) and the new test in the list before any API read
  const tests = main(page).locator('section').filter({ has: page.getByRole('heading', { name: 'Verification tests', level: 2 }) });
  await expect(tests.getByRole('listitem').filter({ hasText: kind })).toContainText('Held');
}

// ================================================================================================ 1. chained happy path

test('Run 14 R4 chain: exceeding addition -> exceedance record -> repair clock -> leak repaired -> verification tests -> chain verified @demo', async ({ page, browser }) => {
  test.setTimeout(900_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  await ensureRefrigerantSite(page, browser, stamp); // QA H8: idempotent API set-up (pack on, method, parameter set)
  const net = watch(page);
  const applianceId = await circuit(page, CIRCUIT, `AP4-${STAMP}`);

  // ---- REF-41: the posting creates one record and one unassigned repair work order ----
  await postExceeding(page, applianceId);
  const rows = await exceedances(page, applianceId);
  expect(rows.length, 'one exceedance record for the circuit (API, REF-38)').toBe(1);
  const exId = rows[0].id;
  await net.check('/refrigerant/post (exceedance)');
  await page.goto('/refrigerant/exceedances');
  const m = main(page);
  await m.getByTestId('ref-ex-list').getByRole('row').filter({ hasText: CIRCUIT }).getByRole('link').first().click();
  await expect(page).toHaveURL(new RegExp(`/refrigerant/exceedances/${exId}$`));
  let d = await detail(page, exId);
  await expect(m.getByTestId('ref-ex-summary')).toContainText(d.exceedanceDate);
  const repairOrder = d.workOrders.find((w) => w.role === 'repair');
  expect(repairOrder?.id, 'the repair work order is linked (API)').toBe(d.repairWorkOrderId);
  expect(repairOrder?.assigneeId ?? null, 'nobody is assigned (D5)').toBeNull();
  await expect(m.getByTestId('ref-ex-orders')).toContainText('Unassigned');
  expect(await m.innerText()).not.toMatch(/\bapproved\b|\bcompliant\b|\bcertified\b/i);
  await net.check('/refrigerant/exceedances/:id');

  // ---- REF-39: the repair clock on the clocks panel, due date in the site zone; two taps reach the calculation ----
  const repair = clockOf(d, 'ref84.repair');
  expect(repair, 'the repair clock exists on the record (API)').toBeTruthy();
  const repairRow = () => m.getByTestId('ref-ex-clocks').getByRole('row').filter({ hasText: 'ref84.repair' }).first();
  await expect(repairRow()).toContainText(`${repair!.dueLocalDate} (${repair!.siteTzId})`);
  await expect(repairRow()).toContainText('Running');
  await expect(m.getByRole('link', { name: 'Calculation', exact: true })).toHaveAttribute('href', new RegExp(d.calcRunId));

  // ---- REF-42: a leak through the form, then marked repaired ----
  const LOCATION = `Condenser coil, row 3 return bend ${STAMP}`;
  const leakForm = m.getByTestId('ref-ex-leak-form');
  await leakForm.locator('#ex-leak-location').fill(LOCATION);
  await leakForm.locator('#ex-leak-component').selectOption({ index: 1 });
  await leakForm.getByRole('button', { name: 'Add leak' }).click();
  await expect(m.getByTestId('ref-ex-leaks')).toContainText(LOCATION);
  d = await detail(page, exId);
  const leak = d.leaks.find((l) => (l.location ?? '').includes(STAMP));
  expect(leak?.status, 'the leak persisted as identified (API)').toBe('identified');
  await m.getByTestId('ref-ex-leaks').getByRole('row').filter({ hasText: LOCATION }).getByRole('button', { name: 'Mark repaired' }).click();
  const dlg = page.getByRole('dialog');
  const today = new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Chicago', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());
  await dlg.locator('#ex-repaired-on').fill(today);
  await dlg.locator('#ex-status-reason').fill('Brazed the return bend and pressure tested');
  await dlg.getByRole('button', { name: 'Save' }).click();
  await expect(dlg).toBeHidden();
  expect((await detail(page, exId)).leaks.find((l) => l.id === leak!.id)?.status, 'repaired (API)').toBe('repaired');
  await net.check('/refrigerant/exceedances/:id (leak)');

  // ---- REF-43: the initial verification test (held); the R3 engine starts the follow-up clock within a Worker cycle ----
  await recordTest(page, 'Initial verification test', LOCATION);
  await expect(m.getByTestId('ref-ex-leaks')).toContainText('Held');
  const follow = await waitClock(page, exId, 'ref84.followup', 'running');
  expect(follow, 'the follow-up clock starts from the held initial test (API, R3 H6)').toBeTruthy();
  await page.reload();
  await expect(m.getByTestId('ref-ex-clocks').getByRole('row').filter({ hasText: 'ref84.followup' }).first()).toContainText(`${follow!.dueLocalDate} (${follow!.siteTzId})`);

  // ---- REF-44 / REF-45: the follow-up test (held) satisfies both clocks; the outcome is verified ----
  await recordTest(page, 'Follow-up verification test', LOCATION);
  d = await detail(page, exId);
  expect((await waitClock(page, exId, 'ref84.repair', 'satisfied', 30_000))?.status, 'the repair clock is satisfied (API)').toBe('satisfied');
  d = await detail(page, exId);
  expect(clockOf(d, 'ref84.followup')?.status, 'the follow-up clock is satisfied (API)').toBe('satisfied');
  expect(d.outcome?.state, 'the outcome is verified (API)').toBe('verified');
  await page.reload();
  await expect(repairRow()).toContainText('Satisfied');
  await expect(m.getByTestId('ref-ex-outcome')).toContainText('Verified');
  await net.check('/refrigerant/exceedances/:id (verified)');
  await narrate(page, 'Refrigerant step 4, the repair chain', `${CIRCUIT} took 12 lb (exceeds): one exceedance record, one unassigned repair order, the repair clock due ${repair!.dueLocalDate}; the leak was repaired, both verification tests held, the clocks are satisfied and the outcome is verified.`);
});

// ================================================================================================ 2. negative: a leak needs a location

test('Run 14 R4 negative: a leak without a location is refused on the form and nothing persisted', async ({ page, browser }) => {
  test.setTimeout(300_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  await ensureRefrigerantSite(page, browser, stamp); // QA H8: self-sufficient (the desktop project runs before the R1 chain switches the pack on)
  const applianceId = await circuit(page, `${CIRCUIT} neg`, `AP4N-${STAMP}`);
  await postExceeding(page, applianceId);
  const rows = await exceedances(page, applianceId);
  expect(rows.length, 'the exceedance record exists (API set-up premise)').toBe(1);
  await page.goto(`/refrigerant/exceedances/${rows[0].id}`);
  const form = main(page).getByTestId('ref-ex-leak-form');
  await form.locator('#ex-leak-component').selectOption({ index: 1 });
  await form.getByRole('button', { name: 'Add leak' }).click();
  await expect(main(page).getByTestId('ref-ex-leak-error')).toContainText(/location/i);
  expect((await detail(page, rows[0].id)).leaks?.length ?? 0, 'no leak persisted (out-of-band API read)').toBe(0);
});
