// Run 8 EVIDENCE ROUND W6-E1 (QA Engineer, K8-107): Scan (MOB-12) AC2-AC4, LIVE on the REAL screens, OFFLINE.
// The browser runs Chromium's FAKE camera device but the camera permission is REFUSED (no grant, no fake-UI auto-accept):
// that is MOB-12-AC3's "camera permission denied". The typed field is the path every payload takes on the web target (a
// scanned label calls the same lookUp, scan.tsx scanned() -> lookUp); real label decoding on a phone stays DEVICE-OWED.
//   E1-06 MOB-12-AC3: camera refused -> "Camera is off" + the typed field; a typed downloaded code opens the Asset screen.
//   E1-07 MOB-12-AC2: "https://evil.example/x", 5 000 characters, "wrenchwell://wo/not-a-uuid" -> each answers "Not a Wrenchwell
//         label. Type the code or pick from the list", nothing opens or navigates, no request leaves for another host.
//         (The 2048-character cut before matching is the parser's, Jest scan/parse - not visible on a screen.)
//   E1-08 MOB-12-AC4: a well-formed asset code not downloaded, offline -> "Not downloaded. Connect to look it up or pick from
//         your list", nothing created (no request, nothing queued).
import { expect, test, type Page } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { expectMyDayAsync, heading, retireOrderAsync, tapTabAsync, vis } from './support-w2';
import { AssetCode, seededAssetAsync, w4bOrderAsync } from './support-w4b';
import { expectAssetScreenAsync } from './support-w5b';
import { setUpAsync, techOnMyDayAsync, tabAsync } from './support-w6e1';

test.use({ launchOptions: { args: ['--use-fake-device-for-media-stream'] }, permissions: [] });
test.beforeEach(async () => { await skipUnlessServedAsync(); });

const NotALabel = 'Not a Wrenchwell label. Type the code or pick from the list';
const NotDownloaded = 'Not downloaded. Connect to look it up or pick from your list';

async function lookUpAsync(page: Page, raw: string): Promise<void> {
  const field = vis(page.getByTestId('ww-scan-code'));
  await field.fill(raw);
  await vis(page.getByRole('button', { name: 'Look up', exact: true })).click();
}

test('E1-06..08 MOB-12-AC2/AC3/AC4: camera refused, typed fallback, hostile payloads and an unknown code - offline', async ({ page, context, browser }) => {
  test.setTimeout(300_000);
  const { admin, techId } = await setUpAsync(browser);
  const asset = await seededAssetAsync(admin.api);
  const order = await w4bOrderAsync(admin.api, [techId], `W6E1 scan ${Date.now()}`, { assetId: asset.id, locationId: asset.locationId });
  const requests: { url: string; method: string }[] = [];
  try {
    await techOnMyDayAsync(page);
    await tabAsync(page, 'Sync');
    await vis(page.getByText('Sync now', { exact: true })).click();
    await page.waitForTimeout(8_000);
    await tabAsync(page, 'Scan');
    await expect(heading(page, /^Scan\b/)).toBeVisible({ timeout: 20_000 });
    await context.setOffline(true);
    page.on('request', r => requests.push({ url: r.url(), method: r.method() }));

    // AC3: the camera is refused - said in words, the typed field is there
    await expect(vis(page.getByText('Camera is off', { exact: true })), 'MOB-12-AC3: "Camera is off"').toBeVisible({ timeout: 20_000 });
    await expect(vis(page.getByText('Allow the camera in your phone settings to scan. You can type the code now.', { exact: true }))).toBeVisible();
    await expect(page.locator('video').filter({ visible: true }), 'no camera view while refused').toHaveCount(0);
    await expect(vis(page.getByTestId('ww-scan-code')), 'the typed code field').toBeVisible();

    // AC2: hostile payloads, none obeyed
    const scanUrl = page.url();
    for (const raw of ['https://evil.example/x', 'A'.repeat(5_000), 'wrenchwell://wo/not-a-uuid']) {
      await lookUpAsync(page, raw);
      await expect(vis(page.getByText(NotALabel, { exact: true })), `MOB-12-AC2: "${raw.slice(0, 30)}" answers the pinned wording`).toBeVisible({ timeout: 10_000 });
      expect(page.url(), 'nothing navigated').toBe(scanUrl);
      await expect(heading(page, /^Scan\b/)).toBeVisible();
    }
    expect(requests.filter(r => !r.url.startsWith('http://127.0.0.1:8082') && !r.url.startsWith('data:') && !r.url.startsWith('blob:')),
      'no request to another host').toEqual([]);

    // AC4: a well-formed asset code not downloaded -> the pinned wording, nothing created
    const before = requests.length;
    await lookUpAsync(page, 'AST-999998');
    await expect(vis(page.getByText(NotDownloaded, { exact: true })), 'MOB-12-AC4 wording').toBeVisible({ timeout: 10_000 });
    expect(page.url()).toBe(scanUrl);
    expect(requests.slice(before).filter(r => r.method !== 'GET'), 'nothing created (no write request)').toEqual([]);
    await context.setOffline(false);
    await tabAsync(page, 'Sync');
    await expect(page.getByText(/^(request|work order|other) - /).filter({ visible: true }), 'nothing queued by the look-up').toHaveCount(0);

    // AC3 (same result path; online - AC3 is about the refused camera, the offline asset scan is W5b-1b): the typed downloaded code opens the Asset screen
    await tabAsync(page, 'Scan');
    await lookUpAsync(page, AssetCode);
    await expectAssetScreenAsync(page, AssetCode, asset.name);
  } finally {
    await context.setOffline(false).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
  void expectMyDayAsync;
});
