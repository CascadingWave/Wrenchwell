// Run 8 EVIDENCE ROUND W6-E1 (QA Engineer, K8-107): readings and notes offline (MOB-04-AC4, MOB-17-AC1..AC3), LIVE on the
// REAL screens. SEED NOTE (disclosed): the seed's meter units are hours, miles, kilometres, cycles, count - no psi - so the
// AC's 0-100 psi meter is a 0-100 COUNT gauge here (the unit words follow the unit). Set-up (admin API, synthetic): two seeded assets with no meters get a W6E1 meter each - a GAUGE 0-100 psi and
// a CUMULATIVE hours meter whose last reading is 18 450 h - and an order on each.
//   E1-18 MOB-17-AC1: 710 on the 0-100 psi meter -> inline "Expected 0 to 100 psi" and Save not offered until corrected.
//         MOB-04-AC4 + MOB-17-AC3: OFFLINE a note of 600 characters and a reading of 71.5 psi -> both in the Sync center as
//         waiting; the reading op carries 71.5 AND psi; back online the reading's first answer is LOST (the harness lets the
//         request reach the server and drops the response) -> retried -> both apply once (the reading deduplicated by SourceRef).
//   E1-19 MOB-17-AC2: 1 845 on the cumulative meter whose last reading is 18 450 h -> "Lower than the last reading (18 450 h)"
//         with a required note. (The meter carries a plausible range 0-1 000 000: run 1 found a meter with NO range refuses
//         every reading on the device with "Expected null to null Hours" - logged w6e1-readings-run2.log, a product defect.)
// QA NOTE (Run 8 Gate 4, K8-114 (4) "readings E1-18 unit label vs code"): the backend now adds SyncMeter's unit CODE to the feed,
// so the reading op's unit is compared with the meter unit's CODE (meters/lookups `code`), never its display label - the label
// is what the screen SHOWS (line "the unit is shown"), the code is what the op CARRIES. Was: same comparison, message named psi
// and gave no label/code context; the message now states the code expected and the label it must not be.
import { expect, test, type Page } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { items, type Api } from './support-w1';
import {
  expectDetailAsync, openOrderFromMyDayAsync, retireOrderAsync, tapAsync, tapBackAsync, tapTabAsync, vis,
} from './support-w2';
import { w4bOrderAsync } from './support-w4b';
import { addNoteAsync, setUpAsync, techOnMyDayAsync, tabAsync } from './support-w6e1';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

async function syncNowAsync(page: Page): Promise<void> {
  await tabAsync(page, 'Sync');
  await vis(page.getByText('Sync now', { exact: true })).click();
  await page.waitForTimeout(6_000);
}

type Unit = { id: string; code: string; label: string; active: boolean };
async function meterOnFreshAssetAsync(api: Api, skip: string[], o: { name: string; kind: 'gauge' | 'cumulative'; unit: RegExp; min: number | null; max: number | null }): Promise<{ assetId: string; locationId: string; meterId: string; unit: Unit }> {
  const lk = await api<{ units: Unit[]; sources: string[] }>('GET', '/api/v1/meters/lookups');
  const unit = lk.body.units.find(u => u.active && (o.unit.test(u.code) || o.unit.test(u.label)));
  expect(unit, `precondition: a meter unit ${o.unit}: ${JSON.stringify(lk.body.units)}`).toBeTruthy();
  const assets = items<{ id: string; shortCode: string }>((await api<unknown>('GET', '/api/v1/assets?pageSize=100')).body);
  for (const a of assets) {
    if (skip.includes(a.id)) continue;
    const m = await api<{ meters: unknown[] }>('GET', `/api/v1/assets/${a.id}/meters`);
    if (m.status !== 200 || (m.body.meters ?? []).length > 0) continue;
    const made = await api<{ id: string }>('POST', `/api/v1/assets/${a.id}/meters`,
      { name: o.name, kind: o.kind, unitValueId: unit!.id, source: lk.body.sources.includes('manual') ? 'manual' : lk.body.sources[0], rolloverValue: null, plausibleMin: o.min, plausibleMax: o.max });
    if (made.status >= 300) continue;
    const detail = await api<{ locationId: string }>('GET', `/api/v1/assets/${a.id}`);
    return { assetId: a.id, locationId: detail.body.locationId, meterId: made.body.id, unit: unit! };
  }
  // K8-127 (disclosed harness edit): every run of this spec puts a meter on one meter-less seeded asset, so a long-lived run
  // database runs out of them (the Gate 4 regression failed here at its precondition). Was: throw new Error('no seeded asset
  // without meters to carry the W6E1 meter') - now a fresh asset of a listed asset's class and location carries the meter.
  expect(assets.length, 'precondition: at least one asset to copy the class and location from').toBeGreaterThan(0);
  const ref = await api<{ classId: string; locationId: string }>('GET', `/api/v1/assets/${assets[0].id}`);
  const tag = `W6E1-${Date.now().toString(36).toUpperCase()}`;
  const fresh = await api<{ id: string }>('POST', '/api/v1/assets', {
    id: null, name: `W6E1 meter carrier ${tag}`, classId: ref.body.classId, locationId: ref.body.locationId, parentAssetId: null, tag,
    description: 'E2E W6E1 synthetic meter carrier', manufacturer: null, model: null, serialNumber: null, criticalityLevelId: null, safetyCritical: false,
    installDate: null, purchaseDate: null, purchaseCost: null, replacementValue: null, supplierName: null, catchAll: false, quickCreate: false,
    acknowledgedWarnings: ['naming_convention'], clientTime: null, deviceId: null,
  });
  expect(fresh.status, `precondition: a fresh asset for the W6E1 meter: ${JSON.stringify(fresh.body)}`).toBeLessThan(300);
  const made = await api<{ id: string }>('POST', `/api/v1/assets/${fresh.body.id}/meters`,
    { name: o.name, kind: o.kind, unitValueId: unit!.id, source: lk.body.sources.includes('manual') ? 'manual' : lk.body.sources[0], rolloverValue: null, plausibleMin: o.min, plausibleMax: o.max });
  expect(made.status, `precondition: the W6E1 meter on the fresh asset: ${JSON.stringify(made.body)}`).toBeLessThan(300);
  return { assetId: fresh.body.id, locationId: ref.body.locationId, meterId: made.body.id, unit: unit! };
}

