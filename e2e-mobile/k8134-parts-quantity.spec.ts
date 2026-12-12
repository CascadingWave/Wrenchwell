// Run 8 K8-134 (QA Engineer rules; Developer evidence round): MOB-17-AC4 "a part quantity of -2 and of 1.5 ... refused
// inline", LIVE on the REAL Parts screen of the web export - WHAT THE SCREEN ALLOWS, stated plainly.
// FINDING (recorded in K8-134, not hidden): the Parts sheet (mobile/src/app/wo/[id]/parts.tsx) has NO quantity text field.
// The quantity is a stepper: "-" is clamped at 1 (Math.max(1, qty - 1)) and "+" adds 1, so -2 and 1.5 cannot be ENTERED on
// this screen at all; the issueAsync validateQuantity check (wholeOnly: false) is unreachable for them. This spec proves the
// reachable half live: from 1, "-" pressed three times leaves "Issue 1" (never 0, -1, -2), only whole steps exist (1 -> 2 ->
// 1), no text box is offered in the sheet, and nothing is sent or queued while the person only adjusts the stepper.
// It does NOT claim "-2 / 1.5 refused inline": that wording needs an entry field the screen does not have, or an
// Orchestrator ruling on the AC (K8-134). page.route is used only to COUNT issue requests (each continues unchanged).
import { expect, test } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { items, type Api } from './support-w1';
import { openOrderFromMyDayAsync, retireOrderAsync, tapAsync, vis } from './support-w2';
import { w4bOrderAsync } from './support-w4b';
import { setUpAsync, techOnMyDayAsync, tabAsync } from './support-w6e1';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

type Stock = { storeroomId: string; binId: string; siteId: string; onHand: number; reserved: number };
async function stockedPartAsync(api: Api, siteId: string): Promise<{ id: string; partNumber: string; description: string; bin: Stock }> {
  const parts = items<{ id: string; partNumber: string; description: string }>((await api<unknown>('GET', '/api/v1/parts?pageSize=100')).body);
  for (const p of parts) {
    const s = await api<Stock[]>('GET', `/api/v1/parts/${p.id}/stock`);
    if (s.status !== 200 || !Array.isArray(s.body)) continue;
    const bin = s.body.find(b => b.siteId === siteId && Number(b.onHand) - Number(b.reserved ?? 0) >= 2);
    if (bin) return { id: p.id, partNumber: p.partNumber, description: p.description, bin };
  }
  throw new Error(`precondition: no seeded part with 2+ on hand at the order's site (${parts.length} parts looked at)`);
}

test('Q-1 MOB-17-AC4 (reachable half): the Parts stepper never goes below 1 or off whole numbers, offers no text entry, and sends nothing', async ({ page, browser }) => {
  test.setTimeout(300_000);
  const { admin, techId } = await setUpAsync(browser);
  const lk = await admin.api<{ locations: { id: string; siteId: string }[] }>('GET', '/api/v1/work-orders/lookups');
  const loc = lk.body.locations[0];
  const part = await stockedPartAsync(admin.api, loc.siteId);
  const order = await w4bOrderAsync(admin.api, [techId], `K8-134 parts quantity ${Date.now()}`, { locationId: loc.id });
  const line = await admin.api<{ id: string }>('POST', `/api/v1/work-orders/${order.id}/part-lines`,
    { workOrderAssetId: null, itemRef: part.partNumber, description: part.description, quantity: 1, unit: null, unitCostUsd: null,
      nonCatalogue: false, partId: part.id, storeroomId: part.bin.storeroomId });
  expect(line.status, `precondition: part line: ${JSON.stringify(line.body)}`).toBeLessThan(300);
  let issues = 0;
  try {
    await techOnMyDayAsync(page);
    await tabAsync(page, 'Sync');
    await vis(page.getByText('Sync now', { exact: true })).click();
    await page.waitForTimeout(6_000);
    await tabAsync(page, 'My day');
    await openOrderFromMyDayAsync(page, order.number);
    await page.route(`**/api/v1/work-orders/${order.id}/part-lines/*/issue`, async r => { issues += 1; await r.continue(); });
    await tapAsync(page, 'Parts', 'detail "Parts"');
    const row = page.getByRole('button', { name: new RegExp(part.partNumber.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')) }).filter({ visible: true });
    await expect(row, 'the part line on the device').toHaveCount(1, { timeout: 30_000 });
    await row.first().click();
    await expect(vis(page.getByRole('button', { name: 'Issue 1', exact: true })), 'the sheet opens at 1').toBeVisible({ timeout: 10_000 });
    expect(await page.getByRole('textbox').filter({ visible: true }).count(), 'the Parts sheet offers no quantity text entry').toBe(0);
    const minus = vis(page.getByRole('button', { name: '-', exact: true }));
    for (let i = 0; i < 3; i++) await minus.click(); // toward -2
    await expect(vis(page.getByRole('button', { name: 'Issue 1', exact: true })), '"-" from 1 stays at 1 (never 0, -1, -2)').toBeVisible();
    await expect(page.getByRole('button', { name: /^Issue (0|-\d+)/ }).filter({ visible: true }), 'no zero or negative issue is offered').toHaveCount(0);
    await vis(page.getByRole('button', { name: '+', exact: true })).click();
    await expect(vis(page.getByRole('button', { name: 'Issue 2', exact: true })), 'whole steps only: 1 -> 2').toBeVisible();
    await minus.click();
    await expect(vis(page.getByRole('button', { name: 'Issue 1', exact: true })), 'whole steps only: 2 -> 1 (no 1.5 in between)').toBeVisible();
    await expect(page.getByRole('button', { name: /^Issue \d+\.\d/ }).filter({ visible: true }), 'no fractional issue is offered').toHaveCount(0);
    await expect(page.getByText('Saved on this device - stock confirms when it is sent.', { exact: true }).filter({ visible: true }),
      'adjusting the stepper queues nothing').toHaveCount(0);
    await page.waitForTimeout(6_000); // one sync tick
    expect(issues, 'nothing was sent for this line').toBe(0);
    const lines = items<{ id: string; quantityIssued?: number }>((await admin.api<unknown>('GET', `/api/v1/work-orders/${order.id}/part-lines`)).body);
    expect(Number(lines.find(l => l.id === line.body.id)?.quantityIssued ?? 0), 'the server shows nothing issued').toBe(0);
  } finally {
    await page.unroute(`**/api/v1/work-orders/${order.id}/part-lines/*/issue`).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});
