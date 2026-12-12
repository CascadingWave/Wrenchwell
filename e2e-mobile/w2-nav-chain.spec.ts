// Run 8 WIRING ROUND W2 (QA, RED): ONE deep chain, by TAPS ONLY, proving the back stack returns to My day
// (K8-85 item 1). My day -> row -> detail -> Parts -> Scan part -> Scan -> Back -> Parts -> Back -> detail -> Notes ->
// Back -> detail -> Back -> My day; then the tab bar Settings -> Sync -> My day lands on My day with the row still there.
import { expect, test } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { TechEmail, adminAsync, ensureEnrolledAsync, mobileSignInAsync, revokeWebInstallsAsync, userIdAsync } from './support-w1';
import {
  expectDetailAsync, expectMyDayAsync, heading, myDayOrderAsync, myDayRow, openOrderFromMyDayAsync, retireOrderAsync, tapAsync, tapBackAsync,
  tapTabAsync,
} from './support-w2';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

test('W2-9 chain: a deep tap path and Back all the way return to My day, and the tab bar returns there too', async ({ page, browser }) => {
  test.setTimeout(300_000);
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  const order = await myDayOrderAsync(admin.api, [techId], `W2 chain ${Date.now()}`);
  try {
    await revokeWebInstallsAsync(admin.api, [techId]);
    await mobileSignInAsync(page, TechEmail);
    await expectMyDayAsync(page);

    await openOrderFromMyDayAsync(page, order.number);
    await tapAsync(page, 'Parts', 'detail row "Parts"');
    await expect(heading(page, /^Parts\b/)).toBeVisible({ timeout: 20_000 });
    await tapAsync(page, 'Scan part', 'scr-mob-parts "Scan part"');
    await expect(heading(page, /^Scan\b/)).toBeVisible({ timeout: 20_000 });
    await tapBackAsync(page);
    await expect(heading(page, /^Parts\b/)).toBeVisible({ timeout: 20_000 });
    await tapBackAsync(page);
    await expectDetailAsync(page, order.number);
    await tapAsync(page, 'Notes', 'detail row "Notes"');
    await expect(heading(page, /^Notes\b/)).toBeVisible({ timeout: 20_000 });
    await tapBackAsync(page);
    await expectDetailAsync(page, order.number);
    await tapBackAsync(page);
    await expectMyDayAsync(page);
    await expect(myDayRow(page, order.number)).toBeVisible();

    await tapTabAsync(page, 'Settings');
    await expect(heading(page, /^Settings\b/)).toBeVisible({ timeout: 20_000 });
    await tapTabAsync(page, 'Sync');
  await expect(heading(page, /^Sync\b/)).toBeVisible({ timeout: 20_000 });
  await tapTabAsync(page, 'My day');
  await expectMyDayAsync(page);
  await expect(myDayRow(page, order.number)).toBeVisible();
  } finally {
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});
