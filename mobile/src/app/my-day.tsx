// Run 8 WOM-36 skeleton (scr-mob-myday): the assigned list with the persistent text-labelled state line. Online it
// refreshes from GET /api/v1/scheduling/my-day; offline (R2) it renders the downloaded horizon with "as of <time>".
// Unavailable data renders as unavailable, never as zero or an empty success (UI Standard section 3).
// R4b PLT-53-R8-AC1/AC3 (K8-58): an OPERATOR's badge session lists their pre-use checks from GET /api/v1/mobile/preuse
// (PreuseCheckDue) instead - a limited action set: nothing to approve, export or administer is offered.
import { router } from 'expo-router';
import { useCallback, useEffect, useRef, useState } from 'react';
import { FlatList, Pressable, RefreshControl, StyleSheet, Text, View } from 'react-native';
import * as session from '../auth/session';
import { type SyncState } from '../ui/StateLine';
import { SyncStrip } from '../ui/shell';
import { HeldBanner, useHeldForReview } from '../ui/HeldBanner';
import { Color, Font, Size } from '../ui/tokens';

// review fix R1b-8: the REAL server contract (MyDayView/MyDayItem, PlanningContracts.cs): items[] with dueLocalDate
type MyDayItem = { id: string; number?: string; title?: string; status?: string; dueLocalDate?: string; scheduledStart?: string | null };
type MyDayView = { siteTzId?: string; localDate?: string; items?: MyDayItem[] };
// K8-58: PreuseCheckDue (the operator's device list)
type PreuseItem = { cycleId: string; pmName?: string; pmNumber?: string; assetLabel?: string; status?: string; dayLocalDate?: string };

const { client, hasAccess } = session;

/** PLT-53-R8: a badge session is the operator's limited world (older suites mock the session without sessionKind). */
function badgeSession(): boolean {
  return typeof session.sessionKind === 'function' && session.sessionKind() === 'badge';
}

const PreuseStatusWords: Record<string, string> = { due: 'Due', done: 'Done', not_done: 'Not done', defect: 'Defect reported' };

// W6-G (PLT-53-R8-AC1, K8-112): the operator's OWN requests (GET /requests?mine=1 - RequestListItem), listed on her My day
type MyRequest = { id: string; referenceCode?: string; statusLabel?: string; description?: string };

function OperatorDay() {
  const [items, setItems] = useState<PreuseItem[] | 'loading' | 'unavailable'>('loading');
  const [requests, setRequests] = useState<MyRequest[] | 'loading' | 'unavailable'>('loading');
  const load = useCallback(async () => {
    void (async () => {
      const mine = await client().get<{ items?: MyRequest[] }>('/api/v1/requests?mine=1&pageSize=50');
      setRequests(mine.kind === 'ok' ? mine.body?.items ?? [] : 'unavailable');
    })().catch(() => setRequests('unavailable'));
    const res = await client().get<{ items?: PreuseItem[] }>('/api/v1/mobile/preuse');
    if (res.kind === 'ok') { setItems(res.body?.items ?? []); return; }
    if (res.kind === 'problem' && res.status === 401 && !hasAccess()) { router.replace('/workstation'); return; }
    setItems('unavailable');
  }, []);

  useEffect(() => { void load(); }, [load]);

  return (
    <View style={styles.page}>
      {items === 'loading' && <Text style={styles.lead}>Loading your checks...</Text>}
      {items === 'unavailable' && (
        <View style={styles.empty}>
          <Text style={styles.lead}>Your checks are unavailable right now.</Text>
          <Pressable accessibilityRole="button" style={styles.retry} onPress={() => { setItems('loading'); void load(); }}>
            <Text style={styles.retryText}>Retry</Text>
          </Pressable>
        </View>
      )}
      {Array.isArray(items) && (
        <FlatList
          data={items}
          keyExtractor={i => i.cycleId}
          ListEmptyComponent={<Text style={styles.lead}>No checks due today.</Text>}
          ListFooterComponent={<MyRequests requests={requests} />}
          renderItem={({ item }) => (
            // W5b (PLT-53-R8-AC4): the row opens the report (recorded and submitted offline too)
            <Pressable style={styles.row} testID="ww-preuse-row" accessibilityRole="button"
              onPress={() => router.push(`/preuse/${encodeURIComponent(item.cycleId)}`)}>
              <Text style={styles.rowTitle}>{item.pmName ?? item.pmNumber ?? 'Pre-use check'}</Text>
              <Text style={styles.caption}>{item.assetLabel ?? ''}{item.status ? ` - ${PreuseStatusWords[item.status] ?? item.status}` : ''}</Text>
            </Pressable>
          )}
        />
      )}
    </View>
  );
}

