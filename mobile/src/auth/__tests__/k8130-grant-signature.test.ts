// Run 8 K8-130 (QA Engineer, RED first) - MOB-21-AC3 "the stored grant edited -> the signature check fails and the app
// treats it as expired". Ruling (Scott, K8-130): the server signs the offline grant with a PUBLIC-KEY signature and the
// device verifies it. These tests sign grants with a real P-256 key made here (Node webcrypto) exactly the way the
// server will, then drive the REAL device read the lock uses (session.offlineGrantPayloadAsync() -> unlock.grantState).
//
// CONTRACT the implementer must match (Developer forks K8-130 (1)-(4); types in src/testing/r2Contract.ts M9):
//   Grant token (tokens.offlineGrant):  "<seg>.<sig>"   - TWO dot-separated base64url (no padding) parts, as today.
//     seg = base64url(UTF-8 JSON payload) with EVERY field the device trusts:
//           { u: userId, d: deviceId (server device row id), o: orgId, iat: unix s, exp: unix s, ph: offline period
//             hours (int), kid: key id }   (GUIDs as lowercase "D"-format strings, as System.Text.Json writes them)
//     sig = base64url(ES256 signature = ECDSA P-256 / SHA-256, IEEE P1363 r||s, 64 bytes) over the ASCII bytes of seg
//           (the JWS signing-input idea without a header; .NET ECDsa.SignData's default output format).
//   Public key: GET /api/v1/mobile/config -> grantKey { kty:'EC', crv:'P-256', alg:'ES256', kid, x, y } (JWK subset,
//     x/y base64url 32 bytes; NEVER a `d`). Pinned in the keystore under 'ww.auth.grant_key' as that JSON.
//   mobile/src/auth/grantSignature.ts (NEW):
//     verifyGrantSignatureAsync(grant, key|null): Promise<boolean> - false for: no/empty sig, malformed parts, payload
//       kid !== key.kid (unknown kid), wrong key, any edited byte of seg, null key. MUST NOT need crypto.subtle (Hermes
//       has none: fork (1) names @noble/curves p256 as the native verifier).
//     pinGrantKeyAsync(key, { authenticated }): Promise<boolean> - only an authenticated source pins (first online
//       sign-in) or replaces (rotation); an unauthenticated source never pins and never replaces; a non-P-256 key is
//       refused. pinnedGrantKeyAsync(): Promise<GrantPublicKey|null>.
//   session.offlineGrantPayloadAsync(): returns null (= EXPIRED via grantState) unless the stored grant verifies against
//     the PINNED key (fail closed, fork (4)); its return shape {iat, exp, storedAt?} is unchanged.
//   The K8-117 device bound in grantState stays as a second, independent check (fork (2)).
// RED today: grantSignature.ts does not exist (named "not implemented" reason via load()) and offlineGrantPayloadAsync
// parses the payload without any signature check, so the tampered cases read VALID. No production code is changed here.
import type { GrantPublicKey, GrantSignatureModule } from '../../testing/r2Contract';
import { load } from '../../testing/r2Contract';

jest.mock('expo-secure-store', () => {
  const vault = new Map<string, string>();
  return {
    __esModule: true,
    WHEN_UNLOCKED_THIS_DEVICE_ONLY: 'WHEN_UNLOCKED_THIS_DEVICE_ONLY',
    getItemAsync: jest.fn(async (k: string) => vault.get(k) ?? null),
    setItemAsync: jest.fn(async (k: string, v: string) => { vault.set(k, v); }),
    deleteItemAsync: jest.fn(async (k: string) => { vault.delete(k); }),
    __vault: vault,
  };
});

type SessionModule = typeof import('../session');
type UnlockModule = typeof import('../unlock');

// eslint-disable-next-line @typescript-eslint/no-require-imports
const { webcrypto } = require('crypto') as typeof import('crypto');
const subtle = webcrypto.subtle; // captured once: the native-path test removes the GLOBAL subtle, never this one

