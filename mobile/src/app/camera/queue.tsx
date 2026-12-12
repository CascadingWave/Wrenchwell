// Run 8 WIRING ROUND W3 (K8-85 item 3; MOB-11-AC2/AC3, MOB-24-R8-AC3): scr-mob-camera state "Upload queue" - one card
// per photo of the order with its state in words ("uploading", "Waiting for connection", "Failed: tap to retry" with
// "Retry", "Uploaded", "Held for review"), and the hint "Photos upload in the background and never block Close out."
// Retry sends the photo again NOW under the SAME clientFileId (MR8-10). The send has no byte progress (the shared
// ApiClient's fetch reports none), so an upload in flight reads "uploading" without a percentage - never a made-up one.
import { useLocalSearchParams } from 'expo-router';
import { useEffect } from 'react';
import { ScrollView, StyleSheet, Text, View } from 'react-native';
import type { PhotoRow } from '../../media/photoService';
import { Button } from '../../ui/controls';
import { Color, Font, Size } from '../../ui/tokens';
import { useNavigationSafe, usePhotoWorld } from '../camera';

function stateLine(r: PhotoRow): { text: string; tone: 'ok' | 'warn' | 'bad' | 'info' } {
  switch (r.state) {
    case 'uploaded': return { text: 'Uploaded', tone: 'ok' };
    case 'uploading': return { text: 'uploading', tone: 'info' };
    case 'failed': return { text: 'Failed: tap to retry', tone: 'bad' };
    // K8-100: the request this photo belongs to was refused - the photo stays on the phone, never sent, never deleted
    case 'held': return r.heldByParent === true ? { text: 'Held', tone: 'warn' } : { text: 'Held for review: the order was closed or is no longer yours', tone: 'warn' };
    case 'refused': return { text: `Refused: ${r.lastError ?? 'the server did not take this photo'}`, tone: 'bad' };
    default: return { text: 'Waiting for connection', tone: 'warn' };
  }
}

export default function UploadQueue() {
  const params = useLocalSearchParams<{ recordId?: string }>();
  const recordId = String(params.recordId ?? '');
  const navigation = useNavigationSafe();
  const { photos, rows } = usePhotoWorld(recordId);

  useEffect(() => { navigation?.setOptions?.({ title: 'Upload queue' }); }, [navigation]);

  return (
    <ScrollView style={styles.page} contentContainerStyle={styles.body}>
      {rows.length === 0 && <Text style={styles.empty}>No photos on this record yet.</Text>}
      {rows.map(r => {
        const line = stateLine(r);
        return (
          <View key={r.clientFileId} style={styles.card}>
            <View style={styles.row}>
              <Text style={styles.name} numberOfLines={1}>{r.fileName}</Text>
              <Text style={[styles.chip, styles[line.tone]]}>{line.text}</Text>
            </View>
            {r.state === 'held' && r.heldByParent === true && (
              <Text style={styles.reason}>{`Not sent: the request was not accepted. ${r.lastError ?? ''}`.trim()}</Text>
            )}
            {r.state === 'held' && r.heldByParent === true && <Text style={styles.hint}>Kept on this phone. It is not sent and not deleted.</Text>}
            {r.state === 'failed' && <Button title="Retry" variant="secondary" onPress={() => photos?.retry(r.clientFileId)} />}
          </View>
        );
      })}
      <Text style={styles.hint}>Photos upload in the background and never block Close out.</Text>
    </ScrollView>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page },
  body: { padding: Size.s4, gap: Size.s3 },
  empty: { fontSize: Font.body, color: Color.mid },
  card: { gap: Size.s2, padding: Size.s3, borderWidth: 1, borderColor: Color.border, borderRadius: Size.radiusLarge, backgroundColor: Color.surface },
  row: { flexDirection: 'row', alignItems: 'center', gap: Size.s2, flexWrap: 'wrap' },
  name: { flex: 1, fontSize: Font.body, color: Color.ink },
  chip: { fontSize: Font.caption, paddingHorizontal: Size.s2, paddingVertical: 2, borderRadius: 999, overflow: 'hidden' },
  ok: { color: Color.chipSuccessFg, backgroundColor: Color.chipSuccessBg },
  warn: { color: Color.chipWarningFg, backgroundColor: Color.chipWarningBg },
  bad: { color: Color.chipDangerFg, backgroundColor: Color.chipDangerBg },
  info: { color: Color.chipInfoFg, backgroundColor: Color.chipInfoBg },
  hint: { fontSize: Font.caption, color: Color.mid },
  reason: { fontSize: Font.body, color: Color.ink },
});
