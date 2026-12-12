// Run 8 R4b scr-mob-push-prefs (MOB-14, WOM-33-R8, R8-46, K8-61 6/8, K8-62 7, K8-63 1/5): personal push preferences
// over the REAL server contract GET/PUT /api/v1/notifications/preferences (PreferencesView / SavePreferencesRequest).
// Push is offered for the FIVE WOM-33-R8 types only; emergency is always on and not switchable; the screen renders the
// SERVER's values (status change off by R8-46 - the mockup's tick yields); "push off" is the BOOLEAN pushEnabled,
// never the pushNote sentence - when off, no push switch is offered and the server's note is shown.
import { useCallback, useEffect, useRef, useState } from 'react';
import { ScrollView, StyleSheet, Switch, Text, View } from 'react-native';
import { client } from '../../auth/session';
import { setPushOptInAsync } from '../../push/registration';
import { Button } from '../../ui/controls';
import { Color, Font, Size } from '../../ui/tokens';

type PreferenceRow = { typeCode: string; typeName: string; emergency: boolean; inApp: boolean; email: boolean; push: boolean; defaultChannels?: string[] };
type PreferencesView = {
  types: PreferenceRow[];
  quietHours: { start: string | null; end: string | null; days: number[] };
  digest: string; timeZone: string; version: number; locked: boolean; pushNote: string; pushEnabled?: boolean;
};

/** WOM-33-R8 / K8-61(6): the only types push is offered for (PushContracts.cs PushTypes.Allowed). */
const PushTypes = [
  'work_order_assigned', 'work_order_status_changed', 'work_order_approval_needed', 'work_order_overdue', 'work_order_emergency',
] as const;

const Path = '/api/v1/notifications/preferences';

