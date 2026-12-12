// Run 8 WIRING ROUND W4b (QA Engineer, tests first, RED): the closeout "Fix checklist" state and the checklist "Go to step N"
// state (K8-89 (4): "checklist rows open the step screen, plus the mockup's 'Go to step' and closeout 'Fix checklist'"). LIVE on
// the REAL screens (taps only after sign-in, K8-87).
//   scr-mob-closeout s2 "Blocked" ("Required items are named; each row jumps to its screen"): "Cannot close yet", the open
//     required step(s) named, button "Fix checklist" -> Checklist.
//   scr-mob-checklist s4 "Required step open" ("Blocks Work complete; says which step"): "2 required steps are open", the open
//     steps named ("Check seal for leaks. Remove lockout."), button "Go to step 5" -> that step's result sheet (scr-mob-checklist
//     s2: Pass / Fail / N/A, "Save step").
// Set-up: a published checklist of three REQUIRED steps on an order assigned to the technician; the technician passes step 1
// on the phone, so steps 2 and 3 are open and the first open one is step 2.
// Today: Close out offers "Use usual result" / "Sign and close" with no check of open steps; the checklist shows only
// "N of M entered" and its rows - no banner, no "Go to step".
import { expect, test } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { TechEmail, adminAsync, ensureEnrolledAsync, mobileSignInAsync, revokeWebInstallsAsync, userIdAsync } from './support-w1';
import { expectDetailAsync, expectMyDayAsync, heading, openOrderFromMyDayAsync, retireOrderAsync, tapAsync, tapBackAsync, vis } from './support-w2';
import { publishedChecklistAsync, w4bOrderAsync } from './support-w4b';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

test('W4b-5 closeout "Cannot close yet" + "Fix checklist" -> Checklist "2 required steps are open" + "Go to step 2" -> step 2', async ({ page, browser }) => {
  test.setTimeout(420_000);
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  const stamp = Date.now();
  const labels = [`W4b one ${stamp}`, `W4b two ${stamp}`, `W4b three ${stamp}`];
  const templateId = await publishedChecklistAsync(admin.api, `W4b plan ${stamp}`, labels);
  const order = await w4bOrderAsync(admin.api, [techId], `W4b checklist ${stamp}`, { checklistTemplateIds: [templateId] });
  const steps = await admin.api<unknown>('GET', `/api/v1/work-orders/${order.id}/steps`);
  expect(JSON.stringify(steps.body), `precondition: the order carries the three steps: ${JSON.stringify(steps.body).slice(0, 400)}`).toContain(labels[2]);
  try {
    await revokeWebInstallsAsync(admin.api, [techId]);
    await mobileSignInAsync(page, TechEmail);
    await expectMyDayAsync(page);
    await openOrderFromMyDayAsync(page, order.number);

    // step 1 passed on the phone (precondition): the checklist lists the three downloaded steps
    await tapAsync(page, 'Checklist', 'scr-mob-wo-detail row "Checklist"');
    await expect(heading(page, /^Checklist\b/)).toBeVisible({ timeout: 20_000 });
    await tapAsync(page, labels[0], `precondition: the downloaded step "${labels[0]}" is listed`);
    await vis(page.getByRole('button', { name: 'Pass', exact: true })).click();
    await vis(page.getByRole('button', { name: 'Save step', exact: true })).click();
    await expect(vis(page.getByText(/^1 of 3\b/)), 'precondition: 1 of 3 entered').toBeVisible({ timeout: 20_000 });
    await tapBackAsync(page);
    await expectDetailAsync(page, order.number);

    // scr-mob-closeout s2 Blocked
    await vis(page.getByRole('button', { name: 'Close out', exact: true })).click();
    await expect(heading(page, /^Close out\b/)).toBeVisible({ timeout: 20_000 });
    const onScreen = () => page.locator('body').ariaSnapshot();
    await expect.soft(vis(page.getByText('Cannot close yet', { exact: true })), 'scr-mob-closeout s2 "Cannot close yet"').toBeVisible({ timeout: 15_000 });
    expect.soft(await onScreen(), 'the closeout names the open required step').toContain(labels[1]);
    const fix = vis(page.getByRole('button', { name: 'Fix checklist', exact: true }).or(page.getByRole('link', { name: 'Fix checklist', exact: true })));
    await expect.soft(fix, 'scr-mob-closeout s2 button "Fix checklist"').toBeVisible({ timeout: 5_000 });
    if (await fix.isVisible().catch(() => false)) {
      await fix.click();
    } else {
      // the way the person gets there today (so the checklist half is still observed): Back -> "Checklist"
      await tapBackAsync(page);
      await tapAsync(page, 'Checklist', 'scr-mob-wo-detail row "Checklist"');
    }

    // scr-mob-checklist s4 Required step open
    await expect(heading(page, /^Checklist\b/), '"Fix checklist" opens the Checklist').toBeVisible({ timeout: 20_000 });
    await expect(vis(page.getByText('2 required steps are open', { exact: true })), 'scr-mob-checklist s4 banner').toBeVisible({ timeout: 15_000 });
    await expect.poll(onScreen, { message: 'the banner names the open steps' }).toContain(labels[2]);
    const goTo = vis(page.getByRole('button', { name: 'Go to step 2', exact: true }).or(page.getByRole('link', { name: 'Go to step 2', exact: true })));
    await expect(goTo, 'scr-mob-checklist s4 "Go to step 2" (the first open required step)').toBeVisible();
    await goTo.click();
    await expect(vis(page.getByText(labels[1], { exact: true })), 'the step-2 result sheet is open').toBeVisible({ timeout: 15_000 });
    await expect(vis(page.getByRole('button', { name: 'Save step', exact: true })), 'scr-mob-checklist s2 "Save step"').toBeVisible();
  } finally {
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});
