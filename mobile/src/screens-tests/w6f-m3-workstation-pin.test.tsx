// Run 8 GATE 4 FIX ROUND W6-F (QA Engineer, tests first, RED): K8-109 M3 (CSE MR8-26, proposed Tier 1 - regulated signature).
// On a WORKSTATION the signing PIN of each profile (workstation/index.ts:213-222, used by wo/[id]/sign.tsx:75) accepts any digits
// ("1234", "111111") and has NO limit on wrong guesses: a co-worker can guess the active user's PIN without limit and sign as them.
// REAL: workstation/index createWorkstation (setPinAsync, verifyPinAsync) and auth/unlock (validatePin, the verifier). FAKED: the
// key-value storage (an in-memory map) and the clock (Date.now).
// CONTRACT (for the implementer): the SAME rules as the personal app PIN (MOB-19 / R8-24, auth/unlock validatePin + appLock):
//   - setPinAsync refuses what validatePin refuses (fewer than 6 digits, trivial, repeated, sequential) -> { ok: false };
//   - per PROFILE: from the 3rd wrong guess a 30 s delay in which even the right PIN is refused; at the 5th wrong guess the
//     profile's PIN is locked (the right PIN refused) until that person signs in online again; the counters are kept in the
//     storage (a restart does not reset them); a right PIN before the limit resets them. One profile's failures never lock another.
import { createWorkstation, type KeyValue } from '../workstation';
import { MemoryStore } from '../store/memory';

const U1 = '0193a1b2-0000-7000-8000-0000000006c1';
const U2 = '0193a1b2-0000-7000-8000-0000000006c2';
const Good1 = '482915';
const Good2 = '730518';

function kv(): KeyValue & { map: Map<string, string> } {
  const map = new Map<string, string>();
  return { map, get: async k => map.get(k) ?? null, set: async (k, v) => { map.set(k, v); }, delete: async k => { map.delete(k); } };
}

let nowMs = Date.parse('2026-11-13T08:00:00.000Z');
beforeEach(() => {
  nowMs = Date.parse('2026-11-13T08:00:00.000Z');
  jest.spyOn(Date, 'now').mockImplementation(() => nowMs);
});
afterEach(() => { jest.restoreAllMocks(); });

function station(storage = kv()) {
  return createWorkstation({ openStore: async () => new MemoryStore(), storage, idleMinutes: 5, now: () => nowMs });
}

describe('W6f M3: the workstation signing PIN - strength rule (K8-109 M3)', () => {
  test.each([['1234'], ['123456'], ['111111'], ['654321'], ['12a456']])('setPinAsync refuses %s (the MOB-19 PIN rules)', async pin => {
    expect((await station().setPinAsync(U1, pin)).ok).toBe(false); // RED today for the digit-only weak ones: any digits are accepted
  });

  test('control: a 6-digit non-trivial PIN is accepted and verifies', async () => {
    const ws = station();
    expect((await ws.setPinAsync(U1, Good1)).ok).toBe(true);
    expect(await ws.verifyPinAsync(U1, Good1)).toBe(true);
  });
});

describe('W6f M3: the workstation signing PIN - wrong-guess limit (K8-109 M3, R8-24)', () => {
  test('3 wrong guesses: a 30 s delay in which even the right PIN is refused; after it the right PIN works', async () => {
    const ws = station();
    await ws.setPinAsync(U1, Good1);
    for (let i = 0; i < 3; i++) expect(await ws.verifyPinAsync(U1, '908172')).toBe(false);
    expect(await ws.verifyPinAsync(U1, Good1)).toBe(false); // RED today: no delay - the right PIN is accepted at once
    nowMs += 31_000;
    expect(await ws.verifyPinAsync(U1, Good1)).toBe(true);
  });

  test('5 wrong guesses lock the profile\'s PIN (the right one refused, a restart does not reset it); another profile is untouched', async () => {
    const storage = kv();
    const ws = station(storage);
    await ws.setPinAsync(U1, Good1);
    await ws.setPinAsync(U2, Good2);
    for (let i = 0; i < 5; i++) {
      expect(await ws.verifyPinAsync(U1, '908172')).toBe(false);
      nowMs += 31_000; // past each delay: the guesses are all counted
    }
    expect(await ws.verifyPinAsync(U1, Good1)).toBe(false); // RED today: unlimited guesses - the right PIN still signs
    nowMs += 3_600_000;
    expect(await station(storage).verifyPinAsync(U1, Good1)).toBe(false); // a restart (new instance, same storage) keeps the lock
    expect(await ws.verifyPinAsync(U2, Good2)).toBe(true); // one profile's failures never lock another
  });
});
