import { Browser, BrowserContext, Locator, Page, expect, test } from '@playwright/test';
import { PHONE } from './support-run12';
import { devPassword, signIn } from './support';
import { apiJson } from './support-r2a';
import { firstSite, fitsWidth, selectByText } from './support-r2b';
import { ADMIN, TECH, apiWrite, invitedPerson, main, opId, watch } from './support-run5a';

// Run 12 R1 E2E and runtime validation (QA). Pack foundation, procedure library, signed approval, pin at acknowledgment, point-of-work print,
// authorized-employee warnings, retraining, the no-procedure list and role templates (SAF-12 to SAF-24, SAF-34, SAF-35). Live stack
// (scripts/dev/stack.ps1, production build on the static server, /api proxied), seeded organization acme, shipped Safety pack
// safety_energy_control loaded with Wrenchwell.Tools load-packs. People: Avery Admin (Administrator, author), a second Administrator invited
// for this run (approver; a person other than the author), Toni Tech (Technician, not authorized on the procedure).
// Set-up through the product API with a signed-in session, never SQL: two assets at the seeded place of CWP-01, the lockout-required flag
// on both (protected pack flag), the order's approval. Everything the journey is about is driven through the UI.
//   1. chained happy path (the RV watch-run):
//      pack switch: North Plant site override on through /admin/packs, the applicability notice dialog read and confirmed (on a database
//      where the override is already on from an earlier run, the step is recorded as already done and the confirmed notice is asserted);
//      procedure created THROUGH THE FORM (identifier, title, site, structured); header sections and approver saved; an isolation point and an
//      energy source added; linked to asset A with link type and location;
//      BLOCKED PATH: the approver approves before the sections are written -> 422 required_fields_missing shown in the dialog, the revision stays
//      a draft with no approver (API) - nothing persisted;
//      the author's own approval refused visibly (409 document_approver_must_differ); the second administrator approves with the signing
//      ceremony (password) -> revision 1 approved (API: approvedBy = approver, effective date = site-local date);
//      a work order created through the Add work order form on asset A (loto item from the link); assignment of Toni shows the qualification
//      warning and proceeds with a reason ("Assign anyway");
//      Toni acknowledges the safety panel -> "Procedure revision 1, effective D" (API: item pinned to revision 1); the print page from the panel
//      shows revision 1, the effective date and the isolation point; the scan answer for asset A lists the procedure (API) and the scan
//      screen opens the asset by its typed tag;
//      a manual retraining task (Other) for Toni completed (training on revision 1); revision 2 started (New revision) and approved by the
//      second administrator -> a "Revision approved" retraining task for Toni appears and is completed (API: done);
//      the no-procedure list shows asset B (flagged, no procedure) and not asset A; the Authorized Employee role template instantiated for the
//      second administrator at North Plant (the instance row shows the reason).
//   2. negative: the New procedure form without an identifier names the field and creates nothing (API list).
//   3. route sweep of the Run 12 routes (the R6 route sweep reads app.routes and eight feature route files, not the lazy safety children).
//   4. @phone (Pixel 7): the scan screen opens asset A by its tag and the print page of the approved procedure fits the width.
// Failed requests (status >= 400 or request failed) are counted per page; deliberate refusals are allow-listed by method, path and status.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const STAMP = stamp.toUpperCase();
const PACK = 'safety_energy_control';
const LOCATION = 'North Plant / Building A / Floor 1 / Pump room';
const IDENT = `E2E-LOTO-${STAMP}`;
const TITLE = `Press lockout ${stamp}`;
const items = <T>(b: unknown): T[] => (Array.isArray(b) ? (b as T[]) : ((b as { items?: T[] })?.items ?? []));
const form = (page: Page, key: string) => page.locator(`form[data-ww-form="${key}"]`);

/** Site-local date (America/Chicago, the seeded site zone) of the server clock now: the effective date of an approval (F603). */
function siteToday(): string {
  return new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Chicago', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());
}

type Revision = { id: string; revisionNo: number; state: string; effectiveDate: string | null; approvedBy: string | null; approvedByName: string | null; headerRecordId: string | null };
type Procedure = { id: string; identifier: string; status: string; currentRevisionNo: number | null; revisions: Revision[]; links: { targetId: string; linkType: string | null; locationText: string | null; endedAt: string | null }[];
  entries: { entryKind: string; fields: Record<string, string | null>; status: string }[]; header: Record<string, string | null> };
type Task = { id: string; userId: string; userName: string | null; documentId: string; revisionNo: number; state: string; triggerKind: string };
type Asset = { id: string; tag: string; name: string; classId: string; locationId: string };

const procedures = async (page: Page) => items<{ id: string; identifier: string; status: string; currentRevisionNo: number | null }>((await apiJson(page, 'GET', '/api/v1/procedures')).body);
const procedure = async (page: Page, id: string) => (await apiJson<Procedure>(page, 'GET', `/api/v1/procedures/${id}`)).body;
const revisionOf = async (page: Page, id: string, n: number) => (await procedure(page, id)).revisions.find((r) => r.revisionNo === n);
const tasks = async (page: Page, documentId: string) => items<Task>((await apiJson(page, 'GET', `/api/v1/retraining-tasks?documentId=${documentId}`)).body);

