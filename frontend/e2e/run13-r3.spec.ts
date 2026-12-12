import { Browser, Locator, Page, expect, test } from '@playwright/test';
import { ensureSitePackOn } from './support-run9';
import { readFileSync } from 'node:fs';
import { devPassword, freshCode, signIn, stateFile } from './support';
import { apiJson, xsrf } from './support-r2a';
import { pdf } from './support-run5b';
import { firstSite } from './support-r2b';
import { ADMIN, Person, apiWrite, asPerson, invitedPerson, main, opId, watch } from './support-run5a';
import { narrate } from './support-demo';

// Run 13 R3 E2E and runtime validation, demo step 4 "periodic inspection and valid-through" (QA Engineer; the Developer runs it on its stack;
// NOT run by the author). Fleet periodic inspection report (FLT-36 to FLT-39, the valid-through card of FLT-39/FLT-41; spec R3 section 6;
// contract r3_contract.md). Live stack (production build on the static server, /api proxied), seeded organization acme, the Fleet pack (content
// 1.0.4, effective 2026-11-21) loaded and on at the first site (run13-r1 switches it on in the demo project: run it first). No R3 mockup is in
// design/ui-spec (the R3 screens are the generic pack record screens, pack-detail.ts, pack-record-print.ts and the asset Valid through card).
// People: Avery Admin (Administrator; set-up and the refused signer) and the inspector, a Supervisor/Approver at the site invited for this run
// (invitedPerson caches one per role and site for the worker: in the demo project run13-r2 already invited "Sofia Certifier", so she is the
// inspector there; the spec always uses the returned name). Avery gives the inspector the fleet_periodic_inspector role template on the
// role templates screen (a person cannot change their own roles).
// Set-up through the product API with a signed-in session, never SQL: the vehicles (class Vehicle); the template instance only when the role
// templates screen cannot list the person (its person read is GET /users?pageSize=200, disclosed and logged). The inspector's pack record
// rights come from the template alone (F1280). Everything the journey is about is driven through the UI.
//   1. chained happy path (the RV watch-run, @demo):
//      the inspector opens the Periodic inspection report list (New record offered), opens the vehicle's page and starts the report from its
//      "New periodic inspection report" link (F1281: the form shows the vehicle read only, tag and name), fills the inspection date (the site
//      day), Performed by own, herself as Inspector, the carrier and the certification statement, creates it, records four components (all
//      pass) through Add component;
//      BLOCKED PATH: Avery (pack_records.sign, not the recorded inspector) tries Certify (Slot 1): refused in the dialog (409 not_slot_signer)
//      and the API shows no signature, the record open and unlocked;
//      the inspector certifies with her password (and code when asked): Slot 1 signed, Signed and locked, Certified, her printed name in the
//      signatures and in inspector_name_printed (API); Add component is no longer offered and a component added through the API is refused
//      409 (sealed); the vehicle's Valid through card reads "Periodic inspection report, valid through <site day + 12 months>" (and the API);
//      the Summary page opens (Inspection summary, inspection date, valid through, signed by) and the Print page opens (Inspection report).
//   2. FLT-39 (@demo): a report on a second vehicle with Tires failed, certified by the inspector: a work order is linked to the record (Links
//      panel) with a step Tires, the summary is refused ("This page cannot be printed"; API 409 summary_requires_all_pass naming Tires), no
//      valid-through is derived, the validity read lists the type as not_passed (API) and the vehicle's Valid through card reads
//      "Periodic inspection report: not passed (Tires)" (F1282).
// Failed requests (status >= 400 or request failed) are counted per page; deliberate refusals are allow-listed by method, path and status.
// QA findings of the first draft, decided by the Developer (Run 13 R3 close) and now asserted:
//   R3-Q1 -> F1280: the fleet_periodic_inspector template grants pack_records.edit (fleet.pack.json 1.0.4), so the Supervisor/Approver holding
//         the template records components; the spec's custom pack_records.edit role is removed.
//   R3-Q2 -> F1281: the vehicle's page offers "New periodic inspection report" (the class pack data names the type, asset_record_types) to
//         /records/pack/periodic_inspection_report/new?assetId=<vehicle>&siteId=<site>; the form shows the Vehicle read only (tag and name) and
//         sends the id; the spec clicks the link and types no asset id.
//   R3-Q3 -> F1282: the Valid through card draws the validity answer's notPassed items ("<type>: not passed (<failing>)").

