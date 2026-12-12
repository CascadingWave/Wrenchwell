// Run 8 R2, hardened by review fix round 3 (verify_48f3a92 #4/#9, verify_74739ad #6): the ONE wired sync world of
// the running app - store + queue + ENGINE (started here, stopped at sign-out) over the real client (D9). The pull
// is cursor-driven and resumable: the cursor persists per collection in the local store, pages loop while full, and
// a failed apply never advances past the lost page. Screens read from here; tests build their own worlds.
// R4b WIRING: after every pass the runtime reports the run (POST /mobile/sync/runs) and the device (PUT
// /mobile/devices/{id}, never a mode), polls the device status with the device secret and runs the wipe handler; a
// 401 whose refresh is refused on a revoked/wiped device sends the held ops to the quarantine intake (K8-60); and on
// a workstation the world is the ACTIVE user's own partition (K8-63 4) - only that user's engine runs.
// K8-66 (1)+S1: before a new sign-in's tokens are accepted every engine stops and its pass in flight finishes, so no op
// of one partition ever leaves with another user's bearer; (2) a sign-in restarts the active partition's engine;
// (3)(4)+S5+S6 a wipe or revoke hands over EVERY partition (each under its own user, S4) before 'wiped' is reported.
import { Platform } from 'react-native';
import * as session from '../auth/session';
import { client, eraseDeviceKeysAsync, onSignedOut, refreshAsync, requestContext } from '../auth/session';
import { createQueue, heldForReviewWords, type IntakeOutcome, type Queue, type SendResult } from '../queue';
import { createSyncEngine, type Network, type SyncEngine } from './engine';
import { applyChanges, applyManifest } from './pull';
import { DownloadStateKey, downloadFilesAsync, FallbackStorageLimitMb, type DownloadState, type FilesManifest } from './files';
import { createStoreAsync } from '../store/factory';
import type { LocalStore, QueueOp } from '../store/types';
import { reportDeviceAsync, reportStoreDamagedAsync, reportSyncRunAsync, syncRunReport, unsyncedCount } from '../device/report';
import { sendToIntakeAsync } from '../device/intake';
import { createWipeHandler, pollDeviceStatusAsync, reportDeviceStatusAsync, type OtherPartition } from '../device/wipe';
import * as ws from '../workstation';
import { workstation } from '../workstation';
import { log } from '../diag/log';
import { resumePhotoUploads } from '../media/photoService';
import { readDecisionsAsync } from '../conflict/planner';
import { readQuarantineAsync } from './quarantine';

/** 74739ad #6: a busy store (another connection holds the file) surfaces - never a silent half-open world. */
export class StoreBusyError extends Error {
  constructor() { super('The local store is busy (another process holds it). Close other instances and try again.'); }
}

const PageSize = 500; // mirrors the server's full-page size: a full page means more waits behind it

/** W4a (MR8-11-AC5, K8-96 6): the person's local store failed its integrity check. The file is KEPT (preserved for the
 *  administrator, never wiped), no engine runs over it, and the screens say "Local data damaged: contact your
 *  administrator" instead of an empty list. The failed world stays cached for this app run: asking again never re-opens
 *  (and re-copies) the damaged file. */
export class StoreDamagedError extends Error {
  constructor() { super('Local data damaged: contact your administrator'); }
}

export const DamagedWords = 'Local data damaged: contact your administrator';

type World = { store: LocalStore; queue: Queue; engine: SyncEngine };


// K8-63(4): one world per store partition - '' is the personal store, otherwise the workstation user's id
const worlds = new Map<string, Promise<World>>();
let activeKey: string | null = null;
let ended = false; // a wipe or revoke ended this install's sync until the app restarts

/** The ACTIVE workstation user (null on a personal device). */
function activeUserId(): string | null {
  try {
    return workstation().current()?.userId ?? null;
  } catch {
    return null;
  }
}

/** K8-66 (5): a workstation-mode device (whether or not anybody is signed in). */
function workstationMode(): boolean {
  return typeof ws.deviceModeCached === 'function' && ws.deviceModeCached() === 'workstation';
}

/**
 * The world of the person using the app: the ACTIVE workstation profile's partition (K8-63 4), or - W1 (K8-85 item 3,
 * MR8-17-AC3) - on a PERSONAL phone the signed-in person's OWN partition (createStoreAsync({userId})), so one person's
 * queue and records are never another's. Nobody signed in on a personal phone: the unpartitioned store.
 */
