// Run 8 GATE 4 FIX ROUND W6-F (QA Engineer, tests first, RED): K8-108 #4 (Confirmed, verify_882af6a #4). "Keep mine" / "Keep
// theirs" raise the conflict with a FRESH operation id on every tap (conflict/planner.ts:53 `operationId: uuidV7()`), so when the
// first answer is lost the retry can never be replayed by the server: a second conflict is created, only the second id is stored,
// and the op waits for the planner for ever.
// REAL: conflict/planner (raiseAsync), the MemoryStore. FAKED: the session's api client (records each send; the first answer is
// lost on the network) and uuidV7 (a fresh id per call, as on the phone).
// CONTRACT (for the implementer): ONE operation id and ONE body per op and decision - kept on the device (e.g. a
// conflict_raise_attempt/<opId> record) until the answer is handled, and reused by every retry; the server replays it
// (X-Client-Operation-Id, same body hash) - the server half is pinned in W6fSecurityTests.K8108_4.
import { MemoryStore } from '../store/memory';
import type { QueueOp } from '../store/types';

type Sent = { method: string; path: string; o: { body?: unknown; operationId?: string } };
const mockSends: Sent[] = [];
let mockAnswers: unknown[] = [];
let mockIdSeq = 0;
jest.mock('../auth/session', () => ({
  __esModule: true,
  client: () => ({
    send: async (method: string, path: string, o: { body?: unknown; operationId?: string }) => {
      mockSends.push({ method, path, o: JSON.parse(JSON.stringify(o ?? {})) });
      return mockAnswers.shift() ?? { kind: 'network', error: 'offline' };
    },
  }),
  uuidV7: () => `01a1d6f6-0000-7000-8000-${String(++mockIdSeq).padStart(12, '0')}`,
}));

// eslint-disable-next-line import/first
import { raiseAsync, RaisedCollection } from '../conflict/planner';

function conflictOp(): QueueOp {
  return {
    opId: '01a1d6f6-0000-7000-8000-0000000000a4', userId: 'u-1', deviceId: 'dev-1', recordKey: '01a1d6f6-0000-7000-8000-00000000w004',
    seq: 1, kind: 'transition', method: 'POST', path: '/api/v1/work-orders/x/transitions', body: { transition: 'start', rowVersion: 3 },
    occurredAt: '2026-11-13T07:00:00.000Z', clientTime: '2026-11-13T07:00:00.000Z', state: 'conflict', attempts: 1,
  } as QueueOp;
}

beforeEach(() => { mockSends.length = 0; mockAnswers = []; mockIdSeq = 0; });

describe('W6f K8-108 #4: a Keep mine / Keep theirs retry reuses the same operation id and body', () => {
  test.each([['keep_mine' as const], ['keep_theirs' as const]])('%s: lost answer, then tapped again -> the same operation id and body', async decision => {
    const store = new MemoryStore();
    await store.open([]);
    const op = conflictOp();
    await store.saveEntry({ collection: 'work_order', id: op.recordKey, value: {}, updatedAt: op.occurredAt }, op,
      { opId: op.opId, at: op.occurredAt, fromState: 'new', toState: 'conflict' });

    mockAnswers = [{ kind: 'network', error: 'timeout' }, { kind: 'ok', status: 200, body: { id: 'c-1' }, replayed: true }];
    const first = await raiseAsync(store, op, { decision, reason: 'Started before the office changed it', serverValue: 'on_hold' });
    expect(first.ok).toBe(false); // the answer was lost
    const second = await raiseAsync(store, op, { decision, reason: 'Started before the office changed it', serverValue: 'on_hold' });
    expect(second.ok).toBe(true);

    expect(mockSends).toHaveLength(2);
    expect(mockSends[1].o.operationId).toBe(mockSends[0].o.operationId); // RED today: a fresh uuidV7 per tap
    expect(mockSends[1].o.body).toEqual(mockSends[0].o.body); // the same body (else the server's replay answers 422)
    if (decision === 'keep_mine') {
      expect((await store.get(RaisedCollection, op.opId))?.value).toMatchObject({ conflictId: 'c-1' });
    }
  });
});
