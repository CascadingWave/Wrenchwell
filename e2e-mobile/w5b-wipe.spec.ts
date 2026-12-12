// Run 8 WIRING ROUND W5b (QA Engineer, tests first, RED): the WIPE HAND-OVER, end to end (K8-88 owed: "the wipe partition
// hand-over is typechecked only (no run) - to a W5 e2e"; MOB-20, R8-41, K8-60, K8-66). LIVE on the REAL screens; ONE browser
// context = ONE install (the web keystore is memory-only, so nothing reloads the page).
// REWRITTEN per ruling K8-102 (1): on today's server a second person cannot sign in on a PERSONAL install (MobileAuth
// install_conflict - observed in the first W5b-6 run), so the several-partition hand-over is walked in WORKSTATION mode, plus
// a single-partition wipe on a personal phone.
//   W5b-6a WORKSTATION, two partitions: the administrator makes the install a workstation; the technician (Toni, an email
//          session on the workstation - K8-66 S2 makes any session a profile). Dana Driver signs in by BADGE + PIN first
//          (her partition, her download); Switch user -> Toni by email writes a note OFFLINE (it waits in Toni's partition).
//          The administrator WIPES the device ("wipe now"); Toni comes back online. The next pass: Toni's unsent note reaches the server quarantine intake UNDER TONI (K8-66 S4),
//          BOTH partitions are erased (no record, no queued op), the app shows only the removed screen (scr-mob-wipe).
//          DISCLOSED: K8-102 says "two badge users"; only one badge exists in the dev seed (Dana) and a badge for another
//          person would be a new set-up write, so the first profile is an EMAIL session on the workstation - the hand-over
//          code path (otherPartitionsAsync over workstation profiles) is the same.
//   W5b-6b PERSONAL, one partition: the technician writes a note OFFLINE; the administrator wipes the device; back online the
//          note reaches the quarantine intake under the technician, the partition is erased and the removed screen shows.
// Every step before the wipe is a PRECONDITION (asserted as such); the red is expected AT or AFTER the wipe.
import { expect, test, type Page } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { TechEmail, adminAsync, ensureEnrolledAsync, items, mobileSignInAsync, revokeWebInstallsAsync, userIdAsync, type Api } from './support-w1';
import { expectMyDayAsync, myDayOrderAsync, openOrderFromMyDayAsync, retireOrderAsync, tapAsync, tapBackAsync, tapTabAsync, vis } from './support-w2';
import { devBadge, quarantineAsync, webPartitionsAsync } from './support-w5b';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

const Removed = /^(This device was removed by your administrator|Data on this device was removed)$/;
const partitionOf = (userId: string) => `wrenchwell-web-store-${userId.replace(/[^A-Za-z0-9-]/g, '')}`;

async function installOfAsync(api: Api, userId: string): Promise<string> {
  const list = await api<unknown>('GET', '/api/v1/devices?status=active&pageSize=200');
  const device = items<{ id: string; userId: string; platform: string | null; status: string }>(list.body)
    .find(d => d.userId === userId && d.platform === 'web' && d.status === 'active');
  expect(device, `precondition: the phone's install is registered: ${JSON.stringify(list.body).slice(0, 300)}`).toBeDefined();
  return device!.id;
}

/** From My day: the order -> Notes -> OFFLINE -> one note saved on the device -> Back to My day. Leaves the context OFFLINE. */
async function offlineNoteAsync(page: Page, context: import('@playwright/test').BrowserContext, orderNumber: string, note: string): Promise<void> {
  await openOrderFromMyDayAsync(page, orderNumber);
  await tapAsync(page, 'Notes', 'scr-mob-wo-detail row "Notes"');
  await expect(vis(page.getByText('Add note'))).toBeVisible({ timeout: 20_000 });
  await context.setOffline(true);
  await vis(page.getByText('Add note')).click();
  await vis(page.getByTestId('ww-note-text')).fill(note);
  await vis(page.getByText('Save note')).click();
  await expect(vis(page.getByText('Saved on this device, not yet sent')), 'precondition: the note waits on the device').toBeVisible({ timeout: 15_000 });
  await tapBackAsync(page); // in-app Back to the detail, then to My day (never a reload)
  await tapBackAsync(page);
  await expectMyDayAsync(page);
}

