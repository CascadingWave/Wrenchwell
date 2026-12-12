// Run 8 WIRING ROUND W5b (QA Engineer, tests first, RED): K8-99 ruling (1) - scr-mob-closeout s2 "Blocked" ("Required items
// are named; each row jumps to its screen"): with a REQUIRED checklist step open, Close out shows "Cannot close yet", names
// the step and offers ONLY "Fix checklist" - the quick closeout ("Use usual result") and "Sign and close" are NOT offered
// (the server stays the backstop). LIVE on the REAL screens (taps only after sign-in, K8-87).
// Today (W4b) the blocked banner shows but "Use usual result" and "Sign and close" are still on screen below it.
import { expect, test } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { TechEmail, adminAsync, ensureEnrolledAsync, mobileSignInAsync, revokeWebInstallsAsync, userIdAsync } from './support-w1';
import { expectMyDayAsync, heading, openOrderFromMyDayAsync, retireOrderAsync, vis } from './support-w2';
import { publishedChecklistAsync, w4bOrderAsync } from './support-w4b';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

test('W5b-3 K8-99 (1): open required steps -> only "Fix checklist"; no "Use usual result", no "Sign and close"', async ({ page, browser }) => {
  test.setTimeout(360_000);
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  const stamp = Date.now();
  const labels = [`W5b one ${stamp}`, `W5b two ${stamp}`];
  const templateId = await publishedChecklistAsync(admin.api, `W5b plan ${stamp}`, labels);
  const order = await w4bOrderAsync(admin.api, [techId], `W5b blocked ${stamp}`, { checklistTemplateIds: [templateId] });
  try {
    await revokeWebInstallsAsync(admin.api, [techId]);
    await mobileSignInAsync(page, TechEmail);
    await expectMyDayAsync(page);
    await openOrderFromMyDayAsync(page, order.number);
    await vis(page.getByRole('button', { name: 'Close out', exact: true })).click();
    await expect(heading(page, /^Close out\b/)).toBeVisible({ timeout: 20_000 });

    await expect(vis(page.getByText('Cannot close yet', { exact: true })), 'precondition: scr-mob-closeout s2 "Cannot close yet"').toBeVisible({ timeout: 20_000 });
    await expect(vis(page.getByRole('button', { name: 'Fix checklist', exact: true }).or(page.getByRole('link', { name: 'Fix checklist', exact: true }))),
      'scr-mob-closeout s2 offers "Fix checklist"').toBeVisible();
    await expect(page.getByRole('button', { name: 'Use usual result', exact: true }).filter({ visible: true }),
      'K8-99 (1): the quick closeout "Use usual result" is NOT offered while a required step is open').toHaveCount(0);
    await expect(page.getByRole('button', { name: 'Sign and close', exact: true }).filter({ visible: true }),
      'K8-99 (1): "Sign and close" is NOT offered while a required step is open').toHaveCount(0);
  } finally {
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});
