import { Page, expect, test } from '@playwright/test';
import { signIn, signInOnce, totp } from './support';

// Change run UX1, Round B, on the live stack (UI Standard v2 sections 9.3-9.6, 9.10 and 10; contract_roundB.md): the
// import wizard on per-step routes (a reload keeps the step, Back keeps the template, Cancel/Esc ask in the app's own
// dialog, a draft is listed as "Draft - step 3 of 5" with Resume, the step indicator marks the current step and makes
// Done steps buttons, another person never sees the draft); the unsaved-changes guard on a form; a list with sortable
// headers (aria-sort), a row count and removable filter chips with Clear all; a save confirmed by a toast in role=status;
// and the first-time setup wizard (invitation accepted, left at step 2, signing in again resumes step 2, step 3 has no
// Back and is never shown twice). Seeded acme users: admin@acme.test (Avery Admin), planner@acme.test (Pat Planner); the
// dev seed has the class 'Pumps' and the location path NP/BLDA/F1/PR. Every record made here carries a unique stamp.
//
// contract assumptions: the wizard's step routes are /imports/new (step 1) and /imports/<id>/step/<n>; the wizard Cancel
// dialog is an (alert)dialog whose heading starts with "Leave" and which has "Keep editing"; leaving through a full page
// load keeps the draft (it was staged at upload); the draft row's button is named "Resume <batch number>"; the first-time
// setup reuses the Run 1 enrolment markup (data-testid manual-key and recovery-codes, "Verification code", "Verify code",
// "I have saved them").

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36).toUpperCase();
const sidebar = (page: Page) => page.getByRole('navigation', { name: 'Main navigation' });
const header =
  'external_key,name,class,location,tag,serial_number,manufacturer,model,description,criticality,safety_critical,install_date,purchase_date,purchase_cost,replacement_value,supplier_name,parent_external_key,catch_all';
const footNext = (page: Page) => page.locator('.ww-formfoot').getByRole('button', { name: 'Next', exact: true });
const wizardButton = (page: Page, name: string) => page.locator('.wz-frame, .ww-formfoot').getByRole('button', { name, exact: true }).first();
const appDialog = (page: Page) => page.getByRole('alertdialog').or(page.getByRole('dialog'));
const currentStep = (page: Page) => page.locator('li.wz-step[aria-current="step"]');
const stepItem = (page: Page, label: string) => page.locator('li.wz-step').filter({ hasText: label });

function csvFile(name: string, lines: string[]): { name: string; mimeType: string; buffer: Buffer } {
  return { name, mimeType: 'text/csv', buffer: Buffer.from(lines.join('\n') + '\n', 'utf8') };
}

async function xsrf(page: Page): Promise<string> {
  return (await page.context().cookies()).find((c) => c.name === 'XSRF-TOKEN')?.value ?? '';
}

let draftId = '';
let draftNumber = '';

