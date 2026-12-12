// Run 8 R2 MOB-06 / MR8-13 (D8, D28): the app side of the download. The manifest names the ids in scope; a record
// that LEFT the manifest leaves the cache - but never a queue op (a queued op for a withdrawn record takes the
// quarantine path at apply, D13). The change feed applies idempotently by rowVersion, so the 2-minute overlap of a
// cursor page is harmless (MR8-13-AC4).
import { OpStates, type LocalStore } from '../store/types';
import { recordOfficeChangesAsync } from '../conflict/notices';

/** W6-J (MR8-18-AC3): the work order number of an entry's order that left the cache, keyed by the order id. */
export const RecordLabelCollection = 'record_label';

export async function applyManifest(store: LocalStore, collection: string,
  manifest: ReadonlyArray<{ id: string; rowVersion?: number } | string>): Promise<{ removed: number }> {
  // K8-82 a3: the asset and count lists arrive as plain id strings; the work order list as [{id, rowVersion}]
  const inScope = new Set(manifest.map(m => (typeof m === 'string' ? m : m.id)));
  // W6-J (MR8-18-AC3): an entry of this device still names a work order that leaves the cache (reassigned away while
  // offline - the entry is then held or rejected); its NUMBER alone is kept so the entry stays readable ("Closeout on
  // WO-000506"). Nothing else of the order stays on the device.
  const named = collection === 'work_order' ? new Set((await store.opsByState(...OpStates)).map(op => op.recordKey)) : new Set<string>();
  let removed = 0;
  for (const cached of await store.list(collection)) {
    if (!inScope.has(cached.id)) {
      const number = (cached.value as { number?: unknown } | null)?.number;
      if (named.has(cached.id) && typeof number === 'string' && number.length > 0) {
        await store.put({ collection: RecordLabelCollection, id: cached.id, value: { number }, updatedAt: new Date().toISOString() });
      }
      await store.remove(collection, cached.id); // the cached copy only - ops and ledger are untouchable here
      removed++;
    }
  }

  return { removed };
}

/**
 * R5a K8-68 S1: the wire keeps a work order's detail NESTED; the device MERGES it onto the stored value so the screens'
 * flat reads (value.steps, value.partLines, value.closeoutRules ...) hold. Every other collection (lookup, asset,
 * count) is stored flat as served.
 * K8-71: a work_order row's TOP-LEVEL rowVersion is a SYNC STAMP (the sum of its detail sources' versions) - it orders
 * the apply only and is kept as value.syncVersion. value.rowVersion is detail.rowVersion, the ORDER's own row version,
 * which every transition / step op sends (sending the stamp would be refused as stale).
 */
function storedValue(collection: string, row: { rowVersion: number; [k: string]: unknown }): unknown {
  if (collection !== 'work_order') return row;
  const { detail, ...summary } = row as { detail?: unknown; rowVersion: number; [k: string]: unknown };
  if (detail === null || typeof detail !== 'object') return summary;
  const own = (detail as { rowVersion?: unknown }).rowVersion;
  return {
    ...summary,
    ...(detail as Record<string, unknown>),
    rowVersion: typeof own === 'number' ? own : row.rowVersion, // the order's own version (what record ops send)
    syncVersion: row.rowVersion, // the sync stamp (apply ordering only)
  };
}

/**
 * K8-82 a1/a7: a work_order row WITHOUT its detail (null or absent) over a stored record MERGES its summary over the
 * stored value and keeps every stored detail field, the order's own rowVersion and the stored syncVersion - so a later
 * FULL row with the same stamp still applies. Any other row is stored as storedValue says.
 */
function mergedValue(collection: string, row: { rowVersion: number; [k: string]: unknown }, stored: unknown): unknown {
  const detail = (row as { detail?: unknown }).detail;
  const detailLess = detail === null || detail === undefined || typeof detail !== 'object';
  if (collection !== 'work_order' || !detailLess || stored === null || typeof stored !== 'object') {
    return storedValue(collection, row);
  }

  const { detail: _detail, rowVersion: _stamp, ...summary } = row as { detail?: unknown; rowVersion: number; [k: string]: unknown };
  const keep = stored as Record<string, unknown>;
  return { ...keep, ...summary, rowVersion: keep.rowVersion, syncVersion: keep.syncVersion };
}

/**
 * R5b MOB-06-AC2 (r5bContract B7): detail.documents [{id, name}] is stored in the SERVER's order with offline = the file is
 * on this device (a 'document' record with a non-empty value.localUri, the B1 'downloaded' test) at apply time. Anything
 * else on the document is not carried. timeEntries and siteTimeZone merge unchanged (storedValue).
 */
async function withOfflineDocuments(store: LocalStore, collection: string, value: unknown): Promise<unknown> {
  if (collection !== 'work_order' || value === null || typeof value !== 'object') return value;
  const docs = (value as { documents?: unknown }).documents;
  if (!Array.isArray(docs)) return value;
  const documents = [];
  for (const d of docs as { id: string; name: string }[]) {
    const file = (await store.get('document', d.id))?.value as { localUri?: unknown } | undefined;
    const offline = typeof file?.localUri === 'string' && file.localUri.length > 0;
    documents.push({ id: d.id, name: d.name, offline });
  }

  return { ...(value as Record<string, unknown>), documents };
}

export async function applyChanges(store: LocalStore, collection: string,
  rows: { id: string; rowVersion: number; [k: string]: unknown }[]): Promise<{ applied: number; skipped: number }> {
  let applied = 0;
  let skipped = 0;
  for (const row of rows) {
    const current = await store.get(collection, row.id);
    // K8-71: ordering uses the SYNC stamp (syncVersion) where one is stored; older records carry only rowVersion
    const stored = current?.value as { rowVersion?: number; syncVersion?: number } | undefined;
    const currentVersion = stored?.syncVersion ?? stored?.rowVersion ?? -1;
    if (row.rowVersion <= currentVersion) {
      skipped++; // the overlap page or an out-of-order fetch: the newer copy stays (idempotent apply)
      continue;
    }

    const value = await withOfflineDocuments(store, collection, mergedValue(collection, row, current?.value));
    await store.put({ collection, id: row.id, value, updatedAt: new Date().toISOString() });
    applied++;
    if (collection === 'work_order' && current !== undefined) {
      // W6-I (K8-116 (8), MOB-09-R8-AC1): an office-owned field changed on the server - a notice, never a lost write
      await recordOfficeChangesAsync(store, row.id, current.value, value, row.updatedAt).catch(() => 0);
    }
  }

  return { applied, skipped };
}
