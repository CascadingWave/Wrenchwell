// Run 8 WIRING ROUND W4b (QA Engineer, tests first, RED; K8-98 finding 8): a SIGNED-OUT app never renders a signed-in screen.
// The cold deep-link case on the web target: a fresh browser context (no session, memory-only keystore empty) loads a deep
// URL directly - page.goto IS the case here (no tap can produce it). Observed at W4b (run5): a fresh load of
// /wo/{id}/notes rendered "Notes" with the shell strip ("Synced 2026-11-13T...") and "Add note", no session at all - the
// root layout's guard (K8-69 8) redirects only when appLock().locked() && hasAccess(), so with NO session it does nothing.
// Contract: the app lands on the sign-in screen (testID ww-sign-in, URL /sign-in) and shows nothing of a signed-in screen -
// no sync strip (ww-sync-strip), no tab bar (ww-tabbar), no screen heading of the deep route. (The web target has no PIN and
// no offline grant after a fresh load, so the K8-88 unlock path cannot apply here - Jest covers it: w4b-signed-out-guard.test.tsx.)
import { expect, test } from '@playwright/test';
import { randomUUID } from 'node:crypto';
import { skipUnlessServedAsync } from './support';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

const WoId = randomUUID(); // any work order id: the point is that NOTHING of the route renders without a session

for (const [path, title] of [[`/wo/${WoId}/notes`, /^Notes\b/], ['/sync', /^Sync\b/], ['/settings', /^Settings\b/]] as const) {
  test(`W4b-9 a fresh load of ${path.replace(WoId, '{id}')} with no session lands on sign-in and renders no signed-in screen`, async ({ page }) => {
    await page.goto(path);
    await expect(page.getByTestId('ww-sign-in').filter({ visible: true }), 'the sign-in screen').toBeVisible({ timeout: 20_000 });
    await expect(page).toHaveURL(/\/sign-in/);
    await expect(page.getByTestId('ww-sync-strip').filter({ visible: true }), 'no sync strip of a signed-in screen').toHaveCount(0);
    await expect(page.getByTestId('ww-tabbar').filter({ visible: true }), 'no tab bar').toHaveCount(0);
    await expect(page.getByRole('heading', { name: title }).filter({ visible: true }), `no "${title.source}" screen`).toHaveCount(0);
  });
}
