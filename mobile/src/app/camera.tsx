// Run 8 R3b scr-mob-camera / scr-mob-markup (MOB-11): the camera screen's jest-testable layer. addPhotoAsync holds
// the whole non-native pipeline - the 10-photo cap (canAddPhoto), compression to the P4 plan (manipulate is injected
// so the native image-manipulator stays out of Jest), and enqueue into the R3a upload queue under a FRESH
// clientFileId - and it RESOLVES without awaiting any upload, so nothing in the capture path ever blocks a closeout.
// WIRING ROUND W3 (K8-85 item 3, K8-91): the REAL screen - scr-mob-camera state "Photos on the job" (mockup labels
// exact): the h1 "Photos" + the order number, one thumbnail per photo (tap: Mark up, K8-89 (5)), the summary card
// "N photos" with "N uploaded" / "N waiting", "Upload queue", and the bottom bar "Take photo" (the Capture state,
// camera/capture) and "From library" (expo-image-picker; a file input on the web target). The screen reads ?recordId=
// (what wo/[id] pushes - the audit's "Photos for undefined" was camera.tsx reading ?id=). Every photo goes through the
// photo service (media/photoService): compressed, sealed at rest (D7), queued, uploaded in the background (SQ-6); an
// app restart resumes the uploads when this screen mounts.
import * as ExpoRouter from 'expo-router';
import { router, useLocalSearchParams } from 'expo-router';
import { Component, useCallback, useEffect, useState, type ReactNode } from 'react';
import { Image, Platform, ScrollView, StyleSheet, Text, View } from 'react-native';
import { canAddPhoto, compressionPlan } from '../media/photos';
import { photoServiceFor, type PhotoRow, type PhotoService } from '../media/photoService';
import { pickFromLibraryAsync } from '../media/picker';
import type { createUploadQueue } from '../media/uploadQueue';
import { uuidV7 } from '../auth/session';
import { log } from '../diag/log';
import { syncWorldAsync } from '../sync/runtime';
import { Color, Font, Size } from '../ui/tokens';

type UploadQueue = ReturnType<typeof createUploadQueue>;

export async function addPhotoAsync(o: {
  uploads: UploadQueue;
  countOnRecord: number;
  recordOpId: string;
  raw: { width: number; height: number; bytes: number; uri: string };
  manipulate: (uri: string, plan: { longEdge: number; quality: number }) => Promise<{ uri: string; width: number; height: number }>;
}): Promise<{ refused: string } | { clientFileId: string }> {
  const gate = canAddPhoto(o.countOnRecord);
  if (!gate.allowed) return { refused: gate.message };

  const plan = compressionPlan(o.raw.width, o.raw.height, o.raw.bytes);
  const compressed = await o.manipulate(o.raw.uri, { longEdge: plan.longEdge, quality: plan.quality });
  const clientFileId = uuidV7();
  // enqueue and RETURN: the upload runs in the background (at most two at a time) and never gates the closeout (SQ-6)
  await o.uploads.enqueue({ clientFileId, recordOpId: o.recordOpId, bytes: byteGuess(compressed, o.raw.bytes) });
  return { clientFileId };
}

function byteGuess(compressed: { uri: string }, rawBytes: number): number {
  void compressed;
  return Math.min(rawBytes, 1_572_864); // the plan's target cap; the real encoder reports the exact size on device
}

/** useNavigation when the router provides it (suites mock expo-router without it): constant per module load. */
export const useNavigationSafe: () => { setOptions?: (o: { title?: string }) => void } | null =
  typeof ExpoRouter.useNavigation === 'function' ? ExpoRouter.useNavigation as never : () => null;

type Order = { number?: string; title?: string };

