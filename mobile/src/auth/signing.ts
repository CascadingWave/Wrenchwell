// Run 8 R3a MOB-18 (G9, R8-33): offline signing on the device. The queued op carries a device ATTESTATION - who
// verified, on which install, when - and NEVER a PIN, password or credential value (queuing a credential would
// store a secret). Part 11 style signing stays online ("Needs a connection to sign", no op); on a shared device
// EVERY signature re-authenticates THAT user with their own PIN or password - a platform biometric or phone unlock
// is the DEVICE's identity, never the signer's. The server re-checks everything at apply (WOM-51-R8).
import type { NewOp } from '../testing/r2Contract';

export type DeviceAttestation = { method: 'device_pin'; deviceId: string; verifiedAt: string };

export function buildDeviceAttestation(o: { deviceId: string; verifiedAtMs: number }): DeviceAttestation {
  return { method: 'device_pin', deviceId: o.deviceId, verifiedAt: new Date(o.verifiedAtMs).toISOString() };
}

export function buildSignatureOp(o: {
  workOrderId: string; subjectType: string; subjectId: string; meaning: string; signer: string;
  occurredAt: string; attestation: DeviceAttestation; lateReason?: string;
}): NewOp {
  const opId = uuidV7();
  return {
    opId,
    userId: o.signer,
    deviceId: o.attestation.deviceId,
    recordKey: o.workOrderId,
    kind: 'signature',
    method: 'POST',
    path: '/api/v1/signatures',
    // the whole replayable body: subject (a STEP, A1), meaning, time, the late reason (an offline signature is
    // always late at sync, finding 4) and the attestation - no credential field EXISTS here (G9)
    body: {
      id: opId,
      subjectType: o.subjectType,
      subjectId: o.subjectId,
      meaning: o.meaning,
      occurredAt: o.occurredAt,
      lateReason: o.lateReason,
      deviceAttestation: o.attestation,
    },
    occurredAt: o.occurredAt,
    clientTime: new Date().toISOString(),
  };
}

/**
 * MOB-18 AC2/AC3: when signing may proceed. Part 11 offline = needs a connection (nothing queued); workstation mode
 * without THIS user's own fresh verification = re-authenticate (phone unlock never counts there).
 */
export function signingGate(o: { part11: boolean; online: boolean; workstation: boolean; sameUserVerified: boolean }):
  'sign' | 'needs_connection' | 'reauth_required' {
  if (o.part11 && !o.online) return 'needs_connection';
  if (o.workstation && !o.sameUserVerified) return 'reauth_required';
  return 'sign';
}

/** UUIDv7 kept local so this module stays import-light (same convention as session.ts). */
function uuidV7(): string {
  const now = Date.now();
  const bytes = new Uint8Array(16);
  crypto.getRandomValues(bytes);
  bytes[0] = (now / 2 ** 40) & 0xff;
  bytes[1] = (now / 2 ** 32) & 0xff;
  bytes[2] = (now / 2 ** 24) & 0xff;
  bytes[3] = (now / 2 ** 16) & 0xff;
  bytes[4] = (now / 2 ** 8) & 0xff;
  bytes[5] = now & 0xff;
  bytes[6] = (bytes[6] & 0x0f) | 0x70;
  bytes[8] = (bytes[8] & 0x3f) | 0x80;
  const hex = [...bytes].map(b => b.toString(16).padStart(2, '0')).join('');
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}
