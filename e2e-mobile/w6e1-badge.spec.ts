// Run 8 EVIDENCE ROUND W6-E1 (QA Engineer, K8-107): badge sign-in on a WORKSTATION phone (PLT-53-R8), LIVE on the REAL
// screens. The phone's install is made a workstation by the administrator (the W5b-5a path); Dana Driver's badge (synthetic
// seed) is read from the dev scratch file and never printed.
//   E1-16 PLT-53-R8-AC2: a valid badge with NO PIN -> Continue is refused with the generic message "We could not sign you in
//         with that badge." and nothing opens (no badge sign-in request is sent).
//   E1-17 PLT-53-R8-AC1: the valid badge + the right PIN -> My day shows only HER inspections (today's pre-use check on her
//         list) and none of the technician's work orders; her requests are looked for on the same list.
import { expect, test, type Page } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { TechEmail, items, mobileSignInAsync, type Api } from './support-w1';
import { expectMyDayAsync, myDayOrderAsync, retireOrderAsync, tapTabAsync, vis } from './support-w2';
import { publishedChecklistAsync, seededAssetAsync } from './support-w4b';
import { devBadge, localDate, uuidV7 } from './support-w5b';
import { setUpAsync, techOnMyDayAsync } from './support-w6e1';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

// copied from w5b-late-report.spec.ts (not exported there): today's pre-use check on the seeded asset
const PM = '/api/v1/scheduling/pm';
const INS = '/api/v1/scheduling/inspections';

/** "YYYY-MM-DD HH:MM" in local time - the hand-entry format of scr-mob-time (time.tsx parseLocal). */
function local(d: Date): string {
  const p = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())} ${p(d.getHours())}:${p(d.getMinutes())}`;
}

type PmView = { id: string; number: string; name: string; state: string; rowVersion: number; instances: { id: string; assetId: string }[] };
type PreuseDue = { cycleId: string; pmScheduleId: string; assetId: string; dayLocalDate: string; status: string };

/** A daily pre-use PM on the asset (frontend/e2e run4-r5 apiPm/activate/todaysCheck set-up, API only) and today's check. */
async function todaysPreuseCheckAsync(api: Api, stamp: number, assetId: string): Promise<{ pm: PmView; due: PreuseDue }> {
  const d = await api<{ siteId: string; siteTimeZone?: string }>('GET', `/api/v1/assets/${assetId}`);
  expect(d.status, JSON.stringify(d.body)).toBe(200);
  const siteId = d.body.siteId;
  const tz = d.body.siteTimeZone ?? (await api<{ timeZone: string }>('GET', `/api/v1/scheduling/sites/${siteId}/time-zone`)).body.timeZone;
  const today = localDate(tz);
  const planId = await publishedChecklistAsync(api, `W6E1 pre-use plan ${stamp}`, [`W6E1 horn works ${stamp}`, `W6E1 brakes hold ${stamp}`]);
  const lk = await api<{ types: { valueId: string; label: string }[]; priorities: { valueId: string; code: string }[] }>('GET', '/api/v1/work-orders/lookups');
  const typeId = lk.body.types.find(t => /Routine PM/.test(t.label))?.valueId ?? lk.body.types[0].valueId;
  const priorityId = lk.body.priorities.find(p => p.code === 'routine')?.valueId ?? lk.body.priorities[0].valueId;
  const schedule = {
    name: `W6E1 pre-use ${stamp}`, description: 'W6E1 synthetic pre-use PM', kind: 'inspection_preuse', workOrderTypeId: typeId, priorityId,
    checklistTemplateId: planId, workOrderTemplateId: null, procedureRevision: 'Rev A', estimatedHours: 1, assigneeTeamId: null, leadTimeDays: 14, autoApprove: null,
    openOrderPolicy: 'create_new', seasonMonths: null, activeFrom: null, activeTo: null, regulated: false,
    hardMaxValue: null, hardMaxUnit: null, earliestAllowedValue: null, earliestAllowedUnit: null, sourceCitation: null, intervalEffectiveDate: null,
    hardMaxAction: null, earlyCompletionRule: null,
    targets: [{ targetType: 'asset', assetId, assetClassId: null, locationId: null, siteId }],
    triggers: [{ id: null, kind: 'calendar', calendar: { intervalN: 1, intervalUnit: 'days', mode: 'fixed', anchorDate: today }, params: null, active: true }],
    certificateRequired: false, regulatory: false, authority: null, requirementText: null,
  };
  const made = await api<PmView>('POST', PM, { id: uuidV7(), schedule });
  expect(made.status, JSON.stringify(made.body)).toBeLessThan(300);
  const v = await api<PmView>('GET', `${PM}/${made.body.id}`);
  const act = await api<PmView>('POST', `${PM}/${made.body.id}/activate`, { rowVersion: v.body.rowVersion });
  expect(act.status, JSON.stringify(act.body)).toBe(200);
  const pm = (await api<PmView>('GET', `${PM}/${made.body.id}`)).body;
  const find = async () => items<PreuseDue>((await api<unknown>('GET', `${INS}/preuse`)).body)
    .find(x => x.pmScheduleId === pm.id && x.assetId === assetId && x.dayLocalDate === today);
  if (!(await find())) {
    const inst = pm.instances.find(i => i.assetId === assetId);
    expect(inst, 'precondition: the pre-use PM instance').toBeTruthy();
    let g = await api<unknown>('POST', `${PM}/instances/${inst!.id}/generate`, {});
    if (g.status === 409) {
      // weekend/holiday: the set-up adds a one-day extra working day for today (run4-r5 Gate 4 disclosed set-up)
      const ex = await api<unknown>('POST', `/api/v1/sites/${siteId}/calendar/exceptions`,
        { date: today, kind: 'extra_working_day', start: '07:00', end: '15:00', repeatsYearly: false, note: 'E2E W6E1 set-up: today is a working day for the pre-use check' });
      expect(ex.status, JSON.stringify(ex.body)).toBeLessThan(300);
      g = await api<unknown>('POST', `${PM}/instances/${inst!.id}/generate`, {});
    }
    expect(g.status, JSON.stringify(g.body)).toBeLessThan(300);
  }
  await expect.poll(async () => !!(await find()), { timeout: 15_000, message: `precondition: today's (${today}) pre-use check exists` }).toBe(true);
  return { pm, due: (await find())! };
}


