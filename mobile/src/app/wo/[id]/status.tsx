// Run 8 R3b scr-mob-wo-status (WOM-36-AC2): a status change offline queues a TRANSITION op and the screen says so
// in words. Only permitted transitions are offered, and COMPLETE is never one of them - completion goes through
// closeout (MOB-24-R8), whatever the cached transition list claims (the AC governs over the mockup, SA-4).
// R5a K8-69 (2): allowedTransitions are the SERVER's transition CODES (start, hold, release, cancel ...); the screen maps
// each code to its label and queues the code. An older cache that still lists target statuses is read the same way.
import { useLocalSearchParams } from 'expo-router';
import { useEffect, useState } from 'react';
import { StyleSheet, Text, TextInput, View } from 'react-native';
import { notSavedText } from '../../../queue';
import { syncWorldAsync } from '../../../sync/runtime';
import { buildTransitionOp } from '../../../ops/builders';
import { Button, SaveFailed } from '../../../ui/controls';
import { Color, Font, Size } from '../../../ui/tokens';
import { permitStartGate, type CachedPermit } from '../../../domain/permits';
import { checkWhen, todayClock } from '../../../domain/handTime';

// Run 12 R2c (SAF-52, F534): the cached permit carries the server's SyncPermit fields (status, hardStop, offlineAllowed,
// offlineStalenessMinutes, syncedAt); an older cache without them keeps the Run 8 gate
type Permit = CachedPermit & { cachedAt?: string };
// Run 12 RF (r2 item 2): permits is the order's whole safety closure as the feed caches it (Mobile.Contracts WorkOrderSyncDetail.Permits, F534)
type WoValue = {
  status?: string; priorStatus?: string | null; allowedTransitions?: string[]; rowVersion?: number; permitRequired?: boolean; permit?: Permit;
  permits?: (Permit | null)[] | null;
};

/** The label for each server transition CODE. */
const Labels: Record<string, string> = {
  start: 'Start work',
  hold: 'On hold',
  release: 'Resume work',
  resume: 'Resume work',
  plan: 'Back to planned',
  schedule: 'Schedule',
  cancel: 'Cancel work',
  approve: 'Approve',
  reopen: 'Reopen',
};

// review fix (verify_779a03b A2): the server takes a NAMED transition + the WO's rowVersion, never a target status.
// A legacy cached target status maps to its code; a code is itself.
const TransitionOf: Record<string, string> = {
  in_progress: 'start', on_hold: 'hold', planned: 'plan', scheduled: 'schedule', cancelled: 'cancel', approved: 'approve',
};

/** The local view's status after a queued code (the server's answer reconciles it at sync, D9). */
const StatusAfter: Record<string, string> = {
  start: 'in_progress', hold: 'on_hold', plan: 'planned',
  schedule: 'scheduled', cancel: 'cancelled', approve: 'approved',
};

/**
 * W6-G (K8-112 (2), scr-mob-wo-status "Reason needed"): hold and cancel need a reason - a typed note is enough - entered on
 * the reason step and sent as the transition's reasonText; "Save status" queues it.
 */
const NeedsReason = new Set(['hold', 'cancel']);


/** Closeout is the ONLY road to completion; the status sheet never offers it. */
const NeverOffered = new Set(['completed', 'complete', 'closed', 'close', 'closeout']);

