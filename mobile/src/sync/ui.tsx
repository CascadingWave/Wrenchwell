// Run 8 R2 MR8-18 / R8-27 (scr-mob-conflict, scr-mob-rejected, scr-mob-sync): the conflict, rejected, held and
// sync-center views. Presentational - the thin expo-router screens wrap them. Few, plain choices (Rosalie lens):
// at most "Keep mine / Keep theirs / Decide later" with both values; nothing leaves a list without a decision.
import { useState } from 'react';
import { Pressable, StyleSheet, Text, TextInput, View } from 'react-native';
import type { QueueOp } from '../store/types';
import { Color, Font, Size } from '../ui/tokens';

/** W4a: one planner decision as the Sync screen shows it (built by the screen from the local decision record). */
export type PlannerDecision = { id: string; line: string; reason: string | null };

export type Conflict = { field: string; deviceValue: string; serverValue: string; changedBy: string; changedAt: string };

/** MR8-18-AC1/AC2: both values, who and when, three plain choices; keep mine REQUIRES a reason (a correction). */
export function ConflictView({ conflict, onKeepMine, onKeepTheirs, onDecideLater, waiting = false, problem = null }: {
  conflict: Conflict;
  onKeepMine: (reason: string) => void;
  onKeepTheirs: () => void;
  onDecideLater: () => void;
  /** W4a: already sent to the planner (scr-mob-conflict Default "Waiting for the planner") - no second decision here */
  waiting?: boolean;
  /** W4a: the decision did not reach the server (offline, or the server's refusal) - said, the entry kept */
  problem?: string | null;
}) {
  const [asking, setAsking] = useState(false);
  const [reason, setReason] = useState('');
  return (
    <View style={styles.page}>
      {waiting && (
        <View style={styles.notice} accessibilityRole="alert">
          <Text style={styles.noticeTitle}>Waiting for the planner</Text>
          <Text style={styles.body}>Both values are kept. The planner decides.</Text>
        </View>
      )}
      <Text style={styles.heading}>{conflict.field}</Text>
      <Text style={styles.caption}>Changed by {conflict.changedBy} at {conflict.changedAt}</Text>
      <View style={styles.pair}>
        <View style={styles.valueBox}>
          <Text style={styles.valueLabel}>Your value</Text>
          <Text style={styles.value}>{conflict.deviceValue}</Text>
        </View>
        <View style={styles.valueBox}>
          <Text style={styles.valueLabel}>Server value</Text>
          <Text style={styles.value}>{conflict.serverValue}</Text>
        </View>
      </View>
      {waiting && (
        <View style={styles.actions}>
          <Choice label="Keep going" onPress={onDecideLater} />
        </View>
      )}
      {!waiting && !asking && (
        <View style={styles.actions}>
          <Choice label="Keep mine" onPress={() => setAsking(true)} />
          <Choice label="Keep theirs" onPress={onKeepTheirs} />
          <Choice label="Decide later" onPress={onDecideLater} />
        </View>
      )}
      {!waiting && asking && (
        <View style={styles.actions}>
          <Text style={styles.caption}>Say why your value stands. The planner decides; your entry is kept:</Text>
          <TextInput testID="ww-conflict-reason" style={styles.input} value={reason} onChangeText={setReason}
            accessibilityLabel="Reason for keeping your value" maxLength={500} />
          <Choice label="Send" onPress={() => { const r = reason.trim(); if (r.length > 0) onKeepMine(r); }} />
        </View>
      )}
      {problem !== null && <Text style={styles.reason} accessibilityRole="alert">{problem}</Text>}
    </View>
  );
}

/** MR8-18-AC3: a rejected entry shows the SERVER's reason and stays editable - never silently dropped. */
export function RejectedView({ reason, entryLabel, onEdit }: { reason: string; entryLabel: string; onEdit: () => void }) {
  return (
    <View style={styles.page}>
      <Text style={styles.heading}>{entryLabel}</Text>
      <Text style={styles.reason}>{reason}</Text>
      <Choice label="Edit" onPress={onEdit} />
    </View>
  );
}

/** MR8-15/MR8-18: a held envelope is visible with its decision; the entry itself stays readable on the device. */
export function HeldView({ status, decisionReason, entryLabel, replayed }: {
  status: 'held' | 'accepted' | 'rejected';
  decisionReason?: string;
  entryLabel: string;
  /** K8-136 F2: false = accepted for re-entry at the office (nothing applied on the server). */
  replayed?: boolean;
}) {
  const line = status === 'held' ? 'Held for administrator review'
    : status === 'accepted' && replayed === false
      ? `Accepted by your administrator - to be re-entered at the office${decisionReason !== undefined ? ': ' + decisionReason : ''}`
    : status === 'accepted' ? `Accepted${decisionReason !== undefined ? ': ' + decisionReason : ''}`
    : `Rejected${decisionReason !== undefined ? ': ' + decisionReason : ''}`;
  return (
    <View style={styles.page}>
      <Text style={styles.heading}>{entryLabel}</Text>
      <Text style={status === 'held' ? styles.caption : styles.reason}>{line}</Text>
    </View>
  );
}

