// Run 8 W6-I (K8-116 (2), MOB-21-AC4; scr-mob-signin "Account deactivated", scr-mob-sync "Quarantine notice"): after the
// server refused this person's session, the entries handed to the quarantine intake are named on the screen the person is
// left on - "<n> entries are held for administrator review". Read from the active partition's queue through the runtime
// (lazy: a suite without the sync layer shows nothing) and re-read when a pass hands entries over.
import { useEffect, useState } from 'react';
import { StyleSheet, Text, View } from 'react-native';
import { Color, Font, Size } from './tokens';

export function useHeldForReview(onChange?: () => void): string | null {
  const [words, setWords] = useState<string | null>(null);
  useEffect(() => {
    let gone = false;
    let off: (() => void) | undefined;
    try {
      // eslint-disable-next-line @typescript-eslint/no-require-imports
      const runtime = require('../sync/runtime') as Partial<typeof import('../sync/runtime')>;
      const read = () => {
        if (typeof runtime.heldForReviewAsync !== 'function') return;
        void runtime.heldForReviewAsync().then(w => { if (!gone) { setWords(w); onChange?.(); } }).catch(() => undefined);
      };
      read();
      if (typeof runtime.onHeldForReview === 'function') off = runtime.onHeldForReview(read);
    } catch {
      // the runtime module itself is absent (test targets without the sync layer)
    }
    return () => { gone = true; off?.(); };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);
  return words;
}

export function HeldBanner({ words, testID }: { words: string | null; testID: string }) {
  if (words === null) return null;
  return (
    <View style={styles.banner} accessibilityRole="alert" testID={testID}>
      <Text style={styles.title}>{words}</Text>
      <Text style={styles.body}>Ask your administrator. Entries saved on this device are held for the office to review; nothing was deleted.</Text>
    </View>
  );
}

const styles = StyleSheet.create({
  banner: { padding: Size.s3, gap: Size.s1, borderRadius: Size.radius, borderWidth: 1, borderColor: Color.danger, backgroundColor: Color.surface },
  title: { fontSize: Font.body, color: Color.danger, fontWeight: '600' },
  body: { fontSize: Font.body, color: Color.ink },
});