async function userIdOf(page: Page, fullName: string): Promise<string> {
  const u = items<{ id: string; fullName: string }>((await apiJson(page, 'GET', '/api/v1/users?pageSize=200')).body).find((x) => x.fullName === fullName);
  expect(u, fullName).toBeTruthy();
  return u!.id;
}

/** An asset at the seeded place of CWP-01 (API set-up), flagged lockout required (protected pack flag, set by a person). */
async function flaggedAsset(page: Page, name: string, tag: string): Promise<Asset> {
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
  const flag = await apiWrite<unknown>(page, 'POST', `/api/v1/assets/${made.body.id}/flags`, { code: 'safety.lockout_required', note: `E2E Run 12 R1 ${stamp}` }, opId());
  expect(flag.status, JSON.stringify(flag.body)).toBeLessThan(300);
  return (await apiJson<Asset>(page, 'GET', `/api/v1/assets/${made.body.id}`)).body;
}

async function signedIn(browser: Browser, who: { email: string; name: string; password?: string }): Promise<{ ctx: BrowserContext; page: Page }> {
  const ctx = await browser.newContext({ baseURL: test.info().project.use.baseURL });
  const page = await ctx.newPage();
  await signIn(page, 'acme', who.email, who.name, who.password);
  return { ctx, page };
}

/** The approve dialog of revision n on the procedure page: fills the password and submits. */
async function approveIn(page: Page, n: number, password: string): Promise<Locator> {
  await main(page).getByRole('button', { name: `Approve revision ${n}` }).click();
  const f = form(page, 'procedure-approve');
  await expect(f).toBeVisible();
  await f.getByLabel(/^Your password/).fill(password);
  await f.getByRole('button', { name: 'Approve and sign' }).click();
  return f;
}

/** The safety pack's section on /admin/packs and the North Plant row of its sites table. */
const packCard = (page: Page) => main(page).locator(`section[data-pack="${PACK}"]`);

// ================================================================================================ 1. chained happy path