export default function PushPreferences() {
  const [view, setView] = useState<PreferencesView | 'loading' | 'unavailable'>('loading');
  const [push, setPush] = useState<Record<string, boolean>>({});
  const [message, setMessage] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);
  // W6-I (K8-116 (6)): the person's switches as of their last Save (or as loaded) - "switched on" is measured against it
  const intent = useRef<Record<string, boolean> | null>(null);

  const load = useCallback(async () => {
    const res = await client().get<PreferencesView>(Path);
    if (res.kind !== 'ok' || res.body === null || typeof res.body !== 'object' || !Array.isArray(res.body.types)) {
      setView('unavailable');
      return;
    }

    setView(res.body);
    setPush(Object.fromEntries(res.body.types.map(t => [t.typeCode, t.emergency ? true : t.push])));
    intent.current ??= Object.fromEntries(res.body.types.map(t => [t.typeCode, t.push === true]));
  }, []);

  useEffect(() => { void load(); }, [load]);

  if (view === 'loading') return <View style={styles.page}><Text style={styles.lead}>Loading your settings...</Text></View>;
  if (view === 'unavailable') {
    return (
      <View style={styles.page}>
        <Text style={styles.lead}>Your notification settings are unavailable right now.</Text>
        <Button title="Retry" variant="secondary" onPress={() => { setView('loading'); void load(); }} />
      </View>
    );
  }

  const pushOn = view.pushEnabled === true; // K8-62(7): the boolean governs, never the sentence
  const rows = view.types.filter(t => (PushTypes as readonly string[]).includes(t.typeCode));
  const quiet = view.quietHours?.start && view.quietHours?.end ? `${view.quietHours.start} to ${view.quietHours.end}` : null;

  async function saveAsync(current: PreferencesView) {
    if (saving) return;
    setSaving(true);
    setMessage(null);
    const body = {
      types: current.types.map(t => ({
        typeCode: t.typeCode,
        inApp: t.inApp, // WOM-33-R8-AC2: in-app and email are kept as they are
        email: t.email,
        // push only for the five types and only while the organization has push on; emergency is never turned off
        push: pushOn && (PushTypes as readonly string[]).includes(t.typeCode) ? (t.emergency ? true : push[t.typeCode] === true) : null,
      })),
      quietStart: current.quietHours?.start ?? null,
      quietEnd: current.quietHours?.end ?? null,
      quietDays: current.quietHours?.days ?? null,
      digest: current.digest,
      version: current.version,
    };
    // W6-I (K8-116 (6), MOB-14-AC1): the push token is registered only when the PERSON switches push on (a switch that was
    // off is on at Save) and unregistered when every switchable push type is off at Save; nothing at sign-in. The device's
    // registration is the person's opt-in on this phone - it does not wait on the preference answer below (the server
    // refuses push preferences while the organization has push off, and a later organization switch-on must find it)
    if (pushOn) {
      const switchable = current.types.filter(t => !t.emergency && (PushTypes as readonly string[]).includes(t.typeCode));
      const before = intent.current ?? Object.fromEntries(current.types.map(t => [t.typeCode, t.push === true]));
      const wasOn = switchable.some(t => before[t.typeCode] === true);
      const nowOn = switchable.some(t => push[t.typeCode] === true);
      const switchedOn = switchable.some(t => before[t.typeCode] !== true && push[t.typeCode] === true);
      intent.current = Object.fromEntries(current.types.map(t => [t.typeCode, push[t.typeCode] === true]));
      if (switchedOn) void setPushOptInAsync(true);
      else if (wasOn && !nowOn) void setPushOptInAsync(false);
    }
    const res = await client().put<PreferencesView>(Path, body);
    setSaving(false);
    if (res.kind === 'ok') {
      setMessage('Saved');
      if (res.body !== null && typeof res.body === 'object' && Array.isArray(res.body.types)) {
        setView(res.body);
        setPush(Object.fromEntries(res.body.types.map(t => [t.typeCode, t.emergency ? true : t.push])));
      }
    } else if (res.kind === 'problem' && res.status === 409) {
      setMessage('Your settings changed somewhere else. They were reloaded; make your change again.');
      void load();
    } else if (res.kind === 'network') {
      setMessage('Not saved. No connection to the server; try again when connected.');
    } else {
      setMessage('Not saved. The server refused the change.');
    }
  }

  return (
    <ScrollView style={styles.page} contentContainerStyle={styles.content}>
      {pushOn ? (
        <View style={styles.card}>
          {rows.map(t => (
            <View key={t.typeCode} style={styles.row}>
              <View style={styles.rowBody}>
                <Text style={styles.rowTitle}>{t.typeName}</Text>
                {t.emergency && <Text style={styles.caption}>Always on. Emergencies cannot be switched off.</Text>}
              </View>
              <Switch
                testID={`ww-push-toggle-${t.typeCode}`}
                accessibilityLabel={`Push for ${t.typeName}`}
                value={t.emergency ? true : push[t.typeCode] === true}
                disabled={t.emergency || view.locked || saving}
                onValueChange={next => { if (!t.emergency) setPush(p => ({ ...p, [t.typeCode]: next })); }}
              />
            </View>
          ))}
        </View>
      ) : (
        <View style={styles.notice} accessibilityRole="text">
          <Text style={styles.rowTitle}>Push is not turned on</Text>
          <Text style={styles.caption}>{view.pushNote}</Text>
        </View>
      )}

      {quiet !== null && (
        <View style={styles.card}>
          <View style={styles.row}>
            <View style={styles.rowBody}>
              <Text style={styles.rowTitle}>Quiet hours {quiet}</Text>
              <Text style={styles.caption}>Emergencies still reach you during quiet hours.</Text>
            </View>
          </View>
        </View>
      )}

      {view.locked && <Text style={styles.caption}>These settings are set by your administrator.</Text>}
      {pushOn && !view.locked && <Button title="Save" onPress={() => void saveAsync(view)} />}
      {message !== null && <Text style={styles.message} accessibilityRole="alert">{message}</Text>}
    </ScrollView>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page },
  content: { padding: Size.s4, gap: Size.s4 },
  lead: { fontSize: Font.body, color: Color.ink, padding: Size.s4 },
  card: { backgroundColor: Color.surface, borderRadius: Size.radius, borderWidth: 1, borderColor: Color.border },
  row: {
    minHeight: Size.target, flexDirection: 'row', alignItems: 'center', gap: Size.s2,
    paddingHorizontal: Size.s4, paddingVertical: Size.s2, borderBottomWidth: 1, borderBottomColor: Color.border,
  },
  rowBody: { flex: 1, gap: 2 },
  rowTitle: { fontSize: Font.body, color: Color.ink },
  caption: { fontSize: Font.caption, color: Color.mid },
  notice: { backgroundColor: Color.chipInfoBg, borderRadius: Size.radius, padding: Size.s4, gap: Size.s1 },
  message: { fontSize: Font.body, color: Color.ink },
});
