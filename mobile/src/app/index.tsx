// Run 8 MOB-01 entry, extended by review fix round 3 (verify_48f3a92 #3): a cold start has THREE destinations -
// a live session goes to my day; no session but an ENROLLED PIN and a stored offline grant goes to /unlock (the
// offline technician's entry path, MOB-21); otherwise sign-in. The warm signed-in mount also retries a missed
// device registration (74739ad #3: at a COLD start the token is memory-only and gone, so the retry fires from the
// sign-in and refresh seams instead - this effect only covers the warm path, stated plainly).
// R4b MOB-29-AC2 / R8-49 / K8-54(c): a RELEASE build with a non-https server address shows ONLY "This build needs an
// https server address" at START - no redirect, no request (the check moved here from the session's module load).
import { Redirect } from 'expo-router';
import { useEffect, useState } from 'react';
import { StyleSheet, Text, View } from 'react-native';
import * as session from '../auth/session';
import { hasPinAsync } from '../auth/appLock';
import * as ws from '../workstation';
import { Color, Font, Size } from '../ui/tokens';

function startProblem(): string | null {
  // typeof guard: older suites mock the session partially
  return typeof session.apiBaseProblem === 'function' ? session.apiBaseProblem() : null;
}

export default function Index() {
  const problem = startProblem();
  const signedIn = problem === null && session.hasAccess();
  const [target, setTarget] = useState<string | null>(signedIn ? '/my-day' : null);

  useEffect(() => {
    if (problem !== null) return; // it does nothing else: no keystore read, no request
    // K8-66 (5)+(6): the persisted workstation user (and idle minutes) come back at START, before anything opens
    const restored = (async () => {
      try {
        const station = ws.workstation() as Partial<ws.Workstation>;
        return typeof station.restoreAsync === 'function' ? await station.restoreAsync() : null;
      } catch {
        return null;
      }
    })();
    if (signedIn) {
      void session.retryDeviceRegistrationAsync().catch(() => undefined);
      return;
    }

    void (async () => {
      try {
        const [pin, grant, user] = await Promise.all([hasPinAsync(), session.offlineGrantPayloadAsync(), restored]);
        const mode = typeof ws.deviceModeAsync === 'function' ? await ws.deviceModeAsync().catch(() => null) : null;
        // K8-66 (5): a workstation device never unlocks a session it cannot name - it signs in again (fail closed)
        if (mode === 'workstation' && user === null) { setTarget('/sign-in'); return; }
        setTarget(pin && grant !== null ? '/unlock' : '/sign-in');
      } catch {
        setTarget('/sign-in'); // a keystore error fails toward the online path, never an open app
      }
    })();
  }, [signedIn, problem]);

  if (problem !== null) {
    return (
      <View style={styles.page}>
        <Text style={styles.message} accessibilityRole="alert">{problem}</Text>
      </View>
    );
  }

  if (target === null) return null; // one frame while the keystore answers
  return <Redirect href={target} />;
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page, justifyContent: 'center', padding: Size.s5 },
  message: { fontSize: Font.heading, color: Color.ink, textAlign: 'center' },
});
