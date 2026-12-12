// Run 8 R3b (QA Engineer, tests first): the ONE shared world builder for the technician-screen suites. A REAL
// MemoryStore under a REAL createQueue (send answers offline, so every save stays 'queued' - the wiring rule's
// proof is a stored op, never a called mock). Each suite still declares its own jest.mock factories (hoisting);
// this file only builds worlds and seeds. NOT a test file: jest-expo's testMatch only picks *.test.* here.
import { MemoryStore } from '../store/memory';
import { createQueue, type Queue, type SendResult } from '../queue';
import type { QueueOp, StoredRecord } from '../store/types';
import type { SyncState } from '../ui/StateLine';

export type World = {
  store: MemoryStore;
  queue: Queue;
  engine: { syncNow: jest.Mock; start: jest.Mock; stop: jest.Mock; state: () => Promise<SyncState> };
  send: jest.Mock;
};

export async function createWorldAsync(seed: StoredRecord[] = [], opts: { online?: boolean } = {}): Promise<World> {
  const store = new MemoryStore();
  await store.open([]);
  for (const r of seed) await store.put(r);
  const send = jest.fn(async (): Promise<SendResult> => ({ kind: 'network', error: 'offline' }));
  const queue = createQueue({ store, send });
  const engine = {
    syncNow: jest.fn(async () => undefined),
    start: jest.fn(),
    stop: jest.fn(),
    state: async (): Promise<SyncState> => {
      const waiting = (await queue.all()).filter(o => o.state === 'queued').length;
      return waiting > 0
        ? { kind: 'waiting', count: waiting, offline: !(opts.online ?? false) }
        : { kind: 'synced', at: '2 min ago' };
    },
  };
  return { store, queue, engine, send };
}

export async function queuedAsync(w: World): Promise<QueueOp[]> {
  return (await w.queue.all()).filter(o => o.state === 'queued');
}

/** The canonical seeded work-order shape the R3b screens read (pinned in r3Contract P11). */
export function wo(id: string, value: Record<string, unknown>): StoredRecord {
  return {
    collection: 'work_order',
    id,
    value: {
      number: 'WO-001284',
      title: 'Transfer pump 2 bearing',
      status: 'in_progress',
      priority: 'Emergency',
      asset: 'AST-000142 Transfer pump 2',
      location: 'Boiler house',
      rowVersion: 3,
      scheduledAt: '2026-11-12T08:00:00.000Z',
      ...value,
    },
    updatedAt: '2026-11-12T06:58:00.000Z',
  };
}

// contract correction, R3 review: an offline request needs the server's siteId and locationId and the asset's Guid
// (= this record's id), so the downloaded asset record carries its site and location (r3Contract P7R seed pin).
export function asset(id: string, code: string, name: string, extra: Record<string, unknown> = {}): StoredRecord {
  return { collection: 'asset', id, value: { code, name, ...extra }, updatedAt: '2026-11-12T06:58:00.000Z' };
}

export function lookup(id: string, value: unknown): StoredRecord {
  return { collection: 'lookup', id, value, updatedAt: '2026-11-12T06:58:00.000Z' };
}

/** n checklist steps; the first is a safety step when asked for. */
export function steps(n: number, o: { safetyFirst?: boolean } = {}): { id: string; title: string; required: boolean; safety: boolean; rowVersion: number }[] {
  return Array.from({ length: n }, (_, i) => ({
    id: `st-${i + 1}`,
    title: i === 0 && o.safetyFirst === true ? 'Lock out pump 2' : `Step ${i + 1}`,
    required: i < 2,
    safety: i === 0 && o.safetyFirst === true,
    rowVersion: 1,
  }));
}
