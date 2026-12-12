import { Browser, BrowserContext, Locator, Page, expect, test } from '@playwright/test';
import { existsSync, readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { freshCode, required, signIn, stateFile, totp } from './support';
import { PHONE, afterChain } from './support-run12';
import { apiJson, xsrf } from './support-r2a';
import { firstSite, items } from './support-r2b';
import { ADMIN, Person, apiWrite, createPart, createStoreroom, main, opId, watch } from './support-run5a';

// Run 12 R6 E2E and runtime validation (QA27). PPE, SDS, incidents, retention, audit packet, safety and compliance page (SAF-07, 62, 64, 11,
// 65 to 70; spec R6; forks F907 to F1015). Live stack (scripts/dev/stack.ps1, production build on the static server, /api proxied), seeded
// organization acme, the shipped Safety packs loaded at the database reset.
// People (invited for this run, except Avery): Avery Admin (Administrator WITHOUT the Safety Coordinator template: switches the packs on at
// the site through /admin/packs, gives Ada the Safety Coordinator template through /admin/access/role-templates, records the SDS sheet, its
// revision and use area, prints the area list, proposes the shorter retention period), Pia (Administrator WITHOUT the Safety Coordinator
// template, invited at step 7: the privacy negative - Run 12 Gate 4, disclosed amendment F1118), Ada (Administrator + Safety
// Coordinator at North Plant: certifies the PPE hazard assessment, records Tess's PPE training, converts Tess's field safety request to an
// incident, investigates it, creates the corrective work order, signs the approval, closes it, requests the audit packet from the record and
// downloads it, acknowledges the shorter retention period as the holder - retention.acknowledge_floor on all sites through a custom role,
// Run 12 Gate 4, disclosed amendment F1133 - opens on the safety and compliance page), Tess (Technician +
// Authorized Employee at North Plant: reports the safety concern through Add a request, creates an incident of her own and reads it - owner
// visible - but not Ada's).
// Set-up through the product API with a signed-in session, never SQL (disclosed): the invited people; Tess's Authorized Employee instance;
// the hazardous part, its storeroom, the work order with the part line; Tess's own incident (the generic New record page does not offer a
// type hidden from her, F943: owner visible is honoured on read/list/search only); the approval of the retention proposal by Ada (a second
// administrator; keeps the DB at one pending proposal per run).
// Calendar: every date is the site-local date of North Plant (America/Chicago) relative to today, never the weekday; occurred_at is the
// site-local minute 10 minutes ago (typed in the site zone).
//   1. chained happy path (the RV watch-run, @demo) - see the test title.
//   2. negative (desktop): a PPE training signed with "Understanding demonstrated" not ticked is refused naming the field; nothing locked.
//   3. route sweep of the R6 routes (desktop).
//   4. @phone (Pixel 7 412 px, then 320 px): the incident detail and the convert-to-incident form fit the width.
// Failed requests (status >= 400 or request failed) are counted per page; deliberate refusals are allow-listed by method, path and status.
// Run 12 R6b (D1-D5 fixed): the known-defect annotations and workarounds of R6-D1 to R6-D5 and O-1/O-2 are removed and the correct behaviour is
// asserted: the close refusal names the layout's message (D1); Tess's own incident (owner view, F1016) shows its status label and no panel, and
// asks none of the panel reads (D2); person fields are chosen from the pack record people reads and no page asks GET /users (D3, F1017); the
// retention page of the permit type reads its signature levels without error (D4, F1018); the convert dialog fits at 412 px (D5); the incident
// title carries the reference as printed with the dash (O-1, F1019); the refusal list clears after the approval and Closed is chosen without a
// reload (O-2).

test.describe.configure({ mode: 'serial' });

// Run 16 R3 (FX16-4): the chain data of the demo project must exist (one precondition and message for the whole file)
test.use({ actionTimeout: 20_000 });

const stamp = Date.now().toString(36);
const STAMP = stamp.toUpperCase();
const ZONE = 'America/Chicago';
const PACKS = ['safety_energy_control', 'safety_permits', 'safety_ppe', 'safety_incidents'];
const ASSESS = 'ppe_hazard_assessment';
const TRAINING = 'ppe_training';
const INCIDENT = 'safety_incident';
const NO_PERIOD = 'No period stated by the source; kept until you set one';
const form = (page: Page, key: string) => page.locator(`form[data-ww-form="${key}"]`);
const readPassword = (): string => readFileSync(process.env['WW_E2E_PASSWORD_FILE']!, 'utf8').trim();
const peopleFile = () => join(required('WW_E2E_STATE_DIR'), 'run12-r6-people.json');

type Rec = { id: string; title: string; status: string; rowVersion: number; recordVersion: number; lockedAt: string | null; closedAt: string | null;
  sealedRegulated?: boolean; fields: Record<string, string | null> };
type Sig = { slotNo: number; meaning: string; signerName: string };
type Asset = { id: string; tag: string; name: string; classId: string; locationId: string };
type People = { ada: Person & { id: string }; tess: Person & { id: string }; siteId: string; locationId: string; requestId?: string };

// ------------------------------------------------------------------------------------------------ calendar (site-local, never the weekday)

function siteParts(at: Date): { date: string; minute: string } {
  const p = Object.fromEntries(new Intl.DateTimeFormat('en-CA', { timeZone: ZONE, year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' })
    .formatToParts(at).map((x) => [x.type, x.value]));
  return { date: `${p['year']}-${p['month']}-${p['day']}`, minute: `${p['year']}-${p['month']}-${p['day']}T${p['hour']}:${p['minute']}` };
}
/** A site-local date shifted by whole days (calendar arithmetic on the date string, UTC noon: no zone or DST effect). */
function addDays(date: string, days: number): string {
  const d = new Date(`${date}T12:00:00Z`);
  d.setUTCDate(d.getUTCDate() + days);
  return d.toISOString().slice(0, 10);
}

// ------------------------------------------------------------------------------------------------ API reads and set-up

const rec = async (page: Page, id: string) => (await apiJson<Rec>(page, 'GET', `/api/v1/pack-records/${id}`)).body;
const sigs = async (page: Page, id: string) => items<Sig>((await apiJson(page, 'GET', `/api/v1/pack-records/${id}/signatures`)).body);
const recordsOf = async (page: Page, type: string) => {
  const r = await apiJson<unknown>(page, 'GET', `/api/v1/pack-records?type=${type}&pageSize=200`);
  return { status: r.status, items: r.status === 200 ? items<{ id: string; title: string; status: string }>(r.body) : [], raw: JSON.stringify(r.body) };
};

async function userIdOf(page: Page, fullName: string): Promise<string> {
  const u = items<{ id: string; fullName: string }>((await apiJson(page, 'GET', '/api/v1/users?pageSize=200')).body).find((x) => x.fullName === fullName);
  expect(u, fullName).toBeTruthy();
  return u!.id;
}

async function acceptInvitation(browser: Browser, acceptPath: string, email: string, name: string, password: string): Promise<void> {
  const guest = await browser.newContext({ baseURL: test.info().project.use.baseURL });
  const g = await guest.newPage();
  await g.goto(acceptPath);
  await expect(g.getByRole('heading', { name: 'Set up your account', level: 1 })).toBeVisible();
  await g.getByLabel(/^Full name/).fill(name);
  await g.getByLabel(/^New password/).fill(password);
  await g.getByLabel(/^Confirm new password/).fill(password);
  await g.locator('.wz-frame, .ww-formfoot').getByRole('button', { name: 'Next', exact: true }).first().click();
  const manual = (await g.getByTestId('manual-key').textContent())!.trim();
  const file = stateFile('acme', email);
  writeFileSync(file, manual);
  const step = Math.floor(Date.now() / 30000);
  writeFileSync(`${file}.step`, String(step));
  await g.getByLabel('Verification code').fill(totp(manual, step));
  await g.getByRole('button', { name: 'Verify code' }).click();
  await expect(g.getByTestId('recovery-codes').locator('li')).toHaveCount(10);
  await guest.close();
  expect(existsSync(file)).toBe(true);
}

async function invite(admin: Page, browser: Browser, first: string, roleName: string, siteIds: string[] | null): Promise<Person> {
  const role = items<{ id: string; name: string }>((await apiJson(admin, 'GET', '/api/v1/roles')).body).find((r) => r.name === roleName);
  expect(role, `the baseline role ${roleName}`).toBeTruthy();
  const email = `e2e.r12r6.${first.toLowerCase()}.${stamp}@acme.test`;
  const name = `${first} ${stamp}`;
  const password = `E2e-${stamp}-R12r6-${first}-Ok`;
  const all = siteIds === null;
  const inv = await apiJson<{ acceptPath: string }>(admin, 'POST', '/api/v1/users', {
    fullName: name, email, employeeNumber: null, roleId: role!.id, allSites: all, siteIds: siteIds ?? [], reason: `E2E Run 12 R6 ${first}`, primarySiteId: all ? null : siteIds![0],
  });
  expect(inv.status, JSON.stringify(inv.body)).toBe(201);
  await acceptInvitation(browser, inv.body.acceptPath, email, name, password);
  return { email, name, password };
}

async function signedIn(browser: Browser, who: { email: string; name: string; password?: string }, viewport?: { width: number; height: number }): Promise<{ ctx: BrowserContext; page: Page }> {
  const ctx = await browser.newContext({ baseURL: test.info().project.use.baseURL, ...(viewport ? { viewport, isMobile: true, hasTouch: true } : {}) });
  const page = await ctx.newPage();
  await page.addInitScript(() => { window.print = () => undefined; }); // the area print opens the browser's print dialog after the POST
  await signIn(page, 'acme', who.email, who.name, who.password);
  return { ctx, page };
}

/** Switches a pack on at the site through /admin/packs (the applicability notice confirmed when asked); "already" when on. */
async function switchOnAt(page: Page, net: ReturnType<typeof watch>, pack: string, siteName: string): Promise<'now' | 'already'> {
  await page.goto('/admin/packs');
  await expect(page.getByRole('heading', { name: 'Pack switches', level: 1 })).toBeVisible();
  const card = main(page).locator(`section[data-pack="${pack}"]`);
  const row = card.locator('tbody tr').filter({ hasText: siteName });
  await expect(row).toBeVisible();
  const setOn = row.getByRole('button', { name: 'Set site override on' });
  if (!(await setOn.count())) return 'already';
  net.allow('POST', /\/api\/v1\/packs\/[^/]+\/switch$/, [422]); // notice_confirmation_required (energy control only): the notice dialog, then resent
  await setOn.click();
  await page.getByRole('dialog').getByLabel(/^Reason for change/).fill(`E2E Run 12 R6 ${pack} at ${siteName} ${stamp}`);
  await page.getByRole('dialog').getByRole('button', { name: 'Set site override on' }).click();
  const notice = page.getByRole('dialog').filter({ hasText: 'Confirm the applicability notice' });
  const active = row.getByText('Active', { exact: true });
  await expect(notice.or(active)).toBeVisible();
  if (await notice.isVisible()) await notice.getByRole('button', { name: 'I have read the notice' }).click();
  await expect(active).toBeVisible();
  return 'now';
}

async function cwp(page: Page): Promise<Asset> {
  const r = await apiJson<unknown>(page, 'GET', '/api/v1/assets?search=CWP-01&page=1&pageSize=25');
  const c = items<{ id: string; tag: string }>(r.body).find((x) => x.tag === 'CWP-01');
  expect(c, 'the seeded asset CWP-01').toBeTruthy();
  return (await apiJson<Asset>(page, 'GET', `/api/v1/assets/${c!.id}`)).body;
}

/** A corrective work order on the asset (API set-up), approved. */
async function orderOn(admin: Page, asset: Asset, title: string): Promise<{ id: string; number: string }> {
  const lk = (await apiJson<{ types: { valueId: string; code: string }[]; priorities: { valueId: string; code: string }[] }>(admin, 'GET', '/api/v1/work-orders/lookups')).body;
  const made = await apiJson<{ id: string; number: string; rowVersion: number }>(admin, 'POST', '/api/v1/work-orders', {
    title, description: `Degrease the gearbox of CWP-01 ${stamp}`, typeId: lk.types.find((t) => t.code === 'corrective')!.valueId,
    priorityId: lk.priorities.find((p) => p.code === 'routine')!.valueId, locationId: asset.locationId, assetIds: [asset.id], plannedWork: null,
  });
  expect(made.status, `work order (API set-up): ${JSON.stringify(made.body)}`).toBe(201);
  return { id: made.body.id, number: made.body.number };
}

async function templateFor(page: Page, code: string, userId: string, siteId: string, why: string): Promise<void> {
  const r = await apiWrite<unknown>(page, 'POST', `/api/v1/role-templates/${code}/instances`, { userId, siteId, reason: `${why} ${stamp}` }, opId());
  expect(r.status, `${code} (API set-up): ${JSON.stringify(r.body)}`).toBeLessThan(300);
}

// ------------------------------------------------------------------------------------------------ screens

/** Opens a slot's signing dialog (button by its accessible name), fills the password (and the authenticator code when asked), Sign. */
async function slotDialog(page: Page, button: string, who: { email: string; password: string }): Promise<Locator> {
  const policy = page.waitForResponse((r) => /\/api\/v1\/pack-records\/[^/]+\/signature-policy/.test(r.url()));
  await main(page).getByRole('button', { name: button, exact: true }).click();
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

/** The generic pack record status form: choose the status by label, Change status. */
async function changeStatus(page: Page, label: string): Promise<void> {
  const f = form(page, 'pack-status');
  await f.getByLabel(/^New status/).selectOption({ label });
  await f.getByRole('button', { name: 'Change status', exact: true }).click();
}

async function wider(page: Page, scope?: Locator): Promise<{ scroll: number; client: number; wide: string[] }> {
  return (scope ?? main(page)).evaluate((m) => {
    const left = m.getBoundingClientRect().left;
    const wide: string[] = [];
    m.querySelectorAll('*').forEach((el) => {
      if (el.closest('.ww-tablewrap')) return;
      const b = el.getBoundingClientRect();
      if (b.width > 0 && b.right - left > m.clientWidth + 1) wide.push(`${el.tagName.toLowerCase()}.${(el.getAttribute('class') ?? '').split(' ')[0]}: ${(el.textContent ?? '').trim().slice(0, 50)}`);
    });
    return { scroll: m.scrollWidth, client: m.clientWidth, wide };
  });
}

async function fits(page: Page, what: string, scope?: Locator): Promise<void> {
  const w = await wider(page, scope);
  console.log(`${what}: scrollWidth ${w.scroll}, clientWidth ${w.client}; ${w.wide.length} wider elements ${JSON.stringify(w.wide.slice(0, 6))}`);
  expect(w.wide, `${what}: no element wider than its container`).toEqual([]);
  expect(w.scroll, `${what}: no sideways scroll`).toBeLessThanOrEqual(w.client + 1);
}

// ================================================================================================ 1. chained happy path

test('Run 12 R6 chain: packs on -> Safety Coordinator template -> PPE hazard assessment certified and locked -> PPE training recorded and locked -> SDS sheet with revision and date, a use area, area print, the work order SDS section -> field safety request converted to an incident by the Safety Coordinator -> investigated, corrective work order, close refused for the approval, approved, closed, no corrective action -> privacy: Administrator without the template gets not found, owner visible for the technician -> retention shorter proposal refused until the holder acknowledges -> audit packet by hand-over, downloaded -> safety and compliance page with eleven tiles @demo', async ({ page, browser }) => {
  test.setTimeout(1_800_000);
  await page.addInitScript(() => { window.print = () => undefined; });
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const site = await firstSite(page);
  const today = siteParts(new Date()).date;
  for (const p of PACKS) {
    const s = await switchOnAt(page, net, p, site.name);
    console.log(`pack switch ${p} at ${site.name}: ${s}`);
    await net.check(`/admin/packs ${p} (${s})`);
  }

  // ---- set-up (API): people; Ada's Safety Coordinator template through the UI ----
  const ada = await invite(page, browser, 'Ada', 'Administrator', null);
  const tess = await invite(page, browser, 'Tess', 'Technician', [site.id]);
  const [adaId, tessId] = [await userIdOf(page, ada.name), await userIdOf(page, tess.name)];
  await templateFor(page, 'authorized_employee', tessId, site.id, 'E2E Run 12 R6 Authorized Employee');
  await page.goto('/admin/access/role-templates');
  await expect(page.getByRole('heading', { name: 'Role templates', level: 1 })).toBeVisible();
  const sc = main(page).locator('section[data-template="safety_coordinator"]');
  await sc.getByRole('button', { name: 'Instantiate Safety Coordinator' }).click();
  const ri = form(page, 'role-template-instance');
  await ri.getByLabel(/^Person/).selectOption({ label: ada.name });
  await ri.getByLabel(/^Site/).selectOption({ label: site.name });
  await ri.getByLabel(/^Reason/).fill(`Site safety coordinator at ${site.name} ${stamp}`);
  await ri.getByRole('button', { name: 'Instantiate' }).click();
  await expect(main(page).getByText(`Safety Coordinator given to ${ada.name}.`)).toBeVisible();
  await net.check('/admin/access/role-templates (Safety Coordinator for Ada)');
  // Run 12 Gate 4 (disclosed amendment, F1133): a retention acknowledgment is organization-level, so the server counts
  // retention.acknowledge_floor only when held on ALL sites (F1061, F1070) and the holder form is offered only then; the Safety Coordinator
  // template above is instantiated at one site, so Ada also gets a custom role carrying only retention.acknowledge_floor on all sites (API set-up).
  const holderRole = await apiJson<{ id: string }>(page, 'POST', '/api/v1/roles', {
    name: `E2E R12R6 retention floor holder ${stamp}`, description: 'E2E Run 12 R6 (F1133): retention.acknowledge_floor on all sites', sessionTimeoutOverrideMinutes: null,
    permissions: ['retention.acknowledge_floor'], rowVersion: null,
  });
  expect(holderRole.status, `the holder role (API set-up): ${JSON.stringify(holderRole.body)}`).toBe(200);
  const holderGrant = await apiJson<{ id: string }>(page, 'POST', `/api/v1/users/${adaId}/role-assignments`, {
    roleId: holderRole.body.id, allSites: true, siteIds: [], reason: `E2E Run 12 R6 retention floor holder on all sites ${stamp}`,
  });
  expect(holderGrant.status, `the holder role on all sites for Ada (API set-up): ${JSON.stringify(holderGrant.body)}`).toBe(200);
  const press = await cwp(page);
  const people: People = { ada: { ...ada, id: adaId }, tess: { ...tess, id: tessId }, siteId: site.id, locationId: press.locationId };
  writeFileSync(peopleFile(), JSON.stringify(people));

  const adaS = await signedIn(browser, ada);
  const ap = adaS.page;
  const adaNet = watch(ap);
  // Run 12 R6b (D1-D5 fixed, R6-D3 / F1017): the person fields read the pack record people reads, never GET /users
  const peopleReads: string[] = [];
  const usersReads: string[] = [];
  ap.on('request', (q) => {
    const path = new URL(q.url()).pathname;
    if (q.method() !== 'GET') return;
    if (/\/api\/v1\/users$/.test(path)) usersReads.push(path);
    if (/\/api\/v1\/pack-records\/([0-9a-f-]{36}\/)?people$/.test(path)) peopleReads.push(path);
  });

  // ---- 1. PPE hazard assessment: created through the form, certified (signed) and shown locked ----
  await ap.goto(`/records/pack/${ASSESS}`);
  await expect(ap.getByRole('heading', { name: 'PPE hazard assessment certification', level: 1 })).toBeVisible();
  await main(ap).getByRole('link', { name: 'New record' }).click();
  await expect(ap.getByRole('heading', { name: 'New record: PPE hazard assessment certification', level: 1 })).toBeVisible();
  const an = form(ap, 'pack-record-new');
  const aTitle = `Certification of hazard assessment, press hall ${stamp}`;
  await an.getByLabel(/^Title/).fill(aTitle);
  await an.getByLabel(/^Site/).selectOption({ label: site.name });
  await an.getByLabel(/^Assessed on/).fill(addDays(today, -2));
  await an.getByLabel(/^Assessed through/).fill(addDays(today, -1));
  await an.getByLabel(/^Workplace note/).fill(`Press hall, bays 1 to 3 ${stamp}`);
  await an.getByRole('button', { name: 'Create', exact: true }).click();
  await expect(ap).toHaveURL(new RegExp(`/records/pack/${ASSESS}/[0-9a-f-]{36}$`));
  const assessId = ap.url().split('/').pop()!;
  await expect(ap.getByRole('heading', { level: 1, name: aTitle })).toBeVisible();
  await expect(main(ap).getByTestId('pack-retention')).toContainText(NO_PERIOD);
  await slotDialog(ap, 'Certify (Slot 1)', ada);
  await expect(main(ap).getByRole('status').filter({ hasText: 'Slot 1 signed.' })).toBeVisible();
  await expect(main(ap).getByTestId('pack-locked')).toContainText('Signed and locked');
  await expect(main(ap).locator('.pk-status')).toContainText('Certified');
  await expect(form(ap, 'pack-record').getByRole('button', { name: 'Save', exact: true })).toHaveCount(0);
  const a1 = await rec(ap, assessId);
  const as1 = (await sigs(ap, assessId)).find((s) => s.slotNo === 1);
  expect(`${a1.status}|${a1.lockedAt !== null}|${a1.fields['assessed_on']}|${a1.fields['assessed_through']}|${as1?.meaning}|${as1?.signerName}`, 'certified and locked (API)')
    .toBe(`locked|true|${addDays(today, -2)}|${addDays(today, -1)}|certified|${ada.name}`);
  await adaNet.check('/records/pack/ppe_hazard_assessment (created, certified, locked)');

  // ---- 2. PPE training of Tess: recorded (signed) and locked ----
  await ap.goto(`/records/pack/${TRAINING}/new`);
  await expect(ap.getByRole('heading', { name: 'New record: PPE training record', level: 1 })).toBeVisible();
  const tn = form(ap, 'pack-record-new');
  const tTitle = `PPE training ${tess.name}`;
  await tn.getByLabel(/^Title/).fill(tTitle);
  await tn.getByLabel(/^Site/).selectOption({ label: site.name });
  // Run 12 R6b (D1-D5 fixed, R6-D3): the Employee field becomes a choice once the site's people (GET /pack-records/people) have answered
  await expect(tn.getByLabel(/^Employee/)).toHaveJSProperty('tagName', 'SELECT');
  await tn.getByLabel(/^Employee/).selectOption({ label: tess.name });
  await tn.getByLabel(/^Trained on/).fill(today);
  await tn.getByLabel(/^PPE required/).fill('Safety glasses, cut-resistant gloves, hearing protection');
  await tn.getByLabel(/^When it is required/).fill('In the press hall at all times');
  await tn.getByLabel(/^How to wear and care for it/).fill('Fit check before each shift; replace damaged gloves');
  await tn.getByLabel(/^Limitations/).fill('Gloves do not protect against heat');
  await tn.getByLabel('Understanding demonstrated').check();
  await tn.getByRole('button', { name: 'Create', exact: true }).click();
  await expect(ap).toHaveURL(new RegExp(`/records/pack/${TRAINING}/[0-9a-f-]{36}$`));
  const trainId = ap.url().split('/').pop()!;
  await slotDialog(ap, 'Sign slot 1', ada);
  await expect(main(ap).getByRole('status').filter({ hasText: 'Slot 1 signed.' })).toBeVisible();
  await expect(main(ap).getByTestId('pack-locked')).toContainText('Signed and locked');
  await expect(main(ap).locator('.pk-status')).toContainText('Recorded');
  const t1 = await rec(ap, trainId);
  expect(`${t1.status}|${t1.lockedAt !== null}|${t1.fields['employee']}|${t1.fields['trained_on']}|${t1.fields['understanding_demonstrated']}|${(await sigs(ap, trainId))[0]?.meaning}`,
    'recorded and locked (API)').toBe(`locked|true|${tessId}|${today}|true|recorded`);
  await adaNet.check('/records/pack/ppe_training (Tess recorded, locked)');

  // ---- 3. SDS: a hazardous part (API set-up); the sheet uploaded, its revision and date, a use area (UI, Avery) ----
  const desc = `Degreaser E2E ${STAMP} (synthetic)`;
  const partV = await createPart(page, `R6-SDS-${STAMP}`, desc, { hazardous: true });
  const partId = partV.id;
  await page.goto(`/parts/${partId}`);
  await page.getByRole('tab', { name: 'Attachments' }).click();
  await main(page).getByRole('button', { name: 'Upload attachment' }).click();
  const up = form(page, 'prt-attachment');
  await up.locator('#pc-file').setInputFiles({ name: 'sds.pdf', mimeType: 'application/pdf', buffer: Buffer.from(`%PDF-1.4\n% E2E synthetic safety data sheet ${stamp}\n%%EOF\n`) });
  await expect(up.locator('#pc-kind-sds')).toBeChecked();
  const sheetTitle = `SDS degreaser ${stamp}`;
  await up.locator('#pc-title').fill(sheetTitle);
  await up.getByRole('button', { name: 'Upload attachment', exact: true }).click();
  await expect(page.locator('.ww-toastregion').getByText('Attachment uploaded.')).toBeVisible();
  const revBtn = main(page).getByRole('button', { name: `Record the revision and date received of ${sheetTitle}` });
  await expect.poll(async () => { if (!(await revBtn.count())) { await page.reload(); await page.getByRole('tab', { name: 'Attachments' }).click(); } return revBtn.count(); },
    { message: 'the current sheet row offers "Revision and date" (after the file check)', timeout: 60_000 }).toBe(1);
  await revBtn.click();
  const sd = form(page, 'part-sds-details');
  const revLabel = `Rev ${STAMP}-3`;
  const received = addDays(today, -3);
  await sd.getByLabel(/^Revision label/).fill(revLabel);
  await sd.getByLabel(/^Date received/).fill(received);
  await sd.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(page.locator('.ww-toastregion').getByText('Sheet revision saved.')).toBeVisible();
  await expect(main(page).getByTestId('sds-revision')).toContainText(`Revision ${revLabel}, received ${received}`);
  const loc = (await apiJson<{ id: string; name: string | null; code: string }>(page, 'GET', `/api/v1/locations/${press.locationId}`)).body;
  const areaName = loc.name ?? loc.code;
  const ua = main(page).getByTestId('sds-use-areas');
  await ua.locator('#pc-area-q').fill(areaName);
  await ua.getByRole('button', { name: `Add ${areaName}` }).first().click();
  await ua.getByRole('button', { name: 'Save use areas' }).click();
  await expect(page.locator('.ww-toastregion').getByText('Use areas saved.')).toBeVisible();
  await expect(ua.getByRole('link', { name: areaName })).toBeVisible();
  await net.check('/parts/:id (sheet uploaded, revision and date, use area)');
  await ua.getByRole('link', { name: areaName }).click();
  await expect(page).toHaveURL(new RegExp(`/parts/sds/areas/${press.locationId}$`));
  await expect(page.getByRole('heading', { name: 'Area safety data sheets', level: 1 })).toBeVisible();
  const areaRow = main(page).locator('tbody tr').filter({ hasText: desc });
  await expect(areaRow).toContainText(revLabel);
  await expect(areaRow).toContainText(received);
  await expect(areaRow.getByRole('link', { name: `Open the safety data sheet of ${desc}` })).toBeVisible();
  const printed = page.waitForResponse((r) => r.request().method() === 'POST' && /\/inventory\/sds\/areas\/[^/]+\/print$/.test(r.url()));
  await main(page).getByRole('button', { name: 'Print area sheets' }).click();
  expect((await printed).status(), 'the print is recorded first (POST)').toBeLessThan(300);
  await expect(main(page).getByRole('status').filter({ hasText: 'The area sheet list was recorded as printed.' })).toBeVisible();
  await net.check('/parts/sds/areas/:id (area list printed)');

  // the work order SDS section shows the current sheet (order and part line: API set-up)
  const wo = await orderOn(page, press, `E2E R6 gearbox degrease ${stamp}`);
  const room = await createStoreroom(page, site.id, `R6S${STAMP.slice(-4)}`, `R6 storeroom ${stamp}`);
  const line = await apiWrite<unknown>(page, 'POST', `/api/v1/work-orders/${wo.id}/part-lines`, {
    workOrderAssetId: null, itemRef: null, partId, unitId: null, storeroomId: room.room.id, reserve: false, description: null, quantity: 1, unit: null, unitCostUsd: null, nonCatalogue: false,
  }, opId());
  expect(line.status, `part line (API set-up): ${JSON.stringify(line.body)}`).toBeLessThan(300);
  await page.goto(`/work-orders/${wo.id}`);
  const woSds = main(page).getByTestId('wo-sds');
  await expect(woSds.getByRole('heading', { name: 'Safety data sheets' })).toBeVisible();
  const woLine = woSds.locator('li').filter({ hasText: desc });
  await expect(woLine).toContainText(`Revision ${revLabel}, received ${received}`);
  const open = woLine.getByRole('link', { name: `Open the safety data sheet of ${desc}` });
  const sheet = await page.request.get(new URL((await open.getAttribute('href'))!, page.url()).toString());
  expect(`${sheet.status()}|${(await sheet.body()).toString('latin1').startsWith('%PDF')}`, 'the current sheet is served from the panel').toBe('200|true');
  await net.check('/work-orders/:id (SDS section: the current sheet)');

  // ---- 4. a field safety concern by Tess (Add a request), converted to an incident by Ada (Safety Coordinator) ----
  const tessS = await signedIn(browser, tess);
  const tp = tessS.page;
  const tessNet = watch(tp);
  await tp.goto('/requests/new');
  await expect(tp.getByRole('heading', { name: 'Add a request', level: 1 })).toBeVisible();
  const rq = form(tp, 'wrq-staff-add');
  const what = `Guard missing on the CWP-01 coupling, fingers can reach it ${stamp}`;
  await rq.locator('#ra-what').fill(what);
  await rq.locator('#ra-loc').selectOption(press.locationId);
  await rq.getByLabel('This is a safety concern').check();
  const posted = tp.waitForResponse((r) => r.request().method() === 'POST' && /\/api\/v1\/requests$/.test(new URL(r.url()).pathname));
  await rq.getByRole('button', { name: 'Submit request', exact: true }).click();
  const reqBody = await (await posted).json() as { id: string; referenceCode?: string };
  const recorded = main(tp).getByRole('heading', { name: /^Request .+ recorded$/ });
  await expect(recorded).toBeVisible();
  const ref = (await recorded.innerText()).replace(/^Request /, '').replace(/ recorded$/, '').trim();
  const reqId = reqBody.id;
  console.log(`request ${ref} (${reqId})`);
  writeFileSync(peopleFile(), JSON.stringify({ ...people, requestId: reqId }));
  await tessNet.check('/requests/new as Tess (safety concern recorded)');

  await ap.goto(`/requests/${reqId}`);
  await expect(main(ap).getByText('Safety', { exact: true }).first()).toBeVisible();
  await main(ap).getByRole('group', { name: 'Request actions' }).getByRole('button', { name: 'Convert to incident', exact: true }).click();
  const cv = form(ap, 'request-convert-incident');
  await expect(ap.getByRole('heading', { name: 'Convert to an incident' })).toBeVisible();
  await cv.getByLabel(/^Incident type/).selectOption({ label: 'Unsafe condition' });
  await cv.getByLabel(/^Severity/).selectOption({ label: 'Moderate' });
  const occurred = siteParts(new Date(Date.now() - 10 * 60_000)).minute;
  await cv.getByLabel(/^Occurred at/).fill(occurred);
  await cv.getByRole('button', { name: 'Convert to incident', exact: true }).click();
  await expect(ap.locator('.ww-toastregion').getByText('The request was converted to an incident.')).toBeVisible();
  const conv = main(ap).getByTestId('rq-incident');
  await expect(conv).toContainText('Converted to an incident');
  await expect(main(ap)).toContainText('Converted to incident');
  await adaNet.check('/requests/:id as Ada (converted to an incident)');
  await conv.getByRole('link', { name: 'Open the incident' }).click();
  await expect(ap).toHaveURL(new RegExp(`/records/pack/${INCIDENT}/[0-9a-f-]{36}$`));
  const incId = ap.url().split('/').pop()!;
  // Run 12 R6b (D1-D5 fixed, O-1, F1019): the incident title carries the reference as the request screens print it, with the dash (VZD7-A5R6)
  expect(ref, 'the printed reference is grouped with a dash').toMatch(/^[0-9A-Z]{4}-[0-9A-Z]{4}$/);
  const incTitle = `Incident from ${ref}`;
  await expect(ap.getByRole('heading', { level: 1, name: incTitle })).toBeVisible();
  const i0 = await rec(ap, incId);
  const rq1 = (await apiJson<{ status: string; convertedIncidentId?: string | null }>(ap, 'GET', `/api/v1/requests/${reqId}`)).body;
  expect(`${i0.status}|${i0.fields['incident_type']}|${i0.fields['severity']}|${(i0.fields['what_happened'] ?? '').startsWith(what.slice(0, 40))}|${rq1.status}|${rq1.convertedIncidentId}`,
    'incident open, type and severity, the description from the request; the request converted (API)').toBe(`open|unsafe_condition|moderate|true|converted_to_incident|${incId}`);
  console.log(`occurred_at typed ${occurred} (site wall clock) stored ${i0.fields['occurred_at']}`);
  await adaNet.check('/records/pack/safety_incident/:id as Ada (converted)');

  // ---- 5. investigated: Investigating, investigator and findings; a corrective work order from it ----
  await changeStatus(ap, 'Investigating');
  await expect(main(ap).getByRole('status').filter({ hasText: 'Status changed to Investigating.' })).toBeVisible();
  const pf = form(ap, 'pack-record');
  await expect(pf.getByLabel(/^Investigator/)).toHaveJSProperty('tagName', 'SELECT'); // Run 12 R6b (R6-D3): the record's people answered
  await pf.getByLabel(/^Investigator/).selectOption({ label: ada.name });
  const findings = `Guard bolts removed at the last service and not refitted ${stamp}`;
  await pf.getByLabel(/^Investigation findings/).fill(findings);
  await pf.getByRole('button', { name: 'Save', exact: true }).click();
  await expect.poll(async () => { const r = await rec(ap, incId); return `${r.fields['investigator']}|${r.fields['findings']}`; }, { message: 'investigator and findings stored (API)' })
    .toBe(`${adaId}|${findings}`);
  console.log(`person field reads: people ${JSON.stringify(peopleReads)}; users ${usersReads.length}`);
  expect(`${peopleReads.some((x) => x.endsWith('/pack-records/people'))}|${peopleReads.some((x) => x === `/api/v1/pack-records/${incId}/people`)}|${usersReads.length}`,
    'the Employee and Investigator choices come from the pack record people reads (new form and record-scoped); GET /users is never asked (R6-D3)').toBe('true|true|0');
  await ap.reload();
  await main(ap).getByRole('button', { name: 'Create corrective work order' }).click();
  const cw = form(ap, 'pack-corrective');
  await expect(ap.getByRole('heading', { name: 'Create a corrective work order' })).toBeVisible();
  const cwTitle = `Refit the CWP-01 coupling guard ${stamp}`;
  await cw.getByLabel(/^Work order title/).fill(cwTitle);
  await cw.getByLabel(/^Priority/).selectOption({ index: 1 });
  await cw.getByLabel(/^Due on/).fill(addDays(today, 7));
  await cw.getByRole('button', { name: 'Create work order', exact: true }).click();
  const made = main(ap).getByTestId('pack-corrective-made');
  await expect(made).toContainText('was created and linked to this record.');
  const cwLink = made.getByRole('link', { name: /^Open work order / });
  const cwId = ((await cwLink.getAttribute('href')) ?? '').split('/').pop()!;
  const cwo = (await apiJson<{ title: string; description: string | null }>(ap, 'GET', `/api/v1/work-orders/${cwId}`)).body;
  const links = items<{ linkKind: string; targetId: string }>((await apiJson(ap, 'GET', `/api/v1/pack-records/${incId}/links`)).body);
  expect(`${cwo.title}|${(cwo.description ?? '').includes(findings)}|${links.some((l) => l.targetId === cwId)}`, 'the work order, none of the record text copied, linked (API)')
    .toBe(`${cwTitle}|false|true`);
  await expect(main(ap).locator('section[aria-labelledby="pl-h"]')).toContainText('Work order');
  await adaNet.check('/records/pack/safety_incident/:id as Ada (investigating, corrective work order)');

  // ---- 6. BLOCKED: close without the approval signature, the approval item listed; then approved and closed ----
  adaNet.allow('POST', new RegExp(`/api/v1/pack-records/${incId}/status$`), [409]);
  await changeStatus(ap, 'Closed');
  const ci = main(ap).getByTestId('pack-close-items');
  await expect(ci).toContainText('This record cannot close yet');
  const closeItems = await ci.getByRole('listitem').allInnerTexts();
  console.log(`close refused, items: ${JSON.stringify(closeItems)}`);
  // Run 12 R6b (D1-D5 fixed, R6-D1): the single open item is the shipped layout's close_requires message
  expect(closeItems, 'one open item: the approval, in the layout\'s words').toEqual(['The incident needs its approval signature before it closes.']);
  expect((await rec(ap, incId)).status, 'refused: still investigating (API)').toBe('investigating');
  await adaNet.check('/records/pack/safety_incident/:id as Ada (close refused, one allow-listed 409)');
  await slotDialog(ap, 'Approve (Slot 1)', ada);
  await expect(main(ap).getByRole('status').filter({ hasText: 'Slot 1 signed.' })).toBeVisible();
  // Run 12 R6b (D1-D5 fixed, O-2): the earlier refusal list is gone after the signature, and Closed is chosen without a reload
  await expect(main(ap).getByTestId('pack-close-items')).toHaveCount(0);
  await changeStatus(ap, 'Closed');
  await expect(main(ap).getByRole('status').filter({ hasText: 'Status changed to Closed.' })).toBeVisible();
  await expect(main(ap).locator('.ww-banner--locked')).toContainText('Closed');
  await expect(main(ap).getByRole('button', { name: 'Create corrective work order' })).toHaveCount(0);
  await expect(form(ap, 'pack-status')).toHaveCount(0);
  const i2 = await rec(ap, incId);
  const isig = (await sigs(ap, incId)).find((s) => s.slotNo === 1);
  expect(`${i2.status}|${i2.closedAt !== null}|${isig?.meaning}|${isig?.signerName}`, 'approved and closed (API)').toBe(`closed|true|approved|${ada.name}`);
  await adaNet.check('/records/pack/safety_incident/:id as Ada (approved, closed)');

  // ---- 7. privacy: Pia (an Administrator invited now, without the template) sees no incident; Tess sees her own, not Ada's ----
  // Run 12 Gate 4 (disclosed amendment, F1118): the privacy negative uses its own invited Administrator without the Safety Coordinator
  // template instead of Avery: run12-r3, run earlier on the same database, makes Avery a Safety Coordinator, so Avery is not a
  // "without the template" reader after it (the 2026-11-20 regression pass 2 step 7). Assertions unchanged.
  const pia = await invite(page, browser, 'Pia', 'Administrator', null);
  const piaS = await signedIn(browser, pia);
  const pv = piaS.page;
  const piaNet = watch(pv);
  piaNet.allow('GET', new RegExp(`/api/v1/pack-records/${incId}(/.*)?$`), [404]);
  await pv.goto(`/records/pack/${INCIDENT}/${incId}`);
  await expect(pv.getByRole('heading', { name: 'Not found', level: 1 })).toBeVisible();
  await expect(main(pv)).toContainText('This record cannot be found. It may not exist, or it is outside your sites.');
  await expect(main(pv)).not.toContainText(incTitle);
  await pv.goto(`/records/pack/${INCIDENT}`);
  await expect(pv.getByRole('heading', { name: 'This record type is not found', level: 1 })).toBeVisible();
  await pv.goto('/safety/incidents');
  await expect(pv).toHaveURL(new RegExp(`/records/pack/${INCIDENT}$`));
  await expect(pv.getByRole('heading', { name: 'This record type is not found', level: 1 })).toBeVisible();
  const avList = await recordsOf(pv, INCIDENT);
  const avSearch = await apiJson<unknown>(pv, 'GET', `/api/v1/search?q=${encodeURIComponent(ref)}`);
  const unknown = await apiJson<unknown>(pv, 'GET', `/api/v1/pack-records/0190f000-0000-7000-8000-000000000001`);
  const hidden = await apiJson<unknown>(pv, 'GET', `/api/v1/pack-records/${incId}`);
  const strip = (b: unknown) => JSON.stringify(b).replace(/"traceId":"[^"]*"/g, '');
  console.log(`Pia: list ${avList.status} ${avList.items.length}; search ${avSearch.status}; hidden ${hidden.status}; unknown ${unknown.status}`);
  expect(`${avList.items.some((x) => x.id === incId)}|${avList.raw.includes(incId)}|${JSON.stringify(avSearch.body).includes(incId)}|${hidden.status}|${strip(hidden.body) === strip(unknown.body)}`,
    'Pia (Administrator, no template): no incident in the list or search; the detail answers exactly as an unknown id (API)').toBe('false|false|false|404|true');
  await piaNet.check('Pia (Administrator, no template): incident detail, list, /safety/incidents, search (allow-listed 404s)');
  await piaS.ctx.close();

  const own = await apiWrite<{ id: string }>(tp, 'POST', '/api/v1/pack-records', {
    recordTypeCode: INCIDENT, siteId: site.id, assetId: null, locationNodeId: null, title: `Near miss at the press, Tess ${stamp}`,
    fields: { incident_type: 'near_miss', occurred_at: new Date(Date.now() - 30 * 60_000).toISOString(), what_happened: `A pallet slid off the forks near the press ${stamp}` },
  }, opId());
  expect(own.status, `Tess creates her own incident (API set-up): ${JSON.stringify(own.body)}`).toBe(201);
  const ownId = own.body.id;
  // Run 12 R6b (D1-D5 fixed, R6-D2 / F1016, R6-D3): Tess reads her own incident as an owner view: read-only on its own fields, the status by its
  // label, no slot, signature, entry, link, retention or people panel and none of their reads (nothing allow-listed); GET /users is never asked
  const ownSub = new RegExp(`/api/v1/(pack-records/${ownId}/.+|users)$`);
  const ownAsked: string[] = [];
  const onOwn = (q: import('@playwright/test').Request) => { if (q.method() === 'GET' && ownSub.test(new URL(q.url()).pathname)) ownAsked.push(new URL(q.url()).pathname); };
  tp.on('request', onOwn);
  await tp.goto(`/records/pack/${INCIDENT}/${ownId}`);
  await expect(tp.getByRole('heading', { level: 1, name: `Near miss at the press, Tess ${stamp}` })).toBeVisible();
  await expect(main(tp).getByTestId('pack-owner-fields')).toContainText(`A pallet slid off the forks near the press ${stamp}`);
  await tp.waitForLoadState('networkidle');
  tp.off('request', onOwn);
  await expect(main(tp).locator('.pk-status')).toContainText('Open');
  await expect(main(tp).locator('.pk-status')).not.toContainText(/\bopen\b/);
  await expect(main(tp)).not.toContainText('This record does not exist or was removed');
  await expect(main(tp)).not.toContainText('The record was not found.');
  await expect(form(tp, 'pack-record').getByRole('button', { name: 'Save', exact: true })).toHaveCount(0);
  await expect(form(tp, 'pack-status')).toHaveCount(0);
  console.log(`Tess's own incident (owner view): panel and people reads asked ${JSON.stringify(ownAsked)}`);
  expect(ownAsked, 'an owner view asks none of the panel, people or /users reads').toEqual([]);
  await tessNet.check('/records/pack/safety_incident/:id as Tess (her own: owner view, no failed request)');
  tessNet.allow('GET', new RegExp(`/api/v1/pack-records/${incId}(/.*)?$`), [404]);
  await tp.goto(`/records/pack/${INCIDENT}/${incId}`);
  await expect(tp.getByRole('heading', { name: 'Not found', level: 1 })).toBeVisible();
  const tList = await recordsOf(tp, INCIDENT);
  console.log(`Tess's incident list (API): ${tList.status} ${JSON.stringify(tList.items.map((x) => x.title))}`);
  expect(`${tList.items.some((x) => x.id === ownId)}|${tList.items.some((x) => x.id === incId)}`, "Tess lists her own incident, not Ada's (API)").toBe('true|false');
  await tessNet.check("/records/pack/safety_incident/:id as Tess (Ada's incident: not found, allow-listed 404)");
  // the list as Ada: both incidents; detail-only free text never in the list answer
  const adaList = await recordsOf(ap, INCIDENT);
  expect(`${adaList.items.some((x) => x.id === incId)}|${adaList.items.some((x) => x.id === ownId)}|${adaList.raw.includes(findings)}|${adaList.raw.includes('pallet slid')}`,
    'Ada lists both incidents; no detail-only text in the list (API)').toBe('true|true|false|false');
  await ap.goto(`/records/pack/${INCIDENT}`);
  await expect(ap.getByRole('heading', { name: 'Safety incident or near miss', level: 1 })).toBeVisible();
  await expect(main(ap).getByRole('link', { name: incTitle })).toBeVisible();
  await expect(main(ap)).not.toContainText(findings);
  await adaNet.check('/records/pack/safety_incident (list as Ada)');
  await tessS.ctx.close();

  // ---- 8. retention: a shorter period proposed by Avery is refused until the holder (Ada) acknowledges it ----
  const types = items<{ id: string; code: string; name: string }>((await apiJson(page, 'GET', '/api/v1/records/record-types')).body);
  const cse = types.find((t) => /_permit_cse_entry$/.test(t.code) && t.code.startsWith('safety_permits'));
  expect(cse, `the shipped confined space entry permit record type (${types.filter((t) => t.code.includes('cse')).map((t) => t.code).join()})`).toBeTruthy();
  const months = 2 + (Math.floor(Date.now() / 60_000) % 9);
  const why = `Site entry permits are also held in the corporate archive ${stamp}`;
  net.allow('POST', /\/api\/v1\/records\/proposals$/, [422, 409]);
  // Run 12 R6b (D1-D5 fixed, R6-D4 / F1018): the retention page of the permit's cse_entry type reads its signature levels with 200 (nothing allow-listed)
  const levelsPath = /\/api\/v1\/records\/record-types\/[^/]+\/signature-levels$/;
  const levelsSeen: string[] = [];
  page.on('response', (r) => { if (levelsPath.test(new URL(r.url()).pathname)) levelsSeen.push(`${new URL(r.url()).pathname} ${r.status()}`); });
  const propose = async () => {
    const pf2 = form(page, 'retention-propose');
    await pf2.locator('#pv').fill(String(months));
    await pf2.locator('#pu').selectOption('month');
    await pf2.locator('#bs').selectOption('company_policy');
    await pf2.locator('#ct').fill(`Customer retention policy (synthetic) ${stamp}`);
    await pf2.getByRole('button', { name: 'Create new version', exact: true }).click();
    const ack = main(page).getByTestId('retention-ack-card');
    await expect(ack).toBeVisible();
    await form(page, 'retention-ack').locator('#ack-reason').fill(why);
    const answer = page.waitForResponse((r) => r.request().method() === 'POST' && /\/records\/proposals$/.test(r.url()));
    await form(page, 'retention-ack').getByRole('button', { name: 'Save with acknowledgment', exact: true }).click();
    return (await answer).status();
  };
  await page.goto(`/records/retention/${cse!.id}`);
  await expect(page.getByRole('heading', { level: 1, name: `Retention policy: ${cse!.name}` })).toBeVisible();
  await expect(main(page).getByTestId('signature-level-panel')).toBeVisible();
  const refused = await propose();
  expect(refused, 'no holder acknowledgment: refused').toBe(409);
  const needed = main(page).getByTestId('retention-holder-needed');
  await expect(needed).toContainText('A holder must acknowledge this period');
  await expect(needed).toContainText('A person with the right to acknowledge a retention floor must approve a shorter period.');
  const proposalsBefore = items<{ id: string; status?: string }>((await apiJson(page, 'GET', '/api/v1/records/proposals')).body).length;
  await net.check('/records/retention/:id as Avery (shorter period refused 409 until a holder acknowledges)');
  // Ada (holder of retention.acknowledge_floor on all sites: the custom role of the F1133 amendment) records the acknowledgment
  await ap.goto(`/records/retention/${cse!.id}`);
  const hc = main(ap).getByTestId('retention-holder-card');
  await expect(hc.getByRole('heading', { name: 'Acknowledge a shorter period' })).toBeVisible();
  const hf = form(ap, 'retention-holder-ack');
  await hf.locator('#ha-pv').fill(String(months));
  await hf.locator('#ha-pu').selectOption('month');
  await hf.locator('#ha-reason').fill(why);
  await hf.getByRole('button', { name: 'Record acknowledgment', exact: true }).click();
  await expect(hc.getByRole('status')).toContainText('Acknowledgment recorded. A proposal of the same period now joins it.');
  await adaNet.check('/records/retention/:id as Ada (holder acknowledgment)');
  // Avery proposes again: the proposal joins the acknowledgment
  await page.reload();
  const joined = await propose();
  expect(joined, 'with the holder acknowledgment: accepted').toBe(200);
  await expect(page.locator('.ww-toastregion').getByText('Version proposed. Another administrator must approve it before it applies.')).toBeVisible();
  const props = items<{ id: string; status?: string; periodValue?: number }>((await apiJson(page, 'GET', '/api/v1/records/proposals')).body);
  expect(props.length, 'one more proposal (API)').toBe(proposalsBefore + 1);
  const mine = props.find((p) => JSON.stringify(p).includes(stamp)) ?? props[props.length - 1];
  const approved = await apiWrite<unknown>(ap, 'POST', `/api/v1/records/proposals/${mine.id}/approve`, {}, opId());
  expect(approved.status, `Ada approves the proposal (API set-up): ${JSON.stringify(approved.body)}`).toBe(200);
  const banner = JSON.stringify((await apiJson(page, 'GET', '/api/v1/records/record-types')).body);
  expect(banner.includes(`acknowledged by ${ada.name} on`), 'the record type names the holder acknowledgment (API)').toBe(true);
  console.log(`signature-levels reads by Avery on the retention page: ${JSON.stringify(levelsSeen)}`);
  expect(levelsSeen.length, 'the retention page asked the signature levels').toBeGreaterThan(0);
  expect(levelsSeen.filter((x) => !x.endsWith(' 200')), 'every signature-levels read answered 200 (R6-D4)').toEqual([]);
  await net.check('/records/retention/:id as Avery (proposal joined the acknowledgment)');

  // ---- 9. audit packet of kind pack_record requested by hand-over from the incident, then downloaded ----
  await ap.goto(`/records/pack/${INCIDENT}/${incId}`);
  await main(ap).getByRole('link', { name: 'Request packet' }).click();
  await expect(ap).toHaveURL(/\/reports\/packets\?record=pack_record/);
  await expect(ap.getByRole('heading', { name: 'Audit packets', level: 1 })).toBeVisible();
  const pk = form(ap, 'rpt-packet-form');
  await expect(pk.locator('#pk-type')).toHaveValue('pack_record');
  await expect(pk).toContainText(`Pack record ${incTitle}`);
  await pk.getByRole('button', { name: 'Create packet', exact: true }).click();
  await expect(ap.locator('.ww-toastregion').getByText(`Packet requested for Pack record ${incTitle}.`, { exact: false })).toBeVisible();
  const prow = main(ap).locator('tbody tr').filter({ hasText: `Pack record ${incTitle}` }).first();
  await expect(prow).toBeVisible();
  const dl = prow.getByRole('link', { name: 'Download packet (ZIP)' });
  await expect(dl).toBeVisible({ timeout: 180_000 });
  const download = ap.waitForEvent('download');
  await dl.click();
  const file = await download;
  const path = await file.path();
  const zip = readFileSync(path!);
  console.log(`packet ${file.suggestedFilename()} ${zip.length} bytes`);
  expect(`${zip.length > 100}|${zip.subarray(0, 2).toString('latin1')}`, 'a ZIP was downloaded').toBe('true|PK');
  await adaNet.check('/reports/packets as Ada (packet by hand-over, ready, downloaded)');

  // ---- 10. Ada's home page: the safety and compliance page, eleven tiles, "Not set up" where no source is on ----
  await ap.goto('/');
  await expect(main(ap).getByRole('heading', { name: 'Safety compliance', level: 2 })).toBeVisible();
  await expect(main(ap)).toContainText('The page your role opens with. Each figure is counted live over your sites; a tile that says Not set up has no source switched on.');
  const grid = main(ap).getByRole('list', { name: 'Safety compliance' });
  const tiles = grid.locator('article.rpt-tile');
  await expect(tiles).toHaveCount(11);
  const tileText: Record<string, string> = {};
  for (const t of await tiles.all()) tileText[(await t.getAttribute('data-tile')) ?? '?'] = (await t.innerText()).replace(/\s+/g, ' ');
  console.log(`tiles: ${JSON.stringify(tileText)}`);
  const expected = ['safety.inspections_overdue', 'safety.procedures_gaps', 'permit_board', 'safety.open_lockouts', 'safety.trucks_cranes_out_of_service',
    'safety.crane_certifications_overdue', 'safety.certs_training_expiring', 'safety.incidents_open', 'safety.inspections_due_soon', 'safety.open_deviations', 'safety.reviews_pending'];
  expect(Object.keys(tileText).sort(), 'the eleven registered tiles').toEqual([...expected].sort());
  // the equipment pack (trucks and cranes) is not switched on by this chain: its two tiles have no source when it is off
  await page.goto('/admin/packs');
  // Run 12 Gate 4 (disclosed amendment, F1133 follow-on): wait for the heading and the site row before reading it (count() does not wait;
  // the read ran before the rows loaded and gave on: false while run12-r4 had switched safety_equipment on); the assertion is unchanged
  await expect(page.getByRole('heading', { name: 'Pack switches', level: 1 })).toBeVisible();
  const equipRow = main(page).locator('section[data-pack="safety_equipment"] tbody tr').filter({ hasText: site.name });
  await expect(equipRow).toBeVisible();
  const equipOn = await equipRow.getByText('Active', { exact: true }).count() > 0;
  for (const code of ['safety.trucks_cranes_out_of_service', 'safety.crane_certifications_overdue']) {
    expect(tileText[code].includes('Not set up'), `${code}: "Not set up" exactly when safety_equipment is off (on: ${equipOn})`).toBe(!equipOn);
  }
  for (const code of ['safety.incidents_open', 'safety.open_lockouts', 'permit_board']) expect(tileText[code], `${code} has a figure`).not.toContain('Not set up');
  const openInc = (await recordsOf(ap, INCIDENT)).items.filter((x) => x.status === 'open' || x.status === 'investigating').length;
  const figure = await main(ap).locator('article.rpt-tile[data-tile="safety.incidents_open"] .rpt-fig').innerText();
  expect(Number(figure.replace(/[^\d]/g, '')), 'Open incidents = open + investigating incidents visible to Ada (API list)').toBe(openInc);
  await adaNet.check('/ as Ada (safety and compliance page)');
  await net.check('/admin/packs (equipment state read)');
  await adaS.ctx.close();
});

// ================================================================================================ 2. negative (excluded from the watch-run)

test('Run 12 R6 negative: a PPE training signed with Understanding demonstrated not ticked is refused naming the field and nothing locks @demo', async ({ browser }) => {
  expect(existsSync(peopleFile()), afterChain('the people of the chain')).toBe(true);
  const p = JSON.parse(readFileSync(peopleFile(), 'utf8')) as People;
  const { ctx, page } = await signedIn(browser, p.ada);
  const net = watch(page);
  const today = siteParts(new Date()).date;
  await page.goto(`/records/pack/${TRAINING}/new`);
  const tn = form(page, 'pack-record-new');
  await tn.getByLabel(/^Title/).fill(`PPE training negative ${stamp}`);
  await tn.getByLabel(/^Site/).selectOption(p.siteId);
  await expect(tn.getByLabel(/^Employee/)).toHaveJSProperty('tagName', 'SELECT'); // Run 12 R6b (R6-D3): the site's people answered
  await tn.getByLabel(/^Employee/).selectOption({ label: p.tess.name });
  await tn.getByLabel(/^Trained on/).fill(today);
  await tn.getByRole('button', { name: 'Create', exact: true }).click();
  await expect(page).toHaveURL(new RegExp(`/records/pack/${TRAINING}/[0-9a-f-]{36}$`));
  const id = page.url().split('/').pop()!;
  net.allow('POST', new RegExp(`/api/v1/pack-records/${id}/signatures$`), [422]);
  await slotDialog(page, 'Sign slot 1', p.ada);
  const missing = main(page).getByTestId('pack-certify-missing');
  await expect(missing).toContainText('Complete these before certifying');
  await expect(missing.getByRole('listitem')).toHaveText(['Understanding demonstrated']);
  const r = await rec(page, id);
  expect(`${r.status}|${r.lockedAt}|${(await sigs(page, id)).length}`, 'nothing persisted: draft, not locked, no signature (API)').toBe('draft|null|0');
  await net.check('/records/pack/ppe_training/:id (negative: must be true, one allow-listed 422)');
  await ctx.close();
});

// ================================================================================================ 3. route sweep of the R6 routes

test('Run 12 R6 route sweep: the R6 routes open with no page error and no failed request @demo', async ({ browser }) => {
  test.setTimeout(300_000);
  expect(existsSync(peopleFile()), afterChain('the people of the chain')).toBe(true);
  const p = JSON.parse(readFileSync(peopleFile(), 'utf8')) as People;
  const { ctx, page } = await signedIn(browser, p.ada);
  const assess = (await recordsOf(page, ASSESS)).items[0];
  const train = (await recordsOf(page, TRAINING)).items[0];
  const inc = (await recordsOf(page, INCIDENT)).items.find((x) => x.status === 'closed');
  const parts = items<{ id: string; partNumber: string }>((await apiJson(page, 'GET', '/api/v1/parts?q=R6-SDS-')).body);
  const reqs = p.requestId ? [{ id: p.requestId }] : [];
  const types = items<{ id: string; code: string }>((await apiJson(page, 'GET', '/api/v1/records/record-types')).body);
  const cse = types.find((t) => /^safety_permits.*_permit_cse_entry$/.test(t.code));
  const routes = [
    `/records/pack/${ASSESS}`, ...(assess ? [`/records/pack/${ASSESS}/${assess.id}`] : []), `/records/pack/${ASSESS}/new`,
    `/records/pack/${TRAINING}`, ...(train ? [`/records/pack/${TRAINING}/${train.id}`] : []),
    `/records/pack/${INCIDENT}`, ...(inc ? [`/records/pack/${INCIDENT}/${inc.id}`] : []), `/records/pack/${INCIDENT}/new`,
    '/safety/incidents', '/safety/dashboard', '/', ...(parts[0] ? [`/parts/${parts[0].id}`] : []), `/parts/sds/areas/${p.locationId}`,
    ...(reqs[0] ? [`/requests/${reqs[0].id}`] : []), '/reports/packets', ...(cse ? [`/records/retention/${cse.id}`] : []), '/records/retention',
  ];
  const errors: string[] = [];
  page.on('pageerror', (e) => errors.push(`${page.url()}: ${e.message}`));
  const net = watch(page);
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
  console.log(`route sweep: ${routes.length} routes swept`);
  expect(`${!!assess}|${!!train}|${!!inc}|${!!parts[0]}|${!!reqs[0]}|${!!cse}`, afterChain('the chain data exists')).toBe('true|true|true|true|true|true');
  expect(failures, 'routes with failed requests').toEqual([]);
  expect(errors, 'page errors').toEqual([]);
  await ctx.close();
});

// ================================================================================================ 4. @phone

// Run 17 R1 (FX17-4, F1914): this phone-width check reads the data this file's chain test makes, so it runs right after the chain in the
// demo project (serial file) with the Pixel 7 device; the file is self-contained and passes alone and in any order.
test.describe('phone width after the chain', () => {
test.use(PHONE);
test('@demo phone: Run 12 R6: the incident detail and the convert-to-incident form fit the width (Pixel 7, then 320 px)', async ({ page, browser }) => {
  expect(existsSync(peopleFile()), afterChain('the people of the chain')).toBe(true);
  const p = JSON.parse(readFileSync(peopleFile(), 'utf8')) as People;
  // a fresh safety concern to convert (API set-up by Avery: the form is opened and measured, then cancelled)
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const made = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/requests', {
    siteId: p.siteId, locationId: p.locationId, assetId: null, description: `Oil on the floor by the press, slip risk ${stamp}`, suggestedUrgency: 'normal', safetyConcern: true,
  }, opId());
  expect(made.status, `safety request (API set-up): ${JSON.stringify(made.body)}`).toBeLessThan(300);
  const ctx = await browser.newContext({ baseURL: test.info().project.use.baseURL, ...test.info().project.use, ...PHONE });
  const ap = await ctx.newPage();
  await signIn(ap, 'acme', p.ada.email, p.ada.name, p.ada.password);
  const net = watch(ap);
  const inc = (await recordsOf(ap, INCIDENT)).items.find((x) => x.status === 'closed');
  expect(!!inc, afterChain('a closed incident')).toBe(true);
  for (const width of [ap.viewportSize()!.width, 320]) {
    await ap.setViewportSize({ width, height: 800 });
    await ap.goto(`/records/pack/${INCIDENT}/${inc!.id}`);
    await expect(ap.getByRole('heading', { level: 1, name: inc!.title })).toBeVisible();
    await expect(main(ap).getByRole('table', { name: 'Signature slots of this record' })).toBeVisible();
    await fits(ap, `incident detail at ${width} px`);
    await ap.goto(`/requests/${made.body.id}`);
    await main(ap).getByRole('group', { name: 'Request actions' }).getByRole('button', { name: 'Convert to incident', exact: true }).click();
    const cv = form(ap, 'request-convert-incident');
    await expect(cv.getByLabel(/^Incident type/)).toBeVisible();
    await expect(cv.getByRole('button', { name: 'Convert to incident', exact: true })).toBeInViewport();
    await fits(ap, `convert-to-incident form at ${width} px`, cv);
    const geo = await cv.evaluate((f) => {
      const dlg = f.closest('[role="dialog"]') as HTMLElement | null;
      const r = (e: Element | null) => (e ? (({ x, width: w }) => ({ x: Math.round(x), right: Math.round(x + w), w: Math.round(w) }))(e.getBoundingClientRect()) : null);
      const leaves = [...(dlg ?? f).querySelectorAll('*')].filter((e) => !e.children.length)
        .map((e) => ({ tag: `${e.tagName.toLowerCase()}#${e.id}`, w: Math.round(e.getBoundingClientRect().width), min: Math.round(parseFloat(getComputedStyle(e).minWidth) || 0) }))
        .sort((a, b) => b.w - a.w).slice(0, 4);
      return { inner: window.innerWidth, doc: document.documentElement.scrollWidth, form: r(f), dialog: r(dlg), card: r(dlg?.firstElementChild ?? null), widest: leaves };
    });
    console.log(`convert dialog at ${width} px: ${JSON.stringify(geo)}`);
    // Run 12 R6b (D1-D5 fixed, R6-D5): with the convert dialog open the layout viewport stays the device width and the dialog and its form fit
    const out = geo.inner > width + 1 || geo.doc > width + 1 || geo.form!.x < 0 || geo.form!.right > width + 1 || (geo.dialog?.right ?? 0) > width + 1;
    if (out) console.log(`R6-D5 at ${width} px: elements wider than main ${JSON.stringify((await wider(ap)).wide.slice(0, 10))}`);
    expect(`${geo.inner}|${geo.doc}|${out}`, `the convert dialog fits at ${width} px (R6-D5)`).toBe(`${width}|${width}|false`);
    await fits(ap, `request detail with the convert dialog at ${width} px`);
    await cv.getByRole('button', { name: 'Cancel', exact: true }).click();
  }
  await net.check('@phone incident detail, convert form');
  await ctx.close();
});
});
