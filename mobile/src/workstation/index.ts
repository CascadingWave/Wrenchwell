// Run 8 R4b MOB-22 / PLT-53-R8 / R8-42 / R8-43 / K8-47 / K8-63(4) (r4Contract Q8): workstation mode. Each signed-in
// user gets their OWN store partition (openStore(userId) - the running app passes createStoreAsync({userId}), a
// separate encrypted file named by the user id), at most 20 profiles per device, a profile holding unsynced entries
// cannot be removed, the idle sign-out uses the ADMINISTRATOR's minutes (GET /mobile/config workstationIdleMinutes),
// and one user's PIN never verifies another user (every signature is that user's own).
// K8-66 (5)+S2: the active user is PERSISTED (restoreAsync at start; signOut clears it for good) and ANY session on a
// workstation-mode device (badge or email) sets it from GET /api/v1/auth/me. (6)+S3: the idle value is never null -
// the last good server value is persisted, and with none ever read the seeded default (5 minutes) applies. (8): a
// removed profile's store key goes with it.
import { Platform } from 'react-native';
import { makeVerifier, validatePin, verifyPin } from '../auth/unlock';
import { partitionKeyName } from '../store/keys';
import type { LocalStore, OpState } from '../store/types';
import { log } from '../diag/log';
import { wipeUserFilesAsync } from '../sync/files';

/** R8-42: at most 20 profiles per device. */
export const MaxProfiles = 20;

/** K8-66 (6): the SEEDED organization default (R8-42 "idle timeout 5 minutes (rule)"), used only until the server's own
 *  value has been read once; every later read replaces it and is persisted. */
const SeededIdleMinutes = 5;

export type KeyValue = { get(key: string): Promise<string | null>; set(key: string, value: string): Promise<void>; delete(key: string): Promise<void> };
export type Profile = { userId: string; displayName: string };
export type DeviceMode = 'personal' | 'workstation';
/** K8-119 #4: why a signing PIN was refused - wrong (with the tries left before the lock), inside the delay, or locked. */
export type PinCheck =
  | { ok: true }
  | { ok: false; reason: 'wrong'; triesLeft: number }
  | { ok: false; reason: 'delayed'; delayUntilMs: number }
  | { ok: false; reason: 'locked' }
  | { ok: false; reason: 'no_pin' };

/** K8-119 #4: the signer's words for a refused PIN (scr-mob-signature s3; a locked profile: unlock.tsx's sentence). */
export function pinRefusalWords(c: Exclude<PinCheck, { ok: true }>, nowMs: number = Date.now()): string {
  switch (c.reason) {
    case 'wrong':
      return `That PIN is not right. ${c.triesLeft} ${c.triesLeft === 1 ? 'try' : 'tries'} left.`;
    case 'delayed': {
      const s = Math.max(1, Math.ceil((c.delayUntilMs - nowMs) / 1000));
      return `Too many tries. Wait ${s} seconds, then try again.`;
    }
    case 'locked':
      return 'Too many tries. Sign in online to continue.';
    default:
      return 'That PIN was not accepted.';
  }
}

export interface Workstation {
  /** K8-119 #3: `resetPinLock` (ONLY the session-start seam, when GET /auth/me answered for this user) clears the
   *  profile's signing-PIN lock; every other caller leaves it as it is. */
  signIn(user: Profile, o?: { resetPinLock?: boolean }): Promise<{ ok: true; store: LocalStore } | { ok: false; message: string }>;
  current(): Profile | null;
  /** unsynced is -1 when the partition cannot be read (never shown as 0). */
  profiles(): Promise<(Profile & { unsynced: number })[]>;
  removeProfile(userId: string): Promise<{ ok: true } | { ok: false; message: string }>;
  touch(): void;
  tick(): void;
  /** Ends the current user's turn on the device, persistently (their partition and its queue stay). */
  signOut(): Promise<void>;
  /** K8-66 (5): restores the persisted active user (and, for the app's instance, the persisted idle minutes). */
  restoreAsync(): Promise<Profile | null>;
  /** W6-G (K8-113 b): a refusal carries validatePin's reason, for the screen to show. */
  setPinAsync(userId: string, pin: string): Promise<{ ok: boolean; reason?: string }>;
  verifyPinAsync(userId: string, pin: string): Promise<boolean>;
  /** K8-119 #4: the same check, with why a PIN was refused (the signer's words, scr-mob-signature s3). */
  verifyPinDetailAsync?(userId: string, pin: string): Promise<PinCheck>;
  /** R8-43: the administrator's idle minutes. */
  idleMinutes(): number | null;
  /** W5b (K8-88 owed): a wipe closes every partition store this module opened, so the erase is never blocked. */
  closeStoresAsync?(): Promise<void>;
}

