// Run 8 K8-119 #4 (QA Engineer, tests first, RED): the workstation signing PIN refuses for three different reasons (a wrong
// PIN, the 30 s delay, the lock at the 5th wrong PIN) and wo/[id]/sign.tsx shows "That PIN was not accepted." for all of them.
// The mockup design/ui-spec/scr-mob-signature.html state s3 "Wrong PIN" reads EXACTLY "That PIN is not right. 2 tries left.",
// and a locked signer is never told that an online sign-in is needed.
// REAL: the screen, workstation/index (signIn, setPinAsync, verifyPinAsync and its persisted throttle), auth/session (the
// keystore seam, deviceRowIdAsync), a MemoryStore world under a REAL queue (r3bWorld). FAKED: expo-secure-store (in-memory
// vault), expo-router (the route params), and the sync runtime's world (the standing sign-screen seam, sign-k866.test.tsx).
// CONTRACT (for the implementer): after a wrong signing PIN the screen reads "That PIN is not right. N tries left." with
// N = 5 - failures so far (4 after the 1st, 2 after the 3rd - the mockup's s3); a LOCKED profile reads the entry screen's
// sentence "Sign in online to continue." (unlock.tsx wording); nothing is queued in either case. verifyPinAsync's boolean
// answer is NOT changed by this test (w6f-m3 pins it) - the words may come from a new detail method or a richer answer.
import { act, render, screen, userEvent, waitFor } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { load } from '../testing/r3Contract';
import { createWorldAsync, queuedAsync, lookup, wo, type World } from './r3bWorld';
import { workstation } from '../workstation';

const mockVault = new Map<string, string>();
jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async (k: string) => mockVault.get(k) ?? null),
  setItemAsync: jest.fn(async (k: string, v: string) => { mockVault.set(k, v); }),
  deleteItemAsync: jest.fn(async (k: string) => { mockVault.delete(k); }),
}));

jest.mock('expo-router', () => ({
  __esModule: true,
  router: { push: jest.fn(), back: jest.fn(), replace: jest.fn() },
  useLocalSearchParams: () => ({ id: 'wo-1' }),
  useFocusEffect: jest.fn(),
  Link: () => null,
}));

let mockWorld: World;
jest.mock('../sync/runtime', () => ({ __esModule: true, syncWorldAsync: async () => mockWorld }));

const U = '0193a1b2-0000-7000-8000-0000000007b1';
const Good = '482915';
const Wrong = '908172';

const sign = () => load<{ default: ComponentType }>('../app/wo/[id]/sign', 'MOB-18 / K8-119 #4').default;
const signable = () => wo('wo-1', {
  steps: [{ id: 'st-sig', title: 'Technician sign-off', required: true, safety: false, rowVersion: 1, stepType: 'signature' }],
});

beforeEach(async () => {
  mockVault.clear(); // each test starts with no PIN failures (never relying on signIn() to reset them - K8-119 #3)
  mockVault.set('ww.auth.device_id', 'dev-row-77'); // deviceRowIdAsync (the registered device row)
  mockWorld = await createWorldAsync([signable(), lookup('signature_settings', { part11: false, workstation: true })]);
  expect((await workstation().signIn({ userId: U, displayName: 'Tess Technician' })).ok).toBe(true);
  expect((await workstation().setPinAsync(U, Good)).ok).toBe(true);
});
afterEach(() => { jest.restoreAllMocks(); });

async function confirmWith(user: ReturnType<typeof userEvent.setup>, pin: string): Promise<void> {
  await user.type(await screen.findByTestId('ww-sign-pin'), pin);
  await user.press(screen.getByText('Confirm signature'));
  // FX13b-9 (Run 13b R4, test hygiene): no fixed 10 ms sleep; each caller awaits the message it expects (findByText / waitFor), so a
  // loaded machine only makes the wait longer, never the assertion early
}

describe('K8-119 #4: the signer is told what a refused signing PIN means (scr-mob-signature s3)', () => {
  test('a wrong PIN reads "That PIN is not right. N tries left." - 4 after the 1st, 2 after the 3rd (the mockup); nothing queued', async () => {
    const S = sign();
    const r = await render(<S />);
    const user = userEvent.setup();

    await confirmWith(user, Wrong);
    expect(await screen.findByText('That PIN is not right. 4 tries left.')).toBeTruthy(); // RED today: "That PIN was not accepted."
    await confirmWith(user, Wrong);
    // the 2nd answer has replaced the 1st before the 3rd PIN is typed (no sleep; the wording of the 2nd is not pinned here)
    await waitFor(() => expect(screen.queryByText('That PIN is not right. 4 tries left.')).toBeNull());
    await confirmWith(user, Wrong);
    expect(await screen.findByText('That PIN is not right. 2 tries left.')).toBeTruthy();

    expect(await queuedAsync(mockWorld)).toHaveLength(0);
    await act(async () => { r.unmount(); });
  });

  test('a LOCKED profile (5 wrong PINs) is told to sign in online, even with the right PIN; nothing queued', async () => {
    let nowMs = Date.now();
    const spy = jest.spyOn(Date, 'now').mockImplementation(() => nowMs);
    for (let i = 0; i < 5; i++) {
      expect(await workstation().verifyPinAsync(U, Wrong)).toBe(false);
      nowMs += 31_000; // past each delay: all five are counted
    }

    spy.mockRestore(); // the lock is a persisted flag, not a time
    const S = sign();
    const r = await render(<S />);
    const user = userEvent.setup();

    await confirmWith(user, Good);
    expect(await screen.findByText(/Sign in online to continue\./)).toBeTruthy(); // RED today: "That PIN was not accepted."
    await waitFor(() => expect(screen.queryByText(/tries left/)).toBeNull());

    expect(await queuedAsync(mockWorld)).toHaveLength(0);
    await act(async () => { r.unmount(); });
  });
});
