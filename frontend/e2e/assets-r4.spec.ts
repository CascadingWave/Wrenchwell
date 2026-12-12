import { Page, expect, test } from '@playwright/test';
import { signIn } from './support';

// Round 4 on the live stack: an asset is created through the form, its status changed, transferred (requested by a
// planner, approved and completed by the administrator, since a requester cannot approve) and retired. Values are
// asserted as visible text. The dev seed provides the classes 'Pumps' (naming convention PMP-{site}-{nnn}), 'Air handling units'
// and 'Vehicles' and locations such as 'North Plant / Building A / Floor 1 / Pump room' and 'North Plant / Building A / Floor 1 / Boiler room'.

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const sidebar = (page: Page) => page.getByRole('navigation', { name: 'Main navigation' });

async function confirmInDialog(page: Page, button: string): Promise<void> {
  const dialog = page.getByRole('dialog');
  await expect(dialog).toBeVisible();
  await dialog.getByRole('button', { name: button, exact: true }).click();
  await expect(dialog).toBeHidden();
}

test('R4 happy path: add an asset, take it out of service, transfer it, retire it', async ({ page, browser }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');

  // ---- add an asset through the form ----
  const name = `E2E pump ${stamp}`;
  const tag = `E2E-${stamp}`.toUpperCase();
  await sidebar(page).getByRole('link', { name: 'Assets', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Assets', level: 1 })).toBeVisible();
  await page.getByRole('link', { name: 'Add asset' }).first().click();
  await expect(page.getByRole('heading', { name: 'Add asset', level: 1 })).toBeVisible();
  await page.getByLabel(/^Name/).fill(name);
  await page.getByLabel(/^Class/).selectOption({ label: 'Pumps' });
  await page.getByLabel(/^Location/).selectOption({ label: 'North Plant / Building A / Floor 1 / Pump room' });
  await page.getByLabel(/^Tag/).fill(tag);
  await page.getByLabel(/^Serial number/).fill(`SN-${stamp}`);
  await page.getByRole('button', { name: 'Save asset' }).click();

  // a naming-convention or similar-name warning may apply to the seeded class: acknowledge it and save again
  const detailHeading = page.getByRole('heading', { name: `${tag} ${name}`, level: 1 });
  const acknowledge = page.getByLabel('Acknowledge warning (recorded as a data-quality item)');
  await expect(detailHeading.or(acknowledge)).toBeVisible();
  if (await acknowledge.isVisible()) {
    await acknowledge.check();
    await page.getByRole('button', { name: 'Save asset' }).click();
  }
  await expect(detailHeading).toBeVisible();
  const assetUrl = new URL(page.url()).pathname;
  const shortCode = (await page.getByLabel('Short code', { exact: true }).inputValue()).trim();
  expect(shortCode).not.toBe('');
  await expect(page.getByRole('navigation', { name: 'Breadcrumb' })).toContainText(shortCode);
  await expect(page.getByLabel('Tag', { exact: true })).toHaveValue(tag);
  await expect(page.getByTestId('location')).toHaveValue('North Plant / Building A / Floor 1 / Pump room');
  await expect(page.getByTestId('status')).toHaveText('In service');

  // ---- out of service with a reason: the banner states it ----
  await page.getByRole('button', { name: 'Change status' }).click();
  const statusDialog = page.getByRole('dialog');
  await statusDialog.getByLabel(/^New status/).selectOption({ label: 'Out of service' });
  const reasonSelect = statusDialog.getByLabel(/^Reason \(/);
  const reason = ((await reasonSelect.locator('option').nth(1).textContent()) ?? '').trim();
  expect(reason).not.toBe('');
  await reasonSelect.selectOption({ index: 1 });
  await confirmInDialog(page, 'Change status');
  await expect(page.getByRole('status').filter({ hasText: 'Status changed.' })).toBeVisible();
  await expect(page.getByTestId('oos-banner')).toContainText('Out of service');
  await expect(page.getByTestId('oos-banner')).toContainText(`Reason: ${reason}.`);
  await expect(page.getByTestId('status')).toHaveText('Out of service');

  // ---- a planner requests the transfer (the requester cannot approve their own request) ----
  const plannerContext = await browser.newContext({ baseURL: test.info().project.use.baseURL });
  const planner = await plannerContext.newPage();
  await signIn(planner, 'acme', 'planner@acme.test', 'Pat Planner');
  await planner.goto(assetUrl);
  await expect(planner.getByRole('heading', { name: `${tag} ${name}`, level: 1 })).toBeVisible();
  await planner.getByRole('link', { name: 'Request transfer' }).first().click();
  await expect(planner.getByRole('heading', { name: 'Request transfer', level: 1 })).toBeVisible();
  await expect(planner.getByLabel(/^Asset/).last()).toContainText(`${tag} ${name}`);
  await planner.getByLabel(/^To location/).selectOption({ label: 'North Plant / Building A / Floor 1 / Boiler room' });
  await planner.getByLabel(/^Reason \(/).selectOption({ index: 1 });
  await planner.getByRole('button', { name: 'Request transfer', exact: true }).click();
  await expect(planner.getByRole('heading', { name: /^Transfer / , level: 1 })).toBeVisible();
  await expect(planner.getByTestId('transfer-status')).toHaveText('Requested');
  await expect(planner.getByRole('button', { name: 'Approve', exact: true })).toBeDisabled();
  const transferUrl = new URL(planner.url()).pathname;
  await plannerContext.close();

  // ---- the administrator approves and completes it; the asset shows its new location ----
  await page.goto(transferUrl);
  await expect(page.getByTestId('transfer-status')).toHaveText('Requested');
  await expect(page.getByTestId('to-path')).toHaveText('North Plant / Building A / Floor 1 / Boiler room');
  await page.getByRole('button', { name: 'Approve', exact: true }).click();
  await confirmInDialog(page, 'Approve');
  await expect(page.getByTestId('transfer-status')).toHaveText('Approved');
  await page.getByRole('button', { name: 'Complete transfer' }).click();
  await confirmInDialog(page, 'Complete transfer');
  await expect(page.getByTestId('transfer-status')).toHaveText('Completed');
  await expect(page.getByRole('heading', { name: 'This transfer is completed and read only' })).toBeVisible();
  await page.getByRole('main').getByRole('link', { name: `${tag} ${name}` }).click(); // UX1: the menu's Recent list repeats the asset's name
  await expect(detailHeading).toBeVisible();
  await expect(page.getByTestId('location')).toHaveValue('North Plant / Building A / Floor 1 / Boiler room');

  // ---- retire with a reason: the retired banner shows and the status reads Retired ----
  await page.getByRole('button', { name: 'Retire asset' }).click();
  const retireDialog = page.getByRole('dialog');
  await retireDialog.getByLabel(/^Reason \(/).selectOption({ index: 1 });
  await confirmInDialog(page, 'Retire asset');
  await expect(page.getByRole('heading', { name: 'Retired asset', level: 2 })).toBeVisible();
  await expect(page.getByTestId('status')).toHaveText('Retired');
  await expect(page.getByRole('button', { name: 'Retire asset' })).toHaveCount(0);
});

test('negative: Add asset with no location is refused at the field and nothing is created', async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
  const name = `E2E no location ${stamp}`;
  await page.goto('/assets/new');
  await expect(page.getByRole('heading', { name: 'Add asset', level: 1 })).toBeVisible();
  await page.getByLabel(/^Name/).fill(name);
  await page.getByLabel(/^Class/).selectOption({ label: 'Pumps' });
  await page.getByLabel(/^Tag/).fill(`E2E-NL-${stamp}`.toUpperCase());
  await page.getByRole('button', { name: 'Save asset' }).click();
  await expect(page.locator('#al-e')).toHaveText('Location is required.'); // the field error (the summary repeats it)
  await expect(page.getByRole('alert').filter({ hasText: 'Fix 1 fields before saving' })).toBeVisible();
  await expect(page).toHaveURL(/\/assets\/new$/);

  // nothing was created: a search for the name finds no asset
  page.once('dialog', (d) => void d.accept()); // UX1 rule 9.10: a full page load with typed entries gets the browser's standard leave prompt
  await page.goto('/assets');
  await page.getByLabel(/^Search/).fill(name);
  await page.getByLabel(/^Search/).press('Enter');
  await expect(page.getByRole('heading', { name: 'No assets match these filters' })).toBeVisible();
});