export function syncWorldAsync(): Promise<World> {
  const wsUser = activeUserId();
  if (wsUser !== null || workstationMode()) return worldFor(wsUser);
  const s = session as Partial<typeof session>;
  const known = typeof s.currentUserId === 'function' ? s.currentUserId() : null;
  if (known !== null) return worldFor(known);
  if (typeof s.signedInUserIdAsync !== 'function') return worldFor(null); // older suites: a session seam without users
  // an app restart: the grant names the person once the keystore prime has run. W4b (K8-98 8): NOBODY signed in on a
  // personal phone builds NO world - no store is opened and no engine runs (a cold deep link while signed out used to
  // build the unpartitioned store and run sync passes with no session)
  return s.signedInUserIdAsync().then(
    id => (id !== null ? worldFor(id) : Promise.reject(new NoSessionError())),
    () => Promise.reject(new NoSessionError()));
}

/** W4b (K8-98 8): asked for the store with nobody signed in on a personal phone - nothing is opened, nothing syncs. */
export class NoSessionError extends Error {
  constructor() { super('Nobody is signed in on this device.'); }
}

/**
 * W1 (MR8-17-AC3; scr-mob-settings "Sign out with entries waiting"): on a PERSONAL phone a different person may not
 * sign in while the previous person's unsent entries wait on this install. Answers how many wait (0 = go ahead): the
 * same person (organization + email) always goes ahead and drains them. A workstation shares the device by design
 * (K8-65/K8-66 partitions), so it is never refused here.
 */
/** K8-88: the count of the previous person's unsent entries, or PreviousUserUnreadable (-1) when their partition
 *  cannot be read - the gate FAILS CLOSED then (a damaged, busy or failing partition never lets another person in). */
export const PreviousUserUnreadable = -1;

export async function previousUserWaitingAsync(organization: string, email: string): Promise<number> {
  if (workstationMode()) return 0;
  const s = session as Partial<typeof session>;
  const last = typeof s.lastUserAsync === 'function' ? await s.lastUserAsync() : null;
  if (last === null) return 0;
  const sameEmail = last.email !== undefined && last.email === email.trim().toLowerCase();
  const sameOrg = last.organization === undefined || last.organization === organization.trim().toLowerCase();
  if (sameEmail && sameOrg) return 0;
  const built = worlds.get(last.id);
  if (built !== undefined) {
    try {
      return unsyncedCount(await (await built).queue.all());
    } catch {
      // the world never built: read the partition below
    }
  }

  let store: Awaited<ReturnType<typeof createStoreAsync>>;
  try {
    store = await createStoreAsync({ userId: last.id });
  } catch {
    return PreviousUserUnreadable; // K8-88: fail closed
  }
  try {
    const opened = await store.open([]);
    if (opened.damaged || opened.busy === true) return PreviousUserUnreadable; // K8-88: unreadable is never "nothing waiting"
    return unsyncedCount(await store.opsByState('queued', 'in_flight', 'conflict', 'rejected', 'quarantined', 'blocked_auth', 'blocked_version', 'needs_attention'));
  } catch {
    return PreviousUserUnreadable; // K8-88: fail closed
  } finally {
    await store.close().catch(() => undefined);
  }
}

function worldFor(userId: string | null): Promise<World> {
  const key = userId ?? '';
  let world = worlds.get(key);
  if (world === undefined) {
    world = buildAsync(userId).catch(e => {
      if (e instanceof StoreDamagedError) throw e; // W4a: damage is not retried - the world stays failed, the file kept
      worlds.delete(key); // a failed build (busy store) is retryable on the next ask
      if (activeKey === key) activeKey = null;
      throw e;
    });
    worlds.set(key, world);
  }

  if (activeKey !== key) {
    // a user switch: ONLY the active user's engine sends - another user's ops never ride this user's bearer
    const previous = activeKey !== null ? worlds.get(activeKey) : undefined;
    activeKey = key;
    void previous?.then(w => w.engine.stop()).catch(() => undefined);
    // K8-66 (5): a workstation-mode device with nobody signed in runs NO engine (fail closed)
    const nobody = userId === null && workstationMode();
    if (!ended && !nobody) void world.then(w => { if (activeKey === key && !ended) w.engine.start(); }).catch(() => undefined);
  }

  return world;
}

/** K8-66 (1)+S1: every engine stops AND its pass in flight finishes - while the previous bearer is still the one held. */
async function stopAllAsync(): Promise<void> {
  activeKey = null; // the next syncWorldAsync starts the (new or same) active partition again (K8-66 2)
  for (const w of [...worlds.values()]) {
    try {
      await (await w).engine.stopAsync();
    } catch {
      // a world that never built has no engine to stop
    }
  }
}

