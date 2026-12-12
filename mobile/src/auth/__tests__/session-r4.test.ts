// Run 8 R4b (QA Engineer, tests first, RED): the R4 session additions (r4Contract Q9).
//   PLT-53-R8 / MOB-22: badgeSignInAsync -> POST /mobile/auth/badge {organization, code, pin, device}; every refusal is
//     the server's generic 401 -> 'failed' (a locked badge 423 -> 'locked'), no tokens; success accepts the tokens and
//     sessionKind() answers 'badge' (the operator's my day keys off it).
//   MOB-29-AC2 / R8-49 / K8-54(c): a RELEASE build with a non-https server address: importing the session NEVER throws;
//     apiBaseProblem() answers EXACTLY "This build needs an https server address"; nothing is sent.
//   MOB-20-AC4 / R8-41: eraseDeviceKeysAsync leaves no 'ww.' keystore entry.
// Mock shape follows session-fix3.test.ts (memory vault, fresh module per test, a fetch router by URL).
import { fn } from '../../testing/r4Contract';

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
type Seen = { url: string; method: string; body?: string };
const DeviceRow = '01935a6e-1b2c-7d3e-8f90-abcdefabcdef';

function json(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), { status, headers: { 'Content-Type': 'application/json' } });
}

function tokensBody() {
  const iat = Math.floor(Date.now() / 1000);
  const payload = Buffer.from(JSON.stringify({ u: 'u1', d: 'd1', iat, exp: iat + 48 * 3600 }), 'utf8')
    .toString('base64').replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
  return {
    status: 'signed_in',
    tokens: {
      accessToken: 'badge-access-1', accessExpiresAt: new Date(Date.now() + 900_000).toISOString(),
      refreshToken: 'badge-refresh-1', refreshExpiresAt: new Date(Date.now() + 14 * 86_400_000).toISOString(),
      offlineGrant: payload + '.sig', offlineGrantExpiresAt: new Date(Date.now() + 48 * 3_600_000).toISOString(),
      deviceId: DeviceRow,
    },
  };
}

const vault = () => (jest.requireMock('expo-secure-store') as { __vault: Map<string, string> }).__vault;
const savedDev = (globalThis as { __DEV__?: boolean }).__DEV__;
const savedBase = process.env.EXPO_PUBLIC_API_BASE;

function fresh(badgeAnswer: () => Response = () => json(200, tokensBody())): { session: SessionModule; seen: Seen[] } {
  jest.resetModules();
  vault().clear();
  const seen: Seen[] = [];
  (globalThis as { fetch: unknown }).fetch = (async (url: RequestInfo | URL, init?: RequestInit) => {
    const u = String(url);
    seen.push({ url: u, method: init?.method ?? 'GET', body: init?.body as string | undefined });
    if (u.includes('/mobile/auth/badge')) return badgeAnswer();
    if (u.includes('/mobile/auth/sign-in')) return json(200, tokensBody());
    if (u.endsWith('/api/v1/mobile/devices')) return json(200, { deviceId: DeviceRow, deviceSecret: 'secret-1' });
    return json(200, {});
  }) as typeof fetch;
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  return { session: require('../session') as SessionModule, seen };
}

afterEach(() => {
  (globalThis as { __DEV__?: boolean }).__DEV__ = savedDev;
  if (savedBase === undefined) delete process.env.EXPO_PUBLIC_API_BASE;
  else process.env.EXPO_PUBLIC_API_BASE = savedBase;
});

type BadgeSignIn = (organization: string, code: string, pin: string) => Promise<{ status: string }>;

