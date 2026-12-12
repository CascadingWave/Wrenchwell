// Run 8 R2 MOB-19 / MOB-21 (MS2, R8-24, R8-25) as hardened by review fix round 3 (verify_48f3a92 #1/#2/#5): the ONE
// app-lock state of the running app. The PIN gates the APP, never the store key (D5): no failure count ever wipes
// anything. ENFORCED here, not advisory: a missing verifier refuses (no_pin_set - enrolment is a real step), the
// 30 s delay and the online-required lockout answer BEFORE any PIN check, the counters live in the SECURE STORE so
// a restart or a settings fetch never resets them, and only a real online sign-in (session onSignedIn) clears them.
// The offline-grant check reads serverClock, so a rolled-back device clock cannot revive an ended grant.
import { Platform } from 'react-native';
import { createLock, grantState, makeVerifier, validatePin, verifyPin, type AppLock } from './unlock';
import { client, currentUserId, hasAccess, offlineGrantPayloadAsync, onSessionStarted, onSignedIn, onTokensRefreshed, signedInUserIdAsync } from './session';
import * as serverClock from './serverClock';
import { log } from '../diag/log';
import { lateMarginMinutes, setLateMarginMinutes } from '../config/lateMargin';
import { pinGrantKeyAsync, pinnedGrantKeyAsync, type GrantPublicKey } from './grantSignature';

const Keys = {
  verifier: 'ww.pin.verifier',
  failures: 'ww.pin.failures',
  delayUntil: 'ww.pin.delay_until',
  onlineRequired: 'ww.pin.online_required',
  biometricOn: 'ww.bio.enabled', // R5b MOB-19-AC4: the user's own choice; never a key binding (D5)
  lateMargin: 'ww.config.late_margin_minutes', // R5b R8-23: the downloaded late-entry margin, kept across a restart
} as const;

const DefaultAutoLockSeconds = 120; // R8-24 bound default; GET /mobile/config overrides within 30..900
const DefaultPinFailures = 5;
const DefaultOfflinePeriodHours = 48; // D4 default; mobile/config offlineSignInHours overrides (1..336)
const DelayMs = 30_000; // MOB-19-AC3: from the third failure

const webValues = new Map<string, string>(); // web test target: memory only, like the session secrets

async function storeGet(key: string): Promise<string | null> {
  if (Platform.OS === 'web') return webValues.get(key) ?? null;
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const SecureStore = require('expo-secure-store') as typeof import('expo-secure-store');
  return SecureStore.getItemAsync(key);
}

async function storeSet(key: string, value: string): Promise<void> {
  if (Platform.OS === 'web') { webValues.set(key, value); return; }
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const SecureStore = require('expo-secure-store') as typeof import('expo-secure-store');
  await SecureStore.setItemAsync(key, value, { keychainAccessible: SecureStore.WHEN_UNLOCKED_THIS_DEVICE_ONLY });
}

async function storeDelete(key: string): Promise<void> {
  if (Platform.OS === 'web') { webValues.delete(key); return; }
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const SecureStore = require('expo-secure-store') as typeof import('expo-secure-store');
  await SecureStore.deleteItemAsync(key);
}

let lock: AppLock | null = null;
// W6-F M4 (K8-109): has the person been PROVEN in this process (a PIN or biometric unlock, or an online sign-in)? A new
// process - a killed app started by a tapped notice - has not, whatever refresh token the keystore holds.
let provenThisProcess = false;

/**
 * W6-F M4 (K8-109): the lock the notification router asks. A cold start counts as LOCKED until the PIN (or a fresh online
 * sign-in): the tapped notice goes to /unlock first and its detail opens only after router.unlocked().
 */
export function noticesLocked(): boolean {
  return appLock().locked() || !provenThisProcess;
}
let settings = { autoLockSeconds: DefaultAutoLockSeconds, pinFailures: DefaultPinFailures, offlinePeriodHours: DefaultOfflinePeriodHours };

/** Fix 3 #2: settings only - NEVER the failure counters (those live in the secure store, cleared only on sign-in). */
export function applyLockSettings(s: Partial<typeof settings>): void {
  settings = { ...settings, ...s };
  lock = null; // the idle lock rebuilds with the new timing at next use
}

