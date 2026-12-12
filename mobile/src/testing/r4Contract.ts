// Run 8 R4b (QA Engineer, tests first): the ONE place the R4b MOBILE module contracts are written down, the
// r2Contract.ts / r3Contract.ts precedent. The tests load each not-yet-existing module through `load()`, which turns a
// missing module into a NAMED red reason ("not implemented: ../push/registration arrives in R4 (MOB-14)") instead of a
// compile error or a skip. Every other import error is rethrown untouched, so a real defect is never masked.
// The Developer rules on any name difference at round time and updates THIS file only (the R8Support.cs precedent).
//
// Contract assumptions (each lives here once; grounded on disk, open questions flagged in the QA report):
// Q1  ../push/registration (MOB-14, R8-46, MOB-29 DE8c a)
//       registerPushAsync({provider?}) asks the OS permission (expo-notifications getPermissionsAsync, then
//       requestPermissionsAsync when not granted), gets the token for the provider - 'expo' getExpoPushTokenAsync,
//       'fcm_apns' getDevicePushTokenAsync (NEVER the Expo token service: that host is a third party, AC1) - and
//       registers it with the licensee server ONLY: POST /api/v1/mobile/push/registrations {deviceId (the DEVICE ROW
//       id, session deviceRowIdAsync), provider, token, platform} through the session client.
//       AMENDED by K8-63(2)/(3): the provider defaults to GET /api/v1/mobile/config `pushProvider` (fake | expo |
//       fcm_apns | cw_relay; null while the organization has push off -> {status:'not_requested'}, nothing asked or
//       sent). NO build variable decides it (the earlier EXPO_PUBLIC_PUSH_PROVIDER pin is withdrawn). Token source:
//       expo -> getExpoPushTokenAsync; fcm_apns / cw_relay -> getDevicePushTokenAsync (getExpoPushTokenAsync NEVER
//       called); fake -> NO OS token API at all (a local fake token may be registered with provider 'fake').
//       Denied permission -> {status:'denied'}, nothing posted. The answered registration id is kept in
//       expo-secure-store so a sign-out after a restart can still unregister it.
//       watchPushToken({provider?}) subscribes expo-notifications addPushTokenListener; a CHANGED token re-registers
//       (POST again with the new token); the same token posts nothing. Returns the unsubscribe.
//       unregisterPushAsync() POST /api/v1/mobile/push/registrations/{id}/unregister of the stored id (client.send 'POST').
//       K8-124 (disclosed): DELETE route replaced by POST .../unregister (PLT-23 AC2).
//       Was: unregisterPushAsync() DELETE /api/v1/mobile/push/registrations/{id} of the stored id (client.send 'DELETE').
//       WIRING (mockup scr-mob-settings note "asked at first sign-in"): a successful sign-in registers when the config
//       names a provider (none when pushProvider is null); the
//       sign-out unregisters BEFORE the bearer ends (the unregister POST precedes POST /mobile/auth/sign-out; was: the DELETE precedes).
// Q2  ../push/router (MOB-14-AC2/AC3, R8-48, R8-45)
//       notificationIdOf(notificationOrResponse) -> the payload's notificationId when it is a UUID, else null; NOTHING
//       else in the payload is read (text, url, route, deep link, screen are ignored).
//       createNotificationRouter({isLocked, navigate}) -> {handle(response), unlocked()}: unlocked app -> navigate(
//       {pathname:'/notifications/[id]', params:{id}}); locked app -> navigate('/unlock') FIRST and the detail opens
//       only on unlocked(); no usable id -> never a detail route and never a payload value.
//       foregroundBehavior() -> the expo-notifications handler result; shouldSetBadge is ALWAYS false (R8-45).
//       WIRING: the root layout registers setNotificationHandler(foregroundBehavior) and an
//       addNotificationResponseReceivedListener that hands the response to the router (the locked app goes to /unlock).
// Q3  ../device/report (MOB-23, K8-54 a, K8-57 1)
//       deviceReportBody({deviceName, osVersion, appVersion, build, unsyncedCount}) -> EXACTLY the five
//       UpdateOwnDeviceRequest members (MobileContracts.cs line 39); deviceName at most 100 characters; NEVER a mode,
//       secret or token. unsyncedCount(ops) counts the ops still held on the device (every state but applied and
//       withdrawn). syncRunReport({startedAt, appVersion, before, after}) -> ReportSyncRunRequest (applied, conflicts,
//       rejected, quarantined, withdrawn = ops that ENTERED that state during the run; unsyncedAfter; result
//       'completed' when nothing is left held, else 'partial' - MobileSyncService.cs line 61 vocabulary).
//       reportDeviceAsync({unsyncedCount}) PUT /api/v1/mobile/devices/{device row id} with deviceReportBody; the
//       name defaults to expo-device modelName.
//       WIRING: the sync runtime, after a pass, POSTs /api/v1/mobile/sync/runs and PUTs /api/v1/mobile/devices/{id}.
// Q4  ../device/secretClient (R8-40, DS2) deviceSecretSendAsync(method, path, body?) -> the client's ApiResult; sends
//       X-Device-Id (device row id) + X-Device-Secret (keystore 'ww.device.secret'), NEVER an Authorization header,
//       to the same ApiBase as the session client. No secret stored -> {kind:'problem', status:401} without a send.
// Q5  ../device/intake (MR8-15, K8-54 a, K8-60) quarantineEnvelope(op) -> EXACTLY {opId, kind, method, path, body,
//       occurredAt, clientTime} (QuarantineEnvelope, MobileSyncContracts.cs line 53 - never userId/deviceId/state).
//       sendToIntakeAsync(ops) POSTs /api/v1/mobile/sync/quarantine {items} through deviceSecretSendAsync, at most 20
//       items per call (MobileQuarantineService DefaultPerMinute), and answers {sent: string[] (opIds the server
//       took), failed: string[]}.
// Q6  ../queue createQueue gains OPTIONAL members (additive; every R2/R3 test stays as it is):
//       refresh?: () => Promise<boolean | 'device_revoked'>; intake?: (ops: QueueOp[]) => Promise<{sent, failed}>.
//       K8-60: a 401 whose refresh answers 'device_revoked' sends the op AND every other held unsent op (queued,
//       needs_attention, blocked_auth) to intake; each op the intake took becomes 'quarantined' (lastErrorCode
//       'device_revoked'); an op the intake did not take is NEVER dropped and NEVER parked in blocked_auth - it stays
//       retryable (queued with backoff) and a later drain tries again. A refresh that SUCCEEDS retries as today.
//       WIRING: the runtime's refresh answers 'device_revoked' when the session refresh is refused (null) AND the
//       device-secret status poll answers revoked | wipe_requested | wipe_acknowledged; its intake is Q5.
// Q7  ../device/wipe (MOB-20, R8-41, K8-57 3, K8-61 3)
//       pollDeviceStatusAsync() -> DeviceStatusView {status ok|revoked|wipe_requested|wipe_acknowledged, finalSync,
//       finalSyncWindowSeconds} via GET /api/v1/mobile/devices/{id}/status (Q4), or null when it cannot be read.
//       createWipeHandler({store, queue, syncNow, intake, report, eraseKeys, onWiped?, now?, sleep?}).handle(view):
//         ok -> 'none', nothing touched.
//         wipe_requested + finalSync -> report('wipe_acknowledged', unsynced), then syncNow passes while held ops
//           remain AND the window (finalSyncWindowSeconds) has not passed (sleep between passes), then the held rest
//           goes to intake, then store.wipe(), then report('wiped', count NOT taken by the server), then eraseKeys(),
//           then onWiped(). Answers 'wiped'.
//         wipe_requested + !finalSync ("wipe now") -> NO syncNow; held ops to intake; wipe; report; erase. 'wiped'.
//         revoked -> held ops to intake (K8-60); answers 'revoked'.
//       report(state, unsyncedCount) is POST /api/v1/mobile/devices/{id}/status (Q4) in the running app.
//       ../auth/session eraseDeviceKeysAsync(): every 'ww.' keystore entry is gone (refresh, device id, device
//       secret, offline grant, install id, PIN verifier and counters) - R8-41 "holds no data".
//       WIRING: the runtime polls the status each pass; wipe_requested ends with the store wiped and router.replace('/wipe').
// Q8  ../workstation (MOB-22, PLT-53-R8, R8-42, K8-47)
//       MaxProfiles = 20 (R8-42). createWorkstation({openStore(userId), storage {get,set,delete}, idleMinutes,
//       now?, onIdle?}) -> {
//         signIn({userId, displayName}) -> {ok:true, store} (that user's OWN partition store) | {ok:false, message}
//           (a 21st distinct profile is refused; an existing profile always signs in again);
//         current() -> {userId, displayName} | null; profiles() -> [{userId, displayName, unsynced}];
//         removeProfile(userId) -> {ok:true} | {ok:false, message}: refused while the user's partition holds unsynced
//           entries, message EXACTLY "<n> entries are waiting" ("1 entry is waiting") (MOB-22-AC4);
//         touch(); tick() -> past idleMinutes without touch: current() becomes null and onIdle() fires (AC2);
//         setPinAsync(userId, pin); verifyPinAsync(userId, pin) -> boolean - one user's PIN never verifies another (MOB-18).
//       }. workstation() -> the running app's ONE instance (the scr-mob-workstation screen reads it).
//       idleMinutes is the caller's (GET /mobile/config workstationIdleMinutes - no number of the device's own, R8-43).
//       ../workstation/badge parseBadge(raw) -> the canonical 20-character Crockford code from "WWB:<code>", the grouped
//       printed form or a typed code (case, dashes, spaces ignored; O->0, I/L->1 - BadgeService.cs BadgeCodes), else null
//       (an asset label, a URL, a short code). NOT "B-20417" (the mockup's sample is not the badge format, SA-4).
// Q8b K8-63(4) WORKSTATION PARTITIONS (design ruling): ../store/factory createStoreAsync(o?: {userId?}) - with a
//       userId it opens THAT user's own LocalStore (native: a separate encrypted sqlite file named by the user id,
//       its own keystore key; Jest: one MemoryStore per userId for the process, so a user returns to their data);
//       without one the personal store is unchanged ('wrenchwell.db'). SqliteStore takes the same {userId?}.
//       The running workstation's openStore is createStoreAsync({userId}). WIRING: the sync runtime opens the ACTIVE
//       user's store - it reads ../workstation workstation().current() and passes {userId}; a switched user gets
//       their own world (store suite partition-r4.test.ts, runtime-r4.test.ts).
//       GET /api/v1/mobile/config gains `mode` (personal | workstation) and `pushProvider` (K8-63 2) - the app reads
//       both there; workstationIdleMinutes is the idle value (5 seeded, admin-set).
// Q9  ../auth/session additions: badgeSignInAsync(organization, code, pin) -> SignInStep via POST
//       /api/v1/mobile/auth/badge {organization, code, pin, device}; 401 -> {status:'failed'}, 423 -> {status:'locked'};
//       signed_in accepts the tokens like signInAsync and sessionKind() answers 'badge' (else 'password').
//       apiBaseProblem() -> "This build needs an https server address" for a RELEASE build (__DEV__ false) whose
//       EXPO_PUBLIC_API_BASE is not https (localhost included, R8-49), else null; importing the session NEVER throws
//       (K8-54 c); with a problem nothing is sent. eraseDeviceKeysAsync() - Q7.
// Q10 Screens (expo-router routes, tests in src/screens-tests): settings/notifications.tsx (scr-mob-push-prefs),
//       notifications/index.tsx (scr-mob-notifications), notifications/[id].tsx (detail: GET /api/v1/notifications/{id},
//       404 -> "Notification not found"), settings/device.tsx (scr-mob-device), wipe.tsx (scr-mob-wipe),
//       workstation.tsx (scr-mob-workstation: user picker + badge sign-in). Test ids pinned in the suites:
//       ww-push-toggle-<typeCode> (Switch), ww-badge-code, ww-badge-pin, ww-device-remove, ww-profile-remove-<userId>.
//       Operator my day (PLT-53-R8-AC1, K8-58): a 'badge' session's my-day lists GET /api/v1/mobile/preuse items
//       (PreuseCheckDue: pmName, assetLabel, status) and never calls /api/v1/scheduling/my-day.
// Q11 R4b REVIEW FIX (K8-66, review 80bec08; QA pins, rename HERE only):
//   (1)+S1 ATTRIBUTION: an engine sends ONLY with its own partition user's bearer; a user switch stops the previous
//       engine and AWAITS its in-flight pass before the next user's tokens are accepted (asserted end-to-end by the
//       Authorization of every send, by partition - placement is the Developer's).
//   (2) a sign-in back into the same partition restarts its engine (the runtime learns it from syncWorldAsync or a
//       session listener - either passes).
//   (3)(4)+S5+S6 WIPE/REVOKE over ALL partitions: every partition's held ops reach the intake BEFORE 'wiped' is
//       reported; the 'wiped' count is the TRUE total not taken across all partitions (an unopenable partition counts,
//       at least 1); the envelope carries its partition user as `userId` (S4) - ../device/intake
//       quarantineEnvelope(op, author?) and sendToIntakeAsync(ops, {userId?}).
//   (5)+S2 ../workstation: the active user is PERSISTED; instance.restoreAsync() -> Profile | null restores it;
//       signOut() clears it persistently; deviceModeAsync() -> 'personal' | 'workstation' | null (the last mode the
//       config answered, persisted); a session on a workstation-mode device (badge or email) sets the active user from
//       GET /api/v1/auth/me {user:{id,name}}. app/index: a workstation device with a session (grant) but no
//       restorable user goes to /sign-in. wo/[id]/sign: a workstation signature with no signed-in user is refused and
//       unlockWithPinAsync (the device app-lock PIN) is never called.
//   (6)+S3 setWorkstationIdleMinutes(n) persists the last good value; null/garbage keeps it; with none ever read the
//       idle value is 5 (the seeded default); the singleton's idleMinutes() is never null.
//   (8)+S7 eraseDeviceKeysAsync erases every ww.store.key.<id>; removeProfile erases that profile's ww.store.key.<id>.
import type { LocalStore, QueueOp } from '../store/types';
import type { Queue, SendResult } from './r2Contract';