const GrantKeyName = 'ww.auth.offline_grant';
const PinnedKeyName = 'ww.auth.grant_key';
const hour = 3600;
const T = 1_800_000_000; // the genuine issue time
const LastServer = T + 40 * hour; // the device last saw the server 40 h after issue, then went offline
const Ids = {
  u: '0193a1b2-0000-7000-8000-00000000a001',
  d: '0193a1b2-0000-7000-8000-00000000d001',
  o: '0193a1b2-0000-7000-8000-00000000f001',
};

type Payload = { u: string; d: string; o: string; iat: number; exp: number; ph: number; kid: string };
type SigningKey = { privateKey: import('crypto').webcrypto.CryptoKey; jwk: GrantPublicKey };

const b64url = (bytes: Uint8Array) => Buffer.from(bytes).toString('base64').replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
const segOf = (p: unknown) => b64url(new Uint8Array(Buffer.from(JSON.stringify(p), 'utf8')));
const payloadOf = (token: string) => JSON.parse(Buffer.from(token.split('.')[0].replace(/-/g, '+').replace(/_/g, '/'), 'base64').toString('utf8')) as Payload;

async function makeKeyAsync(kid: string): Promise<SigningKey> {
  const pair = await subtle.generateKey({ name: 'ECDSA', namedCurve: 'P-256' }, true, ['sign', 'verify']) as import('crypto').webcrypto.CryptoKeyPair;
  const pub = await subtle.exportKey('jwk', pair.publicKey);
  return { privateKey: pair.privateKey, jwk: { kty: 'EC', crv: 'P-256', alg: 'ES256', kid, x: pub.x!, y: pub.y! } };
}

/** Signs exactly as the server will: ES256 (P1363 r||s) over the ASCII bytes of the payload segment. */
async function signAsync(p: Payload, key: SigningKey): Promise<string> {
  const seg = segOf(p);
  const sig = await subtle.sign({ name: 'ECDSA', hash: 'SHA-256' }, key.privateKey, new TextEncoder().encode(seg));
  return `${seg}.${b64url(new Uint8Array(sig))}`;
}

/** The attacker's edit: rewrites the readable payload and keeps the signature as issued. */
function tamper(token: string, edit: (p: Payload) => Payload): string {
  return `${segOf(edit(payloadOf(token)))}.${token.split('.')[1]}`;
}

const genuine = (kid: string, over: Partial<Payload> = {}): Payload => ({ ...Ids, iat: T, exp: T + 48 * hour, ph: 48, kid, ...over });

let keyA: SigningKey;
let keyB: SigningKey;
beforeAll(async () => {
  keyA = await makeKeyAsync('grant-k1');
  keyB = await makeKeyAsync('grant-k1'); // same kid, different key: a forger's own key pair
});

/** Fresh module registry (fresh vault), the grant (and optionally a pinned key) put straight into the keystore. */
function fresh(o: { grant?: string; pinned?: GrantPublicKey | null } = {}) {
  jest.resetModules();
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const vault = (require('expo-secure-store') as { __vault: Map<string, string> }).__vault;
  if (o.grant !== undefined) vault.set(GrantKeyName, o.grant);
  if (o.pinned) vault.set(PinnedKeyName, JSON.stringify(o.pinned));
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const session = require('../session') as SessionModule;
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const unlock = require('../unlock') as UnlockModule;
  return { vault, session, unlock };
}

const sig = () => load<GrantSignatureModule>('../auth/grantSignature', 'K8-130 MOB-21-AC3 grant signature');

/** The real lock read: the stored grant through offlineGrantPayloadAsync, then grantState (period 48 h). */
async function stateAsync(grant: string, nowSec: number, pinned: GrantPublicKey | null = keyA.jwk): Promise<'valid' | 'expired'> {
  const { session, unlock } = fresh({ grant, pinned });
  return unlock.grantState(await session.offlineGrantPayloadAsync(), nowSec, LastServer, 48);
}

const Inside = T + 47 * hour; // MOB-21-AC1 time: the genuine grant is valid

