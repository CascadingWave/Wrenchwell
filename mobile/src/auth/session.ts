// Run 8 MR8-05 / MOB-21 (D2, D4): the token holder. The ACCESS token lives in module memory only; the refresh token,
// device id, device secret and offline grant live in expo-secure-store on native. On the WEB TEST TARGET secrets are
// held in memory only for the session (never localStorage): the web target is test-only (MS6) and a reload simply
// signs in again. Parallel refresh calls share ONE in-flight promise (idle-gap, F8).
import { Platform } from 'react-native';
import { ApiClient, type RequestContext, type TokenSource } from '../api/client';
import { log } from '../diag/log';
import { takePendingLink } from '../domain/deepLink';
import { partitionKeyName } from '../store/keys';
import { grantClaims, pinnedGrantKeyAsync, verifyGrantSignatureAsync } from './grantSignature';
import * as serverClock from './serverClock';

export type MobileTokens = {
  accessToken: string;
  accessExpiresAt: string;
  refreshToken: string;
  refreshExpiresAt: string;
  offlineGrant: string;
  offlineGrantExpiresAt: string;
  deviceId: string;
};

export type SignInStep =
  | { status: 'signed_in' }
  | { status: 'mfa_required'; ticket: string; methods?: string[] }
  | { status: 'mfa_enrolment_required' | 'password_expired' | 'locked' | 'failed' | 'org_inactive' };

const Keys = {
  refresh: 'ww.auth.refresh',
  deviceId: 'ww.auth.device_id',
  deviceSecret: 'ww.device.secret',
  grant: 'ww.auth.offline_grant',
  // K8-117 (1): the device clock (unix seconds) when the grant was stored - the issue-time bound used only while no
  // server time has ever been seen (grantState)
  grantStoredAt: 'ww.auth.offline_grant_stored_at',
  // K8-130 (MOB-21-AC3): the pinned ES256 grant PUBLIC key (grantSignature.ts) - erased by a wipe, kept across sign-out
  grantKey: 'ww.auth.grant_key',
  // K8-130: the organization id of the session, recorded from the grant the server returned online (the claims check)
  orgId: 'ww.auth.org_id',
  installId: 'ww.install.id',
  kind: 'ww.auth.kind', // R4b PLT-53-R8: 'badge' | 'password' - the operator's my day keys off it
  organization: 'ww.auth.organization', // R4b: the organization code of the last sign-in (the workstation badge form)
  // W1 (MR8-17-AC3): who last signed in on this install - kept across sign-out (NOT erased by it) so the next sign-in
  // can be refused while that person's unsent entries wait; erased by a wipe
  lastUser: 'ww.auth.last_user',
  // W1: every person whose personal store partition exists on this install (the wipe hands over and erases each one)
  personalUsers: 'ww.auth.personal_users',
} as const;

/** MOB-20-AC4 / R8-41: every OTHER 'ww.' keystore entry the app writes (app lock, push, workstation). */
const OtherDeviceKeys = [
  'ww.pin.verifier', 'ww.pin.failures', 'ww.pin.delay_until', 'ww.pin.online_required',
  'ww.push.registration', 'ww.ws.profiles', 'ww.ws.active', 'ww.ws.idle_minutes', 'ww.ws.mode',
  'ww.bio.enabled', 'ww.config.late_margin_minutes', 'ww.clock.server_last', // K8-82 b1: the biometric choice and the late margin go too
] as const;

/** R4b MOB-29-AC2 / R8-49 (K8-54 c): the ONE wording, checked at app START - never a throw at module load. */
export const HttpsRequiredMessage = 'This build needs an https server address';
/** Run 17 R3 (FX17-21, F1910, RS identity): a release build with no server address set at build time (the adopter sets it per install). */
export const ServerAddressMissingMessage =
  'This build has no server address. The organization that installs the app sets it when it builds the app.';

let accessToken: string | null = null; // memory only (D2)
let kind: 'badge' | 'password' | null = null; // R4b: how this session was started (PLT-53-R8)
// W1 (K8-85 item 3): the REAL signed-in user's id (the offline grant's `u`) - every queued op carries it, never 'me'
let signedInUserId: string | null = null;
// W1: the identity typed at the password step, recorded as the install's last user once the session starts
type PendingIdentity = { email?: string; organization?: string };
let pendingIdentity: PendingIdentity | null = null;
let refreshInFlight: Promise<string | null | 'unreachable'> | null = null;
let deviceIdCache: string | null = null; // review fix R1b-6: X-Device-Id on every authed call, survives restart via prime
let registrationPending = false; // review fix R1b-5: a missed registration is visible and retried, never silent
let registrationInFlight: Promise<void> | null = null; // fix 3 (74739ad #2 residual): the retry is single-flight

