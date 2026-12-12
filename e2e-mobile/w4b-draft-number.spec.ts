// Run 8 WIRING ROUND W4b (QA Engineer, tests first, RED): the provisional "Draft XXXX" label is swapped for the server's
// number once the create is APPLIED (MOB-08-R8-AC1, MR8-19; K8-94 (4) - the mockup "Saved as Draft A7F3" governs; K8-95 OPEN
// "the Draft label to real reference swap"), and a draft offers no action that needs the server id: "Available when sent"
// (MOB-08-R8-AC3). LIVE on the REAL screens (taps only after sign-in, K8-87); the admin API is set-up and server truth.
//   W4b-3 Request: New -> Request -> asset + "What is wrong" -> OFFLINE -> Save -> "Draft XXXX" -> ONLINE -> strip "Details" ->
//         Sync -> "Sync now" until the server holds the request -> Back to New: the request's referenceCode is shown and the
//         Draft label is gone (today the draft box keeps "Draft XXXX (number assigned when sent)" for ever).
//   W4b-4 Work order: New -> "Work order" -> title, type, priority, location -> OFFLINE -> Save -> "Draft XXXX" and
//         "Available when sent" (today absent) -> ONLINE -> Sync -> Back: the WO-nnnnnn number from the server, Draft gone.
import { expect, test, type Page } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { TechEmail, adminAsync, ensureEnrolledAsync, mobileSignInAsync, revokeWebInstallsAsync, userIdAsync, type Api } from './support-w1';
import { expectMyDayAsync, heading, myDayRow, retireOrderAsync, tapAsync, tapBackAsync, tapTabAsync, vis } from './support-w2';
import { AssetCode, lookupsAsync, requestOf, seededAssetAsync, w4bOrderAsync } from './support-w4b';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

const DraftLabel = /\bDraft [2-9A-HJ-NP-Z]{4}\b/; // R8-19 alphabet (no 0/O, 1/I)

/** Sync (from the strip "Details") and "Sync now" until `applied()` holds; then Back to the screen that pushed Sync. */
async function syncUntilAsync(page: Page, applied: () => Promise<boolean>, what: string): Promise<void> {
  await tapAsync(page, 'Details', 'the sync strip "Details" (K8-89) -> Sync');
  await expect(heading(page, /^Sync\b/)).toBeVisible({ timeout: 20_000 });
  const syncNow = async () => { await vis(page.getByText('Sync now', { exact: true })).click({ timeout: 5_000 }).catch(() => undefined); };
  await expect.poll(async () => { await syncNow(); return applied(); },
    { timeout: 120_000, intervals: [5_000, 10_000], message: `${what} reaches the server` }).toBe(true);
  await page.waitForTimeout(6_000); // one more pass after the apply: the screen may read the outcome after a pass
  await tapBackAsync(page);
}

async function signedInWithAssetAsync(page: Page, api: Api, techId: string, stamp: number) {
  const asset = await seededAssetAsync(api, AssetCode);
  const order = await w4bOrderAsync(api, [techId], `W4b draft ${stamp}`, { assetId: asset.id, locationId: asset.locationId });
  await revokeWebInstallsAsync(api, [techId]);
  await mobileSignInAsync(page, TechEmail);
  await expectMyDayAsync(page);
  await expect(myDayRow(page, order.number), 'the order carrying the asset is downloaded').toBeVisible({ timeout: 60_000 });
  return { asset, order };
}

