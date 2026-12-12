// Run 8 R3b WOM-36/MOB-04 phone e2e (RED until the R3b screens ship): entries made with the context OFFLINE stay
// on the device, say so in words, and reach the server after reconnect - "no entry is lost" walked live.
// HARNESS FIX, W6-E1 QA (K8-107, disclosed): signInAsync now completes the real sign-in and ends on My day; every page.goto
// after sign-in (a reload = a signed-out app on the web target) is replaced by TAPS on the W2 shell; 300 s per test (TOTP
// waits); the harness order signInAsync makes is retired after each test. No product assertion was changed.
import { expect, test } from '@playwright/test';
import { retireHarnessOrdersAsync, signInAsync, skipUnlessServedAsync } from './support';
import { tapBackAsync, tapTabAsync } from './support-w2';

test.beforeEach(async () => { await skipUnlessServedAsync(); test.setTimeout(300_000); });
test.afterEach(async ({ page }) => { await retireHarnessOrdersAsync(page); });

test('a note saved offline reads "Saved on this device" and survives reconnect to the sync center as sent', async ({ page, context }) => {
  await signInAsync(page);
  await page.getByTestId('ww-myday-row').filter({ visible: true }).first().click();
  await page.getByText('Notes', { exact: false }).filter({ visible: true }).first().click();

  // harness (W6-E1, disclosed): the web export loads a screen's code on its first visit - the screen is opened ONLINE
  // before the network goes off (a native bundle holds every screen; support-w1 warmRoutesAsync note)
  await expect(page.getByText('Add note', { exact: false }).filter({ visible: true }).first()).toBeVisible({ timeout: 20_000 });
  await context.setOffline(true);
  await page.getByText('Add note', { exact: false }).filter({ visible: true }).first().click();
  const noteText = `Offline note ${Date.now()}`;
  await page.getByTestId('ww-note-text').filter({ visible: true }).first().fill(noteText);
  await page.getByText('Save note').filter({ visible: true }).first().click();
  // the offline save is said in words, never shown as sent
  await expect(page.getByText(/Saved on this device|saved on this device/).filter({ visible: true }).first()).toBeVisible();

  await context.setOffline(false);
  // after reconnect the entry drains; the sync center never shows it as lost
  await tapBackAsync(page); // harness: the tab bar shows on root screens - Notes -> detail -> My day, then Sync
  await tapBackAsync(page);
  await tapTabAsync(page, 'Sync');
  await expect(page.getByText(/All sent|Synced/).filter({ visible: true }).first()).toBeVisible({ timeout: 30_000 });
});

test('an offline status change queues with "Saved on this device, not yet sent" and never offers Complete', async ({ page, context }) => {
  await signInAsync(page);
  await page.getByTestId('ww-myday-row').filter({ visible: true }).first().click();
  // harness (W6-E1, disclosed): the status screen is opened ONLINE (web export code-on-first-visit), then the network goes off
  await page.getByText('Change status', { exact: false }).filter({ visible: true }).first().click();
  await expect(page.getByText(/^Status: /).filter({ visible: true }).first()).toBeVisible({ timeout: 20_000 });
  await context.setOffline(true);
  await expect(page.getByText(/Work complete/)).toHaveCount(0); // closeout is the route - never a Complete transition
  await page.getByText('On hold', { exact: false }).filter({ visible: true }).first().click();
  await page.getByTestId('ww-status-reason').filter({ visible: true }).first().fill('Waiting for the vibration meter');
  await page.getByText('Save status').filter({ visible: true }).first().click();
  await expect(page.getByText('Saved on this device, not yet sent')).toBeVisible();
  await context.setOffline(false);
});
