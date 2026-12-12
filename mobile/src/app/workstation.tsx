// Run 8 R4b scr-mob-workstation (MOB-22, PLT-53-R8, MOB-18, K8-63 4/5): the shared device's user picker and badge
// sign-in. Each profile shows its OWN waiting count (its own partition); removing a profile that holds entries is
// refused with the module's words. The badge is the REAL "WWB:" 20-character format (scan or type), then the PIN:
// QR alone gives nothing, and a wrong PIN, an unknown badge or something that is not a badge all read the SAME
// generic message. No fingerprint or face unlock on this PIN step; the idle time shown is the server's.
import { router } from 'expo-router';
import { useCallback, useEffect, useState } from 'react';
import { Pressable, ScrollView, StyleSheet, Text, TextInput, View } from 'react-native';
import * as session from '../auth/session';
import * as ws from '../workstation';
import { parseBadge } from '../workstation/badge';
import { takePendingLink } from '../domain/deepLink';
import { Button } from '../ui/controls';
import { Color, Font, Size } from '../ui/tokens';

/** MobileEndpoints.cs BadgeNotRecognised - the web badge's words, the same for every refusal (MOB-22-AC3). */
const Generic = 'We could not sign you in with that badge.';

// eslint-disable-next-line @typescript-eslint/no-require-imports
const { CameraView, useCameraPermissions } = require('expo-camera') as typeof import('expo-camera');
const Locked = 'This badge is locked. Ask a supervisor to unlock it.';

type ProfileRow = { userId: string; displayName: string; unsynced: number };

function waitingText(n: number): string {
  return n < 0 ? 'Waiting entries unknown' : n === 0 ? 'Nothing waiting' : n === 1 ? '1 entry waiting to send' : `${n} entries waiting to send`;
}

/** The signed-in badge user's id and name: GET /api/v1/auth/me when it answers, else the offline grant's user id. */
async function signedInUserAsync(): Promise<{ userId: string; displayName: string } | null> {
  const me = await session.client().get<{ user?: { id?: string; name?: string } }>('/api/v1/auth/me');
  if (me.kind === 'ok' && typeof me.body?.user?.id === 'string') {
    return { userId: me.body.user.id, displayName: me.body.user.name ?? 'Signed-in user' };
  }

  const fromGrant = typeof session.grantUserIdAsync === 'function' ? await session.grantUserIdAsync() : null;
  return fromGrant !== null ? { userId: fromGrant, displayName: 'Signed-in user' } : null;
}

