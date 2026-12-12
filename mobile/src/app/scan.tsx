// Run 8 R3b scr-mob-scan (MOB-12): QR/barcode scan with a TYPED fallback that is always present. A scanned or typed
// payload is untrusted TEXT - parseScanPayload decides what it is (it never opens a URL or runs anything); a known
// label resolves from the LOCAL index and opens the record; an unknown or hostile payload answers the pinned
// wording and does nothing. The camera is a convenience; the typed field is the guarantee.
// W3b (K8-94 (1)): the index is re-read after every sync pass - a screen opened mid-download still finds what lands.
import { router } from 'expo-router';
import { useEffect, useRef, useState } from 'react';
import { StyleSheet, Text, TextInput, View } from 'react-native';
import { createCodeIndex, parseScanPayload, resolveOffline, type ScanRecord } from '../scan/parse';
import { log } from '../diag/log';
import { syncWorldAsync } from '../sync/runtime';
import { Button } from '../ui/controls';
import { Color, Font, Size } from '../ui/tokens';

// eslint-disable-next-line @typescript-eslint/no-require-imports
const Camera = require('expo-camera') as typeof import('expo-camera');
const { useCameraPermissions } = Camera;
/** W5b (MOB-12-AC1, scr-mob-scan s1): the live camera view; absent where the module offers none (a test double). */
const CameraView = typeof Camera.CameraView === 'function' ? Camera.CameraView : null;
const BarcodeTypes = ['qr', 'code128', 'code39', 'ean13', 'datamatrix'] as const;

// review fix (verify_779a03b #3): only a work order has a mobile detail screen. The old map sent asset -> /wo/{assetId}
// (a non-work-order id) and part/location to routes that do not exist. A resolved non-WO label now NAMES the record
// instead of pushing a dead route, so a scan never lands on a blank screen.
// W5b (K8-89 (3), MOB-12-AC1): an ASSET now has its screen (scr-mob-asset) - a resolved asset opens it.
const KindWord: Record<string, string> = { asset: 'Asset', part: 'Part', location: 'Location', work_order: 'Work order' };

