// Run 8 WIRING ROUND W3 (QA Engineer, tests first, RED): PHOTOS through the REAL screens, by taps only after sign-in
// (K8-85 item 3; audit: camera.tsx renders text only, nothing posts to /work-orders/{id}/attachments, the upload queue
// holds no bytes, markup flatten() draws nothing, wo/[id].tsx pushes ?recordId= but camera.tsx reads id).
//   W3-1 MOB-11-AC1/AC3 + MR8-10: My day -> order -> Photos -> two synthetic photos "From library" (one 4032x3024 noisy
//        JPEG, one small PNG) -> 2 thumbnails -> online they upload: the server lists 2 photos, each POST carried a
//        clientFileId the server recognises on a repeat (same attachment, Idempotent-Replayed), and the big one is stored
//        at <= 1600 px on the long edge and <= 1.5 MB (the server never re-encodes, so this is the device's compression).
//   W3-2 MOB-24-R8-AC3 / MOB-11-AC2: offline, two photos are queued ("2 waiting"); the closeout is sent anyway ("Saved on
//        this device"); back online with uploads still failing the closeout APPLIES on the server while it lists 0 photos;
//        once uploads get through ("Retry" on the Upload queue) the server lists both and the screen says "2 uploaded".
//   W3-3 MOB-11-AC1 (negative): 10 photos are accepted, the 11th is refused with "Up to 10 photos per record".
//   W3-4 MOB-11-AC4: a thumbnail opens Mark up; an arrow and a pen stroke in red and the label "Crack here"; Save; the
//        photo the SERVER stores has the red marks burned into its pixels (decoded in a scratch page; the base is flat grey).
// The camera shutter ("Take photo") is w3-photos-camera.spec.ts (fake camera); EXIF-at-rest and native capture stay owed
// device checks. All images are synthetic canvases - never a real person's photo.
import { expect, test } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { TechEmail, adminAsync, ensureEnrolledAsync, mobileSignInAsync, revokeWebInstallsAsync, userIdAsync } from './support-w1';
import { expectDetailAsync, expectMyDayAsync, heading, myDayOrderAsync, retireOrderAsync, tapAsync, tapBackAsync, vis } from './support-w2';
import {
  addFromLibraryAsync, attachmentBytesAsync, attachmentsAsync, expectPhotosAsync, imageSize, markupRedPixelsAsync, openPhotosFromMyDayAsync,
  photosSummary, replayAsync, supervisorStartsAsync, syntheticImageAsync, thumbs, watchUploads,
} from './support-w3';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

const Uuid7 = /^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;