// Developer ruling at round time (R4b): the R4b suites write each module path RELATIVE TO THE TEST FILE
// ('../intake' from src/device/__tests__), unlike r2/r3Contract whose paths are relative to src/testing. A plain
// require() here resolved them against src/testing (src/intake, src/router ...) and every module suite stayed red for
// the wrong reason. load() now resolves a relative path against the CALLING test file's directory; the named red for a
// truly missing module and the rethrow of every other error are unchanged. (Screen suites in src/screens-tests resolve
// the same either way - that folder is a sibling of src/testing.)
function callerDir(): string | null {
  const lines = (new Error().stack ?? '').split('\n').slice(1);
  for (const line of lines) {
    const m = /((?:[A-Za-z]:)?[\\/][^():]*)\.[cm]?[jt]sx?:\d+:\d+/.exec(line);
    if (m === null || /[\\/]testing[\\/]r4Contract$/.test(m[1])) continue;
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    return (require('path') as { dirname(p: string): string }).dirname(m[1]);
  }

  return null;
}

export function load<T>(modulePath: string, entry: string): T {
  const dir = modulePath.startsWith('.') ? callerDir() : null;
  // eslint-disable-next-line @typescript-eslint/no-require-imports
  const resolved = dir !== null ? (require('path') as { resolve(...p: string[]): string }).resolve(dir, modulePath) : modulePath;
  try {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    return require(resolved) as T;
  } catch (e) {
    const err = e as { code?: string; message?: string };
    if (err.code === 'MODULE_NOT_FOUND' && (String(err.message).includes(`'${resolved}'`) || String(err.message).includes(`'${modulePath}'`))) {
      throw new Error(`not implemented: ${modulePath} arrives in R4 (${entry})`);
    }
    throw e;
  }
}