const ProfilesKey = 'ww.ws.profiles';
const ActiveKey = 'ww.ws.active';
const IdleKey = 'ww.ws.idle_minutes';
const ModeKey = 'ww.ws.mode';
const pinKey = (userId: string) => `ww.ws.pin.${userId}`;
/** W6-F M3 (K8-109): the signing-PIN throttle of ONE profile, persisted (a restart never resets it). */
export const pinStateKey = (userId: string) => `ww.ws.pin_state.${userId}`;
const PinDelayMs = 30_000; // the personal app PIN's rule (MOB-19-AC3): from the 3rd wrong guess
const PinFailureLimit = 5; // R8-24 default: at the 5th the profile's PIN is locked until an online sign-in
type PinState = { failures: number; delayUntil: number; locked: boolean };

/** Every state but applied and withdrawn is still HELD on the device. */
const Held: readonly OpState[] = ['queued', 'in_flight', 'conflict', 'rejected', 'quarantined', 'blocked_auth', 'blocked_version', 'needs_attention'];

/** MOB-22-AC4: EXACTLY "<n> entries are waiting" ("1 entry is waiting"). */
export function waitingMessage(n: number): string {
  return n === 1 ? '1 entry is waiting' : `${n} entries are waiting`;
}

export function createWorkstation(o: {
  openStore: (userId: string) => Promise<LocalStore>;
  storage: KeyValue;
  idleMinutes: number | (() => number | null);
  now?: () => number;
  onIdle?: () => void;
  /** the app's instance also restores its persisted settings (idle minutes, mode) */
  onRestore?: () => Promise<void>;
  /** K8-66 (8): removes a partition's store key material (web: its keyed database) beyond the keystore entry */
  forgetPartition?: (userId: string) => Promise<void>;
}): Workstation {
  const now = o.now ?? (() => Date.now());
  const idle = (): number | null => (typeof o.idleMinutes === 'function' ? o.idleMinutes() : o.idleMinutes);
  const stores = new Map<string, Promise<LocalStore>>(); // one partition store per user for this process
  let active: Profile | null = null;
  let lastTouch = now();

  function storeOf(userId: string): Promise<LocalStore> {
    let s = stores.get(userId);
    if (s === undefined) {
      s = o.openStore(userId);
      stores.set(userId, s);
      s.catch(() => stores.delete(userId)); // a failed open is retried on the next ask
    }

    return s;
  }

  async function readProfilesAsync(): Promise<Profile[]> {
    try {
      const parsed = JSON.parse((await o.storage.get(ProfilesKey)) ?? '[]') as unknown;
      return Array.isArray(parsed)
        ? parsed.filter((p): p is Profile => typeof (p as Profile)?.userId === 'string' && typeof (p as Profile)?.displayName === 'string')
        : [];
    } catch {
      return [];
    }
  }

  async function writeProfilesAsync(list: Profile[]): Promise<void> {
    await o.storage.set(ProfilesKey, JSON.stringify(list));
  }

  async function unsyncedOfAsync(userId: string): Promise<number> {
    const store = await storeOf(userId);
    return (await store.opsByState(...Held)).length;
  }

  async function readPinStateAsync(userId: string): Promise<PinState> {
    let raw: string | null;
    try {
      raw = await o.storage.get(pinStateKey(userId));
    } catch {
      return { failures: PinFailureLimit, delayUntil: 0, locked: true }; // unreadable: fail closed
    }

    if (raw === null) return { failures: 0, delayUntil: 0, locked: false };
    try {
      const p = JSON.parse(raw) as Partial<PinState>;
      return { failures: Number(p.failures ?? 0) || 0, delayUntil: Number(p.delayUntil ?? 0) || 0, locked: p.locked === true };
    } catch {
      return { failures: PinFailureLimit, delayUntil: 0, locked: true };
    }
  }

  async function checkPinAsync(userId: string, pin: string): Promise<PinCheck> {
    const state = await readPinStateAsync(userId);
    if (state.locked) return { ok: false, reason: 'locked' };
    if (state.delayUntil > now()) return { ok: false, reason: 'delayed', delayUntilMs: state.delayUntil };
    const verifier = await o.storage.get(pinKey(userId));
    if (verifier === null || pin.length === 0) return { ok: false, reason: 'no_pin' };
    if (await verifyPin(pin, verifier)) {
      if (state.failures > 0 || state.delayUntil > 0) await o.storage.delete(pinStateKey(userId));
      return { ok: true };
    }

    const failures = state.failures + 1;
    const next: PinState = { failures, delayUntil: failures >= 3 ? now() + PinDelayMs : 0, locked: failures >= PinFailureLimit };
    await o.storage.set(pinStateKey(userId), JSON.stringify(next));
    if (next.locked) {
      log('workstation.pin_locked');
      return { ok: false, reason: 'locked' };
    }

    return { ok: false, reason: 'wrong', triesLeft: PinFailureLimit - failures };
  }

  function clearActive(): Promise<void> {
    active = null;
    return o.storage.delete(ActiveKey).catch(() => log('workstation.active_clear_failed'));
  }

  return {
    async signIn(user, so) {
      const list = await readProfilesAsync();
      const existing = list.find(p => p.userId === user.userId);
      if (existing === undefined && list.length >= MaxProfiles) {
        return { ok: false, message: `This device already holds ${MaxProfiles} profiles. Remove one that has nothing waiting first.` };
      }

      const store = await storeOf(user.userId); // THAT user's own partition - never another user's
      if (existing === undefined) list.push({ userId: user.userId, displayName: user.displayName });
      else existing.displayName = user.displayName;
      await writeProfilesAsync(list);
      active = { userId: user.userId, displayName: user.displayName };
      lastTouch = now();
      await o.storage.set(ActiveKey, JSON.stringify(active)); // K8-66 (5): survives a restart
      // W6-F M3 / K8-119 #3: an online sign-in that /auth/me answered (the session-start seam) is the only reset of that
      // profile's signing-PIN lock - never the picker's adopt, the grant fallback or any other caller
      if (so?.resetPinLock === true) await o.storage.delete(pinStateKey(user.userId)).catch(() => undefined);
      return { ok: true, store };
    },

    current() {
      return active === null ? null : { ...active };
    },

    async profiles() {
      const list = await readProfilesAsync();
      const rows: (Profile & { unsynced: number })[] = [];
      for (const p of list) {
        let unsynced = -1;
        try {
          unsynced = await unsyncedOfAsync(p.userId);
        } catch {
          log('workstation.partition_unreadable'); // counted as unknown, never as 0 (K8-66 S6)
        }

        rows.push({ ...p, unsynced });
      }

      return rows;
    },

    async removeProfile(userId) {
      const list = await readProfilesAsync();
      if (!list.some(p => p.userId === userId)) return { ok: true };
      let waiting: number;
      try {
        waiting = await unsyncedOfAsync(userId);
      } catch {
        return { ok: false, message: 'This profile cannot be read on this device. Ask your administrator.' };
      }

      if (waiting > 0) return { ok: false, message: waitingMessage(waiting) }; // MOB-22-AC4: no entry is ever lost
      if (active?.userId === userId) return { ok: false, message: 'Sign out first. A profile cannot be removed while it is signed in.' };
      const store = await storeOf(userId);
      await store.wipe(); // nothing is waiting: the user's cached copies leave this shared device with the profile
      await wipeUserFilesAsync(userId); // K8-83: and that user's downloaded files
      await store.close().catch(() => undefined);
      stores.delete(userId);
      await o.storage.delete(pinKey(userId));
      await o.storage.delete(pinStateKey(userId));
      await o.storage.delete(partitionKeyName(userId)); // K8-66 (8): the partition's own store key goes too
      await o.forgetPartition?.(userId).catch(() => undefined);
      await writeProfilesAsync(list.filter(p => p.userId !== userId));
      log('workstation.profile_removed');
      return { ok: true };
    },

    touch() {
      lastTouch = now();
    },

    tick() {
      const minutes = idle();
      if (active === null || minutes === null || minutes <= 0) return;
      if (now() - lastTouch >= minutes * 60_000) {
        void clearActive(); // MOB-22-AC2: the user's partition and queue stay; the next user must authenticate
        log('workstation.idle_sign_out');
        o.onIdle?.();
      }
    },

    signOut() {
      return clearActive();
    },

    async restoreAsync() {
      await o.onRestore?.().catch(() => undefined);
      try {
        const raw = await o.storage.get(ActiveKey);
        const parsed = raw !== null ? JSON.parse(raw) as Partial<Profile> : null;
        const known = parsed !== null && typeof parsed.userId === 'string'
          && (await readProfilesAsync()).some(p => p.userId === parsed.userId);
        active = known ? { userId: parsed!.userId!, displayName: parsed!.displayName ?? 'Signed-in user' } : null;
      } catch {
        active = null; // unreadable: fail closed - nobody is signed in
      }

      lastTouch = now();
      return active === null ? null : { ...active };
    },

    async setPinAsync(userId, pin) {
      const check = validatePin(pin);
      if (!check.ok) return { ok: false, reason: check.reason }; // W6-F M3: the SAME strength rule as the personal app PIN
      await o.storage.set(pinKey(userId), await makeVerifier(pin));
      return { ok: true };
    },

    /**
     * W6-F M3 (K8-109): the throttle answers BEFORE the PIN is checked - a locked profile or one inside its 30 s delay
     * refuses even the right PIN; every wrong guess is counted per PROFILE in the storage; a right PIN resets the count.
     */
    async verifyPinAsync(userId, pin) {
      return (await checkPinAsync(userId, pin)).ok;
    },

    verifyPinDetailAsync(userId, pin) {
      return checkPinAsync(userId, pin);
    },

    idleMinutes() {
      return idle();
    },

    async closeStoresAsync() {
      const open = [...stores.values()];
      stores.clear();
      for (const s of open) {
        try {
          await (await s).close();
        } catch {
          // a store that never opened holds no connection
        }
      }
    },
  };
}

