// Run 8 R2 scr-mob-sync (MOB-07, WOM-36): what is waiting, what was sent, anything needing a decision - nothing is
// dropped silently. The list and the count come from the LOCAL ledger/queue, never from memory (R8-20).
import { router } from 'expo-router';
import { useCallback, useEffect, useState } from 'react';
import { Pressable, ScrollView, StyleSheet, Text, View } from 'react-native';
import { StateLine, type SyncState } from '../../ui/StateLine';
import { parkedReason, recordNumbersAsync, SyncCenter, type PlannerDecision } from '../../sync/ui';
import { decisionsAsync, waitingAsync, type Decided } from '../../conflict/planner';
import { officeNoticesAsync } from '../../conflict/notices';
import { DamagedWords, StoreDamagedError, syncWorldAsync } from '../../sync/runtime';
import { decisionWords, heldDecisionsAsync } from '../../sync/quarantine';
import { heldForReviewWords } from '../../queue';
import type { QueueOp } from '../../store/types';
import { Color, Font, Size } from '../../ui/tokens';

const ShownDecisions = 5;

const DecisionWords: Record<string, string> = {
  device: 'kept your value', server: 'kept the office value', merged: 'merged the two values',
};

function decisionLine(d: Decided): PlannerDecision {
  const what = `${d.workOrderNumber ?? 'Work order'} ${d.field.replace(/_/g, ' ')}`;
  const at = d.resolvedAt !== null ? ` at ${new Date(d.resolvedAt).toLocaleString()}` : '';
  return { id: d.conflictId, line: `${what}: the planner ${DecisionWords[d.decision] ?? d.decision}${at}.`, reason: d.reason };
}

