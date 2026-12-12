import { Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { apiJson } from './support-r2a';
import { firstSite, operatorByBadge } from './support-r2b';
import { ADMIN, apiWrite, main, opId, watch } from './support-run5a';
import { narrate } from './support-demo';

// Run 13 R1 E2E and runtime validation (frontend builder; the Developer runs it on its stack). Fleet pack foundations and the vehicle record
// (FLT-08, FLT-09 AC4, FLT-12 to FLT-15, FLT-17, FLT-57; spec R1 section 6). Live stack (production build on the static server, /api proxied),
// seeded organization acme, the shipped Fleet pack (fleet.pack.json, content 1.0.1, unverified) loaded with Wrenchwell.Tools load-packs.
// People: Avery Admin (Administrator: every fleet verb, FLT-57-AC6) and Dana Driver (the seeded Operator and Driver, badge sign-in).
// Set-up through the product API with a signed-in session, never SQL: the trailer vehicle and the hold that blocks the disposal. Everything
// the journey is about is driven through the UI.
//   1. chained happy path (the RV watch-run):
//      switch-on: North Plant site override of the Fleet pack on through /admin/packs, the applicability notice dialog read and confirmed when
//      the notice is in force at the site date (else recorded); the Packs card shows the "Unverified" chip; /fleet/notice shows the notice
//      route with the chip and no claim word;
//      BLOCKED PATH: a vehicle created through Add asset without a serial number is refused at the field (class Vehicle requires it) and
//      nothing is persisted (API search by tag); the serial number filled, the save succeeds and the vehicle shows in /fleet/vehicles with
//      year, make and ownership;
//      ownership change: "Change ownership" on the vehicle record, leased from a typed date with the owner named (batch, all or none); the
//      attributes as of that date read leased and the owner (API);
//      coupling: a trailer vehicle (API set-up) coupled to the tractor through the existing couplings card; the vehicle record lists it under
//      the units coupled today and /fleet/vehicles counts one unit coupled now;
//      dispose refused by a blocker: a hold placed on the tractor (API set-up); Dispose asset with the Fleet reason "Sold" answers 409
//      disposal_blocked, the dialog lists the hold ("Lift it on its own record first") and the asset stays in service (API).
//   2. the driver's badge sign-in is unchanged: Dana Driver signs in by badge and PIN, holds no fleet.* verb (FLT-57-AC2) and the Fleet menu
//      item is not offered to her.
// Failed requests (status >= 400 or request failed) are counted per page; deliberate refusals are allow-listed by method, path and status.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const STAMP = stamp.toUpperCase();
const PACK = 'fleet';
const TRACTOR = `TR-${STAMP}`;
const TRAILER = `TL-${STAMP}`;
const items = <T>(b: unknown): T[] => (Array.isArray(b) ? (b as T[]) : ((b as { items?: T[] })?.items ?? []));
const form = (page: Page, key: string) => page.locator(`form[data-ww-form="${key}"]`);

/** Site-local date (America/Chicago, the seeded site zone) of the clock now. */
function siteToday(): string {
  return new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Chicago', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());
}

type Lookups = { classes: { id: string; label: string; active: boolean }[]; locations: { id: string; path: string; siteId: string; open: boolean }[]; holdReasons?: { id: string; label: string }[] };
type AssetRow = { id: string; tag: string; status: string };
type Attr = { code: string; value: string | null; effectiveFrom: string | null };

async function assetByTag(page: Page, tag: string): Promise<AssetRow | undefined> {
  const r = await apiJson<unknown>(page, 'GET', `/api/v1/assets?search=${encodeURIComponent(tag)}&page=1&pageSize=25`);
  return items<AssetRow>(r.body).find((a) => a.tag === tag);
}

const vehicles = async (page: Page) =>
  items<{ id: string; tag: string; attributes: Record<string, string | null>; coupledNow: string[] }>((await apiJson(page, 'GET', '/api/v1/fleet/vehicles')).body);

/** The Fleet pack's card on /admin/packs. */
const packCard = (page: Page) => main(page).locator(`section[data-pack="${PACK}"]`);

/** Saves the Add asset form; ticks the duplicate acknowledgment when the checks warn (a similar name from an earlier run). */
async function saveAsset(page: Page): Promise<void> {
  await main(page).getByRole('button', { name: 'Save asset' }).click();
  const ack = main(page).getByLabel(/^Acknowledge warning/);
  if (await ack.isVisible().catch(() => false)) {
    await ack.check();
    await main(page).getByRole('button', { name: 'Save asset' }).click();
  }
}

// ================================================================================================ 1. chained happy path

test('Run 13 R1 chain: Fleet switch-on with the notice -> vehicle refused without a serial number -> completed -> ownership change -> trailer coupled -> dispose refused by a hold @demo', async ({ page }) => {
  test.setTimeout(600_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const site = await firstSite(page);

  // ---- 1. switch-on: North Plant override of the Fleet pack, the applicability notice read and confirmed ----
  await page.goto('/admin/packs');
  await expect(page.getByRole('heading', { name: 'Pack switches', level: 1 })).toBeVisible();
  const card = packCard(page);
  await expect(card, 'the Fleet pack is loaded (Wrenchwell.Tools load-packs)').toBeVisible();
  const npRow = card.locator('tbody tr').filter({ hasText: site.name });
  const setOn = npRow.getByRole('button', { name: 'Set site override on' });
  if (await setOn.count()) {
    net.allow('POST', /\/api\/v1\/packs\/[^/]+\/switch$/, [422]); // notice_confirmation_required: the dialog is shown, then resent
    await setOn.click();
    const reasonDlg = page.getByRole('dialog');
    await reasonDlg.getByLabel(/^Reason for change/).fill(`E2E Run 13 R1 Fleet at ${site.name} ${stamp}`);
    await reasonDlg.getByRole('button', { name: 'Set site override on' }).click();
    const noticeDlg = page.getByRole('dialog').filter({ hasText: 'Confirm the applicability notice of' });
    const shown = await noticeDlg.waitFor({ state: 'visible', timeout: 8_000 }).then(() => true, () => false);
    if (shown) {
      await expect(noticeDlg).toContainText('Wrenchwell records information and does not decide applicability. (Counsel to confirm)');
      await noticeDlg.getByRole('button', { name: 'I have read the notice' }).click();
    } else {
      console.log('switch-on: no Fleet notice is in force at the site date (notice effective 2027-01-15); the switch needed no confirmation'); // r17-date-ok: the effective date of the seeded Fleet notice (pack data) named in a log line; the test branches on the API answer
    }
    await expect(npRow).toContainText('Active');
  } else {
    console.log('switch-on: the North Plant override of the Fleet pack was already on (earlier run on this database)');
  }
  const switches = items<{ code: string; sites: { siteId: string; effective: boolean }[] }>((await apiJson(page, 'GET', '/api/v1/packs/switches')).body);
  expect(switches.find((p) => p.code === PACK)?.sites.find((s) => s.siteId === site.id)?.effective, 'Fleet effective at North Plant (API)').toBe(true);
  // FLT-09-AC4: the content in force is unverified (the shipped file says so): the chip on the Packs card and on the content versions
  await expect(card.getByTestId('pack-unverified')).toHaveText('Unverified');
  await net.check('/admin/packs (Fleet switch-on)');
  await page.goto('/admin/packs/content');
  await expect(main(page).locator(`section[data-pack="${PACK}"]`).getByTestId('version-unverified').first()).toBeVisible();
  await net.check('/admin/packs/content');

  // FLT-08-AC3: the notice route of the Fleet family (shared ww-pack-notice) with the chip; no claim word on the screen
  await page.goto('/fleet/notice');
  await expect(page.getByRole('heading', { name: 'Fleet applicability notice', level: 1 })).toBeVisible();
  await expect(main(page).getByTestId('content-unverified')).toHaveText('Unverified');
  await expect(main(page).getByTestId('pack-notice').or(main(page).getByText('Choose one site in the site switcher'))
    .or(main(page).getByText('Wrenchwell records information and does not decide applicability.')).first()).toBeVisible(); // Developer fix: several may match
  expect(await main(page).innerText()).not.toMatch(/\bcompliant\b|\bcompliance\b|\bcertified\b/i);
  await net.check('/fleet/notice');

  // ---- 2. BLOCKED PATH: a vehicle without a serial number is refused at the field, nothing persisted ----
  const lookups = (await apiJson<Lookups>(page, 'GET', '/api/v1/assets/lookups')).body;
  const vehicleClass = lookups.classes.find((c) => c.label === 'Vehicle' && c.active);
  expect(vehicleClass, 'the Fleet class Vehicle is provisioned at switch-on').toBeTruthy();
  const yard = lookups.locations.find((l) => l.siteId === site.id && l.open);
  expect(yard, 'an open location at North Plant').toBeTruthy();
  await page.goto('/assets/new');
  await expect(page.getByRole('heading', { name: 'Add asset', level: 1 })).toBeVisible();
  const m = main(page);
  await m.getByLabel(/^Name/).fill(`Tractor ${stamp}`);
  await m.getByLabel(/^Class/).selectOption({ label: 'Vehicle' });
  await m.getByLabel(/^Location/).selectOption({ label: yard!.path });
  await m.getByLabel(/^Tag/).fill(TRACTOR);
  await expect(m.locator('label[for="asn"]')).toContainText('(required)');
  await m.getByLabel(/^Manufacturer/).fill('Kenworth');
  await m.getByLabel(/^Model/).fill('T680');
  await m.getByLabel(/^Year/).fill('2019');
  await m.getByLabel(/^Ownership/).selectOption({ label: 'Carrier owned' });
  await m.getByRole('button', { name: 'Save asset' }).click();
  await expect(m.locator('#asn-e')).toHaveText('Serial number is required for class Vehicle.');
  await expect(page).toHaveURL(/\/assets\/new$/);
  expect(await assetByTag(page, TRACTOR), 'nothing persisted without the serial number (API)').toBeUndefined();

  // completed: the serial number filled, the save succeeds with the attributes
  await m.getByLabel(/^Serial number/).fill(`1XKAD49X${STAMP}`);
  await saveAsset(page);
  await expect(page).toHaveURL(/\/assets\/[0-9a-f-]{36}$/);
  const tractorId = page.url().split('/').pop()!;
  await expect(page.getByRole('heading', { level: 1 })).toContainText(TRACTOR);
  const attrs = items<Attr>((await apiJson(page, 'GET', `/api/v1/assets/${tractorId}/attributes`)).body);
  expect(attrs.find((a) => a.code === 'fleet_year')?.value, 'year saved with the asset (API)').toBe('2019');
  expect(attrs.find((a) => a.code === 'fleet_ownership')?.value, 'ownership saved with the asset (API)').toBe('carrier_owned');
  await net.check('/assets/new (vehicle refused, then saved)');

  await page.goto('/fleet/vehicles');
  await expect(page.getByRole('heading', { name: 'Fleet vehicles', level: 1 })).toBeVisible();
  const row = main(page).locator(`tr[data-vehicle="${TRACTOR}"]`);
  await expect(row).toContainText('Kenworth');
  await expect(row).toContainText('2019');
  await expect(row).toContainText('Carrier owned');
  await net.check('/fleet/vehicles');

  // ---- 3. ownership change from a typed date (FLT-13) ----
  await page.goto(`/assets/${tractorId}`);
  const rec = main(page).getByTestId('vehicle-record');
  await expect(rec).toBeVisible();
  await rec.getByRole('button', { name: 'Change ownership' }).click();
  const od = form(page, 'fleet-ownership');
  // Developer fix: the vehicle's own ownership value starts on the save date (one value per attribute and date), so the same-day change of the
  // value recorded at create is a correction with a reason (a change from a later date shows only from that date)
  const leaseDate = siteToday();
  await od.getByLabel(/^Effective from/).fill(leaseDate);
  await od.getByLabel(/^Ownership/).selectOption({ label: 'Leased' });
  await od.getByLabel(/^Owner or person furnishing the vehicle/).fill('Delta Lease Co');
  await od.getByRole('radio', { name: 'A correction of the recorded value' }).check();
  await od.getByLabel(/^Reason/).fill('Leased vehicle recorded as carrier owned at entry');
  await od.getByRole('button', { name: 'Save ownership' }).click();
  await expect(od).toBeHidden();
  await expect(rec.locator('[data-attr="fleet_ownership"]')).toHaveText('Leased');
  await expect(rec.locator('[data-attr="fleet_owner_name"]')).toHaveText('Delta Lease Co');
  const asOf = items<Attr>((await apiJson(page, 'GET', `/api/v1/assets/${tractorId}/attributes?asOf=${leaseDate}`)).body);
  expect(asOf.find((a) => a.code === 'fleet_ownership')?.value, 'leased as of the typed date (API)').toBe('leased');
  expect(asOf.find((a) => a.code === 'fleet_owner_name')?.value, 'owner as of the typed date (API)').toBe('Delta Lease Co');
  await net.check(`/assets/${tractorId} (ownership change)`);

  // ---- 4. couple a trailer (FLT-14): the trailer is its own vehicle (API set-up), coupled through the couplings card ----
  const trailer = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/assets', {
    id: null, name: `Trailer ${stamp}`, classId: vehicleClass!.id, locationId: yard!.id, parentAssetId: null, tag: TRAILER, description: null, manufacturer: 'Great Dane',
    model: 'Champion', serialNumber: `1GRAA06${STAMP}`, criticalityLevelId: null, safetyCritical: false, installDate: null, purchaseDate: null, purchaseCost: null,
    replacementValue: null, supplierName: null, catchAll: false, quickCreate: false, acknowledgedWarnings: ['similar_name', 'duplicate_serial', 'naming_convention', 'parent_other_location'],
    clientTime: null, deviceId: null, attributes: [{ code: 'fleet_year', value: '2018' }, { code: 'fleet_ownership', value: 'carrier_owned' }],
  });
  expect(trailer.status, JSON.stringify(trailer.body)).toBeLessThan(300);
  await page.reload();
  const cpl = main(page).locator('#t-couplings');
  await cpl.getByRole('button', { name: 'Add coupling' }).click();
  const cf = form(page, 'coupling');
  await cf.getByLabel(/^Partner/).fill(TRAILER);
  await cf.getByRole('option', { name: new RegExp(TRAILER) }).click();
  await cf.getByRole('button', { name: 'Add coupling' }).click();
  await expect(cpl).toContainText(TRAILER);
  await expect(main(page).getByTestId('vehicle-record').getByTestId('coupled-today')).toContainText(TRAILER);
  // Demo step 1
  await narrate(page, 'Fleet step 1, the vehicle record', `Fleet was switched on at ${site.name} (an applicability notice in force must be read and confirmed first). The tractor ${TRACTOR} was refused without a serial number, then saved; its ownership now reads leased from Delta Lease Co, and the trailer ${TRAILER} is coupled to it today.`);
  expect((await vehicles(page)).find((v) => v.tag === TRACTOR)?.coupledNow, 'one unit coupled now (API)').toEqual([trailer.body.id]);
  await net.check(`/assets/${tractorId} (coupling)`);
  await page.goto('/fleet/vehicles');
  await expect(main(page).locator(`tr[data-vehicle="${TRACTOR}"] td`).nth(7)).toHaveText('1');

  // ---- 5. dispose refused by a blocker (FLT-17): a hold on the tractor (API set-up) ----
  const reason = lookups.holdReasons?.[0];
  expect(reason, 'a hold reason is configured').toBeTruthy();
  const hold = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/holds', {
    targetKind: 'asset', targetId: tractorId, reasonValueId: reason!.id, reasonNote: `E2E Run 13 R1 ${stamp}`, source: null, sourceRefId: null, expectedEndOn: null, countsAsDowntime: false,
  }, opId());
  expect(hold.status, JSON.stringify(hold.body)).toBeLessThan(300);
  net.allow('POST', /\/api\/v1\/assets\/[^/]+\/dispose$/, [409]); // disposal_blocked: the dialog lists the open hold
  await page.goto(`/assets/${tractorId}`);
  await main(page).getByRole('button', { name: 'Dispose asset' }).click();
  const dd = form(page, 'fleet-dispose');
  await expect(dd).toBeVisible();
  await dd.getByLabel(/^Reason/).first().selectOption({ label: 'Sold' });
  await dd.getByRole('button', { name: 'Dispose asset' }).click();
  const blockers = dd.getByTestId('disposal-blockers');
  await expect(blockers).toBeVisible();
  await expect(blockers.locator('[data-blocker="hold"]')).toContainText('Lift it on its own record first.');
  await page.getByRole('dialog').getByRole('button', { name: 'Cancel' }).click();
  expect((await apiJson<{ status: string; disposalDate: string | null }>(page, 'GET', `/api/v1/assets/${tractorId}`)).body, 'the asset stays in service (API)')
    .toMatchObject({ status: 'in_service', disposalDate: null });
  await net.check(`/assets/${tractorId} (dispose refused by a hold)`);
});

// ================================================================================================ 2. driver badge sign-in unchanged

test('Run 13 R1: the driver signs in by badge as before, holds no fleet verb and is offered no Fleet menu item (FLT-57-AC2)', async ({ page, browser }) => {
  const { ctx, op } = await operatorByBadge(page, browser);
  try {
    const me = (await apiJson<{ permissions: string[] }>(op, 'GET', '/api/v1/auth/me')).body;
    expect(me.permissions.filter((p) => p.startsWith('fleet.') || p.startsWith('pack_records.')), 'no fleet or pack record verb').toEqual([]);
    expect(me.permissions).toContain('assets.view');
    await expect(op.getByRole('link', { name: 'Fleet', exact: true })).toHaveCount(0);
  } finally {
    await ctx.close();
  }
});