// ------------------------------------------------------------------ the running app's ONE workstation
let instance: Workstation | null = null;
let configuredIdleMinutes: number | null = null;
let deviceMode: DeviceMode | null = null;
let onIdleHandler: (() => void) | null = null;

function validMinutes(m: unknown): m is number {
  return typeof m === 'number' && Number.isFinite(m) && m > 0;
}

/**
 * R8-43 / K8-66 (6)+S3: the administrator's workstationIdleMinutes from GET /mobile/config. A good value is used and
 * PERSISTED; a failed read (null, garbage) keeps the last known value - the idle sign-out is never disabled.
 */
export async function setWorkstationIdleMinutes(minutes: number | null): Promise<void> {
  if (!validMinutes(minutes)) return;
  configuredIdleMinutes = minutes;
  await keystoreKeyValue().set(IdleKey, String(minutes)).catch(() => undefined);
}

/** K8-66 (5): the device mode the config last answered (administrator-set, K8-57 1), persisted. */
export async function setDeviceModeAsync(mode: unknown): Promise<void> {
  if (mode !== 'personal' && mode !== 'workstation') return;
  deviceMode = mode;
  await keystoreKeyValue().set(ModeKey, mode).catch(() => undefined);
}

export async function deviceModeAsync(): Promise<DeviceMode | null> {
  if (deviceMode !== null) return deviceMode;
  try {
    const stored = await keystoreKeyValue().get(ModeKey);
    if (stored === 'personal' || stored === 'workstation') deviceMode = stored;
  } catch {
    // unreadable keystore: unknown
  }

  return deviceMode;
}

