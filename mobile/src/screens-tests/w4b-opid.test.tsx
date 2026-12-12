// Run 8 WIRING ROUND W4b (QA Engineer, tests first, RED): MR8-02-AC2 "... an op id longer than 200 characters is refused before
// sending" (audit item 16: "an op id over 200 characters is not refused"). Jest, because no real screen can make an op id:
// every builder mints a 36-character UUID v7 - the refusal is the queue's and the client's own guard.
// REAL: the queue (createQueue) over a REAL MemoryStore; the REAL ApiClient over a recording fetch. Nothing else.
// Contract: queue.enqueue of an op whose opId is over 200 characters THROWS and writes nothing (no op, no entry, no ledger
// row); 200 characters is still accepted (the boundary). ApiClient.send with an operationId over 200 characters never calls
// fetch (refused before sending) and is not reported 'ok'.
import { ApiClient } from '../api/client';
import { createQueue, type NewOp } from '../queue';
import { MemoryStore } from '../store/memory';

const OpIdMax = 200;

function op(opId: string): NewOp {
  return {
    opId, userId: 'u-1', deviceId: 'this-device', recordKey: 'wo-1', kind: 'note', method: 'POST',
    path: '/api/v1/work-orders/wo-1/comments', body: { body: 'synthetic' }, occurredAt: '2026-11-13T08:00:00.000Z',
    clientTime: '2026-11-13T08:00:00.000Z',
  } as NewOp;
}

describe('W4b MR8-02-AC2: an op id over 200 characters is refused before queueing and before sending', () => {
  test('queue.enqueue refuses a 201-character op id and stores nothing; 200 characters is accepted', async () => {
    const store = new MemoryStore();
    await store.open([]);
    const send = jest.fn(async () => ({ kind: 'ok' as const, status: 200 }));
    const queue = createQueue({ store, send });
    const tooLong = 'a'.repeat(OpIdMax + 1);

    let refused: unknown = null;
    try {
      await queue.enqueue({ collection: 'note', id: tooLong, value: { body: 'synthetic' }, updatedAt: '2026-11-13T08:00:00.000Z' }, op(tooLong));
    } catch (e) {
      refused = e;
    }
    // RED today: enqueue has no length guard - the op is stored and would be sent as X-Client-Operation-Id
    /* enqueue of a 201-character op id must throw */ expect(refused).toBeInstanceOf(Error);
    /* nothing was queued */ expect(await queue.all()).toHaveLength(0);
    /* no entry was written */ expect(await store.get('note', tooLong)).toBeUndefined();
    expect(send).not.toHaveBeenCalled();

    const atLimit = 'b'.repeat(OpIdMax);
    await queue.enqueue({ collection: 'note', id: atLimit, value: { body: 'synthetic' }, updatedAt: '2026-11-13T08:00:00.000Z' }, op(atLimit));
    expect((await queue.all()).map(o => o.opId)).toEqual([atLimit]);
  });

  test('ApiClient.send with a 201-character operation id never reaches fetch', async () => {
    const calls: string[] = [];
    const fetchImpl = (async (url: RequestInfo | URL) => {
      calls.push(String(url));
      return new Response('{}', { status: 200, headers: { 'Content-Type': 'application/json' } });
    }) as typeof fetch;
    const client = new ApiClient('http://x', { appVersion: '1.2.0', platform: 'ios', deviceId: 'dev-1' },
      { access: () => 'tok', refresh: async () => null }, fetchImpl);

    let outcome: unknown;
    try {
      outcome = await client.send('POST', '/api/v1/work-orders/wo-1/comments', { body: { body: 'synthetic' }, operationId: 'c'.repeat(OpIdMax + 1) });
    } catch (e) {
      outcome = e;
    }
    // RED today: the header is set from any string and the request goes out
    /* refused BEFORE sending: fetch is never called */ expect(calls).toHaveLength(0);
    /* and the call is not reported ok */ expect((outcome as { kind?: string } | null)?.kind).not.toBe('ok');
  });
});
