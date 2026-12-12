// Run 8 WIRING ROUND W3 (K8-85 item 3, K8-89 (5), K8-91 (3); MOB-11-AC4): scr-mob-markup - the h1 "Mark up" + the order
// number, the photo (testID ww-markup-canvas) with the marks drawn over it (react-native-svg), the tools "Pen", "Arrow",
// "Text", "Undo" (the R3b markup model: 3 high-contrast colours, a label of at most 80 characters, undo), and the bar
// "Cancel" / "Save". Save FLATTENS the marks into the photo's pixels (media/flatten: view-shot on a device, a canvas on
// the web target) and the marked photo replaces the unsent original in the upload queue - the server only ever
// receives one image, never a layer list. A photo already uploaded is kept as it is and the marked copy is added.
import { router, useLocalSearchParams } from 'expo-router';
import { useEffect, useMemo, useRef, useState } from 'react';
import { Dimensions, Image, StyleSheet, Text, TextInput, View, type GestureResponderEvent, type LayoutChangeEvent } from 'react-native';
import Svg, { Line, Path, Text as SvgText } from 'react-native-svg';
import { log } from '../../diag/log';
import { flattenAsync } from '../../media/flatten';
import { createMarkup, MarkupColours } from '../../media/markup';
import { arrowHead, defaultLabelAt, labelSizeFor, penPath, strokeWidthFor, type DrawEl, type Pt } from '../../media/markupDraw';
import { readPhotoBase64Async, type PhotoRow } from '../../media/photoService';
import { syncWorldAsync } from '../../sync/runtime';
import { Button } from '../../ui/controls';
import { Color, Font, Size } from '../../ui/tokens';
import { useNavigationSafe, usePhotoWorld } from '../camera';

type Tool = 'Pen' | 'Arrow' | 'Text';
const Red = MarkupColours[0];

