import { signal } from '@angular/core';
import type { Api } from '../../core/api';
import { PeopleSearch } from './people-search';

/**
 * Run 17 Gate 4 round 2 (QA red first; tests only, grounded at aa95b7d5). PeopleSearch (people-search.ts), the class itself.
 * OR-5: load() sets `loaded` only when the server answered; a failed load (an HTTP error, ApiError) leaves loaded false so the next open loads again.
 * The debounce of typed() (OR-4) is tested through the pages that own the picker (alerts-r17g4, exec-summary-r17g4): the cancel points (reset,
 * form open or close, destroy) belong to them; here only the control that the debounce asks once after its pause.
 */

afterEach(() => { vi.useRealTimers(); });

type Get = (path: string, query?: Record<string, unknown>) => Promise<unknown>;

function fakeApi(get: Get): { api: Api; calls: { path: string; q: unknown }[] } {
  const calls: { path: string; q: unknown }[] = [];
  const api = { get: (path: string, query?: Record<string, unknown>) => { calls.push({ path, q: query?.['q'] }); return get(path, query); } } as unknown as Api;
  return { api, calls };
}

const httpError = () => Object.assign(new Error('Http failure response: 500 Server Error'), { status: 500 });

describe('PeopleSearch (Run 17 Gate 4 round 2)', () => {
  // Expected red (aa95b7d5): the catch answers an empty list and sets loaded true.
  it('OR_5_GivenFirstLoadFails_WhenLoaded_ThenLoadedStaysFalse', async () => {
    const { api } = fakeApi(() => Promise.reject(httpError()));
    const pick = new PeopleSearch(api, signal(new Set<string>()));

    await pick.load();

    expect(pick.loaded(), 'a failed load is not "loaded" (the next open must load again)').toBe(false);
  });

  it('OR_5_GivenFirstLoadFailsThenSecondAnswers_WhenLoadedAgain_ThenLoadedAndListed', async () => {
    let fail = true;
    const { api, calls } = fakeApi(() => (fail ? Promise.reject(httpError()) : Promise.resolve([{ id: 'u-zara', name: 'Zara Quinlan' }])));
    const pick = new PeopleSearch(api, signal(new Set<string>()));
    await pick.load();
    fail = false;

    await pick.load();

    expect(calls.length).toBe(2);
    expect(pick.loaded()).toBe(true);
    expect(pick.shown().map((p) => p.name)).toEqual(['Zara Quinlan']);
  });

  it('OR_4_Control_GivenTyped_WhenThePauseEnds_ThenOneSearchWithTheWords', async () => {
    vi.useFakeTimers();
    const { api, calls } = fakeApi(() => Promise.resolve([]));
    const pick = new PeopleSearch(api, signal(new Set<string>()));

    pick.typed('Za');
    pick.typed('Zara');
    vi.advanceTimersByTime(1000);

    expect(calls.map((c) => c.q)).toEqual(['Zara']);
  });
});

/**
 * Run 17 Gate 4 self-close review round 2 (QA red first; tests only, grounded at db1888f8): CR2-3, PeopleSearch.
 * (a) a failed load after an earlier success sets loaded false (the list shown is no longer the server's answer, so the next open must ask again);
 * (b) cancel() while a typed search is pending marks the list stale (loaded false), so the next open reloads instead of showing the old answer.
 */
describe('PeopleSearch (Run 17 Gate 4 self-close round 2, CR2-3)', () => {
  // Expected red (db1888f8): the catch only empties the answer; loaded stays true from the first success.
  it('CR2_3a_GivenEarlierSuccess_WhenALaterLoadFails_ThenLoadedFalse', async () => {
    let fail = false;
    const { api } = fakeApi(() => (fail ? Promise.reject(httpError()) : Promise.resolve([{ id: 'u-zara', name: 'Zara Quinlan' }])));
    const pick = new PeopleSearch(api, signal(new Set<string>()));
    await pick.load();
    expect(pick.loaded(), 'setup: the first load answered').toBe(true);
    fail = true;

    await pick.load('Za');

    expect(pick.loaded(), 'a failed load after a success is not "loaded" (the next open must load again)').toBe(false);
    expect(pick.shown()).toEqual([]);
  });

  // Expected red (db1888f8): cancel() clears the timer and bumps seq but leaves loaded true, so the next open keeps the stale answer.
  it('CR2_3b_GivenTypedSearchPending_WhenCancelled_ThenLoadedFalseAndNoSearchSent', async () => {
    vi.useFakeTimers();
    const { api, calls } = fakeApi(() => Promise.resolve([{ id: 'u-zara', name: 'Zara Quinlan' }]));
    const pick = new PeopleSearch(api, signal(new Set<string>()));
    await pick.load();
    expect(pick.loaded(), 'setup: the first load answered').toBe(true);

    pick.typed('Ben');
    pick.cancel();
    vi.advanceTimersByTime(1000);

    expect(calls.map((c) => c.q), 'the pending search is dropped').toEqual(['']);
    expect(pick.loaded(), 'a cancelled pending search leaves the list stale (the next open reloads)').toBe(false);
  });
});
