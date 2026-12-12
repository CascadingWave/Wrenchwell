// Run 8 R5a scr-mob-privacy (MR8-22-AC4, R8-51, K8-67 5, K8-69 5): what the app uses and why. NO crash-report toggle
// is built (PLT-04 / D42: nothing leaves the device unasked); in its place an explicit "Share diagnostics" ACTION opens
// the OS share sheet with the local ring buffer - the person chooses where it goes. Nothing is sent by the app.
// (The mockup's voice-notes line is not copied: MOB-13 is deferred and no speech feature exists, K8-69 5.)
import { useState } from 'react';
import { ScrollView, Share, StyleSheet, Text, View } from 'react-native';
import { diagnostics } from '../../diag/log';
import { Button } from '../../ui/controls';
import { Color, Font, Size } from '../../ui/tokens';

export default function Privacy() {
  const [message, setMessage] = useState<string | null>(null);

  async function shareAsync() {
    setMessage(null);
    try {
      // the ring buffer holds event names and allow-listed fields only (no names, bodies or credentials)
      await Share.share({ message: JSON.stringify(diagnostics(), null, 1), title: 'Wrenchwell diagnostics' });
    } catch {
      setMessage('The share sheet could not open on this phone.');
    }
  }

  return (
    <ScrollView style={styles.page} contentContainerStyle={styles.content}>
      <View style={styles.card}>
        <View style={styles.row}>
          <Text style={styles.title}>Location</Text>
          <Text style={styles.caption}>Used only when you tap Use my location. Never in the background.</Text>
        </View>
        <View style={styles.row}>
          <Text style={styles.title}>Camera</Text>
          <Text style={styles.caption}>Used only when you scan a label or take a photo.</Text>
        </View>
      </View>
      <View style={styles.card}>
        <View style={styles.row}>
          <Text style={styles.title}>Diagnostics</Text>
          <Text style={styles.caption}>
            A short local log of app events stays on this phone. Nothing is sent unless you share it yourself.
          </Text>
        </View>
      </View>
      <Button title="Share diagnostics" variant="secondary" onPress={() => void shareAsync()} />
      {message !== null && <Text style={styles.caption} accessibilityRole="alert">{message}</Text>}
    </ScrollView>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page },
  content: { padding: Size.s4, gap: Size.s4 },
  card: { backgroundColor: Color.surface, borderRadius: Size.radius, borderWidth: 1, borderColor: Color.border },
  row: { padding: Size.s4, gap: Size.s1, borderBottomWidth: 1, borderBottomColor: Color.border },
  title: { fontSize: Font.body, color: Color.ink, fontWeight: '600' },
  caption: { fontSize: Font.caption, color: Color.mid },
});
