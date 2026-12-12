// Run 8 WIRING ROUND W5b (QA Engineer, tests first, RED): MOB-24-R8-AC2 "Detail only where required" - LIVE on the REAL
// screens (taps only after sign-in, K8-87). Audit item 13: "It is not built. The offline closeout can only record 'nothing
// found' (closeout.tsx:85-89, rulings K8-39/K8-41)." Today "Use usual result" on such an order shows "This closeout records a
// failure. Finish it on a connection ..." and NO Send (fail-closed) - nothing reaches the server from the phone.
//   Given a work order whose failure code the SERVER requires (type "corrective" -> closeout level breakdown -> FailureRules
//   Required; asserted from GET /work-orders/{id}/closeout failureRequired = true, not assumed), when the technician taps
//   Close out -> "Use usual result", the failure code picker appears BEFORE Send and the screen says why
//   ("This work order type requires a failure code before it closes." - domain/closeoutPlan threeTapPlan); the technician
//   picks a code for every REQUIRED kind (the server's requiredFailureKinds), taps Send ("Saved on this device"), and once
//   synced the SERVER's closeout round holds the asset failure with the picked codes (API truth as the administrator).
// Picker testIDs (no mockup of the open picker): ww-failure-<kind> rows, ww-failure-option options - see support-w5b.ts.
import { expect, test } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { TechEmail, adminAsync, ensureEnrolledAsync, mobileSignInAsync, revokeWebInstallsAsync, userIdAsync } from './support-w1';
import { expectMyDayAsync, heading, openOrderFromMyDayAsync, retireOrderAsync, tapAsync, vis } from './support-w2';
import { seededAssetAsync } from './support-w4b';
import { closeoutOf, typedOrderAsync } from './support-w5b';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

const Why = 'This work order type requires a failure code before it closes.';

test('W5b-2 MOB-24-R8-AC2: a failure-required order shows the failure code picker before Send with the reason; the picked codes reach the server', async ({ page, browser }) => {
  test.setTimeout(420_000);
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  const asset = await seededAssetAsync(admin.api);
  const order = await typedOrderAsync(admin.api, [techId], `W5b failure code ${Date.now()}`, 'corrective', asset.id, asset.locationId);
  const before = await closeoutOf(admin.api, order.id);
  expect(before.failureRequired, `precondition: the SERVER requires a failure code on this order (level ${before.level})`).toBe(true);
  expect(before.requiredFailureKinds.length, 'precondition: the server names the required failure kinds').toBeGreaterThan(0);
  try {
    await revokeWebInstallsAsync(admin.api, [techId]);
    await mobileSignInAsync(page, TechEmail);
    await expectMyDayAsync(page);
    await openOrderFromMyDayAsync(page, order.number);
    await vis(page.getByRole('button', { name: 'Close out', exact: true })).click();
    await expect(heading(page, /^Close out\b/)).toBeVisible({ timeout: 20_000 });
    await vis(page.getByRole('button', { name: 'Use usual result', exact: true })).click();

    // BEFORE Send: the why, and one picker per required kind
    await expect(vis(page.getByText(Why, { exact: true })), 'the screen says why (threeTapPlan words)').toBeVisible({ timeout: 15_000 });
    for (const kind of before.requiredFailureKinds) {
      const row = vis(page.getByTestId(`ww-failure-${kind}`));
      await expect(row, `a picker row for the required kind "${kind}" (testID ww-failure-${kind})`).toBeVisible({ timeout: 10_000 });
      await row.click();
      const option = vis(page.getByTestId('ww-failure-option'));
      await expect(option, `the server's offered ${kind} codes are listed (testID ww-failure-option)`).toBeVisible({ timeout: 10_000 });
      await option.click();
    }
    const what = vis(page.getByTestId('ww-what-was-done'));
    if (await what.isVisible().catch(() => false)) await what.fill('W5b: replaced the failed belt (synthetic)');
    await vis(page.getByRole('button', { name: 'Send', exact: true })).click();
    await expect(vis(page.getByText(/Saved on this device/)), 'the closeout is queued on the device').toBeVisible({ timeout: 15_000 });

    // online: the closeout with the picked codes reaches the server (Details -> Sync -> Sync now)
    await tapAsync(page, 'Details', 'the sync strip "Details" -> Sync');
    await expect(heading(page, /^Sync\b/)).toBeVisible({ timeout: 20_000 });
    await expect.poll(async () => {
      await vis(page.getByText('Sync now', { exact: true })).click({ timeout: 5_000 }).catch(() => undefined);
      return (await closeoutOf(admin.api, order.id)).current?.assetFailures?.length ?? 0;
    }, { timeout: 120_000, intervals: [5_000, 10_000], message: 'the server\'s closeout round holds the asset failure from the phone' }).toBeGreaterThan(0);
    const after = await closeoutOf(admin.api, order.id);
    const failure = after.current!.assetFailures![0] as Record<string, unknown>;
    const pickedKinds: Record<string, string> = { observed_failure: 'observedFailureId', cause: 'causeId', mechanism: 'mechanismId', failed_component: 'failedComponentId', how_detected: 'howDetectedId', remedy: 'remedyId' };
    for (const kind of before.requiredFailureKinds) expect(failure[pickedKinds[kind]], `the picked ${kind} code is on the server's record`).toBeTruthy();
  } finally {
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});
