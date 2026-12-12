// Run 8 R3b scr-mob-time (MOB-04-AC2): the offline timer. review fix (verify_779a03b C4/A6): the server stamps a bare
// StartTimerRequest at APPLY time, so a queued start/stop pair would land a stop before its own start (422). Instead the
// device times the work itself - a DURABLE local "running" marker holds the real start, and STOP queues ONE AddTime op
// (hours computed on the device, occurred-at = the real start, late reason for the margin). The marker lives in the local
// store, so it survives navigation and a kill (A6): leaving the screen can no longer strand a run or invite a double start.
// R5b (r5bContract B2/B6, K8-79): "Add time by hand" - Start/End as "YYYY-MM-DD HH:MM" in device local time; an entry
// whose start is older than the organization's late margin (GET /mobile/config, 5-minute fallback before it is
// downloaded - R8-23) asks ONCE for the user's reason, and Save is refused until one is given. Stop on a live timer is
// unchanged (no prompt). After Stop or Save with no network the screen stays and says "not yet sent" (MOB-25-R8-AC2).
import { useLocalSearchParams } from 'expo-router';
import { useCallback, useEffect, useRef, useState } from 'react';
import { StyleSheet, Text, TextInput, View } from 'react-native';
import { lateMarginMinutes } from '../../../config/lateMargin';
import { needsLateReason } from '../../../domain';
import { checkHandTime, hoursBetween, LateFallbackMinutes, parseLocal } from '../../../domain/handTime';
import { buildTimeAddOp } from '../../../ops/builders';
import { notSavedText } from '../../../queue';
import { syncWorldAsync } from '../../../sync/runtime';
import { Button, SaveFailed } from '../../../ui/controls';
import { Color, Font, Size } from '../../../ui/tokens';

const RunningTimer = 'timer_running'; // local-store collection: one marker per work order while its timer runs
const SavedNotSent = 'Saved on this device, not yet sent.';

