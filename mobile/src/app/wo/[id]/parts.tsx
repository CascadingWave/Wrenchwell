// Run 8 R3b scr-mob-parts / scr-mob-part-issue (MOB-04, R8-29): the parts panel. On-device stock is ADVISORY and
// wears its "as of <time>" - an issue decrements the LOCAL view only and queues ONE op under its operation id (the
// route replays by it, so a double tap never double-issues). A shortfall comes back rejected at sync; the device
// never silently reverses and never invents a confirmed figure (Gwendolyn's lens).
// W2 (K8-89): the mockup's bottom bar "Scan part" opens Scan (scr-mob-parts mm-bar).
import { router, useLocalSearchParams } from 'expo-router';
import { useEffect, useRef, useState } from 'react';
import { ScrollView, StyleSheet, Text, View } from 'react-native';
import { buildPartIssueOp } from '../../../ops/builders';
import { validateQuantity } from '../../../domain/measure';
import { notSavedText } from '../../../queue';
import { syncWorldAsync } from '../../../sync/runtime';
import { uuidV7 } from '../../../auth/session';
import { Button, ListRow, SaveFailed } from '../../../ui/controls';
import { siteClock } from '../../../ui/RecordTimes';
import { Color, Font, Size } from '../../../ui/tokens';

// R5a K8-68 S2: bin is the display CODE (shown), binId the bin's id the issue route takes (sent, never shown)
// W6-G (K8-112, MOB-06-AC1): the FEED's fields (SyncPartLine) - part = the description, code = the part number, bin the bin
// code and onHand the storeroom figure, each nullable on the wire (a line with no storeroom has neither bin nor figure)
type PartLine = { id: string; part: string | null; code: string | null; bin: string | null; binId?: string | null; onHand: number | null; asOf: string };

/** W6-G (MOB-06-AC1, scr-mob-parts "12 on hand (as of 06:58)"): the figure's time as HH:MM in the site's zone - never an ISO. */
function asOfClock(asOf: string, timeZone: string | undefined): string {
  if (Number.isNaN(Date.parse(asOf))) return asOf;
  try {
    if (timeZone !== undefined && timeZone.length > 0) return siteClock(asOf, timeZone);
  } catch {
    // an unknown zone: the device's own clock below
  }
  const d = new Date(asOf);
  const p = (n: number) => String(n).padStart(2, '0');
  return `${p(d.getHours())}:${p(d.getMinutes())}`;
}

function lineTitle(l: PartLine): string {
  const name = l.part ?? l.code ?? 'Part';
  return l.code !== null && l.code !== undefined && l.code.length > 0 && l.code !== name ? `${name} (${l.code})` : name;
}

function lineCaption(l: PartLine, timeZone: string | undefined): string {
  const figure = typeof l.onHand === 'number' ? `On hand ${l.onHand}` : 'On hand not known';
  const where = l.bin !== null && l.bin !== undefined && l.bin.length > 0 ? ` in ${l.bin}` : '';
  return `${figure}${where} - as of ${asOfClock(l.asOf, timeZone)}`;
}

export default function Parts() {
  const { id } = useLocalSearchParams<{ id: string }>();
  const [lines, setLines] = useState<PartLine[]>([]);
  const [timeZone, setTimeZone] = useState<string | undefined>(undefined);
  const [open, setOpen] = useState<PartLine | null>(null);
  const [qty, setQty] = useState(1);
  const [saved, setSaved] = useState(false);
  const [failed, setFailed] = useState<string | null>(null); // W4a: a save that did not reach the device
  const alive = useRef(true);
  useEffect(() => () => { alive.current = false; }, []);

  useEffect(() => {
    void (async () => {
      const { store } = await syncWorldAsync();
      const value = (await store.get('work_order', String(id)))?.value as { partLines?: PartLine[]; siteTimeZone?: string } | undefined;
      if (alive.current) { setLines(value?.partLines ?? []); setTimeZone(value?.siteTimeZone); }
    })();
  }, [id]);

  async function issueAsync() {
    // the issue route takes the bin's ID; a line downloaded without one cannot be issued offline (never the display code)
    if (open === null || open.binId === undefined || open.binId === null || open.binId.length === 0) {
      if (open !== null) setFailed('This part has no bin on the device, so it cannot be issued here. Ask Stores.');
      return;
    }
    // W4b (MOB-17-AC4): the quantity check runs before anything is queued (the whole-only half waits for a line's unit, K8-98 7)
    const check = validateQuantity(qty, { wholeOnly: false });
    if ('error' in check) { setFailed(check.error); return; }
    const { queue } = await syncWorldAsync();
    const op = buildPartIssueOp(String(id), open.id, qty, open.binId, { operationId: uuidV7() });
    setFailed(null);
    try {
      await queue.enqueue({ collection: 'part_issue', id: op.opId, value: op.body, updatedAt: op.occurredAt }, op);
    } catch (e) {
      setFailed(notSavedText(e)); // nothing moved: the on-hand view stays as it was
      return;
    }

    // the LOCAL (advisory) view moves; the confirmed figure only exists once the server answers
    setLines(lines.map(l => l.id === open.id && typeof l.onHand === 'number' ? { ...l, onHand: l.onHand - qty } : l));
    setOpen(null);
    setQty(1);
    setSaved(true);
  }

  return (
    <View style={styles.page}>
    <ScrollView style={styles.page}>
      {lines.map(line => (
        <ListRow key={line.id} title={lineTitle(line)}
          caption={lineCaption(line, timeZone)}
          onPress={() => { setOpen(line); setQty(1); }} />
      ))}
      {open !== null && (
        <View style={styles.sheet}>
          <Text style={styles.body}>{lineTitle(open)}{open.bin !== null && open.bin !== undefined ? ` - bin ${open.bin}` : ''}</Text>
          <View style={styles.stepper}>
            <Button title="-" variant="secondary" onPress={() => setQty(Math.max(1, qty - 1))} />
            <Text style={styles.qty}>{qty}</Text>
            <Button title="+" variant="secondary" onPress={() => setQty(qty + 1)} />
          </View>
          <Button title={`Issue ${qty}`} onPress={() => void issueAsync()} />
        </View>
      )}
      {saved && <Text style={styles.message}>Saved on this device - stock confirms when it is sent.</Text>}
      <SaveFailed text={failed} />
    </ScrollView>
    <View style={styles.bar}>
      <Button title="Scan part" onPress={() => router.push('/scan')} />
    </View>
    </View>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page },
  sheet: { padding: Size.s4, gap: Size.s3 },
  body: { fontSize: Font.body, color: Color.ink },
  stepper: { flexDirection: 'row', alignItems: 'center', gap: Size.s3 },
  qty: { fontSize: Font.heading, color: Color.ink, minWidth: 32, textAlign: 'center' },
  message: { fontSize: Font.body, color: Color.ink, padding: Size.s4 },
  bar: { padding: Size.s4, borderTopWidth: 1, borderTopColor: Color.border, backgroundColor: Color.surface },
});
