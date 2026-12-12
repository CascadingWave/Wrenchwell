// K8-96 (2): rewritten - the old Keep-mine resubmit was a data-loss defect.
// Was (R2 review fix round 3, verify_48f3a92 finding 7, screen half): (1) the SERVER value from the conflict ledger
// row's `current` renders, never the error code; (2) Keep mine resubmitted with current.rowVersion (7); (3) with no
// stored current, Keep mine first POSTed /api/v1/mobile/sync/fetch and resubmitted with the fetched rowVersion (9).
// Now: (1) is kept unchanged. (2) becomes: Keep mine POSTs the conflict to the planner (/api/v1/mobile/sync/conflicts)
// with the reason, decision keep_mine and the stored current as the server value; no resubmit, no /work-orders write;
// the op stays parked and the screen reads "Waiting for the planner". (3) becomes: Keep theirs records keep_theirs on
// the server and withdraws the op with a ledger row - and, with no stored current, nothing is fetched first.
// Lives outside src/app so the route scan never sees it.
import { render, screen, userEvent, waitFor } from '@testing-library/react-native';
import { MemoryStore } from '../store/memory';
import { entry, newOp } from '../testing/r2Contract';
import { waitingAsync } from '../conflict/planner';
import type { QueueOp } from '../store/types';

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

const mockBack = jest.fn();
jest.mock('expo-router', () => ({
  __esModule: true,
  router: { back: (...a: unknown[]) => mockBack(...a), replace: jest.fn(), push: jest.fn() },
  useLocalSearchParams: () => ({ opId: 'op-c1' }),
}));

const mockSyncNow = jest.fn(async () => undefined);
let mockStore: MemoryStore;
jest.mock('../sync/runtime', () => ({
  __esModule: true,
  syncWorldAsync: async () => ({ store: mockStore, engine: { syncNow: mockSyncNow }, queue: {} }),
}));

import ConflictScreen from '../app/sync/conflict/[opId]';

const Current = { rowVersion: 7, result: 'failed', changedBy: 'Pat Planner', changedAt: '2026-11-12T07:55:00Z' };

const savedFetch = (globalThis as { fetch?: unknown }).fetch;
afterAll(() => { (globalThis as { fetch?: unknown }).fetch = savedFetch; });

type Call = { url: string; method: string; body: string };

async function seedAsync(withCurrent: boolean): Promise<jest.SpyInstance> {
  mockStore = new MemoryStore();
  await mockStore.open([]);
  const op: QueueOp = {
    ...newOp('op-c1', 'wo-1', 'step_result'), seq: 1, state: 'conflict', attempts: 1,
    lastErrorCode: 'stale_row_version', body: { result: 'passed', rowVersion: 3 },
  };
  await mockStore.saveEntry(entry('e-c1'), op, { opId: 'op-c1', at: '2026-11-12T07:50:00Z', fromState: 'new', toState: 'queued' });
  await mockStore.appendLedger({
    opId: 'op-c1', at: '2026-11-12T07:56:00Z', fromState: 'in_flight', toState: 'conflict',
    detail: withCurrent ? JSON.stringify({ current: Current }) : undefined,
  });
  return jest.spyOn(mockStore, 'updateOp');
}

// ONE recording fetch for the file: the api client is a singleton that binds the global fetch when first built
// (src/api/client.ts), so a per-test swap would never be seen; the call log is reset per test instead.
const calls: Call[] = [];
(globalThis as { fetch: unknown }).fetch = (async (url: RequestInfo | URL, init?: RequestInit) => {
  const u = String(url);
  calls.push({ url: u, method: String(init?.method ?? 'GET'), body: typeof init?.body === 'string' ? init.body : '' });
  if (u.includes('/api/v1/mobile/sync/conflicts')) {
    return new Response(JSON.stringify({ id: 'cf-1' }), { status: 201, headers: { 'Content-Type': 'application/json' } });
  }

  return new Response('{}', { status: 200, headers: { 'Content-Type': 'application/json' } });
}) as typeof fetch;

