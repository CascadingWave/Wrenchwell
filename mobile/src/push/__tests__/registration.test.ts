// K8-124 (disclosed): unregister is now POST /api/v1/mobile/push/registrations/{id}/unregister (PLT-23-AC2: no DELETE route). Was: DELETE /api/v1/mobile/push/registrations/{id}; the assertions below match the POST .../unregister.
// Run 8 R4b MOB-14 (QA Engineer, tests first, RED): the push registration module (r4Contract Q1). The token is
// registered with the LICENSEE server only (AC1) - every call goes through the session client, the global fetch is
// never touched. K8-63(2)/(3) (amended after the Developer's ruling): the provider comes from GET /mobile/config
// `pushProvider` (null = push off -> no registration at all); the token source follows it - expo ->
// getExpoPushTokenAsync, fcm_apns / cw_relay -> getDevicePushTokenAsync (Expo's host never asked), fake -> NO OS token
// (a local fake token, dev/test only, AC4). A changed token re-registers; sign-out unregisters.
// K8-124 (disclosed): DELETE route replaced by POST .../unregister (PLT-23 AC2).
import { load, type PushRegistrationModule } from '../../testing/r4Contract';

// the vault lives OUTSIDE the factory so an isolated (restarted) module registry sees the same keystore
const mockVault = new Map<string, string>();
jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async (k: string) => mockVault.get(k) ?? null),
  setItemAsync: jest.fn(async (k: string, v: string) => { mockVault.set(k, v); }),
  deleteItemAsync: jest.fn(async (k: string) => { mockVault.delete(k); }),
}));

const mockPermission = { get: jest.fn(), request: jest.fn() };
const mockExpoToken = jest.fn();
const mockDeviceToken = jest.fn();
let mockTokenListener: ((t: { type: string; data: string }) => void) | null = null;
jest.mock('expo-notifications', () => ({
  __esModule: true,
  getPermissionsAsync: (...a: unknown[]) => mockPermission.get(...a),
  requestPermissionsAsync: (...a: unknown[]) => mockPermission.request(...a),
  getExpoPushTokenAsync: (...a: unknown[]) => mockExpoToken(...a),
  getDevicePushTokenAsync: (...a: unknown[]) => mockDeviceToken(...a),
  addPushTokenListener: (cb: (t: { type: string; data: string }) => void) => {
    mockTokenListener = cb;
    return { remove: () => { mockTokenListener = null; } };
  },
  setBadgeCountAsync: jest.fn(),
}));

type Call = { method: string; path: string; body?: unknown };
const mockCalls: Call[] = [];
let mockAnswerId = 'reg-0001';
let mockConfig: Record<string, unknown> = {};
jest.mock('../../auth/session', () => ({
  __esModule: true,
  ...jest.requireActual('../../auth/session'),
  deviceRowIdAsync: async () => 'dev-row-42',
  client: () => ({
    post: async (path: string, body?: unknown) => {
      mockCalls.push({ method: 'POST', path, body });
      return { kind: 'ok', status: 200, body: { id: mockAnswerId }, replayed: false };
    },
    send: async (method: string, path: string, o?: { body?: unknown }) => {
      mockCalls.push({ method, path, body: o?.body });
      // Was: return { kind: 'ok', status: method === 'DELETE' ? 204 : 200, body: method === 'POST' ? { id: mockAnswerId } : undefined, replayed: false };
      const unreg = path.endsWith('/unregister');
      return { kind: 'ok', status: unreg ? 204 : 200, body: method === 'POST' && !unreg ? { id: mockAnswerId } : undefined, replayed: false };
    },
    get: async (path: string) => {
      mockCalls.push({ method: 'GET', path });
      return { kind: 'ok', status: 200, body: path === '/api/v1/mobile/config' ? mockConfig : {}, replayed: false };
    },
    put: async (path: string, body?: unknown) => { mockCalls.push({ method: 'PUT', path, body }); return { kind: 'ok', status: 200, body: {}, replayed: false }; },
  }),
}));

const mockFetch = jest.fn();
const reg = () => load<PushRegistrationModule>('../registration', 'MOB-14');
const registrations = () => mockCalls.filter(c => c.path.startsWith('/api/v1/mobile/push/registrations'));

beforeEach(() => {
  mockCalls.length = 0;
  mockAnswerId = 'reg-0001';
  mockTokenListener = null;
  mockPermission.get.mockReset().mockResolvedValue({ status: 'granted', granted: true });
  mockPermission.request.mockReset().mockResolvedValue({ status: 'granted', granted: true });
  mockExpoToken.mockReset().mockResolvedValue({ type: 'expo', data: 'ExponentPushToken[aaaa]' });
  mockDeviceToken.mockReset().mockResolvedValue({ type: 'android', data: 'fcm-token-1111' });
  mockFetch.mockReset();
  (globalThis as { fetch: unknown }).fetch = mockFetch;
  mockVault.clear();
  mockConfig = { pushProvider: null, mode: 'personal', workstationIdleMinutes: 5 };
});

