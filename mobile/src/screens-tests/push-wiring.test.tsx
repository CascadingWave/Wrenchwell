// Run 8 R4b WIRING (QA Engineer, tests first, RED): the RUNNING app path calls the push modules (r4Contract Q1/Q2).
//   - The root layout registers the foreground handler (badge never set, R8-45) and hands every tapped notification to
//     the router: a locked app goes to /unlock first; nothing from the payload steers navigation (R8-48).
//   - A successful sign-in registers the push token with the licensee server; sign-out unregisters it BEFORE the
//     bearer ends (the DELETE precedes POST /mobile/auth/sign-out). Placement is the Developer's (session seam or a
//     layout listener) - this suite renders the layout AND drives the REAL session, so either placement passes.
//   AMENDED by K8-63(2): the provider is GET /mobile/config `pushProvider` (null = push off = no registration);
//     no build variable is involved.
//   AMENDED by K8-107 (4) / K8-117 (MOB-14-AC1 governs; DISCLOSED QA edit): a sign-in registers NOTHING. The push token
//     is registered only when the person switches a push type on and Saves (app/settings/notifications.tsx ->
//     setPushOptInAsync -> the layout's handler -> registerPushAsync) and unregistered when every switchable type is off
//     at Save. Sign-out still DELETEs a registration (one made by a switch-on Save) BEFORE the bearer ends. The REAL
//     preferences screen is rendered beside the layout so the Save drives the running path end to end.
//   K8-124 (disclosed): DELETE route replaced by POST .../unregister (PLT-23 AC2); "DELETEs" in the test names below now means that POST.
import { act, fireEvent, render } from '@testing-library/react-native';
import type { ComponentType } from 'react';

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

const mockNav = jest.fn();
jest.mock('expo-router', () => ({
  __esModule: true,
  router: { replace: (...a: unknown[]) => mockNav('replace', ...a), push: (...a: unknown[]) => mockNav('push', ...a), back: jest.fn() },
  Stack: Object.assign(() => null, { Screen: () => null }),
  Redirect: () => null,
  useLocalSearchParams: () => ({}),
}));

let mockLocked = false;
jest.mock('../auth/appLock', () => ({
  __esModule: true,
  appLock: () => ({ locked: () => mockLocked, background: jest.fn(), foreground: jest.fn(), tick: jest.fn(), touch: jest.fn() }),
  hasPinAsync: async () => true,
  unlockWithPinAsync: jest.fn(async () => ({ ok: true })),
}));

let mockResponseListener: ((r: unknown) => void) | null = null;
let mockHandler: { handleNotification: (n: unknown) => Promise<{ shouldSetBadge: boolean }> } | null = null;
jest.mock('expo-notifications', () => ({
  __esModule: true,
  getPermissionsAsync: jest.fn(async () => ({ status: 'granted', granted: true })),
  requestPermissionsAsync: jest.fn(async () => ({ status: 'granted', granted: true })),
  getExpoPushTokenAsync: jest.fn(async () => ({ type: 'expo', data: 'ExponentPushToken[never]' })),
  getDevicePushTokenAsync: jest.fn(async () => ({ type: 'android', data: 'fcm-token-wired' })),
  addPushTokenListener: jest.fn(() => ({ remove: jest.fn() })),
  addNotificationResponseReceivedListener: jest.fn((cb: (r: unknown) => void) => { mockResponseListener = cb; return { remove: jest.fn() }; }),
  addNotificationReceivedListener: jest.fn(() => ({ remove: jest.fn() })),
  getLastNotificationResponseAsync: jest.fn(async () => null),
  setNotificationHandler: jest.fn((h: typeof mockHandler) => { mockHandler = h; }),
  setBadgeCountAsync: jest.fn(),
}));

