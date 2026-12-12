// Run 12 review fix cluster K items 1-2 (QA29, red first; head 0f57d467): work\fixitems_r5c.txt items 1 (MEDIUM Confirmed) and 2 (LOW Confirmed),
// the pre-use screen src/app/preuse/[cycleId].tsx. QA contract (each lives here once; the Developer honours it or raises it):
// K1a. After a 422 rejection of the submit the operator is NOT left without a control: when a result changes, an enabled Submit (or Retry)
//      is offered again, the next submit goes out as a new op and the screen answers "Submitted."; the old rejection words are gone
//      (today Submit is rendered only while rejected === null, so the screen is a dead end).
// K1b. (sibling) After a coded 409 rejection (a stale-version style business refusal, here `stale_version`) a changed done-at time alone also
//      offers an enabled Submit (or Retry) again and the resubmit is "Submitted.".
// K1c. (guard, cluster H stays) without any change after the 422 the rejection words stay on screen and nothing reads "Submitted.".
// K2a. After an out-of-service refusal and a return to service (the online asset read now says in service and the server accepts), an
//      IDENTICAL resubmit is allowed: an enabled Retry (or Submit) is offered, pressing it sends and the screen answers "Submitted." with the
//      banner gone (today refusedWith is never cleared: Submit stays disabled for the same results - a silent dead end).
//      QA reading (assumption): the fresh asset read is triggered by the operator's control on this screen (Retry, or a Submit that re-reads);
//      a focus or timer based re-read is not driven by this harness (useFocusEffect is mocked) - the Developer raises it if the fix uses one.
// K2b. (guard) while the asset is STILL out of service at that read, no op is applied, "Submitted." is never shown and the banner stays.
// Isolation analogue (cross-organization is not applicable on the device: the queue is the signed-in person's partition of one org session):
// K1a's resubmit sends only this cycle's new op - the earlier rejected op is not re-sent (exactly two sends in all).
// Uses the REAL queue and ledger (r3bWorld) as the R4/RFH2 tests; synthetic data only.
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { formatLocal } from '../domain/handTime';
import type { SendResult } from '../queue';
import { createWorldAsync, type World } from './r3bWorld';

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

const CYCLE = '01a1d6fa-0000-7000-8000-0000000000d2';
const ASSET = '01a1d6fa-0000-7000-8000-0000000000b2';

