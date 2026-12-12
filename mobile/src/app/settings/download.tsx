// Run 8 R2 scr-mob-download (MOB-06, D27, R8-22): the download window, storage used against the admin limit, and
// the marked documents. Entries are NEVER refused for space - only cached downloads evict (evictionPlan).
// K8-83 (MOB-06 reopened): "used" is the REAL sum of the files on this device (the 'document' records); at the limit the
// mockup's Storage full state shows (R8-22); "Download more work" plans on the real usage and the download state's
// mbPerDay, stores the extended horizon (requestedDays) and evicts nothing.
import { useEffect, useState } from 'react';
import { Pressable, StyleSheet, Text, View } from 'react-native';
import { client } from '../../auth/session';
import { planDownloadMore } from '../../domain';
import { DownloadStateKey, storageUsedMbAsync, type DownloadState } from '../../sync/files';
import { Color, Font, Size } from '../../ui/tokens';

type Config = { horizonDays?: number; storageLimitMb?: number };
type World = Awaited<ReturnType<typeof import('../../sync/runtime').syncWorldAsync>>;

/** "Download more work" asks for one more week. */
const MoreDays = 7;

async function worldAsync(): Promise<World | null> {
  try {
    // lazy require: the runtime (store + queue) only loads when the screen renders
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const { syncWorldAsync } = require('../../sync/runtime') as typeof import('../../sync/runtime');
    return await syncWorldAsync();
  } catch {
    return null;
  }
}

export default function DownloadScreen() {
  const [config, setConfig] = useState<Config | 'unavailable' | 'loading'>('loading');
  const [marked, setMarked] = useState<number | null>(null);
  const [usedMb, setUsedMb] = useState<number | null>(null);
  const [state, setState] = useState<Partial<DownloadState> | null>(null);
  const [message, setMessage] = useState<string | null>(null);

  useEffect(() => {
    let alive = true;
    void (async () => {
      const world = await worldAsync();
      if (world !== null) {
        const used = await storageUsedMbAsync(world.store);
        const s = (await world.store.get(DownloadStateKey.collection, DownloadStateKey.id))?.value as Partial<DownloadState> | undefined;
        if (alive) { setUsedMb(used); setState(s ?? null); }
      }

      const res = await client().get<Config>('/api/v1/mobile/config');
      if (alive) setConfig(res.kind === 'ok' ? res.body : 'unavailable');
      const marks = await client().get<{ items?: unknown[] }>('/api/v1/documents/offline-marked');
      if (alive && marks.kind === 'ok') setMarked(marks.body.items?.length ?? 0);
    })();
    return () => { alive = false; };
  }, []);

  if (config === 'loading') return <View style={styles.page}><Text style={styles.lead}>Loading...</Text></View>;
  if (config === 'unavailable') {
    return <View style={styles.page}><Text style={styles.lead}>Settings are unavailable right now. Pull to retry.</Text></View>;
  }

  const limit = config.storageLimitMb ?? 500;
  const window = state?.horizonDays ?? config.horizonDays ?? 7;
  const used = usedMb ?? 0;
  const usedText = `${Math.round(used)} of ${limit} MB used`;
  const full = usedMb !== null && used >= limit;

  async function downloadMoreAsync() {
    // the configured/measured MB a day (download state), else the files held over the days they cover
    const measured = window > 0 && used > 0 ? used / window : 0;
    const plan = planDownloadMore({ usedMb: used, limitMb: limit, mbPerDay: state?.mbPerDay ?? measured, days: MoreDays });
    setMessage(plan.message ?? `${plan.daysAdded} more days will download at the next sync`);
    const world = await worldAsync();
    if (world === null) return;
    const record = await world.store.get(DownloadStateKey.collection, DownloadStateKey.id);
    const current = (record?.value ?? {}) as Partial<DownloadState>;
    const requestedDays = (current.horizonDays ?? window) + plan.daysAdded;
    await world.store.put({
      collection: DownloadStateKey.collection, id: DownloadStateKey.id,
      value: { ...current, requestedDays }, updatedAt: new Date().toISOString(),
    });
    setState({ ...current, requestedDays });
  }

  return (
    <View style={styles.page}>
      <Text style={styles.heading}>Downloads</Text>
      {full ? (
        <View style={styles.banner} accessibilityRole="alert">
          <Text style={styles.bannerTitle}>Storage limit reached</Text>
          <Text style={styles.lead}>{`${usedText}. Your unsent entries are never removed.`}</Text>
        </View>
      ) : (
        <>
          <Text style={styles.lead}>Window {window} days</Text>
          <Text style={styles.lead}>{usedText}</Text>
          <Text style={styles.caption}>Storage limit set by your administrator</Text>
          <Pressable accessibilityRole="button" style={styles.button} onPress={() => void downloadMoreAsync()}>
            <Text style={styles.buttonText}>Download more work</Text>
          </Pressable>
          {message !== null && <Text style={styles.lead}>{message}</Text>}
        </>
      )}
      {marked !== null && <Text style={styles.caption}>Documents marked offline: {marked}</Text>}
    </View>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page, padding: Size.s4, gap: Size.s2 },
  heading: { fontSize: Font.heading, color: Color.ink, fontWeight: '600' },
  lead: { fontSize: Font.body, color: Color.ink },
  caption: { fontSize: Font.caption, color: Color.mid },
  banner: {
    gap: Size.s2, padding: Size.s3, borderRadius: Size.radius,
    backgroundColor: Color.chipWarningBg, borderWidth: 1, borderColor: Color.warning,
  },
  bannerTitle: { fontSize: Font.body, color: Color.chipWarningFg, fontWeight: '600' },
  button: {
    minHeight: Size.target, borderRadius: Size.radius, backgroundColor: Color.primaryBg, borderWidth: 1,
    borderColor: Color.primaryBorder, alignItems: 'center', justifyContent: 'center', marginTop: Size.s2,
  },
  buttonText: { fontSize: Font.critical, color: Color.primaryFg, fontWeight: '600' },
});
