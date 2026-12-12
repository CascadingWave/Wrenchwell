// Run 12 R2c SAF-52 (QA Engineer, tests first, RED until the gate reads the new permit fields): the device permit gate offline
// (Functional Spec Safety R2 sections 6 and 9; Addendum S17 (m), S28; forks F510, F534; D25). The Run 8 MOB-05 tests in permits.test.ts
// are unchanged and keep passing (the three-argument call without `online` keeps the Run 8 rule).
//
// Contract pinned here (QA; the Developer rules on any name at Gate 4 and updates src/testing/r3Contract.ts P1 to match):
// G1. permitStartGate(permit, nowMs, cachedAtMs, online) where permit is the cached feed permit
//     {number, validTo, status, templateCode, hardStop, offlineAllowed, offlineStalenessMinutes, syncedAt} (camelCase of the server's
//     Mobile.Contracts SyncPermit) or null. Answers {allowed:true} | {allowed:true, warning, reasonRequired:true} | {allowed:false, message}.
// G2. A start needs status "current" (when given) and validTo beyond now, online or offline.
// G3. Offline, a hard-stop permit (hardStop true) starts only when offlineAllowed is true and now - cachedAt <= offlineStalenessMinutes:
//     - offlineAllowed false: "This permit needs a connection to start (hard stop). Cached as of <time>" (SAF-52-AC1);
//     - older than the limit: "Permit list is older than the <n> minute limit: connect to check (as of <time>)" (SAF-52-AC2).
// G4. Offline, an internal permit (hardStop false) is never blocked by the offline rules: allowed with a warning and reasonRequired true (the
//     typed reason is sent as offlineReason on the start op); an expired or not-current internal permit is still refused by G2.
// G5. closeoutGate never blocks (D25), whatever the permit.
// Times: the entries' Plant 1 day 2027-06-08 in America/Chicago (CDT, UTC-5): synced 07:00 = 12:00Z, valid to 15:00 = 20:00Z.
import * as fs from 'fs';
import * as path from 'path';
import { load, type PermitsModule } from '../../testing/r3Contract';

type CachedPermit = {
  number?: string;
  validTo: string;
  status?: string;
  templateCode?: string;
  hardStop?: boolean;
  offlineAllowed?: boolean;
  offlineStalenessMinutes?: number | null;
  syncedAt?: string;
};
type GateResult = { allowed: true; warning?: string; reasonRequired?: boolean } | { allowed: false; message: string };
type R12Permits = {
  permitStartGate(permit: CachedPermit | null, nowMs: number, cachedAtMs: number, online?: boolean): GateResult;
  closeoutGate(permit?: CachedPermit | null, nowMs?: number): { allowed: true };
};

const P = () => load<PermitsModule>('../domain/permits', 'MOB-05') as unknown as R12Permits;

const synced = Date.parse('2027-06-08T12:00:00Z'); // 07:00 CDT
const at = (hhmmCdt: string) => Date.parse(`2027-06-08T${hhmmCdt}:00-05:00`);

const cse: CachedPermit = {
  number: 'P-0050', validTo: '2027-06-08T20:00:00Z', status: 'current', templateCode: 'cse_entry', hardStop: true, offlineAllowed: false,
  offlineStalenessMinutes: null, syncedAt: '2027-06-08T12:00:00Z',
};
const cseOffline120: CachedPermit = { ...cse, offlineAllowed: true, offlineStalenessMinutes: 120 };
const internal: CachedPermit = {
  number: 'P-0055', validTo: '2027-06-08T20:00:00Z', status: 'current', templateCode: 'hot_work_internal', hardStop: false, offlineAllowed: false,
  offlineStalenessMinutes: null, syncedAt: '2027-06-08T12:00:00Z',
};

function blocked(r: GateResult): string {
  expect(r.allowed).toBe(false);
  return r.allowed ? '' : r.message;
}

describe('SAF-52 G2 current and unexpired', () => {
  test('online: a current permit valid beyond now passes with no warning', () => {
    expect(P().permitStartGate(cse, at('09:00'), synced, true)).toEqual({ allowed: true });
  });

  test('online: a cancelled permit (status not current) is refused even with validTo ahead', () => {
    blocked(P().permitStartGate({ ...cse, status: 'cancelled' }, at('09:00'), synced, true));
  });

  test('offline: an expired cached permit is refused even when offline starts are allowed and the cache is fresh', () => {
    blocked(P().permitStartGate({ ...cseOffline120, validTo: '2027-06-08T13:00:00Z' }, at('08:30'), synced, false));
  });

  test('offline: an expired-status permit (past end, not cancelled) is refused', () => {
    blocked(P().permitStartGate({ ...cseOffline120, status: 'expired' }, at('08:30'), synced, false));
  });
});

describe('SAF-52-AC1 hard stop without offline allowance blocks an offline start', () => {
  test('cse_entry v1 (hard stop, offlineAllowed false), synced 07:00, offline at 09:00: blocked with the exact wording and the cache time', () => {
    const m = blocked(P().permitStartGate(cse, at('09:00'), synced, false));
    expect(m).toMatch(/^This permit needs a connection to start \(hard stop\)\. Cached as of \S/);
  });

  test('the same permit fresh (synced one minute ago) is still blocked offline: the allowance, not the age, decides', () => {
    const m = blocked(P().permitStartGate(cse, at('07:01'), synced, false));
    expect(m).toMatch(/^This permit needs a connection to start \(hard stop\)/);
  });

  test('a closeout queued later is not blocked (D25)', () => {
    expect(P().closeoutGate(cse, at('09:00'))).toEqual({ allowed: true });
  });
});

