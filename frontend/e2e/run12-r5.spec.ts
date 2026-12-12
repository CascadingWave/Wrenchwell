import { Browser, BrowserContext, Locator, Page, expect, test } from '@playwright/test';
import { existsSync, readFileSync, writeFileSync } from 'node:fs';
import { freshCode, signIn, stateFile, totp } from './support';
import { PHONE, afterChain } from './support-run12';
import { apiJson, xsrf } from './support-r2a';
import { firstSite, items } from './support-r2b';
import { ADMIN, Person, apiWrite, main, opId, watch } from './support-run5a';

// Run 12 R5 E2E and runtime validation (QA23). Per-job lockout (SAF-37 to SAF-44; spec R5 section 6): the lockout record opened from the work
// order safety panel ("New lockout record for this order") on the revision pinned at the acknowledgment, the steps (a skip with its reason,
// a step recorded out of order and flagged), the notices to affected employees before and after, devices applied by each person for
// themself (one at phone width 412 px, one at 320 px), the group (a second technician joins), the refusal of a removal of another person's
// device by a technician, the close refused while devices are applied (each open item listed), the responsible person named and handed
// over (off-going, then on-coming), the removal of the second device by a Safety Coordinator through "Remove by another" with the three
// facts (the review task listed in the review queue), the own removal, the release steps, the close, the record closed with further entries
// refused, the skipped steps page, and a procedure exchange with outside personnel (slot 1 signed by the employer through the record's
// signing dialog; close refused while slot 2 is unsigned; slot 2 by the contractor's sign-only account; closed as acknowledged).
// Live stack (scripts/dev/stack.ps1, production build on the static server, /api proxied), seeded organization acme, shipped pack
// safety_energy_control loaded at the database reset.
// People (invited for this run, except Avery): Avery Admin (switches the pack on at the site through /admin/packs, gives Tess the Authorized
// Employee template through /admin/access/role-templates, writes the procedure and the work order, records the procedure exchange and signs
// its slot 1), Ada (Administrator, Safety Coordinator at North Plant: sets removal_exception_defined on the procedure, removes Ben's device by another person, reads
// the review queue), Tess (Technician + Authorized Employee at North Plant, authorized on the procedure: opens the record, records the steps
// and notices, applies and removes her device, is named responsible and hands over), Ben (Technician + Authorized Employee, not authorized on
// the procedure: works at 320 px, joins the group, applies his device, accepts the handover), Sam (a sign-only account bound to slot 2 of
// procedure_exchange: the contractor).
// Set-up through the product API with a signed-in session, never SQL (disclosed): the invited people; Ada's Safety Coordinator instance and
// Ben's Authorized Employee instance (Tess's through the UI); the procedure (create, header with the six sections, the approver Abe and
// removal_exception_defined = true set by Ada, the approve holder (the field requires_verb approve), one energy source and one isolation
// point) and its approval by Abe with his password (Run 12 Gate 4, disclosed amendment F1117: Abe is a second Administrator + Safety
// Coordinator, since F1062 refuses the approval by Ada, who edited the draft); the asset flagged lockout required and linked to the procedure; Tess's qualification
// scoped to the procedure (role authorized); the work order (created on the asset, approved, Tess and Ben assigned with the warnings
// acknowledged); the sign-only account of Sam (created through the API, its invitation accepted through the set-up wizard), its slot 2
// assignment and Sam's slot 2 signature (API: password and authenticator code).
// Calendar: every lockout time is the database clock (one host: the machine clock) shown on the site's clock with the zone named
// (America/Chicago, the seeded North Plant zone). The verification time and the removal's "verified at" are the current site-local minute,
// taken only once that minute has begun after the record was opened (the server refuses a time before the opening or in the future). The
// exchange date is the site-local date of today; the sign-only account expires 5 days ahead (the slot's cap is 14 days). Never the weekday.
//   1. chained happy path (the RV watch-run, @demo) - see the test title.
//   2. negative (desktop): a New lockout record on an order with no pinned procedure and no reason is refused under "Why no procedure
//      applies" and creates nothing.
//   3. route sweep of the lockout routes (desktop; the R6 sweep does not read the lazy safety children).
// Run 12 R5b (D1-D4 fixed): the known-defect annotations for R5-D1..D4 are removed. The person lists come from the record-scoped people read
// (Tess names herself responsible and hands over to Ben through the screen; no API workaround, no allow-listed GET /users 403); the record
// page fits 412 and 320 px (asserted, not annotated); the buttons at 320 px are pressed with plain clicks (no Enter fallback); the refused
// close names the release items in words.
//   4. @phone (Pixel 7, then 320 px): the closed record, the skipped steps and the exchange fit the width.
// Failed requests (status >= 400 or request failed) are counted per page; deliberate refusals are allow-listed by method, path and status.

test.describe.configure({ mode: 'serial' });

// Run 16 R3 (FX16-4): the chain data of the demo project must exist (one precondition and message for the whole file)
test.use({ actionTimeout: 20_000 }); // a hidden or disabled control fails the step instead of waiting for the test timeout

const stamp = Date.now().toString(36);
const STAMP = stamp.toUpperCase();
const ZONE = 'America/Chicago'; // the seeded site zone of North Plant
const PACK = 'safety_energy_control';
const IDENT = `E2E-LK-${STAMP}`;
const SECTIONS = ['shutdown_steps', 'isolation_steps', 'device_steps', 'stored_energy_steps', 'verification_steps', 'release_steps'];
const REVIEW_NAME = 'Review of a lockout device removed by another person';
const form = (page: Page, key: string) => page.locator(`form[data-ww-form="${key}"]`);
/** F750: the generic pack record detail asks for the eligible inspectors of every record; a record without an inspector slot answers 404 (by design). */
const ELIGIBLE = /\/api\/v1\/pack-records\/[^/]+\/eligible-inspectors$/;
const readPassword = (): string => readFileSync(process.env['WW_E2E_PASSWORD_FILE']!, 'utf8').trim();

type Device = { id: string; deviceId: string; status: string; appliedBy: string; appliedByName: string | null; removedBy: string | null; removedByName: string | null;
  removalByOtherAvailable: boolean; warnings: string[] };
type Step = { id: string; seq: number; code: string; status: string; outOfOrder: boolean; reason: string | null; method: string | null };
type Lockout = { id: string; status: string; siteId: string; workOrderId: string | null; workOrderNumber: string | null; procedureRevisionNo: number | null;
  procedureIdentifier: string | null; groupMode: boolean; openedAt: string; closedAt: string | null; sealedRegulated: boolean; devices: Device[]; steps: Step[];
  notifications: { phase: string; notifiedNames: string[] }[]; participants: { userId: string; status: string; exposed: boolean }[];
  responsible: { role: string; userId: string; status: string; basis: string | null }[]; pendingHandover: { fromUserId: string; toUserId: string } | null; warnings: string[] };
type Exchange = { id: string; status: string; workOrderNumber: string | null; fields: Record<string, string | null>; signatures: { slotNo: number; signerName: string }[] };
type Task = { id: string; templateCode?: string; templateName?: string; subjectKind: string; subjectId?: string | null; state: string };
type Asset = { id: string; tag: string; name: string; classId: string; locationId: string };

// ------------------------------------------------------------------------------------------------ calendar (site-local, never the weekday)

/** Site-local parts of an instant (America/Chicago). */
function siteParts(at: Date): { date: string; minute: string } {
  const p = Object.fromEntries(new Intl.DateTimeFormat('en-CA', { timeZone: ZONE, year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hourCycle: 'h23' })
    .formatToParts(at).map((x) => [x.type, x.value]));
  return { date: `${p['year']}-${p['month']}-${p['day']}`, minute: `${p['year']}-${p['month']}-${p['day']}T${p['hour']}:${p['minute']}` };
}