test('Run 12 R1 chain: notice confirmed at switch-on -> procedure through the form -> blocked approval -> signed approval by a second person -> warned assignment -> pin at acknowledgment -> print -> retraining -> no-procedure list -> role template @demo', async ({ page, browser }) => {
  test.setTimeout(900_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const site = await firstSite(page);
  const approver = await invitedPerson(page, browser, 'Administrator', stamp, 'Ada Approver');
  const approverId = await userIdOf(page, approver.name);
  const toniId = await userIdOf(page, TECH.name);

  // ---- 1. pack switch: North Plant override on, applicability notice read and confirmed ----
  await page.goto('/admin/packs');
  await expect(page.getByRole('heading', { name: 'Pack switches', level: 1 })).toBeVisible();
  const card = packCard(page);
  await expect(card.getByRole('heading', { name: 'Energy control (lockout and tagout)' })).toBeVisible();
  const npRow = card.locator('tbody tr').filter({ hasText: site.name });
  const setOn = npRow.getByRole('button', { name: 'Set site override on' });
  let switchedNow = false;
  if (await setOn.count()) {
    net.allow('POST', /\/api\/v1\/packs\/[^/]+\/switch$/, [422]); // notice_confirmation_required: the dialog is shown, then resent
    await setOn.click();
    const reasonDlg = page.getByRole('dialog');
    await reasonDlg.getByLabel(/^Reason for change/).fill(`E2E Run 12 R1 energy control at ${site.name} ${stamp}`);
    await reasonDlg.getByRole('button', { name: 'Set site override on' }).click();
    const noticeDlg = page.getByRole('dialog').filter({ hasText: 'Confirm the applicability notice of Energy control (lockout and tagout)' });
    await expect(noticeDlg).toBeVisible();
    await expect(noticeDlg).toContainText('Notice version 1, effective 2026-11-16'); // r17-date-ok: the effective date of the seeded Safety notice version 1 (pack data), not today
    await expect(noticeDlg).toContainText('Wrenchwell records information and does not certify compliance or decide applicability (Counsel to confirm)');
    await noticeDlg.getByRole('button', { name: 'I have read the notice' }).click();
    await expect(npRow).toContainText('Active');
    switchedNow = true;
  } else {
    console.log('pack switch: the North Plant override was already on (earlier run on this database); the switch step is recorded as already done');
  }
  const switches = items<{ code: string; sites: { siteId: string; override: string | null; effective: boolean }[] }>((await apiJson(page, 'GET', '/api/v1/packs/switches')).body);
  expect(switches.find((p) => p.code === PACK)?.sites.find((s) => s.siteId === site.id)?.effective, 'pack effective at North Plant (API)').toBe(true);
  const notices = items<{ code: string; version: number; confirmed: boolean }>((await apiJson(page, 'GET', `/api/v1/packs/notices?siteId=${site.id}`)).body);
  expect(notices.find((n) => n.code === 'energy_control_applicability')?.confirmed, 'notice version 1 confirmed for the site (API)').toBe(true);
  await net.check(`/admin/packs (switch ${switchedNow ? 'turned on now' : 'already on'})`);

  // ---- set-up (API): asset A (gets the procedure) and asset B (flagged, no procedure), both lockout required ----
  const assetA = await flaggedAsset(page, `LOTO press ${stamp}`, `LP-${STAMP}`);
  const assetB = await flaggedAsset(page, `Unlinked saw ${stamp}`, `US-${STAMP}`);

  // ---- 2. procedure created through the New procedure form ----
  await page.goto('/safety/procedures');
  await expect(page.getByRole('heading', { name: 'Procedures', level: 1 })).toBeVisible();
  await expect(main(page).getByTestId('pack-notice').or(main(page).getByText('Choose one site in the site switcher'))).toBeVisible();
  await main(page).getByRole('button', { name: 'New procedure' }).click();
  const nf = form(page, 'procedure-new');
  await nf.getByLabel(/^Identifier/).fill(IDENT);
  await nf.getByLabel(/^Title/).fill(TITLE);
  await nf.getByLabel(/^Site/).selectOption({ label: site.name });
  await nf.getByRole('radio', { name: /^Structured/ }).check();
  await nf.getByLabel(/^Intended use/).fill(`Guarding removal on ${assetA.tag}`);
  await nf.getByRole('button', { name: 'Create draft' }).click();
  await expect(page).toHaveURL(/\/safety\/procedures\/[0-9a-f-]{36}$/);
  const docId = page.url().split('/').pop()!;
  await expect(page.getByRole('heading', { level: 1, name: `${IDENT}: ${TITLE}` })).toBeVisible();
  expect((await procedures(page)).some((p) => p.id === docId), 'procedure listed (API)').toBe(true);
  expect((await procedure(page, docId)).revisions.map((r) => `${r.revisionNo}:${r.state}`).join(), 'revision 1 stored as a draft (API)').toBe('1:draft');
  await expect(main(page).getByTestId('pack-notice')).toContainText('Notice version 1 effective 2026-11-16 confirmed for this site.'); // r17-date-ok: the effective date of the seeded Safety notice version 1 (pack data), not today
  await net.check('/safety/procedures (create form)');

  // header: approver chosen and saved (the sections are left empty for the blocked approval)
  const hf = form(page, 'procedure-header');
  await expect(main(page).getByRole('heading', { name: 'Header and sections (revision 1)' })).toBeVisible();
  await hf.getByLabel(/^Approver/).selectOption({ label: approver.name });
  await hf.getByLabel(/^Equipment covered/).fill(`${assetA.tag} ${assetA.name}`);
  await hf.getByRole('button', { name: 'Save header' }).click();
  await expect(main(page).getByText('Header saved.').first()).toBeVisible();

  // entries: one isolation point, one energy source
  await main(page).getByRole('button', { name: 'Add isolation point' }).click();
  const ef = form(page, 'pack-entry');
  await ef.getByLabel(/^Point code/).fill(`E-${STAMP}`);
  await ef.getByLabel(/^Energy type/).selectOption('electrical');
  await ef.getByLabel(/^Location/).fill('Disconnect DS-4, east wall');
  await ef.getByLabel(/^Isolating device/).fill('Fused disconnect');
  await ef.getByRole('button', { name: 'Add', exact: true }).click();
  const ipCard = main(page).locator('section[data-entry-kind="isolation_point"]');
  await expect(ipCard.locator('tbody tr').filter({ hasText: `E-${STAMP}` })).toContainText('Disconnect DS-4, east wall');
  await main(page).getByRole('button', { name: 'Add energy source' }).click();
  await ef.getByLabel(/^Energy type/).selectOption('pneumatic');
  await ef.getByLabel(/^Magnitude/).fill('6 bar');
  await ef.getByRole('button', { name: 'Add', exact: true }).click();
  await expect(main(page).locator('section[data-entry-kind="energy_source"] tbody tr').filter({ hasText: '6 bar' })).toContainText('pneumatic');
  await expect.poll(async () => (await procedure(page, docId)).entries.map((e) => `${e.entryKind}:${e.status}`).sort().join(','), { message: 'entries stored (API)' })
    .toBe('energy_source:active,isolation_point:active');

  // link to asset A with link type and location
  await main(page).getByRole('button', { name: 'Link an asset' }).click();
  const lf = form(page, 'procedure-link');
  await lf.getByRole('searchbox', { name: /^Asset/ }).fill(assetA.tag);
  await lf.getByRole('searchbox', { name: /^Asset/ }).press('Enter');
  await expect(lf.locator('#sl-asset option').filter({ hasText: assetA.tag })).toHaveCount(1);
  await selectByText(lf.locator('#sl-asset'), new RegExp(assetA.tag));
  await lf.getByLabel(/^Link type/).selectOption('specific');
  await lf.getByLabel(/^Location/).fill('Press bay 2');
  await lf.getByRole('button', { name: 'Link an asset' }).click();
  const linkRow = main(page).locator('section').filter({ has: page.getByRole('heading', { name: 'Covered assets', level: 2 }) }).locator('tbody tr').first();
  await expect(linkRow).toContainText('Specific (this asset)');
  await expect(linkRow).toContainText('Press bay 2');
  await expect.poll(async () => (await procedure(page, docId)).links.filter((l) => l.targetId === assetA.id && !l.endedAt).map((l) => `${l.linkType}|${l.locationText}`).join(),
    { message: 'link stored (API)' }).toBe('specific|Press bay 2');
  await net.check('/safety/procedures/:id (header, entries, link)');

  // ---- 3. BLOCKED PATH: the approver approves before the sections are written ----
  const ada = await signedIn(browser, approver);
  const adaNet = watch(ada.page);
  adaNet.allow('POST', /\/api\/v1\/documents\/[^/]+\/revisions\/1\/approve$/, [422]);
  await ada.page.goto(`/safety/procedures/${docId}`);
  await expect(ada.page.getByRole('heading', { level: 1, name: `${IDENT}: ${TITLE}` })).toBeVisible();
  const blocked = await approveIn(ada.page, 1, approver.password);
  await expect(blocked.getByRole('alert')).toContainText('The revision was not approved');
  await expect(blocked.getByRole('alert')).toContainText(/Shutdown|shutdown_steps|required/i);
  await blocked.getByRole('button', { name: 'Cancel' }).click();
  await expect(form(ada.page, 'procedure-header').getByText('Needed before approval.').first()).toBeVisible();
  const still = await revisionOf(page, docId, 1);
  expect(`${still?.state}|${still?.approvedBy}|${still?.effectiveDate}`, 'nothing persisted: revision 1 is still a draft, no approver, no effective date (API)').toBe('draft|null|null');
  await adaNet.check('/safety/procedures/:id as approver (blocked approval, one allow-listed 422)');

  // the author writes the six sections
  await page.reload();
  const sections: [RegExp, string][] = [
    [/^Shutdown/, 'Stop the press at the operator station.'], [/^Isolation \(/, 'Open disconnect DS-4 and close air valve AV-2.'],
    [/^Lockout or tagout devices/, 'Personal lock and tag on DS-4 and AV-2.'], [/^Stored energy/, 'Bleed the air receiver to zero.'],
    [/^Verification/, 'Try the start button; gauge reads zero.'], [/^Release from lockout/, 'Clear tools, warn people, remove locks.'],
  ];
  for (const [label, text] of sections) await hf.getByLabel(label).fill(`${text} ${stamp}`);
  await hf.getByRole('button', { name: 'Save header' }).click();
  await expect(main(page).getByText('Header saved.').first()).toBeVisible();

  // the author's own approval is refused by name
  net.allow('POST', /\/api\/v1\/documents\/[^/]+\/revisions\/1\/approve$/, [409]);
  const own = await approveIn(page, 1, readPassword());
  await expect(own.getByRole('alert')).toContainText('The revision was not approved');
  await expect(own.getByRole('alert')).toContainText(/differ|another person|uploader|own/i);
  await own.getByRole('button', { name: 'Cancel' }).click();
  expect((await revisionOf(page, docId, 1))?.state, 'author approval refused: still a draft (API)').toBe('draft');
  await net.check('/safety/procedures/:id (sections, author approval refused)');

  // the second administrator approves with the signing ceremony
  await ada.page.reload();
  await approveIn(ada.page, 1, approver.password);
  await expect(main(ada.page).getByText('Revision 1 approved and signed.')).toBeVisible();
  const today = siteToday();
  const r1 = await revisionOf(page, docId, 1);
  expect(`${r1?.state}|${r1?.approvedBy}|${r1?.effectiveDate}`, 'revision 1 approved by the approver, effective the site-local date (API)').toBe(`approved|${approverId}|${today}`);
  const revRow = main(ada.page).locator('section').filter({ has: ada.page.getByRole('heading', { name: 'Revisions', level: 2 }) }).locator('tbody tr').first();
  await expect(revRow).toContainText('Approved');
  await expect(revRow).toContainText(today);
  await expect(revRow).toContainText(approver.name);
  await expect(main(ada.page).getByText('This revision is approved and locked. Start a new revision to change it.')).toBeVisible();
  await adaNet.check('/safety/procedures/:id as approver (approved)');

  // ---- 4. a work order through the Add work order form on asset A; assignment of Toni warned and done with a reason ----
  const woTitle = `E2E R12 guard change ${stamp}`;
  await page.goto('/work-orders/new');
  await expect(page.getByRole('heading', { name: 'Add work order', level: 1 })).toBeVisible();
  const wf = form(page, 'wom-add');
  await wf.getByLabel(/^Title/).fill(woTitle);
  await selectByText(wf.getByLabel(/^Type/), /Corrective|Routine/);
  await selectByText(wf.getByLabel(/^Priority/), /Routine|Normal/);
  await selectByText(wf.getByLabel(/^Location/), new RegExp(LOCATION.replace(/[/]/g, '\\/')));
  await wf.getByRole('radio', { name: 'Unplanned work' }).check();
  await wf.getByRole('searchbox', { name: /^Add an asset/ }).fill(assetA.tag);
  await wf.getByRole('searchbox', { name: /^Add an asset/ }).press('Enter');
  // the picker labels an asset by its code and name (for example "AST-000019 LOTO press ..."), not by the tag typed into the search
  await expect(wf.locator('#wa-sel option').filter({ hasText: assetA.name })).toHaveCount(1);
  await selectByText(wf.locator('#wa-sel'), new RegExp(assetA.name));
  await expect(wf.getByRole('button', { name: new RegExp(`^Remove .*${assetA.name}`) })).toBeVisible();
  await wf.getByRole('button', { name: 'Save as Draft' }).click();
  const woHead = page.getByRole('heading', { level: 1, name: new RegExp(`^WO-\\d{6} ${woTitle}$`) });
  await expect(woHead).toBeVisible();
  const woId = new URL(page.url()).pathname.split('/').pop()!;
  const wo0 = (await apiJson<{ rowVersion: number; safety?: { items?: { kind: string; documentId?: string | null; revisionNo?: number | null }[] } }>(page, 'GET', `/api/v1/work-orders/${woId}`)).body;
  expect(wo0.safety?.items?.filter((i) => i.kind === 'loto' && i.documentId === docId).length, 'one unpinned loto item from the link (API)').toBe(1);
  const approved = await apiJson(page, 'POST', `/api/v1/work-orders/${woId}/transitions`, { transition: 'approve', rowVersion: wo0.rowVersion });
  expect(approved.status, JSON.stringify(approved.body)).toBe(200);
  await net.check('/work-orders/new');

  await page.goto(`/work-orders/${woId}/assign`);
  const af = form(page, 'wom-assign');
  // Run 12 R1h (F657, spec race fixed): ticking Toni sends GET /work-orders/{id}/assignment-check?userId=; the spec waits for that preview
  // answer (registered before the tick) and then for the warning banner, instead of an instant isVisible probe that raced the preview.
  // Since the R1g D1 fix the preview answers the not_authorized warning, so the warning IS shown from the preview, before any assign POST.
  const preview = page.waitForResponse((r) => r.request().method() === 'GET' && /\/api\/v1\/work-orders\/[^/]+\/assignment-check\?/.test(r.url()) && r.url().includes(toniId));
  await af.getByRole('checkbox', { name: new RegExp(`^${TECH.name}`) }).check();
  const previewed = await preview;
  expect(previewed.status(), 'the assignment-check preview answers 200').toBe(200);
  expect(JSON.stringify(await previewed.json()), 'the preview answers the not_authorized warning (API)').toContain('not_authorized');
  const warn = main(page).locator('.ww-as-warn');
  await expect(warn).toBeVisible();
  await expect(main(page).getByText('Checking qualifications...')).toHaveCount(0);
  await expect(warn).toContainText('Qualification warnings');
  await expect(warn).toContainText(TECH.name);
  await af.getByRole('checkbox', { name: /I understand and want to assign anyway/ }).check();
  await af.getByLabel(/^Reason to assign anyway/).fill(`Supervisor present; authorization training booked ${stamp}`);
  await af.getByRole('button', { name: /^Assign anyway$/ }).click();
  await expect(page).toHaveURL(new RegExp(`/work-orders/${woId}$`));
  const assignedTo = (await apiJson<{ assignees?: { userId: string }[] }>(page, 'GET', `/api/v1/work-orders/${woId}`)).body.assignees?.map((a) => a.userId) ?? [];
  expect(assignedTo, 'Toni assigned (API)').toContain(toniId);
  await net.check('/work-orders/:id/assign (warned, assigned anyway)');

  // ---- 5. Toni acknowledges the safety panel: the procedure is pinned to revision 1; print page from the panel ----
  const toni = await signedIn(browser, TECH);
  const toniNet = watch(toni.page);
  await toni.page.goto(`/work/${woId}`);
  const panel = main(toni.page).locator('section').filter({ has: toni.page.getByRole('heading', { name: 'Safety panel' }) }).first();
  // before the acknowledgment the item is not pinned (API); the panel names the revision in force (procedureLine: "pinned or in force")
  const unpinned = (await apiJson<{ safety?: { acknowledged?: boolean; items?: { kind: string; documentId?: string | null; documentRevisionId?: string | null }[] } }>(page, 'GET', `/api/v1/work-orders/${woId}`)).body;
  expect(`${unpinned.safety?.acknowledged}|${unpinned.safety?.items?.find((i) => i.kind === 'loto' && i.documentId === docId)?.documentRevisionId ?? null}`, 'not acknowledged, not pinned (API)').toBe('false|null');
  await expect(panel.getByTestId('loto-revision')).toContainText(`Procedure revision 1, effective ${today}`);
  await panel.getByRole('button', { name: 'I have read this' }).click();
  await expect(panel.getByText(new RegExp(`^Read by ${TECH.name} at `))).toBeVisible();
  await expect(panel.getByTestId('loto-revision')).toContainText(`Procedure revision 1, effective ${today}`);
  const pinned = (await apiJson<{ safety?: { acknowledged?: boolean; items?: { kind: string; documentId?: string | null; revisionNo?: number | null; documentRevisionId?: string | null }[] } }>(
    page, 'GET', `/api/v1/work-orders/${woId}`)).body;
  const loto = pinned.safety?.items?.find((i) => i.kind === 'loto' && i.documentId === docId);
  expect(`${pinned.safety?.acknowledged}|${loto?.revisionNo}|${loto?.documentRevisionId}`, 'acknowledged; pinned to revision 1 (API)').toBe(`true|1|${r1?.id}`);
  await toniNet.check('/work/:id as Toni (acknowledged)');
  await panel.getByRole('link', { name: 'Print page' }).click();
  await expect(toni.page).toHaveURL(new RegExp(`/safety/procedures/${docId}/print\\?rev=1&workOrderId=${woId}`));
  await expect(toni.page.getByRole('heading', { level: 1, name: `${IDENT}: ${TITLE}` })).toBeVisible();
  await expect(toni.page.getByTestId('print-revision')).toHaveText(`Revision 1 - Effective ${today}`);
  await expect(main(toni.page).locator('section').filter({ has: toni.page.getByRole('heading', { name: 'Isolation points', level: 2 }) })).toContainText(`E-${STAMP}`);
  await expect(main(toni.page).locator('section').filter({ has: toni.page.getByRole('heading', { name: 'Sections', level: 2 }) })).toContainText(`Bleed the air receiver to zero. ${stamp}`);
  await toniNet.check('/safety/procedures/:id/print as Toni');
  await toni.ctx.close();

  // scan: the scan answer for asset A lists the procedure; the scan screen opens the asset by its typed tag
  const scan = await apiJson<{ procedures?: { documentId: string; identifier: string; revisionNo: number | null; effectiveDate: string | null }[] }>(
    page, 'GET', `/api/v1/scan/resolve?code=${encodeURIComponent(assetA.tag)}`);
  expect(scan.status, JSON.stringify(scan.body)).toBe(200);
  expect((scan.body.procedures ?? []).map((p) => `${p.identifier} r${p.revisionNo} ${p.effectiveDate}`), 'the scan answer lists the procedure (API)').toEqual([`${IDENT} r1 ${today}`]);
  await page.goto('/assets/scan');
  await expect(page.getByRole('heading', { name: 'Scan label', level: 1 })).toBeVisible();
  await page.getByLabel(/^Enter code by typing/).fill(assetA.tag);
  await page.getByRole('button', { name: 'Open asset' }).click();
  await expect(page.getByRole('heading', { level: 1 })).toContainText(assetA.tag);
  await net.check('/assets/scan and the asset opened');

  // ---- 6. retraining: a manual task (Other) completed -> Toni trained on revision 1 ----
  await page.goto('/safety/retraining');
  await expect(page.getByRole('heading', { name: 'Retraining', level: 1 })).toBeVisible();
  await main(page).getByRole('button', { name: 'New retraining task' }).click();
  const rn = form(page, 'retraining-new');
  await rn.getByRole('checkbox', { name: TECH.name, exact: true }).check();
  await rn.getByLabel(/^Procedure/).selectOption({ label: `${IDENT}: ${TITLE}` });
  await rn.getByLabel(/^Reason/).first().selectOption('other');
  await rn.getByRole('textbox', { name: /^Reason/ }).fill(`Initial training on ${IDENT} ${stamp}`);
  await rn.getByRole('button', { name: 'Create tasks' }).click();
  await expect(main(page).getByText('1 retraining tasks created.')).toBeVisible();
  await completeTask(page, docId, TECH.name, 'Other', today);
  await expect.poll(async () => (await tasks(page, docId)).filter((t) => t.userId === toniId && t.state === 'done' && t.triggerKind === 'other').length,
    { message: 'manual task done (API)' }).toBe(1);
  await net.check('/safety/retraining (manual task created and completed)');

  // ---- 7. revision 2 (New revision by the author) approved by the second administrator -> a retraining task for Toni ----
  await page.goto(`/safety/procedures/${docId}`);
  await main(page).getByRole('button', { name: 'New revision' }).click();
  const nr = form(page, 'procedure-revision');
  await nr.getByLabel(/^Reason for change/).fill(`Air valve AV-2 replaced ${stamp}`);
  await nr.getByRole('button', { name: 'Create draft revision' }).click();
  await expect(main(page).getByText('Revision 2 created as a draft.')).toBeVisible();
  expect((await revisionOf(page, docId, 2))?.state, 'revision 2 draft (API)').toBe('draft');
  await net.check('/safety/procedures/:id (new revision)');
  await ada.page.goto(`/safety/procedures/${docId}`);
  await approveIn(ada.page, 2, approver.password);
  await expect(main(ada.page).getByText('Revision 2 approved and signed.')).toBeVisible();
  expect((await revisionOf(page, docId, 2))?.state, 'revision 2 approved (API)').toBe('approved');
  expect((await revisionOf(page, docId, 1))?.state, 'revision 1 superseded (API)').toBe('superseded');
  await adaNet.check('/safety/procedures/:id as approver (revision 2 approved)');
  await ada.ctx.close();
  await expect.poll(async () => (await tasks(page, docId)).filter((t) => t.userId === toniId && t.triggerKind === 'revision_approved' && t.revisionNo === 2 && t.state === 'open').length,
    { message: 'a retraining task for Toni on revision 2 (API)' }).toBe(1);
  await page.goto('/safety/retraining');
  await completeTask(page, docId, TECH.name, 'Revision approved', today);
  await expect.poll(async () => (await tasks(page, docId)).find((t) => t.userId === toniId && t.triggerKind === 'revision_approved' && t.revisionNo === 2)?.state,
    { message: 'revision 2 retraining done (API)' }).toBe('done');
  await net.check('/safety/retraining (revision-approved task completed)');

  // the order stays pinned to revision 1; its panel names the newer approved revision
  const after = (await apiJson<{ safety?: { items?: { kind: string; documentId?: string | null; revisionNo?: number | null; banner?: string | null }[] } }>(page, 'GET', `/api/v1/work-orders/${woId}`)).body;
  const lotoAfter = after.safety?.items?.find((i) => i.kind === 'loto' && i.documentId === docId);
  expect(lotoAfter?.revisionNo, 'the pin is unchanged (API)').toBe(1);
  expect(lotoAfter?.banner ?? '', 'newer revision banner (API)').toMatch(/2/);

  // ---- 8. the no-procedure list: asset B listed, asset A (linked) not ----
  // Run 12 R1g (D2 fixed): the page opens on the shell's site (or the person's first) and never asks without siteId; the 422 allow-list entry is removed
  await page.goto('/safety/no-procedure');
  await expect(page.getByRole('heading', { name: 'Assets without a procedure', level: 1 })).toBeVisible();
  await main(page).getByLabel(/^Site/).selectOption({ label: site.name });
  await expect(main(page).locator('tbody tr').filter({ hasText: assetB.tag })).toContainText(assetB.name);
  await expect(main(page).locator('tbody tr').filter({ hasText: assetA.tag })).toHaveCount(0);
  await net.check('/safety/no-procedure');

  // ---- 9. role template: Authorized Employee instantiated for the second administrator at North Plant ----
  await page.goto('/admin/access/role-templates');
  await expect(page.getByRole('heading', { name: 'Role templates', level: 1 })).toBeVisible();
  const tpl = main(page).locator('section[data-template="authorized_employee"]');
  await tpl.getByRole('button', { name: 'Instantiate Authorized Employee' }).click();
  const ri = form(page, 'role-template-instance');
  await ri.getByLabel(/^Person/).selectOption({ label: approver.name });
  await ri.getByLabel(/^Site/).selectOption({ label: site.name });
  await ri.getByLabel(/^Reason/).fill(`Authorized employee at ${site.name} ${stamp}`);
  await ri.getByRole('button', { name: 'Instantiate' }).click();
  await expect(main(page).getByText(`Authorized Employee given to ${approver.name}.`)).toBeVisible();
  await expect(tpl.locator('tbody tr').filter({ hasText: approver.name })).toContainText(`Authorized employee at ${site.name} ${stamp}`);
  const instances = items<{ code: string; instances: { userId: string; siteId: string }[] }>((await apiJson(page, 'GET', '/api/v1/role-templates')).body);
  expect(instances.find((t) => t.code === 'authorized_employee')?.instances.some((i) => i.userId === approverId && i.siteId === site.id), 'instance stored (API)').toBe(true);
  await net.check('/admin/access/role-templates');

  // the authorization warning report lists the assignment warning shown for Toni
  // Run 12 R1g (D2 fixed): opened on one site, never without siteId; the 422 allow-list entry is removed; the site is still chosen
  await page.goto('/safety/authorization-warnings');
  await expect(page.getByRole('heading', { name: 'Authorization warnings', level: 1 })).toBeVisible();
  await main(page).getByLabel(/^Site/).selectOption({ label: site.name });
  await main(page).getByRole('button', { name: 'Show warnings' }).click();
  await expect(main(page).locator('tbody tr').filter({ hasText: TECH.name }).first()).toBeVisible();
  await net.check('/safety/authorization-warnings');
});

/** The dev users' password (seed-dev), the same file signIn reads. */
const readPassword = (): string => devPassword();

/** Completes the open retraining task of a person on the procedure through the Complete dialog (trainer: the signed-in administrator). */
async function completeTask(page: Page, docId: string, person: string, trigger: string, on: string): Promise<void> {
  const row = main(page).locator('tbody tr').filter({ hasText: person }).filter({ hasText: trigger }).filter({ hasText: 'Open' }).first();
  await expect(row).toBeVisible();
  await row.getByRole('button', { name: `Complete retraining of ${person}` }).click();
  const cf = form(page, 'retraining-complete');
  await cf.getByLabel(/^Trainer \(a person here\)/).selectOption({ label: ADMIN.name });
  await cf.getByLabel(/^Trained on/).fill(on);
  await cf.getByRole('button', { name: 'Complete' }).click();
  await expect(main(page).getByText(`Retraining recorded for ${person}.`)).toBeVisible();
  void docId;
}

// ================================================================================================ 2. negative (excluded from the watch-run)

test('Run 12 R1 negative: the New procedure form without an identifier names the field and creates nothing', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const site = await firstSite(page);
  const before = (await procedures(page)).length;
  const title = `No identifier ${stamp}`;
  await page.goto('/safety/procedures');
  await main(page).getByRole('button', { name: 'New procedure' }).click();
  const nf = form(page, 'procedure-new');
  await nf.getByLabel(/^Title/).fill(title);
  await nf.getByLabel(/^Site/).selectOption({ label: site.name });
  await nf.getByRole('button', { name: 'Create draft' }).click();
  await expect(nf.getByText('Give the identifier.')).toBeVisible();
  await expect(nf.getByLabel(/^Identifier/)).toHaveAttribute('aria-invalid', 'true');
  await expect(nf.getByLabel(/^Title/)).toHaveValue(title);
  expect((await procedures(page)).length, 'nothing created (API)').toBe(before);
  await net.check('/safety/procedures (negative create)');
});

// ================================================================================================ 3. route sweep of the Run 12 routes

test('Run 12 R1 route sweep: every Safety route and the two Safety admin routes open with no page error and no failed request', async ({ page }) => {
  test.setTimeout(240_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const list = await procedures(page);
  const proc = list.find((p) => p.identifier.startsWith('E2E-LOTO-') && p.currentRevisionNo) ?? list[0];
  // a training record: Toni's qualifications (the chained test records training on the procedure)
  const quals = items<{ id: string; scopeKind?: string | null }>((await apiJson(page, 'GET', `/api/v1/users/${await userIdOf(page, TECH.name)}/qualifications`)).body);
  const qual = quals.find((q) => q.scopeKind === 'document') ?? quals[0];
  const routes = ['/safety', '/safety/procedures', '/safety/lockout', '/safety/no-procedure', '/safety/retraining', '/safety/authorization-warnings', '/admin/access/role-templates',
    ...(proc ? [`/safety/procedures/${proc.id}`, `/safety/procedures/${proc.id}/print`] : []), ...(qual ? [`/admin/identity/qualifications/${qual.id}/print`] : [])];
  const errors: string[] = [];
  page.on('pageerror', (e) => errors.push(`${page.url()}: ${e.message}`));
  // Run 12 R1g (D2 fixed): the two 422 allow-list entries ("All my sites" default without siteId) are removed
  // Run 15 K FX15-20: one watcher PER ROUTE so an allowance is page-scoped. On /safety/lockout only, GET /api/v1/packs/notices answers 404 by
  // design when no notice is in force at the site (PackNotices.cs NoticesAsync: "a site with no notice in force answer[s] the unknown-site
  // 404"); that one method, path and status is allowed there, and a 500 on it, a 404 elsewhere, or the same 404 on another route still fails.
  const failures: string[] = [];
  for (const r of routes) {
    const net = watch(page);
    if (r === '/safety/lockout') net.allow('GET', /^\/api\/v1\/packs\/notices(\?.*)?$/, [404]);
    await page.goto(r);
    await expect(page.getByRole('heading', { level: 1 }).first()).toBeVisible();
    await page.waitForLoadState('networkidle');
    try {
      await net.check(`sweep ${r}`);
    } catch (e) {
      failures.push(`${r}: ${(e as Error).message.split('\n')[0]}`);
    }
  }
  if (!proc) console.log('route sweep: no procedure on this database; procedure detail and print not swept');
  if (!qual) console.log('route sweep: no qualification readable; training record print not swept');
  console.log(`route sweep: ${routes.length} routes swept`);
  expect(failures, 'routes with failed requests').toEqual([]);
  expect(errors, 'page errors').toEqual([]);
});

// ================================================================================================ 4. @phone

// Run 17 R1 (FX17-4, F1914): this phone-width check reads the data this file's chain test makes, so it runs right after the chain in the
// demo project (serial file) with the Pixel 7 device; the file is self-contained and passes alone and in any order.
test.describe('phone width after the chain', () => {
test.use(PHONE);
test('@demo phone: Run 12 R1: the scan screen opens a procedure-linked asset by its tag and the print page fits the phone width', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const proc = (await procedures(page)).filter((p) => p.identifier.startsWith('E2E-LOTO-') && p.currentRevisionNo).pop();
  expect(proc, 'an approved E2E procedure from the chained test (run the desktop project first)').toBeTruthy();
  const v = await procedure(page, proc!.id);
  const link = v.links.find((l) => !l.endedAt);
  expect(link, 'the procedure is linked to an asset').toBeTruthy();
  const asset = (await apiJson<Asset>(page, 'GET', `/api/v1/assets/${link!.targetId}`)).body;
  await page.goto('/assets/scan');
  await expect(page.getByRole('heading', { name: 'Scan label', level: 1 })).toBeVisible();
  await fitsWidth(page, 'scan screen', page.viewportSize()!.width);
  await page.getByLabel(/^Enter code by typing/).fill(asset.tag);
  await page.getByRole('button', { name: 'Open asset' }).click();
  await expect(page.getByRole('heading', { level: 1 })).toContainText(asset.tag);
  await net.check('@phone /assets/scan');
  await page.goto(`/safety/procedures/${proc!.id}/print`);
  await expect(page.getByRole('heading', { level: 1, name: new RegExp(`^${proc!.identifier}: `) })).toBeVisible();
  await expect(page.getByTestId('print-revision')).toContainText(`Revision ${proc!.currentRevisionNo}`);
  await expect(main(page).locator('section').filter({ has: page.getByRole('heading', { name: 'Isolation points', level: 2 }) }).locator('tbody tr').first()).toBeVisible();
  // the print page's own content fits the Pixel 7 width (wide tables scroll inside their wrapper). QA finding (pre-existing, not Run 12): at
  // 412 px the shell header's "Sign out" button ends at 438 px on every shell page (/, /assets, /work-orders, /safety/procedures), so the
  // document check is made at the product's phone floor of 320 px (the earlier @phone specs) and the main content is checked at 412 px.
  expect(await main(page).evaluate((m) => m.scrollWidth <= m.clientWidth), 'print page main content: no sideways scroll at 412 px').toBe(true);
  await page.setViewportSize({ width: 320, height: 640 });
  await page.reload();
  await expect(page.getByTestId('print-revision')).toContainText(`Revision ${proc!.currentRevisionNo}`);
  await fitsWidth(page, 'print page at 320 px', 320);
  await net.check('@phone /safety/procedures/:id/print');
});
});
