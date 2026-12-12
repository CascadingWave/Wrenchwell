// Run 8 EVIDENCE ROUND W6-E2 (QA Engineer, K8-107): MR8-11-AC5 on the web target - the device report sends storeDamaged.
// The web target CAN damage its store: the harness overwrites the stored integrity probe ('meta'/'probe') of the person's
// IndexedDB partition with bytes that do not decrypt (the web store's stand-in for a truncated SQLite file; the native
// truncated-file case stays DEVICE-OWED), then the app is opened again (a reload = a new web install, sign-in again on the
// REAL screens). Observed LIVE: the store reports damage, the screen says "Local data damaged: contact your administrator"
// (no blank list), the PUT /api/v1/mobile/devices/{id} carries storeDamaged: true, and the administrator's registry counts it.
// The browser context is fresh per test, so the damaged partition dies with it (self-isolating).
// K8-127 DISCLOSED EDIT (Developer, 2026-11-14): the registry assertion reads the contracted field storeDamagedCount
// (see the "Was:" line at the assertion); every other assertion is unchanged.
// K8-139 DISCLOSED EDIT (Developer, 2026-11-15; review verify_074d95ae #8): the registry assertion is made on THIS test's
// own device row (the id in the device report PUT path), never on any active web device of the same technician.
import { expect, test } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { TechEmail, items, mobileSignInAsync, revokeWebInstallsAsync } from './support-w1';
import { setUpAsync, techOnMyDayAsync } from './support-w6e1';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

test('E2-17 MR8-11-AC5: a damaged web store is detected, kept, shown in words, and the device report sends storeDamaged: true', async ({ page, browser }) => {
  test.setTimeout(360_000);
  const { admin, techId } = await setUpAsync(browser);
  const puts: { path: string; body: Record<string, unknown> }[] = [];
  page.on('request', r => {
    if (r.method() === 'PUT' && /\/api\/v1\/mobile\/devices\//.test(r.url())) puts.push({ path: new URL(r.url()).pathname, body: (r.postDataJSON() ?? {}) as Record<string, unknown> });
  });
  try {
    await techOnMyDayAsync(page);
    await page.waitForTimeout(5_000);
    const damaged = await page.evaluate(async () => {
      const dbs = (await indexedDB.databases()).map(d => d.name ?? '').filter(n => n.startsWith('wrenchwell-web-store'));
      for (const name of dbs) {
        await new Promise<void>((resolve, reject) => {
          const req = indexedDB.open(name);
          req.onerror = () => reject(req.error);
          req.onsuccess = () => {
            const db = req.result;
            const tx = db.transaction('meta', 'readwrite');
            tx.objectStore('meta').put({ iv: [1, 2, 3], data: [9, 9, 9, 9] }, 'probe'); // does not decrypt
            tx.oncomplete = () => { db.close(); resolve(); };
            tx.onerror = () => reject(tx.error);
          };
        });
      }
      return dbs;
    });
    console.log(`[evidence] damaged partitions: ${JSON.stringify(damaged)}`);
    expect(damaged.length, 'precondition: the person has a web store partition').toBeGreaterThan(0);
    await page.reload(); // the app opens again (a new web install: the keystore is memory-only)
    await revokeWebInstallsAsync(admin.api, [techId]);
    const putsBefore = puts.length;
    await mobileSignInAsync(page, TechEmail);
    await expect(page.getByText('Local data damaged: contact your administrator').filter({ visible: true }).first(),
      'MR8-11-AC5: the words, never a blank list').toBeVisible({ timeout: 60_000 });
    await expect.poll(() => puts.slice(putsBefore).filter(p => p.body['storeDamaged'] === true).length,
      { timeout: 60_000, message: 'MR8-11-AC5: the device report PUT carries storeDamaged: true' }).toBeGreaterThan(0);
    const sent = puts.slice(putsBefore).find(p => p.body['storeDamaged'] === true)!;
    console.log(`[evidence] device report: ${sent.path} ${JSON.stringify(sent.body)}`);
    const rows = items<Record<string, unknown>>((await admin.api<unknown>('GET', '/api/v1/devices?status=active&pageSize=200')).body)
      .filter(d => d['userId'] === techId && d['platform'] === 'web');
    console.log(`[evidence] registry rows: ${JSON.stringify(rows)}`);
    // K8-127 DISCLOSED EDIT (Developer): the registry's contracted field is storeDamagedCount (M208 store_damaged_count,
    // K8-103; DeviceRegistryService); the regex below never matched it ("storeDamagedCount" has no quote right before
    // "damaged" nor right after "storeDamaged"), so a counted damage failed. Now asserted on that exact field: stricter.
    // Was: expect(JSON.stringify(rows), 'the registry counts the damage').toMatch(/"(storeDamaged|damaged\w*)":\s*(true|[1-9])/i);
    // K8-139 DISCLOSED EDIT (Developer; review verify_074d95ae #8): an older active web device of the same technician on a
    // long-lived database could meet rows.some(...); the assertion is now on THIS test's device row, whose id is the one in
    // the device report PUT path (/api/v1/mobile/devices/<device row id>, mobile/src/device/report.ts). Stricter.
    // Was: expect(rows.some(d => typeof d['storeDamagedCount'] === 'number' && (d['storeDamagedCount'] as number) >= 1), ...).toBe(true);
    const ownId = sent.path.split('/').pop()!.toLowerCase();
    const own = rows.find(d => String(d['id']).toLowerCase() === ownId);
    expect(own, `this test's device row ${ownId} is in the registry: ${JSON.stringify(rows)}`).toBeDefined();
    expect(own!['storeDamagedCount'], `the registry counts the damage on this device (storeDamagedCount >= 1): ${JSON.stringify(own)}`)
      .toBeGreaterThanOrEqual(1);
  } finally {
    await admin.ctx.close();
  }
});
