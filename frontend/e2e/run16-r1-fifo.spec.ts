import { Page, expect, test } from '@playwright/test';
import { signIn } from './support';
import { apiJson } from './support-r2a';
import { firstSite } from './support-r2b';
import { completeViaCloseout } from './support-r4a';
import { TECH, as, userId } from './support-r4b';
import { woView } from './support-r6a';
import { inProgressOrder } from './support-r6b';
import { ADMIN, apiWrite, asPerson, createPart, createStoreroom, main, opId, receive, secondAdmin, settingsPanel, watch } from './support-run5a';
import { catalogueLine } from './support-run5b';

// Run 16 round R1 (INV-14, INV-14a, INV-14c: FIFO costing as an organization setting) on the live desktop stack, seeded organization acme.
// Written by QA against FunctionalSpec_Wrenchwell_Run16_R1_FifoCosting_v1 sections 4.2 to 4.9 and 7 and the Developer's contract.
// Chain (one browser session per person): Avery Admin opens Stock movements, chooses "First in, first out (FIFO)" in the settings card,
// gives a reason and drafts; the Approve button is disabled for Avery; the second Administrator approves in the UI; the card then shows
// FIFO in force and the costing history row. Then (API set-up) a new part and storeroom, receipts of 5 at 2.00 and 5 at 2.80, an
// In progress order with a catalogue line, an issue of 6 -> the issue row costs (5 x 2.00 + 1 x 2.80) / 6 = 2.1333; the part detail
// shows "Costing: FIFO since ...", "Next unit costs 2.80 USD" and, once "Cost layers" opens, the remaining layer 4 at 2.80; the order
// is completed through closeout and closed. Finally the organization is put back on average (self-isolation for the other specs).
// Selector assumptions (match the built frontend, listed in the QA report): settings form form[data-ww-form="stk-settings"] with radios
// name="costingMethod" labelled by p16.costing.average / p16.costing.fifo, the reason field "Reason", the submit "Save",
// the "Approve" button; the history table #stk-costing-history; the part detail block ww-prt-cost-layers with details#prt-cost-layers
// (summary "Cost layers") and table #prt-layers-table. Issue route POST /api/v1/work-orders/{id}/part-lines/{line}/issue.
// Allow-listed refusals: none expected (the drafter's own approve is disabled, never sent).

test.describe.configure({ mode: 'serial' });

const stamp = Date.now().toString(36);
const STAMP = stamp.toUpperCase();
const FIFO_LABEL = 'First in, first out (FIFO)';
const AVERAGE_LABEL = 'Average cost (default)';

type CostSettings = { allowNegativeStock: boolean; costingMethod?: string; costingSince?: string | null; pendingDraft: { draftId: string; draftedBy: string; costingMethod?: string | null } | null };

async function costSettings(page: Page): Promise<CostSettings> {
  const r = await apiJson<CostSettings>(page, 'GET', '/api/v1/inventory/settings');
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
}

/** Puts the costing method back (drafted by one administrator, approved by another) when it differs; keeps allowNegativeStock. */
async function restoreMethod(drafter: Page, approver: Page, method: 'average' | 'fifo'): Promise<void> {
  const st = await costSettings(drafter);
  if (st.costingMethod === method && !st.pendingDraft) return;
  const d = await apiJson<{ draftId: string }>(drafter, 'PUT', '/api/v1/inventory/settings', { allowNegativeStock: st.allowNegativeStock, costingMethod: method, reason: 'E2E Run 16 R1 restore' });
  expect(d.status, JSON.stringify(d.body)).toBe(202);
  const a = await apiWrite(approver, 'POST', `/api/v1/inventory/settings/drafts/${d.body.draftId}/approve`, {});
  expect(a.status, JSON.stringify(a.body)).toBe(200);
  expect((await costSettings(drafter)).costingMethod).toBe(method);
}

async function draftViaUi(page: Page, label: string, reason: string): Promise<void> {
  await page.goto('/parts/stock/ledger');
  const panel = settingsPanel(page);
  await expect(panel).toBeVisible();
  await panel.getByRole('radio', { name: label }).check();
  await panel.getByLabel(/^Reason\b/).fill(reason);
  await panel.getByRole('button', { name: /^(Save|Draft( change)?)$/ }).click();
  await page.waitForLoadState('networkidle');
}

