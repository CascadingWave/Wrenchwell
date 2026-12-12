// Run 8 WIRING ROUND W5b (QA Engineer, tests first, RED): scr-mob-request-new on the REAL screens (taps only after sign-in).
//   W5b-4 K8-99 ruling (2): a request saved OFFLINE reads the mockup's words exactly - scr-mob-request-new s3 "Created
//          offline": "Saved as Draft A7F3" (today: "Draft A7F3 (number assigned when sent)").
//   W5b-7 K8-100: a request photo whose REQUEST op the server REFUSES stays on the device, HELD, with the server's reason, in
//          the Upload queue (scr-mob-camera s4) - never deleted, never sent. The refusal is the REAL server's: the harness
//          rewrites the request's assetId in transit to an id no asset has (as w3b-request-photos cuts a response), and
//          the server answers 422 "Choose an asset from the list." (RequestService). Today the photo waits behind a parent
//          op that will never apply: "Waiting for connection" for ever, with no reason.
//   The way to the request's photos after the refusal (no mockup shows it): Sync -> the rejected request row ->
//   scr-mob-rejected -> a tappable "Upload queue" (the scr-mob-camera s4 title) -> the card reads "Held" + the reason.
//   RULING ASKED: that entry point.
import { expect, test, type Page } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { TechEmail, adminAsync, ensureEnrolledAsync, mobileSignInAsync, revokeWebInstallsAsync, userIdAsync } from './support-w1';
import { expectMyDayAsync, heading, retireOrderAsync, tapAsync, tapTabAsync, vis } from './support-w2';
import { syntheticImageAsync } from './support-w3';
import { AssetCode, seededAssetAsync, w4bOrderAsync } from './support-w4b';
import { uuidV7 } from './support-w5b';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

/** Tab "New" -> Request mode -> the downloaded asset + a description (the form, not yet saved). */
async function fillRequestAsync(page: Page, description: string): Promise<void> {
  await tapTabAsync(page, 'New');
  await expect(heading(page, /^New\b/), 'scr-mob-request-new heading "New"').toBeVisible({ timeout: 20_000 });
  const requestMode = vis(page.getByRole('button', { name: 'Request', exact: true }));
  if (await requestMode.isVisible().catch(() => false)) await requestMode.click();
  await vis(page.getByTestId('ww-request-asset')).fill(AssetCode);
  await expect(vis(page.getByText(new RegExp(`${AssetCode}\\b.*Air handling unit 1`))), 'the asset resolves from the LOCAL index').toBeVisible({ timeout: 20_000 });
  await vis(page.getByTestId('ww-request-description')).fill(description);
}

