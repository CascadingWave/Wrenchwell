// Run 8 WIRING ROUND W1 (QA, RED): refusal routing walked live on the REAL screens (K8-85 items 4-6).
//   1. MOB-24-R8-AC4: a closeout queued OFFLINE on scr-mob-closeout (Close out -> Use usual result -> Send) on an order a
//      supervisor then CLOSES (admin API). Back online the server answers 409 wo_sealed; the device must show a TERMINAL
//      state with the server's reason - "closed while you were offline" (AC wording) - and never "Waiting to send" forever.
//   2. MOB-21-AC4 / MR8-19-AC3 / MR8-15: a closeout queued OFFLINE on an order then REASSIGNED away from the technician
//      (admin API). Back online the server refuses it (403/404: authority lost); the entry must reach the SERVER
//      quarantine (asserted as the administrator: GET /api/v1/devices/quarantine lists an item for this order), not sit
//      only in a local 'quarantined' state no administrator can see.
// The closeout route is opened by URL (/wo/<id>/closeout; allowed until W2 navigation lands); /sync is warmed online
// and opened in-app (the web export loads a route's code on first visit).
import { expect, test, type Page } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import {
  AdminEmail, TechEmail, adminAsync, assignedOrderAsync, ensureEnrolledAsync, items, mobileSignInAsync, softNavigateAsync,
  revokeWebInstallsAsync, supervisorClosesAsync, userIdAsync, warmRoutesAsync, type Api,
} from './support-w1';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

/** The REAL three taps of scr-mob-closeout, made while the context is offline; ends on "Saved on this device". */
async function closeoutOfflineAsync(page: Page, id: string): Promise<void> {
  await page.getByText('Use usual result').click();
  await page.getByText('Send', { exact: true }).click();
  await expect(page.getByText(/Saved on this device/).first()).toBeVisible();
}

/** Records every closeout answer the phone receives (status + problem code): evidence the device really sent the op. */
function watchCloseouts(page: Page, id: string): { status: number; code?: string }[] {
  const seen: { status: number; code?: string }[] = [];
  page.on('response', async r => {
    if (!r.url().includes(`/work-orders/${id}/closeout`) || r.request().method() !== 'POST') return;
    const body = await r.json().catch(() => ({})) as { code?: string };
    seen.push({ status: r.status(), code: body.code });
  });
  return seen;
}

/** Back online on the sync center; "Sync now" starts a pass instead of waiting out the offline backoff. */
async function syncNowAsync(page: Page): Promise<void> {
  await softNavigateAsync(page, '/sync');
  await page.getByText('Sync now').click();
}

async function openCloseoutOnlineAsync(page: Page, id: string): Promise<void> {
  await softNavigateAsync(page, `/wo/${id}/closeout`); // in-app: a reload is a NEW install on the web target
  await expect(page.getByText('Use usual result')).toBeVisible({ timeout: 20_000 });
  await warmRoutesAsync(page, ['/sync'], `/wo/${id}/closeout`);
  await expect(page.getByText('Use usual result')).toBeVisible();
}

test('MOB-24-R8-AC4: a closeout queued offline on an order closed meanwhile ends in a terminal "closed while you were offline" state, never waiting forever', async ({ page, context, browser }) => {
  test.setTimeout(240_000);
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const aId = await userIdAsync(admin.api, TechEmail);
  const order = await assignedOrderAsync(admin.api, [aId], `W1 sealed meanwhile ${Date.now()}`);
  await revokeWebInstallsAsync(admin.api, [aId]);

  await mobileSignInAsync(page, TechEmail);
  const answers = watchCloseouts(page, order.id);
  await openCloseoutOnlineAsync(page, order.id);
  await context.setOffline(true);
  await closeoutOfflineAsync(page, order.id);

  // meanwhile the supervisor closes the order (API truth: it is sealed)
  await supervisorClosesAsync(admin.api, order.id);

  await context.setOffline(false);
  await syncNowAsync(page);
  // observed precondition: the phone sent the closeout and the server refused it as sealed
  await expect.poll(() => answers.map(a => `${a.status} ${a.code}`), { timeout: 60_000 }).toContain('409 wo_sealed');
  // MOB-24-R8-AC4 wording + the server's own reason (CloseoutService 409 wo_sealed detail)
  await expect(page.getByText(/closed while you were offline/i).first()).toBeVisible({ timeout: 60_000 });
  await expect(page.getByText(/cannot be completed again/i).first()).toBeVisible();
  await expect(page.getByText(/waiting to send/i)).toHaveCount(0);
  await admin.ctx.close();
});

test('MOB-21-AC4 / MR8-19-AC3: a closeout queued offline on an order reassigned away reaches the SERVER quarantine', async ({ page, context, browser }) => {
  test.setTimeout(240_000);
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const aId = await userIdAsync(admin.api, TechEmail);
  const adminId = await userIdAsync(admin.api, AdminEmail);
  const order = await assignedOrderAsync(admin.api, [aId], `W1 authority lost ${Date.now()}`);
  await revokeWebInstallsAsync(admin.api, [aId]);
  const before = await quarantineFor(admin.api, order.id);
  expect(before, 'no quarantine item for this order before the run').toHaveLength(0);

  await mobileSignInAsync(page, TechEmail);
  const answers = watchCloseouts(page, order.id);
  await openCloseoutOnlineAsync(page, order.id);
  await context.setOffline(true);
  await closeoutOfflineAsync(page, order.id);

  // meanwhile the planner reassigns the order away from the technician (authority lost)
  const view = await admin.api<{ assignees?: { assignmentId: string; userId: string | null }[] }>('GET', `/api/v1/work-orders/${order.id}`);
  const mine = (view.body.assignees ?? []).find(a => a.userId === aId);
  expect(mine, `the order view lists the technician's assignment: ${JSON.stringify(view.body.assignees)}`).toBeTruthy();
  const moved = await admin.api('POST', `/api/v1/work-orders/${order.id}/assignments/${mine!.assignmentId}/reassign`,
    { userId: adminId, teamId: null, acknowledgeWarnings: true, reason: 'E2E W1 authority lost while offline' });
  expect(moved.status, JSON.stringify(moved.body)).toBe(200);

  await context.setOffline(false);
  await syncNowAsync(page);
  // observed precondition: the phone sent it and the server refused it for lost authority (403 or 404) ...
  await expect.poll(() => answers.some(a => a.status === 403 || a.status === 404), { timeout: 60_000 }).toBe(true);
  // ... then the SERVER must hold it for an administrator (today it is parked on the phone only)
  await expect.poll(async () => (await quarantineFor(admin.api, order.id)).length,
    { timeout: 60_000, message: 'the refused closeout reaches GET /api/v1/devices/quarantine (MR8-19-AC3 / MR8-15)' }).toBe(1);
  const [item] = await quarantineFor(admin.api, order.id);
  expect(item.status).toBe('held');
  expect(item.path).toContain(`/work-orders/${order.id}/closeout`);
  await admin.ctx.close();
});

type QItem = { id: string; path: string; status: string; reasonCode: string; recordLabel?: string | null };
async function quarantineFor(api: Api, orderId: string): Promise<QItem[]> {
  const q = await api<unknown>('GET', '/api/v1/devices/quarantine');
  expect(q.status, JSON.stringify(q.body)).toBe(200);
  return items<QItem>(q.body).filter(i => i.path.includes(orderId));
}
