import { HttpRequest } from '@angular/common/http';
import { TestRequest } from '@angular/common/http/testing';
import { Opened, buttons, field, flushProblem, form, open, param, path, seen, set, settle, step, tick } from './reports-spec-kit';
import { PEOPLE_URL } from './reports-spec-kit-r3';
import { EXEC_URL, execSummary } from './reports-spec-kit-r4';

/**
 * Run 17 Gate 4 round 2 (QA red first; tests only, grounded at aa95b7d5). The executive summary's "Record the send" form (/reports/exec-summary,
 * exec-summary.ts ExecSummaryPage openSend / closeSend; data-ww-form rpt-exec-send-form), its person search (people-search.ts PeopleSearch).
 * OR-4: the pending typed() search (250 ms pause) is cancelled when the form opens (term reset) or closes and when the page is destroyed: no
 *       GET /reports/people?q= fires afterwards (fake timers).
 * OR-5: when the first GET /reports/people fails (HTTP 500), closing and opening the send form again asks the server again.
 */

afterEach(() => { seen.length = 0; vi.useRealTimers(); });

const SEND_FORM = 'rpt-exec-send-form';
const ALL = [{ id: 'u-me', name: 'Avery Admin' }, { id: 'u-zara', name: 'Zara Quinlan' }];
const people = (r: TestRequest) => {
  const q = (param(r, 'q') ?? '').trim().toLowerCase();
  return q ? ALL.filter((p) => p.name.toLowerCase().includes(q)) : ALL;
};

const theForm = () => form(SEND_FORM);

async function openSend(withPeople = true): Promise<Opened> {
  const table: Record<string, unknown> = { [EXEC_URL]: execSummary({ canSend: true }) };
  if (withPeople) table[PEOPLE_URL] = people;
  const o = await open('/reports/exec-summary', table);
  const b = buttons(o.el, /^Record the send$/);
  if (!b.length) throw new Error('no "Record the send" button (canSend)');
  b[0].click();
  if (withPeople) await step(o);
  else await settle(o.h);
  if (!theForm()) throw new Error(`no form ${SEND_FORM}`);
  return o;
}

function searchBox(): HTMLInputElement {
  const f = theForm()!;
  const box = (f.querySelector('input[type="search"]') as HTMLInputElement | null) ?? (field(f, /(search|find)/i) as HTMLInputElement | null);
  if (!box) throw new Error('no person search box in the recipients group');
  return box;
}

const qOf = (r: HttpRequest<unknown>) => (r.params.get('q') ?? new URLSearchParams(r.urlWithParams.split('?')[1] ?? '').get('q') ?? '').trim();
const searches = (o: Opened) => o.http.match((r) => path(r) === PEOPLE_URL && r.method === 'GET' && qOf(r) !== '');
const plainLoads = (o: Opened) => o.http.match((r) => path(r) === PEOPLE_URL && r.method === 'GET' && qOf(r) === '');

async function typedThen(o: Opened, act: () => void): Promise<number> {
  const box = searchBox();
  searches(o).forEach((r) => r.flush([]));
  vi.useFakeTimers();
  try {
    set(box, 'Zara');
    act();
    vi.advanceTimersByTime(1000);
  } finally {
    vi.useRealTimers();
  }
  await tick();
  return searches(o).length;
}

describe('exec summary send form person search, Gate 4 round 2', () => {
  it('OR_4_Control_GivenTyped_WhenNothingElseHappens_ThenOneSearchWithQFires', async () => {
    const o = await openSend();
    expect(await typedThen(o, () => undefined), 'the harness sees the debounced search').toBe(1);
  });

  // Expected red (aa95b7d5): closeSend() leaves the timer.
  it('OR_4_GivenTypedSearchPending_WhenTheFormIsClosed_ThenNoSearchFires', async () => {
    const o = await openSend();
    const n = await typedThen(o, () => buttons(theForm()!, /^Cancel$/)[0].click());
    expect(n, 'no search after the form closed').toBe(0);
  });

  // Expected red (aa95b7d5): openSend resets the term and loads without q; the pending search with the old words still fires.
  it('OR_4_GivenTypedSearchPending_WhenTheFormOpensAndTheTermIsReset_ThenNoSearchFires', async () => {
    const o = await openSend();
    const page = o.h.routeDebugElement!.componentInstance as { openSend(): void };
    const n = await typedThen(o, () => page.openSend());
    expect(n, 'no search with the old words after the form opened again (term reset)').toBe(0);
  });

  // Expected red (aa95b7d5): nothing cancels the timer on destroy.
  it('OR_4_GivenTypedSearchPending_WhenThePageIsDestroyed_ThenNoSearchFires', async () => {
    const o = await openSend();
    const n = await typedThen(o, () => o.h.fixture.destroy());
    expect(n, 'no search after the page was destroyed').toBe(0);
  });

  // Expected red (aa95b7d5): the failed load sets loaded true, so the second open does not ask again.
  it('OR_5_GivenFirstPeopleLoadFails_WhenTheFormIsClosedAndOpenedAgain_ThenPeopleAreLoadedAgain', async () => {
    const o = await openSend(false);
    const first = plainLoads(o);
    expect(first.length, 'premise: opening the send form asks GET /reports/people').toBe(1);
    flushProblem(first[0], 500, 'server_error');
    await settle(o.h);

    buttons(theForm()!, /^Cancel$/)[0].click();
    await settle(o.h);
    buttons(o.h.routeNativeElement as HTMLElement, /^Record the send$/)[0].click();
    await settle(o.h);

    expect(plainLoads(o).length, 'the second open asks the server again after a failed first load').toBe(1);
  });
});
