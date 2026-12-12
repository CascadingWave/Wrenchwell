import { Page, expect as baseExpect, test } from '@playwright/test';
import { signIn } from './support';
import { apiJson } from './support-r2a';
import { firstSite } from './support-r2b';
import { ADMIN, apiWrite, main, opId, watch } from './support-run5a';
import { narrate } from './support-demo';
import { ensureRefrigerantSite } from './support-run14';

// Run 14 R1 E2E and runtime validation (QA H5; written red first, selectors matched to the built markup of features/assets/asset-add.ts and
// picker.ts, features/refrigerant/*.ts, features/config/pack-adopt.ts and safety/pack-notice.ts). Pack C HVAC and refrigerant foundations:
// REF-01 (switch-on with the notice), REF-04 (two circuits under one equipment asset through Add asset), REF-03 and REF-05 (a protected value
// through the appliance page, the advisory), REF-09 (an addition of 12 lb 8 oz), REF-10 (a minimal appliance created inline from the post
// form, the incomplete chip), REF-03-AC4 (void a provisional clock when one is listed) and REF-02 (adopt newer content when one is loaded).
// Live stack (production build on the static server, /api proxied), seeded organization acme, the shipped hvac_refrigerant pack (content
// 1.0.0, unverified). Set-up through the product API (the equipment asset), never SQL. Everything the journey is about is driven through the UI
// and asserted on screen from the API truth. Short expect timeouts so a wrong selector fails fast.
//   1. chained happy path (the RV watch-run, @demo);
//   2. negative: an addition of 0.5 oz is refused on the form ("more than four decimal places") and nothing is persisted (out-of-band API read).

const expect = baseExpect.configure({ timeout: 10_000 });

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const STAMP = stamp.toUpperCase();
const PACK = 'hvac_refrigerant';
const EQUIPMENT = `RTU-${STAMP}`;
const CIRCUIT_A = `RTU-${STAMP} circuit A`;
const CIRCUIT_B = `RTU-${STAMP} circuit B`;
const INLINE = `WC-${STAMP} circuit 1`;
const items = <T>(b: unknown): T[] => (Array.isArray(b) ? (b as T[]) : ((b as { items?: T[] })?.items ?? []));

type Lookups = { classes: { id: string; label: string; active: boolean }[]; locations: { id: string; path: string; siteId: string; open: boolean }[] };
type ApplianceRow = { id: string; tag: string; name: string; needsCompletion: boolean; missing: string[]; fullCharge: { state: string; value: string | null } };
type TxRow = { id: string; applianceId: string; quantityPounds?: string | number; refrigerantType: string };

const appliances = async (page: Page, query = '') => items<ApplianceRow>((await apiJson(page, 'GET', `/api/v1/refrigerant/appliances${query}`)).body);
const transactions = async (page: Page, appliance: string) =>
  items<TxRow>((await apiJson(page, 'GET', `/api/v1/refrigerant/transactions?applianceId=${appliance}`)).body);
/** Site-local date (America/Chicago, the seeded site zone) of the clock now. */
const siteToday = () => new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Chicago', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());
const packCard = (page: Page) => main(page).locator(`section[data-pack="${PACK}"]`);

/** An equipment asset (ordinary class, open location of the site) through the product API; its id and the location. */
async function equipment(page: Page, siteId: string): Promise<{ id: string; location: { id: string; path: string } }> {
  const lookups = (await apiJson<Lookups>(page, 'GET', '/api/v1/assets/lookups')).body;
  const cls = lookups.classes.find((c) => c.active && !/refrigerant|vehicle/i.test(c.label)) ?? lookups.classes[0];
  const loc = lookups.locations.find((l) => l.siteId === siteId && l.open) ?? lookups.locations[0];
  const made = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/assets', {
    id: null, name: EQUIPMENT, classId: cls.id, locationId: loc.id, parentAssetId: null, tag: EQUIPMENT, description: null, manufacturer: null, model: null, serialNumber: null,
    criticalityLevelId: null, safetyCritical: false, installDate: null, purchaseDate: null, purchaseCost: null, replacementValue: null, supplierName: null, catchAll: false,
    quickCreate: false, acknowledgedWarnings: ['similar_name', 'duplicate_serial', 'naming_convention', 'parent_other_location'], clientTime: null, deviceId: null,
  }, opId());
  expect(made.status, 'the equipment asset is created (API set-up)').toBeLessThan(300);
  return { id: made.body.id, location: loc };
}

