// Run 8 WIRING ROUND W3 (MOB-11-AC4, K8-91 (3)): the WEB target's flatten - the marks are drawn into an HTML canvas
// over the photo at its own pixel size and the result is one JPEG (quality 0.7). The ruling allows a canvas flatten
// on the web target: react-native-view-shot's web capture needs html2canvas-pro, an optional peer that is not
// installed (and its DOM re-render would cap the result at screen size). The device build resolves flatten.native.ts
// (react-native-view-shot captureRef). Nothing here writes a file.
import type { RefObject } from 'react';
import { arrowHead, defaultLabelAt, labelSizeFor, strokeWidthFor, type DrawEl } from './markupDraw';

export type FlattenInput = { base64: string; mime: string; width: number; height: number; marks: DrawEl[]; view?: RefObject<unknown> };

export async function flattenAsync(i: FlattenInput): Promise<{ base64: string; width: number; height: number }> {
  const img = new (globalThis as unknown as { Image: new () => HTMLImageElement }).Image();
  img.src = `data:${i.mime};base64,${i.base64}`;
  await img.decode();
  const width = img.naturalWidth || i.width;
  const height = img.naturalHeight || i.height;
  const canvas = document.createElement('canvas');
  canvas.width = width;
  canvas.height = height;
  const g = canvas.getContext('2d');
  if (g === null) throw new Error('canvas_unavailable');
  g.drawImage(img, 0, 0, width, height);
  // the marks were placed in the photo's coordinates as the screen knew them; scale if the decoded size differs
  const sx = width / i.width;
  const sy = height / i.height;
  const stroke = strokeWidthFor(width, height);
  g.lineCap = 'round';
  g.lineJoin = 'round';
  for (const m of i.marks) {
    g.strokeStyle = m.colour;
    g.fillStyle = m.colour;
    g.lineWidth = stroke;
    if (m.type === 'pen' && m.points.length > 0) {
      g.beginPath();
      m.points.forEach((p, k) => (k === 0 ? g.moveTo(p.x * sx, p.y * sy) : g.lineTo(p.x * sx, p.y * sy)));
      if (m.points.length === 1) g.lineTo(m.points[0].x * sx + 0.1, m.points[0].y * sy);
      g.stroke();
    } else if (m.type === 'arrow') {
      const from = { x: m.from.x * sx, y: m.from.y * sy };
      const to = { x: m.to.x * sx, y: m.to.y * sy };
      const [a, b] = arrowHead(from, to, stroke);
      g.beginPath();
      g.moveTo(from.x, from.y); g.lineTo(to.x, to.y);
      g.moveTo(a.x, a.y); g.lineTo(to.x, to.y); g.lineTo(b.x, b.y);
      g.stroke();
    } else if (m.type === 'label' && m.text.length > 0) {
      const at = m.at ?? defaultLabelAt(i.width, i.height);
      g.font = `bold ${labelSizeFor(width, height)}px sans-serif`;
      g.lineWidth = Math.max(3, Math.round(stroke * 0.8));
      g.strokeStyle = '#FFFFFF';
      g.strokeText(m.text, at.x * sx, at.y * sy);
      g.fillText(m.text, at.x * sx, at.y * sy);
    }
  }

  const blob: Blob = await new Promise((resolve, reject) => canvas.toBlob(b => (b !== null ? resolve(b) : reject(new Error('encode_failed'))), 'image/jpeg', 0.7));
  const bytes = new Uint8Array(await blob.arrayBuffer());
  let bin = '';
  for (let k = 0; k < bytes.length; k += 0x8000) bin += String.fromCharCode(...bytes.subarray(k, k + 0x8000));
  return { base64: btoa(bin), width, height };
}
