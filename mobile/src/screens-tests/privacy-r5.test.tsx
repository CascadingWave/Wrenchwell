// Run 8 R5a MR8-22-AC4 / K8-67(5) (QA Engineer, tests first, RED): scr-mob-privacy at /settings/privacy. NO crash-
// report toggle is built (PLT-04 / D42: nothing leaves the device unasked); in its place an explicit "Share diagnostics"
// ACTION opens the OS share sheet (react-native Share.share) with the ring buffer. Nothing is sent automatically - not
// on mount, not on the share (the share sheet is the user's choice of where it goes). WIRING: the settings screen has a
// "Privacy" row that opens /settings/privacy. Pins: r5Contract S6.
import { act, render, screen, userEvent } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { Share } from 'react-native';
import { load } from '../testing/r5Contract';
import { log } from '../diag/log';

const mockPush = jest.fn();
jest.mock('expo-router', () => ({
  __esModule: true,
  router: { push: (...a: unknown[]) => mockPush(...a), replace: jest.fn(), back: jest.fn() },
  useLocalSearchParams: () => ({}),
  Link: () => null,
}));

const mockNet = jest.fn(async () => ({ kind: 'network' as const, error: 'offline' }));
jest.mock('../auth/session', () => ({
  __esModule: true,
  client: () => ({ get: mockNet, post: mockNet, put: mockNet, send: mockNet }),
  signOutAsync: jest.fn(async () => undefined),
  hasAccess: () => true,
}));

const privacy = () => load<{ default: ComponentType }>('../app/settings/privacy', 'MR8-22').default;
let fetchSpy: jest.Mock;

beforeEach(() => {
  mockPush.mockClear();
  mockNet.mockClear();
  fetchSpy = jest.fn();
  (globalThis as { fetch?: unknown }).fetch = fetchSpy;
});

describe('scr-mob-privacy: an explicit Share diagnostics action, no crash-report toggle', () => {
  test('shows Location and Camera, a Share diagnostics button, and NO switch or crash-report wording', async () => {
    const P = privacy();
    await act(async () => { render(<P />); });
    expect(screen.getByText('Location')).toBeTruthy();
    expect(screen.getByText(/Used only when you tap Use my location/)).toBeTruthy();
    expect(screen.getByText('Camera')).toBeTruthy();
    expect(screen.getByRole('button', { name: /Share diagnostics/ })).toBeTruthy();
    expect(screen.queryAllByRole('switch')).toHaveLength(0); // the mockup's toggle is NOT built (K8-67 5)
    expect(screen.queryByText(/crash report/i)).toBeNull();
  });

  test('nothing is shared or sent on mount; the tap opens the OS share sheet with the buffer; still no network', async () => {
    const share = jest.spyOn(Share, 'share').mockResolvedValue({ action: 'sharedAction' } as never);
    log('sync.cursor_reset', { collection: 'work_order' }); // a known entry in the buffer
    const P = privacy();
    await act(async () => { render(<P />); });
    expect(share).not.toHaveBeenCalled(); // never automatic

    const user = userEvent.setup();
    await user.press(screen.getByRole('button', { name: /Share diagnostics/ }));
    expect(share).toHaveBeenCalledTimes(1);
    const content = share.mock.calls[0][0] as { message?: string };
    expect(content.message).toContain('sync.cursor_reset');
    expect(mockNet).not.toHaveBeenCalled();
    expect(fetchSpy).not.toHaveBeenCalled();
  });
});

describe('WIRING: settings opens the privacy screen', () => {
  test('the settings screen has a Privacy row that pushes /settings/privacy', async () => {
    const S = load<{ default: ComponentType }>('../app/settings/index', 'MR8-22').default;
    await act(async () => { render(<S />); });
    const user = userEvent.setup();
    await user.press(await screen.findByText('Privacy'));
    expect(mockPush).toHaveBeenCalledWith('/settings/privacy');
  });
});
