// Run 8 K8-130 (MOB-21-AC3; ruling Owner; Developer forks (1)-(4)): the device VERIFIES the offline grant the server signs
// with ES256 (ECDSA P-256 / SHA-256, IEEE P1363 r||s over the ASCII bytes of the payload segment) and refuses an edited
// grant. The verifier is @noble/curves (audited, pure JS) so it runs on Hermes, which has no WebCrypto subtle (fork (1)).
// The public key comes from the bearer-authenticated GET /mobile/config `grantKey` and is pinned in the keystore under
// 'ww.auth.grant_key': only an authenticated source pins or replaces it (fork (3)). No key, an unknown kid, a missing or
// failed signature all answer false (fail closed, fork (4)).
import { p256 } from '@noble/curves/nist.js';

/** The grant public key as GET /mobile/config `grantKey` serves it (a P-256 JWK subset; x/y base64url, 32 bytes). */
export type GrantPublicKey = { kty: 'EC'; crv: 'P-256'; alg: 'ES256'; kid: string; x: string; y: string };

export const PinnedGrantKeyName = 'ww.auth.grant_key';

/** True only when `grant` is "<b64url payload>.<b64url ES256 r||s>", the payload kid equals key.kid and the signature verifies. */
export async function verifyGrantSignatureAsync(grant: string, key: GrantPublicKey | null): Promise<boolean> {
  try {
    if (key === null || !isGrantKey(key) || typeof grant !== 'string') return false;
    const parts = grant.split('.');
    if (parts.length !== 2 || parts[0].length === 0 || parts[1].length === 0) return false;
    const [seg, sigPart] = parts;
    const payloadBytes = b64urlToBytes(seg);
    const sig = b64urlToBytes(sigPart);
    if (payloadBytes === null || sig === null || sig.length !== 64) return false;
    const payload = JSON.parse(latin1(payloadBytes)) as { kid?: unknown };
    if (typeof payload !== 'object' || payload === null || payload.kid !== key.kid) return false; // unknown kid
    const point = publicPoint(key);
    if (point === null) return false;
    // lowS: false - .NET and WebCrypto do not normalise s; prehash: SHA-256 of the message (ES256)
    return p256.verify(sig, asciiBytes(seg), point, { prehash: true, lowS: false, format: 'compact' });
  } catch {
    return false; // a malformed token or key never throws to the lock: it reads expired
  }
}

/** Stores the key under 'ww.auth.grant_key' (JSON). Only an authenticated source pins or replaces; returns whether stored. */
// K8-139 (review verify_074d95ae #1): firstPinOnly (the config fetched after a token refresh) pins only when NO key is
// pinned yet - replacing an existing pin stays a real sign-in's alone.
export async function pinGrantKeyAsync(
  key: GrantPublicKey, source: { authenticated: boolean; firstPinOnly?: boolean }): Promise<boolean> {
  if (source?.authenticated !== true) return false; // an unauthenticated source never pins and never replaces
  if (!isGrantKey(key) || publicPoint(key) === null) return false; // only a real P-256 point
  if (source.firstPinOnly === true && (await keystore().keystoreGetAsync(PinnedGrantKeyName))) return false; // never replaces
  const normal: GrantPublicKey = { kty: 'EC', crv: 'P-256', alg: 'ES256', kid: key.kid, x: key.x, y: key.y };
  await keystore().keystoreSetAsync(PinnedGrantKeyName, JSON.stringify(normal));
  return true;
}

export async function pinnedGrantKeyAsync(): Promise<GrantPublicKey | null> {
  try {
    const raw = await keystore().keystoreGetAsync(PinnedGrantKeyName);
    if (!raw) return null;
    const parsed = JSON.parse(raw) as unknown;
    return isGrantKey(parsed) ? { kty: 'EC', crv: 'P-256', alg: 'ES256', kid: parsed.kid, x: parsed.x, y: parsed.y } : null;
  } catch {
    return null;
  }
}

/** Reads the signed claims of a grant WITHOUT trusting them - call only after verifyGrantSignatureAsync answered true. */
export function grantClaims(grant: string): { u?: unknown; d?: unknown; o?: unknown; iat?: unknown; exp?: unknown; ph?: unknown; kid?: unknown } | null {
  const bytes = b64urlToBytes(grant.split('.')[0] ?? '');
  if (bytes === null) return null;
  try {
    const p = JSON.parse(latin1(bytes)) as unknown;
    return typeof p === 'object' && p !== null ? p as Record<string, unknown> : null;
  } catch {
    return null;
  }
}

function isGrantKey(k: unknown): k is GrantPublicKey {
  if (typeof k !== 'object' || k === null) return false;
  const o = k as Record<string, unknown>;
  return o.kty === 'EC' && o.crv === 'P-256' && o.alg === 'ES256'
    && typeof o.kid === 'string' && o.kid.length > 0 && typeof o.x === 'string' && typeof o.y === 'string';
}

/** 0x04 || x || y, validated on the curve; null for anything else. */
function publicPoint(key: GrantPublicKey): Uint8Array | null {
  const x = b64urlToBytes(key.x);
  const y = b64urlToBytes(key.y);
  if (x === null || y === null || x.length !== 32 || y.length !== 32) return null;
  const bytes = new Uint8Array(65);
  bytes[0] = 4;
  bytes.set(x, 1);
  bytes.set(y, 33);
  try {
    p256.Point.fromBytes(bytes).assertValidity();
    return bytes;
  } catch {
    return null;
  }
}

const Alphabet = 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_';

/** Strict base64url (no padding) to bytes, without atob or Buffer (Hermes); null when it is not base64url. */
function b64urlToBytes(s: string): Uint8Array | null {
  if (typeof s !== 'string' || !/^[A-Za-z0-9_-]*$/.test(s) || s.length % 4 === 1) return null;
  const out = new Uint8Array(Math.floor((s.length * 6) / 8));
  let buffer = 0;
  let bits = 0;
  let at = 0;
  for (let i = 0; i < s.length; i++) {
    buffer = (buffer << 6) | Alphabet.indexOf(s[i]);
    bits += 6;
    if (bits >= 8) {
      bits -= 8;
      out[at++] = (buffer >> bits) & 0xff;
    }
  }

  return out;
}

function asciiBytes(s: string): Uint8Array {
  const out = new Uint8Array(s.length);
  for (let i = 0; i < s.length; i++) out[i] = s.charCodeAt(i) & 0xff;
  return out;
}

/** The payload is ASCII JSON (GUIDs, numbers, a base64url kid); a non-ASCII byte simply never matches. */
function latin1(bytes: Uint8Array): string {
  let s = '';
  for (const b of bytes) s += String.fromCharCode(b);
  return s;
}

// lazy: session imports this module for the grant check, so the keystore seam is required at call time (no import cycle)
function keystore(): Pick<typeof import('./session'), 'keystoreGetAsync' | 'keystoreSetAsync'> {
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  return require('./session') as typeof import('./session');
}
