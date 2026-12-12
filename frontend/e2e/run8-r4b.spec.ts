import { Browser, Page, expect, test } from '@playwright/test';
import { apiJson } from './support-r2a';
import { fitsWidth } from './support-r2b';
import { as } from './support-r4b';
import { ADMIN, asPerson, esc, main, secondAdmin, sidebar, watch } from './support-run5a';
import { Registered, TECH, device, registerDevice, revokeLeftovers, settingsNow, skipUnlessServedAsync } from './support-run8';

// Run 8 round R4b WEB (MR8-21; MOB-20, MOB-23, PLT-19-R8, K8-49, K8-50) on the live Developer stack, seeded organization acme. Written by QA
// BEFORE the devices screens exist, against the BUILT server (DeviceEndpoints.cs, MobileContracts.cs) and the mockups scr-dev-list /
// scr-dev-detail / scr-dev-settings. RED until R4b ships; SKIPPED WITH THE REASON when the stack is not served (support-run8) - never green-faked.
// Data is made by the product: a device registered through the mobile API by the seeded technician, the revoke and the settings draft through
// the UI; out-of-band API reads are the truth; the settings draft is approved by a second administrator and the original value restored
// (self-isolating; there is no reject route for a rule draft, K8-61(1) would otherwise block the next run with 409).
//   1. chained happy path (RV watch-run): Admin > Devices (menu) -> the registered device's row (user, platform, app version, unsynced count:
//      API truth on screen) -> its page -> Revoke device with a reason (the dialog states the unsynced count) -> API: revoked with the reason ->
//      the row reads Revoked -> Admin > Mobile settings -> a changed download window saved -> "waiting for approval" -> API: not yet in force ->
//      a second administrator approves the draft (API) -> API: in force -> restore (API + approval).
//   2. negative (not in the RV watch-run): an out-of-range download window is refused at the field with the server's bound (422) and nothing
//      changed (API).
//   3. @phone 320 px: the registry, a device page and the settings without sideways scroll.
// Allow-listed refusals (by name): SETTINGS_BAD = PUT /devices/settings 422 (negative spec only).
// Selector assumptions (the builder honours them; QA report): Admin group links "Devices" (/admin/devices) and "Mobile settings"
// (/admin/devices/settings); h1 "Devices" / the device name / "Mobile settings"; buttons "Revoke device"; dialog field "Reason";
// settings form data-ww-form="dev-settings" with "Download window (days of work)" and "Save settings".

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const PREFIX = 'E2E R4b tablet';
const SETTINGS_BAD = /^\/api\/v1\/devices\/settings$/;

async function openAdminGroup(page: Page): Promise<void> {
  const group = sidebar(page).getByRole('button', { name: 'Admin', exact: true });
  await expect(group, 'the Admin menu group').toBeVisible();
  if ((await group.getAttribute('aria-expanded')) === 'false') await group.click();
  await expect(group).toHaveAttribute('aria-expanded', 'true');
}

async function menuTo(page: Page, label: string, href: string): Promise<void> {
  await openAdminGroup(page);
  await sidebar(page).locator(`a[href="${href}"]`).filter({ hasText: label }).first().click();
  await expect(page).toHaveURL(new RegExp(`${esc(href)}$`));
}

const rowOf = (page: Page, needle: string) => main(page).locator('tbody tr').filter({ hasText: needle }).first();

/** Approves a rule draft as another person (configuration.approve; the drafter can never approve it, DS3). */
async function approveDraft(approver: Page, versionId: string): Promise<void> {
  const r = await apiJson(approver, 'POST', `/api/v1/rules/versions/${versionId}/approve`, {});
  expect(r.status, JSON.stringify(r.body)).toBeLessThan(300);
}

/** Saves the download window through the API and has the second administrator approve it (teardown restore). */
async function restoreHorizon(admin: Page, approver: Page, days: number): Promise<void> {
  if ((await settingsNow(admin)).horizonDays === days) return;
  const put = await apiJson<{ status: string; versionId: string }>(admin, 'PUT', '/api/v1/devices/settings', { horizonDays: days });
  expect(put.status, JSON.stringify(put.body)).toBe(200);
  await approveDraft(approver, put.body.versionId);
  expect((await settingsNow(admin)).horizonDays).toBe(days);
}

test.beforeEach(async () => { await skipUnlessServedAsync(); });

