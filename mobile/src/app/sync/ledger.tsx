// Run 8 R2 scr-mob-sync-ledger (MOB-07): the ledger of the user's own ops for 30 days - what reached the server,
// what was decided, straight from the append-only local ledger (OS2).
import { useEffect, useState } from 'react';
import { FlatList, StyleSheet, Text, View } from 'react-native';
import { syncWorldAsync } from '../../sync/runtime';
import { entryName, recordNumbersAsync } from '../../sync/ui';
import type { LedgerRow, QueueOp } from '../../store/types';
import { Color, Font, Size } from '../../ui/tokens';

/** W6-G (scr-mob-sync-ledger "Time on WO-001284 - Sent 07:44"): the entry's latest state in words. */
const LedgerWords: Record<string, string> = {
  applied: 'Sent', queued: 'Waiting to send', in_flight: 'Sending', conflict: 'Conflict', rejected: 'Rejected',
  quarantined: 'Held for administrator review', withdrawn: 'Withdrawn', blocked_auth: 'Sign in to send',
  blocked_version: 'Update required to send', needs_attention: 'Needs attention',
};

type Entry = { key: string; testId: string; name: string; state: string; at: string };

function clock(iso: string): string {
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return '';
  const p = (n: number) => String(n).padStart(2, '0');
  return `${p(d.getHours())}:${p(d.getMinutes())}`;
}

/** States whose arrival is part of an entry's HISTORY (the send churn queued <-> in_flight is not). */
const Historic = new Set(['applied', 'conflict', 'rejected', 'quarantined', 'withdrawn', 'blocked_version']);

/**
 * W6-I (K8-116 (7), MOB-08-R8-AC1 / MR8-18-AC1): an entry's history in words - the ORIGINAL ("Saved as Draft A7F3", the
 * conflict it met) and what followed (the server's number, "Keep mine", the planner's correction, the administrator's
 * decision). The latest row is always shown.
 */
export function historyWords(op: { provisionalCode?: unknown } | undefined, row: LedgerRow): string | null {
  const at = clock(row.at);
  const detail = row.detail ?? '';
  if (row.fromState === 'new') {
    const code = /^draft (\S+)$/.exec(detail)?.[1] ?? (typeof op?.provisionalCode === 'string' ? op.provisionalCode : '');
    return code.length > 0 ? `Saved as Draft ${code} ${at}` : `Saved on this device ${at}`;
  }
  if (row.toState === 'applied') {
    const number = /^(number|reference) (.+)$/.exec(detail);
    if (number !== null) return `Sent ${at} as ${number[2]}`;
    if (/^Accepted/.test(detail)) return `${detail} ${at}`;
    return `Sent ${at}`;
  }
  if (row.toState === 'withdrawn' && /resolved by the planner/.test(detail)) {
    const how = /\((\w+)\)/.exec(detail)?.[1];
    const words = how === 'device' ? 'kept your value' : how === 'server' ? 'kept the office value' : how === 'merged' ? 'merged the two values' : 'decided';
    return `Correction: the planner ${words} ${at}`;
  }
  if (/^Keep mine/.test(detail)) return `Keep mine: sent to the planner ${at}`;
  if (/^Rejected/.test(detail)) return `${detail} ${at}`;
  if (row.fromState === row.toState) return null; // a note on the same state (not a step of the history)
  return `${LedgerWords[row.toState] ?? row.toState.replace(/_/g, ' ')} ${at}`;
}

export default function LedgerScreen() {
  const [rows, setRows] = useState<Entry[]>([]);

  useEffect(() => {
    void (async () => {
      const { store } = await syncWorldAsync();
      const cutoff = Date.now() - 30 * 86_400_000;
      // W6-G: each entry NAMED - "Time on WO-001284" - from the op and its order's number. W6-I (K8-116 (7)): with its
      // history rows - the original and what followed - not only its newest state
      const byOp = new Map<string, LedgerRow[]>();
      for (const r of await store.listLedger()) {
        if (Date.parse(r.at) < cutoff) continue;
        const list = byOp.get(r.opId) ?? [];
        list.push(r);
        byOp.set(r.opId, list);
      }
      const ops = new Map<string, QueueOp>();
      for (const opId of byOp.keys()) {
        const op = await store.getOp(opId).catch(() => undefined);
        if (op !== undefined) ops.set(opId, op);
      }
      const numbers = await recordNumbersAsync(store, [...ops.values()]);
      const groups = [...byOp.entries()].map(([opId, list]) => ({ opId, list, last: list[list.length - 1] }))
        .sort((a, b) => b.last.at.localeCompare(a.last.at));
      const entries: Entry[] = [];
      for (const { opId, list, last } of groups) {
        const op = ops.get(opId);
        const name = op !== undefined ? entryName(op.kind, numbers[op.recordKey]) : 'Entry';
        list.forEach((r, i) => {
          const isLast = r === last;
          if (!isLast && r.fromState !== 'new' && !Historic.has(r.toState) && !/^(Keep mine|Rejected|Accepted)/.test(r.detail ?? '')) return;
          const words = historyWords(op as { provisionalCode?: unknown } | undefined, r) ?? (isLast ? `${LedgerWords[r.toState] ?? r.toState} ${clock(r.at)}` : null);
          if (words === null) return;
          entries.push({ key: `${opId}:${i}`, testId: isLast ? `ww-ledger-${opId}` : `ww-ledger-${opId}-${i}`, name, state: words, at: r.at });
        });
      }
      setRows(entries);
    })();
  }, []);

  return (
    <View style={styles.page}>
      <FlatList
        data={rows}
        keyExtractor={r => r.key}
        ListEmptyComponent={<Text style={styles.lead}>Nothing sent yet. 30 days shown once entries flow.</Text>}
        ListFooterComponent={rows.length > 0 ? <Text style={styles.footer}>30 days shown.</Text> : undefined}
        renderItem={({ item }) => (
          <View style={styles.row} testID={item.testId}>
            <Text style={styles.rowTitle}>{item.name}</Text>
            <Text style={styles.caption}>{item.state}</Text>
          </View>
        )}
      />
    </View>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page },
  lead: { fontSize: Font.body, color: Color.ink, padding: Size.s4 },
  footer: { fontSize: Font.caption, color: Color.mid, padding: Size.s4 },
  caption: { fontSize: Font.caption, color: Color.mid },
  row: {
    minHeight: Size.target, justifyContent: 'center', paddingHorizontal: Size.s4, paddingVertical: Size.s2,
    borderBottomWidth: 1, borderBottomColor: Color.border, backgroundColor: Color.surface,
  },
  rowTitle: { fontSize: Font.body, color: Color.ink },
});
