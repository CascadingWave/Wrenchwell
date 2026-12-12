// Run 8 R2 scr-mob-unlock + scr-mob-lock (MOB-19, MOB-21): one screen carries both states - the locked banner with
// nothing from the work shown, the PIN entry, the wrong-PIN count, the 30 s delay, and the read-only
// "Sign in online to continue" state when the offline grant has ended. Sync keeps running while locked; no failure
// ever wipes anything (D5). Biometric is the platform prompt when available; the PIN is ALWAYS offered (native-tier
// biometric wiring is an owed item on the entry).
// R5b MOB-19-AC4 (r5bContract B4, scr-mob-unlock "Biometric prompt"): when biometric is available the platform prompt
// starts by itself with "Use PIN instead" beside it; a failed or cancelled prompt falls back to the PIN entry with a
// "Use fingerprint" button; a locked-out / grant-ended answer is the online-required state with no PIN field. The new
// app-lock calls are typeof-guarded (suites that mock appLock without them see the PIN-only screen, K8-79 5).
import { router } from 'expo-router';
import { useEffect, useRef, useState } from 'react';
import { Pressable, StyleSheet, Text, TextInput, View } from 'react-native';
import * as AppLockModule from '../auth/appLock';
import { unlockWithPinAsync, type UnlockOutcome } from '../auth/appLock';
import { appNotificationRouter } from '../push/router';
import { takePendingLink } from '../domain/deepLink';
import { Color, Font, Size } from '../ui/tokens';

type BioOutcome = UnlockOutcome | { ok: false; reason: 'biometric_failed' | 'biometric_unavailable'; requireOnline: false };

/** The biometric calls when the app-lock module provides them (older suites mock it without them). */
function biometricApi(): { available: () => Promise<boolean>; unlock: () => Promise<BioOutcome> } | null {
  const m = AppLockModule as Partial<typeof AppLockModule>;
  return typeof m.biometricAvailableAsync === 'function' && typeof m.unlockWithBiometricAsync === 'function'
    ? { available: m.biometricAvailableAsync, unlock: m.unlockWithBiometricAsync }
    : null;
}