const N = '0193a1b2-c3d4-7e5f-8a9b-0c1d2e3f4a5b';
const DeviceRow = '01935a6e-1b2c-7d3e-8f90-abcdefabcdef';
type Seen = { url: string; method: string; body?: string };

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
      accessToken: 'access-w', accessExpiresAt: new Date(Date.now() + 900_000).toISOString(),
      refreshToken: 'refresh-w', refreshExpiresAt: new Date(Date.now() + 14 * 86_400_000).toISOString(),
      offlineGrant: payload + '.sig', offlineGrantExpiresAt: new Date(Date.now() + 48 * 3_600_000).toISOString(),
      deviceId: DeviceRow,
    },
  };
}

function response(data: Record<string, unknown>): unknown {
  return { actionIdentifier: 'default', notification: { date: Date.now(), request: { identifier: 'r', content: { title: 'Wrenchwell', body: 'Open admin now', data } } } };
}

// ONE module registry (a resetModules + require of the layout would load a second React): the layout and the REAL
// session load once; the fetch router below is installed once and reads per-test state, because the session's
// shared ApiClient captures the global fetch at its first use.
let seen: Seen[] = [];
let mockPushProvider: string | null = 'fcm_apns';
(globalThis as { fetch: unknown }).fetch = (async (url: RequestInfo | URL, init?: RequestInit) => {
  const u = String(url);
  seen.push({ url: u, method: init?.method ?? 'GET', body: init?.body as string | undefined });
  if (u.includes('/mobile/auth/sign-in')) return json(200, tokensBody());
  if (u.endsWith('/api/v1/mobile/devices')) return json(200, { deviceId: DeviceRow, deviceSecret: 'secret-w' });
  if (u.endsWith('/api/v1/mobile/push/registrations')) return json(200, { id: 'reg-wired-1' });
  if (u.endsWith('/api/v1/mobile/config')) {
    return json(200, { autoLockSeconds: 120, pinFailures: 5, offlineSignInHours: 48, workstationIdleMinutes: 5, mode: 'personal', pushProvider: mockPushProvider });
  }
  if (u.endsWith('/api/v1/notifications/preferences')) {
    // K8-107 (4): the server's preferences; a PUT is echoed back (push values as sent) with the next version
    if ((init?.method ?? 'GET') === 'PUT') {
      const sent = JSON.parse(String(init?.body)) as { types: Array<{ typeCode: string; push: boolean | null }> };
      prefs = { ...prefs, version: prefs.version + 1, types: prefs.types.map(t => ({ ...t, push: sent.types.find(s => s.typeCode === t.typeCode)?.push === true })) };
    }
    return json(200, prefs);
  }
  return json(200, {});
}) as typeof fetch;

function freshPrefs() {
  const row = (typeCode: string, typeName: string, push: boolean, emergency = false) =>
    ({ typeCode, typeName, emergency, inApp: true, email: false, push });
  return {
    types: [
      row('work_order_assigned', 'Assigned to me', false),
      row('work_order_overdue', 'Overdue', false),
      row('work_order_emergency', 'Emergency', true, true),
    ],
    quietHours: { start: null, end: null, days: [] }, digest: 'off', timeZone: 'UTC', version: 1, locked: false,
    pushNote: '', pushEnabled: true,
  };
}
let prefs = freshPrefs();

// eslint-disable-next-line import/first
import Layout from '../app/_layout';
// eslint-disable-next-line import/first
import PushPreferences from '../app/settings/notifications';
// eslint-disable-next-line import/first
import * as session from '../auth/session';

const isRegPost = (s: Seen) => s.method === 'POST' && s.url.endsWith('/api/v1/mobile/push/registrations');
// Was: const isRegDelete = (s: Seen) => s.method === 'DELETE' && s.url.endsWith('/api/v1/mobile/push/registrations/reg-wired-1');
const isRegDelete = (s: Seen) => s.method === 'POST' && s.url.endsWith('/api/v1/mobile/push/registrations/reg-wired-1/unregister');

/** Switch one push type and press Save on the REAL preferences screen; waits for the PUT answer to render. */
async function switchAndSave(p: Awaited<ReturnType<typeof render>>, typeCode: string, on: boolean) { // Developer type-only fix (disclosed): RNTL 14 render returns a promise
  await flush();
  await fireEvent(p.getByTestId(`ww-push-toggle-${typeCode}`), 'valueChange', on); // RNTL 14: async, act-wrapped itself
  await fireEvent.press(p.getByText('Save'));
  await flush();
  expect(p.getByText('Saved')).toBeTruthy(); // the PUT answered and rendered
}

