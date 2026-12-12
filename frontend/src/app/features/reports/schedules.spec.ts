import { ACCESS_SUPERVISOR, TECH_PERMS, buttons, controls, isOff, links, open, opIdOf, path, reasonOf, request, rowOf, seen, step, text, visible } from './reports-spec-kit';
import { SCHEDULES_URL, SCHEDULE_ACTION_URL, dialogOr, schedule, scheduleList } from './reports-spec-kit-r4';

/**
 * Run 6 R4b (QA, red first) scr-rpt-schedules "Report schedules" at /reports/schedules (lazy child of the ONE 'reports' parent; mockup
 * scr-rpt-schedules.html; RPT-03-AC1/AC8, RPT-21). API (built, ReportingEndpointsR4Delivery.cs): GET /reports/schedules -> ReportScheduleView[]
 * (own schedules; all with reports.administer; retired last); POST /reports/schedules/{id}/pause | resume | retire { reason, rowVersion } with
 * X-Client-Operation-Id; NO DELETE route (405). The view carries nextRunLocal (organization zone), recipients (users, live flag),
 * skippedLastRun / skippedText (the server's words) and the state.
 * Binding UI decisions: recipients are users only; the "How delivery works" note (link in the message, email queued, each person's own access);
 * "New schedule" (to /reports/schedules/new) and "Delivery log" (to /reports/schedules/deliveries).
 * QA assumptions (flagged): row actions "Pause", "Resume", "Retire" (a confirmation "Retire schedule" / "Keep schedule" with a "Reason");
 * a Pause asks a reason too ("Reason", confirm "Pause schedule"); the name links to /reports/schedules/{id}.
 */

afterEach(() => { seen.length = 0; });

const URL = '/reports/schedules';
const table = (list: unknown = scheduleList()) => ({ [SCHEDULES_URL]: list });

function reasonInDialog(o: Parameters<typeof dialogOr>[0], value: string): void {
  const d = dialogOr(o);
  const r = [...d.querySelectorAll('textarea, input[type="text"]')][0] as HTMLTextAreaElement | undefined;
  if (r) { r.value = value; r.dispatchEvent(new Event('input', { bubbles: true })); }
}