export default function TimeScreen() {
  const { id } = useLocalSearchParams<{ id: string }>();
  const [startedAt, setStartedAt] = useState<string | null>(null);
  const [saved, setSaved] = useState(false);
  const [adding, setAdding] = useState(false);
  const [startText, setStartText] = useState('');
  const [endText, setEndText] = useState('');
  const [reason, setReason] = useState('');
  const [problem, setProblem] = useState<string | null>(null);
  const [failed, setFailed] = useState<string | null>(null); // W4a: a save that did not reach the device
  const alive = useRef(true);
  useEffect(() => () => { alive.current = false; }, []);

  const refresh = useCallback(async () => {
    const { store } = await syncWorldAsync();
    const marker = (await store.get(RunningTimer, String(id)))?.value as { startedAt: string } | undefined;
    if (!alive.current) return;
    setStartedAt(marker?.startedAt ?? null);
  }, [id]);

  useEffect(() => { void refresh(); }, [refresh]);

  async function startAsync() {
    const { store } = await syncWorldAsync();
    const now = new Date().toISOString();
    await store.put({ collection: RunningTimer, id: String(id), value: { startedAt: now }, updatedAt: now });
    setSaved(false);
    setStartedAt(now);
  }

  async function stopAsync() {
    if (startedAt === null) return;
    const { store, queue } = await syncWorldAsync();
    const endedAt = new Date().toISOString();
    const hours = hoursBetween(Date.parse(startedAt), Date.parse(endedAt));
    const op = buildTimeAddOp(String(id), { hours, occurredAt: startedAt }); // occurred-at = real start; late reason default
    setFailed(null);
    try {
      await queue.enqueue({ collection: 'time_entry', id: op.opId, value: op.body, updatedAt: endedAt }, op);
    } catch (e) {
      setFailed(notSavedText(e)); // the timer keeps running: its marker is still on the device
      return;
    }

    await store.remove(RunningTimer, String(id)); // the run is banked as an op; the marker's job is done
    if (!alive.current) return;
    setStartedAt(null);
    setSaved(true);
  }

  const margin = lateMarginMinutes() ?? LateFallbackMinutes;
  const start = parseLocal(startText);
  const late = start !== null && needsLateReason(start.getTime(), Date.now(), margin);

  function openAdd() {
    setAdding(true);
    setSaved(false);
    setStartText('');
    setEndText('');
    setReason('');
    setProblem(null);
  }

  async function saveAddAsync() {
    const checked = checkHandTime(startText, endText, reason, lateMarginMinutes() ?? LateFallbackMinutes, Date.now());
    if (!checked.ok) {
      setProblem(checked.problem); // null: the "Required." hint under the reason field already says what is missing
      return;
    }

    const { queue } = await syncWorldAsync();
    const op = buildTimeAddOp(String(id), {
      hours: checked.hours,
      occurredAt: checked.occurredAt,
      ...(checked.lateReason !== undefined ? { lateReason: checked.lateReason } : {}),
    });
    setFailed(null);
    try {
      await queue.enqueue({ collection: 'time_entry', id: op.opId, value: op.body, updatedAt: new Date().toISOString() }, op);
    } catch (err) {
      setFailed(notSavedText(err)); // the typed times stay in the form to try again
      return;
    }

    if (!alive.current) return;
    setAdding(false);
    setProblem(null);
    setSaved(true);
  }

  return (
    <View style={styles.page}>
      <Text style={styles.heading}>Time</Text>
      {!adding && (
        <View style={styles.block}>
          {startedAt === null
            ? <Button title="Start timer" onPress={() => void startAsync()} />
            : (
              <View style={styles.block}>
                <Text style={styles.body}>Running since {startedAt} - saved on this device either way.</Text>
                <Button title="Stop timer" onPress={() => void stopAsync()} />
              </View>
            )}
          <Button title="Add time by hand" variant="secondary" onPress={openAdd} />
        </View>
      )}
      {adding && (
        <View style={styles.block}>
          <Text style={styles.subheading}>Add time</Text>
          {late && (
            <View style={styles.banner} accessibilityRole="alert">
              <Text style={styles.bannerTitle}>Late entry</Text>
              <Text style={styles.body}>{`This time is more than ${margin} minutes older than now. A reason is saved with it and the entry is marked late.`}</Text>
            </View>
          )}
          <Text style={styles.label} nativeID="ww-time-start-label">Start</Text>
          <TextInput
            testID="ww-time-start"
            accessibilityLabel="Start"
            accessibilityLabelledBy="ww-time-start-label"
            style={styles.input}
            value={startText}
            onChangeText={setStartText}
            placeholder="YYYY-MM-DD HH:MM"
            autoCapitalize="none"
          />
          <Text style={styles.label} nativeID="ww-time-end-label">End</Text>
          <TextInput
            testID="ww-time-end"
            accessibilityLabel="End"
            accessibilityLabelledBy="ww-time-end-label"
            style={styles.input}
            value={endText}
            onChangeText={setEndText}
            placeholder="YYYY-MM-DD HH:MM"
            autoCapitalize="none"
          />
          {late && (
            <View style={styles.block}>
              <Text style={styles.label} nativeID="ww-late-reason-label">Reason</Text>
              <Text style={styles.hint} nativeID="ww-late-reason-hint">Required.</Text>
              <TextInput
                testID="ww-late-reason"
                accessibilityLabel="Reason for the late entry"
                accessibilityHint="Required."
                style={styles.input}
                value={reason}
                onChangeText={setReason}
                placeholder="Enter a reason for the late entry."
                multiline
              />
            </View>
          )}
          {problem !== null && <Text style={styles.problem} accessibilityRole="alert">{problem}</Text>}
          <View style={styles.actions}>
            <Button title="Cancel" variant="secondary" onPress={() => { setAdding(false); setProblem(null); }} />
            <Button title="Save time" onPress={() => void saveAddAsync()} />
          </View>
        </View>
      )}
      {saved && <Text style={styles.message} accessibilityLiveRegion="polite">{SavedNotSent}</Text>}
      <SaveFailed text={failed} />
    </View>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page, padding: Size.s4, gap: Size.s3 },
  heading: { fontSize: Font.heading, color: Color.ink, fontWeight: '600' },
  subheading: { fontSize: Font.critical, color: Color.ink, fontWeight: '600' },
  body: { fontSize: Font.body, color: Color.ink },
  block: { gap: Size.s3 },
  label: { fontSize: Font.body, color: Color.ink, fontWeight: '600' },
  hint: { fontSize: Font.caption, color: Color.warning },
  input: {
    minHeight: Size.target, borderWidth: 1, borderColor: Color.controlBorder, borderRadius: Size.radius,
    paddingHorizontal: Size.s3, fontSize: Font.body, color: Color.ink, backgroundColor: Color.surface,
  },
  banner: {
    gap: Size.s1, padding: Size.s3, borderRadius: Size.radius, backgroundColor: Color.chipWarningBg,
    borderWidth: 1, borderColor: Color.warning,
  },
  bannerTitle: { fontSize: Font.body, color: Color.chipWarningFg, fontWeight: '600' },
  actions: { flexDirection: 'row', gap: Size.s3, justifyContent: 'flex-end' },
  problem: { fontSize: Font.body, color: Color.danger },
  message: { fontSize: Font.body, color: Color.success },
});
