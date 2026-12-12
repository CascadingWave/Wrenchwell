// Run 8 R4b R8-40 / DS2 (QA Engineer, tests first, RED): the device-secret client (r4Contract Q4). The quarantine
// intake and the wipe status poll authenticate with X-Device-Id + X-Device-Secret ONLY - never the bearer, even while
// one is live - and go to the same licensee ApiBase as every other call. Mock shape follows session-fix3.test.ts
// (memory vault, fresh module per test, a fetch router by URL).
import { load, type SecretClientModule } from '../../testing/r4Contract';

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

const DeviceRow = '01935a6e-1b2c-7d3e-8f90-abcdefabcdef';
type Seen = { url: string; method: string; headers: Record<string, string>; body?: string };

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
      accessToken: 'live-bearer-5150', accessExpiresAt: new Date(Date.now() + 900_000).toISOString(),
      refreshToken: 'refresh-5150', refreshExpiresAt: new Date(Date.now() + 14 * 86_400_000).toISOString(),
      offlineGrant: payload + '.sig', offlineGrantExpiresAt: new Date(Date.now() + 48 * 3_600_000).toISOString(),
      deviceId: DeviceRow,
    },
  };
}

/** Headers as a plain record whatever form the implementation used (object, Headers, tuple list). */
function plainHeaders(h: HeadersInit | undefined): Record<string, string> {
  if (h === undefined) return {};
  const out: Record<string, string> = {};
  const canon = (k: string) => k.split('-').map(p => p.charAt(0).toUpperCase() + p.slice(1).toLowerCase()).join('-');
  if (typeof Headers !== 'undefined' && h instanceof Headers) { h.forEach((v, k) => { out[canon(k)] = v; }); return out; }
  if (Array.isArray(h)) { for (const [k, v] of h) out[canon(k)] = v; return out; }
  for (const [k, v] of Object.entries(h)) out[canon(k)] = v;
  return out;
}

function world(): { seen: Seen[]; session: typeof import('../../auth/session') } {
  jest.resetModules();
  (jest.requireMock('expo-secure-store') as { __vault: Map<string, string> }).__vault.clear();
  const seen: Seen[] = [];
  (globalThis as { fetch: unknown }).fetch = (async (url: RequestInfo | URL, init?: RequestInit) => {
    const u = String(url);
    seen.push({ url: u, method: init?.method ?? 'GET', headers: plainHeaders(init?.headers), body: init?.body as string | undefined });
    if (u.includes('/mobile/auth/sign-in')) return json(200, tokensBody());
    if (u.endsWith('/api/v1/mobile/devices')) return json(200, { deviceId: DeviceRow, deviceSecret: 'device-secret-77' });
    if (u.includes('/status')) return json(200, { status: 'ok', finalSync: false, finalSyncWindowSeconds: 0 });
    if (u.includes('/sync/quarantine')) return json(200, { status: 'received', held: 1 });
    return json(404, {});
  }) as typeof fetch;
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const session = require('../../auth/session') as typeof import('../../auth/session');
  return { seen, session };
}

const secretClient = () => load<SecretClientModule>('../secretClient', 'MOB-20 / R8-40');

describe('R8-40: device-secret calls carry the device secret and NEVER the bearer', () => {
  test('signed in with a live bearer: the status poll sends X-Device-Id + X-Device-Secret and no Authorization', async () => {
    const { seen, session } = world();
    expect((await session.signInAsync('acme', 'tess@acme.test', 'correct horse')).status).toBe('signed_in');
    expect(session.hasAccess()).toBe(true);
    seen.length = 0;

    const res = await secretClient().deviceSecretSendAsync('GET', `/api/v1/mobile/devices/${DeviceRow}/status`);

    expect(res.kind).toBe('ok');
    expect(seen).toHaveLength(1);
    const h = seen[0].headers;
    expect(seen[0].url).toContain(`/api/v1/mobile/devices/${DeviceRow}/status`);
    expect(h['X-Device-Id']).toBe(DeviceRow);
    expect(h['X-Device-Secret']).toBe('device-secret-77');
    expect(Object.keys(h).map(k => k.toLowerCase())).not.toContain('authorization');
    expect(JSON.stringify(seen[0])).not.toContain('live-bearer-5150');
  });

  test('the intake POST carries the JSON body with the same two headers', async () => {
    const { seen, session } = world();
    await session.signInAsync('acme', 'tess@acme.test', 'correct horse');
    seen.length = 0;

    await secretClient().deviceSecretSendAsync('POST', '/api/v1/mobile/sync/quarantine', { items: [{ opId: 'op-1' }] });

    expect(seen).toHaveLength(1);
    expect(seen[0].method).toBe('POST');
    expect(seen[0].headers['X-Device-Secret']).toBe('device-secret-77');
    expect(JSON.parse(seen[0].body ?? '{}')).toEqual({ items: [{ opId: 'op-1' }] });
    expect(Object.keys(seen[0].headers).map(k => k.toLowerCase())).not.toContain('authorization');
  });

  test('the device-secret call goes to the SAME host as the session client (the licensee server only)', async () => {
    const { seen, session } = world();
    await session.signInAsync('acme', 'tess@acme.test', 'correct horse');
    const signInUrl = seen.find(s => s.url.includes('/mobile/auth/sign-in'))!.url;
    seen.length = 0;

    await secretClient().deviceSecretSendAsync('GET', `/api/v1/mobile/devices/${DeviceRow}/status`);
    const base = signInUrl.slice(0, signInUrl.indexOf('/api/v1/'));
    expect(seen[0].url.startsWith(base + '/api/v1/')).toBe(true);
  });

  test('no stored secret: answers 401 without sending anything', async () => {
    const { seen } = world();
    const res = await secretClient().deviceSecretSendAsync('GET', `/api/v1/mobile/devices/${DeviceRow}/status`);
    expect(res.kind === 'problem' && res.status === 401).toBe(true);
    expect(seen).toHaveLength(0);
  });
});
