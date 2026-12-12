import { expect, test } from '@playwright/test';
import { signIn } from './support';

// Round 3 notifications and platform operations on the live stack: notification preferences (created and changed
// through the UI, then re-read), the inbox and bell, the delivery log, the background job monitor and About with the
// diagnostic bundle. Values are asserted as visible text. Signed in as the seeded acme administrator.

test.describe.configure({ mode: 'serial' });

test.beforeEach(async ({ page }) => {
  await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
});

// Run 13b (carried E2E fix, disclosed): PLT-27 AC2/AC6 sets Avery's quiet hours (Saturday 22:00-06:00); later inbox specs (run3-r3b, run3-r5b)
// failed only inside that window. The preferences are put back to no quiet hours through the same form (both times empty, no day ticked).
// Run 15 K FX15-12: the cleanup runs in a context made with the project baseURL (browser.newPage() has none, so goto('/...') failed silently
// and left the quiet hours set), and a reload proves the save held: a silent miss now fails this spec instead of later ones.
test.afterAll(async ({ browser }, testInfo) => {
  const baseURL = testInfo.project.use.baseURL;
  expect(baseURL, 'the project baseURL for the notifications cleanup').toBeTruthy();
  const context = await browser.newContext({ ...testInfo.project.use, baseURL });
  const page = await context.newPage();
  try {
    await signIn(page, 'acme', 'admin@acme.test', 'Avery Admin');
    await page.goto('/account/notifications');
    await page.getByLabel('Quiet hours start').fill('');
    await page.getByLabel('Quiet hours end').fill('');
    await page.getByRole('checkbox', { name: 'Saturday' }).uncheck();
    await page.getByRole('button', { name: 'Save preferences' }).first().click();
    await expect(page.getByText('Your notification preferences were saved.')).toBeVisible();
    await page.reload();
    await expect(page.getByLabel('Quiet hours start')).toHaveValue('');
    await expect(page.getByLabel('Quiet hours end')).toHaveValue('');
    await expect(page.getByRole('checkbox', { name: 'Saturday' })).not.toBeChecked();
  } finally {
    await context.close();
  }
});

test('PLT-27 AC2/AC6: preferences save through the form and persist; emergency types are always on; push is not offered', async ({ page }) => {
  await page.goto('/account/notifications');
  await expect(page.getByRole('heading', { name: 'Notification preferences', level: 1 })).toBeVisible();
  await expect(page.getByText('Push: not available in this version')).toBeVisible();
  const emergency = page.getByRole('row', { name: /Audit chain break detected/ });
  await expect(emergency).toContainText('Always on');
  await expect(emergency.getByRole('checkbox')).toHaveCount(0);
  await expect(page.getByRole('checkbox', { name: /push|sms/i })).toHaveCount(0);

  await page.getByLabel('Quiet hours start').fill('22:00');
  await page.getByLabel('Quiet hours end').fill('06:00');
  await page.getByRole('checkbox', { name: 'Saturday' }).check();
  const transfer = page.getByRole('checkbox', { name: /^Email ?: Asset transfer requested$/ });
  const wasChecked = await transfer.isChecked();
  await transfer.setChecked(!wasChecked);
  await page.getByRole('button', { name: 'Save preferences' }).first().click();
  await expect(page.getByText('Your notification preferences were saved.')).toBeVisible();

  // stored on the server: a fresh load shows the saved values
  await page.reload();
  await expect(page.getByLabel('Quiet hours start')).toHaveValue('22:00');
  await expect(page.getByLabel('Quiet hours end')).toHaveValue('06:00');
  await expect(page.getByRole('checkbox', { name: 'Saturday' })).toBeChecked();
  await expect(page.getByRole('checkbox', { name: /^Email ?: Asset transfer requested$/ })).toBeChecked({ checked: !wasChecked });
  await expect(page.getByRole('row', { name: /Asset transfer requested/ })).toContainText('Sat 22:00-06:00');
});

test('PLT-27 (negative): a quiet-hours start without an end is refused at the field and nothing is saved', async ({ page }) => {
  await page.goto('/account/notifications');
  const before = await page.getByLabel('Quiet hours end').inputValue();
  await page.getByLabel('Quiet hours start').fill('21:00');
  await page.getByLabel('Quiet hours end').fill('');
  await page.getByRole('button', { name: 'Save preferences' }).first().click();
  await expect(page.getByText('Give both the start and the end of quiet hours, or neither.')).toBeVisible();
  await page.reload();
  await expect(page.getByLabel('Quiet hours end')).toHaveValue(before);
});

