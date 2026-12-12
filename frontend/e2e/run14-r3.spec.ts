import { Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { apiJson } from './support-r2a';
import { firstSite } from './support-r2b';
import { ADMIN, apiWrite, main, opId, watch } from './support-run5a';
import { narrate } from './support-demo';
import { ensureRefrigerantSite } from './support-run14';

// Run 14 R3 E2E and runtime validation (QA H10, written red first; selectors fixed by QA H8 against the R3 markup: post-transaction.ts,
// refrigerant-r3.ts result panel and clocks panel, features/assets/dialogs.ts status dialog with the class's evacuation confirmation).
// Pack C refrigerant round R3: REF-23 (the result panel of a posted addition), REF-30 and REF-32 (the appliance clocks panel: the repair
// clock with its due date in the SITE zone, zone named), REF-34 (mothball with the evacuation confirmation pauses the clock; the panel lists
// what did not pause). Live stack, seeded organization acme, the shipped hvac_refrigerant pack switched on at North Plant (run14-r1 chain
// first), the R2 method and parameter sets approved there (run14-r2 chain; otherwise the result panel says why and the clock half is skipped
// with that reason). The repair clock hangs from R4's exceedance record (RR11, H4): from R4 (QA H17, disclosed edit) the posting creates the
// record and starts the clock inline, so the clock half is asserted. Every other step runs.
//   1. chained happy path (the RV watch-run, @demo): API set-up -> post an exceeding addition -> result panel -> clocks panel (not-paused
//      list) -> mothball with the confirmation -> [clock: due date and zone, paused];
//   2. negative: mothball without the confirmation is refused on the dialog and the status is unchanged (out-of-band API read).

test.describe.configure({ mode: 'serial' });
test.use({ actionTimeout: 15_000 }); // QA H8: a wrong selector fails in 15 s, never at the test timeout

const stamp = Date.now().toString(36);
const STAMP = stamp.toUpperCase();
const CIRCUIT = `CH-R3-${STAMP} circuit 1`;
const items = <T>(b: unknown): T[] => (Array.isArray(b) ? (b as T[]) : ((b as { items?: T[] })?.items ?? []));

type Lookups = { classes: { id: string; label: string; active: boolean }[]; locations: { id: string; path: string; siteId: string; open: boolean }[] };
type TxRow = { id: string; applianceId: string };
type CalcRead = { state: string; stateReason?: string; ratePercent?: string; ratePercentExact?: string; shadow?: { label?: string } | null };
type ClockItem = { clockId?: string; templateCode: string; dueLocalDate: string; siteTzId: string; status: string };
type Panel = { items: ClockItem[]; notPaused?: string[] };
type AssetDetail = { status: string; rowVersion: number };

const transactions = async (page: Page, appliance: string) => items<TxRow>((await apiJson(page, 'GET', `/api/v1/refrigerant/transactions?applianceId=${appliance}`)).body);
const panel = async (page: Page, appliance: string) => (await apiJson<Panel>(page, 'GET', `/api/v1/refrigerant/appliances/${appliance}/clocks`)).body;

/** The result chip words (refrigerant-r3.ts resultText over refR3.states of core/strings/refrigerant.ts). */
const R3_STATES: Record<string, string> = {
  exceeds: 'Exceeds', does_not_exceed: 'Does not exceed', unknown: 'Unknown', needs_review: 'Needs review', not_required: 'Not required',
  provisional_exceeds: 'Provisionally exceeds (not the record)',
};

/** Polls the clocks panel (the starter runs once per Worker cycle) until a ref84.repair clock with <status> is listed or the wait ends. */
async function waitClock(page: Page, appliance: string, status: string, ms = 60_000): Promise<ClockItem | undefined> {
  const end = Date.now() + ms;
  while (Date.now() < end) {
    const hit = (await panel(page, appliance)).items?.find((i) => i.templateCode === 'ref84.repair' && i.status === status);
    if (hit) return hit;
    await page.waitForTimeout(5_000);
  }
  return undefined;
}

/** An asset through the product API (the full CreateAsset body); its id. */
async function asset(page: Page, body: Record<string, unknown>): Promise<string> {
  const made = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/assets', {
    id: null, parentAssetId: null, description: null, manufacturer: null, model: null, serialNumber: null, criticalityLevelId: null, safetyCritical: false, installDate: null,
    purchaseDate: null, purchaseCost: null, replacementValue: null, supplierName: null, catchAll: false, quickCreate: false,
    acknowledgedWarnings: ['similar_name', 'duplicate_serial', 'naming_convention', 'parent_other_location'], clientTime: null, deviceId: null, ...body,
  }, opId());
  expect(made.status, `asset ${String(body.name)} (API set-up): ${JSON.stringify(made.body)}`).toBeLessThan(300);
  return made.body.id;
}

