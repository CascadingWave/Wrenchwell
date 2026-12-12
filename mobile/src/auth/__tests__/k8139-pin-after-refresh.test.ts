// Developer red-first, K8-139 (review verify_074d95ae.md #1, Medium): the offline-grant public key was pinned only by the
// config fetch after a REAL sign-in, so a failed fetch there (429/5xx/network), or a device signed in before K8-130 that
// only refreshes, could not unlock offline until the next full sign-in. Fork decision (K8-139, same trust as K8-130
// fork (3)): when NO key is pinned yet, the bearer-authenticated GET /mobile/config fetched after a successful token
// refresh may pin it; REPLACING an existing pinned key stays allowed only after a real sign-in.
// REAL: auth/session, auth/appLock, auth/grantSignature, api/client. FAKED: the network (global fetch) and expo-secure-store.
jest.mock('expo-secure-store', () => {
  const mockVault = new Map<string, string>();
  return {
    __esModule: true,
    WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
    getItemAsync: jest.fn(async (k: string) => mockVault.get(k) ?? null),
    setItemAsync: jest.fn(async (k: string, v: string) => { mockVault.set(k, v); }),
    deleteItemAsync: jest.fn(async (k: string) => { mockVault.delete(k); }),
    __vault: mockVault,
  };
});

type SessionModule = typeof import('../session');
type GrantModule = typeof import('../grantSignature');
type Key = import('../grantSignature').GrantPublicKey;

// eslint-disable-next-line @typescript-eslint/no-require-imports
const { webcrypto } = require('crypto') as typeof import('crypto');
const PinnedKeyName = 'ww.auth.grant_key';

async function makeKeyAsync(kid: string): Promise<Key> {
  const pair = await webcrypto.subtle.generateKey({ name: 'ECDSA', namedCurve: 'P-256' }, true, ['sign', 'verify']) as import('crypto').webcrypto.CryptoKeyPair;
  const pub = await webcrypto.subtle.exportKey('jwk', pair.publicKey);
  return { kty: 'EC', crv: 'P-256', alg: 'ES256', kid, x: pub.x!, y: pub.y! };
}

function json(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
}

function tokens(suffix: string) {
  const now = Math.floor(Date.now() / 1000);
  const grant = Buffer.from(JSON.stringify({ u: 'u1', d: 'd1', iat: now, exp: now + 3600 })).toString('base64').replace(/=+$/, '');
  return {
    status: 'signed_in',
    tokens: {
      accessToken: `access-${suffix}`, accessExpiresAt: new Date(Date.now() + 900_000).toISOString(),
      refreshToken: `refresh-${suffix}`, refreshExpiresAt: new Date(Date.now() + 86_400_000).toISOString(),
      offlineGrant: `${grant}.sig`, offlineGrantExpiresAt: new Date(Date.now() + 3_600_000).toISOString(),
      deviceId: '01935a6e-1b2c-7d3e-8f90-abcdefabcdef',
    },
  };
}

/** What GET /api/v1/mobile/config answers at the moment it is asked (switched by each test). */
let configAnswer: () => Response = () => json(500, { status: 500 });
let configCalls = 0;

const vault = (): Map<string, string> =>
  (jest.requireMock('expo-secure-store') as { __vault: Map<string, string> }).__vault;
const pinnedKid = (): string | null => {
  const raw = vault().get(PinnedKeyName);
  return raw ? (JSON.parse(raw) as Key).kid : null;
};

async function flushAsync(rounds = 40): Promise<void> {
  for (let i = 0; i < rounds; i++) await new Promise((r) => setTimeout(r, 0));
}

async function signedInAsync(): Promise<{ session: SessionModule; grant: GrantModule }> {
  jest.resetModules();
  vault().clear();
  configCalls = 0;
  let n = 0;
  (globalThis as { fetch: unknown }).fetch = ((url: RequestInfo | URL) => {
    const u = String(url);
    if (u.includes('/api/v1/mobile/devices')) return Promise.resolve(json(200, { deviceId: 'dev-1' }));
    if (u.includes('/api/v1/mobile/config')) { configCalls++; return Promise.resolve(configAnswer()); }
    if (u.includes('/api/v1/mobile/auth/')) return Promise.resolve(json(200, tokens(String(++n))));
    return Promise.resolve(json(404, { status: 404 }));
  }) as typeof fetch;
  const session = require('../session') as SessionModule;
  require('../appLock'); // registers the sign-in (and, from K8-139, the refresh) listeners
  const grant = require('../grantSignature') as GrantModule;
  expect((await session.signInAsync('acme', 'toni@acme.test', 'pw')).status).toBe('signed_in');
  await flushAsync();
  return { session, grant };
}

describe('K8-139: the grant key may be pinned after a token refresh only when none is pinned yet', () => {
  test('no pin (the sign-in config fetch failed) + refresh + authenticated config -> pinned', async () => {
    const keyA = await makeKeyAsync('kid-A');
    configAnswer = () => json(503, { status: 503 }); // the sign-in's config fetch fails
    const { session } = await signedInAsync();
    expect(pinnedKid()).toBeNull();

    configAnswer = () => json(200, { grantKey: keyA });
    expect(await session.refreshAsync()).toMatch(/^access-/);
    await flushAsync();
    expect(pinnedKid()).toBe('kid-A'); // RED before K8-139: a refresh never fetched the config, nothing pinned
  });

  test('an existing pin + refresh whose config serves a DIFFERENT key -> NOT replaced', async () => {
    const keyA = await makeKeyAsync('kid-A');
    const keyB = await makeKeyAsync('kid-B');
    configAnswer = () => json(200, { grantKey: keyA });
    const { session } = await signedInAsync();
    expect(pinnedKid()).toBe('kid-A'); // the real sign-in pinned A

    configAnswer = () => json(200, { grantKey: keyB });
    expect(await session.refreshAsync()).toMatch(/^access-/);
    await flushAsync();
    expect(pinnedKid()).toBe('kid-A'); // only a real sign-in may replace
  });

  test('an unauthenticated source never pins (direct call, and a refresh whose config fetch is refused)', async () => {
    const keyA = await makeKeyAsync('kid-A');
    configAnswer = () => json(503, { status: 503 });
    const { session, grant } = await signedInAsync();
    expect(await grant.pinGrantKeyAsync(keyA, { authenticated: false })).toBe(false);
    expect(await grant.pinGrantKeyAsync(keyA, { authenticated: false, firstPinOnly: true } as never)).toBe(false);
    expect(pinnedKid()).toBeNull();

    configAnswer = () => json(403, { status: 403 }); // not an ok bearer answer
    await session.refreshAsync();
    await flushAsync();
    expect(pinnedKid()).toBeNull();
  });
});