describe('PLT-53-R8: badge + PIN sign-in on the device', () => {
  test('POSTs /mobile/auth/badge with the code, the PIN and the device; tokens are accepted; sessionKind is badge', async () => {
    const { session, seen } = fresh();
    const step = await fn<BadgeSignIn>(session, 'badgeSignInAsync', 'PLT-53-R8')('acme', '7K3QH9M2XR4TV8N6PB5W', '4829');

    expect(step.status).toBe('signed_in');
    const call = seen.find(s => s.url.includes('/api/v1/mobile/auth/badge'));
    expect(call?.method).toBe('POST');
    const body = JSON.parse(call?.body ?? '{}') as { organization?: string; code?: string; pin?: string; device?: { installId?: string; platform?: string } };
    expect(body).toEqual(expect.objectContaining({ organization: 'acme', code: '7K3QH9M2XR4TV8N6PB5W', pin: '4829' }));
    expect(body.device?.installId).toBeTruthy();
    expect(body.device?.platform).toBeTruthy();
    expect(session.hasAccess()).toBe(true);
    expect(fn<() => string>(session, 'sessionKind', 'PLT-53-R8')()).toBe('badge');
  });

  test('a wrong PIN and an unknown badge (both the generic 401) answer the SAME failed step and give no tokens', async () => {
    const generic = () => json(401, { status: 'failed', detail: 'We could not sign you in with that badge.' });
    const a = fresh(generic);
    const wrongPin = await fn<BadgeSignIn>(a.session, 'badgeSignInAsync', 'PLT-53-R8')('acme', '7K3QH9M2XR4TV8N6PB5W', '0000');
    expect(a.session.hasAccess()).toBe(false);
    const b = fresh(generic);
    const unknown = await fn<BadgeSignIn>(b.session, 'badgeSignInAsync', 'PLT-53-R8')('acme', '00000000000000000000', '4829');

    expect(wrongPin).toEqual({ status: 'failed' });
    expect(unknown).toEqual(wrongPin);
    expect(b.session.hasAccess()).toBe(false);
  });

  test('a locked badge (423) answers locked', async () => {
    const { session } = fresh(() => json(423, { status: 'locked', detail: 'This badge is locked. Ask a supervisor to unlock it.' }));
    const step = await fn<BadgeSignIn>(session, 'badgeSignInAsync', 'PLT-53-R8')('acme', '7K3QH9M2XR4TV8N6PB5W', '4829');
    expect(step.status).toBe('locked');
    expect(session.hasAccess()).toBe(false);
  });

  test('a password sign-in answers sessionKind password', async () => {
    const { session } = fresh();
    await session.signInAsync('acme', 'tess@acme.test', 'correct horse');
    expect(fn<() => string>(session, 'sessionKind', 'PLT-53-R8')()).toBe('password');
  });
});

describe('MOB-29-AC2 / R8-49: a release build refuses a non-https server address at app START', () => {
  const release = (base: string) => {
    (globalThis as { __DEV__?: boolean }).__DEV__ = false;
    process.env.EXPO_PUBLIC_API_BASE = base;
  };

  test('importing the session with http://10.0.0.5:5420 in a release build does NOT throw (K8-54 c)', () => {
    release('http://10.0.0.5:5420');
    expect(() => fresh()).not.toThrow();
  });

  test('apiBaseProblem() answers EXACTLY "This build needs an https server address"', () => {
    release('http://10.0.0.5:5420');
    const { session } = fresh();
    expect(fn<() => string | null>(session, 'apiBaseProblem', 'MOB-29')()).toBe('This build needs an https server address');
  });

  test('localhost is refused in a release build too (development builds only, R8-49)', () => {
    release('http://127.0.0.1:5422');
    const { session } = fresh();
    expect(fn<() => string | null>(session, 'apiBaseProblem', 'MOB-29')()).toBe('This build needs an https server address');
  });

  test('with the problem, a sign-in sends NOTHING', async () => {
    release('http://10.0.0.5:5420');
    const { session, seen } = fresh();
    const step = await session.signInAsync('acme', 'tess@acme.test', 'correct horse').catch(() => ({ status: 'failed' }));
    expect(step.status).not.toBe('signed_in');
    expect(seen).toHaveLength(0);
  });

  test('an https address in a release build has no problem', () => {
    release('https://cmms.example.test');
    const { session } = fresh();
    expect(fn<() => string | null>(session, 'apiBaseProblem', 'MOB-29')()).toBeNull();
  });

  test('a development build may use http localhost (no problem)', () => {
    (globalThis as { __DEV__?: boolean }).__DEV__ = true;
    process.env.EXPO_PUBLIC_API_BASE = 'http://127.0.0.1:5422';
    const { session } = fresh();
    expect(fn<() => string | null>(session, 'apiBaseProblem', 'MOB-29')()).toBeNull();
  });
});

describe('MOB-20-AC4 / R8-41: the keystore erase', () => {
  test('eraseDeviceKeysAsync leaves no ww.* entry (tokens, device id, device secret, grant, install id, PIN)', async () => {
    const { session } = fresh();
    await session.signInAsync('acme', 'tess@acme.test', 'correct horse');
    vault().set('ww.pin.verifier', 'v1');
    vault().set('ww.pin.failures', '2');
    vault().set('ww.push.registration', 'reg-1');
    expect([...vault().keys()].filter(k => k.startsWith('ww.')).length).toBeGreaterThanOrEqual(5);

    await fn<() => Promise<void>>(session, 'eraseDeviceKeysAsync', 'MOB-20')();

    expect([...vault().keys()].filter(k => k.startsWith('ww.'))).toEqual([]);
    expect(session.hasAccess()).toBe(false);
  });
});
