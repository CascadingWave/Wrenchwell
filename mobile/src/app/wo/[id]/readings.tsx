// Run 8 R3b scr-mob-readings (MOB-04, MOB-17): numeric entry with the unit shown and the range checked ON THE
// DEVICE (validateReading) - the module's exact message blocks the save until corrected (or a note confirms a
// cumulative decrease). The value and unit are stored AS TYPED; the server re-validates at apply.
import { useLocalSearchParams } from 'expo-router';
import { useEffect, useRef, useState } from 'react';
import { StyleSheet, Text, TextInput, View } from 'react-native';
import { validateReading } from '../../../domain/measure';
import { buildReadingOp } from '../../../ops/builders';
import { notSavedText } from '../../../queue';
import { syncWorldAsync } from '../../../sync/runtime';
import { Button, SaveFailed } from '../../../ui/controls';
import { Color, Font, Size } from '../../../ui/tokens';

// K8-114 (4): unitCode (SyncMeter, the meter's unit CODE) is what the op sends; unit is the label shown. An older feed
// without the code sends the label, as before.
type Meter = { id: string; name: string; unit: string; unitCode?: string | null; min?: number | null; max?: number | null; decimals?: number; lastValue?: number | null; cumulative?: boolean };

export default function Readings() {
  const { id } = useLocalSearchParams<{ id: string }>();
  const [meter, setMeter] = useState<Meter | null>(null);
  const [text, setText] = useState('');
  const [message, setMessage] = useState<string | null>(null);
  const [failed, setFailed] = useState<string | null>(null); // W4a: a save that did not reach the device
  const [decrease, setDecrease] = useState<string | null>(null); // the confirm prompt, when a cumulative value dropped
  const [note, setNote] = useState(''); // the why for a confirmed decrease
  // W6-G (MOB-17-AC1, K8-112): an out-of-range value withholds Save until the value is corrected (any edit offers it again)
  const [outOfRange, setOutOfRange] = useState(false);
  const alive = useRef(true);
  useEffect(() => () => { alive.current = false; }, []);

  useEffect(() => {
    void (async () => {
      const { store } = await syncWorldAsync();
      const meters = (await store.get('work_order', String(id)))?.value as { meters?: Meter[] } | undefined;
      if (alive.current) setMeter(meters?.meters?.[0] ?? null);
    })();
  }, [id]);

  if (meter === null) return <View style={styles.page}><Text style={styles.lead}>No meter on this work order.</Text></View>;

  // review fix (verify_779a03b A5): an empty box is NOT zero - Number('') is 0, which would silently save a 0 reading.
  // An empty or blank entry is refused before any validation runs.
  async function saveAsync() {
    setMessage(null);
    if (text.trim().length === 0) { setMessage('Enter a reading.'); return; }
    const value = Number(text);
    const check = validateReading(value, meter!);
    if ('error' in check) { setMessage(check.error); setDecrease(null); setOutOfRange(true); return; }
    if ('confirm' in check) { setDecrease(check.message); return; } // show the confirm + note control; do not save yet
    await commitAsync(value, undefined);
  }

  // the confirmed-decrease path: a reason is required, then the reading saves carrying that note (A5)
  async function confirmDecreaseAsync() {
    if (note.trim().length === 0) { setMessage('Say why the reading is lower before confirming.'); return; }
    await commitAsync(Number(text), note.trim());
  }

  async function commitAsync(value: number, decreaseNote: string | undefined) {
    const { queue } = await syncWorldAsync();
    const occurredAt = new Date().toISOString();
    // MOB-17-AC3 (K8-107 (2)): the op carries the value AND the meter's unit - its code (K8-114 (4)), else the label
    const unit = typeof meter!.unitCode === 'string' && meter!.unitCode.length > 0 ? meter!.unitCode : meter!.unit;
    const op = buildReadingOp({ id: meter!.id, unit }, value, unit, occurredAt, { note: decreaseNote });
    setFailed(null);
    try {
      await queue.enqueue({ collection: 'reading', id: op.opId, value: op.body, updatedAt: occurredAt }, op);
    } catch (e) {
      setFailed(notSavedText(e)); // the typed value stays in the box to try again
      return;
    }

    setMessage('Saved on this device, not yet sent');
    setText('');
    setDecrease(null);
    setNote('');
  }

  return (
    <View style={styles.page}>
      <Text style={styles.heading}>{meter.name}</Text>
      {/* W6-G (K8-112): a meter with no plausible range shows no range (null is no bound) */}
      <Text style={styles.caption}>{meter.min != null || meter.max != null ? `${meter.min ?? '-'} to ${meter.max ?? '-'} ` : ''}{meter.unit}</Text>
      <View style={styles.row}>
        <TextInput testID="ww-reading-value" accessibilityLabel="Reading value" style={styles.input} value={text}
          onChangeText={t => { setText(t); if (outOfRange) { setOutOfRange(false); setMessage(null); } }} keyboardType="numeric" />
        <Text style={styles.unit}>{meter.unit}</Text>
      </View>
      {decrease === null && !outOfRange && <Button title="Save reading" onPress={() => void saveAsync()} />}
      {decrease !== null && (
        <View testID="ww-reading-decrease" style={styles.confirm}>
          <Text style={styles.why}>{decrease}</Text>
          <TextInput testID="ww-reading-note" accessibilityLabel="Why the reading is lower" style={styles.input}
            value={note} onChangeText={setNote} multiline />
          <Button title="Confirm reading" onPress={() => void confirmDecreaseAsync()} />
        </View>
      )}
      {message !== null && <Text style={styles.message}>{message}</Text>}
      <SaveFailed text={failed} />
    </View>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page, padding: Size.s4, gap: Size.s3 },
  heading: { fontSize: Font.heading, color: Color.ink, fontWeight: '600' },
  caption: { fontSize: Font.caption, color: Color.mid },
  row: { flexDirection: 'row', alignItems: 'center', gap: Size.s2 },
  input: {
    flex: 1, minHeight: Size.target, borderWidth: 1, borderColor: Color.border, borderRadius: Size.radius,
    paddingHorizontal: Size.s3, fontSize: Font.heading, color: Color.ink, backgroundColor: Color.surface,
  },
  unit: { fontSize: Font.body, color: Color.ink },
  confirm: { gap: Size.s2 },
  why: { fontSize: Font.body, color: Color.warning },
  message: { fontSize: Font.body, color: Color.ink },
  lead: { fontSize: Font.body, color: Color.ink },
});
