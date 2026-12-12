// Run 8 WIRING ROUND W5b (QA Engineer, tests first, RED): LATE reports from the device, LIVE on the REAL screens.
//   W5b-5a PLT-53-R8-AC4 "Late report" (audit item 11: "There is no device screen and no op builder for it"): Given a daily
//          vehicle report written 5 hours later in a dead zone, when it syncs, then it carries the late flag and the reason
//          entered. Per K8-48/K8-72 the daily vehicle report is the EXISTING pre-use check (InspectionEndpoints): the operator
//          (Dana Driver, badge + PIN on a WORKSTATION-mode phone - the only badge sign-in the device has, scr-mob-workstation)
//          sees today's check on My day (ww-preuse-row, built R4b), opens it, records each step, gives the time it was DONE
//          (5 hours ago) and - the late prompt of scr-mob-time ("Late entry", one reason field ww-late-reason) - a reason,
//          and submits it OFFLINE; back online it reaches POST /scheduling/inspections/preuse/{cycleId}/submit and the
//          server's record (GET .../preuse/{cycleId}) holds lateEntry = true and the reason.
//          SERVER WORK: SubmitPreuseCheck(Results, ClientTime, DeviceId) has NO OccurredAt / LateReason and PreuseCheckView no
//          LateEntry / LateReason - the backend must add them (the device sends them; the view shows them).
//          SPEC GAP / RULING: no mobile mockup of a pre-use check exists (no scr-mob-preuse*, scr-mob-inspection*). The
//          contract here reuses existing mobile words: the row opens a screen headed with the PM name; each step offers
//          "Pass" / "Fail" / "N/A" (scr-mob-checklist s2); "Done at" (testID ww-preuse-done-at, "YYYY-MM-DD HH:MM" like
//          scr-mob-time); "Late entry" + ww-late-reason; "Submit"; then "Saved on this device".
//   W5b-5b MOB-10-AC1 (audit item 16): a time entry added by hand 3 hours back, saved OFFLINE with its reason, reaches the
//          server as a LATE entry with that reason (server truth), and after the next download the work order on the phone
//          shows the "Late" flag and the reason (today the detail drops both; Jest twin w5b-late-flag.test.tsx).
import { expect, test, type Page } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { TechEmail, adminAsync, ensureEnrolledAsync, items, mobileSignInAsync, revokeWebInstallsAsync, userIdAsync, type Api } from './support-w1';
import {
  expectDetailAsync, expectMyDayAsync, myDayOrderAsync, openOrderFromMyDayAsync, retireOrderAsync, tapAsync, tapBackAsync, tapTabAsync, vis,
} from './support-w2';
import { publishedChecklistAsync, seededAssetAsync } from './support-w4b';
import { devBadge, localDate, uuidV7 } from './support-w5b';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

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
  const planId = await publishedChecklistAsync(api, `W5b pre-use plan ${stamp}`, [`W5b horn works ${stamp}`, `W5b brakes hold ${stamp}`]);
  const lk = await api<{ types: { valueId: string; label: string }[]; priorities: { valueId: string; code: string }[] }>('GET', '/api/v1/work-orders/lookups');
  const typeId = lk.body.types.find(t => /Routine PM/.test(t.label))?.valueId ?? lk.body.types[0].valueId;
  const priorityId = lk.body.priorities.find(p => p.code === 'routine')?.valueId ?? lk.body.priorities[0].valueId;
  const schedule = {
    name: `W5b pre-use ${stamp}`, description: 'W5b synthetic pre-use PM', kind: 'inspection_preuse', workOrderTypeId: typeId, priorityId,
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
        { date: today, kind: 'extra_working_day', start: '07:00', end: '15:00', repeatsYearly: false, note: 'E2E W5b set-up: today is a working day for the pre-use check' });
      expect(ex.status, JSON.stringify(ex.body)).toBeLessThan(300);
      g = await api<unknown>('POST', `${PM}/instances/${inst!.id}/generate`, {});
    }
    expect(g.status, JSON.stringify(g.body)).toBeLessThan(300);
  }
  await expect.poll(async () => !!(await find()), { timeout: 15_000, message: `precondition: today's (${today}) pre-use check exists` }).toBe(true);
  return { pm, due: (await find())! };
}

