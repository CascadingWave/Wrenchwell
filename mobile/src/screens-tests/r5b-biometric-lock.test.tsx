// Run 8 R5b MOB-19-AC4 (QA Engineer, tests first, RED; device security, R8-24, D5): biometric unlock through
// expo-local-authentication on the REAL app-lock module. Biometric is optional AFTER a PIN exists, only when the
// platform has it enrolled and the user turned it on; it NEVER bypasses the PIN-failure counter: the online-required
// lockout, the 30 s delay and an ended offline grant all answer BEFORE any platform prompt; a failed/cancelled prompt
// changes no PIN counter, and a success does not reset it. The phone passcode never stands in for the app PIN
// (disableDeviceFallback). The store key is not biometric-bound (D5, keys.test.ts) - nothing here touches the store.
// Pins: r5bContract B4.
import { fn, type BiometricLockModule } from '../testing/r5bContract';

const mockVault = new Map<string, string>();
jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async (k: string) => mockVault.get(k) ?? null),
  setItemAsync: jest.fn(async (k: string, v: string) => { mockVault.set(k, v); }),
  deleteItemAsync: jest.fn(async (k: string) => { mockVault.delete(k); }),
}));

const mockHasHardware = jest.fn(async () => true);
const mockEnrolled = jest.fn(async () => true);
const mockAuthenticate = jest.fn(async (_o?: unknown): Promise<{ success: boolean; error?: string }> => ({ success: true }));
jest.mock('expo-local-authentication', () => ({
  __esModule: true,
  hasHardwareAsync: () => mockHasHardware(),
  isEnrolledAsync: () => mockEnrolled(),
  authenticateAsync: (o?: unknown) => mockAuthenticate(o),
  supportedAuthenticationTypesAsync: async () => [1],
  AuthenticationType: { FINGERPRINT: 1, FACIAL_RECOGNITION: 2, IRIS: 3 },
}));

const mockHasAccess = jest.fn(() => true);
const mockGrant = jest.fn<Promise<{ iat: number; exp: number } | null>, []>(async () => null);
jest.mock('../auth/session', () => ({
  __esModule: true,
  hasAccess: () => mockHasAccess(),
  offlineGrantPayloadAsync: () => mockGrant(),
  onSignedIn: () => undefined,
  onSignedOut: () => undefined,
  client: () => ({ get: async () => ({ kind: 'network', error: 'offline' }) }),
}));

type LockModule = typeof import('../auth/appLock');
const Pin = '482915';
const PinKeys = { failures: 'ww.pin.failures', delayUntil: 'ww.pin.delay_until', onlineRequired: 'ww.pin.online_required' } as const;

let nowMs = Date.parse('2026-11-12T08:00:00Z');

function lockMod(): LockModule & BiometricLockModule {
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const mod = require('../auth/appLock') as LockModule;
  const entry = 'MOB-19-AC4';
  return {
    ...mod,
    canOfferBiometricAsync: fn(mod, 'canOfferBiometricAsync', entry),
    biometricAvailableAsync: fn(mod, 'biometricAvailableAsync', entry),
    setBiometricEnabledAsync: fn(mod, 'setBiometricEnabledAsync', entry),
    unlockWithBiometricAsync: fn(mod, 'unlockWithBiometricAsync', entry),
  };
}

/** PIN enrolled, biometric turned on, and the app LOCKED by 121 s idle (MOB-19-AC2's number). */
async function lockedWithBiometricAsync(): Promise<LockModule & BiometricLockModule> {
  const mod = lockMod();
  expect((await mod.setPinAsync(Pin)).ok).toBe(true);
  await mod.setBiometricEnabledAsync(true);
  mod.appLock().touch();
  nowMs += 121_000;
  mod.appLock().tick();
  expect(mod.appLock().locked()).toBe(true);
  return mod;
}

beforeEach(() => {
  jest.resetModules();
  mockVault.clear();
  mockHasHardware.mockReset().mockResolvedValue(true);
  mockEnrolled.mockReset().mockResolvedValue(true);
  mockAuthenticate.mockReset().mockResolvedValue({ success: true });
  mockHasAccess.mockReset().mockReturnValue(true);
  mockGrant.mockReset().mockResolvedValue(null);
  nowMs = Date.parse('2026-11-12T08:00:00Z');
  jest.spyOn(Date, 'now').mockImplementation(() => nowMs);
});

afterEach(() => { jest.restoreAllMocks(); });

