// Run 8 WIRING ROUND W2 (QA, RED): the global shell, by TAPS ONLY, on the REAL screens (K8-85 item 1 / audit NAV-1:
// "_layout.tsx has no tabs or header buttons; nothing routes to /settings, /sync, /scan, /request-new").
//
// Mockup sources (labels copied exactly):
//   tab bar   - <nav class="mm-tabs" aria-label="Main"> on scr-mob-myday, -sync, -settings, -scan, -request-new,
//               -wo-list, -notifications: "My day", "Scan", "New", "Sync", "Settings"
//   sync strip- every signed-in screen: <div class="mm-sync" role="status"> "All synced, ..." + <a>Details</a> -> scr-mob-sync
//   h1s       - scr-mob-scan "Scan", scr-mob-request-new "New", scr-mob-sync "Sync", scr-mob-settings "Settings"
//   settings  - scr-mob-settings s1: buttons "Download more work", "Sign out"; cards "Offline", "Quiet hours", "Display",
//               "This device" (the "This device" card has no link/chevron in the mockup)
//
// RULING-PENDING tests are titled "[ruling]": scr-mob-settings shows NO entry point to scr-mob-download, scr-mob-device or
// scr-mob-privacy. The built settings screen already has rows "Downloads", "This device", "Privacy" (R4b, not from the
// mockup). Those tests use the built labels, which equal the target screens' mockup h1s; Owner rules whether they stand.
import { expect, test, type Page } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { TechEmail, adminAsync, ensureEnrolledAsync, mobileSignInAsync, revokeWebInstallsAsync, userIdAsync } from './support-w1';
import { expectMyDayAsync, heading, tapAsync, tapBackAsync, tapTabAsync, tabBar, tab, vis } from './support-w2';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

async function signedInAsync(page: Page, browser: import('@playwright/test').Browser): Promise<() => Promise<void>> {
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  await revokeWebInstallsAsync(admin.api, [techId]);
  await mobileSignInAsync(page, TechEmail);
  await expectMyDayAsync(page);
  return () => admin.ctx.close();
}

test('W2-5 shell: My day shows the five-item tab bar and each tab opens its screen', async ({ page, browser }) => {
  test.setTimeout(180_000);
  const close = await signedInAsync(page, browser);
  await expect(tabBar(page), 'scr-mob-myday tab bar <nav class="mm-tabs" aria-label="Main">').toBeVisible({ timeout: 10_000 });
  for (const label of ['My day', 'Scan', 'New', 'Sync', 'Settings'] as const) {
    await expect(tab(page, label), `tab "${label}"`).toBeVisible();
  }
  const hops: Array<['Scan' | 'New' | 'Sync' | 'Settings' | 'My day', RegExp]> = [
    ['Scan', /^Scan\b/], ['New', /^New\b/], ['Sync', /^Sync\b/], ['Settings', /^Settings\b/], ['My day', /^My day\b/],
  ];
  for (const [label, h] of hops) {
    await test.step(`tab ${label}`, async () => {
      await tapTabAsync(page, label);
      await expect(heading(page, h), `${label} screen heading`).toBeVisible({ timeout: 20_000 });
    });
  }
  await expectMyDayAsync(page);
  await close();
});

test('W2-6 shell: the sync strip "Details" on My day opens Sync', async ({ page, browser }) => {
  test.setTimeout(150_000);
  const close = await signedInAsync(page, browser);
  const strip = vis(page.getByTestId('ww-sync-strip'));
  await expect(strip, 'the persistent sync strip (mockup <div class="mm-sync" role="status">)').toBeVisible({ timeout: 10_000 });
  const details = strip.getByRole('link', { name: /^(Details|Review)$/ }).or(strip.getByRole('button', { name: /^(Details|Review)$/ })).first();
  await expect(details, 'the strip offers "Details" (or "Review") as a tappable control').toBeVisible();
  await details.click();
  await expect(heading(page, /^Sync\b/), 'scr-mob-sync heading "Sync"').toBeVisible({ timeout: 20_000 });
  await close();
});

test('W2-7 [ruling] Settings -> Downloads / This device / Privacy, each with Back to Settings', async ({ page, browser }) => {
  test.setTimeout(180_000);
  const close = await signedInAsync(page, browser);
  await tapTabAsync(page, 'Settings');
  await expect(heading(page, /^Settings\b/)).toBeVisible({ timeout: 20_000 });
  const children: Array<[string, RegExp]> = [['Downloads', /^Downloads\b/], ['This device', /^This device\b/], ['Privacy', /^Privacy\b/]];
  for (const [label, h] of children) {
    await test.step(`Settings -> ${label} -> Back`, async () => {
      await tapAsync(page, label, `Settings offers "${label}"`);
      await expect(heading(page, h), `${label} screen heading`).toBeVisible({ timeout: 20_000 });
      await tapBackAsync(page);
      await expect(heading(page, /^Settings\b/)).toBeVisible({ timeout: 20_000 });
    });
  }
  await close();
});

test('W2-8 shell: Settings -> "Sign out" ends on the sign-in screen', async ({ page, browser }) => {
  test.setTimeout(150_000);
  const close = await signedInAsync(page, browser);
  await tapTabAsync(page, 'Settings');
  await expect(heading(page, /^Settings\b/)).toBeVisible({ timeout: 20_000 });
  await tapAsync(page, 'Sign out', 'scr-mob-settings button "Sign out"');
  await expect(page.getByTestId('ww-sign-in'), 'scr-mob-signin after sign-out').toBeVisible({ timeout: 20_000 });
  await expect(page).toHaveURL(/\/sign-in/);
  await close();
});
