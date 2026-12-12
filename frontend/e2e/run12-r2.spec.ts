import { Browser, BrowserContext, Locator, Page, expect, test } from '@playwright/test';
import { readFileSync } from 'node:fs';
import { freshCode, signIn, stateFile } from './support';
import { PHONE, afterChain } from './support-run12';
import { apiJson } from './support-r2a';
import { firstSite, fitsWidth, selectByText } from './support-r2b';
import { ADMIN, Person, apiWrite, invitedPerson, main, opId, watch } from './support-run5a';

// Run 12 R2 E2E and runtime validation (QA11). Permits on the one permit core (SAF-01, SAF-47 to SAF-53): pack permit templates, the New
// permit form (a draft with gaps), signing refused while a required field is empty (every empty field named), the named signer holding the
// role through a role template instance, append-only entries after signing, cancel with entries at cancel, a problem entry and a decision for a
// depends_on child, the print page with its QR target, the permit board (including a permit past its end), the program review list, and a hot
// work permit on a covered-process asset whose cancel is refused before the 30-minute minimum wait. Live stack (scripts/dev/stack.ps1,
// production build on the static server, /api proxied), seeded organization acme, shipped packs safety_energy_control and safety_permits
// loaded at the database reset. People: Avery Admin (Administrator; creates the permits), Eli Entry (an Administrator invited for this run:
// the named entry supervisor, hot work issuer and fire watch through role template instances at North Plant).
// Set-up through the product API with a signed-in session, never SQL (disclosed): publishing the pack templates' version 1 drafts (a person
// publishes them, SAF-01 AC1), two assets at the seeded place of CWP-01, the protected flag safety.hot_work_covered_process on one of them, the
// issuer and fire watch instances for Eli (the entry supervisor one is made through the UI), one complete confined-space permit with a
// duration of 1 minute signed through the API (it is past its end when the board is read), and one depends_on child permit (no link screen).
//   1. chained happy path (the RV watch-run, @demo):
//      pack families switched on at North Plant through /admin/packs (energy control, confined spaces, hot work, permits; a notice is
//      confirmed when one is asked; already-on switches are recorded as already done);
//      Entry Supervisor instantiated for Eli at North Plant through /admin/access/role-templates;
//      a confined-space permit created THROUGH THE NEW PERMIT FORM with "Rescue and emergency services" left empty (the draft saves);
//      BLOCKED PATH 1: slot 1 signing refused naming the empty field; nothing persisted (API: slot unsigned, pending);
//      the field filled and saved; Eli (the named entry supervisor) signs slot 1 -> current; Eli adds a "Test results" entry;
//      Eli cancels with a "Problems noted" entry and keeps the depends_on child open -> cancelled (API: entries, child still pending);
//      the print page shows the QR target /permits/{id};
//      BLOCKED PATH 2: a hot work permit from the internal template on the covered-process asset is refused (permit_mode_selected_by_asset)
//      and nothing is stored (API); the offered group creates the covered permit; its fields are completed; Eli signs; Eli records "Hot work
//      ended at" now; the cancel is refused before the 30-minute wait with the earliest site time visible (API: still current);
//      the board shows the hot work permit (Current), the kept child (Pending signatures) and the past-end permit (Past end, not cancelled);
//      the program review list shows the cancelled confined-space permit with its problems.
//   2. negative: the New permit form without a subject names the field and creates nothing (API).
//   3. route sweep of the permit routes (the R6 route sweep does not read the lazy permits children).
//   4. @phone (Pixel 7): the permit board and a print page fit the phone width.
// Failed requests (status >= 400 or request failed) are counted per page; deliberate refusals are allow-listed by method, path and status.

test.describe.configure({ mode: 'serial' });

// Run 16 R3 (FX16-4): the chain data of the demo project must exist (one precondition and message for the whole file)

const stamp = Date.now().toString(36);
const STAMP = stamp.toUpperCase();
const ZONE = 'America/Chicago'; // the seeded site zone of North Plant
const CSE = 'Confined space entry permit';
const HOT_COVERED = 'Hot work permit, covered process area';
const HOT_INTERNAL = 'Hot work permit, internal';
const PACKS = ['safety_energy_control', 'safety_confined_space', 'safety_hot_work', 'safety_permits'];
const items = <T>(b: unknown): T[] => (Array.isArray(b) ? (b as T[]) : ((b as { items?: T[] })?.items ?? []));
const form = (page: Page, key: string) => page.locator(`form[data-ww-form="${key}"]`);
const esc = (s: string) => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');

