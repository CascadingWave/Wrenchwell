// Run 17 R3 FX17-21 (QA Engineer, tests first, RED) - F1910 (RS, identity): the mobile server address is set per
// adopter build (EXPO_PUBLIC_API_BASE through the build profile). A RELEASE build with NO address has no localhost
// fallback: apiBaseProblem() answers EXACTLY ServerAddressMissingMessage and nothing is sent (guardedFetch refuses).
// A development build keeps the http://127.0.0.1:5422 fallback; a release https base has no problem; a release http
// base keeps HttpsRequiredMessage. There is no runtime address field (not testable here; F1910).
// Mock shape follows session-r4.test.ts (memory vault, fresh module per test, __DEV__ + env toggled, restored after).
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
type Seen = { url: string; method: string };

const Missing = 'This build has no server address. The organization that installs the app sets it when it builds the app.';
const Https = 'This build needs an https server address';

const vault = () => (jest.requireMock('expo-secure-store') as { __vault: Map<string, string> }).__vault;
const savedDev = (globalThis as { __DEV__?: boolean }).__DEV__;
const savedBase = process.env.EXPO_PUBLIC_API_BASE;

function fresh(): { session: SessionModule; seen: Seen[] } {
  jest.resetModules();
  vault().clear();
  const seen: Seen[] = [];
  (globalThis as { fetch: unknown }).fetch = (async (url: RequestInfo | URL, init?: RequestInit) => {
    seen.push({ url: String(url), method: init?.method ?? 'GET' });
    return new Response('{}', { status: 200, headers: { 'Content-Type': 'application/json' } });
  }) as typeof fetch;
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  return { session: require('../session') as SessionModule, seen };
}

function build(dev: boolean, base: string | undefined): void {
  (globalThis as { __DEV__?: boolean }).__DEV__ = dev;
  if (base === undefined) delete process.env.EXPO_PUBLIC_API_BASE;
  else process.env.EXPO_PUBLIC_API_BASE = base;
}

const missingMessage = (s: SessionModule): unknown => (s as unknown as Record<string, unknown>).ServerAddressMissingMessage;

afterEach(() => {
  (globalThis as { __DEV__?: boolean }).__DEV__ = savedDev;
  if (savedBase === undefined) delete process.env.EXPO_PUBLIC_API_BASE;
  else process.env.EXPO_PUBLIC_API_BASE = savedBase;
});

describe('FX17-21 / F1910: the server address is set per adopter build', () => {
  test('session.ts exports ServerAddressMissingMessage with the exact text', () => {
    build(true, 'http://127.0.0.1:5422');
    const { session } = fresh();
    expect(missingMessage(session)).toBe(Missing);
  });

  test('a RELEASE build with NO EXPO_PUBLIC_API_BASE answers the server-address-missing problem (not the https one)', () => {
    build(false, undefined);
    const { session } = fresh();
    expect(session.apiBaseProblem()).toBe(Missing);
    expect(session.apiBaseProblem()).not.toBe(Https);
  });

  test('a RELEASE build with an EMPTY EXPO_PUBLIC_API_BASE is the same as missing', () => {
    build(false, '');
    const { session } = fresh();
    expect(session.apiBaseProblem()).toBe(Missing);
  });

  test('a RELEASE build with no address never falls back to localhost (ApiBase is not 127.0.0.1)', () => {
    build(false, undefined);
    const { session } = fresh();
    expect(session.ApiBase).not.toContain('127.0.0.1');
    expect(session.ApiBase).not.toContain('localhost');
  });

  test('importing the session in a release build with no address does NOT throw', () => {
    build(false, undefined);
    expect(() => fresh()).not.toThrow();
  });

  test('a RELEASE build with no address: guardedFetch refuses and a sign-in sends NOTHING', async () => {
    build(false, undefined);
    const { session, seen } = fresh();
    expect(session.guardedFetch()).toBeDefined();
    const step = await session.signInAsync('acme', 'tess@acme.test', 'correct horse').catch(() => ({ status: 'failed' }));
    expect(step.status).not.toBe('signed_in');
    expect(seen).toHaveLength(0);
  });

  test('a DEVELOPMENT build with no address keeps the http://127.0.0.1:5422 fallback and has no problem', () => {
    build(true, undefined);
    const { session } = fresh();
    expect(session.ApiBase).toBe('http://127.0.0.1:5422');
    expect(session.apiBaseProblem()).toBeNull();
    expect(session.guardedFetch()).toBeUndefined();
  });

  test('a RELEASE build with an https address has no problem', () => {
    build(false, 'https://cmms.example.test');
    const { session } = fresh();
    expect(session.ApiBase).toBe('https://cmms.example.test');
    expect(session.apiBaseProblem()).toBeNull();
    expect(session.guardedFetch()).toBeUndefined();
  });

  test('a RELEASE build with an http address keeps HttpsRequiredMessage', () => {
    build(false, 'http://10.0.0.5:5420');
    const { session } = fresh();
    expect(session.apiBaseProblem()).toBe(Https);
    expect(session.apiBaseProblem()).toBe(session.HttpsRequiredMessage);
    expect(session.guardedFetch()).toBeDefined();
  });
});
