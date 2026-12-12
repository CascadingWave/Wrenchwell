// Run 8 R2 device-side domain rules: MOB-08-R8 provisional labels (R8-19), MOB-10 late-entry prompt (R8-23),
// MOB-06 download-more and eviction (D27, R8-22), MOB-25-R8 debounced drafts (R8-26).
import type { LocalStore } from '../store/types';

/** R8-19: no 0/O or 1/I - a code read over a radio is never ambiguous. Device-local, never printable, never on a label. */
export const ProvisionalAlphabet = '23456789ABCDEFGHJKLMNPQRSTUVWXYZ';

export function provisionalCode(random: () => number): string {
  let code = '';
  for (let i = 0; i < 4; i++) code += ProvisionalAlphabet[Math.floor(random() * ProvisionalAlphabet.length)];
  return code;
}

/** MOB-08-R8-AC1: the human number comes from the server at apply; until then the draft wears its code. */
export function draftLabel(code: string): string {
  return `Draft ${code} (number assigned when sent)`;
}

/**
 * MOB-10 / R8-23: the app prompts for a late reason OFFLINE when occurred_at is older than the margin, so the server
 * never has to reject for a missing reason. Before the margin has downloaded, a 5-minute default asks MORE often,
 * never less (fail toward prompting; the server re-decides at apply either way).
 */
export function needsLateReason(occurredAtMs: number, deviceNowMs: number, marginMinutes?: number): boolean {
  const margin = marginMinutes ?? 5;
  return deviceNowMs - occurredAtMs > margin * 60_000;
}

/** MOB-06-AC3 (D27): add what FITS inside the admin limit and say so - never silently less, never over the limit. */
export function planDownloadMore(o: { usedMb: number; limitMb: number; mbPerDay: number; days: number }): { daysAdded: number; message?: string } {
  const freeMb = Math.max(0, o.limitMb - o.usedMb);
  const fits = o.mbPerDay <= 0 ? o.days : Math.floor(freeMb / o.mbPerDay);
  const daysAdded = Math.min(o.days, fits);
  return daysAdded < o.days ? { daysAdded, message: `Limit reached: ${daysAdded} of ${o.days} days added` } : { daysAdded };
}

/**
 * MOB-06-AC4 (D27): eviction touches ONLY cached downloads, least recently used first. The queue, the ledger and
 * unsent photos are never candidates - even when the cache alone cannot free enough.
 */
export function evictionPlan(items: { key: string; kind: 'cached' | 'queue' | 'ledger' | 'unsent_photo'; lastUsedMs: number; mb: number }[], needMb: number): string[] {
  const cached = items.filter(i => i.kind === 'cached').sort((a, b) => a.lastUsedMs - b.lastUsedMs);
  const plan: string[] = [];
  let freed = 0;
  for (const item of cached) {
    if (freed >= needMb) break;
    plan.push(item.key);
    freed += item.mb;
  }

  return plan;
}

/** MOB-25-R8 (R8-26): debounced draft persistence - a half-typed note survives a kill; three keystrokes write once. */
export function createDraftStore(o: { store: LocalStore; debounceMs?: number }): { set(key: string, value: unknown): void; get(key: string): Promise<unknown>; flush(): Promise<void> } {
  const debounceMs = o.debounceMs ?? 500;
  const pending = new Map<string, unknown>();
  let timer: ReturnType<typeof setTimeout> | undefined;

  async function writeAsync(): Promise<void> {
    timer = undefined;
    const batch = [...pending];
    pending.clear();
    for (const [key, value] of batch) {
      await o.store.put({ collection: 'draft', id: key, value, updatedAt: new Date().toISOString() });
    }
  }

  return {
    set(key, value) {
      pending.set(key, value);
      if (timer !== undefined) clearTimeout(timer);
      timer = setTimeout(() => void writeAsync(), debounceMs);
    },

    async get(key) {
      if (pending.has(key)) return pending.get(key);
      return (await o.store.get('draft', key))?.value;
    },

    async flush() {
      if (timer !== undefined) clearTimeout(timer);
      if (pending.size > 0) await writeAsync();
    },
  };
}
