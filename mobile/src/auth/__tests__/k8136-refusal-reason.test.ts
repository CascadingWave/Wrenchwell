// Run 8 K8-136 F1 (CSE final review cse_final_f86b3f3.md, Developer red-first): the session keeps WHY the server refused
// the refresh. Only a refusal the server names as user_deactivated or device_revoked (problem "code" on the 401 of
// POST /api/v1/mobile/auth/refresh) means the person or the device is gone; every other refusal (idle or absolute
// expiry while offline, the IP allow-list, an administrator ending the session, a sign-out elsewhere) is a plain
// "sign in again" - the entries stay on the device and replay as that person after the sign-in.
// REAL: auth/session + api/client. FAKED: the network (global fetch) and expo-secure-store.
jest.mock('expo-secure-store', () => {
  const mockVault = new Map<string, string>();
  return {
    __esModule: true,
    WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
    getItemAsync: jest.fn(async (k: string) => mockVault.get(k) ?? null),
    setItemAsync: jest.fn(async (k: string, v: string) => { mockVault.set(k, v); }),
    deleteItemAsync: jest.fn(async (k: string) => { mockVault.delete(k); }),
  };
});

type SessionModule = typeof import('../session');

function json(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/problem+json' } });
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

async function signedInAsync(fetchImpl: jest.Mock): Promise<SessionModule> {
  jest.resetModules();
  (globalThis as { fetch: unknown }).fetch = ((url: RequestInfo | URL, init?: RequestInit) =>
    (String(url).includes('/api/v1/mobile/devices') ? Promise.resolve(json(200, { deviceId: 'dev-1' })) : fetchImpl(url, init))) as typeof fetch;
  const session = require('../session') as SessionModule;
  expect((await session.signInAsync('acme', 'toni@acme.test', 'pw')).status).toBe('signed_in');
  return session;
}

const reasonOf = (s: SessionModule): unknown =>
  (s as unknown as { refreshRefusedReason?: () => unknown }).refreshRefusedReason?.() ?? 'refreshRefusedReason not implemented';

describe('K8-136 F1: the session keeps the reason of a refused refresh', () => {
  test('a 401 the server names user_deactivated reads user_deactivated', async () => {
    const fetchImpl = jest.fn()
      .mockResolvedValueOnce(json(200, tokens('a')))
      .mockResolvedValue(json(401, { status: 401, title: 'Request refused', code: 'user_deactivated' }));
    const session = await signedInAsync(fetchImpl);
    expect(await session.refreshAsync()).toBeNull();
    expect(session.refreshRefused()).toBe(true);
    expect(reasonOf(session)).toBe('user_deactivated');
  });

  test('a 401 the server names device_revoked reads device_revoked', async () => {
    const fetchImpl = jest.fn()
      .mockResolvedValueOnce(json(200, tokens('a')))
      .mockResolvedValue(json(401, { status: 401, title: 'Request refused', code: 'device_revoked' }));
    const session = await signedInAsync(fetchImpl);
    expect(await session.refreshAsync()).toBeNull();
    expect(reasonOf(session)).toBe('device_revoked');
  });

  test('a plain 401 (expiry, IP allow-list, an ended session) reads sign_in_again - never a deactivation', async () => {
    const fetchImpl = jest.fn()
      .mockResolvedValueOnce(json(200, tokens('a')))
      .mockResolvedValue(json(401, { status: 401, title: 'Not signed in', type: 'urn:wrenchwell:problem:unauthenticated' }));
    const session = await signedInAsync(fetchImpl);
    expect(await session.refreshAsync()).toBeNull();
    expect(session.refreshRefused()).toBe(true); // the no-loop latch still holds (W6-I)
    expect(reasonOf(session)).toBe('sign_in_again');
  });

  test('a new sign-in ends the reason with the refusal', async () => {
    const fetchImpl = jest.fn()
      .mockResolvedValueOnce(json(200, tokens('a')))
      .mockResolvedValueOnce(json(401, { status: 401, code: 'user_deactivated' }))
      .mockResolvedValueOnce(json(200, tokens('b')));
    const session = await signedInAsync(fetchImpl);
    expect(await session.refreshAsync()).toBeNull();
    expect((await session.signInAsync('acme', 'toni@acme.test', 'pw')).status).toBe('signed_in');
    expect(session.refreshRefused()).toBe(false);
    expect((session as unknown as { refreshRefusedReason?: () => unknown }).refreshRefusedReason?.()).toBeNull();
  });
});
