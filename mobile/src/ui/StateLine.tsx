// Run 8 R8-20 / MOB-07: the persistent, TEXT-LABELLED sync state line on every signed-in screen. Icon plus words,
// never colour alone (UI Standard section 3); the count comes from the local ledger, not from memory (OfflineSync 2.5).
import { Pressable, StyleSheet, Text } from 'react-native';
import { Color, Font, Size } from './tokens';

export type SyncState =
  | { kind: 'synced'; at?: string }
  | { kind: 'waiting'; count: number; offline: boolean }
  | { kind: 'sending'; done: number; total: number }
  | { kind: 'attention'; count: number }
  // W1 (scr-mob-sync Quarantine notice): held for an administrator - not waiting for the network
  | { kind: 'held'; count: number }
  // review fix 2 (verify_f3f6ad0 #5): a server refusal is its own state - never a fabricated attention COUNT
  | { kind: 'refused' }
  // review fix 3 (verify_74739ad #8): 5xx/429 is "did not answer", not "refused" - the two wordings must not contradict
  | { kind: 'no_answer' }
  | { kind: 'update_required' }
  | { kind: 'locked' }
  // K8-127 (MR8-11-AC5): the local store failed its integrity check - kept for the administrator, never "All synced"
  | { kind: 'damaged' };

/**
 * W4b (scr-mob-myday s1 / scr-mob-sync s1 "All synced, 2 min ago"; K8-98 2): an ISO instant reads as its age in words -
 * "All synced, just now" under a minute, else "All synced, <n> min ago" (never a raw ISO or clock time). A value that is
 * not an instant (an older caller's ready-made words) keeps the plain "Synced <words>" form.
 */
export function syncedWords(at: string, nowMs = Date.now()): string {
  const when = /^\d{4}-\d{2}-\d{2}T/.test(at) ? Date.parse(at) : Number.NaN;
  if (Number.isNaN(when)) return `Synced ${at}`;
  const minutes = Math.floor(Math.max(0, nowMs - when) / 60_000);
  return minutes < 1 ? 'All synced, just now' : `All synced, ${minutes} min ago`;
}

export function stateLabel(s: SyncState): string {
  switch (s.kind) {
    case 'synced': return s.at ? syncedWords(s.at) : 'All sent';
    case 'waiting': return s.offline ? `No connection: ${s.count} saved on this device` : `${s.count} waiting to send`;
    case 'sending': return `Sending ${s.done} of ${s.total}`;
    // W6-G (MOB-07-AC2, K8-112): the AC's words - "1 needs attention" ("<n> need attention" for more)
    case 'attention': return s.count === 1 ? '1 needs attention' : `${s.count} need attention`;
    case 'held': return `On hold: administrator review (${s.count})`;
    case 'refused': return 'Could not load - the server refused the request';
    case 'no_answer': return 'Could not load - the server did not answer';
    case 'update_required': return 'Update required to send your entries';
    case 'locked': return 'Locked';
    case 'damaged': return 'Local data damaged: contact your administrator'; // = sync/runtime DamagedWords (the AC's words)
  }
}

export function StateLine({ state, onPress }: { state: SyncState; onPress?: () => void }) {
  const tone = state.kind === 'attention' || state.kind === 'held' || state.kind === 'update_required' || state.kind === 'refused' || state.kind === 'no_answer' || state.kind === 'damaged' ? styles.warn
    : state.kind === 'waiting' ? styles.info
    : styles.ok;
  return (
    <Pressable accessibilityRole="button" onPress={onPress} style={[styles.line, tone]} testID="ww-state-line">
      <Text style={styles.text}>{stateLabel(state)}</Text>
    </Pressable>
  );
}

const styles = StyleSheet.create({
  line: {
    minHeight: Size.target, // MS1: a tappable strip
    justifyContent: 'center',
    paddingHorizontal: Size.s4,
    borderBottomWidth: 1,
    borderBottomColor: Color.border,
  },
  ok: { backgroundColor: Color.chipSuccessBg },
  info: { backgroundColor: Color.chipInfoBg },
  warn: { backgroundColor: Color.chipWarningBg },
  text: { fontSize: Font.body, color: Color.ink },
});
