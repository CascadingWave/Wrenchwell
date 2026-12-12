// Run 8 review fix round 3 (verify_48f3a92 #1) - MOB-19-AC1: the PIN is ENROLLED as a real step after the first
// sign-in; a refused PIN shows its reason and nothing navigates. Only the salted verifier is ever stored.
// R5b MOB-19-AC4 (r5bContract B4, scr-mob-pin-setup): when the phone can offer biometric, "Also allow fingerprint or
// face" (checked as in the mockup); biometric is turned on only AFTER the PIN was accepted. typeof-guarded (K8-79 5).
import { router } from 'expo-router';
import { useEffect, useState } from 'react';
import { Pressable, StyleSheet, Text, TextInput, View } from 'react-native';
import * as AppLockModule from '../auth/appLock';
import { setPinAsync } from '../auth/appLock';
import { Color, Font, Size } from '../ui/tokens';

export default function PinSetup() {
  const [pin, setPin] = useState('');
  const [reason, setReason] = useState<string | null>(null);
  const [canOffer, setCanOffer] = useState(false);
  const [allowBio, setAllowBio] = useState(true);

  useEffect(() => {
    const m = AppLockModule as Partial<typeof AppLockModule>;
    if (typeof m.canOfferBiometricAsync !== 'function') return;
    let alive = true;
    m.canOfferBiometricAsync().then(ok => { if (alive) setCanOffer(ok === true); }, () => undefined);
    return () => { alive = false; };
  }, []);

  async function save() {
    const outcome = await setPinAsync(pin);
    if (outcome.ok) {
      const m = AppLockModule as Partial<typeof AppLockModule>;
      if (typeof m.setBiometricEnabledAsync === 'function') {
        try {
          // only now: a PIN exists. ALWAYS written (K8-82 b1): an unticked box or a phone that cannot offer it writes
          // false, so an older choice never survives a re-enrolment
          await m.setBiometricEnabledAsync(canOffer && allowBio);
        } catch {
          // the keystore refused: the PIN alone unlocks; biometric can be turned on later
        }
      }
      router.replace('/my-day');
      return;
    }

    setReason(outcome.reason);
    setPin('');
  }

  return (
    <View style={styles.page}>
      <Text style={styles.heading}>Choose your PIN</Text>
      <Text style={styles.caption}>At least 6 digits. It unlocks this app on this device; your entries stay safe either way.</Text>
      <TextInput
        testID="ww-pin-setup-pin"
        accessibilityLabel="New PIN"
        style={styles.input}
        value={pin}
        onChangeText={setPin}
        keyboardType="number-pad"
        secureTextEntry
        maxLength={12}
      />
      {canOffer && (
        <Pressable
          accessibilityRole="checkbox"
          accessibilityState={{ checked: allowBio }}
          accessibilityLabel="Also allow fingerprint or face"
          style={styles.check}
          onPress={() => setAllowBio(v => !v)}
        >
          <View style={[styles.box, allowBio && styles.boxOn]}>
            {allowBio && <Text style={styles.tick}>✓</Text>}
          </View>
          <Text style={styles.checkLabel}>Also allow fingerprint or face</Text>
        </Pressable>
      )}
      <Pressable testID="ww-pin-setup-save" accessibilityRole="button" style={styles.button} onPress={() => void save()}>
        <Text style={styles.buttonText}>Save PIN</Text>
      </Pressable>
      {reason !== null && <Text style={styles.message}>{reason}</Text>}
    </View>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page, padding: Size.s4, gap: Size.s2, justifyContent: 'center' },
  heading: { fontSize: Font.heading, color: Color.ink, fontWeight: '600', textAlign: 'center' },
  caption: { fontSize: Font.caption, color: Color.mid, textAlign: 'center' },
  input: {
    minHeight: Size.target, borderWidth: 1, borderColor: Color.border, borderRadius: Size.radius,
    paddingHorizontal: Size.s3, fontSize: Font.heading, color: Color.ink, backgroundColor: Color.surface,
    textAlign: 'center', letterSpacing: 8,
  },
  button: {
    minHeight: Size.target, borderRadius: Size.radius, backgroundColor: Color.primaryBg, borderWidth: 1,
    borderColor: Color.primaryBorder, alignItems: 'center', justifyContent: 'center',
  },
  buttonText: { fontSize: Font.critical, color: Color.primaryFg, fontWeight: '600' },
  check: { minHeight: Size.target, flexDirection: 'row', alignItems: 'center', gap: Size.s3 },
  box: {
    width: 28, height: 28, borderRadius: 4, borderWidth: 2, borderColor: Color.controlBorder,
    backgroundColor: Color.surface, alignItems: 'center', justifyContent: 'center',
  },
  boxOn: { backgroundColor: Color.primaryBg },
  tick: { fontSize: Font.body, color: Color.primaryFg, fontWeight: '700' },
  checkLabel: { fontSize: Font.body, color: Color.ink, flexShrink: 1 },
  message: { fontSize: Font.body, color: Color.warning, textAlign: 'center' },
});
