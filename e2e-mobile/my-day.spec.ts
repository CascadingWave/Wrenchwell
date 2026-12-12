// Run 8 R3b WOM-36 phone e2e (RED until the R3b screens ship): my day on the 320 px static web export. Payload
// values must be SCREEN-VISIBLE (rendering-assertion rule) - a 200 or a fired request is never the assertion.
// HARNESS FIX, W6-E1 QA (K8-107, disclosed): signInAsync now completes the real sign-in and ends on My day; every page.goto
// after sign-in (a reload = a signed-out app on the web target) is replaced by TAPS on the W2 shell; 300 s per test (TOTP
// waits); the harness order signInAsync makes is retired after each test. No product assertion was changed.
import { expect, test } from '@playwright/test';
import { retireHarnessOrdersAsync, signInAsync, skipUnlessServedAsync } from './support';


test.beforeEach(async () => { await skipUnlessServedAsync(); test.setTimeout(300_000); });
test.afterEach(async ({ page }) => { await retireHarnessOrdersAsync(page); });

test('my day lists the technician\'s downloaded work with the sync line, at 320 px with no horizontal scroll', async ({ page }) => {
  await signInAsync(page);
  // real seeded work renders (the dev seed's technician has assigned orders)
  await expect(page.getByTestId('ww-myday-row').filter({ visible: true }).first()).toBeVisible({ timeout: 30_000 });
  await expect(page.getByText(/WO-\d{6}/).filter({ visible: true }).first()).toBeVisible();
  // the sync indicator is in words (W6-E1, disclosed: "All synced" added - the mockup wording ruled at K8-98 (2) after this spec was written)
  await expect(page.getByText(/All sent|Synced|All synced|waiting to send|saved on this device/).filter({ visible: true }).first()).toBeVisible();
  // WOM-36-AC4: no two-dimensional scrolling at 320 px
  const overflowsX = await page.evaluate(() => document.documentElement.scrollWidth > document.documentElement.clientWidth);
  expect(overflowsX).toBe(false);
});

test('one tap from my day opens the work order detail with the action bar', async ({ page }) => {
  await signInAsync(page);
  await page.getByTestId('ww-myday-row').filter({ visible: true }).first().click();
  for (const section of ['Change status', 'Checklist', 'Time', 'Notes', 'Close out']) {
    await expect(page.getByText(section, { exact: false }).filter({ visible: true }).first()).toBeVisible();
  }
});