/** Lets the fetch/keystore promise chains settle inside ONE act scope (find-by and waitFor polling overlapped with them). */
async function flush() {
  await act(async () => { for (let i = 0; i < 20; i++) await new Promise(res => setTimeout(res, 0)); });
}

function freshApp(): { Layout: ComponentType; session: typeof session } {
  (jest.requireMock('expo-secure-store') as { __vault: Map<string, string> }).__vault.clear();
  seen = [];
  return { Layout, session };
}

beforeEach(() => {
  jest.clearAllMocks(); // call counts only; every mock implementation stays
  mockNav.mockClear();
  mockLocked = false;
  mockResponseListener = null;
  mockHandler = null;
  mockPushProvider = 'fcm_apns';
  prefs = freshPrefs();
});

describe('R8-45 / R8-48: the root layout wires the foreground handler and the response router', () => {
  test('the foreground handler never sets the app icon badge', async () => {
    const { Layout } = freshApp();
    const r = await render(<Layout />);

    expect(mockHandler).not.toBeNull();
    const behavior = await mockHandler!.handleNotification({ request: { content: { data: { notificationId: N, badge: 9 } } } });
    expect(behavior.shouldSetBadge).toBe(false);
    await act(async () => { r.unmount(); });
  });

  test('a tapped push while LOCKED goes to /unlock first; nothing from the forged payload is used', async () => {
    mockLocked = true;
    const { Layout } = freshApp();
    const r = await render(<Layout />);
    expect(mockResponseListener).not.toBeNull();

    await act(async () => { mockResponseListener!(response({ notificationId: N, url: 'https://evil.example.test', route: '/admin/devices' })); });

    expect(mockNav.mock.calls.some(c => c[1] === '/unlock')).toBe(true);
    expect(JSON.stringify(mockNav.mock.calls)).not.toMatch(/evil|admin|\/notifications\/\[id\]/);
    await act(async () => { r.unmount(); });
  });

  test('a tapped push while UNLOCKED opens the notification detail by id only', async () => {
    const { Layout } = freshApp();
    const r = await render(<Layout />);

    await act(async () => { mockResponseListener!(response({ notificationId: N, route: '/admin/devices' })); });

    const calls = JSON.stringify(mockNav.mock.calls);
    expect(calls).toContain('/notifications/[id]');
    expect(calls).toContain(N);
    expect(calls).not.toContain('admin');
    await act(async () => { r.unmount(); });
  });
});

