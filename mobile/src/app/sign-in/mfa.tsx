// Run 8 MR8-05 (scr-mob-mfa): TOTP code or recovery code (D3: native MFA is TOTP and recovery only). After the
// tokens arrive, registration completes (POST /mobile/devices; the device secret is stored once, R8-40/K8-08).
import { useState } from 'react';
import { ActivityIndicator, Pressable, StyleSheet, Text, TextInput, View } from 'react-native';
import { router, useLocalSearchParams } from 'expo-router';
import { verifyMfaAsync } from '../../auth/session';
import { hasPinAsync } from '../../auth/appLock';
import { afterSignInHref } from '../../domain/deepLink';
import { Color, Font, Size } from '../../ui/tokens';

export default function Mfa() {
  const { ticket } = useLocalSearchParams<{ ticket: string }>();
  const [code, setCode] = useState('');
  const [useRecovery, setUseRecovery] = useState(false);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<string | null>(null);

  async function submit() {
    if (!ticket) { setMessage('The sign-in step expired. Start again.'); return; }
    setBusy(true);
    setMessage(null);
    try {
      const step = useRecovery
        ? await verifyMfaAsync(ticket, undefined, code.trim())
        : await verifyMfaAsync(ticket, code.trim());
      if (step.status === 'signed_in') {
        // fix 3 (verify_48f3a92 #1): the first sign-in ENROLS a PIN before anything else opens (MOB-19-AC1)
        router.replace(afterSignInHref(await hasPinAsync()) as never); // K8-82 a9: the held link, or dropped
      } else {
        setCode('');
        setMessage('That code did not work. Enter the current code from your authenticator app.');
      }
    } finally {
      setBusy(false);
    }
  }

  return (
    <View style={styles.page}>
      <Text style={styles.lead}>{useRecovery ? 'Enter one of your recovery codes.' : 'Enter the 6-digit code from your authenticator app.'}</Text>
      <TextInput style={styles.field} placeholder={useRecovery ? 'Recovery code' : '6-digit code'}
        autoCapitalize={useRecovery ? 'characters' : 'none'} autoCorrect={false}
        keyboardType={useRecovery ? 'default' : 'number-pad'} value={code} onChangeText={setCode} testID="ww-mfa-code" />
      {message && <Text style={styles.message}>{message}</Text>}
      <Pressable accessibilityRole="button" style={styles.primary} onPress={submit} disabled={busy} testID="ww-mfa-submit">
        {busy ? <ActivityIndicator color={Color.primaryFg} /> : <Text style={styles.primaryText}>Continue</Text>}
      </Pressable>
      <Pressable accessibilityRole="button" style={styles.alt} onPress={() => { setUseRecovery(!useRecovery); setCode(''); }}>
        <Text style={styles.altText}>{useRecovery ? 'Use the authenticator app instead' : 'Use a recovery code instead'}</Text>
      </Pressable>
    </View>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, padding: Size.s5, gap: Size.s3, justifyContent: 'center', maxWidth: 480, width: '100%', alignSelf: 'center' },
  lead: { fontSize: Font.body, color: Color.ink },
  field: {
    minHeight: Size.target, borderWidth: 1, borderColor: Color.controlBorder, borderRadius: Size.radius,
    paddingHorizontal: Size.s3, fontSize: Font.body, backgroundColor: Color.surface, color: Color.ink,
  },
  message: { fontSize: Font.body, color: Color.danger },
  primary: {
    minHeight: Size.target, borderRadius: Size.radius, backgroundColor: Color.primaryBg, borderWidth: 1,
    borderColor: Color.primaryBorder, alignItems: 'center', justifyContent: 'center',
  },
  primaryText: { fontSize: Font.critical, color: Color.primaryFg, fontWeight: '600' },
  alt: { minHeight: Size.target, alignItems: 'center', justifyContent: 'center' },
  altText: { fontSize: Font.body, color: Color.brandStrong },
});
