// Run 8 EVIDENCE ROUND W6-E1 (QA Engineer, K8-107): parts (MOB-04-AC3) and the catalogue's own "as of" (MOB-06-AC1 second
// half), LIVE on the REAL screens. Set-up (admin API, synthetic): a seeded catalogue part with stock in a North Plant bin is
// put on an order as two part lines.
//   E1-23 MOB-06-AC1 (catalogue): the parts panel shows each line's on-hand with its own "as of" time.
//   E1-24 MOB-04-AC3: OFFLINE "Issue 2" on the first line; back online the first THREE answers are lost (the harness lets each
//         request reach the server and drops its response) -> retried -> the server issued 2 units ONCE (one stock issue on the
//         line, the same X-Client-Operation-Id on every try). A shortfall (the second line, more than on hand) comes back
//         rejected with the server's "Not enough stock ... in bin ..." and no automatic reversal.
// QA EDIT (Run 8 Gate 4, K8-114 "parts setup lacks partId/storeroomId"): the part lines are now CATALOGUE lines - partId and
// the stocked bin's storeroomId are sent - so the feed (MobileFeedAssembler SyncPartLine) carries part number, bin and on-hand.
// Was: itemRef/description only, which made the feed's code/bin/onHand null. The caption now also asserts those fields.
import { expect, test, type Page } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { items, type Api } from './support-w1';
import { expectDetailAsync, openOrderFromMyDayAsync, retireOrderAsync, tapAsync, tapBackAsync, tapTabAsync, vis } from './support-w2';
import { w4bOrderAsync } from './support-w4b';
import { setUpAsync, techOnMyDayAsync, tabAsync } from './support-w6e1';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

async function syncNowAsync(page: Page): Promise<void> {
  await tabAsync(page, 'Sync');
  await vis(page.getByText('Sync now', { exact: true })).click();
  await page.waitForTimeout(6_000);
}

type Stock = { storeroomId: string; storeroomCode: string; binId: string; binCode: string; siteId: string; onHand: number; reserved: number };
async function stockedPartAsync(api: Api, siteId: string): Promise<{ id: string; partNumber: string; description: string; bin: Stock }> {
  const parts = items<{ id: string; partNumber: string; description: string; status?: string }>((await api<unknown>('GET', '/api/v1/parts?pageSize=100')).body);
  for (const p of parts) {
    const s = await api<Stock[]>('GET', `/api/v1/parts/${p.id}/stock`);
    if (s.status !== 200 || !Array.isArray(s.body)) continue;
    const bin = s.body.find(b => b.siteId === siteId && Number(b.onHand) - Number(b.reserved ?? 0) >= 6);
    if (bin) return { id: p.id, partNumber: p.partNumber, description: p.description, bin };
  }
  throw new Error(`precondition: no seeded part with 6+ on hand at the order's site (${parts.length} parts looked at)`);
}