// the seams register once at load (typeof guards: older suites mock the session partially)
if (typeof session.onBeforeSessionChange === 'function') session.onBeforeSessionChange(() => stopAllAsync());
if (typeof session.onSessionStarted === 'function') {
  session.onSessionStarted(async () => {
    // K8-66 (2): a sign-in (the same or another partition) restarts the active partition's engine; K8-94 (1)(a): on a
    // fresh app start it BUILDS the signed-in person's world, so the first download starts at sign-in, not when the
    // first store screen opens (syncWorldAsync picks the partition: the active workstation profile or the person's own)
    if (!ended) await syncWorldAsync().catch(() => undefined);
  });
}
if (typeof onSignedOut === 'function') onSignedOut(() => { activeKey = null; });

async function buildAsync(userId: string | null): Promise<World> {
  const store = userId !== null ? await createStoreAsync({ userId }) : await createStoreAsync();
  let opened = await store.open([]); // R2: base schema version 0; local migrations arrive with their features
  if (!opened.damaged && opened.busy === true) {
    await new Promise(resolve => setTimeout(resolve, 1_000)); // one short retry: app restarts race the old process
    opened = await store.open([]);
    if (!opened.damaged && opened.busy === true) {
      await store.close().catch(() => undefined); // W6-F (K8-108 #7): never leave a connection that blocks a wipe
      throw new StoreBusyError();
    }
  }

  // W4a (MR8-11-AC5): a damaged store is preserved and reported - never carried on as an empty world, never wiped
  if (opened.damaged) {
    log('sync.store_damaged');
    if (typeof reportStoreDamagedAsync === 'function') void reportStoreDamagedAsync(); // W5b (K8-101 (5)): the damage is counted on the server (the next device report)
    await store.close().catch(() => undefined); // W6-F (K8-108 #7): the file is kept, its connection is not
    throw new StoreDamagedError();
  }

  // K8-66 S4: every envelope from this partition names its user (none on a personal device)
  const author = userId ?? undefined;
  const intakeAsync = (ops: QueueOp[], o?: { userId?: string; applyStatus?: number }): Promise<IntakeOutcome> =>
    sendToIntakeAsync(ops, { userId: o?.userId ?? author, applyStatus: o?.applyStatus });
  const queue = createQueue({
    store,
    send: sendOpAsync,
    refresh: refreshForQueueAsync,
    intake: (ops, o) => intakeAsync(ops, o), // K8-60: the device-secret quarantine intake (W6-I: applyStatus 403)
  });
  let lastReportedUnsynced: number | null = null;
  // the engine is created below; the wipe handler reaches it through this holder
  const holder: { engine?: SyncEngine } = {};
  const wipe = createWipeHandler({
    store,
    queue,
    // the final sync drains the queue directly (it runs INSIDE a pass, so never engine.syncNow)
    syncNow: async () => { while ((await queue.drainOnce()).sent > 0) { /* drain */ } },
    intake: intakeAsync,
    report: (state, count) => reportDeviceStatusAsync(state, count),
    eraseKeys: () => eraseDeviceKeysAsync(),
    onWiped: () => endSync(holder.engine),
    partitions: () => otherPartitionsAsync(userId), // K8-66: handed over BEFORE 'wiped' (the handler's order)
    closeStores: stores => closeEveryStoreAsync(stores), // W5b: no open connection blocks the erase
  });
  const engine = createSyncEngine({
    queue,
    network: networkSignal(),
    pull: () => pullAsync(store, userId),
    reconcile: reconcileAsync,
    afterPass: async ({ startedAt, before }) => {
      // W4a (K8-96 (3)): the planner's decisions on this device's conflicts, read after every pass (only when one waits)
      await readDecisionsAsync(store, queue).catch(e => log('conflict.decisions_failed', { reason: e instanceof Error ? e.name : 'read' }));
      // W6-I (K8-116 (4), MR8-18-AC3): the administrator's decisions on this device's held entries (only when one is held)
      if (!sessionRefused()) await readQuarantineAsync(store, queue).catch(e => log('quarantine.decisions_failed', { reason: e instanceof Error ? e.name : 'read' }));
      const after = await queue.all();
      // K8-54(a) / MOB-23-AC2: a pass that held or moved entries is reported in the server's vocabulary
      if (unsyncedCount(before) > 0 || changed(before, after)) {
        await reportSyncRunAsync(syncRunReport({ startedAt, appVersion: requestContext().appVersion, before, after }));
      }

      // MOB-23-AC1 / K8-63(6): the device report once per world and whenever its unsynced count changes; never a mode
      const count = unsyncedCount(after);
      if (count !== lastReportedUnsynced) {
        await reportDeviceAsync({ unsyncedCount: count });
        lastReportedUnsynced = count;
      }

      // MOB-20: the status poll with the device secret; a wipe or a revoke is handled here
      const view = await pollDeviceStatusAsync();
      if (view !== null && view.status !== 'ok') {
        const outcome = await wipe.handle(view);
        if (outcome === 'revoked') endSync(engine);
      }
    },
  });
  holder.engine = engine;
  // W3 (MOB-11-AC3): after every pass the partition's photo uploads resume (an app restart, a connection back)
  engine.onPass(() => resumePhotoUploads(store));
  // W6-I (K8-116 (2)): a refused session STOPS the loop once every unsent op is with the intake (nothing more is asked of
  // the server until a sign-in restarts the engine); an op the intake did not take yet keeps the loop for the next try
  engine.onPass(() => {
    if (!heldNotePending) return;
    void (async () => {
      const unsent = (await queue.all()).filter(op => op.state === 'queued' || op.state === 'in_flight' || op.state === 'needs_attention' || op.state === 'blocked_auth');
      if (unsent.length === 0 && sessionRefused()) {
        heldNotePending = false;
        engine.stop();
        log('sync.stopped_session_refused');
      }
      for (const cb of [...heldListeners]) {
        try { cb(); } catch { /* a listener never breaks the pass */ }
      }
    })().catch(() => undefined);
  });
  // fix 3 #4: the wired world RUNS - recovery first (SQ-3), then the loop (started by syncWorldAsync for the ACTIVE
  // partition only); sign-out stops it (the queue is kept, D32)
  await queue.recover();
  onSignedOut(() => engine.stop());
  // K8-136 F1: a refusal that was NOT a deactivation parked the entries "Sign in to send" on the device; the online sign-in
  // of THIS partition's person sends them again, as that person (another person's sign-in never releases them)
  // K8-139 (CSE N3): a world with NO user (userId null) never releases on a sign-in - nobody's sign-in proves it is theirs;
  // queue.recover() at its next build re-queues them (the restart gate re-check)
  const s = session as Partial<typeof session>;
  if (typeof s.onSignedIn === 'function' && userId !== null) {
    s.onSignedIn(() => {
      const who = typeof s.currentUserId === 'function' ? s.currentUserId() : null;
      if (who !== userId) return;
      void queue.releaseBlockedAuth()
        .then(n => { if (n > 0) log('sync.released_after_sign_in', { count: n }); })
        .catch(() => undefined);
    });
  }
  return { store, queue, engine };
}

