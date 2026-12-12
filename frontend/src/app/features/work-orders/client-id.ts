/**
 * Client operation ids for work order creates (spec 2.5, offline-ready design P8/DR1; MOB-08 create-id behaviour). A
 * create attempt gets one UUIDv7, sent as the body id and as the X-Client-Operation-Id header, so a retry of the same
 * attempt (a lost answer) is answered with the original record instead of a second one. Local to work orders on purpose:
 * this is not an app-wide interceptor.
 */
export const CLIENT_OPERATION_HEADER = 'X-Client-Operation-Id';

/** A version 7 UUID: 48-bit Unix milliseconds, version 7, RFC 4122 variant, the rest random (crypto). */
export function uuidv7(now: number = Date.now(), random: (bytes: Uint8Array<ArrayBuffer>) => Uint8Array<ArrayBuffer> = (b) => { crypto.getRandomValues(b); return b; }): string {
  const bytes = random(new Uint8Array(16));
  const ts = Math.max(0, Math.floor(now)).toString(16).padStart(12, '0').slice(-12);
  for (let i = 0; i < 6; i++) bytes[i] = parseInt(ts.slice(i * 2, i * 2 + 2), 16);
  bytes[6] = (bytes[6] & 0x0f) | 0x70;
  bytes[8] = (bytes[8] & 0x3f) | 0x80;
  const hex = [...bytes].map((b) => b.toString(16).padStart(2, '0')).join('');
  return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}

/** True for the canonical text form of a version 7 UUID. */
export function isUuidV7(id: string): boolean {
  return /^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/.test(id);
}

/**
 * One create attempt's id: the same id until the attempt is finished or its payload changes (then a new attempt starts),
 * so a retry after a lost answer reuses it and an edited form never collides with the earlier payload (422 client_id_conflict).
 */
export class CreateAttempt {
  private id: string | null = null;

  /** The id of the current attempt, made on first use. */
  current(): string {
    return (this.id ??= uuidv7());
  }

  /** The entries changed or the attempt ended: the next create is a new attempt with a new id. */
  reset(): void {
    this.id = null;
  }

  /** Headers of a create call of this attempt. */
  headers(): Record<string, string> {
    return { [CLIENT_OPERATION_HEADER]: this.current() };
  }
}

/** The answer header of a replayed create (the stored answer of the first call with this client id; nothing new written). */
export const REPLAYED_HEADER = 'Idempotent-Replayed';

/**
 * MOB-08: a create failure after which the order may already exist on the server, so the same call (same body id and
 * X-Client-Operation-Id) is offered again as Retry: no answer at all (status 0: network lost, timed out, aborted) or a
 * server failure (5xx). A 4xx is a definite answer and is shown as such.
 */
export function isRetryableFailure(x: { status: number } | null | undefined): boolean {
  return !!x && (x.status === 0 || x.status >= 500);
}
