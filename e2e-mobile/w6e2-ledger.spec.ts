// Run 8 EVIDENCE ROUND W6-E2 (QA Engineer, K8-107): the ledger, conflicts and the office-owned notice, LIVE on the REAL
// screens (320 px web export, full backend). Every hop after sign-in is a TAP; the administrator's API (web 4430) is
// set-up and server truth only; the planner's decision is made on the REAL web screen scr-dev-conflicts. No page.route.
//   E2-05 MOB-08-R8-AC1  a work order created offline reads "Draft XXXX", after the apply its WO number, and the ledger
//         ("Sent entries", scr-mob-sync-ledger) HOLDS BOTH the draft label and the number.
//   E2-06 MR8-18-AC1     a status conflict (offline Start work vs the office starting it: REAL 412) -> Keep mine with a
//         reason -> the planner keeps the technician value -> the ledger shows the ORIGINAL and the CORRECTION.
//   E2-07 MR8-18-AC2     the same kind of conflict -> "Decide later" -> it stays listed and the strip keeps its count.
//   E2-08 MOB-09-R8-AC4 / MR8-02-AC4 (409 half)  a time entry queued offline on an order the supervisor CLOSES meanwhile
//         -> the REAL 409 use_addendum -> "Closed while you were offline..." conflict, no addendum, the entry kept.
//   E2-09 MOB-09-R8-AC1  the planner raises the priority while the technician is offline (she does not touch it) -> after
//         her sync the server value stands, a notice "Priority changed by the planner at HH:MM: <value>" shows, and her
//         own offline note is untouched (applied).
import { expect, test, type Browser, type Page } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { WebBase, items, supervisorClosesAsync, type Api, type Order } from './support-w1';
import {
  expectDetailAsync, expectMyDayAsync, heading, myDayOrderAsync, openOrderFromMyDayAsync, retireOrderAsync, tapAsync, tapBackAsync, vis,
} from './support-w2';
import { lookupsAsync } from './support-w4b';
import { addNoteAsync, setUpAsync, stripWordsAsync, tabAsync, techOnMyDayAsync, type Admin } from './support-w6e1';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

const DraftLabel = /\bDraft [2-9A-HJ-NP-Z]{4}\b/;

async function syncNowAsync(page: Page): Promise<void> {
  await tabAsync(page, 'Sync');
  await vis(page.getByText('Sync now', { exact: true })).click();
  await page.waitForTimeout(6_000);
}

async function toOrderAsync(page: Page, number: string): Promise<void> {
  await tabAsync(page, 'My day');
  await expectMyDayAsync(page);
  await openOrderFromMyDayAsync(page, number);
}

function opRows(page: Page) {
  return page.locator('[data-testid^="ww-op-"]:not([data-testid^="ww-op-reason-"])').filter({ visible: true });
}

/** Sync -> "Sent entries": every visible ledger row's words. Ends on the ledger. */
async function ledgerAsync(page: Page): Promise<string[]> {
  await tabAsync(page, 'Sync');
  await tapAsync(page, 'Sent entries', 'scr-mob-sync "Sent entries"');
  await page.waitForTimeout(2_000);
  return page.locator('[data-testid^="ww-ledger-"]').filter({ visible: true }).allInnerTexts();
}

/** Opens the order's Change status online, goes OFFLINE, taps Start work; the office starts it meanwhile; back online,
 *  Sync now until the REAL 412 parks it as a conflict on the Sync screen. Ends on Sync. */
async function statusConflictAsync(page: Page, admin: Admin, order: Order): Promise<void> {
  const transitions: number[] = [];
  page.on('response', r => { if (r.request().method() === 'POST' && r.url().includes(`/work-orders/${order.id}/transitions`)) transitions.push(r.status()); });
  await toOrderAsync(page, order.number);
  await tapAsync(page, 'Change status', 'detail "Change status"');
  const start = vis(page.getByRole('button', { name: /^Start work$/ }));
  await expect(start, 'precondition: "Start work" offered').toBeVisible({ timeout: 20_000 });
  await page.context().setOffline(true);
  await start.click();
  await expect(vis(page.getByText(/Saved on this device/)).first()).toBeVisible({ timeout: 15_000 });
  const before = await admin.api<{ rowVersion: number }>('GET', `/api/v1/work-orders/${order.id}`);
  const started = await admin.api('POST', `/api/v1/work-orders/${order.id}/transitions`, { transition: 'start', rowVersion: before.body.rowVersion, gateReason: null });
  expect(started.status, `the office starts it meanwhile: ${JSON.stringify(started.body)}`).toBe(200);
  await page.context().setOffline(false);
  await tapBackAsync(page);
  await expectDetailAsync(page, order.number);
  await syncNowAsync(page);
  await expect.poll(() => transitions, { timeout: 60_000, message: 'precondition: the REAL 412' }).toContain(412);
  await expect(opRows(page).filter({ hasText: /conflict/i }).first(), 'the Sync screen lists the conflict').toBeVisible({ timeout: 60_000 });
}