describe('SAF-52-AC2 offline allowed within the staleness limit', () => {
  test('limit 120 minutes, synced 07:00: a start at 08:30 is allowed (90 minutes)', () => {
    const r = P().permitStartGate(cseOffline120, at('08:30'), synced, false);
    expect(r.allowed).toBe(true);
  });

  test('boundary: exactly 120 minutes (09:00) is allowed', () => {
    expect(P().permitStartGate(cseOffline120, at('09:00'), synced, false).allowed).toBe(true);
  });

  test('09:30 (150 minutes) is blocked with the limit and the as-of time', () => {
    const m = blocked(P().permitStartGate(cseOffline120, at('09:30'), synced, false));
    expect(m).toMatch(/^Permit list is older than the 120 minute limit: connect to check \(as of \S.*\)$/);
  });

  test('one minute past the limit (09:01) is blocked', () => {
    blocked(P().permitStartGate(cseOffline120, at('09:01'), synced, false));
  });

  test('offline allowed without a staleness limit (data error) never passes as unlimited: blocked', () => {
    blocked(P().permitStartGate({ ...cseOffline120, offlineStalenessMinutes: null }, at('07:30'), synced, false));
  });
});

describe('SAF-52 G4 internal (warn) mode offline warns and takes a reason', () => {
  test('hot_work_internal offline: allowed with a warning and a required reason', () => {
    const r = P().permitStartGate(internal, at('09:00'), synced, false);
    expect(r.allowed).toBe(true);
    if (!r.allowed) return;
    expect(typeof r.warning).toBe('string');
    expect((r.warning ?? '').trim().length).toBeGreaterThan(0);
    expect(r.reasonRequired).toBe(true);
  });

  test('internal and a stale cache (hours old): still never a block, warned with a reason', () => {
    const r = P().permitStartGate(internal, at('14:00'), synced, false);
    expect(r.allowed).toBe(true);
    if (r.allowed) expect(r.reasonRequired).toBe(true);
  });

  test('internal online: allowed with no reason asked', () => {
    const r = P().permitStartGate(internal, at('09:00'), synced, true);
    expect(r).toEqual({ allowed: true });
  });

  test('internal but expired: refused (validity is not the offline rule)', () => {
    blocked(P().permitStartGate({ ...internal, validTo: '2027-06-08T13:00:00Z' }, at('09:00'), synced, false));
  });
});

describe('SAF-52 G5 close never gated', () => {
  test('closeoutGate answers allowed for a cancelled, an expired, a hard-stop stale and a missing permit', () => {
    expect(P().closeoutGate({ ...cse, status: 'cancelled' }, at('16:00'))).toEqual({ allowed: true });
    expect(P().closeoutGate({ ...cse, validTo: '2027-06-08T13:00:00Z' }, at('16:00'))).toEqual({ allowed: true });
    expect(P().closeoutGate(cseOffline120, at('16:00'))).toEqual({ allowed: true });
    expect(P().closeoutGate(null, at('16:00'))).toEqual({ allowed: true });
  });
});

describe('SAF-52 contract: the feed permit fields the gate reads', () => {
  const repoRoot = path.resolve(__dirname, '..', '..', '..', '..');
  const contracts = path.join(repoRoot, 'backend', 'src', 'Wrenchwell.Modules.Mobile.Contracts', 'MobileSyncContracts.cs');

  test('the server SyncPermit declares every field the device gate reads (camelCase on the wire)', () => {
    const text = fs.readFileSync(contracts, 'utf8');
    const start = text.indexOf('public sealed record SyncPermit(');
    expect(start).toBeGreaterThan(-1);
    const body = text.slice(start, text.indexOf('\n}', start));
    for (const member of ['Status', 'TemplateCode', 'HardStop', 'OfflineAllowed', 'OfflineStalenessMinutes', 'SyncedAt']) {
      expect(body).toMatch(new RegExp(`\\b${member}\\b`));
    }
    // the order detail carries the closure's permits (own, asset and location permits of the order's assets, F534)
    expect(text).toMatch(/IReadOnlyList<SyncPermit>\s+Permits\b/);
  });

  test('a feed permit exactly as the server serializes it drives the gate: offline allowed 120, synced 07:00, start 08:30 passes, 09:30 refused', () => {
    const wire = JSON.parse(JSON.stringify({
      number: 'P-0050', validTo: '2027-06-08T20:00:00+00:00', id: '0190d7a2-0000-7000-8000-000000000050', status: 'current', templateCode: 'cse_entry',
      hardStop: true, offlineAllowed: true, offlineStalenessMinutes: 120, syncedAt: '2027-06-08T12:00:00+00:00', subjectKind: 'work_order',
    })) as CachedPermit;
    const cachedAt = Date.parse(wire.syncedAt!);
    expect(P().permitStartGate(wire, at('08:30'), cachedAt, false).allowed).toBe(true);
    blocked(P().permitStartGate(wire, at('09:30'), cachedAt, false));
  });
});
