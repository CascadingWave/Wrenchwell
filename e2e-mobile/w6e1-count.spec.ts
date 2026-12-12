// Run 8 EVIDENCE ROUND W6-E1 (QA Engineer, K8-107): a cycle count offline (MOB-05-AC4), LIVE on the REAL screens.
// Set-up (admin API, synthetic): a new person of the baseline role "Storeroom" (inventory.count) is invited and set up on the
// web wizard; a count of 12 stocked parts in one storeroom is planned and started.
//   E1-25 MOB-05-AC4: the storeroom person signs in on the phone, Settings -> "Count sheets" -> the sheet; the 12 counted
//         quantities are entered OFFLINE and saved ("Saved on this device, not yet sent."); online they arrive once (12
//         counted lines on the server) and the variance is on the SERVER (count review), never on the device.
// QA EDIT (Run 8 Gate 4, K8-112 (4)): the variance only exists once the sheet is SUBMITTED (CountService.SubmitAsync computes it;
// the review of an in-progress sheet carries none). A live Submit step (POST /inventory/counts/{id}/submit, admin API - the
// device has no Submit control, scr-mob-countsheet shows Save only) now runs after the 12 lines arrive, and the review is
// asserted line by line: state submitted, 12 review lines, each varianceQuantity = counted - expected.
// Was: a regex /variance/i over the in-progress review body.
import { randomUUID } from 'node:crypto';
import { expect, test } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { invitePersonAsync, items, mobileSignInAsync, revokeWebInstallsAsync, userIdAsync } from './support-w1';
import { expectMyDayAsync, tapAsync, vis } from './support-w2';
import { setUpAsync, tabAsync } from './support-w6e1';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

type Stock = { storeroomId: string; storeroomCode: string; binId: string; binCode: string; siteId: string; onHand: number };

