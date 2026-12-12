// Run 8 MR8-05 (scr-mob-signin): organization, email, password. A wrong-credentials refusal stays generic (PLT-13); the
// password never persists anywhere. Thin screen: all logic in src/auth/session.ts.
// W1 (K8-87 live defect 2): a refusal that is NOT about the credentials (authenticator enrolment pending, password
// expired, organization inactive) tells the person what to do - on the web - never the wrong-credentials line.
// W1 (MR8-17-AC3): on a personal phone a different person is refused BEFORE the MFA step while the previous person's
// unsent entries wait on this install; the previous person signing in again sends them.
import { useState } from 'react';
import { ActivityIndicator, Pressable, StyleSheet, Text, TextInput, View } from 'react-native';
import { router } from 'expo-router';
import { signInAsync, type SignInStep } from '../auth/session';
import { hasPinAsync } from '../auth/appLock';
import { afterSignInHref } from '../domain/deepLink';
import { Color, Font, Size } from '../ui/tokens';
import { HeldBanner, useHeldForReview } from '../ui/HeldBanner';

export const GenericRefusal = 'Sign-in did not work. Check the organization, email and password.';

/** The words for each non-credential refusal: what the person does next, and where. */
export function signInGuidance(status: SignInStep['status']): string {
  switch (status) {
    case 'mfa_enrolment_required':
      return "Your account needs multi-factor sign-in before it can be used. Set up multi-factor sign-in on the web: sign in at your organization's Wrenchwell address in a computer browser and follow the authenticator steps, then sign in here.";
    case 'password_expired':
      return "Your password has expired. Change it on the web: sign in at your organization's Wrenchwell address in a computer browser and choose a new password, then sign in here with it.";
    case 'org_inactive':
      return 'This organization is not active, so nobody can sign in here or on the web. Ask your administrator.';
    case 'locked':
      return 'This account is locked for a while. Try again later.';
    default:
      return GenericRefusal;
  }
}

/** MR8-17-AC3 wording (scr-mob-settings "Sign out with entries waiting"). */
export function previousUserWaitingMessage(n: number): string {
  return `${n} ${n === 1 ? 'entry' : 'entries'} from the previous user ${n === 1 ? 'is' : 'are'} waiting. They stay on this device under that person's name and no one else can see them. The previous user signs in to send them first.`;
}

/** Lazy: the sync runtime loads only when a sign-in is submitted (screens and suites that mock the session stay light). */
async function waitingForPreviousUserAsync(organization: string, email: string): Promise<number> {
  try {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const runtime = require('../sync/runtime') as Partial<typeof import('../sync/runtime')>;
    if (typeof runtime.previousUserWaitingAsync !== 'function') return 0;
    try {
      return await runtime.previousUserWaitingAsync(organization, email);
    } catch {
      return -1; // K8-88: a failed check is never "nothing waiting" - fail closed
    }
  } catch {
    return 0; // the runtime module itself is absent (test targets without the sync layer)
  }
}

export default function SignIn() {
  const held = useHeldForReview();
  const [organization, setOrganization] = useState('');
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState<string | null>(null);

  async function submit() {
    setBusy(true);
    setMessage(null);
    try {
      const waiting = await waitingForPreviousUserAsync(organization, email);
      if (waiting < 0) {
        setPassword('');
        setMessage("Entries from the previous user could not be checked. Ask your administrator to remove this phone's data."); // K8-88
        return;
      }
      if (waiting > 0) {
        setPassword('');
        setMessage(previousUserWaitingMessage(waiting));
        return;
      }

      const step = await signInAsync(organization.trim(), email.trim(), password);
      setPassword('');
      // fix 3 (verify_48f3a92 #1): the first sign-in ENROLS a PIN before anything else opens (MOB-19-AC1)
      if (step.status === 'signed_in') router.replace(afterSignInHref(await hasPinAsync()) as never); // K8-82 a9: the held link, or dropped
      else if (step.status === 'mfa_required') router.push({ pathname: '/sign-in/mfa', params: { ticket: step.ticket } });
      else setMessage(signInGuidance(step.status));
    } finally {
      setBusy(false);
    }
  }

  return (
    <View style={styles.page}>
      <Text style={styles.heading}>Wrenchwell</Text>
      {/* W6-I (K8-116 (2), MOB-21-AC4; scr-mob-signin "Account deactivated") */}
      <HeldBanner words={held} testID="ww-signin-held" />
      <TextInput style={styles.field} placeholder="Organization" autoCapitalize="none" autoCorrect={false}
        value={organization} onChangeText={setOrganization} testID="ww-org" />
      <TextInput style={styles.field} placeholder="Email" autoCapitalize="none" autoCorrect={false}
        keyboardType="email-address" value={email} onChangeText={setEmail} testID="ww-email" />
      <TextInput style={styles.field} placeholder="Password" secureTextEntry value={password}
        onChangeText={setPassword} testID="ww-password" />
      {message && <Text style={styles.message} testID="ww-signin-message" accessibilityRole="alert">{message}</Text>}
      <Pressable accessibilityRole="button" style={styles.primary} onPress={submit} disabled={busy} testID="ww-sign-in">
        {busy ? <ActivityIndicator color={Color.primaryFg} /> : <Text style={styles.primaryText}>Sign in</Text>}
      </Pressable>
      {/* R5a MR8-33-AC1 (K8-67 11): the methods the app does not have yet are named honestly and do nothing */}
      {['Passkey', 'Single sign-on'].map(method => (
        <View key={method} style={styles.unavailable} accessibilityState={{ disabled: true }}>
          <Text style={styles.unavailableName}>{method}</Text>
          <Text style={styles.unavailableNote}>Not available in the app yet</Text>
        </View>
      ))}
    </View>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, padding: Size.s5, gap: Size.s3, justifyContent: 'center', maxWidth: 480, width: '100%', alignSelf: 'center' },
  heading: { fontSize: Font.heading, color: Color.brandDark, fontWeight: '600', textAlign: 'center', marginBottom: Size.s4 },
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
  unavailable: {
    minHeight: Size.target, borderRadius: Size.radius, borderWidth: 1, borderColor: Color.border, backgroundColor: Color.tint,
    paddingHorizontal: Size.s3, paddingVertical: Size.s2, justifyContent: 'center',
  },
  unavailableName: { fontSize: Font.body, color: Color.mid },
  unavailableNote: { fontSize: Font.caption, color: Color.muted },
});
