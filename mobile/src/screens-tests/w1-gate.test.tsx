// Run 8 WIRING ROUND W1 (QA Engineer, tests first, RED): RULING K8-88 - the shared-phone sign-in gate FAILS CLOSED.
// MR8-17-AC3's gate (sync/runtime.ts previousUserWaitingAsync, used by app/sign-in.tsx) counts the previous user's
// unsent entries before a DIFFERENT person may sign in on a personal phone. When the previous user's partition cannot be
// read - damaged, busy, or an error opening or reading it - the sign-in of a different person is REFUSED with
//   "Entries from the previous user could not be checked. Ask your administrator to remove this phone's data."
// and nothing is sent to the server. Controls: a readable, empty partition lets the other person through; the SAME
// person is never gated; workstation mode is never gated (as now).
// Set-up: an install that already holds A's partition (keystore ww.auth.last_user / ww.auth.personal_users, as after an
// app restart - no world built in memory), the REAL scr-mob-signin and the REAL runtime; only the network (a fetch
// router), the keystore, the store factory and the workstation mode are faked.
import { act, render, screen, userEvent, waitFor } from '@testing-library/react-native';
import type { IntegrityResult } from '../store/types';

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
  router: { replace: jest.fn(), push: jest.fn(), back: jest.fn() },
  useLocalSearchParams: () => ({}),
  useFocusEffect: jest.fn(),
  Link: () => null,
  Redirect: () => null,
}));
jest.mock('expo-camera', () => ({ __esModule: true, CameraView: () => null, useCameraPermissions: () => [{ granted: false }, jest.fn()] }));
jest.mock('expo-device', () => ({ __esModule: true, modelName: 'Pixel 9', osVersion: '16' }));

let mockMode: 'personal' | 'workstation' = 'personal';
jest.mock('../workstation', () => {
  const actual = jest.requireActual('../workstation') as Record<string, unknown>;
  return { __esModule: true, ...actual, deviceModeCached: () => mockMode };
});

/** How A's partition behaves when the gate opens it. */
let mockPartitionA: 'empty' | 'damaged' | 'busy' | 'open_throws' | 'read_throws' = 'empty';
jest.mock('../store/factory', () => ({
  __esModule: true,
  createStoreAsync: async () => {
    const { MemoryStore } = jest.requireActual('../store/memory') as typeof import('../store/memory');
    const s = new MemoryStore();
    const mode = mockPartitionA;
    const open = s.open.bind(s);
    s.open = async (m: never[]): Promise<IntegrityResult> => {
      if (mode === 'open_throws') throw new Error('SQLITE_IOERR');
      const r = await open(m);
      if (mode === 'damaged') return { ...r, damaged: true } as IntegrityResult;
      if (mode === 'busy') return { ...r, busy: true } as IntegrityResult;
      return r;
    };
    if (mode === 'read_throws') {
      s.opsByState = async () => { throw new Error('SQLITE_CORRUPT'); };
    }
    return s;
  },
}));

const A = { id: '0193a1b2-0000-7000-8000-0000000000a1', email: 'tess@northgate.example' };
const B = { email: 'rex@northgate.example' };
const Refusal = "Entries from the previous user could not be checked. Ask your administrator to remove this phone's data.";

const signInCalls: string[] = [];
(globalThis as { fetch: unknown }).fetch = (async (url: RequestInfo | URL, init?: RequestInit) => {
  const u = String(url);
  if (u.includes('/mobile/auth/sign-in')) {
    signInCalls.push(String((JSON.parse(String(init?.body ?? '{}')) as { email?: string }).email));
    return new Response(JSON.stringify({ status: 'mfa_required', ticket: 't-1', methods: ['totp'] }), { status: 200, headers: { 'Content-Type': 'application/json' } });
  }
  return new Response('{}', { status: 200, headers: { 'Content-Type': 'application/json' } });
}) as typeof fetch;

// eslint-disable-next-line import/first
import SignIn from '../app/sign-in';

beforeEach(() => {
  mockVault.clear();
  // an install that already holds A's partition (A signed in earlier, then signed out; the app has restarted since)
  mockVault.set('ww.auth.last_user', JSON.stringify({ id: A.id, email: A.email, organization: 'northgate' }));
  mockVault.set('ww.auth.personal_users', JSON.stringify([A.id]));
  signInCalls.length = 0;
  mockMode = 'personal';
  mockPartitionA = 'empty';
});

async function submitAs(email: string): Promise<void> {
  const r = await render(<SignIn />);
  const user = userEvent.setup();
  await user.type(screen.getByTestId('ww-org'), 'northgate');
  await user.type(screen.getByTestId('ww-email'), email);
  await user.type(screen.getByTestId('ww-password'), 'synthetic-pass-1');
  await user.press(screen.getByTestId('ww-sign-in'));
  await waitFor(() => expect(screen.getByTestId('ww-sign-in')).toBeTruthy());
  await act(async () => { await new Promise(res => setTimeout(res, 50)); });
  mounted = r;
}

let mounted: { unmount: () => void } | null = null;
afterEach(async () => { if (mounted !== null) await act(async () => { mounted!.unmount(); }); mounted = null; });

describe('K8-88: the shared-phone gate fails closed when the previous user\'s entries cannot be checked', () => {
  test.each(['damaged', 'busy', 'open_throws', 'read_throws'] as const)('A\'s partition %s -> B is refused with the K8-88 message and nothing is sent', async (mode) => {
    mockPartitionA = mode;
    await submitAs(B.email);
    expect(await screen.findByText(Refusal)).toBeTruthy(); // RED today: the gate answers 0 (or its error is swallowed as 0)
    expect(signInCalls).toEqual([]); // the sign-in never reaches the server
  });

  test('control: A\'s partition readable with nothing waiting -> B goes on to the server', async () => {
    await submitAs(B.email);
    await waitFor(() => expect(signInCalls).toEqual([B.email]));
    expect(screen.queryByText(Refusal)).toBeNull();
  });

  test('control: the SAME person is never gated, even when the partition is damaged', async () => {
    mockPartitionA = 'damaged';
    await submitAs(A.email);
    await waitFor(() => expect(signInCalls).toEqual([A.email]));
    expect(screen.queryByText(Refusal)).toBeNull();
  });

  test('control: workstation mode is never gated, even when the partition is damaged', async () => {
    mockMode = 'workstation';
    mockPartitionA = 'damaged';
    await submitAs(B.email);
    await waitFor(() => expect(signInCalls).toEqual([B.email]));
    expect(screen.queryByText(Refusal)).toBeNull();
  });
});
