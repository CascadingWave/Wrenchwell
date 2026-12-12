// Run 8 WIRING ROUND W5b (PLT-53-R8-AC4, K8-102 (2)): the operator's pre-use (daily vehicle) report from the device.
// MISSING MOCKUP (K8-102 (2), for Scott's eye): no scr-mob-preuse exists, so the screen reuses existing mobile words - each
// step offers "Pass" / "Fail" / "N/A" (scr-mob-checklist s2), "Done at" in the hand-entry format of scr-mob-time
// ("YYYY-MM-DD HH:MM"), the late prompt "Late entry" + one reason field (scr-mob-time), "Submit", then "Saved on this
// device". The check's steps are read ONLINE when it opens (GET /scheduling/inspections/preuse/{cycleId}) and kept in the
// person's partition, so the report can be recorded and submitted offline. The submit is a queued op on the EXISTING route
// POST /scheduling/inspections/preuse/{cycleId}/submit with occurredAt (when it was done) and the late reason; the server
// marks it late (M209) - the device never decides the record's late flag itself.
// Run 12 R4 (SAF-58-AC1; S28, the existing pre-use screen - no new screen): an out-of-service asset shows the banner "OUT OF SERVICE:
// <reason>" with the since in the site zone, read online from the asset when the check opens; a submit the server refuses 409
// asset_out_of_service (sent at once when online) shows that banner instead of the generic saved/refused words. A failed item is still
// submitted and recorded (SAF-58-AC2); the device never decides the status.
// Run 12 R6 cluster H (fixitems_r4b R4 delta 2): the online asset read wins over a stale kept refusal (an asset back in service shows no
// banner; offline the kept refusal still does); after an out-of-service refusal Submit is disabled until a result changes (no duplicate op;
// a failed item can still be recorded); any other rejection has
// its own words; the immediate send waits at most SyncWaitMs, then the report reads as saved on this device.
// Run 12 review fix cluster K (fixitems_r5c 1-2): a rejection never leaves the operator without a control. Any other rejection's words (and a
// save failure) are cleared when a result or the done-at time changes, and Submit is offered again (a new op on its own queue key, so the
// rejected op - kept on the device as rejected, never re-sent - does not hold it back).
// After an out-of-service refusal Retry re-reads the asset online: back in service, the banner and the kept refusal are cleared and the same
// results are submitted as a new op; still out of service (or not readable), nothing is sent and the banner stays.
import * as ExpoRouter from 'expo-router';
import { useLocalSearchParams } from 'expo-router';
import { useEffect, useRef, useState } from 'react';
import { Pressable, ScrollView, StyleSheet, Text, TextInput, View } from 'react-native';
import * as session from '../../auth/session';
import { lateMarginMinutes } from '../../config/lateMargin';
import { log } from '../../diag/log';
import { needsLateReason } from '../../domain';
import { formatLocal, LateFallbackMinutes, parseLocal } from '../../domain/handTime';
import { AssetOutOfServiceCode, outOfServiceOfAsset, outOfServiceWords, reasonOfRefusal, type OutOfService } from '../../domain/outOfService';
import { buildPreuseSubmitOp } from '../../ops/builders';
import { notSavedText } from '../../queue';
import { syncWorldAsync } from '../../sync/runtime';
import { parkedReason } from '../../sync/ui';
import type { QueueOp } from '../../store/types';
import { Button, SaveFailed } from '../../ui/controls';
import { Color, Font, Size } from '../../ui/tokens';

type Step = { stepId: string; sequence?: number; label: string; safety?: boolean };
type Check = {
  cycleId: string; pmName?: string; pmNumber?: string; assetLabel?: string | null; steps?: Step[]; submissionId?: string | null;
  assetId?: string; siteTzId?: string; // Run 12 R4 (SAF-58): the asset whose status is read, and the site zone the since is shown in
};
type Result = 'pass' | 'fail' | 'na';

const Collection = 'preuse_check';
/** The longest the screen waits for the immediate send before it answers "Saved on this device" (the queue keeps sending after). */
const SyncWaitMs = 5_000;

/** Resolves when <work> settles or after <ms>, whichever comes first (the work is not cancelled). */
async function boundedAsync(work: Promise<unknown>, ms: number): Promise<void> {
  let timer: ReturnType<typeof setTimeout> | undefined;
  try {
    await Promise.race([work.catch(() => undefined), new Promise<void>(resolve => { timer = setTimeout(resolve, ms); })]);
  } finally {
    if (timer !== undefined) clearTimeout(timer);
  }
}

