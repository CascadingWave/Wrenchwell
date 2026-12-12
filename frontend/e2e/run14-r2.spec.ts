import { Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { apiJson } from './support-r2a';
import { firstSite } from './support-r2b';
import { ADMIN, apiWrite, asPerson, main, opId, secondAdmin, watch } from './support-run5a';
import { narrate } from './support-demo';
import { ensureRefrigerantSite } from './support-run14';

// Run 14 R2 E2E and runtime validation (QA H8; selectors confirmed against the R2 markup: post-transaction.ts, refrigerant-calc.ts,
// transaction-detail.ts, appliance-detail.ts). Pack C refrigerant round R2: REF-12 (an addition coded "New installation" with its reason
// text), REF-18 to REF-21 (the calculation result strip after save, checked against GET /refrigerant/transactions/{id}/calculation), the
// transaction detail with its calculation read, and REF-14 (reverse with a reason: the reversal row and the struck original). Live stack,
// seeded organization acme, the shipped hvac_refrigerant pack on at North Plant (run14-r1 switches it on: run it first). People: Avery Admin
// (set-up, the post) and a second Administrator invited for this run (approves the leak-rate method, REF-21 two people, and the materialized
// parameter set, RC15). Set-up through the product API with a signed-in session, never SQL: the equipment, the circuit and its protected
// values, the method and the parameter set. The post, the strip, the detail and the reversal are driven through the UI.
//   1. chained happy path (the RV watch-run, @demo);
//   2. negative: "After a retrofit" without its reason text is refused at the field and nothing is persisted (out-of-band API read).

test.describe.configure({ mode: 'serial' });
test.use({ actionTimeout: 15_000 });

const stamp = Date.now().toString(36);
const STAMP = stamp.toUpperCase();
const PACK = 'hvac_refrigerant';
const EQUIPMENT = `RTU-R2-${STAMP}`;
const CIRCUIT = `RTU-R2-${STAMP} circuit A`;
const METHOD_KEY = 'refrigerant.leak_rate_method';
const items = <T>(b: unknown): T[] => (Array.isArray(b) ? (b as T[]) : ((b as { items?: T[] })?.items ?? []));
const siteToday = () => new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Chicago', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());

type Lookups = { classes: { id: string; label: string; active: boolean }[]; locations: { id: string; path: string; siteId: string; open: boolean }[] };
type ApplianceRow = { id: string; name: string };
type TxRow = { id: string; applianceId: string; reasonCode?: string; reversesId?: string | null };
type CalcRead = { state: string; stateReason?: string; results?: Record<string, string> };
type SettingItem = { key: string; value: unknown };
type ParamSet = { id: string; code: string; status: string };

const appliances = async (page: Page) => items<ApplianceRow>((await apiJson(page, 'GET', '/api/v1/refrigerant/appliances')).body);
const transactions = async (page: Page, appliance: string) => items<TxRow>((await apiJson(page, 'GET', `/api/v1/refrigerant/transactions?applianceId=${appliance}`)).body);

/** The strip words of a calculation state (core/strings/refrigerant.ts refR2.calc.states). */
const STATE_TEXT: Record<string, string> = {
  exceeds: 'Above the leak-rate limit', does_not_exceed: 'At or below the leak-rate limit', unknown: 'Unknown', needs_review: 'Needs review', not_required: 'Not required',
};

async function asset(page: Page, body: Record<string, unknown>): Promise<string> {
  const made = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/assets', {
    id: null, parentAssetId: null, description: null, manufacturer: null, model: null, serialNumber: null, criticalityLevelId: null, safetyCritical: false, installDate: null,
    purchaseDate: null, purchaseCost: null, replacementValue: null, supplierName: null, catchAll: false, quickCreate: false,
    acknowledgedWarnings: ['similar_name', 'duplicate_serial', 'naming_convention', 'parent_other_location'], clientTime: null, deviceId: null, ...body,
  }, opId());
  expect(made.status, `asset ${String(body.name)} (API set-up): ${JSON.stringify(made.body)}`).toBeLessThan(300);
  return made.body.id;
}

// ================================================================================================ 1. chained happy path