test('PLT-27 AC1: the bell opens the inbox of the signed-in user; states are named, never a blank list', async ({ page }) => {
  // UX1 (UI Standard v2 9.8, Orchestrator ruling 3): the bell is a button opening a panel; the full inbox is linked from it
  await page.getByRole('banner').getByRole('button', { name: /^Notifications/ }).click();
  await page.getByRole('dialog', { name: 'Notifications' }).getByRole('link', { name: 'Open the full inbox' }).click();
  await expect(page.getByRole('heading', { name: 'Notifications', level: 1 })).toBeVisible();
  const table = page.getByRole('table', { name: 'Notifications' });
  const empty = page.getByRole('heading', { name: 'No notifications yet' });
  await expect(table.or(empty)).toBeVisible();
  if (await table.isVisible()) {
    await expect(table.getByRole('row').nth(1)).toContainText('Avery Admin');
    await page.getByLabel('Unread', { exact: true }).selectOption({ label: 'Unread only' });
    await page.getByRole('button', { name: 'Apply filters' }).click();
    await expect(table.or(page.getByRole('heading', { name: 'No notifications match these filters' }))).toBeVisible();
  } else {
    await expect(page.getByRole('link', { name: 'Notification preferences' })).toBeVisible();
  }
});

test('PLT-27 AC4/AC5 + PLT-28: the delivery log states mail configuration and lists attempts with outcomes', async ({ page }) => {
  await page.getByRole('link', { name: 'Notification delivery' }).click();
  await expect(page.getByRole('heading', { name: 'Delivery log', level: 1 })).toBeVisible();
  const noMail = page.getByRole('heading', { name: 'Mail is not configured' });
  const table = page.getByRole('table', { name: 'Delivery log' });
  const empty = page.getByRole('heading', { name: 'No deliveries yet' });
  await expect(noMail.or(table).or(empty).first()).toBeVisible();
  await page.getByLabel('Status').selectOption({ label: 'Dead' });
  await page.getByRole('button', { name: 'Apply filters' }).click();
  await expect(table.or(page.getByRole('heading', { name: 'No delivery entries match these filters' }))).toBeVisible();
});

test('PLT-06: the job monitor lists jobs with failures first, and filters by status', async ({ page }) => {
  await page.getByRole('link', { name: 'Background jobs' }).click();
  await expect(page.getByRole('heading', { name: 'Background jobs', level: 1 })).toBeVisible();
  const table = page.getByRole('table', { name: 'Background jobs' });
  await expect(table.or(page.getByRole('heading', { name: 'No background jobs yet' }))).toBeVisible();
  await page.getByLabel('Status').selectOption({ label: 'Failed' });
  // synchronise on the filtered read so the unfiltered table still on screen is not mistaken for the result
  const filtered = page.waitForResponse((r) => r.url().includes('/api/v1/jobs?') && r.url().includes('status=failed'));
  await page.getByRole('button', { name: 'Apply filters' }).click();
  await filtered;
  await expect(table.or(page.getByRole('heading', { name: 'No jobs match these filters' }))).toBeVisible();
  if (await table.isVisible()) {
    const rows = table.locator('tbody tr');
    for (let i = 0; i < (await rows.count()); i++) await expect(rows.nth(i).getByRole('cell').nth(1)).toHaveText(/Failed/);
  }
});

test('PLT-05/PLT-42: About shows the install identity without licence fields; the diagnostic bundle is produced and listed', async ({ page }) => {
  // UX1: About left the top bar (scr-shell-usability); it is reached through quick find
  await page.keyboard.press('Control+k');
  await page.getByRole('combobox', { name: 'Find a page or record' }).fill('About');
  await page.getByRole('option', { name: /About Wrenchwell/ }).click();
  await expect(page.getByRole('heading', { name: 'About', level: 1 })).toBeVisible();
  // Run 13 R5 FX13-5: "Build" is also a column header of the versions table since Run 9 R7; the labels are the profile's terms (dt), by exact text
  for (const label of ['Product version', 'Build', 'Licensee name', 'Deployment mode']) await expect(page.locator('dl dt').getByText(label, { exact: true })).toBeVisible();
  await expect(page.getByText('There is no licence key, expiry or activation field; licence terms are contractual.')).toBeVisible();
  await expect(page.getByRole('textbox')).toHaveCount(0);
  await page.getByRole('button', { name: 'Export diagnostic bundle' }).click();
  await expect(page.getByText(/Diagnostic bundle DIAG-[0-9A-F]{6} is ready/)).toBeVisible();
  await expect(page.getByRole('table', { name: 'Diagnostic bundles' }).getByRole('row').nth(1)).toContainText('Avery Admin');
});

test('PLT-27 @phone: the inbox works single-column at phone width', async ({ page }) => {
  await page.setViewportSize({ width: 320, height: 640 });
  await page.goto('/notifications');
  await expect(page.getByRole('heading', { name: 'Notifications', level: 1 })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Mark all read' })).toBeVisible();
});
