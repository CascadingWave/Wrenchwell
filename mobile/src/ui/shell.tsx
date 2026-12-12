// Run 8 WIRING ROUND W2 (K8-85 item 1, K8-89): the global mobile shell from the mockups (design/ui-spec scr-mob-*,
// patterns-applied section 14). Labels are copied exactly:
//   - mm-head: "Back" (<a class="mm-back" aria-label="Back">) on a pushed screen, and the screen's h1
//   - mm-sync: the persistent text-labelled sync strip with "Details" (or "Review" when something needs attention) -> Sync
//   - mm-tabs: <nav aria-label="Main"> "My day", "Scan", "New", "Sync", "Settings"
// K8-89: Back is a normal one-screen-at-a-time stack; My day is the root and has NO back link.
import { router } from 'expo-router';
import { useEffect, useState } from 'react';
import { Pressable, StyleSheet, Text, View } from 'react-native';
import { useSafeAreaInsets } from 'react-native-safe-area-context';
import { stateLabel, type SyncState } from './StateLine';
import { Color, Font, Size } from './tokens';

/** The header back control (testID ww-back, accessible name exactly "Back"). */
export function BackButton({ onPress }: { onPress?: () => void }) {
  return (
    <Pressable
      testID="ww-back"
      accessibilityRole="link"
      accessibilityLabel="Back"
      style={styles.back}
      onPress={onPress ?? goBack}
    >
      <Text style={styles.backText}>{'← Back'}</Text>
    </Pressable>
  );
}

function goBack(): void {
  if (router.canGoBack()) router.back();
  else router.replace('/my-day');
}

/** "Review" when something waits for a decision (scr-mob-sync Needs attention), else "Details". */
export function stripAction(state: SyncState | null): 'Details' | 'Review' {
  return state !== null && (state.kind === 'attention' || state.kind === 'held' || state.kind === 'update_required' || state.kind === 'damaged') ? 'Review' : 'Details';
}

/** The sync strip (mockup <div class="mm-sync" role="status">): the state in words plus a link to Sync. */
export function SyncStrip({ state }: { state: SyncState | null }) {
  // W4b (K8-98 2): "All synced, just now" ages to "<n> min ago" while the screen stays open
  const [, setClock] = useState(0);
  const aging = state?.kind === 'synced' && state.at !== undefined;
  useEffect(() => {
    if (!aging) return undefined;
    const timer = setInterval(() => setClock(c => c + 1), 30_000);
    return () => clearInterval(timer);
  }, [aging]);
  const tone = state === null ? styles.ok
    : state.kind === 'attention' || state.kind === 'held' || state.kind === 'update_required' || state.kind === 'refused' || state.kind === 'no_answer' || state.kind === 'damaged' ? styles.warn
      : state.kind === 'waiting' ? styles.info
        : styles.ok;
  const action = stripAction(state);
  return (
    <View testID="ww-sync-strip" style={[styles.strip, tone]}>
      <Text style={styles.stripText} accessibilityLiveRegion="polite">{state === null ? 'Checking sync' : stateLabel(state)}</Text>
      <Pressable accessibilityRole="link" accessibilityLabel={action} style={styles.stripLink} onPress={() => router.push('/sync')}>
        <Text style={styles.stripLinkText}>{action}</Text>
      </Pressable>
    </View>
  );
}

/** The strip for screens that do not compute their own state: the running sync engine's state, re-read after every
 *  sync pass (W4a, the K8-90 pattern) and every 5 s. */
export function EngineSyncStrip() {
  const [state, setState] = useState<SyncState | null>(null);
  useEffect(() => {
    let alive = true;
    const tick = async () => {
      // lazy require: the runtime (store + queue) only loads where a signed-in screen shows the strip
      // verify_57b6692 F6: a module that fails to load keeps the silent "Checking sync" fallback, never an unhandled rejection
      let rt: typeof import('../sync/runtime');
      try {
        // eslint-disable-next-line @typescript-eslint/no-require-imports
        rt = require('../sync/runtime') as typeof import('../sync/runtime');
      } catch {
        return;
      }
      try {
        const { engine } = await rt.syncWorldAsync();
        const next = await engine.state();
        if (alive) setState(next);
      } catch (e) {
        // K8-127 (MR8-11-AC5): a damaged store says so in words; no store yet keeps "Checking sync" - never a fabricated "All sent"
        if (alive && typeof rt.StoreDamagedError === 'function' && e instanceof rt.StoreDamagedError) setState({ kind: 'damaged' });
      }
    };
    void tick();
    const timer = setInterval(() => void tick(), 5_000);
    // W4a (the K8-90 pattern, checked for the shell strip): re-read after EVERY sync pass, not only on the 5 s poll
    let unsubscribe: (() => void) | undefined;
    void (async () => {
      try {
        // eslint-disable-next-line @typescript-eslint/no-require-imports
        const { syncWorldAsync } = require('../sync/runtime') as typeof import('../sync/runtime');
        const { engine } = await syncWorldAsync();
        if (alive && typeof engine?.onPass === 'function') unsubscribe = engine.onPass(() => { if (alive) void tick(); });
      } catch {
        // no store yet: the poll keeps trying
      }
    })();
    return () => { alive = false; clearInterval(timer); unsubscribe?.(); };
  }, []);
  return <SyncStrip state={state} />;
}

/** Routes whose screen draws the strip itself (My day, Sync) or that are not signed in yet (no strip in the mockups). */
const NoHeaderStrip = new Set(['my-day', 'sync/index', 'sign-in', 'sign-in/mfa', 'pin-setup', 'workstation', '+not-found']);

