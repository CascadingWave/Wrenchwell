// K8-124 (disclosed): the registration counter excludes POST .../{id}/unregister (unregister was a DELETE before PLT-23-AC2 moved it to a POST). Was: every POST under /mobile/push/registrations.
// Run 8 EVIDENCE ROUND W6-E2 (QA Engineer, K8-107): push opt-in, the fake provider's in-app notice and an out-of-scope link,
// LIVE on the 320 px web export (full backend). Every hop after sign-in is a TAP, except the link itself (E2-16), which is
// opened in-app the way the router receives a link (softNavigateAsync: history push, no reload - the web keystore is
// memory-only, K8-112 (3)).
// page.route, named: the seeded organization has push OFF (MR8-20 settings need an approved push setting the live stack
// does not hold), so for E2-14/E2-15 the harness answers the phone's GET /api/v1/mobile/config with pushProvider "fake"
// and GET /api/v1/notifications/preferences with pushEnabled true (the REAL server answer, one field changed). Nothing
// else is routed; every POST reaches the real API.
//   E2-14 MOB-14-AC1  push registers ONLY when the person switches it on (K8-107 (4)): no POST /mobile/push/registrations at
//         sign-in; one after the toggle is switched on and saved; no host other than the licensee origin is contacted.
//   E2-15 MOB-14-AC4  provider fake on the web target: an assignment made by the office -> the in-app notice appears on the
//         phone (no tap), and no push token is requested from any push host.
//   E2-16 MR8-22-AC2  a link to a valid work order uuid outside the person's scope (a uuid the server answers 404 for - the
//         device cannot tell another organization's order from none; the server's isolation 404 is proven by
//         Run8IsolationR2Tests / R5aFeedTests) -> the screen reads "Not found" / "Not downloaded", nothing of a record shows.
import { expect, test, type Page, type Route } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { softNavigateAsync } from './support-w1';
import { expectMyDayAsync, myDayOrderAsync, retireOrderAsync, tapAsync, tapTabAsync, vis } from './support-w2';
import { uuidV7 } from './support-w5b';
import { setUpAsync, techOnMyDayAsync } from './support-w6e1';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

async function pushOnRoutesAsync(page: Page): Promise<void> {
  await page.route('**/api/v1/mobile/config', async (route: Route) => {
    const res = await route.fetch();
    const body = await res.json().catch(() => ({})) as Record<string, unknown>;
    await route.fulfill({ response: res, json: { ...body, pushProvider: 'fake' } });
  });
  await page.route('**/api/v1/notifications/preferences', async (route: Route) => {
    if (route.request().method() !== 'GET') { await route.continue(); return; }
    const res = await route.fetch();
    const body = await res.json().catch(() => ({})) as Record<string, unknown>;
    await route.fulfill({ response: res, json: { ...body, pushEnabled: true } });
  });
}

function hostsSeen(page: Page): Set<string> {
  const hosts = new Set<string>();
  page.on('request', r => { try { hosts.add(new URL(r.url()).host); } catch { /* data: urls */ } });
  return hosts;
}

