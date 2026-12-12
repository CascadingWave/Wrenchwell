// Run 8 EVIDENCE ROUND W6-E1 (QA Engineer, K8-107): time on the job, LIVE on the REAL screens.
//   E1-14 MOB-04-AC2 + MOB-10-AC4:
//         - a timer started OFFLINE and stopped OFFLINE 95 s later (the AC's 08:02-10:41 is the shape; a real 2 h 39 min wait
//           is not run - disclosed) -> after sync ONE time entry on the server, occurred-at = the start, hours = the run,
//           not late (inside the 60 min margin);
//         - a hand entry 3 h back saved OFFLINE with its late reason; after it syncs and downloads again, the work order
//           reads "Time of record HH:MM (server)" (the server's recorded-at) and "Occurred HH:MM as entered by <name>"
//           (the as-entered time), both in the SITE time zone.
//   E1-15 MOB-10-AC2: the device clock 3 days BEHIND the server (page.clock - the browser's clock only; the server's is real):
//         two notes saved and synced -> each POST keeps the device's X-Client-Time, sends X-Client-Clock-Offset-Ms of about
//         +259 200 000 (server minus device - the sign is the client's convention, recorded as seen), the server records them
//         at SERVER time, in creation order (seq), and neither is refused for the clock.
import { expect, test, type Page } from '@playwright/test';
import { skipUnlessServedAsync } from './support';
import { items } from './support-w1';
import {
  expectDetailAsync, myDayOrderAsync, openOrderFromMyDayAsync, retireOrderAsync, tapAsync, tapBackAsync, tapTabAsync, vis,
} from './support-w2';
import { addNoteAsync, setUpAsync, techOnMyDayAsync, tabAsync } from './support-w6e1';

test.beforeEach(async () => { await skipUnlessServedAsync(); });