test('E1-18 MOB-17-AC1 + MOB-04-AC4 + MOB-17-AC3: out of range refused; a 600-character note and 71.5 psi offline wait, carry the unit, and apply once', async ({ page, context, browser }) => {
  test.setTimeout(480_000);
  const { admin, techId } = await setUpAsync(browser);
  const stamp = Date.now();
  const g = await meterOnFreshAssetAsync(admin.api, [], { name: `W6E1 pressure ${stamp}`, kind: 'gauge', unit: /^count$/i, min: 0, max: 100 });
  const order = await w4bOrderAsync(admin.api, [techId], `W6E1 gauge ${stamp}`, { assetId: g.assetId, locationId: g.locationId });
  const note = `W6E1 ${stamp} `.padEnd(600, 'x');
  const readingPosts: { body: Record<string, unknown>; lost: boolean }[] = [];
  let loseNext = true;
  try {
    await techOnMyDayAsync(page);
    await syncNowAsync(page);
    await tabAsync(page, 'My day');
    await openOrderFromMyDayAsync(page, order.number);
    await tapAsync(page, 'Readings', 'detail "Readings"');
    await expect(vis(page.getByText(`W6E1 pressure ${stamp}`, { exact: true })), 'the meter is on the device').toBeVisible({ timeout: 20_000 });

    // MOB-17-AC1
    await vis(page.getByTestId('ww-reading-value')).fill('710');
    await tapAsync(page, 'Save reading', 'scr-mob-readings "Save reading"');
    await expect(vis(page.getByText(/^Expected 0 to 100 (count|Count)$/)), 'MOB-17-AC1: the inline range text').toBeVisible({ timeout: 10_000 });
    await expect.soft(page.getByRole('button', { name: /^Save reading$/ }).filter({ visible: true }), 'MOB-17-AC1: Save is not offered until corrected').toHaveCount(0);
    await expect(page.getByText('Saved on this device, not yet sent').filter({ visible: true }), '710 was not saved').toHaveCount(0);

    // the web export loads a screen's code on its first visit: Notes is opened ONLINE once before the network goes off
    await tapBackAsync(page);
    await tapAsync(page, 'Notes', 'detail "Notes"');
    await expect(vis(page.getByRole('button', { name: /^Add note$/ }))).toBeVisible({ timeout: 20_000 });
    await tapBackAsync(page);
    await tapAsync(page, 'Readings', 'detail "Readings"');
    // MOB-04-AC4 + MOB-17-AC3 offline
    await page.route(`**/api/v1/meters/${g.meterId}/readings`, async r => {
      if (r.request().method() !== 'POST') { await r.continue(); return; }
      const lost = loseNext;
      readingPosts.push({ body: JSON.parse(r.request().postData() ?? '{}'), lost });
      if (lost) { loseNext = false; await r.fetch().catch(() => undefined); await r.abort('connectionreset'); return; } // reached the server, answer lost
      await r.continue();
    });
    await context.setOffline(true);
    await vis(page.getByTestId('ww-reading-value')).fill('71.5');
    await expect(vis(page.getByText(/^(count|Count)$/)), 'MOB-17-AC3: the unit is shown').toBeVisible();
    await tapAsync(page, 'Save reading', 'scr-mob-readings "Save reading"');
    await expect(vis(page.getByText('Saved on this device, not yet sent', { exact: true }))).toBeVisible({ timeout: 10_000 });
    await tapBackAsync(page);
    await expectDetailAsync(page, order.number);
    await tapAsync(page, 'Notes', 'detail "Notes"');
    await addNoteAsync(page, note);
    await tapBackAsync(page);
    await expectDetailAsync(page, order.number);
    await tabAsync(page, 'Sync');
    const rows = page.locator('[data-testid^="ww-op-"]:not([data-testid^="ww-op-reason-"])').filter({ visible: true });
    await expect(rows.filter({ hasText: /^reading - / }).filter({ hasText: 'Waiting to send' }), 'MOB-04-AC4: the reading waits in the Sync center').toHaveCount(1, { timeout: 15_000 });
    await expect(rows.filter({ hasText: /^note - / }).filter({ hasText: 'Waiting to send' }), 'MOB-04-AC4: the note waits in the Sync center').toHaveCount(1);

    await context.setOffline(false);
    type Reading = { value: number; sourceRef?: string | null };
    let readings: Reading[] = [];
    await expect.poll(async () => {
      await vis(page.getByText('Sync now', { exact: true })).click({ timeout: 5_000 }).catch(() => undefined);
      const h = await admin.api<unknown>('GET', `/api/v1/meters/${g.meterId}/readings?pageSize=50`);
      readings = items<Reading>(h.body);
      const notes = JSON.stringify((await admin.api('GET', `/api/v1/work-orders/${order.id}/comments`)).body).split(note).length - 1;
      return { readings: readings.filter(x => Number(x.value) === 71.5).length, notes, retried: readingPosts.length >= 2 };
    }, { timeout: 180_000, intervals: [5_000], message: 'MOB-04-AC4: both apply once; the reading was retried after its lost answer' })
      .toEqual({ readings: 1, notes: 1, retried: true });
    console.log(`[evidence] reading op bodies: ${JSON.stringify(readingPosts)}`);
    expect(readingPosts[0].body['sourceRef'], 'the SourceRef dedupe key').toBe(readingPosts[1].body['sourceRef']);
    expect(Number(readingPosts[0].body['value']), 'MOB-17-AC3: the op carries 71.5').toBe(71.5);
    // Was: message 'the op carries the unit psi unchanged' - K8-114 (4): the op carries the unit CODE from the feed, not the label
    expect(readingPosts[0].body['unit'], `MOB-17-AC3: the op carries the unit CODE "${g.unit.code}" (not the label "${g.unit.label}") unchanged (K8-107 (2), K8-114 (4))`).toBe(g.unit.code);
  } finally {
    await context.setOffline(false).catch(() => undefined);
    await page.unroute(`**/api/v1/meters/${g.meterId}/readings`).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});

test('E1-19 MOB-17-AC2: a decrease on a cumulative meter asks "Lower than the last reading (18 450 h)" with a required note', async ({ page, browser }) => {
  test.setTimeout(360_000);
  const { admin, techId } = await setUpAsync(browser);
  const stamp = Date.now();
  const c = await meterOnFreshAssetAsync(admin.api, [], { name: `W6E1 hours ${stamp}`, kind: 'cumulative', unit: /^hours$/i, min: 0, max: 1000000 });
  const rec = await admin.api('POST', `/api/v1/meters/${c.meterId}/readings`, { value: 18450, observedAt: new Date(Date.now() - 3_600_000).toISOString(), sourceRef: `w6e1:${stamp}`, note: null, clientTime: null, deviceId: null });
  expect(rec.status, `precondition: last reading 18 450: ${JSON.stringify(rec.body)}`).toBeLessThan(300);
  const order = await w4bOrderAsync(admin.api, [techId], `W6E1 cumulative ${stamp}`, { assetId: c.assetId, locationId: c.locationId });
  try {
    await techOnMyDayAsync(page);
    await syncNowAsync(page);
    await tabAsync(page, 'My day');
    await openOrderFromMyDayAsync(page, order.number);
    await tapAsync(page, 'Readings', 'detail "Readings"');
    await vis(page.getByTestId('ww-reading-value')).fill('1845');
    await tapAsync(page, 'Save reading', 'scr-mob-readings "Save reading"');
    const confirm = vis(page.getByTestId('ww-reading-decrease'));
    await expect(confirm, 'MOB-17-AC2: the decrease confirmation').toBeVisible({ timeout: 10_000 });
    const words = await confirm.innerText();
    console.log(`[evidence] decrease confirmation: ${JSON.stringify(words)} (unit code ${c.unit.code})`);
    expect.soft(words, 'MOB-17-AC2 wording').toMatch(/Lower than the last reading \(18 450 (h|hours|Hours)\)/);
    await expect(vis(page.getByTestId('ww-reading-note')), 'a note field').toBeVisible();
    await tapAsync(page, 'Confirm reading', '"Confirm reading" with no note');
    await expect(vis(page.getByText('Say why the reading is lower before confirming.', { exact: true })), 'the note is required').toBeVisible();
    await expect(page.getByText('Saved on this device, not yet sent').filter({ visible: true })).toHaveCount(0);
  } finally {
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});
