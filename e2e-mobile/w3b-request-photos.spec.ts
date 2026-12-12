// Run 8 WIRING ROUND W3b mobile half (QA Engineer, tests first, RED; register K8-91 items 6-7, K8-92, K8-93).
//   W3b-1 MR8-19-AC1: My day -> tab "New" -> Request mode -> asset AST-000005 (downloaded: it rides the tech's My day order)
//         + "What is wrong" -> "Add photo" x2 ("From library", synthetic canvases) -> the form reads "2 photos" -> OFFLINE
//         -> Save -> "Draft XXXX" + "No connection: N saved on this device" -> ONLINE -> the request op is sent and its
//         FIRST response is lost (the server applied it; the phone saw a reset) -> the replay makes ONE request under the
//         phone's client id, and the server's GET /api/v1/requests/{id}/attachments lists exactly 2 photos, each POSTed
//         with a UUID v7 clientFileId and only AFTER the request op was applied (the parent op gates the photos, K8-92).
//   OWED, not asserted here (no contract yet): where the screen swaps "Draft XXXX" for the request reference after sync.
//
//   MOB-11-AC5 (daily quota) is NOT live here - left to mobile/src/screens-tests/w3b-quota-request.test.tsx (Q1, Q2):
//     the app reads uploadQuotaMbPerDay from GET /api/v1/mobile/config, served from rule set "mobile.sync", key
//     "upload_quota_mb_per_day" (MobileSettingBounds.UploadQuotaMbPerDay, fallback 500). Its smallest settable value is
//     50 MB (PUT /devices/settings refuses below with 422; every read clamps to [50, 4096]), and a change is a rule DRAFT
//     that a DIFFERENT administrator must approve (POST /rules/versions/{id}/approve). With photos compressed to
//     <= 1.5 MB and 10 per record, reaching 50 MB in one device day takes ~35+ real uploads over 4+ records before the
//     one photo that pauses - and the count is the device's own accounting, so it cannot be pre-filled from outside.
//     One photo against the minimum quota can never show "Photo upload paused: daily limit".
// Every hop after sign-in is a TAP on the real screens; the administrator API (web 4430) is only set-up and server truth.
// All images are synthetic canvases - never a real person's photo.
import { expect, test, type Page } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { TechEmail, adminAsync, ensureEnrolledAsync, items, mobileSignInAsync, revokeWebInstallsAsync, userIdAsync, type Api, type Order } from './support-w1';
import { expectMyDayAsync, heading, retireOrderAsync, tapAsync, tapTabAsync, vis } from './support-w2';
import { syntheticImageAsync, type Attachment } from './support-w3';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

const Uuid7 = /^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;
const AssetCode = 'AST-000005'; // seeded "Air handling unit 1", North Plant / Building A / Roof (synthetic seed)

/** A My day order (due two days ago, approved, assigned) that CARRIES the asset, so the device downloads the asset (K8-67 2). */
async function myDayOrderWithAssetAsync(api: Api, userIds: string[], title: string, assetId: string): Promise<Order> {
  const lk = await api<{ types: { valueId: string; code: string }[]; priorities: { valueId: string; code: string }[]; locations: { id: string }[] }>('GET', '/api/v1/work-orders/lookups');
  expect(lk.status, JSON.stringify(lk.body)).toBe(200);
  const type = lk.body.types.find(x => x.code === 'routine_pm') ?? lk.body.types[0];
  const priority = lk.body.priorities.find(p => p.code === 'routine') ?? lk.body.priorities[0];
  const due = new Date(Date.now() - 2 * 86_400_000).toISOString().slice(0, 10);
  const made = await api<{ id: string; number: string; rowVersion: number }>('POST', '/api/v1/work-orders',
    { title, description: 'W3b request photos e2e (synthetic)', typeId: type.valueId, priorityId: priority.valueId, locationId: lk.body.locations[0].id, assetIds: [assetId], dueDate: due });
  expect(made.status, JSON.stringify(made.body)).toBe(201);
  const approved = await api('POST', `/api/v1/work-orders/${made.body.id}/transitions`, { transition: 'approve', rowVersion: made.body.rowVersion });
  expect(approved.status, JSON.stringify(approved.body)).toBe(200);
  const assigned = await api('POST', `/api/v1/work-orders/${made.body.id}/assignments`, { userIds, teamId: null, acknowledgeWarnings: true, reason: 'E2E W3b set-up' });
  expect(assigned.status, JSON.stringify(assigned.body)).toBe(200);
  return { id: made.body.id, number: made.body.number, title };
}