async function plannerResolvesAsync(admin: Admin, order: Order, reason: string): Promise<void> {
  const planner = await admin.ctx.newPage();
  await planner.goto(`${WebBase}/admin/devices/conflicts`);
  await expect(planner.getByRole('heading', { name: 'Sync conflicts', level: 1 })).toBeVisible({ timeout: 20_000 });
  const row = planner.locator('tr').filter({ has: planner.getByRole('rowheader', { name: order.number }) });
  await expect(row, `scr-dev-conflicts lists ${order.number}`).toBeVisible({ timeout: 30_000 });
  await row.getByRole('button', { name: /^Resolve/ }).click();
  await planner.getByLabel(/^Technician value/).check();
  await planner.getByLabel('Reason (required)').fill(reason);
  await planner.getByRole('button', { name: 'Resolve', exact: true }).click();
  await expect.poll(async () => items<{ recordId: string; status: string }>((await admin.api<unknown>('GET', '/api/v1/sync-conflicts')).body)
    .filter(c => c.recordId === order.id).map(c => c.status), { timeout: 30_000 }).toContain('resolved_device');
  await planner.close();
}

test('E2-05 MOB-08-R8-AC1: a work order created offline - the ledger holds both the draft label and the server number', async ({ page, context, browser }) => {
  test.setTimeout(420_000);
  const { admin } = await setUpAsync(browser);
  const lk = await lookupsAsync(admin.api);
  const stamp = Date.now();
  const title = `W6E2 offline order ${stamp} (synthetic)`;
  let woId: string | null = null;
  page.on('request', r => {
    if (r.method() !== 'POST' || !/\/api\/v1\/work-orders$/.test(new URL(r.url()).pathname)) return;
    const body = r.postDataJSON() as { id?: string; title?: string } | null;
    if (body?.title === title) woId ??= body.id ?? null;
  });
  try {
    await techOnMyDayAsync(page);
    await syncNowAsync(page);
    await tabAsync(page, 'New');
    await expect(heading(page, /^New\b/)).toBeVisible({ timeout: 20_000 });
    const woMode = vis(page.getByRole('button', { name: 'Work order', exact: true }));
    await expect(woMode, 'precondition: "Work order" is offered').toBeVisible({ timeout: 30_000 });
    await woMode.click();
    await vis(page.getByTestId('ww-request-description')).fill(title);
    const type = lk.types.find(x => x.code === 'routine_pm') ?? lk.types[0];
    const priority = lk.priorities.find(p => p.code === 'routine') ?? lk.priorities[0];
    await vis(page.getByRole('button', { name: type.label, exact: true })).click();
    await vis(page.getByRole('button', { name: priority.label, exact: true })).click();
    await vis(page.getByRole('button', { name: lk.locations[0].name, exact: true }).first()).click();
    await context.setOffline(true);
    await vis(page.getByRole('button', { name: 'Save', exact: true })).click();
    const draft = vis(page.getByText(DraftLabel));
    await expect(draft, 'offline the work order wears "Draft XXXX"').toBeVisible({ timeout: 20_000 });
    const code = DraftLabel.exec(await draft.innerText())![0];
    await context.setOffline(false);
    await expect.poll(async () => { await syncNowAsync(page); return woId !== null && (await admin.api('GET', `/api/v1/work-orders/${woId}`)).status === 200; },
      { timeout: 150_000, intervals: [5_000], message: 'the work order reaches the server' }).toBe(true);
    const number = (await admin.api<{ number: string }>('GET', `/api/v1/work-orders/${woId}`)).body.number;
    await page.waitForTimeout(6_000);
    const ledger = await ledgerAsync(page);
    console.log(`[evidence] draft ${code} -> ${number}; ledger rows: ${JSON.stringify(ledger)}`);
    const joined = ledger.join('\n');
    expect.soft(joined, `MOB-08-R8-AC1: the ledger holds the server number ${number}`).toContain(number);
    expect(joined, `MOB-08-R8-AC1: the ledger ALSO holds the draft label ${code}`).toContain(code);
  } finally {
    await context.setOffline(false).catch(() => undefined);
    if (woId !== null) {
      const v = await admin.api<{ rowVersion: number }>('GET', `/api/v1/work-orders/${woId}`).catch(() => null);
      if (v?.status === 200) await admin.api('POST', `/api/v1/work-orders/${woId}/transitions`, { transition: 'cancel', rowVersion: v.body.rowVersion, reasonText: 'E2E W6E2 clean-up' }).catch(() => undefined);
    }
    await admin.ctx.close();
  }
});