// fix 3 (verify_48f3a92 #1/#2/#4): the token seams announce themselves - the app lock clears its counters and
// fetches the lock settings on a REAL online sign-in, and the sync runtime stops its loop at sign-out. A listener
// that throws never breaks the seam.
const signedInListeners: Array<() => unknown> = [];
const signedOutListeners: Array<() => unknown> = [];
const tokensRefreshedListeners: Array<() => unknown> = []; // K8-139
// R4b MOB-14 wiring: AWAITED seams - a session start (after the device registration) and the moment BEFORE the
// sign-out call ends the bearer (the push registration is deleted while the bearer still authenticates it)
const sessionStartedListeners: Array<() => unknown> = [];
const beforeSignOutListeners: Array<() => unknown> = [];
// K8-66 (1)+S1: awaited BEFORE a new sign-in's tokens are accepted - the previous user's engine stops and its pass in
// flight finishes while the old bearer is still the one in memory
const beforeSessionChangeListeners: Array<() => unknown> = [];

function subscribe(list: Array<() => unknown>, cb: () => unknown): () => void {
  list.push(cb);
  return () => {
    const at = list.indexOf(cb);
    if (at >= 0) list.splice(at, 1);
  };
}

/** A REAL online sign-in (password, MFA, badge) accepted its tokens - never a token refresh (K8-119 EXTRA). */
export function onSignedIn(cb: () => unknown): () => void { return subscribe(signedInListeners, cb); }

/** K8-139: a token REFRESH accepted new tokens (fired after the single-flight refresh has settled; never a sign-in). */
export function onTokensRefreshed(cb: () => unknown): () => void { return subscribe(tokensRefreshedListeners, cb); }

export function onSignedOut(cb: () => unknown): () => void { return subscribe(signedOutListeners, cb); }

/** R4b: awaited after every successful ONLINE sign-in (password, MFA, badge), once the device is registered. */
export function onSessionStarted(cb: () => unknown): () => void { return subscribe(sessionStartedListeners, cb); }

/** K8-66 (1): awaited before ANY online sign-in (password, MFA, badge) accepts its tokens. */
export function onBeforeSessionChange(cb: () => unknown): () => void { return subscribe(beforeSessionChangeListeners, cb); }

/** R4b: awaited at sign-out BEFORE the sign-out call (the bearer still works). */
export function onBeforeSignOut(cb: () => unknown): () => void { return subscribe(beforeSignOutListeners, cb); }

async function emitAwaited(listeners: Array<() => unknown>): Promise<void> {
  for (const cb of [...listeners]) {
    try {
      await cb();
    } catch {
      // a listener's failure is its own; the sign-in/out itself goes on
    }
  }
}

function emit(listeners: Array<() => unknown>): void {
  for (const cb of listeners) {
    try {
      void cb();
    } catch {
      // a listener's failure is its own; the sign-in/out itself already happened
    }
  }
}
const webSecrets = new Map<string, string>(); // web TEST TARGET only: memory, never persisted

const resolved = resolveApiBase();
export const ApiBase = resolved.base;

/**
 * R4b MOB-29-AC2 / R8-49 / K8-54(c): a RELEASE build whose server address is not https (localhost included) answers
 * the one message; the app entry shows it at START and nothing is sent (the shared client refuses every request).
 * A development build may use http localhost. Importing this module never throws.
 */
export function apiBaseProblem(): string | null { return resolved.problem; }

function resolveApiBase(): { base: string; problem: string | null } {
  // the web export is served same-origin by serve-static.mjs with /api proxied (D23): a relative base suffices
  if (Platform.OS === 'web') return { base: '', problem: null };
  const fromConfig = (process.env.EXPO_PUBLIC_API_BASE ?? '').trim();
  const release = typeof __DEV__ !== 'undefined' && __DEV__ === false;
  // Run 17 R3 (FX17-21, F1910): the server address is set per install at BUILD time (EXPO_PUBLIC_API_BASE in the adopter's build profile);
  // a release build without one has no fallback at all (never localhost) and sends nothing; there is no runtime address field
  if (release && !fromConfig) return { base: '', problem: ServerAddressMissingMessage };
  // development default: the Developer stack API (never committed server config)
  const base = fromConfig ? fromConfig : 'http://127.0.0.1:5422';
  // R8-49: release builds refuse a non-https base; localhost stays a development convenience
  return { base, problem: release && !base.startsWith('https://') ? HttpsRequiredMessage : null };
}

