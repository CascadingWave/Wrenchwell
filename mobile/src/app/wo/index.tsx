// Run 8 R3b scr-mob-wo-list (WOM-36): the downloaded work orders, LOCAL STORE ONLY, sorted by scheduled time,
// with the downloaded-through time stated. Nothing here fetches - offline is the normal case, not the fallback.
import { router } from 'expo-router';
import { useEffect, useState } from 'react';
import { FlatList, StyleSheet, Text, View } from 'react-native';
import { syncWorldAsync } from '../../sync/runtime';
import { ListRow } from '../../ui/controls';
import { Color, Font, Size } from '../../ui/tokens';

type WoValue = { number?: string; title?: string; status?: string; priority?: string; scheduledAt?: string };
type Row = { id: string; value: WoValue; updatedAt: string };

export default function WorkOrderList() {
  const [rows, setRows] = useState<Row[] | null>(null);
  const [asOf, setAsOf] = useState<string | null>(null);

  useEffect(() => {
    void (async () => {
      const { store } = await syncWorldAsync();
      const records = await store.list('work_order');
      const sorted = [...records].sort((a, b) =>
        String((a.value as WoValue).scheduledAt ?? '').localeCompare(String((b.value as WoValue).scheduledAt ?? '')));
      setRows(sorted.map(r => ({ id: r.id, value: r.value as WoValue, updatedAt: r.updatedAt })));
      setAsOf(records.map(r => r.updatedAt).sort().at(-1) ?? null);
    })();
  }, []);

  if (rows === null) return <View style={styles.page}><Text style={styles.lead}>Loading your list...</Text></View>;

  return (
    <View style={styles.page}>
      <Text style={styles.caption}>{asOf !== null ? `Downloaded through ${asOf}` : 'Nothing downloaded yet'}</Text>
      <FlatList
        data={rows}
        keyExtractor={r => r.id}
        ListEmptyComponent={<Text style={styles.lead}>Nothing assigned. Connect to download your work.</Text>}
        renderItem={({ item }) => (
          <ListRow
            title={`${item.value.number ?? ''} - ${item.value.title ?? 'Work order'}`}
            caption={`${item.value.priority ?? ''} ${item.value.scheduledAt ?? ''}`.trim()}
            status={item.value.status !== undefined ? { label: statusWord(item.value.status) } : undefined}
            onPress={() => router.push(`/wo/${item.id}`)}
          />
        )}
      />
    </View>
  );
}

function statusWord(status: string): string {
  return status.length === 0 ? status : status[0].toUpperCase() + status.slice(1).replace(/_/g, ' ');
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page },
  lead: { fontSize: Font.body, color: Color.ink, padding: Size.s4 },
  caption: { fontSize: Font.caption, color: Color.mid, paddingHorizontal: Size.s4, paddingTop: Size.s2 },
});