/** Add asset with the appliance class, the location and the parent equipment picked through the asset picker (native selects, ap = picker). */
async function addCircuit(page: Page, name: string, classLabel: string, locationPath: string): Promise<string> {
  await page.goto('/assets/new');
  await expect(page.getByRole('heading', { name: 'Add asset', level: 1 })).toBeVisible();
  const m = main(page);
  await m.getByLabel(/^Name/).fill(name);
  await m.getByLabel(/^Class/).selectOption({ label: classLabel });
  await m.getByLabel(/^Location/).selectOption({ label: locationPath });
  await m.getByLabel(/^Tag/).fill(`AP-${STAMP}-${name.slice(-1)}`); // the asset form requires a tag
  await m.locator('#ap-q').fill(EQUIPMENT);
  await m.locator('#ap-q').press('Enter');
  const option = m.locator('#ap option', { hasText: EQUIPMENT }).first();
  await expect(option).toBeAttached();
  await m.locator('#ap').selectOption((await option.getAttribute('value'))!);
  await m.getByRole('button', { name: 'Save asset' }).click();
  const ack = m.getByLabel(/^Acknowledge warning/);
  if (await ack.first().isVisible().catch(() => false)) {
    for (const box of await ack.all()) await box.check();
    await m.getByRole('button', { name: 'Save asset' }).click();
  }
  await expect(page).toHaveURL(/\/assets\/[0-9a-f-]{36}$/, { timeout: 15_000 });
  return page.url().split('/').pop()!;
}

/** The words of the result strip (refrigerant-calc.ts with refR2.calc of core/strings/refrigerant.ts) for a calculation read, or "not calculated yet". */
const CALC_STATES: Record<string, string> = { exceeds: 'Above the leak-rate limit', does_not_exceed: 'At or below the leak-rate limit', unknown: 'Unknown', needs_review: 'Needs review', not_required: 'Not required', recorded: 'Recorded' };
const CALC_REASONS: Record<string, string> = {
  computed: 'calculated', full_charge_missing: 'no full charge on that date', full_charge_not_positive: 'the full charge is not above zero', rule_set_missing: 'rule set not chosen',
  category_missing: 'category not set', limit_not_loaded: 'the limit is not loaded', exempt_reason: 'the reason code needs no rate', voided_by_reversal: 'reversed',
  before_effective_date: 'before the first-use date', rule_set_none: 'rule set none', method_not_chosen: 'method not chosen for this site',
  parameters_not_approved: 'parameters not approved', actor_not_permitted: 'the person may not run calculations',
};
function stripText(c: { state?: string; stateReason?: string } | null): string {
  if (!c?.state) return 'not calculated yet';
  const words = CALC_STATES[c.state] ?? c.state.replace(/_/g, ' ');
  const reason = c.stateReason ? CALC_REASONS[c.stateReason] ?? c.stateReason.replace(/_/g, ' ') : '';
  return reason ? `${words} (${reason})` : words;
}

/** The post form (features/refrigerant/post-transaction.ts): direction, pounds and ounces, refrigerant type (native selects). */
async function fillPost(page: Page, pounds: string, ounces: string): Promise<void> {
  const m = main(page);
  await m.locator('#rp-dir').selectOption({ label: 'Add' });
  // Run 14 R2 (disclosed): an addition now needs a reason code; leak service needs no reason text
  await m.locator('#rp-reason').selectOption({ label: 'Leak service' });
  if (pounds) await m.locator('#rp-lb').fill(pounds);
  if (ounces) await m.locator('#rp-oz').fill(ounces);
  await m.locator('#rp-tsel').selectOption({ label: 'R-404A' });
}

// ================================================================================================ 1. chained happy path

