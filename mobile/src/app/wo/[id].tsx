// Run 8 R3b scr-mob-wo-detail (WOM-36): the work order, read from the LOCAL store only, with the one-thumb action
// bar - every capture flow is one tap away and every row is a 48 px target (MOB-15 via the shared ListRow).
// R5b MOB-06-AC2 (r5bContract B1): a "Documents" section lists the work order's documents (metadata rides the work
// order as value.documents); a document whose file is not on the device reads "Not downloaded. Connect to load it."
// and every row opens the document viewer, which says so again with the file name - missing is never blank.
// R5b MOB-10-AC4 (r5bContract B7): each server time entry (value.timeEntries) shows its SERVER time of record and who
// entered it, in the SITE time zone (value.siteTimeZone) through RecordTimes.
// W2 (K8-85 item 1, K8-89): the header h1 is the order NUMBER (mockup mm-head); the section rows are the mockup's
// "Change status" .. "Photos" and Close out sits in the bottom bar (mockup mm-bar) - the extra "Sign" row is removed
// (Sign is reached through Close out). An order assigned since the last download is not on the device yet when My day
// (which reads the server) opens it, so a missing record waits for one sync pass before it says "Not downloaded".
import * as ExpoRouter from 'expo-router';
import { router, useLocalSearchParams } from 'expo-router';
import { useEffect, useState } from 'react';
import { ScrollView, StyleSheet, Text, View } from 'react-native';
import { client } from '../../auth/session';
import { officeNoticesAsync } from '../../conflict/notices';
import { syncWorldAsync } from '../../sync/runtime';
import { Button, ListRow } from '../../ui/controls';
import { RecordTimes } from '../../ui/RecordTimes';
import { Color, Font, Size } from '../../ui/tokens';

type DocMeta = { id: string; name: string; offline?: boolean };
type TimeEntryMeta = { id: string; occurredAt: string; recordedAt: string | null; enteredBy: string; late?: boolean; lateReason?: string | null };
type AssetLine = { lineId?: string; assetId: string; code: string; name: string };
type WoValue = {
  number?: string; title?: string; status?: string; priority?: string; asset?: string; location?: string;
  documents?: DocMeta[]; timeEntries?: TimeEntryMeta[]; siteTimeZone?: string;
  /** W5b (K8-89 (3)): the order's asset lines - "code name", each opens the Asset screen */
  assetLines?: AssetLine[];
};

/** useNavigation when the router provides it (older suites mock expo-router without it): constant per module load. */
const useNavigationSafe: () => { setOptions?: (o: { title?: string }) => void } | null =
  typeof ExpoRouter.useNavigation === 'function' ? ExpoRouter.useNavigation as never : () => null;

