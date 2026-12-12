// Run 8 R2 review fix round 3 (QA Engineer, tests-first, RED): verify_48f3a92.md findings 1, 2, 5 - the app-lock
// outcomes the Developer fixed for this round. Contracts encoded here (names FIXED by the Developer):
//   - unlockWithPinAsync with NO stored verifier answers { ok: false, reason: 'no_pin_set' } (finding 1).
//   - during the 30 s delay, and after the failure limit, the outcome comes BEFORE any verifyPin: the delay answers
//     reason 'wrong_pin' with delayUntilMs; the limit answers reason 'locked_out' with requireOnline: true (finding 2).
//   - the failure counters / delay / lockout are PERSISTED via expo-secure-store keys (prefix 'ww.pin.');
//     applyLockSettings never clears them; session's onSignedIn clears them (finding 2).
//   - src/auth/serverClock.ts (NEW, no imports) exports note(unixSec) and lastSec(); the grant check reads it, so a
//     rolled-back device clock stays expired (finding 5).
// No PIN failure ever wipes anything (D5) - nothing here touches the store.

const mockVault = new Map<string, string>(); // OUTSIDE the factory so it survives jest.resetModules (a "restart")

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async (k: string) => mockVault.get(k) ?? null),
  setItemAsync: jest.fn(async (k: string, v: string) => { mockVault.set(k, v); }),
  deleteItemAsync: jest.fn(async (k: string) => { mockVault.delete(k); }),
}));

const mockHasAccess = jest.fn(() => true);
const mockGrant = jest.fn<Promise<{ iat: number; exp: number } | null>, []>(async () => null);
const mockSignedInCbs: Array<() => unknown> = [];
const mockSignedOutCbs: Array<() => unknown> = [];
jest.mock('../session', () => ({
  __esModule: true,
  hasAccess: () => mockHasAccess(),
  offlineGrantPayloadAsync: () => mockGrant(),
  // review fix 3 contract: session.ts exports onSignedIn/onSignedOut; appLock clears its counters on signed-in
  onSignedIn: (cb: () => unknown) => { mockSignedInCbs.push(cb); },
  onSignedOut: (cb: () => unknown) => { mockSignedOutCbs.push(cb); },
}));

const mockVerifyPin = jest.fn();
jest.mock('../unlock', () => {
  const actual = jest.requireActual('../unlock') as typeof import('../unlock');
  return { __esModule: true, ...actual, verifyPin: (...a: Parameters<typeof actual.verifyPin>) => mockVerifyPin(...a) };
});

import { load } from '../../testing/r2Contract';

type LockModule = typeof import('../appLock');
type ServerClockModule = { note(unixSec: number): void; lastSec(): number };

const Pin = '482915';
const Wrong = '915482';

function lockMod(): LockModule {
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  return require('../appLock') as LockModule;
}

let nowMs = Date.parse('2026-11-12T08:00:00Z');

beforeEach(() => {
  jest.resetModules();
  mockVault.clear();
  mockSignedInCbs.length = 0;
  mockSignedOutCbs.length = 0;
  mockHasAccess.mockReset().mockReturnValue(true);
  mockGrant.mockReset().mockResolvedValue(null);
  mockVerifyPin.mockReset().mockImplementation((pin: string, verifier: string) =>
    (jest.requireActual('../unlock') as typeof import('../unlock')).verifyPin(pin, verifier));
  nowMs = Date.parse('2026-11-12T08:00:00Z');
  jest.spyOn(Date, 'now').mockImplementation(() => nowMs);
});

afterEach(() => { (Date.now as jest.Mock).mockRestore?.(); jest.restoreAllMocks(); });

async function flushAsync(): Promise<void> { await Promise.resolve(); await Promise.resolve(); await Promise.resolve(); }

describe('F48-1: no PIN enrolled means NO unlock (reason no_pin_set)', () => {
  test('a missing verifier answers { ok: false, reason: "no_pin_set" } for any PIN, including empty', async () => {
    const mod = lockMod();
    const outcome = await mod.unlockWithPinAsync('');
    expect(outcome.ok).toBe(false); // RED today: a null verifier calls pinOk() and answers ok for ANY input
    if (!outcome.ok) expect(outcome.reason).toBe('no_pin_set');
    const any = await mod.unlockWithPinAsync('123456');
    expect(any.ok).toBe(false);
  });
});

