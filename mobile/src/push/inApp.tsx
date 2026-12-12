// Run 8 W6-I (K8-116 (6), MOB-14-AC4): the in-app notice. With the organization's provider "fake" (dev/test: no OS push
// token, no push host) a notification the server raises for this person - an assignment made by the office - shows as an
// in-app notice while the app is open, with no tap: the app reads its own inbox (GET /api/v1/notifications, the licensee
// server only) and shows each NEW unread notice once. Tapping it opens the notification by id (the router's rule, R8-48).
// Real providers deliver through the OS (the foreground handler); this reader runs for "fake" only.
import { router } from 'expo-router';
import { useEffect, useRef, useState } from 'react';
import { Pressable, StyleSheet, Text } from 'react-native';
import * as session from '../auth/session';
import { log } from '../diag/log';
import { Color, Font, Size } from '../ui/tokens';

type InboxItem = { id?: unknown; typeName?: unknown; subject?: unknown; createdAt?: unknown; readAt?: unknown };

const PollMs = 8_000;
const ShowMs = 20_000;
const SlackMs = 5_000; // a notice raised in the seconds around the sign-in still counts as new

/** The new unread notices since `sinceMs` that were not shown yet (oldest first). Exported for tests. */
export function newNotices(items: InboxItem[], sinceMs: number, shown: ReadonlySet<string>): { id: string; text: string }[] {
  const out: { id: string; text: string; at: number }[] = [];
  for (const i of items) {
    if (typeof i?.id !== 'string' || shown.has(i.id) || (i.readAt !== null && i.readAt !== undefined)) continue;
    const at = typeof i.createdAt === 'string' ? Date.parse(i.createdAt) : Number.NaN;
    if (Number.isNaN(at) || at < sinceMs - SlackMs) continue;
    const type = typeof i.typeName === 'string' && i.typeName.length > 0 ? i.typeName : 'Notice';
    const subject = typeof i.subject === 'string' ? i.subject : '';
    out.push({ id: i.id, text: subject.length > 0 ? `${type}: ${subject}` : type, at });
  }
  return out.sort((a, b) => a.at - b.at).map(({ id, text }) => ({ id, text }));
}

export function InAppNotice() {
  const [notice, setNotice] = useState<{ id: string; text: string } | null>(null);
  // armed by a sign-in in this app run (the fake provider is dev/test only: a web load always signs in)
  const state = useRef<{ armed: boolean; provider: string | null | undefined; since: number; shown: Set<string>; busy: boolean }>(
    { armed: false, provider: undefined, since: Date.now(), shown: new Set(), busy: false });

  useEffect(() => {
    const s = session as Partial<typeof session>;
    let gone = false;
    let hide: ReturnType<typeof setTimeout> | undefined;
    const offStarted = typeof s.onSessionStarted === 'function'
      ? s.onSessionStarted(() => {
        state.current = { armed: true, provider: undefined, since: Date.now(), shown: new Set(), busy: false };
        void tickAsync();
      })
      : undefined;

    async function tickAsync(): Promise<void> {
      const st = state.current;
      if (!st.armed || st.busy || typeof s.hasAccess !== 'function' || !s.hasAccess() || typeof s.client !== 'function') return;
      st.busy = true;
      try {
        if (st.provider === undefined) {
          const config = await s.client().get<{ pushProvider?: unknown }>('/api/v1/mobile/config');
          if (config.kind !== 'ok') return;
          st.provider = typeof config.body?.pushProvider === 'string' ? config.body.pushProvider : null;
        }
        if (st.provider !== 'fake') return;
        const res = await s.client().get<{ items?: InboxItem[] }>('/api/v1/notifications?page=1&pageSize=10');
        if (res.kind !== 'ok' || !Array.isArray(res.body?.items)) return;
        const fresh = newNotices(res.body.items, st.since, st.shown);
        if (fresh.length === 0 || gone) return;
        for (const f of fresh) st.shown.add(f.id);
        const latest = fresh[fresh.length - 1];
        setNotice(latest);
        log('push.in_app_notice');
        if (hide !== undefined) clearTimeout(hide);
        hide = setTimeout(() => { if (!gone) setNotice(null); }, ShowMs);
      } catch {
        // never load-bearing: the Notifications list still holds every notice
      } finally {
        st.busy = false;
      }
    }

    const timer = setInterval(() => void tickAsync(), PollMs);
    void tickAsync();
    return () => { gone = true; clearInterval(timer); if (hide !== undefined) clearTimeout(hide); offStarted?.(); };
  }, []);

  if (notice === null) return null;
  return (
    <Pressable
      testID="ww-in-app-notice"
      accessibilityRole="button"
      accessibilityLiveRegion="polite"
      style={styles.notice}
      onPress={() => { setNotice(null); router.push({ pathname: '/notifications/[id]', params: { id: notice.id } } as never); }}
    >
      <Text style={styles.text}>{notice.text}</Text>
    </Pressable>
  );
}

const styles = StyleSheet.create({
  notice: {
    position: 'absolute', top: Size.s4, left: Size.s4, right: Size.s4, minHeight: Size.target, justifyContent: 'center',
    padding: Size.s3, borderRadius: Size.radius, backgroundColor: Color.surface, borderWidth: 1, borderColor: Color.primaryBorder,
  },
  text: { fontSize: Font.body, color: Color.ink, fontWeight: '600' },
});