/** Props the Stack hands a custom header (native-stack `header` option). */
export type HeaderProps = {
  route: { name: string };
  options: { title?: string };
  back?: unknown;
};

/** The mm-head + mm-sync of every stack screen: Back (when there is a screen behind, never on My day), the h1, the strip. */
export function AppHeader({ route, options, back }: HeaderProps) {
  const insets = useSafeAreaInsets();
  const showBack = back !== undefined && back !== null && route.name !== 'my-day';
  return (
    <View style={[styles.header, { paddingTop: insets.top }]}>
      <View style={styles.head}>
        {showBack ? <BackButton /> : <View style={styles.spacer} />}
        <Text style={styles.title} accessibilityRole="header" aria-level={1} numberOfLines={1}>{options.title ?? route.name}</Text>
      </View>
      {!NoHeaderStrip.has(route.name) && <EngineSyncStrip />}
    </View>
  );
}

export type TabLabel = 'My day' | 'Scan' | 'New' | 'Sync' | 'Settings';

/** The five tabs in mockup order, with their mockup glyphs (decorative) and built routes. */
export const Tabs: Array<{ label: TabLabel; href: string; glyph: string }> = [
  { label: 'My day', href: '/my-day', glyph: '☰' },
  { label: 'Scan', href: '/scan', glyph: '▣' },
  { label: 'New', href: '/request-new', glyph: '+' },
  { label: 'Sync', href: '/sync', glyph: '↻' },
  { label: 'Settings', href: '/settings', glyph: '⚙' },
];

/** The routes that show the tab bar (the mockups with <nav class="mm-tabs">). */
// W5b (K8-102 (3)): the request photos' Upload queue under the Sync tab (sync/uploads) keeps the tab bar
export const TabRoutes = new Set(['/my-day', '/scan', '/request-new', '/sync', '/settings', '/notifications', '/wo', '/sync/uploads']);

/**
 * W5b: the tab bar is shown on the tab routes above and on the operator's pre-use report (/preuse/<cycleId>; no mockup
 * exists for it, K8-102 (2) - it keeps the operator's tabs so Sync is one tap away after an offline submit).
 */
export function showsTabBar(pathname: string | null): boolean {
  return pathname !== null && (TabRoutes.has(pathname) || pathname.startsWith('/preuse/'));
}

/**
 * A tab press. My day is the root: it pops back to it. Another tab is pushed over My day; from any other screen it pops
 * back to that tab if it is already in the stack, otherwise it takes the current screen's place (the stack never grows
 * one screen per tab tap).
 */
export function goToTab(href: string, current: string | null): void {
  if (current === href) return;
  if (href === '/my-day' || current !== '/my-day') router.dismissTo(href as never);
  else router.push(href as never);
}

/** The bottom tab bar (testID ww-tabbar; mockup <nav class="mm-tabs" aria-label="Main">). */
export function TabBar({ current }: { current: string | null }) {
  let bottom = 0;
  try { bottom = useSafeAreaInsets().bottom; } catch { /* no provider (unit render): no inset */ }
  return (
    <View testID="ww-tabbar" role="navigation" aria-label="Main" style={[styles.tabs, { paddingBottom: bottom }]}>
      {Tabs.map(t => {
        const selected = current === t.href;
        return (
          <Pressable
            key={t.label}
            accessibilityRole="link"
            accessibilityLabel={t.label}
            accessibilityState={{ selected }}
            aria-current={selected ? 'page' : undefined}
            style={styles.tab}
            onPress={() => goToTab(t.href, current)}
          >
            <Text style={styles.tabGlyph} aria-hidden importantForAccessibility="no">{t.glyph}</Text>
            <Text style={[styles.tabLabel, selected && styles.tabLabelOn]}>{t.label}</Text>
          </Pressable>
        );
      })}
    </View>
  );
}

const styles = StyleSheet.create({
  header: { backgroundColor: Color.tint, borderBottomWidth: 1, borderBottomColor: Color.border },
  head: { minHeight: 56, flexDirection: 'row', alignItems: 'center', gap: Size.s2, paddingHorizontal: Size.s2 },
  spacer: { width: Size.s2 },
  back: { minHeight: Size.target, minWidth: Size.target, justifyContent: 'center', paddingHorizontal: Size.s2 },
  backText: { fontSize: Font.body, color: Color.brandDark, fontWeight: '600' },
  title: { flex: 1, fontSize: Font.heading, color: Color.brandDark, fontWeight: '600' },
  strip: {
    minHeight: Size.target, flexDirection: 'row', alignItems: 'center', justifyContent: 'space-between', gap: Size.s2,
    paddingLeft: Size.s4, borderTopWidth: 1, borderTopColor: Color.border,
  },
  ok: { backgroundColor: Color.chipSuccessBg },
  info: { backgroundColor: Color.chipInfoBg },
  warn: { backgroundColor: Color.chipWarningBg },
  stripText: { flex: 1, fontSize: Font.body, color: Color.ink },
  stripLink: { minHeight: Size.target, minWidth: Size.target, justifyContent: 'center', paddingHorizontal: Size.s4 },
  stripLinkText: { fontSize: Font.body, color: Color.brandDark, fontWeight: '600', textDecorationLine: 'underline' },
  tabs: { flexDirection: 'row', backgroundColor: Color.surface, borderTopWidth: 1, borderTopColor: Color.border },
  tab: { flex: 1, minHeight: 56, alignItems: 'center', justifyContent: 'center', gap: 2 },
  tabGlyph: { fontSize: Font.body, color: Color.mid },
  tabLabel: { fontSize: Font.caption, color: Color.mid },
  tabLabelOn: { color: Color.brandDark, fontWeight: '600' },
});