describe('MOB-14-AC1: opt in and register with the licensee server only', () => {
  test("provider 'fcm_apns': the device token is posted to /mobile/push/registrations with the device ROW id", async () => {
    const out = await reg().registerPushAsync({ provider: 'fcm_apns' });

    expect(out).toEqual({ status: 'registered', registrationId: 'reg-0001' });
    expect(registrations()).toHaveLength(1);
    const call = registrations()[0];
    expect(call.method).toBe('POST');
    expect(call.path).toBe('/api/v1/mobile/push/registrations');
    expect(call.body).toEqual(expect.objectContaining({ deviceId: 'dev-row-42', provider: 'fcm_apns', token: 'fcm-token-1111' }));
    expect(['ios', 'android', 'web']).toContain((call.body as { platform?: string }).platform);
  });

  test("provider 'fcm_apns' never asks the Expo token service and never touches the global fetch (no other host)", async () => {
    await reg().registerPushAsync({ provider: 'fcm_apns' });

    expect(mockExpoToken).not.toHaveBeenCalled();
    expect(mockFetch).not.toHaveBeenCalled(); // every byte rides the session client (the licensee's ApiBase)
    expect(mockCalls.every(c => c.path.startsWith('/api/v1/'))).toBe(true);
  });

  test("provider 'expo' uses the Expo push token and names the provider 'expo'", async () => {
    await reg().registerPushAsync({ provider: 'expo' });

    expect(mockExpoToken).toHaveBeenCalled();
    expect(registrations()[0].body).toEqual(expect.objectContaining({ provider: 'expo', token: 'ExponentPushToken[aaaa]' }));
  });

  test('a permission the user denies registers nothing', async () => {
    mockPermission.get.mockResolvedValue({ status: 'undetermined', granted: false });
    mockPermission.request.mockResolvedValue({ status: 'denied', granted: false });

    const out = await reg().registerPushAsync({ provider: 'fcm_apns' });

    expect(out).toEqual({ status: 'denied' });
    expect(mockDeviceToken).not.toHaveBeenCalled();
    expect(registrations()).toHaveLength(0);
  });

  test('a failed POST answers failed and stores no registration id', async () => {
    const m = reg();
    // the client mock answers ok; this one registration's POST fails instead
    const session = jest.requireMock('../../auth/session') as { client: () => unknown };
    const original = session.client;
    session.client = () => ({
      post: async () => ({ kind: 'problem', status: 404, problem: { status: 404 }, replayed: false }),
      send: async () => ({ kind: 'problem', status: 404, problem: { status: 404 }, replayed: false }),
    });
    try {
      const out = await m.registerPushAsync({ provider: 'fcm_apns' });
      expect(out).toEqual({ status: 'failed' });
    } finally {
      session.client = original;
    }

    await m.unregisterPushAsync();
    // Was: expect(mockCalls.filter(c => c.method === 'DELETE')).toHaveLength(0); // nothing to unregister
    expect(mockCalls.filter(c => c.method === 'DELETE' || c.path.endsWith('/unregister'))).toHaveLength(0); // nothing to unregister
  });
});

