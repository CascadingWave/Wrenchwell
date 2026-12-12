// Run 8 MR8-05 / scr-mob-signin (QA Engineer, tests-first): RNTL smoke - the three fields and the submit render,
// mfa_required navigates to the MFA step, and the password never reaches a log entry (R8-03, D42).
import { render, screen, userEvent, waitFor } from '@testing-library/react-native';

const mockReplace = jest.fn();
const mockPush = jest.fn();
jest.mock('expo-router', () => ({
  __esModule: true,
  router: { replace: (...a: unknown[]) => mockReplace(...a), push: (...a: unknown[]) => mockPush(...a) },
}));

const mockSignInAsync = jest.fn();
const mockRegisterDeviceAsync = jest.fn(); // R1b-delta F5: additive export so the registration seam is observable
jest.mock('../../auth/session', () => ({
  __esModule: true,
  signInAsync: (...a: unknown[]) => mockSignInAsync(...a),
  registerDeviceAsync: (...a: unknown[]) => mockRegisterDeviceAsync(...a),
}));

import SignIn from '../sign-in';
import { diagnostics } from '../../diag/log';

const Password = 'hunter2-very-secret';

describe('scr-mob-signin', () => {
  beforeEach(() => {
    mockReplace.mockClear();
    mockPush.mockClear();
    mockSignInAsync.mockReset();
  });

  test('renders organization, email, password and the submit control', async () => {
    await render(<SignIn />);
    const user = userEvent.setup();
    expect(screen.getByTestId('ww-org')).toBeTruthy();
    expect(screen.getByTestId('ww-email')).toBeTruthy();
    expect(screen.getByTestId('ww-password')).toBeTruthy();
    expect(screen.getByTestId('ww-sign-in')).toBeTruthy();
  });

  test('mfa_required navigates to the MFA step with the ticket', async () => {
    mockSignInAsync.mockResolvedValueOnce({ status: 'mfa_required', ticket: 'ticket-1' });
    await render(<SignIn />);
    const user = userEvent.setup();
    await user.type(screen.getByTestId('ww-org'), 'acme');
    await user.type(screen.getByTestId('ww-email'), 'toni@acme.test');
    await user.type(screen.getByTestId('ww-password'), Password);
    await user.press(screen.getByTestId('ww-sign-in'));

    await waitFor(() => expect(mockPush).toHaveBeenCalledWith({ pathname: '/sign-in/mfa', params: { ticket: 'ticket-1' } }));
    expect(mockSignInAsync).toHaveBeenCalledWith('acme', 'toni@acme.test', Password);
  });

  test('signed_in replaces the route with my day', async () => {
    mockSignInAsync.mockResolvedValueOnce({ status: 'signed_in' });
    await render(<SignIn />);
    const user = userEvent.setup();
    await user.type(screen.getByTestId('ww-password'), Password);
    await user.press(screen.getByTestId('ww-sign-in'));
    await waitFor(() => expect(mockReplace).toHaveBeenCalledWith('/my-day'));
  });

  test('a refusal shows the generic message (no account detail) and stays on the screen', async () => {
    mockSignInAsync.mockResolvedValueOnce({ status: 'failed' });
    await render(<SignIn />);
    const user = userEvent.setup();
    await user.type(screen.getByTestId('ww-email'), 'nobody@acme.test');
    await user.type(screen.getByTestId('ww-password'), Password);
    await user.press(screen.getByTestId('ww-sign-in'));

    await waitFor(() => expect(screen.getByText('Sign-in did not work. Check the organization, email and password.')).toBeTruthy());
    expect(mockReplace).not.toHaveBeenCalled();
    expect(mockPush).not.toHaveBeenCalled();
  });

  test('the password never appears in the diagnostics ring buffer (R8-03)', async () => {
    mockSignInAsync.mockResolvedValueOnce({ status: 'failed' });
    await render(<SignIn />);
    const user = userEvent.setup();
    await user.type(screen.getByTestId('ww-password'), Password);
    await user.press(screen.getByTestId('ww-sign-in'));
    await waitFor(() => expect(mockSignInAsync).toHaveBeenCalled());
    expect(JSON.stringify(diagnostics())).not.toContain(Password);
  });
});

// ---------------------------------------------------------------- R1b-delta review fix round (appended, RED first)
// verify_3c8e7e6.md section 5, SCREEN seam variant. The session suite carries the session-seam variant (preferred
// fix: registration inside session.ts). Both are red today; at fix time the Developer keeps exactly ONE seam's
// arrange and discloses the removal of the other (R8Support Developer-rules convention) - the requirement either way:
// a signed_in outcome without MFA must complete device registration before the user lands on my day.
describe('F5 (screen seam): the SCREEN stays thin - registration lives inside the session seam', () => {
  // Developer adjustment (R1b fix round, review #5; QA's either/or note): the fix put registration INSIDE
  // session.signInAsync/verifyMfaAsync, so the screen never calls registerDeviceAsync; the behavioural coverage
  // is the F5 block in src/auth/__tests__/session.test.ts (both paths POST the registration and store the secret).
  test('signed_in navigates and the screen itself makes no registration call', async () => {
    mockRegisterDeviceAsync.mockClear();
    mockSignInAsync.mockResolvedValueOnce({ status: 'signed_in' });
    await render(<SignIn />);
    const user = userEvent.setup();
    await user.type(screen.getByTestId('ww-password'), Password);
    await user.press(screen.getByTestId('ww-sign-in'));

    await waitFor(() => expect(mockReplace).toHaveBeenCalledWith('/my-day'));
    expect(mockRegisterDeviceAsync).not.toHaveBeenCalled(); // the session seam owns it (session.test.ts F5)
  });
});
