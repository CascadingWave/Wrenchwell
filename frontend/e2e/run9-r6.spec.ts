import { Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { apiJson } from './support-r2a';
import { ADMIN, apiWrite, main, rowWith, watch } from './support-run5a';
import { requireRun9Fixtures } from './support-run9';

// Run 9 round R6 (QA, red first: the screens do not exist yet; type-checked only until the live stack has them). Coupling, limit sets and the
// asset detail panels (PEN-41, PEN-42, PEN-44; D19, D27). Live stack, seeded organization acme, Avery Admin (Administrator: every assets and
// checklists verb). Environment assumptions (stated for the Developer; dev-only seeding, the R2 to R5 pattern):
// - the dev seed holds the asset "Press 4" (GET /api/v1/assets?search=Press%204 lists it, status in service, at the organization's first site);
// - the trailer partner is created through the product API in this spec (same class and location as Press 4; tag carries the run stamp);
// - the run-scoped dev database has no other coupling on Press 4 (each run ends its own coupling, so the asset ends as it started).
// Data set-up through the product API, never SQL; all data synthetic; names carry the run stamp (self-isolating).
//   1. chained happy path (the RV watch-run): a coupling Press 4 + trailer started today through the asset's Couplings card (Add coupling,
//      partner picked by tag) -> shown Open and stored (API); the timeline of Press 4 with "Show coupled history" renders; a limit set for
//      Press 4's class through the Limit sets page (Add limit set: key, 2.0 to 8.0, effective today) -> listed and stored (API), the change note
//      shown; the Valid-through card renders on Press 4 (no inputs); the coupling ended through its End action -> stored ended (API).
//   2. negative: a coupling whose start is tomorrow (site date) shows "The start date cannot be in the future." and stores nothing (API).
//   3. negative: a limit set with minimum 9 above maximum 2 shows the range message and stores nothing (API).
// Screen contract: the vitest specs couplings-validity-r9r6, limits-partchecks-r9r6 and timed-entries-r9r6 (forms coupling, coupling-end,
// limit-set; cards "Couplings", "Valid through").

test.describe.configure({ mode: 'serial' });

// Run 16 R3 (FX16-3): the dev-seed fixtures this file reads must exist (one precondition and message)
test.beforeAll(async ({ browser }) => { test.setTimeout(180_000); await requireRun9Fixtures(browser); });

const stamp = Date.now().toString(36);
const items = <T>(b: unknown): T[] => (Array.isArray(b) ? (b as T[]) : ((b as { items?: T[] })?.items ?? []));
const form = (page: Page, key: string) => page.locator(`form[data-ww-form="${key}"]`);
const card = (page: Page, heading: string) => main(page).locator('section, .ww-card').filter({ has: page.getByRole('heading', { name: heading, exact: true }) });

type Asset = { id: string; name: string; tag: string; classId: string; className: string; locationId: string };
type Coupling = { id: string; partnerAssetId: string; partnerTag: string; startedOn: string; endedOn: string | null };
type LimitSet = { id: string; limitKey: string; minValue: number | string | null; maxValue: number | string | null; retiredAt: string | null };

function localDay(days: number): string {
  const d = new Date(Date.now() + days * 86_400_000);
  return new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Chicago', year: 'numeric', month: '2-digit', day: '2-digit' }).format(d);
}

async function press4(page: Page): Promise<Asset> {
  const r = await apiJson<unknown>(page, 'GET', '/api/v1/assets?search=Press%204&page=1&pageSize=25');
  const a = items<{ id: string; name: string }>(r.body).find((x) => x.name === 'Press 4');
  expect(a, 'the dev-seeded asset Press 4').toBeTruthy();
  return (await apiJson<Asset>(page, 'GET', `/api/v1/assets/${a!.id}`)).body;
}

async function trailer(page: Page, p4: Asset): Promise<Asset> {
  const tag = `TR-${stamp}`.toUpperCase();
  const made = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/assets', {
    id: null, name: `Trailer ${stamp}`, classId: p4.classId, locationId: p4.locationId, parentAssetId: null, tag, description: null, manufacturer: null, model: null,
    serialNumber: null, criticalityLevelId: null, safetyCritical: false, installDate: null, purchaseDate: null, purchaseCost: null, replacementValue: null, supplierName: null,
    catchAll: false, quickCreate: false, acknowledgedWarnings: ['similar_name', 'duplicate_serial', 'naming_convention', 'parent_other_location'], clientTime: null, deviceId: null,
  });
  expect(made.status, JSON.stringify(made.body)).toBeLessThan(300);
  return (await apiJson<Asset>(page, 'GET', `/api/v1/assets/${made.body.id}`)).body;
}

const couplings = async (page: Page, asset: string) => items<Coupling>((await apiJson(page, 'GET', `/api/v1/assets/${asset}/couplings`)).body);
const limitSets = async (page: Page) => items<LimitSet>((await apiJson(page, 'GET', '/api/v1/checklists/limit-sets')).body);