test('E2-06 MR8-18-AC1: Keep mine with a reason, the planner keeps it - the ledger shows the original and the correction', async ({ page, browser }) => {
  test.setTimeout(480_000);
  const { admin, techId } = await setUpAsync(browser);
  const order = await myDayOrderAsync(admin.api, [techId], `W6E2 keep mine ${Date.now()}`);
  try {
    await techOnMyDayAsync(page);
    await syncNowAsync(page);
    await statusConflictAsync(page, admin, order);
    await opRows(page).filter({ hasText: /conflict/i }).first().click();
    await tapAsync(page, 'Keep mine', 'scr-mob-conflict "Keep mine"');
    await page.getByTestId('ww-conflict-reason').filter({ visible: true }).first().fill(`W6E2 started on site first ${Date.now()}`);
    await tapAsync(page, 'Send', 'the Keep mine reason');
    await page.waitForTimeout(6_000);
    await plannerResolvesAsync(admin, order, `W6E2 planner kept the technician value ${Date.now()}`);
    await syncNowAsync(page);
    await vis(page.getByText('Sync now', { exact: true })).click();
    await page.waitForTimeout(6_000);
    const ledger = await ledgerAsync(page);
    console.log(`[evidence] ledger after Keep mine + planner decision: ${JSON.stringify(ledger)}`);
    const mine = ledger.filter(t => t.includes(order.number));
    expect(mine.length, `MR8-18-AC1: the ledger shows the ORIGINAL and the CORRECTION for ${order.number} (rows: ${JSON.stringify(mine)})`).toBeGreaterThanOrEqual(2);
  } finally {
    await page.context().setOffline(false).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});

test('E2-07 MR8-18-AC2: Decide later keeps the conflict listed and the count', async ({ page, browser }) => {
  test.setTimeout(420_000);
  const { admin, techId } = await setUpAsync(browser);
  const order = await myDayOrderAsync(admin.api, [techId], `W6E2 decide later ${Date.now()}`);
  try {
    await techOnMyDayAsync(page);
    await syncNowAsync(page);
    await statusConflictAsync(page, admin, order);
    const before = await opRows(page).filter({ hasText: /conflict/i }).count();
    await opRows(page).filter({ hasText: /conflict/i }).first().click();
    await tapAsync(page, 'Decide later', 'scr-mob-conflict "Decide later"');
    await expect(vis(page.getByText('Sync now', { exact: true })), 'back on Sync').toBeVisible({ timeout: 20_000 });
    await vis(page.getByText('Sync now', { exact: true })).click();
    await page.waitForTimeout(6_000);
    const rows = await opRows(page).allInnerTexts();
    console.log(`[evidence] after Decide later: ${JSON.stringify(rows)}`);
    expect(rows.filter(t => /conflict/i.test(t)).length, 'MR8-18-AC2: the conflict stays listed').toBe(before);
    await toOrderAsync(page, order.number);
    await expect.poll(() => stripWordsAsync(page), { timeout: 30_000, message: 'MR8-18-AC2: the sync center keeps its count' }).toBe('1 needs attention');
  } finally {
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});

function local(d: Date): string {
  const p = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())} ${p(d.getHours())}:${p(d.getMinutes())}`;
}

test('E2-08 MOB-09-R8-AC4 / MR8-02-AC4: a time entry queued offline on an order closed meanwhile - REAL 409 use_addendum - is a "closed while you were offline" conflict, no addendum, kept', async ({ page, context, browser }) => {
  test.setTimeout(420_000);
  const { admin, techId } = await setUpAsync(browser);
  const order = await myDayOrderAsync(admin.api, [techId], `W6E2 closed meanwhile ${Date.now()}`);
  const answers: { status: number; code?: string; path: string }[] = [];
  page.on('response', async r => {
    if (r.request().method() !== 'POST' || !r.url().includes(order.id)) return;
    const body = await r.json().catch(() => ({})) as { code?: string };
    answers.push({ status: r.status(), code: body.code, path: new URL(r.url()).pathname });
  });
  try {
    await techOnMyDayAsync(page);
    await syncNowAsync(page);
    await toOrderAsync(page, order.number);
    await tapAsync(page, 'Time', 'detail "Time"');
    await tapAsync(page, 'Add time by hand', 'scr-mob-time "Add time by hand"');
    await expect(vis(page.getByTestId('ww-time-start')), 'the hand-entry form loaded online').toBeVisible({ timeout: 20_000 });
    await context.setOffline(true);
    const s = new Date(Date.now() - 2 * 3_600_000); const e = new Date(Date.now() - 3_600_000);
    await vis(page.getByTestId('ww-time-start')).fill(local(s));
    await vis(page.getByTestId('ww-time-end')).fill(local(e));
    const late = page.getByTestId('ww-late-reason').filter({ visible: true });
    if (await late.isVisible().catch(() => false)) await late.fill('W6E2 from the paper log');
    await tapAsync(page, 'Save time', 'scr-mob-time "Save time"');
    await expect(vis(page.getByText(/Saved on this device/)).first()).toBeVisible({ timeout: 20_000 });
    await supervisorClosesAsync(admin.api, order.id);
    await context.setOffline(false);
    await syncNowAsync(page);
    await expect.poll(() => answers.map(a => `${a.status} ${a.code}`), { timeout: 60_000, message: 'the REAL 409 use_addendum' }).toContain('409 use_addendum');
    await vis(page.getByText('Sync now', { exact: true })).click();
    await page.waitForTimeout(6_000);
    const rows = await opRows(page).allInnerTexts();
    console.log(`[evidence] answers ${JSON.stringify(answers)}; sync rows: ${JSON.stringify(rows)}`);
    expect(rows.some(t => /closed while you were offline/i.test(t)), 'MOB-09-R8-AC4: "closed while you were offline"').toBe(true);
    expect(rows.some(t => /closed while you were offline/i.test(t) && /kept on this device/i.test(t)), 'the entry stays on the device').toBe(true);
    const add = await admin.api<unknown>('GET', `/api/v1/work-orders/${order.id}/addenda`);
    console.log(`[evidence] addenda: ${add.status} ${JSON.stringify(add.body).slice(0, 300)}`);
    expect(add.status === 404 || items(add.body).length === 0, 'no addendum created automatically').toBe(true);
    expect(answers.filter(a => /addend/i.test(a.path)), 'the device never posted an addendum').toHaveLength(0);
  } finally {
    await context.setOffline(false).catch(() => undefined);
    await admin.ctx.close();
  }
});

test('E2-09 MOB-09-R8-AC1: the planner raises the priority while the technician is offline - the server value stays and a notice shows', async ({ page, context, browser }) => {
  test.setTimeout(420_000);
  const { admin, techId } = await setUpAsync(browser);
  const order = await myDayOrderAsync(admin.api, [techId], `W6E2 office priority ${Date.now()}`);
  const lk = await lookupsAsync(admin.api);
  const text = `W6E2 own note ${Date.now()}`;
  try {
    await techOnMyDayAsync(page);
    await syncNowAsync(page);
    await toOrderAsync(page, order.number);
    await tapAsync(page, 'Notes', 'detail "Notes"');
    await expect(vis(page.getByRole('button', { name: /^Add note/ })).first(), 'scr-mob-notes loaded online').toBeVisible({ timeout: 20_000 });
    await context.setOffline(true);
    await addNoteAsync(page, text);
    const v = await admin.api<{ rowVersion: number; priorityId?: string }>('GET', `/api/v1/work-orders/${order.id}`);
    const high = lk.priorities.find(p => p.valueId !== v.body.priorityId && /high|urgent|emergency/i.test(`${p.code} ${p.label}`)) ?? lk.priorities.find(p => p.valueId !== v.body.priorityId)!;
    const patched = await admin.api('PATCH' as 'PUT', `/api/v1/work-orders/${order.id}`, { rowVersion: v.body.rowVersion, priorityId: high.valueId });
    console.log(`[evidence] planner priority -> ${high.label}: ${patched.status}`);
    expect(patched.status, JSON.stringify(patched.body)).toBe(200);
    await context.setOffline(false);
    await syncNowAsync(page);
    await expect.poll(async () => JSON.stringify((await admin.api('GET', `/api/v1/work-orders/${order.id}/comments`)).body).includes(text),
      { timeout: 120_000, intervals: [5_000], message: 'her own note is applied, untouched' }).toBe(true);
    const after = await admin.api<{ priorityId?: string }>('GET', `/api/v1/work-orders/${order.id}`);
    expect(after.body.priorityId, 'the server value stays').toBe(high.valueId);
    await toOrderAsync(page, order.number);
    const screen = await page.locator('body').ariaSnapshot();
    console.log(`[evidence] detail after sync: ${screen.replace(/\s+/g, ' ').slice(0, 600)}`);
    await tabAsync(page, 'Sync');
    const sync = await page.locator('body').ariaSnapshot();
    const notice = new RegExp(`Priority changed by the planner at \\d{2}:\\d{2}: ${high.label}`);
    expect(notice.test(screen) || notice.test(sync), `MOB-09-R8-AC1: a notice "Priority changed by the planner at HH:MM: ${high.label}"`).toBe(true);
  } finally {
    await context.setOffline(false).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});
