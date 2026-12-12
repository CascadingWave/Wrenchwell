// Run 8 MOB-01: the minimal shell. Screens stay thin (D38); the sign-in flow is public, everything else arrives
// behind it in R2/R3. R2 (MOB-19): the app lock watches background/foreground - a return past the auto-lock time
// lands on /unlock with nothing from the work shown; sync keeps running while locked.
// R4b WIRING (MOB-14, R8-45, R8-48, MOB-22): the foreground handler never sets the badge; every tapped notification
// goes to the ONE notification router (a locked app shows /unlock first; only the opaque id is used); a session start
// registers the push token (provider from GET /mobile/config) and sign-out unregisters it before the bearer ends;
// the workstation's idle clock ticks with the app lock's.
// R5b MOB-19-AC2 (r5bContract B5): the app-switcher image is blank - the moment AppState goes inactive/background (the
// OS takes its snapshot THEN, long before the auto-lock engages) a full-screen cover with no text hides the work; it
// lifts on 'active', where the lock guard takes over. OS-level snapshot protection stays an owed real-device check.
import * as ExpoRouter from 'expo-router';
import { router, Stack } from 'expo-router';
import { useEffect, useRef, useState } from 'react';
import { AppState, Platform, StyleSheet, Text, View } from 'react-native';
import * as appLockModule from '../auth/appLock';
import { appLock } from '../auth/appLock';
import * as session from '../auth/session';
import { createNotificationRouter, foregroundBehavior, installAppNotificationRouter, type Href } from '../push/router';
import * as pushRegistration from '../push/registration';
import { registerPushAsync, unregisterPushAsync, watchPushToken } from '../push/registration';
import { InAppNotice } from '../push/inApp';
import { setWorkstationIdleHandler, workstation } from '../workstation';
import { log } from '../diag/log';
import { WebTargetBanner } from '../store/web';
import { Color, Font, Size } from '../ui/tokens';
import { AppHeader, TabBar, showsTabBar, type HeaderProps } from '../ui/shell';

const { hasAccess } = session;

function navigateTo(href: Href): void {
  // the lock screen REPLACES (nothing from the work behind it); a detail is pushed on top of where the user is
  if (typeof href === 'string') router.replace(href as never);
  else router.push(href as never);
}

function notificationsModule(): typeof import('expo-notifications') | null {
  try {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    return require('expo-notifications') as typeof import('expo-notifications');
  } catch {
    return null; // a build without the native module: in-app and email notices still work
  }
}

/** R4b: the push seams of the running app; answers the cleanup. Every step is guarded - push is never load-bearing. */
function wirePush(): () => void {
  const cleanups: Array<() => void> = [];
  // W6-F M4 (K8-109): a new process has proven nobody yet - a cold start (the killed app's tapped notice) counts as
  // LOCKED until the PIN or an online sign-in (appLock noticesLocked): the notice waits for /unlock, then opens by id
  const lockModule = appLockModule as Partial<typeof appLockModule>;
  const isLocked = (): boolean => (typeof lockModule.noticesLocked === 'function' ? lockModule.noticesLocked() : appLock().locked());
  const notificationRouter = createNotificationRouter({ isLocked, navigate: navigateTo });
  installAppNotificationRouter(notificationRouter);
  cleanups.push(() => installAppNotificationRouter(null));

  const N = notificationsModule();
  try {
    N?.setNotificationHandler({ handleNotification: async () => foregroundBehavior() }); // R8-45: never a badge
    const sub = N?.addNotificationResponseReceivedListener(r => notificationRouter.handle(r));
    if (sub !== undefined) cleanups.push(() => sub.remove());
    // a cold start from a tapped notice: the same router, the same rules
    void N?.getLastNotificationResponseAsync?.()
      .then(r => { if (r) notificationRouter.handle(r); })
      .catch(() => undefined);
  } catch {
    log('push.wiring_unavailable');
  }

  // W6-I (K8-116 (6), MOB-14-AC1; K8-107 (4)): NOTHING is registered at sign-in - the push token is registered only when
  // the person switches push on (scr-mob-push-prefs Save, setPushOptIn below) and unregistered when they switch it off
  let stopWatch: (() => void) | null = null;
  const reg = pushRegistration as Partial<typeof pushRegistration>; // older suites mock the module without the switch seam
  reg.setPushOptInHandler?.(async on => {
    if (!on) {
      stopWatch?.();
      stopWatch = null;
      await unregisterPushAsync();
      return;
    }
    const outcome = await registerPushAsync(); // none when the organization has push off (pushProvider null)
    if (outcome.status === 'registered') {
      stopWatch?.();
      stopWatch = watchPushToken();
    }
  });
  cleanups.push(() => reg.setPushOptInHandler?.(null));

  if (typeof session.onBeforeSignOut === 'function') {
    cleanups.push(session.onBeforeSignOut(async () => {
      stopWatch?.();
      stopWatch = null;
      await unregisterPushAsync(); // BEFORE POST /mobile/auth/sign-out ends the bearer
    }));
  }

  cleanups.push(() => { stopWatch?.(); });
  return () => { for (const c of cleanups.reverse()) c(); };
}