/** The fetch the shared clients use: a release build with a non-https base sends NOTHING (MOB-29-AC2). */
export function guardedFetch(): typeof fetch | undefined {
  if (resolved.problem === null) return undefined; // the client's default (the global fetch)
  return (async () => { throw new Error('insecure_server_address'); }) as unknown as typeof fetch;
}

/** R4b: the keystore seam other modules share (push registration id, workstation profiles) - same rules as the
 *  session secrets: expo-secure-store on native, memory only on the web test target. */
export function keystoreGetAsync(key: string): Promise<string | null> { return secretGet(key); }

export function keystoreSetAsync(key: string, value: string): Promise<void> { return secretSet(key, value); }

export function keystoreDeleteAsync(key: string): Promise<void> { return secretDelete(key); }

async function secretGet(key: string): Promise<string | null> {
  if (Platform.OS === 'web') return webSecrets.get(key) ?? null;
  const SecureStore = requireSecureStore();
  return SecureStore.getItemAsync(key);
}

async function secretSet(key: string, value: string): Promise<void> {
  if (Platform.OS === 'web') { webSecrets.set(key, value); return; }
  const SecureStore = requireSecureStore();
  await SecureStore.setItemAsync(key, value, { keychainAccessible: SecureStore.WHEN_UNLOCKED_THIS_DEVICE_ONLY });
}

async function secretDelete(key: string): Promise<void> {
  if (Platform.OS === 'web') { webSecrets.delete(key); return; }
  const SecureStore = requireSecureStore();
  await SecureStore.deleteItemAsync(key);
}

/** Review fix (verify_779a03b A1): the DEVICE ROW id the sign-in returned (tokens.deviceId), which the server
 *  matches a signature attestation against - NOT the install id. Survives a restart via the keystore. */
export async function deviceRowIdAsync(): Promise<string | null> {
  return deviceIdCache ?? await secretGet(Keys.deviceId);
}

/** The per-install id, created once at first run (DR-1). */
export async function installIdAsync(): Promise<string> {
  const existing = await secretGet(Keys.installId);
  if (existing) return existing;
  const fresh = uuidV7();
  await secretSet(Keys.installId, fresh);
  return fresh;
}

/**
 * W4b (MOB-23-AC1): the INSTALLED app's version - a build-time EXPO_PUBLIC_APP_VERSION when one is set, else the app's own
 * config through expo-constants (the store build's nativeApplicationVersion, else expoConfig.version = app.json
 * "version"); '0.1.0' only when neither can be read.
 */
export function appVersion(): string {
  const fromEnv = process.env.EXPO_PUBLIC_APP_VERSION;
  if (typeof fromEnv === 'string' && fromEnv.length > 0) return fromEnv;
  try {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const mod = require('expo-constants') as { default?: ConstantsShape } & ConstantsShape;
    const c: ConstantsShape = mod.default ?? mod;
    const native = c.nativeApplicationVersion;
    if (Platform.OS !== 'web' && typeof native === 'string' && native.length > 0) return native;
    const configured = c.expoConfig?.version;
    if (typeof configured === 'string' && configured.length > 0) return configured;
    if (typeof native === 'string' && native.length > 0) return native;
  } catch {
    // no constants module (a bare test build): the placeholder below
  }
  return '0.1.0';
}

type ConstantsShape = { nativeApplicationVersion?: string | null; expoConfig?: { version?: string } | null };

export function requestContext(): RequestContext {
  return {
    appVersion: appVersion(),
    platform: Platform.OS === 'ios' ? 'ios' : Platform.OS === 'android' ? 'android' : 'web',
    deviceId: deviceIdCache ?? undefined, // review fix R1b-6 (MR8-06): the authenticated install id rides every call
  };
}

/** Loads the cached context from the keystore after an app restart (kicked off at module load and before refresh). */
export async function primeRequestContextAsync(): Promise<void> {
  deviceIdCache ??= await secretGet(Keys.deviceId);
  signedInUserId ??= await grantUserIdAsync(); // app restart: the grant names who is signed in (offline unlock too)
  if (kind === null) {
    const stored = await secretGet(Keys.kind);
    if (stored === 'badge' || stored === 'password') kind = stored;
  }
}

void primeRequestContextAsync().catch(() => undefined); // app restart: the device id header returns without waiting for a sign-in

export function tokenSource(): TokenSource {
  return {
    access: () => accessToken,
    refresh: () => refreshAsync(),
  };
}

// review fix R1b-6: ONE shared client with a context PROVIDER, so the clock offset learned from a Date header and
// the device id learned at sign-in persist across calls (MB-7, MR8-06).
let shared: ApiClient | null = null;

