import { Browser, BrowserContext, Locator, Page, expect, test } from '@playwright/test';
import { existsSync, readFileSync, writeFileSync } from 'node:fs';
import jsQR from 'jsqr';
import { freshCode, signIn, stateFile, totp } from './support';
import { PHONE, afterChain } from './support-run12';
import { apiJson, xsrf } from './support-r2a';
import { firstSite, fitsWidth, items } from './support-r2b';
import { ADMIN, Person, apiWrite, main, opId, watch } from './support-run5a';

// Run 12 R3 E2E and runtime validation (QA15). Periodic inspection of energy control procedures (SAF-25 to SAF-33): the inspection register
// (Safety sub-nav "Inspections", RPT-16), the New inspection form drawn from the shipped lockout_inspection layout, deviations with a
// corrective work order, the eligible inspectors panel (an excluded procedure user named with the reason), the group acknowledgment of the
// roster (slot 1), certification by an eligible inspector (slot 2) through the signing dialog, the certificate page with its QR target, a
// late acknowledgment after the lock (allow_after_lock), the register after certification, and a frequency marker approved by a person
// other than its creator. Live stack (scripts/dev/stack.ps1, production build on the static server, /api proxied), seeded organization acme,
// shipped pack safety_energy_control loaded at the database reset.
// People (Administrators invited for this run, except Avery): Avery Admin (the coordinator: opens the register, creates the inspection, records
// the deviation and its follow-up, creates the marker), Ada (approves the procedure; roster member who acknowledges after the lock; the
// marker's approver), Ivy (the inspector: holds the inspector qualification through a qualification on another procedure, as the R3
// integration world), Alice and Greg (roster members: authorized on the procedure; Alice is the excluded person who tries to certify).
// pack_records.approve comes only from a role template (S22, F537; no baseline role receives a Run 12 verb): Ada is made Safety Coordinator
// at North Plant through the API (set-up), then Ada makes Avery the Safety Coordinator through /admin/access/role-templates (UI; a later run
// on the same database records it as already held), so Avery is the coordinator and may name an approver (user_ref_requires_verb).
// Set-up through the product API with a signed-in session, never SQL (disclosed): the energy control site override through /admin/packs (UI,
// as R1/R2), the invited people, Ada's Safety Coordinator instance, the procedure (create, header with its six sections and approver, one energy source, one isolation point) and
// its approval by Ada with her password (the first approval starts the inspection clock: the Worker's clock starter creates the first
// inspection task; the register row is polled until it appears), the qualifications (scoped to the procedure revision 1, role authorized, for
// Alice, Greg and Ada; scoped to a second draft procedure for Ivy), all issued on the site-local date of today. The inspection date is the
// site-local wall clock of the machine (= the DB clock, one host) minus 10 minutes, in America/Chicago (the seeded North Plant zone); the next
// due date is the site-local inspection date plus 12 calendar months (S40). Never the weekday.
//   1. chained happy path (the RV watch-run, @demo):
//      the register (Safety sub-nav "Inspections") shows the procedure Never inspected with its next due date and hard maximum;
//      New inspection opens the form with the procedure and site prefilled; the form is filled (date, performed by Ivy, method, deviations found
//      yes; Result left for later) and created (API: fields, open, roster Alice/Greg/Ada);
//      the eligible inspectors panel lists Ivy, and Alice in "Not eligible" with "Authorized on this procedure";
//      a deviation is recorded (category, employee) and a corrective work order follow-up created (API: entry open, work order exists);
//      Alice and Greg acknowledge slot 1 through the dialog;
//      BLOCKED PATH 1: Ivy certifies with Result empty -> 422 required_fields_missing, "Result" named in the list and under the field; API:
//      still open, not locked, no slot 2 signature;
//      Result filled and saved; BLOCKED PATH 2: Alice (a procedure user) certifies -> 403, her refusal shown in the dialog; API: not locked;
//      Ivy certifies -> locked, "Certified"; the certificate page (heading, procedure, revision, inspector, deviations at certification, the QR
//      decoded to the inspection record's URL); Ada acknowledges after the lock ("Reviewed after certification"; API: three slot 1 signatures);
//      the register shows the procedure Current with the last inspection, the next due date, Ivy and the open deviation;
//      a frequency marker created through the generic form naming Avery herself as approver; her approval refused visibly (record creator);
//      the approver changed to Ada and saved; Ada approves -> active (API).
//   The register is read again after the marker: "When used" (event_triggered).
//   2. negative: the New inspection form with a date of inspection in the future is refused and creates nothing (API list).
//   3. route sweep of the new routes (the R6 sweep does not read the lazy safety children).
//   4. @phone (Pixel 7, then 320 px): the certificate page fits the width; the register main content fits.
// Failed requests (status >= 400 or request failed) are counted per page; deliberate refusals are allow-listed by method, path and status.

test.describe.configure({ mode: 'serial' });

// Run 16 R3 (FX16-4): the chain data of the demo project must exist (one precondition and message for the whole file)

const stamp = Date.now().toString(36);
const STAMP = stamp.toUpperCase();
const ZONE = 'America/Chicago'; // the seeded site zone of North Plant
const PACK = 'safety_energy_control';
const INSPECTION = 'lockout_inspection';
const MARKER = 'procedure_inspection_marker';
const REGISTER = 'cmp_lockout_inspections';
const IDENT = `E2E-INSP-${STAMP}`;
const SECTIONS = ['shutdown_steps', 'isolation_steps', 'device_steps', 'stored_energy_steps', 'verification_steps', 'release_steps'];
const form = (page: Page, key: string) => page.locator(`form[data-ww-form="${key}"]`);
/** F750: the generic pack record detail asks for the eligible inspectors of every record; a record without an inspector slot answers 404 (by design). */
const ELIGIBLE = /\/api\/v1\/pack-records\/[^/]+\/eligible-inspectors$/;
const readPassword = (): string => readFileSync(process.env['WW_E2E_PASSWORD_FILE']!, 'utf8').trim();

type RegisterRow = { id: string; siteId: string; procedureIdentifier: string; status: string; lastInspectionDate: string | null; nextDue: string | null; hardMaximumDate: string | null;
  inspector: string | null; openDeviations: number };
