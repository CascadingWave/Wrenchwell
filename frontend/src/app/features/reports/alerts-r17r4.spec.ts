import { TestRequest } from '@angular/common/http/testing';
import { KPIS_URL, Opened, buttons, choose, controls, field, fill, form, kpiList, open, param, path, request, seen, set, step, text, tick } from './reports-spec-kit';
import { ACCESS_ADMIN, ALERTS_URL, ALERT_EDITOR_PERMS, FORM_KEYS_R3, PEOPLE_URL, USERS, USERS_URL, alertList } from './reports-spec-kit-r3';

/**
 * Run 17 R4, F1934 (product defect found by the R1 shuffle; register docs/requirements/run17-decision-register.md; QA red first, tests only,
 * grounded at 89d6c1fd). scr-kpi-alerts (/reports/alerts, alerts.ts KpiAlertsPage) loads the "Who is told" people once from GET /reports/people
 * WITHOUT a search term (loadPeople), which the server answers with at most 50 active people by name: everyone after the 50th can never be told.
 * CONTRACT: the recipients group of the alert rule form offers a person search (an input of type search, or a text input labelled Search/Find,
 * inside the form); typing a name calls GET /reports/people?q=<name> and the matching person becomes selectable even when not among the first
 * 50; people already chosen stay chosen (the POST body carries both).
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

const table = () => ({ [ALERTS_URL]: alertList(), [KPIS_URL]: kpiList(), [USERS_URL]: USERS, [PEOPLE_URL]: people });
const theForm = () => form(FORM_KEYS_R3.alert)!;

async function newRule(): Promise<Opened> {
  const o = await open('/reports/alerts', table(), ALERT_EDITOR_PERMS, ACCESS_ADMIN);
  controls(o.el, /^New alert rule$/)[0].click();
  await step(o);
  if (!form(FORM_KEYS_R3.alert)) throw new Error('no form kpi-alert-form');
  return o;
}

function searchBox(f: HTMLFormElement): HTMLInputElement | null {
  const typed = f.querySelector('input[type="search"]') as HTMLInputElement | null;
  if (typed) return typed;
  const c = field(f, /(search|find)/i);
  return c && c.tagName === 'INPUT' && ['text', 'search', ''].includes((c as HTMLInputElement).type) ? (c as HTMLInputElement) : null;
}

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

describe('scr-kpi-alerts recipients search (F1934)', () => {
  it('F1934_AL_GivenMoreThan50People_WhenTheFormOpens_ThenPersonAfterThe50thIsNotListedYet', async () => {
    await newRule();
    expect(personControl(theForm(), 'Avery Admin'), 'the first 50 are listed').not.toBeNull();
    expect(personControl(theForm(), 'Zara Quinlan'), 'premise: Zara is the 60th person').toBeNull();
  });

  // Expected red (89d6c1fd): no search box; the people are read once without q.
  it('F1934_AL_GivenASearchForZara_WhenTyped_ThenReportsPeopleIsAskedWithQAndZaraIsSelectable', async () => {
    const o = await newRule();
    const asked = await search(o, 'Zara');
    expect(asked, 'GET /reports/people?q=Zara').toBeTruthy();
    expect(personControl(theForm(), 'Zara Quinlan'), 'Zara becomes selectable').not.toBeNull();
  });

  // Expected red (89d6c1fd): no search box, so Zara can never be told.
  it('F1934_AL_GivenAveryChosenThenZaraFound_WhenSaved_ThenRecipientsCarryBoth', async () => {
    const o = await newRule();
    fill(theForm(), /^(Name|Rule name)/, 'Overdue above 30 at Northgate');
    choose(theForm(), /^KPI/, 'wo.overdue_count', /Overdue work orders/);
    choose(theForm(), /^Site/, 's1', /Northgate Plant/);
    choose(theForm(), /^Condition/, 'above', /above/i);
    await step(o);
    fill(theForm(), /^Threshold/, '30');
    const cd = field(theForm(), /^Cooldown/);
    if (cd) set(cd, cd.tagName === 'SELECT' ? ((cd as HTMLSelectElement).options[0]?.value ?? '24') : '24');
    choosePerson(theForm(), 'Avery Admin');
    await step(o);
    await search(o, 'Zara');
    choosePerson(theForm(), 'Zara Quinlan');
    await step(o);

    buttons(theForm(), /^Save rule$/)[0].click();
    const r = await request(o, ALERTS_URL, 'POST');
    const b = r.request.body as Record<string, unknown>;
    expect([...(b['recipients'] as string[])].sort(), 'the already chosen recipient stays chosen').toEqual(['u-me', 'u-zara']);
  });
});
