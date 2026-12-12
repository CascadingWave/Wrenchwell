// Run 8 R5a MR8-22 / K8-67(4): scr-mob-notfound - every refused link and every unmatched route lands here. The copy is
// the mockup's (the app-bar title "Not found" is set in the root layout); the only action goes to My day. Nothing is
// requested and nothing else happens.
import { router } from 'expo-router';
import { StyleSheet, Text, View } from 'react-native';
import { Button } from '../ui/controls';
import { Color, Font, Size } from '../ui/tokens';

export default function NotFound() {
  return (
    <View style={styles.page}>
      <Text style={styles.heading} accessibilityRole="header">That page is not available to you</Text>
      <Text style={styles.body}>The link may be old, or the job is not assigned to you.</Text>
      <Button title="Go to My day" onPress={() => router.replace('/my-day')} />
    </View>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page, padding: Size.s5, gap: Size.s3, justifyContent: 'center' },
  heading: { fontSize: Font.heading, color: Color.ink, fontWeight: '600' },
  body: { fontSize: Font.body, color: Color.mid },
});
