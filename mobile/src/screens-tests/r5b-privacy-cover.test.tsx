// Run 8 R5b MOB-19-AC2 (QA Engineer, tests first, RED; device security): "the app-switcher image is blank". The OS
// takes the app-switcher snapshot the moment the app goes inactive/background - BEFORE the 120 s auto-lock engages -
// so the root layout covers the screen at that moment, locked or not, and uncovers on return (where the lock guard
// takes over). The cover carries NO text from the work. OS-level snapshot protection (iOS/Android secure flag) stays an
// owed real-device check on the entry. Pins: r5bContract B5. Mocks follow lock-guard-r5.test.tsx.
import { act, render, screen } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { AppState, type AppStateStatus } from 'react-native';
import { PrivacyCoverId, load } from '../testing/r5bContract';

const mockReplace = jest.fn();
jest.mock('expo-router', () => {
  const Stack = Object.assign(() => null, { Screen: () => null });
  return {
    __esModule: true,
    router: { replace: (...a: unknown[]) => mockReplace(...a), push: jest.fn(), back: jest.fn() },
    usePathname: () => '/my-day',
    useSegments: () => ['my-day'],
    useLocalSearchParams: () => ({}),
    Stack,
    Slot: () => null,
  };
});

let mockLocked = false;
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

const layout = () => load<{ default: ComponentType }>('../app/_layout', 'MOB-19-AC2').default;

let appStateHandlers: Array<(s: AppStateStatus) => void> = [];

beforeEach(() => {
  jest.useFakeTimers();
  mockReplace.mockClear();
  mockLocked = false;
  appStateHandlers = [];
  jest.spyOn(AppState, 'addEventListener').mockImplementation(((_type: string, h: (s: AppStateStatus) => void) => {
    appStateHandlers.push(h);
    return { remove: () => { appStateHandlers = appStateHandlers.filter(x => x !== h); } };
  }) as unknown as typeof AppState.addEventListener);
});

afterEach(() => { jest.useRealTimers(); jest.restoreAllMocks(); });

async function goTo(state: AppStateStatus): Promise<void> {
  await act(async () => { for (const h of [...appStateHandlers]) h(state); });
}

async function renderLayoutAsync(): Promise<void> {
  const L = layout();
  await act(async () => { render(<L />); });
}

describe('MOB-19-AC2: the app-switcher image is blank', () => {
  test('no cover while the app is active', async () => {
    await renderLayoutAsync();
    expect(screen.queryByTestId(PrivacyCoverId)).toBeNull();
  });

  test.each([['inactive' as AppStateStatus], ['background' as AppStateStatus]])(
    'going %s covers the screen at once - even before the auto-lock engages - and the cover has no text',
    async state => {
      mockLocked = false; // the snapshot is taken now, long before 120 s
      await renderLayoutAsync();
      await goTo(state);
      const cover = screen.getByTestId(PrivacyCoverId); // RED today: _layout renders no cover
      expect(screen.queryAllByText(/./, { includeHiddenElements: true }).filter(t => isInside(t, cover))).toHaveLength(0);
    },
  );

  test('returning to active removes the cover (the lock guard then shows the lock screen if locked)', async () => {
    await renderLayoutAsync();
    await goTo('background');
    expect(screen.getByTestId(PrivacyCoverId)).toBeTruthy();
    mockLocked = true;
    await goTo('active');
    expect(screen.queryByTestId(PrivacyCoverId)).toBeNull();
    expect(mockReplace).toHaveBeenCalledWith('/unlock');
  });
});

function isInside(node: { parent: unknown } | null, ancestor: unknown): boolean {
  let n = node as { parent: unknown } | null;
  while (n !== null && n !== undefined) {
    if (n === ancestor) return true;
    n = n.parent as { parent: unknown } | null;
  }
  return false;
}
