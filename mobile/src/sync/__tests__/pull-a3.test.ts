// Run 8 R5a A3 (QA Engineer, tests first, RED): the DOWNLOAD writes what the screens read (K8-67 1+2, K8-39 a owed
// since R3). The server's work_order changes row carries an additive `detail`; the device must store it so the R3b
// screens' EXISTING read paths (value.steps, value.meters, value.partLines, value.closeoutRules ...) find it. Lookup,
// asset and count pages land as records by id. Shapes: r5Contract S1 (server) and S2 (device). Today applyChanges
// stores the row as-is, so every detail field sits under value.detail and every screen reads nothing (RED). The
// lookup/asset/count rows are FLAT (aligned to the backend pin), so those three tests are GUARDS that pass today -
// their red is the runtime never pulling those collections (runtime-a3.test.ts).
import { MemoryStore } from '../../store/memory';
import { applyChanges } from '../pull';
import {
  LookupIds, WoId, WoLookupsValue, serverAssetRow, serverCountRow, serverLookupRow, serverWorkOrderRow,
} from '../../testing/r5Contract';

async function storeAsync(): Promise<MemoryStore> {
  const s = new MemoryStore();
  await s.open([]);
  return s;
}

describe('A3 work_order: the detail lands where the screens read it', () => {
  test('value carries number/title/status AND every detail field MERGED at the top level (K8-68 S1)', async () => {
    const store = await storeAsync();
    const row = serverWorkOrderRow({ detail: { permitRequired: true, permit: { number: 'PTW-0091', validTo: '2026-11-12T18:00:00.000Z' } } });
    await applyChanges(store, 'work_order', [row]);

    const v = (await store.get('work_order', WoId))?.value as Record<string, unknown>;
    expect(v).toBeDefined();
    // the summary the list screens already read
    expect(v.number).toBe('WO-001284');
    expect(v.title).toBe('Transfer pump 2 bearing');
    expect(v.status).toBe('scheduled');
    expect(v.rowVersion).toBe(4); // status screen: the transition carries the WO rowVersion
    // RED today: each of these is under value.detail, so the screens read undefined
    expect(v.steps).toEqual(row.detail.steps); // checklist + sign (stepType 'signature')
    expect(v.meters).toEqual(row.detail.meters); // readings
    expect(v.partLines).toEqual(row.detail.partLines); // parts
    expect(v.permitRequired).toBe(true); // status permit gate
    expect(v.permit).toEqual({ number: 'PTW-0091', validTo: '2026-11-12T18:00:00.000Z' });
    expect(v.closeoutRules).toEqual({ failureCodeRequired: false, selfCertReason: false, whatWasDoneRequired: false });
    expect(v.priority).toBe('Emergency'); // detail screen
    expect(v.asset).toBe('AST-000142 Transfer pump 2');
    expect(v.location).toBe('Boiler house');
    // part lines keep BOTH the display bin and the binId the issue route takes (K8-68 S2)
    expect((v.partLines as { bin?: string; binId?: string }[])[0]).toMatchObject({ bin: 'A-03', binId: row.detail.partLines[0].binId });
  });

  test('a newer rowVersion REPLACES the detail (a removed step is gone); the same page twice is idempotent', async () => {
    const store = await storeAsync();
    await applyChanges(store, 'work_order', [serverWorkOrderRow({ rowVersion: 4 })]);
    const again = await applyChanges(store, 'work_order', [serverWorkOrderRow({ rowVersion: 4 })]);
    expect(again.skipped).toBe(1);

    const newer = serverWorkOrderRow({ rowVersion: 5 });
    newer.detail.steps = newer.detail.steps.slice(0, 1);
    newer.detail.closeoutRules = { failureCodeRequired: false, selfCertReason: false, whatWasDoneRequired: true };
    await applyChanges(store, 'work_order', [newer]);
    const v = (await store.get('work_order', WoId))?.value as { steps?: unknown[]; closeoutRules?: { whatWasDoneRequired?: boolean }; rowVersion?: number };
    expect(v.rowVersion).toBe(5);
    expect(v.steps).toHaveLength(1);
    expect(v.closeoutRules?.whatWasDoneRequired).toBe(true);
  });
});

