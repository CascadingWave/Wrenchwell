// Run 17 R3 FX17-22 (QA Engineer, focused pin): push works only when the organization's server names a provider.
// When GET /api/v1/mobile/config answers pushProvider null (or no/unknown provider), the app asks NO OS permission,
// requests no token, follows no token changes and posts no registration. Existing registration.test.ts already
// covers the null case (MOB-14-AC4 / K8-63); this file pins it for FX17-22 with the same mock shape.
import { load, type PushRegistrationModule } from '../../testing/r4Contract';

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
const mockAddListener = jest.fn(() => ({ remove: () => undefined }));
jest.mock('expo-notifications', () => ({
  __esModule: true,
  getPermissionsAsync: (...a: unknown[]) => mockPermission.get(...a),
  requestPermissionsAsync: (...a: unknown[]) => mockPermission.request(...a),
  getExpoPushTokenAsync: (...a: unknown[]) => mockExpoToken(...a),
  getDevicePushTokenAsync: (...a: unknown[]) => mockDeviceToken(...a),
  addPushTokenListener: (...a: unknown[]) => mockAddListener(...(a as [])),
  setBadgeCountAsync: jest.fn(),
}));

type Call = { method: string; path: string; body?: unknown };
const mockCalls: Call[] = [];
let mockConfig: Record<string, unknown> = {};
jest.mock('../../auth/session', () => ({
  __esModule: true,
  ...jest.requireActual('../../auth/session'),
  deviceRowIdAsync: async () => 'dev-row-42',
  client: () => ({
    post: async (path: string, body?: unknown) => { mockCalls.push({ method: 'POST', path, body }); return { kind: 'ok', status: 200, body: { id: 'reg-1' }, replayed: false }; },
    send: async (method: string, path: string, o?: { body?: unknown }) => { mockCalls.push({ method, path, body: o?.body }); return { kind: 'ok', status: 200, body: { id: 'reg-1' }, replayed: false }; },
    get: async (path: string) => { mockCalls.push({ method: 'GET', path }); return { kind: 'ok', status: 200, body: path === '/api/v1/mobile/config' ? mockConfig : {}, replayed: false }; },
    put: async (path: string, body?: unknown) => { mockCalls.push({ method: 'PUT', path, body }); return { kind: 'ok', status: 200, body: {}, replayed: false }; },
  }),
}));

const mockFetch = jest.fn();
const reg = () => load<PushRegistrationModule>('../registration', 'FX17-22');
const writes = () => mockCalls.filter(c => c.method !== 'GET');

beforeEach(() => {
  mockCalls.length = 0;
  mockVault.clear();
  mockPermission.get.mockReset().mockResolvedValue({ status: 'undetermined', granted: false });
  mockPermission.request.mockReset().mockResolvedValue({ status: 'granted', granted: true });
  mockExpoToken.mockReset().mockResolvedValue({ type: 'expo', data: 'ExponentPushToken[aaaa]' });
  mockDeviceToken.mockReset().mockResolvedValue({ type: 'android', data: 'fcm-token-1111' });
  mockAddListener.mockClear();
  mockFetch.mockReset();
  (globalThis as { fetch: unknown }).fetch = mockFetch;
});

function assertNothingAskedOrSent(): void {
  expect(mockPermission.get).not.toHaveBeenCalled();
  expect(mockPermission.request).not.toHaveBeenCalled();
  expect(mockExpoToken).not.toHaveBeenCalled();
  expect(mockDeviceToken).not.toHaveBeenCalled();
  expect(writes()).toHaveLength(0);
  expect(mockFetch).not.toHaveBeenCalled();
}

describe('FX17-22: no push provider on the server -> no OS permission, no registration', () => {
  test.each([
    ['pushProvider null', { pushProvider: null, mode: 'personal' }],
    ['pushProvider absent', { mode: 'personal' }],
    ['pushProvider unknown', { pushProvider: 'carrier-pigeon', mode: 'personal' }],
  ])('%s: registerPushAsync answers not_requested and asks/sends nothing', async (_label, config) => {
    mockConfig = config;
    const out = await reg().registerPushAsync();
    expect(out).toEqual({ status: 'not_requested' });
    expect(mockCalls.some(c => c.method === 'GET' && c.path === '/api/v1/mobile/config')).toBe(true);
    assertNothingAskedOrSent();
  });

  test('pushProvider null: watchPushToken follows no OS token changes', async () => {
    mockConfig = { pushProvider: null, mode: 'personal' };
    const stop = reg().watchPushToken();
    await new Promise(r => setTimeout(r, 0));
    stop();
    expect(mockAddListener).not.toHaveBeenCalled();
    assertNothingAskedOrSent();
  });
});