test('10.4: import wizard on step routes - reload keeps step 3, Back keeps the template, Cancel/Esc ask in the app dialog; the draft is listed with Resume', async ({ page }) => {
  page.on('dialog', (d) => void d.accept()); // a browser beforeunload prompt on a full page load is accepted (the draft is on the server)
  await signInOnce(page, 'acme', 'admin@acme.test', 'Avery Admin'); // Run 7 CO-R7-6 B: one sign-in per user per file
  await page.goto('/imports/new');
  await expect(page).toHaveURL(/\/imports\/new$/);
  await expect(page.getByRole('heading', { name: 'Import wizard', level: 1 })).toBeVisible();

  // step 1 -> 2 -> 3 with a small assets file
  await page.getByLabel(/^Choose template/).selectOption({ label: 'Assets' });
  await footNext(page).click();
  await expect(page.getByRole('heading', { name: 'Step 2: Upload CSV' })).toBeVisible();
  await page.getByLabel(/^Upload CSV/).setInputFiles(csvFile(`e2e-draft-${stamp}.csv`, [
    header,
    `E2E-DRF-${stamp},E2E draft pump ${stamp},Pumps,NP/BLDA/F1/PR,E2E-DRF-${stamp},SN-DRF-${stamp},Northfield Pumps,NF-150,,,no,2025-01-10,2025-01-02,1000.00,,,,no`,
  ]));
  await footNext(page).click();
  const staged = page.getByText(/rows staged in batch IMP-/);
  await expect(staged).toBeVisible();
  draftNumber = /IMP-[0-9A-Za-z-]+/.exec((await staged.textContent()) ?? '')![0].replace(/[.,]$/, '');
  await expect(page.getByRole('heading', { name: 'Step 3: Choose mode' })).toBeVisible();
  await expect(page).toHaveURL(/\/imports\/[0-9a-f-]{36}\/step\/3$/);
  draftId = /\/imports\/([0-9a-f-]{36})\/step\/3/.exec(page.url())![1];

  // the step indicator: aria-current="step" on Choose mode; the Done steps are buttons, the upcoming ones are not
  await expect(currentStep(page)).toHaveCount(1);
  await expect(currentStep(page)).toContainText('Choose mode');
  await expect(stepItem(page, 'Choose template').getByRole('button')).toBeVisible();
  await expect(stepItem(page, 'Choose template')).toContainText('Done');
  await expect(stepItem(page, 'Upload CSV').getByRole('button')).toBeVisible();
  await expect(stepItem(page, 'Dry run').getByRole('button')).toHaveCount(0);
  await expect(stepItem(page, 'Commit batch').getByRole('button')).toHaveCount(0);

  // a reload keeps step 3
  await page.reload();
  await expect(page.getByRole('heading', { name: 'Step 3: Choose mode' })).toBeVisible();
  await expect(page).toHaveURL(new RegExp(`/imports/${draftId}/step/3$`));
  await expect(currentStep(page)).toContainText('Choose mode');

  // Back to step 2, Back to step 1: the chosen template is kept
  await wizardButton(page, 'Back').click();
  await expect(page.getByRole('heading', { name: 'Step 2: Upload CSV' })).toBeVisible();
  await expect(page).toHaveURL(new RegExp(`/imports/${draftId}/step/2$`));
  await wizardButton(page, 'Back').click();
  await expect(page.getByLabel(/^Choose template/).locator('option:checked')).toHaveText('Assets');

  // back to step 3 by its route
  await page.goto(`/imports/${draftId}/step/3`);
  await expect(page.getByRole('heading', { name: 'Step 3: Choose mode' })).toBeVisible();

  // Cancel with entries asks in the app's dialog; Keep editing keeps the page
  await wizardButton(page, 'Cancel').click();
  await expect(appDialog(page)).toBeVisible();
  await expect(appDialog(page).getByRole('heading', { name: /^Leave/ })).toBeVisible();
  await appDialog(page).getByRole('button', { name: 'Keep editing' }).click();
  await expect(appDialog(page)).toHaveCount(0);
  await expect(page.getByRole('heading', { name: 'Step 3: Choose mode' })).toBeVisible();
  await expect(page).toHaveURL(new RegExp(`/imports/${draftId}/step/3$`));

  // Esc behaves as Cancel
  await page.getByLabel('Choose mode: create only').focus();
  await page.keyboard.press('Escape');
  await expect(appDialog(page)).toBeVisible();
  await appDialog(page).getByRole('button', { name: 'Keep editing' }).click();
  await expect(page.getByRole('heading', { name: 'Step 3: Choose mode' })).toBeVisible();

  // leave the draft; the list shows it with its step and Resume opens step 3 again
  await page.goto('/imports');
  await expect(page.getByRole('heading', { name: 'Imports', level: 1 })).toBeVisible();
  const row = page.getByRole('row').filter({ hasText: draftNumber });
  await expect(row).toContainText('Draft - step 3 of 5');
  await row.getByRole('button', { name: new RegExp(`^Resume`) }).click();
  await expect(page).toHaveURL(new RegExp(`/imports/${draftId}/step/3$`));
  await expect(page.getByRole('heading', { name: 'Step 3: Choose mode' })).toBeVisible();

  // out-of-band: the API lists it as a draft at step 3 of 5
  const list = await (await page.request.get('/api/v1/imports?pageSize=200')).json();
  const item = (list.items as { id: string; draft: { step: number; of: number } | null }[]).find((i) => i.id === draftId);
  expect(item?.draft).toEqual({ step: 3, of: 5 });
});

