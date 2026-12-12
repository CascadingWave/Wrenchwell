// Run 8 R3b scr-mob-checklist (MOB-04-AC1): the runner over the local store and the real queue. The entered count
// comes from the QUEUE (the device's own ledger of step results), so a kill or remount changes nothing; each saved
// step is one step_result op with its rowVersion and occurred-at (the server's 412 path owns conflicts).
// R5a K8-70 (MOB-05-AC3 on the real feed): the safety acknowledgement is ORDER-level - the downloaded safety panel
// (value.safety {acknowledged, items}) shows its items as ONE acknowledgement at the top when it has items and is not
// acknowledged; Acknowledge queues the same safety_ack op. An empty or acknowledged panel offers nothing.
// Run 12 R1e (S28, SAF-22): a lockout/tagout item that names a procedure shows its revision, effective date, the last sync time and the
// newer-revision warning from the feed fields - always, acknowledged or not (the native procedure view; no new screen).
import { useLocalSearchParams } from 'expo-router';
import { useCallback, useEffect, useRef, useState } from 'react';
import { ScrollView, StyleSheet, Text, View } from 'react-native';
import { buildSafetyAckOp, buildStepResultOp } from '../../../ops/builders';
import { notSavedText } from '../../../queue';
import { openRequiredSteps, openStepsWords } from '../../../domain/closeoutPlan';
import { procedureLines, type ProcedureFeedItem, type ProcedureLines } from '../../../domain/procedures';
import { syncWorldAsync } from '../../../sync/runtime';
import { Button, ListRow, SaveFailed } from '../../../ui/controls';
import { Color, Font, Size } from '../../../ui/tokens';

type Step = { id: string; title: string; required: boolean; safety: boolean; rowVersion: number; result?: string | null };
type SafetyPanel = { acknowledged?: boolean; items?: (ProcedureFeedItem & { required?: boolean })[] };

