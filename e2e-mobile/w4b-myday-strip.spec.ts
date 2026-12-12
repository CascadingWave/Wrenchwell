// Run 8 WIRING ROUND W4b (QA Engineer, tests first, RED): My day and the sync strip, LIVE on the REAL screens (taps only after
// sign-in, K8-87).
//   W4b-1 strip wording (scr-mob-myday s1 / scr-mob-sync s1: "All synced, 2 min ago"): after a completed sync with nothing
//         waiting, the strip on My day AND on a pushed screen (the work order detail: the shell's EngineSyncStrip) reads
//         "All synced, <n> min ago" - today My day shows "Synced 10:22:33" (a clock time) and the shell strip the raw ISO
//         instant "Synced 2026-11-13T10:22:33.000Z" (engine.ts state() -> new Date(..).toISOString()).
//   W4b-2 WOM-36-AC1 (audit item 16 "sort order and 'All sent' are wrong"): My day OFFLINE lists the downloaded orders from
//         the local store sorted by scheduled (due) time, with the downloaded-through line and the indicator "All sent".
//         Three orders are made so that their creation order (= the local store's key order, UUID v7 ids) differs from their
//         due order. My day reaches its offline path by a REAL re-open: Settings -> "Sign out" -> sign in again with the my-day
//         call failing as a network failure (the phone has no answer for it), then the browser goes offline.
//         NOTE: the web target cannot reopen the app offline (its keystore is memory only: a reload signs out, and sign-in
//         needs the server), so this is the honest web path to "the technician opens my day" without the server.
import { expect, test } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { TechEmail, adminAsync, ensureEnrolledAsync, mobileSignInAsync, revokeWebInstallsAsync, userIdAsync } from './support-w1';
import { expectMyDayAsync, heading, myDayRow, openOrderFromMyDayAsync, retireOrderAsync, tapAsync, tapTabAsync, vis } from './support-w2';
import { SyncedWords, myDayNumbersAsync, stripTextAsync, w4bOrderAsync } from './support-w4b';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

test('W4b-1 the sync strip reads "All synced, N min ago" (mockup), never a raw ISO or clock time - on My day and on a pushed screen', async ({ page, browser }) => {
  test.setTimeout(300_000);
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  const order = await w4bOrderAsync(admin.api, [techId], `W4b strip ${Date.now()}`);
  try {
    await revokeWebInstallsAsync(admin.api, [techId]);
    await mobileSignInAsync(page, TechEmail);
    await expectMyDayAsync(page);
    await expect(myDayRow(page, order.number), 'precondition: the order is on My day').toBeVisible({ timeout: 60_000 });

    // a completed pass with nothing waiting (Sync -> "Sync now"), then back to My day
    await tapTabAsync(page, 'Sync');
    await expect(heading(page, /^Sync\b/)).toBeVisible({ timeout: 20_000 });
    await vis(page.getByText('Sync now', { exact: true })).click();
    await page.waitForTimeout(8_000);
    await tapTabAsync(page, 'My day');
    await expectMyDayAsync(page);

    const onMyDay = await stripTextAsync(page);
    expect.soft(onMyDay, `My day strip "${onMyDay}" - mockup "All synced, 2 min ago"`).toMatch(SyncedWords);

    await openOrderFromMyDayAsync(page, order.number);
    await expect.poll(() => stripTextAsync(page), { timeout: 20_000, message: 'the shell strip on the detail has read the engine' }).not.toBe('Checking sync');
    const onDetail = await stripTextAsync(page);
    expect(onDetail, `detail strip "${onDetail}" carries no raw ISO instant`).not.toMatch(/\d{4}-\d{2}-\d{2}T\d{2}:\d{2}/);
    expect(onDetail, `detail strip "${onDetail}" - mockup "All synced, 2 min ago"`).toMatch(SyncedWords);
  } finally {
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});

test('W4b-2 WOM-36-AC1: My day offline lists the downloaded orders by scheduled time with "All sent"', async ({ page, context, browser }) => {
  test.setTimeout(420_000);
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  const stamp = Date.now();
  // creation order A, B, C (local key order) vs due order B (3 days ago), C (2 days ago), A (1 day ago)
  const a = await w4bOrderAsync(admin.api, [techId], `W4b order A ${stamp}`, { dueDaysAgo: 1 });
  const b = await w4bOrderAsync(admin.api, [techId], `W4b order B ${stamp}`, { dueDaysAgo: 3 });
  const c = await w4bOrderAsync(admin.api, [techId], `W4b order C ${stamp}`, { dueDaysAgo: 2 });
  let myDayCalls = 0;
  try {
    await revokeWebInstallsAsync(admin.api, [techId]);
    await mobileSignInAsync(page, TechEmail);
    await expectMyDayAsync(page);
    for (const o of [a, b, c]) await expect(myDayRow(page, o.number), `precondition: ${o.number} on My day`).toBeVisible({ timeout: 60_000 });

    // the download lands in the person's partition (Sync -> "Sync now"; nothing is waiting)
    await tapTabAsync(page, 'Sync');
    await expect(heading(page, /^Sync\b/)).toBeVisible({ timeout: 20_000 });
    await vis(page.getByText('Sync now', { exact: true })).click();
    await page.waitForTimeout(10_000);

    // re-open the app: Settings -> Sign out -> sign in again; the my-day call now gets NO answer (network failure)
    await tapTabAsync(page, 'Settings');
    await vis(page.getByRole('button', { name: 'Sign out', exact: true })).click();
    await expect(vis(page.getByTestId('ww-sign-in')), 'Sign out lands on sign-in').toBeVisible({ timeout: 20_000 });
    await page.route('**/api/v1/scheduling/my-day', async r => { myDayCalls += 1; await r.abort('internetdisconnected'); });
    await mobileSignInAsync(page, TechEmail);
    await expectMyDayAsync(page);
    await context.setOffline(true);
    // the list is the LOCAL one (the server never answered my-day)
    for (const o of [a, b, c]) await expect(myDayRow(page, o.number), `${o.number} listed from the local store`).toBeVisible({ timeout: 30_000 });
    expect(myDayCalls, 'My day asked the server and got no answer').toBeGreaterThan(0);

    const shown = (await myDayNumbersAsync(page)).filter(n => [a.number, b.number, c.number].includes(n));
    expect.soft(shown, `My day order (by due date: B ${b.number}, C ${c.number}, A ${a.number}); local key order would be A, B, C`)
      .toEqual([b.number, c.number, a.number]);
    const strip = await stripTextAsync(page);
    expect.soft(strip, `the offline indicator with nothing waiting reads "All sent" (WOM-36-AC1), got "${strip}"`).toMatch(/\bAll sent\b/);
    await expect.soft(vis(page.getByText(/^Downloaded\b/)),'the downloaded-through time (MOB-06-AC1 line / mockup "Downloaded 06:58")').toBeVisible();
  } finally {
    await page.unroute('**/api/v1/scheduling/my-day').catch(() => undefined);
    await context.setOffline(false).catch(() => undefined);
    for (const o of [a, b, c]) await retireOrderAsync(admin.api, o.id);
    await admin.ctx.close();
  }
});
