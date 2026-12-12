// Run 8 EVIDENCE ROUND W6-E1 (QA Engineer, K8-107): the checklist runner, safety and permits, LIVE on the REAL screens.
//   E1-11 MOB-04-AC1: a published checklist of 300 required steps; 120 results entered OFFLINE (tap step, Pass, Save step);
//         the app is KILLED (the web target: a page reload - its keystore is memory only, so the reload is a new launch and
//         asks for the online sign-in; the step sends are held back by the harness across it so nothing can drain); after
//         sign-in the checklist reads "120 of 300 entered", the Sync center lists 120 waiting step results, every queued
//         PUT carries its occurred-at; released, the server holds exactly 120 step results.
//   E1-12 MOB-05-AC3: the order's safety panel acknowledged OFFLINE ("Acknowledge"); it syncs ~70 s later; the server's
//         acknowledgement keeps the device's occurred-at (not the sync time) and is applied once.
//   E1-13 MOB-05-AC1: a permit-required order whose cached permit has EXPIRED (issued 2 min before, expiring 40 s after
//         the download), offline, "Start work" -> the hard stop "Permit expired or missing: connect to check (<as-of>)",
//         and the order is not started (nothing queued, the server still Approved).
import { expect, test, type Page } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { TechEmail, mobileSignInAsync, openMobileSignInAsync, revokeWebInstallsAsync, type Api } from './support-w1';
import {
  expectDetailAsync, expectMyDayAsync, openOrderFromMyDayAsync, retireOrderAsync, tapAsync, tapBackAsync, tapTabAsync, vis,
} from './support-w2';
import { publishedChecklistAsync, w4bOrderAsync } from './support-w4b';
import { setUpAsync, techOnMyDayAsync, tabAsync } from './support-w6e1';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

async function syncNowAsync(page: Page): Promise<void> {
  await tabAsync(page, 'Sync');
  await vis(page.getByText('Sync now', { exact: true })).click();
  await page.waitForTimeout(6_000);
}

type StepView = { id: string; label: string; result: string | null; occurredAt?: string | null; recordedAt?: string | null };
async function serverStepsAsync(api: Api, id: string): Promise<StepView[]> {
  const r = await api<{ groups: { steps: StepView[] }[] }>('GET', `/api/v1/work-orders/${id}/steps`);
  expect(r.status, JSON.stringify(r.body)).toBe(200);
  return r.body.groups.flatMap(g => g.steps);
}