/** W6-G (PLT-53-R8-AC1): her requests - only her own (mine=1), in the same rows as her checks, under her checks. */
function MyRequests({ requests }: { requests: MyRequest[] | 'loading' | 'unavailable' }) {
  return (
    <View>
      <Text style={styles.section} accessibilityRole="header">Requests</Text>
      {requests === 'loading' && <Text style={styles.lead}>Loading your requests...</Text>}
      {requests === 'unavailable' && <Text style={styles.lead}>Your requests are unavailable right now.</Text>}
      {Array.isArray(requests) && requests.length === 0 && <Text style={styles.lead}>No requests from you.</Text>}
      {Array.isArray(requests) && requests.map(r => (
        <View key={r.id} style={styles.row} testID="ww-request-row">
          <Text style={styles.rowTitle}>{r.referenceCode ? `${r.referenceCode} - ` : ''}{r.description ?? 'Request'}</Text>
          {r.statusLabel !== undefined && <Text style={styles.caption}>{r.statusLabel}</Text>}
        </View>
      ))}
    </View>
  );
}

const MonthShort = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];

/** MOB-06-AC1: "Downloaded through 18 Nov, last updated 07:12" (the date day + short month; the time 24 h, device local). */
function downloadedThrough(through: string, lastUpdatedAt: string): string | null {
  const [, m, d] = through.split('-').map(Number);
  const at = new Date(lastUpdatedAt);
  if (!Number.isInteger(m) || m < 1 || m > 12 || !Number.isInteger(d) || Number.isNaN(at.getTime())) return null;
  const p = (n: number) => String(n).padStart(2, '0');
  return `Downloaded through ${d} ${MonthShort[m - 1]}, last updated ${p(at.getHours())}:${p(at.getMinutes())}`;
}

/**
 * W4b / W6-G (WOM-36-AC1, K8-107 (3) - the AC's wording governs): SCHEDULED TIME first (an order without a scheduled start
 * after the scheduled ones), then the earliest due (undated after dated), then by number (a stable, readable order).
 */
function byDue(a: MyDayItem, b: MyDayItem): number {
  const sa = scheduledMs(a.scheduledStart);
  const sb = scheduledMs(b.scheduledStart);
  if (sa !== sb) return sa < sb ? -1 : 1;
  const da = a.dueLocalDate ?? '\uffff';
  const db = b.dueLocalDate ?? '\uffff';
  if (da !== db) return da < db ? -1 : 1;
  return (a.number ?? '').localeCompare(b.number ?? '');
}

function scheduledMs(at: string | null | undefined): number {
  const ms = typeof at === 'string' ? Date.parse(at) : Number.NaN;
  return Number.isNaN(ms) ? Number.POSITIVE_INFINITY : ms;
}

export default function MyDayRoute() {
  return badgeSession() ? <OperatorDay /> : <MyDay />;
}

