// Run 12 review fix cluster H, R4 delta item 2 (QA25, red first; head 9ffcec86): work\fixitems_r4b.txt "R4 delta review" item 2 (LOW), the
// pre-use screen src/app/preuse/[cycleId].tsx. QA contract (each lives here once; the Developer honours it or raises it):
// H2a. A stale rejected asset_out_of_service op of this cycle (kept from an earlier visit) does NOT keep the banner when the ONLINE asset read
//      says the asset is back in service: the online asset read wins (today the stale op alone shows the banner). Offline (no asset read) the
//      kept refusal still shows it (guard, as the R4 test).
// H2b. After an out-of-service refusal the Submit button is disabled (accessibilityState.disabled true, or not rendered): a second tap enqueues
//      NO duplicate op (today a second tap queues a second submit).
// H2c. Any OTHER rejection (here 422 ins_invalid_transition) has its own words: neither "Saved on this device, not yet sent." nor "Submitted."
//      is shown, and a message saying the check was not accepted is (QA reading: the text matches /not accepted|refused|rejected/i; the exact
//      words are the Developer's).
// H2d. The immediate send is bounded: when engine.syncNow() never settles, the screen still answers within 10 s with "Saved on this device,
//      not yet sent." (today it waits forever).
// Isolation analogue (cross-organization is not applicable on the device: the queue is the signed-in person's partition): a rejected
// asset_out_of_service op of ANOTHER cycle never shows this cycle's banner (guard).
// Uses the REAL queue and ledger (r3bWorld) as the R4 test; synthetic data only.
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import type { SendResult } from '../queue';
import { createWorldAsync, type World } from './r3bWorld';

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

const CYCLE = '01a1d6fa-0000-7000-8000-0000000000c2';
const OTHER_CYCLE = '01a1d6fa-0000-7000-8000-0000000000c3';
const ASSET = '01a1d6fa-0000-7000-8000-0000000000a2';

jest.mock('expo-router', () => ({
  __esModule: true,
  router: { push: jest.fn(), back: jest.fn(), replace: jest.fn() },
  useLocalSearchParams: () => ({ cycleId: '01a1d6fa-0000-7000-8000-0000000000c2' }),
  useNavigation: () => ({ setOptions: jest.fn() }),
  useFocusEffect: jest.fn(),
  Link: () => null,
}));

const mockGet = jest.fn();
jest.mock('../auth/session', () => ({
  __esModule: true,
  ...jest.requireActual('../auth/session'),
  client: () => ({ get: mockGet, post: jest.fn(), send: jest.fn() }),
  hasAccess: () => true,
}));

let mockWorld: World;
jest.mock('../sync/runtime', () => ({
  __esModule: true,
  syncWorldAsync: async () => mockWorld,
}));

const CHECK = {
  cycleId: CYCLE, pmName: 'Truck pre-use', pmNumber: 'PM-000215', assetId: ASSET, assetLabel: 'T-015 Forklift', siteTzId: 'America/Chicago',
  steps: [{ stepId: 's1', sequence: 1, label: 'Horn works', safety: true }],
};
const REFUSAL = 'OUT OF SERVICE: Failed pre-use: Overheating. This asset cannot be checked as passed until it is returned to service.';
const OOS: SendResult = { kind: 'problem', status: 409, problem: { code: 'asset_out_of_service', detail: REFUSAL } };
const SAVED = 'Saved on this device, not yet sent.';

function answer(asset: Record<string, unknown> | null): void {
  mockGet.mockImplementation(async (path: string) => {
    if (path.startsWith('/api/v1/scheduling/inspections/preuse/')) return { kind: 'ok', status: 200, body: CHECK };
    if (path.startsWith('/api/v1/assets/')) return asset === null ? { kind: 'network', error: 'offline' } : { kind: 'ok', status: 200, body: asset };
    return { kind: 'network', error: 'offline' };
  });
}

function screenComponent(): ComponentType {
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  return (require('../app/preuse/[cycleId]') as { default: ComponentType }).default;
}

async function renderOn(world: World): Promise<void> {
  mockWorld = world;
  const Screen = screenComponent();
  await act(async () => { render(<Screen />); });
  await screen.findByText('Horn works');
}

async function worldSending(send: SendResult | null): Promise<World> {
  const w = await createWorldAsync([]);
  if (send !== null) {
    w.send.mockImplementation(async () => send);
    w.engine.syncNow.mockImplementation(async () => { await w.queue.drainOnce({ skipBackoff: true }); });
  }
  return w;
}

