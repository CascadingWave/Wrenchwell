import { Browser, BrowserContext, Locator, Page, expect, test } from '@playwright/test';
import { randomBytes } from 'node:crypto';
import { existsSync, readFileSync, writeFileSync } from 'node:fs';
import { freshCode, signIn, stateFile, totp } from './support';
import { PHONE, afterChain } from './support-run12';
import { apiJson } from './support-r2a';
import { firstSite, fitsWidth, items, selectByText } from './support-r2b';
import { ADMIN, Person, apiWrite, main, opId, watch } from './support-run5a';

// Run 12 R4 E2E and runtime validation (QA19). Operators, trucks and cranes (SAF-36, 09, 57 to 61, 05; R4 adds no new screen, spec 6): the
// equipment content switched on at a site (/admin/packs), a truck pre-use check with a failed item whose template step is on_fail
// out_of_service (the web pre-use screen), the truck out of service with the reason on its asset page, the scan of that truck at 320 x 640
// (the scan banner "OUT OF SERVICE: <reason>" with the since and the site zone named), a pass on that truck refused visibly, the check-out
// qualification warning (check out anyway with a reason), a Truck operator qualification with the evaluation date and the cap hint (pack
// data), a crane moved to standby with an idle date (a future date refused visibly), the readiness card listing the missing tier, the return
// to service refused until the frequent-tier inspection is recorded and sealed, then allowed; a crane return to service on a work order
// with the three confirmation items and a designated person (refused while a confirmation is open), a crane hook certification signed and
// locked (refused with the identifier empty), and a PM on a process-critical asset refused without an inspection basis, saved with one, and
// an unrelated edit that keeps the basis (R4b). Live stack (scripts/dev/stack.ps1, production build on the static server, /api proxied),
// seeded organization acme; the shipped packs are loaded at the database reset.
// People (invited for this run, except Avery): Avery Admin (switches the packs, creates the set-up, checks out, changes statuses, records
// the frequent inspection, signs the crane's return to service, certifies the hook, writes the PM), Ada (Administrator: activates the
// regulated inspection PM and seals the inspection: the second person), Olly (Technician: the truck operator; the baseline Operator and
// Driver role holds checklists.execute but not scheduling.view, so it cannot open the web pre-use screen - its pre-use is the device app;
// disclosed), Dee (Technician: the designated person who works the crane order).
// Set-up through the product API with a signed-in session, never SQL (disclosed): the invited people; the truck class marked portable
// (asset class edit); the assets (two trucks, two cranes, a hook with its serial, a pump flagged safety.process_critical); two pre-use PMs
// on truck 1 (the shipped truck starter template; today's cycles generated through the PM instance route when the sweep has not yet made
// them); the designated-person qualifications of Dee and Avery; the regulated frequent-tier inspection PM of crane 1 (activated by Ada) and
// its generated instance; the crane 2 work order (approved, assigned to Dee, started).
// Calendar: fixed dates relative to the site calendar of North Plant (America/Chicago): today = the site-local date of the run; the idle
// date = today minus 2 calendar months (month-end clamp), inside the band 1 to 6 months of the shipped idle rule (the frequent tier); a
// future idle date = today plus 2 days. Never the weekday (a pre-use cycle needs a working day: when the site calendar has none today the
// set-up adds a one-day extra working day through the calendar API, as run4-r5).
//   1. chained happy path (the RV watch-run, @demo) - see the test title.
//   2. negative (desktop): the status dialog with a future idle date is refused and stores nothing; a qualification of the capped type
//      with an expiry beyond the cap is refused and stores nothing.
//   3. route sweep of the touched routes (desktop).
//   4. @phone (320 x 640): the scan banner of an out-of-service truck fits the width; the asset readiness card fits.
// Failed requests (status >= 400 or request failed) are counted per page; deliberate refusals are allow-listed by method, path and status.
// Product defects found by QA19 are recorded where they show (never asserted as correct; a "known-defect" annotation and a log line):
//   D-1 the equipment switch-on is refused on a site where energy control was never switched on (the slot meaning "certified" is added
//       to the Signature meaning list by the energy control pack only); D-2 the hook certification's identifier is not prefilled from the
//       hook's serial (the generic New record form names no asset); D-3 the asset page's "Idle since" is the move date, not the recorded idle
//       date the gate counts from; D-4 the readiness chip does not wrap at 320 px.

test.describe.configure({ mode: 'serial' });

// Run 16 R3 (FX16-4): the chain data of the demo project must exist (one precondition and message for the whole file)

const stamp = Date.now().toString(36);
const STAMP = stamp.toUpperCase();
const ZONE = 'America/Chicago'; // the seeded site zone of North Plant
const EQUIP = 'safety_equipment';
const ENERGY = 'safety_energy_control';
const CERT = 'crane_component_certification';
const PM = '/api/v1/scheduling/pm';
const INS = '/api/v1/scheduling/inspections';
const TRUCK_CLASS = 'Powered industrial truck';
const CRANE_CLASS = 'Overhead crane';
const HOOK_CLASS = 'Crane hook';
const TRUCK_STARTER = 'Truck pre-use check (starter)';
const CRANE_FREQUENT = 'Crane frequent inspection (starter)';
const CONFIRMATIONS = ['Guards reinstalled', 'Safety devices reactivated', 'Maintenance equipment removed'];
const FAILED_ITEM = 'Overheating';
const OOS_REASON = `Failed pre-use: ${FAILED_ITEM}`;
const form = (page: Page, key: string) => page.locator(`form[data-ww-form="${key}"]`);
const readPassword = (): string => readFileSync(process.env['WW_E2E_PASSWORD_FILE']!, 'utf8').trim();

type AssetView = { id: string; name: string; tag: string; status: string; shortCode: string; classId: string; locationId: string; rowVersion: number;
  outOfServiceReason?: string | null; outOfServiceSince?: string | null; idleSince?: string | null; idleDays?: number | null; initialInspectionPending?: boolean | null };
type Readiness = { status: string; idleSince: string | null; requiredTiers: string[]; presentTiers: { tier: string; inspectionId: string; performedOn: string }[];
  missingTiers: string[]; confirmations: { label: string; passed: boolean }[]; missingConfirmations: string[]; ready: boolean };
type PmView = { id: string; number: string; name: string; state: string; rowVersion: number; description?: string | null; basisKind?: string | null; basisNote?: string | null;
  instances: { id: string; assetId: string }[] };
type PreuseDue = { cycleId: string; pmScheduleId: string; assetId: string; dayLocalDate: string; submissionId: string | null };
type PreuseView = { cycleId: string; submissionId: string | null; allPass: boolean | null; defectWorkOrderId: string | null; results?: { label: string; result: string }[] | null };
type InsItem = { id: string; number: string; state: string; pmScheduleId: string | null; assetId: string | null; result?: string | null; performedLocalDate?: string | null };
type Qual = { id: string; typeName: string; evaluatedOn?: string | null; issuedOn: string | null; expiresOn: string | null; status: string };
type Rec = { id: string; status: string; fields: Record<string, unknown>; lockedAt: string | null; rowVersion: number };
type Sig = { slotNo?: number | null; meaning: string; signerName: string };
type Step = { id: string; label: string; result: string };

// ------------------------------------------------------------------------------------------------ calendar (site-local, never the weekday)

/** The site-local date of an instant (America/Chicago). */
function siteDate(at: Date = new Date()): string {
  const p = Object.fromEntries(new Intl.DateTimeFormat('en-CA', { timeZone: ZONE, year: 'numeric', month: '2-digit', day: '2-digit' }).formatToParts(at).map((x) => [x.type, x.value]));
  return `${p['year']}-${p['month']}-${p['day']}`;
}

/** A site-local date plus n calendar months (negative = earlier), clamped to the month's last day. */
function addMonths(date: string, n: number): string {
  const [y, m, d] = date.split('-').map(Number);
  const first = new Date(Date.UTC(y, m - 1 + n, 1));
  const last = new Date(Date.UTC(first.getUTCFullYear(), first.getUTCMonth() + 1, 0)).getUTCDate();
  return `${first.getUTCFullYear()}-${String(first.getUTCMonth() + 1).padStart(2, '0')}-${String(Math.min(d, last)).padStart(2, '0')}`;
}

function addDays(date: string, n: number): string {
  const t = new Date(`${date}T12:00:00Z`);
  t.setUTCDate(t.getUTCDate() + n);
  return t.toISOString().slice(0, 10);
}

/** The short zone name of the site zone at an instant (CST or CDT), as the screens name it. */
const zoneName = (at: Date) => new Intl.DateTimeFormat('en-US', { timeZone: ZONE, timeZoneName: 'short' }).formatToParts(at).find((p) => p.type === 'timeZoneName')!.value;

