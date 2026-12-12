// Run 8 WIRING ROUND W1 (QA, RED): MR8-17-AC3 shared phone, walked live on the REAL screens (K8-85 item 3, Tier-1
// candidate: wrong person on a regulated record). ONE browser context = ONE install. User A (the seeded technician)
// writes 2 notes while OFFLINE on scr-mob-notes, signs out from scr-mob-settings, and user B (a second synthetic
// technician) tries to sign in on the same install:
//   - B is REFUSED with "2 entries from the previous user are waiting" (MR8-17-AC3; mockup scr-mob-settings state
//     "Sign out with entries waiting": "They stay on this device under your name ... no one else can see them"),
//   - A signs in again and the entries drain to the server AS A (API truth as the administrator: authorName is A's).
// Navigation: /wo/<id>/notes and /settings are opened by URL (allowed until W2 navigation lands); while offline the
// route change is an in-app history change (softNavigateAsync), never a reload.
import { expect, test } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import {
  TechEmail, adminAsync, assignedOrderAsync, ensureEnrolledAsync, freshCodeAsync, invitePersonAsync, items,
  mobileSignInAsync, softNavigateAsync, submitMobileSignInAsync, userIdAsync, warmRoutesAsync, revokeWebInstallsAsync,
} from './support-w1';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

test('MR8-17-AC3: user B is refused while A\'s offline entries wait; A signs back in and they reach the server as A', async ({ page, context, browser }) => {
  test.setTimeout(300_000);
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const userB = await invitePersonAsync(browser, admin.api, 'Technician', 'techb', true);
  const aId = await userIdAsync(admin.api, TechEmail);
  const aName = (await admin.api<{ fullName: string }>('GET', `/api/v1/users/${aId}`)).body.fullName;
  const order = await assignedOrderAsync(admin.api, [aId], `W1 shared phone ${Date.now()}`);
  await revokeWebInstallsAsync(admin.api, [aId]);

  // A signs in on the phone and opens the order's notes while ONLINE
  await mobileSignInAsync(page, TechEmail);
  // in-app navigation only: a reload is a NEW install on the web target (memory keystore)
  await softNavigateAsync(page, `/wo/${order.id}/notes`);
  await expect(page.getByText('Add note')).toBeVisible({ timeout: 20_000 });
  await warmRoutesAsync(page, ['/settings'], `/wo/${order.id}/notes`);
  await expect(page.getByText('Add note')).toBeVisible();

  // OFFLINE: two notes through the real notes screen
  await context.setOffline(true);
  const stamp = Date.now();
  const notes = [`W1 shared phone note one ${stamp}`, `W1 shared phone note two ${stamp}`];
  for (const text of notes) {
    await page.getByText('Add note').click();
    await page.getByTestId('ww-note-text').fill(text);
    await page.getByText('Save note').click();
    await expect(page.getByText('Saved on this device, not yet sent')).toBeVisible();
  }

  // A signs out from settings (still offline: the queue is kept, D32)
  await softNavigateAsync(page, '/settings');
  await page.getByText('Sign out', { exact: true }).click();
  await expect(page.getByTestId('ww-sign-in')).toBeVisible({ timeout: 15_000 });

  // back online; B tries the same install
  await context.setOffline(false);
  await submitMobileSignInAsync(page, userB.email, userB.password);
  const refusal = page.getByText('2 entries from the previous user are waiting');
  const mfa = page.getByTestId('ww-mfa-code');
  await expect(refusal.or(mfa).first()).toBeVisible({ timeout: 20_000 });
  // MR8-17-AC3: refused - B never reaches the MFA step on this install while A's entries wait
  expect.soft(await mfa.isVisible(), 'B reached the MFA step: the sign-in gate for the previous user\'s entries is missing').toBe(false);
  await expect.soft(refusal).toBeVisible();

  if (await mfa.isVisible()) {
    // today's behaviour, walked on and RECORDED: B enters a valid code on A's personal install. The server refuses an
    // install registered to another person (MobileAuth install_conflict -> generic "failed"), so B reads "That code did
    // not work" - wrong guidance, and nothing tells B or A that A's entries are waiting.
    await mfa.fill(await freshCodeAsync(page, userB.email));
    await page.getByTestId('ww-mfa-submit').click();
    await page.waitForTimeout(3_000);
    const seen = (await page.locator('body').innerText()).replace(/\s+/g, ' ').slice(0, 300);
    test.info().annotations.push({ type: "observed B outcome on A's install", description: seen });
    console.log(`W1 observed B outcome on A's install: ${seen}`);
    await softNavigateAsync(page, '/sign-in');
  }

  // A signs in again on the same install: the entries drain AS A
  await mobileSignInAsync(page, TechEmail);
  await expect.poll(async () => {
    const c = await admin.api<unknown>('GET', `/api/v1/work-orders/${order.id}/comments`);
    return items<{ body: string | null; authorName: string | null }>(c.body).filter(x => notes.includes(x.body ?? '')).length;
  }, { timeout: 60_000, message: 'both offline notes reach the server' }).toBe(2);
  const c = await admin.api<unknown>('GET', `/api/v1/work-orders/${order.id}/comments`);
  const authors = items<{ body: string | null; authorName: string | null }>(c.body).filter(x => notes.includes(x.body ?? '')).map(x => x.authorName);
  expect(authors, `the server attributes A's offline notes to A (${aName}), never to B (${userB.name})`).toEqual([aName, aName]);
  await admin.ctx.close();
});
