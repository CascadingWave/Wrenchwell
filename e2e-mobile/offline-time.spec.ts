// Run 8 R5a MR8-25-AC2 phone e2e (QA Engineer, tests first; RED until R5 ships, SKIPPED WITH A REASON without the live
// stack - never green-faked): a TIME ENTRY made offline survives a reload and then syncs to "All sent".
// HONESTY NOTE (disclosed): a full page reload while context.setOffline(true) cannot load the static export at all (no
// service worker in this build), so the reload happens with the browser back online but the API still CUT
// (page.route aborts /api/**): the queue cannot drain across the reload, which is what "survives the reload" proves.
// The API is then restored and the indicator must reach "All sent". "One server record" (AC2) is asserted on the
// device side only (one time entry in the sent ledger); a server-side count needs an API helper this harness lacks.
// HARNESS FIX, W6-E1 QA (K8-107, disclosed): signInAsync now completes the real sign-in and ends on My day; every page.goto
// after sign-in (a reload = a signed-out app on the web target) is replaced by TAPS on the W2 shell; 300 s per test (TOTP
// waits); the harness order signInAsync makes is retired after each test. No product assertion was changed.
// HARNESS FIX, K8-127 (Developer, disclosed): woUrl is read after the tapped order's route has opened (see the "Was:" line);
// the URL assertion itself is unchanged.
import { expect, test, type Page } from '@playwright/test';
import { retireHarnessOrdersAsync, signInAsync, skipUnlessServedAsync } from './support';
import { tapTabAsync } from './support-w2';

test.beforeEach(async () => { await skipUnlessServedAsync(); test.setTimeout(300_000); });
test.afterEach(async ({ page }) => { await retireHarnessOrdersAsync(page); });

async function enrolPinIfAskedAsync(page: Page): Promise<void> {
  const pin = process.env['WW_MOBILE_E2E_PIN'];
  test.skip(pin === undefined, 'WW_MOBILE_E2E_PIN is not set (the runtime-validation stack exports it)');
  const setup = page.getByTestId('ww-pin-setup-pin').filter({ visible: true }).first();
  if (await setup.isVisible({ timeout: 5_000 }).catch(() => false)) {
    await setup.fill(pin as string);
    await page.getByTestId('ww-pin-setup-save').click();
  }
}

test('an offline time entry reads "Saved on this device", survives a reload, then syncs to "All sent"', async ({ page, context }) => {
  const timePosts: string[] = []; // diagnostic (W6-E1): every time POST the page makes and how it ended
  page.on('requestfinished', async r => { if (r.method() === 'POST' && /\/time$/.test(r.url())) timePosts.push(`finished ${(await r.response())?.status()}`); });
  page.on('requestfailed', r => { if (r.method() === 'POST' && /\/time$/.test(r.url())) timePosts.push(`failed ${r.failure()?.errorText}`); });
  await signInAsync(page);
  await enrolPinIfAskedAsync(page);
  await page.getByTestId('ww-myday-row').filter({ visible: true }).first().click();
  // K8-127 HARNESS FIX (disclosed): the URL was read the instant the row was tapped, before the client-side route changed
  // (live: "http://127.0.0.1:8082/my-day" while every product assertion passed); it is now read once the order opened.
  // Was: const woUrl = page.url();
  await page.waitForURL(/\/wo\/[0-9a-f-]{36}$/, { timeout: 20_000 }).catch(() => undefined); // the assertion below still decides
  const woUrl = page.url();
  await page.getByText('Time', { exact: true }).filter({ visible: true }).first().click();

  // harness (W6-E1, disclosed): the Time screen is shown ONLINE before the network goes off (web export code-on-first-visit)
  await expect(page.getByText('Start timer').filter({ visible: true }).first()).toBeVisible({ timeout: 20_000 });
  await context.setOffline(true);
  await page.getByText('Start timer').filter({ visible: true }).first().click();
  await expect(page.getByText(/saved on this device/i).filter({ visible: true }).first()).toBeVisible();
  await page.getByText('Stop timer').filter({ visible: true }).first().click();
  await expect(page.getByText(/saved on this device/i).filter({ visible: true }).first()).toBeVisible();
  // harness (W6-E1, disclosed): the line above already matched the RUNNING timer's "saved on this device either way", so
  // the stop's save is awaited by the timer coming off (Start timer back) before the reload - run 3 reloaded mid-save
  await expect(page.getByText('Start timer').filter({ visible: true }).first()).toBeVisible({ timeout: 15_000 });

  // reload with the API still cut (see the honesty note): nothing can drain
  // harness (W6-E1, disclosed): the web keystore is memory only, so a reload is a NEW launch that must sign in online; the
  // cut is narrowed from /api/** to the time POSTs (the queue still cannot drain across the reload), and the sign-in follows
  await page.route('**/api/v1/work-orders/*/time', route => route.request().method() === 'POST' ? route.abort('internetdisconnected') : route.continue());
  await context.setOffline(false);
  await page.reload();
  await signInAsync(page);
  await tapTabAsync(page, 'Sync');
  console.log(`[evidence] time POSTs before the post-reload check: ${JSON.stringify(timePosts)}`);
  // the entry is still waiting on the device after the reload - never lost, never shown as sent
  await expect(page.getByText(/waiting to send|saved on this device|not yet sent/i).filter({ visible: true }).first()).toBeVisible();
  await expect(page.getByText('All sent')).toHaveCount(0);

  // restore the API: the indicator must end at "All sent" with no tap
  await page.unroute('**/api/v1/work-orders/*/time');
  await expect(page.getByText(/All sent/).filter({ visible: true }).first()).toBeVisible({ timeout: 60_000 });
  // device-side record: the sent ledger lists the time entry
  await page.getByText('Sent entries', { exact: true }).filter({ visible: true }).first().click();
  await expect(page.getByText(/time/i).filter({ visible: true }).first()).toBeVisible();
  expect(woUrl).toMatch(/\/wo\/[0-9a-f-]{36}$/);
});