/** K8-69 (8): the routes a locked app may show (the lock screen itself, the sign-in steps, the device-removed screen). */
const LockExempt = new Set(['/unlock', '/sign-in', '/sign-in/mfa', '/wipe']);

/**
 * W4b (K8-98 8): the routes a SIGNED-OUT app may show - the entry ('/', which itself picks /unlock when a PIN and an
 * offline grant exist, K8-88), the sign-in steps, the lock screen, the device-removed screen, the workstation profile
 * picker and the not-found target (the MR8-22 allow-list's entry routes). Every other route needs a session.
 */
const SignedOutAllowed = new Set(['/', '/sign-in', '/sign-in/mfa', '/unlock', '/wipe', '/workstation', '/+not-found']);

/** A session: a live bearer, or (K8-88 offline unlock / a locked restart) the person the offline grant names. */
function sessionPresent(): boolean {
  if (hasAccess()) return true;
  const s = session as Partial<typeof session>;
  return typeof s.currentUserId === 'function' && s.currentUserId() !== null;
}

/** usePathname when the router provides it (older suites mock expo-router without it): constant per module load. */
const usePathnameSafe: () => string | null = typeof ExpoRouter.usePathname === 'function' ? ExpoRouter.usePathname : () => null;

/** W6-F M6 (K8-109): at app start, the decrypted temporaries a crash or kill left behind are removed (never sealed files). */
function sweepTempFiles(): void {
  try {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const files = require('../sync/files') as Partial<typeof import('../sync/files')>;
    if (typeof files.sweepTempFilesAsync === 'function') void files.sweepTempFilesAsync().catch(() => undefined);
  } catch {
    log('files.temp_sweep_unavailable');
  }
}