/** Kept for compatibility; the shared bound now lives in serverClock (fed by the api client on every answer). */
export function noteServerTime(unixSec: number): void {
  serverClock.note(unixSec);
}

/**
 * W6-F M2 (K8-109, CSE MR8-26): the PIN verifier belongs to ONE person - 'ww.pin.verifier.<userId>' for the signed-in
 * user - so a second person on a personal phone has no PIN until they enrol their own, the first person's PIN never
 * unlocks or signs for them, and their enrolment never erases the first person's verifier. Nobody signed in -> no
 * verifier at all (null). Only a session seam with NO user notion (older partial test mocks) uses the unscoped key.
 */
async function verifierKeyAsync(): Promise<string | null> {
  let userId: string | null;
  if (typeof signedInUserIdAsync === 'function') userId = await signedInUserIdAsync();
  else if (typeof currentUserId === 'function') userId = currentUserId();
  else return Keys.verifier;
  return userId !== null && userId.length > 0 ? `${Keys.verifier}.${userId}` : null;
}

async function verifierAsync(): Promise<string | null> {
  const key = await verifierKeyAsync();
  return key === null ? null : storeGet(key);
}

export function appLock(): AppLock {
  lock ??= createLock({
    now: () => Date.now(),
    autoLockSeconds: settings.autoLockSeconds,
    pinFailures: settings.pinFailures,
    onLock: () => log('lock.engaged'),
  });
  return lock;
}

/** First-run PIN setup (MOB-19-AC1): refused PINs answer the reason; only the salted verifier is stored. */
export async function setPinAsync(pin: string): Promise<{ ok: true } | { ok: false; reason: string }> {
  const check = validatePin(pin);
  if (!check.ok) return check;
  const key = await verifierKeyAsync();
  if (key === null) return { ok: false, reason: 'Sign in first, then choose your PIN.' }; // a PIN always names its person
  await storeSet(key, await makeVerifier(pin));
  return { ok: true };
}

export async function hasPinAsync(): Promise<boolean> {
  return (await verifierAsync()) !== null;
}

export type UnlockOutcome =
  | { ok: true }
  | { ok: false; reason: 'wrong_pin' | 'no_pin_set' | 'locked_out'; delayUntilMs?: number; requireOnline: boolean }
  | { ok: false; reason: 'grant_expired'; requireOnline: true };

/**
 * The enforced unlock (fix 3 #1/#2): lockout, then delay, then the grant, then the verifier - the PIN itself is
 * checked LAST, so neither a correct guess during the delay nor a restart gets past the throttling (R8-24), and a
 * device with no PIN enrolled never opens (no_pin_set routes to enrolment). The queue is untouched by all of it (D5).
 */
export async function unlockWithPinAsync(pin: string): Promise<UnlockOutcome> {
  if ((await storeGet(Keys.onlineRequired)) === '1') {
    return { ok: false, reason: 'locked_out', requireOnline: true };
  }

  const delayUntil = Number(await storeGet(Keys.delayUntil) ?? 0);
  if (delayUntil > Date.now()) {
    return { ok: false, reason: 'wrong_pin', delayUntilMs: delayUntil, requireOnline: false };
  }

  if (!hasAccess()) {
    await serverClock.loadAsync(); // W6-F M5: the saved bound survives a restart with the clock set back
    const grant = await offlineGrantPayloadAsync();
    const state = grantState(grant, Math.floor(Date.now() / 1000), serverClock.lastSec(), settings.offlinePeriodHours);
    if (state === 'expired') return { ok: false, reason: 'grant_expired', requireOnline: true };
  }

  const verifier = await verifierAsync();
  if (verifier === null) {
    return { ok: false, reason: 'no_pin_set', requireOnline: false }; // enrolment is a step, never a bypass (fix 3 #1)
  }

  if (await verifyPin(pin, verifier)) {
    await storeDelete(Keys.failures);
    await storeDelete(Keys.delayUntil);
    appLock().pinOk();
    provenThisProcess = true;
    return { ok: true };
  }

  const failures = Number(await storeGet(Keys.failures) ?? 0) + 1;
  await storeSet(Keys.failures, String(failures));
  let delayUntilMs: number | undefined;
  if (failures >= 3) {
    delayUntilMs = Date.now() + DelayMs;
    await storeSet(Keys.delayUntil, String(delayUntilMs));
  }

  const requireOnline = failures >= settings.pinFailures;
  if (requireOnline) {
    await storeSet(Keys.onlineRequired, '1'); // the PIN path ends; the queue and the store stay intact (D5)
    log('lock.online_signin_required');
  }

  return { ok: false, reason: 'wrong_pin', delayUntilMs, requireOnline };
}

