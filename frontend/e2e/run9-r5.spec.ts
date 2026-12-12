import { Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { apiJson } from './support-r2a';
import { firstSite } from './support-r2b';
import { ADMIN, apiWrite, main, rowWith, watch } from './support-run5a';
import { ensureListValue, requireRun9Fixtures } from './support-run9';

// Run 9 round R5 (QA, red first: the screens do not exist yet; type-checked only until the live stack has them). Permits, documents and holds
// (PEN-34, PEN-35, PEN-36, PEN-37; D15 to D17). Live stack, seeded organization acme, Avery Admin (Administrator: every checklists, documents,
// assets and locations verb). Environment assumptions (stated for the Developer; dev-only seeding, the R2/R3/R4 pattern):
// - the dev seed holds the asset "Press 4" (the R4 seed of "Press 4 manual"; GET /api/v1/assets?search=Press%204 lists it, status in service);
// - the configuration lists "Hold reason" (value "Sprinkler impairment", no clearance rule) and "Controlled document type" (value "Plan") hold
//   those values in the run-scoped dev database (admin-defined lists; no shipped pack values).
// Data set-up through the product API, never SQL; all data synthetic; names carry the run stamp (self-isolating; holds are restored and cleared
// in the same test, so the asset ends as it started).
//   1. chained happy path (the RV watch-run): a hard-stop permit template (API), then through the Versions tab a new version (480 minutes, leads
//      240 and 60) saved and published (API shows published); a hold on Press 4 placed through the asset's Holds card (shown Active, the asset
//      still In service), restored (no rule: Cleared); the holds list filter "Restored, awaiting sign-off" does not list it; an evacuation plan
//      registered through the register form (owner Avery, 12 months) and listed with its due date.
//   2. negative: the register form without an owner names the owner and stores nothing (API list).
//   3. negative: a PUT of the published version is refused 409 permit_template_version_frozen and the version is unchanged (API).
// Screen contract: the vitest specs holds-r9r5 and permits-documents-r9r5 (forms permit-template-version, hold, controlled-document; cards
// "Holds"; tab "Versions").

test.describe.configure({ mode: 'serial' });

// Run 16 R3 (FX16-3): the dev-seed fixtures this file reads must exist (one precondition and message)
test.beforeAll(async ({ browser }) => { test.setTimeout(180_000); await requireRun9Fixtures(browser); });

// Run 17 R1 (FX17-5, F1928, disclosed existing-test edit): the old test-pack hold reason "Sprinkler impairment" no longer exists; the hold uses a
// reason of the current list (asset hold reasons: Parts, Access, Approval, Vendor, Shutdown window, Other)
const HOLD_REASON = 'Shutdown window';
const stamp = Date.now().toString(36);
const items = <T>(b: unknown): T[] => (Array.isArray(b) ? (b as T[]) : ((b as { items?: T[] })?.items ?? []));
const form = (page: Page, key: string) => page.locator(`form[data-ww-form="${key}"]`);

type Version = { id: string; versionNo: number; state: string; maxDurationMinutes: number };
type Hold = { id: string; state: string; reasonNote: string };

function localDay(days: number): string {
  const d = new Date(Date.now() + days * 86_400_000);
  return new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Chicago', year: 'numeric', month: '2-digit', day: '2-digit' }).format(d);
}

async function template(page: Page): Promise<string> {
  const t = await apiWrite<{ id: string }>(page, 'POST', '/api/v1/checklists/permit-templates', { id: null, name: `Hot work ${stamp}`, legallyRequired: true, validityHours: 8, requiresNumber: true, active: true });
  expect(t.status, JSON.stringify(t.body)).toBeLessThan(300);
  return t.body.id;
}

async function versions(page: Page, id: string): Promise<Version[]> {
  return items<Version>((await apiJson<{ versions: Version[] }>(page, 'GET', `/api/v1/checklists/permit-templates/${id}`)).body.versions);
}

async function press4(page: Page): Promise<string> {
  const r = await apiJson<unknown>(page, 'GET', '/api/v1/assets?search=Press%204&page=1&pageSize=25');
  const a = items<{ id: string; name: string }>(r.body).find((x) => x.name === 'Press 4');
  expect(a, 'the dev-seeded asset Press 4').toBeTruthy();
  return a!.id;
}

test('Run 9 R5: permit template version published; a hold placed and restored on Press 4; a controlled plan registered @demo', async ({ page }) => {
  test.setTimeout(300_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  const site = await firstSite(page);

  // ---- 1. a permit template version through the Versions tab ----
  const pt = await template(page);
  await page.goto(`/checklists/permit-templates/${pt}`);
  await main(page).getByRole('tab', { name: 'Versions' }).click();
  await main(page).getByRole('button', { name: 'New version' }).click();
  const vf = form(page, 'permit-template-version');
  await vf.getByLabel(/^Maximum duration/).fill('480');
  await vf.getByLabel(/^Reminder lead times/).fill('240, 60');
  await vf.getByRole('button', { name: /^(Save|Save version|Save draft)$/ }).click();
  await expect.poll(async () => (await versions(page, pt)).map((v) => `${v.state} ${v.maxDurationMinutes}`).join(','), { message: 'draft stored (API)' }).toBe('draft 480');
  await rowWith(page, 'Version 1').getByRole('button', { name: /^Publish/ }).click();
  const confirm = page.getByRole('dialog').getByRole('button', { name: 'Publish' });
  if (await confirm.count()) await confirm.click();
  await expect.poll(async () => (await versions(page, pt))[0]?.state, { message: 'published (API)' }).toBe('published');
  await expect(rowWith(page, 'Version 1')).toContainText('Published');

  // ---- 2. a hold on Press 4 through the Holds card, then restored ----
  const asset = await press4(page);
  const note = `Riser valve closed ${stamp}`;
  await page.goto(`/assets/${asset}`);
  const holds = main(page).locator('section, .ww-card').filter({ has: page.getByRole('heading', { name: 'Holds', exact: true }) });
  await holds.getByRole('button', { name: 'Place hold' }).click();
  const hf = form(page, 'hold');
  await hf.getByLabel(/^Reason/).selectOption({ label: HOLD_REASON });
  await hf.getByLabel(/^Note/).fill(note);
  await hf.getByRole('button', { name: /^(Place hold|Save)$/ }).click();
  const mine = async () => items<Hold>((await apiJson(page, 'GET', `/api/v1/holds?siteId=${site.id}`)).body).find((h) => h.reasonNote === note);
  await expect.poll(async () => (await mine())?.state, { message: 'hold stored active (API)' }).toBe('active');
  await expect(rowWith(page, HOLD_REASON)).toContainText('Active');
  expect((await apiJson<{ status: string }>(page, 'GET', `/api/v1/assets/${asset}`)).body.status, 'a hold never changes the status (AM-06)').toBe('in_service');
  await rowWith(page, HOLD_REASON).getByRole('button', { name: /^Restore/ }).click();
  const restore = page.getByRole('dialog').getByRole('button', { name: 'Restore' });
  if (await restore.count()) await restore.click();
  await expect.poll(async () => (await mine())?.state, { message: 'restored without a rule: cleared (API)' }).toBe('cleared');
  await page.goto('/holds');
  await main(page).getByLabel(/^State/).selectOption('restored_awaiting_signoff');
  await expect(main(page)).not.toContainText(note);

  // ---- 3. a controlled plan through the register form ----
  const title = `Evacuation plan ${stamp}`;
  await ensureListValue(page, 'Controlled document type', 'plan', 'Plan'); // F1928: the fresh seed has no document types
  await page.goto('/documents/controlled/new');
  const cf = form(page, 'controlled-document');
  await cf.getByLabel(/^Title/).fill(title);
  await cf.getByLabel(/^Type/).selectOption({ label: 'Plan' });
  await cf.getByLabel(/^Owner/).selectOption({ label: ADMIN.name });
  await cf.getByLabel(/^Review interval/).fill('12');
  await cf.getByLabel(/^(First review due|Review due)/).fill(localDay(180));
  await cf.getByLabel(/^File/).setInputFiles({ name: 'plan.pdf', mimeType: 'application/pdf', buffer: Buffer.from(`%PDF-1.4\n% ${stamp}\n%%EOF\n`) });
  await cf.getByRole('button', { name: /^(Register|Save)$/ }).click();
  await expect.poll(async () => items<{ title: string; reviewDueOn: string }>((await apiJson(page, 'GET', '/api/v1/controlled-documents')).body).find((d) => d.title === title)?.reviewDueOn,
    { message: 'register row stored (API)' }).toBe(localDay(180));
  await page.goto('/documents/controlled');
  await expect(rowWith(page, title)).toContainText(ADMIN.name);
  await expect(rowWith(page, title)).toContainText(localDay(180));

  await net.check('Run 9 R5 chained path');
});

test('Run 9 R5 negative: the register form without an owner names the owner and stores nothing @demo', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const net = watch(page);
  net.allow('POST', /\/api\/v1\/controlled-documents$/, [422]);
  const title = `No owner plan ${stamp}`;
  await ensureListValue(page, 'Controlled document type', 'plan', 'Plan'); // F1928: the fresh seed has no document types
  await page.goto('/documents/controlled/new');
  const cf = form(page, 'controlled-document');
  await cf.getByLabel(/^Title/).fill(title);
  await cf.getByLabel(/^Type/).selectOption({ label: 'Plan' });
  await cf.getByLabel(/^Review interval/).fill('12');
  await cf.getByLabel(/^(First review due|Review due)/).fill(localDay(90));
  await cf.getByRole('button', { name: /^(Register|Save)$/ }).click();
  await expect(cf).toContainText(/owner/i);
  const listed = items<{ title: string }>((await apiJson(page, 'GET', '/api/v1/controlled-documents')).body).some((d) => d.title === title);
  expect(listed, 'nothing stored (API)').toBe(false);
  await net.check('Run 9 R5 negative register');
});

test('Run 9 R5 negative: a published permit template version cannot be edited (409 permit_template_version_frozen) and stays unchanged', async ({ page }) => {
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const pt = await template(page);
  const made = await apiWrite<{ id: string; rowVersion: number }>(page, 'POST', `/api/v1/checklists/permit-templates/${pt}/versions`,
    { fieldsSchema: [], signerSlots: [], maxDurationMinutes: 480, minWaitMinutes: null, earlyClose: null, cancelRequiresSignature: false, reminderLeadMinutes: [], retentionMonths: null });
  expect(made.status, JSON.stringify(made.body)).toBeLessThan(300);
  const pub = await apiWrite(page, 'POST', `/api/v1/checklists/permit-template-versions/${made.body.id}/publish`, {});
  expect(pub.status).toBeLessThan(300);
  const seen = await apiJson<{ rowVersion: number }>(page, 'GET', `/api/v1/checklists/permit-template-versions/${made.body.id}`);
  const put = await apiWrite<{ code?: string; type?: string }>(page, 'PUT', `/api/v1/checklists/permit-template-versions/${made.body.id}`,
    { fieldsSchema: [], signerSlots: [], maxDurationMinutes: 60, minWaitMinutes: null, earlyClose: null, cancelRequiresSignature: false, reminderLeadMinutes: [], retentionMonths: null, rowVersion: seen.body.rowVersion });
  expect(put.status).toBe(409);
  expect(JSON.stringify(put.body)).toContain('permit_template_version_frozen');
  expect((await versions(page, pt))[0]?.maxDurationMinutes, 'unchanged (API)').toBe(480);
});