test('Run 14 R2 chain: circuit and method (API, two people) -> post coded New installation -> result strip -> transaction detail -> reverse -> both rows @demo', async ({ page, browser }) => {
  test.setTimeout(600_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const site = await firstSite(page);
  const today = siteToday();

  // ---- set-up through the product API: equipment, the circuit and its protected values ----
  const lookups = (await apiJson<Lookups>(page, 'GET', '/api/v1/assets/lookups')).body;
  const cls = lookups.classes.find((c) => c.active && !/refrigerant|vehicle/i.test(c.label)) ?? lookups.classes[0];
  const appClass = lookups.classes.find((c) => /refrigerant/i.test(c.label));
  expect(appClass, `the refrigerant appliance class is provisioned by the switch-on (run14-r1 first); classes: ${lookups.classes.map((c) => `${c.label}${c.active ? '' : ' (inactive)'}`).join(', ')}`).toBeTruthy();
  const loc = lookups.locations.find((l) => l.siteId === site.id && l.open) ?? lookups.locations[0];
  const eq = await asset(page, { name: EQUIPMENT, classId: cls.id, locationId: loc.id, tag: EQUIPMENT });
  const ap = await asset(page, { name: CIRCUIT, classId: appClass!.id, locationId: loc.id, parentAssetId: eq, tag: `AP-${STAMP}`, quickCreate: true });
  for (const [code, value] of [['ref_full_charge', '100'], ['ref_rule_set', 'rule_84_106'], ['ref_category', 'comfort_cooling']]) {
    const r = await apiWrite(page, 'POST', `/api/v1/assets/${ap}/attributes/${code}`, { value, effectiveFrom: today, editKind: 'changed', reason: 'Nameplate read on site' }, opId());
    expect(r.status, `set ${code} (API set-up): ${JSON.stringify(r.body)}`).toBeLessThan(300);
  }

  // ---- set-up: the site method (Avery drafts, Ada approves) and the materialized parameter set (Ada approves) ----
  const ada = await secondAdmin(page, browser, stamp);
  const second = await asPerson(browser, ada);
  try {
    const list = await apiJson<{ items: SettingItem[] }>(page, 'GET', `/api/v1/refrigerant/settings?siteId=${site.id}`);
    expect(list.status, 'the refrigerant settings list').toBe(200);
    let method = String(items<SettingItem>(list.body).find((s) => s.key === METHOD_KEY)?.value ?? 'not_chosen');
    if (method !== 'annualizing' && method !== 'rolling_average') {
      const draft = await apiWrite<{ id: string }>(page, 'PUT', `/api/v1/refrigerant/settings/${METHOD_KEY}`, { siteId: site.id, value: 'annualizing', reason: `E2E Run 14 R2 method ${stamp}`, effectiveFrom: today }, opId());
      expect(draft.status, `draft the method (API set-up): ${JSON.stringify(draft.body)}`).toBeLessThan(300);
      const ok = await apiWrite(second.page, 'POST', `/api/v1/refrigerant/settings/${draft.body.id}/approve`, {}, opId());
      expect(ok.status, `the second administrator approves the method: ${JSON.stringify(ok.body)}`).toBeLessThan(300);
      method = 'annualizing';
    }
    const code = `refrigerant.84_106.comfort_cooling.${method === 'rolling_average' ? 'rolling' : 'annualizing'}`;
    const drafts = items<ParamSet>((await apiJson(page, 'GET', `/api/v1/calculations/parameter-sets?packCode=${PACK}&status=draft`)).body).filter((s) => s.code === code);
    for (const set of drafts) {
      const ok = await apiWrite(second.page, 'POST', `/api/v1/calculations/parameter-sets/${set.id}/approve`, {}, opId());
      expect(ok.status, `the second administrator approves ${code}: ${JSON.stringify(ok.body)}`).toBeLessThan(300);
    }
  } finally {
    await second.ctx.close();
  }

  // ---- REF-12 / REF-18: the post coded New installation with its text; the result strip shows what the calculation decided ----
  await page.goto(`/refrigerant/post?appliance=${ap}`);
  const m = main(page);
  await m.locator('#rp-dir').selectOption({ label: 'Add' });
  await m.locator('#rp-reason').selectOption({ label: 'New installation' });
  await m.locator('#rp-rtext').fill('Initial charge after install');
  await m.locator('#rp-lb').fill('6');
  await m.locator('#rp-tsel').selectOption({ label: 'R-404A' });
  await m.getByRole('button', { name: 'Post the transaction' }).click();
  const strip = m.getByTestId('ref-post-result');
  await expect(strip).toBeVisible();
  const posted = await transactions(page, ap);
  expect(posted.length, 'one transaction on the circuit (API)').toBe(1);
  const tx = posted[0];
  expect(tx.reasonCode, 'the requested reason code is stored (API)').toBe('new_installation');
  const calc = await apiJson<CalcRead>(page, 'GET', `/api/v1/refrigerant/transactions/${tx.id}/calculation`);
  expect(calc.status, 'a calculation is stored for the post (method and parameters approved)').toBe(200);
  const words = STATE_TEXT[calc.body.state] ?? calc.body.state;
  await expect(strip.getByTestId('ref-calculation')).toContainText(words);
  if (calc.body.results?.rate_percent) await expect(strip.getByTestId('ref-calculation')).toContainText(calc.body.results.rate_percent);
  else await expect(strip.getByTestId('ref-calculation')).not.toContainText(/\b0(\.00)? %/);
  expect(await m.innerText()).not.toMatch(/\bcompliant\b|\bcertified\b/i);
  await net.check('/refrigerant/post');

  // ---- transaction detail: the calculation read ----
  await strip.getByTestId('ref-calc-open').click();
  await expect(page).toHaveURL(new RegExp(`/refrigerant/transactions/${tx.id}$`));
  await expect(m.getByTestId('ref-tx-calculation')).toContainText(words);
  await net.check('/refrigerant/transactions/:id');

  // ---- REF-14: reverse with a reason; the reversal row and the struck original on the service log ----
  await m.getByRole('button', { name: 'Reverse', exact: true }).click();
  const dlg = page.getByRole('dialog');
  await dlg.locator('#rt-reason').fill('Entered on the wrong unit by mistake');
  await dlg.getByRole('button', { name: 'Record' }).click();
  await expect(m.getByText('The entry was reversed.').first()).toBeVisible();
  const after = await transactions(page, ap);
  expect(after.length, 'the original and its reversal row (API)').toBe(2);
  const reversal = after.find((t) => t.reversesId === tx.id);
  expect(reversal, 'the reversal names the original (API)').toBeTruthy();
  await net.check('/refrigerant/transactions/:id (reverse)');
  await page.goto(`/refrigerant/appliances/${ap}`);
  const log = m.getByTestId('ref-transactions');
  await expect(log.locator(`tr[data-tx="${tx.id}"]`)).toContainText('Reversed');
  await expect(log.locator(`tr[data-tx="${reversal!.id}"]`)).toContainText('Reversal');
  await net.check('/refrigerant/appliances/:id');
  await narrate(page, 'Refrigerant step 2, the reason code and the calculation', `${CIRCUIT} took 6 lb coded "New installation" with its reason; the result strip showed "${words}" from the stored calculation, and the reversal kept both rows on the log.`);
});

// ================================================================================================ 2. negative: an exempt reason needs its text

test('Run 14 R2 negative: After a retrofit without a reason text is refused at the field and nothing is stored', async ({ page, browser }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  await ensureRefrigerantSite(page, browser, stamp); // QA H8: self-sufficient API set-up (the desktop project runs before the chains)
  // runs in the desktop project, which may run before the chain: any appliance of the pack serves (the chain's circuit when it ran)
  const all = await appliances(page);
  let a: { id: string } | undefined = all.find((x) => x.name === CIRCUIT) ?? all[0];
  if (!a) {
    const site = await firstSite(page);
    const lookups = (await apiJson<Lookups>(page, 'GET', '/api/v1/assets/lookups')).body;
    const cls = lookups.classes.find((c) => /refrigerant/i.test(c.label))!;
    const loc = lookups.locations.find((l) => l.siteId === site.id && l.open) ?? lookups.locations[0];
    a = { id: await asset(page, { name: `${CIRCUIT} neg`, classId: cls.id, locationId: loc.id, tag: `AP2N-${STAMP}`, quickCreate: true }) };
  }
  const before = (await transactions(page, a!.id)).length;
  await page.goto(`/refrigerant/post?appliance=${a!.id}`);
  const m = main(page);
  await m.locator('#rp-dir').selectOption({ label: 'Add' });
  await m.locator('#rp-reason').selectOption({ label: 'After a retrofit' });
  await m.locator('#rp-lb').fill('2');
  await m.locator('#rp-tsel').selectOption({ label: 'R-404A' });
  await m.getByRole('button', { name: 'Post the transaction' }).click();
  await expect(m.locator('#rp-rtext-e')).toHaveText('Describe the reason in 3 to 500 characters.');
  await expect(m.getByTestId('ref-post-result')).toHaveCount(0);
  expect((await transactions(page, a!.id)).length, 'nothing persisted (out-of-band API read)').toBe(before);
});
