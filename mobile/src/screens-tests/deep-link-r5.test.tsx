// Run 8 R5a MR8-22 WIRING (QA Engineer, tests first, RED): the RUNNING app path calls the deep-link router.
//   - src/app/+native-intent.tsx redirectSystemPath (expo-router's native entry for every incoming URL) delegates to
//     ../domain/deepLink with locked = appLock().locked() || !hasAccess();
//   - src/app/unlock.tsx opens the HELD work order after a successful unlock (else my day, as today);
//   - src/app/+not-found.tsx shows scr-mob-notfound's copy and its only action goes to My day - nothing else happens.
// Pins: r5Contract S5.
import { act, render, screen, userEvent, waitFor } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { NotFoundCopy, NotFoundHref, WoId, load, type DeepLinkModule, type NativeIntentModule } from '../testing/r5Contract';

const mockReplace = jest.fn();
const mockPush = jest.fn();
jest.mock('expo-router', () => ({
  __esModule: true,
  router: { replace: (...a: unknown[]) => mockReplace(...a), push: (...a: unknown[]) => mockPush(...a), back: jest.fn() },
  useLocalSearchParams: () => ({}),
  Link: () => null,
}));

let mockLocked = false;
const mockUnlock = jest.fn();
jest.mock('../auth/appLock', () => ({
  __esModule: true,
  appLock: () => ({ locked: () => mockLocked, tick: jest.fn(), touch: jest.fn(), background: jest.fn() }),
  unlockWithPinAsync: (...a: unknown[]) => mockUnlock(...a),
}));

let mockAccess = true;
const mockNet = jest.fn();
jest.mock('../auth/session', () => ({
  __esModule: true,
  hasAccess: () => mockAccess,
  client: () => ({ get: mockNet, post: mockNet, put: mockNet, send: mockNet }),
}));

function nativeIntent(): NativeIntentModule {
  return load<NativeIntentModule>('../app/+native-intent', 'MR8-22');
}

function deepLink(): DeepLinkModule {
  return load<DeepLinkModule>('../domain/deepLink', 'MR8-22');
}

beforeEach(() => {
  mockReplace.mockClear();
  mockPush.mockClear();
  mockUnlock.mockReset();
  mockNet.mockClear();
  mockLocked = false;
  mockAccess = true;
  try { deepLink().takePendingLink(); } catch { /* not built yet: each test names its own red */ } // no held link leaks
});

describe('+native-intent: every incoming URL goes through the allow-list', () => {
  test('unlocked + signed in: wrenchwell://wo/<uuid> opens the work order', async () => {
    expect(await nativeIntent().redirectSystemPath({ path: `wrenchwell://wo/${WoId}`, initial: true })).toBe(`/wo/${WoId}`);
  });

  test.each([
    ['wrenchwell://wo/not-a-uuid'],
    ['wrenchwell://wipe'],
    ['wrenchwell://settings/device'],
    ['wrenchwell://unknown'],
  ])('%s from outside goes to the not-found screen', async path => {
    expect(await nativeIntent().redirectSystemPath({ path, initial: false })).toBe(NotFoundHref);
  });

  test('a locked app: the work order is NOT opened now; it is held for the unlock', async () => {
    mockLocked = true;
    const href = await nativeIntent().redirectSystemPath({ path: `wrenchwell://wo/${WoId}`, initial: false });
    expect(href).not.toContain('/wo/');
    expect(deepLink().takePendingLink()).toBe(`/wo/${WoId}`);
  });

  test('no session (cold start) counts as locked: the link waits for the entry path', async () => {
    mockAccess = false;
    const href = await nativeIntent().redirectSystemPath({ path: `wrenchwell://wo/${WoId}`, initial: true });
    expect(href).not.toContain('/wo/');
  });

  test('no deep link triggers an action: no request is made while routing', async () => {
    await nativeIntent().redirectSystemPath({ path: 'wrenchwell://run?cmd=wipe', initial: false });
    await nativeIntent().redirectSystemPath({ path: `wrenchwell://wo/${WoId}/closeout`, initial: false });
    expect(mockNet).not.toHaveBeenCalled();
  });
});

describe('unlock opens the held work order (after unlock, never before)', () => {
  test('a held link: the right PIN replaces to /wo/<uuid>, and the next unlock goes to my day', async () => {
    mockLocked = true;
    await nativeIntent().redirectSystemPath({ path: `wrenchwell://wo/${WoId}`, initial: false });
    mockUnlock.mockResolvedValue({ ok: true });
    const Unlock = load<{ default: ComponentType }>('../app/unlock', 'MR8-22').default;
    await act(async () => { render(<Unlock />); });
    const user = userEvent.setup();
    await user.type(screen.getByTestId('ww-unlock-pin'), '482915');
    await user.press(screen.getByRole('button', { name: 'Unlock' }));
    await waitFor(() => expect(mockReplace).toHaveBeenCalledWith(`/wo/${WoId}`)); // RED: unlock always goes to /my-day
    expect(mockReplace).not.toHaveBeenCalledWith('/my-day');

    mockReplace.mockClear();
    await user.type(screen.getByTestId('ww-unlock-pin'), '482915');
    await user.press(screen.getByRole('button', { name: 'Unlock' }));
    await waitFor(() => expect(mockReplace).toHaveBeenCalledWith('/my-day'));
  });
});

describe('+not-found: scr-mob-notfound copy, one safe action', () => {
  test('renders the mockup copy; "Go to My day" goes to /my-day; nothing is sent', async () => {
    const NotFound = load<{ default: ComponentType }>('../app/+not-found', 'MR8-22').default;
    await act(async () => { render(<NotFound />); });
    // NotFoundCopy.title is the app-bar title (Stack header) - not asserted here; the body copy is
    expect(screen.getByText(NotFoundCopy.heading)).toBeTruthy();
    expect(screen.getByText(NotFoundCopy.body)).toBeTruthy();
    const user = userEvent.setup();
    await user.press(screen.getByText(NotFoundCopy.action));
    const went = [...mockReplace.mock.calls, ...mockPush.mock.calls].map(c => c[0]);
    expect(went).toEqual(['/my-day']);
    expect(mockNet).not.toHaveBeenCalled();
  });
});
