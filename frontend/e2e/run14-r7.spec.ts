import { Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { apiJson } from './support-r2a';
import { firstSite } from './support-r2b';
import { ADMIN, apiWrite, main, opId, watch } from './support-run5a';
import { narrate } from './support-demo';
import { ensureRefrigerantSite } from './support-run14';

// Run 14 R7 E2E and runtime validation (QA H30, written red first BEFORE the R7 screens exist). Pack C refrigerant round R7: REF-71 (quick add
// from a phone browser, the result words after save), REF-67 (the report shows its formula and rules, no rank column), REF-68 (the data-quality
// list names the missing full charge with an owner and a link). Live stack, seeded organization acme, the shipped hvac_refrigerant pack on at
// North Plant (ensureRefrigerantSite). Routes used exist in app.routes.ts / refrigerant.routes.ts / reports.routes.ts: /refrigerant/add/:code
// (R7, net-new), /reports/compliance/:code (existing), /refrigerant/appliances/:id (existing). Response fields read are the C# contracts:
// PostedRefrigerantTransaction {transaction, calculation {state, ratePercent}} and ReportRunResult {columns[{key}], rows}. Selector contract
// (QA seams, the Developer builds to these or QA fixes them against the markup at Gate 4): quick add as in quick-add-r7.spec.ts (qa-appliance,
// #qa-cyl, #qa-lb, #qa-oz, qa-reason buttons, "Save", qa-result with a "formula" link, qa-error for refused input); the report page shows a
// data-testid="report-formula" panel ("Formula and rules") above the table.
//   1. chained happy path (@demo, phone viewport for quick add): API set-up (an appliance with a 120 lb full charge and one without) -> quick add
//      18 lb 0 oz by the QR route (the screen word equals the stored calculation state, API truth) -> the transaction is stored once (API) ->
//      ref_appliance_rates shows its formula and no rank column -> ref_data_quality lists missing_full_charge for the second appliance.
//   2. negative (desktop): 16 ounces is refused in words and nothing is stored (out-of-band API read).

test.describe.configure({ mode: 'serial' });
test.use({ actionTimeout: 15_000 });

const stamp = Date.now().toString(36);
const STAMP = stamp.toUpperCase();
const items = <T>(b: unknown): T[] => (Array.isArray(b) ? (b as T[]) : ((b as { items?: T[] })?.items ?? []));
const PHONE = { width: 390, height: 844 };

type Lookups = { classes: { id: string; label: string; active: boolean }[]; locations: { id: string; siteId: string; open: boolean }[] };

/** A refrigerant appliance under fresh equipment (API set-up); full charge when given, rule set 84.106, comfort cooling from yesterday. Its id and tag. */
async function circuit(page: Page, tag: string, charge: string | null): Promise<{ id: string; tag: string }> {
  const site = await firstSite(page);
  const lookups = (await apiJson<Lookups>(page, 'GET', '/api/v1/assets/lookups')).body;
  const cls = lookups.classes.find((c) => c.active && !/refrigerant|vehicle|leak detection|ald/i.test(c.label)) ?? lookups.classes[0];
  const appClass = lookups.classes.find((c) => /refrigerant appliance|refrigerant/i.test(c.label) && !/leak detection|ald/i.test(c.label));
  expect(appClass, 'the refrigerant appliance class is provisioned').toBeTruthy();
  const loc = lookups.locations.find((l) => l.siteId === site.id && l.open) ?? lookups.locations[0];
  const base = { id: null, description: null, manufacturer: null, model: null, serialNumber: null, criticalityLevelId: null, safetyCritical: false, installDate: null, purchaseDate: null,
    purchaseCost: null, replacementValue: null, supplierName: null, catchAll: false, acknowledgedWarnings: ['similar_name', 'duplicate_serial', 'naming_convention', 'parent_other_location'],
    clientTime: null, deviceId: null };
  const eq = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/assets', { ...base, name: `${tag} equipment`, classId: cls.id, locationId: loc.id, tag: `${tag}-EQ`, parentAssetId: null, quickCreate: false }, opId());
  const made = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/assets', { ...base, name: `${tag} circuit`, classId: appClass!.id, locationId: loc.id, tag, parentAssetId: eq.body.id, quickCreate: true }, opId());
  expect(made.status, `the circuit (API set-up): ${JSON.stringify(made.body)}`).toBeLessThan(300);
  const yesterday = new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Chicago' }).format(new Date(Date.now() - 86_400_000));
  // Developer (R7 close, E2E finding): the circuit carries its refrigerant type (quick add posts the appliance's type; without it the post is 422 refrigerantType)
  const attrs: [string, string][] = [['ref_refrigerant_type', 'R-410A'], ['ref_rule_set', 'rule_84_106'], ['ref_category', 'comfort_cooling']];
  if (charge) attrs.unshift(['ref_full_charge', charge]);
  for (const [code, value] of attrs) {
    const r = await apiWrite(page, 'POST', `/api/v1/assets/${made.body.id}/attributes/${code}`, { value, effectiveFrom: yesterday, editKind: 'changed', reason: 'Nameplate read on site' }, opId());
    expect(r.status, `set ${code} (API set-up)`).toBeLessThan(300);
  }
  return { id: made.body.id, tag };
}

type Tx = { id: string; quantityPounds?: string | number };
const txs = async (page: Page, appliance: string) => items<Tx>((await apiJson(page, 'GET', `/api/v1/refrigerant/transactions?applianceId=${appliance}`)).body);

async function quickAdd(page: Page, tag: string, lb: string, oz: string): Promise<void> {
  await page.goto(`/refrigerant/add/${encodeURIComponent(tag)}`);
  const m = main(page);
  await expect(m.getByTestId('qa-appliance')).toContainText(`${tag} circuit`);
  await m.locator('#qa-cyl').selectOption({ label: 'No cylinder' });
  if (await m.locator('#qa-nocyl-reason').isVisible()) await m.locator('#qa-nocyl-reason').fill('Topped up from the service van bottle');
  await m.locator('#qa-lb').fill(lb);
  await m.locator('#qa-oz').fill(oz);
  await m.getByTestId('qa-reason').filter({ hasText: 'Leak service' }).click();
  await m.getByRole('button', { name: 'Save', exact: true }).click();
}

// ================================================================================================ 1. chained happy path

test('Run 14 R7 chain: quick add on a phone -> result words from the stored calculation -> report formula -> data-quality item @demo', async ({ page, browser }) => {
  test.setTimeout(600_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  await ensureRefrigerantSite(page, browser, stamp);
  const rtu4 = await circuit(page, `QA7-${STAMP}`, '120');
  const rtu7 = await circuit(page, `QA7U-${STAMP}`, null);

  // ---- REF-71: quick add in a phone-sized browser by the QR route; the word on screen is the stored calculation state ----
  const ctx = await browser.newContext({ viewport: PHONE, storageState: await page.context().storageState() });
  const phone = await ctx.newPage();
  try {
    const net = watch(phone);
    await quickAdd(phone, rtu4.tag, '18', '0');
    const result = main(phone).getByTestId('qa-result');
    await expect(result).toBeVisible();
    const stored = await txs(page, rtu4.id);
    expect(stored.length, 'one transaction stored (API)').toBe(1);
    const calc = (await apiJson<{ state?: string }>(page, 'GET', `/api/v1/refrigerant/transactions/${stored[0].id}/calculation`)).body;
    const word = { exceeds: 'exceeds', does_not_exceed: 'does not exceed', unknown: 'unknown' }[calc.state ?? ''] ?? calc.state ?? '';
    expect(word, 'the stored calculation has a state').not.toBe('');
    await expect(result).toContainText(word);
    await expect(result).not.toContainText(/compliant|certified/i);
    await expect(result.getByRole('link', { name: /formula/i })).toBeVisible();
    await net.check('/refrigerant/add/:code (quick add)');
  } finally {
    await ctx.close();
  }

  // ---- REF-67: the appliance rates report shows its formula and rules and no rank column; the row of the appliance is on screen ----
  const net = watch(page);
  await page.goto('/reports/compliance/ref_appliance_rates');
  const m = main(page);
  await expect(m.getByTestId('report-formula')).toContainText(/Formula/);
  const run = (await apiJson<{ columns?: { key: string; label: string }[]; rows?: unknown[] }>(page, 'GET', `/api/v1/reports/compliance/ref_appliance_rates?siteId=${(await firstSite(page)).id}`)).body;
  expect((run.columns ?? []).some((c) => /rank|score/i.test(c.key)), 'no rank or score column (API)').toBe(false);
  await expect(m.getByRole('table')).toContainText(`${rtu4.tag} circuit`);
  await expect(m.getByRole('columnheader', { name: /rank|score/i })).toHaveCount(0);

  // ---- REF-68: the data-quality list names the missing full charge of the second appliance with an owner and a link ----
  await page.goto('/reports/compliance/ref_data_quality');
  const row = m.getByRole('row').filter({ hasText: `${rtu7.tag} circuit` }).filter({ hasText: /missing full charge|missing_full_charge/i });
  await expect(row).toHaveCount(1);
  await expect(row.getByRole('link')).toHaveAttribute('href', new RegExp(rtu7.id));
  await net.check('/reports/compliance (formula, data quality)');
  await narrate(page, 'Refrigerant step 7, quick add and the reports', `QA7-${STAMP}: 18 lb added from a phone browser with the stored result word on screen; the rates report shows its formula with no ranking; the data-quality list names the missing full charge of QA7U-${STAMP}.`);
});

// ================================================================================================ 2. negative: ounces out of range

test('Run 14 R7 negative: 16 ounces is refused in words and nothing is stored', async ({ page, browser }) => {
  test.setTimeout(300_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  await ensureRefrigerantSite(page, browser, stamp);
  const a = await circuit(page, `QA7N-${STAMP}`, '120');
  await quickAdd(page, a.tag, '1', '16');
  await expect(main(page).getByTestId('qa-error')).toContainText(/ounces/i);
  expect((await txs(page, a.id)).length, 'nothing stored (out-of-band API read)').toBe(0);
});
