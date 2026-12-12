// Developer red-first, K8-130 claims check (MOB-21-AC3; QA finding on the K8-130 red tests, untested by
// k8130-grant-signature.test.ts). A VALIDLY SIGNED grant that names another user, another device or another organization
// than this device's own session reads EXPIRED: the signature proves the server issued it, the claims prove it was issued
// to THIS session (a genuine grant copied from another install, or another person's, never unlocks this one).
// The session's own values: user = the last signed-in user recorded at the online sign-in ('ww.auth.last_user' id),
// device = tokens.deviceId ('ww.auth.device_id'), organization = the org id recorded at the online sign-in ('ww.auth.org_id').
// Drives the REAL lock read: session.offlineGrantPayloadAsync() -> unlock.grantState. No production code is mocked.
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
type Jwk = { kty: 'EC'; crv: 'P-256'; alg: 'ES256'; kid: string; x: string; y: string };

// eslint-disable-next-line @typescript-eslint/no-require-imports
const { webcrypto } = require('crypto') as typeof import('crypto');
const subtle = webcrypto.subtle;

const hour = 3600;
const T = 1_800_000_000;
const LastServer = T + 40 * hour;
const Inside = T + 47 * hour;
const Me = { u: '0193a1b2-0000-7000-8000-00000000a001', d: '0193a1b2-0000-7000-8000-00000000d001', o: '0193a1b2-0000-7000-8000-00000000f001' };
const Other = { u: '0193a1b2-0000-7000-8000-00000000a777', d: '0193a1b2-0000-7000-8000-00000000d777', o: '0193a1b2-0000-7000-8000-00000000f777' };

const b64url = (bytes: Uint8Array) => Buffer.from(bytes).toString('base64').replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');

let privateKey: import('crypto').webcrypto.CryptoKey;
let jwk: Jwk;
beforeAll(async () => {
  const pair = await subtle.generateKey({ name: 'ECDSA', namedCurve: 'P-256' }, true, ['sign', 'verify']) as import('crypto').webcrypto.CryptoKeyPair;
  const pub = await subtle.exportKey('jwk', pair.publicKey);
  privateKey = pair.privateKey;
  jwk = { kty: 'EC', crv: 'P-256', alg: 'ES256', kid: 'grant-k1', x: pub.x!, y: pub.y! };
});

/** Signs as the server does (ES256 P1363 over the ASCII payload segment): the grant is GENUINE in every case here. */
async function signedAsync(claims: { u: string; d: string; o: string }): Promise<string> {
  const seg = b64url(new Uint8Array(Buffer.from(JSON.stringify({ ...claims, iat: T, exp: T + 48 * hour, ph: 48, kid: 'grant-k1' }), 'utf8')));
  const sig = await subtle.sign({ name: 'ECDSA', hash: 'SHA-256' }, privateKey, new TextEncoder().encode(seg));
  return `${seg}.${b64url(new Uint8Array(sig))}`;
}

/** The device's own session values, as an online sign-in leaves them in the keystore. */
async function stateAsync(grant: string, session: { u: string; d: string; o: string }): Promise<'valid' | 'expired'> {
  jest.resetModules();
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const vault = (require('expo-secure-store') as { __vault: Map<string, string> }).__vault;
  vault.set('ww.auth.offline_grant', grant);
  vault.set('ww.auth.grant_key', JSON.stringify(jwk));
  vault.set('ww.auth.last_user', JSON.stringify({ id: session.u }));
  vault.set('ww.auth.device_id', session.d);
  vault.set('ww.auth.org_id', session.o);
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const s = require('../session') as SessionModule;
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const unlock = require('../unlock') as UnlockModule;
  return unlock.grantState(await s.offlineGrantPayloadAsync(), Inside, LastServer, 48);
}

describe('K8-130 claims check: a validly signed grant must name this session', () => {
  test('control: the grant names this user, this device and this organization -> valid', async () => {
    expect(await stateAsync(await signedAsync(Me), Me)).toBe('valid');
  });

  test('signed for another user -> expired', async () => {
    expect(await stateAsync(await signedAsync({ ...Me, u: Other.u }), Me)).toBe('expired');
  });

  test('signed for another device (not tokens.deviceId) -> expired', async () => {
    expect(await stateAsync(await signedAsync({ ...Me, d: Other.d }), Me)).toBe('expired');
  });

  test('signed for another organization -> expired', async () => {
    expect(await stateAsync(await signedAsync({ ...Me, o: Other.o }), Me)).toBe('expired');
  });

  test('a grant with no user, device or organization claim -> expired', async () => {
    const seg = b64url(new Uint8Array(Buffer.from(JSON.stringify({ iat: T, exp: T + 48 * hour, ph: 48, kid: 'grant-k1' }), 'utf8')));
    const sig = await subtle.sign({ name: 'ECDSA', hash: 'SHA-256' }, privateKey, new TextEncoder().encode(seg));
    expect(await stateAsync(`${seg}.${b64url(new Uint8Array(sig))}`, Me)).toBe('expired');
  });

  test('the session ids compare case-insensitively (GUID text) -> valid', async () => {
    expect(await stateAsync(await signedAsync(Me), { u: Me.u.toUpperCase(), d: Me.d.toUpperCase(), o: Me.o.toUpperCase() })).toBe('valid');
  });
});