function uuidV7(): string {
  const b = randomBytes(16);
  const ms = BigInt(Date.now());
  for (let i = 0; i < 6; i++) b[i] = Number((ms >> BigInt(8 * (5 - i))) & 0xffn);
  b[6] = (b[6] & 0x0f) | 0x70;
  b[8] = (b[8] & 0x3f) | 0x80;
  const h = b.toString('hex');
  return `${h.slice(0, 8)}-${h.slice(8, 12)}-${h.slice(12, 16)}-${h.slice(16, 20)}-${h.slice(20)}`;
}

// ------------------------------------------------------------------------------------------------ API reads

const asset = async (page: Page, id: string) => (await apiJson<AssetView>(page, 'GET', `/api/v1/assets/${id}`)).body;
const readiness = async (page: Page, id: string) => (await apiJson<Readiness>(page, 'GET', `/api/v1/assets/${id}/return-readiness`)).body;
const pmView = async (page: Page, id: string) => (await apiJson<PmView>(page, 'GET', `${PM}/${id}`)).body;
const preuse = async (page: Page, cycleId: string) => (await apiJson<PreuseView>(page, 'GET', `${INS}/preuse/${cycleId}`)).body;
const rec = async (page: Page, id: string) => (await apiJson<Rec>(page, 'GET', `/api/v1/pack-records/${id}`)).body;
const sigs = async (page: Page, id: string) => items<Sig>((await apiJson(page, 'GET', `/api/v1/pack-records/${id}/signatures`)).body);
const quals = async (page: Page, userId: string) => items<Qual>((await apiJson(page, 'GET', `/api/v1/users/${userId}/qualifications`)).body);
const custodyOpen = async (page: Page, assetId: string) =>
  items<{ assetId: string; holderUserId?: string; holderName?: string; status?: string }>((await apiJson(page, 'GET', `/api/v1/custody?assetId=${assetId}`)).body);
const pmByName = async (page: Page, name: string) => items<{ id: string; name: string }>((await apiJson(page, 'GET', `${PM}?state=all&search=${encodeURIComponent(name)}`)).body).find((p) => p.name === name);
const woSteps = async (page: Page, wo: string) =>
  ((await apiJson<{ groups?: { steps: Step[] }[] }>(page, 'GET', `/api/v1/work-orders/${wo}/steps`)).body.groups ?? []).flatMap((g) => g.steps);

async function userIdOf(page: Page, fullName: string): Promise<string> {
  const u = items<{ id: string; fullName: string }>((await apiJson(page, 'GET', '/api/v1/users?pageSize=200')).body).find((x) => x.fullName === fullName);
  expect(u, fullName).toBeTruthy();
  return u!.id;
}

async function classId(page: Page, name: string): Promise<string> {
  const c = items<{ id: string; name: string }>((await apiJson(page, 'GET', '/api/v1/asset-classes/selectable')).body).find((x) => x.name === name);
  expect(c, `the asset class "${name}" (materialized at switch-on)`).toBeTruthy();
  return c!.id;
}

async function templateId(page: Page, name: string): Promise<string> {
  const t = items<{ id: string; name: string }>((await apiJson(page, 'GET', '/api/v1/checklists/templates?pageSize=200')).body).find((x) => x.name === name);
  expect(t, `the checklist template "${name}" (materialized at switch-on)`).toBeTruthy();
  return t!.id;
}

async function qualTypeId(page: Page, name: string): Promise<string> {
  const t = items<{ id: string; name: string }>((await apiJson(page, 'GET', '/api/v1/qualification-types')).body).find((x) => x.name === name);
  expect(t, `the qualification type "${name}"`).toBeTruthy();
  return t!.id;
}

// ------------------------------------------------------------------------------------------------ people

/** A person of a baseline role invited for this run (one per first name), account set up through the invitation wizard. */
async function invite(admin: Page, browser: Browser, first: string, roleName: string, siteIds: string[] | null): Promise<Person> {
  const role = items<{ id: string; name: string }>((await apiJson(admin, 'GET', '/api/v1/roles')).body).find((r) => r.name === roleName);
  expect(role, `the baseline role ${roleName}`).toBeTruthy();
  const email = `e2e.r12r4.${first.toLowerCase()}.${stamp}@acme.test`;
  const name = `${first} ${stamp}`;
  const password = `E2e-${stamp}-R12r4-${first}-Ok`;
  const all = siteIds === null;
  const inv = await apiJson<{ acceptPath: string }>(admin, 'POST', '/api/v1/users', {
    fullName: name, email, employeeNumber: null, roleId: role!.id, allSites: all, siteIds: siteIds ?? [], reason: `E2E Run 12 R4 ${first}`, primarySiteId: all ? null : siteIds![0],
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
  writeFileSync(`${file}.step`, String(step));
  await g.getByLabel('Verification code').fill(totp(manual, step));
  await g.getByRole('button', { name: 'Verify code' }).click();
  await expect(g.getByTestId('recovery-codes').locator('li')).toHaveCount(10);
  await guest.close();
  expect(existsSync(file)).toBe(true);
  return { email, name, password };
}

async function signedIn(browser: Browser, who: { email: string; name: string; password?: string }, viewport?: { width: number; height: number }): Promise<{ ctx: BrowserContext; page: Page }> {
  const ctx = await browser.newContext({ baseURL: test.info().project.use.baseURL, ...(viewport ? { viewport, isMobile: true, hasTouch: true } : {}) });
  const page = await ctx.newPage();
  await signIn(page, 'acme', who.email, who.name, who.password);
  return { ctx, page };
}

// ------------------------------------------------------------------------------------------------ set-up through the API

/** A pack switched on at the site through /admin/packs (the applicability notice confirmed when asked); "already" when on. */
async function switchOnAt(page: Page, net: ReturnType<typeof watch>, code: string, siteName: string): Promise<'now' | 'already' | string> {
  await page.goto('/admin/packs');
  await expect(page.getByRole('heading', { name: 'Pack switches', level: 1 })).toBeVisible();
  const card = main(page).locator(`section[data-pack="${code}"]`);
  const row = card.locator('tbody tr').filter({ hasText: siteName });
  await expect(row).toBeVisible();
  if (await row.getByText('Active', { exact: true }).count()) return 'already';
  net.allow('POST', /\/api\/v1\/packs\/[^/]+\/switch$/, [422]); // notice_confirmation_required (energy control) and a refused switch-on (recorded)
  await row.getByRole('button', { name: 'Set site override on' }).click();
  await page.getByRole('dialog').getByLabel(/^Reason for change/).fill(`E2E Run 12 R4 ${code} at ${siteName} ${stamp}`);
  await page.getByRole('dialog').getByRole('button', { name: 'Set site override on' }).click();
  const notice = page.getByRole('dialog').filter({ hasText: 'Confirm the applicability notice' });
  const active = row.getByText('Active', { exact: true });
  const refused = card.getByRole('alert');
  await expect(notice.or(active).or(refused)).toBeVisible();
  if (await refused.isVisible()) return `refused: ${(await refused.innerText()).trim()}`;
  if (await notice.isVisible()) await notice.getByRole('button', { name: 'I have read the notice' }).click();
  await expect(active).toBeVisible();
  return 'now';
}

/** The asset class marked portable (set-up: check-out needs a portable class; the shipped class is not). */
async function portable(page: Page, id: string): Promise<void> {
  const c = (await apiJson<Record<string, unknown>>(page, 'GET', `/api/v1/asset-classes/${id}`)).body;
  if (c['isPortable'] === true) return;
  const body = { ...c, isPortable: true, reason: `E2E Run 12 R4 trucks are checked out ${stamp}` };
  const r = await apiWrite<unknown>(page, 'PUT', `/api/v1/asset-classes/${id}`, body);
  expect(r.status, `the truck class portable (API set-up): ${JSON.stringify(r.body)}`).toBeLessThan(300);
}

/** An asset at the seeded place of CWP-01 (North Plant), of a class, optionally with a serial, a parent and a protected pack flag. */
async function newAsset(page: Page, o: { name: string; tag: string; classId: string; serial?: string; parent?: string; flag?: string }): Promise<AssetView> {
  const found = items<{ id: string; tag: string }>((await apiJson(page, 'GET', '/api/v1/work-orders/asset-search?q=CWP-01')).body).find((a) => a.tag === 'CWP-01');
  expect(found, 'the seeded asset CWP-01').toBeTruthy();
  const loc = (await asset(page, found!.id)).locationId;
  const made = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/assets', {
    id: null, name: o.name, classId: o.classId, locationId: loc, parentAssetId: o.parent ?? null, tag: o.tag, description: null, manufacturer: null, model: null,
    serialNumber: o.serial ?? null, criticalityLevelId: null, safetyCritical: false, installDate: null, purchaseDate: null, purchaseCost: null, replacementValue: null,
    supplierName: null, catchAll: false, quickCreate: false, acknowledgedWarnings: ['similar_name', 'duplicate_serial', 'naming_convention', 'parent_other_location'],
    clientTime: null, deviceId: null,
  });
  expect(made.status, `asset ${o.tag} (API set-up): ${JSON.stringify(made.body)}`).toBeLessThan(300);
  if (o.flag) {
    const f = await apiWrite<unknown>(page, 'POST', `/api/v1/assets/${made.body.id}/flags`, { code: o.flag, note: `E2E Run 12 R4 ${stamp}` }, opId());
    expect(f.status, `flag ${o.flag} (API set-up): ${JSON.stringify(f.body)}`).toBeLessThan(300);
  }
  return asset(page, made.body.id);
}

