// Run 8 R2 MOB-19 / MOB-21 (MS2, R8-24, R8-25, D4, D5): the app lock, the PIN and the offline grant. The PIN gates
// the APP, never the store key (D5): no count of failures ever wipes anything - the fifth failure requires an ONLINE
// sign-in and the queue stays intact. Only a salted verifier is stored, never the PIN.
import { log } from '../diag/log';

const TrivialPins = new Set(['123456', '654321', '000000', '111111', '222222', '333333', '444444', '555555', '666666', '777777', '888888', '999999', '012345', '123123']);

export function validatePin(pin: string): { ok: true } | { ok: false; reason: string } {
  if (!/^\d{6,}$/.test(pin)) return { ok: false, reason: 'Use at least 6 digits.' };
  if (TrivialPins.has(pin) || /^(\d)\1+$/.test(pin)) return { ok: false, reason: 'That PIN is too easy to guess. Pick another.' };
  if (isSequential(pin)) return { ok: false, reason: 'A run of digits is too easy to guess. Pick another.' };
  return { ok: true };
}

function isSequential(pin: string): boolean {
  let up = true;
  let down = true;
  for (let i = 1; i < pin.length; i++) {
    const d = pin.charCodeAt(i) - pin.charCodeAt(i - 1);
    if (d !== 1) up = false;
    if (d !== -1) down = false;
  }

  return up || down;
}

/** PBKDF2-SHA-256 over a per-install random salt; the verifier string is "pbkdf2$iters$salt$hash". */
export async function makeVerifier(pin: string): Promise<string> {
  const salt = new Uint8Array(16);
  crypto.getRandomValues(salt);
  const hash = await deriveAsync(pin, salt, Iterations);
  return `pbkdf2$${Iterations}$${hex(salt)}$${hex(hash)}`;
}

export async function verifyPin(pin: string, verifier: string): Promise<boolean> {
  const parts = verifier.split('$');
  if (parts.length !== 4 || parts[0] !== 'pbkdf2') return false;
  const iterations = Number(parts[1]);
  const salt = unhex(parts[2]);
  if (!Number.isInteger(iterations) || iterations < 1 || salt === undefined) return false;
  const hash = await deriveAsync(pin, salt, iterations);
  return hex(hash) === parts[3];
}

const Iterations = 100_000;

async function deriveAsync(pin: string, salt: Uint8Array, iterations: number): Promise<Uint8Array> {
  const material = await crypto.subtle.importKey('raw', new TextEncoder().encode(pin), 'PBKDF2', false, ['deriveBits']);
  const bits = await crypto.subtle.deriveBits({ name: 'PBKDF2', hash: 'SHA-256', salt: salt as BufferSource, iterations }, material, 256);
  return new Uint8Array(bits);
}

function hex(bytes: Uint8Array): string { return [...bytes].map(b => b.toString(16).padStart(2, '0')).join(''); }

function unhex(s: string): Uint8Array | undefined {
  if (!/^([0-9a-f]{2})+$/.test(s)) return undefined;
  return new Uint8Array(s.match(/../g)!.map(h => parseInt(h, 16)));
}

export interface AppLock {
  locked(): boolean;
  background(): void;
  foreground(): void;
  touch(): void;
  tick(): void;
  pinFailed(): { delayUntilMs?: number; requireOnline: boolean };
  pinOk(): void;
}

/**
 * MOB-19-AC2/AC3 (R8-24): locks after autoLockSeconds in the background or idle; onLock clears decrypted state.
 * Failures: a 30 s delay from the 3rd on, online sign-in required at the pinFailures'th - and NOTHING is wiped (D5).
 */
export function createLock(o: { now: () => number; autoLockSeconds: number; pinFailures: number; onLock: () => void }): AppLock {
  let isLocked = false;
  let since = o.now(); // last activity or background start
  let failures = 0;
  let delayUntilMs: number | undefined;

  function lockNow(): void {
    if (isLocked) return;
    isLocked = true;
    o.onLock();
    log('lock.engaged');
  }

  return {
    locked: () => isLocked,
    background() { since = o.now(); },
    foreground() { this.tick(); },
    touch() { since = o.now(); },
    tick() { if (!isLocked && o.now() - since > o.autoLockSeconds * 1000) lockNow(); },

    pinFailed() {
      failures++;
      delayUntilMs = failures >= 3 ? o.now() + 30_000 : undefined;
      const requireOnline = failures >= o.pinFailures; // the PIN path ends; the queue and store stay intact (D5)
      if (requireOnline) log('lock.online_signin_required');
      return { delayUntilMs, requireOnline };
    },

    pinOk() {
      failures = 0;
      delayUntilMs = undefined;
      isLocked = false;
      since = o.now();
    },
  };
}

/**
 * MOB-21 (R8-25, D4): the offline grant is advisory and VALID only while BOTH clocks agree it is. The device clock
 * can be rolled back, so the LAST SERVER TIME seen bounds it too; an expiry edited beyond issuedAt + period is
 * treated as expired (the server re-authorises every write at apply regardless).
 * K8-117 (1) - MOB-21-AC3 DEVICE BOUND: the grant is sealed with server-only Data Protection, so the device CANNOT
 * verify its signature. Instead a stored grant reads EXPIRED when (i) its issue time is later than the newest server
 * time the device has seen (with no server time ever seen: the device clock recorded beside the grant at storage), or
 * (ii) its span (exp - iat) exceeds the admin-set offline period. This defeats an edited expiry and an edited
 * issue + expiry pair; a true public-key signature check on the grant is OWED hardening (backend + crypto dependency).
 */
export function grantState(grant: { iat: number; exp: number; storedAt?: number } | null, nowSec: number, lastServerSec: number, periodHours: number): 'valid' | 'expired' {
  if (grant === null) return 'expired';
  const periodSec = periodHours * 3600;
  if (grant.exp - grant.iat > periodSec) return 'expired'; // (ii) an edited expiry never widens the window (AC3)
  const issueBound = lastServerSec > 0 ? lastServerSec : grant.storedAt;
  if (issueBound !== undefined && grant.iat > issueBound + IssueSkewSec) return 'expired'; // (i) an issue time moved forward
  const hardEnd = grant.iat + periodSec;
  const effectiveNow = Math.max(nowSec, lastServerSec);
  return effectiveNow < Math.min(grant.exp, hardEnd) ? 'valid' : 'expired';
}

/** K8-117 (1): the second-granular Date header may trail the grant's iat slightly; a forged move is days, not minutes. */
const IssueSkewSec = 300;