const StateLabels: Record<string, string> = {
  queued: 'Waiting to send',
  in_flight: 'Sending',
  conflict: 'Conflict: decide',
  rejected: 'Rejected: edit and resend',
  quarantined: 'Held for administrator review',
  withdrawn: 'Withdrawn by you',
  blocked_auth: 'Sign in to send',
  blocked_version: 'Update required to send',
  needs_attention: 'Needs attention',
};

/** W1 (MOB-24-R8-AC4): the server's refusal codes that mean the order was closed while the device was offline. */
const ClosedMeanwhile: readonly string[] = ['wo_sealed', 'use_addendum'];

/** W1: the label of a parked op - a sealed-meanwhile conflict says what happened, in the AC's words. */
export function opStateLabel(op: QueueOp): string {
  if (op.state === 'conflict' && op.lastErrorCode !== undefined && ClosedMeanwhile.includes(op.lastErrorCode)) {
    return 'Closed while you were offline: kept on this device, not applied';
  }

  return StateLabels[op.state] ?? op.state;
}

/**
 * W6-G (WOM-36-AC3): the AGE of an entry - how long ago it was saved on this device (the op's clientTime; never the
 * as-entered occurred time, which a late hand entry sets days back): "just now", "<n> min ago", "<n> h ago", "<n> d ago".
 */
export function entryAge(op: Pick<QueueOp, 'clientTime' | 'occurredAt'>, nowMs = Date.now()): string {
  const at = Date.parse(op.clientTime ?? op.occurredAt);
  if (Number.isNaN(at)) return '';
  const minutes = Math.floor(Math.max(0, nowMs - at) / 60_000);
  if (minutes < 1) return 'just now';
  if (minutes < 60) return `${minutes} min ago`;
  const hours = Math.floor(minutes / 60);
  return hours < 24 ? `${hours} h ago` : `${Math.floor(hours / 24)} d ago`;
}

/** W6-G (scr-mob-sync-ledger "Time on WO-001284", "Note on WO-001284", "Part issue"): an entry's kind in words. */
const KindWords: Record<string, string> = {
  time_entry: 'Time', note: 'Note', transition: 'Status', stock_issue: 'Part issue', part_issue: 'Part issue', reading: 'Reading',
  step_result: 'Checklist step', safety_ack: 'Safety acknowledgement', closeout: 'Closeout', work_order: 'New work order',
  preuse_submit: 'Pre-use check', request: 'Request', request_safety: 'Safety request', other: 'Entry',
};

export function entryKindWords(kind: string): string {
  return KindWords[kind] ?? kind.replace(/_/g, ' ');
}

/** W6-G: "Time on WO-001284" when the record's number is known on the device, else the kind alone. */
export function entryName(kind: string, recordNumber?: string): string {
  return recordNumber !== undefined && recordNumber.length > 0 ? `${entryKindWords(kind)} on ${recordNumber}` : entryKindWords(kind);
}

/**
 * W6-G (WOM-36-AC3, scr-mob-sync-ledger): the work order number of each op's record as stored on this device (an op whose
 * record is not a downloaded order - a meter, a new request - has none and keeps its key).
 */
export async function recordNumbersAsync(
  store: { get: (collection: string, id: string) => Promise<{ value: unknown } | undefined> },
  ops: Pick<QueueOp, 'recordKey'>[],
): Promise<Record<string, string>> {
  const out: Record<string, string> = {};
  for (const key of new Set(ops.map(o => o.recordKey))) {
    try {
      // W6-J (MR8-18-AC3): an order that left the cache keeps its number in record_label (sync/pull applyManifest)
      const value = ((await store.get('work_order', key)) ?? (await store.get('record_label', key)))?.value as { number?: unknown } | undefined;
      if (typeof value?.number === 'string' && value.number.length > 0) out[key] = value.number;
    } catch {
      // unreadable: the row keeps its key
    }
  }
  return out;
}

/**
 * W1: the server's own reason for the op's CURRENT parked state, from the ledger row that parked it (plain text, or the
 * JSON {current, detail} a 412/409 conflict keeps). Undefined when the server gave none.
 */
export function parkedReason(op: QueueOp, ledger: { toState: string; detail?: string }[]): string | undefined {
  for (let i = ledger.length - 1; i >= 0; i--) {
    const row = ledger[i];
    if (row.toState !== op.state) continue;
    if (row.detail === undefined || row.detail.length === 0) return undefined;
    if (row.detail.startsWith('{')) {
      try {
        const parsed = JSON.parse(row.detail) as { detail?: unknown };
        return typeof parsed.detail === 'string' ? parsed.detail : undefined;
      } catch {
        return row.detail;
      }
    }

    return row.detail;
  }

  return undefined;
}

/** MR8-18-AC4 / R8-27: every unsent op is LISTED in a visible state; nothing leaves without a decision. W1: a parked
 *  op shows the server's reason (scr-mob-sync Rejected / Quarantine notice states). */