function changed(before: QueueOp[], after: QueueOp[]): boolean {
  const was = new Map(before.map(op => [op.opId, op.state] as const));
  return after.some(op => was.get(op.opId) !== op.state);
}

/**
 * K8-60: a refused refresh on a revoked or wiped device answers 'device_revoked' (the held ops go to the intake).
 * W6-I (K8-116 (2), MOB-21-AC4): a refresh the SERVER refused because the person is DEACTIVATED (K8-136 F1: the 401 names
 * user_deactivated) answers 'session_refused' - every unsent op goes to the intake too and the refusal is never retried.
 * Any other refusal, and a refresh that found no stored token (signed out, keystore gone), keeps blocked_auth (sent again
 * after the person's online sign-in, K8-136 F1).
 */
async function refreshForQueueAsync(): Promise<boolean | 'device_revoked' | 'session_refused'> {
  const renewed = await refreshAsync();
  if (typeof renewed === 'string') return true; // renewed, or unreachable (the retry answers as a network failure, F6)
  const view = await pollDeviceStatusAsync().catch(() => null);
  if (view !== null && (view.status === 'revoked' || view.status === 'wipe_requested' || view.status === 'wipe_acknowledged')) {
    return 'device_revoked';
  }

  // K8-136 F1 (CSE final review, signatures): ONLY a refusal the server NAMES user_deactivated hands the entries to the
  // intake (K8-117 kept); device_revoked joins the K8-60 device path. Every other refusal (expiry while offline, the IP
  // allow-list, an ended session) keeps them on the device "Sign in to send" - a signature, closeout, transition or stock
  // issue is never replayed from the quarantine, so it must reach the server under its own signer after the sign-in.
  const reason = sessionRefusalReason();
  if (reason === 'device_revoked') return 'device_revoked';
  if (reason === 'user_deactivated') {
    noteHeldAtRefusal();
    return 'session_refused';
  }

  return false;
}

