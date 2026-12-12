// Run 8 WIRING ROUND W4b (QA Engineer, tests first, RED; K8-98 finding 8): the ROOT LAYOUT guard sends a SIGNED-OUT app away from
// every signed-in route, however it was entered (a cold web load of a deep URL, a native deep link, a stale stack). Live
// evidence: a fresh web load of /wo/{id}/notes rendered Notes with the sync strip and "Add note" with no session
// (e2e-mobile/w4b-signed-out-guard.spec.ts). Today the guard (app/_layout.tsx, K8-69 8) acts only on
// `appLock().locked() && hasAccess()` - with no session it does nothing.
// Contract: no session (hasAccess() false) on a signed-in route -> router.replace('/sign-in') on the route itself (no tick);
// '/' (the entry, which itself picks /unlock when a PIN and an offline grant exist - the K8-88 offline unlock path) is accepted
// as the same answer. UNCHANGED (controls): the entry and exempt routes ('/', '/sign-in', '/sign-in/mfa', '/unlock', '/wipe',
// '/workstation', '/+not-found' - the MR8-22 allow-list's entry routes and the not-found target) are never redirected to
// sign-in; a signed-in, unlocked app is never redirected; a signed-in, LOCKED app still goes to /unlock (K8-69 8).
import { act, render } from '@testing-library/react-native';
import type { ComponentType } from 'react';

const mockReplace = jest.fn();
let mockPath = '/';
jest.mock('expo-router', () => {
  const Stack = Object.assign(() => null, { Screen: () => null });
  return {
    __esModule: true,
    router: { replace: (...a: unknown[]) => mockReplace(...a), push: jest.fn(), back: jest.fn() },
    usePathname: () => mockPath,
    useSegments: () => mockPath.split('/').filter(s => s.length > 0),
    useLocalSearchParams: () => ({}),
    Stack,
    Slot: () => null,
  };
});

let mockLocked = false;
jest.mock('../auth/appLock', () => ({
  __esModule: true,
  appLock: () => ({ locked: () => mockLocked, tick: jest.fn(), touch: jest.fn(), background: jest.fn() }),
  hasPinAsync: async () => false,
}));

let mockAccess = false;
jest.mock('../auth/session', () => ({
  __esModule: true,
  hasAccess: () => mockAccess,
  offlineGrantPayloadAsync: async () => null,
  onSessionStarted: () => () => undefined,
  onBeforeSignOut: () => () => undefined,
  signOutAsync: async () => undefined,
}));

jest.mock('../push/router', () => ({
  __esModule: true,
  createNotificationRouter: () => ({ handle: jest.fn(), unlocked: jest.fn() }),
  foregroundBehavior: () => ({ shouldSetBadge: false }),
  installAppNotificationRouter: jest.fn(),
  appNotificationRouter: () => null,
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
  deviceModeCached: () => 'personal',
  workstation: () => ({ tick: jest.fn(), touch: jest.fn(), current: () => null }),
}));
jest.mock('expo-notifications', () => ({ __esModule: true }), { virtual: true });

// eslint-disable-next-line @typescript-eslint/no-require-imports
const Layout = (require('../app/_layout') as { default: ComponentType }).default;
const WoId = '0192f3a0-7b2e-7c11-9d4a-5e6f7a8b9c0d';

beforeEach(() => {
  jest.useFakeTimers(); // no tick is advanced: the guard must act on the route itself
  mockReplace.mockClear();
  mockLocked = false;
  mockAccess = false;
});
afterEach(() => { jest.useRealTimers(); });

async function renderAt(path: string): Promise<void> {
  mockPath = path;
  await act(async () => { render(<Layout />); });
}

const toSignIn = () => mockReplace.mock.calls.some(c => c[0] === '/sign-in' || c[0] === '/');

describe('W4b K8-98 (8): a signed-out app never renders a signed-in screen', () => {
  test.each([
    [`/wo/${WoId}/notes`],
    [`/wo/${WoId}`],
    ['/sync'],
    ['/settings'],
    ['/my-day'],
  ])('no session at %s -> router.replace("/sign-in") on the route itself', async path => {
    await renderAt(path);
    // RED today: the guard only acts when locked() && hasAccess()
    expect(toSignIn()).toBe(true);
  });

  test('controls (unchanged): entry/exempt routes are not sent to sign-in; a signed-in app is not; a signed-in LOCKED app goes to /unlock', async () => {
    for (const path of ['/', '/sign-in', '/sign-in/mfa', '/unlock', '/wipe', '/workstation', '/+not-found']) {
      mockReplace.mockClear();
      await renderAt(path);
      expect([path, mockReplace.mock.calls]).toEqual([path, []]);
    }

    mockAccess = true;
    mockReplace.mockClear();
    await renderAt(`/wo/${WoId}/notes`);
    expect(mockReplace).not.toHaveBeenCalled();

    mockLocked = true;
    mockReplace.mockClear();
    await renderAt(`/wo/${WoId}/notes`);
    expect(mockReplace).toHaveBeenCalledWith('/unlock');
  });
});