/** The mode as last known in this process (sync; null until read). */
export function deviceModeCached(): DeviceMode | null {
  return deviceMode;
}

async function restoreSettingsAsync(): Promise<void> {
  const kv = keystoreKeyValue();
  const idle = Number(await kv.get(IdleKey).catch(() => null));
  if (configuredIdleMinutes === null && validMinutes(idle)) configuredIdleMinutes = idle;
  await deviceModeAsync();
}

/** The root layout installs what an idle sign-out does in the running app (route to the user picker). */
export function setWorkstationIdleHandler(cb: (() => void) | null): void {
  onIdleHandler = cb;
}

export function workstation(): Workstation {
  instance ??= createWorkstation({
    openStore: async userId => {
      // lazy require: the factory (and native sqlite) only loads when a workstation profile actually opens
      // eslint-disable-next-line @typescript-eslint/no-require-imports
      const { createStoreAsync } = require('../store/factory') as typeof import('../store/factory');
      const store = await createStoreAsync({ userId });
      await store.open([]);
      return store;
    },
    storage: keystoreKeyValue(),
    idleMinutes: () => configuredIdleMinutes ?? SeededIdleMinutes,
    onIdle: () => onIdleHandler?.(),
    onRestore: restoreSettingsAsync,
    forgetPartition: async userId => {
      if (Platform.OS !== 'web') return;
      // eslint-disable-next-line @typescript-eslint/no-require-imports
      const { deleteWebPartitionAsync } = require('../store/web') as typeof import('../store/web');
      await deleteWebPartitionAsync(userId);
    },
  });
  return instance;
}

