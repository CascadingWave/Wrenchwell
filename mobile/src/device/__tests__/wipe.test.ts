// Run 8 R4b MOB-20 / R8-41 / K8-57(3) / K8-61(3) (QA Engineer, tests first, RED): the wipe handler (r4Contract Q7)
// over a REAL MemoryStore and a REAL queue. Final sync inside the admin-set window, then whatever is still held goes
// to the quarantine intake (the server takes it), then the store is wiped, "wiped" is reported with the count the
// server did NOT take, and the keystore is erased. "Wipe now" never syncs. Revoked sends held work to the intake.
import { MemoryStore } from '../../store/memory';
import { createQueue } from '../../queue';
import { entry, newOp, type SendResult } from '../../testing/r2Contract';
import { load, type DeviceStatusView, type IntakeOutcome, type WipeModule } from '../../testing/r4Contract';
import type { QueueOp } from '../../store/types';

jest.mock('expo-secure-store', () => ({
  __esModule: true,
  WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
  getItemAsync: jest.fn(async () => null),
  setItemAsync: jest.fn(async () => undefined),
  deleteItemAsync: jest.fn(async () => undefined),
}));

const wipe = () => load<WipeModule>('../wipe', 'MOB-20');

const Sentinel = 'SENTINEL-7f3a pump 2 note';

type Steps = string[];

async function worldAsync(o: { online: boolean; ops: number }) {
  const store = new MemoryStore();
  await store.open([]);
  const steps: Steps = [];
  const send = jest.fn(async (): Promise<SendResult> => (o.online ? { kind: 'ok', status: 200, body: {} } : { kind: 'network', error: 'offline' }));
  const queue = createQueue({ store, send, now: () => clock });
  await store.put({ collection: 'work_order', id: 'wo-1', value: { title: Sentinel }, updatedAt: '2026-11-12T07:00:00.000Z' });
  for (let i = 0; i < o.ops; i++) await queue.enqueue(entry(`e${i}`, { note: Sentinel }), newOp(`op-${i}`, `wo-${i}`));
  const syncNow = jest.fn(async () => {
    steps.push('sync');
    if (syncNow.mock.calls.length > 500) throw new Error('the final sync never ended');
    while ((await queue.drainOnce()).sent > 0) { /* drain */ }
  });
  const intake = jest.fn(async (ops: QueueOp[]): Promise<IntakeOutcome> => { steps.push(`intake:${ops.length}`); return { sent: ops.map(x => x.opId), failed: [] }; });
  const report = jest.fn(async (state: string, n: number) => { steps.push(`report:${state}:${n}`); return { status: state }; });
  const eraseKeys = jest.fn(async () => { steps.push('erase'); });
  const onWiped = jest.fn(() => { steps.push('onWiped'); });
  const realWipe = store.wipe.bind(store);
  store.wipe = async () => { steps.push('store.wipe'); await realWipe(); };
  const handler = wipe().createWipeHandler({
    store, queue, syncNow, intake, report, eraseKeys, onWiped,
    now: () => clock,
    sleep: async (ms: number) => { clock += Math.max(ms, 1); },
  });
  return { store, queue, steps, send, syncNow, intake, report, eraseKeys, onWiped, handler };
}

let clock: number;
beforeEach(() => { clock = Date.parse('2026-11-12T08:00:00.000Z'); });

const view = (status: DeviceStatusView['status'], finalSync = false, finalSyncWindowSeconds = 0): DeviceStatusView =>
  ({ status, finalSync, finalSyncWindowSeconds });

async function emptyAsync(store: MemoryStore): Promise<boolean> {
  const records = await store.list('work_order');
  const ops = await store.opsByState('queued', 'in_flight', 'applied', 'conflict', 'rejected', 'quarantined', 'withdrawn', 'blocked_auth', 'blocked_version', 'needs_attention');
  const ledger = await store.listLedger();
  return records.length === 0 && ops.length === 0 && ledger.length === 0;
}