/** Equipment and one circuit through the API (100 lb, rule set 84.106, comfort cooling from yesterday when asked); the circuit id. */
async function circuit(page: Page, name: string, tag: string, withValues = true): Promise<string> {
  const site = await firstSite(page);
  const lookups = (await apiJson<Lookups>(page, 'GET', '/api/v1/assets/lookups')).body;
  const cls = lookups.classes.find((c) => c.active && !/refrigerant|vehicle/i.test(c.label)) ?? lookups.classes[0];
  const appClass = lookups.classes.find((c) => /refrigerant/i.test(c.label));
  test.skip(!appClass, 'the refrigerant appliance class is provisioned by the R1 switch-on (run14-r1 chain first)');
  const loc = lookups.locations.find((l) => l.siteId === site.id && l.open) ?? lookups.locations[0];
  const eq = await asset(page, { name: `${name} equipment`, classId: cls.id, locationId: loc.id, tag: `${tag}-EQ` });
  const id = await asset(page, { name, classId: appClass!.id, locationId: loc.id, parentAssetId: eq, tag, quickCreate: true });
  if (withValues) {
    const yesterday = new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Chicago', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date(Date.now() - 86_400_000));
    for (const [code, value] of [['ref_full_charge', '100'], ['ref_rule_set', 'rule_84_106'], ['ref_category', 'comfort_cooling']]) {
      const r = await apiWrite(page, 'POST', `/api/v1/assets/${id}/attributes/${code}`, { value, effectiveFrom: yesterday, editKind: 'changed', reason: 'Nameplate read on site' }, opId());
      expect(r.status, `set ${code} (API set-up): ${JSON.stringify(r.body)}`).toBeLessThan(300);
    }
  }
  return id;
}

/** The asset status dialog (features/assets/dialogs.ts statusDialog, field ids dlg-<key>) set to Mothballed, with or without the evacuation confirmation. */
async function mothball(page: Page, id: string, confirm: boolean): Promise<void> {
  await page.goto(`/assets/${id}`);
  await main(page).getByRole('button', { name: 'Change status', exact: true }).click();
  const dlg = page.getByRole('dialog');
  await dlg.locator('#dlg-status').selectOption({ label: 'Mothballed' });
  const interval = dlg.locator('#dlg-mothballIntervalDays');
  if (!(await interval.inputValue())) await interval.fill('365');
  await dlg.locator('#dlg-reasonText').fill('Season closed; circuit evacuated');
  if (confirm) await dlg.getByLabel('Refrigerant evacuated to at least atmospheric pressure').check();
  await dlg.getByRole('button', { name: 'Change status', exact: true }).click();
}

// ================================================================================================ 1. chained happy path

