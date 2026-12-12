import { Page, expect, test } from '@playwright/test';
import { daysFromSiteToday } from './support-dates';
import { signIn } from './support';

// Round 3 on the live stack: organization settings, the configuration change log, sites with their business calendar
// and pack switches. Data is created through the UI; values are asserted as visible text. Signed in as the seeded acme
// administrator (all permissions). One chained happy path plus two negative specs (excluded from the watch run by name).

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);

test.beforeEach(async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
});

const sidebar = (page: Page) => page.getByRole('navigation', { name: 'Main navigation' });

async function openPackSwitches(page: Page): Promise<void> {
  await sidebar(page).getByRole('link', { name: 'Settings', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Organization settings', level: 1 })).toBeVisible();
  await page.getByRole('link', { name: 'Pack switches' }).click();
  await expect(page.getByRole('heading', { name: 'Pack switches', level: 1 })).toBeVisible();
}

async function switchOrganization(page: Page, pack: string, action: 'Turn pack on' | 'Turn pack off', reason: string): Promise<void> {
  const card = page.locator(`section[data-pack="${pack}"]`);
  await card.getByRole('button', { name: action }).click();
  const dialog = page.getByRole('dialog');
  await dialog.getByLabel('Reason for change').fill(reason);
  await dialog.getByRole('button', { name: action }).click();
  // Run 15 G4 (disclosed amendment, RG-5): Run 15 R1 (REC-04; regulated_records.pack.json notice regulated_records.scope v1) gives the
  // Regulated records pack an applicability notice, so its switch-on is refused 422 notice_confirmation_required until the notice is read
  // and confirmed (the SAF-12 dialog, packs.ts readNotice); the switch-off has no notice
  if (pack === 'regulated_records' && action === 'Turn pack on') {
    const notice = page.getByRole('dialog').filter({ hasText: 'Confirm the applicability notice of' });
    await expect(notice).toBeVisible();
    await notice.getByRole('button', { name: 'I have read the notice' }).click();
  }
  await expect(page.getByRole('status').filter({ hasText: 'Switch saved.' })).toBeVisible();
}

test('R3 happy path: settings, change log, a new site with its calendar, and the Regulated records pack', async ({ page }) => {
  // ---- organization settings: licensee name with a note ----
  const licensee = `Acme Facilities E2E ${stamp}`;
  const note = `E2E licensee change ${stamp}`;
  await sidebar(page).getByRole('link', { name: 'Settings', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Organization settings', level: 1 })).toBeVisible();
  await page.getByLabel(/^Licensee name/).fill(licensee);
  await page.getByLabel(/^Note for the change log/).fill(note);
  await page.getByRole('button', { name: 'Save settings' }).click();
  await expect(page.getByRole('status').filter({ hasText: 'Saved.' })).toBeVisible();
  await page.reload();
  await expect(page.getByLabel(/^Licensee name/)).toHaveValue(licensee);

  // ---- the change appears in the configuration change log with the note ----
  await sidebar(page).getByRole('link', { name: 'Configuration changes' }).click();
  await expect(page.getByRole('heading', { name: 'Configuration change log', level: 1 })).toBeVisible();
  await page.getByLabel(/^Search/).fill(note);
  await page.getByRole('button', { name: 'Apply filters' }).click();
  const change = page.getByRole('table', { name: 'Configuration changes' }).getByRole('row', { name: new RegExp(note) });
  await expect(change).toContainText('Setting');
  await expect(change).toContainText('Avery Admin');
  await expect(change.getByRole('link', { name: 'Open audit event' })).toBeVisible();

  // ---- add a site through the form, with a time zone ----
  const siteName = `E2E Site ${stamp}`;
  const code = `E${stamp.slice(-5).toUpperCase()}`;
  await sidebar(page).getByRole('link', { name: 'Sites', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Sites', level: 1 })).toBeVisible();
  await page.getByRole('link', { name: 'Add site' }).first().click();
  await expect(page.getByRole('heading', { name: 'Add site', level: 1 })).toBeVisible();
  await page.getByLabel(/^Name/).fill(siteName);
  await page.getByLabel(/^Short code/).fill(code);
  await page.getByLabel(/^Street address/).fill('1 Sample Street');
  await page.getByLabel(/^City/).fill('Springfield');
  await page.getByLabel(/^Time zone/).selectOption('America/Chicago');
  await page.getByRole('button', { name: 'Save site' }).click();
  await expect(page.getByRole('heading', { name: `Site: ${siteName} (${code})`, level: 1 })).toBeVisible();
  await expect(page.getByText(/Times for this site are shown in America\/Chicago \(C[DS]T\)\./)).toBeVisible();

  await page.getByRole('navigation', { name: 'Breadcrumb' }).getByRole('link', { name: 'Sites' }).click();
  await page.getByLabel(/^Search/).fill(siteName);
  await page.getByRole('button', { name: 'Apply filters' }).click();
  const siteRow = page.getByRole('table', { name: 'Sites' }).getByRole('row', { name: new RegExp(siteName) });
  await expect(siteRow).toContainText(`${siteName} (${code})`);
  await expect(siteRow).toContainText('America/Chicago');
  await expect(siteRow).toContainText('Open');

  // ---- open the site, set a working pattern and add a calendar exception ----
  await siteRow.getByRole('link', { name: `${siteName} (${code})`, exact: true }).click();
  await page.getByRole('navigation', { name: 'Sections' }).getByRole('link', { name: 'Business calendar' }).click();
  await page.getByRole('button', { name: 'Set working pattern' }).click();
  const monday = page.getByLabel('Monday: working day');
  if (!(await monday.isChecked())) await monday.check();
  await page.getByLabel('Monday start').fill('07:00');
  await page.getByLabel('Monday end').fill('15:00');
  await page.getByRole('button', { name: 'Save working pattern' }).click();
  await expect(page.getByRole('status').filter({ hasText: 'Working pattern saved.' })).toBeVisible();
  const calendar = page.getByRole('table', { name: 'Business calendar entries' });
  await expect(calendar.getByRole('row', { name: /Working pattern/ }).first()).toContainText('07:00-15:00');

  const closure = `E2E closure ${stamp}`;
  const CLOSED_DAY = daysFromSiteToday(18); // FX17-6: a future site date (was a fixed day of December of the current year)
  await page.getByRole('button', { name: 'Add calendar exception' }).click();
  await page.getByLabel(/^Date/).fill(CLOSED_DAY);
  await page.getByLabel(/^Kind/).selectOption({ label: 'Closed' });
  await page.getByLabel(/^Note for the change log/).fill(closure);
  await page.getByRole('button', { name: 'Save exception' }).click();
  await expect(page.getByRole('status').filter({ hasText: 'Exception saved.' })).toBeVisible();
  const exception = calendar.getByRole('row', { name: new RegExp(closure) });
  await expect(exception).toContainText(`${CLOSED_DAY} closed (${closure})`);
  await expect(exception).toContainText('Current');

  // ---- turn the Regulated records pack on with a reason and see its notice ----
  await openPackSwitches(page);
  const regulated = page.locator('section[data-pack="regulated_records"]');
  // self-isolating: a pack left on by an earlier run is turned off first
  if (await regulated.getByRole('button', { name: 'Turn pack off' }).isVisible()) await switchOrganization(page, 'regulated_records', 'Turn pack off', `E2E reset ${stamp}`);
  await switchOrganization(page, 'regulated_records', 'Turn pack on', `E2E switch on ${stamp}`);
  await expect(regulated.getByText('On', { exact: true })).toBeVisible();
  await expect(regulated.getByText(`E2E switch on ${stamp}`)).toBeVisible();
  // Run 9 R3 (disclosed amendment, register K617): AM-05 password aging default-on (was: 'password aging and re-authentication behaviours become active')
  await expect(regulated.getByRole('status').filter({ hasText: 'Regulated records behaviours are active' })).toContainText('password aging is on by default');

  // restore the shared state for later specs
  await switchOrganization(page, 'regulated_records', 'Turn pack off', `E2E restore ${stamp}`);
  await expect(regulated.getByText('Regulated records behaviours are active')).toHaveCount(0);
});

test('negative: a site without a time zone is refused at the field and is not listed', async ({ page }) => {
  const siteName = `E2E No Zone ${stamp}`;
  await sidebar(page).getByRole('link', { name: 'Sites', exact: true }).click();
  await page.getByRole('link', { name: 'Add site' }).first().click();
  await page.getByLabel(/^Name/).fill(siteName);
  await page.getByLabel(/^Street address/).fill('2 Sample Street');
  await page.getByLabel(/^City/).fill('Springfield');
  await page.getByRole('button', { name: 'Save site' }).click();
  await expect(page.getByRole('alert').filter({ hasText: 'Fix 1 fields before saving' })).toBeVisible();
  await expect(page.getByText('Choose a time zone', { exact: true }).last()).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Add site', level: 1 })).toBeVisible();

  // out of band: nothing was created
  const res = await page.request.get(`/api/v1/sites?status=&search=${encodeURIComponent(siteName)}`);
  expect(res.ok()).toBe(true);
  expect(await res.json()).toEqual([]);

  await page.getByRole('link', { name: 'Cancel' }).click();
  // UX1 rule 9.10: leaving a form with typed entries asks first in the app's own dialog
  await page.getByRole('alertdialog').getByRole('button', { name: 'Leave and discard' }).click();
  await page.getByLabel(/^Search/).fill(siteName);
  await page.getByLabel(/^Status/).selectOption({ label: 'Any' });
  await page.getByRole('button', { name: 'Apply filters' }).click();
  await expect(page.getByRole('heading', { name: 'No sites match these filters' })).toBeVisible();
});

test('negative: a pack switch without a reason is refused and nothing changes', async ({ page }) => {
  await openPackSwitches(page);
  const card = page.locator('section[data-pack]').first();
  const before = await card.locator('.ww-kv dd').first().textContent();
  const action = card.getByRole('button', { name: /^Turn pack (on|off)$/ });
  const label = (await action.textContent())!.trim();
  await action.click();
  const dialog = page.getByRole('dialog');
  await dialog.getByRole('button', { name: label }).click();
  await expect(dialog.getByText('Give a reason.')).toBeVisible();
  await dialog.getByRole('button', { name: 'Cancel' }).click();
  await expect(dialog).toHaveCount(0);
  await expect(page.getByRole('status').filter({ hasText: 'Switch saved.' })).toHaveCount(0);
  await page.reload();
  await expect(page.locator('section[data-pack]').first().locator('.ww-kv dd').first()).toHaveText(before ?? '');
});
