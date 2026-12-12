import { TestBed } from '@angular/core/testing';
import { DirtyTracker } from '../../shell/dirty';
import {
  Opened, buttons, controls, errorAt, field, fill, flushProblem, form, open, opIdOf, path, pending, request, seen, step, text, visible,
} from './reports-spec-kit';
import { DASHBOARDS_URL, PEOPLE_URL, SAVED_URL } from './reports-spec-kit-r3';
import {
  FORM_KEYS_R4, PEOPLE_R4, RECIPIENT_INVALID, SAVED_SOURCES, SCHEDULES_URL, SCHEDULE_URL, pickPeople, schedule, scheduleList,
} from './reports-spec-kit-r4';

/**
 * Run 6 R4b (QA, red first) scr-rpt-schedule-form "New report schedule" at /reports/schedules/new and the schedule at /reports/schedules/:id
 * (lazy children of the ONE 'reports' parent; literal segments new and deliveries before :id; mockup scr-rpt-schedule-form.html; RPT-03-AC1,
 * AC4, AC9; RPT-21). API (built): POST /reports/schedules ReportScheduleBody { name, kind (report_delivery | executive_summary), savedReportId,
 * dashboardId, frequency (daily | weekly | monthly), dayOfWeek (1-7, ISO Monday 1), dayOfMonth (1-28), lastDay, timeOfDay "HH:mm", format
 * (csv | print_link), recipients: [user ids] } with X-Client-Operation-Id -> 201 ReportScheduleView; 422 schedule_recipient_invalid /
 * recipient_no_access / schedule_recipients_too_many (errors.recipients, userIds), schedule_time_invalid, schedule_format_invalid,
 * schedule_source_invalid; 409 schedule_name_taken. GET /reports/schedules/{id}. NO edit route (K327: a schedule is paused, resumed or
 * retired; never PUT). Recipients come from GET /reports/people (users only, id and name; K321).
 * Binding UI decisions: form data-ww-form "rpt-schedule-form" (one constant; Cancel clears); recipients are users only from /reports/people
 * (never an email field); no PDF (CSV file or print view link).
 * QA assumptions (flagged): labels "Schedule name", "Report or dashboard" (a select whose options read the saved report names), "How often",
 * "Day" (weekly), "Time of day", "Recipients" (a multi-select or checkboxes by name), "Form" ("Download CSV" / "Print view link", radios or a
 * select), monthly offers "Last day of the month"; buttons "Save schedule" and "Cancel".
 */

afterEach(() => { seen.length = 0; });

const NEW = '/reports/schedules/new';
const table = () => ({ [SAVED_URL]: SAVED_SOURCES, [PEOPLE_URL]: PEOPLE_R4, [SCHEDULES_URL]: scheduleList(), [DASHBOARDS_URL]: [] });

function chooseByText(root: ParentNode, label: RegExp, words: RegExp): void {
  const s = field(root, label) as HTMLSelectElement | null;
  if (!s || s.tagName !== 'SELECT') throw new Error(`no select labelled ${label}`);
  const o = [...s.options].find((x) => words.test(text(x)));
  if (!o) throw new Error(`no option ${words} in ${label}`);
  s.value = o.value;
  s.dispatchEvent(new Event('change', { bubbles: true }));
}

/** The delivery form: a radio by its label or a select labelled "Form". */
function chooseFormat(f: HTMLFormElement, words: RegExp): void {
  const radio = [...f.querySelectorAll('label')].find((l) => words.test(text(l)) && (l.querySelector('input[type="radio"]') || document.getElementById(l.getAttribute('for') ?? '')?.getAttribute('type') === 'radio'));
  if (radio) {
    const c = (radio.querySelector('input') ?? document.getElementById(radio.getAttribute('for')!)) as HTMLInputElement;
    c.click();
    return;
  }
  chooseByText(f, /^Form/, words);
}

async function openNew(): Promise<{ o: Opened; f: HTMLFormElement }> {
  const o = await open(NEW, table());
  const f = form(FORM_KEYS_R4.schedule);
  if (!f) throw new Error('no form rpt-schedule-form');
  return { o, f };
}