export function client(): ApiClient {
  shared ??= new ApiClient(ApiBase, requestContext, tokenSource(), guardedFetch());
  return shared;
}

function deviceInfo(installId: string) {
  return {
    installId,
    platform: requestContext().platform,
    appVersion: requestContext().appVersion,
    osVersion: String(Platform.Version ?? ''),
  };
}

/** R4b MOB-22: the organization code the last successful sign-in used (a workstation's badge form reuses it). */
export async function lastOrganizationAsync(): Promise<string | null> {
  return secretGet(Keys.organization);
}

async function rememberOrganizationAsync(organization: string): Promise<void> {
  if (organization.trim().length > 0) await secretSet(Keys.organization, organization.trim());
}

export async function signInAsync(organization: string, email: string, password: string): Promise<SignInStep> {
  const installId = await installIdAsync();
  pendingIdentity = { email: email.trim().toLowerCase(), organization: organization.trim().toLowerCase() };
  const res = await client().post<{ status: string; ticket?: string; methods?: string[]; tokens?: MobileTokens }>(
    '/api/v1/mobile/auth/sign-in', { organization, email, password, device: deviceInfo(installId) });
  if (res.kind !== 'ok') { pendingIdentity = null; return { status: 'failed' }; } // W6-F (K8-108 #5)
  if (res.body.status === 'signed_in' && res.body.tokens) {
    await emitAwaited(beforeSessionChangeListeners);
    await setKindAsync('password');
    await rememberOrganizationAsync(organization);
    await acceptTokensAsync(res.body.tokens, pendingIdentity, true);
    await registerDeviceAsync(); // review fix R1b-5: BOTH sign-in paths register, or the device secret never exists
    await emitAwaited(sessionStartedListeners);
    return { status: 'signed_in' };
  }

  if (res.body.status === 'mfa_required' && res.body.ticket) {
    return { status: 'mfa_required', ticket: res.body.ticket, methods: res.body.methods }; // kept for the MFA step only
  }

  pendingIdentity = null; // W6-F (K8-108 #5): every other non-signed-in outcome forgets what was typed
  return { status: res.body.status as SignInStep['status'] } as SignInStep;
}

export async function verifyMfaAsync(ticket: string, code?: string, recoveryCode?: string): Promise<SignInStep> {
  const installId = await installIdAsync();
  const res = await client().post<{ status: string; tokens?: MobileTokens }>(
    '/api/v1/mobile/auth/mfa/verify', { ticket, code, recoveryCode, device: deviceInfo(installId) });
  if (res.kind !== 'ok' || res.body.status !== 'signed_in' || !res.body.tokens) return { status: 'failed' };
  await emitAwaited(beforeSessionChangeListeners);
  await setKindAsync('password');
  await acceptTokensAsync(res.body.tokens, pendingIdentity, true);
  await registerDeviceAsync(); // review fix R1b-5: registration lives at the session seam, not in a screen
  await emitAwaited(sessionStartedListeners);
  return { status: 'signed_in' };
}

/**
 * R4b PLT-53-R8 (MOB-22): badge + PIN on the device - POST /mobile/auth/badge {organization, code, pin, device}.
 * Every refusal is the server's generic 401 -> 'failed' (a wrong PIN and an unknown badge read the same); a locked
 * badge (423) -> 'locked'; success accepts the tokens like the password path and sessionKind() answers 'badge'.
 */
export async function badgeSignInAsync(organization: string, code: string, pin: string): Promise<SignInStep> {
  const installId = await installIdAsync();
  pendingIdentity = null; // W6-F (K8-108 #5): a badge sign-in never inherits an identity typed at a password step
  const res = await client().send<{ status: string; tokens?: MobileTokens }>(
    'POST', '/api/v1/mobile/auth/badge', { body: { organization, code, pin, device: deviceInfo(installId) }, retryOn401: false });
  if (res.kind === 'problem' && res.status === 423) return { status: 'locked' };
  if (res.kind !== 'ok') return { status: 'failed' };
  if (res.body?.status === 'signed_in' && res.body.tokens) {
    await emitAwaited(beforeSessionChangeListeners);
    await setKindAsync('badge');
    await rememberOrganizationAsync(organization);
    await acceptTokensAsync(res.body.tokens, null, true);
    await registerDeviceAsync();
    await emitAwaited(sessionStartedListeners);
    return { status: 'signed_in' };
  }

  return { status: res.body?.status === 'locked' ? 'locked' : 'failed' };
}

/** R4b PLT-53-R8: how the live session was started - the operator's my day (badge) lists pre-use checks. */
export function sessionKind(): 'badge' | 'password' {
  return kind ?? 'password';
}

