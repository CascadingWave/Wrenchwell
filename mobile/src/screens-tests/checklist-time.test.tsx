// Run 8 R3b MOB-04 (QA Engineer, tests first, RED): the checklist runner and the time screen over the REAL R3a
// builders and the REAL queue. Pins: r3Contract P7 + P11. The 120-of-300 state lives in the STORE, so a remount
// against the same world keeps it (MOB-04-AC1's device half).
//
// CONTRACT CORRECTION, R3 review (verify_779a03b, 2026-11-12, QA - disclosed): the step result was pinned as 'pass',
// which the server refuses (StepResults.Recordable = passed | failed | done | skipped | not_applicable), and the
// timer bodies were not pinned at all. Now: step result 'passed'; timer start {id}; timer stop {endedAt}
// (r3Contract P7R; proven accepted by backend Run8/R3ContractTests). Intent unchanged.
import { act, render, screen, userEvent, waitFor } from '@testing-library/react-native';
import type { ComponentType } from 'react';
import { load } from '../testing/r3Contract';
import { entry } from '../testing/r2Contract';
import { buildStepResultOp } from '../ops/builders';
import { createWorldAsync, queuedAsync, steps, wo, type World } from './r3bWorld';

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

const mockPush = jest.fn();
let mockParams: Record<string, string> = { id: 'wo-1' };
jest.mock('expo-router', () => ({
  __esModule: true,
  router: { push: (...a: unknown[]) => mockPush(...a), back: jest.fn(), replace: jest.fn() },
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
jest.mock('../sync/runtime', () => ({
  __esModule: true,
  syncWorldAsync: async () => mockWorld,
}));

const checklist = () => load<{ default: ComponentType }>('../app/wo/[id]/checklist', 'MOB-04').default;
const time = () => load<{ default: ComponentType }>('../app/wo/[id]/time', 'MOB-04').default;

beforeEach(() => {
  mockParams = { id: 'wo-1' };
  mockPush.mockClear();
});

describe('MOB-04 checklist runner (AC1 device half)', () => {
  async function seed120of300Async(): Promise<void> {
    mockWorld = await createWorldAsync([wo('wo-1', { steps: steps(300) })]);
    for (let i = 1; i <= 120; i++) {
      const op = buildStepResultOp('wo-1', `st-${i}`, {
        result: 'passed', rowVersion: 1, occurredAt: `2026-11-12T07:${String(i % 60).padStart(2, '0')}:00.000Z`,
      });
      await mockWorld.queue.enqueue(entry(`e-${i}`), op);
    }
  }

  test('a 120-of-300 entered state renders from the store and SURVIVES a remount of the same world', async () => {
    await seed120of300Async();
    const C = checklist();
    const first = await render(<C />);
    expect(await screen.findByText(/120 of 300/)).toBeTruthy();
    // Developer tooling note (disclosed, RNTL async idiom): a screen whose mount effect is async overlaps act() if
    // it is unmounted mid-flight and immediately re-rendered; settling and unmounting inside one act() closes the
    // first scope before the second render opens its own. The persistence assertion itself is unchanged.
    await act(async () => { await Promise.resolve(); first.unmount(); });
    await act(async () => { render(<C />); });
    await waitFor(() => expect(screen.getByText(/120 of 300/)).toBeTruthy());
  });

  test('saving a step result queues ONE real step_result op with rowVersion and occurredAt', async () => {
    mockWorld = await createWorldAsync([wo('wo-1', { steps: steps(3) })]);
    const C = checklist();
    await render(<C />);
    const user = userEvent.setup();
    await user.press(await screen.findByText('Step 2'));
    await user.press(await screen.findByText('Pass'));
    await user.press(screen.getByText(/Save step/));
    // WIRING: the real op in the real queue
    const ops = await queuedAsync(mockWorld);
    expect(ops).toHaveLength(1);
    expect(ops[0].kind).toBe('step_result');
    expect(ops[0].method).toBe('PUT');
    expect(ops[0].path).toBe('/api/v1/work-orders/wo-1/steps/st-2');
    const body = ops[0].body as { result?: string; rowVersion?: number; occurredAt?: string };
    expect(body.result).toBe('passed'); // contract correction, R3 review: the server word, never the button label
    expect(body.rowVersion).toBe(1);
    expect(body.occurredAt).toBeTruthy();
  });
});

describe('MOB-04 timer (AC2 device half)', () => {
  // CONTRACT CORRECTION, R3 review (verify_779a03b C4, QA backend proof): a bare StartTimerRequest is stamped at APPLY
  // time, so a queued start/stop pair lands the stop before its own start (422). The device times the work itself: Start
  // writes a DURABLE local marker (no op), Stop queues ONE AddTime op carrying the hours and the real start as occurred-at.
  test('Start writes a durable running marker and queues NOTHING; Stop queues one AddTime op with hours and the real start', async () => {
    mockWorld = await createWorldAsync([wo('wo-1', {})]);
    const T = time();
    await render(<T />);
    const user = userEvent.setup();
    await user.press(await screen.findByText(/Start/));
    // Start queues no op - the run lives in the store until Stop (so a kill mid-run never strands a server entry)
    let ops = await queuedAsync(mockWorld);
    expect(ops).toHaveLength(0);
    const marker = (await mockWorld.store.get('timer_running', 'wo-1'))?.value as { startedAt?: string } | undefined;
    expect(marker?.startedAt).toBeTruthy();

    await user.press(await screen.findByText(/Stop/));
    ops = await queuedAsync(mockWorld);
    expect(ops).toHaveLength(1);
    const add = ops[0];
    expect(add.kind).toBe('time_entry');
    expect(add.path).toBe('/api/v1/work-orders/wo-1/time'); // AddTimeRequest, not start/stop
    const body = add.body as { hours?: number; occurredAt?: string; lateReason?: string; id?: string };
    expect(body.hours).toBeGreaterThan(0);
    expect(body.occurredAt).toBe(marker!.startedAt); // occurred-at IS the real start, not the apply time
    expect(body.lateReason).toBeTruthy(); // offline replays are late by construction (C3)
    expect(body.id).toBeTruthy();
    // the marker is cleared once the run is banked as an op
    expect(await mockWorld.store.get('timer_running', 'wo-1')).toBeUndefined();
  });
});
