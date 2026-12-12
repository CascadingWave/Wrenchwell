// Run 8 MR8-11-AC1 (QA Engineer, tests-first): ONE contract suite over the MEMORY store (Jest) and the WEB store
// (fake-indexeddb). The sqlite implementation cannot run under Node/Jest (native module); its encryption-at-rest
// proof is an owed manual device check (Addendum 5.8) and these two runs pin the contract it must satisfy.
// AC3's injected-failure case uses the memory store's failNextWrite seam; the web store has no equivalent seam, so
// AC3 is covered on memory only (stated here on purpose, not silently).
import 'fake-indexeddb/auto';
import { MemoryStore } from '../memory';
import { WebStore } from '../web';
import type { LedgerRow, LocalMigration, LocalStore, QueueOp, StoredRecord } from '../types';

type Maker = { name: string; make: () => LocalStore };

const makers: Maker[] = [
  { name: 'memory', make: () => new MemoryStore() },
  { name: 'web (fake-indexeddb, test target)', make: () => new WebStore() },
];

function record(collection: string, id: string, value: unknown): StoredRecord {
  return { collection, id, value, updatedAt: new Date().toISOString() };
}

function op(opId: string, state: QueueOp['state'] = 'queued', seq = 1): QueueOp {
  return {
    opId, userId: 'u1', deviceId: 'd1', recordKey: 'wo-1', seq, kind: 'time_add', method: 'POST',
    path: '/api/v1/work-orders/wo-1/time', body: { hours: 1 }, occurredAt: '2026-11-11T07:00:00Z',
    clientTime: '2026-11-11T07:00:01Z', state, attempts: 0,
  };
}

function ledger(opId: string, toState: QueueOp['state'], fromState: LedgerRow['fromState'] = 'new'): LedgerRow {
  return { opId, at: new Date().toISOString(), fromState, toState };
}

describe.each(makers)('LocalStore contract: $name (MR8-11-AC1)', ({ make }) => {
  let store: LocalStore;

  beforeEach(async () => {
    store = make();
    await store.open([]);
  });

  afterEach(async () => {
    await store.wipe(); // self-isolation: the web store keeps one global fake-indexeddb database
    await store.close();
  });

  test('put, get, list and remove work per collection', async () => {
    await store.put(record('work_order', 'a', { title: 'Pump check' }));
    await store.put(record('work_order', 'b', { title: 'Belt change' }));
    await store.put(record('asset', 'a', { tag: 'CWP-01' }));

    expect((await store.get('work_order', 'a'))?.value).toEqual({ title: 'Pump check' });
    expect((await store.list('work_order')).map(r => r.id).sort()).toEqual(['a', 'b']);
    expect((await store.list('asset'))).toHaveLength(1);

    await store.remove('work_order', 'a');
    expect(await store.get('work_order', 'a')).toBeUndefined();
    expect(await store.list('work_order')).toHaveLength(1);
  });

  test('saveEntry writes entry + op + ledger as one unit and reads back (SQ-1)', async () => {
    await store.saveEntry(record('time_entry', 't1', { hours: 1 }), op('op-1'), ledger('op-1', 'queued'));
    expect((await store.get('time_entry', 't1'))?.value).toEqual({ hours: 1 });
    expect((await store.getOp('op-1'))?.state).toBe('queued');
    expect(await store.listLedger('op-1')).toHaveLength(1);
  });

  test('updateOp writes the state change and its ledger row together (I2)', async () => {
    await store.saveEntry(record('time_entry', 't1', { hours: 1 }), op('op-1'), ledger('op-1', 'queued'));
    const current = (await store.getOp('op-1'))!;
    await store.updateOp({ ...current, state: 'in_flight', attempts: 1 }, ledger('op-1', 'in_flight', 'queued'));
    expect((await store.getOp('op-1'))?.state).toBe('in_flight');
    expect(await store.listLedger('op-1')).toHaveLength(2);
  });

  test('opsByState filters and orders by seq', async () => {
    await store.saveEntry(record('e', '1', {}), op('op-1', 'queued', 2), ledger('op-1', 'queued'));
    await store.saveEntry(record('e', '2', {}), op('op-2', 'queued', 1), ledger('op-2', 'queued'));
    await store.saveEntry(record('e', '3', {}), op('op-3', 'applied', 3), ledger('op-3', 'applied'));

    const queued = await store.opsByState('queued');
    expect(queued.map(o => o.opId)).toEqual(['op-2', 'op-1']);
    expect((await store.opsByState('queued', 'applied'))).toHaveLength(3);
  });

  test('AC4: a migration that throws mid-way leaves the old version readable and runs again', async () => {
    await store.put(record('work_order', 'keep', { title: 'Survives' }));
    const broken: LocalMigration = { version: 2, apply: async () => { throw new Error('killed mid-migration'); } };
    await store.close();

    await expect(store.open([broken])).rejects.toThrow('killed mid-migration');
    expect(await store.version()).toBe(0); // the old version stays
    const reopened = await store.open([{ version: 2, apply: async () => undefined }]);
    expect(reopened.damaged).toBe(false);
    expect(await store.version()).toBe(2); // the migration ran again, forward-only
    expect((await store.get('work_order', 'keep'))?.value).toEqual({ title: 'Survives' }); // rows intact
  });

  test('wipe erases records, queue and ledger (explicit act only, D32)', async () => {
    await store.saveEntry(record('e', '1', {}), op('op-1'), ledger('op-1', 'queued'));
    await store.wipe();
    expect(await store.list('e')).toHaveLength(0);
    expect(await store.getOp('op-1')).toBeUndefined();
    expect(await store.listLedger()).toHaveLength(0);
  });
});

