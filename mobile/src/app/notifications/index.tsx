// Run 8 R4b scr-mob-notifications (MOB-14, WOM-33, PLT-27): the in-app notices from GET /api/v1/notifications
// (InboxPage). An emergency says so in WORDS (never colour alone). Tapping a notice opens its detail BY ID only. When
// the phone's permission is denied the list says "Push is off on this phone" and the notices still show.
import { router } from 'expo-router';
import { useCallback, useEffect, useState } from 'react';
import { FlatList, StyleSheet, Text, View } from 'react-native';
import { client } from '../../auth/session';
import { Button, ListRow } from '../../ui/controls';
import { Color, Font, Size } from '../../ui/tokens';

type InboxItem = {
  id: string; typeCode: string; typeName: string; subject: string; body: string; createdAt: string;
  readAt: string | null; acknowledgedAt: string | null; emergency: boolean; requiresAcknowledgement: boolean;
};
type InboxPage = { items: InboxItem[]; total: number; pageNumber: number; pageSize: number; unread: number };

async function pushPermissionDeniedAsync(): Promise<boolean> {
  try {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const N = require('expo-notifications') as typeof import('expo-notifications');
    const p = await N.getPermissionsAsync();
    return p.granted !== true && p.status === 'denied';
  } catch {
    return false; // no notification module: nothing to say about the phone's setting
  }
}

function timeOf(iso: string): string {
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? '' : d.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
}

export default function Notifications() {
  const [items, setItems] = useState<InboxItem[] | 'loading' | 'unavailable'>('loading');
  const [pushOff, setPushOff] = useState(false);

  const load = useCallback(async () => {
    const res = await client().get<InboxPage>('/api/v1/notifications?page=1&pageSize=25');
    setItems(res.kind === 'ok' && res.body !== null && Array.isArray(res.body.items) ? res.body.items : 'unavailable');
  }, []);

  useEffect(() => {
    void load();
    void pushPermissionDeniedAsync().then(setPushOff);
  }, [load]);

  return (
    <View style={styles.page}>
      {pushOff && (
        <View style={styles.notice}>
          <Text style={styles.noticeTitle}>Push is off on this phone</Text>
          <Text style={styles.caption}>Turn on notifications in your phone settings to get alerts when the app is closed. Notices still appear here.</Text>
        </View>
      )}
      {items === 'loading' && <Text style={styles.lead}>Loading your notices...</Text>}
      {items === 'unavailable' && (
        <View style={styles.empty}>
          <Text style={styles.lead}>Your notices are unavailable right now.</Text>
          <Button title="Retry" variant="secondary" onPress={() => { setItems('loading'); void load(); }} />
        </View>
      )}
      {Array.isArray(items) && (
        <FlatList
          data={items}
          keyExtractor={i => i.id}
          ListEmptyComponent={<Text style={styles.lead}>No notices.</Text>}
          renderItem={({ item }) => (
            <ListRow
              title={item.emergency ? `Emergency: ${item.subject}` : item.subject}
              caption={`${item.typeName} - ${timeOf(item.createdAt)}${item.readAt === null ? ' - new' : ''}`}
              status={item.emergency ? { label: 'Emergency', icon: '⚠' } : undefined}
              onPress={() => router.push({ pathname: '/notifications/[id]', params: { id: item.id } })}
            />
          )}
        />
      )}
    </View>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page },
  lead: { fontSize: Font.body, color: Color.ink, padding: Size.s4 },
  caption: { fontSize: Font.caption, color: Color.mid },
  empty: { padding: Size.s4, gap: Size.s2 },
  notice: { margin: Size.s4, padding: Size.s4, gap: Size.s1, borderRadius: Size.radius, backgroundColor: Color.chipWarningBg },
  noticeTitle: { fontSize: Font.body, color: Color.chipWarningFg, fontWeight: '600' },
});