function local(d: Date): string {
  const p = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())} ${p(d.getHours())}:${p(d.getMinutes())}`;
}

function siteClock(iso: string, tz: string): string {
  return new Intl.DateTimeFormat('en-GB', { timeZone: tz, hour: '2-digit', minute: '2-digit', hour12: false }).format(new Date(iso));
}

async function syncNowAsync(page: Page): Promise<void> {
  await tabAsync(page, 'Sync');
  await vis(page.getByText('Sync now', { exact: true })).click();
  await page.waitForTimeout(6_000);
}

type Entry = { id: string; userId: string; occurredAt: string; recordedAt?: string | null; hours: number; lateEntry: boolean; lateReason: string | null };

test('E1-14 MOB-04-AC2 + MOB-10-AC4: an offline timer becomes one entry from its start; a late hand entry shows "Time of record" and "Occurred ... as entered by"', async ({ page, context, browser }) => {
  test.setTimeout(480_000);
  const { admin, techId } = await setUpAsync(browser);
  const order = await myDayOrderAsync(admin.api, [techId], `W6E1 time ${Date.now()}`);
  const reason = `W6E1 written up after the dead zone ${Date.now()}`;
  try {
    await techOnMyDayAsync(page);
    await syncNowAsync(page);
    await tabAsync(page, 'My day');
    await openOrderFromMyDayAsync(page, order.number);
    await tapAsync(page, 'Time', 'detail "Time"');
    // the web export loads a screen's code on its first visit: the Time screen shows ONLINE before the network goes off
    await expect(vis(page.getByRole('button', { name: /^Start timer$/ }))).toBeVisible({ timeout: 20_000 });
    await context.setOffline(true);
    const startedAt = Date.now();
    await tapAsync(page, 'Start timer', 'scr-mob-time "Start timer"');
    await expect(vis(page.getByText(/^Running since /))).toBeVisible({ timeout: 10_000 });
    await page.waitForTimeout(95_000);
    await tapAsync(page, 'Stop timer', 'scr-mob-time "Stop timer"');
    const stoppedAt = Date.now();
    await expect(vis(page.getByText(/Saved on this device/))).toBeVisible({ timeout: 15_000 });
    // the late hand entry (3 h back, 1 h long)
    await tapAsync(page, 'Add time by hand', 'scr-mob-time "Add time by hand"');
    const hs = new Date(Date.now() - 3 * 3_600_000);
    const he = new Date(hs.getTime() + 3_600_000);
    await vis(page.getByTestId('ww-time-start')).fill(local(hs));
    await vis(page.getByTestId('ww-time-end')).fill(local(he));
    await expect(vis(page.getByText('Late entry', { exact: true }))).toBeVisible({ timeout: 10_000 });
    await vis(page.getByTestId('ww-late-reason')).fill(reason);
    await tapAsync(page, 'Save time', 'scr-mob-time "Save time"');
    await expect(vis(page.getByText(/Saved on this device/))).toBeVisible({ timeout: 15_000 });
    await context.setOffline(false);
    await tapBackAsync(page);
    await expectDetailAsync(page, order.number);

    let mine: Entry[] = [];
    await expect.poll(async () => {
      await syncNowAsync(page);
      const t = await admin.api<{ entries: Entry[] }>('GET', `/api/v1/work-orders/${order.id}/time`);
      mine = t.body.entries.filter(e => e.userId === techId);
      return mine.length;
    }, { timeout: 120_000, intervals: [5_000], message: 'both entries reach the server' }).toBe(2);
    console.log(`[evidence] server time entries: ${JSON.stringify(mine)}`);
    const timer = mine.find(e => !e.lateEntry);
    expect(timer, 'MOB-04-AC2: one (not late) entry from the timer').toBeTruthy();
    expect(Math.abs(Date.parse(timer!.occurredAt) - startedAt), 'MOB-04-AC2: occurred-at = the timer start').toBeLessThan(5_000);
    expect(Math.abs(timer!.hours * 3_600_000 - (stoppedAt - startedAt)), 'MOB-04-AC2: the hours = the run').toBeLessThan(40_000);
    const hand = mine.find(e => e.lateEntry);
    expect(hand?.lateReason).toBe(reason);

    // MOB-10-AC4: after the next download the order shows the server's time of record and the as-entered time
    const wo = await admin.api<{ siteTimeZone: string }>('GET', `/api/v1/work-orders/${order.id}`);
    const tz = wo.body.siteTimeZone;
    expect(hand?.recordedAt, 'the server records a recorded-at').toBeTruthy();
    const record = `Time of record ${siteClock(hand!.recordedAt!, tz)} (server)`;
    await syncNowAsync(page);
    await tabAsync(page, 'My day');
    await openOrderFromMyDayAsync(page, order.number);
    const name = vis(page.getByText(/^Occurred \d{2}:\d{2} as entered by /));
    await expect(name, 'MOB-10-AC4: "Occurred HH:MM as entered by <user>"').toBeVisible({ timeout: 60_000 });
    const occurredLines = await page.getByText(/^Occurred \d{2}:\d{2} as entered by /).filter({ visible: true }).allInnerTexts();
    console.log(`[evidence] detail lines: ${JSON.stringify(occurredLines)}; expected record line "${record}"`);
    expect(occurredLines.some(t => t.startsWith(`Occurred ${siteClock(hand!.occurredAt, tz)} as entered by `)), 'the as-entered time of the late entry').toBe(true);
    await expect(vis(page.getByText(record, { exact: true })), `MOB-10-AC4: "${record}"`).toBeVisible();
  } finally {
    await context.setOffline(false).catch(() => undefined);
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});

test('E1-15 MOB-10-AC2: a device clock 3 days behind - client time kept, offset sent, server time recorded, FIFO, nothing refused', async ({ page, browser }) => {
  test.setTimeout(420_000);
  const { admin, techId } = await setUpAsync(browser);
  const order = await myDayOrderAsync(admin.api, [techId], `W6E1 clock ${Date.now()}`);
  const stamp = Date.now();
  const sent: { status: number; clientTime: string | null; offset: string | null; body: string }[] = [];
  page.on('response', r => {
    const q = r.request();
    if (q.method() === 'POST' && r.url().includes(`/work-orders/${order.id}/comments`)) {
      const h = q.headers();
      sent.push({ status: r.status(), clientTime: h['x-client-time'] ?? null, offset: h['x-client-clock-offset-ms'] ?? null, body: q.postData() ?? '' });
    }
  });
  try {
    await techOnMyDayAsync(page);
    await syncNowAsync(page);
    await tabAsync(page, 'My day');
    await openOrderFromMyDayAsync(page, order.number);
    // the device clock goes 3 days behind (the browser only)
    const behind = 3 * 86_400_000;
    await page.clock.install({ time: new Date(Date.now() - behind) });
    await page.waitForTimeout(1_000);
    const deviceNow = await page.evaluate(() => Date.now());
    expect(Date.now() - deviceNow, 'precondition: the device clock is 3 days behind').toBeGreaterThan(behind - 60_000);
    await tapAsync(page, 'Notes', 'detail "Notes"');
    await addNoteAsync(page, `W6E1 skew first ${stamp}`);
    await addNoteAsync(page, `W6E1 skew second ${stamp}`);
    await tapBackAsync(page);
    await expectDetailAsync(page, order.number);
    type Comment = { body: string; postedAt?: string; createdAt?: string; recordedAt?: string };
    let notes: Comment[] = [];
    const t0 = Date.now();
    await expect.poll(async () => {
      await syncNowAsync(page);
      notes = items<Comment>((await admin.api<unknown>('GET', `/api/v1/work-orders/${order.id}/comments`)).body).filter(c => c.body?.includes(`${stamp}`));
      return notes.length;
    }, { timeout: 150_000, intervals: [5_000], message: 'both notes reach the server' }).toBe(2);
    console.log(`[evidence] posts: ${JSON.stringify(sent.map(s => ({ status: s.status, clientTime: s.clientTime, offset: s.offset })))}; server: ${JSON.stringify(notes)}`);
    expect(sent.every(s => s.status < 300), 'no entry refused for the clock').toBe(true);
    for (const s of sent) {
      expect(s.clientTime, 'X-Client-Time sent').toBeTruthy();
      expect(Math.abs(Date.now() - behind - Date.parse(s.clientTime!)), 'client time keeps the device value (3 days behind)').toBeLessThan(15 * 60_000);
      expect(s.offset, 'the clock offset header is sent').toBeTruthy();
      expect(Math.abs(Math.abs(Number(s.offset)) - behind), `the offset is about 259 200 000 ms (sent ${s.offset})`).toBeLessThan(120_000);
    }
    const at = (c: Comment) => Date.parse(c.postedAt ?? c.recordedAt ?? c.createdAt ?? '');
    for (const c of notes) expect(Math.abs(at(c) - t0), 'recorded at SERVER time').toBeLessThan(10 * 60_000);
    const sorted = [...notes].sort((x, y) => at(x) - at(y));
    expect(sorted.map(c => c.body), 'FIFO: applied in the order saved').toEqual([`W6E1 skew first ${stamp}`, `W6E1 skew second ${stamp}`]);
  } finally {
    await retireOrderAsync(admin.api, order.id);
    await admin.ctx.close();
  }
});
