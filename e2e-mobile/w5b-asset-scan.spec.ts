// Run 8 WIRING ROUND W5b (QA Engineer, tests first, RED): MOB-12-AC1 + K8-89 (3) - the Asset screen and Scan, LIVE on the
// REAL screens (taps only after sign-in, K8-87). Audit item 12: "There is no camera on the scan screen and no asset screen
// to open." Today the detail's asset line is plain text and Scan of an asset code answers "Asset AST-... found. Open it from
// its work order." (scan.tsx) - nothing opens.
//   W5b-1a K8-89 (3): My day -> the order carrying AST-000005 -> TAP the detail's asset line -> scr-mob-asset (h1
//          "AST-000005", "Details", "Air handling unit 1", history or "Not available offline") -> Back -> the detail.
//   W5b-1b MOB-12-AC1: the asset downloaded with the order; OFFLINE, tab "Scan" -> type AST-000005 -> "Look up" -> the Asset
//          screen opens from the LOCAL index (no network: the context is offline) with the asset's name.
// The camera view itself is w5b-scan-camera.spec.ts (fake camera); a real phone camera stays device-owed.
import { expect, test } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { TechEmail, adminAsync, ensureEnrolledAsync, mobileSignInAsync, revokeWebInstallsAsync, userIdAsync } from './support-w1';
import { expectDetailAsync, expectMyDayAsync, heading, openOrderFromMyDayAsync, retireOrderAsync, tapBackAsync, tapTabAsync, vis } from './support-w2';
import { AssetCode, seededAssetAsync, w4bOrderAsync } from './support-w4b';
import { assetLine, expectAssetScreenAsync } from './support-w5b';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

const AssetName = 'Air handling unit 1'; // the seeded AST-000005 (synthetic seed)

test('W5b-1a K8-89 (3): the detail\'s asset line opens the Asset screen; Back returns to the order', async ({ page, browser }) => {
  test.setTimeout(300_000);
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  const asset = await seededAssetAsync(admin.api);
  const order = await w4bOrderAsync(admin.api, [techId], `W5b asset line ${Date.now()}`, { assetId: asset.id, locationId: asset.locationId });
  try {
    await revokeWebInstallsAsync(admin.api, [techId]);
    await mobileSignInAsync(page, TechEmail);
    await expectMyDayAsync(page);
    await openOrderFromMyDayAsync(page, order.number);
    await expect(vis(page.getByText(new RegExp(`\\b${AssetName}\\b`))), `precondition: the detail shows the downloaded asset (${AssetName})`).toBeVisible({ timeout: 30_000 });

    // scr-mob-wo-detail: the asset line reads "<code> <name>" ("AST-000142 Transfer pump 2"); today it is the name only, as text
    const line = assetLine(page, `${AssetCode} ${AssetName}`);
    await expect(line, `the detail's asset line "${AssetCode} ${AssetName}" (mockup words) is a tappable control (K8-89 (3))`).toBeVisible({ timeout: 10_000 });
    await line.click();
    await expectAssetScreenAsync(page, AssetCode, AssetName);
    await tapBackAsync(page);
    await expectDetailAsync(page, order.number);
  } finally {
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});

test('W5b-1b MOB-12-AC1: offline, Scan resolves a typed AST-000005 from the local index to the Asset screen', async ({ page, context, browser }) => {
  test.setTimeout(300_000);
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  const asset = await seededAssetAsync(admin.api);
  const order = await w4bOrderAsync(admin.api, [techId], `W5b scan ${Date.now()}`, { assetId: asset.id, locationId: asset.locationId });
  const apiCalls: string[] = [];
  try {
    await revokeWebInstallsAsync(admin.api, [techId]);
    await mobileSignInAsync(page, TechEmail);
    await expectMyDayAsync(page);
    // the order carrying the asset is downloaded (K8-67 2): its detail shows the asset line
    await openOrderFromMyDayAsync(page, order.number);
    await expect(vis(page.getByText(new RegExp(`\\b${AssetName}\\b`))), 'precondition: the asset is downloaded with the order').toBeVisible({ timeout: 30_000 });

    // ONLINE first visit of Scan (the web export loads a route's code on first visit), then OFFLINE
    await tapBackAsync(page);
    await expectMyDayAsync(page);
    await tapTabAsync(page, 'Scan');
    await expect(heading(page, /^Scan\b/), 'scr-mob-scan h1 "Scan"').toBeVisible({ timeout: 20_000 });
    await context.setOffline(true);
    page.on('request', r => { if (new URL(r.url()).pathname.startsWith('/api/')) apiCalls.push(r.url()); });

    await expect.soft(vis(page.getByText('Or type the code', { exact: true })), 'scr-mob-scan label "Or type the code" (today "Type the code below.")').toBeVisible();
    await vis(page.getByTestId('ww-scan-code')).fill(AssetCode);
    await vis(page.getByRole('button', { name: 'Look up', exact: true })).click();
    await expectAssetScreenAsync(page, AssetCode, AssetName);
    expect(apiCalls.filter(u => /\/assets|\/scan|\/lookup/i.test(u)), 'resolved from the LOCAL index - no lookup call').toEqual([]);
  } finally {
    await context.setOffline(false).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});
