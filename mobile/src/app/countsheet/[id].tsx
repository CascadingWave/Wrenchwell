// Run 8 R3b scr-mob-countsheet (MOB-05-AC4): a blind cycle count on the device - the counted quantities for the
// assigned lines queue; the VARIANCE is computed on the server, never shown or sent from the device (the sheet
// carries no system quantity to compare against, so no variance can leak).
import { useLocalSearchParams } from 'expo-router';
import { useEffect, useRef, useState } from 'react';
import { ScrollView, StyleSheet, Text, TextInput, View } from 'react-native';
import { buildCountLineOp } from '../../ops/builders';
import { validateQuantity } from '../../domain/measure';
import { notSavedText } from '../../queue';
import { syncWorldAsync } from '../../sync/runtime';
import { Button, SaveFailed } from '../../ui/controls';
import { Color, Font, Size } from '../../ui/tokens';

type Line = { id: string; part: string; bin: string };
type CountValue = { code: string; storeroom: string; lines: Line[] };

export default function CountSheet() {
  const { id } = useLocalSearchParams<{ id: string }>();
  const [sheet, setSheet] = useState<CountValue | null>(null);
  const [permissions, setPermissions] = useState<string[]>([]);
  const [counts, setCounts] = useState<Record<string, string>>({});
  const [saved, setSaved] = useState(false);
  const [failed, setFailed] = useState<string | null>(null); // W4a: a save that did not reach the device
  const [refused, setRefused] = useState<Record<string, string>>({}); // W4b (MOB-17-AC4): a line's inline refusal
  const alive = useRef(true);
  useEffect(() => () => { alive.current = false; }, []);

  useEffect(() => {
    void (async () => {
      const { store } = await syncWorldAsync();
      const value = (await store.get('count', String(id)))?.value as CountValue | undefined;
      const perms = (await store.get('lookup', 'auth_me'))?.value as { permissions?: string[] } | undefined;
      if (alive.current) { setSheet(value ?? null); setPermissions(perms?.permissions ?? []); }
    })();
  }, [id]);

  if (sheet === null) return <View style={styles.page}><Text style={styles.lead}>Count sheet not downloaded.</Text></View>;

  // review fix (verify_779a03b C5): the count line route needs inventory.count; a baseline Technician holds inventory.view
  // only (Storeroom/Supervisor count). The screen gates on the downloaded permission so a technician is told plainly rather
  // than queuing an op the server 403s. The server stays the backstop when auth_me is not yet downloaded.
  const mayCount = permissions.includes('inventory.count');

  async function saveAsync() {
    if (!mayCount) return;
    // review fix (verify_779a03b A2/C6): the server takes ONE counted quantity per line at PUT .../lines/{lineId}
    // (CountLineBody), never a POST array - so each entered line queues its own op under a fresh UUIDv7 id (the composite
    // id could not bind in a Guid-only reconcile). PUT is idempotent on the line, so a re-count overwrites, never doubles.
    const entered = sheet!.lines.filter(l => counts[l.id] !== undefined && counts[l.id].trim().length > 0);
    setFailed(null);
    // W4b (MOB-17-AC4): every entered quantity passes the check first; a refused line is named inline and NOTHING is
    // queued until it is corrected (the whole-only half waits for a count line's unit, K8-98 7)
    const problems: Record<string, string> = {};
    for (const l of entered) {
      const check = validateQuantity(Number(counts[l.id]), { wholeOnly: false });
      if ('error' in check) problems[l.id] = check.error;
    }
    setRefused(problems);
    if (Object.keys(problems).length > 0) { setSaved(false); return; }
    const { queue } = await syncWorldAsync();
    const occurredAt = new Date().toISOString();
    let done = 0;
    try {
      for (const l of entered) {
        const op = buildCountLineOp(String(id), l.id, Number(counts[l.id]));
        await queue.enqueue(
          { collection: 'count_entry', id: op.opId, value: { countId: String(id), lineId: l.id }, updatedAt: occurredAt }, op);
        done++;
      }
    } catch (e) {
      // each line is its own op: say how many were kept before the one that was not
      setSaved(false);
      setFailed(`${done > 0 ? `${done} of ${entered.length} lines saved. ` : ''}${notSavedText(e)}`);
      return;
    }

    setSaved(true);
  }

  return (
    <ScrollView style={styles.page} contentContainerStyle={styles.body}>
      <Text style={styles.heading}>{sheet.code} - {sheet.storeroom}</Text>
      {sheet.lines.map(line => (
        <View key={line.id}>
        <View style={styles.row}>
          <View style={styles.rowBody}>
            <Text style={styles.part}>{line.part}</Text>
            <Text style={styles.caption}>Bin {line.bin}</Text>
          </View>
          <TextInput testID={`ww-count-${line.id}`} accessibilityLabel={`Counted ${line.part}`} style={styles.input}
            value={counts[line.id] ?? ''} onChangeText={v => setCounts(c => ({ ...c, [line.id]: v }))} keyboardType="numeric" />
        </View>
        {refused[line.id] !== undefined && <Text style={styles.refused} accessibilityLiveRegion="polite">{refused[line.id]}</Text>}
        </View>
      ))}
      {mayCount
        ? <Button title="Save" onPress={() => void saveAsync()} />
        : <Text style={styles.lead}>Counting is done by a storeroom user. You do not have permission to count on this device.</Text>}
      {saved && <Text style={styles.message}>Saved on this device, not yet sent.</Text>}
      <SaveFailed text={failed} />
    </ScrollView>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page },
  body: { padding: Size.s4, gap: Size.s2 },
  heading: { fontSize: Font.heading, color: Color.ink, fontWeight: '600' },
  row: { flexDirection: 'row', alignItems: 'center', gap: Size.s2, paddingVertical: Size.s2 },
  rowBody: { flex: 1 },
  part: { fontSize: Font.body, color: Color.ink },
  caption: { fontSize: Font.caption, color: Color.mid },
  input: {
    width: 80, minHeight: Size.target, borderWidth: 1, borderColor: Color.border, borderRadius: Size.radius,
    paddingHorizontal: Size.s3, fontSize: Font.heading, color: Color.ink, backgroundColor: Color.surface, textAlign: 'center',
  },
  message: { fontSize: Font.body, color: Color.ink },
  refused: { fontSize: Font.body, color: Color.warning, fontWeight: '600' },
  lead: { fontSize: Font.body, color: Color.ink, padding: Size.s4 },
});
