// Run 8 R4b scr-mob-workstation + the operator's my day (MOB-22, PLT-53-R8, K8-58; QA Engineer, tests first, RED).
// workstation.tsx: the user picker (profiles with their own waiting counts; removing a profile that holds entries is
// refused with the module's words) and the badge sign-in - scan or type the badge (the REAL "WWB:" 20-character
// format, parsed by ../workstation/badge), then the PIN; QR alone gives nothing (AC2) and a wrong PIN and an unknown
// badge read the SAME generic message (MOB-22-AC3). The operator's my day (a 'badge' session) lists GET
// /api/v1/mobile/preuse (PreuseCheckDue: pmName, assetLabel, status) and never offers approve, export or administer.
// AMENDED by K8-63(5): no fingerprint on the workstation PIN step; the idle value shown is the server's.
import { act, render, screen, userEvent, waitFor } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { load } from '../testing/r4Contract';

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

const mockReplace = jest.fn();
jest.mock('expo-router', () => ({
  __esModule: true,
  router: { push: jest.fn(), back: jest.fn(), replace: (...a: unknown[]) => mockReplace(...a) },
  useLocalSearchParams: () => ({}),
  useFocusEffect: jest.fn(),
  Link: () => null,
}));

jest.mock('expo-camera', () => ({ __esModule: true, CameraView: () => null, useCameraPermissions: () => [{ granted: false }, jest.fn()] }));

const Generic = 'We could not sign you in with that badge.'; // MobileEndpoints.cs BadgeNotRecognised (the web badge's words)
const Code = '7K3QH9M2XR4TV8N6PB5W';

const mockBadgeSignIn = jest.fn<Promise<{ status: string }>, [string, string, string]>();
let mockKind = 'password';
const mockGet = jest.fn();
jest.mock('../auth/session', () => ({
  __esModule: true,
  ...jest.requireActual('../auth/session'),
  hasAccess: () => true,
  badgeSignInAsync: (...a: [string, string, string]) => mockBadgeSignIn(...a),
  sessionKind: () => mockKind,
  client: () => ({
    get: (...a: unknown[]) => mockGet(...a),
    post: jest.fn(async () => ({ kind: 'ok', status: 200, body: {}, replayed: false })),
    send: jest.fn(async () => ({ kind: 'ok', status: 200, body: {}, replayed: false })),
  }),
}));

const mockProfiles = jest.fn();
const mockRemove = jest.fn();
jest.mock('../workstation', () => ({
  __esModule: true,
  MaxProfiles: 20,
  workstation: () => ({
    profiles: () => mockProfiles(),
    removeProfile: (id: string) => mockRemove(id),
    current: () => ({ userId: 'u-tess', displayName: 'Tess Technician' }),
    signIn: jest.fn(async () => ({ ok: true, store: {} })),
    touch: jest.fn(),
    tick: jest.fn(),
  }),
}), { virtual: true });

const picker = () => load<{ default: ComponentType }>('../app/workstation', 'MOB-22 / PLT-53-R8').default;

beforeEach(() => {
  mockReplace.mockClear();
  mockBadgeSignIn.mockReset().mockResolvedValue({ status: 'signed_in' });
  mockKind = 'password';
  // Developer edit (R4b, K8-65, disclosed): /auth/me answers the signed-in badge user, so the happy path proves the HONEST
  // identity path; before this every GET answered the config body and the happy path passed only via a silent fallback.
  mockGet.mockReset().mockImplementation(async (path: string) => path === '/api/v1/auth/me'
    ? { kind: 'ok', status: 200, replayed: false, body: { user: { id: 'u-tess', name: 'Tess Technician' } } }
    : { kind: 'ok', status: 200, replayed: false, body: { workstationIdleMinutes: 5, mode: 'workstation', pushProvider: null } });
  mockProfiles.mockReset().mockResolvedValue([
    { userId: 'u-tess', displayName: 'Tess Technician', unsynced: 2 },
    { userId: 'u-rex', displayName: 'Rex Operator', unsynced: 0 },
  ]);
  mockRemove.mockReset().mockResolvedValue({ ok: false, message: '2 entries are waiting' });
});

