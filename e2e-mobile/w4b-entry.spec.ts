// Run 8 WIRING ROUND W4b (QA Engineer, tests first, RED): entry-side items of the audit (K8-85 items 10 and 16), LIVE on the
// REAL screens (taps only after sign-in, K8-87).
//   W4b-6 MR8-19-AC4: no signal, an asset code NOT in the downloaded index -> a tappable "Pick from list" listing the
//         downloaded assets; tapping AST-000005 fills the asset ("AST-000005 Air handling unit 1"). Today the screen only
//         says "Not in your downloaded list. Pick from list or type the details." - plain text, nothing to pick.
//   W4b-7 MR8-02-AC4 / MR8-16-AC2 (audit item 6 "Retry-After never read"): a note op answered 429 with Retry-After is not
//         sent again before the Retry-After has passed - "Sync now" taps included (K8-90: "Sync now" never clears a
//         backoff). Retry-After is 20 s here, NOT 3 s: the queue's own first backoff is 5-6.25 s (SQ-5), so a 3 s
//         Retry-After would pass today without the header ever being read - 20 s is the smallest value that tells the two
//         apart. Today: client.ts never reads the header (sendOpAsync passes no retryAfterSeconds), so the retry goes ~5-10 s
//         after the 429.
//   W4b-8 MOB-25-R8-AC1 (audit item 10 "createDraftStore is unused; notes are held only in component state"): a half-typed
//         note of 140 characters survives an APP RESTART. The web target restarts by a full page load of '/': the store (IndexedDB,
//         its key in the database's own meta) survives it; the keystore (memory only on web) does not, so the person signs
//         in again (not "unlock") and lands on My day - the "opens to the same screen after unlock" half is device-owed
//         (native keystore). Here: after the restart and sign-in, the order's Notes screen holds the 140 characters.
import { expect, test } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { TechEmail, adminAsync, ensureEnrolledAsync, mobileSignInAsync, revokeWebInstallsAsync, userIdAsync } from './support-w1';
import { expectDetailAsync, expectMyDayAsync, heading, myDayRow, openOrderFromMyDayAsync, retireOrderAsync, tapAsync, tapBackAsync, tapTabAsync, vis } from './support-w2';
import { AssetCode, seededAssetAsync, w4bOrderAsync } from './support-w4b';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