async function setKindAsync(next: 'badge' | 'password'): Promise<void> {
  kind = next;
  await secretSet(Keys.kind, next);
}

/** The signed-in user's id from the offline grant payload ({u, d, iat, exp}); null when there is no grant. */
export async function grantUserIdAsync(): Promise<string | null> {
  const grant = await secretGet(Keys.grant);
  return grant ? grantUser(grant) : null;
}

function grantUser(grant: string): string | null {
  try {
    const payload = JSON.parse(atobUrl(grant.split('.')[0])) as { u?: string };
    return typeof payload.u === 'string' && payload.u.length > 0 ? payload.u : null;
  } catch {
    return null;
  }
}

/** W1: the signed-in person's id, known synchronously once the session (or a restart's prime) has read the grant. */
export function currentUserId(): string | null { return signedInUserId; }

/** W1: the signed-in person's id after the restart prime has run (null = nobody signed in). */
export async function signedInUserIdAsync(): Promise<string | null> {
  await primeRequestContextAsync().catch(() => undefined);
  return signedInUserId;
}

export type LastUser = { id: string; email?: string; organization?: string };

/** W1 (MR8-17-AC3): who last held a session on this install - kept across sign-out, erased by a wipe. */
export async function lastUserAsync(): Promise<LastUser | null> {
  try {
    const raw = await secretGet(Keys.lastUser);
    const parsed = raw ? JSON.parse(raw) as Partial<LastUser> : null;
    return parsed !== null && typeof parsed.id === 'string' ? parsed as LastUser : null;
  } catch {
    return null;
  }
}

/** W1: every user id with a personal store partition on this install. */
export async function personalUsersAsync(): Promise<string[]> {
  try {
    const list = JSON.parse((await secretGet(Keys.personalUsers)) ?? '[]') as unknown;
    return Array.isArray(list) ? list.filter((x): x is string => typeof x === 'string') : [];
  } catch {
    return [];
  }
}

async function rememberUserAsync(id: string, typed: PendingIdentity | null): Promise<void> {
  const previous = await lastUserAsync();
  const identity = typed ?? {};
  // the MFA step carries no email: the password step's identity (same session start) still names this person
  const next: LastUser = { id, ...identity.email !== undefined ? { email: identity.email } : previous?.id === id && previous.email !== undefined ? { email: previous.email } : {},
    ...identity.organization !== undefined ? { organization: identity.organization } : previous?.id === id && previous.organization !== undefined ? { organization: previous.organization } : {} };
  pendingIdentity = null;
  await secretSet(Keys.lastUser, JSON.stringify(next));
  const users = await personalUsersAsync();
  if (!users.includes(id)) await secretSet(Keys.personalUsers, JSON.stringify([...users, id]));
}

/**
 * Completes registration (R8-40, K8-08): the device secret is returned exactly once and goes straight to the
 * keystore. Review fix R1b-5: a miss is VISIBLE (registrationPending) and retried, the signed-in state is never
 * lost over it, and a stored secret is never overwritten with nothing.
 */
export async function registerDeviceAsync(missingSecret = false): Promise<void> {
  const installId = await installIdAsync();
  // retryOn401: false - registration runs right after tokens were accepted, and the retry seam also runs
  // INSIDE refreshAsync, where a nested refresh would await its own in-flight promise (deadlock)
  const res = await client().send<{ deviceId: string; deviceSecret?: string }>(
    'POST', '/api/v1/mobile/devices',
    { body: missingSecret ? { device: deviceInfo(installId), missingSecret: true } : { device: deviceInfo(installId) }, operationId: uuidV7(), retryOn401: false });
  if (res.kind === 'ok') {
    registrationPending = false;
    if (res.body.deviceSecret) await secretSet(Keys.deviceSecret, res.body.deviceSecret);
    return;
  }

  registrationPending = true;
  log('device.registration_pending', { status: res.kind === 'problem' ? res.status : 0 });
}

/** Whether the one-time registration still needs to complete (device screen note; retried on the next sign-in). */
export function deviceRegistrationPending(): boolean { return registrationPending; }

/**
 * Review fix 2 (verify_f3f6ad0 #4): pending is derived from STORAGE (no stored device secret), never from the
 * in-memory flag, which an app restart loses. Called from the real seams: after every successful refresh and from
 * the app entry while signed in - so a registration missed at sign-in (dead zone, 5xx) completes without the user
 * signing in again, and the R2 quarantine intake always has its credential.
 */
