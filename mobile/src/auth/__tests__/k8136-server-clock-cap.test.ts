// Run 8 K8-136 F6 (CSE final review cse_final_f86b3f3.md, Low - Developer red-first): the saved server time (W6-F M5,
// 'ww.clock.server_last') took ANY Date header with no cap and only ever grew, so ONE answer from a proxy node with a
// clock years ahead blocked offline unlock on that phone until a wipe; a fresh online sign-in did not clear it.
// Now: (1) a Date value more than MaxAheadSec (336 h = the longest offline period an administrator can set,
// MobileSettingBounds.OfflineSignInHours max - the window the K8-117 span bound is measured against) beyond the newest
// trusted time (the saved bound, the device clock, the newest server-issued grant's iat) is ignored; (2) the issue time
// of a grant the SERVER just issued (sign-in or refresh) is a trusted server time: a saved bound more than the K8-117
// skew (300 s) beyond it is wrong by definition and is reset to it.
// REAL: auth/serverClock, auth/session, api/client. FAKED: expo-secure-store (the vault survives a restart), global fetch.
const mockVault = new Map<string, string>();
jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async (k: string) => mockVault.get(k) ?? null),
  setItemAsync: jest.fn(async (k: string, v: string) => { mockVault.set(k, v); }),
  deleteItemAsync: jest.fn(async (k: string) => { mockVault.delete(k); }),
}));

type ClockModule = typeof import('../serverClock');
const H = 3600;
const Year = 365 * 24 * H;
const flush = () => new Promise(r => setTimeout(r, 30));

function freshClock(): ClockModule {
  jest.resetModules();
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  return require('../serverClock') as ClockModule;
}

const anchorOf = (c: ClockModule): ((iat: number) => Promise<void>) | undefined =>
  (c as unknown as { anchorAsync?: (iat: number) => Promise<void> }).anchorAsync;

beforeEach(() => mockVault.clear());

describe('K8-136 F6: a far-future Date header is ignored', () => {
  test('one answer ten years ahead never becomes the bound', async () => {
    const clock = freshClock();
    const now = Math.floor(Date.now() / 1000);
    clock.note(now);
    clock.note(now + 10 * Year);
    await flush();
    expect(clock.lastSec()).toBe(now); // RED before the fix: now + 10 years
    expect(mockVault.get('ww.clock.server_last')).toBe(String(now));
  });

  test('control (W6-F M5 kept): a device clock set back 40 h still takes the real server time', () => {
    const clock = freshClock();
    const now = Math.floor(Date.now() / 1000);
    clock.note(now + 40 * H);
    expect(clock.lastSec()).toBe(now + 40 * H);
  });

  test('the cap is the longest offline period an administrator can set (336 h) past the newest trusted time', () => {
    const clock = freshClock();
    const now = Math.floor(Date.now() / 1000);
    clock.note(now + 336 * H - 60);
    expect(clock.lastSec()).toBe(now + 336 * H - 60);
    const before = clock.lastSec();
    clock.note(before + 336 * H + 3600); // beyond the cap from the saved bound itself
    expect(clock.lastSec()).toBe(before);
  });
});

describe('K8-136 F6: a server-issued grant time resets a bound that is ahead of the server', () => {
  test('a saved far-future bound is reset to the issue time of a fresh grant', async () => {
    const now = Math.floor(Date.now() / 1000);
    mockVault.set('ww.clock.server_last', String(now + 10 * Year)); // poisoned by an earlier process
    const clock = freshClock();
    await clock.loadAsync();
    expect(clock.lastSec()).toBe(now + 10 * Year); // precondition
    const anchor = anchorOf(clock);
    expect(anchor).toBeDefined(); // RED before the fix: no anchor
    await anchor!(now);
    await flush();
    expect(clock.lastSec()).toBe(now);
    expect(mockVault.get('ww.clock.server_last')).toBe(String(now));
  });

  test('an anchor never lowers a bound within the 300 s skew, and never lowers below the server time', async () => {
    const clock = freshClock();
    const now = Math.floor(Date.now() / 1000);
    clock.note(now + 200);
    await anchorOf(clock)?.(now);
    expect(clock.lastSec()).toBe(now + 200);
  });

  test('WIRING: an online sign-in (the session accepts tokens) clears a poisoned bound', async () => {
    const now = Math.floor(Date.now() / 1000);
    mockVault.set('ww.clock.server_last', String(now + 10 * Year));
    jest.resetModules();
    const grant = Buffer.from(JSON.stringify({ u: 'u1', d: 'd1', o: 'o1', iat: now, exp: now + 48 * H })).toString('base64').replace(/=+$/, '');
    (globalThis as { fetch: unknown }).fetch = (async (url: RequestInfo | URL) => {
      const body = String(url).includes('/api/v1/mobile/devices') ? { deviceId: 'dev-1' } : {
        status: 'signed_in',
        tokens: {
          accessToken: 'access-a', accessExpiresAt: new Date(Date.now() + 900_000).toISOString(),
          refreshToken: 'refresh-a', refreshExpiresAt: new Date(Date.now() + 86_400_000).toISOString(),
          offlineGrant: `${grant}.sig`, offlineGrantExpiresAt: new Date(Date.now() + 48 * H * 1000).toISOString(),
          deviceId: '01935a6e-1b2c-7d3e-8f90-abcdefabcdef',
        },
      };
      return new Response(JSON.stringify(body), { status: 200, headers: { 'Content-Type': 'application/json' } });
    }) as typeof fetch;
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const session = require('../session') as typeof import('../session');
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const clock = require('../serverClock') as ClockModule;
    await clock.loadAsync();
    expect((await session.signInAsync('acme', 'toni@acme.test', 'pw')).status).toBe('signed_in');
    await flush();
    expect(clock.lastSec()).toBe(now); // RED before the fix: still ten years ahead
  });
});
