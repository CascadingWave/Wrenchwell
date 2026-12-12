// Run 8 WIRING ROUND W4a (QA Engineer, tests first, RED): a REJECTED entry walked LIVE on the REAL screens (K8-85 audit item
// 8: "there is no edit and resend: the Queue API has no resubmit, and the Edit button only goes back"). Taps only after
// sign-in (K8-87).
//
// The rejection is a real server 422 the device lets through: a time entry added by hand on scr-mob-time whose length is
// over the server's cap (WorkOrderTimeEntries.cs HoursMax = 744: "One entry holds at most 744 hours."). The device
// computes the hours and queues it (time.tsx has no cap), the server refuses it 422 at apply, the queue parks it
// 'rejected' (queue/index.ts 422 -> rejected).
// NOTE (for a ruling): MOB-07-AC3 / MOB-10-AC3 name 422 late_reason_required, which the real app cannot reach - every
// device time op carries a late reason (ops/builders.ts OfflineLate default). The edit-and-resend path is the same.
//
// Contract (sources):
//   scr-mob-sync s6 "Rejected": the row shows the server's reason.
//   WOM-36-AC3: tapping a rejected row opens it for editing.
//   scr-mob-rejected (mockup, h1 "Rejected"): banner "Not accepted" + the server's reason; the entry's fields shown
//     pre-filled and editable (the time screen's testIDs ww-time-start / ww-time-end, the values as entered); the person
//     fixes it and taps "Send again" (mockup button). The app's current "Edit" button is accepted as the way in.
//   MOB-07-AC3 / MOB-10-AC3: sending again applies it EXACTLY ONCE - GET /api/v1/work-orders/{id}/time holds one entry
//     of the technician, of the corrected length; the Sync screen no longer lists it as rejected.
import { expect, test, type Page } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { TechEmail, adminAsync, ensureEnrolledAsync, mobileSignInAsync, revokeWebInstallsAsync, userIdAsync } from './support-w1';
import {
  expectDetailAsync, expectMyDayAsync, myDayOrderAsync, openOrderFromMyDayAsync, retireOrderAsync, tapAsync, tapBackAsync, tapTabAsync, vis,
} from './support-w2';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

const cleanups: Array<() => Promise<void>> = [];
test.afterEach(async () => { while (cleanups.length > 0) await cleanups.pop()!().catch(() => undefined); });