/** The pass after the wipe: a Sync now if a Sync control is reachable (the engine also runs on its own). */
async function nudgeSyncAsync(page: Page): Promise<void> {
  // Developer harness edit (disclosed, K8-119): the app may already show the removed screen (the wipe status arrives as soon as
  // the phone is online) - then there is no tab bar and tapTabAsync's untimed click waited forever. Skip the nudge then; else
  // tap with a bounded timeout. Was: await tapTabAsync(page, 'Sync').catch(() => undefined);
  if (await vis(page.getByText(Removed)).isVisible().catch(() => false)) return;
  await vis(page.getByRole('link', { name: 'Sync' }).or(page.getByRole('tab', { name: 'Sync' }))).first().click({ timeout: 5_000 }).catch(() => undefined);
  await vis(page.getByText('Sync now', { exact: true })).click({ timeout: 5_000 }).catch(() => undefined);
}

async function expectWipedAsync(page: Page, api: Api, orderId: string, authorId: string): Promise<void> {
  await expect(vis(page.getByText(Removed)), 'scr-mob-wipe: after the wipe the app shows only the removed screen').toBeVisible({ timeout: 90_000 });
  await expect.poll(async () => (await quarantineAsync(api)).filter(q => q.path.includes(orderId)).length,
    { timeout: 60_000, message: 'the unsent note reaches GET /api/v1/devices/quarantine' }).toBe(1);
  const [item] = (await quarantineAsync(api)).filter(q => q.path.includes(orderId));
  expect(item.status).toBe('held');
  expect(item.userId, 'the held note is its writer\'s (K8-66 S4: the partition\'s user is the author)').toBe(authorId);
  const after = await webPartitionsAsync(page);
  test.info().annotations.push({ type: 'partitions after the wipe', description: JSON.stringify(after) });
  for (const p of after) {
    // -2: the database could not be opened in 3 s (its deletion is pending behind an open connection) - not proof it is empty
    expect(p.records, `partition ${p.name} holds no record after the wipe (-2 = unreadable: deletion blocked)`).toBe(0);
    expect(p.ops, `partition ${p.name} holds no queued op after the wipe`).toBe(0);
  }
}