test.describe.configure({ mode: 'serial' });
test.use({ actionTimeout: 15_000 }); // a missing element fails in 15 s, never at the 10 minute test timeout

const stamp = Date.now().toString(36);
const STAMP = stamp.toUpperCase();
const TYPE = 'periodic_inspection_report';
const TEMPLATE = 'fleet_periodic_inspector';
const CARRIER = 'Acme Freight Lines';
const FOUR_PASS: [string, 'pass' | 'fail'][] = [['Service brakes', 'pass'], ['Steering', 'pass'], ['Tires', 'pass'], ['Lighting', 'pass']];
const TIRES_FAIL: [string, 'pass' | 'fail'][] = [['Service brakes', 'pass'], ['Steering', 'pass'], ['Tires', 'fail'], ['Lighting', 'pass']];
const LOCKED_CODES = ['record_locked', 'record_sealed_regulated', 'record_partially_signed', 'record_sealed'];
const items = <T>(b: unknown): T[] => (Array.isArray(b) ? (b as T[]) : ((b as { items?: T[] })?.items ?? []));
const form = (page: Page, key: string) => page.locator(`form[data-ww-form="${key}"]`);

type Lookups = { classes: { id: string; label: string; active: boolean }[]; locations: { id: string; path: string; siteId: string; open: boolean }[] };
type Rec = { id: string; status: string; assetId: string | null; lockedAt: string | null; closedAt: string | null; fields: Record<string, string | null> };
type Validity = { items: { recordType: string; validThrough: string }[]; notPassed?: { recordType: string; state: string; failing: string[] }[] };
type Inspector = Person & { id: string };

/** Site-local date (America/Chicago, the seeded site zone) of the clock now. */
function siteToday(): string {
  return new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Chicago', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());
}

/** A yyyy-MM-dd date plus n calendar months, the day clamped to the month's last day (assumed the server's AddMonths rule). */
function plusMonths(iso: string, n: number): string {
  const [y, m, d] = iso.split('-').map(Number);
  const first = new Date(Date.UTC(y, m - 1 + n, 1));
  const last = new Date(Date.UTC(first.getUTCFullYear(), first.getUTCMonth() + 1, 0)).getUTCDate();
  return `${first.getUTCFullYear()}-${String(first.getUTCMonth() + 1).padStart(2, '0')}-${String(Math.min(d, last)).padStart(2, '0')}`;
}

/** A Fleet vehicle (class Vehicle) at the site's first open location, through the product API (the run13-r2 set-up); its id. */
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