describe('MOB-19-AC4: biometric is offered only when enrolled, turned on, and a PIN exists', () => {
  test('enrolled + turned on + PIN -> available; any one missing -> not available', async () => {
    const mod = lockMod();
    expect(await mod.canOfferBiometricAsync()).toBe(true);
    expect(await mod.biometricAvailableAsync()).toBe(false); // no PIN yet, not turned on
    await mod.setPinAsync(Pin);
    expect(await mod.biometricAvailableAsync()).toBe(false); // PIN, but not turned on
    await mod.setBiometricEnabledAsync(true);
    expect(await mod.biometricAvailableAsync()).toBe(true);

    mockEnrolled.mockResolvedValue(false);
    expect(await mod.canOfferBiometricAsync()).toBe(false);
    expect(await mod.biometricAvailableAsync()).toBe(false);
    mockEnrolled.mockResolvedValue(true);
    mockHasHardware.mockResolvedValue(false);
    expect(await mod.biometricAvailableAsync()).toBe(false);
  });
});

describe('MOB-19-AC4: biometric unlock through the platform prompt', () => {
  test('a successful prompt unlocks the app; the phone passcode is not accepted as a fallback', async () => {
    const mod = await lockedWithBiometricAsync();
    const outcome = await mod.unlockWithBiometricAsync();
    expect(outcome.ok).toBe(true);
    expect(mod.appLock().locked()).toBe(false);
    expect(mockAuthenticate).toHaveBeenCalledTimes(1);
    expect(mockAuthenticate.mock.calls[0][0]).toEqual(expect.objectContaining({ disableDeviceFallback: true }));
  });

  test('a cancelled / failed prompt stays locked, answers biometric_failed and counts NO PIN failure', async () => {
    const mod = await lockedWithBiometricAsync();
    mockAuthenticate.mockResolvedValue({ success: false, error: 'user_cancel' });
    const outcome = await mod.unlockWithBiometricAsync();
    expect(outcome.ok).toBe(false);
    if (!outcome.ok) expect(outcome.reason).toBe('biometric_failed');
    expect(mod.appLock().locked()).toBe(true);
    expect(mockVault.has(PinKeys.failures)).toBe(false);
    expect(mockVault.has(PinKeys.onlineRequired)).toBe(false);
  });

  test('turned off: no platform prompt at all, still locked', async () => {
    const mod = await lockedWithBiometricAsync();
    await mod.setBiometricEnabledAsync(false);
    const outcome = await mod.unlockWithBiometricAsync();
    expect(outcome.ok).toBe(false);
    expect(mockAuthenticate).not.toHaveBeenCalled();
    expect(mod.appLock().locked()).toBe(true);
  });
});

describe('MOB-19-AC4 (negative): biometric never bypasses the PIN-failure counter', () => {
  test('after the failure limit (online sign-in required): locked_out, requireOnline, NO prompt', async () => {
    const mod = await lockedWithBiometricAsync();
    mockVault.set(PinKeys.onlineRequired, '1');
    const outcome = await mod.unlockWithBiometricAsync();
    expect(outcome).toEqual(expect.objectContaining({ ok: false, reason: 'locked_out', requireOnline: true }));
    expect(mockAuthenticate).not.toHaveBeenCalled();
    expect(mod.appLock().locked()).toBe(true);
    expect(mockVault.get(PinKeys.onlineRequired)).toBe('1'); // nothing cleared, nothing wiped (D5)
  });

  test('during the 30 s delay after the third wrong PIN: refused, NO prompt', async () => {
    const mod = await lockedWithBiometricAsync();
    mockVault.set(PinKeys.failures, '3');
    mockVault.set(PinKeys.delayUntil, String(nowMs + 20_000));
    const outcome = await mod.unlockWithBiometricAsync();
    expect(outcome.ok).toBe(false);
    expect(mockAuthenticate).not.toHaveBeenCalled();
    expect(mod.appLock().locked()).toBe(true);
  });

  test('an ended offline grant: grant_expired, requireOnline, NO prompt (MOB-21)', async () => {
    const mod = await lockedWithBiometricAsync();
    mockHasAccess.mockReturnValue(false);
    const iat = Math.floor(Date.parse('2026-11-01T08:00:00Z') / 1000);
    mockGrant.mockResolvedValue({ iat, exp: iat + 48 * 3600 });
    const outcome = await mod.unlockWithBiometricAsync();
    expect(outcome).toEqual(expect.objectContaining({ ok: false, reason: 'grant_expired', requireOnline: true }));
    expect(mockAuthenticate).not.toHaveBeenCalled();
  });

  test('a successful prompt does NOT reset the PIN failure count', async () => {
    const mod = await lockedWithBiometricAsync();
    mockVault.set(PinKeys.failures, '2');
    const outcome = await mod.unlockWithBiometricAsync();
    expect(outcome.ok).toBe(true);
    expect(mockVault.get(PinKeys.failures)).toBe('2');
  });
});
