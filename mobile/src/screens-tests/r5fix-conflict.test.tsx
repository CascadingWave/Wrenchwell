// K8-96 (2): rewritten - the old Keep-mine resubmit was a data-loss defect.
// Was (R5 review fix round, register K8-82, r5fixContract F-K): with no stored server current, Keep mine fetched
// /sync/fetch and RESUBMITTED the op with the order's own version (items[0].detail.rowVersion 9), never the K8-71
// top-level sync stamp (42). Under K8-96 nothing is resubmitted, so no rowVersion is chosen at all: Keep mine POSTs the
// conflict to the planner (/api/v1/mobile/sync/conflicts, reason + decision keep_mine), fetches nothing, writes no
// /work-orders call, and the op stays parked as a conflict ("Waiting for planner"). The surviving half of the old
// "never the top-level stamp" point: the conflict report carries no sync stamp - with no stored current, serverValue is
// null (the screen does not go and fetch one), and 42 appears nowhere in what is sent.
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

jest.mock('expo-router', () => ({
  __esModule: true,
  router: { back: jest.fn(), replace: jest.fn(), push: jest.fn() },
  useLocalSearchParams: () => ({ opId: 'op-c1' }),
}));

const mockSyncNow = jest.fn(async () => undefined);
let mockStore: MemoryStore;
jest.mock('../sync/runtime', () => ({
  __esModule: true,
  syncWorldAsync: async () => ({ store: mockStore, engine: { syncNow: mockSyncNow }, queue: {} }),
}));

import ConflictScreen from '../app/sync/conflict/[opId]';

const savedFetch = (globalThis as { fetch?: unknown }).fetch;
afterAll(() => { (globalThis as { fetch?: unknown }).fetch = savedFetch; });

type Call = { url: string; method: string; body: string };

async function seedAsync(): Promise<jest.SpyInstance> {
  mockStore = new MemoryStore();
  await mockStore.open([]);
  const op: QueueOp = {
    ...newOp('op-c1', 'wo-1', 'transition'), seq: 1, state: 'conflict', attempts: 1,
    lastErrorCode: 'stale_row_version', body: { transition: 'start', rowVersion: 3 },
  };
  await mockStore.saveEntry(entry('e-c1'), op, { opId: 'op-c1', at: '2026-11-12T07:50:00Z', fromState: 'new', toState: 'queued' });
  await mockStore.appendLedger({ opId: 'op-c1', at: '2026-11-12T07:56:00Z', fromState: 'in_flight', toState: 'conflict' }); // no current
  return jest.spyOn(mockStore, 'updateOp');
}

function recordFetch(calls: Call[]): void {
  (globalThis as { fetch: unknown }).fetch = (async (url: RequestInfo | URL, init?: RequestInit) => {
    const u = String(url);
    calls.push({ url: u, method: String(init?.method ?? 'GET'), body: typeof init?.body === 'string' ? init.body : '' });
    if (u.includes('/api/v1/mobile/sync/fetch')) {
      // the old trap: a top-level sync stamp 42 and the order's own detail.rowVersion 9
      return new Response(JSON.stringify({ items: [{ id: 'wo-1', rowVersion: 42, status: 'in_progress', detail: { rowVersion: 9 } }] }),
        { status: 200, headers: { 'Content-Type': 'application/json' } });
    }

    if (u.includes('/api/v1/mobile/sync/conflicts')) {
      return new Response(JSON.stringify({ id: 'cf-1' }), { status: 201, headers: { 'Content-Type': 'application/json' } });
    }

    return new Response('{}', { status: 200, headers: { 'Content-Type': 'application/json' } });
  }) as typeof fetch;
}

describe('K8-96 (2): keep mine raises the conflict for the planner - it never resubmits', () => {
  test('posts reason + keep_mine with no stamp, fetches nothing, resubmits nothing, op stays waiting for the planner', async () => {
    const updateOp = await seedAsync();
    const calls: Call[] = [];
    recordFetch(calls);

    await render(<ConflictScreen />);
    const user = userEvent.setup();
    await user.press(await screen.findByText('Keep mine'));
    await user.type(screen.getByTestId('ww-conflict-reason'), 'I really did start it.');
    await user.press(screen.getByText('Send'));

    await waitFor(() => expect(calls.some(c => c.url.includes('/api/v1/mobile/sync/conflicts'))).toBe(true));
    const raised = calls.filter(c => c.url.includes('/api/v1/mobile/sync/conflicts'));
    expect(raised).toHaveLength(1);
    expect(raised[0].method).toBe('POST');
    const sent = JSON.parse(raised[0].body) as Record<string, unknown>;
    expect(sent).toMatchObject({
      recordType: 'work_order', recordId: 'wo-1', field: 'status', decision: 'keep_mine', reason: 'I really did start it.',
    });
    // no sync stamp travels: no stored current means serverValue null, and the old 42 is nowhere in the report
    expect(sent.serverValue).toBeNull();
    expect(raised[0].body).not.toContain('42');

    // nothing goes and fetches a version to resubmit with, and nothing writes the order
    expect(calls.some(c => c.url.includes('/api/v1/mobile/sync/fetch'))).toBe(false);
    expect(calls.some(c => c.url.includes('/work-orders'))).toBe(false);
    // the op is never re-queued (no resubmit of any rowVersion)
    expect(updateOp.mock.calls.map(c => c[0] as QueueOp).some(o => o.state === 'queued')).toBe(false);

    // parked: still a conflict, and marked as waiting for the planner, with a ledger row saying so
    await waitFor(async () => expect((await waitingAsync(mockStore)).get('op-c1')?.conflictId).toBe('cf-1'));
    expect((await mockStore.getOp('op-c1'))?.state).toBe('conflict');
    expect((await mockStore.listLedger('op-c1')).some(r => r.detail === 'Keep mine: sent to the planner')).toBe(true);
  });
});
