// Run 8 K8-136 F2 (CSE final review cse_final_f86b3f3.md, Medium - Developer red-first): an administrator's ACCEPT of a
// held signature, closeout, transition or stock issue applies NOTHING on the server (the kind is never replayed; it is
// re-entered at the office), yet the phone marked the op applied and listed it under "Sent entries". The device route
// GET /api/v1/mobile/sync/quarantine now carries `replayed` (DeviceQuarantineRow.Replayed): the op is applied ONLY when
// the server really replayed it; a re-entry-only accept keeps the entry held on the device, decided, with its own words.
// REAL: sync/quarantine, queue, MemoryStore, auth/session client() + api/client. FAKED: global fetch and expo-secure-store.
import { MemoryStore } from '../../store/memory';
import { createQueue, type SendResult } from '../../queue';
import { decisionWords, readQuarantineAsync } from '../quarantine';
import { entry, newOp } from '../../testing/r2Contract';
import type { QueueOp } from '../../store/types';

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

let answer: unknown = { items: [] };
(globalThis as { fetch: unknown }).fetch = (async () =>
  new Response(JSON.stringify(answer), { status: 200, headers: { 'Content-Type': 'application/json' } })) as typeof fetch;

const offlineSend = async (): Promise<SendResult> => ({ kind: 'network', error: 'offline' });

async function seedHeldAsync(store: MemoryStore, opId: string, kind: string): Promise<void> {
  const op: QueueOp = { ...newOp(opId, `rk-${opId}`, kind), seq: 1, state: 'quarantined', attempts: 1, lastErrorCode: 'forbidden' };
  await store.saveEntry(entry(`e-${opId}`), op, { opId, at: '2026-11-14T07:00:00.000Z', fromState: 'new', toState: 'quarantined' });
}

const row = (opId: string, replayed: boolean | undefined, decisionReason: string) => ({
  id: `i-${opId}`, opId, status: 'accepted', reasonCode: 'forbidden', decisionReason, decidedAt: '2026-11-14T07:30:00.000Z',
  ...(replayed === undefined ? {} : { replayed }),
});

describe('K8-136 F2: an accepted entry is applied ONLY when the server replayed it', () => {
  test('a signature accepted for re-entry (replayed false) stays on the device, decided - never applied, never "sent"', async () => {
    const store = new MemoryStore();
    await store.open([]);
    const queue = createQueue({ store, send: offlineSend });
    await seedHeldAsync(store, 'op-sig', 'signature');
    answer = { items: [row('op-sig', false, 'Signed at the desk. Reviewed: re-enter by an administrator')] };

    await readQuarantineAsync(store, queue);

    const op = (await queue.all()).find(o => o.opId === 'op-sig');
    expect(op?.state).not.toBe('applied'); // RED before the fix: applied, listed under "Sent entries"
    expect(op?.state).toBe('quarantined');
    expect((await store.opsByState('applied')).map(o => o.opId)).not.toContain('op-sig');
    const ledger = await store.listLedger('op-sig');
    expect(ledger.some(l => l.toState === 'applied')).toBe(false);
    expect(ledger.some(l => (l.detail ?? '').startsWith('Accepted by your administrator - to be re-entered at the office'))).toBe(true);
  });

  test('the re-entry accept reads its own words, never "Accepted: <reason>" as if it were sent', () => {
    const words = (decisionWords as (d: unknown) => string)({ status: 'accepted', decisionReason: 'Signed at the desk', replayed: false });
    expect(words).toBe('Accepted by your administrator - to be re-entered at the office: Signed at the desk');
    expect((decisionWords as (d: unknown) => string)({ status: 'accepted', decisionReason: null, replayed: false }))
      .toBe('Accepted by your administrator - to be re-entered at the office');
  });

  test('a later pass does not ask again, and the decided entry stays held (no applied ledger row)', async () => {
    const store = new MemoryStore();
    await store.open([]);
    const queue = createQueue({ store, send: offlineSend });
    await seedHeldAsync(store, 'op-close', 'closeout');
    answer = { items: [row('op-close', false, 'Closed at the office')] };
    await readQuarantineAsync(store, queue);
    answer = { items: [] };
    expect(await readQuarantineAsync(store, queue)).toBe(0);
    expect((await queue.all()).find(o => o.opId === 'op-close')?.state).toBe('quarantined');
  });

  test('control: a time entry the server REPLAYED (replayed true) is applied with "Accepted: <reason>"', async () => {
    const store = new MemoryStore();
    await store.open([]);
    const queue = createQueue({ store, send: offlineSend });
    await seedHeldAsync(store, 'op-time', 'time_entry');
    answer = { items: [row('op-time', true, 'Hours confirmed')] };

    expect(await readQuarantineAsync(store, queue)).toBe(1);
    expect((await queue.all()).find(o => o.opId === 'op-time')?.state).toBe('applied');
    expect((await store.listLedger('op-time')).some(l => l.toState === 'applied' && l.detail === 'Accepted: Hours confirmed')).toBe(true);
  });

  test('an answer without `replayed` (an older server) is never read as replayed - the entry stays held', async () => {
    const store = new MemoryStore();
    await store.open([]);
    const queue = createQueue({ store, send: offlineSend });
    await seedHeldAsync(store, 'op-old', 'transition');
    answer = { items: [row('op-old', undefined, 'Done at the office')] };
    await readQuarantineAsync(store, queue);
    expect((await queue.all()).find(o => o.opId === 'op-old')?.state).toBe('quarantined');
  });
});