test('Run 14 R3 chain: appliance (API) -> exceeding addition -> result panel -> clocks panel (due date, zone) -> mothball pauses @demo', async ({ page }) => {
  test.setTimeout(600_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const applianceId = await circuit(page, CIRCUIT, `AP3-${STAMP}`);

  // ---- REF-23: an exceeding leak-service addition (12 lb on 100 lb, first use) through the post form; the result panel shows the API truth ----
  await page.goto(`/refrigerant/post?appliance=${applianceId}`);
  const m = main(page);
  await expect(m.locator('#rp-app')).toHaveValue(applianceId);
  await m.locator('#rp-dir').selectOption({ label: 'Add' });
  await m.locator('#rp-reason').selectOption({ label: 'Leak service' });
  await m.locator('#rp-lb').fill('12');
  await m.locator('#rp-tsel').selectOption({ label: 'R-404A' });
  await m.getByRole('button', { name: 'Post the transaction' }).click();
  await expect(m.getByTestId('ref-post-result')).toBeVisible();
  const posted = await transactions(page, applianceId);
  expect(posted.length, 'one transaction on the circuit (API)').toBe(1);
  const calc = await apiJson<CalcRead>(page, 'GET', `/api/v1/refrigerant/transactions/${posted[0].id}/calculation`);
  expect(calc.status, 'the result read answers (derived states included, T2)').toBe(200);
  await net.check('/refrigerant/post');
  await page.goto(`/refrigerant/transactions/${posted[0].id}`);
  const result = m.getByTestId('ref-result-panel');
  await expect(result.getByTestId('ref-result-state')).toHaveText(R3_STATES[calc.body.state] ?? calc.body.state.replace(/_/g, ' '));
  if (calc.body.ratePercent) await expect(result.getByTestId('ref-result-rate')).toContainText(calc.body.ratePercent);
  if (calc.body.shadow) await expect(result.getByTestId('ref-result-shadow')).toContainText('Shadow result, not the record'); // the gray shadow section (REF-25)
  expect(await m.innerText()).not.toMatch(/\bviolation\b|\bcompliant\b|\bapproved\b/i);
  await net.check('/refrigerant/transactions/:id');

  // ---- REF-30 / REF-32: the clocks panel (linked from the result panel) lists what does not pause ----
  await result.getByRole('link', { name: 'Clocks', exact: true }).click();
  await expect(page).toHaveURL(new RegExp(`/refrigerant/appliances/${applianceId}/clocks$`));
  await expect(m.getByTestId('ref-clocks-not-paused')).toContainText(/leak inspection schedule.*not paused/i);
  await net.check('/refrigerant/appliances/:id/clocks');
  const clock = calc.body.state === 'exceeds' ? await waitClock(page, applianceId, 'running') : undefined;

  // ---- REF-34: mothball with the evacuation confirmation through the status dialog (the status changes with or without a clock) ----
  await mothball(page, applianceId, true);
  await expect(page.getByRole('dialog')).toBeHidden();
  const detail = (await apiJson<AssetDetail>(page, 'GET', `/api/v1/assets/${applianceId}`)).body;
  expect(detail.status, 'the appliance is mothballed (API)').toBe('mothballed');
  await net.check('/assets/:id (mothball)');

  // ---- the clock half: due date in the site zone, then paused ----
  test.skip(calc.body.state !== 'exceeds', `the stack's calculation says ${calc.body.state} (${calc.body.stateReason ?? ''}); the clock half needs an approved method and set`);
  // QA H17 (Run 14 R4, disclosed edit): from R4 the posting creates the exceedance record and starts the repair clock inline (RR11, H3, H4),
  // so the clock half no longer depends on an E2E test locator and is asserted, never skipped
  expect(clock, 'the ref84.repair clock runs on the R4 exceedance record of this posting (H4)').toBeTruthy();
  await page.goto(`/refrigerant/appliances/${applianceId}/clocks`);
  const row = () => m.getByTestId('ref-clocks').getByRole('row').filter({ hasText: 'ref84.repair' }).first();
  await expect(row()).toContainText(`${clock!.dueLocalDate} (${clock!.siteTzId})`);
  // F1936: a Worker cycle runs every organization's jobs in turn, so on a database many specs have filled it can exceed 60 s: wait 3 min
  const paused = await waitClock(page, applianceId, 'paused', 180_000);
  expect(paused, 'the repair clock pauses within a Worker cycle (API)').toBeTruthy();
  await page.reload();
  await expect(row()).toContainText('Paused');
  await net.check('/refrigerant/appliances/:id/clocks (paused)');
  await narrate(page, 'Refrigerant step 3, the clock and the mothball', `${CIRCUIT} took 12 lb (exceeds); the repair clock is due ${clock!.dueLocalDate} in ${clock!.siteTzId}; mothballing with the evacuation confirmation paused it and the panel says the leak inspection schedule is not paused.`);
});

// ================================================================================================ 2. negative: the confirmation is required

test('Run 14 R3 negative: mothball without the evacuation confirmation is refused and the status is unchanged', async ({ page, browser }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  await ensureRefrigerantSite(page, browser, stamp); // QA H8: self-sufficient API set-up (the desktop project runs before the chains)
  // self-isolating: a circuit of its own (the desktop project may run before the chain)
  const id = await circuit(page, `${CIRCUIT} neg`, `AP3N-${STAMP}`, false);
  const before = (await apiJson<AssetDetail>(page, 'GET', `/api/v1/assets/${id}`)).body;
  await mothball(page, id, false);
  await expect(page.getByRole('dialog').locator('#dlg-confirm_0-e')).toContainText('Confirm: Refrigerant evacuated to at least atmospheric pressure');
  const after = (await apiJson<AssetDetail>(page, 'GET', `/api/v1/assets/${id}`)).body;
  expect(after.status, 'nothing changed (out-of-band API read)').toBe(before.status);
});