test('W4b-3 MOB-08-R8-AC1 / MR8-19: a request saved offline as "Draft XXXX" shows its server reference after sync', async ({ page, context, browser }) => {
  test.setTimeout(420_000);
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  const stamp = Date.now();
  const description = `W4b draft swap ${stamp} (synthetic)`;
  let requestId: string | null = null;
  page.on('request', r => {
    if (r.method() !== 'POST' || !/\/api\/v1\/requests$/.test(new URL(r.url()).pathname)) return;
    const body = r.postDataJSON() as { id?: string; description?: string } | null;
    if (body?.description === description) requestId ??= body.id ?? null;
  });
  const { order } = await signedInWithAssetAsync(page, admin.api, techId, stamp);
  try {
    await tapTabAsync(page, 'New');
    await expect(heading(page, /^New\b/), 'scr-mob-request-new heading "New"').toBeVisible({ timeout: 20_000 });
    const requestMode = vis(page.getByRole('button', { name: 'Request', exact: true }));
    if (await requestMode.isVisible().catch(() => false)) await requestMode.click();
    await vis(page.getByTestId('ww-request-asset')).fill(AssetCode);
    await expect(vis(page.getByText(new RegExp(`${AssetCode}\\b.*Air handling unit 1`))), 'precondition: the asset resolves locally').toBeVisible({ timeout: 30_000 });
    await vis(page.getByTestId('ww-request-description')).fill(description);

    await context.setOffline(true);
    await vis(page.getByRole('button', { name: 'Save', exact: true })).click();
    const draft = vis(page.getByText(DraftLabel));
    await expect(draft, 'precondition: offline the request wears "Draft XXXX"').toBeVisible({ timeout: 20_000 });
    const code = DraftLabel.exec(await draft.innerText())![0];

    await context.setOffline(false);
    await syncUntilAsync(page, async () => requestId !== null && (await requestOf(admin.api, requestId)).status === 200, 'the request');
    const ref = (await requestOf(admin.api, requestId!)).referenceCode;
    expect(ref, 'the server gave the request its reference').toBeTruthy();

    await expect(heading(page, /^New\b/), 'back on New, where the draft was saved').toBeVisible({ timeout: 20_000 });
    await expect(vis(page.getByText(new RegExp(`\\b${ref!.replace(/[-]/g, '\\-')}\\b`))),
      `after the apply the screen shows the server reference ${ref} (MOB-08-R8-AC1) in place of ${code}`).toBeVisible({ timeout: 30_000 });
    await expect(page.getByText(code).filter({ visible: true }), `the provisional ${code} is no longer shown as the request's label`).toHaveCount(0);
  } finally {
    await context.setOffline(false).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});

test('W4b-4 MOB-08-R8-AC1/AC3: a work order created offline reads "Draft XXXX" with "Available when sent", then its WO number after sync', async ({ page, context, browser }) => {
  test.setTimeout(420_000);
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  const stamp = Date.now();
  const title = `W4b offline order ${stamp} (synthetic)`;
  let woId: string | null = null;
  page.on('request', r => {
    if (r.method() !== 'POST' || !/\/api\/v1\/work-orders$/.test(new URL(r.url()).pathname)) return;
    const body = r.postDataJSON() as { id?: string; title?: string } | null;
    if (body?.title === title) woId ??= body.id ?? null;
  });
  const lk = await lookupsAsync(admin.api);
  const { asset, order } = await signedInWithAssetAsync(page, admin.api, techId, stamp);
  const type = lk.types.find(x => x.code === 'routine_pm') ?? lk.types[0];
  const priority = lk.priorities.find(p => p.code === 'routine') ?? lk.priorities[0];
  const location = lk.locations.find(l => l.id === asset.locationId) ?? lk.locations[0];
  try {
    await tapTabAsync(page, 'New');
    await expect(heading(page, /^New\b/)).toBeVisible({ timeout: 20_000 });
    const woMode = vis(page.getByRole('button', { name: 'Work order', exact: true }));
    await expect(woMode, 'precondition: a technician holds work_orders.create - "Work order" is offered').toBeVisible({ timeout: 30_000 });
    await woMode.click();
    await vis(page.getByTestId('ww-request-description')).fill(title);
    await vis(page.getByRole('button', { name: type.label, exact: true })).click();
    await vis(page.getByRole('button', { name: priority.label, exact: true })).click();
    await vis(page.getByRole('button', { name: location.name, exact: true })).click();

    await context.setOffline(true);
    await vis(page.getByRole('button', { name: 'Save', exact: true })).click();
    const draft = vis(page.getByText(DraftLabel));
    await expect(draft, 'precondition: offline the work order wears "Draft XXXX"').toBeVisible({ timeout: 20_000 });
    const code = DraftLabel.exec(await draft.innerText())![0];
    // MOB-08-R8-AC3: no label / QR / print for a draft - the screen says "Available when sent"
    await expect.soft(vis(page.getByText(/Available when sent/)), 'MOB-08-R8-AC3 "Available when sent" on the draft').toBeVisible({ timeout: 10_000 });
    await expect.soft(page.getByRole('button', { name: /label|QR|print/i }).filter({ visible: true }), 'no label, QR or print action for a draft').toHaveCount(0);

    await context.setOffline(false);
    await syncUntilAsync(page, async () => woId !== null && (await admin.api('GET', `/api/v1/work-orders/${woId}`)).status === 200, 'the work order');
    const wo = await admin.api<{ number: string }>('GET', `/api/v1/work-orders/${woId}`);
    expect(wo.body.number, 'the server numbered the work order').toMatch(/^WO-\d+/);

    await expect(heading(page, /^New\b/), 'back on New, where the draft was saved').toBeVisible({ timeout: 20_000 });
    await expect(vis(page.getByText(new RegExp(`\\b${wo.body.number}\\b`))),
      `after the apply the screen shows ${wo.body.number} (MOB-08-R8-AC1) in place of ${code}`).toBeVisible({ timeout: 30_000 });
    await expect(page.getByText(code).filter({ visible: true }), `the provisional ${code} is no longer shown`).toHaveCount(0);
  } finally {
    await context.setOffline(false).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    if (woId !== null) {
      // the technician's order is a Draft on the server: cancel it so it never clutters a list (best effort)
      const v = await admin.api<{ rowVersion: number }>('GET', `/api/v1/work-orders/${woId}`).catch(() => null);
      if (v?.status === 200) await admin.api('POST', `/api/v1/work-orders/${woId}/transitions`, { transition: 'cancel', rowVersion: v.body.rowVersion, reasonText: 'E2E W4b clean-up' }).catch(() => undefined);
    }
    await admin.ctx.close();
  }
});