export default function RootLayout() {
  useEffect(() => wirePush(), []);
  useEffect(() => sweepTempFiles(), []);
  const [covered, setCovered] = useState(false);

  // K8-69 (8) LOCK GUARD: EVERY route goes to /unlock while the app is locked, however it was entered - a native deep
  // link, a push tap, a direct web load of /wo/<uuid> (no native intent on the web target) - checked on the route
  // itself, not only on the AppState/interval ticks. The deep-link allow-list is not the lock.
  const pathname = usePathnameSafe();
  // the ticks below read the CURRENT route: a screen already exempt (the lock screen itself) is never replaced again,
  // so a 5 s tick can never remount /unlock and drop its PIN entry or its message
  const pathRef = useRef<string | null>(pathname);
  const relock = (): void => {
    if (pathRef.current !== null && LockExempt.has(pathRef.current)) return;
    router.replace('/unlock');
  };
  useEffect(() => {
    pathRef.current = pathname;
    if (pathname === null) return;
    try {
      // W4b (K8-98 8): a signed-out app on any other route goes to the entry (-> sign-in, or /unlock when a PIN and an
      // offline grant exist) - a cold web load of a deep URL, a native deep link, a stale stack
      if (!SignedOutAllowed.has(pathname) && !sessionPresent()) { router.replace('/'); return; }
      if (LockExempt.has(pathname)) return;
      // W6-F M1 (K8-109): keyed on a SESSION (a bearer OR the offline grant's person), never on hasAccess() alone - an
      // offline-unlocked phone has no access token and must still re-lock
      if (appLock().locked() && sessionPresent()) router.replace('/unlock');
    } catch {
      log('lock.guard_unavailable');
    }
  }, [pathname]);

  useEffect(() => {
    // MOB-22-AC2: an idle workstation user is signed out; the next user picks their profile and authenticates
    setWorkstationIdleHandler(() => {
      if (typeof session.signOutAsync === 'function') void session.signOutAsync().catch(() => undefined);
      router.replace('/workstation');
    });
    return () => setWorkstationIdleHandler(null);
  }, []);

  useEffect(() => {
    const sub = AppState.addEventListener('change', state => {
      if (state === 'background' || state === 'inactive') setCovered(true); // FIRST: before anything can throw
      else if (state === 'active') setCovered(false);
      const lock = appLock();
      if (state === 'background' || state === 'inactive') {
        lock.background();
      } else if (state === 'active') {
        lock.tick();
        if (lock.locked() && sessionPresent()) relock();
      }
    });
    // fix 3 (verify_48f3a92 #3): foreground IDLE locks too (R8-24) - the interval ticks; touches below reset it
    const ticker = setInterval(() => {
      const lock = appLock();
      lock.tick();
      workstation().tick(); // MOB-22-AC2: the administrator's idle minutes (no number of the device's own)
      if (lock.locked() && sessionPresent()) relock();
    }, 5_000);
    return () => { sub.remove(); clearInterval(ticker); };
  }, []);

  return (
    // fix 3 (verify_48f3a92 #3): every tap anywhere counts as activity (R8-24) - the root wrapper feeds touch()
    <View style={{ flex: 1 }} onTouchStart={() => { appLock().touch(); workstation().touch(); }}>
      <Stack
        screenOptions={{
          // W2 (K8-89): the mockups' mm-head (Back on a pushed screen, never on My day; the h1) + mm-sync strip
          header: (props: HeaderProps) => <AppHeader {...props} />,
          headerStyle: { backgroundColor: Color.tint },
          headerTintColor: Color.brandDark,
          contentStyle: { backgroundColor: Color.page },
        }}
      >
        <Stack.Screen name="index" options={{ headerShown: false }} />
        <Stack.Screen name="sign-in" options={{ title: 'Sign in' }} />
        <Stack.Screen name="sign-in/mfa" options={{ title: 'Second step' }} />
        <Stack.Screen name="my-day" options={{ title: 'My day' }} />
        <Stack.Screen name="sync/index" options={{ title: 'Sync' }} />
        <Stack.Screen name="sync/ledger" options={{ title: 'Sent entries' }} />
        <Stack.Screen name="sync/conflict/[opId]" options={{ title: 'Conflict' }} />
        <Stack.Screen name="sync/rejected/[opId]" options={{ title: 'Rejected entry' }} />
        <Stack.Screen name="sync/held/[opId]" options={{ title: 'Held entry' }} />
        <Stack.Screen name="sync/uploads" options={{ title: 'Upload queue' }} />
        <Stack.Screen name="settings/download" options={{ title: 'Downloads' }} />
        <Stack.Screen name="unlock" options={{ headerShown: false }} />
        <Stack.Screen name="pin-setup" options={{ title: 'Choose your PIN' }} />
        <Stack.Screen name="wo/index" options={{ title: 'Work orders' }} />
        <Stack.Screen name="wo/[id]" options={{ title: 'Work order' }} />
        <Stack.Screen name="wo/[id]/status" options={{ title: 'Change status' }} />
        <Stack.Screen name="wo/[id]/checklist" options={{ title: 'Checklist' }} />
        <Stack.Screen name="wo/[id]/time" options={{ title: 'Time' }} />
        <Stack.Screen name="wo/[id]/readings" options={{ title: 'Readings' }} />
        <Stack.Screen name="wo/[id]/notes" options={{ title: 'Notes' }} />
        <Stack.Screen name="wo/[id]/parts" options={{ title: 'Parts' }} />
        <Stack.Screen name="wo/[id]/closeout" options={{ title: 'Close out' }} />
        <Stack.Screen name="wo/[id]/sign" options={{ title: 'Sign' }} />
        <Stack.Screen name="wo/[id]/doc/[docId]" options={{ title: 'Document' }} />
        <Stack.Screen name="request-new" options={{ title: 'New request' }} />
        <Stack.Screen name="scan" options={{ title: 'Scan' }} />
        <Stack.Screen name="asset/[id]" options={{ title: 'Asset' }} />
        <Stack.Screen name="preuse/[cycleId]" options={{ title: 'Pre-use check' }} />
        <Stack.Screen name="camera" options={{ title: 'Photos' }} />
        <Stack.Screen name="camera/capture" options={{ title: 'Take photo' }} />
        <Stack.Screen name="camera/queue" options={{ title: 'Upload queue' }} />
        <Stack.Screen name="camera/markup" options={{ title: 'Mark up' }} />
        <Stack.Screen name="countsheet/[id]" options={{ title: 'Count sheet' }} />
        <Stack.Screen name="settings/index" options={{ title: 'Settings' }} />
        <Stack.Screen name="settings/notifications" options={{ title: 'Notification settings' }} />
        <Stack.Screen name="settings/device" options={{ title: 'This device' }} />
        <Stack.Screen name="notifications/index" options={{ title: 'Notifications' }} />
        <Stack.Screen name="notifications/[id]" options={{ title: 'Notification' }} />
        <Stack.Screen name="workstation" options={{ title: 'Switch user' }} />
        <Stack.Screen name="wipe" options={{ headerShown: false, gestureEnabled: false }} />
        <Stack.Screen name="settings/privacy" options={{ title: 'Privacy' }} />
        <Stack.Screen name="+not-found" options={{ title: 'Not found' }} />
      </Stack>
      {/* W6-F M9 (K8-109): the web TEST TARGET (its key sits beside its data) says so on EVERY route; native never */}
      {/* W6-G: the banner never takes a tap - a long screen's bottom action (Sync now under five rows) stays tappable */}
      {Platform.OS === 'web' && (
        <View pointerEvents="none">
          <Text testID="ww-web-target-banner" style={styles.banner}>{WebTargetBanner}</Text>
        </View>
      )}
      {/* W6-I (K8-116 (6), MOB-14-AC4): the in-app notice of a new notification (the fake provider: no OS push) */}
      <InAppNotice />
      {/* W2 (K8-89): the mockups' mm-tabs on My day, Scan, New, Sync, Settings, Notifications and the work list */}
      {pathname !== null && showsTabBar(pathname) && hasAccess() && <TabBar current={pathname} />}
      {covered && (
        <View
          testID="ww-privacy-cover"
          style={styles.cover}
        />
      )}
    </View>
  );
}

const styles = StyleSheet.create({
  banner: { fontSize: Font.caption, color: Color.warning, textAlign: 'center', paddingVertical: Size.s1, backgroundColor: Color.page },
  cover: { position: 'absolute', top: 0, left: 0, right: 0, bottom: 0, backgroundColor: Color.page, zIndex: 1000, elevation: 1000 },
});
