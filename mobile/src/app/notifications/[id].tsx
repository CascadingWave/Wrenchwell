// Run 8 R4b notification detail (MOB-14-AC2/AC3, R8-48): fetched over the AUTHENTICATED API by the opaque id -
// GET /api/v1/notifications/{id} - after unlock (the router opens this route only on an unlocked app). The push
// payload's text is never the content. An unknown id, or anything that is not an id, reads "Notification not found".
import { useLocalSearchParams } from 'expo-router';
import { useEffect, useState } from 'react';
import { ScrollView, StyleSheet, Text } from 'react-native';
import { client } from '../../auth/session';
import { isNotificationId } from '../../push/router';
import { Button } from '../../ui/controls';
import { Color, Font, Size } from '../../ui/tokens';

type InboxItem = {
  id: string; typeName: string; subject: string; body: string; createdAt: string; readAt: string | null;
  acknowledgedAt: string | null; emergency: boolean; requiresAcknowledgement: boolean;
};

export default function NotificationDetail() {
  const { id } = useLocalSearchParams<{ id?: string }>();
  const valid = isNotificationId(id);
  const [state, setState] = useState<InboxItem | 'loading' | 'not_found' | 'unavailable'>(valid ? 'loading' : 'not_found');
  const [message, setMessage] = useState<string | null>(null);

  useEffect(() => {
    if (!isNotificationId(id)) { setState('not_found'); return; } // a forged id never reaches the API
    let live = true;
    void (async () => {
      const res = await client().get<InboxItem>(`/api/v1/notifications/${id}`);
      if (!live) return;
      if (res.kind === 'ok' && res.body !== null && typeof res.body === 'object') {
        setState(res.body);
        if (res.body.readAt === null) void client().post(`/api/v1/notifications/${id}/read`).catch(() => undefined);
      } else if (res.kind === 'problem' && (res.status === 404 || res.status === 403)) {
        setState('not_found');
      } else {
        setState('unavailable');
      }
    })();
    return () => { live = false; };
  }, [id]);

  if (state === 'loading') return <Text style={styles.lead}>Loading...</Text>;
  if (state === 'not_found') return <Text style={styles.lead}>Notification not found</Text>;
  if (state === 'unavailable') return <Text style={styles.lead}>This notice is unavailable right now. Try again when connected.</Text>;

  const item = state;
  async function acknowledgeAsync() {
    const res = await client().post(`/api/v1/notifications/${item.id}/acknowledge`);
    setMessage(res.kind === 'ok' ? 'Acknowledged' : 'Not acknowledged. Try again when connected.');
  }

  return (
    <ScrollView style={styles.page} contentContainerStyle={styles.content}>
      {item.emergency && <Text style={styles.emergency}>⚠ Emergency</Text>}
      <Text style={styles.heading}>{item.subject}</Text>
      <Text style={styles.caption}>{item.typeName}</Text>
      <Text style={styles.body}>{item.body}</Text>
      {item.requiresAcknowledgement && item.acknowledgedAt === null && message === null && (
        <Button title="Acknowledge" onPress={() => void acknowledgeAsync()} />
      )}
      {message !== null && <Text style={styles.body} accessibilityRole="alert">{message}</Text>}
    </ScrollView>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page },
  content: { padding: Size.s4, gap: Size.s2 },
  lead: { fontSize: Font.body, color: Color.ink, padding: Size.s4 },
  heading: { fontSize: Font.heading, color: Color.ink, fontWeight: '600' },
  caption: { fontSize: Font.caption, color: Color.mid },
  body: { fontSize: Font.body, color: Color.ink },
  emergency: { fontSize: Font.body, color: Color.chipDangerFg, backgroundColor: Color.chipDangerBg, padding: Size.s2, borderRadius: Size.radius, fontWeight: '600' },
});
