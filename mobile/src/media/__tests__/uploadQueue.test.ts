// Run 8 R3a MOB-11 background upload queue (QA Engineer, tests first, RED until src/media/uploadQueue exists).
// Contract P5 in src/testing/r3Contract.ts: at most 2 in flight, an upload depends ONLY on its parent record op
// being applied, retry keeps the SAME clientFileId, the original is kept until confirmed, and NOTHING here ever
// blocks or waits on a closeout op (MOB-24-R8-AC3 rides on this).
// Red reason today: "not implemented: ../uploadQueue arrives in R3 (MOB-11)".
import { load, type UploadPhoto, type UploadQueueModule } from '../../testing/r3Contract';

const U = () => load<UploadQueueModule>('../media/uploadQueue', 'MOB-11');

const photo = (clientFileId: string, recordOpId = 'op-1', bytes = 100_000): UploadPhoto => ({ clientFileId, recordOpId, bytes });

describe('MOB-11-AC2 the queue never blocks and uploads at most 2 at a time', () => {
  test('tick() resolves while sends are still pending, with at most 2 in flight', async () => {
    const started: string[] = [];
    const q = U().createUploadQueue({
      send: p => { started.push(p.clientFileId); return new Promise(() => undefined); }, // never resolves
      isApplied: () => true,
    });
    for (let i = 1; i <= 5; i++) await q.enqueue(photo(`f-${i}`));
    await q.tick(); // must RESOLVE although no upload has finished - closing a work order can never wait here
    expect(started).toHaveLength(2);
    const rows = await q.all();
    expect(rows.filter(r => r.state === 'uploading')).toHaveLength(2);
    expect(rows.filter(r => r.state === 'waiting')).toHaveLength(3);
  });

  test('an upload waits ONLY for its parent record op; an applied parent releases it', async () => {
    const started: string[] = [];
    const appliedOps = new Set<string>(['op-applied']);
    const q = U().createUploadQueue({
      send: async p => { started.push(p.clientFileId); return { kind: 'ok' as const }; },
      isApplied: id => appliedOps.has(id),
    });
    await q.enqueue(photo('f-held', 'op-pending'));
    await q.enqueue(photo('f-free', 'op-applied'));
    await q.tick();
    expect(started).toEqual(['f-free']); // the pending parent holds ONLY its own photo back
    appliedOps.add('op-pending');
    await q.tick();
    expect(started).toEqual(['f-free', 'f-held']);
  });
});

describe('MOB-11-AC3 retry keeps the client file id; the original stays until confirmed', () => {
  test('a lost response is retried with backoff under the SAME clientFileId and the original is kept meanwhile', async () => {
    let nowMs = 0;
    const sent: string[] = [];
    let fail = true;
    const q = U().createUploadQueue({
      send: async p => { sent.push(p.clientFileId); return fail ? { kind: 'network' as const, error: 'lost' } : { kind: 'ok' as const }; },
      isApplied: () => true,
      now: () => nowMs,
    });
    await q.enqueue(photo('f-retry'));
    await q.tick();
    expect(sent).toEqual(['f-retry']);
    let [row] = await q.all();
    expect(row.originalKept).toBe(true); // not confirmed yet

    await q.tick(); // immediate re-tick: backoff holds, no hot resend loop
    expect(sent).toEqual(['f-retry']);

    fail = false;
    nowMs += 60_000; // backoff has passed
    await q.tick();
    expect(sent).toEqual(['f-retry', 'f-retry']); // the SAME clientFileId, so the server deduplicates (MR8-10)
    [row] = await q.all();
    expect(row.state).toBe('uploaded');
    expect(row.originalKept).toBe(false); // confirmed - the original may now be released
  });
});

describe('MOB-11-AC5 a paused quota stops new uploads but discards nothing', () => {
  test('quota paused: tick sends nothing, the queue keeps every photo', async () => {
    const sent: string[] = [];
    let quota: 'ok' | 'paused' = 'paused';
    const q = U().createUploadQueue({
      send: async p => { sent.push(p.clientFileId); return { kind: 'ok' as const }; },
      isApplied: () => true,
      quota: () => quota,
    });
    await q.enqueue(photo('f-q1'));
    await q.enqueue(photo('f-q2'));
    await q.tick();
    expect(sent).toHaveLength(0);
    expect(await q.all()).toHaveLength(2); // kept, waiting for the next day
    quota = 'ok';
    await q.tick();
    expect(sent.sort()).toEqual(['f-q1', 'f-q2']);
  });
});
