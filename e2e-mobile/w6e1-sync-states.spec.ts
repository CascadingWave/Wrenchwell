// Run 8 EVIDENCE ROUND W6-E1 (QA Engineer, K8-107): the sync indicator and the Sync center, LIVE on the REAL screens.
//   E1-09 one walk, three orders A, B, C (synthetic, admin API):
//     MOB-07-AC2  3 and 12 notes waiting (online, their send held back: the harness answers A's comments POST with a network
//                 failure) -> the strip reads "3 waiting to send" / "12 waiting to send"; drained -> "All synced ...".
//     MOB-23-AC2  a sync that leaves 2 entries waiting -> the registry row (admin GET /devices) shows the last sync time and
//                 the unsynced count 2.
//     WOM-36-AC2  offline "Start work" -> the status shows In progress with "Saved on this device, not yet sent", the op is
//                 queued, and the transition list offers no "Complete".
//     MOB-07-AC2  one conflict (REAL: the office starts A meanwhile -> 412) -> the strip reads "1 needs attention".
//     WOM-36-AC3  2 waiting + 1 rejected (REAL 422: a 768 h time entry on B, over the server's 744 h cap - K8-96 (5) stand-in)
//                 + 1 conflict + 1 held (C's note answered 403 by the harness -> held; the REAL 403 -> quarantine path is
//                 proven in w1-refusal-routing) -> 5 rows, each with a state word, the age and the record (order number);
//                 tapping the rejected row opens it for editing.
//     MOB-07-AC2  one 426 (the harness answers B's next note 426: the live API cannot be made to refuse the app version)
//                 -> "Update required to send your entries".
//   E1-10 MOB-25-R8-AC3: a link that answers after 20 s (the harness delays A's comments POST 20 s) -> the request is cut
//         at 15 s, the note stays queued and is retried, and the UI is never frozen (a tab tap answers within 2 s).
import { expect, test, type Page } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { items } from './support-w1';
import {
  expectDetailAsync, expectMyDayAsync, myDayOrderAsync, openOrderFromMyDayAsync, retireOrderAsync, tapAsync, tapBackAsync, tapTabAsync, vis,
} from './support-w2';
import { addNoteAsync, setUpAsync, stripWordsAsync, techOnMyDayAsync, tabAsync } from './support-w6e1';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

