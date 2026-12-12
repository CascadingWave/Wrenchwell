// Run 8 WIRING ROUND W3 (QA Engineer, tests first, RED): the CAMERA path of scr-mob-camera on the web target, with
// Chromium's FAKE camera (--use-fake-device-for-media-stream: a synthetic test pattern, no real camera, no person).
// Photos -> "Take photo" -> the Capture state (h1 "Take photo", camera view) -> the shutter "Take photo" twice -> "Done"
// -> back on Photos with 2 thumbnails -> online the server lists 2 photos. This proves the expo-camera web wiring only;
// a real phone camera (native CameraView, permission strings, EXIF at rest) stays an OWED device check (Gate 5).
// Whether this fake-camera spec counts for MOB-11 capture is a ruling (see the W3 QA report).
import { expect, test } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { TechEmail, adminAsync, ensureEnrolledAsync, mobileSignInAsync, revokeWebInstallsAsync, userIdAsync } from './support-w1';
import { expectMyDayAsync, heading, myDayOrderAsync, retireOrderAsync, tapAsync, vis } from './support-w2';
import { attachmentsAsync, expectPhotosAsync, openPhotosFromMyDayAsync, thumbs } from './support-w3';

test.use({
  launchOptions: { args: ['--use-fake-ui-for-media-stream', '--use-fake-device-for-media-stream'] },
  permissions: ['camera'],
});

test.beforeEach(async () => { await skipUnlessServedAsync(); });

test('W3-5 MOB-11 capture (web, fake camera): "Take photo" twice then "Done" adds 2 photos that upload', async ({ page, browser }) => {
  test.setTimeout(300_000);
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  const order = await myDayOrderAsync(admin.api, [techId], `W3 photos camera ${Date.now()}`);
  try {
    await revokeWebInstallsAsync(admin.api, [techId]);
    await mobileSignInAsync(page, TechEmail);
    await expectMyDayAsync(page);
    await openPhotosFromMyDayAsync(page, order.number);

    await tapAsync(page, 'Take photo', 'scr-mob-camera bottom bar "Take photo"');
    await expect(heading(page, new RegExp(`^Take photo\\b.*\\b${order.number}\\b`)), 'scr-mob-camera Capture state heading').toBeVisible({ timeout: 20_000 });
    await expect(vis(page.locator('video')), 'the camera view shows the (fake) camera stream').toBeVisible({ timeout: 20_000 });
    const shutter = vis(page.getByRole('button', { name: 'Take photo', exact: true }));
    await shutter.click();
    await shutter.click();
    await expect(vis(page.getByText(/^2 photos taken\b/)), 'mockup hint "2 photos taken. Compressed to about ..."').toBeVisible({ timeout: 20_000 });
    await tapAsync(page, 'Done', 'Capture state "Done"');
    await expectPhotosAsync(page, order.number);
    await expect(thumbs(page)).toHaveCount(2, { timeout: 20_000 });
    await expect.poll(async () => (await attachmentsAsync(admin.api, order.id)).length, { timeout: 120_000 }).toBe(2);
  } finally {
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});