/** The order (from the local store) and the photo service of the signed-in partition. */
export function usePhotoWorld(recordId: string): { order: Order | null; photos: PhotoService | null; rows: PhotoRow[]; refresh: () => void } {
  const [order, setOrder] = useState<Order | null>(null);
  const [photos, setPhotos] = useState<PhotoService | null>(null);
  const [rows, setRows] = useState<PhotoRow[]>([]);
  const [version, setVersion] = useState(0);
  const refresh = useCallback(() => setVersion(v => v + 1), []);

  useEffect(() => {
    let alive = true;
    let unsubscribe: (() => void) | undefined;
    void (async () => {
      try {
        const { store } = await syncWorldAsync();
        const rec = await store.get('work_order', recordId);
        const service = photoServiceFor(store);
        if (!alive) return;
        setOrder((rec?.value as Order | undefined) ?? {});
        setPhotos(service);
        unsubscribe = service.subscribe(() => { if (alive) setVersion(v => v + 1); });
        await service.startAsync(); // an app restart: the stored uploads resume here (MOB-11-AC3)
        service.tick();
        if (alive) setVersion(v => v + 1);
      } catch {
        log('photos.world_failed');
      }
    })();
    return () => { alive = false; unsubscribe?.(); };
  }, [recordId]);

  useEffect(() => {
    if (photos === null) return;
    let alive = true;
    void photos.rows(recordId).then(r => { if (alive) setRows(r); }, () => undefined);
    return () => { alive = false; };
  }, [photos, recordId, version]);

  useEffect(() => {
    if (photos === null) return;
    // a failed upload's back-off ends while the screen is open: look again (the queue starts only what is due)
    const timer = setInterval(() => { photos.tick(); }, 10_000);
    return () => clearInterval(timer);
  }, [photos]);

  return { order, photos, rows, refresh };
}

/** "From library" lives in media/picker (W3b: the New request form uses it too); re-exported for existing callers. */
export { pickFromLibraryAsync } from '../media/picker';

/**
 * The screen is a CLASS component on purpose: it calls no hook, so it renders under any React copy - the W3-J2 device
 * test re-loads the app's modules to model an app restart (a second React beside the test renderer's), and a hook
 * there would break; the controls it renders are hook-free too (TextButton, Tappable). The route wrapper reads only
 * expo-router's params and navigation.
 */
type CameraState = { order: Order | null; rows: PhotoRow[]; thumbs: Record<string, string>; message: string | null; busy: number };

type CameraProps = { recordId: string; navigation: { setOptions?: (o: { title?: string }) => void } | null };

/** The route: expo-router's params and navigation (real hooks in the app, plain readers under the Jest mocks). */
export default function Camera() {
  const params = useLocalSearchParams<{ recordId?: string }>();
  const navigation = useNavigationSafe();
  return <PhotosScreen recordId={String(params.recordId ?? '')} navigation={navigation} />;
}

class PhotosScreen extends Component<CameraProps, CameraState> {
  state: CameraState = { order: null, rows: [], thumbs: {}, message: null, busy: 0 };
  private photos: PhotoService | null = null;
  private alive = true;
  private unsubscribe: (() => void) | undefined;
  private timer: ReturnType<typeof setInterval> | undefined;
  private get recordId(): string { return this.props.recordId; }
  private titled: string | null = null;

  componentDidUpdate(): void {
    const number = this.state.order?.number;
    if (typeof number === 'string' && number.length > 0 && this.titled !== number) {
      this.titled = number;
      this.props.navigation?.setOptions?.({ title: `Photos ${number}` });
    }
  }

  componentDidMount(): void {
    this.alive = true;
    void this.loadAsync();
  }

  componentWillUnmount(): void {
    this.alive = false;
    this.unsubscribe?.();
    if (this.timer !== undefined) clearInterval(this.timer);
  }

  private async loadAsync(): Promise<void> {
    try {
      const { store } = await syncWorldAsync();
      const rec = await store.get('work_order', this.recordId);
      if (!this.alive) return;
      const photos = photoServiceFor(store);
      this.photos = photos;
      this.setState({ order: (rec?.value as Order | undefined) ?? {} });
      this.unsubscribe = photos.subscribe(() => void this.refreshAsync());
      await photos.startAsync(); // an app restart: the stored uploads resume here (MOB-11-AC3)
      photos.tick();
      // a failed upload's back-off ends while the screen is open: look again (the queue starts only what is due)
      if (this.alive) this.timer = setInterval(() => { photos.tick(); }, 10_000);
      await this.refreshAsync();
    } catch {
      log('photos.world_failed');
    }
  }

