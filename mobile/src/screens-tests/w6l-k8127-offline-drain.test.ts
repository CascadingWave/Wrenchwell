// Run 8 K8-127 (Developer, red-first; Gate 4 regression e2e-mobile/w3b-request-photos.spec.ts W3b-1 MR8-19-AC1 failed
// live once - "nothing left the phone while offline": expected 0 POST /api/v1/requests, got 1 - and passed on two reruns,
// so a timing race, not the harness). CAUSE: sync/engine.ts passAsync checks the network only when a pass STARTS; a pass
// that started online (the 5 s tick, a reconnect) and is still pulling when the connection drops goes on into its drain
// loop and sends the op the person saved AFTER the phone knew it was offline. Contract (MR8-19-AC1, W4b offline
// detection): once the device's network signal says offline, nothing more is sent - the op waits on the device.
//
// REAL: sync/engine createSyncEngine. FAKED: the queue (counts each send), the network signal, the pull (held open so
// the drop lands mid-pass, as it did live).
import { createSyncEngine, type Network } from '../sync/engine';
import type { Queue } from '../queue';
import type { QueueOp } from '../store/types';

test('K8-127 MR8-19-AC1: a pass that started online sends nothing once the network signal says offline', async () => {
  let online = true;
  const network: Network = { get online() { return online; }, subscribe: () => () => undefined };
  const waiting: QueueOp[] = [];
  let sends = 0;
  const queue = {
    all: async () => waiting,
    recover: async () => 0,
    resolve: async () => undefined,
    drainOnce: async () => {
      const op = waiting.find(x => x.state === 'queued');
      if (op === undefined) return { sent: 0 };
      sends += 1; // the op LEFT the phone
      op.state = 'applied';
      return { sent: 1, opId: op.opId };
    },
  } as unknown as Queue;
  let releasePull: () => void = () => undefined;
  const pullHeld = new Promise<void>(resolve => { releasePull = resolve; });
  const engine = createSyncEngine({ queue, network, pull: () => pullHeld, reconcile: async () => ({}) });

  const pass = engine.syncNow(); // online: the pass starts and is pulling
  await new Promise(res => setTimeout(res, 10));
  online = false; // the connection drops mid-pass (the browser's offline signal)
  waiting.push({ opId: 'op-request', state: 'queued', seq: 1, recordKey: 'request/r-1' } as QueueOp); // Save while offline
  releasePull();
  await pass;

  // RED before the fix: the drain loop never re-checked the network and sent the request
  expect(sends).toBe(0);
  expect(waiting[0].state).toBe('queued');

  online = true; // back online: the next pass sends it
  await engine.syncNow();
  expect(sends).toBe(1);
  engine.stop();
});