/** Site-local date and minute (America/Chicago) of the machine clock now: the "today" of date fields and the value of a datetime field. */
function siteNow(): { date: string; minute: string } {
  const p = Object.fromEntries(new Intl.DateTimeFormat('en-CA', { timeZone: ZONE, year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' })
    .formatToParts(new Date()).map((x) => [x.type, x.value]));
  return { date: `${p['year']}-${p['month']}-${p['day']}`, minute: `${p['year']}-${p['month']}-${p['day']}T${p['hour']}:${p['minute']}` };
}

type Slot = { slotNo: number; meaning: string; signedByUserId?: string | null; signedByName?: string | null; signedAt?: string | null };
type Entry = { id: string; fieldKey: string; entrySeq: number; value: unknown; testerLabel?: string | null; enteredBy: string };
type Permit = { id: string; status: string; name: string; permitNumber?: string | null; permitTemplateVersionId?: string | null; rowVersion: number; slots: Slot[];
  fieldValues?: Record<string, unknown> | null; entries?: Entry[] | null; children?: { permitId: string; status: string }[] | null; templateCode?: string | null; cancelReason?: string | null };
type BoardRow = { id: string; permitNumber?: string | null; templateName: string; boardState: string; status: string; minutesLeft?: number | null };
type Asset = { id: string; tag: string; name: string; classId: string; locationId: string };
type Version = { id: string; versionNo: number; state: string };

const permit = async (page: Page, id: string) => (await apiJson<Permit>(page, 'GET', `/api/v1/permits/${id}`)).body;
const board = async (page: Page, siteId: string) => items<BoardRow>((await apiJson(page, 'GET', `/api/v1/permits?siteId=${siteId}`)).body);

async function userIdOf(page: Page, fullName: string): Promise<string> {
  const u = items<{ id: string; fullName: string }>((await apiJson(page, 'GET', '/api/v1/users?pageSize=200')).body).find((x) => x.fullName === fullName);
  expect(u, fullName).toBeTruthy();
  return u!.id;
}

/** An asset at the seeded place of CWP-01 (API set-up), optionally with one protected pack flag (set by a person). */
async function assetAtCwp(page: Page, name: string, tag: string, flag: string | null): Promise<Asset> {
  const r = await apiJson<unknown>(page, 'GET', '/api/v1/assets?search=CWP-01&page=1&pageSize=25');
  const cwp = items<{ id: string; tag: string }>(r.body).find((x) => x.tag === 'CWP-01');
  expect(cwp, 'the seeded asset CWP-01').toBeTruthy();
  const c = (await apiJson<Asset>(page, 'GET', `/api/v1/assets/${cwp!.id}`)).body;
  const made = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/assets', {
    id: null, name, classId: c.classId, locationId: c.locationId, parentAssetId: null, tag, description: null, manufacturer: null, model: null,
    serialNumber: null, criticalityLevelId: null, safetyCritical: false, installDate: null, purchaseDate: null, purchaseCost: null, replacementValue: null, supplierName: null,
    catchAll: false, quickCreate: false, acknowledgedWarnings: ['similar_name', 'duplicate_serial', 'naming_convention', 'parent_other_location'], clientTime: null, deviceId: null,
  });
  expect(made.status, JSON.stringify(made.body)).toBeLessThan(300);
  if (flag) {
    const f = await apiWrite<unknown>(page, 'POST', `/api/v1/assets/${made.body.id}/flags`, { code: flag, note: `E2E Run 12 R2 ${stamp}` }, opId());
    expect(f.status, JSON.stringify(f.body)).toBeLessThan(300);
  }
  return (await apiJson<Asset>(page, 'GET', `/api/v1/assets/${made.body.id}`)).body;
}

/** The pack permit templates by name; each one's version 1 draft is published (a person publishes it, SAF-01 AC1) when none is published yet. */
async function publishedTemplates(page: Page): Promise<Record<string, { id: string; versionId: string }>> {
  const out: Record<string, { id: string; versionId: string }> = {};
  const list = items<{ id: string; name: string }>((await apiJson(page, 'GET', '/api/v1/checklists/permit-templates')).body);
  for (const name of [CSE, HOT_COVERED, HOT_INTERNAL]) {
    const t = list.find((x) => x.name === name);
    expect(t, `the pack permit template "${name}" (materialized at switch-on)`).toBeTruthy();
    let versions = (await apiJson<{ versions?: Version[] }>(page, 'GET', `/api/v1/checklists/permit-templates/${t!.id}`)).body.versions ?? [];
    if (!versions.some((v) => v.state === 'published')) {
      const draft = versions.filter((v) => v.state === 'draft').sort((a, b) => b.versionNo - a.versionNo)[0];
      expect(draft, `a draft version of "${name}"`).toBeTruthy();
      const pub = await apiWrite<unknown>(page, 'POST', `/api/v1/checklists/permit-template-versions/${draft!.id}/publish`, { effectiveFrom: null }, opId());
      expect(pub.status, `publish "${name}": ${JSON.stringify(pub.body)}`).toBeLessThan(300);
      versions = (await apiJson<{ versions?: Version[] }>(page, 'GET', `/api/v1/checklists/permit-templates/${t!.id}`)).body.versions ?? [];
    }
    const v = versions.filter((x) => x.state === 'published').sort((a, b) => b.versionNo - a.versionNo)[0];
    out[name] = { id: t!.id, versionId: v.id };
  }
  return out;
}

async function signedIn(browser: Browser, who: { email: string; name: string; password?: string }): Promise<{ ctx: BrowserContext; page: Page }> {
  const ctx = await browser.newContext({ baseURL: test.info().project.use.baseURL });
  const page = await ctx.newPage();
  await signIn(page, 'acme', who.email, who.name, who.password);
  return { ctx, page };
}

/** The signature dialog (scr-sig-dialog): asks only what the live policy asks (nothing, password or PIN, or password and code). */
async function signThroughDialog(page: Page, who: { email: string; password: string }): Promise<void> {
  const dlg = page.getByRole('dialog').filter({ has: page.locator('form[data-ww-form="sig-dialog"]') }).first();
  const sign = dlg.getByRole('button', { name: 'Sign', exact: true });
  await expect(sign).toBeEnabled(); // the policy is read before the button is enabled
  const secret = dlg.getByLabel(/^(Password|Your password or PIN)/);
  if (await secret.count()) await secret.first().fill(who.password);
  const code = dlg.getByLabel(/^Authenticator code/);
  if (await code.count()) {
    const file = stateFile('acme', who.email);
    await code.fill(await freshCode(page, file, readFileSync(file, 'utf8').trim()));
  }
  await sign.click();
}

/** A fresh authenticator code of a person (the step is recorded so a code is never sent twice). */
async function codeOf(page: Page, email: string): Promise<string> {
  const file = stateFile('acme', email);
  return freshCode(page, file, readFileSync(file, 'utf8').trim());
}

