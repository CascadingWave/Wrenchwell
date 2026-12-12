// Run 8 R2 scr-mob-rejected (MR8-18-AC3, MOB-10-AC3): the server's reason, the entry kept readable and editable.
// W4a (WOM-36-AC3, MOB-07-AC3; K8-85 item 8): the banner says "Not accepted" with the SERVER's own reason (from the
// ledger row that parked it, never a bare status code); a time entry typed by hand opens PRE-FILLED as entered (start,
// end, late reason) and "Send again" resends the corrected entry as the same operation (applied exactly once). Other
// kinds keep "Edit" (back to the entry's screen) until their own editors are wired.
import { router, useLocalSearchParams } from 'expo-router';
import { useEffect, useRef, useState } from 'react';
import { StyleSheet, Text, TextInput, View } from 'react-native';
import { lateMarginMinutes } from '../../../config/lateMargin';
import { needsLateReason } from '../../../domain';
import { checkHandTime, formatLocal, LateFallbackMinutes, parseLocal } from '../../../domain/handTime';
import { photoServiceFor } from '../../../media/photoService';
import { notSavedText, resubmitRejectedAsync } from '../../../queue';
import { syncWorldAsync } from '../../../sync/runtime';
import { parkedReason } from '../../../sync/ui';
import type { QueueOp } from '../../../store/types';
import { Button, SaveFailed } from '../../../ui/controls';
import { Color, Font, Size } from '../../../ui/tokens';

type TimeBody = { id?: string; hours?: number; occurredAt?: string; note?: string; lateReason?: string };

const KindLabels: Record<string, string> = {
  time_entry: 'Time entry', part_issue: 'Part issue', reading: 'Reading', note: 'Note', step_result: 'Checklist step',
  transition: 'Status change', closeout: 'Closeout', signature: 'Signature', request: 'Request',
};

/** A hand-entered time (POST .../time with hours and occurred-at) - the one kind editable here today. */
function handTimeOf(op: QueueOp): TimeBody | null {
  if (op.kind !== 'time_entry' || !/\/time$/.test(op.path)) return null;
  const body = op.body as TimeBody | undefined;
  return body !== undefined && typeof body.hours === 'number' && typeof body.occurredAt === 'string' ? body : null;
}

