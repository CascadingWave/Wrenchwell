// Run 8 R1b-delta review finding 5, sibling (QA Engineer): the MFA path registers the device EXACTLY ONCE.
// Green at the screen seam today (mfa.tsx calls registerDeviceAsync); the session suite's Sibling_F5 pins the same
// requirement at the session seam. At fix time exactly one seam keeps the call - this test then asserts "exactly
// once" across whichever seam remains, so a double registration (screen AND session) is caught either way: the
// mocked session module counts only screen-seam calls, and the Developer updates the expected count to 0 with a
// disclosed edit if registration moves fully into session.ts (R8Support Developer-rules convention).
import { render, screen, userEvent, waitFor } from '@testing-library/react-native';

const mockReplace = jest.fn();
jest.mock('expo-router', () => ({
  __esModule: true,
  router: { replace: (...a: unknown[]) => mockReplace(...a), push: jest.fn() },
  useLocalSearchParams: () => ({ ticket: 'ticket-1' }),
}));

const mockVerifyMfaAsync = jest.fn();
const mockRegisterDeviceAsync = jest.fn();
jest.mock('../../auth/session', () => ({
  __esModule: true,
  verifyMfaAsync: (...a: unknown[]) => mockVerifyMfaAsync(...a),
  registerDeviceAsync: (...a: unknown[]) => mockRegisterDeviceAsync(...a),
}));

import Mfa from '../sign-in/mfa';

describe('scr-mob-mfa registration (F5 sibling)', () => {
  beforeEach(() => {
    mockReplace.mockClear();
    mockVerifyMfaAsync.mockReset();
    mockRegisterDeviceAsync.mockReset();
  });

  // Developer adjustment (R1b fix round, review #5; QA's either/or note): registration lives inside
  // session.verifyMfaAsync now, so the SCREEN makes no registration call; the behavioural coverage is the F5
  // block in src/auth/__tests__/session.test.ts.
  test('a verified code navigates; the screen itself makes no registration call', async () => {
    mockVerifyMfaAsync.mockResolvedValueOnce({ status: 'signed_in' });
    await render(<Mfa />);
    const user = userEvent.setup();
    await user.type(screen.getByTestId('ww-mfa-code'), '123456');
    await user.press(screen.getByTestId('ww-mfa-submit'));

    await waitFor(() => expect(mockReplace).toHaveBeenCalledWith('/my-day'));
    expect(mockRegisterDeviceAsync).not.toHaveBeenCalled(); // the session seam owns it (session.test.ts F5)
  });

  test('a wrong code registers nothing and stays on the screen', async () => {
    mockVerifyMfaAsync.mockResolvedValueOnce({ status: 'failed' });
    await render(<Mfa />);
    const user = userEvent.setup();
    await user.type(screen.getByTestId('ww-mfa-code'), '999999');
    await user.press(screen.getByTestId('ww-mfa-submit'));

    await waitFor(() => expect(mockVerifyMfaAsync).toHaveBeenCalled());
    expect(mockRegisterDeviceAsync).not.toHaveBeenCalled();
    expect(mockReplace).not.toHaveBeenCalled();
  });
});