describe('MemoryStore seams (AC3, AC5)', () => {
  test('AC3: a failure injected between the three writes persists NOTHING and the caller is told', async () => {
    const store = new MemoryStore();
    await store.open([]);
    for (const failAt of [1, 2, 3]) {
      store.failNextWrite = failAt;
      await expect(store.saveEntry(record('time_entry', 't1', { hours: 1 }), op('op-1'), ledger('op-1', 'queued')))
        .rejects.toThrow('write failed (injected)'); // the screen then says NOT saved - never "Saved" without commit
      expect(await store.get('time_entry', 't1')).toBeUndefined();
      expect(await store.getOp('op-1')).toBeUndefined();
      expect(await store.listLedger()).toHaveLength(0);
    }

    store.failNextWrite = 0;
    await store.saveEntry(record('time_entry', 't1', { hours: 1 }), op('op-1'), ledger('op-1', 'queued'));
    expect(await store.listLedger('op-1')).toHaveLength(1); // a success is exactly one entry, one op, one ledger row
  });

  test('AC3 sibling: updateOp rolls back whole on an injected failure', async () => {
    const store = new MemoryStore();
    await store.open([]);
    await store.saveEntry(record('e', '1', {}), op('op-1'), ledger('op-1', 'queued'));
    store.failNextWrite = 1;
    const current = (await store.getOp('op-1'))!;
    await expect(store.updateOp({ ...current, state: 'in_flight' }, ledger('op-1', 'in_flight', 'queued'))).rejects.toThrow();
    expect((await store.getOp('op-1'))?.state).toBe('queued');
    expect(await store.listLedger('op-1')).toHaveLength(1);
  });

  test('AC5: a damaged store reports damaged at open and the data copy is preserved', async () => {
    const store = new MemoryStore();
    await store.open([]);
    await store.put(record('work_order', 'a', { title: 'Before damage' }));
    await store.close();

    store.simulateDamage = true;
    const result = await store.open([]);
    expect(result.damaged).toBe(true);
    if (result.damaged) {
      expect(result.preservedAt).toBeTruthy(); // the damaged file is kept for forensics (F12), never silently reset
    }

    store.simulateDamage = false;
    await store.open([]);
    expect((await store.get('work_order', 'a'))?.value).toEqual({ title: 'Before damage' }); // nothing was thrown away
  });
});

