// Run 8 WIRING ROUND W4a (QA Engineer, tests first, RED): conflicts walked LIVE on the REAL screens (K8-85 audit item 7:
// "the device never POSTs /mobile/sync/conflicts; the Keep mine reason has no server field; Keep theirs is local only; the
// decision and reason never come back; the planner's conflict list is always empty").
// Scott's ruling (K8-87): wiring is proved only by a live check or an e2e through the REAL screens - every phone hop after
// sign-in is a TAP (support-w2), never page.goto/softNavigate.
//
// The conflict is a real one: the technician changes the work order's STATUS offline ("Start work" on scr-mob-wo-status,
// queued with the order's rowVersion) while the office changes the same field (the administrator API starts the order).
// Back online the server answers the queued transition 412 (WorkOrderService.TransitionAsync: stale rowVersion, with the
// current order) and the device parks it as a conflict (queue/index.ts 412 -> conflict).
//
// Contract (sources):
//   MR8-18-AC1 / MOB-09-R8-AC2 - "Keep mine" with a reason RAISES the conflict on the server: POST
//     /api/v1/mobile/sync/conflicts (MobileSyncEndpoints.cs) {recordType "work_order", recordId, field, deviceValue,
//     serverValue, + the technician's reason}; GET /api/v1/sync-conflicts (planner, work_orders.edit) lists it OPEN with
//     both values and the reason (field name pinned here: deviceReason - see W4aConflictTests.cs; ruling owed).
//   scr-dev-conflicts (web 4430, /admin/devices/conflicts): the row (record = WO number) -> Resolve -> "Technician value"
//     -> "Reason (required)" -> Resolve.
//   scr-mob-conflict s2 / scr-mob-sync s4 (mockup wording): while open "Waiting for planner"; after the planner decides,
//     the phone (after its next sync) shows "Resolved by the planner" and "Reason: <the planner's reason>".
//   MR8-18-AC2 - "Keep theirs" clears it on the phone AND is recorded on the server: the sync-conflicts row for the order
//     with status "resolved_server" and the device value kept.
import { expect, test, type Browser, type Page } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import {
  TechEmail, WebBase, adminAsync, ensureEnrolledAsync, items, mobileSignInAsync, revokeWebInstallsAsync, userIdAsync,
  type Api, type Order,
} from './support-w1';
import {
  expectDetailAsync, expectMyDayAsync, heading, myDayOrderAsync, openOrderFromMyDayAsync, retireOrderAsync, tapAsync, tapBackAsync,
  tapTabAsync, vis,
} from './support-w2';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

const cleanups: Array<() => Promise<void>> = [];
test.afterEach(async () => { while (cleanups.length > 0) await cleanups.pop()!().catch(() => undefined); });

type ConflictRow = {
  id: string; recordType: string; recordId: string; field: string; status: string;
  deviceValue: unknown; serverValue: unknown; deviceReason?: string | null; resolutionReason?: string | null; workOrderNumber?: string | null;
};

async function conflictsFor(api: Api, orderId: string): Promise<ConflictRow[]> {
  const r = await api<unknown>('GET', '/api/v1/sync-conflicts');
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return items<ConflictRow>(r.body).filter(c => c.recordId === orderId);
}

/** Every answer the phone gets to its transition POSTs for the order, and every conflict it raises. */
function watch(page: Page, orderId: string): { transitions: number[]; raised: { status: number; body: string }[] } {
  const seen = { transitions: [] as number[], raised: [] as { status: number; body: string }[] };
  page.on('response', r => {
    const req = r.request();
    if (req.method() !== 'POST') return;
    if (r.url().includes(`/work-orders/${orderId}/transitions`)) seen.transitions.push(r.status());
    if (r.url().includes('/mobile/sync/conflicts')) seen.raised.push({ status: r.status(), body: req.postData() ?? '' });
  });
  return seen;
}

/**
 * Sign-in -> My day; warms Sync online (the web export loads a route's code on first visit) by TAPPING the tab; opens the
 * order and its "Change status" screen online; then offline "Start work" -> "Saved on this device, not yet sent"; the
 * office starts the same order meanwhile; back online the technician taps back to Sync and "Sync now"; the server answers
 * 412 and the Sync screen lists the entry as a conflict. Ends on the Sync screen.
 */