test('E1-11 MOB-04-AC1: 300 steps, 120 results offline survive a kill, are queued with occurred-at, and the server gets exactly 120', async ({ page, context, browser }) => {
  test.setTimeout(1_200_000);
  const { admin, techId } = await setUpAsync(browser);
  const stamp = Date.now();
  const labels = Array.from({ length: 300 }, (_, i) => `W6E1 s${String(i + 1).padStart(3, '0')} ${stamp}`);
  const template = await publishedChecklistAsync(admin.api, `W6E1 300 steps ${stamp}`, labels);
  const order = await w4bOrderAsync(admin.api, [techId], `W6E1 300 ${stamp}`, { checklistTemplateIds: [template] });
  const steps = `**/api/v1/work-orders/${order.id}/steps/**`;
  const bodies: { occurredAt?: string }[] = [];
  try {
    await techOnMyDayAsync(page);
    await syncNowAsync(page);
    await tabAsync(page, 'My day');
    await openOrderFromMyDayAsync(page, order.number);
    await tapAsync(page, 'Checklist', 'detail "Checklist"');
    await expect(vis(page.getByText(/^0 of 300 entered$/)), 'precondition: the 300 steps are on the device').toBeVisible({ timeout: 30_000 });
    // the harness holds every step send back (no answer) from here until the end of the kill
    await page.route(steps, async r => {
      if (r.request().method() === 'PUT') { bodies.push(JSON.parse(r.request().postData() ?? '{}')); await r.abort('internetdisconnected'); } else await r.continue();
    });
    await context.setOffline(true);
    for (let i = 0; i < 120; i++) {
      // the step row is activated from the keyboard (focus + Enter - a real activation of the Pressable): run 2 found a
      // full-width overlay div intercepting pointer clicks on the long list (logged, w6e1-checklist-run2.log)
      const row = vis(page.getByRole('button', { name: new RegExp(`^${labels[i]}`) }));
      await row.focus();
      await page.keyboard.press('Enter');
      await vis(page.getByRole('button', { name: 'Pass', exact: true })).click();
      await vis(page.getByRole('button', { name: 'Save step', exact: true })).click();
      await expect(vis(page.getByText(new RegExp(`^${i + 1} of 300 entered$`)))).toBeVisible({ timeout: 10_000 });
    }
    // KILL: a fresh launch (web: reload = new install, signed out); the network is back but the step sends stay held
    await context.setOffline(false);
    await page.reload();
    await openMobileSignInAsync(page);
    await revokeWebInstallsAsync(admin.api, [techId]);
    await mobileSignInAsync(page, TechEmail);
    await expectMyDayAsync(page);
    await openOrderFromMyDayAsync(page, order.number);
    await tapAsync(page, 'Checklist', 'detail "Checklist"');
    await expect(vis(page.getByText(/^\d+ of 300 entered$/)), 'after the kill: the entered count').toHaveText('120 of 300 entered', { timeout: 30_000 });
    await tapBackAsync(page);
    await expectDetailAsync(page, order.number);
    await tabAsync(page, 'Sync');
    const waiting = page.locator('[data-testid^="ww-op-"]:not([data-testid^="ww-op-reason-"])').filter({ visible: true }).filter({ hasText: /^step result/ });
    await expect.poll(() => waiting.count(), { timeout: 30_000, message: 'the 120 results are queued after the kill' }).toBe(120);
    expect(bodies.length, 'the queued step results were tried (and held back)').toBeGreaterThan(0);
    expect(bodies.every(b => typeof b.occurredAt === 'string' && !Number.isNaN(Date.parse(b.occurredAt!))), 'each queued PUT carries its occurred-at').toBe(true);
    // released: exactly 120 step results on the server
    await page.unroute(steps);
    await expect.poll(async () => {
      await vis(page.getByText('Sync now', { exact: true })).click({ timeout: 5_000 }).catch(() => undefined);
      return (await serverStepsAsync(admin.api, order.id)).filter(s => typeof s.result === 'string' && s.result !== '' && s.result !== 'pending').length;
    }, { timeout: 600_000, intervals: [10_000], message: 'the server has the step results' }).toBe(120);
    await page.waitForTimeout(15_000);
    const done = (await serverStepsAsync(admin.api, order.id)).filter(s => typeof s.result === 'string' && s.result !== '' && s.result !== 'pending');
    expect(done.length, 'exactly 120 step results on the server').toBe(120);
    expect(done.map(s => s.label).sort(), 'the first 120 steps').toEqual(labels.slice(0, 120).sort());
  } finally {
    await context.setOffline(false).catch(() => undefined);
    await page.unroute(steps).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});

/** A published checklist with a safety panel (hazard + PPE, optional permit item); returns the template id and the permit template id. */
async function safetyTemplateAsync(api: Api, stamp: number, permit: boolean): Promise<{ template: string; permitTemplateId: string | null }> {
  const T = '/api/v1/checklists/templates';
  let permitTemplateId: string | null = null;
  const safety: Record<string, unknown>[] = [
    { kind: 'hazard', text: `W6E1 stored pressure ${stamp}`, ppeValueId: null, permitTemplateId: null, documentRevisionId: null, required: true },
    { kind: 'ppe', text: 'Gloves, face shield', ppeValueId: null, permitTemplateId: null, documentRevisionId: null, required: true },
  ];
  if (permit) {
    const pt = await api<{ id: string }>('POST', '/api/v1/checklists/permit-templates', { name: `W6E1 hot work ${stamp}`, legallyRequired: true, validityHours: 8, requiresNumber: true, active: true });
    expect(pt.status, JSON.stringify(pt.body)).toBe(201);
    permitTemplateId = pt.body.id;
    safety.push({ kind: 'permit', text: `W6E1 hot work ${stamp}`, ppeValueId: null, permitTemplateId, documentRevisionId: null, required: true });
  }
  const made = await api<{ id: string }>('POST', T, { name: `W6E1 safety ${stamp}`, kind: 'checklist', description: 'W6E1 (synthetic)', producesInspectionRecord: false, attachments: [] });
  expect(made.status, JSON.stringify(made.body)).toBe(201);
  const t = await api<{ versions: { id: string; state: string }[] }>('GET', `${T}/${made.body.id}`);
  const versionId = t.body.versions.find(v => v.state === 'draft')!.id;
  const v = await api<{ rowVersion: number }>('GET', `${T}/${made.body.id}/versions/${versionId}`);
  const put = await api<{ rowVersion: number }>('PUT', `${T}/${made.body.id}/versions/${versionId}`, {
    changeNote: 'W6E1', rowVersion: v.body.rowVersion, safetyItems: safety,
    steps: [{ stepType: 'check', label: `W6E1 check ${stamp}`, required: true, beforeStart: false, blockMode: null, repeatPerAsset: false, onFail: 'none', notifyRoleIds: [], notifyUserIds: [], sequence: 1 }],
  });
  expect(put.status, JSON.stringify(put.body)).toBe(200);
  const pub = await api('POST', `${T}/${made.body.id}/versions/${versionId}/publish`, { rowVersion: put.body.rowVersion });
  expect(pub.status, JSON.stringify(pub.body)).toBe(200);
  return { template: made.body.id, permitTemplateId };
}

test('E1-12 MOB-05-AC3: a safety acknowledgement made offline keeps its occurred-at when it syncs later, applied once', async ({ page, context, browser }) => {
  test.setTimeout(420_000);
  const { admin, techId } = await setUpAsync(browser);
  const stamp = Date.now();
  const { template } = await safetyTemplateAsync(admin.api, stamp, false);
  const order = await w4bOrderAsync(admin.api, [techId], `W6E1 safety ${stamp}`, { checklistTemplateIds: [template] });
  const acks: number[] = [];
  page.on('response', r => { if (r.request().method() === 'POST' && r.url().includes(`/work-orders/${order.id}/safety-ack`)) acks.push(r.status()); });
  try {
    await techOnMyDayAsync(page);
    await syncNowAsync(page);
    await tabAsync(page, 'My day');
    await openOrderFromMyDayAsync(page, order.number);
    await tapAsync(page, 'Checklist', 'detail "Checklist"');
    await expect(vis(page.getByTestId('ww-safety-panel')), 'the safety panel is offered').toBeVisible({ timeout: 30_000 });
    await context.setOffline(true);
    const ackedAt = Date.now();
    await vis(page.getByTestId('ww-safety-panel').getByRole('button', { name: 'Acknowledge', exact: true })).click();
    await expect(page.getByTestId('ww-safety-panel').filter({ visible: true }), 'acknowledged on the device').toHaveCount(0, { timeout: 10_000 });
    await page.waitForTimeout(70_000); // it syncs well after it was acknowledged
    await context.setOffline(false);
    const syncedAt = Date.now();
    await tapBackAsync(page);
    await expectDetailAsync(page, order.number);
    await expect.poll(async () => {
      await syncNowAsync(page);
      return (await admin.api<{ safety?: { acknowledged?: boolean } }>('GET', `/api/v1/work-orders/${order.id}`)).body.safety?.acknowledged;
    }, { timeout: 120_000, intervals: [5_000], message: 'the acknowledgement reaches the server' }).toBe(true);
    const v = (await admin.api<{ safety?: Record<string, unknown> }>('GET', `/api/v1/work-orders/${order.id}`)).body.safety ?? {};
    console.log(`[evidence] safety panel on the server: ${JSON.stringify(v)}`);
    const when = (v['acknowledgedAt'] ?? v['occurredAt'] ?? (v['acknowledgement'] as Record<string, unknown> | undefined)?.['occurredAt']) as string | undefined;
    expect(when, 'the server shows when it was acknowledged').toBeTruthy();
    const at = Date.parse(when!);
    expect(Math.abs(at - ackedAt), `occurred-at kept (device ${new Date(ackedAt).toISOString()}, server ${when})`).toBeLessThan(15_000);
    expect(syncedAt - at, 'not the sync time').toBeGreaterThan(55_000);
    expect(acks.filter(s => s < 300).length, 'applied once').toBe(1);
  } finally {
    await context.setOffline(false).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});

test('E1-13 MOB-05-AC1: offline Start on a permit-required order whose cached permit expired -> the hard stop with the as-of time; not started', async ({ page, context, browser }) => {
  test.setTimeout(420_000);
  const { admin, techId } = await setUpAsync(browser);
  const stamp = Date.now();
  const { template, permitTemplateId } = await safetyTemplateAsync(admin.api, stamp, true);
  const order = await w4bOrderAsync(admin.api, [techId], `W6E1 permit ${stamp}`, { checklistTemplateIds: [template] });
  const transitions: number[] = [];
  page.on('request', r => { if (r.method() === 'POST' && r.url().includes(`/work-orders/${order.id}/transitions`)) transitions.push(1); });
  try {
    const now = Date.now();
    const added = await admin.api('POST', `/api/v1/work-orders/${order.id}/permits`,
      { permitTemplateId, permitNumber: 'HW-W6E1', issuedAt: new Date(now - 120_000).toISOString(), expiresAt: new Date(now + 150_000).toISOString() });
    expect(added.status, `precondition: a current permit on the order: ${JSON.stringify(added.body)}`).toBe(201);
    await techOnMyDayAsync(page);
    await syncNowAsync(page); // the permit is cached with the order
    await tabAsync(page, 'My day');
    await openOrderFromMyDayAsync(page, order.number);
    await tapAsync(page, 'Change status', 'detail "Change status"');
    const start = vis(page.getByRole('button', { name: /^Start work$/ }));
    await expect(start, 'precondition: "Start work" offered').toBeVisible({ timeout: 20_000 });
    // the cached permit expires; the phone is offline
    // the person keeps using the phone while the permit runs out (a touch every 30 s - the idle auto-lock is 120 s)
    while (Date.now() < now + 160_000) {
      const box = await vis(page.getByText(/^Status: /)).boundingBox();
      if (box) await page.touchscreen.tap(box.x + 5, box.y + 5);
      await page.waitForTimeout(Math.min(30_000, Math.max(0, now + 160_000 - Date.now())));
    }
    await context.setOffline(true);
    await start.click();
    await expect(vis(page.getByText(/^Permit expired or missing: connect to check \(.+\)$/)), 'MOB-05-AC1: the hard stop with the as-of time').toBeVisible({ timeout: 10_000 });
    await expect(page.getByText('Saved on this device, not yet sent').filter({ visible: true }), 'nothing saved').toHaveCount(0);
    await context.setOffline(false);
    await tabAsync(page, 'Sync');
    await expect(page.getByText(/^transition - /).filter({ visible: true }), 'no transition queued').toHaveCount(0);
    expect(transitions.length, 'no transition sent').toBe(0);
    expect((await admin.api<{ status: string }>('GET', `/api/v1/work-orders/${order.id}`)).body.status, 'the order is not started').not.toBe('in_progress');
  } finally {
    await context.setOffline(false).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});