async function fillValid(o: Opened, f: HTMLFormElement): Promise<void> {
  fill(f, /^Schedule name/, 'Weekly overdue work orders');
  chooseByText(f, /^Report or dashboard/, /^Overdue work orders/);
  chooseByText(f, /^How often/, /Weekly/);
  await step(o);
  chooseByText(form(FORM_KEYS_R4.schedule)!, /^Day/, /Monday/);
  fill(form(FORM_KEYS_R4.schedule)!, /^Time of day/, '07:00');
  pickPeople(form(FORM_KEYS_R4.schedule)!, /^Recipients/, ['Avery Admin', 'Pat Planner']);
  chooseFormat(form(FORM_KEYS_R4.schedule)!, /CSV/);
  await step(o);
}

const save = () => buttons(form(FORM_KEYS_R4.schedule)!, /^Save schedule$/)[0].click();

describe('scr-rpt-schedule-form (RPT-03)', () => {
  it('R6R4_SCF_GivenNew_WhenOpened_ThenH1TheFormKeySourcesFromTheServerAndPeopleFromReportsPeopleOnly', async () => {
    const { o, f } = await openNew();
    expect(text(o.el.querySelector('h1'))).toBe('New report schedule');
    expect(seen.some((r) => path(r.request) === PEOPLE_URL), 'recipients from GET /reports/people').toBe(true);
    const src = field(f, /^Report or dashboard/) as HTMLSelectElement;
    expect([...src.options].map((x) => text(x)).join(' | ')).toMatch(/Overdue work orders.*Low stock/);
    expect(f.querySelector('input[type="email"]'), 'recipients are users: no address field').toBeNull();
    expect(text(f)).toMatch(/must be Wrenchwell users|Wrenchwell account/i);
    expect(text(f), 'no PDF').not.toMatch(/\bPDF\b/);
    expect(text(f)).toMatch(/Print view/);
  });

  it('RPT03_AC1_GivenAValidWeeklySchedule_WhenSaved_ThenPostTheBuiltBodyWithUserIdsAndOperationId', async () => {
    const { o, f } = await openNew();
    await fillValid(o, f);
    save();
    const r = await request(o, SCHEDULES_URL, 'POST');
    expect(opIdOf(r)).toBeTruthy();
    const b = r.request.body as Record<string, unknown>;
    expect(b['name']).toBe('Weekly overdue work orders');
    expect(b['kind'] ?? 'report_delivery').toBe('report_delivery');
    expect(b['savedReportId']).toBe('sr-1');
    expect(b['dashboardId'] ?? null).toBeNull();
    expect(b['frequency']).toBe('weekly');
    expect(b['dayOfWeek'], 'ISO Monday = 1').toBe(1);
    expect(b['timeOfDay']).toBe('07:00');
    expect(b['format']).toBe('csv');
    expect([...(b['recipients'] as string[])].sort(), 'user ids only').toEqual(['u-me', 'u-pat']);
    r.flush(schedule(), { status: 201, statusText: 'Created' });
    await step(o, { [SCHEDULE_URL('sc-1')]: schedule() });
    expect(visible(o.el)).toMatch(/Schedule saved|2026-11-16/);
  });

  it('RPT03_AC4_GivenTheServerRefusesARecipient_WhenSaved_ThenTheMessageIsAtRecipientsAndTheFormStays', async () => {
    const { o, f } = await openNew();
    await fillValid(o, f);
    save();
    const r = await request(o, SCHEDULES_URL, 'POST');
    flushProblem(r, 422, 'schedule_recipient_invalid', { recipients: [RECIPIENT_INVALID('u-pat')] });
    await step(o);
    const f2 = form(FORM_KEYS_R4.schedule)!;
    expect(f2, 'the form stays').toBeTruthy();
    const who = field(f2, /^Recipients/) ?? f2.querySelector('fieldset');
    expect(`${errorAt(who)} ${text(who?.closest('fieldset') ?? null)}`).toContain(RECIPIENT_INVALID('u-pat'));
  });

  it('RPT03_AC9_GivenARecipientWithoutTheSourceVerb_WhenSaved_ThenTheServerNamesThemAtRecipients', async () => {
    const { o, f } = await openNew();
    await fillValid(o, f);
    save();
    const msg = 'These people cannot see this content (reports.view, reports.export and the report\'s source permission at a site are needed): Pat Planner.';
    flushProblem(await request(o, SCHEDULES_URL, 'POST'), 422, 'recipient_no_access', { recipients: [msg] });
    await step(o);
    expect(visible(o.el)).toContain(msg);
  });

  it('RPT03_GivenNoNameAndNoRecipient_WhenSaved_ThenFieldErrorsAndNoPost', async () => {
    const { o } = await openNew();
    save();
    await step(o);
    const f = form(FORM_KEYS_R4.schedule)!;
    expect(errorAt(field(f, /^Schedule name/))).not.toBe('');
    const who = field(f, /^Recipients/) ?? f.querySelector('fieldset');
    expect(`${errorAt(who)} ${text(f.querySelector('.ww-errsum, [role="alert"]'))}`).toMatch(/recipient|person|people/i);
    expect(pending(o, SCHEDULES_URL)).toEqual([]);
  });

  it('RPT03_GivenWhitespaceOnlyName_WhenSaved_ThenRefusedAtTheFieldAndNoPost', async () => {
    const { o, f } = await openNew();
    await fillValid(o, f);
    fill(form(FORM_KEYS_R4.schedule)!, /^Schedule name/, '   ');
    save();
    await step(o);
    expect(errorAt(field(form(FORM_KEYS_R4.schedule)!, /^Schedule name/))).not.toBe('');
    expect(pending(o, SCHEDULES_URL)).toEqual([]);
  });

  it('RPT03_GivenMonthlyOnTheLastDay_WhenSaved_ThenLastDayTrueAndNoDayOfMonth', async () => {
    const { o, f } = await openNew();
    await fillValid(o, f);
    chooseByText(form(FORM_KEYS_R4.schedule)!, /^How often/, /Monthly/);
    await step(o);
    const last = [...form(FORM_KEYS_R4.schedule)!.querySelectorAll('label')].find((l) => /last day/i.test(text(l)));
    expect(last, 'monthly offers the last day (day 31 is refused by the server: 1-28 or Last day)').toBeTruthy();
    ((last!.querySelector('input') ?? document.getElementById(last!.getAttribute('for')!)) as HTMLInputElement).click();
    await step(o);
    save();
    const b = (await request(o, SCHEDULES_URL, 'POST')).request.body as Record<string, unknown>;
    expect(b['frequency']).toBe('monthly');
    expect(b['lastDay']).toBe(true);
    expect(b['dayOfMonth'] ?? null).toBeNull();
  });

  it('R6R4_SCF_GivenADirtyForm_WhenCancelIsPressed_ThenItsKeyIsCleared', async () => {
    const { o, f } = await openNew();
    fill(f, /^Schedule name/, 'Second thoughts');
    await step(o);
    const tracker = TestBed.inject(DirtyTracker);
    expect(tracker.isDirty(FORM_KEYS_R4.schedule)).toBe(true);
    controls(form(FORM_KEYS_R4.schedule)!, /^Cancel$/)[0].click();
    await step(o);
    expect(tracker.isDirty(FORM_KEYS_R4.schedule)).toBe(false);
  });

  it('RPT03_AC4_GivenAnExistingScheduleWithADroppedRecipient_WhenOpened_ThenLiveAndDroppedRecipientsAndNoEditRequest', async () => {
    const s = scheduleList()[2];
    const o = await open('/reports/schedules/sc-3', { [SCHEDULE_URL('sc-3')]: s, [PEOPLE_URL]: PEOPLE_R4, [SAVED_URL]: SAVED_SOURCES });
    expect(seen.some((r) => path(r.request) === SCHEDULE_URL('sc-3'))).toBe(true);
    expect(visible(o.el)).toContain('Executive summary');
    expect(visible(o.el)).toContain('Rhonda Ellis');
    expect(visible(o.el), 'the dropped recipient is marked').toMatch(/no longer|lost access|removed|skipped/i);
    expect(controls(o.el, /^(Pause|Retire)( schedule)?$/).length).toBeGreaterThan(0);
    expect(o.http.match((x) => x.method === 'PUT').length, 'K327: no schedule edit route').toBe(0);
  });
});
