// Run 8 R4b scr-mob-device (MOB-23, MOB-20, D32): this install - name (defaulting to the model), state, app version,
// last sync and the REAL unsynced count from the queue. "Remove data from this phone" is offered ONLY after a
// confirmed empty queue and says why otherwise. The device never offers a mode switch (K8-57 1: administrator-set).
import { router } from 'expo-router';
import { useCallback, useEffect, useState } from 'react';
import { Alert, Pressable, ScrollView, StyleSheet, Text, View } from 'react-native';
import { hasAccess, signOutAsync } from '../../auth/session';
import { deviceFacts, unsyncedCount } from '../../device/report';
import { syncWorldAsync } from '../../sync/runtime';
import { wipeUserFilesAsync } from '../../sync/files';
import { workstation } from '../../workstation';
import { stateLabel, type SyncState } from '../../ui/StateLine';
import { Color, Font, Size } from '../../ui/tokens';

function waitingReason(n: number): string {
  return n === 1
    ? 'Send your 1 waiting entry first. Removing data would lose it.'
    : `Send your ${n} waiting entries first. Removing data would lose them.`;
}

export default function ThisDevice() {
  const facts = deviceFacts();
  const [unsynced, setUnsynced] = useState<number | null>(null);
  const [sync, setSync] = useState<SyncState | null>(null);
  const [message, setMessage] = useState<string | null>(null);

  const load = useCallback(async () => {
    try {
      const world = await syncWorldAsync();
      setUnsynced(unsyncedCount(await world.queue.all()));
      setSync(await world.engine.state());
    } catch {
      setUnsynced(null); // no local store: the count is unknown, never shown as 0
    }
  }, []);

  useEffect(() => { void load(); }, [load]);

  const canRemove = unsynced === 0; // D32: only after a CONFIRMED empty queue

  async function removeAsync() {
    const world = await syncWorldAsync();
    const n = unsyncedCount(await world.queue.all());
    if (n > 0) { setUnsynced(n); return; } // re-checked at the moment of removal: nothing waiting is ever lost
    await world.store.wipe();
    let userId: string | null = null;
    try { userId = workstation().current()?.userId ?? null; } catch { /* a personal device */ }
    await wipeUserFilesAsync(userId); // K8-83: this store's downloaded files go with it
    await signOutAsync().catch(() => undefined);
    setMessage('The data on this phone was removed.');
    router.replace('/sign-in');
  }

  function confirmRemove() {
    if (!canRemove) return;
    Alert.alert('Remove data from this phone?', 'Downloaded work and sent entries are removed from this phone. Nothing on the server changes.', [
      { text: 'Cancel', style: 'cancel' },
      { text: 'Remove data', style: 'destructive', onPress: () => void removeAsync() },
    ]);
  }

  return (
    <ScrollView style={styles.page} contentContainerStyle={styles.content}>
      <View style={styles.card}>
        <Row label="Name" value={facts.deviceName ?? 'This phone'} />
        <Row label="State" value={hasAccess() ? 'Active' : 'Signed out'} />
        <Row label="App" value={facts.appVersion} />
        {sync !== null && <Row label="Last sync" value={stateLabel(sync)} />}
        <Row label="Unsynced" value={unsynced === null ? 'Unknown' : String(unsynced)} />
      </View>
      <Pressable
        testID="ww-device-remove"
        accessibilityRole="button"
        accessibilityLabel="Remove data from this phone"
        accessibilityState={{ disabled: !canRemove }}
        disabled={!canRemove}
        style={[styles.remove, !canRemove && styles.removeDisabled]}
        onPress={confirmRemove}
      >
        <Text style={[styles.removeText, !canRemove && styles.removeTextDisabled]}>Remove data from this phone</Text>
      </Pressable>
      {unsynced !== null && unsynced > 0 && <Text style={styles.reason}>{waitingReason(unsynced)}</Text>}
      {message !== null && <Text style={styles.reason} accessibilityRole="alert">{message}</Text>}
    </ScrollView>
  );
}

function Row({ label, value }: { label: string; value: string }) {
  return (
    <View style={styles.row}>
      <Text style={styles.label}>{label}</Text>
      <Text style={styles.value}>{value}</Text>
    </View>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page },
  content: { padding: Size.s4, gap: Size.s4 },
  card: { backgroundColor: Color.surface, borderRadius: Size.radius, borderWidth: 1, borderColor: Color.border },
  row: {
    minHeight: Size.target, flexDirection: 'row', alignItems: 'center', justifyContent: 'space-between',
    paddingHorizontal: Size.s4, paddingVertical: Size.s2, borderBottomWidth: 1, borderBottomColor: Color.border,
  },
  label: { fontSize: Font.body, color: Color.mid },
  value: { fontSize: Font.body, color: Color.ink },
  remove: {
    minHeight: Size.target, borderRadius: Size.radius, borderWidth: 1, borderColor: Color.danger, backgroundColor: Color.surface,
    alignItems: 'center', justifyContent: 'center', paddingHorizontal: Size.s5,
  },
  removeDisabled: { borderColor: Color.controlBorder, backgroundColor: Color.tint },
  removeText: { fontSize: Font.body, color: Color.danger, fontWeight: '600' },
  removeTextDisabled: { color: Color.mid },
  reason: { fontSize: Font.body, color: Color.ink },
});