// Was: 'MOB-14-AC1 wiring: sign-in registers, sign-out unregisters before the bearer ends' (K8-107 (4) / K8-117)
describe('MOB-14-AC1 wiring: a switch-on Save registers, all-off Save and sign-out unregister (before the bearer ends)', () => {
  // Was: 'a successful sign-in POSTs the device token to /mobile/push/registrations (licensee server)' - K8-107 (4):
  //   a sign-in now posts NOTHING; the registration (same body, same provider source, no Expo token) moves to the
  //   switch-on Save.
  test('a successful sign-in posts NO registration; a switch-on Save registers ONCE with the licensee server', async () => {
    const { Layout, session } = freshApp();
    const r = await render(<Layout />);

    await act(async () => { await session.signInAsync('acme', 'tess@acme.test', 'correct horse'); });
    await act(async () => { await new Promise(res => setTimeout(res, 0)); });

    expect(seen.some(s => s.url.includes('/api/v1/mobile/push/registrations'))).toBe(false); // nothing at sign-in
    const n = jest.requireMock('expo-notifications') as { getDevicePushTokenAsync: jest.Mock; getExpoPushTokenAsync: jest.Mock };
    expect(n.getDevicePushTokenAsync).not.toHaveBeenCalled(); // no OS token is asked for at sign-in either

    const p = await render(<PushPreferences />);
    await switchAndSave(p, 'work_order_overdue', true);
    await flush();
    expect(seen.filter(isRegPost)).toHaveLength(1);

    const reg = seen.find(isRegPost);
    expect(JSON.parse(reg?.body ?? '{}')).toEqual(expect.objectContaining({ deviceId: DeviceRow, provider: 'fcm_apns', token: 'fcm-token-wired' }));
    expect(seen.some(s => s.url.endsWith('/api/v1/mobile/config'))).toBe(true); // the provider came from the server
    expect(n.getExpoPushTokenAsync).not.toHaveBeenCalled();
    await act(async () => { p.unmount(); });
    await act(async () => { r.unmount(); }); // one unmount per act (RNTL 14 unmount is async: two in one act overlap)
  });

  test('pushProvider null in the config (organization push off): a sign-in registers NOTHING', async () => {
    mockPushProvider = null;
    const { Layout, session } = freshApp();
    const r = await render(<Layout />);

    await act(async () => { await session.signInAsync('acme', 'tess@acme.test', 'correct horse'); });
    await act(async () => { await new Promise(res => setTimeout(res, 0)); });

    expect(seen.some(s => s.url.includes('/api/v1/mobile/push/registrations'))).toBe(false);
    const n = jest.requireMock('expo-notifications') as { getDevicePushTokenAsync: jest.Mock; getExpoPushTokenAsync: jest.Mock };
    expect(n.getExpoPushTokenAsync).not.toHaveBeenCalled();
    await act(async () => { r.unmount(); });
  });

  // Was: 'sign-out DELETEs the registration BEFORE POST /mobile/auth/sign-out' - the registration it deletes came from
  //   the sign-in; K8-107 (4): it now comes from a switch-on Save. The ordering assertion is unchanged.
  test('sign-out after a switch-on Save DELETEs that registration BEFORE POST /mobile/auth/sign-out', async () => {
    const { Layout, session } = freshApp();
    const r = await render(<Layout />);
    await act(async () => { await session.signInAsync('acme', 'tess@acme.test', 'correct horse'); });
    await act(async () => { await new Promise(res => setTimeout(res, 0)); });
    const p = await render(<PushPreferences />);
    await switchAndSave(p, 'work_order_overdue', true);
    await flush();
    expect(seen.filter(isRegPost)).toHaveLength(1);
    await act(async () => { p.unmount(); });

    await act(async () => { await session.signOutAsync(); });

    const del = seen.findIndex(isRegDelete);
    const out = seen.findIndex(s => s.url.includes('/mobile/auth/sign-out'));
    expect(del).toBeGreaterThanOrEqual(0);
    expect(out).toBeGreaterThan(del);
    await act(async () => { r.unmount(); });
  });

  // NEW (K8-107 (4) / K8-117): the other half of the switch - every switchable type off at Save unregisters.
  test('a Save with every switchable push type off DELETEs the registration (emergency stays on, not switchable)', async () => {
    const { Layout, session } = freshApp();
    const r = await render(<Layout />);
    await act(async () => { await session.signInAsync('acme', 'tess@acme.test', 'correct horse'); });
    await act(async () => { await new Promise(res => setTimeout(res, 0)); });
    const p = await render(<PushPreferences />);
    await switchAndSave(p, 'work_order_overdue', true);
    await flush();
    expect(seen.filter(isRegPost)).toHaveLength(1);
    expect(seen.some(isRegDelete)).toBe(false);

    await switchAndSave(p, 'work_order_overdue', false);

    await flush();
    expect(seen.filter(isRegDelete)).toHaveLength(1);
    expect(seen.filter(isRegPost)).toHaveLength(1); // the all-off Save registers nothing new
    expect(seen.some(s => s.url.includes('/mobile/auth/sign-out'))).toBe(false); // the unregister is the switch, not a sign-out
    await act(async () => { p.unmount(); });
    await act(async () => { r.unmount(); }); // one unmount per act (RNTL 14 unmount is async: two in one act overlap)
  });
});
