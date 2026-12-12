// Run 8 R5a K8-69(8) LOCK GUARD (QA Engineer, tests first, RED; device security): the ROOT LAYOUT sends EVERY route
// to /unlock while the app is locked, however the route was entered - a native deep link, a push tap, or a direct web
// load of /wo/<uuid> (where +native-intent does not run). The deep-link allow-list is not the lock. Today the layout
// only redirects on an AppState change or the 5 s interval tick, so a route entered while locked renders until the
// next tick. Timers are NOT advanced here: the guard must act on the route itself. Pins: r5Contract S5b.
import { act, render } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { WoId, load } from '../testing/r5Contract';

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

let mockLocked = true;
jest.mock('../auth/appLock', () => ({
  __esModule: true,
  appLock: () => ({ locked: () => mockLocked, tick: jest.fn(), touch: jest.fn(), background: jest.fn() }),
}));

jest.mock('../auth/session', () => ({
  __esModule: true,
  hasAccess: () => true,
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
jest.mock('expo-notifications', () => ({ __esModule: true }), { virtual: true });

const layout = () => load<{ default: ComponentType }>('../app/_layout', 'K8-69(8)').default;

beforeEach(() => {
  jest.useFakeTimers();
  mockReplace.mockClear();
  mockLocked = true;
});

afterEach(() => { jest.useRealTimers(); });

async function renderAt(path: string): Promise<void> {
  mockPath = path;
  const L = layout();
  await act(async () => { render(<L />); });
}

describe('K8-69(8): any route goes to /unlock while locked, however it was entered', () => {
  test.each([
    [`/wo/${WoId}`],
    ['/settings/device'],
    [`/wo/${WoId}/closeout`],
    ['/my-day'],
  ])('locked app entered at %s -> router.replace("/unlock") on the route itself (no tick needed)', async path => {
    await renderAt(path);
    expect(mockReplace).toHaveBeenCalledWith('/unlock'); // RED today: only the AppState/interval paths redirect
  });

  test('controls: an UNLOCKED app is never sent to /unlock, and the unlock / sign-in routes are not redirected', async () => {
    mockLocked = false;
    await renderAt(`/wo/${WoId}`);
    expect(mockReplace).not.toHaveBeenCalledWith('/unlock');

    mockLocked = true;
    for (const path of ['/unlock', '/sign-in']) {
      mockReplace.mockClear();
      await renderAt(path);
      expect(mockReplace).not.toHaveBeenCalledWith('/unlock');
    }
  });
});