function MyDay() {
  const [items, setItems] = useState<MyDayItem[] | 'unavailable' | 'loading'>('loading');
  const [failure, setFailure] = useState<'offline' | 'refused' | null>(null);
  const [asOf, setAsOf] = useState<string | null>(null);
  const [horizon, setHorizon] = useState<string | null>(null);
  const [refreshing, setRefreshing] = useState(false);
  const [sync, setSync] = useState<SyncState>({ kind: 'synced' });
  // K8-127 (MR8-11-AC5): the person's local store failed its integrity check - the server's list may still load, but the
  // strip never reads "All synced" over a damaged store: the AC's words show instead (the file is kept, never wiped)
  const [damaged, setDamaged] = useState(false);
  // W6-I (K8-116 (2), MOB-21-AC4): entries handed to the quarantine after the session was refused are named here, and the
  // strip re-reads the queue then (never a stale "All sent" while entries are held)
  const held = useHeldForReview(() => {
    try {
      // eslint-disable-next-line @typescript-eslint/no-require-imports
      const { syncWorldAsync } = require('../sync/runtime') as typeof import('../sync/runtime');
      void syncWorldAsync().then(w => w.engine.state()).then(setSync).catch(() => undefined);
    } catch {
      // no runtime: the strip keeps what the last load said
    }
  });
  // W6-G (MOB-01-AC3, scr-mob-myday Offline): the screen says in words that it is offline and showing the download
  const [offline, setOffline] = useState(false);
  const answered = useRef(false); // the last load was the server's answer (the strip then follows the engine)

  const load = useCallback(async () => {
    const res = await client().get<MyDayView>('/api/v1/scheduling/my-day');
    answered.current = res.kind === 'ok';
    setOffline(res.kind === 'network');
    if (res.kind === 'ok') {
      setItems(res.body?.items ?? []);
      setFailure(null);
      setAsOf(new Date().toLocaleTimeString());
      setHorizon(null);
      // W4b (K8-98 2): an instant - the strip says its age in words ("All synced, just now"), never a clock time
      setSync({ kind: 'synced', at: new Date().toISOString() });
    } else if (res.kind === 'network') {
      // R2 (MOB-06-AC1): offline, the DOWNLOADED horizon renders with its "as of"; an empty cache stays honest
      const cached = await offlineItemsAsync();
      if (cached !== null && cached.items.length > 0) {
        setItems(cached.items);
        setFailure(null);
        // K8-83 MOB-06-AC1: how far the download reaches and how old it is, from the download state
        setHorizon(cached.horizon);
        setAsOf(cached.horizon !== null ? null : cached.asOf !== null ? `${cached.asOf} (downloaded)` : 'downloaded earlier');
        // W4b (WOM-36-AC1, K8-98 1): with nothing waiting the indicator reads "All sent"
        setSync(cached.waiting > 0 ? { kind: 'waiting', count: cached.waiting, offline: true } : { kind: 'synced' });
        return;
      }

      setItems('unavailable');
      setFailure('offline');
      setSync({ kind: 'waiting', count: cached?.waiting ?? 0, offline: true });
    } else {
      // review fix 2 (verify_f3f6ad0 #5): an ended session goes to sign-in; the refresh already refused, so the
      // bearer is gone and a Retry button would only loop
      if (res.status === 401 && !hasAccess()) {
        router.replace('/sign-in');
        return;
      }

      // review fix R1b-8 + fix 2 #5 + fix 3 (74739ad #8): a server refusal is NOT offline, never wears a fabricated
      // count, and a 5xx/429 (the server did not ANSWER) is told apart from a 4xx refusal - the honesty rule
      setItems('unavailable');
      setFailure('refused');
      setSync(res.status >= 500 || res.status === 429 ? { kind: 'no_answer' } : { kind: 'refused' });
    }
  }, []);

  useEffect(() => { void load(); }, [load]);

  // W6-G (MOB-01-AC3): the connection going away (or coming back) while My day is open is followed at once - offline the
  // screen says "Offline" and shows the download; back online it loads from the server again
  useEffect(() => {
    let unwatch: (() => void) | undefined;
    try {
      // eslint-disable-next-line @typescript-eslint/no-require-imports
      const rt = require('../sync/runtime') as Partial<typeof import('../sync/runtime')>;
      if (typeof rt.watchNetwork === 'function') unwatch = rt.watchNetwork(() => { void load(); });
      if (typeof rt.networkOnline === 'function' && !rt.networkOnline()) setOffline(true);
    } catch {
      // no runtime (older suites): the load's own answer decides
    }
    return () => unwatch?.();
  }, [load]);

  // W4a (the K8-90 pattern, checked for My day): the strip re-reads the queue after EVERY sync pass, whatever started it
  // (the engine's tick, a reconnect, another screen's "Sync now") - never the state of the moment the screen opened
  useEffect(() => {
    let unsubscribe: (() => void) | undefined;
    let gone = false;
    void (async () => {
      try {
        // eslint-disable-next-line @typescript-eslint/no-require-imports
        const rt = require('../sync/runtime') as typeof import('../sync/runtime');
        const { engine } = await rt.syncWorldAsync().catch((e: unknown) => {
          // K8-127: the damaged world stays failed for this app run (runtime.ts worldFor) - say so, keep the file
          if (!gone && typeof rt.StoreDamagedError === 'function' && e instanceof rt.StoreDamagedError) setDamaged(true);
          throw e;
        });
        if (gone || typeof engine?.onPass !== 'function') return;
        unsubscribe = engine.onPass(() => {
          if (gone || !answered.current) return;
          void engine.state().then(next => { if (!gone && answered.current) setSync(next); }).catch(() => undefined);
        });
      } catch {
        // no store yet: the strip keeps what the last load said
      }
    })();
    return () => { gone = true; unsubscribe?.(); };
  }, []);

  /** R2 (MOB-06): the cached work orders and the real waiting count from the local store; null when no store opens. */
  async function offlineItemsAsync(): Promise<{ items: MyDayItem[]; asOf: string | null; horizon: string | null; waiting: number } | null> {
    try {
      // lazy require: the runtime (store + queue) only loads when the offline path actually renders
      // eslint-disable-next-line @typescript-eslint/no-require-imports
      const { syncWorldAsync } = require('../sync/runtime') as typeof import('../sync/runtime');
      const { store, queue } = await syncWorldAsync();
      const rows = await store.list('work_order');
      const items = rows.map(r => {
        const v = r.value as { id?: string; number?: string; title?: string; status?: string; dueLocalDate?: string; scheduledStart?: string | null };
        // W6-G: the scheduled start when the download carries one (SyncRecordRow has none today - a backend need, reported)
        return { id: r.id, number: v.number, title: v.title, status: v.status, dueLocalDate: v.dueLocalDate, scheduledStart: v.scheduledStart };
      }).sort(byDue); // W4b (WOM-36-AC1): scheduled (due) order, never the store's key order
      const waiting = (await queue.all()).filter(op => op.state !== 'applied' && op.state !== 'withdrawn').length;
      const newest = rows.map(r => r.updatedAt).sort().at(-1) ?? null;
      // the download state is optional: a missing record (or no record read at all) keeps the plain "as of" line
      const state = (typeof store.get === 'function' ? await store.get('download_state', 'horizon').catch(() => undefined) : undefined)?.value as { through?: unknown; lastUpdatedAt?: unknown } | undefined;
      const horizon = typeof state?.through === 'string' && typeof state.lastUpdatedAt === 'string'
        ? downloadedThrough(state.through, state.lastUpdatedAt) : null;
      return { items, asOf: newest, horizon, waiting };
    } catch {
      return null; // no local store (first run before any download): the honest unavailable state stands
    }
  }

  return (
    <View style={styles.page}>
      {/* W2 (K8-89): the mockup's mm-sync strip - this screen's own state in words, "Details"/"Review" -> Sync */}
      <SyncStrip state={damaged ? { kind: 'damaged' } : sync} />
      {damaged && (
        <View style={styles.notice} testID="ww-myday-damaged" accessibilityRole="alert">
          <Text style={styles.noticeTitle}>Local data damaged: contact your administrator</Text>
          <Text style={styles.caption}>Your entries are kept on this device. Nothing is sent until it is fixed.</Text>
        </View>
      )}
      {held !== null && <View style={styles.heldWrap}><HeldBanner words={held} testID="ww-myday-held" /></View>}
      {offline && (
        <View style={styles.notice} testID="ww-offline-notice" accessibilityRole="alert">
          <Text style={styles.noticeTitle}>Offline</Text>
          {Array.isArray(items) && <Text style={styles.caption}>Showing what was downloaded. New changes by the office will appear when you connect.</Text>}
        </View>
      )}
      {horizon !== null && <Text style={styles.asOf}>{horizon}</Text>}
      {asOf && <Text style={styles.asOf}>as of {asOf}</Text>}
      {items === 'loading' && <Text style={styles.lead}>Loading your day...</Text>}
      {items === 'unavailable' && (
        <View style={styles.empty}>
          <Text style={styles.lead}>Your list is unavailable right now.</Text>
          {failure === 'offline'
            ? <Text style={styles.caption}>No connection to the server, and nothing is downloaded yet. Pull to retry.</Text>
            : <Text style={styles.caption}>The server could not answer the request. Try again; if it keeps happening, tell your administrator.</Text>}
          <Pressable accessibilityRole="button" style={styles.retry} onPress={() => { setItems('loading'); void load(); }}>
            <Text style={styles.retryText}>Retry</Text>
          </Pressable>
        </View>
      )}
      {Array.isArray(items) && (
        <FlatList
          data={items}
          keyExtractor={i => i.id}
          refreshControl={<RefreshControl refreshing={refreshing} onRefresh={async () => { setRefreshing(true); await load(); setRefreshing(false); }} />}
          ListEmptyComponent={<Text style={styles.lead}>Nothing assigned for today.</Text>}
          renderItem={({ item }) => (
            // W2 (K8-89, mockup mm-card--tap): a row is a button that opens the work order detail
            <Pressable style={styles.row} testID="ww-myday-row" accessibilityRole="button"
              onPress={() => router.push(`/wo/${item.id}`)}>
              <Text style={styles.rowTitle}>{item.number ? `${item.number} - ` : ''}{item.title ?? 'Work order'}</Text>
              {item.status && <Text style={styles.caption}>{item.status}{item.dueLocalDate ? ` - due ${item.dueLocalDate}` : ''}</Text>}
            </Pressable>
          )}
        />
      )}
    </View>
  );
}