export default function Markup() {
  const params = useLocalSearchParams<{ recordId?: string; photo?: string }>();
  const recordId = String(params.recordId ?? '');
  const photoId = String(params.photo ?? '');
  const navigation = useNavigationSafe();
  const { order, photos, rows } = usePhotoWorld(recordId);
  const row: PhotoRow | undefined = rows.find(r => r.clientFileId === photoId);
  const [base64, setBase64] = useState<string | null>(null);
  const [tool, setTool] = useState<Tool>('Pen');
  const model = useMemo(() => createMarkup(), []);
  const [marks, setMarks] = useState<DrawEl[]>([]);
  const [draft, setDraftState] = useState<DrawEl | null>(null);
  const draftRef = useRef<DrawEl | null>(null);
  const setDraft = (d: DrawEl | null) => { draftRef.current = d; setDraftState(d); };
  const [label, setLabel] = useState('');
  const [labelAt, setLabelAt] = useState<Pt | null>(null);
  const [lastWasText, setLastWasText] = useState(false);
  const [frameWidth, setFrameWidth] = useState<number | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);
  const origin = useRef<{ x: number; y: number }>({ x: 0, y: 0 });
  const view = useRef<unknown>(null);
  const number = order?.number;

  useEffect(() => {
    if (typeof number === 'string' && number.length > 0) navigation?.setOptions?.({ title: `Mark up ${number}` });
  }, [navigation, number]);

  useEffect(() => {
    if (row === undefined || base64 !== null) return;
    let alive = true;
    void (async () => {
      try {
        const { store } = await syncWorldAsync();
        const b = await readPhotoBase64Async(store, row);
        if (alive) setBase64(b);
      } catch {
        log('photos.markup_read_failed');
        if (alive) setMessage('This photo could not be opened.');
      }
    })();
    return () => { alive = false; };
  }, [row, base64]);

  const W = row?.width ?? 1;
  const H = row?.height ?? 1;
  const stroke = strokeWidthFor(W, H);

  // the canvas appears only once the photo is known and read, at the photo's own aspect; the whole photo stays on
  // screen: a tall photo is fitted to at most 55% of the window height
  const box = frameWidth !== null && row !== undefined && base64 !== null
    ? (() => { const w = Math.min(frameWidth, (Dimensions.get('window').height * 0.55 * W) / H); return { w, h: (w * H) / W }; })()
    : null;

  function onLayout(e: LayoutChangeEvent) {
    setFrameWidth(e.nativeEvent.layout.width);
  }

  /** A touch in screen points -> the photo's pixels (page coordinates, so a child under the finger never skews it). */
  function toPhoto(e: GestureResponderEvent): Pt {
    const scale = box !== null && box.w > 0 ? W / box.w : 1;
    const x = (e.nativeEvent.pageX - origin.current.x) * scale;
    const y = (e.nativeEvent.pageY - origin.current.y) * scale;
    return { x: Math.max(0, Math.min(W, x)), y: Math.max(0, Math.min(H, y)) };
  }

  function grant(e: GestureResponderEvent) {
    origin.current = { x: e.nativeEvent.pageX - e.nativeEvent.locationX, y: e.nativeEvent.pageY - e.nativeEvent.locationY };
    const p = toPhoto(e);
    if (tool === 'Text') { setLabelAt(p); return; }
    setDraft(tool === 'Pen' ? { type: 'pen', points: [p], colour: Red } : { type: 'arrow', from: p, to: p, colour: Red });
  }

  function move(e: GestureResponderEvent) {
    const p = toPhoto(e);
    const d = draftRef.current;
    if (d === null) return;
    setDraft(d.type === 'pen' ? { ...d, points: [...d.points, p] } : d.type === 'arrow' ? { ...d, to: p } : d);
  }

  function release() {
    const d = draftRef.current;
    setDraft(null);
    if (d !== null && model.add(d).ok) {
      setMarks(model.elements() as DrawEl[]);
      setLastWasText(false);
    }
  }

  function undo() {
    if (lastWasText && label.length > 0) { setLabel(''); setLabelAt(null); setLastWasText(false); return; }
    model.undo();
    setMarks(model.elements() as DrawEl[]);
  }

  function allMarks(): DrawEl[] {
    const out = [...marks];
    if (label.trim().length > 0) out.push({ type: 'label', text: label.trim(), colour: Red, at: labelAt ?? defaultLabelAt(W, H) });
    return out;
  }

  async function saveAsync() {
    if (row === undefined || base64 === null || photos === null || saving) return;
    const all = allMarks();
    if (all.length === 0) { router.back(); return; }
    const check = createMarkup();
    for (const m of all) {
      const ok = check.add(m);
      if (!ok.ok) { setMessage(ok.reason); return; }
    }
    setSaving(true);
    try {
      const flat = await flattenAsync({ base64, mime: row.mime, width: W, height: H, marks: all, view });
      const out = await photos.replaceAsync(row.clientFileId, flat.base64, { width: flat.width, height: flat.height });
      if ('refused' in out) { setMessage(out.refused); return; }
      router.back();
    } catch {
      log('photos.markup_save_failed');
      setMessage('The marked-up photo could not be saved. Try again.');
    } finally {
      setSaving(false);
    }
  }

  const shown = draft !== null ? [...allMarks(), draft] : allMarks();

  return (
    <View style={styles.page}>
      <View style={styles.body}>
        <View style={styles.frame} onLayout={onLayout}>
          {box !== null && (
            <View testID="ww-markup-canvas" accessibilityLabel="Photo to mark up" style={{ width: box.w, height: box.h }}>
              <View ref={view as never} collapsable={false} style={StyleSheet.absoluteFill}>
                {base64 !== null && row !== undefined && (
                  <Image source={{ uri: `data:${row.mime};base64,${base64}` }} style={StyleSheet.absoluteFill} resizeMode="stretch" accessibilityIgnoresInvertColors />
                )}
                <Svg style={StyleSheet.absoluteFill} viewBox={`0 0 ${W} ${H}`} preserveAspectRatio="none" pointerEvents="none">
                  {shown.map((m, k) => <Mark key={k} m={m} W={W} H={H} stroke={stroke} />)}
                </Svg>
              </View>
              <View
                style={StyleSheet.absoluteFill}
                onStartShouldSetResponder={() => true}
                onMoveShouldSetResponder={() => true}
                onResponderTerminationRequest={() => false}
                onResponderGrant={grant}
                onResponderMove={move}
                onResponderRelease={release}
                onResponderTerminate={release}
              />
            </View>
          )}
        </View>
        <View style={styles.tools} accessibilityRole="toolbar">
          {(['Pen', 'Arrow', 'Text'] as Tool[]).map(t => (
            <View key={t} style={[styles.tool, tool === t && styles.toolOn]}>
              <Button title={t} variant={tool === t ? 'primary' : 'secondary'} onPress={() => { setTool(t); if (t === 'Text') setLastWasText(true); }} />
            </View>
          ))}
          <View style={styles.tool}><Button title="Undo" variant="secondary" onPress={undo} /></View>
        </View>
        {tool === 'Text' && (
          <TextInput
            testID="ww-markup-label"
            accessibilityLabel="Label"
            placeholder="Label (tap the photo to place it)"
            maxLength={80}
            style={styles.input}
            value={label}
            onChangeText={t => { setLabel(t); setLastWasText(true); }}
          />
        )}
        {message !== null && <Text style={styles.message} accessibilityLiveRegion="polite">{message}</Text>}
        {saving && <Text style={styles.hint}>Saving the marked-up photo</Text>}
      </View>
      <View style={styles.bar}>
        <View style={styles.barItem}><Button title="Cancel" variant="secondary" onPress={() => router.back()} /></View>
        <View style={styles.barItem}><Button title="Save" onPress={() => void saveAsync()} /></View>
      </View>
    </View>
  );
}