export type BiometricOutcome = UnlockOutcome | { ok: false; reason: 'biometric_failed' | 'biometric_unavailable'; requireOnline: false };

function localAuthModule(): typeof import('expo-local-authentication') | null {
  try {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    return require('expo-local-authentication') as typeof import('expo-local-authentication');
  } catch {
    return null; // a build without the native module: the PIN stands alone
  }
}

/** R5b MOB-19-AC4: the platform has biometric hardware AND an enrolled finger or face. */
export async function canOfferBiometricAsync(): Promise<boolean> {
  const LA = localAuthModule();
  if (LA === null) return false;
  try {
    return (await LA.hasHardwareAsync()) && (await LA.isEnrolledAsync());
  } catch {
    return false;
  }
}

/** Offerable on this phone AND the user turned it on AND a PIN exists (biometric is optional, only after the PIN). */
export async function biometricAvailableAsync(): Promise<boolean> {
  if ((await storeGet(Keys.biometricOn)) !== '1') return false;
  if (!(await hasPinAsync())) return false;
  return canOfferBiometricAsync();
}

export async function setBiometricEnabledAsync(on: boolean): Promise<void> {
  if (on) await storeSet(Keys.biometricOn, '1');
  else await storeDelete(Keys.biometricOn);
}

/**
 * R5b MOB-19-AC4: the biometric unlock. The SAME gates as the PIN, in the same order, BEFORE any platform prompt - the
 * online-required lockout, the 30 s delay, the offline grant, the enrolled PIN - so biometric never bypasses the PIN
 * failure counter. The phone passcode never stands in for the app PIN (disableDeviceFallback). A failed or cancelled
 * prompt changes no counter; a success unlocks the app and leaves the PIN failure count exactly as it was.
 */
export async function unlockWithBiometricAsync(): Promise<BiometricOutcome> {
  if ((await storeGet(Keys.onlineRequired)) === '1') {
    return { ok: false, reason: 'locked_out', requireOnline: true };
  }

  const delayUntil = Number(await storeGet(Keys.delayUntil) ?? 0);
  if (delayUntil > Date.now()) {
    return { ok: false, reason: 'wrong_pin', delayUntilMs: delayUntil, requireOnline: false };
  }

  if (!hasAccess()) {
    await serverClock.loadAsync(); // W6-F M5: the saved bound survives a restart with the clock set back
    const grant = await offlineGrantPayloadAsync();
    const state = grantState(grant, Math.floor(Date.now() / 1000), serverClock.lastSec(), settings.offlinePeriodHours);
    if (state === 'expired') return { ok: false, reason: 'grant_expired', requireOnline: true };
  }

  if ((await verifierAsync()) === null) {
    return { ok: false, reason: 'no_pin_set', requireOnline: false };
  }

  if (!(await biometricAvailableAsync())) {
    return { ok: false, reason: 'biometric_unavailable', requireOnline: false };
  }

  const LA = localAuthModule();
  if (LA === null) return { ok: false, reason: 'biometric_unavailable', requireOnline: false };
  let success = false;
  try {
    const result = await LA.authenticateAsync({
      promptMessage: 'Unlock Wrenchwell',
      cancelLabel: 'Use PIN instead',
      disableDeviceFallback: true,
    });
    success = result.success;
  } catch {
    success = false;
  }

  if (!success) {
    log('lock.biometric_not_accepted'); // no detail: the platform's error text is not logged
    return { ok: false, reason: 'biometric_failed', requireOnline: false };
  }

  appLock().pinOk(); // unlocks the app lock only; ww.pin.failures is NOT reset (only a correct PIN or a sign-in does)
  provenThisProcess = true;
  return { ok: true };
}

/** Fix 3 #2: a REAL online sign-in is the only reset of the throttling state (MOB-19-AC3). */
async function clearLockoutAsync(): Promise<void> {
  await storeDelete(Keys.failures);
  await storeDelete(Keys.delayUntil);
  await storeDelete(Keys.onlineRequired);
  appLock().pinOk();
}