/** The current site-local minute, once that minute began at or after `after` (waits for the next minute when needed). */
async function minuteAfter(after: string): Promise<string> {
  const t = Date.parse(after);
  const nextMinute = Math.floor(t / 60_000) * 60_000 + (t % 60_000 === 0 ? 0 : 60_000);
  const wait = nextMinute - Date.now() + 1_500;
  if (wait > 0) await new Promise((r) => setTimeout(r, wait));
  return siteParts(new Date()).minute;
}

// ------------------------------------------------------------------------------------------------ API reads and set-up

const lockout = async (page: Page, id: string) => (await apiJson<Lockout>(page, 'GET', `/api/v1/lockout-records/${id}`)).body;
const exchange = async (page: Page, id: string) => (await apiJson<Exchange>(page, 'GET', `/api/v1/procedure-exchanges/${id}`)).body;
const rec = async (page: Page, id: string) => (await apiJson<{ id: string; rowVersion: number; recordVersion: number; status: string }>(page, 'GET', `/api/v1/pack-records/${id}`)).body;
const entries = async (page: Page, id: string) => items<{ entryKind: string; refEntryId: string | null; fields: Record<string, unknown> }>((await apiJson(page, 'GET', `/api/v1/pack-records/${id}/entries`)).body);
const tasks = async (page: Page) => items<Task>((await apiJson(page, 'GET', '/api/v1/reviews/tasks?state=open')).body);
const recordsOf = async (page: Page, type: string) => items<{ id: string; title: string; status: string }>((await apiJson(page, 'GET', `/api/v1/pack-records?type=${type}&pageSize=200`)).body);

async function patch<T>(page: Page, url: string, data: unknown): Promise<{ status: number; body: T }> {
  const res = await page.request.fetch(url, { method: 'PATCH', data, headers: await xsrf(page) });
  const text = await res.text();
  return { status: res.status(), body: (text ? JSON.parse(text) : null) as T };
}

async function userIdOf(page: Page, fullName: string): Promise<string> {
  const u = items<{ id: string; fullName: string }>((await apiJson(page, 'GET', '/api/v1/users?pageSize=200')).body).find((x) => x.fullName === fullName);
  expect(u, fullName).toBeTruthy();
  return u!.id;
}

/** The invitation wizard (full name, password, the authenticator enrolled; the key kept in the state file), for a person or a sign-only account. */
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
  writeFileSync(`${file}.step`, String(step)); // the next sign-in waits for a fresh step (support.freshCode)
  await g.getByLabel('Verification code').fill(totp(manual, step));
  await g.getByRole('button', { name: 'Verify code' }).click();
  await expect(g.getByTestId('recovery-codes').locator('li')).toHaveCount(10);
  await guest.close();
  expect(existsSync(file)).toBe(true);
}

/** A person of a baseline role invited for this run (one per first name). */
async function invite(admin: Page, browser: Browser, first: string, roleName: string, siteIds: string[] | null): Promise<Person> {
  const role = items<{ id: string; name: string }>((await apiJson(admin, 'GET', '/api/v1/roles')).body).find((r) => r.name === roleName);
  expect(role, `the baseline role ${roleName}`).toBeTruthy();
  const email = `e2e.r12r5.${first.toLowerCase()}.${stamp}@acme.test`;
  const name = `${first} ${stamp}`;
  const password = `E2e-${stamp}-R12r5-${first}-Ok`;
  const all = siteIds === null;
  const inv = await apiJson<{ acceptPath: string }>(admin, 'POST', '/api/v1/users', {
    fullName: name, email, employeeNumber: null, roleId: role!.id, allSites: all, siteIds: siteIds ?? [], reason: `E2E Run 12 R5 ${first}`, primarySiteId: all ? null : siteIds![0],
  });
  expect(inv.status, JSON.stringify(inv.body)).toBe(201);
  await acceptInvitation(browser, inv.body.acceptPath, email, name, password);
  return { email, name, password };
}

async function signedIn(browser: Browser, who: { email: string; name: string; password?: string }, viewport?: { width: number; height: number }): Promise<{ ctx: BrowserContext; page: Page }> {
  const ctx = await browser.newContext({ baseURL: test.info().project.use.baseURL, ...(viewport ? { viewport, isMobile: true, hasTouch: true } : {}) });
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
  await page.getByRole('dialog').getByLabel(/^Reason for change/).fill(`E2E Run 12 R5 energy control at ${siteName} ${stamp}`);
  await page.getByRole('dialog').getByRole('button', { name: 'Set site override on' }).click();
  const notice = page.getByRole('dialog').filter({ hasText: 'Confirm the applicability notice' });
  const active = row.getByText('Active', { exact: true });
  await expect(notice.or(active)).toBeVisible();
  if (await notice.isVisible()) await notice.getByRole('button', { name: 'I have read the notice' }).click();
  await expect(active).toBeVisible();
  return 'now';
}

/**
 * The approved procedure (API set-up): created and written by Avery (header, six sections, the approver Abe, one energy source, one isolation
 * point); removal_exception_defined set by Ada (the field requires the approve verb; Ada is Safety Coordinator); revision 1 approved by Abe.
 * Run 12 Gate 4 (disclosed amendment, F1117): Ada edits the draft header (removal_exception_defined), so under F1062 (the approver differs
 * from the uploader, the header's creator and its last editor) she may not approve it (409 document_approver_must_differ, correct product
 * behaviour); a second person holding pack_records.approve at the site (Abe, Administrator + Safety Coordinator) approves revision 1.
 */
async function approvedProcedure(page: Page, ada: { page: Page; id: string; password: string }, abe: { page: Page; id: string; password: string }, siteId: string): Promise<{ docId: string; headerId: string }> {
  const made = await apiWrite<{ id: string; headerRecordId: string }>(page, 'POST', '/api/v1/procedures',
    { title: `${IDENT} press lockout`, identifier: IDENT, kind: 'energy_control_procedure', form: 'structured', siteId, intendedUse: `Hydraulic press service ${stamp}` }, opId());
  expect(made.status, `create the procedure: ${JSON.stringify(made.body)}`).toBe(201);
  const header = made.body.headerRecordId;
  const f: Record<string, string> = { identifier: IDENT, intended_use: `Hydraulic press service ${stamp}`, equipment_covered: 'Hydraulic press, bay 3', form: 'structured', approver: abe.id };
  for (const s of SECTIONS) f[s] = `${s} written by the site safety person (E2E synthetic) ${stamp}`;
  const h = await patch(page, `/api/v1/pack-records/${header}`, { fields: f, rowVersion: (await rec(page, header)).rowVersion });
  expect(h.status, `the header and its sections: ${JSON.stringify(h.body)}`).toBe(200);
  const ex = await patch(ada.page, `/api/v1/pack-records/${header}`, { fields: { ...f, removal_exception_defined: 'true' }, rowVersion: (await rec(page, header)).rowVersion });
  expect(ex.status, `removal_exception_defined by Ada (approve holder): ${JSON.stringify(ex.body)}`).toBe(200);
  const es = await apiWrite(page, 'POST', `/api/v1/pack-records/${header}/entries`, { entryKind: 'energy_source', fields: { energy_type: 'electrical', magnitude: '480 V' }, occurredAt: null, refEntryId: null }, opId());
  expect(es.status, JSON.stringify(es.body)).toBe(201);
  const ip = await apiWrite(page, 'POST', `/api/v1/pack-records/${header}/entries`, {
    entryKind: 'isolation_point', fields: { code: `IP-${STAMP}`, energy_type: 'electrical', location_text: 'Disconnect DS-4, east wall', device: 'Fused disconnect', lock_capability: 'lockable' },
    occurredAt: null, refEntryId: null,
  }, opId());
  expect(ip.status, JSON.stringify(ip.body)).toBe(201);
  const ok = await apiWrite(abe.page, 'POST', `/api/v1/documents/${made.body.id}/revisions/1/approve`,
    { meaning: 'approved', password: abe.password, credential: abe.password, noRetraining: null }, opId());
  expect(ok.status, `Abe approves revision 1 (F1117: not Ada, who edited the draft): ${JSON.stringify(ok.body)}`).toBe(200);
  return { docId: made.body.id, headerId: header };
}