function Mark({ m, W, H, stroke }: { m: DrawEl; W: number; H: number; stroke: number }) {
  if (m.type === 'pen') {
    return <Path d={m.points.length > 1 ? penPath(m.points) : penPath([m.points[0], { x: m.points[0].x + 0.1, y: m.points[0].y }])} stroke={m.colour} strokeWidth={stroke} strokeLinecap="round" strokeLinejoin="round" fill="none" />;
  }
  if (m.type === 'arrow') {
    const [a, b] = arrowHead(m.from, m.to, stroke);
    return (
      <>
        <Line x1={m.from.x} y1={m.from.y} x2={m.to.x} y2={m.to.y} stroke={m.colour} strokeWidth={stroke} strokeLinecap="round" />
        <Path d={`M${a.x} ${a.y} L${m.to.x} ${m.to.y} L${b.x} ${b.y}`} stroke={m.colour} strokeWidth={stroke} strokeLinecap="round" strokeLinejoin="round" fill="none" />
      </>
    );
  }
  const at = m.at ?? defaultLabelAt(W, H);
  const size = labelSizeFor(W, H);
  return (
    <>
      <SvgText x={at.x} y={at.y} fontSize={size} fontWeight="bold" stroke="#FFFFFF" strokeWidth={Math.max(3, Math.round(stroke * 0.8))} fill="#FFFFFF">{m.text}</SvgText>
      <SvgText x={at.x} y={at.y} fontSize={size} fontWeight="bold" fill={m.colour}>{m.text}</SvgText>
    </>
  );
}

const styles = StyleSheet.create({
  page: { flex: 1, backgroundColor: Color.page },
  body: { flex: 1, padding: Size.s4, gap: Size.s3 },
  frame: { width: '100%', borderRadius: Size.radius, overflow: 'hidden', backgroundColor: Color.tint },
  tools: { flexDirection: 'row', gap: Size.s2, flexWrap: 'wrap' },
  tool: { flexGrow: 1 },
  toolOn: {},
  input: {
    minHeight: Size.target, borderWidth: 1, borderColor: Color.controlBorder, borderRadius: Size.radius,
    paddingHorizontal: Size.s3, fontSize: Font.body, color: Color.ink, backgroundColor: Color.surface,
  },
  message: { fontSize: Font.body, color: Color.danger },
  hint: { fontSize: Font.caption, color: Color.mid },
  bar: { flexDirection: 'row', gap: Size.s2, padding: Size.s4, borderTopWidth: 1, borderTopColor: Color.border, backgroundColor: Color.surface },
  barItem: { flex: 1 },
});