/** A named red for an export that does not exist yet on an EXISTING module (session.ts, queue). */
export function fn<T>(mod: unknown, name: string, entry: string): T {
  const f = (mod as Record<string, unknown>)[name];
  if (typeof f !== 'function') throw new Error(`not implemented: ${name} arrives in R4 (${entry})`);
  return f as T;
}

// ---------------------------------------------------------------- Q1 push registration
export type PushProvider = 'expo' | 'fcm_apns' | 'cw_relay' | 'fake';
export type PushRegistrationModule = {
  registerPushAsync(o?: { provider?: PushProvider }): Promise<
    { status: 'registered'; registrationId: string } | { status: 'denied' | 'not_requested' | 'failed' }>;
  watchPushToken(o?: { provider?: PushProvider }): () => void;
  unregisterPushAsync(): Promise<void>;
};

// ---------------------------------------------------------------- Q2 notification router
export type Href = string | { pathname: string; params: Record<string, string> };
export type PushRouterModule = {
  notificationIdOf(notificationOrResponse: unknown): string | null;
  createNotificationRouter(o: { isLocked: () => boolean; navigate: (href: Href) => void }): {
    handle(response: unknown): void | Promise<void>;
    unlocked(): void | Promise<void>;
  };
  foregroundBehavior(): { shouldSetBadge: boolean; shouldShowBanner?: boolean; shouldShowList?: boolean; shouldPlaySound?: boolean };
};