export default function WorkOrderStatus() {
  const { id } = useLocalSearchParams<{ id: string }>();
  const [value, setValue] = useState<WoValue | null>(null);
  const [saved, setSaved] = useState(false);
  const [failed, setFailed] = useState<string | null>(null); // W4a: a save that did not reach the device
  const [permitStop, setPermitStop] = useState<string | null>(null);
  const [permitWarning, setPermitWarning] = useState<string | null>(null); // SAF-52 G4: an internal permit started offline takes a reason
  const [asking, setAsking] = useState<string | null>(null); // the transition whose reason is being entered
  const [reason, setReason] = useState('');
  const [reasonMissing, setReasonMissing] = useState(false);
  // K8-114 (3) (scr-mob-wo-status s2): "When did this happen" - starts at "Today HH:MM" of now, editable; the chosen time
  // is the op's occurredAt. `whenOpened` is the text it started with: left unchanged, the op carries the exact now.
  const [when, setWhen] = useState('');
  const [whenOpened, setWhenOpened] = useState('');
  const [whenProblem, setWhenProblem] = useState<string | null>(null);

  useEffect(() => {
    void (async () => {
      const { store } = await syncWorldAsync();
      setValue((await store.get('work_order', String(id)))?.value as WoValue ?? {});
    })();
  }, [id]);

  if (value === null) return <View style={styles.page}><Text style={styles.lead}>Loading...</Text></View>;

  const codes = [...new Set((value.allowedTransitions ?? []).map(t => TransitionOf[t] ?? t))];
  const choices = codes.filter(t => !NeverOffered.has(t.toLowerCase()));

  function choose(transition: string) {
    if (NeedsReason.has(transition)) {
      const opened = todayClock(new Date());
      setAsking(transition); setReason(''); setReasonMissing(false);
      setWhen(opened); setWhenOpened(opened); setWhenProblem(null);
      return;
    }
    void changeAsync(transition);
  }

  async function saveReasonAsync() {
    if (asking === null) return;
    const nowMs = Date.now();
    let occurredAt: string | undefined;
    if (when.trim() !== whenOpened) {
      const check = checkWhen(when, nowMs);
      if (!check.ok) { setWhenProblem(check.problem); return; }
      occurredAt = check.at.toISOString();
    }
    setWhenProblem(null);
    if (reason.trim().length === 0) { setReasonMissing(true); return; }
    const transition = asking;
    await changeAsync(transition, reason.trim(), occurredAt);
  }

  async function changeAsync(transition: string, reasonText?: string, chosenAt?: string) {
    // MOB-05-AC1: starting permit-required work offline is gated on a cached permit valid beyond now - a hard stop,
    // never a silent start. Closing finished work is never gated (the server flags an expired permit at apply).
    // Run 12 R2c (SAF-52): with the R12 permit fields cached, an OFFLINE start is judged on the template's offline data (hard stop needs
    // the allowance and a fresh cache; internal warns and takes a reason); the start carries the cache time (permitCachedAt) so the server
    // flags a permit cancelled or expired meanwhile. No new screen: the reason is the sheet's own reason step. Close is never gated (D25).
    let permitCachedAt: string | undefined;
    let offlineReason: string | undefined;
    if (transition === 'start' && value!.permitRequired === true) {
      // Run 12 RF (r2 item 2): every open permit of the closure (value.permits; the latest permit too when the list lacks it) is judged on
      // its own cache time, and the first denial blocks: a lenient latest permit never hides a hard stop. The start carries the OLDEST cache
      // time of the permits judged offline, so the server's cancelled/expired-after-cache checks cover every one of them.
      // Run 12 RF C (r2b item 2, F758): deliberately conservative - an EXPIRED (or otherwise refused) entry blocks the start even when a valid
      // current permit for the same subject sits next to it, online or offline: the device cannot tell whether the current permit covers the
      // expired one's scope, so the answer is "connect and check", never a skip (pinned by screens-tests/rf-c-status-expired.test.tsx).
      const latest = value!.permit ?? null;
      const listed = (value!.permits ?? []).filter((p): p is Permit => p !== null && p !== undefined);
      const judged: (Permit | null)[] = listed.length === 0 ? [latest]
        : latest !== null && !listed.some(p => p.id != null && p.id === latest.id) ? [latest, ...listed] : listed;
      let offline = false;
      let oldestMs = Number.POSITIVE_INFINITY;
      let reasonGate: { warning?: string } | null = null;
      for (const permit of judged) {
        const cachedAt = permit?.syncedAt ?? permit?.cachedAt ?? undefined;
        const cachedAtMs = cachedAt !== undefined ? Date.parse(cachedAt) : Date.now();
        const online = typeof permit?.hardStop === 'boolean' ? deviceOnline() : undefined;
        const gate = permitStartGate(permit, Date.now(), cachedAtMs, online);
        if (!gate.allowed) { setPermitStop(gate.message); return; }
        if (online === false) {
          offline = true;
          if (cachedAt !== undefined && cachedAtMs < oldestMs) { oldestMs = cachedAtMs; permitCachedAt = cachedAt; }
          if (gate.reasonRequired === true && reasonGate === null) reasonGate = gate;
        }
      }
      if (offline) {
        const gate = reasonGate;
        if (gate !== null) {
          if (reasonText === undefined || reasonText.trim().length === 0) {
            const opened = todayClock(new Date());
            setPermitWarning(gate.warning ?? null);
            setAsking('start'); setReason(''); setReasonMissing(false);
            setWhen(opened); setWhenOpened(opened); setWhenProblem(null);
            return;
          }
          offlineReason = reasonText.trim();
        }
      }
    }

    // K8-82 a8: a release returns to the order's PRIOR status (the server's PriorStatus ?? approved), never in_progress
    const toStatus = transition === 'release' || transition === 'resume'
      ? (typeof value!.priorStatus === 'string' && value!.priorStatus.length > 0 ? value!.priorStatus : 'approved')
      : StatusAfter[transition] ?? value!.status ?? '';
    const { store, queue } = await syncWorldAsync();
    const occurredAt = chosenAt ?? new Date().toISOString();
    const op = buildTransitionOp(String(id), {
      transition, rowVersion: value!.rowVersion ?? 1, occurredAt, reasonText: offlineReason !== undefined ? undefined : reasonText, permitCachedAt, offlineReason,
    });
    setFailed(null);
    try {
      await queue.enqueue(
        { collection: 'status_change', id: op.opId, value: { workOrderId: String(id), transition }, updatedAt: occurredAt }, op);
    } catch (e) {
      setSaved(false);
      setFailed(notSavedText(e)); // the status did not move: nothing was saved
      return;
    }

    // the LOCAL view moves with the queued change; the server's answer reconciles it at sync (D9)
    const record = await store.get('work_order', String(id));
    if (record !== undefined) {
      await store.put({ ...record, value: { ...(record.value as object), status: toStatus } });
    }

    setValue({ ...value, status: toStatus });
    setAsking(null);
    setReason('');
    setPermitWarning(null);
    setSaved(true);
  }

  return (
    <View style={styles.page}>
      <Text style={styles.heading}>Status: {statusWord(value.status ?? '')}</Text>
      {saved && <Text style={styles.savedLine}>Saved on this device, not yet sent</Text>}
      <SaveFailed text={failed} />
      {permitStop !== null && <Text style={styles.permitStop}>{permitStop}</Text>}
      {permitWarning !== null && <Text style={styles.permitStop}>{permitWarning}</Text>}
      {asking !== null ? (
        <View style={styles.choices}>
          <Text style={styles.label}>Reason</Text>
          <TextInput testID="ww-status-reason" accessibilityLabel="Reason" style={styles.input} value={reason}
            onChangeText={t => { setReason(t); if (reasonMissing) setReasonMissing(false); }} multiline />
          <Text style={reasonMissing ? styles.required : styles.caption}>Required for {Labels[asking] ?? statusWord(asking)}.</Text>
          <Text style={styles.label}>When did this happen</Text>
          <TextInput testID="ww-status-when" accessibilityLabel="When did this happen" style={styles.input} value={when}
            onChangeText={t => { setWhen(t); if (whenProblem !== null) setWhenProblem(null); }} />
          {whenProblem !== null
            ? <Text style={styles.required}>{whenProblem}</Text>
            : <Text style={styles.caption}>Change if you are entering this later.</Text>}
          <Button title="Cancel" variant="secondary" onPress={() => { setAsking(null); setReason(''); setReasonMissing(false); }} />
          <Button title="Save status" onPress={() => void saveReasonAsync()} />
        </View>
      ) : (
        <View style={styles.choices}>
          {choices.map(t => (
            <Button key={t} title={Labels[t] ?? statusWord(t)} onPress={() => choose(t)} />
          ))}
        </View>
      )}
      <Text style={styles.caption}>Completing work goes through Close out, so nothing closes without its record.</Text>
    </View>
  );
}

