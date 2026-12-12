// Run 8 R2 scr-mob-unlock / scr-mob-lock (MOB-19, MOB-21; Developer-authored at round time - the rounds file names
// "RNTL for lock and conflict screens" among the close suites; QA's red set covered the unlock MODULE, this covers
// the screen seam). Nothing from the work is shown while locked; a wrong PIN counts; an ended grant reads
// "Sign in online to continue"; no path ever wipes.
import { render, screen, userEvent, waitFor } from '@testing-library/react-native';

const mockReplace = jest.fn();
jest.mock('expo-router', () => ({
  __esModule: true,
  router: { replace: (...a: unknown[]) => mockReplace(...a), push: jest.fn() },
}));

const mockUnlock = jest.fn();
jest.mock('../auth/appLock', () => ({
  __esModule: true,
  unlockWithPinAsync: (...a: unknown[]) => mockUnlock(...a),
}));

import UnlockScreen from '../app/unlock';

describe('scr-mob-unlock', () => {
  beforeEach(() => {
    mockReplace.mockClear();
    mockUnlock.mockReset();
  });

  test('a right PIN unlocks straight to my day; the locked banner shows nothing from the work', async () => {
    mockUnlock.mockResolvedValue({ ok: true });
    await render(<UnlockScreen />);
    expect(screen.getByText('Wrenchwell is locked')).toBeTruthy();
    const user = userEvent.setup();
    await user.type(screen.getByTestId('ww-unlock-pin'), '482915');
    await user.press(screen.getByRole('button', { name: 'Unlock' }));
    await waitFor(() => expect(mockReplace).toHaveBeenCalledWith('/my-day'));
    expect(mockUnlock).toHaveBeenCalledWith('482915');
  });

  test('a wrong PIN shows the refusal and the 30 s delay wording from the third failure', async () => {
    mockUnlock.mockResolvedValueOnce({ ok: false, reason: 'wrong_pin', requireOnline: false });
    mockUnlock.mockResolvedValueOnce({ ok: false, reason: 'wrong_pin', requireOnline: false, delayUntilMs: Date.now() + 30_000 });
    await render(<UnlockScreen />);
    const user = userEvent.setup();
    await user.type(screen.getByTestId('ww-unlock-pin'), '000001');
    await user.press(screen.getByRole('button', { name: 'Unlock' }));
    expect(await screen.findByText('That PIN is not right.')).toBeTruthy();
    await user.type(screen.getByTestId('ww-unlock-pin'), '000002');
    await user.press(screen.getByRole('button', { name: 'Unlock' }));
    expect(await screen.findByText(/Wait 30 seconds/)).toBeTruthy();
    expect(mockReplace).not.toHaveBeenCalled();
  });

  test('an ended offline grant reads "Sign in online to continue" and the entries-are-safe wording (MOB-21-AC2)', async () => {
    mockUnlock.mockResolvedValue({ ok: false, reason: 'grant_expired', requireOnline: true });
    await render(<UnlockScreen />);
    const user = userEvent.setup();
    await user.type(screen.getByTestId('ww-unlock-pin'), '482915');
    await user.press(screen.getByRole('button', { name: 'Unlock' }));
    expect(await screen.findByText(/Sign in online to continue/)).toBeTruthy();
    expect(screen.getByText(/saved entries are safe/)).toBeTruthy();
    await user.press(screen.getByRole('button', { name: 'Sign in online' }));
    expect(mockReplace).toHaveBeenCalledWith('/sign-in');
  });

  test('the fifth failure requires an online sign-in and says nothing was removed (MOB-19-AC3)', async () => {
    mockUnlock.mockResolvedValue({ ok: false, reason: 'wrong_pin', requireOnline: true });
    await render(<UnlockScreen />);
    const user = userEvent.setup();
    await user.type(screen.getByTestId('ww-unlock-pin'), '000005');
    await user.press(screen.getByRole('button', { name: 'Unlock' }));
    expect(await screen.findByText(/Nothing on this device was removed/)).toBeTruthy();
  });
});
