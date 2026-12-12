// Run 8 R2 domain rules on the device (QA Engineer, tests first, RED until src/domain exists): MOB-08-R8 provisional
// labels (R8-19), MOB-10 late-entry prompt (R8-23), MOB-06 download-more and eviction (D27, R8-22), MOB-25-R8 drafts
// (R8-26). Contract assumption M7 in src/testing/r2Contract.ts. Red reason today:
// "not implemented: ../domain arrives in R2 (MOB-08-R8)".
import { MemoryStore } from '../../store/memory';
import { SeededRandom } from '../../../__fault__/harness';
import { load, type DomainModule } from '../../testing/r2Contract';

const D = () => load<DomainModule>('../domain', 'MOB-08-R8');

describe('MOB-08-R8 provisional label (R8-19)', () => {
  test('the alphabet has no 0, O, 1 or I and a code is 4 characters from it', () => {
    const { ProvisionalAlphabet, provisionalCode } = D();
    for (const ch of ['0', 'O', '1', 'I']) expect(ProvisionalAlphabet).not.toContain(ch);
    const rng = new SeededRandom(7731);
    for (let i = 0; i < 200; i++) {
      const code = provisionalCode(() => rng.next());
      expect(code).toMatch(new RegExp(`^[${ProvisionalAlphabet}]{4}$`));
    }
  });

  test('MOB-08-R8-AC1: the draft label reads "Draft A7F3 (number assigned when sent)"', () => {
    expect(D().draftLabel('A7F3')).toBe('Draft A7F3 (number assigned when sent)');
  });
});

describe('MOB-10 late-entry prompt (R8-23)', () => {
  const now = Date.parse('2026-11-12T12:00:00Z');

  test('MOB-10-AC1: with a 60 min margin an entry 3 h earlier needs a reason; 59 min earlier does not', () => {
    const { needsLateReason } = D();
    expect(needsLateReason(now - 3 * 3_600_000, now, 60)).toBe(true);
    expect(needsLateReason(now - 59 * 60_000, now, 60)).toBe(false);
  });

  test('R8-23: before the margin is downloaded, a difference over 5 minutes asks (more prompting, never less)', () => {
    const { needsLateReason } = D();
    expect(needsLateReason(now - 6 * 60_000, now, undefined)).toBe(true);
    expect(needsLateReason(now - 4 * 60_000, now, undefined)).toBe(false);
  });
});

describe('MOB-06 download more and eviction (D27, R8-22)', () => {
  // note: the entry's "needs 60 MB" for 7 days would fit only 2 days in 20 MB; the AC's observable "4 of 7 days" is
  // pinned here with 5 MB a day (35 MB for 7 days) - a spec-accuracy note for the Developer
  test('MOB-06-AC3: 480 of 500 MB used, 7 more days at 5 MB a day: what fits is added and the limit is stated', () => {
    const r = D().planDownloadMore({ usedMb: 480, limitMb: 500, mbPerDay: 5, days: 7 });
    expect(r.daysAdded).toBe(4);
    expect(r.message).toBe('Limit reached: 4 of 7 days added');
  });

  test('within the limit all days are added and no limit message is shown', () => {
    expect(D().planDownloadMore({ usedMb: 100, limitMb: 500, mbPerDay: 10, days: 7 })).toEqual({ daysAdded: 7 });
  });

  test('MOB-06-AC4: eviction removes only cached downloads, least recently used first; queue, ledger and unsent photos stay', () => {
    const plan = D().evictionPlan([
      { key: 'photo-1', kind: 'unsent_photo', lastUsedMs: 1, mb: 2 },
      { key: 'queue', kind: 'queue', lastUsedMs: 1, mb: 1 },
      { key: 'ledger', kind: 'ledger', lastUsedMs: 1, mb: 1 },
      { key: 'doc-old', kind: 'cached', lastUsedMs: 10, mb: 30 },
      { key: 'doc-new', kind: 'cached', lastUsedMs: 99, mb: 30 },
      { key: 'doc-mid', kind: 'cached', lastUsedMs: 50, mb: 30 },
    ], 40);
    expect(plan).toEqual(['doc-old', 'doc-mid']);
  });

  test('when the cache alone cannot free enough, only cached items are listed - never an entry', () => {
    const plan = D().evictionPlan([{ key: 'photo', kind: 'unsent_photo', lastUsedMs: 1, mb: 100 }, { key: 'c', kind: 'cached', lastUsedMs: 1, mb: 1 }], 50);
    expect(plan).toEqual(['c']);
  });
});

describe('MOB-25-R8 drafts (R8-26)', () => {
  beforeEach(() => jest.useFakeTimers());
  afterEach(() => jest.useRealTimers());

  test('MOB-25-R8-AC1: a 140-character half-typed note survives a "kill" (a new draft store on the same local store)', async () => {
    const store = new MemoryStore();
    await store.open([]);
    const note = 'n'.repeat(140);
    const drafts = D().createDraftStore({ store, debounceMs: 500 });
    drafts.set('wo-1/notes', { text: note });
    await jest.advanceTimersByTimeAsync(500);
    const reopened = D().createDraftStore({ store, debounceMs: 500 });
    expect(await reopened.get('wo-1/notes')).toEqual({ text: note });
  });

  test('saves are debounced: three changes inside 500 ms write once, with the last value', async () => {
    const store = new MemoryStore();
    await store.open([]);
    const puts = jest.spyOn(store, 'put');
    const drafts = D().createDraftStore({ store, debounceMs: 500 });
    drafts.set('k', 'a');
    drafts.set('k', 'ab');
    drafts.set('k', 'abc');
    await jest.advanceTimersByTimeAsync(499);
    expect(puts).not.toHaveBeenCalled();
    await jest.advanceTimersByTimeAsync(2);
    expect(puts).toHaveBeenCalledTimes(1);
    expect(await drafts.get('k')).toBe('abc');
  });
});
