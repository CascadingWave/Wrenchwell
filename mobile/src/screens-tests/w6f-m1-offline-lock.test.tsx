// Run 8 GATE 4 FIX ROUND W6-F (QA Engineer, tests first, RED): K8-109 M1 (CSE MR8-26, proposed Tier 1). After an OFFLINE PIN
// unlock against the grant there is no access token (refresh cannot reach the server), and the root layout redirects to /unlock
// only when `locked() && hasAccess()` (app/_layout.tsx:119, 143, 151). So when the idle or background lock engages, the screen
// never moves: a phone left unlocked offline in a truck shows its work orders and can sign offline (B5).
// REAL: the root layout (app/_layout). FAKED: the router, the app-lock state (locked), the session seam (an offline session: no
// access token, the grant's person known - exactly what K8-88's offline unlock leaves), push, workstation.
// CONTRACT (for the implementer): the lock guard keys on a SESSION being present (sessionPresent(): a bearer OR the grant's person),
// never on hasAccess() alone - on the route itself, on the foreground tick and on the 5 s idle tick.
import { act, render } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { AppState } from 'react-native';

const mockReplace = jest.fn();
let mockPath = '/my-day';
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
}));

// an OFFLINE session (K8-88): no access token, the offline grant names the person
jest.mock('../auth/session', () => ({
  __esModule: true,
  hasAccess: () => false,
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
jest.mock('expo-notifications', () => ({ __esModule: true }), { virtual: true });

// eslint-disable-next-line @typescript-eslint/no-require-imports
const layout = () => (require('../app/_layout') as { default: ComponentType }).default;

beforeEach(() => {
  jest.useFakeTimers();
  mockReplace.mockClear();
  mockLocked = false;
  mockPath = '/my-day';
});

afterEach(() => { jest.useRealTimers(); });

describe('W6f M1: after an offline PIN unlock the lock still re-locks without an access token (K8-109 M1, proposed Tier 1)', () => {
  test('locked offline session entered at a work route -> /unlock on the route itself', async () => {
    mockLocked = true;
    mockPath = '/wo/0193a1b2-0000-7000-8000-00000000wo01';
    const L = layout();
    await act(async () => { render(<L />); });
    expect(mockReplace).toHaveBeenCalledWith('/unlock'); // RED today: guarded by hasAccess(), which is false offline
  });

  test('the idle lock engages while on my day offline -> the 5 s tick sends the screen to /unlock', async () => {
    const L = layout();
    await act(async () => { render(<L />); });
    expect(mockReplace).not.toHaveBeenCalledWith('/unlock'); // control: unlocked, nothing moves
    mockLocked = true; // the auto-lock time passed (R8-24)
    await act(async () => { jest.advanceTimersByTime(5_100); });
    expect(mockReplace).toHaveBeenCalledWith('/unlock'); // RED today: the tick redirects only when hasAccess()
  });

  test('a return from the background past the auto-lock time -> /unlock on "active"', async () => {
    const listeners: Array<(s: string) => void> = [];
    const spy = jest.spyOn(AppState, 'addEventListener').mockImplementation(((_: string, cb: (s: string) => void) => {
      listeners.push(cb);
      return { remove: () => undefined };
    }) as never);
    const L = layout();
    await act(async () => { render(<L />); });
    mockLocked = true;
    await act(async () => { for (const cb of listeners) { cb('background'); cb('active'); } });
    expect(mockReplace).toHaveBeenCalledWith('/unlock'); // RED today: the foreground handler redirects only when hasAccess()
    spy.mockRestore();
  });
});
