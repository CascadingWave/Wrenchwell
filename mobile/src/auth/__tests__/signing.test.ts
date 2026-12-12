// Run 8 R3a MOB-18 offline signatures on the device (QA Engineer, tests first, RED until src/auth/signing exists).
// Contract P6 in src/testing/r3Contract.ts. G9: queuing a credential would store a secret - the queued op carries a
// deviceAttestation, NEVER a PIN or password value. Server acceptance is WOM-51-R8 (backend R3aSignatureTests).
// Red reason today: "not implemented: ../signing arrives in R3 (MOB-18)".
import { load, type SigningModule } from '../../testing/r3Contract';

const S = () => load<SigningModule>('../auth/signing', 'MOB-18');

describe('MOB-18-AC1 the attestation and the queued op', () => {
  const verifiedAtMs = Date.parse('2026-11-12T07:40:00Z');

  test('buildDeviceAttestation carries method device_pin, the device id and the verification time as ISO', () => {
    expect(S().buildDeviceAttestation({ deviceId: 'dev-1', verifiedAtMs })).toEqual({
      method: 'device_pin',
      deviceId: 'dev-1',
      verifiedAt: '2026-11-12T07:40:00.000Z',
    });
  });

  test('the signature op holds signer, occurred-at, meaning and the attestation - and NO PIN, password or credential value', () => {
    const attestation = S().buildDeviceAttestation({ deviceId: 'dev-1', verifiedAtMs });
    const op = S().buildSignatureOp({
      workOrderId: 'wo-1', subjectType: 'work_order_step', subjectId: 'step-1', meaning: 'Completed',
      signer: 'u-1', occurredAt: '2026-11-12T07:40:00.000Z', attestation,
    });
    expect(op.kind).toBe('signature'); // D13 vocabulary
    const body = op.body as Record<string, unknown>;
    expect(body.meaning).toBe('Completed');
    expect(op.occurredAt).toBe('2026-11-12T07:40:00.000Z');
    expect(body.deviceAttestation).toEqual(attestation);

    // G9, Priya lens: serialise the WHOLE op - no credential-shaped key and no secret value anywhere.
    // ("device_pin" itself is fine; a bare "pin"/"password"/"credential"/"secondFactor" KEY is not.)
    const json = JSON.stringify(op);
    expect(json).not.toMatch(/"pin"\s*:/i);
    expect(json).not.toMatch(/password/i);
    expect(json).not.toMatch(/"credential"\s*:/i);
    expect(json).not.toMatch(/secondFactor/i);
  });
});

describe('MOB-18-AC2/AC3 the signing gate', () => {
  test('simple level, offline, this user verified locally: sign', () => {
    expect(S().signingGate({ part11: false, online: false, workstation: false, sameUserVerified: true })).toBe('sign');
  });

  test('AC3 (negative): Part 11 style offline is refused - needs a connection, no op is created', () => {
    expect(S().signingGate({ part11: true, online: false, workstation: false, sameUserVerified: true })).toBe('needs_connection');
  });

  test('Part 11 style online proceeds to the (online) signing path', () => {
    expect(S().signingGate({ part11: true, online: true, workstation: false, sameUserVerified: true })).toBe('sign');
  });

  test('AC2: workstation mode re-authenticates EVERY signature with that user\'s own factor - a phone unlock does not count', () => {
    // sameUserVerified=false covers both "nothing entered" and "only the platform biometric/phone unlock passed"
    expect(S().signingGate({ part11: false, online: false, workstation: true, sameUserVerified: false })).toBe('reauth_required');
    expect(S().signingGate({ part11: false, online: true, workstation: true, sameUserVerified: false })).toBe('reauth_required');
    expect(S().signingGate({ part11: false, online: false, workstation: true, sameUserVerified: true })).toBe('sign');
  });
});