export default function WorkOrderDetail() {
  const { id } = useLocalSearchParams<{ id: string }>();
  const [value, setValue] = useState<WoValue | null | 'missing' | 'not_found'>(null);
  const [notices, setNotices] = useState<string[]>([]); // W6-I (K8-116 (8)): office-owned changes on this order
  const [onDevice, setOnDevice] = useState<Set<string>>(new Set());
  const navigation = useNavigationSafe();
  const number = value !== null && value !== 'missing' && value !== 'not_found' ? value.number : undefined;

  useEffect(() => {
    if (typeof number === 'string' && number.length > 0) navigation?.setOptions?.({ title: number });
    else if (value === 'not_found') navigation?.setOptions?.({ title: 'Not found' }); // scr-mob-notfound app bar
  }, [navigation, number, value]);

  // W5b (K8-89 (3)): the Asset screen's code is loaded while the order is open, so its asset line opens offline too
  useEffect(() => { void import('../asset/[id]').catch(() => undefined); }, []);

  useEffect(() => {
    void (async () => {
      const world = await syncWorldAsync();
      const { store } = world;
      let record = await store.get('work_order', String(id));
      if (record === undefined && typeof world.engine?.syncNow === 'function') {
        await world.engine.syncNow().catch(() => undefined); // offline it returns at once; the record stays missing
        record = await store.get('work_order', String(id));
      }
      let v: WoValue | 'missing' | 'not_found' = record !== undefined ? record.value as WoValue : 'missing';
      if (v === 'missing') {
        // W6-I (K8-116 (5), MR8-22-AC2): ONLINE, a link to an order the device does not hold asks the server; its 404 (out of
        // scope, another organization's, or none at all - the device cannot tell them apart) reads "Not found". Offline
        // (no answer) it stays "Not downloaded". Nothing of the server's answer is shown or stored.
        let asked: Awaited<ReturnType<ReturnType<typeof client>['get']>> | null = null;
        try {
          asked = await client().get<unknown>(`/api/v1/work-orders/${encodeURIComponent(String(id))}`);
        } catch {
          asked = null; // no answer: stays "Not downloaded"
        }
        if (asked !== null && asked.kind === 'problem' && (asked.status === 404 || asked.status === 403)) v = 'not_found';
      }
      if (v !== 'missing' && v !== 'not_found') setNotices(await officeNoticesAsync(store, String(id)).catch(() => []));
      const have = new Set<string>();
      if (v !== 'missing' && v !== 'not_found') {
        for (const d of documentsOf(v)) {
          const file = (await store.get('document', d.id))?.value as { localUri?: unknown } | undefined;
          if (typeof file?.localUri === 'string' && file.localUri.length > 0) have.add(d.id);
        }
      }
      setOnDevice(have);
      setValue(v);
    })();
  }, [id]);

  if (value === null) return <View style={styles.page}><Text style={styles.lead}>Loading...</Text></View>;
  if (value === 'missing') {
    return <View style={styles.page}><Text style={styles.lead}>Not downloaded. Connect to load this work order.</Text></View>;
  }
  if (value === 'not_found') {
    // scr-mob-notfound: says what happened and the next step; nothing of a record shows
    return (
      <View style={styles.notFound}>
        <Text style={styles.heading} accessibilityRole="header">That page is not available to you</Text>
        <Text style={styles.caption}>The link may be old, or the job is not assigned to you.</Text>
        <Button title="Go to My day" onPress={() => router.replace('/my-day')} />
      </View>
    );
  }

  const go = (part: string) => () => router.push(`/wo/${id}/${part}`);
  return (
    <View style={styles.page}>
    <ScrollView style={styles.page}>
      <View style={styles.head}>
        <Text style={styles.heading}>{value.number} - {value.title}</Text>
        <Text style={styles.body}>{statusWord(value.status ?? '')}{value.priority !== undefined ? ` - ${value.priority}` : ''}</Text>
        {assetLinesOf(value).length === 0 && value.asset !== undefined && <Text style={styles.caption}>{value.asset}</Text>}
        {value.location !== undefined && <Text style={styles.caption}>{value.location}</Text>}
      </View>
      {notices.map((n, i) => (
        <View key={i} style={styles.notice} testID={`ww-office-notice-${i}`} accessibilityRole="text">
          <Text style={styles.body}>{n}</Text>
        </View>
      ))}
      {/* scr-mob-wo-detail "AST-000142 Transfer pump 2": the asset line opens scr-mob-asset (K8-89 (3)) */}
      {assetLinesOf(value).map(a => (
        <ListRow key={a.lineId ?? a.assetId} title={`${a.code} ${a.name}`} onPress={() => router.push(`/asset/${a.assetId}`)} />
      ))}
      <ListRow title="Change status" onPress={go('status')} />
      <ListRow title="Checklist" onPress={go('checklist')} />
      <ListRow title="Time" onPress={go('time')} />
      <ListRow title="Readings" onPress={go('readings')} />
      <ListRow title="Parts" onPress={go('parts')} />
      <ListRow title="Notes" onPress={go('notes')} />
      <ListRow title="Photos" onPress={() => router.push(`/camera?recordId=${id}`)} />
      {timeEntriesOf(value).length > 0 && typeof value.siteTimeZone === 'string' && (
        <View>
          <Text style={styles.section} accessibilityRole="header">Time entries</Text>
          {timeEntriesOf(value).map(e => (
            <View key={e.id} style={styles.entry}>
              <RecordTimes recordedAt={typeof e.recordedAt === 'string' ? e.recordedAt : null} occurredAt={e.occurredAt} enteredBy={e.enteredBy} timeZone={value.siteTimeZone as string} />
              {/* MOB-10-AC1: a late entry carries its flag and the reason entered, as the server recorded them */}
              {e.late === true && <Text style={styles.late}>{'Late'}</Text>}
              {e.late === true && typeof e.lateReason === 'string' && e.lateReason.length > 0 && <Text style={styles.caption}>{`Reason: ${e.lateReason}`}</Text>}
            </View>
          ))}
        </View>
      )}
      {documentsOf(value).length > 0 && (
        <View>
          <Text style={styles.section} accessibilityRole="header">Documents</Text>
          {documentsOf(value).map(d => (
            <ListRow
              key={d.id}
              title={d.name}
              status={onDevice.has(d.id) ? { label: 'Saved on this device', icon: '✓' } : undefined}
              caption={onDevice.has(d.id) ? undefined : 'Not downloaded. Connect to load it.'}
              onPress={() => router.push(`/wo/${id}/doc/${d.id}`)}
            />
          ))}
        </View>
      )}
    </ScrollView>
    <View style={styles.bar}>
      <Button title="Close out" onPress={go('closeout')} />
    </View>
    </View>
  );
}

