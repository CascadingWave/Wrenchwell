// Run 8 R3b MOB-12 phone e2e (RED until the R3b screens ship): the typed fallback is ALWAYS on the scan screen
// (the browser export has no camera permission here, which IS the AC3 case), an unknown code and a hostile
// payload each answer the pinned wording and navigate nowhere.
// HARNESS FIX, W6-E1 QA (K8-107, disclosed): signInAsync now completes the real sign-in and ends on My day; every page.goto
// after sign-in (a reload = a signed-out app on the web target) is replaced by TAPS on the W2 shell; 300 s per test (TOTP
// waits); the harness order signInAsync makes is retired after each test. No product assertion was changed.
import { expect, test } from '@playwright/test';
import { retireHarnessOrdersAsync, signInAsync, skipUnlessServedAsync } from './support';
import { tapTabAsync } from './support-w2';

/** harness: one completed sync pass (Sync -> Sync now) so the order's asset is in the local index, then back to My day */
async function waitDownloadedAsync(page: import('@playwright/test').Page): Promise<void> {
  await tapTabAsync(page, 'Sync');
  await page.getByText('Sync now', { exact: true }).filter({ visible: true }).first().click();
  await page.waitForTimeout(8_000);
  await tapTabAsync(page, 'My day');
}

test.beforeEach(async () => { await skipUnlessServedAsync(); test.setTimeout(300_000); });
test.afterEach(async ({ page }) => { await retireHarnessOrdersAsync(page); });

test('the typed code field is the fallback and a downloaded code resolves', async ({ page }) => {
  await signInAsync(page);
  await waitDownloadedAsync(page);
  await tapTabAsync(page, 'Scan');
  await expect(page.getByTestId('ww-scan-code').filter({ visible: true }).first()).toBeVisible();
  // a code the dev seed downloaded: the result opens the matching record (harness data: the seed has no AST-000142 on this
  // technician's work - the harness order carries the seeded AST-000005)
  await page.getByTestId('ww-scan-code').filter({ visible: true }).first().fill('AST-000005');
  await page.getByText('Look up').filter({ visible: true }).first().click();
  await expect(page.getByText(/AST-000005/).filter({ visible: true }).first()).toBeVisible({ timeout: 20_000 });
});

test('an unknown code says what to do next and a hostile payload is never obeyed', async ({ page }) => {
  await signInAsync(page);
  await tapTabAsync(page, 'Scan');
  await page.getByTestId('ww-scan-code').filter({ visible: true }).first().fill('AST-999999');
  await page.getByText('Look up').filter({ visible: true }).first().click();
  await expect(page.getByText('Not downloaded. Connect to look it up or pick from your list')).toBeVisible();

  const before = page.url();
  await page.getByTestId('ww-scan-code').filter({ visible: true }).first().fill('https://evil.example/x');
  await page.getByText('Look up').filter({ visible: true }).first().click();
  await expect(page.getByText('Not a Wrenchwell label. Type the code or pick from the list')).toBeVisible();
  expect(page.url()).toBe(before); // parsed, never navigated
});
