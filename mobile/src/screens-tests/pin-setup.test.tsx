// Run 8 R2 review fix round 3 (QA Engineer, tests-first, RED): verify_48f3a92.md finding 1 - a PIN is actually
// ENROLLED. Contracts (FIXED by the Developer): a new screen at route /pin-setup (src/app/pin-setup.tsx) calls
// setPinAsync and routes '/my-day'; the sign-in and MFA screens route to '/pin-setup' when hasPinAsync() is false
// after signed_in; the unlock screen routes to '/pin-setup' on reason 'no_pin_set'.
// QA selector assumptions, encoded ONCE here per the R8Support precedent (the Developer rules at round time and
// updates THIS file only): the PIN input carries testID 'ww-pin-setup-pin' and the save button
// testID 'ww-pin-setup-save' (the ww- convention of unlock.tsx). Lives outside src/app: the route scan never sees it.
import { render, screen, userEvent, waitFor } from '@testing-library/react-native';
import type { ComponentType } from 'react';

const mockNav: string[] = [];
const mockGoTo = (target: unknown) => { mockNav.push(typeof target === 'string' ? target : String((target as { pathname?: string })?.pathname ?? target)); };
jest.mock('expo-router', () => ({
  __esModule: true,
  router: { replace: (...a: unknown[]) => mockGoTo(a[0]), push: (...a: unknown[]) => mockGoTo(a[0]) },
  useLocalSearchParams: () => ({ ticket: 'ticket-1' }),
}));

const mockSignIn = jest.fn();
const mockVerifyMfa = jest.fn();
jest.mock('../auth/session', () => ({
  __esModule: true,
  signInAsync: (...a: unknown[]) => mockSignIn(...a),
  verifyMfaAsync: (...a: unknown[]) => mockVerifyMfa(...a),
  hasAccess: () => true,
}));

const mockSetPin = jest.fn();
const mockHasPin = jest.fn();
const mockUnlock = jest.fn();
jest.mock('../auth/appLock', () => ({
  __esModule: true,
  setPinAsync: (...a: unknown[]) => mockSetPin(...a),
  hasPinAsync: () => mockHasPin(),
  unlockWithPinAsync: (...a: unknown[]) => mockUnlock(...a),
}));

import SignIn from '../app/sign-in';
import Mfa from '../app/sign-in/mfa';
import UnlockScreen from '../app/unlock';

function PinSetup(): ComponentType {
  try {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    return (require('../app/pin-setup') as { default: ComponentType }).default;
  } catch (e) {
    const err = e as { code?: string };
    if (err.code === 'MODULE_NOT_FOUND') throw new Error('not implemented: src/app/pin-setup.tsx arrives with review fix 3 (verify_48f3a92 #1)');
    throw e;
  }
}

beforeEach(() => {
  mockNav.length = 0;
  mockSignIn.mockReset();
  mockVerifyMfa.mockReset();
  mockSetPin.mockReset().mockResolvedValue({ ok: true });
  mockHasPin.mockReset().mockResolvedValue(false);
  mockUnlock.mockReset();
});

describe('F48-1 /pin-setup: the enrolment screen', () => {
  test('a valid PIN is stored through setPinAsync and the screen routes to /my-day', async () => {
    const Screen = PinSetup(); // RED today: the module does not exist
    await render(<Screen />);
    const user = userEvent.setup();
    await user.type(screen.getByTestId('ww-pin-setup-pin'), '482915');
    await user.press(screen.getByTestId('ww-pin-setup-save'));
    await waitFor(() => expect(mockSetPin).toHaveBeenCalledWith('482915'));
    await waitFor(() => expect(mockNav).toContain('/my-day'));
  });

  test('a refused PIN shows the reason and does NOT navigate (MOB-19-AC1)', async () => {
    mockSetPin.mockResolvedValue({ ok: false, reason: 'That PIN is too easy to guess. Pick another.' });
    const Screen = PinSetup();
    await render(<Screen />);
    const user = userEvent.setup();
    await user.type(screen.getByTestId('ww-pin-setup-pin'), '123456');
    await user.press(screen.getByTestId('ww-pin-setup-save'));
    expect(await screen.findByText(/too easy to guess/)).toBeTruthy();
    expect(mockNav).not.toContain('/my-day');
  });
});

describe('F48-1 routing: first sign-in cannot reach /my-day before a PIN exists', () => {
  test('sign-in (signed_in, no PIN) routes to /pin-setup, never /my-day', async () => {
    mockSignIn.mockResolvedValue({ status: 'signed_in' });
    mockHasPin.mockResolvedValue(false);
    await render(<SignIn />);
    const user = userEvent.setup();
    await user.type(screen.getByTestId('ww-org'), 'acme');
    await user.type(screen.getByTestId('ww-email'), 'toni@acme.test');
    await user.type(screen.getByTestId('ww-password'), 'correct horse');
    await user.press(screen.getByTestId('ww-sign-in'));
    // RED today: sign-in replaces straight to /my-day whatever hasPinAsync says
    await waitFor(() => expect(mockNav).toContain('/pin-setup'));
    expect(mockNav).not.toContain('/my-day');
  });

  test('sign-in with a PIN already enrolled still goes straight to /my-day', async () => {
    mockSignIn.mockResolvedValue({ status: 'signed_in' });
    mockHasPin.mockResolvedValue(true);
    await render(<SignIn />);
    const user = userEvent.setup();
    await user.type(screen.getByTestId('ww-org'), 'acme');
    await user.type(screen.getByTestId('ww-email'), 'toni@acme.test');
    await user.type(screen.getByTestId('ww-password'), 'correct horse');
    await user.press(screen.getByTestId('ww-sign-in'));
    await waitFor(() => expect(mockNav).toContain('/my-day'));
    expect(mockNav).not.toContain('/pin-setup');
  });

  test('the MFA step (signed_in, no PIN) routes to /pin-setup, never /my-day', async () => {
    mockVerifyMfa.mockResolvedValue({ status: 'signed_in' });
    mockHasPin.mockResolvedValue(false);
    await render(<Mfa />);
    const user = userEvent.setup();
    await user.type(screen.getByTestId('ww-mfa-code'), '123456');
    await user.press(screen.getByTestId('ww-mfa-submit'));
    await waitFor(() => expect(mockNav).toContain('/pin-setup'));
    expect(mockNav).not.toContain('/my-day');
  });

  test('the unlock screen routes to /pin-setup on reason no_pin_set', async () => {
    mockUnlock.mockResolvedValue({ ok: false, reason: 'no_pin_set', requireOnline: false });
    await render(<UnlockScreen />);
    const user = userEvent.setup();
    await user.type(screen.getByTestId('ww-unlock-pin'), '482915');
    await user.press(screen.getByRole('button', { name: 'Unlock' }));
    // RED today: no_pin_set falls through to the "That PIN is not right." wording and nothing routes
    await waitFor(() => expect(mockNav).toContain('/pin-setup'));
  });
});
