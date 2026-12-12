// Run 8 WIRING ROUND W3 (K8-85 item 3, K8-91 (2); MOB-11): scr-mob-camera state "Capture" - the h1 "Take photo" + the
// order number, the camera view (expo-camera CameraView; on the web target the browser camera), the hint "N photos
// taken. Compressed to about NNN KB each." and the bar "Done" / "Take photo" (the shutter). Several photos in a row:
// every shutter press is queued and taken in turn, each through the photo service (compressed, sealed, queued -
// media/photoService), and the camera's own capture file is deleted as soon as it is compressed. The native camera,
// the permission strings and EXIF at rest are owed device checks (Gate 5).
import { CameraView, useCameraPermissions } from 'expo-camera';
import { router, useLocalSearchParams } from 'expo-router';
import { useEffect, useRef, useState } from 'react';
import { StyleSheet, Text, View } from 'react-native';
import { log } from '../../diag/log';
import { Button } from '../../ui/controls';
import { Color, Font, Size } from '../../ui/tokens';
import { useNavigationSafe, usePhotoWorld } from '../camera';

type Shot = { takePictureAsync(o?: { quality?: number; exif?: boolean; skipProcessing?: boolean }): Promise<{ uri: string; width: number; height: number } | undefined> };

const ReadyWaitMs = 10_000;

export default function Capture() {
  const params = useLocalSearchParams<{ recordId?: string }>();
  const recordId = String(params.recordId ?? '');
  const navigation = useNavigationSafe();
  const { order, photos } = usePhotoWorld(recordId);
  const [permission, requestPermission] = useCameraPermissions();
  const camera = useRef<Shot | null>(null);
  const ready = useRef(false);
  const chain = useRef<Promise<void>>(Promise.resolve());
  const [taken, setTaken] = useState<number[]>([]);
  const [pending, setPending] = useState(0);
  const [message, setMessage] = useState<string | null>(null);
  const asked = useRef(false);
  const number = order?.number;

  useEffect(() => {
    if (typeof number === 'string' && number.length > 0) navigation?.setOptions?.({ title: `Take photo ${number}` });
  }, [navigation, number]);

  useEffect(() => {
    if (permission !== null && !permission.granted && permission.canAskAgain && !asked.current) {
      asked.current = true;
      void requestPermission();
    }
  }, [permission, requestPermission]);

  async function waitReadyAsync(): Promise<void> {
    const until = Date.now() + ReadyWaitMs;
    while (!ready.current && Date.now() < until) await new Promise(r => setTimeout(r, 100));
  }

  async function shootAsync(): Promise<void> {
    if (photos === null) return;
    await waitReadyAsync();
    let picture: { uri: string; width: number; height: number } | undefined;
    for (let attempt = 0; attempt < 20 && picture === undefined; attempt++) {
      try {
        picture = await camera.current?.takePictureAsync({ quality: 1, exif: false });
      } catch {
        await new Promise(r => setTimeout(r, 250)); // the stream is not ready yet: a short wait, then again
      }
    }
    if (picture === undefined) { setMessage('The camera did not take the photo. Try again.'); return; }
    const out = await photos.addAsync(recordId, { uri: picture.uri, width: picture.width, height: picture.height });
    if ('refused' in out) setMessage(out.refused);
    else setTaken(t => [...t, out.bytes]);
  }

  function shutter() {
    setMessage(null);
    setPending(p => p + 1);
    chain.current = chain.current
      .then(() => shootAsync())
      .catch(() => { log('photos.capture_failed'); setMessage('The photo could not be saved. Try again.'); })
      .finally(() => setPending(p => p - 1));
  }

  const avgKb = taken.length > 0 ? Math.round(taken.reduce((a, b) => a + b, 0) / taken.length / 1024) : 0;
  const granted = permission?.granted === true;

  return (
    <View style={styles.page}>
      <View style={styles.body}>
        <View style={styles.view}>
          {granted
            ? <CameraView ref={camera as never} style={styles.camera} facing="back" onCameraReady={() => { ready.current = true; }} />
            : <Text style={styles.hint}>{permission === null ? 'Opening the camera' : 'Allow the camera to take photos.'}</Text>}
        </View>
        {!granted && permission !== null && <Button title="Allow camera" variant="secondary" onPress={() => void requestPermission()} />}
        {taken.length > 0 && (
          <Text style={styles.hint} accessibilityLiveRegion="polite">
            {`${taken.length} ${taken.length === 1 ? 'photo' : 'photos'} taken. Compressed to about ${avgKb} KB each.`}
          </Text>
        )}
        {pending > 0 && <Text style={styles.hint}>Saving the photo</Text>}
        {message !== null && <Text style={styles.message} accessibilityLiveRegion="polite">{message}</Text>}
      </View>
      <View style={styles.bar}>
        <View style={styles.barItem}><Button title="Done" variant="secondary" onPress={() => { void chain.current.finally(() => router.back()); }} /></View>
        <View style={styles.barItem}><Button title="Take photo" onPress={shutter} /></View>
      </View>
    </View>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page },
  body: { flex: 1, padding: Size.s4, gap: Size.s3 },
  view: {
    width: '100%', aspectRatio: 1, borderWidth: 2, borderStyle: 'dashed', borderColor: Color.controlBorder, borderRadius: Size.radiusLarge,
    backgroundColor: Color.tint, alignItems: 'center', justifyContent: 'center', overflow: 'hidden',
  },
  camera: { width: '100%', height: '100%' },
  hint: { fontSize: Font.caption, color: Color.mid },
  message: { fontSize: Font.body, color: Color.danger },
  bar: { flexDirection: 'row', gap: Size.s2, padding: Size.s4, borderTopWidth: 1, borderTopColor: Color.border, backgroundColor: Color.surface },
  barItem: { flex: 1 },
});
