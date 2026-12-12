// Run 12 R4 (SAF-58-AC1; S28: the existing pre-use screen, no new screen): the out-of-service banner of the pre-use check. The server refuses
// a pass on an out-of-service asset 409 asset_out_of_service with the text "OUT OF SERVICE: <reason>. This asset cannot be checked as
// passed until it is returned to service." and the asset read answers status, outOfServiceReason and outOfServiceSince. The words record
// what the server holds; they never decide the asset's status on the device (a failed check is still accepted, SAF-58-AC2).

/** The stable code of the refused pass (EquipmentR12Codes.AssetOutOfService). */
export const AssetOutOfServiceCode = 'asset_out_of_service';

export type OutOfService = { reason: string | null; since: string | null };

/** The banner from the asset read (GET /api/v1/assets/{id}); null while the asset is not out of service or the answer is not an asset. */
export function outOfServiceOfAsset(body: unknown): OutOfService | null {
  if (body === null || typeof body !== 'object') return null;
  const a = body as { status?: unknown; outOfServiceReason?: unknown; outOfServiceSince?: unknown };
  if (a.status !== 'out_of_service') return null;
  return {
    reason: typeof a.outOfServiceReason === 'string' && a.outOfServiceReason.length > 0 ? a.outOfServiceReason : null,
    since: typeof a.outOfServiceSince === 'string' && a.outOfServiceSince.length > 0 ? a.outOfServiceSince : null,
  };
}

/** The reason named in the server's refusal text ("OUT OF SERVICE: <reason>. This asset cannot ..."); null when the text names none. */
export function reasonOfRefusal(detail: string | null | undefined): string | null {
  if (typeof detail !== 'string') return null;
  const m = /^OUT OF SERVICE: (.+?)\. This asset cannot/.exec(detail);
  return m !== null && m[1].length > 0 ? m[1] : null;
}

/** "2027-03-08 06:10 CST": an instant in the site's zone with the zone named (the device zone when the site zone is not known). */
export function sinceText(iso: string, timeZone?: string | null): string {
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return iso;
  const zone = typeof timeZone === 'string' && timeZone.length > 0 ? timeZone : undefined;
  try {
    const parts = new Intl.DateTimeFormat('en-CA', {
      timeZone: zone, year: 'numeric', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', hourCycle: 'h23', timeZoneName: 'short',
    }).formatToParts(d);
    const get = (t: string) => parts.find(p => p.type === t)?.value ?? '';
    return `${get('year')}-${get('month')}-${get('day')} ${get('hour')}:${get('minute')} ${get('timeZoneName')}`.trim();
  } catch {
    return iso;
  }
}

export type OutOfServiceWords = { title: string; since: string | null; body: string };

/** The banner's words: "OUT OF SERVICE: <reason>", the since line (zone named) and what it means for this check. */
export function outOfServiceWords(o: OutOfService, timeZone?: string | null): OutOfServiceWords {
  return {
    title: `OUT OF SERVICE: ${o.reason ?? 'reason not recorded'}`,
    since: o.since !== null ? `Out of service since ${sinceText(o.since, timeZone)}.` : null,
    body: 'This check cannot be submitted as passed until the return to service is recorded. A failed item is still recorded.',
  };
}
