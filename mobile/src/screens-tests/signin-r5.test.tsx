// Run 8 R5a MR8-33-AC1 / K8-67(11) (QA Engineer, tests first, RED): the sign-in screen tells the truth about the
// methods the app does not have yet - passkey and single sign-on (SAML) read "Not available in the app yet" and do
// NOTHING (no sign-in call, no navigation, no request). MR8-33-AC2 (guard): only the wrenchwell:// scheme is
// registered and no associated domain / verified https intent filter is declared. Pins: r5Contract S7.
import { act, render, screen, userEvent } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { NotAvailableYet, load } from '../testing/r5Contract';

const mockReplace = jest.fn();
const mockPush = jest.fn();
jest.mock('expo-router', () => ({
  __esModule: true,
  router: { replace: (...a: unknown[]) => mockReplace(...a), push: (...a: unknown[]) => mockPush(...a) },
}));

const mockSignIn = jest.fn();
const mockNet = jest.fn();
jest.mock('../auth/session', () => ({
  __esModule: true,
  signInAsync: (...a: unknown[]) => mockSignIn(...a),
  registerDeviceAsync: jest.fn(),
  client: () => ({ get: mockNet, post: mockNet, send: mockNet }),
}));

jest.mock('../auth/appLock', () => ({ __esModule: true, hasPinAsync: async () => true }));

const signIn = () => load<{ default: ComponentType }>('../app/sign-in', 'MR8-33').default;

describe('MR8-33-AC1: passkey and single sign-on are labelled, not offered', () => {
  test('both methods are shown with "Not available in the app yet"', async () => {
    const S = signIn();
    await act(async () => { render(<S />); });
    expect(screen.getAllByText(/Passkey/i).length).toBeGreaterThan(0);
    expect(screen.getAllByText(/Single sign-on/i).length).toBeGreaterThan(0);
    expect(screen.getAllByText(new RegExp(NotAvailableYet)).length).toBeGreaterThanOrEqual(2); // RED: neither is on the screen
  });

  test('pressing them does nothing: no sign-in, no navigation, no request', async () => {
    const S = signIn();
    await act(async () => { render(<S />); });
    const user = userEvent.setup();
    await user.press(screen.getAllByText(/Passkey/i)[0]);
    await user.press(screen.getAllByText(/Single sign-on/i)[0]);
    expect(mockSignIn).not.toHaveBeenCalled();
    expect(mockReplace).not.toHaveBeenCalled();
    expect(mockPush).not.toHaveBeenCalled();
    expect(mockNet).not.toHaveBeenCalled();
  });
});

describe('MR8-33-AC2: links limited to the custom scheme (config scan, guard)', () => {
  test('app.json registers only "wrenchwell" and declares no associated domain or verified https filter', () => {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const cfg = require('../../app.json') as { expo: Record<string, unknown> };
    const expo = cfg.expo as { scheme?: unknown; ios?: Record<string, unknown>; android?: Record<string, unknown> };
    expect(expo.scheme).toBe('wrenchwell');
    expect(expo.ios?.associatedDomains).toBeUndefined();
    const filters = (expo.android?.intentFilters ?? []) as { autoVerify?: boolean; data?: unknown }[];
    expect(filters.some(f => f.autoVerify === true || JSON.stringify(f.data ?? '').includes('https'))).toBe(false);
  });
});