/** Makes the phone's install a WORKSTATION (admin) and reaches scr-mob-workstation (badge sign-in) on the same install. */
async function toWorkstationAsync(page: Page, api: Api, techId: string): Promise<void> {
  const list = await api<unknown>('GET', '/api/v1/devices?status=active&pageSize=200');
  const device = items<{ id: string; userId: string; platform: string | null; status: string }>(list.body)
    .find(d => d.userId === techId && d.platform === 'web' && d.status === 'active');
  expect(device, 'precondition: the phone\'s install is registered').toBeDefined();
  const m = await api('PUT', `/api/v1/devices/${device!.id}/mode`, { mode: 'workstation' });
  expect(m.status, `precondition: the administrator sets workstation mode: ${JSON.stringify(m.body)}`).toBeLessThan(300);
  const badge = page.getByTestId('ww-badge-code').filter({ visible: true });
  for (let i = 0; i < 2 && (await badge.count()) === 0; i++) {
    // the device adopts the administrator's mode at a session start (workstation adoptSessionUserAsync): sign out, and if
    // the entry still shows the personal sign-in, sign in once more so the mode is read, then sign out again
    await tapTabAsync(page, 'Settings');
    const out = vis(page.getByText(/^(Sign out|Switch user)$/));
    await out.click();
    await page.waitForTimeout(2_000);
    if ((await badge.count()) === 0 && i === 0) await mobileSignInAsync(page, TechEmail);
  }
  await expect(badge.first(), 'precondition: scr-mob-workstation badge sign-in (ww-badge-code)').toBeVisible({ timeout: 20_000 });
}

test('W5b-5a PLT-53-R8-AC4: a pre-use report written 5 hours later, offline, reaches the server with the late flag and the reason', async ({ page, context, browser }) => {
  test.setTimeout(480_000);
  const stamp = Date.now();
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  const asset = await seededAssetAsync(admin.api);
  const { pm, due } = await todaysPreuseCheckAsync(admin.api, stamp, asset.id);
  const reason = `W5b: pre-trip written up after the dead zone ${stamp}`;
  try {
    await revokeWebInstallsAsync(admin.api, [techId]);
    await mobileSignInAsync(page, TechEmail);
    await expectMyDayAsync(page);
    await toWorkstationAsync(page, admin.api, techId);
    const b = devBadge();
    await page.getByTestId('ww-badge-code').filter({ visible: true }).first().fill(b.code);
    await vis(page.getByRole('button', { name: 'Next', exact: true })).click();
    await vis(page.getByTestId('ww-badge-pin')).fill(b.pin);
    await vis(page.getByRole('button', { name: 'Continue', exact: true })).click();
    await expectMyDayAsync(page);
    const row = vis(page.getByTestId('ww-preuse-row').filter({ hasText: pm.name }));
    await expect(row, `precondition: the operator's My day lists today's pre-use check "${pm.name}" (K8-58)`).toBeVisible({ timeout: 30_000 });

    // the report: open it (online - the steps download), then OFFLINE record, say when it was done, give the reason, submit
    await expect(row, 'the pre-use row is a tappable control').toHaveAttribute('role', /^(button|link)$/);
    await row.click();
    await expect(vis(page.getByRole('heading', { name: new RegExp(pm.name) })), 'the pre-use check screen (headed with the PM name)').toBeVisible({ timeout: 20_000 });
    await context.setOffline(true);
    for (const label of [`W5b horn works ${stamp}`, `W5b brakes hold ${stamp}`]) {
      await tapAsync(page, label, `the step "${label}" is listed`);
      await vis(page.getByRole('button', { name: 'Pass', exact: true })).click();
    }
    const doneAt = new Date(Date.now() - 5 * 3_600_000);
    await vis(page.getByTestId('ww-preuse-done-at')).fill(local(doneAt));
    await expect(vis(page.getByText('Late entry', { exact: true })), 'the late prompt (scr-mob-time "Late entry")').toBeVisible({ timeout: 10_000 });
    await vis(page.getByTestId('ww-late-reason')).fill(reason);
    await vis(page.getByRole('button', { name: 'Submit', exact: true })).click();
    await expect(vis(page.getByText(/Saved on this device/)), 'saved on the device while offline').toBeVisible({ timeout: 15_000 });

    // back online: the report reaches the server, LATE, with the reason
    await context.setOffline(false);
    await tapTabAsync(page, 'Sync');
    await expect.poll(async () => {
      await vis(page.getByText('Sync now', { exact: true })).click({ timeout: 5_000 }).catch(() => undefined);
      return (await admin.api<{ submissionId: string | null }>('GET', `${INS}/preuse/${due.cycleId}`)).body.submissionId;
    }, { timeout: 120_000, intervals: [5_000, 10_000], message: 'the pre-use report reaches the server' }).toBeTruthy();
    const v = await admin.api<{ lateEntry?: boolean; lateReason?: string | null }>('GET', `${INS}/preuse/${due.cycleId}`);
    expect(v.body.lateEntry, `the server's record carries the late flag: ${JSON.stringify(v.body)}`).toBe(true);
    expect(v.body.lateReason, 'and the reason entered').toBe(reason);
  } finally {
    await context.setOffline(false).catch(() => undefined);
    await admin.ctx.close();
  }
});