// ---------------------------------------------------------------- Q3 device report
export type DeviceReportBody = { deviceName: string | null; osVersion: string | null; appVersion: string; build: string; unsyncedCount: number };
export type SyncRunBody = {
  applied: number; conflicts: number; rejected: number; quarantined: number; withdrawn: number;
  unsyncedAfter: number; appVersion: string; result: 'completed' | 'partial' | 'failed'; startedAt: string;
};
export type DeviceReportModule = {
  deviceReportBody(o: { deviceName?: string | null; osVersion?: string | null; appVersion: string; build: string; unsyncedCount: number }): DeviceReportBody;
  unsyncedCount(ops: QueueOp[]): number;
  syncRunReport(o: { startedAt: string; appVersion: string; before: QueueOp[]; after: QueueOp[] }): SyncRunBody;
  reportDeviceAsync(o: { unsyncedCount: number }): Promise<void>;
};

// ---------------------------------------------------------------- Q4/Q5 device secret client + intake
export type ApiResultLike = { kind: 'ok'; status: number; body?: unknown } | { kind: 'problem'; status: number; problem?: unknown } | { kind: 'network'; error: string };
export type SecretClientModule = {
  deviceSecretSendAsync(method: string, path: string, body?: unknown): Promise<ApiResultLike>;
};
export type Envelope = { opId: string; kind: string; method: string; path: string; body: unknown; occurredAt: string; clientTime: string };
export type IntakeOutcome = { sent: string[]; failed: string[] };
export type IntakeModule = {
  quarantineEnvelope(op: QueueOp, author?: string): Envelope & { userId?: string };
  sendToIntakeAsync(ops: QueueOp[], o?: { userId?: string }): Promise<IntakeOutcome>;
};