/** Run 12 R4 (SAF-58): the asset's status read online: read is false when it could not be read (offline), oos null when it is in service. */
async function readAssetAsync(assetId: string | undefined): Promise<{ read: boolean; oos: OutOfService | null }> {
  if (typeof assetId !== 'string' || assetId.length === 0) return { read: false, oos: null };
  const a = await session.client().get<unknown>(`/api/v1/assets/${encodeURIComponent(assetId)}`).catch(() => null);
  return a !== null && a !== undefined && a.kind === 'ok' ? { read: true, oos: outOfServiceOfAsset(a.body) } : { read: false, oos: null };
}

/** Run 12 review fix K: the newest submit op of this cycle the server rejected (any reason), if any. */
function rejectedSubmit(ops: QueueOp[], cycleId: string): QueueOp | undefined {
  const path = `/scheduling/inspections/preuse/${cycleId}/submit`;
  return ops.filter(o => o.path.endsWith(path) && o.state === 'rejected').pop();
}

/** Run 12 R4 (SAF-58): the submit op of this cycle the server refused because the asset is out of service (the newest), if any. */
function refusedOutOfService(ops: QueueOp[], cycleId: string): QueueOp | undefined {
  const path = `/scheduling/inspections/preuse/${cycleId}/submit`;
  return ops.filter(o => o.path.endsWith(path) && o.state === 'rejected' && o.lastErrorCode === AssetOutOfServiceCode).pop();
}
const ResultWords: Record<Result, string> = { pass: 'Pass', fail: 'Fail', na: 'N/A' };

const useNavigationSafe: () => { setOptions?: (o: { title?: string }) => void } | null =
  typeof ExpoRouter.useNavigation === 'function' ? ExpoRouter.useNavigation as never : () => null;