/** An asset at the seeded place of CWP-01 (API set-up), optionally flagged lockout required (protected pack flag, set by a person). */
async function assetAtCwp(page: Page, name: string, tag: string, flagged: boolean): Promise<Asset> {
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
  if (flagged) {
    const flag = await apiWrite<unknown>(page, 'POST', `/api/v1/assets/${made.body.id}/flags`, { code: 'safety.lockout_required', note: `E2E Run 12 R5 ${stamp}` }, opId());
    expect(flag.status, JSON.stringify(flag.body)).toBeLessThan(300);
  }
  return (await apiJson<Asset>(page, 'GET', `/api/v1/assets/${made.body.id}`)).body;
}

/** A corrective work order on the asset (API set-up): created, approved, assigned to the people (warnings acknowledged with a reason). */
async function orderOn(admin: Page, asset: Asset, title: string, assignTo: string[]): Promise<{ id: string; number: string }> {
  const lk = (await apiJson<{ types: { valueId: string; code: string }[]; priorities: { valueId: string; code: string }[] }>(admin, 'GET', '/api/v1/work-orders/lookups')).body;
  const made = await apiJson<{ id: string; number: string; rowVersion: number }>(admin, 'POST', '/api/v1/work-orders', {
    title, description: `Hydraulic press ram seal replacement ${stamp}`, typeId: lk.types.find((t) => t.code === 'corrective')!.valueId,
    priorityId: lk.priorities.find((p) => p.code === 'routine')!.valueId, locationId: asset.locationId, assetIds: [asset.id], plannedWork: null,
  });
  expect(made.status, `work order (API set-up): ${JSON.stringify(made.body)}`).toBe(201);
  const ok = await apiJson(admin, 'POST', `/api/v1/work-orders/${made.body.id}/transitions`, { transition: 'approve', rowVersion: made.body.rowVersion });
  expect(ok.status, JSON.stringify(ok.body)).toBe(200);
  if (assignTo.length) {
    const as = await apiJson(admin, 'POST', `/api/v1/work-orders/${made.body.id}/assignments`, { userIds: assignTo, teamId: null, acknowledgeWarnings: true, reason: 'E2E set-up: the press crew' });
    expect(as.status, JSON.stringify(as.body)).toBe(200);
  }
  return { id: made.body.id, number: made.body.number };
}

/** A role template instance through the API (set-up). */
async function templateFor(page: Page, code: string, userId: string, siteId: string, why: string): Promise<void> {
  const r = await apiWrite<unknown>(page, 'POST', `/api/v1/role-templates/${code}/instances`, { userId, siteId, reason: `${why} ${stamp}` }, opId());
  expect(r.status, `${code} (API set-up): ${JSON.stringify(r.body)}`).toBeLessThan(300);
}

// ------------------------------------------------------------------------------------------------ screens

/**
 * Clicks a form's submit button with a plain click (Run 12 R5b (D1-D4 fixed): R5-D3 is fixed, so no Enter fallback - a covered button fails
 * the click: Playwright's actionability check refuses a button another element intercepts, which is the live proof that nothing covers it).
 */
async function tap(page: Page, button: Locator, what: string): Promise<void> {
  await button.click({ timeout: 10_000 });
  console.log(`${what}: plain click at ${page.viewportSize()?.width} px`);
}

/** Records a step on the lockout record page (Step, Result, the reason or the verification fields), Record step; waits for "Step recorded.". */
async function recordStep(page: Page, label: string, o: { skip?: string; method?: string; verifiedAt?: string } = {}): Promise<void> {
  const f = main(page).getByTestId('lk-step-form');
  await f.getByLabel(/^Step/).selectOption({ label });
  if (o.skip) {
    await f.getByLabel(/^Result/).selectOption({ label: 'Skipped' });
    await f.getByLabel(/^Reason for skipping/).fill(o.skip);
  }
  if (o.method) {
    await f.getByLabel(/^Method/, { exact: false }).first().selectOption({ label: o.method });
    await f.getByLabel(/^Verified at/).fill(o.verifiedAt!);
  }
  await submitAndReload(page, f.getByRole('button', { name: 'Record step', exact: true }), /\/steps$/, 'Step recorded.');
}

/**
 * Submits a lockout form and waits for its POST answer and the record's read after it (the success banner of an earlier write may still be
 * shown, so the banner alone does not prove that this write ended).
 */
async function submitAndReload(page: Page, button: Locator, path: RegExp, banner: string): Promise<void> {
  const post = page.waitForResponse((r) => r.request().method() === 'POST' && path.test(new URL(r.url()).pathname));
  const read = page.waitForResponse((r) => r.request().method() === 'GET' && /\/api\/v1\/lockout-records\/[0-9a-f-]{36}$/.test(new URL(r.url()).pathname));
  await tap(page, button, banner); // Run 12 R5b (D1-D4 fixed): a plain click at every width
  const answer = await post;
  expect(answer.status(), `${banner} (${answer.url()})`).toBeLessThan(300);
  await read;
  await expect(main(page).getByRole('status').filter({ hasText: banner })).toBeVisible();
}

/** The steps table row of a step label (the last one when recorded twice). */
const stepRow = (page: Page, label: string) => main(page).getByRole('table', { name: 'Steps of this record' }).locator('tbody tr').filter({ hasText: label }).last();
const deviceRow = (page: Page, id: string) => main(page).getByTestId('lk-devices').locator('tbody tr').filter({ hasText: id });

/** Records a notice to affected employees (phase, how, other names), Record notice. */
async function recordNotice(page: Page, phase: 'Before application' | 'After release', how: string, names: string): Promise<void> {
  const f = form(page, 'lockout-notice');
  await f.getByLabel(/^When/).selectOption({ label: phase });
  await f.getByLabel(/^How/).fill(how);
  await f.getByLabel(/^Other names/).fill(names);
  await submitAndReload(page, f.getByRole('button', { name: 'Record notice', exact: true }), /\/notifications$/, 'Notice recorded.');
}

/** Applies one's own device (identifier, kind, isolation point, energy type), Apply device; waits for "Device X applied.". */
async function applyDevice(page: Page, id: string, point: string): Promise<void> {
  const f = main(page).getByTestId('lk-apply');
  await f.getByLabel(/^Device identifier/).fill(id);
  await f.getByLabel(/^Device kind/).selectOption('lock');
  await f.getByLabel(/^Isolation point/).fill(point);
  await f.getByLabel(/^Energy type/).selectOption('electrical');
  await submitAndReload(page, f.getByRole('button', { name: 'Apply device', exact: true }), /\/devices$/, `Device ${id} applied.`);
}