test('10.4: another person (the planner) never sees the administrator draft', async ({ browser }) => {
  expect(draftId, 'the previous test made the draft').not.toBe('');
  const ctx = await browser.newContext();
  const planner = await ctx.newPage();
  await signIn(planner, 'acme', 'planner@acme.test', 'Pat Planner');
  const detail = await planner.request.get(`/api/v1/imports/${draftId}`);
  expect([403, 404]).toContain(detail.status());
  await planner.goto('/imports');
  await expect(planner.locator('main')).toBeVisible();
  await expect(planner.locator('main')).not.toContainText(draftNumber);
  await planner.goto(`/imports/${draftId}/step/3`);
  await expect(planner.getByRole('heading', { name: 'Step 3: Choose mode' })).toHaveCount(0);
  await ctx.close();
});

test('10.4 clean-up: the owner discards the draft; the list shows it Discarded', async ({ page }) => {
  expect(draftId).not.toBe('');
  await signInOnce(page, 'acme', 'admin@acme.test', 'Avery Admin'); // Run 7 CO-R7-6 B: one sign-in per user per file
  const detail = await (await page.request.get(`/api/v1/imports/${draftId}`)).json();
  const res = await page.request.post(`/api/v1/imports/${draftId}/discard`, {
    data: { reason: 'E2E clean-up', rowVersion: detail.rowVersion }, headers: { 'X-XSRF-TOKEN': await xsrf(page) },
  });
  expect([200, 204]).toContain(res.status());
  await page.goto('/imports');
  const row = page.getByRole('row').filter({ hasText: draftNumber });
  await expect(row).toContainText('Discarded');
  await expect(row).not.toContainText('Draft - step');
});

test('9.10: unsaved changes - leaving a typed form asks "Leave this page?"; Keep editing keeps the text; Leave and discard leaves', async ({ page }) => {
  await signInOnce(page, 'acme', 'admin@acme.test', 'Avery Admin'); // Run 7 CO-R7-6 B: one sign-in per user per file
  await page.goto('/assets/new');
  await expect(page.getByRole('heading', { name: 'Add asset', level: 1 })).toBeVisible();
  const name = `E2E unsaved ${stamp}`;
  await page.getByLabel(/^Name/).fill(name);

  await sidebar(page).getByRole('link', { name: 'Locations', exact: true }).click();
  await expect(appDialog(page)).toBeVisible();
  await expect(appDialog(page).getByRole('heading', { name: 'Leave this page?' })).toBeVisible();
  await appDialog(page).getByRole('button', { name: 'Keep editing' }).click();
  await expect(appDialog(page)).toHaveCount(0);
  await expect(page).toHaveURL(/\/assets\/new$/);
  await expect(page.getByLabel(/^Name/)).toHaveValue(name);

  await sidebar(page).getByRole('link', { name: 'Locations', exact: true }).click();
  await appDialog(page).getByRole('button', { name: 'Leave and discard' }).click();
  await expect(page).toHaveURL(/\/locations/);
  await expect(page.getByRole('heading', { level: 1 })).not.toHaveText('Add asset');

  // nothing was saved: no asset with the typed name
  const found = await (await page.request.get(`/api/v1/assets?search=${encodeURIComponent(name)}`)).json();
  expect(found.items.length).toBe(0);
});