export function retryDeviceRegistrationAsync(): Promise<void> {
  // fix 3 (74739ad #2 residual): single-flight - parallel seams (refresh + app entry) share one POST
  registrationInFlight ??= (async () => {
    try {
      if (await secretGet(Keys.deviceSecret)) return; // registered: the server would answer no secret anyway
      // 74739ad #1 (RS, decided: server-side rotate): the server re-issues the secret for the bearer's OWN install
      // when the client states it holds none - a lost registration answer never strands the quarantine credential
      await registerDeviceAsync(true);
    } finally {
      registrationInFlight = null;
    }
  })();
  return registrationInFlight;
}

/**
 * W6-F (K8-108 #5): `identity` is the one typed at THIS session's password step (password and MFA paths only) - a badge
 * sign-in and a token refresh pass none, so they can never record an identity someone else typed earlier.
 */
async function acceptTokensAsync(tokens: MobileTokens, identity: PendingIdentity | null = null, realSignIn = false): Promise<void> {
  accessToken = tokens.accessToken;
  await secretSet(Keys.refresh, tokens.refreshToken);
  await secretSet(Keys.deviceId, tokens.deviceId);
  await secretSet(Keys.grant, tokens.offlineGrant);
  await secretSet(Keys.grantStoredAt, String(Math.floor(Date.now() / 1000))); // K8-117 (1)
  const org = grantClaims(tokens.offlineGrant)?.o; // K8-130: this session's organization, from the server's own answer
  if (typeof org === 'string' && org.length > 0) await secretSet(Keys.orgId, org);
  refusedRefreshToken = null; // W6-I: new tokens end a refusal
  refusedReason = null; // K8-136 F1: and its reason
  // K8-136 F6: the grant the server just issued carries the server's own time - a saved bound ahead of it is reset
  const issuedAt = grantClaims(tokens.offlineGrant)?.iat;
  if (typeof issuedAt === 'number') await serverClock.anchorAsync(issuedAt);
  const who = grantUser(tokens.offlineGrant);
  if (who !== null) {
    signedInUserId = who;
    await rememberUserAsync(who, identity);
  }
  deviceIdCache = tokens.deviceId; // review fix R1b-6: the device row id rides X-Device-Id (server overrides with the authenticated install for bearer audits, K8-19)
  // fix 3 / K8-119 EXTRA: onSignedIn is the REAL online sign-in signal (password, MFA, badge) - the app lock resets its PIN
  // counters on it (MOB-19-AC3, R8-24); a token refresh accepts tokens too but never announces a sign-in
  if (realSignIn) emit(signedInListeners);
  log('auth.signed_in');
}

/**
 * W6-I (K8-116 (2), MOB-21-AC4): the refresh token the server last REFUSED. A refused token is never presented again (it
 * cannot become valid): every later refresh answers null at once, with no request - so a deactivated user's phone does
 * not loop 401 on /mobile/auth/refresh. A sign-in stores a new token, which ends the refusal.
 */
let refusedRefreshToken: string | null = null;

/** W6-I: true while the stored refresh token is one the server refused (online sign-in needed; nothing is retried). */
export function refreshRefused(): boolean {
  return refusedRefreshToken !== null;
}

/**
 * K8-136 F1 (CSE final review, signatures): WHY the server refused the refresh. Only the two codes the server names on the
 * 401 of POST /mobile/auth/refresh (MobileRefreshRefusal) mean the person or the device is gone - user_deactivated,
 * device_revoked; every other refusal (idle or absolute expiry while offline, the IP allow-list, an administrator ending
 * the session, a sign-out elsewhere) is sign_in_again: the entries stay on the device and are sent after the sign-in.
 * Null while nothing is refused (a sign-in clears it with the refusal).
 */
export type RefreshRefusalReason = 'user_deactivated' | 'device_revoked' | 'sign_in_again';
let refusedReason: RefreshRefusalReason | null = null;

export function refreshRefusedReason(): RefreshRefusalReason | null {
  return refusedRefreshToken !== null ? refusedReason : null;
}

