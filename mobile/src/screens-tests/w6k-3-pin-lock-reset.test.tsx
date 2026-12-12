// Run 8 K8-119 #3 + EXTRA (QA Engineer, tests first, RED; R8-24 / MOB-19-AC3 / K8-113 M3, Tier-1 candidates).
// #3: workstation/index.ts signIn() deletes the profile's signing-PIN lock (ww.ws.pin_state.<user>) on EVERY call, and
//     adoptSignedInUserAsync (the picker's mount) reaches signIn() OFFLINE through adoptSessionUserAsync's grant fallback - after
//     an idle sign-out race in the running app or a restart after an interrupted sign-out. A profile locked at 5 wrong PINs
//     gets 5 more guesses with no server contact.
// EXTRA: auth/appLock.ts clears the personal app-lock counters on session onSignedIn, which acceptTokensAsync fires on every
//     token REFRESH too - a refresh while locked ends the 5-guess lockout (and the 30 s delay) without re-authentication.
// REAL: auth/session (sign-in, refresh, grant, keystore seam), workstation/index (adoptSignedInUserAsync, signIn, the PIN
// throttle), auth/appLock (unlockWithPinAsync), api/client, store/factory (Jest MemoryStore partitions). FAKED (device seams):
// expo-secure-store (an in-memory vault that outlives a simulated restart), the network (global fetch) and the clock (Date.now).
// CONTRACT (for the implementer):
//   #3  the signing-PIN lock of a profile is cleared ONLY by an online sign-in whose GET /api/v1/auth/me answered for that
//       user (the onSessionStarted seam). adoptSignedInUserAsync, the grant fallback (/auth/me failed) and every other
//       signIn() caller leave ww.ws.pin_state.<user> as it is.
//   EXTRA  ww.pin.failures / ww.pin.delay_until / ww.pin.online_required are cleared only by a REAL sign-in (password, MFA,
//       badge - signInAsync / verifyMfaAsync / badgeSignInAsync), never by refreshAsync.
const mockVault = new Map<string, string>();
jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async (k: string) => mockVault.get(k) ?? null),
  setItemAsync: jest.fn(async (k: string, v: string) => { mockVault.set(k, v); }),
  deleteItemAsync: jest.fn(async (k: string) => { mockVault.delete(k); }),
}));

type SessionModule = typeof import('../auth/session');
type WorkstationModule = typeof import('../workstation');
type AppLockModule = typeof import('../auth/appLock');

const A = '0193a1b2-0000-7000-8000-0000000007a1';
const Good = '482915';
const Wrong = '908172';

let offline = false;
let meAnswers = true;
let tokenSeq = 0;

function json(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
}

function tokens() {
  tokenSeq++;
  const now = Math.floor(Date.now() / 1000);
  const grant = Buffer.from(JSON.stringify({ u: A, d: 'd1', iat: now, exp: now + 86_400 })).toString('base64').replace(/=+$/, '');
  return {
    status: 'signed_in',
    tokens: {
      accessToken: `access-${tokenSeq}`, accessExpiresAt: new Date(Date.now() + 900_000).toISOString(),
      refreshToken: `refresh-${tokenSeq}`, refreshExpiresAt: new Date(Date.now() + 86_400_000).toISOString(),
      offlineGrant: `${grant}.sig`, offlineGrantExpiresAt: new Date(Date.now() + 86_400_000).toISOString(),
      deviceId: '01935a6e-1b2c-7d3e-8f90-abcdefabcd07',
    },
  };
}

const calls: string[] = [];
(globalThis as { fetch: unknown }).fetch = (async (url: RequestInfo | URL, init?: RequestInit) => {
  const u = String(url);
  calls.push(`${init?.method ?? 'GET'} ${u}`);
  if (offline) throw new TypeError('Network request failed');
  if (u.includes('/mobile/auth/sign-in') || u.includes('/mobile/auth/refresh')) return json(200, tokens());
  if (u.includes('/mobile/devices')) return json(200, { deviceId: 'dev-row-7' });
  if (u.includes('/mobile/config')) return json(200, { mode: 'workstation', workstationIdleMinutes: 5 });
  if (u.includes('/auth/me')) {
    if (!meAnswers) throw new TypeError('Network request failed');
    return json(200, { user: { id: A, name: 'Tess Technician' } });
  }

  return json(200, {});
}) as typeof fetch;

let nowMs = Date.parse('2026-11-14T08:00:00.000Z');
beforeEach(() => {
  mockVault.clear();
  calls.length = 0;
  offline = false;
  meAnswers = true;
  nowMs = Date.parse('2026-11-14T08:00:00.000Z');
  jest.spyOn(Date, 'now').mockImplementation(() => nowMs);
  jest.resetModules();
});
afterEach(() => { jest.restoreAllMocks(); });

const settle = async () => { for (let i = 0; i < 5; i++) await new Promise(r => setImmediate(r)); };

/** A fresh JS process (same keystore): the session primes from the grant, the workstation seams register. */
function boot(): { session: SessionModule; ws: WorkstationModule } {
  jest.resetModules();
  const session = require('../auth/session') as SessionModule;
  const ws = require('../workstation') as WorkstationModule;
  return { session, ws };
}