/** The device's connection as the sync runtime reports it (connected unless the OS says otherwise). */
function deviceOnline(): boolean {
  try {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const rt = require('../../../sync/runtime') as Partial<typeof import('../../../sync/runtime')>;
    return typeof rt.networkOnline === 'function' ? rt.networkOnline() : true;
  } catch {
    return true;
  }
}

function statusWord(status: string): string {
  return status.length === 0 ? status : status[0].toUpperCase() + status.slice(1).replace(/_/g, ' ');
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page, padding: Size.s4, gap: Size.s3 },
  heading: { fontSize: Font.heading, color: Color.ink, fontWeight: '600' },
  savedLine: { fontSize: Font.body, color: Color.ink },
  permitStop: { fontSize: Font.body, color: Color.warning, fontWeight: '600' },
  choices: { gap: Size.s2 },
  caption: { fontSize: Font.caption, color: Color.mid },
  lead: { fontSize: Font.body, color: Color.ink },
  label: { fontSize: Font.body, color: Color.mid },
  required: { fontSize: Font.body, color: Color.warning, fontWeight: '600' },
  input: {
    minHeight: Size.target, borderWidth: 1, borderColor: Color.controlBorder, borderRadius: Size.radius,
    paddingHorizontal: Size.s3, fontSize: Font.body, color: Color.ink, backgroundColor: Color.surface,
  },
});