/** K8-136 F1: the session's reason for the refused refresh (absent in older mocks: never read as a deactivation). */
function sessionRefusalReason(): string | null {
  if (!sessionRefused()) return null;
  const s = session as Partial<typeof session>;
  return typeof s.refreshRefusedReason === 'function' ? s.refreshRefusedReason() : null;
}

/**
 * W6-I (K8-116 (2), scr-mob-signin "Account deactivated"): the entries this install handed to the quarantine intake after
 * the session was refused - the sign-in screen reads "<n> entries are held for administrator review". Read from the
 * active partition's queue (the local ledger), never a counter kept in memory alone.
 */
export async function heldForReviewAsync(): Promise<string | null> {
  try {
    const world = activeKey !== null ? await worlds.get(activeKey)?.catch(() => null) : null;
    if (world === null || world === undefined) return null;
    return heldForReviewWords((await world.queue.all()).filter(op => op.lastErrorCode === 'session_refused'));
  } catch {
    return null;
  }
}

const heldListeners = new Set<() => void>();

/** W6-I: called after a pass that moved entries to the intake on a refused session (the sign-in screen re-reads). */
export function onHeldForReview(cb: () => void): () => void {
  heldListeners.add(cb);
  return () => { heldListeners.delete(cb); };
}

let heldNotePending = false;
function noteHeldAtRefusal(): void {
  heldNotePending = true;
}


/** A wipe or revoke ends sync on this install and shows ONLY the R8-41 screen. */
function endSync(engine: SyncEngine | undefined): void {
  ended = true;
  engine?.stop();
  for (const w of worlds.values()) void w.then(x => x.engine.stop()).catch(() => undefined);
  try {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const { router } = require('expo-router') as typeof import('expo-router');
    router.replace('/wipe');
  } catch {
    log('device.wipe_route_failed');
  }
}

/**
 * W5b (K8-88 owed, MR8-11): at a wipe every engine stops and every store connection of this app closes - the handed-over
 * stores and every world built in this run - so the erase that follows (the keystore and, on the web target, each
 * partition's IndexedDB) is never blocked by an open connection. The closed worlds stay registered, so nothing re-creates a
 * wiped store before the app restarts.
 */
async function closeEveryStoreAsync(stores: LocalStore[]): Promise<void> {
  const all = new Set<LocalStore>(stores);
  for (const w of [...worlds.values()]) {
    try {
      // a world still building (or never finishing) never holds the wipe up: 2 s, then it is passed over
      const built = await Promise.race([w, new Promise<null>(resolve => setTimeout(() => resolve(null), 2_000))]);
      if (built === null) { log('device.store_close_skipped'); continue; }
      built.engine.stop();
      all.add(built.store);
    } catch {
      // a world that never built holds no connection
    }
  }
  // the workstation module's own partition stores (each profile's waiting count) close too
  const station = workstation() as Partial<ReturnType<typeof workstation>>;
  if (typeof station.closeStoresAsync === 'function') await station.closeStoresAsync().catch(() => log('device.store_close_failed'));
  for (const store of all) {
    try {
      await Promise.race([store.close(), new Promise<void>(resolve => setTimeout(resolve, 2_000))]);
    } catch {
      log('device.store_close_failed');
    }
  }
}

/** K8-66 (3)(4)+S5+S6: every OTHER workstation profile's partition - opened, or counted when it cannot be opened. */
async function otherPartitionsAsync(activeUser: string | null): Promise<OtherPartition[]> {
  const station = workstation() as Partial<ReturnType<typeof workstation>>;
  const profiles: { userId: string; unsynced?: number }[] = typeof station.profiles === 'function' ? [...await station.profiles()] : [];
  // W1: a personal phone's earlier people each have their own partition too - handed over and wiped like a profile's
  const s = session as Partial<typeof session>;
  const personal = typeof s.personalUsersAsync === 'function' ? await s.personalUsersAsync().catch(() => [] as string[]) : [];
  for (const userId of personal) if (!profiles.some(p => p.userId === userId)) profiles.push({ userId });
  const parts: OtherPartition[] = [];
  for (const p of profiles) {
    if (p.userId === activeUser) continue;
    try {
      const built = worlds.get(p.userId);
      const existing = built !== undefined ? await built.catch(() => undefined) : undefined;
      if (existing !== undefined) {
        parts.push({ userId: p.userId, store: existing.store, queue: existing.queue });
        continue;
      }

      const other = await createStoreAsync({ userId: p.userId });
      const opened = await other.open([]);
      if (opened.damaged || opened.busy === true) {
        await other.close().catch(() => undefined); // W6-F (K8-108 #7): an unusable partition never holds a connection
        throw new Error('partition not usable');
      }
      const otherQueue = createQueue({ store: other, send: async () => ({ kind: 'network', error: 'not_active' }) });
      parts.push({ userId: p.userId, store: other, queue: otherQueue });
    } catch {
      log('device.partition_unopenable');
      parts.push({ userId: p.userId, unopenable: true, knownUnsynced: typeof p.unsynced === 'number' ? p.unsynced : 1 });
    }
  }

  return parts;
}