/**
 * Signs a permit slot through the detail page (Sign -> scr-sig-dialog), through the UI only. Run 12 R2e (D-R2-1 fixed): a permit slot is
 * always signed Part 11 style (PermitSignaturePort, fork K667), so the dialog must ask for the password AND the authenticator code for the
 * permit slot; both are entered and the slot signs with no refusal. No API fallback and no allow-listed 403 signature_factor_required: a
 * refusal now fails the page's failed-request check.
 */
async function signSlot(page: Page, who: { email: string; password: string }, permitId: string, slotNo: number, meaning: string): Promise<'ui'> {
  await main(page).getByRole('button', { name: `Sign slot ${slotNo}: ${meaning}` }).click();
  const dlg = page.getByRole('dialog').filter({ has: page.locator('form[data-ww-form="sig-dialog"]') }).first();
  // Run 12 R2e (D-R2-1 fixed): the dialog asks for both factors of the permit slot (never "Tap Sign" alone)
  await expect(dlg.getByLabel(/^Password/), `the Sign dialog of /permits/${permitId} slot ${slotNo} asks for the password`).toBeVisible();
  await expect(dlg.getByLabel(/^Authenticator code/), `the Sign dialog of /permits/${permitId} slot ${slotNo} asks for the authenticator code`).toBeVisible();
  await signThroughDialog(page, who);
  await expect(main(page).getByRole('status').filter({ hasText: `Slot ${slotNo} signed.` })).toBeVisible();
  await expect(main(page).getByRole('alert').filter({ hasText: 'Enter your password and the 6-digit code from your authenticator app.' })).toHaveCount(0);
  return 'ui';
}

/** Switches a pack on at the site through /admin/packs (a notice is read and confirmed when the server asks); "already" when it was on. */
async function switchOnAt(page: Page, net: ReturnType<typeof watch>, code: string, siteName: string): Promise<'now' | 'already'> {
  const card = main(page).locator(`section[data-pack="${code}"]`);
  await expect(card).toBeVisible();
  const row = card.locator('tbody tr').filter({ hasText: siteName });
  const setOn = row.getByRole('button', { name: 'Set site override on' });
  if (!(await setOn.count())) return 'already';
  net.allow('POST', /\/api\/v1\/packs\/[^/]+\/switch$/, [422]); // notice_confirmation_required: the notice dialog is shown, then the switch is resent
  await setOn.click();
  const reasonDlg = page.getByRole('dialog');
  await reasonDlg.getByLabel(/^Reason for change/).fill(`E2E Run 12 R2 ${code} at ${siteName} ${stamp}`);
  await reasonDlg.getByRole('button', { name: 'Set site override on' }).click();
  const notice = page.getByRole('dialog').filter({ hasText: 'Confirm the applicability notice' });
  const active = row.getByText('Active', { exact: true });
  await expect(notice.or(active)).toBeVisible();
  if (await notice.isVisible()) {
    console.log(`pack switch ${code}: the applicability notice was asked and confirmed`);
    await notice.getByRole('button', { name: 'I have read the notice' }).click();
  }
  await expect(active).toBeVisible();
  return 'now';
}

/** Fills the permit field inputs of a form by label (fields are labelled by their template label). */
async function fillFields(scope: Locator, values: [RegExp | string, string, 'text' | 'select'][]): Promise<void> {
  for (const [label, value, kind] of values) {
    const input = typeof label === 'string' ? scope.getByLabel(label, { exact: true }) : scope.getByLabel(label);
    if (kind === 'select') await input.selectOption({ label: value });
    else await input.fill(value);
  }
}

// ================================================================================================ 1. chained happy path

