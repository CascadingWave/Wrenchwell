// Run 8 GATE 4 FIX ROUND W6-F (QA Engineer, tests first, RED): K8-109 M2 (CSE MR8-26, proposed Tier 1 - regulated signature).
// A PERSONAL phone keeps ONE PIN verifier ('ww.pin.verifier', auth/appLock.ts:15) for every person who signs in on it: it is not
// cleared when a different person signs in, and PIN setup is skipped because "a PIN exists" (deepLink.afterSignInHref). So user
// B's session unlocks with A's PIN - and the personal-phone signature (wo/[id]/sign.tsx: unlockWithPinAsync) signs as B with it.
// REAL: auth/session (sign-in, sign-out, the keystore seam), auth/appLock (setPinAsync, hasPinAsync, unlockWithPinAsync),
// domain/deepLink afterSignInHref. FAKED (device seams only): the keystore (expo-secure-store) and the network (fetch).
// CONTRACT (for the implementer): the PIN verifier belongs to ONE person - keyed by the signed-in user id, or erased when a
// different person signs in. After B signs in where A set a PIN: hasPinAsync() is false for B (B is sent to /pin-setup), and A's
// PIN never unlocks B's session (unlockWithPinAsync answers ok:false - no_pin_set until B enrols, wrong_pin after). B's own PIN works.
import { afterSignInHref } from '../domain/deepLink';

const mockVault = new Map<string, string>();
jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async (k: string) => mockVault.get(k) ?? null),
  setItemAsync: jest.fn(async (k: string, v: string) => { mockVault.set(k, v); }),
  deleteItemAsync: jest.fn(async (k: string) => { mockVault.delete(k); }),
}));
jest.mock('expo-device', () => ({ __esModule: true, modelName: 'Pixel 9', osVersion: '16' }), { virtual: true });

const DeviceRow = '01935a6e-1b2c-7d3e-8f90-abcdefabcd06';
const A = { id: '0193a1b2-0000-7000-8000-0000000006a1', email: 'tess.w6f@northgate.example', token: 'tok-w6f-A' };
const B = { id: '0193a1b2-0000-7000-8000-0000000006b2', email: 'rex.w6f@northgate.example', token: 'tok-w6f-B' };
const PinA = '482915';
const PinB = '730518';

function json(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
}

function tokensFor(u: typeof A) {
  const iat = Math.floor(Date.now() / 1000);
  const payload = Buffer.from(JSON.stringify({ u: u.id, d: DeviceRow, iat, exp: iat + 48 * 3600 }), 'utf8')
    .toString('base64').replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
  return {
    status: 'signed_in',
    tokens: {
      accessToken: u.token, accessExpiresAt: new Date(Date.now() + 900_000).toISOString(),
      refreshToken: `refresh-${u.token}`, refreshExpiresAt: new Date(Date.now() + 14 * 86_400_000).toISOString(),
      offlineGrant: payload + '.sig', offlineGrantExpiresAt: new Date(Date.now() + 48 * 3_600_000).toISOString(),
      deviceId: DeviceRow,
    },
  };
}

(globalThis as { fetch: unknown }).fetch = (async (url: RequestInfo | URL, init?: RequestInit) => {
  const u = String(url);
  if (u.includes('/mobile/auth/sign-in')) {
    const body = JSON.parse(String(init?.body ?? '{}')) as { email?: string };
    return json(200, tokensFor(body.email === B.email ? B : A));
  }
  if (u.endsWith('/api/v1/mobile/devices')) return json(200, { deviceId: DeviceRow, deviceSecret: 'secret-w6f' });
  if (u.includes('/api/v1/mobile/config')) return json(200, { mode: 'personal', pushProvider: null, autoLockSeconds: 300, pinFailures: 5, offlineSignInHours: 48 });
  return json(200, {});
}) as typeof fetch;

// eslint-disable-next-line import/first
import { signInAsync, signOutAsync } from '../auth/session';
// eslint-disable-next-line import/first
import { hasPinAsync, setPinAsync, unlockWithPinAsync } from '../auth/appLock';

const settle = () => new Promise(r => setTimeout(r, 50)); // the onSignedIn listener (clear counters, settings) runs async

describe('W6f M2: a personal phone keeps a PIN PER USER (K8-109 M2, proposed Tier 1)', () => {
  test('B signs in after A set a PIN: B is sent to PIN setup and A\'s PIN never unlocks or signs for B', async () => {
    expect(await signInAsync('northgate', A.email, 'synthetic-pass-1')).toEqual({ status: 'signed_in' });
    await settle();
    expect(await setPinAsync(PinA)).toEqual({ ok: true }); // A enrols their own PIN
    expect(await hasPinAsync()).toBe(true);
    await signOutAsync();

    expect(await signInAsync('northgate', B.email, 'synthetic-pass-2')).toEqual({ status: 'signed_in' });
    await settle();
    // RED today: one verifier for the phone - "a PIN exists", so B skips enrolment and lands on my day
    expect(await hasPinAsync()).toBe(false); // B has no PIN of their own yet
    expect(afterSignInHref(await hasPinAsync())).toBe('/pin-setup'); // B is sent to PIN setup
    // RED today: A's PIN unlocks B's session (and the personal-phone signature calls the same unlockWithPinAsync)
    expect((await unlockWithPinAsync(PinA)).ok).toBe(false);

    // B's own PIN, once enrolled, is the one that works - and A's still does not
    expect(await setPinAsync(PinB)).toEqual({ ok: true });
    expect((await unlockWithPinAsync(PinA)).ok).toBe(false);
    expect((await unlockWithPinAsync(PinB)).ok).toBe(true);
    await signOutAsync();
  }, 60_000);
});