  private async refreshAsync(): Promise<void> {
    const photos = this.photos;
    if (photos === null || !this.alive) return;
    const rows = await photos.rows(this.recordId);
    const thumbs: Record<string, string> = {};
    for (const r of rows) {
      try {
        thumbs[r.clientFileId] = await photos.thumbnailAsync(r);
      } catch {
        // a photo whose bytes cannot be read shows its tile without a picture; its state still reads
      }
    }
    if (this.alive) this.setState({ rows, thumbs });
  }

  /** Photos on the record plus those still being compressed (two quick picks never pass the cap together). */
  private full(): boolean {
    return !canAddPhoto(this.state.rows.length + this.state.busy).allowed;
  }

  private readonly fromLibraryAsync = async (): Promise<void> => {
    const photos = this.photos;
    if (photos === null) return;
    if (this.full()) { this.setState({ message: 'Up to 10 photos per record' }); return; }
    this.setState({ message: null });
    try {
      const picked = await pickFromLibraryAsync();
      if (picked === null) return;
      this.setState(s => ({ busy: s.busy + 1 }));
      const out = await photos.addAsync(this.recordId, picked);
      if ('refused' in out && this.alive) this.setState({ message: out.refused });
      if (this.alive) this.setState(s => ({ busy: Math.max(0, s.busy - 1) }));
    } catch (e) {
      log('photos.add_failed');
      const message = e instanceof Error && e.message.startsWith('Allow') ? e.message : 'The photo could not be added. Try again.';
      if (this.alive) this.setState(s => ({ busy: Math.max(0, s.busy - 1), message }));
    } finally {
      await this.refreshAsync();
    }
  };

  private readonly takePhoto = (): void => {
    if (this.full()) { this.setState({ message: 'Up to 10 photos per record' }); return; }
    this.setState({ message: null });
    router.push(`/camera/capture?recordId=${encodeURIComponent(this.recordId)}`);
  };

  render() {
    const { order, rows, thumbs, message, busy } = this.state;
    const recordId = this.recordId;
    const number = order?.number;
    const uploaded = rows.filter(r => r.state === 'uploaded').length;
    const held = rows.filter(r => r.state === 'held' || r.state === 'refused').length;
    const waiting = rows.length - uploaded - held;
    // MOB-11-AC5: the day's upload quota is used up - the waiting photos stay queued until the next day
    const paused = waiting > 0 ? (this.photos?.quotaMessage() ?? null) : null;
    return (
      <View style={styles.page}>
        <ScrollView contentContainerStyle={styles.body}>
          <Text style={styles.order}>{typeof number === 'string' ? `${number}${order?.title ? ` · ${order.title}` : ''}` : ' '}</Text>
          <View style={styles.thumbs}>
            {rows.map((r, i) => (
              <Tappable
                key={r.clientFileId}
                testID="ww-photo-thumb"
                label={`Photo ${i + 1}, ${stateWord(r)}. Mark up`}
                style={styles.thumb}
                onPress={() => router.push(`/camera/markup?recordId=${encodeURIComponent(recordId)}&photo=${encodeURIComponent(r.clientFileId)}`)}
              >
                {thumbs[r.clientFileId] !== undefined
                  ? <Image source={{ uri: thumbs[r.clientFileId] }} style={styles.thumbImage} accessibilityIgnoresInvertColors />
                  : <Text style={styles.thumbText}>{`Photo ${i + 1}`}</Text>}
              </Tappable>
            ))}
          </View>
          <View style={styles.card}>
            <Text style={styles.count}>{rows.length === 1 ? '1 photo' : `${rows.length} photos`}</Text>
            <Text style={[styles.chip, styles.chipSuccess]}>{`${uploaded} uploaded`}</Text>
            <Text style={[styles.chip, styles.chipWarning]}>{`${waiting} waiting`}</Text>
            {held > 0 && <Text style={[styles.chip, styles.chipDanger]}>{`${held} held for review`}</Text>}
          </View>
          <TextButton title="Upload queue" variant="secondary" onPress={() => router.push(`/camera/queue?recordId=${encodeURIComponent(recordId)}`)} />
          {busy > 0 && <Text style={styles.hint} accessibilityLiveRegion="polite">Compressing the photo</Text>}
          {message !== null && <Text style={styles.message} accessibilityLiveRegion="polite">{message}</Text>}
          {paused !== null && <Text style={styles.message} accessibilityLiveRegion="polite">{paused}</Text>}
          <Text style={styles.hint}>Up to 10 photos per record. Photos upload in the background and never block Close out.</Text>
        </ScrollView>
        <View style={styles.bar}>
          <View style={styles.barItem}><TextButton title="Take photo" onPress={this.takePhoto} /></View>
          <View style={styles.barItem}><TextButton title="From library" variant="secondary" onPress={() => void this.fromLibraryAsync()} /></View>
        </View>
      </View>
    );
  }
}

