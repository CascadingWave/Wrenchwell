// Run 8 R5 review fix round (QA Engineer, tests first, RED) - a9 (verify_c3bc098 #9, register K8-82): the deep link held
// while signed out is TAKEN at sign-in (password and MFA: router.replace(takePendingLink() ?? '/my-day')), DROPPED when
// a PIN must be enrolled first, and DROPPED at a workstation user switch (badge sign-in). The REAL deepLink module holds
// the link; the session and app lock are mocked. The sign-out half is r5fix-session.test.tsx. Pins: r5fixContract F-a9.
import { act, render, screen, userEvent, waitFor } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { routeDeepLink, takePendingLink } from '../domain/deepLink';
import { load } from '../testing/r5fixContract';

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

const mockNav: string[] = [];
jest.mock('expo-router', () => ({
  __esModule: true,
  router: {
    replace: (t: unknown) => { mockNav.push(typeof t === 'string' ? t : String((t as { pathname?: string })?.pathname)); },
    push: (t: unknown) => { mockNav.push(typeof t === 'string' ? t : String((t as { pathname?: string })?.pathname)); },
    back: jest.fn(),
  },
  useLocalSearchParams: () => ({ ticket: 'ticket-1' }),
  useFocusEffect: jest.fn(),
  Link: () => null,
}));

jest.mock('expo-camera', () => ({ __esModule: true, CameraView: () => null, useCameraPermissions: () => [{ granted: false }, jest.fn()] }));

const mockSignIn = jest.fn();
const mockVerifyMfa = jest.fn();
const mockBadgeSignIn = jest.fn();
const mockGet = jest.fn();
jest.mock('../auth/session', () => ({
  __esModule: true,
  ...jest.requireActual('../auth/session'),
  signInAsync: (...a: unknown[]) => mockSignIn(...a),
  verifyMfaAsync: (...a: unknown[]) => mockVerifyMfa(...a),
  badgeSignInAsync: (...a: unknown[]) => mockBadgeSignIn(...a),
  hasAccess: () => true,
  sessionKind: () => 'badge',
  client: () => ({
    get: (...a: unknown[]) => mockGet(...a),
    post: jest.fn(async () => ({ kind: 'ok', status: 200, body: {}, replayed: false })),
    send: jest.fn(async () => ({ kind: 'ok', status: 200, body: {}, replayed: false })),
  }),
}));

const mockHasPin = jest.fn();
jest.mock('../auth/appLock', () => ({
  __esModule: true,
  hasPinAsync: () => mockHasPin(),
  setPinAsync: jest.fn(async () => ({ ok: true })),
  unlockWithPinAsync: jest.fn(),
}));

jest.mock('../workstation', () => ({
  __esModule: true,
  MaxProfiles: 20,
  workstation: () => ({
    profiles: async () => [],
    removeProfile: jest.fn(),
    current: () => null,
    signIn: jest.fn(async () => ({ ok: true, store: {} })),
    setPinAsync: jest.fn(async () => ({ ok: true })),
    touch: jest.fn(),
    tick: jest.fn(),
  }),
}), { virtual: true });

const HeldWo = '0192f3a0-7b2e-7c11-9d4a-5e6f7a8b9c0d';
const signIn = () => load<{ default: ComponentType }>('../app/sign-in', 'a9 / MR8-22').default;
const mfa = () => load<{ default: ComponentType }>('../app/sign-in/mfa', 'a9 / MR8-22').default;
const station = () => load<{ default: ComponentType }>('../app/workstation', 'a9 / MOB-22').default;

function holdLink(): void {
  takePendingLink(); // start clean (module-global)
  expect(routeDeepLink(`wrenchwell://wo/${HeldWo}`, { locked: true })).toBe('/');
}

beforeEach(() => {
  mockNav.length = 0;
  mockSignIn.mockReset().mockResolvedValue({ status: 'signed_in' });
  mockVerifyMfa.mockReset().mockResolvedValue({ status: 'signed_in' });
  mockBadgeSignIn.mockReset().mockResolvedValue({ status: 'signed_in' });
  mockHasPin.mockReset().mockResolvedValue(true);
  mockGet.mockReset().mockImplementation(async (path: string) => path === '/api/v1/auth/me'
    ? { kind: 'ok', status: 200, replayed: false, body: { user: { id: 'u-rex', name: 'Rex Operator' } } }
    : { kind: 'ok', status: 200, replayed: false, body: { workstationIdleMinutes: 5, mode: 'workstation', pushProvider: null } });
});

async function passwordSignInAsync(): Promise<void> {
  const S = signIn();
  await render(<S />);
  const user = userEvent.setup();
  await user.type(screen.getByTestId('ww-org'), 'acme');
  await user.type(screen.getByTestId('ww-email'), 'toni@acme.test');
  await user.type(screen.getByTestId('ww-password'), 'correct horse');
  await user.press(screen.getByTestId('ww-sign-in'));
}

describe('a9: the held deep link is taken at sign-in', () => {
  test('password sign-in with a PIN opens the held work order, and the hold is spent', async () => {
    holdLink();
    await passwordSignInAsync();
    await waitFor(() => expect(mockNav.length).toBeGreaterThan(0));
    expect(mockNav).toContain(`/wo/${HeldWo}`); // RED today: sign-in always goes to /my-day and keeps the hold
    expect(mockNav).not.toContain('/my-day');
    expect(takePendingLink()).toBeNull();
  });

  test('MFA sign-in with a PIN opens the held work order', async () => {
    holdLink();
    const M = mfa();
    await render(<M />);
    const user = userEvent.setup();
    await user.type(screen.getByTestId('ww-mfa-code'), '123456');
    await user.press(screen.getByTestId('ww-mfa-submit'));
    await waitFor(() => expect(mockNav.length).toBeGreaterThan(0));
    expect(mockNav).toContain(`/wo/${HeldWo}`);
    expect(takePendingLink()).toBeNull();
  });

  test('sign-in WITHOUT a PIN goes to /pin-setup and the held link is dropped (never opened later)', async () => {
    holdLink();
    mockHasPin.mockResolvedValue(false);
    await passwordSignInAsync();
    await waitFor(() => expect(mockNav).toContain('/pin-setup'));
    expect(takePendingLink()).toBeNull(); // RED today: still held for the next unlock
  });

  test('control: nothing held - sign-in with a PIN goes to /my-day', async () => {
    takePendingLink();
    await passwordSignInAsync();
    await waitFor(() => expect(mockNav).toContain('/my-day'));
  });
});

describe('a9: a workstation user switch drops the held link', () => {
  test('a badge sign-in on the workstation screen opens my day and the held link is gone', async () => {
    holdLink();
    const W = station();
    const r = await render(<W />);
    const user = userEvent.setup();
    await user.type(await screen.findByTestId('ww-badge-code'), '7K3QH9M2XR4TV8N6PB5W');
    const next = screen.queryByText('Next');
    if (next !== null) await user.press(next);
    await user.type(await screen.findByTestId('ww-badge-pin'), '4829');
    await user.press(await screen.findByText('Continue'));
    await waitFor(() => expect(mockNav).toContain('/my-day'));
    expect(mockNav).not.toContain(`/wo/${HeldWo}`);
    expect(takePendingLink()).toBeNull(); // RED today: the previous person's link waits for the next unlock
    await act(async () => { r.unmount(); }); // K8-37
  });
});