export default function SyncScreen() {
  const [ops, setOps] = useState<QueueOp[]>([]);
  const [state, setState] = useState<SyncState>({ kind: 'synced' });
  const [reasons, setReasons] = useState<Record<string, string>>({});
  const [labels, setLabels] = useState<Record<string, string>>({});
  const [decisions, setDecisions] = useState<PlannerDecision[]>([]);
  const [damaged, setDamaged] = useState(false); // W4a MR8-11-AC5: preserve and report, never a blank list
  const [records, setRecords] = useState<Record<string, string>>({}); // W6-G (WOM-36-AC3): recordKey -> order number
  const [nowMs, setNowMs] = useState(() => Date.now());
  const [notices, setNotices] = useState<string[]>([]); // W6-I (K8-116 (8)): office-owned changes, as notices

  const refresh = useCallback(async () => {
    let world: Awaited<ReturnType<typeof syncWorldAsync>>;
    try {
      world = await syncWorldAsync();
    } catch (e) {
      if (e instanceof StoreDamagedError) setDamaged(true);
      return;
    }

    const { queue, engine, store } = world;
    const all = await queue.all();
    // W1: the server's reason for each parked entry comes from the LOCAL ledger, so it survives a restart
    const next: Record<string, string> = {};
    for (const op of all) {
      if (op.state !== 'conflict' && op.state !== 'rejected' && op.state !== 'quarantined') continue;
      const reason = parkedReason(op, await store.listLedger(op.opId));
      if (reason !== undefined) next[op.opId] = reason;
    }

    // W4a (K8-96): an op sent to the planner waits for the planner (scr-mob-sync s4); the planner's decisions this device
    // received are shown with the planner's reason (scr-mob-conflict Resolved) - the newest few, read from the device
    const waiting = await waitingAsync(store);
    const nextLabels: Record<string, string> = {};
    for (const op of all) if (op.state === 'conflict' && waiting.has(op.opId)) nextLabels[op.opId] = 'Waiting for planner';
    // W6-I (K8-116 (4), MR8-18-AC3): a held entry the administrator decided reads the decision ("Rejected: <reason>")
    const held = await heldDecisionsAsync(store).catch(() => new Map());
    for (const op of all) {
      const d = held.get(op.opId);
      if (op.state === 'quarantined' && d !== undefined && d.status !== 'held') {
        nextLabels[op.opId] = decisionWords(d);
        delete next[op.opId]; // the decision IS the line; the held wording is not repeated under it
      }
    }
    setNotices((await officeNoticesAsync(store).catch(() => [] as string[])).slice(0, 5));
    const decided = (await decisionsAsync(store)).slice(0, ShownDecisions).map(decisionLine);

    // W6-G (WOM-36-AC3): the RECORD of each row - the work order's number from the device's own copy
    const numbers = await recordNumbersAsync(store, all);

    setOps(all);
    setRecords(numbers);
    setNowMs(Date.now());
    setReasons(next);
    setLabels(nextLabels);
    setDecisions(decided);
    setState(await engine.state());
  }, []);

  useEffect(() => {
    void refresh();
    // W1 flake (MOB-24-R8-AC4): re-read after EVERY pass, not only this screen's own "Sync now" - the engine's tick or
    // connectivity pass may be the one that parks an op (409 wo_sealed -> conflict) while this screen is open
    let unsubscribe: (() => void) | undefined;
    let gone = false;
    void syncWorldAsync().then(({ engine }) => {
      if (gone || typeof engine.onPass !== 'function') return;
      unsubscribe = engine.onPass(() => { if (!gone) void refresh(); });
    }).catch(() => undefined);
    return () => { gone = true; unsubscribe?.(); };
  }, [refresh]);

  if (damaged) {
    return (
      <View style={styles.page}>
        <View style={styles.damaged} accessibilityRole="alert">
          <Text style={styles.damagedText}>{DamagedWords}</Text>
          <Text style={styles.damagedCaption}>Your entries are kept on this device. Nothing is sent until it is fixed.</Text>
        </View>
      </View>
    );
  }

  return (
    <View style={styles.page}>
      <StateLine state={state} />
      {heldForReviewWords(ops) !== null && (
        // W6-I (scr-mob-sync "Quarantine notice"): the entries held for an administrator, kept and never deleted
        <View style={styles.held} accessibilityRole="alert" testID="ww-sync-held">
          <Text style={styles.heldTitle}>{heldForReviewWords(ops)}</Text>
          <Text style={styles.damagedCaption}>Your entries are kept and held for an administrator to review. Nothing was applied or deleted.</Text>
        </View>
      )}
      {notices.map((n, i) => (
        <View key={i} style={styles.notice} testID={`ww-office-notice-${i}`}>
          <Text style={styles.damagedCaption}>{n}</Text>
        </View>
      ))}
      {/* W6-G (WOM-36-AC3): the list SCROLLS - five rows with their reasons at 320 px never cover "Sync now" */}
      <ScrollView style={styles.scroll} keyboardShouldPersistTaps="handled">
      <SyncCenter ops={ops} reasons={reasons} labels={labels} decisions={decisions} records={records} nowMs={nowMs} onOpen={opId => {
        const op = ops.find(o => o.opId === opId);
        if (op?.state === 'conflict') router.push(`/sync/conflict/${opId}`);
        else if (op?.state === 'rejected') router.push(`/sync/rejected/${opId}`);
        else if (op?.state === 'quarantined') router.push(`/sync/held/${opId}`); // W6-I (K8-116 (4)): the held-entry screen
      }} />
      <Pressable accessibilityRole="button" style={styles.button} onPress={async () => {
        const world = await syncWorldAsync().catch(() => null);
        // K8-114 (1): the person's tap sends NOW (skips the network backoff, honours Retry-After); an engine without
        // sendNow (an older world) falls back to an ordinary pass
        if (world !== null) await (typeof world.engine.sendNow === 'function' ? world.engine.sendNow() : world.engine.syncNow());
        await refresh();
      }}>
        <Text style={styles.buttonText}>Sync now</Text>
      </Pressable>
      <Pressable accessibilityRole="button" style={styles.link} onPress={() => router.push('/sync/ledger')}>
        <Text style={styles.linkText}>Sent entries</Text>
      </Pressable>
      </ScrollView>
    </View>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page },
  scroll: { flex: 1 },
  damaged: { margin: Size.s4, padding: Size.s4, gap: Size.s2, borderRadius: Size.radius, borderWidth: 1, borderColor: Color.danger, backgroundColor: Color.surface },
  held: { margin: Size.s4, marginBottom: 0, padding: Size.s3, gap: Size.s1, borderRadius: Size.radius, borderWidth: 1, borderColor: Color.danger, backgroundColor: Color.surface },
  heldTitle: { fontSize: Font.body, color: Color.danger, fontWeight: '600' },
  notice: { marginHorizontal: Size.s4, marginTop: Size.s2, padding: Size.s3, borderRadius: Size.radius, backgroundColor: Color.chipWarningBg },
  damagedText: { fontSize: Font.critical, color: Color.danger, fontWeight: '600' },
  damagedCaption: { fontSize: Font.body, color: Color.ink },
  button: {
    minHeight: Size.target, borderRadius: Size.radius, backgroundColor: Color.primaryBg, borderWidth: 1,
    borderColor: Color.primaryBorder, alignItems: 'center', justifyContent: 'center', margin: Size.s4,
  },
  buttonText: { fontSize: Font.critical, color: Color.primaryFg, fontWeight: '600' },
  link: { minHeight: Size.target, justifyContent: 'center', paddingHorizontal: Size.s4 },
  linkText: { fontSize: Font.body, color: Color.primaryFg },
});
