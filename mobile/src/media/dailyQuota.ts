// Run 8 WIRING ROUND W3b (MOB-11-AC5, K8-35, R8-35, D29; K8-92 (5)): the daily photo upload quota is the DEVICE's own
// accounting. Confirmed uploads are counted per device-LOCAL calendar day and persisted in the partition's store (an app
// restart the same day still knows the total). At the quota a new upload is PAUSED - the upload queue starts nothing new
// and discards nothing - and the next local day it goes under its SAME clientFileId. The quota number is the served
// upload_quota_mb_per_day (GET /api/v1/mobile/config uploadQuotaMbPerDay), 500 MB when none is served.
import type { LocalStore } from '../store/types';

export const DefaultQuotaMb = 500;
export const PausedMessage = 'Photo upload paused: daily limit';
const MiB = 1_048_576;
const Collection = 'photo_quota';
const DayDoc = 'day';

export type DailyQuota = {
  loadAsync(): Promise<void>;
  check(): 'ok' | 'paused';
  message(): string | null;
  usedTodayBytes(): number;
  recordAsync(bytes: number): Promise<void>;
  metered<P extends { bytes: number }, R extends { kind: string }>(send: (p: P) => Promise<R>): (p: P) => Promise<R>;
};

/** The device-local calendar day of `ms` (K8-92 (5)). */
export function localDayKey(ms: number): string {
  const d = new Date(ms);
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
}

export function createDailyQuota(o: { store: LocalStore; quotaMb: () => number; now?: () => number }): DailyQuota {
  const now = o.now ?? (() => Date.now());
  let day = localDayKey(now());
  let used = 0;
  let writing: Promise<void> = Promise.resolve();

  function today(): number {
    const key = localDayKey(now());
    if (key !== day) { day = key; used = 0; } // a new local day starts at zero
    return used;
  }

  function limitBytes(): number {
    const mb = o.quotaMb();
    return (Number.isFinite(mb) && mb > 0 ? mb : DefaultQuotaMb) * MiB;
  }

  const quota: DailyQuota = {
    async loadAsync() {
      const rec = await o.store.get(Collection, DayDoc);
      const v = rec?.value as { day?: unknown; bytes?: unknown } | undefined;
      const key = localDayKey(now());
      day = key;
      used = v !== undefined && v.day === key && typeof v.bytes === 'number' && v.bytes > 0 ? v.bytes : 0;
    },

    check() {
      return today() >= limitBytes() ? 'paused' : 'ok';
    },

    message() {
      return quota.check() === 'paused' ? PausedMessage : null;
    },

    usedTodayBytes() {
      return today();
    },

    recordAsync(bytes) {
      const n = Number.isFinite(bytes) && bytes > 0 ? Math.floor(bytes) : 0;
      // writes run one after another and each re-reads the store, so two instances of one partition never lose a count
      const next = writing.then(async () => {
        const key = localDayKey(now());
        const rec = await o.store.get(Collection, DayDoc);
        const v = rec?.value as { day?: unknown; bytes?: unknown } | undefined;
        const stored = v !== undefined && v.day === key && typeof v.bytes === 'number' ? v.bytes : 0;
        const total = Math.max(stored, key === day ? used : 0) + n;
        day = key;
        used = total;
        await o.store.put({ collection: Collection, id: DayDoc, value: { day: key, bytes: total }, updatedAt: new Date(now()).toISOString() });
      });
      writing = next.catch(() => undefined);
      return next;
    },

    metered(send) {
      return async p => {
        const result = await send(p);
        if (result.kind === 'ok') await quota.recordAsync(p.bytes);
        return result;
      };
    },
  };

  return quota;
}