// ---------------------------------------------------------------- Q6 queue (K8-60 additive options)
export type R4QueueModule = {
  createQueue(o: {
    store: LocalStore;
    send: (op: QueueOp) => Promise<SendResult>;
    refresh?: () => Promise<boolean | 'device_revoked'>;
    intake?: (ops: QueueOp[]) => Promise<IntakeOutcome>;
    now?: () => number;
    random?: () => number;
  }): Queue;
};

// ---------------------------------------------------------------- Q7 wipe
export type DeviceStatusView = { status: 'ok' | 'revoked' | 'wipe_requested' | 'wipe_acknowledged'; finalSync: boolean; finalSyncWindowSeconds: number };
export type WipeHandler = { handle(view: DeviceStatusView): Promise<'none' | 'wiped' | 'revoked'> };
export type WipeModule = {
  pollDeviceStatusAsync(): Promise<DeviceStatusView | null>;
  createWipeHandler(o: {
    store: LocalStore;
    queue: Queue;
    syncNow: () => Promise<void>;
    intake: (ops: QueueOp[]) => Promise<IntakeOutcome>;
    report: (state: 'wipe_acknowledged' | 'wiped', unsyncedCount: number) => Promise<unknown>;
    eraseKeys: () => Promise<void>;
    onWiped?: () => void;
    now?: () => number;
    sleep?: (ms: number) => Promise<void>;
  }): WipeHandler;
};