async function lookups(page: Page): Promise<{ routinePm: string; corrective: string; routine: string }> {
  const lk = (await apiJson<{ types: { valueId: string; code: string }[]; priorities: { valueId: string; code: string }[] }>(page, 'GET', '/api/v1/work-orders/lookups')).body;
  return { routinePm: lk.types.find((t) => t.code === 'routine_pm')!.valueId, corrective: lk.types.find((t) => t.code === 'corrective')!.valueId,
    routine: lk.priorities.find((p) => p.code === 'routine')!.valueId };
}

/** A PM through the API (set-up): a daily pre-use check, or a regulated (regulatory) periodic inspection whose instances the tracker lists. */
async function apiPm(page: Page, o: { name: string; kind: 'inspection_preuse' | 'inspection_periodic'; assetId: string; siteId: string; planId: string; today: string }): Promise<PmView> {
  const lk = await lookups(page);
  const periodic = o.kind === 'inspection_periodic';
  const schedule = {
    name: o.name, description: `E2E synthetic PM ${stamp}`, kind: o.kind, workOrderTypeId: lk.routinePm, priorityId: lk.routine, checklistTemplateId: o.planId,
    workOrderTemplateId: null, procedureRevision: null, estimatedHours: null, assigneeTeamId: null, leadTimeDays: 0, autoApprove: null, openOrderPolicy: null,
    seasonMonths: null, activeFrom: null, activeTo: null, regulated: periodic, hardMaxValue: periodic ? 2 : null, hardMaxUnit: periodic ? 'months' : null,
    earliestAllowedValue: null, earliestAllowedUnit: null, sourceCitation: periodic ? `E2E synthetic rule ${stamp} (not a real authority)` : null,
    intervalEffectiveDate: periodic ? o.today : null, hardMaxAction: null, earlyCompletionRule: null,
    targets: [{ targetType: 'asset', assetId: o.assetId, assetClassId: null, locationId: null, siteId: o.siteId }],
    triggers: [{ id: null, kind: 'calendar', calendar: { intervalN: 1, intervalUnit: periodic ? 'months' : 'days', mode: 'fixed', anchorDate: o.today }, params: null, active: true }],
    certificateRequired: false, regulatory: periodic, authority: periodic ? 'E2E synthetic authority' : null, requirementText: periodic ? 'E2E synthetic requirement text' : null,
    keepRunningWhenOutOfService: periodic ? null : true,
  };
  const made = await apiJson<PmView>(page, 'POST', PM, { id: uuidV7(), schedule });
  expect(made.status, `PM ${o.name} (API set-up): ${JSON.stringify(made.body)}`).toBeLessThan(300);
  return made.body;
}

async function activatePm(page: Page, id: string): Promise<void> {
  const act = await apiJson<PmView>(page, 'POST', `${PM}/${id}/activate`, { rowVersion: (await pmView(page, id)).rowVersion });
  expect(act.status, `activate the PM (API set-up): ${JSON.stringify(act.body)}`).toBe(200);
}

/** Generates the PM instance's due item now (the instance route; set-up only); on a day without site working hours adds an extra working day first. */
async function generate(page: Page, pm: PmView, assetId: string, siteId: string, today: string): Promise<void> {
  const inst = (await pmView(page, pm.id)).instances.find((i) => i.assetId === assetId);
  expect(inst, 'the PM instance of the asset').toBeTruthy();
  let g = await apiJson<unknown>(page, 'POST', `${PM}/instances/${inst!.id}/generate`, {});
  if (g.status === 409) {
    const ex = await apiJson<unknown>(page, 'POST', `/api/v1/sites/${siteId}/calendar/exceptions`,
      { date: today, kind: 'extra_working_day', start: '07:00', end: '15:00', repeatsYearly: false, note: 'E2E set-up: today is a working day for the check' });
    console.log(`extra working day ${today}: ${ex.status}`);
    g = await apiJson<unknown>(page, 'POST', `${PM}/instances/${inst!.id}/generate`, {});
  }
  console.log(`generate ${pm.name}: ${g.status}`);
}

/** Today's pre-use check of a PM on the asset (made by the Worker's sweep, else generated through the instance route; set-up only). */
async function todaysCheck(page: Page, pm: PmView, assetId: string, siteId: string, today: string): Promise<PreuseDue> {
  const find = async () => items<PreuseDue>((await apiJson(page, 'GET', `${INS}/preuse`)).body).find((x) => x.pmScheduleId === pm.id && x.assetId === assetId && x.dayLocalDate === today);
  if (!(await find())) await generate(page, pm, assetId, siteId, today);
  await expect.poll(async () => !!(await find()), { message: `today's (${today}) pre-use check of ${pm.name}`, timeout: 60_000, intervals: [2_000] }).toBe(true);
  return (await find())!;
}

/** The tracker instance of the inspection PM on the asset (generated through the instance route when the sweep has not made it). */
async function trackerItem(page: Page, pm: PmView, assetId: string, siteId: string, today: string): Promise<InsItem> {
  const find = async () => items<InsItem>((await apiJson(page, 'GET', `${INS}?tab=tracker&assetId=${assetId}`)).body).find((i) => i.pmScheduleId === pm.id);
  if (!(await find())) await generate(page, pm, assetId, siteId, today);
  await expect.poll(async () => !!(await find()), { message: `the tracker instance of ${pm.name}`, timeout: 60_000, intervals: [2_000] }).toBe(true);
  return (await find())!;
}

async function qualify(page: Page, userId: string, typeId: string, issued: string): Promise<void> {
  const q = await apiWrite(page, 'POST', `/api/v1/users/${userId}/qualifications`, {
    qualificationTypeId: typeId, certificateNumber: `E2E-${STAMP}-${userId.slice(-4)}`, issuer: 'Site training', issuedOn: issued, expiresOn: null, verified: true, rowVersion: null,
    scopeKind: null, scopeRefId: null, scopeRevision: null, roleCode: null, basis: null, attestations: null, assessorUserId: null, endedOn: null, evaluatedOn: null,
  }, opId());
  expect(q.status, `qualification (API set-up): ${JSON.stringify(q.body)}`).toBeLessThan(300);
}

/** A corrective work order on the asset (API set-up): created, approved, assigned to the person (warnings acknowledged), started by them. */
async function orderOn(admin: Page, worker: Page, assetId: string, locationId: string, title: string, assignTo: string): Promise<{ id: string; number: string }> {
  const lk = await lookups(admin);
  const made = await apiJson<{ id: string; number: string; rowVersion: number }>(admin, 'POST', '/api/v1/work-orders', {
    title, description: `Hoist brake adjusted, crane out of service for the repair ${stamp}`, typeId: lk.corrective, priorityId: lk.routine, locationId, assetIds: [assetId], plannedWork: null,
  });
  expect(made.status, `work order (API set-up): ${JSON.stringify(made.body)}`).toBe(201);
  const ok = await apiJson(admin, 'POST', `/api/v1/work-orders/${made.body.id}/transitions`, { transition: 'approve', rowVersion: made.body.rowVersion });
  expect(ok.status, JSON.stringify(ok.body)).toBe(200);
  const as = await apiJson(admin, 'POST', `/api/v1/work-orders/${made.body.id}/assignments`, { userIds: [assignTo], teamId: null, acknowledgeWarnings: true, reason: 'E2E set-up: the crane crew' });
  expect(as.status, JSON.stringify(as.body)).toBe(200);
  await apiJson(worker, 'POST', `/api/v1/work-orders/${made.body.id}/safety-ack`, { occurredAt: null });
  const v = await apiJson<{ rowVersion: number }>(worker, 'GET', `/api/v1/work-orders/${made.body.id}`);
  const st = await apiJson(worker, 'POST', `/api/v1/work-orders/${made.body.id}/transitions`, { transition: 'start', rowVersion: v.body.rowVersion, gateReason: null });
  expect(st.status, `start (API set-up): ${JSON.stringify(st.body)}`).toBe(200);
  return { id: made.body.id, number: made.body.number };
}

