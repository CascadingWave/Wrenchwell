// Run 8 R2 review fix round 3 (QA Engineer, tests-first, RED): verify_48f3a92.md finding 3 - cold start and
// foreground idle. Contracts (FIXED by the Developer):
//   - index.tsx cold start: NO access token + a stored PIN verifier + a stored grant -> Redirect/replace to
//     '/unlock' (not '/sign-in'), so the offline technician has an entry path (MOB-21); no verifier -> '/sign-in'.
//   - _layout wires appLock().touch() on a root touch handler and TICKS on an interval, so foreground idle locks
//     and routes '/unlock' (R8-24: background time is not the only path to the lock).
// QA assumption, ruled by the Developer at round time (this file only): the root touch handler reacts to the RN
// 'touchStart' event on the layout's root element. Lives outside src/app: the route scan never sees it.
import { fireEvent, render, screen, waitFor } from '@testing-library/react-native';

const mockNav: string[] = [];
const mockGoTo = (target: unknown) => { mockNav.push(String(target)); };
jest.mock('expo-router', () => {
  const ReactActual = jest.requireActual('react') as typeof import('react');
  const Stack = ({ children }: { children?: import('react').ReactNode }) => ReactActual.createElement(ReactActual.Fragment, null, children ?? null);
  (Stack as unknown as { Screen: () => null }).Screen = () => null;
  return {
    __esModule: true,
    Stack,
    Redirect: ({ href }: { href: string }) => { mockGoTo(href); return null; },
    router: { replace: (...a: unknown[]) => mockGoTo(a[0]), push: (...a: unknown[]) => mockGoTo(a[0]) },
  };
});

const mockHasAccess = jest.fn(() => false);
const mockGrant = jest.fn<Promise<{ iat: number; exp: number } | null>, []>(async () => null);
jest.mock('../auth/session', () => ({
  __esModule: true,
  hasAccess: () => mockHasAccess(),
  retryDeviceRegistrationAsync: jest.fn(async () => undefined),
  offlineGrantPayloadAsync: () => mockGrant(),
  onSignedIn: jest.fn(),
  onSignedOut: jest.fn(),
}));

const mockHasPin = jest.fn();
const mockTouch = jest.fn();
const mockTick = jest.fn();
const mockLocked = jest.fn(() => false);
jest.mock('../auth/appLock', () => ({
  __esModule: true,
  hasPinAsync: () => mockHasPin(),
  appLock: () => ({
    locked: () => mockLocked(),
    touch: (...a: unknown[]) => mockTouch(...a),
    tick: (...a: unknown[]) => mockTick(...a),
    background: jest.fn(),
    foreground: jest.fn(),
    pinFailed: jest.fn(),
    pinOk: jest.fn(),
  }),
  unlockWithPinAsync: jest.fn(),
}));

import Index from '../app/index';
import RootLayout from '../app/_layout';

const iat = Math.floor(Date.parse('2026-11-12T06:00:00Z') / 1000);

beforeEach(() => {
  mockNav.length = 0;
  mockHasAccess.mockReset().mockReturnValue(false);
  mockGrant.mockReset().mockResolvedValue(null);
  mockHasPin.mockReset();
  mockTouch.mockClear();
  mockTick.mockClear();
  mockLocked.mockReset().mockReturnValue(false);
});

describe('F48-3 cold start: the offline technician has an entry path', () => {
  test('no access token + stored verifier + stored grant lands on /unlock, never /sign-in', async () => {
    mockHasPin.mockResolvedValue(true);
    mockGrant.mockResolvedValue({ iat, exp: iat + 48 * 3600 });
    await render(<Index />);
    // RED today: index sends every token-less start to /sign-in, so MOB-21 offline unlock is unreachable
    await waitFor(() => expect(mockNav).toContain('/unlock'));
    expect(mockNav).not.toContain('/sign-in');
  });

  test('no verifier still lands on /sign-in', async () => {
    mockHasPin.mockResolvedValue(false);
    await render(<Index />);
    await waitFor(() => expect(mockNav).toContain('/sign-in'));
    expect(mockNav).not.toContain('/unlock');
  });
});

describe('F48-3 foreground idle: the layout ticks and routes to /unlock', () => {
  beforeEach(() => jest.useFakeTimers());
  afterEach(() => jest.useRealTimers());

  test('an interval tick that finds the lock engaged routes /unlock while signed in', async () => {
    mockHasAccess.mockReturnValue(true);
    mockLocked.mockReturnValue(true); // the idle time has passed; tick() engaged the lock
    await render(<RootLayout />);
    await jest.advanceTimersByTimeAsync(31_000);
    // RED today: the layout only listens to AppState changes - no interval, so idle-in-foreground never locks
    expect(mockTick).toHaveBeenCalled();
    expect(mockNav).toContain('/unlock');
  });

  test('a root touch reaches appLock().touch() (taps count as activity, R8-24)', async () => {
    mockHasAccess.mockReturnValue(true);
    await render(<RootLayout />);
    fireEvent(screen.root!, 'touchStart'); // Developer mechanics note: screen.root is typed nullable; render above guarantees it
    // RED today: no screen or layout ever calls touch(), so sitting on a form counts as idle
    expect(mockTouch).toHaveBeenCalled();
  });
});
