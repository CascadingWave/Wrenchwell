import { Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { apiJson } from './support-r2a';
import { firstSite } from './support-r2b';
import { ADMIN, apiWrite, main, rowWith, watch } from './support-run5a';
import { uuidV7 } from './support-run5b';
import { ensureOrgPackOn, requireRun9Fixtures } from './support-run9';

// Run 17 R1 (FX17-5, F1928, disclosed existing-test edit): the D30 fixture flag definitions emergency_power (location) and life_safety (asset)
// of the old test pack no longer exist; since Run 13b the Healthcare pack registers pack flags: hcf_controlled_environment applies to locations
// and healthcare.life_safety to assets. The specs switch Healthcare on themselves (its applicability notice confirmed) and put it back.
const LOCATION_FLAG = 'hcf_controlled_environment';
const ASSET_FLAG = 'healthcare.life_safety';
const HEALTHCARE_NOTICES = [{ code: 'healthcare_applicability', version: 1 }];

// Run 9 round R4 (QA, red first: the screens do not exist yet; type-checked only until the live stack has them). People, roles and access plus
// pack flags (PEN-29, PEN-30, PEN-32, PEN-33, PEN-40). Live stack, seeded organization acme, Avery Admin (Administrator: every qualifications,
// roles, users, locations and inventory verb). Environment assumptions (stated for the Developer; dev-only seeding, the R2/R3 pattern):
// - the run-scoped dev database registers the fixture pack test_pack (switched on for acme) with record types test_pack_corrective_action and
//   test_pack_safety_incident, and the pack flag definitions emergency_power (applies_to location) and life_safety (applies_to asset)
//   (platform.pack_flag_definition rows of test_pack; D30 fixture only);
// - the dev seed holds document "Press 4 manual" with revisions 1 to 3 (GET /api/v1/documents lists it by name).
// Data set-up through the product API, never SQL; all data synthetic; names carry the run stamp (self-isolating).
//   1. chained happy path (the RV watch-run): a qualification of Avery Admin scoped to "Press 4 manual" revision 3 (role Authorized) through the
//      user form, then the qualified-on list for revision 3 shows her; a requirement on test_pack_corrective_action through the form, then set to
//      Block with a reason; a visibility rule (test_pack_safety_incident visible only to a new role); an external account through the form
//      (5 days), listed Active, then extended to 10 days with a reason (history shows it); a location Fields save (Controlled environment) and
//      the emergency_power flag set on it, both shown on the detail.
//   2. negative: an external account 16 days out is refused with the exact sentence and nothing is stored (API).
//   3. negative: the life_safety (asset-only) flag on a location is refused (flag_not_for_location) and no flag is stored (API).
// Screen contract: the vitest specs people-access-r9r4 and location-flags-r9r4 (forms qualification-form, qualification-requirement,
// visibility-rule, external-account, external-extend, location-fields, location-flag; cards "Fields" and "Flags").

test.describe.configure({ mode: 'serial' });

// Run 16 R3 (FX16-3): the dev-seed fixtures this file reads must exist (one precondition and message)
test.beforeAll(async ({ browser }) => { test.setTimeout(180_000); await requireRun9Fixtures(browser); });

const stamp = Date.now().toString(36);
const items = <T>(b: unknown): T[] => (Array.isArray(b) ? (b as T[]) : ((b as { items?: T[] })?.items ?? []));
const form = (page: Page, key: string) => page.locator(`form[data-ww-form="${key}"]`);

type Ext = { id: string; email: string; status: string; expiresOn: string; extensionCount: number };
type Flag = { code: string };

/** The site-local (America/Chicago) date `days` from now as yyyy-MM-dd. */
function localDay(days: number): string {
  const d = new Date(Date.now() + days * 86_400_000);
  return new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Chicago', year: 'numeric', month: '2-digit', day: '2-digit' }).format(d);
}

async function adminId(page: Page): Promise<string> {
  const r = await apiJson<unknown>(page, 'GET', `/api/v1/users?search=${encodeURIComponent(ADMIN.email)}&page=1&pageSize=25`);
  const me = items<{ id: string; email: string }>(r.body).find((u) => u.email === ADMIN.email);
  expect(me, 'Avery Admin is listed').toBeTruthy();
  return me!.id;
}

async function externalByEmail(page: Page, email: string): Promise<Ext[]> {
  return items<Ext>((await apiJson(page, 'GET', '/api/v1/external-accounts')).body).filter((a) => a.email === email);
}

async function viewRole(page: Page, name: string): Promise<string> {
  const r = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/roles', { name, description: 'QA view-only role (Run 9 R4)', sessionTimeoutOverrideMinutes: null, permissions: ['pack_records.view'], rowVersion: null });
  expect(r.status, JSON.stringify(r.body)).toBeLessThan(300);
  return r.body.id;
}

/** A Building under North Plant through the API, its id. */
async function newLocation(page: Page, name: string): Promise<string> {
  const tree = await apiJson<{ items: { id: string; name: string }[] }>(page, 'GET', '/api/v1/locations/tree');
  const north = tree.body.items.find((n) => n.name === 'North Plant');
  expect(north, 'the seeded root North Plant').toBeTruthy();
  const types = await apiJson<{ id: string; name: string }[]>(page, 'GET', '/api/v1/location-types');
  const building = items<{ id: string; name: string }>(types.body).find((t) => t.name === 'Building');
  expect(building, 'the seeded location type Building').toBeTruthy();
  const made = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/locations', { name, nodeTypeId: building!.id, parentId: north!.id, shortCode: `R4${Date.now().toString(36)}`.slice(0, 12).toUpperCase() /* F1928: unique per call (the chain and the negative each make one) */, description: null, externalKey: null });
  expect(made.status, JSON.stringify(made.body)).toBeLessThan(300);
  return made.body.id;
}

test('Run 9 R4: scoped qualification and qualified-on list; requirement set to Block; visibility rule; external account and extension; location fields and flag @demo', async ({ page }) => {
  test.setTimeout(300_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const site = await firstSite(page);
  const me = await adminId(page);

  // ---- 1. a qualification scoped to Press 4 manual revision 3 through the user form ----
  const typeName = `Press 4 lockout ${stamp}`;
  const qt = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/qualification-types', { name: typeName, issuerGuidance: 'Plant safety office', requiresExpiry: false, requiresEvidence: false });
  expect(qt.status, JSON.stringify(qt.body)).toBeLessThan(300);
  // the document pick list (GET /api/v1/documents?q=, DocumentPicker) answers { items: [{ id, title, currentRevisionNo, ownerKind, ... }] }
  const doc = items<{ id: string; title: string }>((await apiJson(page, 'GET', '/api/v1/documents?q=Press%204%20manual')).body).find((d) => d.title === 'Press 4 manual');
  expect(doc, 'the dev-seeded document Press 4 manual').toBeTruthy();
  await page.goto(`/admin/users/${me}`);
  await main(page).getByRole('button', { name: 'Add qualification' }).click();
  const qf = form(page, 'qualification-form');
  await qf.getByLabel(/^Qualification type|^Type/).selectOption({ label: typeName });
  await qf.getByLabel(/^Scope kind/).selectOption('document');
  await qf.getByLabel(/^Target/).selectOption(doc!.id);
  await qf.getByLabel(/^Revision/).fill('3');
  await qf.getByLabel(/^Role/).selectOption('authorized');
  await qf.getByRole('button', { name: 'Save qualification' }).click();
  await expect(rowWith(page, typeName)).toContainText('Press 4 manual');

  await page.goto(`/admin/identity/qualified-on?scopeKind=document&scopeRefId=${doc!.id}&revision=3&asOf=${localDay(0)}`);
  await expect(rowWith(page, ADMIN.name)).toContainText('Authorized');

  // ---- 2. a requirement on the corrective action type, then Block with a reason ----
  const reqType = `Lockout authorized ${stamp}`;
  const rt = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/qualification-types', { name: reqType, issuerGuidance: null, requiresExpiry: false, requiresEvidence: false });
  expect(rt.status).toBeLessThan(300);
  await page.goto('/admin/identity/qualification-requirements/new');
  const rf = form(page, 'qualification-requirement');
  await rf.getByLabel(/^Subject kind/).selectOption('record_type');
  await rf.getByLabel(/^Subject$|^Record type/).selectOption('test_pack_corrective_action');
  await rf.getByLabel(/^Qualification type/).selectOption({ label: reqType });
  await rf.getByRole('button', { name: /^(Save|Create|Save requirement|Create requirement)$/ }).click();
  type Req = { id: string; typeName: string; enforcement: string };
  const findReq = async () => items<Req>((await apiJson(page, 'GET', '/api/v1/qualification-requirements?subjectKind=record_type')).body).find((r) => r.typeName === reqType);
  await expect.poll(async () => (await findReq())?.enforcement, { message: 'requirement stored as warn (API)' }).toBe('warn');
  await page.goto(`/admin/identity/qualification-requirements/${(await findReq())!.id}`);
  await form(page, 'qualification-requirement').getByLabel(/^Enforcement/).selectOption('block');
  await form(page, 'qualification-requirement').getByLabel(/^Reason/).fill(`Pack rule 4.2 ${stamp}`);
  await form(page, 'qualification-requirement').getByRole('button', { name: /^(Save|Save requirement)$/ }).click();
  await expect.poll(async () => (await findReq())?.enforcement, { message: 'requirement now block (API)' }).toBe('block');
  await page.goto('/admin/identity/qualification-requirements');
  await expect(rowWith(page, reqType)).toContainText('Block');

  // ---- 3. a visibility rule ----
  // Run 9 Gate 4 K772 (disclosed): the spec was not self-isolating - its "visible only to Safety Lead <stamp>" rule stayed active, hid
  // test_pack_safety_incident from Avery (GET /pack-records/types) and made a second run on the same database wait forever on the Record type
  // option. Any rule an earlier run of this spec left active on that type is retired first, and this run retires its own rule after the check.
  type Rule = { id: string; subjectCode: string; roleName: string | null; retiredAt: string | null };
  const qaRules = async () => items<Rule>((await apiJson(page, 'GET', '/api/v1/visibility-rules')).body)
    .filter((r) => r.subjectCode === 'test_pack_safety_incident' && !r.retiredAt && (r.roleName ?? '').startsWith('Safety Lead '));
  const retireRule = async (id: string) => {
    const r = await apiWrite(page, 'POST', `/api/v1/visibility-rules/${id}/retire`, { reason: `E2E R4 clean-up ${stamp}` }, `e2e-run9-r4-${uuidV7()}`);
    expect(r.status, JSON.stringify(r.body)).toBe(200);
  };
  for (const r of await qaRules()) await retireRule(r.id);
  const leadName = `Safety Lead ${stamp}`;
  const lead = await viewRole(page, leadName);
  await page.goto('/admin/identity/visibility-rules/new');
  const vf = form(page, 'visibility-rule');
  await vf.getByLabel(/^Kind/).selectOption('record_type');
  await vf.getByLabel(/^Record type/).selectOption('test_pack_safety_incident');
  await vf.getByLabel(/^Role/).selectOption(lead);
  await vf.getByLabel(/^Effect/).selectOption('visible_only');
  await vf.getByRole('button', { name: /^(Save|Create|Save rule|Create rule)$/ }).click();
  await expect.poll(async () => items<{ roleId: string }>((await apiJson(page, 'GET', '/api/v1/visibility-rules')).body).some((r) => r.roleId === lead),
    { message: 'rule stored (API)' }).toBe(true);
  await page.goto('/admin/identity/visibility-rules');
  await expect(rowWith(page, leadName)).toContainText('Visible only to');
  for (const r of (await qaRules()).filter((x) => x.roleName === leadName)) await retireRule(r.id); // K772: this run's rule retired again

  // ---- 4. an external account, then an extension ----
  const extRole = `External Auditor ${stamp}`;
  await viewRole(page, extRole);
  const email = `dana.${stamp}@state.test`;
  const name = `Dana Whitfield ${stamp}`;
  await page.goto('/admin/identity/external-accounts/new');
  const xf = form(page, 'external-account');
  await xf.getByLabel(/^Name/).fill(name);
  await xf.getByLabel(/^Email/).fill(email);
  await xf.getByLabel(/^Role/).selectOption({ label: extRole });
  await xf.getByLabel(site.name).check().catch(async () => xf.getByLabel(/^Sites/).selectOption(site.id));
  await xf.getByLabel(/Corrective action/).check().catch(async () => xf.getByLabel(/^Record types/).selectOption('test_pack_corrective_action'));
  await xf.getByLabel(/^Records from/).fill('2026-01-01'); // r17-date-ok: a fixed date in the past (history), never compared with today
  await xf.getByLabel(/^Records to/).fill(localDay(0));
  await xf.getByLabel(/^Expires on/).fill(localDay(5));
  await xf.getByRole('button', { name: /^(Create|Create account|Save)$/ }).click();
  await expect.poll(async () => (await externalByEmail(page, email)).map((a) => `${a.status} ${a.expiresOn}`).join(','), { message: 'account stored (API)' })
    .toBe(`active ${localDay(5)}`);
  await page.goto('/admin/identity/external-accounts');
  await expect(rowWith(page, name)).toContainText('Active');
  await expect(rowWith(page, name)).toContainText(localDay(5));
  const account = (await externalByEmail(page, email))[0];
  await page.goto(`/admin/identity/external-accounts/${account.id}`);
  await main(page).getByRole('button', { name: 'Extend' }).click();
  await form(page, 'external-extend').getByLabel(/^New expiry/).fill(localDay(10));
  await form(page, 'external-extend').getByLabel(/^Reason/).fill(`Surveyor visit moved ${stamp}`);
  await form(page, 'external-extend').getByRole('button', { name: 'Extend' }).click();
  await expect.poll(async () => (await externalByEmail(page, email))[0]?.expiresOn, { message: 'extension stored (API)' }).toBe(localDay(10));
  await expect(rowWith(page, `Surveyor visit moved ${stamp}`)).toContainText(localDay(10));

  // ---- 5. location Fields and Flags ----
  const label = `Controlled environment ${stamp}`;
  const def = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/config/custom-fields', { appliesTo: 'location_node', assetClassId: null, label, dataKind: 'boolean', choices: null,
    required: false, helpText: null, sortOrder: null, rowVersion: null, note: null });
  expect(def.status, JSON.stringify(def.body)).toBeLessThan(300);
  const loc = await newLocation(page, `Boiler room ${stamp}`);
  await page.goto(`/locations/${loc}`);
  const fieldsCard = main(page).locator('section, .ww-card').filter({ has: page.getByRole('heading', { name: 'Fields', exact: true }) });
  await fieldsCard.getByRole('button', { name: 'Edit fields' }).click();
  const lf = form(page, 'location-fields');
  await lf.getByLabel(label).check().catch(async () => lf.getByLabel(label).selectOption('true'));
  await lf.getByRole('button', { name: /^(Save|Save fields)$/ }).click();
  await expect.poll(async () => {
    const f = await apiJson<{ fields: { label: string; value: string | null }[] }>(page, 'GET', `/api/v1/locations/${loc}/fields`);
    return f.body.fields?.find((x) => x.label === label)?.value;
  }, { message: 'field stored (API)' }).toBe('true');
  await expect(fieldsCard).toContainText(label);
  await expect(fieldsCard).toContainText('Yes');
  const flagsCard = main(page).locator('section, .ww-card').filter({ has: page.getByRole('heading', { name: 'Flags', exact: true }) });
  const restoreHealthcare = await ensureOrgPackOn(page, 'healthcare', HEALTHCARE_NOTICES, `E2E Run 9 R4 location flag ${stamp}`);
  await page.reload(); // the Flags card reads the flag definitions on load: read them again after the switch
  await flagsCard.getByRole('button', { name: 'Set flag' }).click();
  await form(page, 'location-flag').getByLabel(/^Flag/).selectOption(LOCATION_FLAG);
  await form(page, 'location-flag').getByLabel(/^Note/).fill(`Generator B ${stamp}`);
  await form(page, 'location-flag').getByRole('button', { name: /^(Set flag|Save)$/ }).click();
  await expect(flagsCard).toContainText(`Generator B ${stamp}`);
  const detail = await apiJson<{ packFlags: Flag[] }>(page, 'GET', `/api/v1/locations/${loc}`);
  expect((detail.body.packFlags ?? []).map((f) => f.code), 'flag stored (API)').toContain(LOCATION_FLAG);

  await net.check('Run 9 R4 chained path');
  await restoreHealthcare();
});