export default function Scan() {
  const [index, setIndex] = useState<Map<string, ScanRecord> | null>(null);
  const [code, setCode] = useState('');
  const [message, setMessage] = useState<string | null>(null);
  const [permission, requestPermission] = useCameraPermissions();
  const asked = useRef(false);
  const lastScan = useRef<{ data: string; at: number } | null>(null);
  const alive = useRef(true);
  // scr-mob-scan: "Camera permission asked on first use only"
  useEffect(() => {
    if (permission !== null && permission !== undefined && !permission.granted && permission.canAskAgain && !asked.current) {
      asked.current = true;
      void Promise.resolve(requestPermission?.()).catch(() => undefined);
    }
  }, [permission, requestPermission]);
  useEffect(() => () => { alive.current = false; }, []);
  // W5b (MOB-12-AC1): the Asset screen's code is loaded while this screen is open, so a scan made OFFLINE can still open it
  // (the web export loads a route's code on its first visit)
  useEffect(() => { void import('./asset/[id]').catch(() => log('scan.preload_failed')); }, []);

  useEffect(() => {
    let mounted = true;
    let unsubscribe: (() => void) | undefined;
    void (async () => {
      try {
        const { store, engine } = await syncWorldAsync();
        if (!mounted) return;
        const read = async () => {
          const records: ScanRecord[] = [];
          for (const collection of ['asset', 'part', 'location', 'work_order']) {
            for (const r of await store.list(collection)) {
              records.push({ kind: collection, code: (r.value as { code?: string }).code ?? r.id, id: r.id });
            }
          }

          if (alive.current) setIndex(createCodeIndex(records));
        };
        // K8-94 (1)(b): every pass (whoever started it) may have landed records - read the index again (K8-90 pattern)
        // (a world without an engine - a test's - has nothing to listen to)
        unsubscribe = (engine as Partial<typeof engine> | undefined)?.onPass?.(() => { void read().catch(() => log('scan.read_failed')); });
        await read();
      } catch {
        log('scan.world_failed');
      }
    })();
    return () => { mounted = false; unsubscribe?.(); };
  }, []);

  function lookUp(raw: string) {
    setMessage(null);
    const parsed = parseScanPayload(raw);
    if (parsed.kind === 'unknown') {
      setMessage('Not a Wrenchwell label. Type the code or pick from the list');
      return;
    }

    const hit = resolveOffline(parsed.code, index ?? new Map());
    if (hit.kind === 'not_downloaded') {
      setMessage('Not downloaded. Connect to look it up or pick from your list');
      return;
    }

    if (hit.record.kind === 'work_order') {
      router.push(`/wo/${hit.record.id}`);
      return;
    }

    if (hit.record.kind === 'asset') {
      router.push(`/asset/${hit.record.id}`); // scr-mob-asset, from the local store (works offline)
      return;
    }

    // a resolved asset/part/location has no mobile detail screen - name it rather than push a dead route
    setMessage(`${KindWord[hit.record.kind] ?? 'Record'} ${hit.record.code} found. Open it from its work order.`);
  }

  function scanned(data: string) {
    // a label held in front of the camera is read many times a second: one look-up per label per 3 s
    const now = Date.now();
    if (lastScan.current !== null && lastScan.current.data === data && now - lastScan.current.at < 3_000) return;
    lastScan.current = { data, at: now };
    setCode(data.slice(0, 200));
    lookUp(data);
  }

  const granted = permission?.granted === true;
  // refused: the person said no (native: cannot ask again; web: the browser answered denied)
  const refused = permission !== null && permission !== undefined && !granted && (permission.canAskAgain === false || permission.status === 'denied');
  return (
    <View style={styles.page}>
      {granted && (
        <View style={styles.camera}>
          {CameraView !== null && (
            <CameraView style={StyleSheet.absoluteFill} facing="back"
              barcodeScannerSettings={{ barcodeTypes: [...BarcodeTypes] }}
              onBarcodeScanned={r => { if (typeof r?.data === 'string') scanned(r.data); }} />
          )}
          <Text style={styles.cameraPrompt}>Point the camera at a QR code or barcode</Text>
        </View>
      )}
      {!granted && refused && (
        <View style={styles.banner} accessibilityRole="alert">
          <Text style={styles.bannerTitle}>Camera is off</Text>
          <Text style={styles.body}>Allow the camera in your phone settings to scan. You can type the code now.</Text>
        </View>
      )}
      {/* the typed field is always there (MOB-12); its label reads "Or type the code" in every state (W5b-1b contract) */}
      <Text style={styles.label} nativeID="ww-scan-code-label">{'Or type the code'}</Text>
      <TextInput testID="ww-scan-code" accessibilityLabel="Code" accessibilityLabelledBy="ww-scan-code-label" style={styles.input} value={code}
        onChangeText={setCode} autoCapitalize="characters" />
      <Text style={styles.caption}>Works offline against the downloaded data.</Text>
      <Button title="Look up" onPress={() => lookUp(code)} />
      {message !== null && <Text style={styles.message}>{message}</Text>}
    </View>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page, padding: Size.s4, gap: Size.s3 },
  caption: { fontSize: Font.caption, color: Color.mid },
  label: { fontSize: Font.body, color: Color.ink, fontWeight: '600' },
  body: { fontSize: Font.body, color: Color.ink },
  camera: { height: 260, borderRadius: Size.radiusLarge, overflow: 'hidden', backgroundColor: '#000', justifyContent: 'flex-end' },
  cameraPrompt: { fontSize: Font.body, color: '#FFFFFF', backgroundColor: 'rgba(0,0,0,0.6)', padding: Size.s2, textAlign: 'center' },
  banner: { gap: Size.s1, padding: Size.s3, borderRadius: Size.radius, borderWidth: 1, borderColor: Color.controlBorder, backgroundColor: Color.surface },
  bannerTitle: { fontSize: Font.body, color: Color.ink, fontWeight: '600' },
  input: {
    minHeight: Size.target, borderWidth: 1, borderColor: Color.border, borderRadius: Size.radius,
    paddingHorizontal: Size.s3, fontSize: Font.heading, color: Color.ink, backgroundColor: Color.surface,
  },
  message: { fontSize: Font.body, color: Color.warning },
});