test('W4b-6 MR8-19-AC4: offline, an unknown asset code offers "Pick from list"; picking the downloaded asset fills it', async ({ page, context, browser }) => {
  test.setTimeout(300_000);
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  const asset = await seededAssetAsync(admin.api, AssetCode);
  const order = await w4bOrderAsync(admin.api, [techId], `W4b pick list ${Date.now()}`, { assetId: asset.id, locationId: asset.locationId });
  try {
    await revokeWebInstallsAsync(admin.api, [techId]);
    await mobileSignInAsync(page, TechEmail);
    await expectMyDayAsync(page);
    await expect(myDayRow(page, order.number), 'the order carrying the asset is downloaded').toBeVisible({ timeout: 60_000 });
    await tapTabAsync(page, 'New');
    await expect(heading(page, /^New\b/)).toBeVisible({ timeout: 20_000 });
    const requestMode = vis(page.getByRole('button', { name: 'Request', exact: true }));
    if (await requestMode.isVisible().catch(() => false)) await requestMode.click();
    const field = vis(page.getByTestId('ww-request-asset'));
    await field.fill(AssetCode);
    await expect(vis(page.getByText(new RegExp(`${AssetCode}\\b.*Air handling unit 1`))), 'precondition: the local index holds the asset').toBeVisible({ timeout: 30_000 });

    await context.setOffline(true);
    await field.fill('AST-999999');
    await expect(vis(page.getByText(/Not in your downloaded list/)), 'precondition: the code is not in the local index').toBeVisible({ timeout: 10_000 });
    const pick = vis(page.getByRole('button', { name: 'Pick from list', exact: true }).or(page.getByRole('link', { name: 'Pick from list', exact: true })));
    await expect(pick, 'MR8-19-AC4: a tappable "Pick from list"').toBeVisible({ timeout: 10_000 });
    await pick.click();
    const choice = vis(page.getByRole('button', { name: new RegExp(`^${AssetCode}\\b.*Air handling unit 1`) }));
    await expect(choice, 'the pick list lists the downloaded asset').toBeVisible({ timeout: 10_000 });
    await choice.click();
    await expect(field, 'the picked asset fills the field').toHaveValue(AssetCode);
    await expect(vis(page.getByText(new RegExp(`^${AssetCode}\\b.*Air handling unit 1$`))), 'and resolves').toBeVisible();
  } finally {
    await context.setOffline(false).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});

test('W4b-7 MR8-02-AC4 / MR8-16-AC2: a 429 with Retry-After: 20 is honoured - no resend before 20 s, Sync now included', async ({ page, browser }) => {
  test.setTimeout(300_000);
  const RetryAfterS = 20;
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  const order = await w4bOrderAsync(admin.api, [techId], `W4b retry-after ${Date.now()}`);
  const text = `W4b throttled note ${Date.now()} (synthetic)`;
  const attempts: number[] = [];
  await page.route(`**/api/v1/work-orders/${order.id}/comments`, async r => {
    if (r.request().method() !== 'POST' || (r.request().postDataJSON() as { body?: string } | null)?.body !== text) { await r.continue(); return; }
    attempts.push(Date.now());
    if (attempts.length === 1) {
      await r.fulfill({
        status: 429, headers: { 'Retry-After': String(RetryAfterS), 'Content-Type': 'application/problem+json' },
        body: JSON.stringify({ type: 'about:blank', title: 'Too many requests', status: 429 }),
      });
      return;
    }
    await r.continue();
  });
  try {
    await revokeWebInstallsAsync(admin.api, [techId]);
    await mobileSignInAsync(page, TechEmail);
    await expectMyDayAsync(page);
    await openOrderFromMyDayAsync(page, order.number);
    await tapAsync(page, 'Notes', 'scr-mob-wo-detail row "Notes"');
    await tapAsync(page, 'Add note', 'scr-mob-notes "Add note"');
    await vis(page.getByTestId('ww-note-text')).fill(text);
    await tapAsync(page, 'Save note', 'scr-mob-notes "Save note"');
    await expect(vis(page.getByText(/Saved on this device/))).toBeVisible({ timeout: 20_000 });
    await tapBackAsync(page);
    await expectDetailAsync(page, order.number);
    await tapAsync(page, 'Details', 'the sync strip "Details" -> Sync');
    await expect(heading(page, /^Sync\b/)).toBeVisible({ timeout: 20_000 });
    const syncNow = async () => { await vis(page.getByText('Sync now', { exact: true })).click({ timeout: 5_000 }).catch(() => undefined); };
    await syncNow();
    await expect.poll(() => attempts.length, { timeout: 60_000, message: 'the note op is sent and answered 429' }).toBeGreaterThanOrEqual(1);

    // the person keeps asking: "Sync now" every 3 s through the Retry-After window
    const until = attempts[0] + (RetryAfterS + 4) * 1_000;
    while (Date.now() < until && attempts.length < 2) { await syncNow(); await page.waitForTimeout(3_000); }
    await expect.poll(async () => { await syncNow(); return attempts.length; },
      { timeout: 60_000, intervals: [3_000], message: 'the note is sent again after the Retry-After' }).toBeGreaterThanOrEqual(2);
    const gapMs = attempts[1] - attempts[0];
    expect(gapMs, `the resend came ${gapMs} ms after the 429 - Retry-After: ${RetryAfterS} asks for >= ${RetryAfterS * 1000} ms`).toBeGreaterThanOrEqual(RetryAfterS * 1_000 - 250);
    // the note applied exactly once in the end
    await expect.poll(async () => JSON.stringify((await admin.api('GET', `/api/v1/work-orders/${order.id}/comments`)).body).split(text).length - 1,
      { timeout: 30_000, message: 'the note is stored once' }).toBe(1);
  } finally {
    await page.unroute(`**/api/v1/work-orders/${order.id}/comments`).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});

test('W4b-8 MOB-25-R8-AC1: a half-typed 140-character note survives an app restart (fresh page load of the app) and is in place after sign-in', async ({ page, browser }) => {
  test.setTimeout(420_000);
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  const order = await w4bOrderAsync(admin.api, [techId], `W4b draft kill ${Date.now()}`);
  const half = `W4b half-typed ${Date.now()} `.padEnd(140, 'x'); // exactly 140 characters (synthetic)
  expect(half).toHaveLength(140);
  try {
    await revokeWebInstallsAsync(admin.api, [techId]);
    await mobileSignInAsync(page, TechEmail);
    await expectMyDayAsync(page);
    await openOrderFromMyDayAsync(page, order.number);
    await tapAsync(page, 'Notes', 'scr-mob-wo-detail row "Notes"');
    await tapAsync(page, 'Add note', 'scr-mob-notes "Add note"');
    const note = vis(page.getByTestId('ww-note-text'));
    await note.pressSequentially(half.slice(0, 120));
    await note.fill(half); // the rest typed; never saved
    await expect(vis(page.getByText(`140 / 4000`))).toBeVisible();
    await page.waitForTimeout(3_000); // longer than the draft debounce (R8-26: 500 ms)

    // the app is killed and reopened: on the web target a full page load of the app's ENTRY ('/', what a relaunch opens -
    // a reload of the deep URL would render /wo/{id}/notes with NO session, see the report) - the memory-only keystore is
    // gone, the store (IndexedDB) is not
    await page.goto('/');
    await expect(page.getByTestId('ww-sign-in'), 'the reopened web app asks for sign-in (memory-only keystore)').toBeVisible({ timeout: 30_000 });
    await revokeWebInstallsAsync(admin.api, [techId]); // the reload is a new install id; the old one is retired (device cap)
    await mobileSignInAsync(page, TechEmail);
    await expectMyDayAsync(page);
    await openOrderFromMyDayAsync(page, order.number);
    await tapAsync(page, 'Notes', 'scr-mob-wo-detail row "Notes"');
    await expect(heading(page, /^Notes\b/)).toBeVisible({ timeout: 20_000 });
    const field = page.getByTestId('ww-note-text').filter({ visible: true });
    const add = vis(page.getByRole('button', { name: 'Add note', exact: true }));
    await expect(field.first().or(add)).toBeVisible({ timeout: 20_000 });
    // the draft may re-open the sheet by itself; otherwise "Add note" opens it (pre-filled with the draft)
    if (!(await field.first().isVisible().catch(() => false))) await add.click();
    await expect(field.first(), 'MOB-25-R8-AC1: the 140 characters are in place after the restart').toHaveValue(half, { timeout: 20_000 });
  } finally {
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});
