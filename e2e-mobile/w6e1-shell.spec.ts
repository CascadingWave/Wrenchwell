// Run 8 EVIDENCE ROUND W6-E1 (QA Engineer, K8-107): the shell, LIVE on the REAL screens (taps only after sign-in).
//   E1-01 MOB-01-AC2: the web export at 390x844 - the sign-in screen renders, body text >= 16 px, the primary button >= 48x48,
//         and the banner "Test target, not for field use" is visible.
//   E1-02 MOB-01-AC3: every request from sign-in through My day goes to the configured API base only (the export's own
//         origin, /api proxied - EXPO_PUBLIC_API_BASE=http://127.0.0.1:8082); with the network then OFF the shell still
//         renders (tab bar, My day) and shows the text "Offline".
//         NOTE (web target): the static export cannot be STARTED with the network off (no service worker), so "started with
//         the network off" is the running app losing the network - disclosed.
//   E1-03 WOM-36-AC4: at 320 px, My day and the work order screen have no horizontal scroll, body text >= 16 px and every
//         primary action >= 48x48 (caption text, 13 px by the token floor, is not body text and is listed, not asserted).
import { expect, test } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { openMobileSignInAsync } from './support-w1';
import { expectMyDayAsync, myDayOrderAsync, openOrderFromMyDayAsync, retireOrderAsync, tabBar, tapTabAsync, vis } from './support-w2';
import { fontSizesAsync, horizontalOverflowAsync, setUpAsync, targetsAsync, techOnMyDayAsync } from './support-w6e1';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

test.describe('390x844', () => {
  test.use({ viewport: { width: 390, height: 844 } });
  test('E1-01 MOB-01-AC2: sign-in at 390x844 - banner, body text >= 16 px, primary button >= 48x48', async ({ page }) => {
    await openMobileSignInAsync(page);
    await expect(vis(page.getByTestId('ww-sign-in')), 'the sign-in screen renders').toBeVisible({ timeout: 20_000 });
    await expect(vis(page.getByText('Test target, not for field use', { exact: true })), 'the web-target banner').toBeVisible();
    // body text: the form's fields (what the person types and reads) and the labels
    const field = vis(page.getByTestId('ww-email'));
    const fieldPx = await field.evaluate(e => parseFloat(getComputedStyle(e).fontSize));
    expect(fieldPx, 'the sign-in field text size').toBeGreaterThanOrEqual(16);
    const sizes = await fontSizesAsync(page);
    console.log(`[evidence] ${'font sizes'}: ${JSON.stringify(sizes)}`);
    const body = sizes.filter(s => s.text !== 'Test target, not for field use');
    const small = body.filter(s => s.px < 16);
    console.log(`[evidence] ${'text under 16 px (listed)'}: ${JSON.stringify(small)}`);
    const button = vis(page.getByTestId('ww-sign-in'));
    const box = await button.boundingBox();
    expect(box, 'the primary button has a box').not.toBeNull();
    expect(Math.round(box!.width), 'primary button width').toBeGreaterThanOrEqual(48);
    expect(Math.round(box!.height), 'primary button height').toBeGreaterThanOrEqual(48);
    const btnPx = await button.evaluate(e => {
      const t = e.querySelector('*') ?? e;
      return parseFloat(getComputedStyle(t as Element).fontSize);
    });
    expect(btnPx, 'the primary button label size').toBeGreaterThanOrEqual(16);
    expect(small.filter(s => /Sign in|Organization|Email|Password/i.test(s.text)), 'the form labels are body text >= 16 px').toEqual([]);
  });
});

test('E1-02 MOB-01-AC3: only the API base is contacted; offline the shell renders and says "Offline"', async ({ page, context, browser }) => {
  test.setTimeout(300_000);
  const { admin } = await setUpAsync(browser);
  const seen: URL[] = [];
  page.on('request', r => { const u = new URL(r.url()); if (u.protocol.startsWith('http')) seen.push(u); });
  try {
    await techOnMyDayAsync(page);
    await tapTabAsync(page, 'Sync');
    await vis(page.getByText('Sync now', { exact: true })).click();
    await page.waitForTimeout(6_000);
    await tapTabAsync(page, 'My day');
    await expectMyDayAsync(page);
    const origins = [...new Set(seen.map(u => u.origin))];
    expect(seen.some(u => u.pathname.startsWith('/api/')), 'the API was called').toBe(true);
    expect(origins, 'every request went to the configured API base (the export origin, /api proxied)').toEqual(['http://127.0.0.1:8082']);

    await context.setOffline(true);
    await tapTabAsync(page, 'Sync');
    await tapTabAsync(page, 'My day');
    await expect(tabBar(page), 'offline: the shell still renders (tab bar)').toBeVisible();
    await expect(vis(page.getByRole('heading', { name: /^My day\b/ })), 'offline: My day still renders').toBeVisible();
    const words = await page.locator('body').innerText();
    console.log(`[evidence] ${'offline screen text'}: ${words.slice(0, 600)}`);
    await expect(vis(page.getByText(/\bOffline\b/)), 'offline: the shell shows the text "Offline" (MOB-01-AC3)').toBeVisible({ timeout: 15_000 });
  } finally {
    await context.setOffline(false).catch(() => undefined);
    await admin.ctx.close();
  }
});

test('E1-03 WOM-36-AC4: 320 px - My day and the work order: no horizontal scroll, body text >= 16 px, primary actions >= 48x48', async ({ page, browser }) => {
  test.setTimeout(300_000);
  const { admin, techId } = await setUpAsync(browser);
  const order = await myDayOrderAsync(admin.api, [techId], `W6E1 width ${Date.now()}`);
  try {
    expect(page.viewportSize()?.width, 'the phone project runs at 320 px').toBe(320);
    await techOnMyDayAsync(page);
    const report: Record<string, unknown> = {};
    for (const where of ['My day', 'Work order'] as const) {
      if (where === 'Work order') await openOrderFromMyDayAsync(page, order.number);
      else await expect(vis(page.getByTestId('ww-myday-row').filter({ hasText: order.number }))).toBeVisible({ timeout: 30_000 });
      await page.waitForTimeout(1_000);
      const overflow = await horizontalOverflowAsync(page);
      const sizes = await fontSizesAsync(page);
      const targets = await targetsAsync(page);
      report[where] = { overflow, small: sizes.filter(s => s.px < 16), targetsUnder48: targets.filter(t => t.w < 48 || t.h < 48) };
      expect.soft(overflow, `${where}: no horizontal scroll at 320 px`).toBe(false);
      // body text: every visible text except the caption tier (13 px token, patterns-applied 14) - row titles, headings, actions
      const rows = where === 'My day' ? page.getByTestId('ww-myday-row').filter({ visible: true }) : page.getByRole('button').filter({ visible: true });
      const rowPx = await rows.first().evaluate(e => {
        const t = [...e.querySelectorAll('*')].find(x => (x.textContent ?? '').trim().length > 0 && x.children.length === 0) ?? e;
        return parseFloat(getComputedStyle(t).fontSize);
      });
      expect.soft(rowPx, `${where}: the row/action text (body) is >= 16 px`).toBeGreaterThanOrEqual(16);
      expect.soft(targets.filter(t => t.w < 48 || t.h < 48), `${where}: every action is at least 48x48`).toEqual([]);
    }
    console.log(`[evidence] ${'measurements'}: ${JSON.stringify(report)}`);
  } finally {
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});
