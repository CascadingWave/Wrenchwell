// Run 8 R4b scr-mob-wipe (MOB-20, R8-41, K8-63 5): shown after an administrator revokes or wipes this device. The app
// shows ONLY "This device was removed by your administrator" - nothing from the work, and never that an entry was
// "not saved" (unsent entries went to the quarantine intake for the office to review, K8-60).
import { StyleSheet, Text, View } from 'react-native';
import { Color, Font, Size } from '../ui/tokens';

const DeviceRemovedMessage = 'This device was removed by your administrator';

export default function DeviceRemoved() {
  return (
    <View style={styles.page}>
      <Text style={styles.message} accessibilityRole="header">{DeviceRemovedMessage}</Text>
    </View>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page, justifyContent: 'center', padding: Size.s5 },
  message: { fontSize: Font.heading, color: Color.ink, textAlign: 'center' },
});