test('Run 9 R4 negative: an external account 16 days out is refused with the exact sentence and nothing is stored', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  net.allow('POST', /\/api\/v1\/external-accounts$/, [422]);
  const site = await firstSite(page);
  const role = `External Auditor neg ${stamp}`;
  await viewRole(page, role);
  const email = `toolong.${stamp}@state.test`;
  await page.goto('/admin/identity/external-accounts/new');
  const xf = form(page, 'external-account');
  await xf.getByLabel(/^Name/).fill(`Too Long ${stamp}`);
  await xf.getByLabel(/^Email/).fill(email);
  await xf.getByLabel(/^Role/).selectOption({ label: role });
  await xf.getByLabel(site.name).check().catch(async () => xf.getByLabel(/^Sites/).selectOption(site.id));
  await xf.getByLabel(/Corrective action/).check().catch(async () => xf.getByLabel(/^Record types/).selectOption('test_pack_corrective_action'));
  await xf.getByLabel(/^Records from/).fill('2026-01-01'); // r17-date-ok: a fixed date in the past (history), never compared with today
  await xf.getByLabel(/^Records to/).fill(localDay(0));
  await xf.getByLabel(/^Expires on/).fill(localDay(16));
  await xf.getByRole('button', { name: /^(Create|Create account|Save)$/ }).click();
  await expect(main(page)).toContainText(`An external account can last at most 14 days. The latest allowed date is ${localDay(14)}.`);
  expect(await externalByEmail(page, email), 'no account stored (API)').toHaveLength(0);
  await net.check('Run 9 R4 negative external lifetime');
});