/** W6-I (K8-116 (2)/(3)): the queue's 401 for an op that cannot be sent - the session's refresh was refused. */
const SessionRefused: SendResult = { kind: 'problem', status: 401, problem: { code: 'session_refused' } };

/** W6-I: true while the server's refusal of the refresh stands (the session module's latch; absent in older mocks). */
function sessionRefused(): boolean {
  const s = session as Partial<typeof session>;
  return typeof s.refreshRefused === 'function' && s.refreshRefused();
}

async function sendOpAsync(op: QueueOp): Promise<SendResult> {
  // W6-I (K8-116 (2)/(3)): after a REFUSED refresh nothing is sent without a bearer - such a send is refused by the web
  // pipeline (a CSRF 403 "Reload the page") and would be mistaken for lost authority. The queue's 401 path hands the op,
  // and every other unsent op, to the quarantine intake instead.
  if (sessionRefused()) return SessionRefused;
  const res = await client().send<unknown>(op.method, op.path, {
    body: op.body, operationId: op.opId, clientTime: op.clientTime, retryOn401: false, // the queue owns the 401 path (F8)
  });
  switch (res.kind) {
    case 'ok': return { kind: 'ok', status: res.status, body: res.body, replayed: res.replayed };
    case 'problem': return {
      kind: 'problem', status: res.status,
      problem: { code: res.problem.code, detail: res.problem.detail, current: res.problem.current, type: res.problem.type },
      // W4b (MR8-02-AC4 / MR8-16-AC2): the server's Retry-After reaches the queue's backoff (never resent before it)
      ...(res.retryAfterSeconds !== undefined ? { retryAfterSeconds: res.retryAfterSeconds } : {}),
    };
    case 'network': return { kind: 'network', error: res.error };
  }
}

type Manifest = FilesManifest & { workOrders?: { id: string; rowVersion: number }[]; assets?: unknown; counts?: unknown };

/** The served horizon the device may ask for (K8-101 (4): 1..30 days, never beyond; the server reports the effective one). */
const MaxHorizonDays = 30;
const HorizonMark = { collection: 'download_horizon', id: 'work_order' } as const;

/**
 * W5b (MOB-06-AC3, K8-103): "Download more" stored requestedDays; every pass asks the server for that horizon (manifest and
 * changes ?horizonDays=). A widened horizon does not re-send rows behind the cursor, so the FIRST pass after a widening
 * restarts the work_order collection without a cursor (the apply is idempotent by rowVersion) - once per requested value.
 */
async function horizonQueryAsync(store: LocalStore): Promise<string> {
  const state = (await store.get(DownloadStateKey.collection, DownloadStateKey.id))?.value as Partial<DownloadState> | undefined;
  const requested = state?.requestedDays;
  if (typeof requested !== 'number' || !Number.isFinite(requested) || requested < 1) return '';
  const days = Math.min(MaxHorizonDays, Math.max(1, Math.round(requested)));
  const mark = (await store.get(HorizonMark.collection, HorizonMark.id))?.value as { days?: number } | undefined;
  const widened = days > (typeof mark?.days === 'number' ? mark.days : (state?.horizonDays ?? 0));
  if (widened) {
    await store.remove('sync_cursor', 'work_order');
    await store.put({ collection: HorizonMark.collection, id: HorizonMark.id, value: { days }, updatedAt: new Date().toISOString() });
    log('sync.horizon_widened', { days });
  }
  return `&horizonDays=${days}`;
}

