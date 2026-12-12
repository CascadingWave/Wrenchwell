// Run 8 EVIDENCE ROUND W6-E2 (QA Engineer, K8-107: Resolved only with live evidence through the REAL screens): the sync
// protocol entries, LIVE on the 320 px web export against the full backend (API 5422). Every hop after sign-in is a TAP.
// page.route stands in for the network ONLY where the live stack cannot be made to give the answer - each use is named:
//   E2-01 MR8-02-AC2  the headers on the note op the device really sends (observed on the wire, no route).
//   E2-02 MR8-02-AC3 / MR8-16-AC2 (portal half)  a 200 with an HTML body (a captive portal: the harness answers the
//         note POST with text/html) -> a network failure: the op stays queued, nothing is "Sent", nothing reaches the
//         server; when the portal is gone the same note lands once.
//   E2-03 MR8-16-AC3 / MR8-02-AC4 (426 half)  a 426 during a batch of 6 (the harness answers the note POST 426: the live
//         API cannot be made to refuse this app version) -> one POST only, all 6 stay "Update required to send", the strip
//         says "Update required to send your entries", My day still shows the local work.
//   E2-04 MR8-16-AC1  10 notes queued offline in the foreground; the network returns; NO TAP -> a POST within 30 s and the
//         indicator ends "All sent" (or "All synced ...") by itself; the 10 notes reach the server once each.
import { expect, test, type Page, type Route } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { expectDetailAsync, expectMyDayAsync, myDayOrderAsync, openOrderFromMyDayAsync, retireOrderAsync, tapAsync, tapBackAsync, vis } from './support-w2';
import { addNoteAsync, setUpAsync, stripWordsAsync, tabAsync, techOnMyDayAsync } from './support-w6e1';
import type { Api } from './support-w1';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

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

async function notesOnServerAsync(api: Api, orderId: string, text: string): Promise<number> {
  return JSON.stringify((await api('GET', `/api/v1/work-orders/${orderId}/comments`)).body).split(text).length - 1;
}

function opRows(page: Page) {
  return page.locator('[data-testid^="ww-op-"]:not([data-testid^="ww-op-reason-"])').filter({ visible: true });
}

test('E2-01 MR8-02-AC2: the note op the device sends carries X-Client-Operation-Id and the other client headers', async ({ page, browser }) => {
  test.setTimeout(300_000);
  const { admin, techId } = await setUpAsync(browser);
  const order = await myDayOrderAsync(admin.api, [techId], `W6E2 headers ${Date.now()}`);
  const seen: Record<string, string>[] = [];
  page.on('request', r => { if (r.method() === 'POST' && r.url().includes(`/work-orders/${order.id}/comments`)) seen.push(r.headers()); });
  try {
    await techOnMyDayAsync(page);
    await syncNowAsync(page);
    await toOrderAsync(page, order.number);
    await tapAsync(page, 'Notes', 'detail "Notes"');
    await addNoteAsync(page, `W6E2 headers ${Date.now()}`);
    await syncNowAsync(page);
    await expect.poll(() => seen.length, { timeout: 60_000, message: 'the note POST is sent' }).toBeGreaterThan(0);
    const h = seen[0];
    const names = Object.keys(h).filter(k => k.startsWith('x-') || k === 'authorization').sort();
    console.log(`[evidence] note POST header names: ${JSON.stringify(names)}; op id ${h['x-client-operation-id']}; platform ${h['x-client-platform']}; app ${h['x-app-version']}; time ${h['x-client-time']}; offset ${h['x-client-clock-offset-ms']}`);
    expect(h['x-client-operation-id'], 'X-Client-Operation-Id').toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[0-9a-f]{4}-[0-9a-f]{12}$/);
    expect(h['authorization'], 'Authorization (bearer)').toMatch(/^Bearer \S+/);
    expect(h['x-app-version'], 'X-App-Version').toMatch(/^\d+\.\d+\.\d+/);
    expect(h['x-client-platform'], 'X-Client-Platform').toBe('web');
    expect(h['x-device-id'], 'X-Device-Id').toBeTruthy();
    expect(Number.isNaN(Date.parse(h['x-client-time'] ?? '')), 'X-Client-Time is a time').toBe(false);
    expect(h['x-client-clock-offset-ms'], 'X-Client-Clock-Offset-Ms').toMatch(/^-?\d+$/);
  } finally {
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});

