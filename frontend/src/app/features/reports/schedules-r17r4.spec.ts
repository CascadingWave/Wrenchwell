import { TestRequest } from '@angular/common/http/testing';
import { Opened, buttons, field, fill, form, open, param, path, request, seen, set, step, text, tick } from './reports-spec-kit';
import { DASHBOARDS_URL, PEOPLE_URL, SAVED_URL } from './reports-spec-kit-r3';
import { FORM_KEYS_R4, SAVED_SOURCES, SCHEDULES_URL, scheduleList } from './reports-spec-kit-r4';

/**
 * Run 17 R4, F1934 (product defect found by the R1 shuffle; register docs/requirements/run17-decision-register.md; QA red first, tests only,
 * grounded at 89d6c1fd). scr-rpt-schedule-form (/reports/schedules/new, schedules.ts ScheduleFormPage) lists recipients from GET /reports/people
 * WITHOUT a search term (ngOnInit), which the server answers with at most 50 active people by name: in an organization of more than 50 people,
 * everyone after the 50th name can never be chosen.
 * CONTRACT: the Recipients group offers a person search (an input of type search, or a text input labelled Search/Find, inside the form); typing a
 * name calls GET /reports/people?q=<name> (the endpoint already takes q) and the matching person becomes selectable (a checkbox or option by name)
 * even when not among the first 50; people already chosen stay chosen (the save body carries both).
 * The people fixture: 60 people; without q the server answers the first 50 by name; with q, the matches (case-insensitive contains), at most 50.
 */

afterEach(() => { seen.length = 0; });

const ALL = [
  { id: 'u-me', name: 'Avery Admin' },
  ...Array.from({ length: 58 }, (_, i) => ({ id: `u-m${i}`, name: `Member ${String(i).padStart(2, '0')} Okafor` })),
  { id: 'u-zara', name: 'Zara Quinlan' },
];
const people = (r: TestRequest) => {
  const q = (param(r, 'q') ?? '').trim().toLowerCase();
  return (q ? ALL.filter((p) => p.name.toLowerCase().includes(q)) : ALL).slice(0, 50);
};

const table = () => ({ [SAVED_URL]: SAVED_SOURCES, [PEOPLE_URL]: people, [SCHEDULES_URL]: scheduleList(), [DASHBOARDS_URL]: [] });
const theForm = () => form(FORM_KEYS_R4.schedule)!;

/** The person search box of the form: an input[type=search], else a text input labelled Search or Find. */
function searchBox(f: HTMLFormElement): HTMLInputElement | null {
  const typed = f.querySelector('input[type="search"]') as HTMLInputElement | null;
  if (typed) return typed;
  const c = field(f, /(search|find)/i);
  return c && c.tagName === 'INPUT' && ['text', 'search', ''].includes((c as HTMLInputElement).type) ? (c as HTMLInputElement) : null;
}

/** The checkbox (or option) of a person by name, or null. */
function personControl(f: HTMLFormElement, name: string): HTMLInputElement | HTMLOptionElement | null {
  const l = [...f.querySelectorAll('label')].find((x) => text(x).startsWith(name));
  const c = (l?.querySelector('input') ?? (l?.getAttribute('for') ? document.getElementById(l.getAttribute('for')!) : null)) as HTMLInputElement | null;
  if (c) return c;
  return ([...f.querySelectorAll('option')] as HTMLOptionElement[]).find((o) => text(o).startsWith(name)) ?? null;
}

function choosePerson(f: HTMLFormElement, name: string): void {
  const c = personControl(f, name);
  if (!c) throw new Error(`no person ${name} in the picker`);
  if (c instanceof HTMLOptionElement) {
    c.selected = true;
    c.parentElement?.dispatchEvent(new Event('change', { bubbles: true }));
  } else if (!c.checked) c.click();
}

/** Types into the search box and waits (debounce allowed, up to about 3 s) for GET /reports/people?q=... */
async function search(o: Opened, words: string): Promise<TestRequest | undefined> {
  const box = searchBox(theForm());
  if (!box) throw new Error('no person search box in the recipients group (input type search, or a field labelled Search/Find)');
  set(box, words);
  box.dispatchEvent(new KeyboardEvent('keyup', { key: 'n', bubbles: true }));
  for (let i = 0; i < 30; i++) {
    await step(o);
    const hit = seen.find((r) => path(r.request) === PEOPLE_URL && (param(r, 'q') ?? '').toLowerCase().includes(words.toLowerCase()));
    if (hit) return hit;
    await tick(100);
  }
  return undefined;
}

function chooseByText(root: ParentNode, label: RegExp, words: RegExp): void {
  const s = field(root, label) as HTMLSelectElement | null;
  if (!s || s.tagName !== 'SELECT') throw new Error(`no select labelled ${label}`);
  const o = [...s.options].find((x) => words.test(text(x)));
  if (!o) throw new Error(`no option ${words} in ${label}`);
  s.value = o.value;
  s.dispatchEvent(new Event('change', { bubbles: true }));
}

describe('scr-rpt-schedule-form recipients search (F1934)', () => {
  it('F1934_SCF_GivenMoreThan50People_WhenOpened_ThenPersonAfterThe50thIsNotListedYet', async () => {
    await open('/reports/schedules/new', table());
    // the premise of the defect: the first answer has 50 people and Zara is not among them
    expect(personControl(theForm(), 'Avery Admin'), 'the first 50 are listed').not.toBeNull();
    expect(personControl(theForm(), 'Zara Quinlan'), 'premise: Zara is the 60th person').toBeNull();
  });

  // Expected red (89d6c1fd): the form has no search box; the people are read once without q.
  it('F1934_SCF_GivenASearchForZara_WhenTyped_ThenReportsPeopleIsAskedWithQAndZaraIsSelectable', async () => {
    const o = await open('/reports/schedules/new', table());
    const asked = await search(o, 'Zara');
    expect(asked, 'GET /reports/people?q=Zara').toBeTruthy();
    expect(personControl(theForm(), 'Zara Quinlan'), 'Zara becomes selectable').not.toBeNull();
  });

  // Expected red (89d6c1fd): no search box, so Zara can never be chosen.
  it('F1934_SCF_GivenAveryChosenThenZaraFound_WhenSaved_ThenRecipientsCarryBoth', async () => {
    const o = await open('/reports/schedules/new', table());
    fill(theForm(), /^Schedule name/, 'Weekly overdue work orders');
    chooseByText(theForm(), /^Report or dashboard/, /^Overdue work orders/);
    chooseByText(theForm(), /^How often/, /Daily/);
    await step(o);
    fill(theForm(), /^Time of day/, '07:00');
    choosePerson(theForm(), 'Avery Admin');
    await step(o);
    await search(o, 'Zara');
    choosePerson(theForm(), 'Zara Quinlan');
    await step(o);

    buttons(theForm(), /^Save schedule$/)[0].click();
    const r = await request(o, SCHEDULES_URL, 'POST');
    const b = r.request.body as Record<string, unknown>;
    expect([...(b['recipients'] as string[])].sort(), 'the already chosen recipient stays chosen').toEqual(['u-me', 'u-zara']);
  });
});