async function rec(page: Page, id: string): Promise<Rec> {
  const r = await apiJson<Rec>(page, 'GET', `/api/v1/pack-records/${id}`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

const signaturesOf = async (page: Page, id: string) => items<{ signerName: string; slotNo: number | null }>((await apiJson(page, 'GET', `/api/v1/pack-records/${id}/signatures`)).body);
const entriesOf = async (page: Page, id: string) => items<{ entryKind: string; fields: Record<string, string> }>((await apiJson(page, 'GET', `/api/v1/pack-records/${id}/entries`)).body);
const validity = async (page: Page, assetId: string) => (await apiJson<Validity>(page, 'GET', `/api/v1/assets/${assetId}/validity`)).body;

/**
 * The inspector of this run: a Supervisor/Approver at the site (invited, account set up through the wizard), given the fleet_periodic_inspector
 * template by Avery on the role templates screen (F1280: the template alone carries view, create, edit and sign). Returns the person with the
 * user id; Avery's page is left on the role templates screen.
 */
async function inspectorOf(page: Page, browser: Browser, site: { id: string; name: string }): Promise<Inspector> {
  const person = await invitedPerson(page, browser, 'Supervisor/Approver', stamp, 'Ivan Inspector', [site.id]);
  const s = await asPerson(browser, person);
  const id = (await apiJson<{ user: { id: string } }>(s.page, 'GET', '/api/v1/auth/me')).body.user.id;
  await s.ctx.close();
  const net = watch(page);

  // ---- Avery gives the template on /admin/access/role-templates (Instantiate Periodic inspector) ----
  const tpl = items<{ code: string; instances: { userId: string; siteId: string }[] }>((await apiJson(page, 'GET', '/api/v1/role-templates')).body).find((t) => t.code === TEMPLATE);
  expect(tpl, 'the fleet_periodic_inspector role template (Fleet pack data, on at the site)').toBeTruthy();
  if (tpl!.instances.some((i) => i.userId === id && i.siteId === site.id)) {
    console.log(`template: ${person.name} already holds ${TEMPLATE} at ${site.name} (earlier test of this run)`);
  } else {
    await page.goto('/admin/access/role-templates');
    await expect(page.getByRole('heading', { name: 'Role templates', level: 1 })).toBeVisible();
    const sec = main(page).locator(`section[data-template="${TEMPLATE}"]`);
    await expect(sec).toContainText('pack_records.sign');
    await sec.getByRole('button', { name: 'Instantiate Periodic inspector', exact: true }).click();
    const ri = form(page, 'role-template-instance');
    await expect(ri.locator('#ri-user option').nth(1)).toBeAttached();
    const listed = (await ri.locator('#ri-user option').filter({ hasText: person.name }).count()) > 0;
    if (listed) {
      await ri.locator('#ri-user').selectOption({ label: person.name });
      await ri.locator('#ri-site').selectOption({ label: site.name });
      await ri.locator('#ri-reason').fill(`Periodic inspections of the Fleet vehicles at ${site.name} ${stamp}`);
      await ri.getByRole('button', { name: 'Instantiate', exact: true }).click();
      await expect(main(page).getByText(`Periodic inspector given to ${person.name}.`).first()).toBeVisible();
      await expect(sec).toContainText(person.name);
    } else {
      // the screen's person read is the first 200 active users; on a long-lived database the invited person may be past it (disclosed)
      console.log(`template: ${person.name} is not in the role templates screen's person list (GET /users?pageSize=200); given through the API (set-up)`);
      await page.getByRole('dialog').getByRole('button', { name: 'Cancel' }).click();
      const inst = await apiWrite(page, 'POST', `/api/v1/role-templates/${TEMPLATE}/instances`, { userId: id, siteId: site.id, reason: `E2E Run 13 R3 inspector ${stamp}` }, opId());
      expect(inst.status, JSON.stringify(inst.body)).toBeLessThan(300);
    }
    await net.check('/admin/access/role-templates (Periodic inspector instantiated)');
  }
  // F1280 (was R3-Q1): no custom pack_records.edit role any more; the template grants edit, asserted on /auth/me in the chain
  await inspectorQualification(page, id, person.name);
  return { ...person, id };
}

/**
 * Developer fix after live e2e run R4-1: R4 (FLT-46-AC2, contract item 6) checks the "Periodic vehicle inspector" qualification at the slot
 * signature (default warn: 409 qualification_warning and a reason). The R3 inspector is the qualified signer, so she holds a complete
 * qualification of that type (FLT-44: basis, both ticks, the assessor and the evidence document), saved by Avery through the product API
 * (set-up, multipart "data" + "file"); the unqualified signer is run13-r4 step 5.
 */
async function inspectorQualification(page: Page, userId: string, name: string): Promise<void> {
  const quals = items<{ qualificationTypeId: string; typeName: string; status: string }>((await apiJson(page, 'GET', `/api/v1/users/${userId}/qualifications`)).body);
  if (quals.some((q) => q.typeName === 'Periodic vehicle inspector' && q.status === 'current')) return;
  const type = items<{ id: string; name: string }>((await apiJson(page, 'GET', '/api/v1/qualification-types')).body).find((t) => t.name === 'Periodic vehicle inspector');
  expect(type, 'the Fleet qualification type Periodic vehicle inspector (pack data)').toBeTruthy();
  const data = {
    qualificationTypeId: type!.id, certificateNumber: `E2E-${STAMP}-${userId.slice(-4)}`, issuer: 'Carrier maintenance program', issuedOn: siteToday(), expiresOn: null,
    verified: true, rowVersion: null, scopeKind: null, scopeRefId: null, scopeRevision: null, roleCode: null, assessorUserId: null, endedOn: null,
    basis: { basis: 'training_or_experience', experience_kind: 'carrier_or_provider_maintenance', assessor_name: 'Rene Gautreaux', assessed_on: siteToday() },
    attestations: [
      { code: 'understands_criteria', text: 'Understands the inspection criteria and can identify defective components', ticked: true },
      { code: 'mastered_methods', text: 'Has mastered the methods, procedures, tools and equipment', ticked: true },
    ],
  };
  const res = await page.request.post(`/api/v1/users/${userId}/qualifications`, {
    headers: { ...(await xsrf(page)), 'X-Client-Operation-Id': opId() },
    multipart: { data: JSON.stringify(data), file: { name: 'evidence.pdf', mimeType: 'application/pdf', buffer: pdf(`E2E inspector evidence ${STAMP}`) } },
  });
  expect(res.status(), `the inspector qualification of ${name} (API set-up): ${await res.text()}`).toBe(201);
}

/** Adds one component entry through the record's Add component dialog and waits for its row. */
async function addComponent(p: Page, key: string, result: 'pass' | 'fail'): Promise<void> {
  const sec = main(p).locator('section[data-entry-kind="component"]');
  await sec.getByRole('button', { name: 'Add component', exact: true }).click();
  const f = form(p, 'pack-entry');
  await expect(f).toBeVisible();
  await f.locator('#pe-component_key').fill(key);
  await f.locator('#pe-component_label').fill(key);
  await f.locator('#pe-result').selectOption(result);
  await f.getByRole('button', { name: 'Add', exact: true }).click();
  await expect(f).toBeHidden();
  await expect(sec.locator('tbody tr').filter({ hasText: key }).first()).toContainText(result);
}

/**
 * The inspector creates a periodic report for the vehicle: from the vehicle's page she follows "New periodic inspection report" (F1281) to the
 * new-record form, which names the vehicle read only (tag and name; no asset id is typed), records the components through Add component and
 * returns the record id (still open).
 */
async function newReport(p: Page, site: { id: string; name: string }, insp: Inspector, truck: string, tag: string, title: string, components: [string, 'pass' | 'fail'][]): Promise<string> {
  await p.goto(`/assets/${truck}`);
  await expect(p.getByRole('heading', { level: 1 })).toContainText(tag);
  const start = main(p).locator('#t-pack-records').getByRole('link', { name: 'New periodic inspection report', exact: true });
  await expect(start, 'the vehicle page offers the periodic report (F1281)').toBeVisible();
  await start.click();
  await expect(p).toHaveURL(new RegExp(`/records/pack/${TYPE}/new\\?.*assetId=${truck}`));
  await expect(p.getByRole('heading', { name: 'New record: Periodic inspection report', level: 1 })).toBeVisible();
  const f = form(p, 'pack-record-new');
  // F1281: the Vehicle is shown read only (tag and name), never an input asking for the id
  await expect(f.getByTestId('pack-new-asset')).toContainText('Vehicle');
  await expect(f.locator('#nf-asset')).toHaveText(`${tag} Tractor ${tag}`);
  await expect(f.locator('#nf-vehicle')).toHaveCount(0);
  await f.locator('#nf-title').fill(title);
  await f.locator('#nf-site').selectOption({ label: site.name });
  await f.locator('#nf-inspection_date').fill(siteToday());
  await f.locator('#nf-performed_by_kind').selectOption('own');
  await f.locator('#nf-report_kind').selectOption('full');
  // Inspector (user_ref, shown once Performed by is own): a select of the people of the site and type (GET /pack-records/people)
  const who = f.locator('select#nf-inspector_user');
  await expect(who, 'the Inspector field chooses from the site people (the inspector holds pack_records.create there)').toBeVisible();
  await who.selectOption({ label: insp.name });
  await f.locator('#nf-carrier_name').fill(CARRIER);
  await f.locator('#nf-certification_statement_ack').check();
  await f.getByRole('button', { name: 'Create', exact: true }).click();
  await expect(p).toHaveURL(new RegExp(`/records/pack/${TYPE}/[0-9a-f-]{36}$`));
  const id = p.url().split('/').pop()!;
  await expect(p.getByRole('heading', { name: title, level: 1 })).toBeVisible();
  await expect(main(p).locator('.pk-status')).toContainText('Open');
  const made = await rec(p, id);
  expect(made, 'the report as created through the form (API)').toMatchObject({ status: 'open', assetId: truck, lockedAt: null });
  expect(made.fields, 'the six items as typed (API)').toMatchObject({ inspection_date: siteToday(), inspector_user: insp.id, carrier_name: CARRIER, vehicle: truck });
  for (const [key, result] of components) await addComponent(p, key, result);
  expect((await entriesOf(p, id)).filter((e) => e.entryKind === 'component').map((e) => `${e.fields['component_key']}|${e.fields['result']}`), 'the components (API)')
    .toEqual(components.map(([k, r]) => `${k}|${r}`));
  return id;
}

/** Certify (Slot 1) on the record page: the signing dialog (password; the authenticator code when the policy asks), Sign. Returns the dialog. */
async function certify(p: Page, who: { email: string; password: string }): Promise<Locator> {
  const policy = p.waitForResponse((r) => /\/api\/v1\/pack-records\/[^/]+\/signature-policy/.test(r.url()));
  await main(p).getByRole('button', { name: 'Certify (Slot 1)', exact: true }).click();
  await policy.catch(() => undefined);
  const f = form(p, 'pack-sign');
  await expect(f).toBeVisible();
  await f.locator('#pk-s-password').fill(who.password);
  const code = f.locator('#pk-s-code');
  if (await code.count()) {
    const file = stateFile('acme', who.email);
    await code.fill(await freshCode(p, file, readFileSync(file, 'utf8').trim()));
  }
  await f.getByRole('button', { name: 'Sign', exact: true }).click();
  return f;
}

const shared: { site?: { id: string; name: string }; insp?: Inspector } = {};

// ================================================================================================ 1. chained happy path

test('Run 13 R3 chain: Avery gives the periodic inspector template -> inspector creates the report through the form with four components -> Avery refused as signer -> inspector certifies: locked with her printed name -> vehicle valid through -> summary and print @demo', async ({ page, browser }) => {
  test.setTimeout(600_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const site = await firstSite(page);
  shared.site = site;
  const tag = `P-${STAMP}`;
  const truck = await vehicle(page, site.id, tag);
  const insp = await inspectorOf(page, browser, site);
  shared.insp = insp;
  await net.check('set-up');

  const today = siteToday();
  const validThrough = plusMonths(today, 12);
  const title = `PIR-${STAMP}`;
  const s = await asPerson(browser, insp);
  const ip = s.page;
  try {
    const iw = watch(ip);
    const me = (await apiJson<{ permissions: string[] }>(ip, 'GET', '/api/v1/auth/me')).body.permissions;
    for (const verb of ['pack_records.view', 'pack_records.create', 'pack_records.edit', 'pack_records.sign']) expect(me, `the inspector holds ${verb}`).toContain(verb);

    // ---- 1. the list of the type (New record offered), then the report created through the form and its components ----
    await ip.goto(`/records/pack/${TYPE}`);
    await expect(ip.getByRole('heading', { name: 'Periodic inspection report', level: 1 })).toBeVisible();
    await expect(main(ip).getByRole('link', { name: 'New record', exact: true })).toHaveAttribute('href', `/records/pack/${TYPE}/new`);
    await iw.check(`/records/pack/${TYPE}`);
    const id = await newReport(ip, site, insp, truck, tag, title, FOUR_PASS); // F1281: started from the vehicle's page
    await iw.check(`/assets/${truck} -> /records/pack/${TYPE}/new and the components`);

    // ---- BLOCKED PATH: Avery holds pack_records.sign but is not the recorded inspector: refused, nothing persisted ----
    net.allow('POST', /\/api\/v1\/pack-records\/[^/]+\/signatures$/, [409]); // not_slot_signer
    await page.goto(`/records/pack/${TYPE}/${id}`);
    await expect(page.getByRole('heading', { name: title, level: 1 })).toBeVisible();
    const refused = await certify(page, { email: ADMIN.email, password: devPassword() });
    await expect(refused.getByRole('alert'), 'the refusal is shown in the signing dialog').toBeVisible();
    console.log(`blocked: Avery's Certify (Slot 1) refused: "${(await refused.getByRole('alert').innerText()).trim()}"`);
    await refused.getByRole('button', { name: 'Cancel', exact: true }).click();
    await expect(main(page).getByTestId('pack-locked')).toHaveCount(0);
    expect(await signaturesOf(page, id), 'no signature persisted (API)').toEqual([]);
    expect(await rec(page, id), 'the report stays open and unlocked (API)').toMatchObject({ status: 'open', lockedAt: null });
    await net.check(`/records/pack/${TYPE}/:id (Avery refused as signer)`);

    // ---- 2. the inspector certifies: signed, locked, Certified, her printed name ----
    await ip.reload();
    await expect(ip.getByRole('heading', { name: title, level: 1 })).toBeVisible();
    const dlg = await certify(ip, insp);
    await expect(dlg).toBeHidden();
    await expect(main(ip).getByText('Slot 1 signed.')).toBeVisible();
    await expect(main(ip).getByTestId('pack-locked')).toContainText('Signed and locked');
    await expect(main(ip).locator('.pk-status')).toContainText('Certified');
    await expect(main(ip).getByRole('table', { name: 'Signatures', exact: true })).toContainText(insp.name);
    const printed = main(ip).locator('#pf-inspector_name_printed');
    if (await printed.count()) await expect(printed).toHaveValue(insp.name);
    const signed = await rec(ip, id);
    expect(signed.lockedAt, 'locked (API)').not.toBeNull();
    expect(signed.status, 'certified (API)').toBe('certified');
    expect(signed.fields['inspector_name_printed'], 'the printed name stored (API)').toBe(insp.name);
    expect((await signaturesOf(ip, id)).map((g) => g.signerName), 'one signature, the inspector (API)').toEqual([insp.name]);
    // the signed record is never edited: no Add component, no Save; a component through the API is refused (sealed)
    await expect(main(ip).locator('section[data-entry-kind="component"]').getByRole('button', { name: 'Add component' })).toHaveCount(0);
    await expect(form(ip, 'pack-record').getByRole('button', { name: 'Save', exact: true })).toHaveCount(0);
    const late = await apiWrite<{ code?: string }>(ip, 'POST', `/api/v1/pack-records/${id}/entries`,
      { entryKind: 'component', fields: { component_key: 'Wipers', component_label: 'Wipers', result: 'pass' }, occurredAt: null, refEntryId: null }, opId());
    expect(late.status, `a component after signing is refused: ${JSON.stringify(late.body)}`).toBe(409);
    expect(LOCKED_CODES, `the refusal code ${late.body?.code}`).toContain(late.body?.code);
    expect((await entriesOf(ip, id)).length, 'nothing added after signing (API)').toBe(4);
    await iw.check(`/records/pack/${TYPE}/:id (certified)`);

    // ---- 3. the vehicle shows the valid-through date (Avery on the asset page; API) ----
    const v = await validity(page, truck);
    expect(v.items.find((x) => x.recordType === TYPE)?.validThrough, 'valid through the site day plus 12 months (API)').toBe(validThrough);
    await page.goto(`/assets/${truck}`);
    await expect(page.getByRole('heading', { level: 1 })).toContainText(tag);
    await expect(main(page).locator('#t-validity')).toContainText(`Periodic inspection report, valid through ${validThrough}`);
    // Demo step 4
    await narrate(page, 'Fleet step 4, periodic inspection and valid-through', `The inspector ${insp.name} recorded the periodic inspection of ${tag} with four passed components and certified it; Avery could not sign in her place. The signed report is locked and the vehicle reads valid through ${validThrough}.`);
    await net.check(`/assets/${truck} (valid through)`);

    // ---- 4. the summary and the print pages open from the record ----
    await ip.goto(`/records/pack/${TYPE}/${id}`);
    await main(ip).getByRole('link', { name: 'Summary', exact: true }).click();
    await expect(ip).toHaveURL(new RegExp(`/records/pack/${id}/summary$`));
    const sum = ip.locator('main.ww-print'); // the print page is its own main inside the shell's main (main(page) would match two)
    await expect(sum.locator('h1')).toHaveText('Inspection summary');
    await expect(sum).toContainText(title);
    // Run 15 G4 (disclosed amendment, RG-6): Run 15 R1 (REC-07, pack-record-print.ts) prints one block per signature (its own dl.ww-kv:
    // slot, printed name, meaning, time, level, version) and the record's list keeps "Signed by" only for an answer without signatures;
    // the record facts are read from the record's list, the inspector's printed name from her signature block
    const facts = sum.locator('dl.ww-kv').filter({ hasText: 'Inspection date' });
    await expect(facts).toContainText(today);
    await expect(facts).toContainText(validThrough);
    await expect(sum.getByTestId('print-signature')).toHaveCount(1);
    await expect(sum.getByTestId('print-signature').locator('dl.ww-kv')).toContainText(insp.name);
    await expect(sum).toContainText('Each component listed on this report was inspected and passed on the dates shown.');
    await expect(sum.getByRole('status').filter({ hasText: 'Not signed' })).toHaveCount(0);
    for (const [key] of FOUR_PASS) await expect(sum.locator('table')).toContainText(key);
    expect(await sum.innerText()).not.toMatch(/\bcompliant\b/i);
    await iw.check(`/records/pack/${id}/summary`);
    await sum.getByRole('link', { name: 'Back to the record' }).click();
    await main(ip).getByRole('link', { name: 'Print', exact: true }).click();
    await expect(ip).toHaveURL(new RegExp(`/records/pack/${id}/print$`));
    await expect(ip.locator('main.ww-print h1')).toHaveText('Inspection report');
    // Run 15 G4 (disclosed amendment, RG-6): the record's list, not the REC-07 signature block (two dl.ww-kv on the page)
    await expect(ip.locator('main.ww-print dl.ww-kv').filter({ hasText: 'Inspection date' })).toContainText(today);
    await iw.check(`/records/pack/${id}/print`);
  } finally {
    await s.ctx.close();
  }
});

// ================================================================================================ 2. FLT-39 a failed component opens work

// @demo: runs in the demo project after run13-r1 switched Fleet on at the site (the desktop project runs before it, Fleet still off)
test('Run 13 R3: a report with Tires failed, certified by the inspector, opens a work order with a step Tires, derives no valid-through and refuses the summary (FLT-39, FLT-38-AC2) @demo', async ({ page, browser }) => {
  test.setTimeout(400_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const site = shared.site ?? (await firstSite(page));
  const insp = shared.insp ?? (await inspectorOf(page, browser, site));
  const tag = `P-${STAMP}-F`;
  const truck = await vehicle(page, site.id, tag);
  await net.check('set-up');
  const title = `PIR-${STAMP}-F`;
  const s = await asPerson(browser, insp);
  const ip = s.page;
  let woId = '';
  try {
    const iw = watch(ip);
    const id = await newReport(ip, site, insp, truck, tag, title, TIRES_FAIL);
    await certify(ip, insp);
    await expect(main(ip).getByTestId('pack-locked')).toContainText('Signed and locked');
    const links = items<{ linkKind: string; targetId: string; endedAt: string | null }>((await apiJson(ip, 'GET', `/api/v1/pack-records/${id}/links`)).body)
      .filter((l) => l.linkKind === 'work_order' && !l.endedAt);
    expect(links.length, 'one work order opened for the failed component (per_report, API)').toBe(1);
    woId = links[0].targetId;
    await expect(main(ip).locator('section[aria-labelledby="pl-h"]'), 'the work order is listed in the Links panel').toContainText(woId);
    await iw.check(`/records/pack/${TYPE}/:id (certified with Tires failed)`);

    // the summary is refused while Tires has no passing follow-up; the API names it
    iw.allow('GET', /\/api\/v1\/pack-records\/[^/]+\/summary$/, [409]);
    await main(ip).getByRole('link', { name: 'Summary', exact: true }).click();
    await expect(ip.locator('main.ww-print h1')).toHaveText('This page cannot be printed');
    const refusedSummary = await apiJson<{ code?: string }>(ip, 'GET', `/api/v1/pack-records/${id}/summary`);
    expect(refusedSummary.status).toBe(409);
    expect(refusedSummary.body?.code).toBe('summary_requires_all_pass');
    expect(JSON.stringify(refusedSummary.body), 'the refusal names Tires').toContain('Tires');
    await iw.check(`/records/pack/${id}/summary (refused)`);
  } finally {
    await s.ctx.close();
  }

  // no valid-through derived; the validity read lists the type as not_passed and the card draws it (F1282, was R3-Q3)
  const v = await validity(page, truck);
  expect(v.items.filter((x) => x.recordType === TYPE), 'no valid-through derived (API)').toEqual([]);
  const np = (v.notPassed ?? []).find((x) => x.recordType === TYPE);
  expect(np?.state, 'not_passed (API)').toBe('not_passed');
  expect(np?.failing ?? [], 'failing Tires (API)').toContain('Tires');
  await page.goto(`/assets/${truck}`);
  const card = main(page).locator('#t-validity');
  await expect(card).not.toContainText('Periodic inspection report, valid through');
  // F1282 (FLT-39-AC1): one not-passed line naming the failing components (as the API lists them)
  await expect(card.locator('[data-validity="not-passed"] li').filter({ hasText: 'Periodic inspection report: not passed' }))
    .toHaveText(`Periodic inspection report: not passed (${(np?.failing ?? []).join(', ')})`);
  await expect(card).toContainText('Tires');
  await net.check(`/assets/${truck} (not passed, no valid through)`);

  // the work order carries a step Tires
  await page.goto(`/work-orders/${woId}`);
  await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
  await expect(main(page).locator('section[aria-labelledby="wo-steps-title"]')).toContainText('Tires');
  const st = await apiJson<{ groups: { steps: { label: string }[] }[] }>(page, 'GET', `/api/v1/work-orders/${woId}/steps`);
  expect(st.body.groups.flatMap((g) => g.steps).map((x) => x.label), 'a step Tires (API)').toContain('Tires');
  await net.check(`/work-orders/${woId}`);
});