test('Run 14 R1 chain: refrigerant switch-on with the notice -> two circuits -> charge and advisory -> 12 lb 8 oz addition -> inline appliance -> provisional void -> adopt @demo', async ({ page }) => {
  test.setTimeout(600_000);
  page.setDefaultTimeout(15_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const site = await firstSite(page);

  // ---- REF-01: switch-on at the site with the applicability notice read and confirmed ----
  await page.goto('/admin/packs');
  const card = packCard(page);
  await expect(card, 'the hvac_refrigerant pack is loaded (Wrenchwell.Tools load-packs)').toBeVisible();
  const row = card.locator('tbody tr').filter({ hasText: site.name });
  const setOn = row.getByRole('button', { name: 'Set site override on' });
  if (await setOn.count()) {
    net.allow('POST', /\/api\/v1\/packs\/[^/]+\/switch$/, [422]); // notice_confirmation_required: the dialog is shown, then resent
    await setOn.click();
    const reasonDlg = page.getByRole('dialog');
    await reasonDlg.getByLabel(/^Reason for change/).fill(`E2E Run 14 R1 refrigerant at ${site.name} ${stamp}`);
    await reasonDlg.getByRole('button', { name: 'Set site override on' }).click();
    // QA H8 (Run 14 R2, disclosed): the file now carries two notices (refrigerant_applicability and refrigerant_disposition_notice); each one not
    // yet confirmed by the organization is shown in turn and confirmed; an organization that confirmed them earlier is switched on at once
    const noticeDlg = page.getByRole('dialog').filter({ hasText: 'Confirm the applicability notice of' });
    for (let i = 0; i < 3; i++) {
      await expect(noticeDlg.or(row.getByText('Active', { exact: true })).first()).toBeVisible();
      if (!(await noticeDlg.isVisible())) break;
      await expect(noticeDlg).toContainText('Counsel to confirm');
      const first = (await noticeDlg.getByRole('listitem').first().innerText()).trim();
      await noticeDlg.getByRole('button', { name: 'I have read the notice' }).click();
      await expect(noticeDlg.getByRole('listitem').filter({ hasText: first })).toHaveCount(0); // the next notice (same title) or no dialog
    }
    await expect(row).toContainText('Active');
  }
  await expect(card.getByTestId('pack-unverified')).toHaveText('Unverified');
  await net.check('/admin/packs (refrigerant switch-on)');

  // the notice route: statements, the "This switch turns on" list, the sections not read; no claim word (a notice may name what applies)
  await page.goto('/refrigerant/notice');
  await expect(main(page).getByTestId('content-unverified')).toHaveText('Unverified');
  const turnsOn = main(page).getByText('This switch turns on');
  await expect(turnsOn.or(main(page).getByText('Choose one site in the site switcher')).first()).toBeVisible();
  if (await turnsOn.isVisible()) await expect(main(page).getByText('Sections not read')).toBeVisible();
  else console.log('notice: no single site is chosen in the switcher; the notice groups are proven by RefrigerantR1Ref01Tests');
  expect(await main(page).innerText()).not.toMatch(/\bcompliant\b|\bcertified\b|\bapproved by\b/i);
  await net.check('/refrigerant/notice');

  // ---- REF-04: two circuits under one equipment asset, created through Add asset ----
  const eq = await equipment(page, site.id);
  const lookups = (await apiJson<Lookups>(page, 'GET', '/api/v1/assets/lookups')).body;
  const applianceClass = lookups.classes.find((c) => c.active && /refrigerant/i.test(c.label));
  expect(applianceClass, 'the refrigerant appliance class is provisioned at switch-on').toBeTruthy();
  const aId = await addCircuit(page, CIRCUIT_A, applianceClass!.label, eq.location.path);
  const bId = await addCircuit(page, CIRCUIT_B, applianceClass!.label, eq.location.path);
  const list = await appliances(page);
  expect(list.find((x) => x.id === aId) && list.find((x) => x.id === bId), 'both circuits are refrigerant appliances (API)').toBeTruthy();
  await net.check('/assets/new (two circuits)');
  await page.goto('/refrigerant/appliances');
  const aRow = main(page).getByTestId('ref-appliances').locator('tr', { hasText: CIRCUIT_A });
  await expect(aRow).toContainText('unknown'); // the blank charge reads "unknown", never 0
  await net.check('/refrigerant/appliances');

  // ---- REF-05 / REF-03: a protected value on circuit A through the appliance page dialog (reason required); the advisory ----
  await page.goto(`/refrigerant/appliances/${aId}`);
  await main(page).locator('tr[data-attribute="ref_full_charge"]').getByRole('button').click();
  const dlg = page.locator('form[data-ww-form="ref-attr"]');
  await expect(dlg).toBeVisible();
  await dlg.locator('#ra-v').fill('20');
  await dlg.locator('#ra-f').fill(siteToday());
  await dlg.locator('#ra-r').fill('Nameplate read on site');
  await dlg.getByRole('button', { name: 'Save the value' }).click();
  await expect(dlg).toBeHidden();
  const summary = (await apiJson<{ values: Record<string, { state: string; value: string | null }> }>(page, 'GET', `/api/v1/refrigerant/appliances/${aId}/summary`)).body;
  expect(summary.values['ref_full_charge']?.state, 'the full charge is set (API)').toBe('set');
  await expect(main(page).locator('tr[data-attribute="ref_full_charge"]')).toContainText(String(summary.values['ref_full_charge'].value));
  const advisory = (await apiJson<{ text: string }>(page, 'GET', `/api/v1/refrigerant/appliances/${aId}/advisory`)).body;
  await expect(main(page).getByTestId('ref-advisory')).toContainText(advisory.text);
  expect(await main(page).getByTestId('ref-advisory').innerText()).not.toMatch(/\bapplies\b/i);
  await net.check('/refrigerant/appliances/:id');

  // ---- REF-09: an addition of 12 lb 8 oz through the post form; the exact result is shown ----
  await page.goto(`/refrigerant/post?appliance=${aId}`);
  await expect(main(page).locator('#rp-app')).toHaveValue(aId);
  await fillPost(page, '12', '8');
  await expect(main(page).getByTestId('ref-quantity')).toHaveText('12 lb 8 oz = 12.5 lb');
  await main(page).getByRole('button', { name: 'Post the transaction' }).click();
  const result = main(page).getByTestId('ref-post-result');
  await expect(result).toBeVisible();
  const posted = await transactions(page, aId);
  expect(posted.length, 'one transaction on circuit A (API)').toBe(1);
  // QA H8 (Run 14 R3, disclosed): an addition with no run now answers a derived state (H13 DerivedCalculation); the strip (refrigerant-calc.ts,
  // refR2.calc strings) shows its words, asserted against the API truth of GET /refrigerant/transactions/{id}/calculation
  const derived = await apiJson<{ state?: string; stateReason?: string }>(page, 'GET', `/api/v1/refrigerant/transactions/${posted[0].id}/calculation`);
  await expect(result.getByTestId('ref-calculation')).toContainText(stripText(derived.status === 200 ? derived.body : null));
  expect(Number(posted[0].quantityPounds)).toBe(12.5);
  await net.check('/refrigerant/post');

  // ---- REF-10: a minimal appliance created inline from the post form; the incomplete chip on the list ----
  await page.goto('/refrigerant/post');
  await main(page).getByLabel('New appliance').check();
  await main(page).locator('#rp-nn').fill(INLINE);
  await main(page).locator('#rp-loc').selectOption({ label: eq.location.path });
  await fillPost(page, '4', '8');
  await main(page).getByRole('button', { name: 'Post the transaction' }).click();
  await expect(main(page).getByTestId('ref-post-result')).toContainText('The new appliance was created and is listed as incomplete.');
  await expect(main(page).getByTestId('ref-post-warnings')).toContainText('The full charge on the service date is unknown');
  const inline = (await appliances(page, '?incomplete=true')).find((x) => x.name === INLINE);
  expect(inline?.needsCompletion, 'the inline appliance needs completion (API)').toBe(true);
  await page.goto('/refrigerant/appliances');
  await expect(main(page).locator(`tr[data-appliance="${inline!.tag}"]`)).toContainText('Incomplete');
  await net.check('/refrigerant/post (inline)');

  // ---- REF-03-AC4: void a provisional clock from the daily list (no production caller in R1: skipped with a note when none is open) ----
  await page.goto('/refrigerant/provisional');
  await expect(page.getByRole('heading', { name: 'Provisional clocks', level: 1 })).toBeVisible();
  const open = items<{ clockId: string }>((await apiJson(page, 'GET', '/api/v1/refrigerant/provisional-clocks')).body);
  if (open.length > 0) {
    await main(page).locator(`tr[data-clock="${open[0].clockId}"]`).getByRole('button', { name: /^Decide clock started/ }).click();
    const d = page.getByRole('dialog');
    await d.getByLabel('Void the clock').check();
    await d.getByLabel(/^Reason/).fill('Counsel says rule set none');
    await d.getByRole('button', { name: 'Record the decision' }).click();
    await expect(d).toBeHidden();
    const after = items<{ clockId: string }>((await apiJson(page, 'GET', '/api/v1/refrigerant/provisional-clocks')).body);
    expect(after.find((c) => c.clockId === open[0].clockId), 'the voided clock leaves the list (API)').toBeUndefined();
  } else {
    console.log('provisional: no open provisional clock on this stack (no production caller in R1); the void is proven by RefrigerantR1ProvisionalPortTests');
  }
  await net.check('/refrigerant/provisional');

  // ---- REF-02: adopt newer content when a newer version is loaded (else noted and cancelled) ----
  await page.goto('/admin/packs');
  await packCard(page).locator(`button[data-adopt="${PACK}"]`).click();
  const adopt = page.getByRole('dialog');
  await expect(adopt).toBeVisible();
  if (await adopt.getByText('No newer content version is installed for this pack.').isVisible().catch(() => false)) {
    console.log('adopt: only one hvac_refrigerant content version is loaded on this stack; adopt is proven by RefrigerantR1Ref02Tests');
    await adopt.getByRole('button', { name: 'Cancel' }).click();
  } else {
    await adopt.locator('#pa-v').selectOption({ index: 1 });
    await adopt.getByLabel('One site').check();
    await adopt.locator('#pa-site').selectOption({ label: site.name });
    await adopt.getByRole('button', { name: 'Preview the change' }).click();
    await expect(adopt.getByTestId('adopt-from-to')).toBeVisible();
    for (const box of await adopt.getByTestId('adopt-notices').getByRole('checkbox').all()) await box.check();
    await adopt.locator('#pa-r').fill(`E2E adopt ${stamp}`);
    await adopt.getByRole('button', { name: 'Adopt this content' }).click();
  }
  await expect(adopt).toBeHidden();
  await net.check('/admin/packs (adopt)');
  await narrate(page, 'Refrigerant step 1, the appliance record', `Refrigerant was switched on at ${site.name} with its notice confirmed. ${EQUIPMENT} has two circuits; circuit A has a full charge, an advisory that says "likely", never "applies", and one addition of 12 lb 8 oz. ${INLINE} was created from the post form and is flagged incomplete.`);
});

// ================================================================================================ 2. negative: the post form refuses an inexact quantity

test('Run 14 R1 negative: 0.5 oz is refused on the post form and nothing is stored', async ({ page, browser }) => {
  page.setDefaultTimeout(15_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  await ensureRefrigerantSite(page, browser, stamp); // QA H8: self-sufficient API set-up (the desktop project runs before the chains)
  // runs in its own project (it may run before the chain): any appliance of the pack serves; one is set up through the API when none exists
  let a: { id: string } | undefined = (await appliances(page))[0];
  if (!a) {
    const site = await firstSite(page);
    const lookups = (await apiJson<Lookups>(page, 'GET', '/api/v1/assets/lookups')).body;
    const cls = lookups.classes.find((c) => c.active && /refrigerant/i.test(c.label));
    test.skip(!cls, 'the refrigerant pack is not on at the site yet (the chained spec switches it on)');
    const loc = lookups.locations.find((l) => l.siteId === site.id && l.open)!;
    const made = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/assets', {
      id: null, name: `Negative ${STAMP} circuit`, classId: cls!.id, locationId: loc.id, parentAssetId: null, tag: `NEG-${STAMP}`, quickCreate: true,
      acknowledgedWarnings: ['similar_name', 'duplicate_serial', 'naming_convention', 'parent_other_location'],
    }, opId());
    expect(made.status, 'a minimal appliance (API set-up)').toBeLessThan(300);
    a = { id: made.body.id };
  }
  const before = (await transactions(page, a!.id)).length;
  await page.goto(`/refrigerant/post?appliance=${a!.id}`);
  await expect(main(page).locator('#rp-app')).toHaveValue(a!.id);
  await fillPost(page, '', '0.5');
  await expect(main(page).getByTestId('ref-quantity')).toContainText('more than four decimal places');
  await main(page).getByRole('button', { name: 'Post the transaction' }).click();
  await expect(main(page).getByTestId('ref-post-result')).toHaveCount(0);
  await expect(main(page).getByTestId('ref-quantity')).toContainText('more than four decimal places');
  expect((await transactions(page, a!.id)).length, 'nothing persisted (out-of-band API read)').toBe(before);
});
