// Run 8 W6-I (K8-116 (4), MR8-18-AC3; the K8-96 device-route pattern): the held-entry screen, opened by a tap on a held row
// of the Sync screen. It shows the entry as it was saved on this device (kept, readable) and the administrator's decision
// read from GET /api/v1/mobile/sync/quarantine - "Held for administrator review", then "Rejected: <reason>" or "Accepted".
import { useLocalSearchParams } from 'expo-router';
import { useEffect, useState } from 'react';
import { ScrollView, StyleSheet, Text, View } from 'react-native';
import { syncWorldAsync } from '../../../sync/runtime';
import { heldDecisionsAsync, type HeldDecision } from '../../../sync/quarantine';
import { entryAge, entryName, HeldView, recordNumbersAsync } from '../../../sync/ui';
import type { QueueOp } from '../../../store/types';
import { Color, Font, Size } from '../../../ui/tokens';

/** The entry's own words as saved (its plain text and number fields), so the held entry stays readable. */
function readableLines(body: unknown): string[] {
  if (body === null || typeof body !== 'object') return [];
  const out: string[] = [];
  for (const [k, v] of Object.entries(body as Record<string, unknown>)) {
    if (k === 'id' || k === 'rowVersion' || /Id$/.test(k)) continue;
    if ((typeof v === 'string' && v.length > 0) || typeof v === 'number' || typeof v === 'boolean') {
      out.push(`${k.replace(/([A-Z])/g, ' $1').replace(/_/g, ' ').toLowerCase()}: ${String(v)}`);
    }
    if (out.length >= 8) break;
  }
  return out;
}

export default function HeldEntryScreen() {
  const { opId } = useLocalSearchParams<{ opId: string }>();
  const [op, setOp] = useState<QueueOp | null | 'missing'>(null);
  const [label, setLabel] = useState('Entry');
  const [decision, setDecision] = useState<HeldDecision | undefined>(undefined);

  useEffect(() => {
    void (async () => {
      const { store } = await syncWorldAsync();
      const found = await store.getOp(String(opId));
      if (found === undefined) { setOp('missing'); return; }
      const numbers = await recordNumbersAsync(store, [found]);
      setLabel(entryName(found.kind, numbers[found.recordKey]));
      setDecision((await heldDecisionsAsync(store).catch(() => new Map<string, HeldDecision>())).get(found.opId));
      setOp(found);
    })().catch(() => setOp('missing'));
  }, [opId]);

  if (op === null) return <View style={styles.page}><Text style={styles.lead}>Loading...</Text></View>;
  if (op === 'missing') return <View style={styles.page}><Text style={styles.lead}>This entry is no longer on this device.</Text></View>;

  const status = decision?.status ?? 'held';
  return (
    <ScrollView style={styles.page}>
      <HeldView status={status} decisionReason={decision?.decisionReason ?? undefined} entryLabel={label} replayed={decision?.replayed === true} />
      <View style={styles.entry}>
        {entryAge(op) !== '' && <Text style={styles.caption}>Saved {entryAge(op)}</Text>}
        {readableLines(op.body).map((line, i) => <Text key={i} style={styles.body}>{line}</Text>)}
        <Text style={styles.caption}>Kept on this device. Nothing was deleted.</Text>
      </View>
    </ScrollView>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page },
  lead: { fontSize: Font.body, color: Color.ink, padding: Size.s4 },
  entry: { paddingHorizontal: Size.s4, gap: Size.s1 },
  body: { fontSize: Font.body, color: Color.ink },
  caption: { fontSize: Font.caption, color: Color.mid },
});