/** Single-flight refresh (F8): every caller after the first awaits the same promise; null = online re-auth needed. */
export function refreshAsync(): Promise<string | null | 'unreachable'> {
  refreshInFlight ??= (async () => {
    let refreshed = false; // K8-139: listeners run only after the single flight has settled (their own calls may refresh)
    try {
      await primeRequestContextAsync();
      const refreshToken = await secretGet(Keys.refresh);
      const deviceId = await secretGet(Keys.deviceId);
      if (refreshToken !== null && refreshToken === refusedRefreshToken) {
        accessToken = null;
        return null; // W6-I: the server already refused this token - never asked again (no loop)
      }

      if (!refreshToken || !deviceId) {
        // fix 3 (74739ad #5): a keystore the OS evicted ends the bearer too - never a live token over a dead
        // keystore (my-day would Retry-loop its 401 forever instead of routing to sign-in)
        accessToken = null;
        return null;
      }
      const bare = new ApiClient(ApiBase, requestContext, { access: () => null, refresh: async () => null });
      const res = await bare.post<{ status: string; tokens?: MobileTokens }>(
        '/api/v1/mobile/auth/refresh', { refreshToken, deviceId });
      // review fix R1b-2: a dead zone, captive portal, 429 or 5xx is TRANSIENT - the session state is kept and the
      // caller retries (F6); only a definite server refusal (4xx problem) ends the access token.
      if (res.kind === 'network' || (res.kind === 'problem' && (res.status === 429 || res.status >= 500))) {
        log('auth.refresh_unreachable', { status: res.kind === 'problem' ? res.status : 0 });
        return 'unreachable';
      }

      if (res.kind !== 'ok' || !res.body.tokens) {
        log('auth.refresh_refused', { status: res.kind === 'problem' ? res.status : 0 });
        accessToken = null;
        refusedRefreshToken = refreshToken; // W6-I: a definite refusal - this token is not presented again
        const code = res.kind === 'problem' ? res.problem.code : undefined;
        refusedReason = code === 'user_deactivated' || code === 'device_revoked' ? code : 'sign_in_again'; // K8-136 F1
        return null;
      }

      await acceptTokensAsync(res.body.tokens);
      try {
        await retryDeviceRegistrationAsync(); // review fix 2 #4: a missed registration completes on the next refresh
      } catch {
        log('device.registration_pending', { status: 0 }); // never fails a successful refresh
      }

      refreshed = true;
      return accessToken;
    } finally {
      refreshInFlight = null;
      if (refreshed) emit(tokensRefreshedListeners);
    }
  })();
  return refreshInFlight;
}

export async function signOutAsync(): Promise<void> {
  takePendingLink(); // K8-82 a9: a held link is dropped first, so even a failed sign-out call never leaves it for the next person
  await emitAwaited(beforeSignOutListeners); // R4b MOB-14: the push registration goes BEFORE the bearer ends
  const refreshToken = await secretGet(Keys.refresh);
  await client().post('/api/v1/mobile/auth/sign-out', { refreshToken });
  accessToken = null;
  signedInUserId = null;
  await secretDelete(Keys.refresh);
  await secretDelete(Keys.grant);
  await secretDelete(Keys.grantStoredAt);
  emit(signedOutListeners); // fix 3 (#4): the sync loop stops; the queue is KEPT (D32)
  log('auth.signed_out'); // wipe is a separate explicit act
}

export function hasAccess(): boolean { return accessToken !== null; }

/**
 * R4b MOB-20-AC4 / R8-41: the device holds NO keystore data after a wipe - refresh token, device id, device secret,
 * offline grant, install id, session kind, the PIN verifier and counters, the push registration and every
 * workstation profile entry. The access token ends too. (The store key stays: the store itself was wiped first and
 * stays usable, K8-21.)
 */
export async function eraseDeviceKeysAsync(): Promise<void> {
  const personal = await personalUsersAsync(); // read BEFORE the erase: each personal partition's key goes too
  accessToken = null;
  deviceIdCache = null;
  kind = null;
  signedInUserId = null;
  const keys = new Set<string>([...Object.values(Keys), ...OtherDeviceKeys]);
  const partitionUsers: string[] = [];
  for (const userId of personal) {
    keys.add(partitionKeyName(userId));
    keys.add(`ww.pin.verifier.${userId}`); // W6-F M2: each person's own PIN verifier
    partitionUsers.push(userId);
  }
  try {
    const profiles = JSON.parse((await secretGet('ww.ws.profiles')) ?? '[]') as { userId?: string }[];
    for (const p of Array.isArray(profiles) ? profiles : []) {
      if (typeof p.userId !== 'string') continue;
      keys.add(`ww.ws.pin.${p.userId}`);
      keys.add(`ww.pin.verifier.${p.userId}`);
      keys.add(`ww.ws.pin_state.${p.userId}`); // W6-F M3: the profile's signing-PIN throttle
      keys.add(partitionKeyName(p.userId)); // K8-66 (8): every partition's own store key
      partitionUsers.push(p.userId);
    }
  } catch {
    // an unreadable profile list: its own key is still erased below
  }

  for (const key of keys) {
    try {
      await secretDelete(key);
    } catch {
      log('device.erase_failed', { reason: 'keystore' }); // never stops the erase of the others
    }
  }

  for (const key of [...webSecrets.keys()]) if (key.startsWith('ww.')) webSecrets.delete(key);
  if (Platform.OS === 'web') {
    // K8-66 S7: a web partition's key lives inside its own IndexedDB - the database goes with it
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const { deleteWebPartitionAsync } = require('../store/web') as typeof import('../store/web');
    for (const userId of new Set(partitionUsers)) await deleteWebPartitionAsync(userId).catch(() => undefined); // W5b: once each (a second delete queues behind the first)
  }

  log('device.keys_erased');
}

