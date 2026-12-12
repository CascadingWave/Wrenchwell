// Run 8 R5b MOB-19-AC4 screens (QA Engineer, tests first, RED): scr-mob-unlock "Biometric prompt" and scr-mob-pin-setup
// "Also allow fingerprint or face". Biometric first, PIN always offered (Rosalie: gloves and cold hands); a failed or
// cancelled prompt falls back to the PIN; a locked-out answer never offers the PIN. The app-lock module is mocked here
// (its own rules are r5b-biometric-lock.test.tsx). Pins: r5bContract B4.
import { render, screen, userEvent, waitFor } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { BiometricCopy, load } from '../testing/r5bContract';

const mockReplace = jest.fn();
jest.mock('expo-router', () => ({
  __esModule: true,
  router: { replace: (...a: unknown[]) => mockReplace(...a), push: jest.fn(), back: jest.fn() },
  useLocalSearchParams: () => ({}),
}));

const mockUnlockPin = jest.fn();
const mockUnlockBio = jest.fn();
const mockBioAvailable = jest.fn();
const mockCanOffer = jest.fn();
const mockSetBio = jest.fn();
const mockSetPin = jest.fn();
jest.mock('../auth/appLock', () => ({
  __esModule: true,
  unlockWithPinAsync: (...a: unknown[]) => mockUnlockPin(...a),
  unlockWithBiometricAsync: (...a: unknown[]) => mockUnlockBio(...a),
  biometricAvailableAsync: () => mockBioAvailable(),
  canOfferBiometricAsync: () => mockCanOffer(),
  setBiometricEnabledAsync: (...a: unknown[]) => mockSetBio(...a),
  setPinAsync: (...a: unknown[]) => mockSetPin(...a),
  hasPinAsync: async () => true,
}));

jest.mock('../push/router', () => ({
  __esModule: true,
  appNotificationRouter: () => null,
}));

const mockTakePending = jest.fn((): string | null => null);
jest.mock('../domain/deepLink', () => ({
  __esModule: true,
  takePendingLink: () => mockTakePending(),
}));

const unlock = () => load<{ default: ComponentType }>('../app/unlock', 'MOB-19-AC4').default;
async function renderUnlockAsync(): Promise<void> {
  const U = unlock();
  await render(<U />);
}

const pinSetup = () => load<{ default: ComponentType }>('../app/pin-setup', 'MOB-19-AC4').default;

beforeEach(() => {
  mockReplace.mockClear();
  mockUnlockPin.mockReset();
  mockUnlockBio.mockReset().mockResolvedValue({ ok: true });
  mockBioAvailable.mockReset().mockResolvedValue(true);
  mockCanOffer.mockReset().mockResolvedValue(true);
  mockSetBio.mockReset().mockResolvedValue(undefined);
  mockSetPin.mockReset().mockResolvedValue({ ok: true });
  mockTakePending.mockReset().mockReturnValue(null);
});