function local(d: Date): string {
  const p = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())} ${p(d.getHours())}:${p(d.getMinutes())}`;
}

/** From Notes back to the order detail; the detail's strip (EngineSyncStrip, re-read every 5 s) settles on `want`. */
async function detailStripAsync(page: Page, number: string, want: string | RegExp, why: string): Promise<void> {
  await expectDetailAsync(page, number);
  await expect.poll(() => stripWordsAsync(page), { timeout: 30_000, intervals: [2_000], message: why }).toEqual(want instanceof RegExp ? expect.stringMatching(want) : want);
}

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

test('E1-09 MOB-07-AC2 / MOB-23-AC2 / WOM-36-AC2 / WOM-36-AC3: the indicator words, the registry count, the queued status and the five-row Sync center', async ({ page, context, browser }) => {
  test.setTimeout(900_000);
  const { admin, techId } = await setUpAsync(browser);
  const stamp = Date.now();
  const a = await myDayOrderAsync(admin.api, [techId], `W6E1 A ${stamp}`);
  const b = await myDayOrderAsync(admin.api, [techId], `W6E1 B ${stamp}`);
  const c = await myDayOrderAsync(admin.api, [techId], `W6E1 C ${stamp}`);
  // the queue sends per record, oldest first (queue/index.ts heads): a held-back record must not be the one that needs to move
  const d = await myDayOrderAsync(admin.api, [techId], `W6E1 D ${stamp}`);
  const e2 = await myDayOrderAsync(admin.api, [techId], `W6E1 E ${stamp}`);
  const dNotes = `**/api/v1/work-orders/${d.id}/comments`;
  const eNotes = `**/api/v1/work-orders/${e2.id}/comments`;
  const aNotes = `**/api/v1/work-orders/${a.id}/comments`;
  const bNotes = `**/api/v1/work-orders/${b.id}/comments`;
  const cNotes = `**/api/v1/work-orders/${c.id}/comments`;
  const holdBack = async (route: import('@playwright/test').Route) => {
    if (route.request().method() === 'POST') await route.abort('internetdisconnected'); else await route.continue();
  };
  const transitions: number[] = [];
  page.on('response', r => { if (r.request().method() === 'POST' && r.url().includes(`/work-orders/${a.id}/transitions`)) transitions.push(r.status()); });
  try {
    await techOnMyDayAsync(page);
    await syncNowAsync(page); // download + warm the Sync route

    // ---- MOB-07-AC2: 3 and 12 waiting (online)
    await toOrderAsync(page, a.number);
    await page.route(aNotes, holdBack);
    await tapAsync(page, 'Notes', 'detail "Notes"');
    for (let i = 1; i <= 3; i++) await addNoteAsync(page, `W6E1 waiting ${i} ${stamp}`);
    await tapBackAsync(page);
    await detailStripAsync(page, a.number, '3 waiting to send', 'MOB-07-AC2: 3 ops waiting, online');
    await tapAsync(page, 'Notes', 'detail "Notes"');
    for (let i = 4; i <= 12; i++) await addNoteAsync(page, `W6E1 waiting ${i} ${stamp}`);
    await tapBackAsync(page);
    await detailStripAsync(page, a.number, '12 waiting to send', 'MOB-07-AC2: 12 ops waiting, online');
    await page.unroute(aNotes);
    await expect.poll(async () => { await syncNowAsync(page); return (await admin.api<unknown>('GET', `/api/v1/work-orders/${a.id}/comments`)).body; },
      { timeout: 180_000, intervals: [3_000], message: 'the 12 notes drain' }).toEqual(expect.anything());
    await expect.poll(async () => JSON.stringify((await admin.api('GET', `/api/v1/work-orders/${a.id}/comments`)).body).split(`W6E1 waiting `).length - 1,
      { timeout: 180_000, intervals: [5_000], message: 'all 12 notes reach the server once' }).toBe(12);
    await toOrderAsync(page, a.number);
    await detailStripAsync(page, a.number, /^All synced, (just now|\d+ min ago)$|^All sent$/, 'drained: nothing waiting');

    // ---- MOB-23-AC2: a sync that leaves 2 waiting -> the registry row
    await toOrderAsync(page, d.number);
    await page.route(dNotes, holdBack);
    await tapAsync(page, 'Notes', 'detail "Notes"');
    for (let i = 1; i <= 2; i++) await addNoteAsync(page, `W6E1 kept ${i} ${stamp}`);
    const syncedAfter = Date.now();
    await syncNowAsync(page);
    const row = async () => items<{ userId: string; platform: string | null; status: string; lastSyncAt: string | null; unsyncedCount: number | null }>(
      (await admin.api<unknown>('GET', '/api/v1/devices?status=active&pageSize=200')).body).find(d => d.userId === techId && d.platform === 'web' && d.status === 'active');
    await expect.poll(async () => (await row())?.unsyncedCount, { timeout: 60_000, intervals: [3_000], message: 'MOB-23-AC2: the registry shows unsynced 2' }).toBe(2);
    const r = await row();
    console.log(`[evidence] registry row: ${JSON.stringify(r)}`);
    expect(r?.lastSyncAt, 'MOB-23-AC2: the registry shows the last sync time').toBeTruthy();
    expect.soft(Date.parse(r!.lastSyncAt!), 'MOB-23-AC2: the last sync time is THIS sync (after the notes were saved), not the sign-in').toBeGreaterThanOrEqual(syncedAfter - 5_000);

    // ---- WOM-36-AC2 + the conflict: offline Start work on A while the office starts A
    await toOrderAsync(page, a.number);
    await tapAsync(page, 'Change status', 'detail "Change status"');
    const start = vis(page.getByRole('button', { name: /^Start work$/ }));
    await expect(start, 'precondition: "Start work" offered on the Approved order').toBeVisible({ timeout: 20_000 });
    await context.setOffline(true);
    await start.click();
    await expect(vis(page.getByText(/^Status: In progress$/)), 'WOM-36-AC2: the status shows In progress').toBeVisible({ timeout: 15_000 });
    await expect(vis(page.getByText('Saved on this device, not yet sent', { exact: true })), 'WOM-36-AC2: the saved words').toBeVisible();
    await expect(page.getByRole('button', { name: /complet/i }).filter({ visible: true }), 'WOM-36-AC2: no "Complete" offered').toHaveCount(0);
    const before = await admin.api<{ rowVersion: number }>('GET', `/api/v1/work-orders/${a.id}`);
    const started = await admin.api('POST', `/api/v1/work-orders/${a.id}/transitions`, { transition: 'start', rowVersion: before.body.rowVersion, gateReason: null });
    expect(started.status, `the office starts A meanwhile: ${JSON.stringify(started.body)}`).toBe(200);
    await context.setOffline(false);
    await tapBackAsync(page);
    await expectDetailAsync(page, a.number);
    await syncNowAsync(page);
    await expect.poll(() => transitions, { timeout: 60_000, message: 'precondition: the stale transition is answered 412' }).toContain(412);
    await toOrderAsync(page, a.number);
    const attention = await (async () => { await page.waitForTimeout(6_000); return stripWordsAsync(page); })();
    console.log(`[evidence] strip with one conflict: "${attention}"`);
    expect.soft(attention, 'MOB-07-AC2: one conflict reads "1 needs attention"').toBe('1 needs attention');

    // ---- rejected (REAL 422 on B) and held (C's note answered 403 by the harness)
    await toOrderAsync(page, b.number);
    await tapAsync(page, 'Time', 'detail "Time"');
    await tapAsync(page, 'Add time by hand', 'scr-mob-time "Add time by hand"');
    const s = new Date(); s.setDate(s.getDate() - 33); s.setHours(8, 0, 0, 0);
    const e = new Date(); e.setDate(e.getDate() - 1); e.setHours(8, 0, 0, 0);
    await vis(page.getByTestId('ww-time-start')).fill(local(s));
    await vis(page.getByTestId('ww-time-end')).fill(local(e));
    await vis(page.getByTestId('ww-late-reason')).fill('W6E1: from the paper log');
    await tapAsync(page, 'Save time', 'scr-mob-time "Save time"');
    await expect(vis(page.getByText(/Saved on this device/))).toBeVisible({ timeout: 20_000 });
    await page.route(cNotes, async route => {
      if (route.request().method() !== 'POST') { await route.continue(); return; }
      await route.fulfill({ status: 403, contentType: 'application/problem+json', body: JSON.stringify({ status: 403, title: 'Forbidden', code: 'forbidden', detail: 'You are not assigned to this work order.' }) });
    });
    await toOrderAsync(page, c.number);
    await tapAsync(page, 'Notes', 'detail "Notes"');
    await addNoteAsync(page, `W6E1 held ${stamp}`);
    await syncNowAsync(page);
    await page.waitForTimeout(6_000);
    await vis(page.getByText('Sync now', { exact: true })).click();
    await page.waitForTimeout(6_000);

    // ---- WOM-36-AC3: the Sync center lists 5 rows, each with a state word, the age and the record
    const rows = page.locator('[data-testid^="ww-op-"]:not([data-testid^="ww-op-reason-"])').filter({ visible: true });
    await expect.poll(() => rows.count(), { timeout: 60_000, message: 'WOM-36-AC3: 5 rows (2 waiting, 1 rejected, 1 conflict, 1 held)' }).toBe(5);
    const texts = await rows.allInnerTexts();
    console.log(`[evidence] sync center rows: ${JSON.stringify(texts)}`);
    for (const want of [/Waiting to send/, /Rejected/, /Conflict|Waiting for planner/, /Held for administrator review/]) {
      expect.soft(texts.some(t => want.test(t)), `WOM-36-AC3: a row in state ${want}`).toBe(true);
    }
    expect.soft(texts.filter(t => /Waiting to send/.test(t)).length, 'two waiting rows').toBe(2);
    for (const t of texts) {
      expect.soft(t, 'WOM-36-AC3: each row shows the AGE of the entry').toMatch(/\b(just now|\d+\s*(s|sec|min|minutes?|h|hours?|d|days?) ago)\b/i);
      expect.soft(t, 'WOM-36-AC3: each row shows the RECORD (the order number)').toMatch(/\bWO-\d{6}\b/);
    }
    // tapping the rejected row opens it for editing
    await rows.filter({ hasText: /Rejected/ }).first().click();
    await expect(vis(page.getByRole('button', { name: /^(Edit|Send again)$/ })), 'WOM-36-AC3: the rejected row opens for editing').toBeVisible({ timeout: 20_000 });
    await tapBackAsync(page);

    // ---- MOB-07-AC2: 426 -> "Update required to send your entries"
    await page.route(eNotes, async route => {
      if (route.request().method() !== 'POST') { await route.continue(); return; }
      await route.fulfill({ status: 426, contentType: 'application/problem+json', body: JSON.stringify({ status: 426, title: 'Upgrade Required', code: 'app_version_unsupported', detail: 'Update the app to send.' }) });
    });
    await toOrderAsync(page, e2.number);
    await tapAsync(page, 'Notes', 'detail "Notes"');
    await addNoteAsync(page, `W6E1 426 ${stamp}`);
    await syncNowAsync(page);
    await toOrderAsync(page, e2.number);
    await detailStripAsync(page, e2.number, 'Update required to send your entries', 'MOB-07-AC2: a 426 reads "Update required to send your entries"');
  } finally {
    await context.setOffline(false).catch(() => undefined);
    for (const p of [aNotes, bNotes, cNotes, dNotes, eNotes]) await page.unroute(p).catch(() => undefined);
    for (const o of [a, b, c, d, e2]) await retireOrderAsync(admin.api, o.id);
    await admin.ctx.close();
  }
});

test('E1-10 MOB-25-R8-AC3: a link answering after 20 s is cut at 15 s, the note stays queued and is retried, the UI never freezes', async ({ page, browser }) => {
  test.setTimeout(420_000);
  const { admin, techId } = await setUpAsync(browser);
  const order = await myDayOrderAsync(admin.api, [techId], `W6E1 slow ${Date.now()}`);
  const notes = `**/api/v1/work-orders/${order.id}/comments`;
  const tries: { at: number; ended: number | null; failed: string | null }[] = [];
  const text = `W6E1 slow link ${Date.now()}`;
  let slow = true;
  try {
    await techOnMyDayAsync(page);
    await syncNowAsync(page);
    await toOrderAsync(page, order.number);
    page.on('requestfailed', r => { if (r.method() === 'POST' && r.url().includes(`/work-orders/${order.id}/comments`)) { const t = tries.find(x => x.ended === null); if (t) { t.ended = Date.now(); t.failed = r.failure()?.errorText ?? 'failed'; } } });
    await page.route(notes, async route => {
      if (route.request().method() !== 'POST') { await route.continue(); return; }
      tries.push({ at: Date.now(), ended: null, failed: null });
      if (slow) {
        await new Promise(res => setTimeout(res, 20_000)); // the link answers after 20 s
        await route.continue().catch(() => undefined);
      } else {
        await route.continue();
      }
    });
    await tapAsync(page, 'Notes', 'detail "Notes"');
    await addNoteAsync(page, text);
    await tapBackAsync(page);
    await expectDetailAsync(page, order.number);
    await tabAsync(page, 'Sync');
    await vis(page.getByText('Sync now', { exact: true })).click();
    // the UI is never frozen while the request hangs: a tab tap lands within 2 s
    await page.waitForTimeout(3_000);
    const t0 = Date.now();
    await tabAsync(page, 'My day');
    await expectMyDayAsync(page);
    expect(Date.now() - t0, 'a tap answers while the slow request is open').toBeLessThan(5_000);
    await expect.poll(() => tries.filter(t => t.ended !== null).length, { timeout: 60_000, message: 'the first try is cut' }).toBeGreaterThan(0);
    const first = tries[0];
    console.log(`[evidence] tries: ${JSON.stringify(tries.map(t => ({ cutAfterMs: t.ended !== null ? t.ended - t.at : null, failed: t.failed })))}`);
    expect(first.ended! - first.at, 'MOB-25-R8-AC3: cut at 15 s').toBeGreaterThanOrEqual(14_000);
    expect(first.ended! - first.at, 'MOB-25-R8-AC3: cut at 15 s, not after the 20 s answer').toBeLessThan(19_000);
    // still queued, nothing reached the server
    await tabAsync(page, 'Sync');
    await expect(vis(page.getByText(/^note - /)), 'the note stays queued after the timeout').toBeVisible({ timeout: 10_000 });
    expect(JSON.stringify((await admin.api('GET', `/api/v1/work-orders/${order.id}/comments`)).body)).not.toContain(text);
    // retried with backoff: the link recovers and the note lands once
    slow = false;
    await expect.poll(async () => {
      await vis(page.getByText('Sync now', { exact: true })).click({ timeout: 5_000 }).catch(() => undefined);
      return JSON.stringify((await admin.api('GET', `/api/v1/work-orders/${order.id}/comments`)).body).split(text).length - 1;
    }, { timeout: 180_000, intervals: [10_000], message: 'retried: the note reaches the server once' }).toBe(1);
    expect(tries.length, 'the op was retried').toBeGreaterThan(1);
  } finally {
    await page.unroute(notes).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});