export default function RejectedScreen() {
  const { opId } = useLocalSearchParams<{ opId: string }>();
  const [op, setOp] = useState<QueueOp | null | 'missing'>(null);
  const [reason, setReason] = useState<string | null>(null);
  const [startText, setStartText] = useState('');
  const [endText, setEndText] = useState('');
  const [lateReason, setLateReason] = useState('');
  const [problem, setProblem] = useState<string | null>(null);
  const [failed, setFailed] = useState<string | null>(null);
  const [sent, setSent] = useState(false);
  const [photoCount, setPhotoCount] = useState(0);
  const sending = useRef(false);

  useEffect(() => {
    void (async () => {
      const { store } = await syncWorldAsync();
      const found = await store.getOp(String(opId));
      if (found === undefined) { setOp('missing'); return; }
      setReason(parkedReason(found, await store.listLedger(found.opId)) ?? null);
      const time = handTimeOf(found);
      if (time !== null) {
        // pre-filled AS ENTERED: start = the occurred-at, end = start + the hours the person entered
        const start = new Date(time.occurredAt!);
        setStartText(formatLocal(start));
        setEndText(formatLocal(new Date(start.getTime() + time.hours! * 3_600_000)));
        setLateReason(time.lateReason ?? '');
      }

      // K8-102 (3): a refused request's photos are held on the device - reached from here through the Upload queue
      if (found.kind === 'request') {
        const photos = photoServiceFor(store);
        await photos.startAsync().catch(() => undefined);
        photos.tick(); // the hold is decided on a tick (the parent op is refused)
        setPhotoCount((await photos.rows(found.opId)).length);
      }

      setOp(found);
    })().catch(() => setOp('missing'));
  }, [opId]);

  if (op === null) return <View style={styles.page}><Text style={styles.lead}>Loading...</Text></View>;
  if (op === 'missing') return <View style={styles.page}><Text style={styles.lead}>This entry is no longer on this device.</Text></View>;

  const time = handTimeOf(op);
  const margin = lateMarginMinutes() ?? LateFallbackMinutes;
  const start = parseLocal(startText);
  const late = start !== null && needsLateReason(start.getTime(), Date.now(), margin);

  async function sendAgainAsync() {
    if (op === null || op === 'missing' || time === null || sending.current) return;
    const checked = checkHandTime(startText, endText, lateReason, margin, Date.now());
    if (!checked.ok) { setProblem(checked.problem ?? 'Enter a reason for the late entry.'); return; }
    setProblem(null);
    setFailed(null);
    sending.current = true;
    try {
      const { store, engine } = await syncWorldAsync();
      const body: TimeBody = {
        ...time, hours: checked.hours, occurredAt: checked.occurredAt,
        // a late entry keeps the person's reason; one no longer late keeps the reason it was sent with
        lateReason: checked.lateReason ?? time.lateReason,
      };
      await resubmitRejectedAsync(store, op.opId, body, checked.occurredAt);
      setSent(true);
      void engine.syncNow().catch(() => undefined); // a pass: the Sync screen re-reads (K8-90 onPass)
      router.back();
    } catch (e) {
      setFailed(notSavedText(e));
    } finally {
      sending.current = false;
    }
  }

  return (
    <View style={styles.page}>
      <Text style={styles.heading} accessibilityRole="header">Rejected</Text>
      <Text style={styles.caption}>{KindLabels[op.kind] ?? op.kind.replace(/_/g, ' ')}</Text>
      <View style={styles.banner} accessibilityRole="alert">
        <Text style={styles.bannerTitle}>{'✖'} Not accepted</Text>
        <Text style={styles.body}>{reason ?? 'The server refused this entry without a reason.'}</Text>
      </View>

      {time !== null && (
        <View style={styles.block}>
          <Text style={styles.label} nativeID="ww-rejected-start-label">Start</Text>
          <TextInput testID="ww-time-start" accessibilityLabel="Start" accessibilityLabelledBy="ww-rejected-start-label"
            style={styles.input} value={startText} onChangeText={setStartText} placeholder="YYYY-MM-DD HH:MM" autoCapitalize="none" />
          <Text style={styles.label} nativeID="ww-rejected-end-label">End</Text>
          <TextInput testID="ww-time-end" accessibilityLabel="End" accessibilityLabelledBy="ww-rejected-end-label"
            style={styles.input} value={endText} onChangeText={setEndText} placeholder="YYYY-MM-DD HH:MM" autoCapitalize="none" />
          {late && (
            <View style={styles.block}>
              <Text style={styles.label} nativeID="ww-rejected-reason-label">Reason</Text>
              <TextInput testID="ww-late-reason" accessibilityLabel="Reason for the late entry" accessibilityHint="Required."
                style={styles.input} value={lateReason} onChangeText={setLateReason} multiline />
            </View>
          )}
          {problem !== null && <Text style={styles.problem} accessibilityRole="alert">{problem}</Text>}
          <Button title="Send again" onPress={() => void sendAgainAsync()} />
        </View>
      )}
      {time === null && <Button title="Edit" onPress={() => router.back()} />}
      {op.kind === 'request' && photoCount > 0 && (
        <View style={styles.block}>
          <Text style={styles.body}>{photoCount === 1 ? '1 photo of this request is kept on this phone.' : `${photoCount} photos of this request are kept on this phone.`}</Text>
          <Button title="Upload queue" variant="secondary"
            onPress={() => router.push(`/sync/uploads?recordId=${encodeURIComponent(op.opId)}`)} />
        </View>
      )}
      {sent && <Text style={styles.body} accessibilityLiveRegion="polite">Saved on this device, not yet sent.</Text>}
      <SaveFailed text={failed} />
    </View>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page, padding: Size.s4, gap: Size.s3 },
  heading: { fontSize: Font.heading, color: Color.ink, fontWeight: '600' },
  caption: { fontSize: Font.caption, color: Color.mid },
  lead: { fontSize: Font.body, color: Color.ink },
  body: { fontSize: Font.body, color: Color.ink },
  block: { gap: Size.s2 },
  label: { fontSize: Font.body, color: Color.ink, fontWeight: '600' },
  input: {
    minHeight: Size.target, borderWidth: 1, borderColor: Color.controlBorder, borderRadius: Size.radius,
    paddingHorizontal: Size.s3, fontSize: Font.body, color: Color.ink, backgroundColor: Color.surface,
  },
  banner: { gap: Size.s1, padding: Size.s3, borderRadius: Size.radius, borderWidth: 1, borderColor: Color.danger, backgroundColor: Color.surface },
  bannerTitle: { fontSize: Font.body, color: Color.danger, fontWeight: '600' },
  problem: { fontSize: Font.body, color: Color.danger },
});