jest.mock('expo-router', () => ({
  __esModule: true,
  router: { push: jest.fn(), back: jest.fn(), replace: jest.fn() },
  useLocalSearchParams: () => ({ cycleId: '01a1d6fa-0000-7000-8000-0000000000d2' }),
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
  cycleId: CYCLE, pmName: 'Truck pre-use', pmNumber: 'PM-000216', assetId: ASSET, assetLabel: 'T-016 Forklift', siteTzId: 'America/Chicago',
  steps: [{ stepId: 's1', sequence: 1, label: 'Horn works', safety: true }],
};
const REFUSAL = 'OUT OF SERVICE: Failed pre-use: Overheating. This asset cannot be checked as passed until it is returned to service.';
const OOS: SendResult = { kind: 'problem', status: 409, problem: { code: 'asset_out_of_service', detail: REFUSAL } };
const R422: SendResult = { kind: 'problem', status: 422, problem: { code: 'ins_invalid_result', detail: 'A result is not valid for this step' } };
const STALE: SendResult = { kind: 'problem', status: 409, problem: { code: 'stale_version', detail: 'The check changed on the server' } };
const OK: SendResult = { kind: 'ok', status: 200, body: {} };
const IN_SERVICE = { id: ASSET, status: 'in_service', outOfServiceReason: null, outOfServiceSince: null };
const OUT = { id: ASSET, status: 'out_of_service', outOfServiceReason: 'Failed pre-use: Overheating', outOfServiceSince: '2027-03-08T13:00:00Z' };

let asset: Record<string, unknown> | null = null;
function answer(): void {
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

/** A world whose sends answer <first> once, then whatever <then> currently returns. */
async function worldAnswering(first: SendResult, then: () => SendResult): Promise<World> {
  const w = await createWorldAsync([]);
  w.send.mockImplementationOnce(async () => first);
  w.send.mockImplementation(async () => then());
  w.engine.syncNow.mockImplementation(async () => { await w.queue.drainOnce({ skipBackoff: true }); });
  return w;
}

async function renderOn(world: World): Promise<void> {
  mockWorld = world;
  answer();
  const Screen = screenComponent();
  await act(async () => { render(<Screen />); });
  await screen.findByText('Horn works');
}

async function choose(result: 'Pass' | 'Fail'): Promise<void> {
  await act(async () => { fireEvent.press(screen.getByText('Horn works')); });
  const choice = await screen.findByText(result);
  await act(async () => { fireEvent.press(choice); });
}

async function submitWith(result: 'Pass' | 'Fail'): Promise<void> {
  await choose(result);
  await act(async () => { fireEvent.press(screen.getByText('Submit')); });
}

/** The control the operator can act with now: an enabled Retry, else an enabled Submit; null when neither is offered (the dead end). */
function actionable(): ReturnType<typeof screen.queryByLabelText> {
  for (const label of ['Retry', 'Submit']) {
    const b = screen.queryByLabelText(label);
    if (b !== null && b.props.accessibilityState?.disabled !== true) return b;
  }
  return null;
}

async function pressActionable(why: string): Promise<void> {
  await waitFor(() => {
    if (actionable() === null) throw new Error(`no enabled Retry or Submit is offered ${why}`);
  });
  await act(async () => { fireEvent.press(actionable()!); });
}

async function states(): Promise<string[]> {
  return (await mockWorld.queue.all()).map(o => o.state);
}

beforeEach(() => { mockGet.mockReset(); asset = IN_SERVICE; });

describe('RFK1/RFK2 (fixitems_r5c 1-2): the pre-use screen offers a way forward after a rejection', () => {
  test('K1a (red): a 422, then a changed result, then a successful resubmit', async () => {
    const w = await worldAnswering(R422, () => OK);
    await renderOn(w);
    await submitWith('Pass');
    await waitFor(async () => expect(await states()).toEqual(['rejected']));
    await waitFor(() => expect(screen.queryAllByText(/not accepted/i).length).toBeGreaterThan(0));
    await choose('Fail');
    await pressActionable('after the 422 and a changed result');
    expect(await screen.findByText('Submitted.')).toBeTruthy();
    expect(screen.queryAllByText(/not accepted/i).length).toBe(0);
    expect((await states()).sort()).toEqual(['applied', 'rejected']);
    // isolation analogue: the rejected op is not re-sent (one send for each op)
    expect(w.send).toHaveBeenCalledTimes(2);
  });

  test('K1b sibling (red): a coded 409 stale refusal, then a changed done-at time, then a successful resubmit', async () => {
    const w = await worldAnswering(STALE, () => OK);
    await renderOn(w);
    await submitWith('Pass');
    await waitFor(async () => expect(await states()).toEqual(['rejected']));
    const earlier = formatLocal(new Date(Date.now() - 2 * 60_000));
    await act(async () => { fireEvent.changeText(screen.getByTestId('ww-preuse-done-at'), earlier); });
    await pressActionable('after the stale refusal and a changed done-at time');
    expect(await screen.findByText('Submitted.')).toBeTruthy();
    expect((await states()).sort()).toEqual(['applied', 'rejected']);
  });

  test('K1c guard: without a change after the 422 the rejection words stay and nothing reads Submitted', async () => {
    const w = await worldAnswering(R422, () => OK);
    await renderOn(w);
    await submitWith('Pass');
    await waitFor(() => expect(screen.queryAllByText(/not accepted/i).length).toBeGreaterThan(0));
    await act(async () => { await Promise.resolve(); });
    expect(screen.queryByText('Submitted.')).toBeNull();
    expect(screen.queryAllByText(/not accepted/i).length).toBeGreaterThan(0);
  });

  test('K2a (red): an out-of-service refusal, a return to service, then an identical resubmit is allowed', async () => {
    let next: SendResult = OOS;
    asset = OUT;
    const w = await worldAnswering(OOS, () => next);
    await renderOn(w);
    await submitWith('Pass');
    await waitFor(async () => expect(await states()).toEqual(['rejected']));
    expect(await screen.findByText('OUT OF SERVICE: Failed pre-use: Overheating')).toBeTruthy();
    // returned to service: the online asset read says in service, the server accepts
    asset = IN_SERVICE;
    next = OK;
    await pressActionable('after the return to service with identical results');
    expect(await screen.findByText('Submitted.')).toBeTruthy();
    await waitFor(() => expect(screen.queryByTestId('ww-preuse-oos')).toBeNull());
    expect((await states()).sort()).toEqual(['applied', 'rejected']);
  });

  test('K2b guard: while the asset is still out of service nothing is applied and the banner stays', async () => {
    asset = OUT;
    const w = await worldAnswering(OOS, () => OOS);
    await renderOn(w);
    await submitWith('Pass');
    await waitFor(async () => expect(await states()).toEqual(['rejected']));
    const control = actionable();
    if (control !== null) await act(async () => { fireEvent.press(control); });
    await act(async () => { await Promise.resolve(); });
    expect(screen.queryByText('Submitted.')).toBeNull();
    expect(screen.queryByTestId('ww-preuse-oos')).not.toBeNull();
    expect(await states()).not.toContain('applied');
  });
});
