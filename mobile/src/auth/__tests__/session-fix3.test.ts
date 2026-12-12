// Run 8 R2 review fix round 3 (QA Engineer, tests-first, RED): the session seams the Developer fixed this round.
//   - verify_48f3a92 #1/#2 companion: session.ts exports onSignedIn(cb) / onSignedOut(cb), emitted from
//     acceptTokensAsync and signOutAsync (the app lock and the sync runtime hang off them).
//   - verify_74739ad #5: refreshAsync with MISSING keystore entries (no refresh token) returns null AND
//     hasAccess() becomes false - never a live bearer over a dead keystore (the my-day Retry loop).
//   - verify_74739ad #2 residual: retryDeviceRegistrationAsync is single-flight - two parallel calls make ONE POST.
// Mock shape follows session.test.ts (memory vault, fresh module per test, CJS require).

jest.mock('expo-secure-store', () => {
  const vault = new Map<string, string>();
  return {
    __esModule: true,
    WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
    getItemAsync: jest.fn(async (k: string) => vault.get(k) ?? null),
    setItemAsync: jest.fn(async (k: string, v: string) => { vault.set(k, v); }),
    deleteItemAsync: jest.fn(async (k: string) => { vault.delete(k); }),
    __vault: vault,
  };
});

type SessionModule = typeof import('../session');

function tokensBody(suffix = '') {
  const iat = Math.floor(Date.now() / 1000);
  const payload = Buffer.from(JSON.stringify({ u: 'u1', d: 'd1', iat, exp: iat + 48 * 3600 }), 'utf8')
    .toString('base64').replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
  return {
    status: 'signed_in',
    tokens: {
      accessToken: 'access-7731' + suffix,
      accessExpiresAt: new Date(Date.now() + 900_000).toISOString(),
      refreshToken: 'refresh-7731' + suffix,
      refreshExpiresAt: new Date(Date.now() + 14 * 86_400_000).toISOString(),
      offlineGrant: payload + '.server-signature-part',
      offlineGrantExpiresAt: new Date(Date.now() + 48 * 3_600_000).toISOString(),
      deviceId: '01935a6e-1b2c-7d3e-8f90-abcdefabcdef',
    },
  };
}

function json(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
}

type Router = { deviceCalls: number; releaseDevices: () => void; holdDevices: boolean };

/** Fresh module state per test; the fetch router answers by URL and counts the /mobile/devices POSTs. */
function freshSession(deviceBody: () => unknown = () => ({ deviceId: 'dev-1' })): { session: SessionModule; r: Router } {
  jest.resetModules();
  const vault = (jest.requireMock('expo-secure-store') as { __vault: Map<string, string> }).__vault;
  vault.clear();
  let release: () => void = () => undefined;
  const gate = new Promise<void>(res => { release = res; });
  const r: Router = { deviceCalls: 0, releaseDevices: release, holdDevices: false };
  (globalThis as { fetch: unknown }).fetch = (async (url: RequestInfo | URL) => {
    const u = String(url);
    if (u.includes('/api/v1/mobile/devices')) {
      r.deviceCalls++;
      if (r.holdDevices) await gate;
      return json(200, deviceBody());
    }

    if (u.includes('/mobile/auth/sign-in')) return json(200, tokensBody());
    if (u.includes('/mobile/auth/sign-out')) return json(200, {});
    if (u.includes('/mobile/auth/refresh')) return json(200, tokensBody('-r2'));
    return json(404, {});
  }) as typeof fetch;
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const session = require('../session') as SessionModule;
  return { session, r };
}

describe('F3-session: onSignedIn / onSignedOut are emitted from the token seams', () => {
  test('acceptTokensAsync (via sign-in) emits onSignedIn exactly to the registered listeners', async () => {
    const { session } = freshSession();
    const seen: string[] = [];
    // RED today: session.ts exports no onSignedIn - this line throws TypeError
    (session as unknown as { onSignedIn: (cb: () => void) => void }).onSignedIn(() => seen.push('in'));
    const step = await session.signInAsync('acme', 'toni@acme.test', 'correct horse');
    expect(step.status).toBe('signed_in');
    expect(seen).toContain('in');
  });

  test('signOutAsync emits onSignedOut', async () => {
    const { session } = freshSession();
    const seen: string[] = [];
    (session as unknown as { onSignedOut: (cb: () => void) => void }).onSignedOut(() => seen.push('out'));
    await session.signInAsync('acme', 'toni@acme.test', 'correct horse');
    await session.signOutAsync();
    expect(seen).toContain('out');
  });
});

describe('F74-5: a refresh over missing keystore entries ends the bearer', () => {
  test('refreshAsync with no refresh token returns null AND hasAccess() becomes false', async () => {
    const { session } = freshSession();
    await session.signInAsync('acme', 'toni@acme.test', 'correct horse');
    expect(session.hasAccess()).toBe(true);
    const vault = (jest.requireMock('expo-secure-store') as { __vault: Map<string, string> }).__vault;
    vault.delete('ww.auth.refresh'); // the OS evicted the entry (74739ad #5: reproducible without signOut)

    expect(await session.refreshAsync()).toBeNull();
    // RED today: the "!refreshToken || !deviceId" branch returns null WITHOUT clearing the access token,
    // so my-day keeps a live bearer over a dead keystore and Retry loops on 401 forever
    expect(session.hasAccess()).toBe(false);
  });
});

describe('F74-2: device registration retry is single-flight', () => {
  test('two parallel retryDeviceRegistrationAsync calls make ONE /mobile/devices POST', async () => {
    const { session, r } = freshSession(() => ({ deviceId: 'dev-1' })); // never a secret: retry stays armed
    await session.signInAsync('acme', 'toni@acme.test', 'correct horse'); // 1 registration POST at sign-in
    const before = r.deviceCalls;
    r.holdDevices = true; // the in-flight POST parks until released
    const a = session.retryDeviceRegistrationAsync();
    const b = session.retryDeviceRegistrationAsync();
    await Promise.resolve(); await Promise.resolve(); await Promise.resolve(); // both callers pass the secret check
    r.releaseDevices();
    await Promise.all([a, b]);
    // RED today: no guard - both callers POST (before + 2)
    expect(r.deviceCalls).toBe(before + 1);
  });
});