test('INV-14 chain: draft FIFO, second admin approves, receive, issue, cost layers, close', async ({ page, browser }) => {
  test.setTimeout(360_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  const w = watch(page);
  const other = await secondAdmin(page, browser, stamp);
  const second = await asPerson(browser, other);
  const toniId = await userId(page, TECH.name);
  const toni = await as(browser, TECH);
  try {
    await restoreMethod(page, second.page, 'average'); // a clean start: average in force, no pending draft

    // 1. Avery drafts FIFO in the UI; his own Approve is disabled
    await draftViaUi(page, FIFO_LABEL, `E2E Run 16 R1 switch to FIFO ${stamp}`);
    const pending = (await costSettings(page)).pendingDraft;
    expect(pending?.costingMethod, 'the draft carries the method').toBe('fifo');
    const panel = settingsPanel(page);
    await expect(panel.getByText(/Proposed costing method: FIFO/)).toBeVisible();
    await expect(panel.getByRole('button', { name: /^Approve$/ })).toBeDisabled();
    await expect(panel).toContainText('Another administrator must approve this change');
    await w.check('drafted');

    // 2. the second Administrator approves in the UI
    await second.page.goto('/parts/stock/ledger');
    const p2 = settingsPanel(second.page);
    await p2.getByRole('button', { name: /^Approve$/ }).click();
    await second.page.waitForLoadState('networkidle');
    await expect.poll(async () => (await costSettings(page)).costingMethod).toBe('fifo');
    await page.reload();
    await expect(settingsPanel(page).locator('#stk-costing-current')).toContainText('FIFO');
    await expect(settingsPanel(page).getByRole('radio', { name: FIFO_LABEL })).toBeChecked();
    await expect(settingsPanel(page).locator('#stk-costing-history tbody tr').first()).toContainText(`E2E Run 16 R1 switch to FIFO ${stamp}`);

    // 3. receipts at two prices, an order, an issue of 6 (API set-up; the costs are read back)
    const site = await firstSite(page);
    const part = await createPart(page, `E2E-FIFO-${STAMP}`, `E2E Run 16 FIFO part ${stamp}`);
    const { room, main: bin } = await createStoreroom(page, site.id, `FF${STAMP}`.slice(0, 24), `E2E R16 FIFO store ${stamp}`);
    await receive(page, part.id, bin.id, 5, { unitCostUsd: 2.0 });
    await receive(page, part.id, bin.id, 5, { unitCostUsd: 2.8 });
    const order = await inProgressOrder(page, toni.page, toniId, `E2E R16 FIFO order ${stamp}`, site.id);
    const line = await catalogueLine(page, order.id, part.id, 6, { storeroomId: room.id });
    const issued = await apiWrite(page, 'POST', `/api/v1/work-orders/${order.id}/part-lines/${line.id}/issue`, { binId: bin.id, quantity: 6, unitId: null, override: null }, opId());
    expect(issued.status, JSON.stringify(issued.body)).toBeLessThan(300);
    const rows = await apiJson<{ items?: { kind: string; unitCostUsd: number; costingMethod?: string }[] } | { kind: string; unitCostUsd: number; costingMethod?: string }[]>(
      page, 'GET', `/api/v1/inventory/transactions?partId=${part.id}`);
    const list = Array.isArray(rows.body) ? rows.body : rows.body.items ?? [];
    const issue = list.find((r) => r.kind === 'issue');
    expect(issue?.costingMethod).toBe('fifo');
    expect(issue?.unitCostUsd).toBeCloseTo(2.1333, 4);

    // 4. the part detail: costing line, next unit cost, layers on demand
    await page.goto(`/parts/${part.id}`);
    const block = main(page).locator('ww-prt-cost-layers');
    await expect(block).toContainText('Costing: FIFO since');
    await expect(block).toContainText('Next unit costs 2.80');
    await expect(block.locator('#prt-layers-table')).toHaveCount(0);
    await block.locator('details#prt-cost-layers > summary').click();
    const layerRows = block.locator('#prt-layers-table tbody tr');
    await expect(layerRows).toHaveCount(1);
    await expect(layerRows.first()).toContainText('4.0000');
    await expect(layerRows.first()).toContainText('2.80');
    await w.check('cost layers');

    // 5. complete through closeout and close; the order keeps the FIFO cost
    await completeViaCloseout(toni.page, order.id);
    if ((await woView(page, order.id)).status !== 'closed') {
      const v = await woView(page, order.id);
      const closed = await apiJson(page, 'POST', `/api/v1/work-orders/${order.id}/close`, { rowVersion: v.rowVersion });
      expect(closed.status, JSON.stringify(closed.body)).toBe(200);
    }
    expect((await woView(page, order.id)).status).toBe('closed');
    const wo = await apiJson<{ partsCostUsd?: number; partsCost?: number }>(page, 'GET', `/api/v1/work-orders/${order.id}`);
    const partsCost = wo.body.partsCostUsd ?? wo.body.partsCost;
    if (partsCost !== undefined) expect(partsCost).toBeCloseTo(12.8, 2); // 5 x 2.00 + 1 x 2.80
    await w.check('closed');
  } finally {
    await restoreMethod(page, second.page, 'average').catch((e) => console.log(`restore failed: ${e}`));
    await expect.poll(async () => (await costSettings(page)).costingMethod).toBe('average');
    await page.goto('/parts/stock/ledger');
    await expect(settingsPanel(page).getByRole('radio', { name: AVERAGE_LABEL })).toBeChecked();
    await second.ctx.close();
    await toni.ctx.close();
  }
});