// ---------------------------------------------------------------- Q8 workstation
export type KeyValue = { get(key: string): Promise<string | null>; set(key: string, value: string): Promise<void>; delete(key: string): Promise<void> };
export type Workstation = {
  signIn(user: { userId: string; displayName: string }): Promise<{ ok: true; store: LocalStore } | { ok: false; message: string }>;
  current(): { userId: string; displayName: string } | null;
  profiles(): Promise<{ userId: string; displayName: string; unsynced: number }[]>;
  removeProfile(userId: string): Promise<{ ok: true } | { ok: false; message: string }>;
  touch(): void;
  tick(): void;
  setPinAsync(userId: string, pin: string): Promise<unknown>;
  verifyPinAsync(userId: string, pin: string): Promise<boolean>;
  signOut?(): void;
  restoreAsync?(): Promise<{ userId: string; displayName: string } | null>;
  idleMinutes?(): number | null;
};
export type WorkstationModule = {
  MaxProfiles: number;
  createWorkstation(o: {
    openStore: (userId: string) => Promise<LocalStore>;
    storage: KeyValue;
    idleMinutes: number;
    now?: () => number;
    onIdle?: () => void;
  }): Workstation;
  workstation(): Workstation;
  setWorkstationIdleMinutes?(minutes: number | null): void | Promise<void>;
  deviceModeAsync?(): Promise<'personal' | 'workstation' | null>;
};
export type BadgeModule = { parseBadge(raw: string): string | null };
export type StoreFactoryModule = { createStoreAsync(o?: { userId?: string }): Promise<LocalStore> };
export type SqliteModule = { SqliteStore: new (o?: { userId?: string }) => LocalStore };

/** A memory KeyValue for the workstation tests. */
export function memoryKeyValue(): KeyValue & { map: Map<string, string> } {
  const map = new Map<string, string>();
  return {
    map,
    get: async k => map.get(k) ?? null,
    set: async (k, v) => { map.set(k, v); },
    delete: async k => { map.delete(k); },
  };
}

/** A queue op in any resting state (fixture for the pure report/intake tests). */
export function opIn(opId: string, state: QueueOp['state'], o: Partial<QueueOp> = {}): QueueOp {
  return {
    opId, userId: 'u-1', deviceId: 'd-1', recordKey: 'wo-1', seq: 1, kind: 'time_entry', method: 'POST',
    path: '/api/v1/work-orders/wo-1/time', body: { id: opId, hours: 1 }, occurredAt: '2026-11-12T07:00:00.000Z',
    clientTime: '2026-11-12T07:00:00.000Z', state, attempts: 0, ...o,
  };
}

/** The five WOM-33-R8 push types (PushContracts.cs PushTypes.Allowed). */
export const PushTypeCodes = [
  'work_order_assigned', 'work_order_status_changed', 'work_order_approval_needed', 'work_order_overdue', 'work_order_emergency',
] as const;

/** InboxService.cs line 133/134: the server's two push notes. K8-62(7)/K8-63(1): the screen keys off the BOOLEAN
 *  PreferencesView.pushEnabled, never this text (the tests pair a contradicting note with the boolean to prove it). */
export const PushNoteDisabled = 'Push notifications are not available in this version.';
export const PushNoteEnabled = 'Push notifications go to the phones you have signed in on with the app.';
