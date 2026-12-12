// Run 8 R3a MOB-15 (R8-38): the ONE shared control set - screens use these so the usability baseline cannot drift.
// Primary actions at least 48x48 (minHeight/minWidth, never a fixed height so 200% font scaling grows the control
// instead of clipping), body text at least 16, status always a TEXT word (+ icon glyph), never colour alone.
import { Pressable, StyleSheet, Text, View } from 'react-native';
import { Color, Font, Size } from './tokens';

export function Button({ title, onPress, variant = 'primary', disabled = false }: {
  title: string;
  onPress: () => void;
  variant?: 'primary' | 'secondary';
  disabled?: boolean; // Run 12 R6 cluster H: a control that cannot act now (announced disabled, ignores presses)
}) {
  return (
    <Pressable
      testID="ww-button"
      accessibilityRole="button"
      accessibilityLabel={title}
      accessibilityState={disabled ? { disabled: true } : undefined}
      disabled={disabled}
      style={[styles.button, variant === 'secondary' && styles.buttonSecondary, disabled && styles.buttonDisabled]}
      onPress={onPress}
    >
      <Text style={styles.buttonText}>{title}</Text>
    </Pressable>
  );
}

const StatusGlyphs: Record<string, string> = {
  waiting: '⏳', // hourglass
  rejected: '⚠', // warning sign
  conflict: '↔', // left-right arrow
  held: '⏸', // pause
  sent: '✓', // check
};

export function ListRow({ title, status, caption, onPress }: {
  title: string;
  /** The status always READS: its label word (plus an icon glyph) - greyscale-safe by construction (MOB-15-AC3). */
  status?: { label: string; icon?: string };
  caption?: string;
  onPress?: () => void;
}) {
  return (
    <Pressable testID="ww-list-row" accessibilityRole={onPress !== undefined ? 'button' : 'text'} style={styles.row} onPress={onPress}>
      <View style={styles.rowBody}>
        <Text style={styles.rowTitle}>{title}</Text>
        {caption !== undefined && <Text style={styles.rowCaption}>{caption}</Text>}
      </View>
      {status !== undefined && (
        <View style={styles.rowStatusWrap}>
          <Text style={styles.rowStatus}>{status.icon ?? StatusGlyphs[status.label.toLowerCase()] ?? ''}</Text>
          <Text style={styles.rowStatus}>{status.label}</Text>
        </View>
      )}
    </Pressable>
  );
}

const styles = StyleSheet.create({
  button: {
    minHeight: Size.target, minWidth: Size.target, borderRadius: Size.radius, backgroundColor: Color.primaryBg,
    borderWidth: 1, borderColor: Color.primaryBorder, alignItems: 'center', justifyContent: 'center',
    paddingHorizontal: Size.s5, paddingVertical: Size.s2,
  },
  // review fix (verify_779a03b #7): a control OUTLINE must reach 3:1 on the surface - Color.border (1.36:1) is a
  // divider tone, not a control edge; controlBorder (#6E6C9A) is 4.91:1, the value the usability baseline claims
  buttonSecondary: { backgroundColor: Color.surface, borderColor: Color.controlBorder },
  buttonDisabled: { backgroundColor: Color.chipNeutralBg, borderColor: Color.border }, // Run 12 R6 cluster H: announced disabled too (accessibilityState)
  buttonText: { fontSize: Font.body, color: Color.primaryFg, fontWeight: '600' },
  row: {
    minHeight: Size.target, flexDirection: 'row', alignItems: 'center', gap: Size.s2,
    paddingHorizontal: Size.s4, paddingVertical: Size.s2,
    borderBottomWidth: 1, borderBottomColor: Color.border, backgroundColor: Color.surface,
  },
  rowBody: { flex: 1, gap: 2 },
  rowTitle: { fontSize: Font.body, color: Color.ink },
  rowCaption: { fontSize: Font.caption, color: Color.mid },
  rowStatusWrap: { flexDirection: 'row', alignItems: 'center', gap: 4 },
  rowStatus: { fontSize: Font.body, color: Color.ink },
});

/** W4a (K8-96 6, MR8-11-AC3 / OS3): a save that did not reach the device is SAID, announced, never silent. */
export function SaveFailed({ text }: { text: string | null }) {
  if (text === null) return null;
  return (
    <Text testID="ww-save-failed" accessibilityRole="alert" accessibilityLiveRegion="assertive" style={failStyles.text}>
      {text}
    </Text>
  );
}

const failStyles = StyleSheet.create({
  text: { fontSize: Font.body, color: Color.danger, fontWeight: '600' },
});