async function pullAsync(store: LocalStore, userId: string | null = null): Promise<void> {
  const horizon = await horizonQueryAsync(store).catch(() => '');
  const res = await client().get<Manifest>(`/api/v1/mobile/sync/manifest${horizon.length > 0 ? `?${horizon.slice(1)}` : ''}`);
  const manifest = res.kind === 'ok' && res.body !== null && typeof res.body === 'object' ? res.body : null;
  if (manifest?.workOrders !== undefined) {
    await applyManifest(store, 'work_order', manifest.workOrders);
  }

  // R5a A3 (K8-67 1+2): every collection the screens read, each with its OWN resumable cursor
  for (const collection of DownloadCollections) await pullCollectionAsync(store, collection, collection === 'work_order' ? horizon : '');
  if (manifest === null) return;

  // K8-82 a3: assets and count sheets no longer named leave the device (site scope, D28); an older server that sends
  // no list removes nothing
  const assets = idList(manifest.assets);
  const counts = idList(manifest.counts);
  if (assets !== null) await applyManifest(store, 'asset', assets);
  if (counts !== null) await applyManifest(store, 'count', counts);

  // K8-82 a2: what the manifest names but the device lacks (an order assigned, an asset or count granted WITHOUT its own
  // row changing) is fetched by id
  await fetchMissingAsync(store, 'work_order', (manifest.workOrders ?? []).map(w => w?.id).filter((id): id is string => typeof id === 'string'));
  await fetchMissingAsync(store, 'asset', assets ?? []);
  await fetchMissingAsync(store, 'count', counts ?? []);

  // K8-83 MOB-06: the files on the device, up to the administrator's storage limit (R8-22)
  try {
    const config = await client().get<{ storageLimitMb?: unknown; mbPerDay?: unknown }>('/api/v1/mobile/config');
    const limit = config.kind === 'ok' && typeof config.body?.storageLimitMb === 'number' ? config.body.storageLimitMb : FallbackStorageLimitMb;
    const mbPerDay = config.kind === 'ok' && typeof config.body?.mbPerDay === 'number' ? config.body.mbPerDay : undefined;
    await downloadFilesAsync(store, { manifest, userId, limitMb: limit, mbPerDay });
  } catch (e) {
    log('sync.files_failed', { reason: e instanceof Error ? e.name : 'files' });
  }
}

/** The manifest's asset / count list: plain id strings (SyncManifestView IReadOnlyList<Guid>); null when not sent. */
function idList(raw: unknown): string[] | null {
  if (!Array.isArray(raw)) return null;
  return raw.map(x => (typeof x === 'string' ? x : (x as { id?: unknown } | null)?.id)).filter((id): id is string => typeof id === 'string');
}

const FetchBatch = 200; // the server's /sync/fetch bound

async function fetchMissingAsync(store: LocalStore, collection: string, ids: string[]): Promise<void> {
  const held = new Set((await store.list(collection)).map(r => r.id));
  const missing = [...new Set(ids)].filter(id => !held.has(id));
  for (let i = 0; i < missing.length; i += FetchBatch) {
    const batch = missing.slice(i, i + FetchBatch);
    const res = await client().send<{ items?: { id: string; rowVersion: number }[] }>('POST', '/api/v1/mobile/sync/fetch',
      { body: { collection, ids: batch } });
    if (res.kind !== 'ok' || !Array.isArray(res.body?.items)) return; // offline or refused: the next pass asks again
    try {
      await applyChanges(store, collection, res.body.items);
    } catch (e) {
      log('sync.apply_failed', { collection, reason: e instanceof Error ? e.name : 'apply' });
      return;
    }
  }
}

/** R5a A3: the download collections - work orders (with their detail), lookups, assets, count sheets. */
const DownloadCollections = ['work_order', 'lookup', 'asset', 'count'] as const;

/** Fix 3 #9: cursor-driven, resumable, full pages looped - and NEVER advanced past a page that failed to apply. */
async function pullCollectionAsync(store: LocalStore, collection: string, horizon: string = ''): Promise<void> {
  for (let page = 0; page < 40; page++) { // a bound, not a schedule: 40 full pages = 20k rows per pass
    const stored = (await store.get('sync_cursor', collection))?.value as { cursor?: string } | undefined;
    const cursor = stored?.cursor;
    const url = `/api/v1/mobile/sync/changes?collection=${collection}${cursor !== undefined ? `&cursor=${encodeURIComponent(cursor)}` : ''}${horizon}`;
    const res = await client().get<{ items?: { id: string; rowVersion: number }[]; cursor?: string }>(url);
    if (res.kind === 'problem' && res.status === 422 && cursor !== undefined) {
      // a cursor this server no longer accepts: drop it and restart from scratch next pass (idempotent apply)
      await store.remove('sync_cursor', collection);
      log('sync.cursor_reset', { collection });
      return;
    }

    if (res.kind !== 'ok' || res.body.items === undefined || res.body.cursor === undefined) return;
    try {
      await applyChanges(store, collection, res.body.items);
    } catch (e) {
      log('sync.apply_failed', { collection, error: e instanceof Error ? e.name : 'apply' });
      return; // the cursor stays where it was: the lost page is re-asked, never skipped
    }

    await store.put({ collection: 'sync_cursor', id: collection, value: { cursor: res.body.cursor }, updatedAt: new Date().toISOString() });
    if (res.body.items.length < PageSize) return; // the short page ends the pass
  }
}

