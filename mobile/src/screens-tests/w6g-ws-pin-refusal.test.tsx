// Run 8 GATE 4 W6-G mobile pass B (K8-113 (b); Developer-written, DISCLOSED - it pins the Developer's own fix, red first).
// scr-mob-workstation: after a badge sign-in the screen sets the profile's SIGNING PIN (MOB-18) with workstation
// setPinAsync, which refuses what validatePin refuses (W6-F M3). Before this fix the screen ignored the answer: a badge PIN
// failing the 6-digit rule silently left the person with NO signing PIN and opened My day.
// CONTRACT: a refusal shows validatePin's reason, keeps the person on the PIN step, opens nothing and ends the turn that just
// started (fail closed - the workstation turn and the session); an accepted PIN still opens My day.
// REAL: app/workstation. FAKED: the session seam, the workstation module, expo-router, expo-camera, expo-secure-store.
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

const mockSessionSignOut = jest.fn(async () => undefined);
jest.mock('../auth/session', () => ({
  __esModule: true,
  ...jest.requireActual('../auth/session'),
  hasAccess: () => true,
  badgeSignInAsync: jest.fn(async () => ({ status: 'signed_in' })),
  signOutAsync: () => mockSessionSignOut(),
  lastOrganizationAsync: async () => 'acme',
  client: () => ({
    get: async (path: string) => path === '/api/v1/auth/me'
      ? { kind: 'ok', status: 200, replayed: false, body: { user: { id: 'u-tess', name: 'Tess Technician' } } }
      : { kind: 'ok', status: 200, replayed: false, body: { workstationIdleMinutes: 5 } },
    post: jest.fn(async () => ({ kind: 'ok', status: 200, body: {}, replayed: false })),
    send: jest.fn(async () => ({ kind: 'ok', status: 200, body: {}, replayed: false })),
  }),
}));

const mockSetPin = jest.fn();
const mockWsSignOut = jest.fn(async () => undefined);
jest.mock('../workstation', () => ({
  __esModule: true,
  MaxProfiles: 20,
  workstation: () => ({
    profiles: async () => [],
    removeProfile: jest.fn(),
    current: () => null,
    signIn: jest.fn(async () => ({ ok: true, store: {} })),
    signOut: () => mockWsSignOut(),
    setPinAsync: (...a: unknown[]) => mockSetPin(...a),
    touch: jest.fn(),
    tick: jest.fn(),
  }),
}), { virtual: true });

const picker = () => load<{ default: ComponentType }>('../app/workstation', 'MOB-22 / MOB-18').default;

beforeEach(() => {
  mockReplace.mockClear();
  mockSessionSignOut.mockClear();
  mockWsSignOut.mockClear();
  mockSetPin.mockReset();
});

async function badgeAsync(pin: string): Promise<void> {
  const user = userEvent.setup();
  await user.type(await screen.findByTestId('ww-badge-code'), '7K3QH9M2XR4TV8N6PB5W');
  const next = screen.queryByText('Next');
  if (next !== null) await user.press(next);
  await user.type(await screen.findByTestId('ww-badge-pin'), pin);
  await user.press(await screen.findByText('Continue'));
}

describe('W6-G K8-113 (b): the workstation screen answers setPinAsync', () => {
  test('a refused signing PIN shows the reason, stays on the PIN step, opens nothing and ends the turn', async () => {
    mockSetPin.mockResolvedValue({ ok: false, reason: 'Use at least 6 digits.' });
    const P = picker();
    const r = await render(<P />);
    await badgeAsync('4829');

    expect(await screen.findByText('Use at least 6 digits.')).toBeTruthy(); // RED before the fix: the answer was ignored
    expect(mockSetPin).toHaveBeenCalledWith('u-tess', '4829');
    expect(mockReplace).not.toHaveBeenCalledWith('/my-day');
    expect(screen.getByTestId('ww-badge-pin')).toBeTruthy(); // still on the PIN step
    await waitFor(() => expect(mockSessionSignOut).toHaveBeenCalled());
    expect(mockWsSignOut).toHaveBeenCalled();
    await act(async () => { r.unmount(); });
  });

  test('control: an accepted signing PIN opens My day', async () => {
    mockSetPin.mockResolvedValue({ ok: true });
    const P = picker();
    const r = await render(<P />);
    await badgeAsync('482915');

    await waitFor(() => expect(mockReplace).toHaveBeenCalledWith('/my-day'));
    expect(mockSessionSignOut).not.toHaveBeenCalled();
    await act(async () => { r.unmount(); });
  });
});