/** W5b-5a toWorkstationAsync (copied: not exported there): the administrator sets workstation mode; the phone reaches the badge entry. */
async function toWorkstationAsync(page: Page, api: Api, techId: string): Promise<void> {
  const list = await api<unknown>('GET', '/api/v1/devices?status=active&pageSize=200');
  const device = items<{ id: string; userId: string; platform: string | null; status: string }>(list.body)
    .find(d => d.userId === techId && d.platform === 'web' && d.status === 'active');
  expect(device, 'precondition: the phone\'s install is registered').toBeDefined();
  const m = await api('PUT', `/api/v1/devices/${device!.id}/mode`, { mode: 'workstation' });
  expect(m.status, `precondition: workstation mode: ${JSON.stringify(m.body)}`).toBeLessThan(300);
  const badge = page.getByTestId('ww-badge-code').filter({ visible: true });
  for (let i = 0; i < 2 && (await badge.count()) === 0; i++) {
    await tapTabAsync(page, 'Settings');
    await vis(page.getByText(/^(Sign out|Switch user)$/)).click();
    await page.waitForTimeout(2_000);
    if ((await badge.count()) === 0 && i === 0) await mobileSignInAsync(page, TechEmail);
  }
  await expect(badge.first(), 'precondition: scr-mob-workstation badge entry').toBeVisible({ timeout: 20_000 });
}

test('E1-16/17 PLT-53-R8-AC2 + AC1: badge without PIN refused generically; badge + PIN shows only her checks', async ({ page, browser }) => {
  test.setTimeout(420_000);
  const { admin, techId } = await setUpAsync(browser);
  const order = await myDayOrderAsync(admin.api, [techId], `W6E1 tech only ${Date.now()}`);
  const asset = await seededAssetAsync(admin.api);
  const { pm } = await todaysPreuseCheckAsync(admin.api, Date.now(), asset.id);
  const badgeCalls: number[] = [];
  page.on('response', r => { if (r.request().method() === 'POST' && /\/auth\/.*badge|\/mobile\/badge/.test(r.url())) badgeCalls.push(r.status()); });
  try {
    await techOnMyDayAsync(page);
    await toWorkstationAsync(page, admin.api, techId);
    const b = devBadge();

    // AC2: the badge alone
    await vis(page.getByTestId('ww-badge-code')).fill(b.code);
    await vis(page.getByRole('button', { name: 'Next', exact: true })).click();
    await expect(vis(page.getByTestId('ww-badge-pin')), 'the PIN step').toBeVisible({ timeout: 10_000 });
    const before = badgeCalls.length;
    await vis(page.getByRole('button', { name: 'Continue', exact: true })).click();
    await expect(vis(page.getByText('We could not sign you in with that badge.', { exact: true })), 'PLT-53-R8-AC2: the generic message').toBeVisible({ timeout: 10_000 });
    await expect(page.getByRole('heading', { name: /^My day\b/ }).filter({ visible: true }), 'nothing opens').toHaveCount(0);
    expect(badgeCalls.length - before, 'the QR alone is never sent').toBe(0);

    // AC1: badge + PIN -> her My day
    await vis(page.getByTestId('ww-badge-pin')).fill(b.pin);
    await vis(page.getByRole('button', { name: 'Continue', exact: true })).click();
    await expectMyDayAsync(page);
    await expect(vis(page.getByTestId('ww-preuse-row').filter({ hasText: pm.name })), `PLT-53-R8-AC1: her pre-use check "${pm.name}" is on her My day`).toBeVisible({ timeout: 30_000 });
    const mine = await admin.api<unknown>('GET', '/api/v1/scheduling/inspections/preuse');
    console.log(`[evidence] operator list: ${JSON.stringify(await page.getByTestId('ww-preuse-row').filter({ visible: true }).allInnerTexts())}; server preuse due (admin view, all): ${items(mine.body).length}`);
    await expect(page.getByTestId('ww-myday-row').filter({ visible: true }), 'none of the technician\'s work orders').toHaveCount(0);
    await expect(page.getByText(order.number).filter({ visible: true }), `the technician's ${order.number} is not on her list`).toHaveCount(0);
    await expect.soft(vis(page.getByText(/\bRequests?\b/)), 'PLT-53-R8-AC1: her requests are on My day').toBeVisible({ timeout: 5_000 });
  } finally {
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});