// ---------------------------------------------------------------- R1b-delta review fix round (appended, RED first)
// verify_3c8e7e6.md sections 3 and 7. Contract pinned here for all implementations: wipe is a FACTORY RESET of the
// DATA - records, queue and ledger gone, version 0, and the store stays USABLE afterwards (writable, closeable,
// re-openable with migrations running cleanly against a fresh schema). Wipe never bricks the store.
describe.each(makers)('wipe contract: $name (F3/F7, MOB-20/D32)', ({ make }) => {
  test('after wipe the store stays usable: a new record written post-wipe survives close and re-open', async () => {
    const store = make();
    await store.open([]);
    await store.put(record('work_order', 'old', { title: 'Pre-wipe' }));
    await store.wipe();

    await store.put(record('work_order', 'fresh', { title: 'Post-wipe' })); // RED today on web: sealed with a key the wipe erased
    await store.close();

    // same instance re-open: the memory store is per-process by design, so persistence is asserted on the instance
    const reopened = await store.open([]);
    expect(reopened.damaged).toBe(false);
    expect((await store.get('work_order', 'fresh'))?.value).toEqual({ title: 'Post-wipe' });
    expect(await store.get('work_order', 'old')).toBeUndefined();
    await store.wipe();
    await store.close();
  });

  // DISCLOSED TEST AMENDMENT (Developer, review fix round 2, verify_f3f6ad0 #6): this case previously pinned the
  // PRE-FIX semantics ("version 0 after wipe, migrations re-run at the NEXT open"), which the FR2-6 contract below
  // supersedes (wipe re-runs the migrations immediately, K8-21). QA surfaced the conflict instead of editing a green
  // test; the Developer updates it here with the fix. The data assertions are unchanged.
  test('wipe re-runs the migrations into an EMPTY store and a re-open finds the same version', async () => {
    const store = make();
    await store.open([{ version: 2, apply: async () => undefined }]);
    await store.put(record('asset', 'a', { tag: 'CWP-01' }));
    expect(await store.version()).toBe(2);

    await store.wipe();
    expect(await store.version()).toBe(2); // fix 2 #6: the migration re-ran inside the wipe, forward-only

    await store.close();
    const reopened = await store.open([{ version: 2, apply: async () => undefined }]);
    expect(reopened.damaged).toBe(false);
    expect(await store.version()).toBe(2); // nothing to collide on at re-open either
    expect(await store.list('asset')).toHaveLength(0); // factory reset: no data survives a wipe
    await store.wipe();
    await store.close();
  });
});

// ---------------------------------------------------------------- review fix round 2 (appended, RED first)
// verify_f3f6ad0.md finding 6: K8-21 wipe = factory reset INCLUDING the migrations re-run. The store stays open and
// writable after wipe (types.ts), so the schema must be back at the LATEST migration version immediately - not at 0
// with migration-added tables missing until the next open. One contract for every implementation (the sqlite half,
// mock-level, is in sqlite-open.test.ts). QA NOTE - surfaced, not silently decided: this contract SUPERSEDES the
// earlier appended case above ('wipe resets the version to 0...'), which pinned the pre-fix semantics; the two
// conflict by design and the Developer updates that one when the fix lands (Orchestrator-visible in the QA report).
describe.each(makers)('wipe re-runs migrations: $name (FR2-6, K8-21/MOB-20)', ({ make }) => {
  test('after wipe the version equals the latest migration and a dependent write succeeds WITHOUT reopening', async () => {
    const store = make();
    let applied = 0;
    // Developer mechanics note (disclosed, fix round 2): version 3, not 1 - the web store keeps ONE fake-indexeddb
    // database per test file, and the amended case above now (correctly) leaves it at version 2 after its wipe, so a
    // forward-only open with a LOWER version would skip the migration and fail the detector for the wrong reason.
    const m1: LocalMigration = { version: 3, apply: async () => { applied += 1; } };
    await store.open([m1]);
    expect(await store.version()).toBe(3); // detector: the open applied it
    await store.put(record('work_order', 'pre', { title: 'Pre-wipe' }));

    await store.wipe();
    expect(await store.version()).toBe(3); // RED pre-fix: wipe reset to 0 and left the migrations for the next open
    expect(applied).toBe(2); // the migration ran again inside wipe
    // a write that needs the migrated schema succeeds on the still-open store (no reopen)
    await store.saveEntry(record('time_entry', 't-fr2', { hours: 1 }), op('op-fr2'), ledger('op-fr2', 'queued'));
    expect((await store.getOp('op-fr2'))?.state).toBe('queued');
    expect(await store.get('work_order', 'pre')).toBeUndefined(); // the data itself is gone (factory reset)
    await store.wipe();
    await store.close();
  });
});
