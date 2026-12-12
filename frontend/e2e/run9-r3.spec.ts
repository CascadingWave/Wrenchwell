import { Page, expect, test } from '@playwright/test';
import { devPassword, signIn } from './support';
import { apiJson } from './support-r2a';
import { firstSite } from './support-r2b';
import { ADMIN, apiWrite, main, rowWith, watch } from './support-run5a';
import { uuidV7 } from './support-run5b';
import { newAsset } from './support-run5d';
import { ensureOrgPackOn, requireRun9Fixtures } from './support-run9';

// Run 9 round R3 (QA, red first: the screens do not exist yet; type-checked only until the live stack has them). Signatures, identity and
// sign-off. Live stack, seeded organization acme, Avery Admin (Administrator; holds every pack_records, users and audit verb, K525, D38).
// Environment assumptions (stated for the Developer; same seam as the integration fixture R2PackSupport P1 extended in R3):
// - the run-scoped dev database registers the fixture pack test_pack with the R3 record types (D30, fixture only):
//   test_pack_slotted_action (slots 1 Author/authored, 2 Reviewer/reviewed, 3 Approver/approved, no exclusion sets; field root_cause; level simple),
//   test_pack_extension_request (slot 1 Requester, slot 2 Company official with sign_only_max_days 7), test_pack_safety_meeting (slot 1 group,
//   acknowledged), test_pack_vehicle_hold (statuses held, released, closed), certification type repair_certification "Repair certification";
//   the dev seed switches test_pack on for acme. The record type `certification` signs at the simple level in the dev seed (password only).
// - the step-up settings of test_pack_slotted_action start empty (strict); no relaxed setting is approved by this spec.
// Data set-up through the product API, never SQL; all data synthetic; titles, names and emails carry the run stamp (self-isolating).
//   1. chained happy path (the RV watch-run): create a slotted record; "Sign slot 2" first is refused with "Slot 1 (Author, authored) must be
//      signed first." and nothing stored; sign slot 1 then slot 2 (password); both signatures listed with "sha256-jcs"; open the verify screen of
//      the slot 2 signature (/audit/signatures/record/{id}), Verify shows "Verified" and the As signed tab shows the signed root cause; create a
//      sign-only account for slot 2 of the extension request type (expiry 5 days ahead) and see it listed Active; record a certification
//      (Repair unnecessary) on an asset and see it on the certification list.
//   2. negative: a sign-only expiry beyond the 7-day cap shows the refusal and no account is stored (API).
//   3. negative: the drafter of a relaxed step-up setting cannot approve it; the refusal shows and the setting stays a draft (API).
// Screen contract: the vitest specs signing-r9r3, sign-only-r9r3, certifications-r9r3 and pack-signing-r9r3 (forms pack-sign, sign-only,
// certification, step-up; slots card "Signature slots" with "Sign slot N" buttons; tables "Signatures").

test.describe.configure({ mode: 'serial' });

// Run 16 R3 (FX16-3): the dev-seed fixtures this file reads must exist (one precondition and message)
test.beforeAll(async ({ browser }) => { test.setTimeout(180_000); await requireRun9Fixtures(browser); });

const stamp = Date.now().toString(36);
const TYPE = 'test_pack_slotted_action';
const PR = '/api/v1/pack-records';

type Sig = { id: string; slotNo: number; signerName: string; hashAlg: string; recordVersion: number };
type Account = { id: string; email: string; status: string };
type Setting = { id: string; recordTypeCode: string; status: string; reason: string };
type Cert = { id: string; subjectId: string; outcome: string; reason: string };

const items = <T>(b: unknown): T[] => (Array.isArray(b) ? (b as T[]) : ((b as { items?: T[] })?.items ?? []));
const form = (page: Page, key: string) => page.locator(`form[data-ww-form="${key}"]`);