/** Types the badge, steps past "Next" when the screen has one, types the PIN and taps Continue (PLT-53-R8-AC2). */
async function badgeAsync(code: string, pin: string): Promise<void> {
  const user = userEvent.setup();
  await user.type(await screen.findByTestId('ww-badge-code'), code);
  const next = screen.queryByText('Next');
  if (next !== null) await user.press(next);
  if (pin.length > 0) await user.type(await screen.findByTestId('ww-badge-pin'), pin);
  await user.press(await screen.findByText('Continue'));
}

describe('scr-mob-workstation: the user picker (MOB-22)', () => {
  test("lists the profiles with each user's own waiting count", async () => {
    const P = picker();
    const r = await render(<P />);

    expect(await screen.findByText(/Tess Technician/)).toBeTruthy();
    expect(screen.getByText(/Rex Operator/)).toBeTruthy();
    expect(screen.getByText(/2 entries waiting/)).toBeTruthy();
    await act(async () => { r.unmount(); }); // K8-37
  });

  test('removing a profile that holds entries shows the refusal "2 entries are waiting" (MOB-22-AC4)', async () => {
    const P = picker();
    const r = await render(<P />);
    const user = userEvent.setup();
    await user.press(await screen.findByTestId('ww-profile-remove-u-tess'));

    expect(mockRemove).toHaveBeenCalledWith('u-tess');
    expect(await screen.findByText('2 entries are waiting')).toBeTruthy();
    await act(async () => { r.unmount(); });
  });
});

describe('scr-mob-workstation: badge sign-in (PLT-53-R8, MOB-22-AC3)', () => {
  test('a typed badge in the printed form + PIN signs in with the CANONICAL code and opens my day', async () => {
    const P = picker();
    const r = await render(<P />);
    await badgeAsync('7k3qh-9m2xr-4tv8n-6pb5w', '4829');

    await waitFor(() => expect(mockBadgeSignIn).toHaveBeenCalled());
    const [, code, pin] = mockBadgeSignIn.mock.calls[0];
    expect(code).toBe(Code);
    expect(pin).toBe('4829');
    await waitFor(() => expect(mockReplace).toHaveBeenCalledWith('/my-day'));
    await act(async () => { r.unmount(); });
  });

  // K8-65 (device security): a badge session whose user cannot be confirmed must FAIL CLOSED - it would otherwise open the
  // shared personal store, and every badge user on the phone would share one partition (MOB-22 per-user partitions).
  test('a badge sign-in whose user cannot be confirmed is ended: a message, a sign-out, never my day', async () => {
    mockGet.mockImplementation(async (path: string) => path === '/api/v1/auth/me'
      ? { kind: 'network', error: 'offline' }
      : { kind: 'ok', status: 200, replayed: false, body: { workstationIdleMinutes: 5, mode: 'workstation', pushProvider: null } });
    const signOut = jest.spyOn(jest.requireMock('../auth/session') as { signOutAsync: () => Promise<void> }, 'signOutAsync')
      .mockResolvedValue(undefined);
    const P = picker();
    const r = await render(<P />);
    await badgeAsync('7k3qh-9m2xr-4tv8n-6pb5w', '4829');
    await waitFor(() => expect(mockBadgeSignIn).toHaveBeenCalled());
    expect(await screen.findByText(/could not confirm who signed in/i)).toBeTruthy();
    expect(signOut).toHaveBeenCalled();
    expect(mockReplace).not.toHaveBeenCalledWith('/my-day');
    signOut.mockRestore();
    await act(async () => { r.unmount(); });
  });

  test('QR alone (no PIN) gives nothing: the generic message, no sign-in (PLT-53-R8-AC2)', async () => {
    const P = picker();
    const r = await render(<P />);
    await badgeAsync(`WWB:${Code}`, '');

    expect(await screen.findByText(Generic)).toBeTruthy();
    expect(mockBadgeSignIn.mock.calls.some(c => c[2].length > 0)).toBe(false);
    expect(mockReplace).not.toHaveBeenCalledWith('/my-day');
    await act(async () => { r.unmount(); });
  });

  test('a wrong PIN and an unknown badge read the SAME generic message (MOB-22-AC3)', async () => {
    mockBadgeSignIn.mockResolvedValue({ status: 'failed' });
    const P = picker();
    const first = await render(<P />);
    await badgeAsync(Code, '0000');
    const wrongPin = (await screen.findByText(Generic)).props.children;
    await act(async () => { first.unmount(); });

    const second = await render(<P />);
    await badgeAsync('00000000000000000000', '4829');
    const unknown = (await screen.findByText(Generic)).props.children;
    expect(unknown).toEqual(wrongPin);
    expect(mockReplace).not.toHaveBeenCalledWith('/my-day');
    await act(async () => { second.unmount(); });
  });

  test('something that is not a badge (an asset label) is refused with the same generic message, never sent', async () => {
    const P = picker();
    const r = await render(<P />);
    await badgeAsync('AST-000142', '4829');

    expect(await screen.findByText(Generic)).toBeTruthy();
    expect(mockBadgeSignIn).not.toHaveBeenCalled();
    await act(async () => { r.unmount(); });
  });
});