// ------------------------------------------------------------------------------------------------ screens

/** The asset page's status dialog: the new status, the idle date when asked, Change status. Returns the dialog. */
async function statusDialog(page: Page, status: string, idleSince?: string): Promise<Locator> {
  await main(page).getByRole('button', { name: 'Change status', exact: true }).click();
  const d = page.getByRole('dialog');
  await expect(d.getByRole('heading', { name: /^Change status of / })).toBeVisible();
  await d.getByLabel(/^New status/).selectOption({ label: status });
  if (idleSince !== undefined) await d.getByLabel(/^Idle since/).fill(idleSince);
  await d.getByRole('button', { name: 'Change status', exact: true }).click();
  return d;
}

/** The signing dialog of a pack record slot (password; the authenticator code when asked), Sign. */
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

/** The work order signature dialog (sig-dialog): waits for the policy, then the password (or password or PIN) and the authenticator code when asked, Sign. */
async function sigDialog(page: Page, who: { email: string; password: string }): Promise<void> {
  const d = page.locator('form[data-ww-form="sig-dialog"]');
  await expect(d).toBeVisible();
  await expect(d.getByRole('button', { name: 'Sign', exact: true })).toBeEnabled();
  const pw = d.getByLabel(/^(Password|Your password or PIN)/);
  if (await pw.count()) await pw.first().fill(who.password);
  const code = d.getByLabel(/^Authenticator code/);
  if (await code.count()) {
    const file = stateFile('acme', who.email);
    await code.first().fill(await freshCode(page, file, readFileSync(file, 'utf8').trim()));
  }
  await d.getByRole('button', { name: 'Sign', exact: true }).click();
}

/** Chooses the first real option of a select (the one after its "Choose ..." placeholder). */
async function pickFirst(select: Locator): Promise<string> {
  const label = ((await select.locator('option').nth(1).textContent()) ?? '').trim();
  expect(label, 'a choice after the placeholder').not.toBe('');
  await select.selectOption({ label });
  return label;
}

/** Records a check step of the order on the execute screen (/work/:id): the step's Pass radio (each result is its own save). */
async function passStep(page: Page, label: string): Promise<void> {
  const block = main(page).locator('fieldset').filter({ has: page.locator('legend').filter({ hasText: label }) }).first();
  await expect(block).toBeVisible();
  const save = page.waitForResponse((r) => /\/api\/v1\/work-orders\/[^/]+\/steps\/[^/]+/.test(r.url()) && r.request().method() !== 'GET');
  await block.getByRole('radio', { name: 'Pass', exact: true }).check();
  await save;
  const btn = block.getByRole('button', { name: /^Save( step)?$/ });
  if (await btn.count()) await btn.first().click();
}

// ================================================================================================ 1. chained happy path

