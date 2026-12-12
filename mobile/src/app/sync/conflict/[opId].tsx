// Run 8 R2 scr-mob-conflict (MOB-09-R8, MR8-18), hardened by review fix round 3 (verify_48f3a92 #7): the SERVER's
// side of the conflict comes from the op's conflict LEDGER row (the 412's `current` record the queue persisted), so
// both values really show (C3). W4a (K8-96): "Keep mine" sends the conflict to the planner with the person's reason and
// resubmits NOTHING; "Keep theirs" is recorded on the server and withdrawn here (ledgered); once sent, the screen says
// "Waiting for the planner" (scr-mob-conflict Default). Nothing is ever silently discarded.
import { router, useLocalSearchParams } from 'expo-router';
import { useEffect, useRef, useState } from 'react';
import { StyleSheet, Text, View } from 'react-native';
import { raiseAsync, waitingAsync } from '../../../conflict/planner';
import { syncWorldAsync } from '../../../sync/runtime';
import type { Queue } from '../../../queue';
import { ConflictView, type Conflict } from '../../../sync/ui';
import type { QueueOp } from '../../../store/types';
import { Color, Font, Size } from '../../../ui/tokens';

/** K8-119 #1: the withdrawal settles through the running queue (a partial test world without one falls back to the store). */
const settler = (queue: Partial<Queue> | undefined): Pick<Queue, 'resolve'> | undefined =>
  typeof queue?.resolve === 'function' ? (queue as Pick<Queue, 'resolve'>) : undefined;

type CurrentRecord = { rowVersion?: number; changedBy?: string; changedAt?: string; [k: string]: unknown };

export default function ConflictScreen() {
  const { opId } = useLocalSearchParams<{ opId: string }>();
  const [op, setOp] = useState<QueueOp | null | 'missing'>(null);
  const [current, setCurrent] = useState<CurrentRecord | null>(null);
  const [waiting, setWaiting] = useState(false); // W4a: already sent to the planner - "Waiting for the planner"
  const [problem, setProblem] = useState<string | null>(null);
  const busy = useRef(false); // one decision at a time (a second tap while sending is ignored)

  useEffect(() => {
    void (async () => {
      const { store } = await syncWorldAsync();
      const found = await store.getOp(String(opId));
      if (found === undefined) {
        setOp('missing');
        return;
      }

      setCurrent(await storedCurrentAsync(store, String(opId)));
      setWaiting((await waitingAsync(store)).has(String(opId)));
      setOp(found);
    })();
  }, [opId]);

  if (op === null) return <View style={styles.page}><Text style={styles.lead}>Loading...</Text></View>;
  if (op === 'missing') return <View style={styles.page}><Text style={styles.lead}>This entry is no longer on this device.</Text></View>;

  const conflict: Conflict = {
    field: op.kind.replace(/_/g, ' '),
    deviceValue: displayValue(op.body as Record<string, unknown> | undefined),
    serverValue: current !== null ? displayValue(current) : 'changed on the server',
    changedBy: current?.changedBy ?? 'the office',
    changedAt: current?.changedAt ?? op.clientTime,
  };

  return (
    <ConflictView
      conflict={conflict}
      waiting={waiting}
      problem={problem}
      onKeepMine={async reason => {
        // W4a (K8-96 (2)): Keep mine sends the conflict to the PLANNER with the reason - nothing is resubmitted over the
        // office value until the planner decides (the old resubmit-with-the-server's-rowVersion lost the office value)
        if (busy.current) return;
        busy.current = true;
        try {
          const { store, engine, queue } = await syncWorldAsync();
          const out = await raiseAsync(store, op, { decision: 'keep_mine', reason, serverValue: current ?? null }, settler(queue));
          if (!out.ok) { setProblem(out.message); return; }
          void engine.syncNow().catch(() => undefined); // a pass: every screen re-reads (K8-90 onPass)
          router.back();
        } finally {
          busy.current = false;
        }
      }}
      onKeepTheirs={async () => {
        // W4a (MR8-18-AC2): recorded on the server (resolved_server, the device value kept), then withdrawn here, ledgered
        if (busy.current) return;
        busy.current = true;
        try {
          const { store, engine, queue } = await syncWorldAsync();
          const out = await raiseAsync(store, op, { decision: 'keep_theirs', serverValue: current ?? null }, settler(queue));
          if (!out.ok) { setProblem(out.message); return; }
          void engine.syncNow().catch(() => undefined); // a pass: every screen re-reads (K8-90 onPass)
          router.back();
        } finally {
          busy.current = false;
        }
      }}
      onDecideLater={() => router.back()}
    />
  );
}

/** The 412's `current` record the queue persisted on the conflict ledger row (fix 3 #7). */
async function storedCurrentAsync(store: { listLedger(opId?: string): Promise<{ toState: string; detail?: string }[]> }, opId: string): Promise<CurrentRecord | null> {
  const rows = await store.listLedger(opId);
  for (let i = rows.length - 1; i >= 0; i--) {
    const row = rows[i];
    if (row.toState !== 'conflict' || row.detail === undefined) continue;
    try {
      const parsed = JSON.parse(row.detail) as { current?: CurrentRecord };
      if (parsed.current !== undefined) return parsed.current;
    } catch {
      // an older plain-text detail: keep looking
    }
  }

  return null;
}

const Meta = new Set(['rowVersion', 'changedBy', 'changedAt', 'id', 'updatedAt', 'correctionReason']);

/** The human half of a record: the first non-meta value (the step result, the priority...), else its JSON. */
function displayValue(record: Record<string, unknown> | undefined): string {
  if (record === undefined) return '';
  for (const [key, value] of Object.entries(record)) {
    if (Meta.has(key) || value === undefined || value === null) continue;
    if (typeof value === 'string' || typeof value === 'number' || typeof value === 'boolean') return String(value);
  }

  return JSON.stringify(record);
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page, padding: Size.s4 },
  lead: { fontSize: Font.body, color: Color.ink },
});