test('E1-23/24 MOB-06-AC1 catalogue as-of + MOB-04-AC3: an offline issue retried after lost answers applies once; a shortfall is rejected', async ({ page, context, browser }) => {
  test.setTimeout(600_000);
  const { admin, techId } = await setUpAsync(browser);
  const stamp = Date.now();
  const lk = await admin.api<{ locations: { id: string; siteId: string; name: string }[] }>('GET', '/api/v1/work-orders/lookups');
  const loc = lk.body.locations[0];
  const part = await stockedPartAsync(admin.api, loc.siteId);
  const order = await w4bOrderAsync(admin.api, [techId], `W6E1 parts ${stamp}`, { locationId: loc.id });
  const lines: string[] = [];
  for (const q of [2, Math.ceil(Number(part.bin.onHand)) + 50]) {
    const l = await admin.api<{ id: string }>('POST', `/api/v1/work-orders/${order.id}/part-lines`,
      // Was: { workOrderAssetId: null, itemRef, description, quantity, unit: null, unitCostUsd: null, nonCatalogue: false } - no partId/storeroomId
      { workOrderAssetId: null, itemRef: part.partNumber, description: part.description, quantity: q, unit: null, unitCostUsd: null, nonCatalogue: false,
        partId: part.id, storeroomId: part.bin.storeroomId });
    expect(l.status, `precondition: part line: ${JSON.stringify(l.body)}`).toBeLessThan(300);
    lines.push(l.body.id);
  }
  const issues: { line: string; opId: string | undefined; lost: boolean }[] = [];
  let lose = 3;
  try {
    await techOnMyDayAsync(page);
    await syncNowAsync(page);
    await tabAsync(page, 'My day');
    await openOrderFromMyDayAsync(page, order.number);
    await tapAsync(page, 'Parts', 'detail "Parts"');
    const rows = page.getByRole('button', { name: new RegExp(part.partNumber.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')) }).filter({ visible: true });
    await expect(rows, 'both part lines on the device').toHaveCount(2, { timeout: 30_000 });
    const captions = await rows.allInnerTexts();
    console.log(`[evidence] parts panel: ${JSON.stringify(captions)}`);
    expect(captions[0], 'MOB-06-AC1: the catalogue line shows its own "as of" TIME').toMatch(/as of \d{1,2}:\d{2}\b/);
    expect.soft(captions[0], 'never a raw ISO instant').not.toMatch(/\d{4}-\d{2}-\d{2}T/);
    // MOB-06-AC1 / MOB-04-AC3 (K8-112): the feed's part number, bin and on-hand reach the screen - never "null"
    for (const c of captions) {
      expect(c, 'the line names its part number').toContain(part.partNumber);
      expect(c, 'on-hand and the bin from the feed').toMatch(/On hand [\d.,]+ in \S+/);
      expect(c, 'no null field leaks to the screen').not.toMatch(/\bnull\b/);
    }

    await page.route(`**/api/v1/work-orders/${order.id}/part-lines/*/issue`, async r => {
      const line = /part-lines\/([^/]+)\/issue/.exec(r.request().url())![1];
      const lost = line === lines[0] && lose > 0;
      issues.push({ line, opId: r.request().headers()['x-client-operation-id'], lost });
      if (lost) { lose -= 1; await r.fetch().catch(() => undefined); await r.abort('connectionreset'); return; }
      await r.continue();
    });
    await context.setOffline(true);
    // line 1: Issue 2
    await rows.nth(0).click();
    await vis(page.getByRole('button', { name: '+', exact: true })).click();
    await vis(page.getByRole('button', { name: 'Issue 2', exact: true })).click();
    await expect(vis(page.getByText('Saved on this device - stock confirms when it is sent.', { exact: true }))).toBeVisible({ timeout: 10_000 });
    // line 2: the shortfall (issue more than on hand)
    await rows.nth(1).click();
    const want = Math.ceil(Number(part.bin.onHand)) + 3;
    for (let i = 1; i < want; i++) await vis(page.getByRole('button', { name: '+', exact: true })).click();
    await vis(page.getByRole('button', { name: `Issue ${want}`, exact: true })).click();
    await context.setOffline(false);
    await tapBackAsync(page);
    await expectDetailAsync(page, order.number);
    await tabAsync(page, 'My day').catch(() => undefined);
    await expect.poll(async () => {
      await syncNowAsync(page);
      return issues.filter(i => i.line === lines[0]).length;
    }, { timeout: 300_000, intervals: [10_000], message: 'line 1 tried 4 times (3 answers lost)' }).toBeGreaterThanOrEqual(4);
    const l1 = issues.filter(i => i.line === lines[0]);
    console.log(`[evidence] issue tries: ${JSON.stringify(issues)}`);
    expect(new Set(l1.map(i => i.opId)).size, 'the same X-Client-Operation-Id on every try').toBe(1);
    await page.waitForTimeout(5_000);
    const tx = items<{ kind: string; quantity: number; workOrderId?: string | null; reference?: string | null }>(
      (await admin.api<unknown>('GET', `/api/v1/inventory/transactions?partId=${part.id}&binId=${part.bin.binId}&pageSize=100`)).body);
    const pl = items<{ id: string; quantityIssued?: number; issuedQuantity?: number; issued?: number }>((await admin.api<unknown>('GET', `/api/v1/work-orders/${order.id}/part-lines`)).body);
    console.log(`[evidence] part lines after: ${JSON.stringify(pl)}; recent tx: ${JSON.stringify(tx.slice(0, 6))}`);
    const line1 = pl.find(p => p.id === lines[0]) as Record<string, unknown> | undefined;
    const issued = Number(line1?.['quantityIssued'] ?? line1?.['issuedQuantity'] ?? line1?.['issued'] ?? NaN);
    expect(issued, 'MOB-04-AC3: 2 units issued ONCE').toBe(2);
    // the shortfall
    await tabAsync(page, 'Sync');
    const rejected = vis(page.locator('[data-testid^="ww-op-"]').filter({ hasText: /Rejected/ }));
    await expect(rejected, 'MOB-04-AC3: the shortfall is rejected').toBeVisible({ timeout: 60_000 });
    const why = await rejected.innerText();
    console.log(`[evidence] shortfall row: ${JSON.stringify(why)}`);
    expect(why, 'the server reason names the stock shortfall and the bin').toMatch(new RegExp(`Not enough stock.*${part.bin.binCode}`, 's'));
    const line2 = pl.find(p => p.id === lines[1]) as Record<string, unknown> | undefined;
    expect(Number(line2?.['quantityIssued'] ?? line2?.['issuedQuantity'] ?? 0), 'nothing issued on the shortfall, no automatic reversal elsewhere').toBe(0);
  } finally {
    await context.setOffline(false).catch(() => undefined);
    await page.unroute(`**/api/v1/work-orders/${order.id}/part-lines/*/issue`).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});