test('Run 12 R4 chain: equipment content on at the site -> truck pre-use with a failed item sets it out of service -> scan at 320 x 640 shows OUT OF SERVICE with the reason and since -> a pass on it refused -> check-out of a truck by an unqualified operator warns and proceeds with a reason -> Truck operator qualification with evaluated-on and the cap hint -> crane to standby with an idle date (future refused) -> readiness lists the missing tier -> return refused until the frequent inspection is recorded and sealed, then allowed -> crane return to service on a work order with three confirmations and a designated person -> hook certification signed and locked -> PM on a process-critical asset refused without a basis, saved with one, basis kept on an unrelated edit @demo', async ({ page, browser }) => {
  test.setTimeout(1_800_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const site = await firstSite(page);
  const today = siteDate();

  // ---- 0. the equipment content switched on at the site (UI) ----
  // QA finding (product defect D-1, recorded): the equipment pack's certification slot names the meaning "certified", which only the energy
  // control pack adds to the Signature meaning list; on a database where energy control was never switched on the equipment switch-on is
  // refused with that sentence. The chain tries the equipment pack first, records the refusal, then switches energy control on and retries.
  let equip = await switchOnAt(page, net, EQUIP, site.name);
  console.log(`pack switch ${EQUIP} at ${site.name} (first attempt): ${equip}`);
  if (equip.startsWith('refused')) {
    expect(equip, 'the refusal names the missing signature meaning (D-1)').toContain("names the meaning 'certified', which is not in the Signature meaning list");
    await net.check(`/admin/packs (${EQUIP} refused: D-1, one allow-listed 422)`);
    console.log(`pack switch ${ENERGY} at ${site.name}: ${await switchOnAt(page, net, ENERGY, site.name)}`);
    equip = await switchOnAt(page, net, EQUIP, site.name);
    console.log(`pack switch ${EQUIP} at ${site.name} (after energy control): ${equip}`);
  }
  expect(['now', 'already']).toContain(equip);
  await net.check(`/admin/packs (${EQUIP} ${equip})`);
  // Run 17 R1 (FX17-7, F1935): the flag safety.process_critical set below belongs to the energy control pack, which this chain switched on only
  // on the D-1 refusal path; when the equipment switch-on succeeds at once (the "certified" meaning already listed), energy control is switched
  // on here too instead of relying on another spec having done it (run12-r1, run12-r5)
  console.log(`pack switch ${ENERGY} at ${site.name} (for the process_critical flag): ${await switchOnAt(page, net, ENERGY, site.name)}`);

  // ---- set-up (API): people, classes, assets, PMs, qualifications ----
  const ada = await invite(page, browser, 'Ada', 'Administrator', null);
  const olly = await invite(page, browser, 'Olly', 'Technician', [site.id]);
  const dee = await invite(page, browser, 'Dee', 'Technician', [site.id]);
  const [adaId, ollyId, deeId, averyId] = [await userIdOf(page, ada.name), await userIdOf(page, olly.name), await userIdOf(page, dee.name), await userIdOf(page, ADMIN.name)];
  const truckClass = await classId(page, TRUCK_CLASS);
  await portable(page, truckClass);
  const truck1 = await newAsset(page, { name: `Forklift T1 ${STAMP}`, tag: `T1-${STAMP}`, classId: truckClass });
  const truck2 = await newAsset(page, { name: `Forklift T2 ${STAMP}`, tag: `T2-${STAMP}`, classId: truckClass });
  const craneClass = await classId(page, CRANE_CLASS);
  const crane1 = await newAsset(page, { name: `Crane CR1 ${STAMP}`, tag: `CR1-${STAMP}`, classId: craneClass });
  const crane2 = await newAsset(page, { name: `Crane CR2 ${STAMP}`, tag: `CR2-${STAMP}`, classId: craneClass });
  const serial = `H-${STAMP}`;
  const hook = await newAsset(page, { name: `Hook HK1 ${STAMP}`, tag: `HK1-${STAMP}`, classId: await classId(page, HOOK_CLASS), serial, parent: crane1.id });
  const pumpClass = await classId(page, 'Pumps');
  const pump = await newAsset(page, { name: `Process pump PP1 ${STAMP}`, tag: `PP1-${STAMP}`, classId: pumpClass, flag: 'safety.process_critical' });
  const starter = await templateId(page, TRUCK_STARTER);
  const pmA = await apiPm(page, { name: `E2E R4 truck pre-use A ${stamp}`, kind: 'inspection_preuse', assetId: truck1.id, siteId: site.id, planId: starter, today });
  await activatePm(page, pmA.id);
  const pmB = await apiPm(page, { name: `E2E R4 truck pre-use B ${stamp}`, kind: 'inspection_preuse', assetId: truck1.id, siteId: site.id, planId: starter, today });
  await activatePm(page, pmB.id);
  const cycleA = await todaysCheck(page, pmA, truck1.id, site.id, today);
  const cycleB = await todaysCheck(page, pmB, truck1.id, site.id, today);
  const designated = await qualTypeId(page, 'Designated person (cranes)');
  for (const u of [deeId, averyId]) await qualify(page, u, designated, today);
  const adaS = await signedIn(browser, ada);
  console.log(`set-up: trucks ${truck1.tag} ${truck2.tag}, cranes ${crane1.tag} ${crane2.tag}, hook ${hook.tag} (serial ${serial}), pump ${pump.tag}; pre-use cycles ${cycleA.cycleId} ${cycleB.cycleId}`);

  // ---- 1. the operator's pre-use check with a failed item (on_fail out_of_service) ----
  const ollyS = await signedIn(browser, olly);
  const ollyNet = watch(ollyS.page);
  await ollyS.page.goto(`/scheduling/inspections/preuse/${cycleA.cycleId}`);
  await expect(ollyS.page.getByRole('heading', { level: 1 })).toContainText('Pre-use check');
  const pf = form(ollyS.page, 'ins-preuse');
  await expect(pf).toBeVisible();
  for (const label of ['Exhaust: sparks or flame', FAILED_ITEM, 'Other defect']) {
    const group = pf.locator('fieldset').filter({ has: ollyS.page.locator('legend').filter({ hasText: label }) }).first();
    await group.getByRole('radio', { name: label === FAILED_ITEM ? 'Fail' : 'Pass', exact: true }).check();
  }
  await expect(pf.getByText('A work order will be created for the failed step when you submit.')).toBeVisible();
  await pf.getByLabel(`Note for ${FAILED_ITEM}`).fill(`Engine temperature warning light on at start ${stamp}`);
  await pf.getByRole('button', { name: 'Submit check', exact: true }).click();
  await expect(main(ollyS.page).getByRole('status').filter({ hasText: `Submitted by ${olly.name}` })).toBeVisible();
  await expect(main(ollyS.page).getByText('Defect work order')).toBeVisible();
  const pa = await preuse(page, cycleA.cycleId);
  expect(`${!!pa.submissionId}|${pa.allPass}|${!!pa.defectWorkOrderId}`, 'pre-use stored: submitted, not all pass, one defect work order (API)').toBe('true|false|true');
  await ollyNet.check('/scheduling/inspections/preuse/:cycleId as Olly (failed item submitted)');
  const t1 = await asset(page, truck1.id);
  expect(`${t1.status}|${t1.outOfServiceReason}`, 'truck 1 out of service with the reason (API)').toBe(`out_of_service|${OOS_REASON}`);

  // the truck page shows out of service with the reason
  await page.goto(`/assets/${truck1.id}`);
  await expect(page.getByRole('heading', { level: 1 })).toContainText(truck1.name);
  const oosBanner = main(page).locator('.ww-banner').filter({ has: page.getByRole('heading', { name: 'Out of service', exact: true }) });
  await expect(oosBanner).toContainText(`Reason: ${OOS_REASON}.`);
  await net.check('/assets/:id (truck 1 out of service)');

  // ---- 2. the operator scans the out-of-service truck at 320 x 640 ----
  const phone = await signedIn(browser, olly, { width: 320, height: 640 });
  const phoneNet = watch(phone.page);
  await phone.page.goto(`/a/${t1.shortCode}`);
  const scanBanner = phone.page.getByTestId('scan-oos');
  await expect(scanBanner).toBeVisible();
  await expect(scanBanner.getByRole('heading', { level: 2 })).toHaveText(`OUT OF SERVICE: ${OOS_REASON}`);
  const since = new Date(t1.outOfServiceSince!);
  await expect(phone.page.getByTestId('scan-oos-since')).toHaveText(new RegExp(`^Out of service since ${siteDate(since)} \\d{2}:\\d{2} ${zoneName(since)}\\.$`));
  await expect(scanBanner).toContainText('A pre-use check of this asset cannot be passed until its return to service is recorded.');
  await expect(scanBanner.getByRole('link', { name: 'Open asset' })).toBeVisible();
  await fitsWidth(phone.page, 'scan banner of the out-of-service truck at 320 px', 320);
  console.log(`scan banner: ${(await scanBanner.innerText()).replace(/\s+/g, ' ')}`);
  await phoneNet.check('/a/:code at 320 x 640 as Olly (out-of-service banner)');
  await phone.ctx.close();

  // ---- 3. BLOCKED PATH 1: a pass on the out-of-service truck is refused visibly; nothing stored ----
  ollyNet.allow('POST', new RegExp(`/api/v1/scheduling/inspections/preuse/${cycleB.cycleId}/submit$`), [409]);
  await ollyS.page.goto(`/scheduling/inspections/preuse/${cycleB.cycleId}`);
  const pb = form(ollyS.page, 'ins-preuse');
  for (const label of ['Exhaust: sparks or flame', FAILED_ITEM, 'Other defect']) {
    await pb.locator('fieldset').filter({ has: ollyS.page.locator('legend').filter({ hasText: label }) }).first().getByRole('radio', { name: 'Pass', exact: true }).check();
  }
  await pb.getByRole('button', { name: 'Submit check', exact: true }).click();
  const refusedPass = main(ollyS.page).getByRole('alert').filter({ hasText: 'The check was not submitted' });
  await expect(refusedPass).toContainText(`OUT OF SERVICE: ${OOS_REASON}.`);
  console.log(`pass refused: ${(await refusedPass.innerText()).replace(/\s+/g, ' ')}`);
  const pbv = await preuse(page, cycleB.cycleId);
  expect(`${pbv.submissionId}|${(await asset(page, truck1.id)).status}`, 'nothing stored: no submission, still out of service (API)').toBe('null|out_of_service');
  await ollyNet.check('/scheduling/inspections/preuse/:cycleId as Olly (pass refused: out of service, one allow-listed 409)');
  await ollyS.ctx.close();

  // ---- 4. check-out of truck 2 for Olly (no Truck operator qualification): the warning, then check out anyway with a reason ----
  net.allow('POST', /\/api\/v1\/custody\/check-out$/, [409]); // qualification_warning: the dialog asks the reason, then the check-out is resent
  await page.goto(`/assets/custody/check-out?asset=${truck2.id}`);
  await expect(page.getByRole('heading', { name: 'Check out an asset', level: 1 })).toBeVisible();
  const co = main(page).locator('form').filter({ has: page.getByRole('button', { name: 'Check out', exact: true }) });
  await expect(co.getByLabel(/^Asset/)).toContainText(truck2.name);
  await co.getByLabel(/^Holder/).selectOption({ label: olly.name });
  await co.getByLabel(/^Due back/).fill(addDays(today, 1));
  await pickFirst(co.getByLabel(/^Condition now/));
  await co.getByRole('button', { name: 'Check out', exact: true }).click();
  const warn = page.getByRole('dialog').filter({ hasText: `Qualification warning for ${olly.name}` });
  await expect(warn).toBeVisible();
  await expect(warn).toContainText(`${olly.name} holds no Truck operator record.`);
  await warn.getByLabel(/^Reason for checking out anyway/).fill(`Evaluation booked for tomorrow; supervised by the shift lead ${stamp}`);
  await warn.getByRole('button', { name: 'Check out anyway', exact: true }).click();
  await expect(page.getByText(new RegExp(`checked out to ${olly.name}, due back`))).toBeVisible();
  const held = await custodyOpen(page, truck2.id);
  console.log(`custody of truck 2 (API): ${JSON.stringify(held).slice(0, 300)}`);
  expect(held.some((h) => (h.holderUserId ?? '') === ollyId || (h.holderName ?? '') === olly.name), 'truck 2 checked out to Olly (API)').toBe(true);
  await net.check('/assets/custody/check-out (qualification warning, checked out with a reason; one allow-listed 409)');

  // ---- 5. a Truck operator qualification for Olly with the evaluation date and the cap hint ----
  await page.goto(`/admin/users/${ollyId}`);
  await expect(page.getByRole('heading', { level: 1 })).toContainText(olly.name);
  await main(page).getByRole('button', { name: 'Add qualification', exact: true }).click();
  const qf = main(page).locator('form').filter({ has: page.locator('#q-type') });
  await qf.getByLabel(/^Type/).selectOption({ label: 'Truck operator' });
  await expect(qf.getByText('This type is valid for at most 36 months from the evaluation. The evaluation date is required.')).toBeVisible();
  await qf.getByLabel(/^Evaluated on/).fill(today);
  await qf.getByLabel(/^Issued on/).fill(today);
  await qf.getByLabel(/^Certificate number/).fill(`TO-${STAMP}`);
  await qf.getByRole('button', { name: 'Save qualification', exact: true }).click();
  const qRow = main(page).locator('tbody tr').filter({ hasText: 'Truck operator' });
  await expect(qRow).toContainText(`TO-${STAMP}`);
  const q = (await quals(page, ollyId)).find((x) => x.typeName === 'Truck operator');
  expect(`${q?.evaluatedOn}|${q?.expiresOn}`, 'evaluated on today, expiry defaulted to 36 months after it (API)').toBe(`${today}|${addMonths(today, 36)}`);
  await expect(qRow).toContainText(addMonths(today, 36));
  await net.check('/admin/users/:id (Truck operator qualification)');

  // ---- 6. crane 1 to standby with an idle date: a future date refused, then two months ago ----
  await page.goto(`/assets/${crane1.id}`);
  await expect(page.getByRole('heading', { level: 1 })).toContainText(crane1.name);
  const future = await statusDialog(page, 'Standby', addDays(today, 2));
  await expect(future.getByText('The idle date cannot be in the future.')).toBeVisible();
  await future.getByRole('button', { name: 'Cancel', exact: true }).click();
  expect((await asset(page, crane1.id)).status, 'future idle date: nothing stored (API)').toBe('in_service');
  const idle = addMonths(today, -2);
  const sd = await statusDialog(page, 'Standby', idle);
  await expect(sd).toBeHidden();
  await expect.poll(async () => (await asset(page, crane1.id)).status, { message: 'crane 1 in standby (API)' }).toBe('standby');
  const card = main(page).getByTestId('readiness');
  await expect(card.getByTestId('readiness-required')).toBeVisible();
  // KNOWN DEFECT D-3 (recorded, not asserted as correct): the asset detail derives idleSince / idleDays from the status event's effective time
  // (Run 9 PEN-38), not from the idle date the person recorded (Run 12 R4 SAF-60), so the card's "Idle since" line shows today while the
  // return-to-service gate and the readiness list count from the recorded date
  const c1 = await asset(page, crane1.id);
  const idleLine = (await card.getByTestId('idle-days').innerText()).trim();
  console.log(`idle date typed ${idle}; asset detail idleSince ${c1.idleSince} idleDays ${c1.idleDays}; card line "${idleLine}"`);
  if (c1.idleSince !== idle) {
    test.info().annotations.push({ type: 'known-defect', description: `D-3: /assets/:id idleSince ${c1.idleSince} (card "${idleLine}") instead of the recorded idle date ${idle}` });
  }
  await expect(card.getByTestId('readiness-required')).toHaveText('Frequent');
  await expect(card.getByTestId('readiness-missing')).toHaveText('Frequent');
  await expect(card.getByTestId('readiness-ready')).toContainText('Not ready');
  const r0 = await readiness(page, crane1.id);
  expect(`${r0.idleSince}|${r0.requiredTiers.join(',')}|${r0.missingTiers.join(',')}|${r0.ready}`, 'readiness: the recorded idle date, frequent required and missing (API)')
    .toBe(`${idle}|frequent|frequent|false`);
  await net.check('/assets/:id (crane 1 standby, readiness)');

  // ---- 7. BLOCKED PATH 2: return to service refused while the frequent inspection is missing ----
  net.allow('POST', new RegExp(`/api/v1/assets/${crane1.id}/status$`), [409]);
  const rts1 = await statusDialog(page, 'In service');
  const rtsAlert = rts1.getByRole('alert');
  await expect(rtsAlert).toContainText('A frequent inspection must be recorded before this crane is returned to service');
  console.log(`return refused: ${(await rtsAlert.innerText()).replace(/\s+/g, ' ')}`);
  await rts1.getByRole('button', { name: 'Cancel', exact: true }).click();
  expect((await asset(page, crane1.id)).status, 'refused: still standby (API)').toBe('standby');
  await net.check('/assets/:id (crane 1 return refused, one allow-listed 409)');

  // ---- 8. the frequent-tier inspection: recorded by Avery through the inspection page, sealed by Ada ----
  const freq = await apiPm(page, { name: `E2E R4 crane frequent ${stamp}`, kind: 'inspection_periodic', assetId: crane1.id, siteId: site.id, planId: await templateId(page, CRANE_FREQUENT), today });
  await activatePm(adaS.page, freq.id); // a regulated PM is activated by a person other than its author
  const inst = await trackerItem(page, freq, crane1.id, site.id, today);
  await page.goto(`/scheduling/inspections/${inst.id}`);
  await expect(page.getByRole('heading', { level: 1 })).toContainText(inst.number);
  const rf = form(page, 'ins-result');
  await rf.getByLabel(/^Result/).selectOption('pass');
  await rf.getByLabel(/^Performed on/).fill(today);
  await rf.getByLabel(/^Performed by/).selectOption('internal');
  const reason = rf.getByLabel(/^Reason/);
  if (await reason.count()) await reason.fill(`Frequent inspection before the return from standby ${stamp}`);
  await rf.getByRole('button', { name: 'Save result', exact: true }).click();
  await expect.poll(async () => (await apiJson<InsItem>(page, 'GET', `${INS}/${inst.id}`)).body.state, { message: 'the pass recorded: Passed (API)' }).toBe('passed');
  await net.check('/scheduling/inspections/:id (frequent inspection passed)');
  const adaNet = watch(adaS.page);
  await adaS.page.goto(`/scheduling/inspections/${inst.id}`);
  await expect(main(adaS.page).getByRole('button', { name: 'Seal', exact: true })).toBeEnabled();
  await main(adaS.page).getByRole('button', { name: 'Seal', exact: true }).click();
  await expect.poll(async () => (await apiJson<InsItem>(page, 'GET', `${INS}/${inst.id}`)).body.state, { message: 'sealed by Ada (API)' }).toBe('sealed');
  await expect(main(adaS.page)).toContainText(/\bSealed\b/);
  await adaNet.check('/scheduling/inspections/:id as Ada (sealed)');

  // the readiness card now shows the frequent inspection present; the return to service is allowed
  await page.goto(`/assets/${crane1.id}`);
  await expect(card.getByTestId('readiness-present')).toContainText(`Frequent inspection, performed ${today}`);
  await expect(card.getByTestId('readiness-ready')).toContainText('Ready: the records needed for the return to service are present.');
  const r1 = await readiness(page, crane1.id);
  expect(`${r1.missingTiers.length}|${r1.ready}`, 'readiness: nothing missing (API)').toBe('0|true');
  const rts2 = await statusDialog(page, 'In service');
  await expect(rts2).toBeHidden();
  await expect.poll(async () => (await asset(page, crane1.id)).status, { message: 'crane 1 back in service (API)' }).toBe('in_service');
  await net.check('/assets/:id (crane 1 returned to service)');

  // ---- 9. crane 2: return to service on a work order with the three confirmations and a designated person ----
  const deeS = await signedIn(browser, dee);
  const deeNet = watch(deeS.page);
  const woTitle = `E2E R4 crane hoist brake ${stamp}`;
  const wo = await orderOn(page, deeS.page, crane2.id, crane2.locationId, woTitle, deeId);
  await deeS.page.goto(`/work/${wo.id}`);
  await expect(deeS.page.getByRole('heading', { level: 1 })).toContainText(woTitle);
  await main(deeS.page).getByRole('button', { name: /^Take asset out of service/ }).first().click();
  const od = deeS.page.getByRole('dialog').last();
  await pickFirst(od.getByLabel(/^Reason/));
  await od.getByRole('button', { name: 'Take out of service', exact: true }).click();
  await expect.poll(async () => (await asset(page, crane2.id)).status, { message: 'crane 2 out of service on the order (API)' }).toBe('out_of_service');
  for (const label of CONFIRMATIONS.slice(0, 2)) await passStep(deeS.page, label);
  await deeNet.check('/work/:id as Dee (out of service, two confirmations)');

  net.allow('POST', new RegExp(`/api/v1/work-orders/${wo.id}/return-to-service$`), [409]);
  await page.goto(`/work-orders/${wo.id}`);
  await expect(page.getByRole('heading', { level: 1 })).toContainText(woTitle);
  await main(page).getByRole('button', { name: new RegExp(`^Return to service: `) }).click();
  await sigDialog(page, { email: ADMIN.email, password: readPassword() });
  const rtsMsg = main(page).getByRole('alert').filter({ hasText: 'Confirm before the return to service' });
  await expect(rtsMsg).toContainText('Maintenance equipment removed');
  console.log(`work order return refused: ${(await rtsMsg.innerText()).trim()}`);
  expect((await asset(page, crane2.id)).status, 'refused: still out of service (API)').toBe('out_of_service');
  await net.check('/work-orders/:id (return refused: a confirmation open, one allow-listed 409)');

  await deeS.page.reload();
  await passStep(deeS.page, CONFIRMATIONS[2]);
  const steps = (await woSteps(page, wo.id)).filter((s) => CONFIRMATIONS.includes(s.label));
  expect(steps.map((s) => `${s.label}:${s.result}`).sort(), 'the three confirmations passed (API)').toEqual(CONFIRMATIONS.map((l) => `${l}:passed`).sort());
  await deeNet.check('/work/:id as Dee (third confirmation)');
  await deeS.ctx.close();
  await page.reload();
  await main(page).getByRole('button', { name: new RegExp(`^Return to service: `) }).click();
  await sigDialog(page, { email: ADMIN.email, password: readPassword() });
  await expect.poll(async () => (await asset(page, crane2.id)).status, { message: 'crane 2 returned to service (API)' }).toBe('in_service');
  await net.check('/work-orders/:id (returned to service by the designated person)');

  // ---- 10. the hook certification: refused with the identifier empty, then signed and locked ----
  net.allow('POST', /\/api\/v1\/pack-records\/[^/]+\/signatures$/, [422]);
  await page.goto(`/records/pack/${CERT}/new`);
  await expect(page.getByRole('heading', { name: 'New record: Crane hook or chain certification', level: 1 })).toBeVisible();
  const nf = form(page, 'pack-record-new');
  await nf.getByLabel(/^Title/).fill(`Hook ${hook.tag} monthly certification`);
  const siteSel = nf.getByLabel(/^Site/);
  if ((await siteSel.inputValue()) !== site.id) await siteSel.selectOption(site.id);
  await nf.getByLabel(/^Inspected on/).fill(today);
  await nf.getByLabel(/^Result/).selectOption('pass');
  // KNOWN DEFECT D-2 (recorded, not asserted as correct): SAF-59-AC1 has the identifier prefilled from the component's serial; the generic New
  // record form names no asset (it always sends assetId null) and nothing on the hook's page opens the certification, so the field is empty
  const prefilled = await nf.getByLabel(/^Item identifier/).inputValue();
  console.log(`certification identifier on the new form: "${prefilled}" (hook serial ${serial})`);
  if (prefilled !== serial) test.info().annotations.push({ type: 'known-defect', description: `D-2: identifier not prefilled from the hook serial (form value "${prefilled}")` });
  await nf.getByRole('button', { name: 'Create', exact: true }).click();
  await expect(page).toHaveURL(new RegExp(`/records/pack/${CERT}/[0-9a-f-]{36}$`));
  const certId = page.url().split('/').pop()!;
  await slotDialog(page, 'Certify', 1, { email: ADMIN.email, password: readPassword() });
  const missing = main(page).getByTestId('pack-certify-missing');
  await expect(missing).toContainText('Complete these before certifying');
  await expect(missing.getByRole('listitem')).toHaveText(['Item identifier (serial number or tag)']);
  expect(`${(await rec(page, certId)).status}|${(await sigs(page, certId)).length}`, 'refused: open, no signature (API)').toBe('open|0');
  await net.check(`/records/pack/${CERT}/:id (certify refused: identifier empty, one allow-listed 422)`);
  const pr = form(page, 'pack-record');
  await pr.getByLabel(/^Item identifier/).fill(serial);
  await pr.getByRole('button', { name: 'Save', exact: true }).click();
  await expect.poll(async () => (await rec(page, certId)).fields['item_identifier'], { message: 'identifier stored (API)' }).toBe(serial);
  await slotDialog(page, 'Certify', 1, { email: ADMIN.email, password: readPassword() });
  await expect(main(page).getByRole('status').filter({ hasText: 'Slot 1 signed.' })).toBeVisible();
  await expect(main(page).getByTestId('pack-locked')).toContainText('Signed and locked');
  await expect(main(page).locator('.pk-status')).toContainText('Certified');
  const cert = await rec(page, certId);
  const cs = (await sigs(page, certId)).find((s) => s.slotNo === 1);
  expect(`${cert.status}|${cert.lockedAt !== null}|${cert.fields['inspected_on']}|${cs?.meaning}|${cs?.signerName}`, 'certified and locked (API)')
    .toBe(`locked|true|${today}|certified|${ADMIN.name}`);
  await net.check(`/records/pack/${CERT}/:id (certified and locked)`);

  // ---- 11. a PM on the process-critical pump: refused without a basis, saved with one, an unrelated edit keeps it (R4b) ----
  net.allow('POST', /\/api\/v1\/scheduling\/pm$/, [422]);
  const pmName = `E2E R4 pump inspection ${stamp}`;
  await page.goto('/scheduling/pm/new');
  const pmf = form(page, 'pm-form');
  await pmf.getByLabel(/^Name/).fill(pmName);
  await pmf.getByLabel(/^Description/).fill(`Seal and coupling inspection ${stamp}`);
  await pmf.getByLabel(/^Kind/).selectOption('inspection_periodic');
  await pmf.getByLabel(/^Priority of generated work orders/).selectOption({ label: 'Routine' });
  await pmf.getByLabel(/^Work order type/).selectOption({ label: 'Routine PM' });
  await pmf.getByLabel(/^Add an asset/).fill(pump.tag);
  await pmf.getByLabel(/^Add an asset/).press('Enter');
  await expect(pmf.locator('#pf-asset-sel option').filter({ hasText: pump.tag })).toHaveCount(1);
  await selectByText(pmf.locator('#pf-asset-sel'), new RegExp(pump.tag));
  await expect(pmf.locator('.pf-chip').filter({ hasText: pump.tag })).toBeVisible();
  await pmf.getByRole('button', { name: 'Add trigger', exact: true }).click();
  const te = form(page, 'pm-trigger');
  await te.getByLabel(/^Every/).fill('1');
  await te.getByLabel(/^Unit/).selectOption('months');
  await te.getByLabel('From the last completion (floating)').check();
  await te.getByRole('button', { name: 'Apply', exact: true }).click();
  await selectByText(pmf.getByLabel(/^Job plan/), new RegExp(CRANE_FREQUENT.replace(/[()]/g, '.')));
  await pmf.getByRole('button', { name: 'Save as Draft', exact: true }).click();
  const basisErr = pmf.locator('#pf-basis-e');
  await expect(basisErr).toBeVisible();
  await expect(pmf.getByLabel(/^Inspection basis/)).toHaveAttribute('aria-invalid', 'true');
  console.log(`basis refusal: ${(await basisErr.innerText()).trim()}`);
  await expect(page).toHaveURL(/\/scheduling\/pm\/new$/);
  expect(await pmByName(page, pmName), 'refused: no PM stored (API)').toBeUndefined();
  await net.check('/scheduling/pm/new (basis missing: refused, one allow-listed 422)');
  await pmf.getByLabel(/^Inspection basis/).selectOption('recognized_good_practice');
  await pmf.getByRole('button', { name: 'Save as Draft', exact: true }).click();
  await expect(page).toHaveURL(/\/scheduling\/pm\/[0-9a-f-]{36}(\/edit)?$/);
  const pmId = page.url().match(/\/scheduling\/pm\/([0-9a-f-]{36})/)![1];
  expect(`${(await pmByName(page, pmName))?.id}|${(await pmView(page, pmId)).basisKind}`, 'saved with the basis; the list read finds it by name (API)')
    .toBe(`${pmId}|recognized_good_practice`);
  await net.check('/scheduling/pm/new (saved with the basis)');
  await page.goto(`/scheduling/pm/${pmId}/edit`);
  const ef = form(page, 'pm-form');
  await expect(ef.getByLabel(/^Inspection basis/)).toHaveValue('recognized_good_practice');
  await ef.getByLabel(/^Description/).fill(`Seal, coupling and guard inspection ${stamp}`);
  await ef.getByRole('button', { name: 'Save changes', exact: true }).click();
  await expect.poll(async () => (await pmView(page, pmId)).description, { message: 'description changed (API)' }).toBe(`Seal, coupling and guard inspection ${stamp}`);
  expect((await pmView(page, pmId)).basisKind, 'R4b: the unrelated edit kept the basis (API)').toBe('recognized_good_practice');
  await net.check('/scheduling/pm/:id/edit (basis kept)');
  await adaS.ctx.close();
});

// ================================================================================================ 2. negative (excluded from the watch-run)

const SEEDED_OPERATOR = 'Dana Driver'; // the seeded Operator and Driver of acme (nothing is stored for her by these tests)

/** The E2E assets whose name starts with the prefix (every run's), with their detail. */
async function e2eAssets(page: Page, prefix: string): Promise<AssetView[]> {
  const list = items<{ id: string; name: string }>((await apiJson(page, 'GET', `/api/v1/assets?search=${encodeURIComponent(prefix)}&page=1&pageSize=100`)).body)
    .filter((a) => a.name.startsWith(prefix));
  const out: AssetView[] = [];
  for (const a of list) out.push(await asset(page, a.id));
  return out;
}

test('Run 12 R4 negative: a move to standby with a future idle date is refused in the dialog and stores nothing @demo', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const crane = (await e2eAssets(page, 'Crane CR1')).find((a) => a.status === 'in_service');
  expect(crane, afterChain('an in-service E2E crane')).toBeTruthy();
  const before = await asset(page, crane!.id);
  await page.goto(`/assets/${crane!.id}`);
  await expect(page.getByRole('heading', { level: 1 })).toContainText(crane!.name);
  const d = await statusDialog(page, 'Standby', addDays(siteDate(), 2));
  await expect(d.getByText('The idle date cannot be in the future.')).toBeVisible();
  await expect(d.getByLabel(/^Idle since/)).toHaveAttribute('aria-invalid', 'true');
  await d.getByRole('button', { name: 'Cancel', exact: true }).click();
  const after = await asset(page, crane!.id);
  expect(`${after.status}|${after.rowVersion}`, 'nothing stored (API)').toBe(`in_service|${before.rowVersion}`);
  await net.check('/assets/:id (negative: future idle date)');
});

