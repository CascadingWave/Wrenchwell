// Run 8 WIRING ROUND W2 (QA, RED): navigation INTO a work order and through its sub-screens, by TAPS ONLY, on the REAL
// screens (K8-85 item 1 / audit NAV-1: "My day rows are plain Views; nothing routes to /wo"). No page.goto and no
// softNavigateAsync after sign-in: if a person cannot tap there, the test cannot get there.
//
// Mockup sources (labels copied exactly):
//   scr-mob-myday     - rows are <div class="mm-card mm-card--tap"> (title "WO-001284 Transfer pump 2 bearing")
//   scr-mob-wo-detail - h1 "WO-001284"; rows <a class="mm-card mm-card--tap"> "Change status", "Checklist", "Time",
//                       "Readings", "Parts", "Notes", "Photos"; bottom bar button "Close out"; mm-back "Back"
//   sub-screen h1s    - wo-status: body h2 "Change status" (h1 is the WO number); checklist "Checklist"; time "Time";
//                       readings "Reading"; parts "Parts"; notes "Notes"; camera "Photos"; closeout "Close out";
//                       signature "Sign"; scan "Scan"
//   scr-mob-closeout  - ready state: "Sign and close" opens scr-mob-signature
//   scr-mob-parts     - "Scan part" opens scr-mob-scan
// The order is synthetic: made, approved and assigned to the technician by the administrator API (support-w1).
import { expect, test, type Page } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import {
  TechEmail, adminAsync, ensureEnrolledAsync, mobileSignInAsync, revokeWebInstallsAsync, userIdAsync, type Order,
} from './support-w1';
import {
  expectDetailAsync, expectMyDayAsync, heading, myDayOrderAsync, openOrderFromMyDayAsync, retireOrderAsync, tapAsync, tapBackAsync,
} from './support-w2';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

// the seeded order is retired (closed by the supervisor) after every test, pass or fail, so My day stays short
const cleanups: Array<() => Promise<void>> = [];
test.afterEach(async () => { while (cleanups.length > 0) await cleanups.pop()!().catch(() => undefined); });

/** Seeds an order assigned to the technician, signs the technician in on the real screens; ends on My day. */
async function myDayWithOrderAsync(page: Page, browser: import('@playwright/test').Browser, tag: string): Promise<{ order: Order; close: () => Promise<void> }> {
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  const order = await myDayOrderAsync(admin.api, [techId], `W2 ${tag} ${Date.now()}`);
  cleanups.push(async () => { await retireOrderAsync(admin.api, order.id); await admin.ctx.close(); });
  await revokeWebInstallsAsync(admin.api, [techId]);
  await mobileSignInAsync(page, TechEmail);
  await expectMyDayAsync(page);
  return { order, close: async () => undefined };
}

test('W2-1 WOM-36: tapping a My day row opens the work order detail, and Back returns to My day', async ({ page, browser }) => {
  test.setTimeout(180_000);
  const { order, close } = await myDayWithOrderAsync(page, browser, 'row');
  await openOrderFromMyDayAsync(page, order.number);
  await expect(page.getByText(order.title).filter({ visible: true }).first(), 'the detail shows the order title').toBeVisible();
  await tapBackAsync(page);
  await expectMyDayAsync(page);
  await close();
});

// [detail row label, the target screen's heading (from its mockup), why]
const SubScreens: Array<[string, RegExp]> = [
  ['Change status', /^Change status\b/],
  ['Checklist', /^Checklist\b/],
  ['Time', /^Time\b/],
  ['Readings', /^Readings?\b/],
  ['Parts', /^Parts\b/],
  ['Notes', /^Notes\b/],
  ['Photos', /^Photos\b/],
  ['Close out', /^Close out\b/],
];

test('W2-2 WOM-36: from the detail every section row and the Close out bar opens its screen, and Back returns to the detail', async ({ page, browser }) => {
  test.setTimeout(300_000);
  const { order, close } = await myDayWithOrderAsync(page, browser, 'sections');
  await openOrderFromMyDayAsync(page, order.number);
  for (const [label, target] of SubScreens) {
    await test.step(`detail -> ${label} -> Back`, async () => {
      await tapAsync(page, label, `scr-mob-wo-detail offers "${label}" as a tappable row/button`);
      await expect(heading(page, target), `the ${label} screen heading`).toBeVisible({ timeout: 20_000 });
      await tapBackAsync(page);
      await expectDetailAsync(page, order.number);
    });
  }
  await close();
});

test('W2-3 MOB-24: Close out -> "Sign and close" opens Sign, and Back walks Sign -> Close out -> detail', async ({ page, browser }) => {
  test.setTimeout(180_000);
  const { order, close } = await myDayWithOrderAsync(page, browser, 'sign');
  await openOrderFromMyDayAsync(page, order.number);
  await tapAsync(page, 'Close out', 'scr-mob-wo-detail bottom bar "Close out"');
  await expect(heading(page, /^Close out\b/)).toBeVisible({ timeout: 20_000 });
  await tapAsync(page, 'Sign and close', 'scr-mob-closeout ready state "Sign and close" (onclick -> scr-mob-signature)');
  await expect(heading(page, /^Sign\b/), 'scr-mob-signature heading "Sign"').toBeVisible({ timeout: 20_000 });
  await tapBackAsync(page);
  await expect(heading(page, /^Close out\b/)).toBeVisible({ timeout: 20_000 });
  await tapBackAsync(page);
  await expectDetailAsync(page, order.number);
  await close();
});

test('W2-4 MOB-12: Parts -> "Scan part" opens Scan, and Back returns to Parts', async ({ page, browser }) => {
  test.setTimeout(180_000);
  const { order, close } = await myDayWithOrderAsync(page, browser, 'scanpart');
  await openOrderFromMyDayAsync(page, order.number);
  await tapAsync(page, 'Parts', 'scr-mob-wo-detail row "Parts"');
  await expect(heading(page, /^Parts\b/)).toBeVisible({ timeout: 20_000 });
  await tapAsync(page, 'Scan part', 'scr-mob-parts "Scan part" (onclick -> scr-mob-scan)');
  await expect(heading(page, /^Scan\b/), 'scr-mob-scan heading "Scan"').toBeVisible({ timeout: 20_000 });
  await tapBackAsync(page);
  await expect(heading(page, /^Parts\b/)).toBeVisible({ timeout: 20_000 });
  await close();
});