describe('K8-71: the top-level rowVersion is a SYNC STAMP; detail.rowVersion is the ORDER own version', () => {
  test('stamp 57 / order 3: the stored value.rowVersion is 3 (what transition and step ops send)', async () => {
    const store = await storeAsync();
    await applyChanges(store, 'work_order', [serverWorkOrderRow({ rowVersion: 57, detail: { rowVersion: 3 } })]);
    const v = (await store.get('work_order', WoId))?.value as { rowVersion?: number };
    expect(v.rowVersion).toBe(3); // RED today: the row's 57 is stored (or the merge order decides)
  });

  test('a later row with stamp 56 is NOT applied over stamp 57; stamp 58 IS - compared on the stamp, never on 3', async () => {
    const store = await storeAsync();
    await applyChanges(store, 'work_order', [serverWorkOrderRow({ rowVersion: 57, detail: { rowVersion: 3 } })]);

    const older = serverWorkOrderRow({ rowVersion: 56, detail: { rowVersion: 2, priority: 'Low' } });
    const r56 = await applyChanges(store, 'work_order', [older]);
    expect(r56.skipped).toBe(1); // RED today: 56 > the stored 3, so the stale page would overwrite
    let v = (await store.get('work_order', WoId))?.value as { rowVersion?: number; priority?: string };
    expect(v.rowVersion).toBe(3);
    expect(v.priority).toBe('Emergency');

    const newer = serverWorkOrderRow({ rowVersion: 58, detail: { rowVersion: 3, priority: 'High' } }); // a source moved, not the order
    const r58 = await applyChanges(store, 'work_order', [newer]);
    expect(r58.applied).toBe(1);
    v = (await store.get('work_order', WoId))?.value as { rowVersion?: number; priority?: string };
    expect(v.rowVersion).toBe(3);
    expect(v.priority).toBe('High');
  });
});

describe('A3 lookup / asset / count: records by id with the fields the screens read', () => {
  test('lookup auth_me, signature_settings and wo_lookups are stored by id with their value', async () => {
    const store = await storeAsync();
    await applyChanges(store, 'lookup', [
      serverLookupRow(LookupIds.authMe, { permissions: ['requests.create', 'work_orders.create'] }),
      serverLookupRow(LookupIds.signatureSettings, { part11: false, workstation: false }),
      serverLookupRow(LookupIds.woLookups, WoLookupsValue),
    ]);

    // request-new / countsheet read lookup/auth_me value.permissions
    const me = (await store.get('lookup', 'auth_me'))?.value as { permissions?: string[] };
    expect(me?.permissions).toEqual(['requests.create', 'work_orders.create']);
    // sign reads lookup/signature_settings value.part11 / value.workstation
    const sig = (await store.get('lookup', 'signature_settings'))?.value as { part11?: boolean; workstation?: boolean };
    expect(sig?.part11).toBe(false);
    expect(sig?.workstation).toBe(false);
    // the work-order create form reads lookup/wo_lookups value.types / priorities / locations
    const lk = (await store.get('lookup', 'wo_lookups'))?.value as typeof WoLookupsValue;
    expect(lk?.types).toEqual(WoLookupsValue.types);
    expect(lk?.priorities).toEqual(WoLookupsValue.priorities);
    expect(lk?.locations).toEqual(WoLookupsValue.locations);
  });

  test('an asset row is stored by id with code, name, siteId and locationId (request-new, scan)', async () => {
    const store = await storeAsync();
    await applyChanges(store, 'asset', [serverAssetRow('a-91', 'AST-000091', 'Conveyor 3', 'site-1', 'loc-9')]);
    const v = (await store.get('asset', 'a-91'))?.value as Record<string, unknown>;
    expect(v).toMatchObject({ code: 'AST-000091', name: 'Conveyor 3', siteId: 'site-1', locationId: 'loc-9' });
  });

  test('a count row is stored by id with code, storeroom and lines (countsheet)', async () => {
    const store = await storeAsync();
    await applyChanges(store, 'count', [serverCountRow('cc-31')]);
    const v = (await store.get('count', 'cc-31'))?.value as { code?: string; storeroom?: string; lines?: unknown[] };
    expect(v.code).toBe('CC-000031');
    expect(v.storeroom).toBe('Main stores');
    expect(v.lines).toHaveLength(2);
  });
});