/**
 * R2 (MOB-21): the grant's {iat, exp} seconds for the unlock check (grantState); null = no grant = expired.
 * K8-117 (1): storedAt is the device clock recorded when the grant was stored (absent for a grant stored before it).
 * K8-130 (MOB-21-AC3, forks (2)/(4)): null (= EXPIRED) unless the stored grant's ES256 signature verifies against the
 * PINNED key - an edited grant (iat and exp together included), no signature, an unknown kid or no pinned key fail closed.
 * The K8-117 bound in grantState stays the second, independent check.
 */
export async function offlineGrantPayloadAsync(): Promise<{ iat: number; exp: number; storedAt?: number } | null> {
  const grant = await secretGet(Keys.grant);
  if (!grant) return null;
  try {
    if (!(await verifyGrantSignatureAsync(grant, await pinnedGrantKeyAsync()))) {
      log('auth.grant_unverified'); // no token text: the grant reads expired
      return null;
    }

    const payload = grantClaims(grant) as { u?: unknown; d?: unknown; o?: unknown; iat?: number; exp?: number } | null;
    if (payload === null || typeof payload.iat !== 'number' || typeof payload.exp !== 'number') return null;
    if (!(await claimsNameThisSessionAsync(payload))) {
      log('auth.grant_other_session'); // a genuine grant issued to another user, device or organization: expired
      return null;
    }
    const storedAt = Number(await secretGet(Keys.grantStoredAt).catch(() => null) ?? NaN);
    return Number.isFinite(storedAt) && storedAt > 0 ? { iat: payload.iat, exp: payload.exp, storedAt } : { iat: payload.iat, exp: payload.exp };
  } catch {
    return null;
  }
}

/**
 * K8-130 claims check (QA finding): the signed u (user), d (device row id = tokens.deviceId) and o (organization) must
 * name THIS device's own session - the last signed-in user, the stored device id and the organization id recorded at the
 * online sign-in. A value the session holds and the grant does not match (or omits) reads EXPIRED. A session value that
 * is not in the keystore is not compared (every online sign-in stores all three beside the grant, acceptTokensAsync).
 */
async function claimsNameThisSessionAsync(claims: { u?: unknown; d?: unknown; o?: unknown }): Promise<boolean> {
  const [user, device, org] = await Promise.all([lastUserAsync(), secretGet(Keys.deviceId), secretGet(Keys.orgId)]);
  const same = (claim: unknown, own: string | null | undefined) =>
    own === null || own === undefined || own === '' || (typeof claim === 'string' && claim.toLowerCase() === own.toLowerCase());
  return same(claims.u, user?.id) && same(claims.d, device) && same(claims.o, org);
}

/** The offline grant's readable payload (D4): the app checks expiry; the server re-authorises every write at apply. */
export async function offlineGrantExpiryAsync(): Promise<Date | null> {
  const grant = await secretGet(Keys.grant);
  if (!grant) return null;
  try {
    const payload = JSON.parse(atobUrl(grant.split('.')[0]));
    return typeof payload.exp === 'number' ? new Date(payload.exp * 1000) : null;
  } catch {
    return null;
  }
}

function atobUrl(part: string): string {
  const b64 = part.replace(/-/g, '+').replace(/_/g, '/');
  const pad = b64 + '='.repeat((4 - (b64.length % 4)) % 4);
  if (typeof atob === 'function') return atob(pad);
  // Jest/node fallback without the DOM atob: decode via the runtime Buffer when present
  const buffer = (globalThis as { Buffer?: { from(s: string, enc: string): { toString(enc: string): string } } }).Buffer;
  if (buffer) return buffer.from(pad, 'base64').toString('utf8');
  throw new Error('no base64 decoder available');
}

/** UUIDv7 (time-ordered): the op and record id convention of the whole system. */
export function uuidV7(): string {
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

// lazy CJS require: Metro bundles it statically, Jest can mock it, and no dynamic-import callback is needed
function requireSecureStore(): typeof import('expo-secure-store') {
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  return require('expo-secure-store');
}