describe('scr-mob-unlock: biometric first, PIN always offered', () => {
  test('available: the prompt state shows and the platform prompt starts by itself; success opens my day', async () => {
    await renderUnlockAsync();
    expect(await screen.findByText(BiometricCopy.prompt)).toBeTruthy(); // RED today: PIN only
    expect(screen.getByText(BiometricCopy.usePin)).toBeTruthy();
    await waitFor(() => expect(mockUnlockBio).toHaveBeenCalledTimes(1));
    await waitFor(() => expect(mockReplace).toHaveBeenCalledWith('/my-day'));
    expect(mockUnlockPin).not.toHaveBeenCalled();
  });

  test('a held deep link opens after a biometric unlock, like after the PIN', async () => {
    mockTakePending.mockReturnValue('/wo/0192f3a0-7b2e-7c11-9d4a-5e6f7a8b9c0d');
    await renderUnlockAsync();
    await waitFor(() => expect(mockReplace).toHaveBeenCalledWith('/wo/0192f3a0-7b2e-7c11-9d4a-5e6f7a8b9c0d'));
  });

  test('a cancelled prompt falls back to the PIN entry with "Use fingerprint"; pressing it prompts again', async () => {
    mockUnlockBio.mockResolvedValue({ ok: false, reason: 'biometric_failed', requireOnline: false });
    await renderUnlockAsync();
    expect(await screen.findByTestId('ww-unlock-pin')).toBeTruthy();
    expect(screen.getByText('Enter your PIN')).toBeTruthy();
    expect(mockReplace).not.toHaveBeenCalled();
    const user = userEvent.setup();
    await user.press(screen.getByText(BiometricCopy.useFingerprint));
    await waitFor(() => expect(mockUnlockBio).toHaveBeenCalledTimes(2));
  });

  test('"Use PIN instead" goes straight to the PIN entry, and the PIN still unlocks', async () => {
    mockUnlockBio.mockReturnValue(new Promise(() => undefined)); // the platform prompt is still up
    mockUnlockPin.mockResolvedValue({ ok: true });
    await renderUnlockAsync();
    const user = userEvent.setup();
    await user.press(await screen.findByText(BiometricCopy.usePin));
    await user.type(await screen.findByTestId('ww-unlock-pin'), '482915');
    await user.press(screen.getByRole('button', { name: 'Unlock' }));
    await waitFor(() => expect(mockReplace).toHaveBeenCalledWith('/my-day'));
    expect(mockUnlockPin).toHaveBeenCalledWith('482915');
  });

  test('negative: a locked-out answer shows the online sign-in state and offers NO PIN field', async () => {
    mockUnlockBio.mockResolvedValue({ ok: false, reason: 'locked_out', requireOnline: true });
    await renderUnlockAsync();
    expect(await screen.findByText(/Sign in online to continue/)).toBeTruthy();
    expect(screen.queryByTestId('ww-unlock-pin')).toBeNull();
    expect(mockReplace).not.toHaveBeenCalled();
  });

  test('control: not available - PIN entry only, no prompt, no fingerprint wording', async () => {
    mockBioAvailable.mockResolvedValue(false);
    await renderUnlockAsync();
    expect(await screen.findByTestId('ww-unlock-pin')).toBeTruthy();
    await waitFor(() => expect(mockBioAvailable).toHaveBeenCalled()); // it was asked, and answered no
    expect(mockUnlockBio).not.toHaveBeenCalled();
    expect(screen.queryByText(/fingerprint|face/i)).toBeNull();
  });
});

describe('scr-mob-pin-setup: "Also allow fingerprint or face"', () => {
  async function checkedBoxAsync(want: boolean) {
    const user = userEvent.setup();
    const box = await screen.findByRole('checkbox', { name: BiometricCopy.enrol }); // RED today: no such option
    if ((box.props.accessibilityState?.checked === true) !== want) await user.press(box);
    await waitFor(() => expect(screen.getByRole('checkbox', { name: BiometricCopy.enrol }).props.accessibilityState?.checked === true).toBe(want));
    return user;
  }

  test('checked: Save PIN sets the PIN, THEN turns biometric on', async () => {
    const P = pinSetup();
    await render(<P />);
    const user = await checkedBoxAsync(true);
    await user.type(screen.getByTestId('ww-pin-setup-pin'), '482915');
    await user.press(screen.getByTestId('ww-pin-setup-save'));
    await waitFor(() => expect(mockSetBio).toHaveBeenCalledWith(true));
    expect(mockSetPin).toHaveBeenCalledWith('482915');
    expect(mockSetPin.mock.invocationCallOrder[0]).toBeLessThan(mockSetBio.mock.invocationCallOrder[0]);
  });

  test('unchecked: biometric is never turned on', async () => {
    const P = pinSetup();
    await render(<P />);
    const user = await checkedBoxAsync(false);
    await user.type(screen.getByTestId('ww-pin-setup-pin'), '482915');
    await user.press(screen.getByTestId('ww-pin-setup-save'));
    await waitFor(() => expect(mockSetPin).toHaveBeenCalled());
    expect(mockSetBio).not.toHaveBeenCalledWith(true);
  });

  test('negative: a refused PIN never turns biometric on (biometric only after a PIN exists)', async () => {
    mockSetPin.mockResolvedValue({ ok: false, reason: 'That PIN is too easy to guess.' });
    const P = pinSetup();
    await render(<P />);
    const user = await checkedBoxAsync(true);
    await user.type(screen.getByTestId('ww-pin-setup-pin'), '111111');
    await user.press(screen.getByTestId('ww-pin-setup-save'));
    await waitFor(() => expect(mockSetPin).toHaveBeenCalled());
    expect(mockSetBio).not.toHaveBeenCalledWith(true);
  });

  test('control: the platform cannot offer biometric - no option shown', async () => {
    mockCanOffer.mockResolvedValue(false);
    const P = pinSetup();
    await render(<P />);
    await waitFor(() => expect(mockCanOffer).toHaveBeenCalled());
    expect(screen.queryByText(BiometricCopy.enrol)).toBeNull();
  });
});