async function signatures(page: Page, id: string): Promise<Sig[]> {
  const r = await apiJson(page, 'GET', `${PR}/${id}/signatures`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return items<Sig>(r.body);
}

async function accountsByEmail(page: Page, email: string): Promise<Account[]> {
  return items<Account>((await apiJson(page, 'GET', '/api/v1/sign-only-accounts')).body).filter((a) => a.email === email);
}

/** A site-local datetime-local value `days` from now at 17:00 (the expiry field of the sign-only form). */
function localDay(days: number): string {
  const d = new Date(Date.now() + days * 86_400_000);
  const ymd = new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Chicago', year: 'numeric', month: '2-digit', day: '2-digit' }).format(d);
  return `${ymd}T17:00`;
}

async function signSlot(page: Page, slot: number): Promise<void> {
  await main(page).getByRole('button', { name: `Sign slot ${slot}` }).click();
  const sf = form(page, 'pack-sign');
  await sf.getByLabel('Password').fill(devPassword());
  await sf.getByRole('button', { name: 'Sign' }).click();
}

test('Run 9 R3: slot order refusal then slots 1 and 2 signed; verify and as-signed; sign-only account; certification @demo', async ({ page }) => {
  test.setTimeout(300_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  net.allow('POST', /\/api\/v1\/pack-records\/[0-9a-f-]{36}\/signatures$/, [409]);
  const site = await firstSite(page);
  const title = `SA-E2E-${stamp}`;

  // ---- 1. a slotted record through the form ----
  await page.goto(`/records/pack/${TYPE}/new`);
  const nf = form(page, 'pack-record-new');
  await nf.getByLabel('Title').fill(title);
  await nf.getByLabel('Site').selectOption(site.id);
  await nf.getByLabel('Root cause').fill('worn seal');
  await nf.getByRole('button', { name: /^(Create|Save)$/ }).click();
  await expect.poll(async () => items<{ id: string; title: string }>((await apiJson(page, 'GET', `${PR}?type=${TYPE}`)).body).find((r) => r.title === title)?.id,
    { message: 'record persisted (API)' }).toBeTruthy();
  const id = items<{ id: string; title: string }>((await apiJson(page, 'GET', `${PR}?type=${TYPE}`)).body).find((r) => r.title === title)!.id;
  await expect(page).toHaveURL(new RegExp(`/records/pack/${TYPE}/${id}$`));

  // ---- 2. slot 2 first is refused, naming slot 1; nothing stored ----
  await signSlot(page, 2);
  await expect(main(page)).toContainText('Slot 1 (Author, authored) must be signed first.');
  expect(await signatures(page, id), 'nothing stored (API)').toHaveLength(0);
  // Run 9 R3 (test fix at cause): after the refusal focus is no longer inside the dialog, so Escape (handled on the dialog box) never
  // reaches it; close it as a user would, with its Cancel button, and confirm it is gone.
  await form(page, 'pack-sign').getByRole('button', { name: 'Cancel' }).click();
  await expect(form(page, 'pack-sign')).toHaveCount(0);

  // ---- 3. slot 1 then slot 2 ----
  await signSlot(page, 1);
  await expect.poll(async () => (await signatures(page, id)).length).toBe(1);
  await signSlot(page, 2);
  await expect.poll(async () => (await signatures(page, id)).map((s) => s.slotNo).sort().join(',')).toBe('1,2');
  const sigs = await signatures(page, id);
  const two = sigs.find((s) => s.slotNo === 2)!;
  const table = main(page).getByRole('table', { name: 'Signatures' });
  await expect(table).toContainText(two.signerName);
  await expect(table).toContainText('sha256-jcs');
  await expect(rowWith(page, 'Reviewer')).toContainText('Signed');

  // ---- 4. verify and as-signed ----
  await page.goto(`/audit/signatures/record/${two.id}`);
  await main(page).getByRole('button', { name: 'Verify' }).click();
  await expect(main(page)).toContainText('Verified');
  await expect(main(page)).toContainText('sha256-jcs');
  await main(page).getByRole('tab', { name: 'As signed' }).or(main(page).getByRole('button', { name: 'As signed' })).click();
  await expect(main(page)).toContainText('worn seal');

  // ---- 5. a sign-only account for slot 2 of the extension request ----
  const email = `jordan.${stamp}@contractor.test`;
  await page.goto('/admin/people/sign-only/new');
  const so = form(page, 'sign-only');
  await so.getByLabel('Name').fill(`Jordan Rey ${stamp}`);
  await so.getByLabel('Email').fill(email);
  await so.getByLabel('Record type').selectOption('test_pack_extension_request');
  await so.getByLabel('Slot').selectOption('2');
  await so.getByLabel(/^Expires/).fill(localDay(5));
  await so.getByRole('button', { name: /^(Create|Create account|Save)$/ }).click();
  await expect.poll(async () => (await accountsByEmail(page, email)).map((a) => a.status).join(','), { message: 'account stored (API)' }).toBe('active');
  await page.goto('/admin/people/sign-only');
  await expect(rowWith(page, `Jordan Rey ${stamp}`)).toContainText('Active');

  // ---- 6. a certification on an asset ----
  const asset = await newAsset(page, `TRK-${stamp}`.toUpperCase(), `Truck ${stamp}`);
  const reason = `Reported noise was a loose mud flap, reattached ${stamp}`;
  await page.goto('/records/certifications');
  await main(page).getByRole('button', { name: 'New certification' }).click();
  const cf = form(page, 'certification');
  await cf.getByLabel('Certification type').selectOption('repair_certification');
  await cf.getByLabel('Subject type').selectOption('asset');
  await cf.getByLabel(/^Subject$/).selectOption(asset.id).catch(async () => {
    await cf.getByLabel(/^Subject$/).fill(asset.tag);
    await page.getByRole('option', { name: new RegExp(asset.tag) }).click();
  });
  await cf.getByLabel('Outcome').selectOption('repair_unnecessary');
  await cf.getByLabel('Reason').fill(reason);
  await cf.getByLabel('Password').fill(devPassword());
  await cf.getByRole('button', { name: /^(Sign and record|Certify|Sign)$/ }).click();
  await expect.poll(async () => items<Cert>((await apiJson(page, 'GET', `/api/v1/certifications/for-subject?subjectType=asset&subjectId=${asset.id}`)).body)
    .some((c) => c.outcome === 'repair_unnecessary'), { message: 'certification stored (API)' }).toBe(true);
  await page.goto('/records/certifications');
  const certRow = rowWith(page, `Truck ${stamp}`);
  await expect(certRow).toContainText('Repair unnecessary');
  await expect(certRow).toContainText('Repair certification');

  await net.check('Run 9 R3 chained path');
});

test('Run 9 R3 negative: a sign-only expiry beyond the slot cap is refused and no account is stored', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  net.allow('POST', /\/api\/v1\/sign-only-accounts$/, [422]);
  const email = `toolong.${stamp}@contractor.test`;
  await page.goto('/admin/people/sign-only/new');
  const so = form(page, 'sign-only');
  await so.getByLabel('Name').fill(`Too Long ${stamp}`);
  await so.getByLabel('Email').fill(email);
  await so.getByLabel('Record type').selectOption('test_pack_extension_request');
  await so.getByLabel('Slot').selectOption('2');
  await so.getByLabel(/^Expires/).fill(localDay(20));
  await so.getByRole('button', { name: /^(Create|Create account|Save)$/ }).click();
  await expect(main(page)).toContainText(/longer than this slot allows|7 days/i);
  expect(await accountsByEmail(page, email), 'no account stored (API)').toHaveLength(0);
  await net.check('Run 9 R3 negative sign-only expiry');
});

test('Run 9 R3 negative: the drafter of a relaxed step-up setting cannot approve it; it stays a draft @demo', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  net.allow('POST', /\/api\/v1\/signing\/step-up-settings\/[0-9a-f-]{36}\/approve$/, [403]);
  // Run 17 R1 (FX17-5, F1928): since Run 15 a step-up setting needs the regulated records pack on (409 pack_not_active); the spec switches it on
  // itself (notice regulated_records.scope v1 confirmed) and puts the previous state back at the end
  const restorePack = await ensureOrgPackOn(page, 'regulated_records', [{ code: 'regulated_records.scope', version: 1 }], `E2E Run 9 R3 negative ${stamp}`);
  try {
  const reason = `Long review sessions ${stamp}`;
  const made = await apiWrite<Setting>(page, 'POST', '/api/v1/signing/step-up-settings',
    { recordTypeCode: 'test_pack_extension_request', stepUpMode: 'session_relaxed', effectiveFrom: localDay(30).slice(0, 10), reason }, uuidV7());
  expect(made.status, JSON.stringify(made.body)).toBeLessThan(300);
  await page.goto('/admin/signing/step-up');
  const row = rowWith(page, reason);
  await expect(row).toContainText(/relaxed/i);
  await row.getByRole('button', { name: 'Approve' }).click();
  await expect(main(page)).toContainText(/another administrator must approve/i);
  const after = items<Setting>((await apiJson(page, 'GET', '/api/v1/signing/step-up-settings')).body).find((s) => s.id === made.body.id);
  expect(after?.status, 'still a draft (API)').toBe('draft');
  await apiWrite(page, 'POST', `/api/v1/signing/step-up-settings/${made.body.id}/withdraw`, { reason: 'E2E clean-up of the draft' }, uuidV7()); // self-isolating
  await net.check('Run 9 R3 negative step-up approve by drafter');
  } finally {
    await restorePack();
  }
});