describe('scr-rpt-schedules (RPT-03)', () => {
  it('R6R4_SCH_GivenTheList_WhenOpened_ThenH1AndEachScheduleWithFrequencyNextRunRecipientsFormatAndState', async () => {
    const o = await open(URL, table());
    expect(text(o.el.querySelector('h1'))).toBe('Report schedules');
    expect(seen.some((r) => path(r.request) === SCHEDULES_URL)).toBe(true);
    const row = rowOf(o.el, 'Weekly overdue work orders')!;
    expect(text(row)).toMatch(/Weekly/);
    expect(text(row), 'the server next run (organization zone)').toMatch(/2026-11-16.*07:00/);
    expect(text(row)).toMatch(/2 (users|recipients)/);
    expect(text(row)).toMatch(/CSV/);
    expect(text(row)).toMatch(/Active/);
    expect(text(rowOf(o.el, 'Daily low stock'))).toMatch(/Paused/);
    expect(links(row, /^\/reports\/schedules\/sc-1$/).length, 'the name opens the schedule').toBeGreaterThan(0);
  });

  it('RPT03_AC4_GivenARecipientSkippedLastRun_WhenListed_ThenTheServerSkippedTextShows', async () => {
    const o = await open(URL, table());
    expect(text(rowOf(o.el, 'Executive summary')), 'skippedText verbatim').toContain('1 recipient skipped');
  });

  it('RPT03_AC1_GivenTheHowDeliveryWorksNote_WhenOpened_ThenUsersOnlyLinkNotAttachmentAndEmailQueued', async () => {
    const o = await open(URL, table());
    const page = text(o.el);
    expect(page).toMatch(/must be Wrenchwell users/i);
    expect(page).toMatch(/allowed to see|own access/i);
    expect(page).toMatch(/queued/i);
    expect(page).toMatch(/link/i);
    expect(page, 'no PDF anywhere').not.toMatch(/\bPDF\b/);
    expect(links(o.el, /^\/reports\/schedules\/new$/).length, 'New schedule').toBeGreaterThan(0);
    expect(links(o.el, /^\/reports\/schedules\/deliveries$/).length, 'Delivery log').toBeGreaterThan(0);
  });

  it('RPT03_AC8_GivenAnActiveSchedule_WhenPaused_ThenPostPauseWithReasonRowVersionAndOperationId', async () => {
    const o = await open(URL, table());
    controls(rowOf(o.el, 'Weekly overdue work orders')!, /^Pause( schedule)?$/)[0].click();
    await step(o);
    reasonInDialog(o, 'Shutdown week');
    buttons(document.body, /^Pause( schedule)?$/).pop()!.click();
    const r = await request(o, SCHEDULE_ACTION_URL('sc-1', 'pause'), 'POST');
    expect(opIdOf(r)).toBeTruthy();
    const b = r.request.body as { reason?: string; rowVersion: number };
    expect(b.rowVersion).toBe(1);
    r.flush(schedule({ state: 'paused', pausedReason: 'Shutdown week', nextRunLocal: null, rowVersion: 2 }));
    await step(o);
    expect(text(rowOf(o.el, 'Weekly overdue work orders'))).toMatch(/Paused/);
  });

  it('RPT03_AC8_GivenAPausedSchedule_WhenResumed_ThenPostResumeAndTheNewNextRunShows', async () => {
    const o = await open(URL, table());
    controls(rowOf(o.el, 'Daily low stock')!, /^Resume( schedule)?$/)[0].click();
    await step(o);
    const dlgResume = buttons(document.body, /^Resume( schedule)?$/);
    if (dlgResume.length > 1) { reasonInDialog(o, 'Back to normal'); dlgResume.pop()!.click(); }
    const r = await request(o, SCHEDULE_ACTION_URL('sc-2', 'resume'), 'POST');
    expect(opIdOf(r)).toBeTruthy();
    expect((r.request.body as { rowVersion: number }).rowVersion).toBe(3);
    r.flush(schedule({ id: 'sc-2', name: 'Daily low stock', frequency: 'daily', dayOfWeek: null, timeOfDay: '06:00', nextRunLocal: '2026-11-10T06:00:00', rowVersion: 4 }));
    await step(o);
    expect(text(rowOf(o.el, 'Daily low stock')), 'no replay: the next future slot').toMatch(/2026-11-10.*06:00/);
  });

  it('RPT03_AC8_GivenRetire_WhenConfirmed_ThenPostRetireWithReasonAndNeverADelete', async () => {
    const o = await open(URL, table());
    controls(rowOf(o.el, 'Weekly overdue work orders')!, /^Retire( schedule)?$/)[0].click();
    await step(o);
    expect(buttons(document.body, /^Keep schedule$/).length, 'the confirmation').toBeGreaterThan(0);
    reasonInDialog(o, 'Replaced by the monthly report');
    buttons(document.body, /^Retire schedule$/).pop()!.click();
    const r = await request(o, SCHEDULE_ACTION_URL('sc-1', 'retire'), 'POST');
    expect(opIdOf(r)).toBeTruthy();
    expect((r.request.body as { reason: string }).reason).toBe('Replaced by the monthly report');
    r.flush(schedule({ state: 'retired', retiredAt: '2026-11-09T17:00:00Z', retiredReason: 'Replaced by the monthly report', rowVersion: 2 }));
    expect(o.http.match((x) => x.method === 'DELETE').length, 'no DELETE route').toBe(0);
  });

  it('RPT03_GivenNoSchedules_WhenOpened_ThenTheEmptyStateOffersNewSchedule', async () => {
    const o = await open(URL, table([]));
    expect(visible(o.el)).toContain('No schedules yet');
    expect(links(o.el, /^\/reports\/schedules\/new$/).length).toBeGreaterThan(0);
  });

  it('RPT03_GivenAViewerWithoutReportsCreate_WhenOpened_ThenNewScheduleIsOffNamingTheVerb', async () => {
    const o = await open(URL, table([]), TECH_PERMS, ACCESS_SUPERVISOR);
    const c = controls(o.el, /^New schedule$/);
    for (const x of c) {
      expect(x.tagName === 'A' ? x.getAttribute('aria-disabled') === 'true' || !x.getAttribute('href') : isOff(x), 'not offered').toBe(true);
      expect(reasonOf(x)).toMatch(/reports\.create/);
    }
  });

  it('R6R4_SCH_GivenTheServiceDoesNotAnswer_WhenLoaded_ThenTheUnavailableOrErrorStateAndNoRows', async () => {
    const o = await open(URL, {});
    for (const x of o.http.match((q) => path(q) === SCHEDULES_URL)) x.flush({ status: 503, title: 'Unavailable', code: 'unavailable' }, { status: 503, statusText: 'Unavailable' });
    await step(o);
    expect(visible(o.el)).toMatch(/could not be loaded|unavailable/i);
    expect(o.el.querySelectorAll('tbody tr').length).toBe(0);
  });
});