const styles = StyleSheet.create({
  heldWrap: { padding: Size.s4, paddingBottom: 0 },
  page: { flex: 1, backgroundColor: Color.page },
  asOf: { fontSize: Font.caption, color: Color.muted, paddingHorizontal: Size.s4, paddingTop: Size.s2 },
  lead: { fontSize: Font.body, color: Color.ink, padding: Size.s4 },
  notice: { margin: Size.s4, marginBottom: 0, padding: Size.s3, gap: Size.s1, borderRadius: Size.radius, backgroundColor: Color.chipInfoBg, borderWidth: 1, borderColor: Color.border },
  noticeTitle: { fontSize: Font.body, color: Color.ink, fontWeight: '600' },
  section: { fontSize: Font.body, color: Color.ink, fontWeight: '600', paddingHorizontal: Size.s4, paddingTop: Size.s4 },
  caption: { fontSize: Font.caption, color: Color.mid },
  empty: { padding: Size.s4, gap: Size.s2 },
  retry: {
    minHeight: Size.target, borderRadius: Size.radius, backgroundColor: Color.primaryBg, borderWidth: 1,
    borderColor: Color.primaryBorder, alignItems: 'center', justifyContent: 'center', alignSelf: 'flex-start',
    paddingHorizontal: Size.s5,
  },
  retryText: { fontSize: Font.critical, color: Color.primaryFg, fontWeight: '600' },
  row: {
    minHeight: Size.target, justifyContent: 'center', paddingHorizontal: Size.s4, paddingVertical: Size.s2,
    borderBottomWidth: 1, borderBottomColor: Color.border, backgroundColor: Color.surface,
  },
  rowTitle: { fontSize: Font.body, color: Color.ink },
});
