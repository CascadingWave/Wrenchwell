// Run 8 review fix round 3 (verify_48f3a92 #5): the ONE shared record of the newest server time this install has
// ever seen (from the Date response header, parsed by the api client). No static imports by design - the api layer and
// the app lock both read it without a cycle. It bounds the offline grant against a rolled-back device clock (MOB-21,
// R8-25): a grant can never outlive issuedAt + period measured on the last server time.
// W6-F M5 (K8-109): the bound is PERSISTED in the keystore ('ww.clock.server_last'), so a restart with the device clock
// set back keeps it; loadAsync() merges the saved value (once per process) and the saved value only ever grows. The web
// test target keeps it in memory only, like its other secrets.
export const StorageKey = 'ww.clock.server_last';

let last = 0;
let loaded: Promise<void> | null = null;
let writes: Promise<void> = Promise.resolve();

type SecureStoreLike = {
  getItemAsync(k: string): Promise<string | null>;
  setItemAsync(k: string, v: string, o?: { keychainAccessible?: unknown }): Promise<void>;
  WHEN_UNLOCKED_THIS_DEVICE_ONLY?: unknown;
};

function keystore(): SecureStoreLike | null {
  try {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const { Platform } = require('react-native') as typeof import('react-native');
    if (Platform.OS === 'web') return null;
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const ks = require('expo-secure-store') as Partial<SecureStoreLike>;
    return typeof ks.getItemAsync === 'function' && typeof ks.setItemAsync === 'function' ? ks as SecureStoreLike : null;
  } catch {
    return null;
  }
}

/**
 * K8-136 F6 (CSE final review): the largest step a Date header may take beyond the newest TRUSTED time - the saved bound,
 * the device clock, the issue time of the newest grant the server issued. 336 h is the longest offline period an
 * administrator can set (MobileSettingBounds.OfflineSignInHours max), the window the K8-117 span bound is measured against:
 * a server time further ahead than that cannot belong to any grant this device could hold, so it is ignored. A device
 * clock set back (W6-F M5) still takes the real server time - up to 14 days behind, or any amount once a fresh grant
 * anchors it.
 */
export const MaxAheadSec = 336 * 3600;

/** K8-117 (1): the second-granular Date header may trail the grant's iat slightly (the same 300 s as unlock.ts). */
const IssueSkewSec = 300;

/** The newest grant issue time the server gave this process (K8-136 F6); 0 before any. */
let anchorSec = 0;

function persist(): void {
  const ks = keystore();
  if (ks === null) return;
  writes = writes.then(async () => {
    try {
      await loadAsync(); // never overwrite a larger saved value with a smaller one
      await ks.setItemAsync(StorageKey, String(last), { keychainAccessible: ks.WHEN_UNLOCKED_THIS_DEVICE_ONLY });
    } catch {
      // the keystore refused: the in-memory bound still holds for this process
    }
  });
}

/** Advances the bound monotonically; a smaller (rolled-back or skewed) answer never shrinks it. */
export function note(unixSec: number): void {
  if (!Number.isFinite(unixSec) || unixSec <= last) return;
  const trusted = Math.max(last, anchorSec, Math.floor(Date.now() / 1000));
  if (unixSec > trusted + MaxAheadSec) return; // K8-136 F6: an implausible far-future Date header never becomes the bound
  last = unixSec;
  persist();
}

/**
 * K8-136 F6: the issue time of a grant the SERVER just issued (sign-in or refresh) is a trusted server time. It anchors the
 * cap above, and a bound more than the K8-117 skew beyond it (an earlier far-future answer, saved) is wrong by definition:
 * the bound is reset to it - so a fresh online sign-in clears a poisoned bound. Never lowers a bound within the skew.
 */
export async function anchorAsync(issuedAtSec: number): Promise<void> {
  if (!Number.isFinite(issuedAtSec) || issuedAtSec <= 0) return;
  anchorSec = Math.max(anchorSec, issuedAtSec);
  await loadAsync(); // the saved bound first, so the reset is judged against it
  if (last > issuedAtSec + IssueSkewSec) {
    last = issuedAtSec;
    const ks = keystore();
    if (ks !== null) {
      writes = writes.then(async () => {
        try {
          await ks.setItemAsync(StorageKey, String(last), { keychainAccessible: ks.WHEN_UNLOCKED_THIS_DEVICE_ONLY });
        } catch {
          // the keystore refused: the in-memory bound is reset for this process
        }
      });
      await writes;
    }
  } else if (issuedAtSec > last) {
    note(issuedAtSec);
  }
}

/** Merges the saved bound into memory (once per process; a failed read is retried next call). Never throws. */
export function loadAsync(): Promise<void> {
  loaded ??= (async () => {
    const ks = keystore();
    if (ks === null) return;
    try {
      const saved = Number(await ks.getItemAsync(StorageKey));
      if (Number.isFinite(saved) && saved > last) last = saved;
    } catch {
      loaded = null;
    }
  })();
  return loaded;
}

/** The newest server unix-seconds seen (this process, or saved by an earlier one once loadAsync ran); 0 before any. */
export function lastSec(): number {
  return last;
}