test('W5b-6a K8-102 (1) WORKSTATION: a wipe hands Toni\'s unsent note to the intake and erases BOTH profiles\' partitions (Toni, Dana)', async ({ page, context, browser }) => {
  test.setTimeout(480_000);
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  const users = items<{ id: string; fullName?: string; name?: string }>((await admin.api<unknown>('GET', '/api/v1/users?pageSize=500')).body);
  const dana = users.find(u => (u.fullName ?? u.name) === 'Dana Driver');
  expect(dana, 'precondition: the seeded Operator and Driver "Dana Driver"').toBeDefined();
  const order = await myDayOrderAsync(admin.api, [techId], `W5b wipe workstation ${Date.now()}`);
  const note = `W5b workstation wipe note by Toni ${Date.now()} (synthetic)`;
  try {
    await revokeWebInstallsAsync(admin.api, [techId, dana!.id]);

    // the install becomes a WORKSTATION; Toni's next email session adopts the mode (a profile of her own)
    await mobileSignInAsync(page, TechEmail);
    await expectMyDayAsync(page);
    const deviceId = await installOfAsync(admin.api, techId);
    const m = await admin.api('PUT', `/api/v1/devices/${deviceId}/mode`, { mode: 'workstation' });
    expect(m.status, `precondition: the administrator sets workstation mode: ${JSON.stringify(m.body)}`).toBeLessThan(300);
    await tapTabAsync(page, 'Settings');
    await vis(page.getByText(/^(Sign out|Switch user)$/)).click();
    const badge = page.getByTestId('ww-badge-code').filter({ visible: true });
    await expect(badge.first(), 'precondition: scr-mob-workstation badge sign-in (the install is a workstation)').toBeVisible({ timeout: 20_000 });

    // Dana by badge + PIN (online): her partition gets her download
    const b = devBadge();
    await badge.first().fill(b.code);
    await vis(page.getByRole('button', { name: 'Next', exact: true })).click();
    await vis(page.getByTestId('ww-badge-pin')).fill(b.pin);
    await vis(page.getByRole('button', { name: 'Continue', exact: true })).click();
    await expectMyDayAsync(page);

    // Switch user -> "Sign in with email" -> Toni (her own profile) writes a note OFFLINE (it waits in Toni's partition)
    // (observed in run 12/13: after an OFFLINE switch the app shows the email sign-in, not the badge screen - so Dana goes first)
    await tapTabAsync(page, 'Settings');
    await vis(page.getByText(/^(Switch user|Sign out)$/)).click();
    // observed (run 14): after Dana's badge session, "Switch user" lands on the EMAIL sign-in, not scr-mob-workstation
    // (recorded for the Developer: the mockup's "Switch user" on a workstation should lead back to the user picker)
    await expect(vis(page.getByTestId('ww-sign-in').or(page.getByTestId('ww-badge-code'))), 'precondition: signed out').toBeVisible({ timeout: 20_000 });
    if (await badge.count() > 0) await vis(page.getByRole('button', { name: 'Sign in with email', exact: true })).click();
    await mobileSignInAsync(page, TechEmail);
    await expectMyDayAsync(page);
    await offlineNoteAsync(page, context, order.number, note);

    const parts = await webPartitionsAsync(page);
    test.info().annotations.push({ type: 'partitions before the wipe', description: JSON.stringify(parts) });
    expect(parts.find(p => p.name === partitionOf(techId))?.ops ?? 0, `precondition: Toni's partition holds her unsent note: ${JSON.stringify(parts)}`).toBeGreaterThan(0);
    expect(parts.some(p => p.name === partitionOf(dana!.id)), `precondition: Dana has her own partition: ${JSON.stringify(parts)}`).toBe(true);
    expect((await quarantineAsync(admin.api)).filter(q => q.path.includes(order.id)), 'precondition: nothing of this order is quarantined yet').toHaveLength(0);

    // the WIPE ("wipe now") and the next pass
    const wiped = await admin.api('POST', `/api/v1/devices/${deviceId}/wipe`, { finalSync: false, reason: 'E2E W5b workstation wipe hand-over (synthetic)' });
    expect(wiped.status, JSON.stringify(wiped.body)).toBeLessThan(300);
    await context.setOffline(false);
    await nudgeSyncAsync(page);
    await expectWipedAsync(page, admin.api, order.id, techId);
  } finally {
    await context.setOffline(false).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});

test('W5b-6b K8-102 (1) PERSONAL: a wipe hands the technician\'s unsent note to the intake and erases the partition', async ({ page, context, browser }) => {
  test.setTimeout(360_000);
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  const order = await myDayOrderAsync(admin.api, [techId], `W5b wipe personal ${Date.now()}`);
  const note = `W5b personal wipe note ${Date.now()} (synthetic)`;
  try {
    await revokeWebInstallsAsync(admin.api, [techId]);
    await mobileSignInAsync(page, TechEmail);
    await expectMyDayAsync(page);
    await tapTabAsync(page, 'Sync'); // warm the Sync route online
    await expect(vis(page.getByText('Sync now'))).toBeVisible({ timeout: 20_000 });
    await tapTabAsync(page, 'My day');
    await offlineNoteAsync(page, context, order.number, note);
    const parts = await webPartitionsAsync(page);
    test.info().annotations.push({ type: 'partitions before the wipe', description: JSON.stringify(parts) });
    expect(parts.reduce((n, p) => n + p.ops, 0), `precondition: the unsent note is in the partition: ${JSON.stringify(parts)}`).toBeGreaterThan(0);
    expect((await quarantineAsync(admin.api)).filter(q => q.path.includes(order.id)), 'precondition: nothing of this order is quarantined yet').toHaveLength(0);

    const deviceId = await installOfAsync(admin.api, techId);
    const wiped = await admin.api('POST', `/api/v1/devices/${deviceId}/wipe`, { finalSync: false, reason: 'E2E W5b personal wipe (synthetic)' });
    expect(wiped.status, JSON.stringify(wiped.body)).toBeLessThan(300);
    await context.setOffline(false);
    await nudgeSyncAsync(page);
    await expectWipedAsync(page, admin.api, order.id, techId);
  } finally {
    await context.setOffline(false).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});
