// Run 8 R4b MR8-15 / K8-54(a) / K8-60 (r4Contract Q5): the quarantine intake client. Held ops leave the device as
// QuarantineEnvelope rows (MobileSyncContracts.cs: opId, kind, method, path, body, occurredAt, clientTime - nothing
// else) through the device-secret client, at most 20 per call (MobileQuarantineService DefaultPerMinute), and the
// answer names which ops the server TOOK - an op the server did not take is reported failed, never assumed sent.
import type { QueueOp } from '../store/types';
import type { IntakeOutcome } from '../queue';
import { deviceSecretSendAsync } from './secretClient';
import { log } from '../diag/log';

export type QuarantineEnvelope = {
  opId: string; kind: string; method: string; path: string; body: unknown; occurredAt: string; clientTime: string;
  /** K8-66 S4: the op's AUTHOR - the partition's user id; the server records it only if that user held a session here. */
  userId?: string;
  /** W6-I (K8-116 (3), MR8-19-AC3): the server's status at apply - 403 makes the held reason "forbidden". */
  applyStatus?: number;
};

/** The server's per-call ceiling (MobileQuarantineService DefaultPerMinute). */
export const IntakeBatchSize = 20;

export function quarantineEnvelope(op: QueueOp, author?: string, applyStatus?: number): QuarantineEnvelope {
  const envelope: QuarantineEnvelope = {
    opId: op.opId, kind: op.kind, method: op.method, path: op.path, body: op.body,
    occurredAt: op.occurredAt, clientTime: op.clientTime,
  };
  if (typeof author === 'string' && author.length > 0) envelope.userId = author;
  if (applyStatus === 403) envelope.applyStatus = 403;
  return envelope;
}

export async function sendToIntakeAsync(ops: QueueOp[], o?: { userId?: string; applyStatus?: number }): Promise<IntakeOutcome> {
  const sent: string[] = [];
  const failed: string[] = [];
  for (let at = 0; at < ops.length; at += IntakeBatchSize) {
    const batch = ops.slice(at, at + IntakeBatchSize);
    const ids = batch.map(op => op.opId);
    let ok = false;
    try {
      const res = await deviceSecretSendAsync('POST', '/api/v1/mobile/sync/quarantine', { items: batch.map(op => quarantineEnvelope(op, o?.userId, o?.applyStatus)) });
      ok = res.kind === 'ok';
      if (!ok) log('device.intake_refused', { status: res.kind === 'problem' ? res.status : 0 });
    } catch {
      ok = false;
    }

    if (ok) {
      sent.push(...ids);
      continue;
    }

    // a refusal (429, 401) or no network: this batch AND the rest stay on the device for a later try
    failed.push(...ops.slice(at).map(op => op.opId));
    break;
  }

  return { sent, failed };
}
