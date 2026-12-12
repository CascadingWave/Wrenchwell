// Run 8 R5 review fix round (QA Engineer, tests first, RED) - a1/a7 (verify_c3bc098 #1/#7, register K8-82): a work_order
// change row WITHOUT its detail never overwrites a stored detail-bearing record. Its summary merges over the stored
// value; the stored rowVersion (the ORDER's own version, which every record op sends), steps, part lines and closeout
// rules stay; no syncVersion is written, so the next FULL row with the same stamp still applies. REAL MemoryStore over
// the REAL applyChanges. Pins: r5fixContract F-a1.
import { MemoryStore } from '../store/memory';
import { applyChanges } from '../sync/pull';
import { WoId, serverWorkOrderRow } from '../testing/r5Contract';

type Stored = {
  rowVersion?: number; syncVersion?: number; title?: string; status?: string;
  steps?: unknown[]; partLines?: unknown[]; closeoutRules?: unknown; documents?: unknown[];
};

async function seededAsync(): Promise<MemoryStore> {
  const store = new MemoryStore();
  await store.open([]);
  // the device copy from a full row: stamp 10, the order's own version 3
  const full = serverWorkOrderRow({ rowVersion: 10, detail: { rowVersion: 3, closeoutRules: { failureCodeRequired: true, selfCertReason: false, whatWasDoneRequired: true } } });
  await applyChanges(store, 'work_order', [full]);
  return store;
}

const value = async (store: MemoryStore) => (await store.get('work_order', WoId))?.value as Stored;

function detailLess(rowVersion: number, o: { detail?: null; title?: string } = {}) {
  const { detail: _omit, ...summary } = serverWorkOrderRow({ rowVersion });
  return { ...summary, title: o.title ?? summary.title, ...(o.detail === null ? { detail: null } : {}) };
}

describe('a1: a detail-less work_order row never overwrites the stored detail', () => {
  test('control: the seeded record carries the detail and the order\'s own rowVersion 3', async () => {
    const v = await value(await seededAsync());
    expect(v.rowVersion).toBe(3);
    expect(v.steps).toHaveLength(3);
    expect(v.partLines).toHaveLength(1);
    expect(v.closeoutRules).toEqual({ failureCodeRequired: true, selfCertReason: false, whatWasDoneRequired: true });
  });

  test.each([
    ['detail: null', { detail: null as null }],
    ['no detail member', {}],
  ])('a row with %s keeps rowVersion, steps, part lines and closeout rules; the summary merges', async (_n, o) => {
    const store = await seededAsync();
    await applyChanges(store, 'work_order', [detailLess(12, { ...o, title: 'Transfer pump 2 bearing (renamed)' })]);
    const v = await value(store);
    // RED today: the summary replaces the record - rowVersion becomes the stamp 12 and the detail is gone
    expect(v.rowVersion).toBe(3);
    expect(v.steps).toHaveLength(3);
    expect(v.partLines).toHaveLength(1);
    expect(v.closeoutRules).toEqual({ failureCodeRequired: true, selfCertReason: false, whatWasDoneRequired: true });
    expect(v.title).toBe('Transfer pump 2 bearing (renamed)'); // the summary itself is not lost
  });

  test('no syncVersion is written by a detail-less row: the next FULL row with the same stamp still applies', async () => {
    const store = await seededAsync();
    await applyChanges(store, 'work_order', [detailLess(12)]);
    expect((await value(store)).syncVersion).not.toBe(12);

    const fullAgain = serverWorkOrderRow({ rowVersion: 12, detail: { rowVersion: 4 } });
    const r = await applyChanges(store, 'work_order', [fullAgain]);
    expect(r.applied).toBe(1);
    const v = await value(store);
    expect(v.rowVersion).toBe(4);
    expect(v.syncVersion).toBe(12);
  });
});
