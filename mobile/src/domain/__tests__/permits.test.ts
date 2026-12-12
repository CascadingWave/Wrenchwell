// Run 8 R3a MOB-05 permit gate (QA Engineer, tests first, RED until src/domain/permits exists). Contract P1 in
// src/testing/r3Contract.ts. D25: starting permit-required work offline needs a cached permit valid beyond now;
// closing finished work is NEVER blocked (the server flags permit_expired_offline at apply - not this module).
// Red reason today: "not implemented: ../permits arrives in R3 (MOB-05)".
import { load, type PermitsModule } from '../../testing/r3Contract';

const P = () => load<PermitsModule>('../domain/permits', 'MOB-05');

const cachedAt = Date.parse('2026-11-12T07:12:00Z');
const expired = { validTo: '2026-11-12T09:00:00.000Z' };
const now = Date.parse('2026-11-12T10:30:00Z');

describe('MOB-05-AC1 start blocked on an expired cached permit', () => {
  test('a permit expired before now answers a hard stop with the exact wording and the as-of time', () => {
    const r = P().permitStartGate(expired, now, cachedAt);
    expect(r.allowed).toBe(false);
    if (r.allowed) return;
    expect(r.message).toMatch(/^Permit expired or missing: connect to check/);
    expect(r.message).toMatch(/as of \S/); // the cached-at time is stated; its exact format is the Developer's
  });

  test('a missing permit (nothing cached) is the same hard stop, never a silent pass', () => {
    const r = P().permitStartGate(null, now, cachedAt);
    expect(r.allowed).toBe(false);
    if (r.allowed) return;
    expect(r.message).toMatch(/^Permit expired or missing: connect to check/);
  });

  test('a cached permit valid beyond now allows the start', () => {
    expect(P().permitStartGate({ validTo: '2026-11-12T18:00:00.000Z' }, now, cachedAt)).toEqual({ allowed: true });
  });

  test('boundary: a permit expiring exactly now does not allow the start (valid BEYOND now)', () => {
    const r = P().permitStartGate({ validTo: new Date(now).toISOString() }, now, cachedAt);
    expect(r.allowed).toBe(false);
  });
});

describe('MOB-05-AC2 close never blocked', () => {
  test('closeoutGate allows with an expired permit, a missing permit and a valid one', () => {
    expect(P().closeoutGate(expired, now)).toEqual({ allowed: true });
    expect(P().closeoutGate(null, now)).toEqual({ allowed: true });
    expect(P().closeoutGate({ validTo: '2026-11-12T18:00:00.000Z' }, now)).toEqual({ allowed: true });
    expect(P().closeoutGate()).toEqual({ allowed: true });
  });
});