test('W3-1 MOB-11-AC1/AC3: two photos added on Photos upload; the server lists both, recognises each client file id, and the big one is <= 1600 px / 1.5 MB', async ({ page, browser }) => {
  test.setTimeout(360_000);
  const big = await syntheticImageAsync(browser, { width: 4032, height: 3024, noise: true, quality: 0.92 });
  expect(big.length, 'precondition: the synthetic camera photo is over 1.5 MB before compression').toBeGreaterThan(1_572_864);
  const small = await syntheticImageAsync(browser, { width: 320, height: 240, type: 'image/png', fill: '#3a6ea5' });
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  const order = await myDayOrderAsync(admin.api, [techId], `W3 photos online ${Date.now()}`);
  try {
    await revokeWebInstallsAsync(admin.api, [techId]);
    const uploads = watchUploads(page, order.id);
    await mobileSignInAsync(page, TechEmail);
    await expectMyDayAsync(page);
    await openPhotosFromMyDayAsync(page, order.number);

    await addFromLibraryAsync(page, { name: 'synthetic-big.jpg', mimeType: 'image/jpeg', buffer: big });
    await addFromLibraryAsync(page, { name: 'synthetic-small.png', mimeType: 'image/png', buffer: small });
    await expect(thumbs(page), 'one thumbnail per photo (mockup mm-photo)').toHaveCount(2, { timeout: 30_000 });
    await expect(photosSummary(page, '2 photos')).toBeVisible();

    // online: they upload in the background - API truth first, then the screen
    await expect.poll(async () => (await attachmentsAsync(admin.api, order.id)).length,
      { timeout: 120_000, message: 'the server lists the 2 photos (POST /work-orders/{id}/attachments from the phone)' }).toBe(2);
    await expect(photosSummary(page, '2 uploaded'), 'scr-mob-camera chip "2 uploaded"').toBeVisible({ timeout: 30_000 });
    const listed = await attachmentsAsync(admin.api, order.id);
    expect(listed.every(a => a.photo), JSON.stringify(listed)).toBe(true);

    const ok = uploads.filter(u => u.status === 201 || u.status === 200);
    expect(ok.length, `phone attachment POSTs: ${JSON.stringify(uploads)}`).toBeGreaterThanOrEqual(2);
    const cids = [...new Set(ok.map(u => u.clientFileId))];
    expect(cids.every(c => c !== null && Uuid7.test(c)), `each upload carries a UUID v7 clientFileId: ${JSON.stringify(uploads)}`).toBe(true);
    expect(cids).toHaveLength(2);
    for (const cid of cids as string[]) {
      const again = await replayAsync(admin.ctx, order.id, cid, small);
      expect(again.status, `a repeat of clientFileId ${cid} is recognised (MR8-10), not a second file`).toBe(200);
      expect(again.replayed).toBe('true');
      expect(listed.map(a => a.id)).toContain(again.id);
    }
    expect(await attachmentsAsync(admin.api, order.id)).toHaveLength(2);

    // MOB-11-AC1 compression: the JPEG the server holds (metadata stripped, never re-encoded) is the device's output
    const jpeg = listed.filter(a => a.contentType === 'image/jpeg');
    expect(jpeg.length, `the 4032x3024 photo is stored as a JPEG (quality 0.7 plan): ${JSON.stringify(listed)}`).toBeGreaterThanOrEqual(1);
    const sizes = await Promise.all(jpeg.map(async a => ({ a, dim: imageSize(await attachmentBytesAsync(admin.ctx, order.id, a.id)) })));
    const largest = sizes.sort((x, y) => (y.dim?.width ?? 0) * (y.dim?.height ?? 0) - (x.dim?.width ?? 0) * (x.dim?.height ?? 0))[0];
    expect(largest.dim, 'the stored JPEG parses').not.toBeNull();
    expect(Math.max(largest.dim!.width, largest.dim!.height), 'long edge <= 1600 px (R8-35)').toBeLessThanOrEqual(1600);
    expect(Math.max(largest.dim!.width, largest.dim!.height), 'compressed, never upscaled, from 4032 px: long edge exactly 1600').toBe(1600);
    expect(largest.a.sizeBytes, 'at most 1.5 MB (R8-35)').toBeLessThanOrEqual(1_572_864);
  } finally {
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});

test('W3-2 MOB-24-R8-AC3: photos queued offline never hold the closeout - it applies first, the photos finish later', async ({ page, context, browser }) => {
  test.setTimeout(420_000);
  const a = await syntheticImageAsync(browser, { width: 800, height: 600, fill: '#556b2f' });
  const b = await syntheticImageAsync(browser, { width: 600, height: 800, fill: '#8b4513' });
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  const order = await myDayOrderAsync(admin.api, [techId], `W3 photos offline ${Date.now()}`);
  try {
    await supervisorStartsAsync(admin.api, order.id);
    await revokeWebInstallsAsync(admin.api, [techId]);
    await mobileSignInAsync(page, TechEmail);
    await expectMyDayAsync(page);
    // warm, ONLINE and by taps: Close out and Sync load their code on first visit on the web target (W1 finding)
    await openPhotosFromMyDayAsync(page, order.number);
    await tapBackAsync(page);
    await expectDetailAsync(page, order.number);
    await tapAsync(page, 'Close out', 'scr-mob-wo-detail bottom bar "Close out"');
    await expect(heading(page, /^Close out\b/)).toBeVisible({ timeout: 20_000 });
    await tapBackAsync(page);
    await tapAsync(page, 'Photos', 'scr-mob-wo-detail row "Photos"');
    await expectPhotosAsync(page, order.number);

    await context.setOffline(true);
    await addFromLibraryAsync(page, { name: 'synthetic-a.jpg', mimeType: 'image/jpeg', buffer: a });
    await addFromLibraryAsync(page, { name: 'synthetic-b.jpg', mimeType: 'image/jpeg', buffer: b });
    await expect(thumbs(page)).toHaveCount(2, { timeout: 30_000 });
    await expect(photosSummary(page, '2 waiting'), 'scr-mob-camera chip "2 waiting" while offline').toBeVisible();

    await tapBackAsync(page);
    await tapAsync(page, 'Close out', 'scr-mob-wo-detail bottom bar "Close out"');
    await vis(page.getByText('Use usual result', { exact: true })).click();
    await vis(page.getByText('Send', { exact: true })).click();
    await expect(vis(page.getByText(/Saved on this device/)), 'the closeout is queued without waiting for the 2 photos').toBeVisible({ timeout: 20_000 });

    // back on Photos (Back stack: Close out -> detail -> Photos), still offline: the photos are still waiting
    await tapBackAsync(page);
    await expectDetailAsync(page, order.number);
    await tapAsync(page, 'Photos', 'scr-mob-wo-detail row "Photos"');
    await expectPhotosAsync(page, order.number);
    await expect(photosSummary(page, '2 waiting')).toBeVisible();

    // back online, but every photo upload FAILS for now: the closeout must still apply on the server
    await page.route(`**/api/v1/work-orders/${order.id}/attachments`, r => (r.request().method() === 'POST' ? r.abort('connectionreset') : r.continue()));
    await context.setOffline(false);
    await tapAsync(page, 'Details', 'the sync strip "Details" (K8-89) -> Sync');
    await expect(heading(page, /^Sync\b/)).toBeVisible({ timeout: 20_000 });
    await vis(page.getByText('Sync now', { exact: true })).click();
    await expect.poll(async () => (await admin.api<{ status: string }>('GET', `/api/v1/work-orders/${order.id}`)).body.status,
      { timeout: 90_000, message: 'the closeout op applied on the server (status left in_progress)' }).toMatch(/^(completed|closed)$/);
    expect(await attachmentsAsync(admin.api, order.id), 'the closeout applied while no photo had reached the server').toHaveLength(0);

    // the photos finish later: uploads get through, "Retry" on the Upload queue (mockup s4) sends them now
    await page.unroute(`**/api/v1/work-orders/${order.id}/attachments`);
    await tapBackAsync(page);
    await expectPhotosAsync(page, order.number);
    await tapAsync(page, 'Upload queue', 'scr-mob-camera "Upload queue"');
    await expect(heading(page, /^Upload queue\b/)).toBeVisible({ timeout: 20_000 });
    for (const retry of await page.getByRole('button', { name: 'Retry', exact: true }).filter({ visible: true }).all()) await retry.click();
    await expect.poll(async () => (await attachmentsAsync(admin.api, order.id)).length,
      { timeout: 150_000, message: 'both queued photos reach the server after the closeout' }).toBe(2);
    await tapBackAsync(page);
    await expect(photosSummary(page, '2 uploaded')).toBeVisible({ timeout: 30_000 });
  } finally {
    await page.unroute(`**/api/v1/work-orders/${order.id}/attachments`).catch(() => undefined);
    await context.setOffline(false).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});

test('W3-3 MOB-11-AC1 (negative): the 11th photo on one record is refused with "Up to 10 photos per record"', async ({ page, context, browser }) => {
  test.setTimeout(360_000);
  const img = await syntheticImageAsync(browser, { width: 200, height: 150, fill: '#4682b4' });
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  const order = await myDayOrderAsync(admin.api, [techId], `W3 photos cap ${Date.now()}`);
  try {
    await revokeWebInstallsAsync(admin.api, [techId]);
    await mobileSignInAsync(page, TechEmail);
    await expectMyDayAsync(page);
    await openPhotosFromMyDayAsync(page, order.number);
    await context.setOffline(true); // nothing needs to reach the server for the cap; keeps 11 uploads off the API
    for (let i = 1; i <= 10; i += 1) {
      await addFromLibraryAsync(page, { name: `synthetic-${i}.jpg`, mimeType: 'image/jpeg', buffer: img });
      await expect(thumbs(page)).toHaveCount(i, { timeout: 20_000 });
    }
    await expect(photosSummary(page, '10 photos')).toBeVisible();
    // the 11th: refused with the exact wording, and nothing is added (whether or not the chooser opens)
    const chooser = page.waitForEvent('filechooser', { timeout: 5_000 }).catch(() => null);
    await vis(page.getByRole('button', { name: 'From library', exact: true })).click();
    const fc = await chooser;
    if (fc !== null) await fc.setFiles({ name: 'synthetic-11.jpg', mimeType: 'image/jpeg', buffer: img });
    await expect(vis(page.getByText('Up to 10 photos per record', { exact: true }))).toBeVisible({ timeout: 10_000 });
    await expect(thumbs(page)).toHaveCount(10);
  } finally {
    await context.setOffline(false).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});

test('W3-4 MOB-11-AC4: a marked-up photo (arrow, pen, "Crack here") reaches the server with the marks burned into its pixels', async ({ page, browser }) => {
  test.setTimeout(360_000);
  const grey = await syntheticImageAsync(browser, { width: 1200, height: 900, fill: '#808080' });
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  const order = await myDayOrderAsync(admin.api, [techId], `W3 photos markup ${Date.now()}`);
  try {
    await revokeWebInstallsAsync(admin.api, [techId]);
    await mobileSignInAsync(page, TechEmail);
    await expectMyDayAsync(page);
    await openPhotosFromMyDayAsync(page, order.number);
    // block uploads until the markup is saved, so the server can only ever hold the flattened photo
    await page.route(`**/api/v1/work-orders/${order.id}/attachments`, r => (r.request().method() === 'POST' ? r.abort('connectionreset') : r.continue()));
    await addFromLibraryAsync(page, { name: 'synthetic-grey.jpg', mimeType: 'image/jpeg', buffer: grey });
    await expect(thumbs(page)).toHaveCount(1, { timeout: 30_000 });

    await thumbs(page).first().click(); // K8-89 (5): a thumbnail opens Mark up
    await expect(heading(page, new RegExp(`^Mark up\\b.*\\b${order.number}\\b`)), 'scr-mob-markup heading "Mark up" + order').toBeVisible({ timeout: 20_000 });
    const canvas = vis(page.getByTestId('ww-markup-canvas'));
    await expect(canvas).toBeVisible();
    const box = (await canvas.boundingBox())!;
    const drag = async (x0: number, y0: number, x1: number, y1: number) => {
      await page.mouse.move(box.x + box.width * x0, box.y + box.height * y0);
      await page.mouse.down();
      for (let s = 1; s <= 12; s += 1) await page.mouse.move(box.x + box.width * (x0 + ((x1 - x0) * s) / 12), box.y + box.height * (y0 + ((y1 - y0) * s) / 12));
      await page.mouse.up();
    };
    await tapAsync(page, 'Arrow', 'scr-mob-markup tool "Arrow"');
    await drag(0.2, 0.2, 0.7, 0.6);
    await tapAsync(page, 'Pen', 'scr-mob-markup tool "Pen"');
    await drag(0.1, 0.8, 0.9, 0.8);
    await tapAsync(page, 'Text', 'scr-mob-markup tool "Text"');
    await vis(page.getByTestId('ww-markup-label')).fill('Crack here');
    await tapAsync(page, 'Save', 'scr-mob-markup "Save"');
    await expectPhotosAsync(page, order.number);
    await expect(thumbs(page)).toHaveCount(1);

    await page.unroute(`**/api/v1/work-orders/${order.id}/attachments`);
    await tapAsync(page, 'Upload queue', 'scr-mob-camera "Upload queue"');
    for (const retry of await page.getByRole('button', { name: 'Retry', exact: true }).filter({ visible: true }).all()) await retry.click();
    await expect.poll(async () => (await attachmentsAsync(admin.api, order.id)).length, { timeout: 150_000 }).toBe(1);
    const [att] = await attachmentsAsync(admin.api, order.id);
    const bytes = await attachmentBytesAsync(admin.ctx, order.id, att.id);
    const px = await markupRedPixelsAsync(browser, bytes, att.contentType);
    // the base is flat grey: any markup red in the STORED image was burned in on the device (never a layer list)
    expect(px.red, `red markup pixels in the stored ${att.contentType} (${px.total} px)`).toBeGreaterThan(200);
  } finally {
    await page.unroute(`**/api/v1/work-orders/${order.id}/attachments`).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});
