// Run 12 review fix cluster C (QA Engineer; work\fixitems_r2b.txt item 2, LOW; Developer ruling F758 KEEPS the conservative behaviour):
// the status sheet's start gate judges every permit the feed caches in value.permits, and an EXPIRED entry next to a valid current
// permit for the SAME subject still blocks the start (the device cannot tell whether the current permit really covers the expired one's
// scope; the conservative answer is "connect to check"). This is a GUARD: it pins the ruling so a later "skip an expired entry that a
// current permit covers" change fails here. Blocked means the gate's message renders and NO transition op is queued.
// Siblings: the same current permit alone -> one start op queued; online, the expired entry still blocks (validity is checked online too).
// Cross-org: not applicable to a device-local gate (the feed carries only the caller's organization; the server side is RF_CTests).
import { render, screen, userEvent } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { load } from '../testing/r3Contract';
import { createWorldAsync, queuedAsync, wo, type World } from './r3bWorld';

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

let mockParams: Record<string, string> = { id: 'wo-1' };
jest.mock('expo-router', () => ({
  __esModule: true,
  router: { push: jest.fn(), back: jest.fn(), replace: jest.fn() },
  useLocalSearchParams: () => mockParams,
  useFocusEffect: jest.fn(),
  Link: () => null,
}));

const mockGet = jest.fn(async (..._a: unknown[]) => ({ kind: 'network' as const, error: 'offline' }));
jest.mock('../auth/session', () => ({
  __esModule: true,
  ...jest.requireActual('../auth/session'),
  client: () => ({ get: (...a: unknown[]) => mockGet(...a), post: (...a: unknown[]) => mockGet(...a), send: (...a: unknown[]) => mockGet(...a) }),
  hasAccess: () => true,
}));

let mockWorld: World;
let mockOnline = false;
jest.mock('../sync/runtime', () => ({
  __esModule: true,
  syncWorldAsync: async () => mockWorld,
  networkOnline: () => mockOnline,
}));

const status = () => load<{ default: ComponentType }>('../app/wo/[id]/status', 'MOB-05').default;

const minutesAgo = (m: number) => new Date(Date.now() - m * 60_000).toISOString();
const inHours = (h: number) => new Date(Date.now() + h * 3_600_000).toISOString();

/** P-0061: the valid current permit of the order (work_order subject), a hard stop allowed offline for 120 minutes, cached 10 minutes ago. */
const current = () => ({
  id: 'p-61', number: 'P-0061', validTo: inHours(4), status: 'current', templateCode: 'cse_entry', hardStop: true, offlineAllowed: true,
  offlineStalenessMinutes: 120, syncedAt: minutesAgo(10), subjectKind: 'work_order',
});
/** P-0060: an earlier permit of the SAME subject (work_order) that expired an hour ago, still in the cached closure. */
const expired = () => ({
  id: 'p-60', number: 'P-0060', validTo: minutesAgo(60), status: 'expired', templateCode: 'cse_entry', hardStop: true, offlineAllowed: true,
  offlineStalenessMinutes: 120, syncedAt: minutesAgo(10), subjectKind: 'work_order',
});

async function seed(permits: unknown[]) {
  mockWorld = await createWorldAsync([
    wo('wo-1', { status: 'approved', allowedTransitions: ['start'], permitRequired: true, permit: current(), permits }),
  ]);
}

async function pressStart() {
  const S = status();
  await render(<S />);
  const user = userEvent.setup();
  await user.press(await screen.findByText(/Start work/));
}

beforeEach(() => { mockParams = { id: 'wo-1' }; mockOnline = false; });

describe('RF cluster C r2b item 2 (F758 kept): an expired entry next to a valid current permit of the same subject blocks the start', () => {
  test('offline: expired P-0060 beside current P-0061 (same subject) -> blocked with the expired message, nothing queued', async () => {
    await seed([current(), expired()]);
    await pressStart();
    expect(await screen.findByText(/Permit expired or missing: connect to check/)).toBeTruthy();
    expect(await queuedAsync(mockWorld)).toHaveLength(0);
  });

  test('order of the list does not matter: expired first -> blocked, nothing queued', async () => {
    await seed([expired(), current()]);
    await pressStart();
    expect(await screen.findByText(/Permit expired or missing: connect to check/)).toBeTruthy();
    expect(await queuedAsync(mockWorld)).toHaveLength(0);
  });

  test('sibling: online, the expired entry still blocks (validity is judged online too) -> nothing queued', async () => {
    mockOnline = true;
    await seed([current(), expired()]);
    await pressStart();
    expect(await screen.findByText(/Permit expired or missing: connect to check/)).toBeTruthy();
    expect(await queuedAsync(mockWorld)).toHaveLength(0);
  });

  test('sibling: the current permit alone (offline) -> ONE start op carrying permitCachedAt', async () => {
    await seed([current()]);
    await pressStart();
    const ops = await queuedAsync(mockWorld);
    expect(ops).toHaveLength(1);
    expect(JSON.stringify(ops[0])).toContain('permitCachedAt');
  });
});
