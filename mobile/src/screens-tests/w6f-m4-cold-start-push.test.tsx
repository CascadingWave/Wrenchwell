// Run 8 GATE 4 FIX ROUND W6-F (QA Engineer, tests first, RED): K8-109 M4 (CSE MR8-26, proposed Tier 1). The app lock starts
// UNLOCKED in a new process (auth/unlock createLock: isLocked = false). After the app is killed, a tapped notification is the cold
// start's getLastNotificationResponseAsync (app/_layout.tsx:54-56) and the ONE notification router asks appLock().locked() - false
// - so /notifications/<id> opens without the PIN, and the stored refresh token loads the detail.
// REAL: the root layout, the notification router (push/router), the app lock (auth/appLock + auth/unlock). FAKED (device seams):
// expo-notifications (the tapped notice), the keystore, the router, and the session seam as a cold start leaves it - no access
// token yet, a stored session for the person (refresh token + grant).
// CONTRACT (for the implementer): a cold start counts as LOCKED until the PIN (or a fresh sign-in) - start the app lock locked,
// or treat "no access token" as locked like +native-intent.tsx:13 does. The tapped notice goes to /unlock first and its detail
// opens only after the unlock (router.unlocked()).
import { act, render } from '@testing-library/react-native';
import type { ComponentType } from 'react';

const NoticeId = '0193a1b2-0000-7000-8000-00000000f6a4';

const mockReplace = jest.fn();
const mockPush = jest.fn();
jest.mock('expo-router', () => {
  const Stack = Object.assign(() => null, { Screen: () => null });
  return {
    __esModule: true,
    router: { replace: (...a: unknown[]) => mockReplace(...a), push: (...a: unknown[]) => mockPush(...a), back: jest.fn() },
    usePathname: () => '/',
    useSegments: () => [],
    useLocalSearchParams: () => ({}),
    Stack,
    Slot: () => null,
  };
});

jest.mock('expo-secure-store', () => {
  const vault = new Map<string, string>([['ww.pin.verifier', 'pbkdf2$1$00112233445566778899aabbccddeeff$00']]);
  return {
    __esModule: true,
    WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
    getItemAsync: jest.fn(async (k: string) => vault.get(k) ?? null),
    setItemAsync: jest.fn(async (k: string, v: string) => { vault.set(k, v); }),
    deleteItemAsync: jest.fn(async (k: string) => { vault.delete(k); }),
  };
});

jest.mock('expo-notifications', () => ({
  __esModule: true,
  setNotificationHandler: jest.fn(),
  addNotificationResponseReceivedListener: jest.fn(() => ({ remove: jest.fn() })),
  // the app was killed; this tap started it
  getLastNotificationResponseAsync: jest.fn(async () => ({
    actionIdentifier: 'expo.modules.notifications.actions.DEFAULT',
    notification: { request: { identifier: 'n1', content: { title: 'You have a new notification', data: { notificationId: '0193a1b2-0000-7000-8000-00000000f6a4' } } } },
  })),
}), { virtual: true });

// a cold start: no access token in memory; the person's session is stored (refresh token + offline grant)
jest.mock('../auth/session', () => ({
  __esModule: true,
  hasAccess: () => false,
  currentUserId: () => '0193a1b2-0000-7000-8000-0000000006a1',
  client: () => ({ get: async () => ({ kind: 'network' }) }),
  offlineGrantPayloadAsync: async () => ({ iat: Math.floor(Date.now() / 1000) - 60, exp: Math.floor(Date.now() / 1000) + 3600 }),
  onSignedIn: () => () => undefined,
  onSessionStarted: () => () => undefined,
  onBeforeSignOut: () => () => undefined,
  signOutAsync: async () => undefined,
}));
jest.mock('../push/registration', () => ({
  __esModule: true,
  registerPushAsync: async () => ({ status: 'not_requested' }),
  unregisterPushAsync: async () => undefined,
  watchPushToken: () => () => undefined,
}));
jest.mock('../workstation', () => ({
  __esModule: true,
  setWorkstationIdleHandler: jest.fn(),
  workstation: () => ({ tick: jest.fn(), touch: jest.fn(), current: () => null }),
}));

// eslint-disable-next-line @typescript-eslint/no-require-imports
const layout = () => (require('../app/_layout') as { default: ComponentType }).default;

describe('W6f M4: a cold-start notification tap goes through the PIN lock (K8-109 M4, proposed Tier 1)', () => {
  test('the app is killed, a notice is tapped: /unlock first, the detail is NOT opened before the PIN', async () => {
    const L = layout();
    await act(async () => { render(<L />); });
    await act(async () => { await new Promise(r => setTimeout(r, 20)); }); // the cold-start response resolves

    const detail = mockPush.mock.calls.find(c => JSON.stringify(c).includes(NoticeId));
    // RED today: the lock starts unlocked in a new process, so the router pushes /notifications/[id] straight away
    expect(detail).toBeUndefined();
    expect(mockReplace).toHaveBeenCalledWith('/unlock');

    // the held notice opens once the person unlocks (the same router, the same id - nothing lost)
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const { appNotificationRouter } = require('../push/router') as typeof import('../push/router');
    act(() => { appNotificationRouter()?.unlocked(); });
    expect(mockPush.mock.calls.some(c => JSON.stringify(c).includes(NoticeId))).toBe(true);
  });
});