export function SyncCenter({ ops, onOpen, reasons, labels, decisions, records, nowMs }: {
  ops: QueueOp[];
  /** W6-G (WOM-36-AC3): the record each op belongs to, by recordKey - the work order NUMBER as stored on the device */
  records?: Record<string, string>;
  /** the clock the ages are read against (the screen re-renders on every refresh) */
  nowMs?: number;
  onOpen: (opId: string) => void;
  reasons?: Record<string, string>;
  /** W4a: a label that replaces the state word (an op sent to the planner: "Waiting for planner", scr-mob-sync s4) */
  labels?: Record<string, string>;
  /** W4a: the planner's decisions this device received (scr-mob-conflict Resolved) */
  decisions?: PlannerDecision[];
}) {
  const listed = ops.filter(op => op.state !== 'applied' && op.state !== 'withdrawn');
  return (
    <View style={styles.page}>
      {(decisions ?? []).map(d => (
        <View key={d.id} style={styles.decided} testID={'ww-decided-' + d.id}>
          <Text style={styles.decidedTitle}>Resolved by the planner</Text>
          <Text style={styles.body}>{d.line}</Text>
          <Text style={styles.body}>{d.reason !== null ? `Reason: ${d.reason}` : 'No reason recorded.'}</Text>
        </View>
      ))}
      {listed.length === 0 && <Text style={styles.caption}>All sent.</Text>}
      {listed.map(op => (
        <Pressable key={op.opId} testID={'ww-op-' + op.opId} accessibilityRole="button" style={styles.row} onPress={() => onOpen(op.opId)}>
          {/* W6-G (WOM-36-AC3): each row shows the state word, the AGE and the RECORD (the order number when known) */}
          <Text style={styles.rowTitle}>{op.kind.replace(/_/g, ' ')} - {records?.[op.recordKey] ?? op.recordKey}</Text>
          <Text style={styles.caption}>{labels?.[op.opId] ?? opStateLabel(op)}</Text>
          {entryAge(op, nowMs) !== '' && <Text style={styles.caption}>Saved {entryAge(op, nowMs)}</Text>}
          {reasons?.[op.opId] !== undefined && <Text style={styles.reason} testID={'ww-op-reason-' + op.opId}>{reasons[op.opId]}</Text>}
        </Pressable>
      ))}
    </View>
  );
}

function Choice({ label, onPress }: { label: string; onPress: () => void }) {
  return (
    <Pressable accessibilityRole="button" accessibilityLabel={label} style={styles.button} onPress={onPress}>
      <Text style={styles.buttonText}>{label}</Text>
    </Pressable>
  );
}

const styles = StyleSheet.create({
  page: { backgroundColor: Color.page, padding: Size.s4, gap: Size.s2 },
  heading: { fontSize: Font.heading, color: Color.ink, fontWeight: '600' },
  caption: { fontSize: Font.caption, color: Color.mid },
  body: { fontSize: Font.body, color: Color.ink },
  decided: { padding: Size.s3, gap: Size.s1, borderRadius: Size.radius, backgroundColor: Color.surface, borderWidth: 1, borderColor: Color.border },
  decidedTitle: { fontSize: Font.body, color: Color.success, fontWeight: '600' },
  notice: { padding: Size.s3, gap: Size.s1, borderRadius: Size.radius, backgroundColor: Color.chipWarningBg, borderWidth: 1, borderColor: Color.warning },
  noticeTitle: { fontSize: Font.body, color: Color.chipWarningFg, fontWeight: '600' },
  reason: { fontSize: Font.body, color: Color.warning },
  pair: { flexDirection: 'row', gap: Size.s2 },
  valueBox: { flex: 1, borderWidth: 1, borderColor: Color.border, borderRadius: Size.radius, padding: Size.s3, backgroundColor: Color.surface },
  valueLabel: { fontSize: Font.caption, color: Color.mid },
  value: { fontSize: Font.heading, color: Color.ink },
  actions: { gap: Size.s2, marginTop: Size.s2 },
  input: {
    minHeight: Size.target, borderWidth: 1, borderColor: Color.border, borderRadius: Size.radius,
    paddingHorizontal: Size.s3, fontSize: Font.body, color: Color.ink, backgroundColor: Color.surface,
  },
  button: {
    minHeight: Size.target, borderRadius: Size.radius, backgroundColor: Color.primaryBg, borderWidth: 1,
    borderColor: Color.primaryBorder, alignItems: 'center', justifyContent: 'center', paddingHorizontal: Size.s5,
  },
  buttonText: { fontSize: Font.critical, color: Color.primaryFg, fontWeight: '600' },
  row: {
    minHeight: Size.target, justifyContent: 'center', paddingHorizontal: Size.s3, paddingVertical: Size.s2,
    borderBottomWidth: 1, borderBottomColor: Color.border, backgroundColor: Color.surface,
  },
  rowTitle: { fontSize: Font.body, color: Color.ink },
});