export default function Checklist() {
  const { id } = useLocalSearchParams<{ id: string }>();
  const [stepList, setStepList] = useState<Step[]>([]);
  const [done, setDone] = useState(0);
  const [open, setOpen] = useState<Step | null>(null);
  const [result, setResult] = useState<string | null>(null);
  const [panel, setPanel] = useState<NonNullable<SafetyPanel['items']>>([]);
  const [procedures, setProcedures] = useState<Array<ProcedureLines & { id: string }>>([]);
  const [failed, setFailed] = useState<string | null>(null); // W4a: a save that did not reach the device
  const [openSteps, setOpenSteps] = useState<Array<Step & { position: number }>>([]); // W4b: required steps still open
  const alive = useRef(true); // never setState after unmount: a trailing async read must not tear the screen down
  useEffect(() => () => { alive.current = false; }, []);

  const refresh = useCallback(async () => {
    const { store, queue } = await syncWorldAsync();
    const value = (await store.get('work_order', String(id)))?.value as { steps?: Step[]; safety?: SafetyPanel } | undefined;
    const ops = await queue.all();
    if (!alive.current) return;
    setStepList(value?.steps ?? []);
    // offered until the feed says acknowledged OR an acknowledgement is already queued on this device
    const ackQueued = ops.some(o => o.kind === 'safety_ack' && o.recordKey === String(id) && o.state !== 'withdrawn');
    const safety = value?.safety;
    setPanel(safety !== undefined && safety.acknowledged !== true && !ackQueued ? (safety.items ?? []) : []);
    setProcedures((safety?.items ?? []).flatMap(i => { const l = procedureLines(i); return l === null ? [] : [{ ...l, id: i.id }]; }));
    setDone(ops.filter(o => o.kind === 'step_result' && o.recordKey === String(id) && o.state !== 'withdrawn').length);
    setOpenSteps(openRequiredSteps(value?.steps ?? [], ops, String(id)) as Array<Step & { position: number }>);
  }, [id]);

  useEffect(() => { void refresh(); }, [refresh]);

  /** W4a (MR8-11-AC3 / OS3): one enqueue, its failure SHOWN - false when nothing was saved (the sheet stays open). */
  async function savedAsync(work: () => Promise<unknown>): Promise<boolean> {
    setFailed(null);
    try {
      await work();
      return true;
    } catch (e) {
      setFailed(notSavedText(e));
      return false;
    }
  }

  async function saveAsync() {
    if (open === null || result === null) return;
    const { queue } = await syncWorldAsync();
    const occurredAt = new Date().toISOString();
    const op = buildStepResultOp(String(id), open.id, { result, rowVersion: open.rowVersion, occurredAt });
    if (!await savedAsync(() => queue.enqueue({ collection: 'step_result', id: op.opId, value: op.body, updatedAt: occurredAt }, op))) return;
    setOpen(null);
    setResult(null);
    await refresh();
  }

  /** K8-70: the order-level panel's ONE acknowledgement - the same safety_ack op; no item text goes into the body. */
  async function acknowledgePanelAsync() {
    const { queue } = await syncWorldAsync();
    const occurredAt = new Date().toISOString();
    const op = buildSafetyAckOp(String(id), { occurredAt });
    if (!await savedAsync(() => queue.enqueue({ collection: 'safety_ack', id: op.opId, value: { workOrderId: String(id) }, updatedAt: occurredAt }, op))) return;
    await refresh();
  }

  /** MOB-05-AC3: a safety step is ACKNOWLEDGED (not pass/fail) and queues a safety_ack op keeping its occurred-at. */
  async function acknowledgeAsync() {
    if (open === null) return;
    const { queue } = await syncWorldAsync();
    const occurredAt = new Date().toISOString();
    const op = buildSafetyAckOp(String(id), { occurredAt });
    if (!await savedAsync(() => queue.enqueue({ collection: 'safety_ack', id: op.opId, value: { workOrderId: String(id), stepId: open.id }, updatedAt: occurredAt }, op))) return;
    setOpen(null);
    await refresh();
  }

  return (
    <View style={styles.page}>
      {open === null && panel.length > 0 && (
        <View style={styles.panel} testID="ww-safety-panel">
          <Text style={styles.panelTitle}>Before you start: safety</Text>
          {panel.map(item => <Text key={item.id} style={styles.body}>{item.text}</Text>)}
          <Button title="Acknowledge" onPress={() => void acknowledgePanelAsync()} />
        </View>
      )}
      {open === null && procedures.map(p => (
        <View key={p.id} style={styles.procedure} testID="ww-procedure-revision">
          <Text style={styles.panelTitle}>{p.title}</Text>
          <Text style={styles.body}>{p.revision}</Text>
          {p.synced !== null && <Text style={styles.caption}>{p.synced}</Text>}
          {p.newer !== null && (
            <View style={styles.panel} accessibilityRole="alert" testID="ww-procedure-newer"><Text style={styles.warn}>{p.newer}</Text></View>
          )}
        </View>
      ))}
      <Text style={styles.heading}>{done} of {stepList.length} entered</Text>
      {/* W4b scr-mob-checklist s4 "Required step open": which steps, and a way straight to the first */}
      {open === null && openSteps.length > 0 && (
        <View style={styles.panel} testID="ww-open-steps" accessibilityRole="alert">
          <Text style={styles.panelTitle}>{openStepsWords(openSteps.length)}</Text>
          <Text style={styles.body}>{openSteps.map(s => `${s.title}.`).join(' ')}</Text>
          <Button title={`Go to step ${openSteps[0].position}`} onPress={() => { setResult(null); setOpen(openSteps[0]); }} />
        </View>
      )}
      {open === null && (
        <ScrollView>
          {stepList.map(item => (
            <ListRow key={item.id} title={item.title} caption={item.safety ? 'Safety step' : item.required ? 'Required' : undefined}
              onPress={() => setOpen(item)} />
          ))}
        </ScrollView>
      )}
      {open !== null && open.safety && (
        <View style={styles.sheet}>
          <Text style={styles.body}>{open.title}</Text>
          <Button title="Acknowledge" onPress={() => void acknowledgeAsync()} />
        </View>
      )}
      {open !== null && !open.safety && (
        <View style={styles.sheet}>
          <Text style={styles.body}>{open.title}</Text>
          <View style={styles.choices}>
            {['Pass', 'Fail', 'N/A'].map(label => (
              <Button key={label} title={label} variant={result === label.toLowerCase() ? 'primary' : 'secondary'}
                onPress={() => setResult(label.toLowerCase())} />
            ))}
          </View>
          <Button title="Save step" onPress={() => void saveAsync()} />
        </View>
      )}
      <View style={styles.sheet}><SaveFailed text={failed} /></View>
    </View>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page },
  heading: { fontSize: Font.heading, color: Color.ink, fontWeight: '600', padding: Size.s4 },
  body: { fontSize: Font.body, color: Color.ink },
  sheet: { padding: Size.s4, gap: Size.s3 },
  panel: { margin: Size.s4, padding: Size.s4, gap: Size.s2, borderRadius: Size.radius, backgroundColor: Color.chipWarningBg },
  panelTitle: { fontSize: Font.body, color: Color.chipWarningFg, fontWeight: '600' },
  choices: { flexDirection: 'row', gap: Size.s2 },
  procedure: { marginHorizontal: Size.s4, marginTop: Size.s3, padding: Size.s3, gap: Size.s1, borderRadius: Size.radius, borderWidth: 1, borderColor: Color.border, backgroundColor: Color.surface },
  caption: { fontSize: Font.caption, color: Color.mid },
  warn: { fontSize: Font.body, color: Color.chipWarningFg },
});