async function reconcileAsync(opIds: string[]): Promise<Record<string, 'applied' | 'quarantined' | 'conflict' | 'unknown'>> {
  const res = await client().post<{ items?: { opId: string; state: 'applied' | 'quarantined' | 'conflict' | 'unknown' }[] }>(
    '/api/v1/mobile/sync/reconcile', { opIds });
  if (res.kind !== 'ok' || res.body.items === undefined) return {};
  return Object.fromEntries(res.body.items.map(i => [i.opId, i.state]));
}

/**
 * The network signal the engine pauses and resumes on. W4b (audit cross-cutting finding 8): on a DEVICE it follows the OS
 * through expo-network (addNetworkStateListener, seeded by getNetworkStateAsync) - a drop pauses the engine, a return
 * starts a pass at once; the WEB target keeps navigator.onLine and the window online/offline events. One shared signal.
 */
let sharedSignal: Network | null = null;

function networkSignal(): Network {
  sharedSignal ??= (Platform.OS !== 'web' ? deviceNetworkSignal() : null) ?? browserNetworkSignal();
  return sharedSignal;
}

/**
 * W6-G (MOB-01-AC3): the screens' view of the SAME network signal the engine uses - online now, and every change (a screen
 * that says "Offline" in words follows the connection while it stays open). Answers the unsubscribe.
 */
export function watchNetwork(cb: (online: boolean) => void): () => void {
  try {
    const signal = networkSignal();
    return signal.subscribe(cb);
  } catch {
    return () => undefined;
  }
}

export function networkOnline(): boolean {
  try {
    return networkSignal().online;
  } catch {
    return true;
  }
}

type OsNetworkState = { isConnected?: boolean | null; isInternetReachable?: boolean | null };

/** Connected unless the OS says otherwise (an unknown reachability is not "offline"). */
function osOnline(s: OsNetworkState | null | undefined): boolean {
  return s?.isConnected !== false && s?.isInternetReachable !== false;
}

function deviceNetworkSignal(): Network | null {
  let Net: {
    addNetworkStateListener?: (cb: (s: OsNetworkState) => void) => { remove(): void };
    getNetworkStateAsync?: () => Promise<OsNetworkState>;
  };
  try {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    Net = require('expo-network');
  } catch {
    return null;
  }
  if (typeof Net?.addNetworkStateListener !== 'function') return null;
  let online = true;
  const listeners = new Set<(online: boolean) => void>();
  const apply = (next: boolean) => {
    if (next === online) return;
    online = next;
    for (const cb of [...listeners]) {
      try {
        cb(next);
      } catch {
        log('sync.network_listener_failed');
      }
    }
  };
  try {
    Net.addNetworkStateListener(s => apply(osOnline(s)));
  } catch {
    log('sync.network_signal_unavailable');
    return null;
  }
  void Net.getNetworkStateAsync?.().then(s => apply(osOnline(s))).catch(() => undefined);
  return {
    get online() { return online; },
    subscribe(cb) {
      listeners.add(cb);
      return () => { listeners.delete(cb); };
    },
  };
}

function browserNetworkSignal(): Network {
  const nav = (globalThis as { navigator?: { onLine?: boolean } }).navigator;
  const target = (globalThis as { addEventListener?: (n: string, cb: () => void) => void; removeEventListener?: (n: string, cb: () => void) => void });
  return {
    get online() { return nav?.onLine ?? true; },
    subscribe(cb) {
      if (target.addEventListener === undefined) return () => undefined;
      const up = () => cb(true);
      const down = () => cb(false);
      target.addEventListener('online', up);
      target.addEventListener('offline', down);
      return () => { target.removeEventListener?.('online', up); target.removeEventListener?.('offline', down); };
    },
  };
}