test('E2-14 MOB-14-AC1: push registers only when the person switches it on, with the licensee server only', async ({ page, browser }) => {
  test.setTimeout(300_000);
  const { admin } = await setUpAsync(browser);
  const registrations: { at: number; status: number }[] = [];
  page.on('response', r => { if (r.request().method() === 'POST' && r.url().includes('/mobile/push/registrations') && !r.url().endsWith('/unregister')) registrations.push({ at: Date.now(), status: r.status() }); });
  const hosts = hostsSeen(page);
  try {
    await pushOnRoutesAsync(page);
    await techOnMyDayAsync(page);
    await page.waitForTimeout(8_000);
    const atSignIn = registrations.length;
    console.log(`[evidence] registrations before any toggle: ${JSON.stringify(registrations)}`);
    await tapTabAsync(page, 'Settings');
    await tapAsync(page, 'Notification settings', 'scr-mob-settings "Notification settings"');
    const overdue = vis(page.getByTestId('ww-push-toggle-work_order_overdue'));
    await expect(overdue, 'the push switches are offered (push on)').toBeVisible({ timeout: 30_000 });
    const was = await overdue.getAttribute('aria-checked');
    if (was === 'true') { await overdue.click(); await vis(page.getByText('Save', { exact: true })).click(); await page.waitForTimeout(3_000); }
    const beforeToggle = registrations.length;
    await vis(page.getByTestId('ww-push-toggle-work_order_overdue')).click();
    await vis(page.getByText('Save', { exact: true })).click();
    await page.waitForTimeout(8_000);
    console.log(`[evidence] registrations after switching on: ${JSON.stringify(registrations)}; hosts: ${JSON.stringify([...hosts])}`);
    // restore the person's choice (self-isolating)
    if (was !== 'true') { await vis(page.getByTestId('ww-push-toggle-work_order_overdue')).click(); await vis(page.getByText('Save', { exact: true })).click(); await page.waitForTimeout(2_000); }
    expect([...hosts].every(h => h === '127.0.0.1:8082'), `MOB-14-AC1: no host other than the licensee origin (${[...hosts].join(', ')})`).toBe(true);
    expect.soft(registrations.length, 'MOB-14-AC1: switching push on registers the token').toBeGreaterThan(beforeToggle);
    expect(atSignIn, 'MOB-14-AC1 (K8-107 (4)): NOTHING is registered at sign-in, before the person switches push on').toBe(0);
  } finally {
    await admin.ctx.close();
  }
});

test('E2-15 MOB-14-AC4: provider fake - an assignment shows the in-app notice and no push token is requested', async ({ page, browser }) => {
  test.setTimeout(300_000);
  const { admin, techId } = await setUpAsync(browser);
  const hosts = hostsSeen(page);
  let orderId: string | null = null;
  try {
    await pushOnRoutesAsync(page);
    await techOnMyDayAsync(page);
    await page.waitForTimeout(5_000);
    const before = (await page.locator('body').ariaSnapshot()).split('\n').filter(l => /assign/i.test(l));
    const order = await myDayOrderAsync(admin.api, [techId], `W6E2 in-app notice ${Date.now()}`);
    orderId = order.id;
    let seen: string[] = [];
    await expect.poll(async () => {
      seen = (await page.locator('body').ariaSnapshot()).split('\n').filter(l => /assign/i.test(l) && !before.includes(l));
      return seen.length;
    }, { timeout: 90_000, intervals: [3_000], message: 'MOB-14-AC4: the in-app notice of the assignment appears with no tap' }).toBeGreaterThan(0);
    console.log(`[evidence] in-app notice lines: ${JSON.stringify(seen)}; hosts ${JSON.stringify([...hosts])}`);
    expect([...hosts].every(h => h === '127.0.0.1:8082'), 'no push host is contacted for a token').toBe(true);
  } finally {
    console.log(`[evidence] hosts contacted: ${JSON.stringify([...hosts])}`);
    if (orderId !== null) await retireOrderAsync(admin.api, orderId);
    await admin.ctx.close();
  }
});

test('E2-16 MR8-22-AC2: a link to a work order outside the person\'s scope - the server answers 404 and the screen says so', async ({ page, browser }) => {
  test.setTimeout(240_000);
  const { admin } = await setUpAsync(browser);
  const id = uuidV7();
  const answers: number[] = [];
  page.on('response', r => { if (r.url().includes(`/work-orders/${id}`)) answers.push(r.status()); });
  try {
    await techOnMyDayAsync(page);
    await softNavigateAsync(page, `/wo/${id}`);
    await page.waitForTimeout(12_000);
    const screen = (await page.locator('body').ariaSnapshot()).replace(/\s+/g, ' ');
    console.log(`[evidence] server answers for /work-orders/${id}: ${JSON.stringify(answers)}; screen: ${screen.slice(0, 500)}`);
    expect(answers.every(s => s === 404), 'the server answers 404 (when asked)').toBe(true);
    expect(screen, 'MR8-22-AC2: the screen reads "Not found" or "Not downloaded"').toMatch(/Not found|Not downloaded/);
    expect(screen, 'nothing of a record shows').not.toMatch(/WO-\d{6}/);
    await tapTabAsync(page, 'My day').catch(() => undefined);
    await expectMyDayAsync(page).catch(() => undefined);
  } finally {
    await admin.ctx.close();
  }
});