test('E1-25 MOB-05-AC4: 12 count lines entered offline arrive once; the variance is on the server, not the device', async ({ page, context, browser }) => {
  test.setTimeout(600_000);
  const { admin } = await setUpAsync(browser);
  const person = await invitePersonAsync(browser, admin.api, 'Storeroom', 'w6e1count', true);
  const personId = await userIdAsync(admin.api, person.email);
  // 12 parts stocked in ONE storeroom
  const parts = items<{ id: string }>((await admin.api<unknown>('GET', '/api/v1/parts?pageSize=200')).body);
  const byRoom = new Map<string, string[]>();
  for (const p of parts) {
    const s = await admin.api<Stock[]>('GET', `/api/v1/parts/${p.id}/stock`);
    if (s.status !== 200 || !Array.isArray(s.body)) continue;
    for (const b of s.body) byRoom.set(b.storeroomId, [...new Set([...(byRoom.get(b.storeroomId) ?? []), p.id])]);
    if ([...byRoom.values()].some(v => v.length >= 12)) break;
  }
  const room = [...byRoom.entries()].find(([, v]) => v.length >= 12);
  expect(room, `precondition: a storeroom stocking 12 parts: ${JSON.stringify([...byRoom.entries()].map(([k, v]) => [k, v.length]))}`).toBeTruthy();
  const planned = await admin.api<{ id: string; number: string; rowVersion?: number }>('POST', '/api/v1/inventory/counts',
    { storeroomId: room![0], tier: 'adhoc', partIds: room![1].slice(0, 12), blind: true, scheduledDate: null, note: 'W6E1 (synthetic)' }, { 'X-Client-Operation-Id': randomUUID() });
  expect(planned.status, `precondition: count planned: ${JSON.stringify(planned.body)}`).toBeLessThan(300);
  const started = await admin.api('POST', `/api/v1/inventory/counts/${planned.body.id}/start`, {}, { 'X-Client-Operation-Id': randomUUID() });
  expect(started.status, `precondition: count started: ${JSON.stringify(started.body)}`).toBeLessThan(300);
  const sheet = await admin.api<{ lines: { id: string }[] }>('GET', `/api/v1/inventory/counts/${planned.body.id}`);
  console.log(`[evidence] count ${planned.body.number}: ${sheet.body.lines?.length} lines`);
  const puts: number[] = [];
  page.on('response', r => { if (r.request().method() === 'PUT' && r.url().includes(`/inventory/counts/${planned.body.id}/lines/`)) puts.push(r.status()); });
  try {
    await revokeWebInstallsAsync(admin.api, [personId]);
    await mobileSignInAsync(page, person.email, person.password);
    await expectMyDayAsync(page);
    await tabAsync(page, 'Sync');
    await vis(page.getByText('Sync now', { exact: true })).click();
    await page.waitForTimeout(8_000);
    await tabAsync(page, 'Settings');
    await tapAsync(page, 'Count sheets', 'scr-mob-settings "Count sheets" (inventory.count)');
    await tapAsync(page, `Count ${planned.body.number}`, 'the started sheet is on the device');
    const fields = page.locator('[data-testid^="ww-count-"]').filter({ visible: true });
    await expect(fields, 'the 12 count lines').toHaveCount(12, { timeout: 20_000 });
    await context.setOffline(true);
    for (let i = 0; i < 12; i++) await fields.nth(i).fill(String(i + 1));
    await vis(page.getByRole('button', { name: 'Save', exact: true })).click();
    await expect(vis(page.getByText('Saved on this device, not yet sent.', { exact: true }))).toBeVisible({ timeout: 10_000 });
    const screen = await page.locator('body').innerText();
    expect(screen, 'no variance on the device').not.toMatch(/variance|expected|on hand/i);
    await context.setOffline(false);
    await expect.poll(async () => {
      await tabAsync(page, 'Sync');
      await vis(page.getByText('Sync now', { exact: true })).click({ timeout: 5_000 }).catch(() => undefined);
      const v = await admin.api<{ lines: { countedQuantity: number | null }[] }>('GET', `/api/v1/inventory/counts/${planned.body.id}`);
      return v.body.lines.filter(l => l.countedQuantity !== null && l.countedQuantity !== undefined).length;
    }, { timeout: 180_000, intervals: [10_000], message: 'the 12 counted quantities arrive' }).toBe(12);
    await page.waitForTimeout(10_000);
    expect(puts.filter(s => s < 300).length, 'each line applied once').toBe(12);
    const v = await admin.api<{ lines: { countedQuantity: number }[] }>('GET', `/api/v1/inventory/counts/${planned.body.id}`);
    expect(v.body.lines.map(l => Number(l.countedQuantity)).sort((a, b) => a - b)).toEqual(Array.from({ length: 12 }, (_, i) => i + 1));
    // K8-112 (4): the live Submit step - the server computes the variance at submit
    const submitted = await admin.api<{ state: string }>('POST', `/api/v1/inventory/counts/${planned.body.id}/submit`, {}, { 'X-Client-Operation-Id': randomUUID() });
    expect(submitted.status, `submit: ${JSON.stringify(submitted.body)}`).toBeLessThan(300);
    expect(submitted.body.state, 'the sheet is submitted').toBe('submitted');
    type ReviewLine = { countedQuantity: number | null; expectedQuantity: number | null; varianceQuantity: number | null; current: boolean };
    const review = await admin.api<{ sheet: { state: string }; reviewLines: ReviewLine[] }>('GET', `/api/v1/inventory/counts/${planned.body.id}/review`);
    console.log(`[evidence] server review: ${JSON.stringify(review.body).slice(0, 800)}`);
    expect(review.status, 'the review answers').toBe(200);
    expect(review.body.sheet.state).toBe('submitted');
    const current = review.body.reviewLines.filter(l => l.current);
    expect(current, 'the 12 counted lines are in the server review').toHaveLength(12);
    for (const l of current) {
      // Was: expect(JSON.stringify(review.body)).toMatch(/variance/i) - now the server's figure per line (K8-112 (4))
      expect(l.varianceQuantity, 'the variance is a SERVER figure').not.toBeNull();
      expect(Number(l.varianceQuantity), 'variance = counted - expected').toBeCloseTo(Number(l.countedQuantity) - Number(l.expectedQuantity), 3);
    }
  } finally {
    await context.setOffline(false).catch(() => undefined);
    await admin.api('POST', `/api/v1/inventory/counts/${planned.body.id}/cancel`, { reason: 'W6E1 clean-up' }).catch(() => undefined);
    await admin.ctx.close();
  }
});
