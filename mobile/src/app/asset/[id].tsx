// Run 8 WIRING ROUND W5b (MOB-12-AC1, K8-89 (3), K8-102): scr-mob-asset - the asset as DOWNLOADED, read from the LOCAL
// store only (collection 'asset'; the row's detail is the server's GET /assets/{id} + timeline as the same caller, with
// historyAsOf = when the server read it). Reached by tapping the work order detail's asset line and by a Scan of the
// asset's code. The h1 is the asset CODE (mockup mm-head "AST-000142" / "Asset"). History shows its age ("History as of
// HH:MM." in the site time zone); an asset whose detail was not downloaded says so - missing is shown as missing, never
// blank. Documents: the files of this asset's downloaded work orders (the only documents the phone holds per asset).
import * as ExpoRouter from 'expo-router';
import { router, useLocalSearchParams } from 'expo-router';
import { useEffect, useState } from 'react';
import { ScrollView, StyleSheet, Text, View } from 'react-native';
import { log } from '../../diag/log';
import { syncWorldAsync } from '../../sync/runtime';
import { ListRow } from '../../ui/controls';
import { siteClock } from '../../ui/RecordTimes';
import { Color, Font, Size } from '../../ui/tokens';

type HistoryItem = { occurredAt: string; eventType?: string; summary: string; actorName?: string | null };
type AssetDetail = {
  name?: string; location?: string; className?: string; status?: string; siteTimeZone?: string; safetyCritical?: boolean;
  historyAsOf?: string; history?: HistoryItem[];
};
type AssetValue = { id?: string; code?: string; name?: string; status?: string; detail?: AssetDetail | null };
type DocLink = { woId: string; docId: string; name: string };

const useNavigationSafe: () => { setOptions?: (o: { title?: string }) => void } | null =
  typeof ExpoRouter.useNavigation === 'function' ? ExpoRouter.useNavigation as never : () => null;

function statusWord(status: string | undefined): string {
  if (status === undefined || status.length === 0) return '';
  return status[0].toUpperCase() + status.slice(1).replace(/_/g, ' ');
}

/** "10 Nov" in the site's time zone. */
function siteDay(iso: string, timeZone: string | undefined): string {
  try {
    return new Intl.DateTimeFormat('en-GB', { day: '2-digit', month: 'short', timeZone }).format(new Date(iso));
  } catch {
    return iso.slice(0, 10);
  }
}

