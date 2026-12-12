// Run 8 W5 close-out (QA Engineer, tests first, RED): "Switch user" on a WORKSTATION returns to the USER PICKER
// (design/ui-spec/scr-mob-workstation.html, route /(app)/workstation, title "Switch user": "Workstation mode: the next user
// signs in with badge and PIN; each user has a separate partition" - state "Choose or scan badge": the profiles on the
// device ("Signed in <name>", "N entries waiting to send"), "Scan your badge", "Or type your badge number", "Next").
// K8-104 OPEN: "Switch user -> user picker (blocked by the harness page.goto('/sign-in') reload; QA to fix the harness
// first)" - the harness no longer reloads a running app (support-w1 openMobileSignInAsync), so what the in-app tap leads
// to is what this spec observes. Observed before (w5b-wipe run 14): after Dana's BADGE session "Switch user" landed on the
// EMAIL sign-in (scr-mob-signin), not the picker.
// LIVE on the REAL screens; ONE browser context = ONE install (the web keystore is memory-only: nothing reloads the page).
// Every step before the badge session's "Switch user" is a PRECONDITION; the red is expected at the picker assertions.
import { expect, test, type Page } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { TechEmail, adminAsync, ensureEnrolledAsync, items, mobileSignInAsync, revokeWebInstallsAsync, userIdAsync } from './support-w1';
import { expectMyDayAsync, tapTabAsync, vis } from './support-w2';
import { devBadge } from './support-w5b';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

/** scr-mob-workstation "Choose or scan badge": the picker, not the email form. */
async function expectUserPickerAsync(page: Page, who: string, profileName: string): Promise<void> {
  await expect(vis(page.getByTestId('ww-badge-code')), `${who}: Switch user shows the user picker's badge field (scr-mob-workstation "Or type your badge number")`)
    .toBeVisible({ timeout: 20_000 });
  await expect(page, `${who}: Switch user is the /workstation route`).toHaveURL(/\/workstation/);
  await expect(vis(page.getByText('Scan your badge')), `${who}: the picker heading "Scan your badge"`).toBeVisible();
  await expect(vis(page.getByText(profileName, { exact: true })), `${who}: the picker lists the profile "${profileName}" on this device`).toBeVisible();
  expect(await page.getByTestId('ww-sign-in').filter({ visible: true }).count(), `${who}: NOT the email sign-in (scr-mob-signin)`).toBe(0);
}

test('W5c-1 MOB-22 / scr-mob-workstation: Switch user on a workstation returns to the USER PICKER - after an email session AND after a badge session', async ({ page, browser }) => {
  test.setTimeout(300_000);
  const admin = await adminAsync(browser);
  try {
    await ensureEnrolledAsync(browser, TechEmail);
    const techId = await userIdAsync(admin.api, TechEmail);
    const users = items<{ id: string; fullName?: string; name?: string }>((await admin.api<unknown>('GET', '/api/v1/users?pageSize=500')).body);
    const dana = users.find(u => (u.fullName ?? u.name) === 'Dana Driver');
    expect(dana, 'precondition: the seeded Operator and Driver "Dana Driver"').toBeDefined();
    const toni = users.find(u => u.id === techId);
    const toniName = toni?.fullName ?? toni?.name ?? '';
    await revokeWebInstallsAsync(admin.api, [techId, dana!.id]);

    // the install becomes a WORKSTATION (administrator), then Toni's email session on it
    await mobileSignInAsync(page, TechEmail);
    await expectMyDayAsync(page);
    const list = await admin.api<unknown>('GET', '/api/v1/devices?status=active&pageSize=200');
    const device = items<{ id: string; userId: string; platform: string | null }>(list.body).find(d => d.userId === techId && d.platform === 'web');
    expect(device, 'precondition: the phone\'s install is registered').toBeDefined();
    const m = await admin.api('PUT', `/api/v1/devices/${device!.id}/mode`, { mode: 'workstation' });
    expect(m.status, `precondition: the administrator sets workstation mode: ${JSON.stringify(m.body)}`).toBeLessThan(300);

    // (1) from an EMAIL session on the workstation (precondition for the badge step; observed working in w5b-wipe)
    await tapTabAsync(page, 'Settings');
    await vis(page.getByText(/^(Switch user|Sign out)$/)).click();
    await expect(vis(page.getByTestId('ww-badge-code')), 'precondition: the workstation picker after the email session').toBeVisible({ timeout: 20_000 });

    // Dana by badge + PIN
    const b = devBadge();
    await vis(page.getByTestId('ww-badge-code')).fill(b.code);
    await vis(page.getByRole('button', { name: 'Next', exact: true })).click();
    await vis(page.getByTestId('ww-badge-pin')).fill(b.pin);
    await vis(page.getByRole('button', { name: 'Continue', exact: true })).click();
    await expectMyDayAsync(page);

    // (2) THE RED: Switch user from Dana's BADGE session -> the user picker (mockup), not the email sign-in
    await tapTabAsync(page, 'Settings');
    await expect(vis(page.getByText('Switch user', { exact: true })), 'scr-mob-settings on a workstation offers "Switch user"').toBeVisible({ timeout: 20_000 });
    await vis(page.getByText('Switch user', { exact: true })).click();
    await expectUserPickerAsync(page, 'after Dana\'s badge session', 'Dana Driver');
    if (toniName) await expect(vis(page.getByText(toniName, { exact: true })), `the picker also lists Toni's profile "${toniName}"`).toBeVisible();
  } finally {
    await admin.ctx.close();
  }
});
