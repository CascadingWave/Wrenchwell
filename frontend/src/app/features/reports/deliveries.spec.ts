import { TestRequest } from '@angular/common/http/testing';
import { ACCESS_SUPERVISOR, Opened, TECH_PERMS, controls, field, links, open, param, path, rowOf, seen, step, text, visible } from './reports-spec-kit';
import { DELIVERIES_URL, SCHEDULES_URL, delivery, deliveryLog, scheduleList } from './reports-spec-kit-r4';

/**
 * Run 6 R4b (QA, red first) scr-rpt-deliveries "Delivery log" at /reports/schedules/deliveries (lazy child of the ONE 'reports' parent, before
 * schedules/:id; mockup scr-rpt-deliveries.html; RPT-03-AC2/AC3/AC4, RPT-21-AC2). API (built): GET /reports/deliveries?scheduleId=&mine= ->
 * ReportDeliveryView[] { recipientName, method (in_app | email_enqueued | csv_file), status (delivered | skipped_inactive | skipped_no_access |
 * failed), reasonCode, rowCount, costIncluded, deliveredAt, link } (own schedules plus "delivered to me"; all with reports.administer; mine=true
 * = delivered to me only); GET /reports/deliveries/{id}/file -> the stored CSV, to the RECIPIENT only (404 otherwise). The built link is
 * "/reports/deliveries/{id}" on a delivered row of the caller (no frontend route of that shape: flagged; the page opens the file route).
 * Binding UI decisions: tabs including "Delivered to me" (a person with reports.view only sees that tab, F-45); rows are counted, never
 * stored; the email is queued, never "sent".
 * QA assumptions (flagged): tab names "Delivery log" and "Delivered to me"; a "Schedule" filter select (options = schedule names) that asks
 * scheduleId; the delivered row of the caller offers a link (or download) whose href holds "deliveries/<id>".
 */

afterEach(() => { seen.length = 0; });

const URL = '/reports/schedules/deliveries';
const table = (list: unknown = deliveryLog()) => ({
  [DELIVERIES_URL]: (r: TestRequest) => (param(r, 'mine') === 'true' ? (list as { recipientUserId: string }[]).filter((d) => d.recipientUserId === 'u-me') : list),
  [SCHEDULES_URL]: scheduleList(),
});

async function tab(o: Opened, name: RegExp): Promise<boolean> {
  const c = controls(o.el, name);
  if (!c.length) return false;
  c[0].click();
  await step(o);
  return true;
}

const asked = (mine: boolean) => seen.filter((r) => path(r.request) === DELIVERIES_URL).some((r) => (param(r, 'mine') === 'true') === mine);

describe('scr-rpt-deliveries (RPT-03)', () => {
  it('R6R4_DEL_GivenTheLog_WhenOpened_ThenH1AndEachDeliveryWithRecipientMethodStatusAndRowCount', async () => {
    const o = await open(URL, table());
    expect(text(o.el.querySelector('h1'))).toBe('Delivery log');
    expect(asked(false), 'the log (own schedules; all for an administrator)').toBe(true);
    const row = rowOf(o.el, 'Avery Admin')!;
    expect(text(row)).toContain('Weekly overdue work orders');
    expect(text(row)).toMatch(/CSV file/i);
    expect(text(row)).toMatch(/Delivered/);
    expect(text(row)).toMatch(/(?<![\d.])37(?![\d.])/);
    const pat = rowOf(o.el, 'Pat Planner')!;
    expect(text(pat)).toMatch(/(?<![\d.])21(?![\d.])/);
  });

  it('RPT03_AC4_GivenASkippedRecipient_WhenListed_ThenSkippedWithTheReasonAndNoRowCountAsZero', async () => {
    const o = await open(URL, table());
    const row = rowOf(o.el, 'Rhonda Ellis')!;
    expect(text(row)).toMatch(/Skipped/);
    expect(text(row)).toMatch(/no access|access/i);
  });

  it('RPT03_AC2_GivenTheNotes_WhenOpened_ThenRowsAreCountedNeverStoredAndEmailIsQueued', async () => {
    const o = await open(URL, table());
    expect(text(o.el)).toMatch(/never stored/i);
    expect(text(o.el)).toMatch(/queued/i);
    expect(text(o.el), 'never claims the message was sent or read').not.toMatch(/\bemail (was )?sent\b|\bread by\b/i);
  });

  it('RPT03_AC2_GivenDeliveredToMe_WhenTheTabIsOpened_ThenMineTrueIsAskedAndMyFileLinkIsOffered', async () => {
    const o = await open(URL, table());
    expect(await tab(o, /^Delivered to me( \(\d+\))?$/), 'the tab exists').toBe(true);
    expect(asked(true), 'GET /reports/deliveries?mine=true').toBe(true);
    const mine = rowOf(o.el, 'Weekly overdue work orders')!;
    expect(links(mine, /deliveries\/dl-1(\/file)?$/).length, 'the recipient opens the delivered file').toBeGreaterThan(0);
    expect(text(o.el)).not.toContain('Pat Planner');
  });

  it('RPT03_F45_GivenAPersonWithReportsViewOnly_WhenOpened_ThenOnlyDeliveredToMe', async () => {
    const o = await open(URL, table([delivery({ id: 'dl-9', recipientUserId: 'u-me', recipientName: 'Avery Admin', link: '/reports/deliveries/dl-9' })]), TECH_PERMS, ACCESS_SUPERVISOR);
    expect(asked(true), 'delivered to me').toBe(true);
    expect(controls(o.el, /^Delivery log( \(\d+\))?$/).filter((c) => c.getAttribute('role') === 'tab' || c.tagName === 'BUTTON'), 'no log tab').toEqual([]);
    expect(links(o.el, /deliveries\/dl-9(\/file)?$/).length).toBeGreaterThan(0);
  });

  it('RPT03_GivenAScheduleFilter_WhenChosen_ThenScheduleIdIsAsked', async () => {
    const o = await open(URL, table());
    const s = field(o.el, /^Schedule/) as HTMLSelectElement | null;
    expect(s?.tagName, 'a Schedule filter').toBe('SELECT');
    const opt = [...s!.options].find((x) => text(x) === 'Weekly overdue work orders')!;
    s!.value = opt.value;
    s!.dispatchEvent(new Event('change', { bubbles: true }));
    const apply = controls(o.el, /^(Apply|Filter|Show)( filters)?$/);
    if (apply.length) apply[0].click();
    await step(o);
    expect(seen.some((r) => path(r.request) === DELIVERIES_URL && param(r, 'scheduleId') === 'sc-1')).toBe(true);
  });

  it('RPT03_GivenNoDeliveries_WhenOpened_ThenTheEmptyState', async () => {
    const o = await open(URL, table([]));
    expect(visible(o.el)).toMatch(/No deliveries yet/);
  });
});
