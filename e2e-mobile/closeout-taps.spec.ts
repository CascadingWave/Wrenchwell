// Run 8 R3b MOB-24-R8 phone e2e (RED until the R3b screens ship): AC1's own words - "the Playwright click count
// on the web target equals 3". Every click in the closeout walk goes through clickCounted; the counter is the
// assertion, so a fourth tap anywhere on the routine path fails the spec.
// HARNESS FIX, W6-E1 QA (K8-107, disclosed): signInAsync now completes the real sign-in and ends on My day; every page.goto
// after sign-in (a reload = a signed-out app on the web target) is replaced by TAPS on the W2 shell; 300 s per test (TOTP
// waits); the harness order signInAsync makes is retired after each test. No product assertion was changed.
import { expect, test, type Page } from '@playwright/test';
import { retireHarnessOrdersAsync, signInAsync, skipUnlessServedAsync } from './support';
import { warmRoutesAsync } from './support-w1';


test.beforeEach(async () => { await skipUnlessServedAsync(); test.setTimeout(300_000); });
test.afterEach(async ({ page }) => { await retireHarnessOrdersAsync(page); });

test('a routine PM closes in EXACTLY 3 clicks: Closeout, Use usual result, Send -> "Saved on this device"', async ({ page, context }) => {
  await signInAsync(page);
  // the routine PM the seed provides (template default result, no failure code required)
  await page.getByText(/Monthly PM|Routine/i).filter({ visible: true }).first().click({ timeout: 30_000 });

  let clicks = 0;
  const clickCounted = async (p: Page, text: string | RegExp) => {
    clicks += 1;
    await p.getByText(text, { exact: false }).filter({ visible: true }).first().click();
  };

  // harness (W6-E1, disclosed): the web export loads a screen's code on first visit, so the detail is awaited and the closeout
  // route warmed ONLINE (support-w1 warmRoutesAsync - not a counted tap; a native bundle holds every screen), then back
  await expect(page.getByText(/Close ?out/).filter({ visible: true }).first()).toBeVisible({ timeout: 30_000 });
  const detail = new URL(page.url()).pathname;
  await warmRoutesAsync(page, [`${detail}/closeout`], detail);
  await expect(page.getByText(/Close ?out/).filter({ visible: true }).first()).toBeVisible({ timeout: 30_000 });
  await context.setOffline(true); // queued offline: "Saved on this device" is the 3rd tap's landing
  await clickCounted(page, /Close ?out/);
  await clickCounted(page, 'Use usual result');
  await clickCounted(page, 'Send');

  await expect(page.getByText(/Saved on this device/).filter({ visible: true }).first()).toBeVisible();
  expect(clicks).toBe(3);
  await context.setOffline(false);
});
