// Run 8 R4b scr-mob-settings (MOB-14, MOB-22, MOB-23): personal and device settings. Organization values are shown
// read-only; the device MODE is the administrator's (GET /mobile/config `mode`, K8-57 1) and is never switched here.
// In workstation mode the idle time is the server's and "Switch user" opens the user picker.
import { router } from 'expo-router';
import { useEffect, useState } from 'react';
import { ScrollView, StyleSheet, Text, View } from 'react-native';
import { client, signOutAsync } from '../../auth/session';
import { Button, ListRow } from '../../ui/controls';
import { Color, Font, Size } from '../../ui/tokens';

// W2 (K8-89): the mockup's Offline card button "Download more work" opens Downloads (beside the kept R4b rows); a
// "Count sheets" row is shown only to a person holding inventory.count (MOB-05 needs a way in) and lists the count
// sheets on this device, each opening its sheet; "Sign out" ends on a fresh sign-in screen (the stack is reset).
type MobileConfig = { mode?: string; workstationIdleMinutes?: number };
type CountSheetRow = { id: string; code?: string; storeroom?: string };

/** The downloaded permissions (lookup auth_me) and count sheets; nothing when no store opens. */
async function countSheetsAsync(): Promise<{ mayCount: boolean; sheets: CountSheetRow[] }> {
  try {
    // eslint-disable-next-line @typescript-eslint/no-require-imports
    const { syncWorldAsync } = require('../../sync/runtime') as typeof import('../../sync/runtime');
    const { store } = await syncWorldAsync();
    const me = (await store.get('lookup', 'auth_me'))?.value as { permissions?: unknown } | undefined;
    const mayCount = Array.isArray(me?.permissions) && me.permissions.includes('inventory.count');
    if (!mayCount) return { mayCount: false, sheets: [] };
    const rows = await store.list('count');
    return {
      mayCount,
      sheets: rows.map(r => {
        const v = r.value as { code?: unknown; storeroom?: unknown };
        return { id: r.id, code: typeof v?.code === 'string' ? v.code : undefined, storeroom: typeof v?.storeroom === 'string' ? v.storeroom : undefined };
      }),
    };
  } catch {
    return { mayCount: false, sheets: [] };
  }
}

/** Sign-out lands on ONE fresh sign-in screen: the signed-in stack is dismissed first (older mocks have no dismissAll). */
function toSignIn(): void {
  const r = router as typeof router & { canDismiss?: () => boolean; dismissAll?: () => void };
  if (typeof r.canDismiss === 'function' && typeof r.dismissAll === 'function' && r.canDismiss()) r.dismissAll();
  router.replace('/sign-in');
}

export default function Settings() {
  const [config, setConfig] = useState<MobileConfig | null>(null);
  const [counting, setCounting] = useState<{ mayCount: boolean; sheets: CountSheetRow[] }>({ mayCount: false, sheets: [] });
  const [sheetsOpen, setSheetsOpen] = useState(false);

  useEffect(() => {
    let alive = true;
    void countSheetsAsync().then(c => { if (alive) setCounting(c); });
    return () => { alive = false; };
  }, []);

  useEffect(() => {
    void (async () => {
      const res = await client().get<MobileConfig>('/api/v1/mobile/config');
      if (res.kind === 'ok' && res.body !== null && typeof res.body === 'object') setConfig(res.body);
    })().catch(() => undefined);
  }, []);

  const workstationMode = config?.mode === 'workstation';

  return (
    <ScrollView style={styles.page} contentContainerStyle={styles.content}>
      <View style={styles.card}>
        <ListRow title="Notification settings" caption="Push for your jobs; emergencies always reach you" onPress={() => router.push('/settings/notifications')} />
        <ListRow title="Notifications" caption="Your notices" onPress={() => router.push('/notifications')} />
        <ListRow title="Downloads" caption="Download more work" onPress={() => router.push('/settings/download')} />
        <ListRow title="This device" caption="Name, app version, unsynced entries" onPress={() => router.push('/settings/device')} />
        <ListRow title="Privacy" caption="Location, camera and diagnostics" onPress={() => router.push('/settings/privacy')} />
        {counting.mayCount && (
          <ListRow title="Count sheets" caption={`${counting.sheets.length} on this device`} onPress={() => setSheetsOpen(!sheetsOpen)} />
        )}
        {counting.mayCount && sheetsOpen && counting.sheets.map(sheet => (
          <ListRow key={sheet.id} title={`Count ${sheet.code ?? ''}`.trim()} caption={sheet.storeroom}
            onPress={() => router.push(`/countsheet/${sheet.id}`)} />
        ))}
      </View>
      <Button title="Download more work" variant="secondary" onPress={() => router.push('/settings/download')} />
      {workstationMode && (
        <View style={styles.card}>
          <View style={styles.block}>
            <Text style={styles.title}>Workstation mode</Text>
            {typeof config?.workstationIdleMinutes === 'number' && (
              <Text style={styles.caption}>Signs out after {config.workstationIdleMinutes} min idle. Set by your administrator.</Text>
            )}
            <Text style={styles.caption}>Each signature asks for your own PIN.</Text>
          </View>
          <ListRow title="Switch user" onPress={() => router.push('/workstation')} />
        </View>
      )}
      <Button title="Sign out" variant="secondary" onPress={() => { void signOutAsync().then(toSignIn).catch(() => undefined); }} />
    </ScrollView>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page },
  content: { padding: Size.s4, gap: Size.s4 },
  card: { backgroundColor: Color.surface, borderRadius: Size.radius, borderWidth: 1, borderColor: Color.border },
  block: { padding: Size.s4, gap: Size.s1 },
  title: { fontSize: Font.body, color: Color.ink, fontWeight: '600' },
  caption: { fontSize: Font.caption, color: Color.mid },
});
