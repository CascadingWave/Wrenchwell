// Run 8 R4b review fix K8-66 (5) (QA Engineer, tests first, RED against 80bec08): on a WORKSTATION device a signature
// with no signed-in workstation user is REFUSED - it never falls back to the device app-lock PIN (MOB-18-AC2: a phone
// unlock is the device's identity, not the signer's). verify_80bec08 #5: wo/[id]/sign.tsx:60-63 verified
// unlockWithPinAsync(pin) when workstation().current() was null (e.g. after a restart), and queued the signature.
// Control: with the signed-in workstation user, THEIR own PIN verifies and the op is queued (the R4b behaviour).
// Mock shape follows sign-screen.test.tsx (REAL MemoryStore world + REAL queue).
import { act, render, screen, userEvent } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { load } from '../testing/r3Contract';
import { createWorldAsync, queuedAsync, lookup, wo, type World } from './r3bWorld';

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

jest.mock('expo-router', () => ({
  __esModule: true,
  router: { push: jest.fn(), back: jest.fn(), replace: jest.fn() },
  useLocalSearchParams: () => ({ id: 'wo-1' }),
  useFocusEffect: jest.fn(),
  Link: () => null,
}));

jest.mock('../auth/session', () => ({
  __esModule: true,
  ...jest.requireActual('../auth/session'),
  deviceRowIdAsync: async () => 'dev-row-77',
  hasAccess: () => true,
}));

const mockUnlock = jest.fn(async (..._a: unknown[]) => ({ ok: true as const }));
jest.mock('../auth/appLock', () => ({
  __esModule: true,
  unlockWithPinAsync: (...a: unknown[]) => mockUnlock(...a),
  hasPinAsync: async () => true,
  appLock: () => ({ locked: () => false, touch: jest.fn(), tick: jest.fn() }),
}));

let mockCurrent: { userId: string; displayName: string } | null = null;
const mockVerify = jest.fn(async (_u: string, _p: string) => true);
jest.mock('../workstation', () => ({
  __esModule: true,
  MaxProfiles: 20,
  workstation: () => ({
    current: () => mockCurrent,
    verifyPinAsync: (u: string, p: string) => mockVerify(u, p),
    restoreAsync: async () => mockCurrent,
    touch: jest.fn(),
    tick: jest.fn(),
  }),
}));

let mockWorld: World;
jest.mock('../sync/runtime', () => ({ __esModule: true, syncWorldAsync: async () => mockWorld }));

const sign = () => load<{ default: ComponentType }>('../app/wo/[id]/sign', 'MOB-18 / K8-66').default;

const signable = () => wo('wo-1', {
  steps: [{ id: 'st-sig', title: 'Technician sign-off', required: true, safety: false, rowVersion: 1, stepType: 'signature' }],
});

beforeEach(() => {
  mockUnlock.mockClear();
  mockVerify.mockClear();
  mockCurrent = null;
});

async function signWithAsync(pin: string): Promise<void> {
  const S = sign();
  const r = await render(<S />);
  const user = userEvent.setup();
  await user.type(await screen.findByTestId('ww-sign-pin'), pin);
  await user.press(screen.getByText('Confirm signature'));
  await act(async () => { await new Promise(res => setTimeout(res, 10)); });
  await act(async () => { r.unmount(); }); // K8-37: settle-and-unmount inside one act()
}

describe('K8-66 (5): a workstation signature needs a signed-in workstation user', () => {
  test('no signed-in workstation user: refused, NO op queued, the device app-lock PIN is never tried', async () => {
    mockWorld = await createWorldAsync([signable(), lookup('signature_settings', { part11: false, workstation: true })]);
    await signWithAsync('482915');

    expect(mockUnlock).not.toHaveBeenCalled(); // RED at 80bec08: falls back to unlockWithPinAsync
    expect(await queuedAsync(mockWorld)).toHaveLength(0);
  });

  test('control: the signed-in workstation user\'s OWN PIN verifies and the signature op is queued', async () => {
    mockCurrent = { userId: 'u-tess', displayName: 'Tess Technician' };
    mockWorld = await createWorldAsync([signable(), lookup('signature_settings', { part11: false, workstation: true })]);
    await signWithAsync('482915');

    expect(mockVerify).toHaveBeenCalledWith('u-tess', '482915');
    expect(mockUnlock).not.toHaveBeenCalled();
    const ops = await queuedAsync(mockWorld);
    expect(ops).toHaveLength(1);
    expect(ops[0].kind).toBe('signature');
  });
});