type Sig = { slotNo?: number | null; meaning: string; signerName: string; signedAt: string };
type Rec = { id: string; recordTypeCode: string; title: string; status: string; fields: Record<string, unknown>; lockedAt: string | null; rowVersion: number; recordVersion: number; signatures?: Sig[] };
type Entry = { id: string; entryKind: string; seq: number; status: string; fields: Record<string, unknown> };

/** Site-local parts of an instant (America/Chicago). */
function siteParts(at: Date): { date: string; minute: string } {
  const p = Object.fromEntries(new Intl.DateTimeFormat('en-CA', { timeZone: ZONE, year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' })
    .formatToParts(at).map((x) => [x.type, x.value]));
  return { date: `${p['year']}-${p['month']}-${p['day']}`, minute: `${p['year']}-${p['month']}-${p['day']}T${p['hour']}:${p['minute']}` };
}

/** A site-local date plus 12 calendar months, clamped to the month's last day (S40, InspectionClockRules.DueFrom). */
function plus12Months(date: string): string {
  const [y, m, d] = date.split('-').map(Number);
  const last = new Date(Date.UTC(y + 1, m, 0)).getUTCDate();
  return `${y + 1}-${String(m).padStart(2, '0')}-${String(Math.min(d, last)).padStart(2, '0')}`;
}

const rec = async (page: Page, id: string) => (await apiJson<Rec>(page, 'GET', `/api/v1/pack-records/${id}`)).body;
const entries = async (page: Page, id: string) => items<Entry>((await apiJson(page, 'GET', `/api/v1/pack-records/${id}/entries`)).body);
const sigs = async (page: Page, id: string) => items<Sig>((await apiJson(page, 'GET', `/api/v1/pack-records/${id}/signatures`)).body);
const register = async (page: Page, siteId: string) => items<RegisterRow>((await apiJson<{ rows: RegisterRow[] }>(page, 'GET', `/api/v1/reports/compliance/${REGISTER}?siteId=${siteId}`)).body?.rows ?? []);
const recordsOf = async (page: Page, type: string) => items<{ id: string; title: string }>((await apiJson(page, 'GET', `/api/v1/pack-records?type=${type}&pageSize=200`)).body);

async function patch<T>(page: Page, url: string, data: unknown): Promise<{ status: number; body: T }> {
  const res = await page.request.fetch(url, { method: 'PATCH', data, headers: await xsrf(page) });
  const text = await res.text();
  return { status: res.status(), body: (text ? JSON.parse(text) : null) as T };
}

/**
 * An Administrator invited for this run (one per first name; support-run5a.invitedPerson keeps one person per role, and this chain needs
 * four Administrators): invited through the API, account set up through the invitation wizard, the authenticator key kept in the state file.
 */
async function invite(admin: Page, browser: Browser, first: string): Promise<Person> {
  const role = items<{ id: string; name: string }>((await apiJson(admin, 'GET', '/api/v1/roles')).body).find((r) => r.name === 'Administrator');
  expect(role, 'the baseline role Administrator').toBeTruthy();
  const email = `e2e.r12r3.${first.toLowerCase()}.${stamp}@acme.test`;
  const name = `${first} ${stamp}`;
  const password = `E2e-${stamp}-R12r3-${first}-Ok`;
  const inv = await apiJson<{ acceptPath: string }>(admin, 'POST', '/api/v1/users', {
    fullName: name, email, employeeNumber: null, roleId: role!.id, allSites: true, siteIds: [], reason: `E2E Run 12 R3 ${first}`, primarySiteId: null,
  });
  expect(inv.status, JSON.stringify(inv.body)).toBe(201);
  const guest = await browser.newContext({ baseURL: test.info().project.use.baseURL });
  const g = await guest.newPage();
  await g.goto(inv.body.acceptPath);
  await expect(g.getByRole('heading', { name: 'Set up your account', level: 1 })).toBeVisible();
  await g.getByLabel(/^Full name/).fill(name);
  await g.getByLabel(/^New password/).fill(password);
  await g.getByLabel(/^Confirm new password/).fill(password);
  await g.locator('.wz-frame, .ww-formfoot').getByRole('button', { name: 'Next', exact: true }).first().click();
  const manual = (await g.getByTestId('manual-key').textContent())!.trim();
  const file = stateFile('acme', email);
  writeFileSync(file, manual);
  const step = Math.floor(Date.now() / 30000);
  writeFileSync(`${file}.step`, String(step)); // the next sign-in waits for a fresh step (support.freshCode)
  await g.getByLabel('Verification code').fill(totp(manual, step));
  await g.getByRole('button', { name: 'Verify code' }).click();
  await expect(g.getByTestId('recovery-codes').locator('li')).toHaveCount(10);
  await guest.close();
  expect(existsSync(file)).toBe(true);
  return { email, name, password };
}

async function userIdOf(page: Page, fullName: string): Promise<string> {
  const u = items<{ id: string; fullName: string }>((await apiJson(page, 'GET', '/api/v1/users?pageSize=200')).body).find((x) => x.fullName === fullName);
  expect(u, fullName).toBeTruthy();
  return u!.id;
}

async function signedIn(browser: Browser, who: { email: string; name: string; password?: string }): Promise<{ ctx: BrowserContext; page: Page }> {
  const ctx = await browser.newContext({ baseURL: test.info().project.use.baseURL });
  const page = await ctx.newPage();
  await signIn(page, 'acme', who.email, who.name, who.password);
  return { ctx, page };
}

/** Switches the energy control pack on at the site through /admin/packs (the applicability notice confirmed when asked); "already" when on. */
async function switchOnAt(page: Page, net: ReturnType<typeof watch>, siteName: string): Promise<'now' | 'already'> {
  await page.goto('/admin/packs');
  await expect(page.getByRole('heading', { name: 'Pack switches', level: 1 })).toBeVisible();
  const card = main(page).locator(`section[data-pack="${PACK}"]`);
  const row = card.locator('tbody tr').filter({ hasText: siteName });
  await expect(row).toBeVisible();
  const setOn = row.getByRole('button', { name: 'Set site override on' });
  if (!(await setOn.count())) return 'already';
  net.allow('POST', /\/api\/v1\/packs\/[^/]+\/switch$/, [422]); // notice_confirmation_required: the notice dialog is shown, then the switch is resent
  await setOn.click();
  await page.getByRole('dialog').getByLabel(/^Reason for change/).fill(`E2E Run 12 R3 energy control at ${siteName} ${stamp}`);
  await page.getByRole('dialog').getByRole('button', { name: 'Set site override on' }).click();
  const notice = page.getByRole('dialog').filter({ hasText: 'Confirm the applicability notice' });
  const active = row.getByText('Active', { exact: true });
  await expect(notice.or(active)).toBeVisible();
  if (await notice.isVisible()) await notice.getByRole('button', { name: 'I have read the notice' }).click();
  await expect(active).toBeVisible();
  return 'now';
}

/** The approved procedure (API set-up): created and completed by Avery, revision 1 approved by Ada with her password. */
async function approvedProcedure(page: Page, approver: { page: Page; id: string; password: string }, siteId: string): Promise<string> {
  const made = await apiWrite<{ id: string; headerRecordId: string }>(page, 'POST', '/api/v1/procedures',
    { title: `${IDENT} press lockout`, identifier: IDENT, kind: 'energy_control_procedure', form: 'structured', siteId, intendedUse: `Hydraulic press service ${stamp}` }, opId());
  expect(made.status, `create the procedure: ${JSON.stringify(made.body)}`).toBe(201);
  const header = made.body.headerRecordId;
  const f: Record<string, string> = { identifier: IDENT, intended_use: `Hydraulic press service ${stamp}`, equipment_covered: 'Hydraulic press, bay 3', form: 'structured', approver: approver.id };
  for (const s of SECTIONS) f[s] = `${s} written by the site safety person (E2E synthetic) ${stamp}`;
  const h = await patch(page, `/api/v1/pack-records/${header}`, { fields: f, rowVersion: (await rec(page, header)).rowVersion });
  expect(h.status, `the header and its sections: ${JSON.stringify(h.body)}`).toBe(200);
  const es = await apiWrite(page, 'POST', `/api/v1/pack-records/${header}/entries`, { entryKind: 'energy_source', fields: { energy_type: 'hydraulic', magnitude: '2000 psi' }, occurredAt: null, refEntryId: null }, opId());
  expect(es.status, JSON.stringify(es.body)).toBe(201);
  const ip = await apiWrite(page, 'POST', `/api/v1/pack-records/${header}/entries`, {
    entryKind: 'isolation_point', fields: { code: `IP-${STAMP}`, energy_type: 'electrical', location_text: 'Disconnect DS-4, east wall', device: 'Fused disconnect', lock_capability: 'lockable' },
    occurredAt: null, refEntryId: null,
  }, opId());
  expect(ip.status, JSON.stringify(ip.body)).toBe(201);
  const ok = await apiWrite(approver.page, 'POST', `/api/v1/documents/${made.body.id}/revisions/1/approve`,
    { meaning: 'approved', password: approver.password, credential: approver.password, noRetraining: null }, opId());
  expect(ok.status, `Ada approves revision 1: ${JSON.stringify(ok.body)}`).toBe(200);
  return made.body.id;
}

/** A qualification of the shipped type "Energy control authorized employee", role authorized, scoped to revision 1 of a procedure (API set-up). */
async function scopedQualification(page: Page, typeId: string, userId: string, docId: string, issued: string): Promise<void> {
  const q = await apiWrite(page, 'POST', `/api/v1/users/${userId}/qualifications`, {
    qualificationTypeId: typeId, certificateNumber: `E2E-${STAMP}-${userId.slice(-4)}`, issuer: 'Site training', issuedOn: issued, expiresOn: null, verified: true, rowVersion: null,
    scopeKind: 'document', scopeRefId: docId, scopeRevision: 1, roleCode: 'authorized', basis: null, attestations: null, assessorUserId: null, endedOn: null,
  }, opId());
  expect(q.status, `scoped qualification (API set-up): ${JSON.stringify(q.body)}`).toBeLessThan(300);
}

/**
 * Signs a slot through the detail page: the slot's button (named by its meaning: Acknowledge, Certify, Approve), the signing dialog (password;
 * the authenticator code when the policy asks for it), Sign. Returns the dialog (the caller asserts the outcome).
 */
async function slotDialog(page: Page, action: string, slotNo: number, who: { email: string; password: string }): Promise<Locator> {
  const policy = page.waitForResponse((r) => /\/api\/v1\/pack-records\/[^/]+\/signature-policy/.test(r.url()));
  await main(page).getByRole('button', { name: `${action} (Slot ${slotNo})` }).click();
  await policy.catch(() => undefined);
  const f = form(page, 'pack-sign');
  await expect(f).toBeVisible();
  await f.getByLabel(/^Password/).fill(who.password);
  const code = f.getByLabel(/^Authenticator code/);
  if (await code.count()) {
    const file = stateFile('acme', who.email);
    await code.fill(await freshCode(page, file, readFileSync(file, 'utf8').trim()));
  }
  await f.getByRole('button', { name: 'Sign', exact: true }).click();
  return f;
}

async function signOk(page: Page, action: string, slotNo: number, who: { email: string; password: string }): Promise<void> {
  await slotDialog(page, action, slotNo, who);
  await expect(main(page).getByRole('status').filter({ hasText: `Slot ${slotNo} signed.` })).toBeVisible();
}

/** The text a WoQr svg encodes: its modules (path "M x y h1v1h-1z") drawn at 8 px per module, decoded with jsQR. */
async function qrText(svg: Locator): Promise<string | null> {
  const { d, size } = await svg.evaluate((el) => ({ d: el.querySelector('path')?.getAttribute('d') ?? '', size: Number((el.getAttribute('viewBox') ?? '0 0 0 0').split(' ')[2]) }));
  const scale = 8;
  const quiet = 4;
  const w = (size + quiet * 2) * scale;
  const px = new Uint8ClampedArray(w * w * 4).fill(255);
  for (const m of d.matchAll(/M(\d+) (\d+)h1v1h-1z/g)) {
    const x0 = (Number(m[1]) + quiet) * scale;
    const y0 = (Number(m[2]) + quiet) * scale;
    for (let y = y0; y < y0 + scale; y++) for (let x = x0; x < x0 + scale; x++) { const i = (y * w + x) * 4; px[i] = px[i + 1] = px[i + 2] = 0; }
  }
  return jsQR(px, w, w)?.data ?? null;
}

// ================================================================================================ 1. chained happy path

test('Run 12 R3 chain: register (never inspected) -> New inspection through the form -> eligible inspectors with an excluded procedure user -> deviation and corrective work order -> roster acknowledgments -> certify refused with Result empty -> certify refused for a procedure user -> certified by the inspector -> certificate with QR -> late acknowledgment -> register current -> marker self-approval refused, approved by another person @demo', async ({ page, browser }) => {
  test.setTimeout(1_200_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const site = await firstSite(page);
  const switched = await switchOnAt(page, net, site.name);
  console.log(`pack switch ${PACK} at ${site.name}: ${switched}`);
  await net.check(`/admin/packs (${switched})`);

  // ---- set-up (API): people, the approved procedure, qualifications ----
  const ada = await invite(page, browser, 'Ada');
  const ivy = await invite(page, browser, 'Ivy');
  const alice = await invite(page, browser, 'Alice');
  const greg = await invite(page, browser, 'Greg');
  const [adaId, ivyId, aliceId, gregId] = [await userIdOf(page, ada.name), await userIdOf(page, ivy.name), await userIdOf(page, alice.name), await userIdOf(page, greg.name)];
  // pack_records.approve comes only from a role template (S22, F537: no baseline role receives a Run 12 verb): Ada is made Safety
  // Coordinator at the site through the API (set-up); Ada then makes Avery the Safety Coordinator through the role templates screen
  // (role templates refuse an instance for oneself)
  const adaCoord = await apiWrite<unknown>(page, 'POST', '/api/v1/role-templates/safety_coordinator/instances',
    { userId: adaId, siteId: site.id, reason: `E2E Run 12 R3 coordinator ${stamp}` }, opId());
  expect(adaCoord.status, `Safety Coordinator for Ada (API set-up): ${JSON.stringify(adaCoord.body)}`).toBeLessThan(300);
  const adaS = await signedIn(browser, ada);
  const adaNet = watch(adaS.page);
  await adaS.page.goto('/admin/access/role-templates');
  await expect(adaS.page.getByRole('heading', { name: 'Role templates', level: 1 })).toBeVisible();
  const sc = main(adaS.page).locator('section[data-template="safety_coordinator"]');
  await expect(sc).toBeVisible();
  const averyHolds = sc.locator('tbody tr').filter({ hasText: ADMIN.name }).filter({ hasText: site.name });
  if (await averyHolds.count()) {
    console.log('Safety Coordinator for Avery at the site: already (earlier run on this database)');
  } else {
    await sc.getByRole('button', { name: 'Instantiate Safety Coordinator' }).click();
    const ri = form(adaS.page, 'role-template-instance');
    await ri.getByLabel(/^Person/).selectOption({ label: ADMIN.name });
    await ri.getByLabel(/^Site/).selectOption({ label: site.name });
    await ri.getByLabel(/^Reason/).fill(`Safety coordinator of ${site.name} ${stamp}`);
    await ri.getByRole('button', { name: 'Instantiate' }).click();
    await expect(main(adaS.page).getByText(`Safety Coordinator given to ${ADMIN.name}.`)).toBeVisible();
    await expect(sc.locator('tbody tr').filter({ hasText: ADMIN.name })).toContainText(`Safety coordinator of ${site.name} ${stamp}`);
  }
  await adaNet.check('/admin/access/role-templates as Ada (Safety Coordinator for Avery)');
  await page.reload(); // Avery's session reads her new grants
  const docId = await approvedProcedure(page, { page: adaS.page, id: adaId, password: ada.password }, site.id);
  const today = siteParts(new Date()).date;
  const type = items<{ id: string; name: string }>((await apiJson(page, 'GET', '/api/v1/qualification-types')).body).find((t) => t.name === 'Energy control authorized employee');
  expect(type, 'the shipped qualification type (provisioned at switch-on)').toBeTruthy();
  for (const u of [aliceId, gregId, adaId]) await scopedQualification(page, type!.id, u, docId, today);
  const other = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/procedures',
    { title: `${IDENT}-B other procedure`, identifier: `${IDENT}-B`, kind: 'energy_control_procedure', form: 'structured', siteId: site.id, intendedUse: 'Compressor service' }, opId());
  expect(other.status, JSON.stringify(other.body)).toBe(201);
  await scopedQualification(page, type!.id, ivyId, other.body.id, today); // the inspector qualification without using this procedure (R3 world: Bao)
  // the first approval starts the inspection clock (the Worker's clock starter): the register row appears
  await expect.poll(async () => (await register(page, site.id)).find((r) => r.id === docId)?.status ?? 'absent',
    { message: 'register row of the procedure (API, after the clock starter)', timeout: 180_000, intervals: [3_000] }).toBe('never_inspected');
  const before = (await register(page, site.id)).find((r) => r.id === docId)!;
  expect(`${before.nextDue}|${before.hardMaximumDate}|${before.lastInspectionDate}`, 'due 12 months from the approval date (API)').toBe(`${plus12Months(today)}|${plus12Months(today)}|null`);

  // ---- 1. the register through the Safety sub-nav ----
  await page.goto('/safety/procedures');
  await expect(page.getByRole('heading', { name: 'Procedures', level: 1 })).toBeVisible();
  await main(page).getByRole('navigation', { name: 'Safety screens' }).getByRole('link', { name: 'Inspections', exact: true }).click();
  await expect(page).toHaveURL(/\/safety\/inspections$/);
  await expect(page.getByRole('heading', { name: 'Inspections', level: 1 })).toBeVisible();
  await main(page).getByLabel(/^Site/).selectOption({ label: site.name });
  const regRow = main(page).locator(`tr[data-ww-register="${docId}"]`);
  await expect(regRow).toContainText(IDENT);
  await expect(regRow).toContainText('Never inspected');
  await expect(regRow).toContainText(plus12Months(today));
  await net.check('/safety/inspections (never inspected)');

  // ---- 2. New inspection: the form drawn from the layout, the procedure and the site prefilled ----
  await regRow.getByRole('link', { name: `New inspection of ${IDENT}` }).click();
  await expect(page).toHaveURL(new RegExp(`/records/pack/${INSPECTION}/new\\?`));
  await expect(page.getByRole('heading', { name: 'New record: Lockout inspection (periodic)', level: 1 })).toBeVisible();
  const nf = form(page, 'pack-record-new');
  await expect(nf.getByLabel(/^Title/)).toHaveValue(`Inspection of ${IDENT}`);
  await expect(nf.locator('#nf-procedure')).toHaveValue(docId);
  await expect(nf.getByLabel(/^Site/)).toHaveValue(site.id);
  const occurred = siteParts(new Date(Date.now() - 10 * 60_000)).minute;
  await nf.getByLabel(/^Date of inspection/).fill(occurred);
  await expect(nf.getByText(`Time in the site time zone (${ZONE}).`)).toBeVisible();
  await expect(nf.locator('#nf-performed_by option').filter({ hasText: ivy.name })).toHaveCount(1);
  await nf.getByLabel(/^Performed by/).selectOption({ label: ivy.name });
  await expect(nf.getByLabel(/^Method used/)).toBeVisible();
  await expect(nf.locator('label[for="nf-method"]')).toContainText('Needed to certify');
  await nf.getByLabel(/^Method used/).selectOption('demonstration');
  await nf.getByLabel(/^Deviations found/).selectOption('yes');
  await nf.getByRole('button', { name: 'Create', exact: true }).click();
  await expect(page).toHaveURL(new RegExp(`/records/pack/${INSPECTION}/[0-9a-f-]{36}$`));
  const inspId = page.url().split('/').pop()!;
  await expect(page.getByRole('heading', { level: 1, name: `Inspection of ${IDENT}` })).toBeVisible();
  const made = await rec(page, inspId);
  expect(`${made.status}|${made.fields['procedure']}|${made.fields['performed_by']}|${made.fields['method']}|${made.fields['deviations_found']}|${made.fields['result'] ?? null}|${made.lockedAt}`,
    'inspection stored: open, procedure, Ivy, method, deviations yes, no result, not locked (API)').toBe(`open|${docId}|${ivyId}|demonstration|yes|null|null`);
  console.log(`occurred_at typed ${occurred} (site wall clock) stored ${made.fields['occurred_at']}`);
  await net.check('/records/pack/lockout_inspection/new (created)');

  // ---- 3. the eligible inspectors panel: Ivy eligible; Alice excluded with the reason (Avery edits) ----
  const panel = main(page).getByTestId('pack-inspectors');
  await expect(panel.getByRole('list', { name: 'People who may be the inspector on the inspection date' })).toContainText(ivy.name);
  const excludedRow = panel.getByTestId('pack-inspectors-excluded').locator('tbody tr').filter({ hasText: alice.name });
  await expect(excludedRow).toContainText('Authorized on this procedure');
  const el = (await apiJson<{ items: { userId: string }[]; excluded: { userId: string; reasonSet: string }[] | null }>(page, 'GET', `/api/v1/pack-records/${inspId}/eligible-inspectors`)).body;
  expect(`${el.items.some((x) => x.userId === ivyId)}|${el.items.some((x) => x.userId === aliceId)}|${el.excluded?.find((x) => x.userId === aliceId)?.reasonSet}`,
    'Ivy eligible; Alice excluded as an authorized employee (API)').toBe('true|false|authorized_employee');
  // the slot 1 roster seeded at create from the qualifications scoped to the procedure
  const roster = main(page).locator('table[aria-label="People asked to acknowledge"]');
  for (const p of [alice, greg, ada]) await expect(roster.locator('tbody tr').filter({ hasText: p.name })).toContainText('Pending');

  // ---- 4. a deviation and its corrective work order ----
  const dev = main(page).getByTestId('pack-deviations');
  await dev.getByRole('button', { name: 'Record deviation' }).click();
  const df = form(page, 'pack-deviation');
  const devText = `Shutdown step skipped at the press ${stamp}`;
  await df.getByLabel(/^Description/).fill(devText);
  await df.getByLabel(/^Category/).selectOption({ label: 'Procedure inadequacy' });
  await df.getByLabel(/^Employee/).selectOption({ label: greg.name });
  await df.getByRole('button', { name: 'Record deviation' }).click();
  await expect(dev.getByRole('status').filter({ hasText: 'Deviation recorded.' })).toBeVisible();
  const devRow = dev.locator('tbody tr').filter({ hasText: devText });
  await expect(devRow).toContainText('Procedure inadequacy');
  await expect(devRow).toContainText(greg.name);
  await expect(devRow).toContainText('Open');
  await devRow.getByRole('button', { name: 'Follow-up for deviation 1' }).click();
  const ff = form(page, 'pack-deviation-follow');
  await ff.getByLabel(/^Follow-up/).selectOption({ label: 'Corrective work order' });
  await ff.getByRole('button', { name: 'Follow-up', exact: true }).click();
  await expect(dev.getByRole('status').filter({ hasText: 'Corrective work order created.' })).toBeVisible();
  const woLink = dev.getByRole('link', { name: 'Open the work order' });
  await expect(woLink).toBeVisible();
  const woId = ((await woLink.getAttribute('href')) ?? '').split('/').pop()!;
  const devs = (await entries(page, inspId)).filter((e) => e.entryKind === 'deviation');
  expect(devs.map((e) => `${e.status}|${e.fields['description']}|${e.fields['category']}|${e.fields['employee']}`), 'deviation stored open (API)')
    .toEqual([`open|${devText}|procedure_inadequacy|${gregId}`]);
  const wo = await apiJson<{ id: string; title: string }>(page, 'GET', `/api/v1/work-orders/${woId}`);
  expect(wo.status, 'the corrective work order exists (API)').toBe(200);
  console.log(`corrective work order: ${wo.body.title}`);
  await net.check('/records/pack/lockout_inspection/:id (eligible inspectors, deviation, follow-up)');

  // ---- 5. group acknowledgment: Alice and Greg (slot 1 roster) ----
  const aliceS = await signedIn(browser, alice);
  const aliceNet = watch(aliceS.page);
  await aliceS.page.goto(`/records/pack/${INSPECTION}/${inspId}`);
  await expect(aliceS.page.getByRole('heading', { level: 1, name: `Inspection of ${IDENT}` })).toBeVisible();
  await signOk(aliceS.page, 'Acknowledge', 1, alice);
  await aliceNet.check('/records/pack/lockout_inspection/:id as Alice (acknowledged)');
  const gregS = await signedIn(browser, greg);
  const gregNet = watch(gregS.page);
  await gregS.page.goto(`/records/pack/${INSPECTION}/${inspId}`);
  await signOk(gregS.page, 'Acknowledge', 1, greg);
  const gregRoster = main(gregS.page).locator('table[aria-label="People asked to acknowledge"]').locator('tbody tr');
  await expect(gregRoster.filter({ hasText: alice.name })).toContainText('Signed');
  await expect(gregRoster.filter({ hasText: greg.name })).toContainText('Signed');
  await expect(gregRoster.filter({ hasText: ada.name })).toContainText('Pending');
  await gregNet.check('/records/pack/lockout_inspection/:id as Greg (acknowledged)');
  await gregS.ctx.close();
  expect((await sigs(page, inspId)).filter((s) => s.slotNo === 1).length, 'two slot 1 acknowledgments (API)').toBe(2);

  // ---- 6. BLOCKED PATH 1: Ivy certifies with Result empty; Result named; nothing locked ----
  const ivyS = await signedIn(browser, ivy);
  const ivyNet = watch(ivyS.page);
  ivyNet.allow('POST', new RegExp(`/api/v1/pack-records/${inspId}/signatures$`), [422]);
  await ivyS.page.goto(`/records/pack/${INSPECTION}/${inspId}`);
  await slotDialog(ivyS.page, 'Certify', 2, ivy);
  const missing = main(ivyS.page).getByTestId('pack-certify-missing');
  await expect(missing).toContainText('Complete these before certifying');
  await expect(missing.getByRole('listitem')).toHaveText(['Result']);
  const pr = form(ivyS.page, 'pack-record');
  await expect(pr.getByLabel(/^Result/)).toHaveAttribute('aria-invalid', 'true');
  await expect(pr.getByText('Needed to certify.')).toBeVisible();
  const blocked = await rec(page, inspId);
  expect(`${blocked.status}|${blocked.lockedAt}|${(await sigs(page, inspId)).filter((s) => s.slotNo === 2).length}`, 'nothing persisted: open, not locked, no slot 2 signature (API)')
    .toBe('open|null|0');
  await ivyNet.check('/records/pack/lockout_inspection/:id as Ivy (certify refused: Result empty, one allow-listed 422)');

  // the Result filled and saved
  await pr.getByLabel(/^Result/).selectOption('deviations_found');
  await pr.getByRole('button', { name: 'Save', exact: true }).click();
  await expect.poll(async () => (await rec(page, inspId)).fields['result'], { message: 'Result stored (API)' }).toBe('deviations_found');
  await expect(main(ivyS.page).getByTestId('pack-certify-missing')).toHaveCount(0);
  await ivyNet.check('/records/pack/lockout_inspection/:id as Ivy (Result saved)');

  // ---- 7. BLOCKED PATH 2: Alice, a procedure user, tries to certify ----
  aliceNet.allow('POST', new RegExp(`/api/v1/pack-records/${inspId}/signatures$`), [403]);
  await aliceS.page.reload();
  await expect(aliceS.page.getByRole('heading', { level: 1, name: `Inspection of ${IDENT}` })).toBeVisible();
  const af = await slotDialog(aliceS.page, 'Certify', 2, alice);
  const refusal = af.getByRole('alert');
  await expect(refusal).toContainText('You are authorized on this procedure and cannot sign this inspection.');
  console.log(`procedure user refusal: ${await refusal.textContent()}`);
  await af.getByRole('button', { name: 'Cancel' }).click();
  const still = await rec(page, inspId);
  expect(`${still.status}|${still.lockedAt}|${(await sigs(page, inspId)).filter((s) => s.slotNo === 2).length}`, 'refused: open, not locked, no slot 2 signature (API)').toBe('open|null|0');
  await aliceNet.check('/records/pack/lockout_inspection/:id as Alice (certify refused: procedure user, one allow-listed 403)');
  await aliceS.ctx.close();

  // ---- 8. Ivy certifies: locked ----
  await ivyS.page.reload();
  await signOk(ivyS.page, 'Certify', 2, ivy);
  await expect(main(ivyS.page).getByTestId('pack-locked')).toContainText('Signed and locked');
  await expect(main(ivyS.page).locator('.pk-status')).toContainText('Certified');
  const locked = await rec(page, inspId);
  expect(`${locked.status}|${locked.lockedAt !== null}`, 'certified: status locked, lockedAt set (API)').toBe('locked|true');
  const sig2 = (await sigs(page, inspId)).find((s) => s.slotNo === 2);
  expect(`${sig2?.meaning}|${sig2?.signerName}`, 'slot 2 certified by Ivy (API)').toBe(`certified|${ivy.name}`);
  await ivyNet.check('/records/pack/lockout_inspection/:id as Ivy (certified)');

  // ---- 9. the certificate page with its QR target ----
  await main(ivyS.page).getByRole('link', { name: 'Open the certificate' }).click();
  await expect(ivyS.page).toHaveURL(new RegExp(`/safety/inspections/${inspId}/certificate$`));
  await expect(ivyS.page.getByRole('heading', { name: 'Inspection certificate', level: 1 })).toBeVisible();
  const cm = main(ivyS.page);
  await expect(cm.locator('.ww-sub').first()).toContainText(IDENT);
  await expect(cm.locator('.ww-sub').first()).toContainText('1');
  const kv = (dt: string) => cm.locator('dt').filter({ hasText: new RegExp(`^${dt}$`) }).locator('xpath=following-sibling::dd[1]');
  await expect(kv('Performed by')).toHaveText(ivy.name);
  await expect(kv('Method used')).toHaveText('Demonstration');
  await expect(kv('Result')).toHaveText('Deviations found');
  await expect(kv('Open deviations at certification')).toHaveText('1');
  await expect(kv('Certified by')).toHaveText(ivy.name);
  await expect(kv('Employees reviewed')).toContainText(alice.name);
  await expect(kv('Employees reviewed')).toContainText(greg.name);
  await expect(kv('Employees reviewed')).toContainText('1 still to acknowledge');
  const qr = cm.getByRole('img', { name: `QR code for ${IDENT}` });
  await expect(qr).toBeVisible();
  const target = await qrText(qr);
  const origin = new URL(ivyS.page.url()).origin;
  expect(target, 'the QR opens the inspection record').toBe(`${origin}/records/pack/${INSPECTION}/${inspId}`);
  await expect(cm.getByText('It does not state that the procedure or the site meets any rule.')).toBeVisible();
  await ivyNet.check('/safety/inspections/:id/certificate');
  await ivyS.ctx.close();

  // ---- 10. late acknowledgment after the lock (allow_after_lock): Ada ----
  await adaS.page.goto(`/records/pack/${INSPECTION}/${inspId}`);
  await expect(main(adaS.page).getByTestId('pack-locked')).toBeVisible();
  await signOk(adaS.page, 'Acknowledge', 1, ada);
  const adaRoster = main(adaS.page).locator('table[aria-label="People asked to acknowledge"]').locator('tbody tr').filter({ hasText: ada.name });
  await expect(adaRoster).toContainText('Reviewed after certification');
  await expect(main(adaS.page).getByTestId('pack-locked')).toBeVisible();
  const after = await rec(page, inspId);
  expect(`${after.status}|${(await sigs(page, inspId)).filter((s) => s.slotNo === 1).length}`, 'still locked; three slot 1 acknowledgments (API)').toBe('locked|3');
  await adaNet.check('/records/pack/lockout_inspection/:id as Ada (acknowledged after the lock)');

  // ---- 11. the register: current, last inspection, next due, inspector, open deviation ----
  const inspectedOn = occurred.slice(0, 10);
  await page.goto('/safety/inspections');
  await main(page).getByLabel(/^Site/).selectOption({ label: site.name });
  const reg2 = main(page).locator(`tr[data-ww-register="${docId}"]`);
  await expect(reg2).toContainText('Current');
  await expect(reg2).toContainText(inspectedOn);
  await expect(reg2).toContainText(plus12Months(inspectedOn));
  await expect(reg2).toContainText(ivy.name);
  const r2 = (await register(page, site.id)).find((r) => r.id === docId)!;
  expect(`${r2.status}|${r2.lastInspectionDate}|${r2.nextDue}|${r2.inspector}|${r2.openDeviations}`, 'register after certification (API)')
    .toBe(`current|${inspectedOn}|${plus12Months(inspectedOn)}|${ivy.name}|1`);
  await expect(reg2.locator('td').nth(6)).toHaveText('1');
  await net.check('/safety/inspections (current)');

  // ---- 12. a frequency marker: Avery names herself approver; her approval refused; Ada approves ----
  // F750 (by design): the generic detail asks GET /pack-records/{id}/eligible-inspectors and a record without an inspector slot answers 404
  // (the panel is hidden); allow-listed and counted on the marker pages (recorded as a QA observation)
  net.allow('GET', ELIGIBLE, [404]);
  adaNet.allow('GET', ELIGIBLE, [404]);
  await page.goto(`/records/pack/${MARKER}/new?procedure=${docId}&siteId=${site.id}`);
  await expect(page.getByRole('heading', { name: 'New record: Procedure inspection frequency marker', level: 1 })).toBeVisible();
  const mf = form(page, 'pack-record-new');
  await expect(mf.locator('#nf-procedure')).toHaveValue(docId);
  await mf.getByLabel(/^Title/).fill(`Rarely used ${IDENT}`);
  await mf.getByLabel(/^Marker/).selectOption('rarely_used');
  await mf.getByLabel(/^Reason/).fill(`Used about once a year at the press ${stamp}`);
  await expect(mf.locator('#nf-approver option').filter({ hasText: ADMIN.name })).toHaveCount(1);
  await mf.getByLabel(/^Approver/).selectOption({ label: ADMIN.name });
  await mf.getByLabel(/^Effective on/).fill(today);
  await mf.getByRole('button', { name: 'Create', exact: true }).click();
  await expect(page).toHaveURL(new RegExp(`/records/pack/${MARKER}/[0-9a-f-]{36}$`));
  const markerId = page.url().split('/').pop()!;
  const m0 = await rec(page, markerId);
  const averyId = await userIdOf(page, ADMIN.name);
  expect(`${m0.status}|${m0.fields['approver']}|${m0.fields['procedure']}`, 'marker proposed, Avery named approver (API)').toBe(`proposed|${averyId}|${docId}`);
  await net.check('/records/pack/procedure_inspection_marker/new (created)');

  net.allow('POST', new RegExp(`/api/v1/pack-records/${markerId}/signatures$`), [403]);
  const own = await slotDialog(page, 'Approve', 1, { email: ADMIN.email, password: readPassword() });
  await expect(own.getByRole('alert')).toContainText('The approver must be a different person from the person who marks the procedure.');
  console.log(`marker self-approval refusal: ${await own.getByRole('alert').textContent()}`);
  await own.getByRole('button', { name: 'Cancel' }).click();
  expect(`${(await rec(page, markerId)).status}|${(await sigs(page, markerId)).length}`, 'self-approval refused: proposed, no signature (API)').toBe('proposed|0');
  await net.check('/records/pack/procedure_inspection_marker/:id (self-approval refused, one allow-listed 403)');

  const mp = form(page, 'pack-record');
  await mp.getByLabel(/^Approver/).selectOption({ label: ada.name });
  await mp.getByRole('button', { name: 'Save', exact: true }).click();
  await expect.poll(async () => (await rec(page, markerId)).fields['approver'], { message: 'approver changed to Ada (API)' }).toBe(adaId);
  await net.check('/records/pack/procedure_inspection_marker/:id (approver changed)');

  await adaS.page.goto(`/records/pack/${MARKER}/${markerId}`);
  await expect(adaS.page.getByRole('heading', { level: 1, name: `Rarely used ${IDENT}` })).toBeVisible();
  await signOk(adaS.page, 'Approve', 1, ada);
  await expect(main(adaS.page).locator('.pk-status')).toContainText('Active');
  const m1 = await rec(page, markerId);
  const ms = (await sigs(page, markerId)).find((s) => s.slotNo === 1);
  expect(`${m1.status}|${ms?.meaning}|${ms?.signerName}`, 'marker active, approved by Ada (API)').toBe(`active|approved|${ada.name}`);
  await adaNet.check('/records/pack/procedure_inspection_marker/:id as Ada (approved)');
  await adaS.ctx.close();
  // the register reads an active marker as "When used" (event_triggered: active marker, no open use task, the maximum outside the lead)
  await page.goto('/safety/inspections');
  await main(page).getByLabel(/^Site/).selectOption({ label: site.name });
  await expect(main(page).locator(`tr[data-ww-register="${docId}"]`)).toContainText('When used');
  expect((await register(page, site.id)).find((r) => r.id === docId)?.status, 'register after the marker (API)').toBe('event_triggered');
  await net.check('/safety/inspections (when used)');
});

// ================================================================================================ 2. negative (excluded from the watch-run)

test('Run 12 R3 negative: a New inspection with a date of inspection in the future is refused and creates nothing @demo', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const site = await firstSite(page);
  const row = (await register(page, site.id)).find((r) => r.procedureIdentifier.startsWith('E2E-INSP-'));
  expect(row, afterChain('an E2E procedure in the register')).toBeTruthy();
  const before = (await recordsOf(page, INSPECTION)).length;
  const title = `E2E future inspection ${STAMP}`;
  net.allow('POST', /\/api\/v1\/pack-records$/, [422]);
  await page.goto(`/records/pack/${INSPECTION}/new?procedure=${row!.id}&siteId=${site.id}`);
  const nf = form(page, 'pack-record-new');
  await nf.getByLabel(/^Title/).fill(title);
  await nf.getByLabel(/^Date of inspection/).fill(siteParts(new Date(Date.now() + 2 * 86_400_000)).minute);
  await expect(nf.locator('#nf-performed_by option').filter({ hasText: ADMIN.name })).toHaveCount(1);
  await nf.getByLabel(/^Performed by/).selectOption({ label: ADMIN.name });
  await nf.getByRole('button', { name: 'Create', exact: true }).click();
  const fail = main(page).getByRole('alert').filter({ hasText: 'The record was not created' });
  await expect(fail).toBeVisible();
  console.log(`future date refusal: ${await fail.textContent()}`);
  await expect(main(page).getByText('Date of inspection cannot be in the future.').first()).toBeVisible();
  await expect(page).toHaveURL(new RegExp(`/records/pack/${INSPECTION}/new`));
  const list = await recordsOf(page, INSPECTION);
  expect(`${list.length}|${list.some((r) => r.title === title)}`, 'nothing created (API)').toBe(`${before}|false`);
  await net.check('/records/pack/lockout_inspection/new (negative, one allow-listed 422)');
});

// ================================================================================================ 3. route sweep of the new routes

test('Run 12 R3 route sweep: the inspection routes open with no page error and no failed request @demo', async ({ page }) => {
  test.setTimeout(240_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const site = await firstSite(page);
  const row = (await register(page, site.id)).find((r) => r.procedureIdentifier.startsWith('E2E-INSP-'));
  const list = await recordsOf(page, INSPECTION);
  let certified: string | undefined;
  for (const r of list) if ((await rec(page, r.id)).lockedAt) { certified = r.id; break; }
  const markers = await recordsOf(page, MARKER);
  const routes = ['/safety/inspections', ...(certified ? [`/safety/inspections/${certified}/certificate`, `/records/pack/${INSPECTION}/${certified}`] : []),
    `/records/pack/${INSPECTION}`, ...(row ? [`/records/pack/${INSPECTION}/new?procedure=${row.id}&siteId=${site.id}`] : []), `/records/pack/${MARKER}`,
    ...(markers[0] ? [`/records/pack/${MARKER}/${markers[0].id}`] : [])];
  const errors: string[] = [];
  page.on('pageerror', (e) => errors.push(`${page.url()}: ${e.message}`));
  const net = watch(page);
  net.allow('GET', ELIGIBLE, [404]); // F750 by design on the marker detail (counted in the log line of the route)
  const failures: string[] = [];
  for (const r of routes) {
    await page.goto(r);
    await expect(page.getByRole('heading', { level: 1 }).first()).toBeVisible();
    await page.waitForLoadState('networkidle');
    try {
      await net.check(`sweep ${r}`);
    } catch (e) {
      failures.push(`${r}: ${(e as Error).message.split('\n')[0]}`);
    }
  }
  console.log(`route sweep: ${routes.length} routes swept${certified ? '' : ' (no certified inspection: certificate not swept)'}`);
  expect(certified, afterChain('a certified inspection exists')).toBeTruthy();
  expect(failures, 'routes with failed requests').toEqual([]);
  expect(errors, 'page errors').toEqual([]);
});

// ================================================================================================ 4. @phone

// Run 17 R1 (FX17-4, F1914): this phone-width check reads the data this file's chain test makes, so it runs right after the chain in the
// demo project (serial file) with the Pixel 7 device; the file is self-contained and passes alone and in any order.
test.describe('phone width after the chain', () => {
test.use(PHONE);
test('@demo phone: Run 12 R3: the inspection certificate and the register fit the phone width', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const site = await firstSite(page);
  let certified: string | undefined;
  for (const r of await recordsOf(page, INSPECTION)) if ((await rec(page, r.id)).lockedAt) { certified = r.id; break; }
  expect(certified, afterChain('a certified inspection')).toBeTruthy();
  await page.goto(`/safety/inspections/${certified}/certificate`);
  await expect(page.getByRole('heading', { name: 'Inspection certificate', level: 1 })).toBeVisible();
  await expect(main(page).getByRole('img', { name: /^QR code for / })).toBeVisible();
  // QA finding carried from R1 (pre-existing, not Run 12): at 412 px the shell header's "Sign out" button ends at 438 px on every shell
  // page, so the main content is checked at 412 px and the whole document at the 320 px phone floor.
  expect(await main(page).evaluate((m) => m.scrollWidth <= m.clientWidth), 'certificate main content: no sideways scroll at 412 px').toBe(true);
  await page.goto('/safety/inspections');
  await main(page).getByLabel(/^Site/).selectOption({ label: site.name });
  await expect(main(page).locator('tr[data-ww-register]').first()).toBeVisible();
  expect(await main(page).evaluate((m) => m.scrollWidth <= m.clientWidth), 'register main content: no sideways scroll at 412 px (the table scrolls in its wrapper)').toBe(true);
  await page.setViewportSize({ width: 320, height: 640 });
  await page.goto(`/safety/inspections/${certified}/certificate`);
  await expect(page.getByRole('heading', { name: 'Inspection certificate', level: 1 })).toBeVisible();
  await fitsWidth(page, 'inspection certificate at 320 px', 320);
  await net.check('@phone /safety/inspections/:id/certificate and /safety/inspections');
});
});
