// Run 8 W6-J (MR8-18-AC3; DISCLOSED Jest addition by the Developer - pins the non-browser half of the live red
// e2e-mobile/w6e2-held.spec.ts E2-13 "the original entry stays readable"): an order reassigned away while offline leaves the
// cache at the next download, but an entry of this device that names it keeps the order's NUMBER, so the held-entry screen
// and the Sync rows read "Closeout on WO-000506", never the order id. Nothing else of the order stays on the device.
import { MemoryStore } from '../../store/memory';
import { createQueue } from '../../queue';
import { applyManifest } from '../pull';
import { recordNumbersAsync } from '../ui';
import { entry, newOp } from '../../testing/r2Contract';

async function storeAsync() {
  const s = new MemoryStore();
  await s.open([]);
  return s;
}

test('an order that left the manifest keeps only its number for an entry that names it', async () => {
  const store = await storeAsync();
  await store.put({ collection: 'work_order', id: 'wo-moved', value: { number: 'WO-000506', title: 'Moved away' }, updatedAt: '2026-11-14T08:00:00Z' });
  const queue = createQueue({ store, send: async () => ({ kind: 'network', error: 'offline' }) });
  await queue.enqueue(entry('c1'), newOp('op-c1', 'wo-moved'));

  expect((await applyManifest(store, 'work_order', [])).removed).toBe(1);
  expect(await store.get('work_order', 'wo-moved')).toBeUndefined();
  expect((await store.get('record_label', 'wo-moved'))?.value).toEqual({ number: 'WO-000506' });
  expect(await recordNumbersAsync(store, [{ recordKey: 'wo-moved' }])).toEqual({ 'wo-moved': 'WO-000506' });
});

test('an order no entry names leaves no label behind', async () => {
  const store = await storeAsync();
  await store.put({ collection: 'work_order', id: 'wo-gone', value: { number: 'WO-000507' }, updatedAt: '2026-11-14T08:00:00Z' });
  await applyManifest(store, 'work_order', []);
  expect(await store.get('record_label', 'wo-gone')).toBeUndefined();
});
