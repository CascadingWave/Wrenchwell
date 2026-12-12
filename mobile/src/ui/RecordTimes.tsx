// Run 8 R5b MOB-10-AC4 (r5bContract B3): the two times of a regulated record - the SERVER's time of record and the
// as-entered occurred time with who entered it - both in the SITE time zone, 24 h. A record not yet received has no
// time of record, so nothing is labelled "(server)": the device clock is never shown as the server's time.
import { StyleSheet, Text, View } from 'react-native';
import { Color, Font } from './tokens';

export type RecordTimesProps = { recordedAt: string | null; occurredAt: string; enteredBy: string; timeZone: string };

/** HH:MM (24 h) of an ISO instant in the given IANA time zone. */
export function siteClock(iso: string, timeZone: string): string {
  const parts = new Intl.DateTimeFormat('en-GB', { hour: '2-digit', minute: '2-digit', hourCycle: 'h23', timeZone })
    .formatToParts(new Date(iso));
  const hour = parts.find(p => p.type === 'hour')?.value ?? '00';
  const minute = parts.find(p => p.type === 'minute')?.value ?? '00';
  return `${hour}:${minute}`;
}

export function RecordTimes({ recordedAt, occurredAt, enteredBy, timeZone }: RecordTimesProps) {
  return (
    <View style={styles.wrap}>
      {recordedAt !== null && <Text style={styles.line}>{`Time of record ${siteClock(recordedAt, timeZone)} (server)`}</Text>}
      <Text style={styles.line}>{`Occurred ${siteClock(occurredAt, timeZone)} as entered by ${enteredBy}`}</Text>
    </View>
  );
}

const styles = StyleSheet.create({
  wrap: { gap: 2 },
  line: { fontSize: Font.caption, color: Color.mid },
});
