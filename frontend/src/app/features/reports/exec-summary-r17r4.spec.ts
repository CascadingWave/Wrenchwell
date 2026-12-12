import { TestRequest } from '@angular/common/http/testing';
import { Opened, buttons, field, form, open, param, path, request, seen, set, step, text, tick } from './reports-spec-kit';
import { PEOPLE_URL } from './reports-spec-kit-r3';
import { EXEC_URL, execSummary } from './reports-spec-kit-r4';

/**
 * Run 17 R4, F1934 (product defect found by the R1 shuffle; register docs/requirements/run17-decision-register.md; QA red first, tests only,
 * grounded at 89d6c1fd). The executive summary's "Record the send" form (/reports/exec-summary, exec-summary.ts openSend; data-ww-form
 * rpt-exec-send-form) loads its recipients once from GET /reports/people WITHOUT a search term, which the server answers with at most 50 active
 * people by name: everyone after the 50th can never receive the summary.
 * CONTRACT: the send form's recipients group offers a person search (an input of type search, or a text input labelled Search/Find, inside the
 * form); typing a name calls GET /reports/people?q=<name> and the matching person becomes selectable even when not among the first 50; people
 * already chosen stay chosen (POST /reports/exec-summary/send recipientIds carries both).
 * The people fixture: 60 people; without q the server answers the first 50 by name; with q, the matches (case-insensitive contains), at most 50.
 */

afterEach(() => { seen.length = 0; vi.restoreAllMocks(); });

const SEND_URL = '/api/v1/reports/exec-summary/send';
const SEND_FORM = 'rpt-exec-send-form';

const ALL = [
  { id: 'u-me', name: 'Avery Admin' },
  ...Array.from({ length: 58 }, (_, i) => ({ id: `u-m${i}`, name: `Member ${String(i).padStart(2, '0')} Okafor` })),
  { id: 'u-zara', name: 'Zara Quinlan' },
];
const people = (r: TestRequest) => {
  const q = (param(r, 'q') ?? '').trim().toLowerCase();
  return (q ? ALL.filter((p) => p.name.toLowerCase().includes(q)) : ALL).slice(0, 50);
};

const theForm = () => form(SEND_FORM)!;

async function openSend(): Promise<Opened> {
  const o = await open('/reports/exec-summary', { [EXEC_URL]: execSummary({ canSend: true }), [PEOPLE_URL]: people });
  const b = buttons(o.el, /^Record the send$/);
  if (!b.length) throw new Error('no "Record the send" button (canSend)');
  b[0].click();
  await step(o);
  if (!form(SEND_FORM)) throw new Error(`no form ${SEND_FORM}`);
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

describe('scr-rpt-exec-summary send recipients search (F1934)', () => {
  it('F1934_EX_GivenMoreThan50People_WhenTheSendFormOpens_ThenPersonAfterThe50thIsNotListedYet', async () => {
    await openSend();
    expect(personControl(theForm(), 'Avery Admin'), 'the first 50 are listed').not.toBeNull();
    expect(personControl(theForm(), 'Zara Quinlan'), 'premise: Zara is the 60th person').toBeNull();
  });

  // Expected red (89d6c1fd): no search box; the people are read once without q.
  it('F1934_EX_GivenASearchForZara_WhenTyped_ThenReportsPeopleIsAskedWithQAndZaraIsSelectable', async () => {
    const o = await openSend();
    const asked = await search(o, 'Zara');
    expect(asked, 'GET /reports/people?q=Zara').toBeTruthy();
    expect(personControl(theForm(), 'Zara Quinlan'), 'Zara becomes selectable').not.toBeNull();
  });

  // Expected red (89d6c1fd): no search box, so Zara can never receive the summary.
  it('F1934_EX_GivenAveryChosenThenZaraFound_WhenSent_ThenRecipientIdsCarryBoth', async () => {
    const o = await openSend();
    choosePerson(theForm(), 'Avery Admin');
    await step(o);
    await search(o, 'Zara');
    choosePerson(theForm(), 'Zara Quinlan');
    await step(o);

    buttons(theForm(), /^Record the send$/)[0].click();
    const r = await request(o, SEND_URL, 'POST');
    const b = r.request.body as Record<string, unknown>;
    expect([...(b['recipientIds'] as string[])].sort(), 'the already chosen recipient stays chosen').toEqual(['u-me', 'u-zara']);
  });
});