test('9.3: the asset list has sortable headers (aria-sort moves on click), a "Showing" row count, and a removable filter chip with Clear all', async ({ page }) => {
  await signInOnce(page, 'acme', 'admin@acme.test', 'Avery Admin'); // Run 7 CO-R7-6 B: one sign-in per user per file
  await page.goto('/assets');
  await expect(page.getByRole('heading', { name: 'Assets', level: 1 })).toBeVisible();
  const tagHead = page.getByRole('columnheader', { name: 'Asset tag', exact: true });
  const nameHead = page.getByRole('columnheader', { name: 'Name', exact: true });
  await expect(tagHead).toHaveAttribute('aria-sort', 'ascending');
  await expect(nameHead).toHaveAttribute('aria-sort', 'none');
  await expect(page.locator('.ww-listfoot')).toContainText(/Showing \d+ of \d+ assets/);

  await nameHead.getByRole('button').click();
  await expect(nameHead).toHaveAttribute('aria-sort', 'ascending');
  await expect(tagHead).toHaveAttribute('aria-sort', 'none');
  await nameHead.getByRole('button').click();
  await expect(nameHead).toHaveAttribute('aria-sort', 'descending');
  // the rendered order follows: the first two names are in descending order
  const table = page.locator('table').filter({ has: nameHead });
  await expect(table.locator('tbody tr').first()).toBeVisible();
  const names = await table.evaluate((t) => {
    const heads = [...(t as HTMLTableElement).tHead!.rows[0].cells];
    const col = heads.findIndex((h) => h.getAttribute('aria-sort') === 'descending');
    return [...(t as HTMLTableElement).tBodies[0].rows].slice(0, 2).map((r) => r.cells[col]?.textContent?.trim() ?? '');
  });
  if (names.length === 2) expect(names[0].localeCompare(names[1], undefined, { sensitivity: 'base' })).toBeGreaterThanOrEqual(0);

  // a filter shows as a chip; removing it and Clear all
  const filters = page.getByRole('search', { name: 'Filter assets' });
  await filters.getByLabel(/^Search/).fill('pump');
  await filters.getByLabel(/^Search/).press('Enter');
  const chips = page.getByRole('group', { name: 'Applied filters' });
  await expect(chips.getByRole('button', { name: 'Remove filter Search: pump' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Clear all', exact: true }).or(page.getByRole('link', { name: 'Clear all', exact: true }))).toBeVisible();
  await expect(page.locator('.ww-listfoot')).toContainText('(filtered)');
  await chips.getByRole('button', { name: 'Remove filter Search: pump' }).click();
  await expect(page.getByRole('button', { name: 'Remove filter Search: pump' })).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Clear all', exact: true })).toHaveCount(0);
  await expect(filters.getByLabel(/^Search/)).toHaveValue('');

  await filters.getByLabel(/^Search/).fill('pump');
  await filters.getByLabel(/^Search/).press('Enter');
  await expect(page.getByRole('button', { name: 'Remove filter Search: pump' })).toBeVisible();
  await page.getByRole('button', { name: 'Clear all', exact: true }).click();
  await expect(page.getByRole('button', { name: 'Remove filter Search: pump' })).toHaveCount(0);
  await expect(page.locator('.ww-listfoot')).not.toContainText('(filtered)');
});

test('9.10: a save is confirmed by a toast in role=status, and the record persisted', async ({ page }) => {
  await signInOnce(page, 'acme', 'admin@acme.test', 'Avery Admin'); // Run 7 CO-R7-6 B: one sign-in per user per file
  await page.goto('/assets/new');
  await expect(page.getByRole('heading', { name: 'Add asset', level: 1 })).toBeVisible();
  const name = `E2E toast pump ${stamp}`;
  const tag = `E2E-TST-${stamp}`;
  await page.getByLabel(/^Name/).fill(name);
  await page.getByLabel(/^Class/).selectOption({ label: 'Pumps' });
  await page.getByLabel(/^Location/).selectOption({ label: 'North Plant / Building A / Floor 1 / Pump room' });
  await page.getByLabel(/^Tag/).fill(tag);
  await page.getByLabel(/^Serial number/).fill(`SN-TST-${stamp}`);
  await page.getByRole('button', { name: 'Save asset' }).click();
  const acknowledge = page.getByLabel('Acknowledge warning (recorded as a data-quality item)');
  // Developer: wait for either outcome (the duplicate-name warning arrives after the check call; a bare isVisible raced it)
  await expect(page.getByRole('status').filter({ hasText: /saved\./ }).or(acknowledge)).toBeVisible();
  if (await acknowledge.isVisible().catch(() => false)) {
    await acknowledge.check();
    await page.getByRole('button', { name: 'Save asset' }).click();
  }
  await expect(page.getByRole('status').filter({ hasText: /saved\./ })).toBeVisible();
  await expect(page.getByRole('status').filter({ hasText: tag }).or(page.getByRole('status').filter({ hasText: name }))).toBeVisible();

  // out-of-band: the asset exists with the typed values; leaving now asks nothing (the save cleared the unsaved state)
  const found = await (await page.request.get(`/api/v1/assets?search=${encodeURIComponent(tag)}`)).json();
  expect(found.items.some((a: { tag: string; name: string }) => a.tag === tag && a.name === name)).toBe(true);
  await sidebar(page).getByRole('link', { name: 'Locations', exact: true }).click();
  await expect(appDialog(page)).toHaveCount(0);
  await expect(page).toHaveURL(/\/locations/);
});

test('10.7/10.9: first-time setup - accepted invitation left at step 2 resumes at step 2 after signing in again; step 3 has no Back and is shown once', async ({ page, browser }) => {
  // the administrator invites a person (the Run 1 invite form, foundation-r1)
  await signInOnce(page, 'acme', 'admin@acme.test', 'Avery Admin'); // Run 7 CO-R7-6 B: one sign-in per user per file
  await page.goto('/admin/users');
  await page.getByRole('link', { name: 'Invite user' }).first().click();
  const email = `e2e.setup.${stamp.toLowerCase()}@acme.test`;
  await page.getByLabel('Email').fill(email);
  await page.getByLabel('Full name').fill(`Sam Setup ${stamp}`);
  await page.getByLabel('Role').selectOption({ label: 'Technician' });
  await page.getByRole('button', { name: 'Send invitation' }).click();
  const link = (await page.getByTestId('invite-link').textContent())!.trim();

  const guest = await browser.newContext();
  const g = await guest.newPage();
  await g.goto(link);
  await expect(g.getByRole('heading', { name: 'Set up your account', level: 1 })).toBeVisible();
  await expect(g.locator('li.wz-step[aria-current="step"]')).toContainText('Set name and password');

  // step 1: name and password -> step 2
  const fullName = `Sam Setup ${stamp} Jr`;
  const pw = `E2e-${stamp}-setup-Ok`;
  await g.getByLabel(/^Full name/).fill(fullName);
  await g.getByLabel(/^New password/).fill(pw);
  await g.getByLabel(/^Confirm new password/).fill(pw);
  await g.locator('.wz-frame, .ww-formfoot').getByRole('button', { name: 'Next', exact: true }).first().click();
  await expect(g.locator('li.wz-step[aria-current="step"]')).toContainText('Enrol MFA');
  await expect(g.getByTestId('manual-key')).toBeVisible();

  // a refresh at step 2 stays at step 2 (the enrolment cookie)
  await g.reload();
  await expect(g.locator('li.wz-step[aria-current="step"]')).toContainText('Enrol MFA');

  // leave, then sign in again with the password: back at step 2 with step 1 Done
  await g.goto('/sign-in?org=acme');
  await g.getByLabel('Email').fill(email);
  await g.getByLabel('Password').fill(pw);
  await g.getByRole('button', { name: 'Sign in' }).click();
  await expect(g.locator('li.wz-step[aria-current="step"]')).toContainText('Enrol MFA');
  await expect(g.locator('li.wz-step').filter({ hasText: 'Set name and password' })).toContainText('Done');

  // enrol: step 3 shows the codes once, with no Back
  const key = (await g.getByTestId('manual-key').textContent())!.trim();
  await g.getByLabel('Verification code').fill(totp(key));
  await g.getByRole('button', { name: 'Verify code' }).click();
  await expect(g.getByTestId('recovery-codes').locator('li')).toHaveCount(10);
  await expect(g.locator('li.wz-step[aria-current="step"]')).toContainText('Save recovery codes');
  await expect(g.getByRole('button', { name: 'Back', exact: true })).toHaveCount(0);

  // step 3 is never shown again: a reload says so and links to My account
  await g.reload();
  await expect(g.getByText('Your recovery codes were shown once. To make new ones, remove and add your authenticator in My account.')).toBeVisible();
  await expect(g.getByTestId('recovery-codes')).toHaveCount(0);
  await expect(g.locator('a[href="/account"]').first()).toBeVisible();
  await guest.close();
});