async function conflictOnPhoneAsync(page: Page, browser: Browser, tag: string): Promise<{ order: Order; api: Api; seen: ReturnType<typeof watch>; newPage: () => Promise<Page> }> {
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  const order = await myDayOrderAsync(admin.api, [techId], `W4a ${tag} ${Date.now()}`);
  cleanups.push(async () => { await retireOrderAsync(admin.api, order.id); await admin.ctx.close(); });
  await revokeWebInstallsAsync(admin.api, [techId]);
  const seen = watch(page, order.id);

  await mobileSignInAsync(page, TechEmail);
  await expectMyDayAsync(page);
  await tapTabAsync(page, 'Sync'); // warm the Sync route online
  await expect(vis(page.getByText('Sync now'))).toBeVisible({ timeout: 20_000 });
  await tapTabAsync(page, 'My day');
  await openOrderFromMyDayAsync(page, order.number);
  await tapAsync(page, 'Change status', 'scr-mob-wo-detail row "Change status"');
  const start = vis(page.getByRole('button', { name: /^Start work$/ }));
  await expect(start, 'scr-mob-wo-status offers "Start work" on the Approved order (precondition)').toBeVisible({ timeout: 20_000 });

  await page.context().setOffline(true);
  await start.click();
  await expect(vis(page.getByText(/Saved on this device/)), 'the status change is queued offline (WOM-36-AC2)').toBeVisible();

  // meanwhile the OFFICE changes the same field: the order is started from the office (rowVersion moves on)
  const before = await admin.api<{ rowVersion: number }>('GET', `/api/v1/work-orders/${order.id}`);
  const started = await admin.api('POST', `/api/v1/work-orders/${order.id}/transitions`, { transition: 'start', rowVersion: before.body.rowVersion, gateReason: null });
  expect(started.status, `office start: ${JSON.stringify(started.body)}`).toBe(200);

  await page.context().setOffline(false);
  await tapBackAsync(page);
  await expectDetailAsync(page, order.number);
  await tapBackAsync(page);
  await expectMyDayAsync(page);
  await tapTabAsync(page, 'Sync');
  await vis(page.getByText('Sync now')).click();
  // observed precondition: the phone sent the stale transition and the server answered 412
  await expect.poll(() => seen.transitions, { timeout: 60_000, message: 'the queued transition reaches the server and is answered 412' }).toContain(412);
  const row = vis(page.locator('[data-testid^="ww-op-"]').filter({ hasText: /conflict/i }));
  await expect(row, 'the Sync screen lists the parked entry as a conflict').toBeVisible({ timeout: 60_000 });
  return { order, api: admin.api, seen, newPage: () => admin.ctx.newPage() };
}