describe('K8-130 MOB-21-AC3: the device verifies the ES256 grant signature (end to end through the lock read)', () => {
  test('a genuine grant signed by the pinned key reads valid', async () => {
    expect(await stateAsync(await signAsync(genuine('grant-k1'), keyA), Inside)).toBe('valid');
  });

  test('iat edited alone (+10 h) -> expired', async () => {
    const t = tamper(await signAsync(genuine('grant-k1'), keyA), p => ({ ...p, iat: p.iat + 10 * hour }));
    expect(await stateAsync(t, Inside)).toBe('expired');
  });

  test('exp edited alone by +10 days (the AC literal) -> expired', async () => {
    const t = tamper(await signAsync(genuine('grant-k1'), keyA), p => ({ ...p, exp: p.exp + 240 * hour }));
    expect(await stateAsync(t, Inside)).toBe('expired');
  });

  test('iat AND exp edited together keeping exp - iat = period (the K8-117 blind spot) -> expired', async () => {
    const t = tamper(await signAsync(genuine('grant-k1'), keyA), p => ({ ...p, iat: p.iat + 40 * hour, exp: p.exp + 40 * hour }));
    const now = T + 60 * hour; // the genuine grant ended at T + 48 h
    // the K8-117 bound alone cannot see this edit (span = period, iat not later than the last server time): only the
    // signature refuses it
    const { unlock } = fresh();
    expect(unlock.grantState({ iat: payloadOf(t).iat, exp: payloadOf(t).exp }, now, LastServer, 48)).toBe('valid');
    expect(await stateAsync(t, now)).toBe('expired');
  });

  test.each([
    ['the user id', (p: Payload) => ({ ...p, u: '0193a1b2-0000-7000-8000-00000000a999' })],
    ['the device id', (p: Payload) => ({ ...p, d: '0193a1b2-0000-7000-8000-00000000d999' })],
    ['the organization id', (p: Payload) => ({ ...p, o: '0193a1b2-0000-7000-8000-00000000f999' })],
    ['the period', (p: Payload) => ({ ...p, ph: 336 })],
  ])('%s edited -> expired', async (_name, edit) => {
    const t = tamper(await signAsync(genuine('grant-k1'), keyA), edit);
    expect(await stateAsync(t, Inside)).toBe('expired');
  });

  test.each([
    ['no signature part', (seg: string) => seg],
    ['an empty signature part', (seg: string) => `${seg}.`],
    ['a garbage signature part', (seg: string) => `${seg}.c2lnbmF0dXJlLWFzLWlzc3VlZA`],
  ])('%s -> expired', async (_name, shape) => {
    const seg = (await signAsync(genuine('grant-k1'), keyA)).split('.')[0];
    expect(await stateAsync(shape(seg), Inside)).toBe('expired');
  });

  test('an unknown kid (payload kid not the pinned key id), validly signed -> expired', async () => {
    expect(await stateAsync(await signAsync(genuine('grant-k9'), keyA), Inside)).toBe('expired');
  });

  test('signed by another key under the same kid -> expired', async () => {
    expect(await stateAsync(await signAsync(genuine('grant-k1'), keyB), Inside)).toBe('expired');
  });

  test('no key was ever pinned -> expired (fail closed)', async () => {
    expect(await stateAsync(await signAsync(genuine('grant-k1'), keyA), Inside, null)).toBe('expired');
  });

  test('the K8-117 bound stays a second check: a validly signed grant whose span exceeds the period -> expired', async () => {
    const t = await signAsync(genuine('grant-k1', { exp: T + 49 * hour }), keyA);
    expect(await stateAsync(t, Inside)).toBe('expired');
  });
});