test('MR8-21 chained: registry -> device -> revoke with the unsynced count -> mobile settings saved as a draft and approved by a second administrator', async ({ browser }: { browser: Browser }) => {
  const { ctx, page } = await as(browser, ADMIN);
  const net = watch(page);
  await revokeLeftovers(page, PREFIX);
  const name = `${PREFIX} ${stamp}`;
  const reg: Registered = await registerDevice(page, name, 3);
  const second = await secondAdmin(page, browser, stamp);
  const { ctx: ctx2, page: approver } = await asPerson(browser, second);
  const before = await settingsNow(page);
  try {
    // --- the registry, reached through the menu; the row shows the API truth
    await menuTo(page, 'Devices', '/admin/devices');
    await expect(main(page).getByRole('heading', { name: 'Devices', level: 1 })).toBeVisible();
    const truth = (await device(page, reg.id)).row;
    expect(truth.unsyncedCount).toBe(3);
    const row = rowOf(page, name);
    await expect(row).toBeVisible();
    await expect(row).toContainText(TECH.name);
    await expect(row).toContainText('Android');
    await expect(row).toContainText(truth.appVersion!);
    await expect(row).toContainText(/(^|\D)3(\D|$)/);
    await expect(row).toContainText('Active');
    await net.check('registry');

    // --- the device page and the revoke (the dialog states the unsynced count; the reason is required)
    // Run 13 R5 FX13-5: the row also has the "Open ..." link whose name contains the device name; the name link by its exact name
    await row.getByRole('link', { name, exact: true }).click();
    await expect(page).toHaveURL(new RegExp(`/admin/devices/${reg.id}$`));
    await expect(main(page).getByRole('heading', { name, level: 1 })).toBeVisible();
    await main(page).getByRole('button', { name: 'Revoke device', exact: true }).click();
    const dialog = page.getByRole('alertdialog').or(page.getByRole('dialog')).first();
    await expect(dialog).toContainText(/(^|\D)3(\D|$)/);
    await dialog.getByLabel(/^Reason/).fill(`E2E revoke ${stamp}: tablet reported missing`);
    await dialog.getByRole('button', { name: 'Revoke device', exact: true }).click();
    await expect.poll(async () => (await device(page, reg.id)).row.status, 'API: the device is revoked').toBe('revoked');
    expect((await device(page, reg.id)).revokedReason).toContain(`E2E revoke ${stamp}`);
    await expect(main(page)).toContainText('Revoked');
    await net.check('device revoke');

    // --- mobile settings: a changed download window is saved as a DRAFT (K8-49), in force only after a second administrator approves
    await menuTo(page, 'Mobile settings', '/admin/devices/settings');
    await expect(main(page).getByRole('heading', { name: 'Mobile settings', level: 1 })).toBeVisible();
    const form = page.locator('form[data-ww-form="dev-settings"]');
    const horizon = form.getByLabel(/download window/i);
    await expect(horizon).toHaveValue(String(before.horizonDays));
    const next = before.horizonDays === 7 ? 6 : 7;
    await horizon.fill(String(next));
    const saved = page.waitForResponse((r) => new URL(r.url()).pathname === '/api/v1/devices/settings' && r.request().method() === 'PUT');
    await form.getByRole('button', { name: 'Save settings' }).click();
    const res = await saved;
    expect(res.status()).toBe(200);
    const draft = (await res.json()) as { status: string; versionId: string };
    expect(draft.status).toBe('pending_approval');
    await expect(main(page)).toContainText(/waiting for approval|awaiting approval|pending approval/i);
    expect((await settingsNow(page)).horizonDays, 'API: not in force before the approval').toBe(before.horizonDays);
    await approveDraft(approver, draft.versionId);
    expect((await settingsNow(page)).horizonDays, 'API: in force after a different administrator approved').toBe(next);
    await page.reload();
    await expect(page.locator('form[data-ww-form="dev-settings"]').getByLabel(/download window/i)).toHaveValue(String(next));
    await net.check('mobile settings');
  } finally {
    await restoreHorizon(page, approver, before.horizonDays);
    await revokeLeftovers(page, PREFIX);
    await reg.api.dispose();
    await ctx2.close();
    await ctx.close();
  }
});

test('PLT-19-R8-AC3 negative: an out-of-range download window is refused at the field with the bound, and nothing changes', async ({ browser }) => {
  const { ctx, page } = await as(browser, ADMIN);
  const net = watch(page);
  net.allow('PUT', SETTINGS_BAD, [422]);
  const before = await settingsNow(page);
  await page.goto('/admin/devices/settings');
  const form = page.locator('form[data-ww-form="dev-settings"]');
  const horizon = form.getByLabel(/download window/i);
  await horizon.fill('400');
  await form.getByRole('button', { name: 'Save settings' }).click();
  await expect(form).toContainText(/between 1 and \d+ days/);
  await expect(horizon).toHaveAttribute('aria-invalid', 'true');
  expect(await settingsNow(page), 'API: nothing changed').toEqual(before);
  await net.check('settings negative');
  await ctx.close();
});

test('@phone MR8-21-AC5: the registry, a device page and the settings work at 320 px without sideways scroll', async ({ browser }) => {
  const { ctx, page } = await as(browser, ADMIN, 320);
  const name = `${PREFIX} phone ${stamp}`;
  const reg = await registerDevice(page, name, 1);
  try {
    await page.goto('/admin/devices');
    await expect(main(page).getByRole('heading', { name: 'Devices', level: 1 })).toBeVisible();
    await expect(rowOf(page, name)).toBeVisible();
    await fitsWidth(page, 'devices registry');
    await page.goto(`/admin/devices/${reg.id}`);
    await expect(main(page).getByRole('heading', { name, level: 1 })).toBeVisible();
    await expect(main(page).getByRole('button', { name: 'Revoke device', exact: true })).toBeVisible();
    await fitsWidth(page, 'device page');
    await page.goto('/admin/devices/settings');
    await expect(page.locator('form[data-ww-form="dev-settings"]').getByLabel(/download window/i)).toBeVisible();
    await fitsWidth(page, 'mobile settings');
  } finally {
    await revokeLeftovers(page, PREFIX);
    await reg.api.dispose();
    await ctx.close();
  }
});