export default function PreuseCheckScreen() {
  const { cycleId } = useLocalSearchParams<{ cycleId: string }>();
  const navigation = useNavigationSafe();
  const [check, setCheck] = useState<Check | null | 'missing'>(null);
  const [results, setResults] = useState<Record<string, Result>>({});
  const [open, setOpen] = useState<string | null>(null);
  const [doneAt, setDoneAt] = useState(() => formatLocal(new Date()));
  const [reason, setReason] = useState('');
  const [problem, setProblem] = useState<string | null>(null);
  const [failed, setFailed] = useState<string | null>(null);
  const [saved, setSaved] = useState<false | 'queued' | 'sent'>(false); // Run 12 R4: 'sent' when the server took it at once
  const [oos, setOos] = useState<OutOfService | null>(null);
  // Run 12 R6 cluster H: the results this visit's submit was refused with (out of service): Submit stays disabled until a result changes, so a
  // second tap never queues a duplicate while a failed item can still be recorded (SAF-58-AC2)
  const [refusedWith, setRefusedWith] = useState<string | null>(null);
  const [rejected, setRejected] = useState<string | null>(null); // Run 12 R6 cluster H: any other rejection, in its own words
  const sending = useRef(false);
  const title = check !== null && check !== 'missing' ? check.pmName ?? check.pmNumber : undefined;

  useEffect(() => {
    if (typeof title === 'string' && title.length > 0) navigation?.setOptions?.({ title });
  }, [navigation, title]);

  useEffect(() => {
    let alive = true;
    void (async () => {
      const id = String(cycleId);
      let world: Awaited<ReturnType<typeof syncWorldAsync>> | null = null;
      try {
        world = await syncWorldAsync();
      } catch {
        log('preuse.world_failed');
      }
      // online: the steps as the server has them (kept for offline); offline: the kept copy
      const res = await session.client().get<Check>(`/api/v1/scheduling/inspections/preuse/${encodeURIComponent(id)}`).catch(() => null);
      let found: Check | null = null;
      if (res !== null && res.kind === 'ok' && res.body !== null && typeof res.body === 'object') {
        found = { ...res.body, cycleId: id };
        await world?.store.put({ collection: Collection, id, value: found, updatedAt: new Date().toISOString() }).catch(() => undefined);
      } else {
        found = ((await world?.store.get(Collection, id).catch(() => undefined))?.value as Check | undefined) ?? null;
      }
      if (alive) setCheck(found ?? 'missing');
      // Run 12 R4 (SAF-58-AC1): the asset's status, online (best effort; offline the banner comes with the server's refusal)
      const { read: assetRead, oos: fromAsset } = await readAssetAsync(found?.assetId);
      // Run 12 R6 cluster H (R4 delta 2): the online asset read wins: an asset read back in service shows no banner, whatever was kept
      if (assetRead && fromAsset === null) return;
      const refused = world !== null ? refusedOutOfService(await world.queue.all().catch(() => []), id) : undefined;
      const fromRefusal = refused !== undefined && world !== null
        ? reasonOfRefusal(parkedReason(refused, await world.store.listLedger(refused.opId).catch(() => [])))
        : null;
      if (alive && (fromAsset !== null || refused !== undefined)) setOos({ reason: fromAsset?.reason ?? fromRefusal, since: fromAsset?.since ?? null });
    })();
    return () => { alive = false; };
  }, [cycleId]);

  if (check === null) return <View style={styles.page}><Text style={styles.lead}>Loading...</Text></View>;
  if (check === 'missing') {
    return <View style={styles.page}><Text style={styles.lead}>Not downloaded. Connect to open this check.</Text></View>;
  }

  const steps = Array.isArray(check.steps) ? check.steps : [];
  const margin = lateMarginMinutes() ?? LateFallbackMinutes;
  const done = parseLocal(doneAt);
  const late = done !== null && needsLateReason(done.getTime(), Date.now(), margin);

  /** Run 12 review fix K1: a changed result or done-at time clears an earlier rejection's words and a save failure, so Submit is offered again. */
  function changed() {
    setRejected(null);
    setFailed(null);
  }

  /** Run 12 review fix K2: after an out-of-service refusal, re-read the asset; back in service, the refusal is cleared and the same results are sent. */
  async function retryAsync() {
    if (check === null || check === 'missing' || sending.current) return;
    const now = await readAssetAsync(check.assetId);
    if (!now.read || now.oos !== null) {
      if (now.oos !== null) setOos(now.oos);
      return; // still out of service (or not readable): nothing is sent, the banner stays
    }
    setOos(null);
    setRefusedWith(null);
    await submitAsync(true);
  }

  async function submitAsync(retried = false) {
    if (check === null || check === 'missing' || sending.current) return;
    if (!retried && refusedWith !== null && refusedWith === JSON.stringify(results)) return; // the same results were just refused (no duplicate op)
    if (steps.some(s => results[s.stepId] === undefined)) { setProblem('Record every step.'); return; }
    if (done === null) { setProblem('Enter when it was done as YYYY-MM-DD HH:MM.'); return; }
    if (done.getTime() > Date.now() + 60_000) { setProblem('The time it was done cannot be in the future.'); return; }
    if (late && reason.trim().length === 0) { setProblem('Enter a reason for the late entry.'); return; }
    setProblem(null);
    setFailed(null);
    sending.current = true;
    try {
      const { queue } = await syncWorldAsync();
      // Run 12 review fix K: a submit after a rejected one queues on its own key, so the rejected op (kept, never re-sent) does not hold it back
      const prior = rejectedSubmit(await queue.all().catch(() => []), check.cycleId);
      const op = buildPreuseSubmitOp(check.cycleId, {
        results: steps.map(s => ({ stepId: s.stepId, label: s.label, result: results[s.stepId] })),
        occurredAt: done.toISOString(),
        lateReason: late ? reason.trim() : undefined,
        recordKey: prior !== undefined ? `${check.cycleId}~after-${prior.opId}` : undefined,
      });
      await queue.enqueue({ collection: 'preuse_submission', id: op.opId, value: { cycleId: check.cycleId }, updatedAt: new Date().toISOString() }, op);
      // Run 12 R4 (SAF-58-AC1): sent at once when online (offline the pass returns at once); a 409 asset_out_of_service shows the banner
      const world = await syncWorldAsync();
      await boundedAsync(world.engine.syncNow(), SyncWaitMs); // Run 12 R6 cluster H: bounded, the queue keeps sending after
      const sent = (await world.queue.all().catch(() => [])).find(o => o.opId === op.opId);
      if (sent !== undefined && sent.state === 'rejected' && sent.lastErrorCode === AssetOutOfServiceCode) {
        const reason = reasonOfRefusal(parkedReason(sent, await world.store.listLedger(sent.opId).catch(() => [])));
        setOos(o => ({ reason: o?.reason ?? reason, since: o?.since ?? null }));
        setRefusedWith(JSON.stringify(results));
        return;
      }
      if (sent !== undefined && sent.state === 'rejected') {
        const detail = parkedReason(sent, await world.store.listLedger(sent.opId).catch(() => []));
        setRejected(detail !== undefined && detail.length > 0 ? `This check was not accepted: ${detail}` : 'This check was not accepted.');
        return;
      }
      setSaved(sent !== undefined && sent.state === 'applied' ? 'sent' : 'queued');
    } catch (e) {
      setFailed(notSavedText(e));
    } finally {
      sending.current = false;
    }
  }

  const oosWords = oos !== null ? outOfServiceWords(oos, check.siteTzId) : null;

  return (
    <ScrollView style={styles.page} contentContainerStyle={styles.body}>
      {oosWords !== null && (
        <View style={styles.oosBanner} accessibilityRole="alert" testID="ww-preuse-oos">
          <Text style={styles.oosTitle}>{oosWords.title}</Text>
          {oosWords.since !== null && <Text style={styles.text} testID="ww-preuse-oos-since">{oosWords.since}</Text>}
          <Text style={styles.text}>{oosWords.body}</Text>
        </View>
      )}
      {typeof check.assetLabel === 'string' && check.assetLabel.length > 0 && <Text style={styles.meta}>{check.assetLabel}</Text>}
      {steps.map((s, i) => (
        <View key={s.stepId} style={styles.block}>
          <Pressable accessibilityRole="button" accessibilityState={{ expanded: open === s.stepId }} style={styles.step}
            onPress={() => setOpen(o => (o === s.stepId ? null : s.stepId))}>
            <Text style={styles.text}>{s.label}</Text>
            <Text style={results[s.stepId] !== undefined ? styles.text : styles.meta}>{results[s.stepId] !== undefined ? ResultWords[results[s.stepId]] : `Step ${i + 1}`}</Text>
          </Pressable>
          {open === s.stepId && (
            <View style={styles.choices}>
              {(['pass', 'fail', 'na'] as Result[]).map(r => (
                <Button key={r} title={ResultWords[r]} variant={r === 'pass' ? 'primary' : 'secondary'}
                  onPress={() => { setResults(x => ({ ...x, [s.stepId]: r })); setOpen(null); changed(); }} />
              ))}
            </View>
          )}
        </View>
      ))}

      <Text style={styles.label} nativeID="ww-preuse-done-at-label">Done at</Text>
      <TextInput testID="ww-preuse-done-at" accessibilityLabel="Done at" accessibilityLabelledBy="ww-preuse-done-at-label"
        style={styles.input} value={doneAt} onChangeText={t => { setDoneAt(t); changed(); }} placeholder="YYYY-MM-DD HH:MM" autoCapitalize="none" />
      {late && (
        <View style={styles.block}>
          <View style={styles.banner} accessibilityRole="alert">
            <Text style={styles.bannerTitle}>Late entry</Text>
            <Text style={styles.text}>{`This check was done more than ${margin} minutes ago. A reason is saved with it and the report is marked late.`}</Text>
          </View>
          <Text style={styles.label} nativeID="ww-late-reason-label">Reason</Text>
          <TextInput testID="ww-late-reason" accessibilityLabel="Reason for the late entry" accessibilityHint="Required."
            style={styles.input} value={reason} onChangeText={setReason} placeholder="Enter a reason for the late entry." multiline />
        </View>
      )}
      {problem !== null && <Text style={styles.problem} accessibilityRole="alert">{problem}</Text>}
      {rejected !== null && <Text style={styles.problem} accessibilityRole="alert">{rejected}</Text>}
      {!saved && rejected === null && (
        <Button title="Submit" disabled={refusedWith !== null && refusedWith === JSON.stringify(results)} onPress={() => void submitAsync()} />
      )}
      {!saved && refusedWith !== null && refusedWith === JSON.stringify(results) && (
        <Button title="Retry" variant="secondary" onPress={() => void retryAsync()} />
      )}
      {saved !== false && <Text style={styles.text} accessibilityLiveRegion="polite">{saved === 'sent' ? 'Submitted.' : 'Saved on this device, not yet sent.'}</Text>}
      <SaveFailed text={failed} />
    </ScrollView>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page },
  body: { padding: Size.s4, gap: Size.s3 },
  block: { gap: Size.s2 },
  lead: { fontSize: Font.body, color: Color.ink, padding: Size.s4 },
  text: { fontSize: Font.body, color: Color.ink },
  meta: { fontSize: Font.caption, color: Color.mid },
  label: { fontSize: Font.body, color: Color.ink, fontWeight: '600' },
  step: {
    minHeight: Size.target, flexDirection: 'row', alignItems: 'center', justifyContent: 'space-between', gap: Size.s2,
    paddingHorizontal: Size.s3, borderWidth: 1, borderColor: Color.border, borderRadius: Size.radius, backgroundColor: Color.surface,
  },
  choices: { flexDirection: 'row', flexWrap: 'wrap', gap: Size.s2 },
  input: {
    minHeight: Size.target, borderWidth: 1, borderColor: Color.controlBorder, borderRadius: Size.radius,
    paddingHorizontal: Size.s3, fontSize: Font.body, color: Color.ink, backgroundColor: Color.surface,
  },
  banner: { gap: Size.s1, padding: Size.s3, borderRadius: Size.radius, borderWidth: 1, borderColor: Color.warning, backgroundColor: Color.surface },
  bannerTitle: { fontSize: Font.body, color: Color.warning, fontWeight: '600' },
  oosBanner: { gap: Size.s1, padding: Size.s3, borderRadius: Size.radius, borderWidth: 2, borderColor: Color.danger, backgroundColor: Color.surface },
  oosTitle: { fontSize: Font.body, color: Color.danger, fontWeight: '700' },
  problem: { fontSize: Font.body, color: Color.danger },
});