test('Run 12 R2 chain: families on -> entry supervisor role -> confined-space permit through the form with a gap -> signing refused naming the field -> named supervisor signs -> entry -> cancel with problems and a kept child -> print QR -> hot work mode refusal -> covered permit -> minimum wait refusal -> board -> program review @demo', async ({ page, browser }) => {
  test.setTimeout(900_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const site = await firstSite(page);
  const eli: Person = await invitedPerson(page, browser, 'Administrator', stamp, 'Eli Entry');
  const eliId = await userIdOf(page, eli.name);

  // ---- 1. pack families on at North Plant ----
  await page.goto('/admin/packs');
  await expect(page.getByRole('heading', { name: 'Pack switches', level: 1 })).toBeVisible();
  const switched: string[] = [];
  for (const code of PACKS) switched.push(`${code}:${await switchOnAt(page, net, code, site.name)}`);
  console.log(`pack switches at ${site.name}: ${switched.join(', ')}`);
  const sw = items<{ code: string; sites: { siteId: string; effective: boolean }[] }>((await apiJson(page, 'GET', '/api/v1/packs/switches')).body);
  for (const code of PACKS) expect(sw.find((p) => p.code === code)?.sites.find((s) => s.siteId === site.id)?.effective, `${code} effective at ${site.name} (API)`).toBe(true);
  await net.check(`/admin/packs (${switched.join(', ')})`);

  // ---- set-up (API): the pack templates published, the two assets ----
  const tpl = await publishedTemplates(page);
  const tank = await assetAtCwp(page, `Mixing tank ${stamp}`, `MT-${STAMP}`, null);
  const hot = await assetAtCwp(page, `Reactor line ${stamp}`, `RL-${STAMP}`, 'safety.hot_work_covered_process');

  // ---- 2. Entry Supervisor instantiated for Eli at North Plant (role templates admin screen) ----
  await page.goto('/admin/access/role-templates');
  await expect(page.getByRole('heading', { name: 'Role templates', level: 1 })).toBeVisible();
  const es = main(page).locator('section[data-template="entry_supervisor"]');
  await es.getByRole('button', { name: 'Instantiate Entry Supervisor' }).click();
  const ri = form(page, 'role-template-instance');
  await ri.getByLabel(/^Person/).selectOption({ label: eli.name });
  await ri.getByLabel(/^Site/).selectOption({ label: site.name });
  await ri.getByLabel(/^Reason/).fill(`Entry supervisor at ${site.name} ${stamp}`);
  await ri.getByRole('button', { name: 'Instantiate' }).click();
  await expect(main(page).getByText(`Entry Supervisor given to ${eli.name}.`)).toBeVisible();
  await expect(es.locator('tbody tr').filter({ hasText: eli.name })).toContainText(`Entry supervisor at ${site.name} ${stamp}`);
  await net.check('/admin/access/role-templates (Entry Supervisor for Eli)');
  for (const code of ['issuer', 'fire_watch']) {
    const made = await apiWrite<unknown>(page, 'POST', `/api/v1/role-templates/${code}/instances`, { userId: eliId, siteId: site.id, reason: `E2E Run 12 R2 ${code} ${stamp}` }, opId());
    expect(made.status, `${code} instance for Eli (API set-up): ${JSON.stringify(made.body)}`).toBeLessThan(300);
  }

  // ---- set-up (API): a complete confined-space permit of 1 minute, signed by Eli: it is past its end when the board is read ----
  const today = siteNow().date;
  const cseValues = (number: string): Record<string, unknown> => ({
    space: `Tank ${number}`, purpose: 'Inspect the agitator', entry_date: today, entrants: 'R. Diaz', attendants: 'K. Moe', entry_supervisor: eliId,
    hazards: 'Oxygen deficiency', isolation_measures: 'Blinds on inlet and outlet', acceptable_conditions: 'O2 19.5 to 23.5 percent', rescue_services: 'Site rescue team',
    communication: 'Radio channel 4', equipment: 'Four-gas meter', other_information: 'None', additional_permits: 'None',
  });
  const pastNo = `E2E-CSE-END-${STAMP}`;
  const past = await apiWrite<Permit>(page, 'POST', '/api/v1/permits', {
    id: null, permitTemplateVersionId: tpl[CSE].versionId, templateGroup: null, subjectKind: 'asset', subjectId: tank.id, permitNumber: pastNo,
    fieldValues: cseValues(pastNo), requestedDurationMinutes: 1,
  }, opId());
  expect(past.status, JSON.stringify(past.body)).toBeLessThan(300);

  const eliS = await signedIn(browser, eli);
  const eliNet = watch(eliS.page);
  // a permit slot signature asks for the password and the authenticator code (403 signature_factor_required otherwise)
  const pastSigned = await apiWrite<Permit>(eliS.page, 'POST', `/api/v1/permits/${past.body.id}/slots/1/sign`,
    { password: eli.password, secondFactorCode: await codeOf(eliS.page, eli.email), rowVersion: past.body.rowVersion }, opId());
  expect(pastSigned.status, `the 1-minute permit signed by Eli (API set-up): ${JSON.stringify(pastSigned.body)}`).toBeLessThan(300);
  expect(pastSigned.body.status, 'the 1-minute permit is current (API)').toBe('current');

  // ---- 3. confined-space permit through the New permit form, "Rescue and emergency services" left empty ----
  const cseNo = `E2E-CSE-${STAMP}`;
  await page.goto('/permits/new');
  await expect(page.getByRole('heading', { name: 'New permit', level: 1 })).toBeVisible();
  const nf = form(page, 'prm-new');
  await nf.getByRole('combobox', { name: /^Permit\s+Required/ }).selectOption({ label: CSE });
  await expect(nf.getByLabel(/^Space to be entered/)).toBeVisible();
  await expect(nf.getByTestId('prm-duration-max')).toHaveText('At most 480 minutes for this permit.');
  await nf.getByRole('searchbox', { name: /^Asset/ }).fill(tank.name);
  await nf.getByRole('searchbox', { name: /^Asset/ }).press('Enter');
  await expect(nf.locator('#pn-asset option').filter({ hasText: tank.name })).toHaveCount(1);
  await selectByText(nf.locator('#pn-asset'), new RegExp(esc(tank.name)));
  await nf.getByLabel(/^Permit number/).fill(cseNo);
  await nf.getByLabel(/^Duration \(minutes\)/).fill('240');
  await fillFields(nf, [
    [/^Space to be entered/, `Mixing tank ${stamp}`, 'text'], [/^Purpose of entry/, 'Clean the baffles', 'text'], [/^Date of entry/, today, 'text'],
    [/^Authorized entrants/, 'R. Diaz, T. Lee', 'text'], [/^Attendants/, 'K. Moe', 'text'], [/^Entry supervisor/, eli.name, 'select'],
    [/^Hazards/, 'Oxygen deficiency; residual product', 'text'], [/^Isolation and control measures/, 'Blinds on inlet and outlet; agitator locked out', 'text'],
    [/^Acceptable entry conditions/, 'O2 19.5 to 23.5 percent; LEL below 10 percent', 'text'], [/^Communication procedures/, 'Radio channel 4', 'text'],
    [/^Equipment/, 'Four-gas meter, tripod and winch', 'text'], [/^Other information/, 'None', 'text'], [/^Additional permits/, 'None', 'text'],
  ]);
  await nf.getByRole('button', { name: 'Save draft' }).click();
  await expect(page).toHaveURL(/\/permits\/[0-9a-f-]{36}$/);
  const cseId = page.url().split('/').pop()!;
  await expect(page.getByRole('heading', { level: 1, name: `${CSE} ${cseNo}` })).toBeVisible();
  await expect(main(page).locator('.ww-sub').first()).toContainText('Pending');
  const draft = await permit(page, cseId);
  expect(`${draft.status}|${draft.permitNumber}|${'rescue_services' in (draft.fieldValues ?? {})}|${draft.fieldValues?.['entry_supervisor']}`,
    'draft stored with the gap: pending, number, no rescue services, Eli named (API)').toBe(`pending|${cseNo}|false|${eliId}`);
  await net.check('/permits/new (confined-space draft with a gap)');

  // ---- 4. BLOCKED PATH 1: signing refused while a required field is empty; the field is named ----
  net.allow('POST', new RegExp(`/api/v1/permits/${cseId}/slots/1/sign$`), [422]);
  await main(page).getByRole('button', { name: 'Sign slot 1: Entry authorized' }).click();
  await signThroughDialog(page, { email: ADMIN.email, password: readPassword() });
  const fieldsCard = main(page).locator('section').filter({ has: page.getByRole('heading', { name: 'Fields', level: 2 }) });
  const refused = fieldsCard.getByRole('alert');
  await expect(refused).toContainText('Complete the fields marked below before signing.');
  await expect(refused).toContainText('Rescue and emergency services');
  const pf = form(page, 'prm-fields');
  await expect(pf.getByLabel(/^Rescue and emergency services/)).toHaveAttribute('aria-invalid', 'true');
  await expect(pf.getByText('Needed before signing.')).toBeVisible();
  const still = await permit(page, cseId);
  expect(`${still.status}|${still.slots.find((s) => s.slotNo === 1)?.signedAt ?? null}`, 'nothing persisted: still pending, slot 1 unsigned (API)').toBe('pending|null');
  await net.check('/permits/:id (signing refused, one allow-listed 422)');

  // the gap filled and the draft saved
  await pf.getByLabel(/^Rescue and emergency services/).fill('Site rescue team, 4 minutes away');
  await pf.getByRole('button', { name: 'Save draft' }).click();
  await expect(main(page).getByRole('status').filter({ hasText: 'Draft saved.' })).toBeVisible();
  expect((await permit(page, cseId)).fieldValues?.['rescue_services'], 'the gap stored (API)').toBe('Site rescue team, 4 minutes away');
  await net.check('/permits/:id (gap filled)');

  // ---- 5. Eli, the named entry supervisor holding the role at the site, signs slot 1 -> current ----
  await eliS.page.goto(`/permits/${cseId}`);
  await expect(eliS.page.getByRole('heading', { level: 1, name: `${CSE} ${cseNo}` })).toBeVisible();
  const cseSignedBy = await signSlot(eliS.page, eli, cseId, 1, 'Entry authorized'); // Run 12 R2e (D-R2-1 fixed): UI only
  await expect(main(eliS.page).locator('.ww-sub').first()).toContainText('Current');
  const slotsCard = main(eliS.page).locator('section').filter({ has: eliS.page.getByRole('heading', { name: 'Signatures', level: 2 }) });
  await expect(slotsCard.locator('tbody tr').first()).toContainText(eli.name);
  const signed = await permit(page, cseId);
  expect(`${signed.status}|${signed.slots.find((s) => s.slotNo === 1)?.signedByUserId}`, 'current; slot 1 signed by Eli (API)').toBe(`current|${eliId}`);
  await eliNet.check(`/permits/:id as Eli (slot 1 signed: ${cseSignedBy})`);

  // ---- 6. Eli adds a test result entry after signing ----
  const testText = `O2 20.9 percent, LEL 0, H2S 0 ppm ${stamp}`;
  await main(eliS.page).getByRole('button', { name: 'Add entry' }).click();
  const ef = form(eliS.page, 'prm-entry');
  await ef.getByLabel(/^Field/).selectOption({ label: 'Test results' });
  await ef.getByLabel(/^Test results/).fill(testText);
  await ef.getByLabel(/^Tester initials or name/).fill('EE');
  await ef.getByRole('button', { name: 'Add entry' }).click();
  await expect(main(eliS.page).getByRole('status').filter({ hasText: 'Entry added.' })).toBeVisible();
  const entriesCard = main(eliS.page).locator('section').filter({ has: eliS.page.getByRole('heading', { name: 'Entries after signing', level: 2 }) });
  await expect(entriesCard.locator('tbody tr').filter({ hasText: 'Test results #1' })).toContainText(testText);
  await expect(entriesCard.locator('tbody tr').filter({ hasText: 'Test results #1' })).toContainText(eli.name);
  expect((await permit(page, cseId)).entries?.map((e) => `${e.fieldKey}#${e.entrySeq}|${e.value}|${e.testerLabel}|${e.enteredBy}`), 'entry stored (API)')
    .toEqual([`test_results#1|${testText}|EE|${eliId}`]);
  await eliNet.check('/permits/:id as Eli (entry added)');

  // ---- set-up (API): a depends_on child permit (a draft) linked from the confined-space permit ----
  const childNo = `E2E-CSE-CHILD-${STAMP}`;
  const child = await apiWrite<Permit>(page, 'POST', '/api/v1/permits', {
    id: null, permitTemplateVersionId: tpl[CSE].versionId, templateGroup: null, subjectKind: 'asset', subjectId: tank.id, permitNumber: childNo, fieldValues: {}, requestedDurationMinutes: 60,
  }, opId());
  expect(child.status, JSON.stringify(child.body)).toBeLessThan(300);
  const link = await apiWrite<unknown>(page, 'POST', `/api/v1/permits/${cseId}/links`, { targetKind: 'permit', targetId: child.body.id, linkKind: 'depends_on' }, opId());
  expect(link.status, `depends_on link (API set-up): ${JSON.stringify(link.body)}`).toBeLessThan(300);
  await eliS.page.reload();
  await expect(main(eliS.page).getByTestId('prm-detail-children')).toContainText(childNo);

  // ---- 7. Eli cancels with a problem entry and keeps the child open ----
  const problems = `Gas meter alarmed at 14:10; entrants withdrew ${stamp}`;
  await main(eliS.page).getByRole('button', { name: 'Cancel permit' }).click();
  const cd = eliS.page.getByRole('dialog').filter({ has: eliS.page.locator('form[data-ww-form="prm-cancel"]') });
  await expect(cd.getByRole('heading', { name: `Cancel permit ${cseNo}` })).toBeVisible();
  await cd.getByLabel(/^Reason for cancelling/).fill(`Entry complete, problems found ${stamp}`);
  await cd.getByLabel(/^Problems noted/).fill(problems);
  const decision = cd.getByRole('radiogroup', { name: `Decision for ${childNo}` });
  await expect(decision).toContainText(`${childNo} (Pending)`);
  await decision.getByRole('radio', { name: 'Keep it open' }).check();
  await cd.getByRole('button', { name: 'Cancel permit' }).click();
  await expect(main(eliS.page).getByRole('status').filter({ hasText: `Permit ${cseNo} cancelled.` })).toBeVisible();
  await expect(main(eliS.page).locator('.ww-sub').first()).toContainText('Cancelled');
  await expect(main(eliS.page).locator('dl').first()).toContainText(`Entry complete, problems found ${stamp}`);
  const cancelled = await permit(page, cseId);
  expect(cancelled.status, 'cancelled (API)').toBe('cancelled');
  expect(cancelled.entries?.find((e) => e.fieldKey === 'problems_noted')?.value, 'the problem entry stored at cancel (API)').toBe(problems);
  expect((await permit(page, child.body.id)).status, 'the kept child is still pending (API)').toBe('pending');
  await eliNet.check('/permits/:id as Eli (cancelled with problems, child kept)');

  // ---- 8. print page with the QR target ----
  await page.reload();
  await expect(main(page).locator('.ww-sub').first()).toContainText('Cancelled');
  await main(page).getByRole('link', { name: 'Print', exact: true }).click();
  await expect(page).toHaveURL(new RegExp(`/permits/${cseId}/print$`));
  await expect(page.getByRole('heading', { level: 1, name: `${CSE} ${cseNo}` })).toBeVisible();
  await expect(page.getByTestId('prm-qr-target')).toHaveText(`/permits/${cseId}`);
  await expect(page.getByTestId('prm-qr').getByRole('img', { name: `QR code opening /permits/${cseId}` })).toBeVisible();
  expect(await page.getByTestId('prm-qr').getByRole('img').evaluate((i) => (i as HTMLImageElement).naturalWidth), 'the QR image loaded').toBeGreaterThan(0);
  const printMain = main(page);
  await expect(printMain.getByText(`Cancel reason: Entry complete, problems found ${stamp}`)).toBeVisible();
  await expect(printMain.locator('section').filter({ has: page.getByRole('heading', { name: 'Entries after signing', level: 2 }) })).toContainText(testText);
  await expect(printMain.locator('section').filter({ has: page.getByRole('heading', { name: 'Entries after signing', level: 2 }) })).toContainText(problems);
  await expect(printMain.locator('section').filter({ has: page.getByRole('heading', { name: 'Signatures', level: 2 }) }).locator('tbody tr').first()).toContainText(eli.name);
  await expect(printMain.locator('section').filter({ has: page.getByRole('heading', { name: 'Fields', level: 2 }) })).toContainText('Site rescue team, 4 minutes away');
  await net.check('/permits/:id/print');

  // ---- 9. BLOCKED PATH 2: the internal hot work template on the covered-process asset is refused; nothing stored ----
  const hotNo = `E2E-HW-${STAMP}`;
  await page.goto('/permits/new');
  const hf = form(page, 'prm-new');
  await hf.getByRole('combobox', { name: /^Permit\s+Required/ }).selectOption({ label: HOT_INTERNAL });
  await expect(hf.getByLabel(/^Location or object/)).toBeVisible();
  await hf.getByRole('searchbox', { name: /^Asset/ }).fill(hot.name);
  await hf.getByRole('searchbox', { name: /^Asset/ }).press('Enter');
  await expect(hf.locator('#pn-asset option').filter({ hasText: hot.name })).toHaveCount(1);
  await selectByText(hf.locator('#pn-asset'), new RegExp(esc(hot.name)));
  await hf.getByLabel(/^Permit number/).fill(hotNo);
  net.allow('POST', /\/api\/v1\/permits$/, [422]);
  await hf.getByRole('button', { name: 'Save draft' }).click();
  await expect(main(page).getByRole('alert').filter({ hasText: 'The permit was not saved' })).toBeVisible();
  const tplErr = hf.locator('#pn-template-e');
  await expect(tplErr).toBeVisible();
  console.log(`mode refusal shown: ${await tplErr.textContent()}`);
  await expect(tplErr, 'Run 12 R2e (D-R2-2): the refusal is a sentence for a person, no API field name').not.toContainText('templateGroup');
  await expect(hf.getByRole('combobox', { name: /^Permit\s+Required/ })).toHaveAttribute('aria-invalid', 'true');
  await expect(page).toHaveURL(/\/permits\/new$/);
  expect((await board(page, site.id)).filter((r) => r.permitNumber === hotNo).length, 'nothing stored: no permit with the number (API)').toBe(0);
  await net.check('/permits/new (internal hot work refused by the asset flag, one allow-listed 422)');

  // the offered group creates the covered permit (the flag picks it)
  await hf.getByRole('button', { name: 'Create it from group hot_work' }).click();
  await expect(hf.getByRole('radio', { name: 'A permit group' })).toBeChecked();
  await expect(hf.getByLabel(/^Permit group code/)).toHaveValue('hot_work');
  await hf.getByRole('button', { name: 'Save draft' }).click();
  await expect(page).toHaveURL(/\/permits\/[0-9a-f-]{36}$/);
  const hotId = page.url().split('/').pop()!;
  await expect(page.getByRole('heading', { level: 1, name: `${HOT_COVERED} ${hotNo}` })).toBeVisible();
  expect((await permit(page, hotId)).name, 'the covered template picked by the flag (API)').toBe(HOT_COVERED);
  const hp = form(page, 'prm-fields');
  await fillFields(hp, [
    [/^Location or object/, `Reactor line flange ${stamp}`, 'text'], [/^Date authorized/, today, 'text'], [/^Authorized by/, eli.name, 'select'],
    [/^Area inspected/, 'yes', 'select'], [/^Precautions/, 'Sprinklers in service; floor swept', 'text'], [/^Fire prevention confirmed/, 'yes', 'select'],
    [/^Fire watch basis/, 'Combustibles within 35 feet', 'select'], ['Fire watch', eli.name, 'select'],
  ]);
  await hp.getByRole('button', { name: 'Save draft' }).click();
  await expect(main(page).getByRole('status').filter({ hasText: 'Draft saved.' })).toBeVisible();
  const hotDraft = await permit(page, hotId);
  expect(`${hotDraft.status}|${hotDraft.fieldValues?.['authorizer']}|${hotDraft.fieldValues?.['fire_watch_basis']}|${hotDraft.fieldValues?.['fire_watch']}`, 'hot work draft stored (API)')
    .toBe(`pending|${eliId}|Combustibles within 35 feet|${eliId}`);
  await net.check('/permits/new -> /permits/:id (covered hot work created from the group, fields saved)');

  // ---- 10. Eli signs, records "Hot work ended at" now; the cancel is refused before the 30-minute wait ----
  await eliS.page.goto(`/permits/${hotId}`);
  const hotSignedBy = await signSlot(eliS.page, eli, hotId, 1, 'Hot work authorized'); // Run 12 R2e (D-R2-1 fixed): UI only
  await expect(main(eliS.page).locator('.ww-sub').first()).toContainText('Current');
  const ended = siteNow().minute;
  await main(eliS.page).getByRole('button', { name: 'Add entry' }).click();
  const he = form(eliS.page, 'prm-entry');
  await he.getByLabel(/^Field/).selectOption({ label: 'Hot work ended at' });
  await he.getByLabel(/^Hot work ended at/).fill(ended);
  await he.getByRole('button', { name: 'Add entry' }).click();
  await expect(main(eliS.page).getByRole('status').filter({ hasText: 'Entry added.' })).toBeVisible();
  expect((await permit(page, hotId)).entries?.filter((e) => e.fieldKey === 'work_ended_at').length, 'work_ended_at recorded once (API)').toBe(1);
  eliNet.allow('POST', new RegExp(`/api/v1/permits/${hotId}/cancel$`), [409]);
  await main(eliS.page).getByRole('button', { name: 'Cancel permit' }).click();
  const hc = eliS.page.getByRole('dialog').filter({ has: eliS.page.locator('form[data-ww-form="prm-cancel"]') });
  const wait = hc.getByTestId('prm-wait');
  await expect(wait).toContainText(/This permit can be closed from \d{1,2}:\d{2} [AP]M [A-Z]{2,5}; its minimum wait has not passed\./);
  console.log(`minimum wait warning: ${await wait.textContent()}`);
  await hc.getByLabel(/^Reason for cancelling/).fill(`Work finished early ${stamp}`);
  await hc.getByRole('button', { name: 'Cancel permit' }).click();
  const waitRefusal = hc.getByRole('alert');
  await expect(waitRefusal).toContainText('The permit was not cancelled');
  await expect(waitRefusal).toContainText(/This permit can be closed from \d{1,2}:\d{2} [AP]M [A-Z]{2,5}; its minimum wait has not passed\./);
  console.log(`minimum wait refusal: ${await waitRefusal.textContent()}`);
  await hc.getByRole('button', { name: 'Keep permit' }).click();
  const hotAfter = await permit(page, hotId);
  expect(`${hotAfter.status}|${hotAfter.cancelReason ?? null}`, 'refused cancel stored nothing: still current, no cancel reason (API)').toBe('current|null');
  await eliNet.check('/permits/:id as Eli (hot work signed, ended, cancel refused by the wait, one allow-listed 409)');
  await eliS.ctx.close();

  // ---- 11. the permit board ----
  await page.goto('/permits');
  await expect(page.getByRole('heading', { name: 'Permit board', level: 1 })).toBeVisible();
  await main(page).getByLabel(/^Site/).selectOption({ label: site.name });
  const rowOf = (id: string) => main(page).locator(`tr[data-ww-permit="${id}"]`);
  await expect(rowOf(hotId)).toContainText(hotNo);
  await expect(rowOf(hotId)).toContainText('Current');
  await expect(rowOf(child.body.id)).toContainText('Pending signatures');
  await expect(rowOf(cseId)).toHaveCount(0); // cancelled: not on the board
  // the 1-minute permit: past its end (the worker's sweep may have marked it expired; either way it is past end and not cancelled)
  await expect.poll(async () => (await board(page, site.id)).find((r) => r.id === past.body.id)?.boardState, { message: 'past-end state (API)', timeout: 120_000, intervals: [5_000] })
    .toBe('past_end_not_cancelled');
  await page.reload();
  await main(page).getByLabel(/^Site/).selectOption({ label: site.name });
  await expect(rowOf(past.body.id)).toContainText('Past end, not cancelled');
  await expect(rowOf(past.body.id)).toContainText(/\d+ min past end/);
  await expect(rowOf(past.body.id).getByRole('link', { name: `Open permit ${pastNo}` })).toBeVisible();
  await net.check('/permits (board)');

  // ---- 12. the program review list shows the problem permit ----
  await page.goto('/permits/review');
  await expect(page.getByRole('heading', { name: 'Permit program review', level: 1 })).toBeVisible();
  await main(page).getByLabel(/^Site/).selectOption({ label: site.name });
  await main(page).getByRole('button', { name: 'Show' }).click();
  const rr = main(page).locator('tbody tr').filter({ has: page.getByRole('link', { name: cseNo, exact: true }) });
  await expect(rr).toContainText(problems);
  await expect(rr).toContainText('Problems noted');
  await expect(rr).toContainText(eli.name);
  await net.check('/permits/review');
  console.log(`signing path: confined-space slot 1 ${cseSignedBy}, hot work slot 1 ${hotSignedBy} (Run 12 R2e, D-R2-1 fixed: UI only, no fallback)`);
});

/** The dev users' password (seed-dev), the same file signIn reads. */
const readPassword = (): string => readFileSync(process.env['WW_E2E_PASSWORD_FILE']!, 'utf8').trim();

// ================================================================================================ 2. negative (excluded from the watch-run)

test('Run 12 R2 negative: the New permit form without a subject names the field and creates nothing @demo', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const site = await firstSite(page);
  const before = (await board(page, site.id)).length;
  await page.goto('/permits/new');
  const nf = form(page, 'prm-new');
  await nf.getByRole('combobox', { name: /^Permit\s+Required/ }).selectOption({ label: CSE });
  await expect(nf.getByLabel(/^Space to be entered/)).toBeVisible();
  await nf.getByLabel(/^Permit number/).fill(`E2E-NEG-${STAMP}`);
  await nf.getByLabel(/^Duration \(minutes\)/).fill('481');
  await nf.getByRole('button', { name: 'Save draft' }).click();
  await expect(nf.getByText('Choose what the permit is on.')).toBeVisible();
  await expect(nf.getByText('Enter whole minutes from 1 to 480.')).toBeVisible();
  await expect(nf.getByLabel(/^Duration \(minutes\)/)).toHaveAttribute('aria-invalid', 'true');
  await expect(nf.getByLabel(/^Permit number/)).toHaveValue(`E2E-NEG-${STAMP}`);
  await expect(page).toHaveURL(/\/permits\/new$/);
  expect((await board(page, site.id)).length, 'nothing created (API)').toBe(before);
  await net.check('/permits/new (negative create)');
});