async function submitWith(result: 'Pass' | 'Fail'): Promise<void> {
  await act(async () => { fireEvent.press(screen.getByText('Horn works')); });
  const choice = await screen.findByText(result);
  await act(async () => { fireEvent.press(choice); });
  await act(async () => { fireEvent.press(screen.getByText('Submit')); });
}

/** A world holding a rejected asset_out_of_service submit of <cycle> (the refusal of an earlier visit, through the REAL queue). */
async function staleRefusalAsync(cycle: string): Promise<World> {
  const w = await worldSending(OOS);
  if (cycle === CYCLE) {
    answer(null);
    await renderOn(w);
    await submitWith('Pass');
    await screen.findByText('OUT OF SERVICE: Failed pre-use: Overheating');
    screen.unmount();
  } else {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const { buildPreuseSubmitOp } = require('../ops/builders') as typeof import('../ops/builders');
    const op = buildPreuseSubmitOp(cycle, { results: [{ stepId: 's1', label: 'Horn works', result: 'pass' }], occurredAt: new Date().toISOString(), lateReason: undefined });
    await w.queue.enqueue({ collection: 'preuse_submission', id: op.opId, value: { cycleId: cycle }, updatedAt: new Date().toISOString() }, op);
    await w.queue.drainOnce({ skipBackoff: true });
  }
  const ops = await w.queue.all();
  expect(ops.map(o => [o.state, o.lastErrorCode])).toEqual([['rejected', 'asset_out_of_service']]);
  return w;
}

beforeEach(() => mockGet.mockReset());

describe('RFH2 (fixitems_r4b R4 delta 2): the pre-use screen after an out-of-service refusal', () => {
  test('H2a (red): a stale out-of-service refusal does not keep the banner when the online asset read says in service', async () => {
    const w = await staleRefusalAsync(CYCLE);
    answer({ id: ASSET, status: 'in_service', outOfServiceReason: null, outOfServiceSince: null });
    await renderOn(w);
    await act(async () => { await Promise.resolve(); });
    expect(screen.queryByTestId('ww-preuse-oos')).toBeNull();
  });

  test('H2a sibling (guard): offline (no asset read) the kept refusal still shows the banner', async () => {
    const w = await staleRefusalAsync(CYCLE);
    answer(null);
    await renderOn(w);
    expect(await screen.findByText('OUT OF SERVICE: Failed pre-use: Overheating')).toBeTruthy();
  });

  test('isolation analogue (guard): a rejected out-of-service op of another cycle never shows this cycle\'s banner', async () => {
    const w = await staleRefusalAsync(OTHER_CYCLE);
    answer(null);
    await renderOn(w);
    await act(async () => { await Promise.resolve(); });
    expect(screen.queryByTestId('ww-preuse-oos')).toBeNull();
  });

  test('H2b (red): after the out-of-service refusal Submit is disabled and a second tap queues no duplicate op', async () => {
    answer(null);
    await renderOn(await worldSending(OOS));
    await submitWith('Pass');
    await screen.findByText('OUT OF SERVICE: Failed pre-use: Overheating');
    const submit = screen.queryByLabelText('Submit');
    expect(submit === null || submit.props.accessibilityState?.disabled === true).toBe(true);
    if (submit !== null) await act(async () => { fireEvent.press(submit); });
    expect((await mockWorld.queue.all()).length).toBe(1);
  });

  test('H2c (red): another rejection (422) has its own words, never the saved or submitted words', async () => {
    answer({ id: ASSET, status: 'in_service' });
    await renderOn(await worldSending({ kind: 'problem', status: 422, problem: { code: 'ins_invalid_transition', detail: 'A check was already submitted for this use day' } }));
    await submitWith('Pass');
    await waitFor(async () => {
      expect((await mockWorld.queue.all()).map(o => o.state)).toEqual(['rejected']);
    });
    await waitFor(() => expect(screen.queryAllByText(/not accepted|refused|rejected/i).length).toBeGreaterThan(0));
    expect(screen.queryByText(SAVED)).toBeNull();
    expect(screen.queryByText('Submitted.')).toBeNull();
  });

  test('H2d (red): a syncNow that never settles still answers within 10 s with the saved-on-device words', async () => {
    answer({ id: ASSET, status: 'in_service' });
    const w = await worldSending(null);
    w.engine.syncNow.mockImplementation(() => new Promise<void>(() => undefined));
    await renderOn(w);
    await submitWith('Pass');
    expect(await screen.findByText(SAVED, {}, { timeout: 10_000 })).toBeTruthy();
  }, 20_000);
});
