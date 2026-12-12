// Run 12 review fix cluster B (QA Engineer, tests first, RED; work\fixitems_r2.txt item 2, MEDIUM safety): the status sheet's offline
// start gate judges EVERY open permit of the order's safety closure that the feed caches in value.permits (Mobile.Contracts
// WorkOrderSyncDetail.Permits, F534), each on its own cache time (syncedAt), and blocks on the FIRST denial; today it judges only
// value.permit (the latest current permit), so a lenient offline-allowed permit hid a hard-stop permit that is not offline-allowed or whose
// cache is older than its limit. Blocked means the gate's message renders and NO transition op is queued. Siblings: every permit lenient ->
// one start op carrying permitCachedAt; online -> the start is queued (validity only). The real permits module decides (permitStartGate).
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

/** P-0052: a hard stop allowed offline for 120 minutes, cached 10 minutes ago (lenient). */
const lenient = () => ({
  id: 'p-52', number: 'P-0052', validTo: inHours(4), status: 'current', templateCode: 'cse_entry', hardStop: true, offlineAllowed: true,
  offlineStalenessMinutes: 120, syncedAt: minutesAgo(10), subjectKind: 'work_order',
});
/** P-0051: a hard stop NOT allowed offline (Tank T-4 subject permit), current. */
const notOffline = () => ({
  id: 'p-51', number: 'P-0051', validTo: inHours(4), status: 'current', templateCode: 'cse_entry', hardStop: true, offlineAllowed: false,
  offlineStalenessMinutes: null, syncedAt: minutesAgo(10), subjectKind: 'asset',
});
/** P-0053: a hard stop allowed offline for 60 minutes whose own cache is 200 minutes old. */
const stale = () => ({
  id: 'p-53', number: 'P-0053', validTo: inHours(4), status: 'current', templateCode: 'cse_entry', hardStop: true, offlineAllowed: true,
  offlineStalenessMinutes: 60, syncedAt: minutesAgo(200), subjectKind: 'location_node',
});

async function seed(permits: unknown[]) {
  mockWorld = await createWorldAsync([
    wo('wo-1', { status: 'approved', allowedTransitions: ['start'], permitRequired: true, permit: lenient(), permits }),
  ]);
}

async function pressStart() {
  const S = status();
  await render(<S />);
  const user = userEvent.setup();
  await user.press(await screen.findByText(/Start work/));
}

beforeEach(() => { mockParams = { id: 'wo-1' }; mockOnline = false; });

describe('RF r2 item 2: the offline start gate judges every open permit in value.permits', () => {
  test('a lenient latest permit does not hide a hard stop that is not allowed offline: blocked, nothing queued', async () => {
    await seed([lenient(), notOffline()]);
    await pressStart();
    expect(await screen.findByText(/This permit needs a connection to start \(hard stop\)/)).toBeTruthy();
    expect(await queuedAsync(mockWorld)).toHaveLength(0);
  });

  test('a permit whose OWN cache is older than its limit blocks the start, although the latest permit is fresh', async () => {
    await seed([lenient(), stale()]);
    await pressStart();
    expect(await screen.findByText(/older than the 60 minute limit/)).toBeTruthy();
    expect(await queuedAsync(mockWorld)).toHaveLength(0);
  });

  test('sibling: every open permit lenient offline -> ONE start op carrying permitCachedAt', async () => {
    await seed([lenient(), { ...lenient(), id: 'p-54', number: 'P-0054', subjectKind: 'asset' }]);
    await pressStart();
    const ops = await queuedAsync(mockWorld);
    expect(ops).toHaveLength(1);
    expect(JSON.stringify(ops[0])).toContain('permitCachedAt');
  });

  test('sibling: online, the not-offline-allowed hard stop does not block (validity only) -> the start is queued', async () => {
    mockOnline = true;
    await seed([lenient(), notOffline()]);
    await pressStart();
    expect(await queuedAsync(mockWorld)).toHaveLength(1);
  });
});