test('W5b-4 K8-99 (2): an offline request reads "Saved as Draft XXXX" (scr-mob-request-new "Created offline")', async ({ page, context, browser }) => {
  test.setTimeout(300_000);
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  const asset = await seededAssetAsync(admin.api);
  const order = await w4bOrderAsync(admin.api, [techId], `W5b draft words ${Date.now()}`, { assetId: asset.id, locationId: asset.locationId });
  try {
    await revokeWebInstallsAsync(admin.api, [techId]);
    await mobileSignInAsync(page, TechEmail);
    await expectMyDayAsync(page);
    await expect(vis(page.getByTestId('ww-myday-row').filter({ hasText: order.number })), 'the order carrying the asset is downloaded').toBeVisible({ timeout: 60_000 });
    await fillRequestAsync(page, `W5b draft words ${Date.now()} (synthetic)`);
    await context.setOffline(true);
    await vis(page.getByRole('button', { name: 'Save', exact: true })).click();
    await expect(vis(page.getByText(/\bDraft [A-Z0-9]{4}\b/)), 'precondition: the request is saved with a provisional label').toBeVisible({ timeout: 20_000 });
    await expect(vis(page.getByText(/^Saved as Draft [A-Z0-9]{4}$/)), 'the mockup words exactly: "Saved as Draft A7F3"').toBeVisible({ timeout: 5_000 });
  } finally {
    await context.setOffline(false).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});

test('W5b-7 K8-100: a photo of a request the server refuses is HELD on the device with the reason in the Upload queue - never deleted, never sent', async ({ page, context, browser }) => {
  test.setTimeout(420_000);
  const image = await syntheticImageAsync(browser, { width: 1200, height: 900, fill: '#556b2f' });
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  const asset = await seededAssetAsync(admin.api);
  const order = await w4bOrderAsync(admin.api, [techId], `W5b held photo ${Date.now()}`, { assetId: asset.id, locationId: asset.locationId });
  const description = `W5b refused request ${Date.now()} (synthetic)`;
  const answers: number[] = [];
  let photoPosts = 0;
  // the REAL server refuses it: the assetId is rewritten in transit to an id no asset has (422 "Choose an asset from the list.")
  await page.route('**/api/v1/requests', async r => {
    const body = r.request().method() === 'POST' ? (r.request().postDataJSON() as Record<string, unknown> | null) : null;
    if (body?.['description'] !== description) { await r.continue(); return; }
    const resp = await r.fetch({ postData: JSON.stringify({ ...body, assetId: uuidV7() }) });
    answers.push(resp.status());
    await r.fulfill({ response: resp });
  });
  page.on('request', req => { if (req.method() === 'POST' && /\/api\/v1\/requests\/[^/]+\/attachments$/.test(new URL(req.url()).pathname)) photoPosts += 1; });
  try {
    await revokeWebInstallsAsync(admin.api, [techId]);
    await mobileSignInAsync(page, TechEmail);
    await expectMyDayAsync(page);
    await expect(vis(page.getByTestId('ww-myday-row').filter({ hasText: order.number })), 'the order carrying the asset is downloaded').toBeVisible({ timeout: 60_000 });
    await tapTabAsync(page, 'Sync'); // warm the Sync route online
    await expect(vis(page.getByText('Sync now'))).toBeVisible({ timeout: 20_000 });
    await fillRequestAsync(page, description);
    const add = vis(page.getByRole('button', { name: 'Add photo', exact: true }));
    const chooser = page.waitForEvent('filechooser', { timeout: 10_000 });
    await add.click();
    const library = vis(page.getByRole('button', { name: 'From library', exact: true }));
    if (await library.isVisible({ timeout: 1_500 }).catch(() => false)) await library.click();
    await (await chooser).setFiles({ name: 'synthetic-held.jpg', mimeType: 'image/jpeg', buffer: image });
    await expect(vis(page.getByText(/^1 photo\b/)), 'precondition: the form reads "1 photo"').toBeVisible({ timeout: 30_000 });
    await context.setOffline(true);
    await vis(page.getByRole('button', { name: 'Save', exact: true })).click();
    await expect(vis(page.getByText(/\bDraft [A-Z0-9]{4}\b/)), 'precondition: saved on the device').toBeVisible({ timeout: 20_000 });

    // ONLINE: the request op is sent and the server REFUSES it
    await context.setOffline(false);
    await tapTabAsync(page, 'Sync');
    await expect(heading(page, /^Sync\b/)).toBeVisible({ timeout: 20_000 });
    await expect.poll(async () => { await vis(page.getByText('Sync now', { exact: true })).click({ timeout: 5_000 }).catch(() => undefined); return answers; },
      { timeout: 90_000, intervals: [5_000], message: 'precondition: the request reaches the server and is refused 422' }).toContain(422);
    const row = vis(page.locator('[data-testid^="ww-op-"]').filter({ hasText: /rejected/i }));
    await expect(row, 'precondition: the Sync screen lists the request as rejected').toBeVisible({ timeout: 60_000 });

    // the request's photo: HELD with the server's reason in the Upload queue (scr-mob-camera s4)
    await row.click();
    await expect(vis(page.getByRole('heading', { name: /^Rejected\b/ })), 'precondition: scr-mob-rejected is open').toBeVisible({ timeout: 20_000 });
    await tapAsync(page, 'Upload queue', 'scr-mob-rejected offers the request\'s photos: "Upload queue" (ruling asked on this entry point)');
    await expect(heading(page, /^Upload queue\b/), 'scr-mob-camera s4 "Upload queue"').toBeVisible({ timeout: 20_000 });
    const onScreen = () => page.locator('body').ariaSnapshot();
    await expect.poll(onScreen, { timeout: 20_000, message: 'the photo card reads "Held" (kept on the device)' }).toMatch(/\bHeld\b/);
    await expect.poll(onScreen, { message: 'the photo card gives the server\'s reason for the request' }).toContain('Choose an asset from the list.');
    expect(await onScreen(), 'never "Waiting for connection" for a photo whose request was refused').not.toContain('Waiting for connection');

    // a further sync pass: still held, still on the device, never sent
    await tapTabAsync(page, 'Sync');
    await vis(page.getByText('Sync now', { exact: true })).click().catch(() => undefined);
    await page.waitForTimeout(5_000);
    expect(photoPosts, 'the held photo is never sent').toBe(0);
  } finally {
    await page.unroute('**/api/v1/requests').catch(() => undefined);
    await context.setOffline(false).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});
