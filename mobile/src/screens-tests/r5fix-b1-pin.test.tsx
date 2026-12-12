// Run 8 R5 review fix round (QA Engineer, tests first, RED) - b1 (verify_d0850a7 #1, register K8-82): PIN setup ALWAYS
// writes the biometric choice. An unticked "Also allow fingerprint or face" box (or a phone that cannot offer biometric)
// writes setBiometricEnabledAsync(false), so an older 'ww.bio.enabled' = '1' never survives a re-enrolment after a wipe.
// Pins: r5fixContract F-b1. The keystore-erase half is r5fix-session.test.tsx.
import { render, screen, userEvent, waitFor } from '@testing-library/react-native';
import { BiometricCopy } from '../testing/r5bContract';

const mockNav: string[] = [];
jest.mock('expo-router', () => ({
  __esModule: true,
  router: { replace: (t: unknown) => { mockNav.push(String(t)); }, push: (t: unknown) => { mockNav.push(String(t)); } },
  useLocalSearchParams: () => ({}),
}));

const mockSetPin = jest.fn();
const mockCanOffer = jest.fn();
const mockSetBio = jest.fn();
jest.mock('../auth/appLock', () => ({
  __esModule: true,
  setPinAsync: (...a: unknown[]) => mockSetPin(...a),
  hasPinAsync: async () => false,
  canOfferBiometricAsync: () => mockCanOffer(),
  setBiometricEnabledAsync: (...a: unknown[]) => mockSetBio(...a),
}));

import PinSetup from '../app/pin-setup';

beforeEach(() => {
  mockNav.length = 0;
  mockSetPin.mockReset().mockResolvedValue({ ok: true });
  mockCanOffer.mockReset().mockResolvedValue(true);
  mockSetBio.mockReset().mockResolvedValue(undefined);
});

async function savePinAsync(o: { untick?: boolean; offer?: boolean } = {}): Promise<void> {
  await render(<PinSetup />);
  const user = userEvent.setup();
  if (o.offer !== false) await screen.findByRole('checkbox', { name: BiometricCopy.enrol }); // canOffer has settled
  if (o.untick === true) {
    const box = screen.getByRole('checkbox', { name: BiometricCopy.enrol });
    await user.press(box);
    await waitFor(() => expect(screen.getByRole('checkbox', { name: BiometricCopy.enrol }).props.accessibilityState?.checked).toBe(false));
  }
  await user.type(screen.getByTestId('ww-pin-setup-pin'), '482915');
  await user.press(screen.getByTestId('ww-pin-setup-save'));
  await waitFor(() => expect(mockNav).toContain('/my-day'));
}

describe('b1: PIN setup writes the biometric choice both ways', () => {
  test('box UNticked: setBiometricEnabledAsync(false) is written after the PIN was accepted', async () => {
    await savePinAsync({ untick: true });
    // RED today: an unticked box writes nothing, so an earlier '1' survives
    expect(mockSetBio).toHaveBeenCalledWith(false);
    expect(mockSetBio).not.toHaveBeenCalledWith(true);
  });

  test('the phone cannot offer biometric: setBiometricEnabledAsync(false) is still written', async () => {
    mockCanOffer.mockResolvedValue(false);
    await savePinAsync({ offer: false });
    expect(screen.queryByRole('checkbox', { name: BiometricCopy.enrol })).toBeNull();
    expect(mockSetBio).toHaveBeenCalledWith(false); // RED today: nothing written
  });

  test('control: box ticked writes true, once, after setPinAsync', async () => {
    await savePinAsync();
    await waitFor(() => expect(mockSetBio).toHaveBeenCalledWith(true));
    expect(mockSetBio).toHaveBeenCalledTimes(1);
    expect(mockSetPin.mock.invocationCallOrder[0]).toBeLessThan(mockSetBio.mock.invocationCallOrder[0]);
  });

  test('a refused PIN writes no biometric choice at all (negative)', async () => {
    mockSetPin.mockResolvedValue({ ok: false, reason: 'That PIN is too easy to guess. Pick another.' });
    await render(<PinSetup />);
    const user = userEvent.setup();
    await user.type(screen.getByTestId('ww-pin-setup-pin'), '123456');
    await user.press(screen.getByTestId('ww-pin-setup-save'));
    expect(await screen.findByText(/too easy to guess/)).toBeTruthy();
    expect(mockSetBio).not.toHaveBeenCalled();
  });
});