async function requestAttachmentsAsync(api: Api, requestId: string): Promise<Attachment[]> {
  const r = await api<unknown>('GET', `/api/v1/requests/${requestId}/attachments`);
  expect(r.status, `GET /requests/${requestId}/attachments: ${JSON.stringify(r.body)}`).toBe(200);
  return items<Attachment>(r.body);
}

/** "Add photo" on the form (K8-92 (1)); it may offer the scr-mob-camera sources or open the library itself (contract R-a). */
async function addPhotoOnFormAsync(page: Page, file: { name: string; mimeType: string; buffer: Buffer }): Promise<void> {
  const add = vis(page.getByRole('button', { name: 'Add photo', exact: true }));
  await expect(add, 'scr-mob-request-new Request mode: a control "Add photo" (K8-92 (1), label from scr-mob-step)').toBeVisible({ timeout: 10_000 });
  const chooser = page.waitForEvent('filechooser', { timeout: 10_000 });
  await add.click();
  const library = vis(page.getByRole('button', { name: 'From library', exact: true }));
  if (await library.isVisible({ timeout: 1_500 }).catch(() => false)) await library.click(); // the scr-mob-camera source
  await (await chooser).setFiles(file);
}

type Seen = { at: number; status: number; clientFileId: string | null };

test('W3b-1 MR8-19-AC1: a request made offline with 2 photos reaches the server once, with both photos once', async ({ page, context, browser }) => {
  test.setTimeout(480_000);
  const a = await syntheticImageAsync(browser, { width: 1200, height: 900, fill: '#2f4f4f' });
  const b = await syntheticImageAsync(browser, { width: 900, height: 1200, type: 'image/png', fill: '#b8860b' });
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  const found = await admin.api<{ items: { id: string; shortCode: string; name: string }[] }>('GET', `/api/v1/assets?search=${AssetCode}&pageSize=5`);
  const asset = found.body.items.find(x => x.shortCode === AssetCode);
  expect(asset, `precondition: seeded asset ${AssetCode}: ${JSON.stringify(found.body)}`).toBeDefined();
  const order = await myDayOrderWithAssetAsync(admin.api, [techId], `W3b request photos ${Date.now()}`, asset!.id);
  const description = `W3b leak under ${AssetCode} ${Date.now()} (synthetic)`;

  // what the PHONE sends: the request op (its client id; the FIRST response is lost) and the photo POSTs
  let requestId: string | null = null;
  let appliedAt: number | null = null;
  let requestPosts = 0;
  const photoPosts: Seen[] = [];
  await page.route('**/api/v1/requests', async r => {
    const body = r.request().method() === 'POST' ? (r.request().postDataJSON() as { id?: string; description?: string } | null) : null;
    if (body?.description !== description) { await r.continue(); return; }
    requestPosts += 1;
    requestId ??= body.id ?? null;
    const resp = await r.fetch(); // the server applies it ...
    if (resp.status() < 300) appliedAt ??= Date.now();
    if (requestPosts === 1) { await r.abort('connectionreset'); return; } // ... and the phone never hears back the first time
    await r.fulfill({ response: resp });
  });
  page.on('response', async r => {
    const req = r.request();
    if (req.method() !== 'POST' || !/\/api\/v1\/requests\/[^/]+\/attachments$/.test(new URL(r.url()).pathname)) return;
    const raw = req.postDataBuffer()?.toString('latin1') ?? '';
    const m = /name="clientFileId"\r\n(?:[^\r\n]+\r\n)*\r\n([0-9a-fA-F-]{36})/.exec(raw);
    photoPosts.push({ at: Date.now(), status: r.status(), clientFileId: m ? m[1].toLowerCase() : null });
  });

  try {
    await revokeWebInstallsAsync(admin.api, [techId]);
    await mobileSignInAsync(page, TechEmail);
    await expectMyDayAsync(page);
    await expect(vis(page.getByTestId('ww-myday-row').filter({ hasText: order.number })), 'the order carrying the asset is downloaded').toBeVisible({ timeout: 60_000 });

    // ONLINE (the web export loads a route's code on first visit): tab "New", Request mode, the form
    // New is the FIRST store screen opened after sign-in (the first-lookup defect: w3b-first-lookup.test.tsx)
    await tapTabAsync(page, 'New');
    await expect(heading(page, /^New\b/), 'scr-mob-request-new heading "New"').toBeVisible({ timeout: 20_000 });
    const requestMode = vis(page.getByRole('button', { name: 'Request', exact: true }));
    if (await requestMode.isVisible().catch(() => false)) await requestMode.click(); // offered only with work_orders.create
    await vis(page.getByTestId('ww-request-asset')).fill(AssetCode);
    await expect(vis(page.getByText(new RegExp(`${AssetCode}\\b.*Air handling unit 1`))), 'the asset resolves from the LOCAL index').toBeVisible({ timeout: 20_000 });
    await vis(page.getByTestId('ww-request-description')).fill(description);

    await addPhotoOnFormAsync(page, { name: 'synthetic-leak-a.jpg', mimeType: 'image/jpeg', buffer: a });
    await addPhotoOnFormAsync(page, { name: 'synthetic-leak-b.png', mimeType: 'image/png', buffer: b });
    await expect(vis(page.getByText(/^2 photos\b/)), 'the form reads "2 photos" (as scr-mob-camera does)').toBeVisible({ timeout: 30_000 });

    // OFFLINE before Save: saved on the device, wearing its provisional label (scr-mob-request-new "Created offline")
    await context.setOffline(true);
    await vis(page.getByRole('button', { name: 'Save', exact: true })).click();
    await expect(vis(page.getByText(/\bDraft [A-Z0-9]{4}\b/)), 'the provisional label "Draft XXXX"').toBeVisible({ timeout: 20_000 });
    await expect(vis(page.getByText(/saved on this device/i)), 'the strip: "No connection: N saved on this device"').toBeVisible({ timeout: 20_000 });
    expect(requestPosts, 'nothing left the phone while offline').toBe(0);
    expect(photoPosts, 'no photo left the phone while offline').toHaveLength(0);

    // ONLINE: Sync (strip "Details" -> Sync -> "Sync now"); the first request response is lost, a later pass replays it
    await context.setOffline(false);
    await tapAsync(page, 'Details', 'the sync strip "Details" (K8-89) -> Sync');
    await expect(heading(page, /^Sync\b/)).toBeVisible({ timeout: 20_000 });
    const syncNow = async () => { await vis(page.getByText('Sync now', { exact: true })).click({ timeout: 5_000 }).catch(() => undefined); };
    await syncNow();
    await expect.poll(async () => { if (requestPosts < 2) await syncNow(); return requestPosts; },
      { timeout: 120_000, intervals: [5_000, 10_000], message: 'the request op is re-sent after its lost response' }).toBeGreaterThanOrEqual(2);
    expect(requestId, 'the request op carries its client id').not.toBeNull();
    const got = await admin.api<{ id: string; description: string }>('GET', `/api/v1/requests/${requestId}`);
    expect(got.status, `ONE request under the phone's client id: ${JSON.stringify(got.body)}`).toBe(200);
    expect(got.body.description).toBe(description);

    // the photos ride the upload queue behind the applied request op (K8-92 contract), each once
    await expect.poll(async () => { await syncNow(); return (await requestAttachmentsAsync(admin.api, requestId!)).length; },
      { timeout: 150_000, intervals: [10_000], message: 'GET /requests/{id}/attachments lists the 2 photos from the phone' }).toBe(2);
    const listed = await requestAttachmentsAsync(admin.api, requestId!);
    expect(listed.every(x => x.photo), JSON.stringify(listed)).toBe(true);
    const ok = photoPosts.filter(p => p.status === 201 || p.status === 200);
    const cids = [...new Set(ok.map(p => p.clientFileId))];
    expect(cids.every(c => c !== null && Uuid7.test(c)), `each photo POST carries a UUID v7 clientFileId: ${JSON.stringify(photoPosts)}`).toBe(true);
    expect(cids, 'two distinct photos').toHaveLength(2);
    expect(appliedAt, 'the request op was applied').not.toBeNull();
    expect(photoPosts.every(p => p.at >= appliedAt!), `no photo POST before the request op was applied: ${JSON.stringify({ appliedAt, photoPosts })}`).toBe(true);
    await page.waitForTimeout(5_000);
    expect(await requestAttachmentsAsync(admin.api, requestId!), 'still exactly 2 - nothing sent twice').toHaveLength(2);
  } finally {
    await page.unroute('**/api/v1/requests').catch(() => undefined);
    await context.setOffline(false).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});
