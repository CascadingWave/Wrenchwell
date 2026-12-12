// Run 8 R5b MOB-06-AC2 (r5bContract B1; scr-mob-docs, scr-mob-wo-detail "Document missing offline"): one document of a
// work order, read from the LOCAL store only. The file, when downloaded, is the 'document' record (value {name, mime,
// localUri}); without it the screen says "Not downloaded: connect to load this document" WITH the file name from the
// work order's documents - missing data is shown as missing, never as an empty page. In-app rendering of the file
// content hands the local file to the platform's viewer through expo-sharing (K8-83 M7).
import { useLocalSearchParams } from 'expo-router';
import { useEffect, useState } from 'react';
import { StyleSheet, Text, View } from 'react-native';
import { syncWorldAsync } from '../../../../sync/runtime';
import { touchDocumentAsync, withOpenedDocumentAsync, type FileSeal } from '../../../../sync/files';
import { Button } from '../../../../ui/controls';
import { Color, Font, Size } from '../../../../ui/tokens';

type FileValue = { name?: string; mime?: string; localUri?: string; sealed?: FileSeal };
type View_ = { kind: 'loading' } | { kind: 'missing'; name: string | null } | { kind: 'file'; name: string; mime: string | null; localUri: string; sealed?: FileSeal };

export default function DocumentViewer() {
  const { id, docId } = useLocalSearchParams<{ id: string; docId: string }>();
  const [state, setState] = useState<View_>({ kind: 'loading' });
  const [notice, setNotice] = useState<string | null>(null);

  useEffect(() => {
    let alive = true;
    void (async () => {
      const { store } = await syncWorldAsync();
      const wo = (await store.get('work_order', String(id)))?.value as { documents?: Array<{ id?: unknown; name?: unknown }> } | undefined;
      const meta = Array.isArray(wo?.documents) ? wo.documents.find(d => d?.id === String(docId)) : undefined;
      const metaName = typeof meta?.name === 'string' ? meta.name : null;
      const file = (await store.get('document', String(docId)))?.value as FileValue | undefined;
      if (!alive) return;
      if (typeof file?.localUri === 'string' && file.localUri.length > 0) {
        setState({ kind: 'file', name: file.name ?? metaName ?? 'Document', mime: file.mime ?? null, localUri: file.localUri, sealed: file.sealed });
      } else {
        setState({ kind: 'missing', name: file?.name ?? metaName });
      }
    })();
    return () => { alive = false; };
  }, [id, docId]);

  if (state.kind === 'loading') return <View style={styles.page}><Text style={styles.body}>Loading...</Text></View>;

  if (state.kind === 'missing') {
    return (
      <View style={styles.page}>
        {state.name !== null && <Text style={styles.heading}>{state.name}</Text>}
        <View style={styles.banner} accessibilityRole="alert">
          <Text style={styles.bannerGlyph}>✖</Text>
          <Text style={styles.body}>Not downloaded: connect to load this document</Text>
        </View>
      </View>
    );
  }

  const file = state;
  async function openAsync() {
    // K8-83 M7 (d0850a7 #3): the local file goes to the phone's own viewer through expo-sharing - never
    // Linking.openURL on file:// (Android FileUriExposedException) - and the LRU clock is stamped
    try {
      // eslint-disable-next-line @typescript-eslint/no-require-imports
      const Sharing = require('expo-sharing') as typeof import('expo-sharing');
      if (!(await Sharing.isAvailableAsync())) {
        setNotice('This phone has no app to show this file.');
        return;
      }

      const { store } = await syncWorldAsync();
      await touchDocumentAsync(store, String(docId));
      // W1 D7: the stored file is sealed - a decrypted TEMPORARY copy is shared and deleted once sharing returns
      await withOpenedDocumentAsync(file, uri => Sharing.shareAsync(uri, file.mime !== null ? { mimeType: file.mime } : undefined));
      setNotice(null);
    } catch {
      setNotice('This phone has no app to show this file.');
    }
  }

  return (
    <View style={styles.page} testID="ww-doc-viewer">
      <Text style={styles.heading}>{file.name}</Text>
      <Text style={styles.caption}>✓ On this device{file.mime !== null ? ` - ${file.mime}` : ''}</Text>
      <Button title="Open document" onPress={() => void openAsync()} />
      {notice !== null && <Text style={styles.body}>{notice}</Text>}
    </View>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page, padding: Size.s4, gap: Size.s3 },
  heading: { fontSize: Font.heading, color: Color.ink, fontWeight: '600' },
  body: { fontSize: Font.body, color: Color.ink, flexShrink: 1 },
  caption: { fontSize: Font.caption, color: Color.mid },
  banner: {
    flexDirection: 'row', gap: Size.s2, alignItems: 'center', padding: Size.s3, borderRadius: Size.radius,
    backgroundColor: Color.chipWarningBg, borderWidth: 1, borderColor: Color.warning,
  },
  bannerGlyph: { fontSize: Font.body, color: Color.chipWarningFg },
});