/** "YYYY-MM-DD HH:MM" in local time - the format scr-mob-time's hand-entry fields take (time.tsx parseLocal). */
function local(d: Date): string {
  const p = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())} ${p(d.getHours())}:${p(d.getMinutes())}`;
}

function watchTime(page: Page, orderId: string): { status: number; detail?: string }[] {
  const seen: { status: number; detail?: string }[] = [];
  page.on('response', async r => {
    if (r.request().method() !== 'POST' || !new RegExp(`/work-orders/${orderId}/time$`).test(new URL(r.url()).pathname)) return;
    const body = await r.json().catch(() => ({})) as { detail?: string; errors?: Record<string, string[]> };
    seen.push({ status: r.status(), detail: body.detail ?? JSON.stringify(body.errors ?? {}) });
  });
  return seen;
}

test('W4a-3 MOB-07-AC3 / WOM-36-AC3 / MOB-10-AC3: a 422-rejected time entry shows the server reason, opens pre-filled, is fixed, sent again and stored exactly once', async ({ page, browser }) => {
  test.setTimeout(300_000);
  const admin = await adminAsync(browser);
  await ensureEnrolledAsync(browser, TechEmail);
  const techId = await userIdAsync(admin.api, TechEmail);
  const order = await myDayOrderAsync(admin.api, [techId], `W4a rejected ${Date.now()}`);
  cleanups.push(async () => { await retireOrderAsync(admin.api, order.id); await admin.ctx.close(); });
  await revokeWebInstallsAsync(admin.api, [techId]);
  const answers = watchTime(page, order.id);

  // a start 33 days ago 08:00 and an end yesterday 08:00: ~768 hours, over the server's 744 (late: a reason is asked)
  const start = new Date(); start.setDate(start.getDate() - 33); start.setHours(8, 0, 0, 0);
  const end = new Date(); end.setDate(end.getDate() - 1); end.setHours(8, 0, 0, 0);
  const fixedEnd = new Date(start.getTime() + 8 * 3_600_000);

  await mobileSignInAsync(page, TechEmail);
  await expectMyDayAsync(page);
  await tapTabAsync(page, 'Sync'); // warm the Sync route
  await expect(vis(page.getByText('Sync now'))).toBeVisible({ timeout: 20_000 });
  await tapTabAsync(page, 'My day');
  await openOrderFromMyDayAsync(page, order.number);
  await tapAsync(page, 'Time', 'scr-mob-wo-detail row "Time"');
  await tapAsync(page, 'Add time by hand', 'scr-mob-time "Add time by hand"');
  await vis(page.getByTestId('ww-time-start')).fill(local(start));
  await vis(page.getByTestId('ww-time-end')).fill(local(end));
  await vis(page.getByTestId('ww-late-reason')).fill('W4a: written up from the paper log');
  await tapAsync(page, 'Save time', 'scr-mob-time "Save time"');
  await expect(vis(page.getByText(/Saved on this device/))).toBeVisible({ timeout: 20_000 });

  await tapBackAsync(page);
  await expectDetailAsync(page, order.number);
  await tapBackAsync(page);
  await expectMyDayAsync(page);
  await tapTabAsync(page, 'Sync');
  await vis(page.getByText('Sync now')).click();
  // observed precondition: the server refused it 422 with its own reason
  await expect.poll(() => answers.map(a => a.status), { timeout: 60_000, message: 'the time entry reaches the server and is refused 422' }).toContain(422);
  const reason = /at most 744 hours/;
  // scr-mob-sync s6: the rejected row shows the server's reason
  const row = vis(page.locator('[data-testid^="ww-op-"]').filter({ hasText: /rejected/i }));
  await expect(row, 'the Sync screen lists the entry as rejected').toBeVisible({ timeout: 60_000 });
  await expect(row, "the rejected row shows the SERVER's reason (scr-mob-sync s6)").toContainText(reason);

  // WOM-36-AC3: tapping it opens it for editing - scr-mob-rejected
  await row.click();
  await expect(vis(page.getByRole('heading', { name: /^Rejected\b/ })), 'scr-mob-rejected is open').toBeVisible({ timeout: 20_000 });
  // the web stack keeps the Sync screen mounted (aria-hidden) behind this one, so getByText would also match ITS row:
  // the accessibility tree of the page is what a person on this screen perceives
  const onScreen = () => page.locator('body').ariaSnapshot();
  await expect.poll(onScreen, { timeout: 20_000, message: "scr-mob-rejected shows the server's reason, not a code (today: the bare status '422')" }).toMatch(reason);
  await expect.poll(onScreen, { message: 'scr-mob-rejected banner "Not accepted"' }).toContain('Not accepted');
  const startField = page.getByTestId('ww-time-start').filter({ visible: true });
  if (await startField.count() === 0) {
    // the app's "Edit" (today it only goes back - audit item 8) is accepted as the way into the pre-filled entry
    const edit = vis(page.getByRole('button', { name: /^Edit$/ }));
    if (await edit.isVisible()) await edit.click();
  }
  await expect(startField.first(), 'the rejected entry opens PRE-FILLED (start as entered)').toHaveValue(local(start), { timeout: 20_000 });
  const endField = vis(page.getByTestId('ww-time-end'));
  await expect(endField, 'the rejected entry opens PRE-FILLED (end as entered)').toHaveValue(local(end));
  await endField.fill(local(fixedEnd));
  const lateReason = page.getByTestId('ww-late-reason').filter({ visible: true });
  if (await lateReason.count() > 0 && (await lateReason.first().inputValue()).trim() === '') await lateReason.first().fill('W4a: written up from the paper log');
  await vis(page.getByRole('button', { name: /^(Send again|Save time)$/ })).click();

  // sent again and applied EXACTLY ONCE, with the corrected length
  await expect.poll(() => answers.filter(a => a.status < 300).length, { timeout: 60_000, message: 'the corrected entry is sent again and accepted' }).toBeGreaterThan(0);
  const sheet = await admin.api<{ entries: { userId: string; hours: number | null }[] }>('GET', `/api/v1/work-orders/${order.id}/time`);
  expect(sheet.status, JSON.stringify(sheet.body)).toBe(200);
  const mine = sheet.body.entries.filter(e => e.userId === techId);
  expect(mine, 'exactly one time entry is stored').toHaveLength(1);
  expect(mine[0].hours).toBe(8);
  await tapTabAsync(page, 'Sync');
  await expect(page.locator('[data-testid^="ww-op-"]').filter({ visible: true }).filter({ hasText: /rejected/i }), 'nothing is left rejected').toHaveCount(0, { timeout: 30_000 });
});
