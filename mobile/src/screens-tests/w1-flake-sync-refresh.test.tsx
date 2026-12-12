// Run 8 W1 flake (QA Engineer, RED first): e2e-mobile/w1-refusal-routing.spec.ts MOB-24-R8-AC4 failed 2 of 5 live runs.
// Root cause from the failing trace (12:43, test-results/w1-refusal-routing-MOB-24--9ff2f-...):
//   11.036 offline; 11.075 Send (closeout saved); 11.328 a pass ALREADY IN FLIGHT drained the new op while offline ->
//   network failure -> queued with a 5 s backoff; 11.459 online; 11.466 "Sync now" -> the pass finds no op ready (backoff)
//   -> the screen re-reads once: "1 waiting to send"; 20.887 the engine's own 5 s tick sends it -> 409 wo_sealed ->
//   'conflict' in the store. The Sync screen read the queue only on mount and after its own button, so it kept showing
//   "Waiting to send" for the full 60 s although the device's state was terminal.
// Contract: the Sync screen re-reads after EVERY pass the engine runs (tick, connectivity, another screen), not only its
// own "Sync now". Real queue + real engine + MemoryStore; only the network/send/clock are controlled.
// K8-114 (1) (QA Engineer, DISCLOSED edit, replaces K8-90's choice): "Sync now" now SENDS NOW (engine.sendNow() skips the
// network backoff, still honours Retry-After; the automatic 5 s tick keeps the backoff). The old test drove the first
// pass with a Sync now tap and pinned "the op is still backing off, Waiting to send, one send" - that is no longer the
// product. The K8-90 contract is kept: the later pass is now the engine's OWN interval tick (fake timers, engine.start()),
// so the screen must update from a pass it did not start, with no tap at all. A second test pins K8-114 (1)'s tap.
import { act, render, screen, userEvent } from '@testing-library/react-native';
import { MemoryStore } from '../store/memory';
import { createQueue, type SendResult } from '../queue';
import { createSyncEngine } from '../sync/engine';
import { entry, newOp } from '../testing/r2Contract';

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

jest.mock('expo-router', () => ({ __esModule: true, router: { push: jest.fn(), replace: jest.fn(), back: jest.fn() } }));

let mockWorld: unknown;
jest.mock('../sync/runtime', () => ({ __esModule: true, syncWorldAsync: async () => mockWorld }));

import SyncScreen from '../app/sync/index';

const Sealed = 'This work order is closed, cancelled or declined and cannot be completed again.';

test('MOB-24-R8-AC4 flake: a background pass that parks the closeout as sealed is shown without another tap', async () => {
  let clock = Date.parse('2026-11-13T12:43:11.000Z');
  const answers: SendResult[] = [
    { kind: 'network', error: 'offline' }, // the in-flight pass caught the op while the phone was offline
    { kind: 'problem', status: 409, problem: { code: 'wo_sealed', detail: Sealed } },
  ];
  const send = jest.fn(async () => answers.shift()!);
  const store = new MemoryStore();
  await store.open([]);
  const queue = createQueue({ store, send, now: () => clock, random: () => 0 });
  const engine = createSyncEngine({
    queue, network: { online: true, subscribe: () => () => undefined },
    pull: async () => undefined, reconcile: async () => ({}), now: () => clock,
  });
  mockWorld = { store, queue, engine };
  await queue.enqueue(entry('e-1'), { ...newOp('op-1', 'wo-1', 'closeout'), path: '/api/v1/work-orders/wo-1/closeout' });
  await engine.syncNow(); // offline send -> network failure -> queued, backoff 5 s
  expect((await store.getOp('op-1'))?.state).toBe('queued');

  // Was: render, then a "Sync now" tap left the op backing off ("Waiting to send", one send) - K8-90's choice, replaced
  //      by K8-114 (1). Now: no tap at all; the screen shows the queue as read on mount.
  jest.useFakeTimers();
  try {
    await render(<SyncScreen />);
    expect(await screen.findByText('Waiting to send')).toBeTruthy();
    expect(send).toHaveBeenCalledTimes(1);

    // Was: `await engine.syncNow()` called by the test. Now: the engine's own 5 s interval tick, 10 s later - NOT the
    // screen's button and not a call from the test (start()'s immediate pass finds the op still backing off)
    engine.start();
    clock += 10_000;
    await act(async () => { await jest.advanceTimersByTimeAsync(5_000); });
    expect(send).toHaveBeenCalledTimes(2);
    expect((await store.getOp('op-1'))?.state).toBe('conflict'); // the device's truth is terminal

    // the screen re-read after a pass it did not start - without any tap
    // (RED before the W1 fix: the screen kept "Waiting to send" - it re-read only after its own button)
    expect(await screen.findByText(/closed while you were offline/i)).toBeTruthy();
    expect(screen.getByText(/cannot be completed again/i)).toBeTruthy();
    expect(screen.queryByText(/waiting to send/i)).toBeNull();
  } finally {
    await engine.stopAsync();
    jest.useRealTimers();
  }
});

test('K8-114 (1): a Sync now tap sends at once - it skips the network backoff the automatic tick keeps', async () => {
  const clock = Date.parse('2026-11-13T12:43:11.000Z'); // the clock never moves: the op is still inside its backoff
  const answers: SendResult[] = [
    { kind: 'network', error: 'offline' },
    { kind: 'problem', status: 409, problem: { code: 'wo_sealed', detail: Sealed } },
  ];
  const send = jest.fn(async () => answers.shift()!);
  const store = new MemoryStore();
  await store.open([]);
  const queue = createQueue({ store, send, now: () => clock, random: () => 0 });
  const engine = createSyncEngine({
    queue, network: { online: true, subscribe: () => () => undefined },
    pull: async () => undefined, reconcile: async () => ({}), now: () => clock,
  });
  mockWorld = { store, queue, engine };
  await queue.enqueue(entry('e-1'), { ...newOp('op-1', 'wo-1', 'closeout'), path: '/api/v1/work-orders/wo-1/closeout' });
  await engine.syncNow(); // network failure -> queued with a backoff
  await engine.syncNow(); // an automatic pass keeps the backoff: nothing sent
  expect(send).toHaveBeenCalledTimes(1);

  await render(<SyncScreen />);
  await userEvent.setup().press(await screen.findByText('Sync now'));
  expect(send).toHaveBeenCalledTimes(2); // sent NOW, inside the backoff window
  expect((await store.getOp('op-1'))?.state).toBe('conflict');
  expect(await screen.findByText(/closed while you were offline/i)).toBeTruthy();
});