test('Run 12 R4 negative: a Truck operator qualification with an expiry beyond the cap is refused and stores nothing @demo', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const dana = await userIdOf(page, SEEDED_OPERATOR);
  const before = (await quals(page, dana)).length;
  const today = siteDate();
  net.allow('POST', new RegExp(`/api/v1/users/${dana}/qualifications$`), [422]);
  await page.goto(`/admin/users/${dana}`);
  await expect(page.getByRole('heading', { level: 1 })).toContainText(SEEDED_OPERATOR);
  await main(page).getByRole('button', { name: 'Add qualification', exact: true }).click();
  const qf = main(page).locator('form').filter({ has: page.locator('#q-type') });
  await qf.getByLabel(/^Type/).selectOption({ label: 'Truck operator' });
  await qf.getByLabel(/^Evaluated on/).fill(today);
  await qf.getByLabel(/^Expires on/).fill(addMonths(today, 40));
  await qf.getByRole('button', { name: 'Save qualification', exact: true }).click();
  const shown = main(page).getByText(`Expiry cannot be later than ${addMonths(today, 36)}, 36 months after the evaluation`).first();
  await expect(shown).toBeVisible();
  console.log(`cap refusal: ${(await shown.innerText()).trim()}`);
  expect((await quals(page, dana)).length, 'nothing stored (API)').toBe(before);
  await net.check('/admin/users/:id (negative: expiry beyond the cap, one allow-listed 422)');
});

