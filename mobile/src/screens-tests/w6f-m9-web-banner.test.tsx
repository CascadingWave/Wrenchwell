// Run 8 GATE 4 FIX ROUND W6-F (QA Engineer, tests first, RED): K8-109 M9 (CSE MR8-26, Info; "fix the banner cheaply"). The web
// TEST TARGET keeps its key beside its data (store/web.ts) and is never for field use; store/web.ts:5 says the banner "Test target,
// not for field use" is shown on EVERY screen (Addendum 2.4), but only My day and Sign in draw it.
// REAL: the root layout (app/_layout), store/web's WebTargetBanner. FAKED: Platform.OS = 'web', the router, the session seam
// (signed in), the app lock (unlocked), push, workstation.
// CONTRACT (for the implementer): on the web target the ROOT LAYOUT shows WebTargetBanner on every route (so every signed-in
// screen carries it, whatever the screen draws itself). Native never shows it.
import { act, render, screen } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { Platform } from 'react-native';
import { WebTargetBanner } from '../store/web';

let mockPath = '/settings/device';
jest.mock('expo-router', () => {
  const Stack = Object.assign(() => null, { Screen: () => null });
  return {
    __esModule: true,
    router: { replace: jest.fn(), push: jest.fn(), back: jest.fn() },
    usePathname: () => mockPath,
    useSegments: () => mockPath.split('/').filter(s => s.length > 0),
    useLocalSearchParams: () => ({}),
    Stack,
    Slot: () => null,
  };
});
jest.mock('../auth/appLock', () => ({
  __esModule: true,
  appLock: () => ({ locked: () => false, tick: jest.fn(), touch: jest.fn(), background: jest.fn() }),
}));
jest.mock('../auth/session', () => ({
  __esModule: true,
  hasAccess: () => true,
  currentUserId: () => '0193a1b2-0000-7000-8000-0000000006a1',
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
  workstation: () => ({ tick: jest.fn(), touch: jest.fn(), current: () => null }),
}));
jest.mock('../ui/shell', () => ({ __esModule: true, AppHeader: () => null, TabBar: () => null, showsTabBar: () => false }));
jest.mock('expo-notifications', () => ({ __esModule: true }), { virtual: true });

// eslint-disable-next-line @typescript-eslint/no-require-imports
const layout = () => (require('../app/_layout') as { default: ComponentType }).default;
const realOs = Platform.OS;

afterEach(() => { Object.defineProperty(Platform, 'OS', { value: realOs, configurable: true }); });

describe('W6f M9: the "Test target" banner on every signed-in web screen (K8-109 M9)', () => {
  test.each([['/settings/device'], ['/wo/0193a1b2-0000-7000-8000-0000000000w9/closeout'], ['/sync'], ['/notifications']])(
    'web target at %s: the banner is shown', async path => {
      Object.defineProperty(Platform, 'OS', { value: 'web', configurable: true });
      mockPath = path;
      const L = layout();
      await act(async () => { render(<L />); });
      expect(screen.queryByText(WebTargetBanner)).not.toBeNull(); // RED today: only my-day.tsx and sign-in.tsx draw it
    });

  test('control: native never shows the web banner', async () => {
    mockPath = '/settings/device';
    const L = layout();
    await act(async () => { render(<L />); });
    expect(screen.queryByText(WebTargetBanner)).toBeNull();
  });
});