test('E2-02 MR8-02-AC3 / MR8-16-AC2: a 200 HTML captive-portal answer is a network failure - queued, never Sent, nothing on the server', async ({ page, browser }) => {
  test.setTimeout(420_000);
  const { admin, techId } = await setUpAsync(browser);
  const order = await myDayOrderAsync(admin.api, [techId], `W6E2 portal ${Date.now()}`);
  const notes = `**/api/v1/work-orders/${order.id}/comments`;
  const text = `W6E2 portal ${Date.now()}`;
  let portalAnswers = 0;
  const portal = async (route: Route) => {
    if (route.request().method() !== 'POST') { await route.continue(); return; }
    portalAnswers++;
    await route.fulfill({ status: 200, contentType: 'text/html', body: '<html><body><h1>Sign in to Guest Wi-Fi</h1></body></html>' });
  };
  try {
    await techOnMyDayAsync(page);
    await syncNowAsync(page);
    await toOrderAsync(page, order.number);
    await page.route(notes, portal);
    await tapAsync(page, 'Notes', 'detail "Notes"');
    await addNoteAsync(page, text);
    await syncNowAsync(page);
    await expect.poll(() => portalAnswers, { timeout: 60_000, message: 'precondition: the note POST met the portal' }).toBeGreaterThan(0);
    const rows = await opRows(page).allInnerTexts();
    console.log(`[evidence] portal answers ${portalAnswers}; sync rows: ${JSON.stringify(rows)}`);
    expect(rows.some(t => /^note - /m.test(t) || /note/i.test(t)), 'MR8-02-AC3: the note stays listed').toBe(true);
    expect(rows.filter(t => /note/i.test(t)).every(t => /Waiting to send|Sending/.test(t)), 'MR8-02-AC3: the op stays QUEUED').toBe(true);
    expect(await notesOnServerAsync(admin.api, order.id, text), 'nothing reached the server').toBe(0);
    // nothing is marked applied: the ledger (Sent entries) never says "Sent" for it
    await tapAsync(page, 'Sent entries', 'scr-mob-sync "Sent entries"');
    await page.waitForTimeout(2_000);
    const ledger = await page.locator('[data-testid^="ww-ledger-"]').filter({ visible: true }).allInnerTexts();
    console.log(`[evidence] ledger during portal: ${JSON.stringify(ledger)}`);
    expect(ledger.filter(t => new RegExp(order.number).test(t) && /^Sent /m.test(t.split('\n')[1] ?? '')), 'MR8-16-AC2: nothing is marked applied').toHaveLength(0);
    await tapBackAsync(page);
    // the portal goes away: the same note lands ONCE
    await page.unroute(notes);
    await expect.poll(async () => { await syncNowAsync(page); return notesOnServerAsync(admin.api, order.id, text); },
      { timeout: 180_000, intervals: [5_000], message: 'after the portal the note reaches the server once' }).toBe(1);
  } finally {
    await page.unroute(notes).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});

test('E2-03 MR8-16-AC3 / MR8-02-AC4: a 426 in a batch of 6 sends no more, all 6 park as Update required, the banner shows, local work stays', async ({ page, context, browser }) => {
  test.setTimeout(420_000);
  const { admin, techId } = await setUpAsync(browser);
  const order = await myDayOrderAsync(admin.api, [techId], `W6E2 version ${Date.now()}`);
  const notes = `**/api/v1/work-orders/${order.id}/comments`;
  let posts = 0;
  try {
    await techOnMyDayAsync(page);
    await syncNowAsync(page);
    await toOrderAsync(page, order.number);
    await tapAsync(page, 'Notes', 'detail "Notes"');
    // the Notes screen (its code loads on first visit on the web export) is open ONLINE before the network goes
    await expect(vis(page.getByRole('button', { name: /^Add note/ })).first(), 'scr-mob-notes loaded online').toBeVisible({ timeout: 20_000 });
    await context.setOffline(true);
    for (let i = 1; i <= 6; i++) await addNoteAsync(page, `W6E2 batch ${i} ${Date.now()}`);
    await page.route(notes, async route => {
      if (route.request().method() !== 'POST') { await route.continue(); return; }
      posts++;
      await route.fulfill({ status: 426, contentType: 'application/problem+json', body: JSON.stringify({ status: 426, title: 'Upgrade Required', code: 'app_update_required', detail: 'Update the app to send.' }) });
    });
    await context.setOffline(false);
    await syncNowAsync(page);
    await expect.poll(() => posts, { timeout: 60_000, message: 'precondition: the first note met the 426' }).toBeGreaterThan(0);
    await page.waitForTimeout(8_000);
    const rows = await opRows(page).allInnerTexts();
    console.log(`[evidence] 426: POSTs ${posts}; sync rows: ${JSON.stringify(rows)}`);
    expect(posts, 'MR8-16-AC3: the remaining ops are NOT sent after the 426').toBe(1);
    expect(rows.filter(t => /Update required to send/.test(t)), 'MR8-16-AC3: all 6 stay queued as blocked_version').toHaveLength(6);
    await toOrderAsync(page, order.number);
    await expectDetailAsync(page, order.number);
    await expect.poll(() => stripWordsAsync(page), { timeout: 30_000, message: 'MR8-16-AC3: the banner' }).toBe('Update required to send your entries');
    // local work still shows (pull already allowed continues): the 6 entries are listed above (Sync center) and My day lists
    // the order. (scr-mob-notes is an entry screen - it lists no notes - so the entries are read on the Sync center.)
    await tabAsync(page, 'My day');
    await expectMyDayAsync(page);
    await expect(vis(page.getByText(order.number)).first(), 'My day still lists the order').toBeVisible();
  } finally {
    await context.setOffline(false).catch(() => undefined);
    await page.unroute(notes).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});

test('E2-04 MR8-16-AC1: 10 notes queued offline drain by themselves when the network returns - no tap - and the indicator ends at All sent', async ({ page, context, browser }) => {
  test.setTimeout(420_000);
  const { admin, techId } = await setUpAsync(browser);
  const order = await myDayOrderAsync(admin.api, [techId], `W6E2 resume ${Date.now()}`);
  const stamp = Date.now();
  const posts: number[] = [];
  page.on('request', r => { if (r.method() === 'POST' && r.url().includes(`/work-orders/${order.id}/comments`)) posts.push(Date.now()); });
  try {
    await techOnMyDayAsync(page);
    await syncNowAsync(page);
    await toOrderAsync(page, order.number);
    await tapAsync(page, 'Notes', 'detail "Notes"');
    // the Notes screen (its code loads on first visit on the web export) is open ONLINE before the network goes
    await expect(vis(page.getByRole('button', { name: /^Add note/ })).first(), 'scr-mob-notes loaded online').toBeVisible({ timeout: 20_000 });
    await context.setOffline(true);
    for (let i = 1; i <= 10; i++) await addNoteAsync(page, `W6E2 resume ${i} ${stamp}`);
    await tapBackAsync(page);
    await expectDetailAsync(page, order.number);
    await page.waitForTimeout(5_000);
    const back = Date.now();
    await context.setOffline(false); // NO tap from here on
    await expect.poll(() => posts.filter(t => t >= back).length, { timeout: 30_000, intervals: [1_000], message: 'MR8-16-AC1: sending starts within 30 s with no tap' }).toBeGreaterThan(0);
    console.log(`[evidence] first POST ${(posts.find(t => t >= back)! - back) / 1000} s after the network returned`);
    await expect.poll(() => stripWordsAsync(page), { timeout: 180_000, intervals: [3_000], message: 'MR8-16-AC1: the indicator ends at All sent, no tap' })
      .toEqual(expect.stringMatching(/^All sent$|^All synced, (just now|\d+ min ago)$/));
    console.log(`[evidence] strip: "${await stripWordsAsync(page)}"; POSTs ${posts.length}`);
    for (let i = 1; i <= 10; i++) expect(await notesOnServerAsync(admin.api, order.id, `W6E2 resume ${i} ${stamp}"`), `note ${i} once`).toBe(1);
  } finally {
    await context.setOffline(false).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});
