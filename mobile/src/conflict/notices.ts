// Run 8 W6-I (K8-116 (8), MOB-09-R8-AC1, OfflineSync C1): an OFFICE-owned field changed on the server (the changes feed)
// takes the server value with a NOTICE on the phone - "Priority changed by the planner at HH:MM: <value>" - never a lost
// write and never a conflict. The technician's own entries are untouched (her ops replay as they are). The notice is kept
// in the local store (one per order and field, the newest), read by the order's detail screen, My day and the Sync screen.
import { officeNotice, ownerOf } from './ownership';
import type { LocalStore } from '../store/types';

export const OfficeNoticeCollection = 'office_notice';

export type OfficeNotice = { recordKey: string; number: string | null; field: string; value: string; at: string; text: string };

/** The office-owned fields the work order feed carries as plain words (the stored value's key -> the ownership field). */
const Watched: ReadonlyArray<{ key: string; field: string }> = [
  { key: 'priority', field: 'priority' },
  { key: 'title', field: 'title' },
  { key: 'location', field: 'location' },
];

function clock(iso: unknown): string {
  const d = new Date(typeof iso === 'string' ? iso : Date.now());
  const t = Number.isNaN(d.getTime()) ? new Date() : d;
  const p = (n: number) => String(n).padStart(2, '0');
  return `${p(t.getHours())}:${p(t.getMinutes())}`;
}

/**
 * Called by the feed apply with the stored value BEFORE and the value AFTER a work order row applied: each watched
 * office-owned field whose words changed records its notice. A first download (nothing stored) records none.
 */
export async function recordOfficeChangesAsync(store: LocalStore, id: string, before: unknown, after: unknown, updatedAt: unknown): Promise<number> {
  if (before === null || typeof before !== 'object' || after === null || typeof after !== 'object') return 0;
  const was = before as Record<string, unknown>;
  const now = after as Record<string, unknown>;
  let recorded = 0;
  for (const w of Watched) {
    if (ownerOf(w.field) !== 'office') continue;
    const from = was[w.key];
    const to = now[w.key];
    if (typeof from !== 'string' || typeof to !== 'string' || from === to || to.length === 0) continue;
    const at = clock(updatedAt);
    const notice: OfficeNotice = {
      recordKey: id, number: typeof now.number === 'string' ? now.number : null, field: w.field, value: to, at,
      text: officeNotice(w.field, to, at),
    };
    await store.put({ collection: OfficeNoticeCollection, id: `${id}:${w.field}`, value: notice, updatedAt: new Date().toISOString() });
    recorded++;
  }
  return recorded;
}

/** The notices kept on this device (one order's when `recordKey` is given), newest first, as their words. */
export async function officeNoticesAsync(store: LocalStore, recordKey?: string): Promise<string[]> {
  const rows = (await store.list(OfficeNoticeCollection))
    .filter(r => recordKey === undefined || (r.value as OfficeNotice | undefined)?.recordKey === recordKey)
    .sort((a, b) => b.updatedAt.localeCompare(a.updatedAt));
  return rows.map(r => {
    const n = r.value as OfficeNotice;
    return recordKey === undefined && n.number !== null ? `${n.number}: ${n.text}` : n.text;
  });
}