test('W4a-1 MOB-09-R8-AC2 / MR8-18-AC1: Keep mine with a reason reaches the planner, the planner resolves on scr-dev-conflicts, the phone shows the decision', async ({ page, browser }) => {
  test.setTimeout(300_000);
  const { order, api, seen, newPage } = await conflictOnPhoneAsync(page, browser, 'keep mine');
  const mine = `W4a keep mine ${Date.now()}: started on site before the office`;
  await expect(await conflictsFor(api, order.id), 'no server conflict for this order before Keep mine').toHaveLength(0);

  // the technician opens the conflict and keeps their value with a reason
  await vis(page.locator('[data-testid^="ww-op-"]').filter({ hasText: /conflict/i })).click();
  await tapAsync(page, 'Keep mine', 'scr-mob-conflict "Keep mine"');
  await page.getByTestId('ww-conflict-reason').filter({ visible: true }).first().fill(mine);
  await tapAsync(page, 'Send', 'the Keep mine reason is sent');

  // MOB-09-R8-AC2 / MR8-18-AC1: the device RAISES it on the server with the reason (RED today: it never POSTs it)
  await expect.poll(() => seen.raised.filter(r => r.body.includes(mine)).map(r => r.status), {
    timeout: 60_000, message: 'POST /api/v1/mobile/sync/conflicts carrying the Keep mine reason (audit item 7: the device never POSTs it)',
  }).toContain(200);
  // the planner's list shows it OPEN with both values and the reason
  const [open] = await conflictsFor(api, order.id);
  expect(open, 'GET /api/v1/sync-conflicts lists the conflict for this order').toBeTruthy();
  expect(open.status).toBe('open');
  expect(open.deviceValue, 'the technician value is kept').not.toBeNull();
  expect(open.serverValue, 'the office value is kept').not.toBeNull();
  expect(open.deviceReason, 'the Keep mine reason is kept on the server (ChecklistContracts/RaiseConflictRequest has no field today)').toBe(mine);
  // scr-mob-sync s4: while the planner has not decided, the phone says so
  // (the web stack keeps earlier screens mounted aria-hidden: the page's accessibility tree is what the person perceives)
  const onScreen = () => page.locator('body').ariaSnapshot();
  await expect.poll(onScreen, { timeout: 30_000, message: 'scr-mob-sync s4 "Waiting for planner"' }).toMatch(/Waiting for (the )?planner/i);

  // the planner resolves it on the REAL web screen (scr-dev-conflicts)
  const planner = await newPage();
  await planner.goto(`${WebBase}/admin/devices/conflicts`);
  await expect(planner.getByRole('heading', { name: 'Sync conflicts', level: 1 })).toBeVisible({ timeout: 20_000 });
  const tableRow = planner.locator('tr').filter({ has: planner.getByRole('rowheader', { name: order.number }) });
  await expect(tableRow, `scr-dev-conflicts lists ${order.number}`).toBeVisible({ timeout: 20_000 });
  await tableRow.getByRole('button', { name: /^Resolve/ }).click();
  await planner.getByLabel(/^Technician value/).check();
  const decided = `W4a planner kept the technician value ${Date.now()}`;
  await planner.getByLabel('Reason (required)').fill(decided);
  await planner.getByRole('button', { name: 'Resolve', exact: true }).click();
  await expect.poll(async () => (await conflictsFor(api, order.id))[0]?.status, { timeout: 20_000 }).toBe('resolved_device');
  await planner.close();

  // the phone shows the decision after its next sync (scr-mob-conflict s2 wording)
  await vis(page.getByText('Sync now')).click();
  await expect.poll(onScreen, { timeout: 60_000, message: 'scr-mob-conflict s2 "Resolved by the planner"' }).toContain('Resolved by the planner');
  await expect.poll(onScreen, { message: "the planner's reason reaches the phone" }).toContain(`Reason: ${decided}`);
});

test('W4a-2 MR8-18-AC2: Keep theirs clears the conflict on the phone and is recorded on the server (resolved_server, device value kept)', async ({ page, browser }) => {
  test.setTimeout(300_000);
  const { order, api } = await conflictOnPhoneAsync(page, browser, 'keep theirs');

  await vis(page.locator('[data-testid^="ww-op-"]').filter({ hasText: /conflict/i })).click();
  await tapAsync(page, 'Keep theirs', 'scr-mob-conflict "Keep theirs"');
  // the phone: back on Sync, the conflict is no longer waiting for a decision
  await expect(vis(page.getByText('Sync now'))).toBeVisible({ timeout: 20_000 });
  await expect(page.locator('[data-testid^="ww-op-"]').filter({ visible: true }).filter({ hasText: /conflict/i }),
    'Keep theirs clears the conflict on the phone').toHaveCount(0, { timeout: 30_000 });

  // the server records the decision (RED today: Keep theirs is a local withdrawal only, nothing reaches the server)
  await expect.poll(async () => (await conflictsFor(api, order.id)).map(c => c.status), {
    timeout: 60_000, message: 'GET /api/v1/sync-conflicts records the Keep theirs decision for this order (audit item 7: local only)',
  }).toContain('resolved_server');
  const [row] = (await conflictsFor(api, order.id)).filter(c => c.status === 'resolved_server');
  expect(row.deviceValue, 'MR8-18-AC2: the device value is kept whatever the choice').not.toBeNull();
  expect(row.field.length).toBeGreaterThan(0);
});