// ================================================================================================ 3. route sweep of the permit routes

test('Run 12 R2 route sweep: every permit route opens with no page error and no failed request', async ({ page }) => {
  test.setTimeout(240_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const site = await firstSite(page);
  const rows = await board(page, site.id);
  const open = rows.find((r) => r.permitNumber?.startsWith('E2E-')) ?? rows[0];
  const tpl = items<{ id: string; name: string }>((await apiJson(page, 'GET', '/api/v1/checklists/permit-templates')).body).find((t) => t.name === CSE);
  const routes = ['/permits', '/permits/new', '/permits/review', ...(open ? [`/permits/${open.id}`, `/permits/${open.id}/print`] : []), '/checklists/permit-templates',
    ...(tpl ? [`/checklists/permit-templates/${tpl.id}`] : []), '/records/pack/permit_program_review'];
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
  if (!open) console.log('route sweep: no permit on the board; permit detail and print not swept');
  console.log(`route sweep: ${routes.length} routes swept`);
  expect(failures, 'routes with failed requests').toEqual([]);
  expect(errors, 'page errors').toEqual([]);
});

// ================================================================================================ 4. @phone

// Run 17 R1 (FX17-4, F1914): this phone-width check reads the data this file's chain test makes, so it runs right after the chain in the
// demo project (serial file) with the Pixel 7 device; the file is self-contained and passes alone and in any order.
test.describe('phone width after the chain', () => {
test.use(PHONE);
test('@demo phone: Run 12 R2: the permit board and a permit print page fit the phone width', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const site = await firstSite(page);
  const rows = await board(page, site.id);
  const row = rows.find((r) => r.permitNumber?.startsWith('E2E-'));
  expect(row, afterChain('an E2E permit on the board')).toBeTruthy();
  await page.goto('/permits');
  await expect(page.getByRole('heading', { name: 'Permit board', level: 1 })).toBeVisible();
  await main(page).getByLabel(/^Site/).selectOption({ label: site.name });
  await expect(main(page).locator(`tr[data-ww-permit="${row!.id}"]`)).toContainText(row!.permitNumber!);
  // QA finding carried from R1 (pre-existing, not Run 12): at 412 px the shell header's "Sign out" button ends at 438 px on every shell
  // page, so the main content is checked at 412 px (tables scroll inside their wrapper) and the whole document at the 320 px phone floor.
  expect(await main(page).evaluate((m) => m.scrollWidth <= m.clientWidth), 'board main content: no sideways scroll at 412 px').toBe(true);
  await net.check('@phone /permits');
  await page.goto(`/permits/${row!.id}/print`);
  await expect(page.getByTestId('prm-qr-target')).toHaveText(`/permits/${row!.id}`);
  expect(await main(page).evaluate((m) => m.scrollWidth <= m.clientWidth), 'print main content: no sideways scroll at 412 px').toBe(true);
  await page.setViewportSize({ width: 320, height: 640 });
  await page.goto('/permits');
  await main(page).getByLabel(/^Site/).selectOption({ label: site.name });
  await expect(main(page).locator(`tr[data-ww-permit="${row!.id}"]`)).toBeVisible();
  await fitsWidth(page, 'permit board at 320 px', 320);
  await page.goto(`/permits/${row!.id}/print`);
  await expect(page.getByTestId('prm-qr-target')).toHaveText(`/permits/${row!.id}`);
  await fitsWidth(page, 'permit print page at 320 px', 320);
  await net.check('@phone /permits and /permits/:id/print');
});
});