describe('K8-130 verifier and key pinning (grantSignature.ts)', () => {
  test('verifyGrantSignatureAsync: genuine true; edited payload, other key, unknown kid, null key false', async () => {
    fresh();
    const v = sig();
    const g = await signAsync(genuine('grant-k1'), keyA);
    expect(await v.verifyGrantSignatureAsync(g, keyA.jwk)).toBe(true);
    expect(await v.verifyGrantSignatureAsync(tamper(g, p => ({ ...p, iat: p.iat + 1 })), keyA.jwk)).toBe(false);
    expect(await v.verifyGrantSignatureAsync(g, keyB.jwk)).toBe(false);
    expect(await v.verifyGrantSignatureAsync(g, { ...keyA.jwk, kid: 'grant-k2' })).toBe(false);
    expect(await v.verifyGrantSignatureAsync(g, null)).toBe(false);
  });

  test('the first pin needs an authenticated source; an unauthenticated key never pins', async () => {
    const { vault } = fresh();
    const v = sig();
    expect(await v.pinGrantKeyAsync(keyA.jwk, { authenticated: false })).toBe(false);
    expect(await v.pinnedGrantKeyAsync()).toBeNull();
    expect(vault.has(PinnedKeyName)).toBe(false);
    expect(await v.pinGrantKeyAsync(keyA.jwk, { authenticated: true })).toBe(true);
    expect(await v.pinnedGrantKeyAsync()).toEqual(keyA.jwk);
    expect(JSON.parse(vault.get(PinnedKeyName)!)).toEqual(keyA.jwk);
  });

  test('a pinned key is NOT replaced by a key from an unauthenticated source; a grant signed by that key reads expired', async () => {
    const { session, unlock } = fresh({ grant: await signAsync(genuine('grant-k1'), keyB) });
    const v = sig();
    expect(await v.pinGrantKeyAsync(keyA.jwk, { authenticated: true })).toBe(true);
    expect(await v.pinGrantKeyAsync(keyB.jwk, { authenticated: false })).toBe(false);
    expect(await v.pinnedGrantKeyAsync()).toEqual(keyA.jwk);
    expect(unlock.grantState(await session.offlineGrantPayloadAsync(), Inside, LastServer, 48)).toBe('expired');
  });

  test('a later key from an authenticated online response replaces the pin (additive rotation)', async () => {
    fresh();
    const v = sig();
    const rotated = await makeKeyAsync('grant-k2');
    expect(await v.pinGrantKeyAsync(keyA.jwk, { authenticated: true })).toBe(true);
    expect(await v.pinGrantKeyAsync(rotated.jwk, { authenticated: true })).toBe(true);
    expect(await v.pinnedGrantKeyAsync()).toEqual(rotated.jwk);
  });

  test('a key that is not an EC P-256 key is refused even from an authenticated source', async () => {
    fresh();
    const v = sig();
    const bad = { ...keyA.jwk, crv: 'P-384' } as unknown as GrantPublicKey;
    expect(await v.pinGrantKeyAsync(bad, { authenticated: true })).toBe(false);
    expect(await v.pinnedGrantKeyAsync()).toBeNull();
  });
});

describe('K8-130 native path: no WebCrypto subtle (Hermes)', () => {
  test('the verifier and the lock read work with globalThis.crypto.subtle absent', async () => {
    const good = await signAsync(genuine('grant-k1'), keyA); // signed BEFORE the global subtle is removed
    const forged = tamper(good, p => ({ ...p, iat: p.iat + 40 * hour, exp: p.exp + 40 * hour }));
    const g = globalThis as unknown as { crypto?: { subtle?: unknown; getRandomValues(a: Uint8Array): Uint8Array } };
    const saved = Object.getOwnPropertyDescriptor(globalThis, 'crypto');
    const original = g.crypto;
    Object.defineProperty(globalThis, 'crypto', {
      configurable: true, writable: true,
      value: { getRandomValues: (a: Uint8Array) => original!.getRandomValues(a) },
    });
    try {
      expect(g.crypto?.subtle).toBeUndefined();
      const { session, unlock } = fresh({ grant: good, pinned: keyA.jwk });
      const v = sig();
      expect(await v.verifyGrantSignatureAsync(good, keyA.jwk)).toBe(true);
      expect(await v.verifyGrantSignatureAsync(forged, keyA.jwk)).toBe(false);
      expect(unlock.grantState(await session.offlineGrantPayloadAsync(), Inside, LastServer, 48)).toBe('valid');
    } finally {
      if (saved) Object.defineProperty(globalThis, 'crypto', saved);
      else delete g.crypto;
    }
  });
});