/** Online sign-in on a workstation-mode device: /auth/me makes A the active profile; A sets a PIN and then locks it. */
async function lockedProfileAsync(): Promise<{ session: SessionModule; ws: WorkstationModule }> {
  const m = boot();
  expect((await m.session.signInAsync('acme', 'tess@acme.test', 'pw')).status).toBe('signed_in');
  expect(m.ws.workstation().current()?.userId).toBe(A);
  expect((await m.ws.workstation().setPinAsync(A, Good)).ok).toBe(true);
  for (let i = 0; i < 5; i++) {
    expect(await m.ws.workstation().verifyPinAsync(A, Wrong)).toBe(false);
    nowMs += 31_000;
  }

  expect(await m.ws.workstation().verifyPinAsync(A, Good)).toBe(false); // locked at the 5th (W6-F M3)
  return m;
}

describe('K8-119 #3: a locked workstation signing PIN is reset only by an online sign-in that /auth/me answered', () => {
  test('idle race: the picker adopts the signed-in user while offline -> the profile stays locked', async () => {
    const { ws } = await lockedProfileAsync();
    await ws.workstation().signOut(); // the idle sign-out cleared the active profile; the session sign-out has not finished
    offline = true;

    await ws.adoptSignedInUserAsync(); // the picker's mount (app/workstation.tsx)

    expect(await ws.workstation().verifyPinAsync(A, Good)).toBe(false); // RED today: signIn() deleted pin_state - the right PIN signs
  });

  test('restart after an interrupted sign-out: the picker adopts the grant\'s user offline -> the profile stays locked', async () => {
    const first = await lockedProfileAsync();
    await first.ws.workstation().signOut(); // ww.ws.active is gone; the app is killed before signOutAsync ends (grant + refresh kept)
    offline = true;

    const { session, ws } = boot(); // the next start, still offline
    expect(await session.signedInUserIdAsync()).toBe(A); // the grant names who is signed in
    expect(await ws.workstation().restoreAsync()).toBeNull();
    await ws.adoptSignedInUserAsync();

    expect(await ws.workstation().verifyPinAsync(A, Good)).toBe(false); // RED today: the offline adopt reset the lock
  });

  test('an online sign-in whose /auth/me did not answer (grant fallback) does not reset the lock', async () => {
    const { session, ws } = await lockedProfileAsync();
    meAnswers = false;

    expect((await session.signInAsync('acme', 'tess@acme.test', 'pw')).status).toBe('signed_in');

    expect(await ws.workstation().verifyPinAsync(A, Good)).toBe(false); // RED today: the fallback signIn() reset it
  });

  test('control: an online sign-in that /auth/me answered resets the lock - the right PIN signs again', async () => {
    const { session, ws } = await lockedProfileAsync();

    expect((await session.signInAsync('acme', 'tess@acme.test', 'pw')).status).toBe('signed_in');

    expect(await ws.workstation().verifyPinAsync(A, Good)).toBe(true);
  });
});

describe('K8-119 EXTRA: the personal app-lock counters survive a token REFRESH; only a real sign-in clears them', () => {
  async function personalAsync(): Promise<{ session: SessionModule; lock: AppLockModule }> {
    jest.resetModules();
    const session = require('../auth/session') as SessionModule;
    const lock = require('../auth/appLock') as AppLockModule;
    expect((await session.signInAsync('acme', 'tess@acme.test', 'pw')).status).toBe('signed_in');
    await settle(); // the sign-in's own (fire-and-forget) counter clear and settings read finish first
    expect((await lock.setPinAsync(Good)).ok).toBe(true);
    return { session, lock };
  }

  async function wrongAsync(lock: AppLockModule, n: number): Promise<void> {
    for (let i = 0; i < n; i++) {
      expect((await lock.unlockWithPinAsync(Wrong)).ok).toBe(false);
      if (i < n - 1) nowMs += 31_000;
    }
  }

  test('locked out at 5 wrong PINs, then a refresh: still locked out (online sign-in required)', async () => {
    const { session, lock } = await personalAsync();
    await wrongAsync(lock, 5);
    nowMs += 31_000;
    expect(await lock.unlockWithPinAsync(Good)).toMatchObject({ ok: false, reason: 'locked_out', requireOnline: true });

    expect(await session.refreshAsync()).toMatch(/^access-/); // the sync engine renewed the access token while locked
    await settle();

    expect(await lock.unlockWithPinAsync(Good)).toMatchObject({ ok: false, reason: 'locked_out', requireOnline: true }); // RED today: { ok: true }
  });

  test('inside the 30 s delay after 3 wrong PINs, a refresh does not end the delay', async () => {
    const { session, lock } = await personalAsync();
    await wrongAsync(lock, 3);

    expect(await session.refreshAsync()).toMatch(/^access-/);
    await settle();

    const out = await lock.unlockWithPinAsync(Good); // still inside the delay
    expect(out.ok).toBe(false); // RED today: the refresh deleted ww.pin.delay_until - the right PIN unlocks at once
  });

  test('control: a real online sign-in clears the lockout', async () => {
    const { session, lock } = await personalAsync();
    await wrongAsync(lock, 5);

    expect((await session.signInAsync('acme', 'tess@acme.test', 'pw')).status).toBe('signed_in');
    await settle();

    expect(await lock.unlockWithPinAsync(Good)).toEqual({ ok: true });
  });
});