test('Run 9 R6: Press 4 coupled to a trailer through the Couplings card, a class limit set added, the coupling ended @demo', async ({ page }) => {
  test.setTimeout(300_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const p4 = await press4(page);
  const tr = await trailer(page, p4);

  // ---- 1. a coupling through the Couplings card ----
  await page.goto(`/assets/${p4.id}`);
  await card(page, 'Couplings').getByRole('button', { name: 'Add coupling' }).click();
  const cf = form(page, 'coupling');
  await cf.getByLabel(/^Partner/).fill(tr.tag);
  await page.getByRole('option', { name: new RegExp(tr.tag) }).first().click();
  await cf.getByLabel(/^Started on/).fill(localDay(0));
  await cf.getByLabel(/^Note/).fill(`Press 4 with trailer ${stamp}`);
  await cf.getByRole('button', { name: /^(Add coupling|Save)$/ }).click();
  await expect.poll(async () => (await couplings(page, p4.id)).filter((c) => c.partnerAssetId === tr.id && c.endedOn === null).length, { message: 'coupling stored open (API)' }).toBe(1);
  await expect(rowWith(page, tr.tag)).toContainText('Open');
  await expect(rowWith(page, tr.tag)).toContainText(localDay(0));

  // ---- 2. the coupled timeline and the Valid-through card ----
  await expect(card(page, 'Valid through')).toBeVisible();
  await expect(card(page, 'Valid through').locator('input, select, textarea')).toHaveCount(0);
  await page.goto(`/assets/${p4.id}/timeline`);
  await main(page).getByLabel(/^Show coupled history/).check();
  await expect(main(page)).toBeVisible();

  // ---- 3. a class limit set through the Limit sets page ----
  const key = `press_temp_${stamp}`;
  await page.goto('/checklists/limit-sets');
  await main(page).getByRole('button', { name: 'Add limit set' }).click();
  const lf = form(page, 'limit-set');
  await lf.getByLabel(/^Asset class/).selectOption({ label: p4.className });
  await lf.getByLabel(/^Limit key/).fill(key);
  await lf.getByLabel(/^Minimum/).fill('2.0');
  await lf.getByLabel(/^Maximum/).fill('8.0');
  await lf.getByLabel(/^Effective from/).fill(localDay(0));
  await lf.getByRole('button', { name: /^(Save|Add limit set)$/ }).click();
  await expect.poll(async () => (await limitSets(page)).filter((s) => s.limitKey === key).map((s) => `${Number(s.minValue)}-${Number(s.maxValue)}`).join(','),
    { message: 'limit set stored (API)' }).toBe('2-8');
  await expect(rowWith(page, key)).toContainText('8');
  await expect(main(page)).toContainText('A change applies to work orders created after the change.');

  // ---- 4. the coupling ended through its End action (self-isolating) ----
  await page.goto(`/assets/${p4.id}`);
  await rowWith(page, tr.tag).getByRole('button', { name: /^End/ }).click();
  const ef = form(page, 'coupling-end');
  // Run 9 R7 QA fix (disclosed, own R6 spec): the screen always opens the end form; count() did not wait for it, so a form rendered a moment
  // after the click skipped the step and the coupling was never ended (timing race seen in a long run)
  await expect(ef).toBeVisible();
  await ef.getByLabel(/^Ended on/).fill(localDay(0));
  await ef.getByRole('button', { name: /^(End|End coupling|Save)$/ }).click();
  await expect.poll(async () => (await couplings(page, p4.id)).find((c) => c.partnerAssetId === tr.id)?.endedOn, { message: 'coupling ended (API)' }).toBe(localDay(0));

  await net.check('Run 9 R6 chained path');
});

test('Run 9 R6 negative: a coupling starting tomorrow shows the future-date message and stores nothing', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  net.allow('POST', /\/api\/v1\/assets\/[^/]+\/couplings$/, [422]);
  const p4 = await press4(page);
  const tr = await trailer(page, p4);
  await page.goto(`/assets/${p4.id}`);
  await card(page, 'Couplings').getByRole('button', { name: 'Add coupling' }).click();
  const cf = form(page, 'coupling');
  await cf.getByLabel(/^Partner/).fill(tr.tag);
  await page.getByRole('option', { name: new RegExp(tr.tag) }).first().click();
  await cf.getByLabel(/^Started on/).fill(localDay(1));
  await cf.getByRole('button', { name: /^(Add coupling|Save)$/ }).click();
  await expect(page.locator('form[data-ww-form="coupling"]')).toContainText('The start date cannot be in the future.');
  expect((await couplings(page, tr.id)).length, 'nothing stored (API)').toBe(0);
  await net.check('Run 9 R6 negative coupling');
});

test('Run 9 R6 negative: a limit set with the minimum above the maximum shows the range message and stores nothing', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  net.allow('POST', /\/api\/v1\/checklists\/limit-sets$/, [422]);
  const p4 = await press4(page);
  const key = `bad_range_${stamp}`;
  await page.goto('/checklists/limit-sets');
  await main(page).getByRole('button', { name: 'Add limit set' }).click();
  const lf = form(page, 'limit-set');
  await lf.getByLabel(/^Asset class/).selectOption({ label: p4.className });
  await lf.getByLabel(/^Limit key/).fill(key);
  await lf.getByLabel(/^Minimum/).fill('9.0');
  await lf.getByLabel(/^Maximum/).fill('2.0');
  await lf.getByLabel(/^Effective from/).fill(localDay(0));
  await lf.getByRole('button', { name: /^(Save|Add limit set)$/ }).click();
  await expect(lf).toContainText('Give a minimum, a maximum, or both; the minimum cannot be above the maximum.');
  expect((await limitSets(page)).some((s) => s.limitKey === key), 'nothing stored (API)').toBe(false);
  await net.check('Run 9 R6 negative limit set');
});