test('W5b-5b MOB-10-AC1: a late time entry saved offline reaches the server late with its reason, and the phone then shows "Late" and the reason', async ({ page, context, browser }) => {
  test.setTimeout(360_000);
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  const order = await myDayOrderAsync(admin.api, [techId], `W5b late time ${Date.now()}`);
  const reason = `W5b: written up after the dead zone at the river pumps ${Date.now()}`;
  try {
    await revokeWebInstallsAsync(admin.api, [techId]);
    await mobileSignInAsync(page, TechEmail);
    await expectMyDayAsync(page);
    await tapTabAsync(page, 'Sync'); // warm the Sync route online
    await expect(vis(page.getByText('Sync now'))).toBeVisible({ timeout: 20_000 });
    await tapTabAsync(page, 'My day');
    await openOrderFromMyDayAsync(page, order.number);
    await tapAsync(page, 'Time', 'scr-mob-wo-detail row "Time"');
    await tapAsync(page, 'Add time by hand', 'scr-mob-time "Add time by hand"');
    const start = new Date(Date.now() - 3 * 3_600_000);
    const end = new Date(start.getTime() + 3_600_000);
    await vis(page.getByTestId('ww-time-start')).fill(local(start));
    await vis(page.getByTestId('ww-time-end')).fill(local(end));
    await expect(vis(page.getByText('Late entry', { exact: true })), 'precondition: the late prompt asks once').toBeVisible({ timeout: 10_000 });
    await vis(page.getByTestId('ww-late-reason')).fill(reason);
    await context.setOffline(true);
    await tapAsync(page, 'Save time', 'scr-mob-time "Save time"');
    await expect(vis(page.getByText(/Saved on this device/))).toBeVisible({ timeout: 20_000 });

    await context.setOffline(false);
    await tapBackAsync(page);
    await expectDetailAsync(page, order.number);
    await tapBackAsync(page);
    await expectMyDayAsync(page);
    await tapTabAsync(page, 'Sync');
    await expect.poll(async () => {
      await vis(page.getByText('Sync now', { exact: true })).click({ timeout: 5_000 }).catch(() => undefined);
      const t = await admin.api<{ entries: { userId: string; lateEntry: boolean; lateReason: string | null }[] }>('GET', `/api/v1/work-orders/${order.id}/time`);
      return t.body.entries.filter(e => e.userId === techId).map(e => ({ late: e.lateEntry, reason: e.lateReason }));
    }, { timeout: 90_000, intervals: [5_000], message: 'precondition: the server records the entry LATE with the reason entered (op body)' }).toEqual([{ late: true, reason }]);

    // the next download brings the server's record back: the phone's work order shows the Late flag and the reason
    await vis(page.getByText('Sync now', { exact: true })).click().catch(() => undefined);
    await tapTabAsync(page, 'My day');
    await openOrderFromMyDayAsync(page, order.number);
    const onScreen = () => page.locator('body').ariaSnapshot();
    await expect.poll(onScreen, { timeout: 60_000, message: 'the work order shows the entry flagged "Late" (MOB-10-AC1)' }).toMatch(/\bLate\b/);
    await expect.poll(onScreen, { message: 'and the reason entered' }).toContain(reason);
  } finally {
    await context.setOffline(false).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});