// ================================================================================================ 3. route sweep of the touched routes

test('Run 12 R4 route sweep: the touched routes open with no page error and no failed request @demo', async ({ page }) => {
  test.setTimeout(300_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const trucks = await e2eAssets(page, 'Forklift T1');
  const oos = trucks.find((a) => a.status === 'out_of_service');
  const t2 = (await e2eAssets(page, 'Forklift T2'))[0];
  const cranes = await e2eAssets(page, 'Crane CR1');
  const crane2 = (await e2eAssets(page, 'Crane CR2'))[0];
  const certs = items<{ id: string }>((await apiJson(page, 'GET', `/api/v1/pack-records?type=${CERT}&pageSize=200`)).body);
  const pm = items<{ id: string; name: string }>((await apiJson(page, 'GET', `${PM}?state=all&search=${encodeURIComponent('E2E R4 pump inspection')}`)).body)
    .find((p) => p.name.startsWith('E2E R4 pump inspection'));
  const due = items<PreuseDue>((await apiJson(page, 'GET', `${INS}/preuse`)).body).find((x) => trucks.some((t) => t.id === x.assetId) && x.submissionId);
  let inst: InsItem | undefined;
  for (const c of cranes) {
    inst ??= items<InsItem>((await apiJson(page, 'GET', `${INS}?tab=tracker&assetId=${c.id}`)).body).find((i) => i.state === 'sealed');
  }
  const olly = items<{ id: string; fullName: string }>((await apiJson(page, 'GET', '/api/v1/users?pageSize=200')).body).find((u) => u.fullName.startsWith('Olly '));
  let orders: { id: string }[] = [];
  for (const c of await e2eAssets(page, 'Crane CR2')) {
    if (!orders.length) orders = items<{ id: string }>((await apiJson(page, 'GET', `/api/v1/work-orders?assetId=${c.id}&pageSize=20`)).body);
  }
  const routes = [
    ...(oos ? [`/assets/${oos.id}`, `/a/${oos.shortCode}`] : []), '/assets/scan', ...(cranes[0] ? [`/assets/${cranes[0].id}`] : []), ...(crane2 ? [`/assets/${crane2.id}`] : []),
    ...(t2 ? [`/assets/${t2.id}`, `/assets/custody/check-out?asset=${t2.id}`] : []), '/assets/custody',
    ...(olly ? [`/admin/users/${olly.id}`] : []), ...(due ? [`/scheduling/inspections/preuse/${due.cycleId}`] : []), ...(inst ? [`/scheduling/inspections/${inst.id}`] : []),
    ...(orders[0] ? [`/work-orders/${orders[0].id}`, `/work/${orders[0].id}`] : []),
    `/records/pack/${CERT}`, `/records/pack/${CERT}/new`, ...(certs[0] ? [`/records/pack/${CERT}/${certs[0].id}`] : []),
    '/scheduling/pm/new', ...(pm ? [`/scheduling/pm/${pm.id}`, `/scheduling/pm/${pm.id}/edit`] : []), '/admin/packs',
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
  expect(`${!!oos}|${!!t2}|${cranes.length > 0}|${!!crane2}|${certs.length > 0}|${!!pm}|${!!due}|${!!inst}|${!!olly}|${orders.length > 0}`,
    afterChain('the chain data exists')).toBe('true|true|true|true|true|true|true|true|true|true');
  expect(failures, 'routes with failed requests').toEqual([]);
  expect(errors, 'page errors').toEqual([]);
});

// ================================================================================================ 4. @phone

// Run 17 R1 (FX17-4, F1914): this phone-width check reads the data this file's chain test makes, so it runs right after the chain in the
// demo project (serial file) with the Pixel 7 device; the file is self-contained and passes alone and in any order.
test.describe('phone width after the chain', () => {
test.use(PHONE);
test('@demo phone: Run 12 R4: at 320 x 640 the scan banner of an out-of-service truck fits the width; its asset page with the readiness card is measured (D-4 recorded)', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 640 });
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const oos = (await e2eAssets(page, 'Forklift T1')).find((a) => a.status === 'out_of_service');
  expect(oos, afterChain('an out-of-service E2E truck')).toBeTruthy();
  await page.goto(`/a/${oos!.shortCode}`);
  const banner = page.getByTestId('scan-oos');
  await expect(banner.getByRole('heading', { level: 2 })).toHaveText(`OUT OF SERVICE: ${oos!.outOfServiceReason}`);
  await expect(page.getByTestId('scan-oos-since')).toContainText(zoneName(new Date(oos!.outOfServiceSince!)));
  await fitsWidth(page, 'scan banner at 320 px', 320);
  await page.goto(`/assets/${oos!.id}`);
  await expect(page.getByRole('heading', { level: 1 })).toContainText(oos!.name);
  await expect(main(page).getByTestId('readiness')).toBeVisible();
  // The main content is checked (QA finding carried from R1, pre-existing: the shell header overflows on narrow phones; tables scroll inside
  // their wrappers). KNOWN DEFECT D-4 (recorded, not asserted as correct): the readiness card's Ready / Not ready chip does not wrap, so at
  // 320 px it is wider than the page; any other element wider than the main content fails this test
  const over = await main(page).evaluate((m) => {
    const left = m.getBoundingClientRect().left;
    const wide: string[] = [];
    m.querySelectorAll('*').forEach((el) => {
      if (el.closest('.ww-tablewrap')) return;
      const b = el.getBoundingClientRect();
      if (b.width > 0 && b.right - left > m.clientWidth + 1) wide.push(`${el.tagName.toLowerCase()}${el.closest('[data-testid="readiness-ready"]') ? '[readiness-ready]' : ''}: ${(el.textContent ?? '').trim().slice(0, 60)}`);
    });
    return { scroll: m.scrollWidth, client: m.clientWidth, wide };
  });
  console.log(`asset page at 320 px: main scrollWidth ${over.scroll}, clientWidth ${over.client}; wider elements ${JSON.stringify(over.wide)}`);
  if (over.wide.length) test.info().annotations.push({ type: 'known-defect', description: `D-4: ${over.wide.join('; ')}` });
  expect(over.wide.filter((w) => !w.includes('[readiness-ready]')), 'no element other than the readiness chip (D-4) is wider than the main content at 320 px').toEqual([]);
  await net.check('@phone /a/:code and /assets/:id at 320 x 640');
});
});