describe('F48-2: the delay and the lockout are ENFORCED before any PIN check, and they persist', () => {
  async function threeFailuresAsync(mod: LockModule): Promise<void> {
    await mod.setPinAsync(Pin);
    for (let i = 0; i < 3; i++) await mod.unlockWithPinAsync(Wrong);
  }

  test('during the 30 s delay even the CORRECT PIN is refused WITHOUT calling verifyPin', async () => {
    const mod = lockMod();
    await threeFailuresAsync(mod);
    mockVerifyPin.mockClear();
    const outcome = await mod.unlockWithPinAsync(Pin); // still inside the 30 s window
    expect(outcome.ok).toBe(false); // RED today: verifyPin runs first and the correct PIN sails through
    if (!outcome.ok && outcome.reason !== 'grant_expired') {
      expect(outcome.reason).toBe('wrong_pin');
      expect(outcome.delayUntilMs).toBeDefined();
    }

    expect(mockVerifyPin).not.toHaveBeenCalled(); // the refusal comes BEFORE the check (no timing oracle)
  });

  test('after the failure limit the outcome is locked_out / requireOnline BEFORE any verifyPin', async () => {
    const mod = lockMod();
    await threeFailuresAsync(mod);
    nowMs += 31_000; await mod.unlockWithPinAsync(Wrong); // 4th
    nowMs += 31_000;
    const fifth = await mod.unlockWithPinAsync(Wrong); // 5th: the PIN path ends (MOB-19-AC3)
    expect(fifth.ok).toBe(false);
    if (!fifth.ok) expect(fifth.requireOnline).toBe(true);

    nowMs += 31_000; // any delay has passed: only the lockout can refuse now
    mockVerifyPin.mockClear();
    const after = await mod.unlockWithPinAsync(Pin);
    expect(after.ok).toBe(false); // RED today: the counter lives in createLock's closure and verifyPin runs first
    if (!after.ok) {
      expect(after.reason).toBe('locked_out');
      expect(after.requireOnline).toBe(true);
    }

    expect(mockVerifyPin).not.toHaveBeenCalled();
  });

  test('the counters are persisted under ww.pin.* and survive an app restart (module reset)', async () => {
    const mod = lockMod();
    await threeFailuresAsync(mod);
    nowMs += 31_000; await mod.unlockWithPinAsync(Wrong);
    nowMs += 31_000; await mod.unlockWithPinAsync(Wrong); // limit reached
    // RED today: nothing but the verifier is ever written to the secure store
    expect([...mockVault.keys()].some(k => k.startsWith('ww.pin.') && k !== 'ww.pin.verifier')).toBe(true);

    jest.resetModules(); // the "restart": module state gone, the vault (keystore) stays
    nowMs += 31_000;
    const fresh = lockMod();
    const outcome = await fresh.unlockWithPinAsync(Pin);
    expect(outcome.ok).toBe(false); // RED today: a restart resets the closure counter and the correct PIN opens
    if (!outcome.ok) expect(outcome.requireOnline).toBe(true);
  });

  test('applyLockSettings NEVER clears the counters (the config fetch is not a bypass)', async () => {
    const mod = lockMod();
    await threeFailuresAsync(mod); // delay active
    mod.applyLockSettings({ autoLockSeconds: 300 });
    const outcome = await mod.unlockWithPinAsync(Pin); // still inside the 30 s window
    expect(outcome.ok).toBe(false); // RED today: applyLockSettings sets lock = null and the delay evaporates
  });

  test('a successful ONLINE sign-in (session onSignedIn) clears the counters', async () => {
    const mod = lockMod();
    await threeFailuresAsync(mod);
    nowMs += 31_000; await mod.unlockWithPinAsync(Wrong);
    nowMs += 31_000; await mod.unlockWithPinAsync(Wrong); // locked out
    expect(mockSignedInCbs.length).toBeGreaterThan(0); // RED today: appLock never subscribes to the session
    for (const cb of mockSignedInCbs) await cb();
    await flushAsync();
    nowMs += 31_000;
    const outcome = await mod.unlockWithPinAsync(Pin);
    expect(outcome.ok).toBe(true); // the online sign-in is the ONLY reset (MOB-19-AC3)
  });
});

describe('F48-5: the grant check reads the shared server clock (serverClock.ts)', () => {
  const hour = 3600;
  const iat = Math.floor(Date.parse('2026-11-10T08:00:00Z') / 1000);

  test('serverClock: note() advances lastSec monotonically (never backwards)', () => {
    const clock = load<ServerClockModule>('../auth/serverClock', 'review fix 3, verify_48f3a92 #5');
    expect(clock.lastSec()).toBe(0);
    clock.note(100);
    expect(clock.lastSec()).toBe(100);
    clock.note(50);
    expect(clock.lastSec()).toBe(100); // a rolled-back answer never shrinks the bound
  });

  test('a device clock rolled back cannot revive an ended grant: unlock answers grant_expired', async () => {
    const clock = load<ServerClockModule>('../auth/serverClock', 'review fix 3, verify_48f3a92 #5');
    clock.note(iat + 50 * hour); // the server was last seen PAST the 48 h period
    mockHasAccess.mockReturnValue(false);
    mockGrant.mockResolvedValue({ iat, exp: iat + 48 * hour });
    nowMs = (iat + 1 * hour) * 1000; // the device clock was rolled back to one hour after issue
    const mod = lockMod();
    await mod.setPinAsync(Pin);
    const outcome = await mod.unlockWithPinAsync(Pin);
    expect(outcome.ok).toBe(false); // RED today: appLock's own lastServerSec is 0 (noteServerTime is never called)
    if (!outcome.ok) expect(outcome.reason).toBe('grant_expired');
  });

  test('applyLockSettings offlinePeriodHours is honoured: a 72 h config is valid at 71 h', async () => {
    mockHasAccess.mockReturnValue(false);
    mockGrant.mockResolvedValue({ iat, exp: iat + 72 * hour });
    nowMs = (iat + 71 * hour) * 1000;
    const mod = lockMod();
    mod.applyLockSettings({ offlinePeriodHours: 72 });
    await mod.setPinAsync(Pin);
    const outcome = await mod.unlockWithPinAsync(Pin);
    expect(outcome.ok).toBe(true);
  });
});