test('Run 9 R4 negative: an asset-only flag on a location is refused and no flag is stored @demo', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  net.allow('POST', /\/api\/v1\/locations\/[0-9a-f-]{36}\/flags$/, [422]);
  const restoreHealthcare = await ensureOrgPackOn(page, 'healthcare', HEALTHCARE_NOTICES, `E2E Run 9 R4 negative ${stamp}`);
  const loc = await newLocation(page, `Pump room ${stamp}`);
  await page.goto(`/locations/${loc}`);
  const flagsCard = main(page).locator('section, .ww-card').filter({ has: page.getByRole('heading', { name: 'Flags', exact: true }) });
  await flagsCard.getByRole('button', { name: 'Set flag' }).click();
  const ff = form(page, 'location-flag');
  // life_safety applies to assets; the form may not offer it, then the refusal is checked through the API call the form would make
  const offered = await ff.getByLabel(/^Flag/).locator(`option[value="${ASSET_FLAG}"]`).count();
  if (offered > 0) {
    await ff.getByLabel(/^Flag/).selectOption(ASSET_FLAG);
    await ff.getByRole('button', { name: /^(Set flag|Save)$/ }).click();
    await expect(main(page)).toContainText(/not .*location|applies to assets/i);
  } else {
    const r = await apiWrite<{ code?: string; detail?: string }>(page, 'POST', `/api/v1/locations/${loc}/flags`, { code: ASSET_FLAG, note: null }, uuidV7());
    expect(r.status, JSON.stringify(r.body)).toBe(422);
    expect(JSON.stringify(r.body)).toContain('flag_not_for_location');
  }
  const detail = await apiJson<{ packFlags: Flag[] }>(page, 'GET', `/api/v1/locations/${loc}`);
  expect((detail.body.packFlags ?? []).map((f) => f.code), 'no flag stored (API)').not.toContain(ASSET_FLAG);
  await net.check('Run 9 R4 negative location flag target');
  await restoreHealthcare();
});