export default function UnlockScreen() {
  const [pin, setPin] = useState('');
  const [message, setMessage] = useState<string | null>(null);
  const [onlineRequired, setOnlineRequired] = useState(false);
  // 'checking' until the app lock answers whether biometric is available; 'bio' while the platform prompt is up
  const [mode, setMode] = useState<'checking' | 'bio' | 'pin'>(() => (biometricApi() !== null ? 'checking' : 'pin'));
  const [bioOffered, setBioOffered] = useState(false);
  const alive = useRef(true);
  useEffect(() => () => { alive.current = false; }, []);

  async function promptBiometricAsync() {
    const api = biometricApi();
    if (api === null) return;
    setMode('bio');
    setMessage(null);
    let outcome: BioOutcome;
    try {
      outcome = await api.unlock();
    } catch {
      outcome = { ok: false, reason: 'biometric_failed', requireOnline: false };
    }
    if (!alive.current) return;
    handle(outcome, true);
  }

  useEffect(() => {
    const api = biometricApi();
    if (api === null) return;
    void (async () => {
      let available = false;
      try {
        available = await api.available();
      } catch {
        available = false;
      }
      if (!alive.current) return;
      setBioOffered(available);
      if (available) void promptBiometricAsync();
      else setMode('pin');
    })();
  }, []); // eslint-disable-line react-hooks/exhaustive-deps

  async function submit() {
    const entered = pin;
    setPin('');
    handle(await unlockWithPinAsync(entered), false);
  }

  function handle(outcome: BioOutcome, fromBiometric: boolean) {
    if (outcome.ok) {
      router.replace(takePendingLink() ?? '/my-day'); // MR8-22: a link held while locked opens NOW, once
      appNotificationRouter()?.unlocked(); // R8-48: a notice tapped while locked opens its detail only NOW, by id
      return;
    }

    if (outcome.reason === 'biometric_failed' || outcome.reason === 'biometric_unavailable') {
      setMode('pin'); // the PIN is always there (cold hands, gloves)
      if (outcome.reason === 'biometric_unavailable') setBioOffered(false);
      return;
    }

    if (fromBiometric) setMode('pin');

    if (outcome.reason === 'no_pin_set') {
      router.replace('/pin-setup'); // fix 3 #1: enrolment is a step, never a bypass
      return;
    }

    if (outcome.reason === 'grant_expired' || outcome.reason === 'locked_out' || outcome.requireOnline) {
      // MOB-21-AC2 / MOB-19-AC3: read-only; the queue and the store are untouched
      setOnlineRequired(true);
      setMessage(outcome.reason === 'grant_expired'
        ? 'Your offline period has ended. Sign in online to continue. Your saved entries are safe and will send after you sign in.'
        : 'Too many tries. Sign in online to continue. Nothing on this device was removed.');
      return;
    }

    const delayUntilMs = 'delayUntilMs' in outcome ? outcome.delayUntilMs : undefined;
    if (fromBiometric) {
      setMessage(delayUntilMs !== undefined ? 'Wait 30 seconds before the next try.' : null);
      return;
    }

    setMessage(delayUntilMs !== undefined
      ? 'That PIN is not right. Wait 30 seconds before the next try.'
      : 'That PIN is not right.');
  }

  return (
    <View style={styles.page}>
      <Text style={styles.heading}>Wrenchwell is locked</Text>
      <Text style={styles.caption}>Your entries are safe on this device.</Text>
      {!onlineRequired && mode === 'bio' && (
        <View style={styles.form}>
          <Text style={styles.label}>Use your fingerprint or face</Text>
          <Pressable accessibilityRole="button" style={styles.buttonSecondary} onPress={() => setMode('pin')}>
            <Text style={styles.buttonText}>Use PIN instead</Text>
          </Pressable>
        </View>
      )}
      {!onlineRequired && mode === 'pin' && (
        <View style={styles.form}>
          <Text style={styles.label}>Enter your PIN</Text>
          <TextInput
            testID="ww-unlock-pin"
            accessibilityLabel="PIN"
            style={styles.input}
            value={pin}
            onChangeText={setPin}
            keyboardType="number-pad"
            secureTextEntry
            maxLength={12}
          />
          <Pressable accessibilityRole="button" style={styles.button} onPress={() => void submit()}>
            <Text style={styles.buttonText}>Unlock</Text>
          </Pressable>
          {bioOffered && (
            <Pressable accessibilityRole="button" style={styles.buttonSecondary} onPress={() => void promptBiometricAsync()}>
              <Text style={styles.buttonText}>Use fingerprint</Text>
            </Pressable>
          )}
        </View>
      )}
      {onlineRequired && (
        <Pressable accessibilityRole="button" style={styles.button} onPress={() => router.replace('/sign-in')}>
          <Text style={styles.buttonText}>Sign in online</Text>
        </Pressable>
      )}
      {message !== null && <Text style={styles.message}>{message}</Text>}
    </View>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page, padding: Size.s4, gap: Size.s2, justifyContent: 'center' },
  heading: { fontSize: Font.heading, color: Color.ink, fontWeight: '600', textAlign: 'center' },
  caption: { fontSize: Font.caption, color: Color.mid, textAlign: 'center' },
  form: { gap: Size.s2, marginTop: Size.s4 },
  label: { fontSize: Font.body, color: Color.ink },
  input: {
    minHeight: Size.target, borderWidth: 1, borderColor: Color.border, borderRadius: Size.radius,
    paddingHorizontal: Size.s3, fontSize: Font.heading, color: Color.ink, backgroundColor: Color.surface,
    textAlign: 'center', letterSpacing: 8,
  },
  button: {
    minHeight: Size.target, borderRadius: Size.radius, backgroundColor: Color.primaryBg, borderWidth: 1,
    borderColor: Color.primaryBorder, alignItems: 'center', justifyContent: 'center',
  },
  buttonSecondary: {
    minHeight: Size.target, borderRadius: Size.radius, backgroundColor: Color.surface, borderWidth: 1,
    borderColor: Color.controlBorder, alignItems: 'center', justifyContent: 'center',
  },
  buttonText: { fontSize: Font.critical, color: Color.primaryFg, fontWeight: '600' },
  message: { fontSize: Font.body, color: Color.warning, textAlign: 'center' },
});
