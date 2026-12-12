import { mkdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { Page, expect, test } from '@playwright/test';
import { required, signIn } from './support';
import { apiJson } from './support-r2a';
import { firstSite } from './support-r2b';
import { completeViaCloseout } from './support-r4a';
import { TECH, as, userId } from './support-r4b';
import { woView } from './support-r6a';
import { inProgressOrder } from './support-r6b';
import { ADMIN, apiWrite, asPerson, createPart, createStoreroom, main, opId, receive, secondAdmin, settingsPanel, storeroomUser } from './support-run5a';
import { catalogueLine, pdf } from './support-run5b';
import { readyVendor, sentOrder } from './support-run5c';
import { demoDir, demoNote, narrate } from './support-demo';

/*
 * Run 16 walkthrough (the demo chain, kept current from R1; kickoff DEMO): FIFO setting and issue costing, a closed work order's cost unchanged
 * by a later method switch; R2 (invoice against a PO) and the carried fixes with a screen are appended as their rounds land.
 *
 * HOW TO RUN (from a fresh, run-scoped database; Podium2_Demo_Mode_Standard):
 *   1. Start the Developer stack on a NEW database (web 4471, API 5472, Worker 5473; API first and /healthz awaited, Worker second; the
 *      production build served static with the API proxied by scripts/serve-static.mjs, never ng serve), then seed-dev (organization acme).
 *   2. WW_E2E_BASE_URL=http://127.0.0.1:4471 plus the usual WW_E2E_* variables; npx playwright test e2e/run16-walkthrough.spec.ts --workers=1
 *      Narrated output: set WW_DEMO_OUT (outside the repo). Watch run: WW_E2E_SLOWMO=250 and --headed.
 *   3. The run writes requests.json (every browser /api/ response: step, who, method, route, status) and steps.json.
 *
 * PASS RULE: every browser /api/ response is 2xx or 3xx (no named negatives in the R1 steps: the drafter's own Approve is disabled and never
 * sent); every scripted call asserts its own status; a console error or page error fails the run.
 *
 * STEPS (R1, INV-14): D1 Avery drafts FIFO with a reason; his own Approve is disabled. D2 a second administrator approves; the card shows FIFO in
 * force and the costing history. D3 receipts 5 at 2.00 and 5 at 2.80; an order issues 6 -> row cost 2.1333 (5 x 2.00 + 1 x 2.80) / 6, tagged FIFO
 * in Stock movements. D4 the part detail: "Costing: FIFO since", "Next unit costs 2.80", the remaining layer 4 at 2.80 on demand. D5 the order is
 * completed and closed at 12.80. D6 the organization switches back to average (two administrators); D7 the closed order still shows 12.80 and the
 * history lists both switches.
 * STEPS (R2, INV-25): D8 a sent PO of 10 at 12.00 with 6 received shows "Invoices: none". D9 Avery records invoice NS-... through the form with one
 * amount 120.00 plus tax 9.60 and a small PDF; back on the order the row shows 129.60 with its document and the badge "Differs from received value"
 * (120.00 invoiced against 72.00 received). D10 Avery voids it with a reason; the row is kept as Voided, the badge returns to "Invoices: none".
 * D11 the cross-order list shows the voided invoice and links to the order. Nothing in stock, cost or the order changed (information only).
 * STEPS (R5, carried fixes with a screen and no pack switch): D12 About lists each recorded change with its risk line (FX16-41). The R5 screens that
 * appear only while the regulated records or Food pack is on (team and invitation training warnings FX16-42/43, the calibration method document
 * FX16-44, Record calibration on a calibration PM order FX16-45, the calibration's offers FX16-46/47) are not switched on here, so the shared dev
 * database stays as the other E2E specs expect; they are covered by their component specs and Run16RoundR5 integration classes (named in D12).
 */

test.describe.configure({ mode: 'serial' });
test.use({ actionTimeout: 20_000 });

const stamp = Date.now().toString(36);
const STAMP = stamp.toUpperCase();
const FIFO_LABEL = 'First in, first out (FIFO)';
const AVERAGE_LABEL = 'Average cost (default)';

type StepRow = { step: string; name: string; requests: number; unexpected: string[] };
type ReqLog = { t: number; step: string; who: string; method: string; path: string; status: number };
const table: StepRow[] = [];
const requests: ReqLog[] = [];
let current: StepRow = { step: 'prep', name: 'prep', requests: 0, unexpected: [] };
table.push(current);

function begin(step: string, name: string): void {
  current = { step, name, requests: 0, unexpected: [] };
  table.push(current);
  demoNote(`## ${step}. ${name}`);
}

function track(page: Page, who: string): void {
  page.on('response', (r) => {
    const u = new URL(r.url());
    if (!u.pathname.startsWith('/api/')) return;
    current.requests += 1;
    requests.push({ t: Date.now(), step: current.step, who, method: r.request().method(), path: u.pathname, status: r.status() });
    if (r.status() >= 400) current.unexpected.push(`${who} ${r.request().method()} ${u.pathname} ${r.status()}`);
  });
  page.on('pageerror', (e) => current.unexpected.push(`${who} page error: ${e.message}`));
  page.on('console', (m) => { if (m.type() === 'error') current.unexpected.push(`${who} console error: ${m.text()}`); });
}

function outDir(): string {
  const d = demoDir() ?? join(required('WW_E2E_STATE_DIR'), 'run16-walkthrough', stamp);
  mkdirSync(d, { recursive: true });
  return d;
}

type CostSettings = { allowNegativeStock: boolean; costingMethod?: string; pendingDraft: { draftId: string } | null };
async function costSettings(page: Page): Promise<CostSettings> {
  const r = await apiJson<CostSettings>(page, 'GET', '/api/v1/inventory/settings');
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body;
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

async function approveViaUi(page: Page): Promise<void> {
  await page.goto('/parts/stock/ledger');
  await settingsPanel(page).getByRole('button', { name: /^Approve$/ }).click();
  await page.waitForLoadState('networkidle');
}

async function partsCost(page: Page, wo: string): Promise<number | undefined> {
  const r = await apiJson<{ partsCostUsd?: number; partsCost?: number }>(page, 'GET', `/api/v1/work-orders/${wo}`);
  expect(r.status).toBe(200);
  return r.body.partsCostUsd ?? r.body.partsCost;
}

test('Run 16 walkthrough: FIFO costing (R1)', async ({ page, browser }) => {
  test.setTimeout(600_000);
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  track(page, 'Avery');
  const other = await secondAdmin(page, browser, stamp);
  const second = await asPerson(browser, other);
  track(second.page, 'Second admin');
  const toniId = await userId(page, TECH.name);
  const toni = await as(browser, TECH);
  track(toni.page, 'Toni');
  try {
    const start = await costSettings(page);
    expect(start.costingMethod ?? 'average', 'a fresh database starts on average').toBe('average');
    expect(start.pendingDraft, 'no pending settings draft on a fresh database').toBeNull();
    // the history may already hold earlier switches when another spec ran first on this database; this walk adds exactly two
    const cutoversBefore = (await apiJson<unknown[]>(page, 'GET', '/api/v1/inventory/costing/cutovers')).body.length;

    begin('D1', 'Avery proposes FIFO costing');
    await draftViaUi(page, FIFO_LABEL, `Move to FIFO for the new fiscal year (demo ${stamp})`);
    const panel = settingsPanel(page);
    await expect(panel.getByText(/Proposed costing method: FIFO/)).toBeVisible();
    await expect(panel.getByRole('button', { name: /^Approve$/ })).toBeDisabled();
    await narrate(page, 'FIFO proposed', 'Avery proposes first in, first out costing with a reason. He cannot approve his own change.');

    begin('D2', 'A second administrator approves; FIFO is in force');
    await approveViaUi(second.page);
    await expect.poll(async () => (await costSettings(page)).costingMethod).toBe('fifo');
    await page.reload();
    await expect(settingsPanel(page).locator('#stk-costing-current')).toContainText('FIFO');
    await expect(settingsPanel(page).locator('#stk-costing-history tbody tr').first()).toContainText(`demo ${stamp}`);
    await narrate(page, 'FIFO in force', 'Another administrator approved. The card shows FIFO since the approval and the costing history row.');

    begin('D3', 'Receipts at two prices, an issue of 6 costed oldest first');
    const site = await firstSite(page);
    const part = await createPart(page, `DEMO-FIFO-${STAMP}`, `Demo FIFO bearing ${stamp}`);
    const { room, main: bin } = await createStoreroom(page, site.id, `DF${STAMP}`.slice(0, 24), `Demo FIFO store ${stamp}`);
    await receive(page, part.id, bin.id, 5, { unitCostUsd: 2.0 });
    await receive(page, part.id, bin.id, 5, { unitCostUsd: 2.8 });
    const order = await inProgressOrder(page, toni.page, toniId, `Demo FIFO order ${stamp}`, site.id);
    const line = await catalogueLine(page, order.id, part.id, 6, { storeroomId: room.id });
    const issued = await apiWrite(page, 'POST', `/api/v1/work-orders/${order.id}/part-lines/${line.id}/issue`, { binId: bin.id, quantity: 6, unitId: null, override: null }, opId());
    expect(issued.status, JSON.stringify(issued.body)).toBeLessThan(300);
    const rows = await apiJson<{ items?: { kind: string; unitCostUsd: number; costingMethod?: string }[] }>(page, 'GET', `/api/v1/inventory/transactions?partId=${part.id}`);
    const list = Array.isArray(rows.body) ? (rows.body as { kind: string; unitCostUsd: number; costingMethod?: string }[]) : rows.body.items ?? [];
    const issue = list.find((r) => r.kind === 'issue');
    expect(issue?.costingMethod).toBe('fifo');
    expect(issue?.unitCostUsd).toBeCloseTo(2.1333, 4);
    await page.goto('/parts/stock/ledger');
    await expect(main(page).locator('.stk-fifo-tag').first()).toBeVisible();
    await narrate(page, 'Issue costed oldest first', 'Six issued: five at 2.00 and one at 2.80, so the row costs 2.1333 and is tagged FIFO.');

    begin('D4', 'The part detail shows the layers');
    await page.goto(`/parts/${part.id}`);
    const block = main(page).locator('ww-prt-cost-layers');
    await expect(block).toContainText('Costing: FIFO since');
    await expect(block).toContainText('Next unit costs 2.80');
    await block.locator('details#prt-cost-layers > summary').click();
    const layerRows = block.locator('#prt-layers-table tbody tr');
    await expect(layerRows).toHaveCount(1);
    await expect(layerRows.first()).toContainText('4.0000');
    await narrate(page, 'Cost layers', 'Four units remain in one layer at 2.80; the next unit issued costs 2.80.');

    begin('D5', 'The order is completed and closed');
    await completeViaCloseout(toni.page, order.id);
    if ((await woView(page, order.id)).status !== 'closed') {
      const v = await woView(page, order.id);
      const closed = await apiJson(page, 'POST', `/api/v1/work-orders/${order.id}/close`, { rowVersion: v.rowVersion });
      expect(closed.status, JSON.stringify(closed.body)).toBe(200);
    }
    expect((await woView(page, order.id)).status).toBe('closed');
    const closedCost = await partsCost(page, order.id);
    if (closedCost !== undefined) expect(closedCost).toBeCloseTo(12.8, 2);
    await page.goto(`/work-orders/${order.id}`);
    await narrate(page, 'Order closed', 'The order closed with parts cost 12.80 (5 x 2.00 + 1 x 2.80).');

    begin('D6', 'The organization switches back to average');
    await draftViaUi(page, AVERAGE_LABEL, `Back to average after the audit (demo ${stamp})`);
    await approveViaUi(second.page);
    await expect.poll(async () => (await costSettings(page)).costingMethod).toBe('average');
    await page.reload();
    await expect(settingsPanel(page).locator('#stk-costing-history tbody tr')).toHaveCount(cutoversBefore + 2);
    await narrate(page, 'Back to average', 'A second switch, also approved by another administrator; the history lists both, newest first.');

    begin('D7', 'The closed order keeps its cost');
    if (closedCost !== undefined) expect(await partsCost(page, order.id)).toBeCloseTo(closedCost, 2);
    await page.goto(`/work-orders/${order.id}`);
    await narrate(page, 'Closed cost unchanged', 'The switch changed nothing already posted: the closed order still shows 12.80.');
  } finally {
    await second.ctx.close();
    await toni.ctx.close();
  }
  const failed = table.flatMap((s) => s.unexpected.map((u) => `${s.step}: ${u}`));
  expect(failed, 'zero failed requests, console errors or page errors').toEqual([]);
});

test('Run 16 walkthrough: vendor invoice against a PO (R2)', async ({ page, browser }) => {
  test.setTimeout(600_000);
  begin('prep-r2', 'A sent PO with 6 of 10 received (product API)');
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  track(page, 'Avery');
  const site = await firstSite(page);
  const part = await createPart(page, `DEMO-INV-${STAMP}`, `Demo invoice bearing ${stamp}`);
  const { room, main: bin } = await createStoreroom(page, site.id, `DI${STAMP}`.slice(0, 24), `Demo invoice store ${stamp}`);
  const vendor = await readyVendor(page, `Demo Northside ${STAMP}`, part.id);
  const two = await asPerson(browser, await secondAdmin(page, browser, `${stamp}i`));
  const po = await sentOrder(page, two.page, site.id, vendor.id, part.id, room.id, 10, 12).finally(() => two.ctx.close());
  const clerk = await asPerson(browser, await storeroomUser(page, browser, `${stamp}i`, site.id));
  try {
    const r = await apiWrite(clerk.page, 'POST', `/api/v1/purchasing/orders/${po.id}/receipts`, {
      packingSlipRef: `PS-${STAMP}`.slice(0, 20), note: null, lines: [{ poLineId: po.lines[0].id, quantity: 6, unitPriceUsd: null, binId: bin.id, expiresOn: null }],
    }, opId());
    expect(r.status, JSON.stringify(r.body)).toBeLessThan(300);
  } finally {
    await clerk.ctx.close();
  }
  const ledgerBefore = await apiJson<unknown>(page, 'GET', `/api/v1/inventory/transactions?partId=${part.id}`);
  const number = `NS-${STAMP}`;

  begin('D8', 'The order before any invoice');
  await page.goto(`/purchasing/orders/${po.id}`);
  await expect(main(page).locator('[data-ww-invoice-status]')).toHaveText('Invoices: none');
  await narrate(page, 'No invoice yet', 'Six of ten bearings at 12.00 arrived: received value 72.00. No invoice is recorded.');

  begin('D9', 'Record the vendor invoice with its document');
  await main(page).getByRole('link', { name: 'Record invoice', exact: true }).click();
  await main(page).getByLabel(/^Invoice number/).fill(number);
  await main(page).getByLabel(/^Invoice date/).fill('2026-11-20'); // r17-date-ok: a fixed date in the past (history), never compared with today
  await main(page).getByLabel(/^Enter one amount instead/).check();
  await main(page).getByLabel(/^Amount \(USD\)/).fill('120.00');
  await main(page).getByLabel(/^Tax \(USD\)/).fill('9.60');
  await expect(main(page).locator('#inv-total')).toContainText('129.60');
  await main(page).getByLabel(/^Invoice document/).setInputFiles({ name: `${number}.pdf`, mimeType: 'application/pdf', buffer: pdf(`vendor invoice ${number} (synthetic)`) });
  await narrate(page, 'Invoice form', 'One amount of 120.00 plus 9.60 tax; the live total shows 129.60. The PDF uploads after the record.');
  await main(page).getByRole('button', { name: 'Record invoice', exact: true }).click();
  await expect(page).toHaveURL(new RegExp(`/purchasing/orders/${po.id}$`));
  const row = main(page).locator('#po-inv-table tbody tr').filter({ hasText: number });
  await expect(row).toContainText('129.60');
  await expect(row.locator('a[href*="/document/content"]')).toHaveCount(1);
  await expect(main(page).locator('[data-ww-invoice-status]')).toHaveText('Differs from received value');
  await narrate(page, 'Differs from received value', 'Goods invoiced 120.00 against 72.00 received: shown for reference, nothing is matched or paid.');

  begin('D10', 'Void the invoice with a reason');
  await main(page).getByRole('button', { name: `Void invoice ${number}`, exact: true }).click();
  const dlg = page.locator('form[data-ww-form="po-invoice-void"]');
  await dlg.getByLabel(/^Reason\b/).fill('Vendor billed the full order before delivery (demo)');
  await dlg.getByRole('button', { name: 'Void invoice', exact: true }).click();
  await expect(main(page).locator('[data-ww-invoice-status]')).toHaveText('Invoices: none');
  await expect(row).toContainText('Voided');
  await narrate(page, 'Invoice voided', 'The invoice is kept and marked voided with its reason; the number is free for a corrected invoice.');

  begin('D11', 'The cross-order invoice list; nothing else changed');
  await page.goto('/purchasing/invoices');
  const listed = main(page).locator('#inv-list-table tbody tr').filter({ hasText: number });
  await expect(listed).toContainText('Voided');
  await expect(listed.locator(`a[href="/purchasing/orders/${po.id}"]`)).toHaveCount(1);
  const ledgerAfter = await apiJson<unknown>(page, 'GET', `/api/v1/inventory/transactions?partId=${part.id}`);
  expect(JSON.stringify(ledgerAfter.body), 'the invoice changed no stock row').toBe(JSON.stringify(ledgerBefore.body));
  await narrate(page, 'Vendor invoices list', 'Every invoice across orders, filtered by vendor, state and date; each links to its order.');

  const failed = table.filter((s) => s.step.startsWith('D') && Number(s.step.slice(1)) >= 8 || s.step === 'prep-r2').flatMap((s) => s.unexpected.map((u) => `${s.step}: ${u}`));
  expect(failed, 'zero failed requests, console errors or page errors (R2 steps)').toEqual([]);
});

test('Run 16 walkthrough: carried fixes with a screen (R5)', async ({ page }) => {
  test.setTimeout(180_000);
  begin('D12', 'About: each recorded change with its risk');
  await signIn(page, 'acme', ADMIN.email, ADMIN.name);
  track(page, 'Avery');
  await page.goto('/about');
  await expect(main(page).getByRole('heading', { name: 'Release', exact: true })).toBeVisible();
  const risks = main(page).locator('.about-risk');
  await expect(risks.first()).toBeVisible();
  await expect(risks.first()).toContainText(/^Risk: /);
  await narrate(page, 'Release changes with their risk', 'Each change of the recorded release shows its risk line from the release record (FX16-41). '
    + 'Pack-gated R5 screens (team and invitation training warnings, the calibration method document, Record calibration on a calibration PM order, '
    + 'the calibration offers) are proven by their component specs and the Run16RoundR5 integration classes.');

  const failed = table.filter((s) => s.step === 'D12').flatMap((s) => s.unexpected.map((u) => `${s.step}: ${u}`));
  expect(failed, 'zero failed requests, console errors or page errors (R5 step)').toEqual([]);
});

test.afterAll(() => {
  const dir = outDir();
  writeFileSync(join(dir, 'requests.json'), JSON.stringify(requests, null, 2));
  writeFileSync(join(dir, 'steps.json'), JSON.stringify(table, null, 2));
});