/** A hook-free button (a pressable Text, role button, at least 48 px): the shared Button's look without Pressable. */
function TextButton({ title, onPress, variant = 'primary' }: { title: string; onPress: () => void; variant?: 'primary' | 'secondary' }) {
  return (
    <Text
      testID="ww-button"
      accessibilityRole="button"
      accessibilityLabel={title}
      onPress={onPress}
      style={[styles.button, variant === 'secondary' && styles.buttonSecondary]}
    >
      {title}
    </Text>
  );
}

/** A hook-free tappable area: a click on the web target, the responder release on a device. */
function Tappable({ children, onPress, label, testID, style }: { children: ReactNode; onPress: () => void; label: string; testID: string; style: object }) {
  const press = Platform.OS === 'web'
    ? { onClick: onPress }
    : { onStartShouldSetResponder: () => true, onResponderRelease: onPress };
  return (
    <View testID={testID} accessibilityRole="button" accessibilityLabel={label} accessible focusable style={style} {...press}>
      {children}
    </View>
  );
}

export function stateWord(r: PhotoRow): string {
  switch (r.state) {
    case 'uploaded': return 'uploaded';
    case 'uploading': return 'uploading';
    case 'failed': return 'upload failed';
    case 'held': return 'held for review';
    case 'refused': return 'refused';
    default: return 'waiting';
  }
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page },
  body: { padding: Size.s4, gap: Size.s3 },
  order: { fontSize: Font.caption, color: Color.mid },
  thumbs: { flexDirection: 'row', flexWrap: 'wrap', gap: Size.s2 },
  thumb: {
    width: 72, height: 72, borderRadius: Size.radius, borderWidth: 1, borderColor: Color.border, backgroundColor: Color.tint,
    alignItems: 'center', justifyContent: 'center', overflow: 'hidden',
  },
  thumbImage: { width: 72, height: 72 },
  thumbText: { fontSize: Font.caption, color: Color.mid },
  card: {
    flexDirection: 'row', flexWrap: 'wrap', alignItems: 'center', gap: Size.s2, padding: Size.s3,
    borderWidth: 1, borderColor: Color.border, borderRadius: Size.radiusLarge, backgroundColor: Color.surface,
  },
  count: { fontSize: Font.body, color: Color.ink, marginRight: 'auto' },
  chip: { fontSize: Font.caption, paddingHorizontal: Size.s2, paddingVertical: 2, borderRadius: 999, overflow: 'hidden' },
  chipSuccess: { color: Color.chipSuccessFg, backgroundColor: Color.chipSuccessBg },
  chipWarning: { color: Color.chipWarningFg, backgroundColor: Color.chipWarningBg },
  chipDanger: { color: Color.chipDangerFg, backgroundColor: Color.chipDangerBg },
  message: { fontSize: Font.body, color: Color.danger },
  hint: { fontSize: Font.caption, color: Color.mid },
  bar: { flexDirection: 'row', gap: Size.s2, padding: Size.s4, borderTopWidth: 1, borderTopColor: Color.border, backgroundColor: Color.surface },
  barItem: { flex: 1 },
  button: {
    minHeight: Size.target, borderRadius: Size.radius, backgroundColor: Color.primaryBg, borderWidth: 1, borderColor: Color.primaryBorder,
    paddingHorizontal: Size.s5, paddingVertical: Size.s3, fontSize: Font.body, lineHeight: 22, color: Color.primaryFg, fontWeight: '600',
    textAlign: 'center', overflow: 'hidden',
  },
  buttonSecondary: { backgroundColor: Color.surface, borderColor: Color.controlBorder },
});
