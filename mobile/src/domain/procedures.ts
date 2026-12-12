// Run 12 R1e (S28, SAF-22): the native procedure view of a lockout/tagout item of the downloaded safety panel. The change feed carries,
// for an item that names a procedure, revisionNo, effectiveDate, newerRevisionApproved and syncedAt (absent fields are left out of the
// feed, F624). The words are the product's: it shows what is recorded and when it was last synced; it never says the procedure is
// correct or current beyond what the server reported at that sync.

export type ProcedureFeedItem = {
  id: string;
  kind?: string;
  text: string;
  documentId?: string;
  revisionNo?: number;
  effectiveDate?: string;
  newerRevisionApproved?: boolean;
  syncedAt?: string;
};

export type ProcedureLines = { title: string; revision: string; synced: string | null; newer: string | null };

/** "2026-11-12 09:05" in the phone's own time (the time it last synced), or the raw value when it is not a date. */
export function syncedText(iso: string): string {
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return iso;
  const p = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())} ${p(d.getHours())}:${p(d.getMinutes())}`;
}

/** The lines of a procedure's lockout item, or null for an item that names no procedure revision. */
export function procedureLines(item: ProcedureFeedItem): ProcedureLines | null {
  if (item.kind !== 'loto' || typeof item.revisionNo !== 'number') return null;
  const effective = typeof item.effectiveDate === 'string' && item.effectiveDate.length > 0 ? `effective ${item.effectiveDate}` : 'not approved yet';
  return {
    title: item.text,
    revision: `Revision ${item.revisionNo}, ${effective}`,
    synced: typeof item.syncedAt === 'string' ? `Last synced ${syncedText(item.syncedAt)}` : null,
    newer: item.newerRevisionApproved === true
      ? 'A newer revision has been approved since this one. Connect and sync, and check with your supervisor before you start.'
      : null,
  };
}