export default function Workstation() {
  const [profiles, setProfiles] = useState<ProfileRow[] | null>(null);
  const [idleMinutes, setIdleMinutes] = useState<number | null>(null);
  const [step, setStep] = useState<'badge' | 'pin'>('badge');
  const [code, setCode] = useState('');
  const [pin, setPin] = useState('');
  // the two fields are UNCONTROLLED (each keystroke builds on the field's own text, never on a re-render that may lag);
  // bumping the key remounts them empty
  const [codeKey, setCodeKey] = useState(0);
  const [pinKey, setPinKey] = useState(0);
  const clearPin = () => { setPin(''); setPinKey(k => k + 1); };
  const clearCode = () => { setCode(''); setCodeKey(k => k + 1); };
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<string | null>(null);
  const current = ws.workstation().current();
  const [permission, requestPermission] = useCameraPermissions();

  const loadProfiles = useCallback(async () => {
    try {
      setProfiles(await ws.workstation().profiles());
    } catch {
      setProfiles([]);
    }
  }, []);

  useEffect(() => {
    // W5c (MOB-22): a person signed in before the device became a workstation is adopted first, so the picker lists them
    void (async () => {
      if (typeof ws.adoptSignedInUserAsync === 'function') await ws.adoptSignedInUserAsync();
      await loadProfiles();
    })().catch(() => undefined);
    void (async () => {
      // R8-43: the administrator's idle minutes - the device shows and uses no number of its own
      const res = await session.client().get<{ workstationIdleMinutes?: number }>('/api/v1/mobile/config');
      const minutes = res.kind === 'ok' && typeof res.body?.workstationIdleMinutes === 'number' ? res.body.workstationIdleMinutes : null;
      setIdleMinutes(minutes);
      if (typeof ws.setWorkstationIdleMinutes === 'function') ws.setWorkstationIdleMinutes(minutes);
    })().catch(() => undefined);
  }, [loadProfiles]);

  async function removeAsync(userId: string) {
    const out = await ws.workstation().removeProfile(userId);
    setMessage(out.ok ? 'Profile removed' : out.message);
    await loadProfiles();
  }

  async function continueAsync() {
    if (busy) return;
    const canonical = parseBadge(code);
    const enteredPin = pin;
    clearPin();
    if (canonical === null || enteredPin.length === 0) {
      setMessage(Generic); // not a badge, or the QR alone without the PIN (PLT-53-R8-AC2): never sent
      return;
    }

    setBusy(true);
    setMessage(null);
    try {
      const organization = (typeof session.lastOrganizationAsync === 'function' ? await session.lastOrganizationAsync() : null) ?? '';
      const outcome = await session.badgeSignInAsync(organization, canonical, enteredPin);
      if (outcome.status === 'locked') { setMessage(Locked); return; }
      if (outcome.status !== 'signed_in') { setMessage(Generic); return; }

      // a real badge sign-in always carries the offline grant's user id; without one the profile cannot be named and
      // the session keeps the device's own store (logged, never a guessed partition)
      const user = await signedInUserAsync().catch(() => null);
      if (user === null) {
        // K8-65 (device security): FAIL CLOSED - without a confirmed user the session would open the shared personal store and
        // badge users would share one partition. End the session that just started; nothing is opened.
        setMessage('We could not confirm who signed in. Try again.');
        await session.signOutAsync().catch(() => undefined);
        return;
      }

      {
        const opened = await ws.workstation().signIn(user);
        if (!opened.ok) {
          setMessage(opened.message); // R8-42: the 21st profile is refused; the session it started ends
          await session.signOutAsync().catch(() => undefined);
          return;
        }

        // MOB-18: this user's OWN PIN verifies their signatures on this shared device (the badge PIN the server accepted)
        const station = ws.workstation() as Partial<ws.Workstation>;
        if (typeof station.setPinAsync === 'function') {
          const pinSet = await station.setPinAsync(user.userId, enteredPin);
          if (!pinSet.ok) {
            // W6-G (K8-113 b): no signing PIN, no turn - the reason is shown, the person stays on the PIN step and the
            // turn that just started ends (fail closed: never My day without a PIN that verifies their signatures)
            setMessage(pinSet.reason ?? 'That PIN cannot be used for signing. Pick another.');
            if (typeof station.signOut === 'function') await station.signOut().catch(() => undefined);
            await session.signOutAsync().catch(() => undefined);
            return;
          }
        }
      }

      clearCode();
      setStep('badge');
      takePendingLink(); // K8-82 a9: a user switch drops the previous person's held link
      router.replace('/my-day');
    } finally {
      setBusy(false);
    }
  }

  return (
    <ScrollView style={styles.page} contentContainerStyle={styles.content} keyboardShouldPersistTaps="handled">
      {profiles !== null && profiles.length > 0 && (
        <View style={styles.card}>
          {profiles.map(p => (
            <View key={p.userId} style={styles.row}>
              <View style={styles.rowBody}>
                <Text style={styles.rowTitle}>{p.displayName}</Text>
                <Text style={styles.caption}>{current?.userId === p.userId ? 'Signed in - ' : ''}{waitingText(p.unsynced)}</Text>
              </View>
              <Pressable
                testID={`ww-profile-remove-${p.userId}`}
                accessibilityRole="button"
                accessibilityLabel={`Remove ${p.displayName} from this device`}
                style={styles.remove}
                onPress={() => void removeAsync(p.userId)}
              >
                <Text style={styles.removeText}>Remove</Text>
              </Pressable>
            </View>
          ))}
        </View>
      )}

      {step === 'badge' ? (
        <View style={styles.form}>
          <Text style={styles.heading}>Scan your badge</Text>
          {permission?.granted === true && (
            <CameraView
              style={styles.camera}
              barcodeScannerSettings={{ barcodeTypes: ['qr'] }}
              // the scanned text is untrusted: it only fills the code; the PIN is still required (PLT-53-R8-AC2)
              onBarcodeScanned={r => { if (typeof r.data === 'string') { setCode(r.data); setMessage(null); setStep('pin'); } }}
            />
          )}
          {permission?.granted !== true && (
            <Button title="Use the camera" variant="secondary" onPress={() => { void requestPermission(); }} />
          )}
          <Text style={styles.label}>Or type your badge number</Text>
          <TextInput
            testID="ww-badge-code"
            accessibilityLabel="Badge number"
            style={styles.input}
            key={`code-${codeKey}`}
            defaultValue={code}
            onChangeText={setCode}
            autoCapitalize="characters"
            autoCorrect={false}
          />
          <Button title="Next" onPress={() => { setMessage(null); setStep('pin'); }} />
        </View>
      ) : (
        <View style={styles.form}>
          <Text style={styles.heading}>Enter your PIN</Text>
          <TextInput
            testID="ww-badge-pin"
            accessibilityLabel="Your PIN"
            style={styles.input}
            key={`pin-${pinKey}`}
            onChangeText={setPin}
            keyboardType="number-pad"
            secureTextEntry
            maxLength={12}
          />
          <Button title="Continue" onPress={() => void continueAsync()} />
          <Button title="Back" variant="secondary" onPress={() => { clearPin(); setStep('badge'); }} />
        </View>
      )}

      {message !== null && <Text style={styles.message} accessibilityRole="alert">{message}</Text>}

      <View style={styles.footer}>
        {idleMinutes !== null && <Text style={styles.caption}>Signs out after {idleMinutes} min idle</Text>}
        <Text style={styles.caption}>Each signature asks for your own PIN.</Text>
        <Button title="Sign in with email" variant="secondary" onPress={() => router.push('/sign-in')} />
      </View>
    </ScrollView>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page },
  content: { padding: Size.s4, gap: Size.s4 },
  card: { backgroundColor: Color.surface, borderRadius: Size.radius, borderWidth: 1, borderColor: Color.border },
  row: {
    minHeight: Size.target, flexDirection: 'row', alignItems: 'center', gap: Size.s2,
    paddingHorizontal: Size.s4, paddingVertical: Size.s2, borderBottomWidth: 1, borderBottomColor: Color.border,
  },
  rowBody: { flex: 1, gap: 2 },
  rowTitle: { fontSize: Font.body, color: Color.ink },
  caption: { fontSize: Font.caption, color: Color.mid },
  remove: {
    minHeight: Size.target, minWidth: Size.target, borderRadius: Size.radius, borderWidth: 1, borderColor: Color.controlBorder,
    alignItems: 'center', justifyContent: 'center', paddingHorizontal: Size.s3,
  },
  removeText: { fontSize: Font.body, color: Color.ink },
  form: { gap: Size.s2 },
  heading: { fontSize: Font.heading, color: Color.ink, fontWeight: '600' },
  label: { fontSize: Font.body, color: Color.mid },
  input: {
    minHeight: Size.target, borderWidth: 1, borderColor: Color.controlBorder, borderRadius: Size.radius,
    paddingHorizontal: Size.s3, fontSize: Font.body, color: Color.ink, backgroundColor: Color.surface,
  },
  message: { fontSize: Font.body, color: Color.ink },
  footer: { gap: Size.s2 },
  camera: { height: 220, borderRadius: Size.radius, overflow: 'hidden' },
});
