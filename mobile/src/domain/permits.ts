// Run 8 R3a MOB-05 (D25, R8-31): the permit gate on the device. STARTING permit-required work offline is allowed
// only while the cached permit is valid beyond now - otherwise a hard stop with the as-of time. CLOSING finished
// work is NEVER blocked here or anywhere on the device: the server re-validates at apply and FLAGS
// permit_expired_offline (a flag, never a discard - Walter's line: flagged at sync, not hidden).
//
// Run 12 R2c SAF-52 (Addendum S17 (m), S28; forks F510, F534; D25): the cached feed permit carries the server's
// SyncPermit fields (status, templateCode, hardStop, offlineAllowed, offlineStalenessMinutes, syncedAt). With the
// fourth argument `online` the gate also judges an OFFLINE start (online false):
//   - a start needs status "current" (when given) and validTo beyond now, online or offline (G2);
//   - offline, a hard-stop permit starts only when offlineAllowed is true and the cache is no older than
//     offlineStalenessMinutes (a missing limit never counts as unlimited) (G3);
//   - offline, an internal (warn) permit is never blocked by the offline rules: allowed with a warning and a reason
//     the technician types (sent as offlineReason on the start) (G4).
// The three-argument call (online not given) keeps the Run 8 rule. closeoutGate never blocks (G5, D25).

/** The cached permit as the feed carries it (camelCase of Mobile.Contracts SyncPermit); only validTo is required (Run 8). */
export type CachedPermit = {
  number?: string | null;
  validTo: string;
  id?: string | null;
  status?: string | null;
  templateCode?: string | null;
  hardStop?: boolean | null;
  offlineAllowed?: boolean | null;
  offlineStalenessMinutes?: number | null;
  syncedAt?: string | null;
  subjectKind?: string | null;
};

export type PermitGateResult =
  | { allowed: true; warning?: string; reasonRequired?: boolean }
  | { allowed: false; message: string };

const MinuteMs = 60_000;

function asOfText(cachedAtMs: number): string {
  return Number.isFinite(cachedAtMs) ? new Date(cachedAtMs).toISOString() : 'unknown';
}

export function permitStartGate(permit: CachedPermit | null, nowMs: number, cachedAtMs: number, online?: boolean): PermitGateResult {
  const asOf = `as of ${asOfText(cachedAtMs)}`;
  if (permit === null) {
    return { allowed: false, message: `Permit expired or missing: connect to check (${asOf})` };
  }

  // G2: current (when the status is known) and valid beyond now, online or offline
  const validTo = Date.parse(permit.validTo);
  if (!Number.isFinite(validTo) || validTo <= nowMs) {
    return { allowed: false, message: `Permit expired or missing: connect to check (${asOf})` };
  }

  if (typeof permit.status === 'string' && permit.status !== 'current') {
    return { allowed: false, message: `Permit is ${permit.status}: connect to check (${asOf})` };
  }

  // Run 8 rule (three-argument call) and an online start: validity is the whole check
  if (online === undefined || online) return { allowed: true };

  if (permit.hardStop === false) {
    // G4: internal (warn) mode never blocks offline; the technician says why they start without a check
    return {
      allowed: true,
      warning: `Starting offline on a cached permit (${asOf}): the permit is checked when you reconnect.`,
      reasonRequired: true,
    };
  }

  // G3: a hard stop (or an unknown mode, treated as a hard stop) needs the template's offline allowance and a fresh cache
  if (permit.offlineAllowed !== true) {
    return { allowed: false, message: `This permit needs a connection to start (hard stop). Cached as of ${asOfText(cachedAtMs)}` };
  }

  const limit = permit.offlineStalenessMinutes;
  if (typeof limit !== 'number' || !Number.isFinite(limit) || limit < 1) {
    return { allowed: false, message: `This permit needs a connection to start (hard stop). Cached as of ${asOfText(cachedAtMs)}` };
  }

  if (!Number.isFinite(cachedAtMs) || nowMs - cachedAtMs > limit * MinuteMs) {
    return { allowed: false, message: `Permit list is older than the ${limit} minute limit: connect to check (${asOf})` };
  }

  return { allowed: true };
}

/** D25: a finished job always closes; the expiry question belongs to the server's flag, never to a blocked tech. */
export function closeoutGate(_permit?: CachedPermit | null, _nowMs?: number): { allowed: true } {
  return { allowed: true };
}
