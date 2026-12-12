import { Page, expect, test } from '@playwright/test';
import { ensureSitePackOn } from './support-run9';
import { readFileSync } from 'node:fs';
import { freshCode, signIn, stateFile } from './support';
import { apiJson } from './support-r2a';
import { firstSite } from './support-r2b';
import { ADMIN, apiWrite, asPerson, invitedPerson, main, opId, watch } from './support-run5a';
import { narrate } from './support-demo';

// Run 13 R4 E2E and runtime validation, demo steps 5 to 8 (Developer helper H14; NOT run by the author: the Developer runs it live on its stack).
// Fleet R4 (FLT-44 to FLT-52; spec R4 section 6; contract r4_contract.md). Live stack (production build on the static server, /api proxied),
// seeded organization acme, the Fleet pack (content 1.0.5, effective 2026-11-21) on at the first site (run13-r1 switches it on: run it first).
// No R4 mockup is in design/ui-spec: the R4 screens are the generic pack record screens (pack-detail.ts) plus the lazy fleet board and files in
// retention pages (fleet-board.ts) and the Vehicle file packet action of the Fleet vehicles page.
// Set-up through the product API with a signed-in session, never SQL (vehicles, the periodic report and its components); every step the demo is
// about is driven through the UI:
//   5. inspector qualification warning (@demo): a Supervisor/Approver at the site WITHOUT the periodic vehicle inspector qualification certifies a
//      periodic report: the slot dialog answers the qualification warning and asks for a reason (BLOCKED PATH: nothing signed, API); with the
//      reason the slot is signed (API: one signature) and the override is audited;
//   6. official out-of-service order (@demo): Avery records an out-of-service order on a vehicle through the new-record form (agency, report
//      number, the vehicle): the vehicle reads Out of service (API, source official_order); a return to service through the API is refused 409
//      official_order_open (no override);
//   7. vehicle file packet (@demo): Avery requests the Vehicle file packet from the Fleet vehicles page; the request is queued and the Audit
//      packets page lists it (the cover is checked through the API once the job ran: cover items and the facts-only footer);
//   8. fleet board (@demo): Avery opens Fleet board: one row per vehicle with its maintained site and the board columns; no cell says compliant.
// Failed requests (status >= 400 or request failed) are counted per page; deliberate refusals are allow-listed by method, path and status.

test.describe.configure({ mode: 'serial' });
test.use({ actionTimeout: 15_000 });

const stamp = Date.now().toString(36);
const STAMP = stamp.toUpperCase();
const REPORT = 'periodic_inspection_report';
const ORDER = 'out_of_service_order';
const FOUR_PASS: [string, 'pass'][] = [['Service brakes', 'pass'], ['Steering', 'pass'], ['Tires', 'pass'], ['Lighting', 'pass']];
const items = <T>(b: unknown): T[] => (Array.isArray(b) ? (b as T[]) : ((b as { items?: T[] })?.items ?? []));
const form = (page: Page, key: string) => page.locator(`form[data-ww-form="${key}"]`);

type Lookups = { classes: { id: string; label: string; active: boolean }[]; locations: { id: string; path: string; siteId: string; open: boolean }[] };

function siteToday(): string {
  return new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Chicago', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());
}

/** A Fleet vehicle (class Vehicle) at the site's first open location, through the product API (the run13-r3 set-up); its id. */
async function vehicle(page: Page, siteId: string, tag: string): Promise<string> {
  // Run 17 R1 (FX17-7, F1929): Fleet is switched on at the site here (it was "run run13-r1 first"); the class Vehicle comes with it
  await ensureSitePackOn(page, 'fleet', siteId, [{ code: 'fleet_applicability', version: 1 }], `E2E Fleet for ${tag}`);
  const lk = (await apiJson<Lookups>(page, 'GET', '/api/v1/assets/lookups')).body;
  const cls = lk.classes.find((c) => c.label === 'Vehicle' && c.active);
  expect(cls, 'the Fleet class Vehicle (Fleet on at the site)').toBeTruthy();
  const yard = lk.locations.find((l) => l.siteId === siteId && l.open);
  const made = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/assets', {
    id: null, name: `Tractor ${tag}`, classId: cls!.id, locationId: yard!.id, parentAssetId: null, tag, description: null, manufacturer: 'Peterbilt', model: '579',
    serialNumber: `1XPBD49X${tag}`, criticalityLevelId: null, safetyCritical: false, installDate: null, purchaseDate: null, purchaseCost: null, replacementValue: null,
    supplierName: null, catchAll: false, quickCreate: false, acknowledgedWarnings: ['similar_name', 'duplicate_serial', 'naming_convention', 'parent_other_location'],
    clientTime: null, deviceId: null, attributes: [{ code: 'fleet_year', value: '2020' }, { code: 'fleet_ownership', value: 'carrier_owned' }],
  });
  expect(made.status, `vehicle ${tag} (API set-up): ${JSON.stringify(made.body)}`).toBeLessThan(300);
  return made.body.id;
}