/** Fix 3 #5: the lock settings are the organization's rule data - fetched at every sign-in, clamps server-side. */
async function refreshLockSettingsAsync(): Promise<void> {
  const res = await client().get<{
    autoLockSeconds?: number; pinFailures?: number; offlineSignInHours?: number; lateEntryMarginMinutes?: number;
    grantKey?: GrantPublicKey | null;
  }>('/api/v1/mobile/config');
  if (res.kind !== 'ok') return;
  if (res.body.grantKey) {
    // K8-130 (MOB-21-AC3, fork (3)): GET /mobile/config is bearer-only (an ok answer IS the authenticated channel) and
    // this fetch runs on a REAL online sign-in - the one source allowed to pin or rotate the offline-grant key
    try {
      if (!(await pinGrantKeyAsync(res.body.grantKey, { authenticated: true }))) log('auth.grant_key_refused');
    } catch {
      log('auth.grant_key_refused'); // the keystore refused: the grant reads expired until the next sign-in pins it
    }
  }

  if (typeof res.body.lateEntryMarginMinutes === 'number') {
    // R5b R8-23: the organization's late-entry margin (rule data); kept so an offline restart still knows it
    setLateMarginMinutes(res.body.lateEntryMarginMinutes);
    await storeSet(Keys.lateMargin, String(res.body.lateEntryMarginMinutes));
  }

  applyLockSettings({
    ...(typeof res.body.autoLockSeconds === 'number' ? { autoLockSeconds: res.body.autoLockSeconds } : {}),
    ...(typeof res.body.pinFailures === 'number' ? { pinFailures: res.body.pinFailures } : {}),
    ...(typeof res.body.offlineSignInHours === 'number' ? { offlinePeriodHours: res.body.offlineSignInHours } : {}),
  });
}

// typeof guard: a test that partially mocks the session (older suites) must not break at appLock's import
if (typeof onSignedIn === 'function') onSignedIn(() => {
  void (async () => {
    try {
      await clearLockoutAsync();
    } catch {
      // the keystore refused; the stale counters only ever fail CLOSED
    }

    try {
      await refreshLockSettingsAsync();
    } catch {
      // offline or refused: the bound defaults stand until the next sign-in
    }
  })();
});

// K8-139 (review verify_074d95ae #1; fork: same trust as K8-130 fork (3)): when NO grant key is pinned yet (the sign-in's
// config fetch failed, or a device signed in before K8-130 that only refreshes), the bearer-authenticated config fetched
// after a successful token refresh may pin it. It never REPLACES a pinned key - that stays a real sign-in's alone.
async function pinGrantKeyAfterRefreshAsync(): Promise<void> {
  if ((await pinnedGrantKeyAsync()) !== null) return; // already pinned: a refresh never fetches or replaces
  // verify_3138beb2 #1: no refresh-on-401 here - this fetch runs FROM a refresh, so a 401 retry would refresh again and loop
  const res = await client().send<{ grantKey?: GrantPublicKey | null }>('GET', '/api/v1/mobile/config', { retryOn401: false });
  if (res.kind !== 'ok' || !res.body.grantKey) return;
  if (!(await pinGrantKeyAsync(res.body.grantKey, { authenticated: true, firstPinOnly: true }))) log('auth.grant_key_refused');
}

if (typeof onTokensRefreshed === 'function') onTokensRefreshed(() => {
  void (async () => {
    try {
      await pinGrantKeyAfterRefreshAsync();
    } catch {
      log('auth.grant_key_refused'); // offline or the keystore refused: the next refresh or sign-in tries again
    }
  })();
});

// W6-F M4: only a REAL online sign-in (password, MFA, badge - never a token refresh) proves the person without the PIN
if (typeof onSessionStarted === 'function') onSessionStarted(() => { provenThisProcess = true; });

// R5b R8-23: a restart (often offline) restores the last downloaded late-entry margin; until then the screens use 5 min
void (async () => {
  try {
    if (lateMarginMinutes() !== null) return;
    const stored = await storeGet(Keys.lateMargin);
    if (stored !== null && lateMarginMinutes() === null) setLateMarginMinutes(Number(stored));
  } catch {
    // the keystore refused: the 5-minute fallback stands (fail toward more prompting)
  }
})();
