import { HttpRequest } from '@angular/common/http';
import { TestRequest } from '@angular/common/http/testing';
import { KPIS_URL, Opened, buttons, controls, field, flushProblem, form, kpiList, open, param, path, seen, set, settle, step, tick } from './reports-spec-kit';
import { ACCESS_ADMIN, ALERTS_URL, ALERT_EDITOR_PERMS, FORM_KEYS_R3, PEOPLE_URL, USERS, USERS_URL, alertList } from './reports-spec-kit-r3';

/**
 * Run 17 Gate 4 round 2 (QA red first; tests only, grounded at aa95b7d5). scr-kpi-alerts (/reports/alerts, alerts.ts KpiAlertsPage), the "Who is
 * told" person search (people-search.ts PeopleSearch).
 * OR-4: a typed search waits SEARCH_PAUSE_MS (250 ms) before GET /reports/people?q=; that pending search is cancelled when the term is reset,
 *       when the form opens or closes and when the page is destroyed: no search with q fires afterwards (fake timers).
 * OR-5: PeopleSearch.load sets loaded only on success: when the first GET /reports/people fails (HTTP 500), closing and opening the form again
 *       asks the server again (today the page reads loaded true and never asks again).
 */

afterEach(() => { seen.length = 0; vi.useRealTimers(); });

const ALL = [{ id: 'u-me', name: 'Avery Admin' }, { id: 'u-zara', name: 'Zara Quinlan' }];
const people = (r: TestRequest) => {
  const q = (param(r, 'q') ?? '').trim().toLowerCase();
  return q ? ALL.filter((p) => p.name.toLowerCase().includes(q)) : ALL;
};

const theForm = () => form(FORM_KEYS_R3.alert);

async function newRule(withPeople = true): Promise<Opened> {
  const table: Record<string, unknown> = { [ALERTS_URL]: alertList(), [KPIS_URL]: kpiList(), [USERS_URL]: USERS };
  if (withPeople) table[PEOPLE_URL] = people;
  const o = await open('/reports/alerts', table, ALERT_EDITOR_PERMS, ACCESS_ADMIN);
  controls(o.el, /^New alert rule$/)[0].click();
  if (withPeople) await step(o);
  else await settle(o.h);
  if (!theForm()) throw new Error('no form kpi-alert-form');
  return o;
}

function searchBox(): HTMLInputElement {
  const f = theForm()!;
  const box = (f.querySelector('input[type="search"]') as HTMLInputElement | null) ?? (field(f, /(search|find)/i) as HTMLInputElement | null);
  if (!box) throw new Error('no person search box in the recipients group');
  return box;
}

/** The q of a request (its params, else its URL). */
const qOf = (r: HttpRequest<unknown>) => (r.params.get('q') ?? new URLSearchParams(r.urlWithParams.split('?')[1] ?? '').get('q') ?? '').trim();
/** GET /reports/people requests with a non-empty q that are still unanswered (taken from the controller's open list). */
const searches = (o: Opened) => o.http.match((r) => path(r) === PEOPLE_URL && r.method === 'GET' && qOf(r) !== '');
/** GET /reports/people requests without q (a plain load), taken from the open list. */
const plainLoads = (o: Opened) => o.http.match((r) => path(r) === PEOPLE_URL && r.method === 'GET' && qOf(r) === '');

/** Types words into the search box with fake timers on, runs <act>, lets 1 s pass and answers the number of searches with q that fired. */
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

describe('scr-kpi-alerts person search, Gate 4 round 2', () => {
  it('OR_4_Control_GivenTyped_WhenNothingElseHappens_ThenOneSearchWithQFires', async () => {
    const o = await newRule();
    expect(await typedThen(o, () => undefined), 'the harness sees the debounced search').toBe(1);
  });

  // Expected red (aa95b7d5): cancel() closes the form but leaves the timer; the search with q fires 250 ms later.
  it('OR_4_GivenTypedSearchPending_WhenTheFormIsClosed_ThenNoSearchFires', async () => {
    const o = await newRule();
    const n = await typedThen(o, () => buttons(theForm()!, /^Cancel$/)[0].click());
    expect(n, 'no search after the form closed').toBe(0);
  });

  // Expected red (aa95b7d5): openForm resets the term and loads without q, but the pending search with the old words still fires.
  it('OR_4_GivenTypedSearchPending_WhenTheFormOpensAndTheTermIsReset_ThenNoSearchFires', async () => {
    const o = await newRule();
    const page = o.h.routeDebugElement!.componentInstance as { openForm(r: null): void };
    const n = await typedThen(o, () => page.openForm(null));
    expect(n, 'no search with the old words after the form opened again (term reset)').toBe(0);
  });

  // Expected red (aa95b7d5): nothing cancels the timer on destroy.
  it('OR_4_GivenTypedSearchPending_WhenThePageIsDestroyed_ThenNoSearchFires', async () => {
    const o = await newRule();
    const n = await typedThen(o, () => o.h.fixture.destroy());
    expect(n, 'no search after the page was destroyed').toBe(0);
  });

  // Expected red (aa95b7d5): the failed load sets loaded true, so the second open does not ask again.
  it('OR_5_GivenFirstPeopleLoadFails_WhenTheFormIsClosedAndOpenedAgain_ThenPeopleAreLoadedAgain', async () => {
    const o = await newRule(false);
    const first = plainLoads(o);
    expect(first.length, 'premise: opening the form asks GET /reports/people').toBe(1);
    flushProblem(first[0], 500, 'server_error');
    await settle(o.h);

    buttons(theForm()!, /^Cancel$/)[0].click();
    await settle(o.h);
    controls(o.h.routeNativeElement as HTMLElement, /^New alert rule$/)[0].click();
    await settle(o.h);

    expect(plainLoads(o).length, 'the second open asks the server again after a failed first load').toBe(1);
  });
});