describe('K8-63(5): mockup items that yield to rulings (SA-4)', () => {
  test('the PIN step of a workstation sign-in never offers fingerprint or face unlock (MOB-18-AC2)', async () => {
    const P = picker();
    const r = await render(<P />);
    const user = userEvent.setup();
    await user.type(await screen.findByTestId('ww-badge-code'), Code);
    const next = screen.queryByText('Next');
    if (next !== null) await user.press(next);
    await screen.findByTestId('ww-badge-pin');

    expect(screen.queryByText(/fingerprint|face|biometric|Touch ID|Face ID/i)).toBeNull();
    await act(async () => { r.unmount(); });
  });

  test("the idle sign-out time shown is the SERVER's workstationIdleMinutes (GET /mobile/config), not the mockup's 3", async () => {
    mockGet.mockImplementation(async (path: string) => (path === '/api/v1/mobile/config'
      ? { kind: 'ok', status: 200, replayed: false, body: { workstationIdleMinutes: 7, mode: 'workstation', pushProvider: null } }
      : { kind: 'ok', status: 200, replayed: false, body: {} }));
    const P = picker();
    const r = await render(<P />);

    expect(await screen.findByText(/7 min/)).toBeTruthy();
    expect(screen.queryByText(/3 min/)).toBeNull();
    await act(async () => { r.unmount(); });
  });
});

describe('PLT-53-R8-AC1/AC3 (K8-58): the operator\'s my day', () => {
  const MyDay = () => load<{ default: ComponentType }>('../app/my-day', 'PLT-53-R8').default;

  test('a badge session lists GET /api/v1/mobile/preuse items and never asks /scheduling/my-day', async () => {
    mockKind = 'badge';
    mockGet.mockImplementation(async (path: string) => (path === '/api/v1/mobile/preuse'
      ? { kind: 'ok', status: 200, replayed: false, body: { items: [
        { cycleId: 'c-1', pmScheduleId: 'pm-1', pmNumber: 'PM-000210', pmName: 'Forklift 3 pre-use check', assetId: 'a-1', assetLabel: 'FLT-03 Forklift 3',
          siteId: 's-1', siteTzId: 'America/Chicago', dayLocalDate: '2026-11-12', status: 'due', submissionId: null, defectWorkOrderId: null, defectWorkOrderNumber: null },
      ] } }
      : { kind: 'ok', status: 200, replayed: false, body: { items: [] } }));
    const M = MyDay();
    const r = await render(<M />);

    expect(await screen.findByText(/Forklift 3 pre-use check/)).toBeTruthy();
    expect(screen.getByText(/FLT-03 Forklift 3/)).toBeTruthy();
    expect(mockGet.mock.calls.map(c => String(c[0]))).toContain('/api/v1/mobile/preuse');
    expect(mockGet.mock.calls.some(c => String(c[0]).includes('/scheduling/my-day'))).toBe(false);
    // limited action set: nothing to approve, export or administer is offered
    expect(screen.queryByText(/Approve|Export|Administer|Devices/i)).toBeNull();
    await act(async () => { r.unmount(); });
  });
});
