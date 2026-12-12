// Run 8 R5a MR8-25-AC3 / MR8-22 phone e2e (QA Engineer, tests first; RED until R5 ships, SKIPPED WITH A REASON
// without the live stack - never green-faked): a DIRECT LOAD of /wo/<uuid> is answered by the static server's SPA
// fallback and routes to the work order ONLY AFTER UNLOCK - a reload drops the in-memory session, so the work order's
// content must not be visible before the PIN. An unknown path shows scr-mob-notfound's copy.
// (+native-intent is a NATIVE entry and does not run on the web target; the native allow-list is proven in Jest,
// src/domain/__tests__/deepLink.test.ts and src/screens-tests/deep-link-r5.test.tsx.)
// HARNESS FIX, W6-E1 QA (K8-107, disclosed): signInAsync now completes the real sign-in and ends on My day; every page.goto
// after sign-in (a reload = a signed-out app on the web target) is replaced by TAPS on the W2 shell; 300 s per test (TOTP
// waits); the harness order signInAsync makes is retired after each test. No product assertion was changed.
// QA EDIT (Run 8 Gate 4, K8-112 (3), K8-98 (8)): on the web target a direct load is a fresh document and the keystore is
// memory-only, so the PIN verifier and session are gone - a direct load cannot reach unlock. The first test is SKIPPED with
// that reason (DEVICE-OWED: proven on a device build, and in Jest deep-link-r5 / r5fix-a9-deeplink). The second test now
// asserts the correct web behaviour for a SIGNED-OUT unknown path: the signed-out guard sends it to sign-in, and nothing of
// scr-mob-notfound (a signed-in screen) renders. Was: it asserted the not-found copy on a signed-out cold load.
import { expect, test } from '@playwright/test';
import { retireHarnessOrdersAsync, signInAsync, skipUnlessServedAsync } from './support';


test.beforeEach(async () => { await skipUnlessServedAsync(); test.setTimeout(300_000); });
test.afterEach(async ({ page }) => { await retireHarnessOrdersAsync(page); });

const NotFoundHeading = 'That page is not available to you';

test('direct load of /wo/<uuid>: the SPA loads, nothing of the job shows before unlock, then the work order opens', async ({ page }) => {
  // Was: ran on the web target - K8-112 (3): device-owed
  test.skip(true, 'K8-112 (3): DEVICE-OWED - on the web target a direct load is a fresh document and the web keystore is memory-only, so it cannot reach unlock; proven on a device build');
  const pin = process.env['WW_MOBILE_E2E_PIN'];
  test.skip(pin === undefined, 'WW_MOBILE_E2E_PIN is not set (the runtime-validation stack exports it)');
  await signInAsync(page);
  const setup = page.getByTestId('ww-pin-setup-pin').filter({ visible: true }).first();
  if (await setup.isVisible({ timeout: 5_000 }).catch(() => false)) {
    await setup.fill(pin as string);
    await page.getByTestId('ww-pin-setup-save').click();
  }
  await page.getByTestId('ww-myday-row').filter({ visible: true }).first().click();
  await expect(page).toHaveURL(/\/wo\/[0-9a-f-]{36}$/);
  const woPath = new URL(page.url()).pathname;
  const heading = (await page.getByText(/WO-\d{6} - /).filter({ visible: true }).first().textContent()) ?? '';
  expect(heading).toMatch(/WO-\d{6}/);

  // the direct load (a fresh document: the SPA fallback answers the deep path)
  const res = await page.goto(woPath);
  expect(res?.status()).toBe(200);
  await expect(page.getByTestId('ww-unlock-pin').filter({ visible: true }).first().or(page.getByTestId('ww-password'))).toBeVisible();
  await expect(page.getByText(heading)).toHaveCount(0); // nothing from the job before unlock

  await page.getByTestId('ww-unlock-pin').filter({ visible: true }).first().fill(pin as string);
  await page.getByRole('button', { name: 'Unlock' }).click();
  await expect(page).toHaveURL(new RegExp(`${woPath}$`));
  await expect(page.getByText(heading)).toBeVisible();
});

test('a signed-out direct load of an unknown path goes to sign-in, never a signed-in screen (K8-112 (3), K8-98 (8))', async ({ page }) => {
  const res = await page.goto('/no-such-page/at-all');
  expect(res?.status()).toBe(200); // the SPA fallback, never a server 404 page
  // Was: expect(page.getByText(NotFoundHeading)).toBeVisible() + the not-found body and "Go to My day" - K8-112 (3): signed out -> sign-in
  await expect(page, 'the signed-out guard lands on sign-in').toHaveURL(/\/sign-in(\?|$)/, { timeout: 20_000 });
  await expect(page.getByTestId('ww-email').filter({ visible: true }), 'the sign-in form renders').toBeVisible();
  await expect(page.getByTestId('ww-password').filter({ visible: true })).toBeVisible();
  await expect(page.getByText(NotFoundHeading), 'no signed-in screen (scr-mob-notfound) while signed out').toHaveCount(0);
  await expect(page.getByText('Go to My day'), 'no signed-in action while signed out').toHaveCount(0);
});
