// Run 8 R4b phone e2e (QA Engineer, tests first, RED until the R4b screens ship): scr-mob-push-prefs and scr-mob-device
// on the 320 px static web export (provider 'fake' on the web target: no push token is ever requested, MOB-14-AC4).
// Payload values must be SCREEN-VISIBLE (rendering-assertion rule). Skips WITH A REASON when the export is not
// served or the seed credentials are absent (support.ts) - never green-faked. The write path (a saved push choice
// survives a reload) needs the organization's push ON; with push OFF in the seed it skips with that reason.
// HARNESS FIX, W6-E1 QA (K8-107, disclosed): signInAsync now completes the real sign-in and ends on My day; every page.goto
// after sign-in (a reload = a signed-out app on the web target) is replaced by TAPS on the W2 shell; 300 s per test (TOTP
// waits); the harness order signInAsync makes is retired after each test. No product assertion was changed.
// QA EDIT (Run 8 Gate 4, K8-112 (2) / K8-114 "device-push branches before the screen loads"): both push tests now WAIT for the
// notification screen (the push-off heading or a push toggle) before branching. The push-off state is the mockup's
// (scr-mob-push-prefs "Push not set up"): the heading "Push is not turned on" plus the server's note (PushOff); both asserted.
// Was: page.getByText(PushOff).isVisible() read immediately after the row tap, so a still-loading screen took the push-on branch.
import { expect, test } from '@playwright/test';
import { retireHarnessOrdersAsync, signInAsync, skipUnlessServedAsync } from './support';
import { tapAsync, tapTabAsync } from './support-w2';

async function toSettingsRowAsync(page: import('@playwright/test').Page, row: string): Promise<void> {
  await tapTabAsync(page, 'Settings');
  await tapAsync(page, row, `scr-mob-settings row "${row}"`);
}

test.beforeEach(async () => { await skipUnlessServedAsync(); test.setTimeout(300_000); });
test.afterEach(async ({ page }) => { await retireHarnessOrdersAsync(page); });

const PushOff = 'Push notifications are not available in this version.';
const FiveTypes = ['Assigned', 'Status change', 'Approval', 'Overdue', 'Emergency'];
const PushOffHeading = 'Push is not turned on'; // scr-mob-push-prefs state "Push not set up"

/** Waits for the notification screen to load, then answers whether push is OFF for the organization. */
async function pushOffAsync(page: import('@playwright/test').Page): Promise<boolean> {
  const heading = page.getByText(PushOffHeading, { exact: true }).filter({ visible: true });
  const toggle = page.locator('[data-testid^="ww-push-toggle-"]').filter({ visible: true });
  await expect(heading.or(toggle).first(), 'the notification screen has loaded').toBeVisible({ timeout: 30_000 });
  return heading.isVisible();
}

test('notification settings: the five push types with emergency always on, or the server\'s push-off note', async ({ page }) => {
  await signInAsync(page);
  await toSettingsRowAsync(page, 'Notification settings');
  // Was: const off = page.getByText(PushOff); if (await off.isVisible()...) - branched before the screen loaded
  if (await pushOffAsync(page)) {
    await expect(page.getByText(PushOffHeading, { exact: true }).filter({ visible: true })).toBeVisible();
    await expect(page.getByText(PushOff).filter({ visible: true })).toBeVisible();
    await expect(page.locator('[data-testid^="ww-push-toggle-"]:not([aria-disabled="true"])')).toHaveCount(0);
  } else {
    for (const label of FiveTypes) await expect(page.getByText(label, { exact: false }).filter({ visible: true }).first()).toBeVisible();
    await expect(page.getByText(/Always on/).filter({ visible: true }).first()).toBeVisible();
  }
  const overflowsX = await page.evaluate(() => document.documentElement.scrollWidth > document.documentElement.clientWidth);
  expect(overflowsX).toBe(false);
});

test('a push choice saved through the screen survives a reload (write path through the UI)', async ({ page }) => {
  await signInAsync(page);
  await toSettingsRowAsync(page, 'Notification settings');
  // Was: test.skip(await page.getByText(PushOff).isVisible().catch(() => false), ...) - read before the screen loaded
  test.skip(await pushOffAsync(page),
    'the seeded organization has push OFF (MR8-20 settings) - the write path needs an approved push setting');
  const overdue = page.getByTestId('ww-push-toggle-work_order_overdue');
  const before = await overdue.getAttribute('aria-checked');
  await overdue.click();
  await page.getByText('Save', { exact: true }).filter({ visible: true }).first().click();
  await page.reload();
  await expect(page.getByTestId('ww-push-toggle-work_order_overdue')).toHaveAttribute('aria-checked', before === 'true' ? 'false' : 'true');
  // restore the seed (self-isolating)
  await page.getByTestId('ww-push-toggle-work_order_overdue').click();
  await page.getByText('Save', { exact: true }).filter({ visible: true }).first().click();
});

test('this device: name, app version and the unsynced count render; Remove data is offered only with nothing waiting', async ({ page }) => {
  await signInAsync(page);
  await toSettingsRowAsync(page, 'This device');
  await expect(page.getByText(/Unsynced/)).toBeVisible();
  await expect(page.getByText(/\d+\.\d+\.\d+/).filter({ visible: true }).first()).toBeVisible();
  const waiting = page.getByText(/Send your \d+ waiting entr/);
  const remove = page.getByTestId('ww-device-remove');
  if (await waiting.isVisible().catch(() => false)) await expect(remove).toHaveAttribute('aria-disabled', 'true');
  else await expect(remove).not.toHaveAttribute('aria-disabled', 'true');
  // no mode switch on the device (administrator-set, K8-57)
  await expect(page.getByRole('switch')).toHaveCount(0);
});