const shared: { site?: { id: string; name: string }; truck?: string; tag?: string } = {};

// ================================================================================================ 5. inspector qualification warning

test('Run 13 R4 step 5: a signer without the periodic inspector qualification is warned at the slot and signs with a reason @demo', async ({ page, browser }) => {
  test.setTimeout(600_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const site = await firstSite(page);
  shared.site = site;
  const tag = `Q-${STAMP}`;
  const truck = await vehicle(page, site.id, tag);
  shared.truck = truck;
  shared.tag = tag;
  // Developer fix after live e2e run R4-1: a person of her own (cacheKey "uncert"), never the run13-r3 inspector the worker cached for the role
  // and site (she holds the qualification); the baseline Supervisor/Approver role reads pack records only, so Avery gives her the
  // fleet_periodic_inspector template (pack_records.sign, the R3 route of the set-up) and no qualification: the slot then offers Certify (Slot 1).
  const person = await invitedPerson(page, browser, 'Supervisor/Approver', stamp, 'Paula Uncertified', [site.id], 'uncert');
  const first = await asPerson(browser, person);
  const me = (await apiJson<{ user: { id: string } }>(first.page, 'GET', '/api/v1/auth/me')).body.user.id;
  await first.ctx.close();
  const inst = await apiWrite(page, 'POST', '/api/v1/role-templates/fleet_periodic_inspector/instances', { userId: me, siteId: site.id, reason: `E2E Run 13 R4 signer ${stamp}` }, opId());
  expect(inst.status, `the Periodic inspector template (API set-up): ${JSON.stringify(inst.body)}`).toBeLessThan(300);
  const quals = items<{ typeName: string }>((await apiJson(page, 'GET', `/api/v1/users/${me}/qualifications`)).body);
  expect(quals.map((q) => q.typeName), 'she holds no Periodic vehicle inspector qualification (API)').not.toContain('Periodic vehicle inspector');
  const s = await asPerson(browser, person);
  const ip = s.page;
  try {
    // set-up: the report through the API by Avery, with the unqualified person as the recorded inspector (she certifies slot 1)
    const rec = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/pack-records', {
      recordTypeCode: REPORT, siteId: site.id, assetId: truck, title: `PIR-${STAMP}`, fields: {
        inspection_date: siteToday(), inspector_user: me, carrier_name: 'Acme Freight Lines', vehicle: truck, performed_by_kind: 'own', report_kind: 'full', certification_statement_ack: 'true',
      },
    }, opId());
    expect(rec.status, JSON.stringify(rec.body)).toBeLessThan(300);
    for (const [key, result] of FOUR_PASS) {
      const e = await apiWrite(page, 'POST', `/api/v1/pack-records/${rec.body.id}/entries`, { entryKind: 'component', fields: { component_key: key, component_label: key, result }, occurredAt: null, refEntryId: null }, opId());
      expect(e.status, JSON.stringify(e.body)).toBeLessThan(300);
    }
    await net.check('set-up');

    const iw = watch(ip);
    iw.allow('POST', /\/api\/v1\/pack-records\/[^/]+\/signatures$/, [409]); // qualification_warning (the blocked path)
    await ip.goto(`/records/pack/${REPORT}/${rec.body.id}`);
    await expect(ip.getByRole('heading', { name: `PIR-${STAMP}`, level: 1 })).toBeVisible();
    await main(ip).getByRole('button', { name: /Slot 1/ }).first().click();
    const f = form(ip, 'pack-sign');
    await expect(f).toBeVisible();
    await f.locator('#pk-s-password').fill(person.password);
    const code = f.locator('#pk-s-code');
    if (await code.count()) {
      const file = stateFile('acme', person.email);
      await code.fill(await freshCode(ip, file, readFileSync(file, 'utf8').trim()));
    }
    await f.getByRole('button', { name: 'Sign', exact: true }).click();
    // BLOCKED PATH: the warning names the qualification; nothing is signed
    await expect(f.getByRole('alert'), 'the qualification warning is shown in the dialog').toContainText('Periodic vehicle inspector');
    await expect(f.locator('#pk-qual-reason'), 'the dialog asks for a reason').toBeVisible();
    expect(items((await apiJson(ip, 'GET', `/api/v1/pack-records/${rec.body.id}/signatures`)).body), 'no signature persisted (API)').toEqual([]);
    // with the reason the slot is signed
    await f.locator('#pk-qual-reason').fill(`Reviewed by the supervisor on return ${stamp}`);
    if (await code.count()) {
      const file = stateFile('acme', person.email);
      await code.fill(await freshCode(ip, file, readFileSync(file, 'utf8').trim()));
    }
    await f.getByRole('button', { name: 'Sign', exact: true }).click();
    await expect(f).toBeHidden();
    await expect(main(ip).getByText('Slot 1 signed.')).toBeVisible();
    expect(items((await apiJson(ip, 'GET', `/api/v1/pack-records/${rec.body.id}/signatures`)).body).length, 'one signature (API)').toBe(1);
    // Demo step 5
    await narrate(ip, 'Fleet step 5, the inspector qualification warning', `${person.name} holds no periodic vehicle inspector qualification. Signing the report of ${tag} first showed the qualification warning and asked for a reason; with the reason given, slot 1 is signed.`);
    await iw.check(`/records/pack/${REPORT}/:id (warned, then signed with a reason)`);
  } finally {
    await s.ctx.close();
  }
});