describe('MOB-14-AC4 / K8-63(2,3): the provider comes from the server config; fake requests no OS token', () => {
  test("provider 'fake': NO OS token is requested (neither token API); any registration is a local fake token", async () => {
    const out = await reg().registerPushAsync({ provider: 'fake' });

    expect(['registered', 'not_requested']).toContain(out.status);
    expect(mockExpoToken).not.toHaveBeenCalled();
    expect(mockDeviceToken).not.toHaveBeenCalled();
    for (const c of registrations()) expect((c.body as { provider?: string }).provider).toBe('fake');
  });

  test('pushProvider null in GET /mobile/config (push off): no permission prompt, no token, no registration', async () => {
    const out = await reg().registerPushAsync();

    expect(out).toEqual({ status: 'not_requested' });
    expect(mockCalls.some(c => c.method === 'GET' && c.path === '/api/v1/mobile/config')).toBe(true);
    expect(mockPermission.request).not.toHaveBeenCalled();
    expect(mockExpoToken).not.toHaveBeenCalled();
    expect(mockDeviceToken).not.toHaveBeenCalled();
    expect(registrations()).toHaveLength(0);
  });

  test("the provider comes from GET /mobile/config when none is passed (fcm_apns -> the device token)", async () => {
    mockConfig = { pushProvider: 'fcm_apns', mode: 'personal' };
    const out = await reg().registerPushAsync();

    expect(out).toEqual({ status: 'registered', registrationId: 'reg-0001' });
    expect(registrations()[0].body).toEqual(expect.objectContaining({ provider: 'fcm_apns', token: 'fcm-token-1111' }));
    expect(mockExpoToken).not.toHaveBeenCalled();
  });

  test("config cw_relay -> the device token, provider cw_relay, Expo's token service never asked", async () => {
    mockConfig = { pushProvider: 'cw_relay', mode: 'personal' };
    await reg().registerPushAsync();

    expect(mockDeviceToken).toHaveBeenCalled();
    expect(mockExpoToken).not.toHaveBeenCalled();
    expect(registrations()[0].body).toEqual(expect.objectContaining({ provider: 'cw_relay', token: 'fcm-token-1111' }));
  });

  test('config expo -> the Expo push token (the licensee chose that relay)', async () => {
    mockConfig = { pushProvider: 'expo', mode: 'personal' };
    await reg().registerPushAsync();

    expect(mockExpoToken).toHaveBeenCalled();
    expect(mockDeviceToken).not.toHaveBeenCalled();
    expect(registrations()[0].body).toEqual(expect.objectContaining({ provider: 'expo' }));
  });

  test('a build variable never decides the provider (K8-63 2): EXPO_PUBLIC_PUSH_PROVIDER is ignored when config says null', async () => {
    process.env.EXPO_PUBLIC_PUSH_PROVIDER = 'fcm_apns';
    try {
      expect(await reg().registerPushAsync()).toEqual({ status: 'not_requested' });
      expect(registrations()).toHaveLength(0);
    } finally {
      delete process.env.EXPO_PUBLIC_PUSH_PROVIDER;
    }
  });
});

describe('MOB-14: a changed token re-registers; sign-out unregisters', () => {
  test('watchPushToken: a NEW token posts again with that token; the same token posts nothing', async () => {
    const m = reg();
    await m.registerPushAsync({ provider: 'fcm_apns' });
    const stop = m.watchPushToken({ provider: 'fcm_apns' });
    expect(mockTokenListener).not.toBeNull();

    mockAnswerId = 'reg-0002';
    mockTokenListener!({ type: 'android', data: 'fcm-token-2222' });
    await new Promise(r => setTimeout(r, 0));
    await new Promise(r => setTimeout(r, 0));
    const posts = registrations().filter(c => c.method === 'POST');
    expect(posts).toHaveLength(2);
    expect(posts[1].body).toEqual(expect.objectContaining({ token: 'fcm-token-2222', deviceId: 'dev-row-42' }));

    mockTokenListener!({ type: 'android', data: 'fcm-token-2222' });
    await new Promise(r => setTimeout(r, 0));
    expect(registrations().filter(c => c.method === 'POST')).toHaveLength(2);
    stop();
  });

  // Was: test('unregisterPushAsync DELETEs the registration the server answered', async () => {
  test('unregisterPushAsync POSTs .../unregister for the registration the server answered (never a DELETE)', async () => {
    const m = reg();
    await m.registerPushAsync({ provider: 'fcm_apns' });
    await m.unregisterPushAsync();

    // Was: const deletes = mockCalls.filter(c => c.method === 'DELETE'); expect(deletes).toHaveLength(1);
    // Was: expect(deletes[0].path).toBe('/api/v1/mobile/push/registrations/reg-0001');
    expect(mockCalls.filter(c => c.method === 'DELETE')).toHaveLength(0);
    const unregs = mockCalls.filter(c => c.method === 'POST' && c.path.endsWith('/unregister'));
    expect(unregs).toHaveLength(1);
    expect(unregs[0].path).toBe('/api/v1/mobile/push/registrations/reg-0001/unregister');
  });

  test('the registration id survives a restart (keystore): a fresh module still unregisters it', async () => {
    await reg().registerPushAsync({ provider: 'fcm_apns' });
    let fresh: PushRegistrationModule | undefined;
    jest.isolateModules(() => { fresh = load<PushRegistrationModule>('../registration', 'MOB-14'); });
    await fresh!.unregisterPushAsync();

    // Was: expect(mockCalls.filter(c => c.method === 'DELETE').map(c => c.path)).toEqual(['/api/v1/mobile/push/registrations/reg-0001']);
    expect(mockCalls.filter(c => c.method === 'POST' && c.path.endsWith('/unregister')).map(c => c.path)).toEqual(['/api/v1/mobile/push/registrations/reg-0001/unregister']);
  });
});
