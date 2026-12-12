// Run 8 EVIDENCE ROUND W6-E2 (QA Engineer, K8-107) MOB-21-AC3 "the stored grant edited -> the SIGNATURE check fails and
// the app treats it as expired". JEST-ONLY: on the web target the keystore holding the grant is memory-only (K8-112 (3)),
// so a browser cannot reach the stored grant to edit it. These cases drive the REAL device path the lock uses
// (appLock.ts: offlineGrantPayloadAsync() -> grantState(...)) with a grant token "<payload>.<signature>":
//   (a) the AC's literal case - expiresAt alone moved +10 days - must read expired;
//   (b) iat AND exp moved +10 days together, the signature left as issued - must read expired (a signature check would
//       refuse it; the window rule alone cannot see it).
// Red-first: (b) is expected RED today (audit B: no device signature check). No production code is changed here.
import { grantState } from '../unlock';

const hour = 3600;
const iat = 1_800_000_000;
const b64url = (o: unknown) => Buffer.from(JSON.stringify(o)).toString('base64').replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
const payloadOf = (token: string) => JSON.parse(Buffer.from(token.split('.')[0].replace(/-/g, '+').replace(/_/g, '/'), 'base64').toString('utf8')) as { iat: number; exp: number };

const issued = `${b64url({ u: 'u1', d: 'd1', iat, exp: iat + 48 * hour })}.c2lnbmF0dXJlLWFzLWlzc3VlZA`;
const now = iat + 49 * hour; // the real grant has expired

describe('MOB-21-AC3: a tampered stored grant reads expired', () => {
  test('(a) expiresAt edited by +10 days (the AC literal) -> expired', () => {
    const sig = issued.split('.')[1];
    const p = payloadOf(issued);
    const tampered = `${b64url({ u: 'u1', d: 'd1', iat: p.iat, exp: p.exp + 10 * 24 * hour })}.${sig}`;
    expect(grantState(payloadOf(tampered), now, now, 48)).toBe('expired');
  });

  test('(b) iat and exp both edited by +10 days, signature unchanged -> expired (needs the signature check)', () => {
    const sig = issued.split('.')[1];
    const p = payloadOf(issued);
    const tampered = `${b64url({ u: 'u1', d: 'd1', iat: p.iat + 10 * 24 * hour, exp: p.exp + 10 * 24 * hour })}.${sig}`;
    expect(grantState(payloadOf(tampered), now, now, 48)).toBe('expired');
  });
});
