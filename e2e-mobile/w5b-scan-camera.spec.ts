// Run 8 WIRING ROUND W5b (QA Engineer, tests first, RED): MOB-12 scan CAMERA surface on the web target with Chromium's FAKE
// camera (--use-fake-device-for-media-stream: a synthetic test pattern, no real camera, no person) - the W3-5 technique.
// scr-mob-scan s1 "Scanning": "Point the camera at a QR code or barcode" over a live camera view, with "Or type the code"
// below. Today scan.tsx renders only a caption and the typed field - no camera view at all (audit item 12).
// This proves the web wiring of the camera surface only; decoding a real label with a real phone camera (and the
// permission strings on a native build) stays an OWED device check (Gate 5).
import { expect, test } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { TechEmail, adminAsync, ensureEnrolledAsync, mobileSignInAsync, revokeWebInstallsAsync, userIdAsync } from './support-w1';
import { expectMyDayAsync, heading, tapTabAsync, vis } from './support-w2';

test.use({
  launchOptions: { args: ['--use-fake-ui-for-media-stream', '--use-fake-device-for-media-stream'] },
  permissions: ['camera'],
});

test.beforeEach(async () => { await skipUnlessServedAsync(); });

test('W5b-1c MOB-12 (web, fake camera): Scan shows the camera view "Point the camera at a QR code or barcode" with the typed fallback', async ({ page, browser }) => {
  test.setTimeout(240_000);
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  try {
    await revokeWebInstallsAsync(admin.api, [techId]);
    await mobileSignInAsync(page, TechEmail);
    await expectMyDayAsync(page);
    await tapTabAsync(page, 'Scan');
    await expect(heading(page, /^Scan\b/), 'scr-mob-scan h1 "Scan"').toBeVisible({ timeout: 20_000 });
    await expect(vis(page.getByText('Point the camera at a QR code or barcode', { exact: true })), 'scr-mob-scan s1 camera prompt').toBeVisible({ timeout: 20_000 });
    await expect(vis(page.locator('video')), 'the camera view shows the (fake) camera stream').toBeVisible({ timeout: 20_000 });
    await expect(vis(page.getByText('Or type the code', { exact: true })), 'the typed fallback is always there').toBeVisible();
    await expect(vis(page.getByTestId('ww-scan-code'))).toBeVisible();
  } finally {
    await admin.ctx.close();
  }
});
