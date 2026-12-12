/**
 * C-02 (D3): the browser side of a passkey ceremony. The server sends WebAuthn options as JSON with base64url strings;
 * the browser API wants ArrayBuffers; the answer goes back as JSON with base64url strings again. No key material ever
 * leaves the authenticator; nothing here is stored.
 */

/** True when this browser can use passkeys. */
export function webAuthnAvailable(): boolean {
  return typeof window !== 'undefined' && typeof (window as unknown as { PublicKeyCredential?: unknown }).PublicKeyCredential !== 'undefined'
    && typeof navigator !== 'undefined' && !!navigator.credentials;
}

export function fromB64url(value: string): ArrayBuffer {
  const b64 = value.replace(/-/g, '+').replace(/_/g, '/') + '==='.slice((value.length + 3) % 4);
  const bin = atob(b64);
  const out = new Uint8Array(bin.length);
  for (let i = 0; i < bin.length; i++) out[i] = bin.charCodeAt(i);
  return out.buffer;
}

export function toB64url(value: ArrayBuffer | ArrayBufferView | null | undefined): string | null {
  if (!value) return null;
  const bytes = value instanceof ArrayBuffer ? new Uint8Array(value) : new Uint8Array(value.buffer, value.byteOffset, value.byteLength);
  let bin = '';
  for (const b of bytes) bin += String.fromCharCode(b);
  return btoa(bin).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
}

type Json = Record<string, unknown>;

function descriptors(list: unknown): PublicKeyCredentialDescriptor[] | undefined {
  if (!Array.isArray(list)) return undefined;
  return list.map((d: Json) => ({ type: 'public-key', id: fromB64url(String(d['id'])), transports: d['transports'] as AuthenticatorTransport[] | undefined }));
}

/** Creation options from the server JSON (register/options). */
export function creationOptions(o: Json): PublicKeyCredentialCreationOptions {
  const user = (o['user'] ?? {}) as Json;
  return {
    ...(o as object),
    challenge: fromB64url(String(o['challenge'])),
    user: { id: fromB64url(String(user['id'])), name: String(user['name'] ?? ''), displayName: String(user['displayName'] ?? '') },
    excludeCredentials: descriptors(o['excludeCredentials']),
  } as PublicKeyCredentialCreationOptions;
}

/** Request options from the server JSON (passkey/options). */
export function requestOptions(o: Json): PublicKeyCredentialRequestOptions {
  return { ...(o as object), challenge: fromB64url(String(o['challenge'])), allowCredentials: descriptors(o['allowCredentials']) } as PublicKeyCredentialRequestOptions;
}

/** The registration answer in WebAuthn JSON form. */
export function attestationJson(c: PublicKeyCredential): Json {
  const r = c.response as AuthenticatorAttestationResponse;
  const transports = typeof r.getTransports === 'function' ? r.getTransports() : [];
  return {
    id: c.id, rawId: toB64url(c.rawId), type: 'public-key', extensions: {},
    response: { attestationObject: toB64url(r.attestationObject), clientDataJSON: toB64url(r.clientDataJSON), transports },
  };
}

/** The sign-in answer in WebAuthn JSON form. */
export function assertionJson(c: PublicKeyCredential): Json {
  const r = c.response as AuthenticatorAssertionResponse;
  return {
    id: c.id, rawId: toB64url(c.rawId), type: 'public-key', extensions: {},
    response: { authenticatorData: toB64url(r.authenticatorData), clientDataJSON: toB64url(r.clientDataJSON), signature: toB64url(r.signature), userHandle: toB64url(r.userHandle) },
  };
}
