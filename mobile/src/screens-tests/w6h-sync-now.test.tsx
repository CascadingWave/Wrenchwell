// Run 8 W6-H mobile pass C (Developer, DISCLOSED - the implementer pins its own fix, RED first): K8-114 ruling (1)
// "SYNC NOW sends now" (scr-mob-sync: "retry is automatic, Send now is manual" - supersedes K8-90's choice).
//   - the Sync screen's "Sync now" skips the NETWORK backoff (nextAttemptAt left by a network failure) for every queued op;
//   - it still honours a server Retry-After: an op answered 429/503 with Retry-After is not sent before it has passed;
//   - one tap sends each op at most once (a network that is still down never loops the pass);
//   - the automatic path (engine.syncNow, the 5 s tick) keeps the backoff.
// Real queue + real engine + MemoryStore; only the send and the clock are controlled.
import { render, screen, userEvent, waitFor } from '@testing-library/react-native';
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

async function worldAsync(answers: SendResult[]) {
  let clock = Date.parse('2026-11-13T09:00:00.000Z');
  const send = jest.fn(async (): Promise<SendResult> => answers.shift() ?? { kind: 'ok', status: 201 });
  const store = new MemoryStore();
  await store.open([]);
  const queue = createQueue({ store, send, now: () => clock, random: () => 0 });
  const engine = createSyncEngine({
    queue, network: { online: true, subscribe: () => () => undefined },
    pull: async () => undefined, reconcile: async () => ({}), now: () => clock,
  });
  mockWorld = { store, queue, engine };
  return { store, queue, engine, send, advance: (ms: number) => { clock += ms; } };
}

async function tapSyncNowAsync(): Promise<void> {
  await userEvent.setup().press(await screen.findByText('Sync now'));
}

describe('K8-114 (1): "Sync now" sends now, but honours Retry-After', () => {
  test('a network-failed op backing off is sent at once by the Sync screen\'s "Sync now"', async () => {
    const w = await worldAsync([{ kind: 'network', error: 'offline' }, { kind: 'ok', status: 201 }]);
    await w.queue.enqueue(entry('n-1'), newOp('op-n1', 'wo-1'));
    await w.engine.syncNow(); // the automatic pass: network failure -> queued with a 5 s backoff
    expect((await w.store.getOp('op-n1'))?.nextAttemptAt).toBeDefined();

    await render(<SyncScreen />);
    await tapSyncNowAsync(); // no clock movement: the backoff has NOT passed
    await waitFor(() => expect(w.send).toHaveBeenCalledTimes(2)); // RED before the fix: the tap found nothing ready
    expect((await w.store.getOp('op-n1'))?.state).toBe('applied');
  });

  test('every backing-off op is sent by one tap (not just the first)', async () => {
    const w = await worldAsync([{ kind: 'network', error: 'offline' }, { kind: 'network', error: 'offline' }]);
    await w.queue.enqueue(entry('a'), newOp('op-a', 'wo-a'));
    await w.queue.enqueue(entry('b'), newOp('op-b', 'wo-b'));
    await w.engine.syncNow();
    expect(w.send).toHaveBeenCalledTimes(2);

    await render(<SyncScreen />);
    await tapSyncNowAsync();
    await waitFor(() => expect(w.send).toHaveBeenCalledTimes(4));
    expect((await w.store.getOp('op-a'))?.state).toBe('applied');
    expect((await w.store.getOp('op-b'))?.state).toBe('applied');
  });

  test('a network that is still down: one tap sends each op ONCE, then stops (no loop)', async () => {
    const down: SendResult = { kind: 'network', error: 'offline' };
    const w = await worldAsync(Array.from({ length: 20 }, () => down));
    await w.queue.enqueue(entry('a'), newOp('op-a', 'wo-a'));
    await w.queue.enqueue(entry('b'), newOp('op-b', 'wo-b'));
    await w.engine.syncNow();
    expect(w.send).toHaveBeenCalledTimes(2);

    await render(<SyncScreen />);
    await tapSyncNowAsync();
    await waitFor(() => expect(w.send).toHaveBeenCalledTimes(4));
    await new Promise(r => setTimeout(r, 50));
    expect(w.send).toHaveBeenCalledTimes(4);
    expect((await w.store.getOp('op-a'))?.state).toBe('queued');
  });

  test('a 429 with Retry-After 45: "Sync now" does not send it before 45 s, and does after', async () => {
    const w = await worldAsync([{ kind: 'problem', status: 429, problem: {}, retryAfterSeconds: 45 }, { kind: 'ok', status: 201 }]);
    await w.queue.enqueue(entry('t-1'), newOp('op-t1', 'wo-1'));
    await w.engine.syncNow();
    expect(w.send).toHaveBeenCalledTimes(1);

    await render(<SyncScreen />);
    w.advance(10_000);
    await tapSyncNowAsync();
    await new Promise(r => setTimeout(r, 50));
    expect(w.send).toHaveBeenCalledTimes(1); // Retry-After is the server's word: a tap never overrides it

    w.advance(36_000);
    await tapSyncNowAsync();
    await waitFor(() => expect(w.send).toHaveBeenCalledTimes(2));
    expect((await w.store.getOp('op-t1'))?.state).toBe('applied');
  });

  test('a 503 with Retry-After 20 is honoured the same way; a sibling network-failed op is still sent at once', async () => {
    const w = await worldAsync([
      { kind: 'problem', status: 503, problem: {}, retryAfterSeconds: 20 },
      { kind: 'network', error: 'offline' },
      { kind: 'ok', status: 201 },
    ]);
    await w.queue.enqueue(entry('s'), newOp('op-s', 'wo-s'));
    await w.queue.enqueue(entry('t'), newOp('op-t', 'wo-t'));
    await w.engine.syncNow();
    expect(w.send).toHaveBeenCalledTimes(2);

    await render(<SyncScreen />);
    w.advance(1_000);
    await tapSyncNowAsync();
    await waitFor(() => expect(w.send).toHaveBeenCalledTimes(3));
    await new Promise(r => setTimeout(r, 50));
    expect(w.send).toHaveBeenCalledTimes(3);
    expect((await w.store.getOp('op-t'))?.state).toBe('applied');
    expect((await w.store.getOp('op-s'))?.state).toBe('queued');
  });

  test('control: the automatic pass (engine.syncNow, the tick) keeps the network backoff', async () => {
    const w = await worldAsync([{ kind: 'network', error: 'offline' }, { kind: 'ok', status: 201 }]);
    await w.queue.enqueue(entry('n-1'), newOp('op-n1', 'wo-1'));
    await w.engine.syncNow();
    w.advance(1_000);
    await w.engine.syncNow();
    expect(w.send).toHaveBeenCalledTimes(1);
    w.advance(5_000);
    await w.engine.syncNow();
    expect(w.send).toHaveBeenCalledTimes(2);
  });
});