function documentsOf(v: WoValue): DocMeta[] {
  return Array.isArray(v.documents)
    ? v.documents.filter((d): d is DocMeta => typeof d?.id === 'string' && typeof d?.name === 'string')
    : [];
}

function assetLinesOf(v: WoValue): AssetLine[] {
  return Array.isArray(v.assetLines)
    ? v.assetLines.filter((a): a is AssetLine => typeof a?.assetId === 'string' && typeof a?.code === 'string' && typeof a?.name === 'string')
    : [];
}

function timeEntriesOf(v: WoValue): TimeEntryMeta[] {
  return Array.isArray(v.timeEntries)
    ? v.timeEntries.filter((e): e is TimeEntryMeta => typeof e?.id === 'string' && typeof e?.occurredAt === 'string'
      && typeof e?.enteredBy === 'string')
    : [];
}

function statusWord(status: string): string {
  return status.length === 0 ? status : status[0].toUpperCase() + status.slice(1).replace(/_/g, ' ');
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page },
  head: { padding: Size.s4, gap: 4 },
  heading: { fontSize: Font.heading, color: Color.ink, fontWeight: '600' },
  body: { fontSize: Font.body, color: Color.ink },
  caption: { fontSize: Font.caption, color: Color.mid },
  section: { fontSize: Font.body, color: Color.ink, fontWeight: '600', paddingHorizontal: Size.s4, paddingTop: Size.s4, paddingBottom: Size.s2 },
  lead: { fontSize: Font.body, color: Color.ink, padding: Size.s4 },
  late: { alignSelf: 'flex-start', fontSize: Font.caption, color: Color.chipWarningFg, backgroundColor: Color.chipWarningBg, paddingHorizontal: Size.s2, paddingVertical: 2, borderRadius: 999, overflow: 'hidden' },
  entry: { paddingHorizontal: Size.s4, paddingVertical: Size.s2 },
  notFound: { flex: 1, backgroundColor: Color.page, padding: Size.s5, gap: Size.s3, justifyContent: 'center' },
  notice: { marginHorizontal: Size.s4, marginBottom: Size.s2, padding: Size.s3, borderRadius: Size.radius, backgroundColor: Color.chipWarningBg },
  bar: { padding: Size.s4, borderTopWidth: 1, borderTopColor: Color.border, backgroundColor: Color.surface },
});