// lazy require: the session (keystore seam) is read at call time
// eslint-disable-next-line @typescript-eslint/no-require-imports
const sessionModule = () => require('../auth/session') as Partial<typeof import('../auth/session')>;

function keystoreKeyValue(): KeyValue {
  return {
    get: async key => sessionModule().keystoreGetAsync!(key),
    set: async (key, value) => sessionModule().keystoreSetAsync!(key, value),
    delete: async key => sessionModule().keystoreDeleteAsync!(key),
  };
}

/**
 * K8-66 S2: ANY session started on a workstation-mode device (badge or email) makes that user the active one - read
 * from GET /api/v1/auth/me (the offline grant's user id when that cannot answer). The config answer also refreshes
 * the persisted mode and idle minutes.
 */
async function adoptSessionUserAsync(fromSessionStart: boolean): Promise<void> {
  const s = sessionModule();
  if (typeof s.client !== 'function') return;
  const cfg = await s.client().get<{ mode?: string; workstationIdleMinutes?: number }>('/api/v1/mobile/config').catch(() => null);
  if (cfg !== null && cfg.kind === 'ok' && cfg.body !== null && typeof cfg.body === 'object') {
    await setDeviceModeAsync(cfg.body.mode);
    await setWorkstationIdleMinutes(cfg.body.workstationIdleMinutes ?? null);
  }

  if ((await deviceModeAsync()) !== 'workstation') return;
  const me = await s.client().get<{ user?: { id?: string; name?: string } }>('/api/v1/auth/me').catch(() => null);
  let user: Profile | null = null;
  let meAnswered = false;
  if (me !== null && me.kind === 'ok' && typeof me.body?.user?.id === 'string') {
    user = { userId: me.body.user.id, displayName: me.body.user.name ?? 'Signed-in user' };
    meAnswered = true;
  } else if (typeof s.grantUserIdAsync === 'function') {
    const id = await s.grantUserIdAsync();
    if (id !== null) user = { userId: id, displayName: 'Signed-in user' };
  }

  if (user === null) {
    log('workstation.session_user_unknown'); // fail closed: nobody is active, no partition is opened
    return;
  }

  // K8-119 #3 (R8-24): the signing-PIN lock resets only on a REAL online sign-in that /auth/me answered for this user
  const out = await workstation().signIn(user, { resetPinLock: fromSessionStart && meAnswered });
  if (!out.ok) log('workstation.profile_refused');
}

/**
 * W5c (K8-105, MOB-22): the device became a workstation WHILE a person was signed in (the administrator changed the mode
 * after an email sign-in on a then-personal install): opening the user picker makes that signed-in person the active
 * profile, so the picker lists them (same partition: createStoreAsync({userId}) on both device modes). Nobody signed in
 * -> nothing (never a grant's user without a session). Never throws.
 */
export async function adoptSignedInUserAsync(): Promise<void> {
  try {
    if (workstation().current() !== null) return;
    const s = sessionModule();
    const signedIn = typeof s.currentUserId === 'function' ? s.currentUserId() : null;
    if (signedIn === null) return;
    await adoptSessionUserAsync(false); // K8-119 #3: never a reset of the signing-PIN lock (may run offline, on the grant)
  } catch {
    log('workstation.adopt_failed');
  }
}

// the seams register once at load (typeof guards: older suites mock the session partially)
(() => {
  try {
    const s = sessionModule();
    // K8-66 (1)/S2: a NEW sign-in ends the previous user's turn first (never inherited by the next person)
    if (typeof s.onBeforeSessionChange === 'function') s.onBeforeSessionChange(() => workstation().signOut());
    if (typeof s.onSessionStarted === 'function') s.onSessionStarted(() => adoptSessionUserAsync(true));
    if (typeof s.onSignedOut === 'function') s.onSignedOut(() => { void workstation().signOut(); });
  } catch {
    log('workstation.seams_unavailable');
  }
})();