export default function AssetScreen() {
  const { id } = useLocalSearchParams<{ id: string }>();
  const [asset, setAsset] = useState<AssetValue | null | 'missing'>(null);
  const [docs, setDocs] = useState<DocLink[]>([]);
  const navigation = useNavigationSafe();
  const code = asset !== null && asset !== 'missing' ? asset.code : undefined;

  useEffect(() => {
    if (typeof code === 'string' && code.length > 0) navigation?.setOptions?.({ title: code });
  }, [navigation, code]);

  useEffect(() => {
    let alive = true;
    let unsubscribe: (() => void) | undefined;
    const read = async () => {
      const { store } = await syncWorldAsync();
      const rec = await store.get('asset', String(id));
      const links: DocLink[] = [];
      for (const wo of await store.list('work_order')) {
        const v = wo.value as { assetLines?: { assetId?: string }[]; assetId?: string; documents?: { id: string; name: string }[] } | undefined;
        const onAsset = v?.assetId === id || (Array.isArray(v?.assetLines) && v!.assetLines.some(l => l?.assetId === id));
        if (!onAsset || !Array.isArray(v?.documents)) continue;
        for (const d of v!.documents) if (typeof d?.id === 'string' && !links.some(l => l.docId === d.id)) links.push({ woId: wo.id, docId: d.id, name: d.name });
      }
      if (!alive) return;
      setDocs(links);
      setAsset(rec !== undefined ? rec.value as AssetValue : 'missing');
    };
    void (async () => {
      await read();
      // an asset that lands with a later pass (a download still running) is read again - missing is shown until then
      const { engine } = await syncWorldAsync();
      unsubscribe = (engine as Partial<typeof engine> | undefined)?.onPass?.(() => { void read().catch(() => log('asset.read_failed')); });
    })().catch(() => { log('asset.read_failed'); if (alive) setAsset('missing'); });
    return () => { alive = false; unsubscribe?.(); };
  }, [id]);

  if (asset === null) return <View style={styles.page}><Text style={styles.lead}>Loading...</Text></View>;
  if (asset === 'missing') {
    return (
      <View style={styles.page}>
        <View style={styles.banner} accessibilityRole="alert">
          <View style={styles.bannerHead}><Text style={styles.bannerTitle} aria-hidden>{'▲'}</Text><Text style={styles.bannerTitle}>Not available offline</Text></View>
          <Text style={styles.body}>This asset was not downloaded. Connect to see it, or use Download more in Settings.</Text>
        </View>
      </View>
    );
  }

  const d = asset.detail ?? null;
  const name = d?.name ?? asset.name ?? '';
  const status = statusWord(d?.status ?? asset.status);
  const meta = [d?.location, d?.className !== undefined && d.className.length > 0 ? `Class: ${d.className}` : undefined].filter(x => typeof x === 'string' && x.length > 0).join(' | ');
  const history = Array.isArray(d?.history) ? d!.history : [];

  return (
    <ScrollView style={styles.page} contentContainerStyle={styles.body}>
      <View style={styles.card}>
        <Text style={styles.title}>{name}</Text>
        {meta.length > 0 && <Text style={styles.meta}>{meta}</Text>}
        {status.length > 0 && <Text style={styles.chip}>{status}</Text>}
        {d?.safetyCritical === true && <Text style={styles.meta}>Safety critical</Text>}
      </View>

      {d !== null && typeof d.historyAsOf === 'string' ? (
        <View style={styles.block}>
          <Text style={styles.hint}>{`History as of ${siteClock(d.historyAsOf, d.siteTimeZone ?? 'UTC')}.`}</Text>
          {history.length === 0 && <Text style={styles.meta}>No history recorded.</Text>}
          {history.map((h, i) => (
            <View key={`${h.occurredAt}-${i}`} style={styles.card}>
              <Text style={styles.meta}>{siteDay(h.occurredAt, d.siteTimeZone)}</Text>
              <Text style={styles.text}>{h.summary}</Text>
            </View>
          ))}
        </View>
      ) : (
        <View style={styles.banner} accessibilityRole="alert">
          <View style={styles.bannerHead}><Text style={styles.bannerTitle} aria-hidden>{'▲'}</Text><Text style={styles.bannerTitle}>Not available offline</Text></View>
          <Text style={styles.text}>This asset history was not downloaded. Connect to see it, or use Download more in Settings.</Text>
        </View>
      )}

      <View>
        <Text style={styles.section} accessibilityRole="header">Documents</Text>
        {docs.length === 0 && <Text style={styles.meta}>No documents of this asset are on this phone.</Text>}
        {docs.map(doc => <ListRow key={doc.docId} title={doc.name} onPress={() => router.push(`/wo/${doc.woId}/doc/${doc.docId}`)} />)}
      </View>
    </ScrollView>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page },
  body: { padding: Size.s4, gap: Size.s3 },
  block: { gap: Size.s2 },
  lead: { fontSize: Font.body, color: Color.ink, padding: Size.s4 },
  card: { gap: Size.s1, padding: Size.s3, borderWidth: 1, borderColor: Color.border, borderRadius: Size.radiusLarge, backgroundColor: Color.surface },
  title: { fontSize: Font.body, color: Color.ink, fontWeight: '600' },
  text: { fontSize: Font.body, color: Color.ink },
  meta: { fontSize: Font.caption, color: Color.mid },
  hint: { fontSize: Font.caption, color: Color.mid },
  chip: { alignSelf: 'flex-start', fontSize: Font.caption, color: Color.chipSuccessFg, backgroundColor: Color.chipSuccessBg, paddingHorizontal: Size.s2, paddingVertical: 2, borderRadius: 999, overflow: 'hidden' },
  section: { fontSize: Font.body, color: Color.ink, fontWeight: '600', paddingBottom: Size.s2 },
  banner: { gap: Size.s1, padding: Size.s3, borderRadius: Size.radius, borderWidth: 1, borderColor: Color.warning, backgroundColor: Color.surface },
  bannerHead: { flexDirection: 'row', gap: Size.s1 },
  bannerTitle: { fontSize: Font.body, color: Color.warning, fontWeight: '600' },
});