/** Elements of the main content wider than it (table wrappers scroll on their own); the shell header is outside main (R1 finding, pre-existing). */
async function wider(page: Page): Promise<{ scroll: number; client: number; wide: string[] }> {
  return main(page).evaluate((m) => {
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

/**
 * The main content fits the width: no element outside a table wrapper is wider than main, and main itself does not scroll sideways
 * (Run 12 R5b (D1-D4 fixed): R5-D2 is fixed, the lockout record page is asserted like every other page; its tables scroll inside their
 * .ww-tablewrap).
 */
async function fitsMain(page: Page, what: string): Promise<void> {
  const w = await wider(page);
  console.log(`${what}: main scrollWidth ${w.scroll}, clientWidth ${w.client}; ${w.wide.length} wider elements ${JSON.stringify(w.wide.slice(0, 6))}`);
  expect(w.wide, `${what}: no element wider than the main content`).toEqual([]);
  expect(w.scroll, `${what}: main does not scroll sideways`).toBeLessThanOrEqual(w.client + 1);
}

/** Signs a slot through the pack record page: the slot's button, the signing dialog (password; the authenticator code when asked), Sign. */
async function signSlot(page: Page, name: string, who: { email: string; password: string }): Promise<void> {
  const policy = page.waitForResponse((r) => /\/api\/v1\/pack-records\/[^/]+\/signature-policy/.test(r.url()));
  await main(page).getByRole('button', { name, exact: true }).click();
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
}

// ================================================================================================ 1. chained happy path

test('Run 12 R5 chain: procedure with the removal exception and a pinned work order -> New lockout record from the safety panel -> notice before, steps with a skip and an out-of-order step -> own device at 412 px -> a second technician joins at 320 px and applies his device -> removal of his device by the first technician refused -> close refused with the open items -> responsible named and handed over (off-going, on-coming) -> removal by another by the Safety Coordinator with the three facts and a review task -> own removal, release steps, notice after -> closed, further entries refused -> skipped steps -> procedure exchange slot 1 signed, close refused, slot 2 by the contractor, acknowledged @demo', async ({ page, browser }) => {
  test.setTimeout(1_800_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const site = await firstSite(page);
  const today = siteParts(new Date()).date;
  const switched = await switchOnAt(page, net, site.name);
  console.log(`pack switch ${PACK} at ${site.name}: ${switched}`);
  await net.check(`/admin/packs (${switched})`);

  // ---- set-up (API): people, templates, the procedure, the asset, the order ----
  const ada = await invite(page, browser, 'Ada', 'Administrator', null);
  // Run 12 Gate 4 (disclosed amendment, F1117): Abe, a second approve holder, approves the procedure revision Ada edited
  const abe = await invite(page, browser, 'Abe', 'Administrator', null);
  const tess = await invite(page, browser, 'Tess', 'Technician', [site.id]);
  const ben = await invite(page, browser, 'Ben', 'Technician', [site.id]);
  const [adaId, tessId, benId] = [await userIdOf(page, ada.name), await userIdOf(page, tess.name), await userIdOf(page, ben.name)];
  await templateFor(page, 'safety_coordinator', adaId, site.id, 'E2E Run 12 R5 Safety Coordinator');
  const abeId = await userIdOf(page, abe.name);
  await templateFor(page, 'safety_coordinator', abeId, site.id, 'E2E Run 12 R5 second approver (F1117)');
  await templateFor(page, 'authorized_employee', benId, site.id, 'E2E Run 12 R5 Authorized Employee');

  // Tess's Authorized Employee template through the role templates screen (UI)
  await page.goto('/admin/access/role-templates');
  await expect(page.getByRole('heading', { name: 'Role templates', level: 1 })).toBeVisible();
  const ae = main(page).locator('section[data-template="authorized_employee"]');
  await ae.getByRole('button', { name: 'Instantiate Authorized Employee' }).click();
  const ri = form(page, 'role-template-instance');
  await ri.getByLabel(/^Person/).selectOption({ label: tess.name });
  await ri.getByLabel(/^Site/).selectOption({ label: site.name });
  await ri.getByLabel(/^Reason/).fill(`Press crew lead at ${site.name} ${stamp}`);
  await ri.getByRole('button', { name: 'Instantiate' }).click();
  await expect(main(page).getByText(`Authorized Employee given to ${tess.name}.`)).toBeVisible();
  await expect(ae.locator('tbody tr').filter({ hasText: tess.name })).toContainText(`Press crew lead at ${site.name} ${stamp}`);
  await net.check('/admin/access/role-templates (Authorized Employee for Tess)');

  const adaS = await signedIn(browser, ada);
  const adaNet = watch(adaS.page);
  const abeS = await signedIn(browser, abe);
  const { docId } = await approvedProcedure(page, { page: adaS.page, id: adaId, password: ada.password }, { page: abeS.page, id: abeId, password: abe.password }, site.id);
  await abeS.ctx.close();
  const press = await assetAtCwp(page, `LOTO press ${stamp}`, `LK-${STAMP}`, true);
  const link = await apiWrite<unknown>(page, 'POST', `/api/v1/documents/${docId}/links`, { targetKind: 'asset', targetId: press.id, linkType: 'specific', locationText: 'Bay 3' }, opId());
  expect(link.status, `link the procedure to the press (API set-up): ${JSON.stringify(link.body)}`).toBeLessThan(300);
  const qtype = items<{ id: string; name: string }>((await apiJson(page, 'GET', '/api/v1/qualification-types')).body).find((t) => t.name === 'Energy control authorized employee');
  expect(qtype, 'the shipped qualification type (provisioned at switch-on)').toBeTruthy();
  const q = await apiWrite(page, 'POST', `/api/v1/users/${tessId}/qualifications`, {
    qualificationTypeId: qtype!.id, certificateNumber: `E2E-${STAMP}-T`, issuer: 'Site training', issuedOn: today, expiresOn: null, verified: true, rowVersion: null,
    scopeKind: 'document', scopeRefId: docId, scopeRevision: 1, roleCode: 'authorized', basis: null, attestations: null, assessorUserId: null, endedOn: null,
  }, opId());
  expect(q.status, `Tess authorized on the procedure (API set-up): ${JSON.stringify(q.body)}`).toBeLessThan(300);
  const woTitle = `E2E R5 press ram seal ${stamp}`;
  const wo = await orderOn(page, press, woTitle, [tessId, benId]);
  const wo0 = (await apiJson<{ safety?: { items?: { kind: string; documentId?: string | null }[] } }>(page, 'GET', `/api/v1/work-orders/${wo.id}`)).body;
  expect(wo0.safety?.items?.filter((i) => i.kind === 'loto' && i.documentId === docId).length, 'one loto item from the link (API)').toBe(1);
  console.log(`set-up: procedure ${IDENT} (${docId}), press ${press.tag}, order ${wo.number} (${wo.id})`);

  // ---- 1. Tess acknowledges the safety panel (pins revision 1) and opens New lockout record from it ----
  const tessS = await signedIn(browser, tess);
  const tp = tessS.page;
  const tessNet = watch(tp);
  // Run 12 R5b (D1-D4 fixed): the lockout detail reads its people from GET /lockout-records/{id}/people; a GET /users would be an unexpected request
  await tp.goto(`/work/${wo.id}`);
  await expect(tp.getByRole('heading', { level: 1 })).toContainText(woTitle);
  const panel = main(tp).locator('section').filter({ has: tp.locator('#sf-title') });
  await panel.getByRole('button', { name: 'I have read this' }).click();
  await expect(panel.getByTestId('loto-revision')).toContainText(`Procedure revision 1, effective ${today}`);
  const pinned = (await apiJson<{ safety?: { items?: { kind: string; documentId?: string | null; revisionNo?: number | null }[] } }>(page, 'GET', `/api/v1/work-orders/${wo.id}`)).body;
  expect(pinned.safety?.items?.find((i) => i.kind === 'loto' && i.documentId === docId)?.revisionNo, 'pinned to revision 1 at the acknowledgment (API)').toBe(1);
  await tessNet.check('/work/:id as Tess (acknowledged)');
  await panel.getByTestId('loto-new-lockout').click();
  await expect(tp).toHaveURL(new RegExp(`/safety/lockout\\?workOrderId=${wo.id}$`));
  const nf = form(tp, 'lockout-new');
  await expect(nf).toBeVisible();
  await expect(nf.getByLabel(/^Work order/)).toHaveValue(`${wo.number} ${woTitle}`);
  await nf.getByLabel(/^Group lockout/).check();
  await nf.getByLabel(/^Work description/).fill(`Ram seal replacement, bay 3 ${stamp}`);
  await nf.getByRole('button', { name: 'Open the record', exact: true }).click();
  await expect(tp).toHaveURL(/\/safety\/lockout\/[0-9a-f-]{36}$/);
  const lkId = tp.url().split('/').pop()!;
  await expect(tp.getByRole('heading', { level: 1, name: `Lockout record ${wo.number}` })).toBeVisible();
  const links = main(tp).locator('section').filter({ has: tp.locator('#lk-links-h') });
  await expect(links.getByRole('link', { name: `${IDENT} revision 1` })).toBeVisible();
  await expect(links).toContainText('Group lockout');
  await expect(main(tp).getByTestId('lk-connection')).toContainText('This screen needs a connection');
  await expect(main(tp).getByText(`Times are in the site time zone (${ZONE}).`).first()).toBeVisible();
  const l0 = await lockout(page, lkId);
  expect(`${l0.status}|${l0.workOrderId}|${l0.procedureIdentifier}|${l0.procedureRevisionNo}|${l0.groupMode}`, 'opened on the order, pinned revision 1, group (API)')
    .toBe(`open|${wo.id}|${IDENT}|1|true`);
  await tessNet.check('/safety/lockout?workOrderId= -> /safety/lockout/:id as Tess (record opened)');

  // ---- 2. notice before application; steps: a step out of order (flagged), a skip with its reason, the verification ----
  await recordNotice(tp, 'Before application', 'Radio call and a sign at the press', 'Line 3 operators; Area supervisor');
  await expect(main(tp).locator('section').filter({ has: tp.locator('#lk-not-h') })).toContainText('Before application: Line 3 operators, Area supervisor');
  await recordStep(tp, 'Knowledge of the energy and hazards');
  await recordStep(tp, 'Shutdown');
  await recordStep(tp, 'Device application'); // before Isolation: out of order (sequence shutdown, isolation, device application, verification)
  await expect(stepRow(tp, 'Device application').getByText('Out of order', { exact: true })).toBeVisible();
  await recordStep(tp, 'Isolation');
  const skipReason = `No stored energy: the accumulator is already drained at shutdown ${stamp}`;
  await recordStep(tp, 'Stored energy relieved', { skip: skipReason });
  await expect(stepRow(tp, 'Stored energy relieved')).toContainText('Skipped');
  await expect(stepRow(tp, 'Stored energy relieved')).toContainText(skipReason);
  const verifiedAt = await minuteAfter(l0.openedAt);
  await recordStep(tp, 'Verification of isolation', { method: 'Try start', verifiedAt });
  await expect(stepRow(tp, 'Verification of isolation')).toContainText('Try start');
  await expect(stepRow(tp, 'Verification of isolation')).toContainText(`Verified at ${verifiedAt.replace('T', ' ')} (${ZONE})`);
  const l1 = await lockout(page, lkId);
  const byCode = (c: string) => l1.steps.filter((s) => s.code === c).map((s) => `${s.status}:${s.outOfOrder}`).join();
  expect(['shutdown', 'device_application', 'isolation', 'stored_energy_relieved', 'verification_of_isolation'].map(byCode).join('|'), 'steps stored with the flag (API)')
    .toBe('done:false|done:true|done:false|skipped:false|done:false');
  expect(l1.steps.find((s) => s.code === 'stored_energy_relieved')?.reason, 'the skip reason stored (API)').toBe(skipReason);
  await tessNet.check('/safety/lockout/:id as Tess (notice before, steps)');

  // ---- 3. Tess applies her own device at phone width (412 x 915) ----
  const tessDevice = `L-T-${STAMP}`;
  await tp.setViewportSize({ width: 412, height: 915 });
  await tp.reload();
  await expect(tp.getByRole('heading', { level: 1, name: `Lockout record ${wo.number}` })).toBeVisible();
  await applyDevice(tp, tessDevice, 'Disconnect DS-4, east wall');
  await expect(deviceRow(tp, tessDevice)).toContainText('Applied');
  await expect(deviceRow(tp, tessDevice)).toContainText(tess.name);
  await fitsMain(tp, 'lockout record with the apply form at 412 px');
  await tp.setViewportSize({ width: 1280, height: 720 });
  await tessNet.check('/safety/lockout/:id as Tess at 412 px (device applied)');

  // ---- 4. Ben at 320 x 640: joins the group and applies his device ----
  const benS = await signedIn(browser, ben, { width: 320, height: 640 });
  const bp = benS.page;
  const benNet = watch(bp);
  // Run 12 R5b (D1-D4 fixed): no allow-listed GET /users 403 any more (R5-D1)
  await bp.goto(`/safety/lockout/${lkId}`);
  await expect(bp.getByRole('heading', { level: 1, name: `Lockout record ${wo.number}` })).toBeVisible();
  const join = form(bp, 'lockout-join');
  await join.getByLabel(/^Crew/).fill('Press crew B');
  await tap(bp, join.getByRole('button', { name: 'Join the group', exact: true }), 'Join the group at 320 px');
  await expect(main(bp).getByRole('status').filter({ hasText: 'You joined the group.' })).toBeVisible();
  const benDevice = `L-B-${STAMP}`;
  await applyDevice(bp, benDevice, 'Hydraulic valve HV-2');
  const benRow = deviceRow(bp, benDevice);
  await expect(benRow).toContainText(ben.name);
  // Ben holds no authorization on the pinned procedure: recorded on his device, never blocked (D6)
  await expect(benRow).toContainText('The person is not authorized on the pinned procedure (recorded, not blocked).');
  await expect(main(bp).getByRole('table', { name: 'Participants and exposure' }).locator('tbody tr').filter({ hasText: ben.name })).toContainText('Exposed (a device of theirs is applied)');
  await fitsMain(bp, 'lockout record with the apply form at 320 px');
  await benNet.check('/safety/lockout/:id as Ben at 320 px (joined, device applied)');
  const l2 = await lockout(page, lkId);
  expect(l2.devices.map((d) => `${d.deviceId}:${d.status}:${d.appliedBy === tessId ? 'Tess' : d.appliedBy === benId ? 'Ben' : d.appliedBy}`).sort().join(), 'both devices applied by their own appliers (API)')
    .toBe([`${benDevice}:applied:Ben`, `${tessDevice}:applied:Tess`].sort().join());
  expect(l2.participants.find((p) => p.userId === benId)?.exposed, 'Ben in the group, exposed (API)').toBe(true);

  // ---- 5. BLOCKED PATH 1: Tess cannot remove Ben's device; nothing changes ----
  await tp.reload();
  await expect(deviceRow(tp, benDevice)).toContainText('Applied');
  // the screen offers Tess no removal of Ben's device (only its applier removes it; removal by another needs approve): no button in the row
  await expect(deviceRow(tp, benDevice).getByRole('button')).toHaveCount(0);
  await expect(deviceRow(tp, tessDevice).getByRole('button', { name: `Remove device ${tessDevice}` })).toBeVisible();
  // the same attempt sent from Tess's session (the screen has no control for it): refused by the server (disclosed: an API attempt)
  const benEntry = l2.devices.find((d) => d.deviceId === benDevice)!;
  tessNet.allow('POST', new RegExp(`/api/v1/lockout-records/${lkId}/devices/${benEntry.id}/remove$`), [403]);
  const refusedRemove = await apiWrite<{ code?: string; detail?: string }>(tp, 'POST', `/api/v1/lockout-records/${lkId}/devices/${benEntry.id}/remove`, { removedAt: null }, opId());
  console.log(`Tess removes Ben's device (API): ${refusedRemove.status} ${JSON.stringify(refusedRemove.body)}`);
  expect(`${refusedRemove.status}|${refusedRemove.body?.code}`, 'refused: only the applier removes (API)').toBe('403|removal_by_applier_only');
  expect((await lockout(page, lkId)).devices.find((d) => d.deviceId === benDevice)?.status, 'nothing changed: still applied (API)').toBe('applied');
  await tessNet.check('/safety/lockout/:id as Tess (removal of another person\'s device refused: the API attempt, 403)');

  // ---- 6. BLOCKED PATH 2: close while devices are applied: refused, each open item listed ----
  tessNet.allow('POST', new RegExp(`/api/v1/pack-records/${lkId}/status$`), [409]);
  await main(tp).getByRole('button', { name: 'Close record', exact: true }).click();
  const closeItems = main(tp).getByTestId('lk-close-items');
  await expect(closeItems).toContainText('This record cannot close yet');
  await expect(closeItems.getByRole('listitem').filter({ hasText: `Device ${tessDevice} is still applied.` })).toHaveCount(1);
  await expect(closeItems.getByRole('listitem').filter({ hasText: `Device ${benDevice} is still applied.` })).toHaveCount(1);
  const listed = await closeItems.getByRole('listitem').allInnerTexts();
  console.log(`close refused, items: ${JSON.stringify(listed)}`);
  // Run 12 R5b (D1-D4 fixed): the release items are named in words (the shipped layout's step labels and close messages), never by code
  for (const item of ['Work area inspected is not recorded.', 'Employees positioned is not recorded.',
    'Affected employees told after release: record the notice after release, or skip the step with a reason.']) {
    await expect(closeItems.getByRole('listitem').filter({ hasText: item }), `close item "${item}"`).toHaveCount(1);
  }
  expect(listed.length, 'two devices and the three release items').toBe(5);
  expect(listed.filter((x) => /[a-z]+_[a-z_]+/.test(x)), 'no step code in the listed items').toEqual([]);
  expect((await lockout(page, lkId)).status, 'refused: still open (API)').toBe('open');
  await tessNet.check('/safety/lockout/:id as Tess (close refused, one allow-listed 409)');

  // ---- 7. the responsible person named (Tess), then handed over: off-going Tess, on-coming Ben ----
  // Run 12 R5b (D1-D4 fixed): the person lists come from the record-scoped read GET /lockout-records/{id}/people (F868), so Tess (a
  // Technician with the Authorized Employee template, no users.view) names herself and hands over to Ben through the screen (no API workaround)
  const rf = form(tp, 'lockout-responsible');
  const options = await rf.getByLabel(/^Person/).locator('option').allInnerTexts();
  console.log(`Tess's person list on the lockout record: ${JSON.stringify(options)}`);
  expect(options, 'Tess and Ben are offered on the record (record-scoped people)').toEqual(expect.arrayContaining([tess.name, ben.name]));
  const resp = main(tp).getByTestId('lk-responsible');
  await rf.getByLabel(/^Role/).selectOption({ label: 'Responsible authorized employee' });
  await rf.getByLabel(/^Person/).selectOption({ label: tess.name });
  await tap(tp, rf.getByRole('button', { name: 'Name person', exact: true }), 'Name person (Tess)');
  await expect(main(tp).getByRole('status').filter({ hasText: 'Person named.' })).toBeVisible();
  await expect(resp).toContainText(`${tess.name} (Named)`);
  const hf = form(tp, 'lockout-handover');
  await expect(hf).toBeVisible(); // offered to the current responsible person
  const handTo = await hf.getByLabel(/^Hand over to/).locator('option').allInnerTexts();
  expect(handTo, 'the on-coming list is the record people minus Tess').toContain(ben.name);
  expect(handTo, 'the on-coming list is the record people minus Tess').not.toContain(tess.name);
  await hf.getByLabel(/^Hand over to/).selectOption({ label: ben.name });
  await tap(tp, hf.getByRole('button', { name: 'Hand over', exact: true }), 'Hand over (Tess to Ben)');
  await expect(main(tp).getByRole('status').filter({ hasText: 'Handover acknowledged. Waiting for the on-coming person to accept.' })).toBeVisible();
  await expect(resp.getByTestId('lk-pending')).toContainText(`Handover from ${tess.name} to ${ben.name} acknowledged`);
  await tessNet.check('/safety/lockout/:id as Tess (responsible named, off-going handover)');
  await bp.reload();
  await tap(bp, main(bp).getByRole('button', { name: 'Accept the handover', exact: true }), 'Accept the handover at 320 px');
  await expect(main(bp).getByRole('status').filter({ hasText: 'You are now the responsible person.' })).toBeVisible();
  await expect(main(bp).getByTestId('lk-responsible')).toContainText(`${ben.name} (Handover)`);
  const l3 = await lockout(page, lkId);
  expect(`${l3.responsible.filter((r) => r.role === 'responsible' && r.status === 'current').map((r) => `${r.userId === benId ? 'Ben' : r.userId}:${r.basis}`).join()}|${l3.pendingHandover}`,
    'Ben is the responsible person by handover, nothing pending (API)').toBe('Ben:handover|null');
  await benNet.check('/safety/lockout/:id as Ben (handover accepted)');
  await benS.ctx.close();

  // the open records list (Avery): the record, its order, devices applied and the responsible person
  await page.goto('/safety/lockout');
  await expect(page.getByRole('heading', { name: 'Lockout records', level: 1 })).toBeVisible();
  // Run 17 R1 (FX17-7, F1933): the list shows one site, the default first in sort order (another spec's "E2E Site ..." can come first):
  // the record's site is chosen (the run4-r1 class)
  // FX15-20 / PackNotices.cs: on /safety/lockout the notices read answers 404 by design for a site with no notice in force (allowed there only)
  net.allow('GET', /^\/api\/v1\/packs\/notices(\?.*)?$/, [404]);
  const lkSite = main(page).locator('#lk-site');
  await expect(lkSite).toBeVisible();
  await lkSite.selectOption({ label: (await firstSite(page)).name });
  const openRow = main(page).locator('tbody tr').filter({ has: page.getByRole('link', { name: `Open the lockout record of ${wo.number}` }) });
  await expect(openRow).toContainText(wo.number);
  await expect(openRow).toContainText(ben.name);
  await expect(openRow.locator('td').nth(4)).toHaveText('2');
  await net.check('/safety/lockout (open list)');

  // ---- 8. Ada (Safety Coordinator) removes Ben's device by another person with the three facts; a review task is opened ----
  const tasksBefore = (await tasks(adaS.page)).filter((t) => t.subjectId === lkId).length;
  await adaS.page.goto(`/safety/lockout/${lkId}`);
  await expect(adaS.page.getByRole('heading', { level: 1, name: `Lockout record ${wo.number}` })).toBeVisible();
  await deviceRow(adaS.page, benDevice).getByRole('button', { name: `Remove device ${benDevice} by another person` }).click();
  const of = form(adaS.page, 'lockout-remove-other');
  await expect(adaS.page.getByRole('heading', { name: `Removal of device ${benDevice} by another person` })).toBeVisible();
  await of.getByLabel(/^Verified by/).fill('Shift lead (gate log checked: Ben left the site)');
  await of.getByLabel(/^Verified at/).fill(siteParts(new Date()).minute); // not in the future (the server's only bound on this time)
  await of.getByLabel(/^Contact efforts/).fill(`Called Ben's phone twice and sent a text; no answer by 15 minutes ${stamp}`);
  await of.getByLabel('Will be informed before resuming work').check();
  await of.getByRole('button', { name: 'Remove by another', exact: true }).click();
  await expect(main(adaS.page).getByRole('status').filter({ hasText: `Device ${benDevice} removed by another person. The Safety Coordinator is told.` })).toBeVisible();
  await expect(deviceRow(adaS.page, benDevice)).toContainText('Removed by another person');
  await expect(deviceRow(adaS.page, benDevice)).toContainText(ada.name);
  const l4 = await lockout(page, lkId);
  const benAfter = l4.devices.find((d) => d.deviceId === benDevice)!;
  expect(`${benAfter.status}|${benAfter.removedBy === adaId}`, 'removed_by_other by Ada (API)').toBe('removed_by_other|true');
  const facts = (await entries(page, lkId)).find((e) => e.entryKind === 'removal_exception' && e.refEntryId === benEntry.id);
  expect(`${facts?.fields['applier_informed']}|${(facts?.fields['contact_efforts'] as string | undefined)?.startsWith("Called Ben's phone")}`, 'the three facts stored as the removal_exception entry (API)')
    .toBe('before_resuming|true');
  await adaNet.check('/safety/lockout/:id as Ada (removed by another)');
  await expect.poll(async () => (await tasks(adaS.page)).filter((t) => t.subjectId === lkId).length, { message: 'a review task on the record (API)' }).toBe(tasksBefore + 1);
  const task = (await tasks(adaS.page)).find((t) => t.subjectId === lkId)!;
  expect(`${task.templateCode}|${task.subjectKind}|${task.state}`, 'the removal review task (API)').toBe('lockout_removed_by_other_review|pack_record|open');
  await adaS.page.goto('/reviews');
  await expect(adaS.page.getByRole('heading', { name: 'Review tasks', level: 1 })).toBeVisible();
  const taskRow = main(adaS.page).locator('tbody tr').filter({ has: adaS.page.locator(`a[href="/reviews/${task.id}"]`) });
  await expect(taskRow).toContainText(REVIEW_NAME);
  console.log(`review task row: ${(await taskRow.innerText()).replace(/\s+/g, ' ')}`);
  await adaNet.check('/reviews as Ada (the removal review task listed)');

  // ---- 9. Tess removes her own device; release steps and the notice after release ----
  await tp.reload();
  await deviceRow(tp, tessDevice).getByRole('button', { name: `Remove device ${tessDevice}` }).click();
  await form(tp, 'lockout-remove').getByRole('button', { name: 'Remove', exact: true }).click();
  await expect(main(tp).getByRole('status').filter({ hasText: `Device ${tessDevice} removed.` })).toBeVisible();
  await expect(deviceRow(tp, tessDevice)).toContainText('Removed');
  const release = main(tp).locator('section').filter({ has: tp.locator('#lk-rel-h') });
  await release.getByRole('button', { name: 'Record the step Work area inspected' }).click();
  await expect(main(tp).getByTestId('lk-step-form').getByLabel(/^Step/)).toHaveValue('area_inspected');
  await submitAndReload(tp, main(tp).getByTestId('lk-step-form').getByRole('button', { name: 'Record step', exact: true }), /\/steps$/, 'Step recorded.');
  await recordStep(tp, 'Employees positioned');
  await recordNotice(tp, 'After release', 'Told at the press before restart', 'Line 3 operators');
  await expect(release.locator('li').filter({ hasText: 'Work area inspected' })).toContainText('Done');
  await expect(release.locator('li').filter({ hasText: 'Employees positioned' })).toContainText('Done');
  await tessNet.check('/safety/lockout/:id as Tess (own removal, release)');

  // ---- 10. close: succeeds; the record shows closed and takes no further entry ----
  await main(tp).getByRole('button', { name: 'Close record', exact: true }).click();
  await expect(main(tp).getByRole('status').filter({ hasText: 'Lockout record closed.' })).toBeVisible();
  await expect(main(tp).locator('.ww-pagehead .ww-sub')).toContainText('Closed');
  await expect(main(tp).getByText('This record is closed and sealed. Corrections are dated addenda on the pack record.')).toBeVisible();
  await expect(main(tp).getByTestId('lk-step-form')).toHaveCount(0);
  await expect(main(tp).getByTestId('lk-apply')).toHaveCount(0);
  await expect(main(tp).getByRole('button', { name: 'Close record' })).toHaveCount(0);
  const l5 = await lockout(page, lkId);
  expect(`${l5.status}|${l5.closedAt !== null}|${l5.sealedRegulated}`, 'closed and sealed (API)').toBe('closed|true|true');
  // a further entry sent from Tess's session (the screen offers no form any more): refused (disclosed: an API attempt)
  tessNet.allow('POST', new RegExp(`/api/v1/lockout-records/${lkId}/steps$`), [409]);
  const late = await apiWrite<{ code?: string }>(tp, 'POST', `/api/v1/lockout-records/${lkId}/steps`,
    { code: 'area_inspected', status: 'done', method: null, methodNote: null, verifiedAt: null, reason: null, continuesReason: null }, opId());
  console.log(`entry after close (API): ${late.status} ${JSON.stringify(late.body)}`);
  expect(`${late.status}|${late.body?.code}`, 'refused after close (API)').toBe('409|record_sealed');
  expect((await lockout(page, lkId)).steps.length, 'nothing stored after close (API)').toBe(l5.steps.length);
  await tessNet.check('/safety/lockout/:id as Tess (closed; a further entry refused: the API attempt, 409)');

  // ---- 11. skipped steps: the skip with its reason and the out-of-order step ----
  await tp.goto('/safety/lockout');
  await main(tp).getByRole('navigation', { name: 'Lockout screens' }).getByRole('link', { name: 'Skipped steps', exact: true }).click();
  await expect(tp).toHaveURL(/\/safety\/lockout\/skipped$/);
  await expect(tp.getByRole('heading', { name: 'Skipped and out-of-order steps', level: 1 })).toBeVisible();
  const skRows = main(tp).locator('tbody tr').filter({ hasText: wo.number });
  await expect(skRows.filter({ hasText: 'Stored energy relieved' })).toContainText(skipReason);
  await expect(skRows.filter({ hasText: 'Stored energy relieved' })).toContainText('Skipped');
  await expect(skRows.filter({ hasText: 'Device application' }).getByText('Out of order', { exact: true })).toBeVisible();
  await expect(skRows.filter({ hasText: 'Stored energy relieved' })).toContainText(tess.name);
  await tessNet.check('/safety/lockout/skipped as Tess');
  await tessS.ctx.close();

  // ---- 12. procedure exchange with outside personnel: recorded on the order, slot 1 signed by the employer ----
  await page.goto('/safety/lockout/exchange');
  await expect(page.getByRole('heading', { name: 'Procedure exchanges', level: 1 })).toBeVisible();
  await main(page).getByRole('button', { name: 'New procedure exchange', exact: true }).click();
  const xf = form(page, 'exchange-new');
  await xf.getByLabel(/^Work order/).fill(wo.number);
  await xf.getByRole('button', { name: `${wo.number} ${woTitle}` }).click();
  await xf.getByLabel(/^Exchange kind/).selectOption({ label: 'Lockout' });
  const company = `Delta Electric (synthetic) ${stamp}`;
  await xf.getByLabel(/^Contractor company/).fill(company);
  await xf.getByLabel(/^Contractor contact/).fill('Sam, site lead');
  await xf.getByLabel('The on-site employer informed the contractor of its procedures').check();
  await xf.getByLabel('The contractor informed the on-site employer of its procedures').check();
  await xf.getByLabel(/^Date of the exchange/).fill(today);
  await xf.getByLabel(/^Procedures covered/).fill(`${IDENT} and the contractor's panel lockout`);
  await xf.getByRole('button', { name: 'Record the exchange', exact: true }).click();
  await expect(page).toHaveURL(/\/safety\/lockout\/exchange\/[0-9a-f-]{36}$/);
  const exId = page.url().split('/').pop()!;
  await expect(page.getByRole('heading', { level: 1, name: `Procedure exchange ${wo.number}` })).toBeVisible();
  await expect(main(page)).toContainText(company);
  const sigTable = main(page).getByTestId('xd-signatures');
  await expect(sigTable.locator('tbody tr')).toHaveCount(2);
  await expect(sigTable.locator('tbody tr').first()).toContainText('Not signed');
  const x0 = await exchange(page, exId);
  expect(`${x0.status}|${x0.workOrderNumber}|${x0.fields['contractor_company']}|${x0.fields['employer_informed_contractor']}|${x0.fields['exchange_date']}`, 'exchange stored (API)')
    .toBe(`open|${wo.number}|${company}|true|${today}`);
  await net.check('/safety/lockout/exchange (exchange recorded)');
  net.allow('GET', ELIGIBLE, [404]);
  await sigTable.getByRole('link', { name: 'Sign on the record' }).click();
  await expect(page).toHaveURL(new RegExp(`/records/pack/procedure_exchange/${exId}$`));
  await signSlot(page, 'Sign slot 1', { email: ADMIN.email, password: readPassword() });
  await expect(main(page).getByRole('status').filter({ hasText: 'Slot 1 signed.' })).toBeVisible();
  await net.check('/records/pack/procedure_exchange/:id (slot 1 signed; eligible-inspectors 404 allow-listed, F750)');

  // BLOCKED PATH 3: close as acknowledged with slot 2 unsigned: refused, the slot listed
  net.allow('POST', new RegExp(`/api/v1/pack-records/${exId}/status$`), [409]);
  await page.goto(`/safety/lockout/exchange/${exId}`);
  await expect(sigTable.locator('tbody tr').first()).toContainText(ADMIN.name);
  await main(page).getByRole('button', { name: 'Close as acknowledged', exact: true }).click();
  await expect(main(page).getByTestId('lk-close-items').getByRole('listitem')).toHaveText(['Slot 2 (contractor acknowledged) is not signed.']);
  expect((await exchange(page, exId)).status, 'refused: still open (API)').toBe('open');
  await net.check('/safety/lockout/exchange/:id (close refused: slot 2 unsigned, one allow-listed 409)');

  // slot 2: the contractor's sign-only account (API set-up: account, invitation accepted through the wizard, slot assignment, signature)
  const samEmail = `e2e.r12r5.sam.${stamp}@outside.test`;
  const samName = `Sam ${stamp}`;
  const samPassword = `E2e-${stamp}-R12r5-Sam-Ok`;
  const expires = new Date(Date.now() + 5 * 86_400_000).toISOString();
  const so = await apiWrite<{ id: string; userId: string; acceptPath: string }>(page, 'POST', '/api/v1/sign-only-accounts',
    { name: samName, email: samEmail, recordTypeCode: 'procedure_exchange', slotNo: 2, expiresAt: expires }, opId());
  expect(so.status, `sign-only account (API set-up): ${JSON.stringify(so.body)}`).toBeLessThan(300);
  await acceptInvitation(browser, so.body.acceptPath, samEmail, samName, samPassword);
  const asg = await apiWrite<unknown>(page, 'POST', `/api/v1/pack-records/${exId}/slot-assignments`, { slotNo: 2, userId: so.body.userId }, opId());
  expect(asg.status, `slot 2 assigned to Sam (API set-up): ${JSON.stringify(asg.body)}`).toBeLessThan(300);
  const samS = await signedIn(browser, { email: samEmail, name: samName, password: samPassword });
  const file = stateFile('acme', samEmail);
  const sam2 = await apiWrite<unknown>(samS.page, 'POST', `/api/v1/pack-records/${exId}/signatures`, {
    slotNo: 2, recordVersion: (await rec(page, exId)).recordVersion, password: samPassword, secondFactorCode: await freshCode(samS.page, file, readFileSync(file, 'utf8').trim()), overrideReason: null,
  }, opId());
  expect(sam2.status, `Sam signs slot 2 (API set-up): ${JSON.stringify(sam2.body)}`).toBeLessThan(300);
  await samS.ctx.close();

  await page.reload();
  await expect(sigTable.locator('tbody tr').nth(1)).toContainText(samName);
  await main(page).getByRole('button', { name: 'Close as acknowledged', exact: true }).click();
  await expect(main(page).getByRole('status').filter({ hasText: 'Procedure exchange closed as acknowledged.' })).toBeVisible();
  await expect(main(page).locator('.ww-pagehead .ww-sub')).toContainText('Acknowledged');
  const x1 = await exchange(page, exId);
  expect(`${x1.status}|${x1.signatures.map((s) => `${s.slotNo}:${s.signerName}`).sort().join()}`, 'acknowledged with both signatures (API)')
    .toBe(`acknowledged|1:${ADMIN.name},2:${samName}`);
  await net.check('/safety/lockout/exchange/:id (closed as acknowledged)');
  await adaS.ctx.close();
});

// ================================================================================================ 2. negative (excluded from the watch-run)

test('Run 12 R5 negative: New lockout record on an order with no pinned procedure and no reason is refused under its field and creates nothing @demo', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const site = await firstSite(page);
  const plain = await assetAtCwp(page, `Unflagged fan ${stamp}`, `NF-${STAMP}`, false);
  const title = `E2E R5 negative fan ${stamp}`;
  const wo = await orderOn(page, plain, title, []);
  const before = items<{ id: string }>((await apiJson(page, 'GET', `/api/v1/lockout-records/open?siteId=${site.id}`)).body).length;
  net.allow('POST', /\/api\/v1\/lockout-records$/, [422]);
  await page.goto(`/safety/lockout?workOrderId=${wo.id}`);
  const nf = form(page, 'lockout-new');
  await expect(nf.getByLabel(/^Work order/)).toHaveValue(`${wo.number} ${title}`);
  await nf.getByRole('button', { name: 'Open the record', exact: true }).click();
  const err = nf.locator('#ln-np-e');
  await expect(err).toBeVisible();
  await expect(nf.getByLabel(/^Why no procedure applies/)).toHaveAttribute('aria-invalid', 'true');
  console.log(`procedure_required: ${(await err.innerText()).trim()}`);
  await expect(page).toHaveURL(/\/safety\/lockout\?workOrderId=/);
  expect(items<{ id: string }>((await apiJson(page, 'GET', `/api/v1/lockout-records/open?siteId=${site.id}`)).body).length, 'nothing stored (API)').toBe(before);
  await net.check('/safety/lockout (negative: no procedure and no reason, one allow-listed 422)');
});

// ================================================================================================ 3. route sweep of the lockout routes

test('Run 12 R5 route sweep: the lockout routes open with no page error and no failed request @demo', async ({ page }) => {
  test.setTimeout(300_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const records = await recordsOf(page, 'lockout_record');
  const exchanges = await recordsOf(page, 'procedure_exchange');
  const closed = records.find((r) => r.status === 'closed');
  const lk = closed ? await lockout(page, closed.id) : null;
  const ex = exchanges[0];
  const routes = [
    '/safety/lockout', '/safety/lockout/skipped', '/safety/lockout/exchange', ...(closed ? [`/safety/lockout/${closed.id}`] : []),
    ...(ex ? [`/safety/lockout/exchange/${ex.id}`, `/records/pack/procedure_exchange/${ex.id}`] : []), '/records/pack/lockout_record',
    ...(lk?.workOrderId ? [`/work-orders/${lk.workOrderId}`, `/work/${lk.workOrderId}`] : []), '/reviews',
  ];
  const errors: string[] = [];
  page.on('pageerror', (e) => errors.push(`${page.url()}: ${e.message}`));
  const net = watch(page);
  net.allow('GET', ELIGIBLE, [404]);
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
  expect(`${!!closed}|${!!ex}|${!!lk?.workOrderId}`, afterChain('the chain data exists')).toBe('true|true|true');
  expect(failures, 'routes with failed requests').toEqual([]);
  expect(errors, 'page errors').toEqual([]);
});

// ================================================================================================ 4. @phone

// Run 17 R1 (FX17-4, F1914): this phone-width check reads the data this file's chain test makes, so it runs right after the chain in the
// demo project (serial file) with the Pixel 7 device; the file is self-contained and passes alone and in any order.
test.describe('phone width after the chain', () => {
test.use(PHONE);
test('@demo phone: Run 12 R5: the closed lockout record, the skipped steps and the procedure exchange fit the width (Pixel 7, then 320 px)', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const closed = (await recordsOf(page, 'lockout_record')).find((r) => r.status === 'closed');
  const ex = (await recordsOf(page, 'procedure_exchange'))[0];
  expect(`${!!closed}|${!!ex}`, afterChain('a closed lockout record and an exchange')).toBe('true|true');
  for (const width of [page.viewportSize()!.width, 320]) {
    await page.setViewportSize({ width, height: 800 });
    await page.goto(`/safety/lockout/${closed!.id}`);
    await expect(page.getByRole('heading', { level: 1, name: /^Lockout record / })).toBeVisible();
    await expect(main(page).getByTestId('lk-devices').locator('tbody tr').first()).toBeVisible();
    await fitsMain(page, `closed lockout record at ${width} px`);
    await page.goto('/safety/lockout/skipped');
    await expect(page.getByRole('heading', { name: 'Skipped and out-of-order steps', level: 1 })).toBeVisible();
    await fitsMain(page, `skipped steps at ${width} px`);
    await page.goto(`/safety/lockout/exchange/${ex!.id}`);
    await expect(page.getByRole('heading', { level: 1, name: /^Procedure exchange / })).toBeVisible();
    await fitsMain(page, `procedure exchange at ${width} px`);
  }
  await net.check('@phone lockout record, skipped steps, exchange');
});
});