describe('MOB-20-AC1: a reachable device - final sync, count 0, erase, acknowledge', () => {
  test('4 unsynced entries are sent inside the window, wiped is reported with 0, store and keys are erased', async () => {
    const w = await worldAsync({ online: true, ops: 4 });
    const outcome = await w.handler.handle(view('wipe_requested', true, 120));

    expect(outcome).toBe('wiped');
    expect(w.send).toHaveBeenCalledTimes(4);
    expect(w.report).toHaveBeenCalledWith('wipe_acknowledged', 4);
    expect(w.report).toHaveBeenLastCalledWith('wiped', 0);
    expect(w.eraseKeys).toHaveBeenCalledTimes(1);
    expect(w.onWiped).toHaveBeenCalledTimes(1);
    expect(await emptyAsync(w.store)).toBe(true);
  });

  test('the order is acknowledge -> sync -> store.wipe -> report wiped -> erase keys -> onWiped', async () => {
    const w = await worldAsync({ online: true, ops: 2 });
    await w.handler.handle(view('wipe_requested', true, 120));

    const at = (s: string) => w.steps.findIndex(x => x.startsWith(s));
    expect(at('report:wipe_acknowledged')).toBeGreaterThanOrEqual(0);
    expect(at('report:wipe_acknowledged')).toBeLessThan(at('sync'));
    expect(at('sync')).toBeLessThan(at('store.wipe'));
    expect(at('store.wipe')).toBeLessThan(at('report:wiped'));
    expect(at('report:wiped')).toBeLessThan(at('erase')); // the secret is still there to authenticate the report
    expect(at('erase')).toBeLessThan(at('onWiped'));
  });
});

describe('MOB-20: the final-sync window is bounded and nothing is lost quietly', () => {
  test('offline: syncing stops at the window, the held rest goes to the intake, then the wipe completes', async () => {
    const w = await worldAsync({ online: false, ops: 3 });
    const start = clock;
    const outcome = await w.handler.handle(view('wipe_requested', true, 120));

    expect(outcome).toBe('wiped');
    expect(w.syncNow).toHaveBeenCalled();
    expect(clock - start).toBeLessThanOrEqual(130_000); // never long past the admin-set window
    const intakeIds = w.intake.mock.calls.flatMap(c => c[0]).map(op => op.opId).sort();
    expect(intakeIds).toEqual(['op-0', 'op-1', 'op-2']);
    expect(w.report).toHaveBeenLastCalledWith('wiped', 0); // the server took all three
    expect(await emptyAsync(w.store)).toBe(true);
  });

  test('ops the intake could not take are counted in the wiped report (never reported as 0)', async () => {
    const w = await worldAsync({ online: false, ops: 2 });
    w.intake.mockImplementation(async (ops: QueueOp[]) => ({ sent: [ops[0].opId], failed: ops.slice(1).map(o => o.opId) }));
    await w.handler.handle(view('wipe_requested', true, 30));

    expect(w.report).toHaveBeenLastCalledWith('wiped', 1);
  });
});

describe('K8-57(3): "wipe now" (finalSync false)', () => {
  test('no sync pass at all; held ops go to the intake; store and keys erased', async () => {
    const w = await worldAsync({ online: true, ops: 3 });
    const outcome = await w.handler.handle(view('wipe_requested', false, 0));

    expect(outcome).toBe('wiped');
    expect(w.syncNow).not.toHaveBeenCalled();
    expect(w.send).not.toHaveBeenCalled(); // nothing replays to the normal routes
    expect(w.intake.mock.calls.flatMap(c => c[0]).map(op => op.opId).sort()).toEqual(['op-0', 'op-1', 'op-2']);
    expect(w.eraseKeys).toHaveBeenCalledTimes(1);
    expect(await emptyAsync(w.store)).toBe(true);
  });
});

describe('MOB-20-AC4: nothing left on the device', () => {
  test('after the wipe no record, op or ledger row carries the sentinel text', async () => {
    const w = await worldAsync({ online: false, ops: 2 });
    await w.handler.handle(view('wipe_requested', false, 0));

    const dump = JSON.stringify([
      await w.store.list('work_order'), await w.store.list('time_entry'),
      await w.store.opsByState('queued', 'quarantined', 'applied', 'blocked_auth'), await w.store.listLedger(),
    ]);
    expect(dump).not.toContain(Sentinel);
  });
});

describe('status ok / revoked', () => {
  test('ok: nothing is touched', async () => {
    const w = await worldAsync({ online: true, ops: 2 });
    expect(await w.handler.handle(view('ok'))).toBe('none');
    expect(w.syncNow).not.toHaveBeenCalled();
    expect(w.intake).not.toHaveBeenCalled();
    expect(w.eraseKeys).not.toHaveBeenCalled();
    expect((await w.store.list('work_order')).length).toBe(1);
  });

  test('revoked: held ops go to the intake (K8-60) and are marked quarantined', async () => {
    const w = await worldAsync({ online: true, ops: 2 });
    expect(await w.handler.handle(view('revoked'))).toBe('revoked');

    expect(w.intake.mock.calls.flatMap(c => c[0]).map(op => op.opId).sort()).toEqual(['op-0', 'op-1']);
    const states = (await w.queue.all()).map(op => op.state);
    expect(states.every(s => s === 'quarantined')).toBe(true);
  });
});