function raisedBodies(): Record<string, unknown>[] {
  return calls.filter(c => c.url.includes('/api/v1/mobile/sync/conflicts') && c.method === 'POST')
    .map(c => JSON.parse(c.body) as Record<string, unknown>);
}

async function keepMineAsync(): Promise<void> {
  const user = userEvent.setup();
  await user.press(await screen.findByText('Keep mine'));
  await user.type(screen.getByTestId('ww-conflict-reason'), 'The belt really was retightened.');
  await user.press(screen.getByText('Send'));
}

describe('F48-7 screen + K8-96 (2): the stored server value drives the view; decisions go to the server, never a resubmit', () => {
  beforeEach(() => { mockBack.mockClear(); mockSyncNow.mockClear(); calls.length = 0; });

  test('the SERVER value from the ledger current renders - never the error code', async () => {
    await seedAsync(true);
    await render(<ConflictScreen />);
    expect(await screen.findByText(/failed/)).toBeTruthy();
    expect(screen.queryByText(/stale_row_version/)).toBeNull();
  });

  test('keep mine raises the conflict (reason, keep_mine, stored current) - no resubmit, parked waiting for the planner', async () => {
    const updateOp = await seedAsync(true);
    await render(<ConflictScreen />);
    await keepMineAsync();

    await waitFor(() => expect(raisedBodies()).toHaveLength(1));
    expect(raisedBodies()[0]).toMatchObject({
      recordType: 'work_order', recordId: 'wo-1', field: 'step_result',
      decision: 'keep_mine', reason: 'The belt really was retightened.', serverValue: Current,
    });
    expect(calls.some(c => c.url.includes('/work-orders'))).toBe(false);
    expect(calls.some(c => c.url.includes('/api/v1/mobile/sync/fetch'))).toBe(false);
    // the old defect: a re-queued op carrying the server's rowVersion (7) overwrote the office value
    expect(updateOp.mock.calls.map(c => c[0] as QueueOp).some(o => o.state === 'queued')).toBe(false);
    await waitFor(() => expect(mockBack).toHaveBeenCalled());
    expect((await mockStore.getOp('op-c1'))?.state).toBe('conflict');
    expect((await waitingAsync(mockStore)).has('op-c1')).toBe(true);

    // reopened, the screen says it is with the planner and offers no second decision
    await screen.unmount();
    await render(<ConflictScreen />);
    expect(await screen.findByText('Waiting for the planner')).toBeTruthy();
    expect(screen.queryByText('Keep mine')).toBeNull();
    expect(screen.queryByText('Keep theirs')).toBeNull();
  });

  test('keep theirs records keep_theirs on the server and withdraws the op with a ledger row (nothing fetched first)', async () => {
    const updateOp = await seedAsync(false);
    await render(<ConflictScreen />);
    const user = userEvent.setup();
    await user.press(await screen.findByText('Keep theirs'));

    await waitFor(() => expect(raisedBodies()).toHaveLength(1));
    expect(raisedBodies()[0]).toMatchObject({ recordId: 'wo-1', decision: 'keep_theirs', serverValue: null });
    expect(calls.some(c => c.url.includes('/api/v1/mobile/sync/fetch'))).toBe(false);
    expect(calls.some(c => c.url.includes('/work-orders'))).toBe(false);
    await waitFor(() => expect(updateOp).toHaveBeenCalled());
    const ops = updateOp.mock.calls.map(c => c[0] as QueueOp);
    expect(ops.some(o => o.state === 'queued')).toBe(false);
    expect(ops.some(o => o.state === 'withdrawn')).toBe(true);
    expect((await mockStore.getOp('op-c1'))?.state).toBe('withdrawn');
    expect((await mockStore.listLedger('op-c1')).some(r => r.toState === 'withdrawn' && r.fromState === 'conflict')).toBe(true);
    expect((await waitingAsync(mockStore)).has('op-c1')).toBe(false);
  });
});