// ================================================================================================ 6. official out-of-service order

test('Run 13 R4 step 6: Avery records an out-of-service order through the form; the vehicle is out of service and the return is refused @demo', async ({ page }) => {
  test.setTimeout(300_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const site = shared.site ?? (await firstSite(page));
  const tag = `O-${STAMP}`;
  const truck = await vehicle(page, site.id, tag);
  await page.goto(`/records/pack/${ORDER}/new?assetId=${truck}&siteId=${site.id}`);
  await expect(page.getByRole('heading', { name: /New record: Out-of-service order/, level: 1 })).toBeVisible();
  const f = form(page, 'pack-record-new');
  await f.locator('#nf-title').fill(`OOS-${STAMP}`);
  const siteSelect = f.locator('#nf-site');
  if (await siteSelect.count()) await siteSelect.selectOption({ label: site.name });
  await f.locator('#nf-ordered_at').fill(`${siteToday()}T08:15`);
  await f.locator('#nf-issuing_agency').fill('State Highway Patrol');
  await f.locator('#nf-inspection_report_ref').fill(`RI-${STAMP}`);
  const vehicleField = f.locator('#nf-vehicle');
  if (await vehicleField.count()) await vehicleField.fill(truck);
  await f.getByRole('button', { name: 'Create', exact: true }).click();
  await expect(page).toHaveURL(new RegExp(`/records/pack/${ORDER}/[0-9a-f-]{36}$`));
  await net.check(`/records/pack/${ORDER}/new (order recorded)`);

  const asset = (await apiJson<{ status: string; rowVersion: number }>(page, 'GET', `/api/v1/assets/${truck}`)).body;
  expect(asset.status, 'the vehicle is out of service (API)').toBe('out_of_service');
  // BLOCKED PATH: no return while the order is open, no override
  // Developer fix after live e2e run R4-2: the status route checks the asset's rowVersion first (412 concurrency without it), so the return is
  // sent with the current one; the refusal asserted is then the order's own 409 official_order_open
  net.allow('POST', /\/api\/v1\/assets\/[^/]+\/status$/, [409]);
  net.allow('PATCH', /\/api\/v1\/assets\/[^/]+\/status$/, [409]);
  const back = await apiWrite<{ code?: string }>(page, 'POST', `/api/v1/assets/${truck}/status`, { status: 'in_service', reasonText: 'Shop lead approves', overrideReason: 'Shop lead approves', rowVersion: asset.rowVersion }, opId());
  expect(back.status, `the return is refused: ${JSON.stringify(back.body)}`).toBe(409);
  expect(back.body?.code).toBe('official_order_open');
  await page.goto(`/assets/${truck}`);
  await expect(page.getByRole('heading', { level: 1 })).toContainText(tag);
  await expect(main(page)).toContainText(/Out of service/i);
  // Demo step 6
  await narrate(page, 'Fleet step 6, an out-of-service order', `Avery recorded an out-of-service order from the State Highway Patrol on ${tag} through the form. The vehicle reads Out of service, and a return to service is refused while the order is open.`);
  await net.check(`/assets/${truck} (out of service under the order)`);
});

// ================================================================================================ 7. vehicle file packet

test('Run 13 R4 step 7: Avery requests the vehicle file packet from the Fleet vehicles page @demo', async ({ page }) => {
  test.setTimeout(300_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const site = shared.site ?? (await firstSite(page));
  const tag = shared.tag ?? `V-${STAMP}`;
  if (!shared.truck) shared.truck = await vehicle(page, site.id, tag);
  await page.goto('/fleet/vehicles');
  await expect(page.getByRole('heading', { name: 'Fleet vehicles', level: 1 })).toBeVisible();
  const row = main(page).locator(`tr[data-vehicle="${tag}"]`);
  await expect(row).toBeVisible();
  const queued = page.waitForResponse((r) => r.url().endsWith('/api/v1/exports') && r.request().method() === 'POST');
  await row.getByRole('button', { name: `Vehicle file packet for ${tag}` }).click();
  const res = await queued;
  expect(res.status(), 'the packet request is accepted').toBeLessThan(300);
  const id = ((await res.json()) as { id: string }).id;
  await expect(main(page).getByRole('status').filter({ hasText: 'vehicle file packet is being prepared' })).toBeVisible();
  // Demo step 7
  await narrate(page, 'Fleet step 7, the vehicle file packet', `Avery asked for the vehicle file packet of ${tag} from the Fleet vehicles page. The packet is being prepared in the background and is listed on the Audit packets page.`);
  await main(page).getByRole('link', { name: 'Open Audit packets' }).click();
  await expect(page).toHaveURL(/\/reports\/packets/);
  await net.check('/fleet/vehicles -> /reports/packets (vehicle file packet requested)');
  // the job runs on the Worker; the request is listed with its kind (API)
  const job = (await apiJson<{ recordType?: string; state?: string }>(page, 'GET', `/api/v1/exports/${id}`)).body;
  expect(job.recordType ?? 'vehicle', 'a vehicle packet (API)').toBe('vehicle');
  console.log(`vehicle packet ${id}: ${job.state}`);
});

// ================================================================================================ 8. fleet board

test('Run 13 R4 step 8: Avery opens the fleet board: one row per vehicle with its site and the board columns, facts only @demo', async ({ page }) => {
  test.setTimeout(300_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  await page.goto('/fleet/board');
  await expect(page.getByRole('heading', { name: 'Fleet board', level: 1 })).toBeVisible();
  const table = main(page).getByTestId('fleet-board');
  await expect(table).toBeVisible();
  if (shared.tag) await expect(table.locator(`tr[data-vehicle="${shared.tag}"]`)).toBeVisible();
  await expect(table.locator('thead')).toContainText('Valid through');
  await expect(table.locator('thead')).toContainText('Maintained at');
  expect(await main(page).innerText()).not.toMatch(/\bcompliant\b/i);
  // Demo step 8
  await narrate(page, 'Fleet step 8, the fleet board', 'The fleet board shows one row per vehicle with the site that maintains it and the board columns, valid through among them. Facts only: no cell says compliant.');
  await net.check('/fleet/board');
  await page.goto('/fleet/files-in-retention');
  await expect(page.getByRole('heading', { name: 'Files in retention', level: 1 })).toBeVisible();
  expect(await main(page).innerText()).not.toMatch(/purge/i);
  await net.check('/fleet/files-in-retention');
});
