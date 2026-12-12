// Run 8 WIRING ROUND W3 (MOB-11-AC4, K8-91 (3)): the geometry of the photo markup, shared by the on-screen marks
// (react-native-svg) and the flatten (view-shot on a device, an HTML canvas on the web target - flatten.ts). Marks are
// held in the PHOTO's own pixel coordinates, so the burned-in result matches what the technician saw at any size.
import type { MarkupEl } from './markup';

export type Pt = { x: number; y: number };

/** A label carries where it sits on the photo (top left unless the technician tapped a place in Text mode). */
export type DrawEl = MarkupEl & { at?: Pt };

/** Line width in photo pixels: thick enough to read on a phone and to survive JPEG 0.7. */
export function strokeWidthFor(width: number, height: number): number {
  return Math.max(4, Math.round(Math.max(width, height) * 0.008));
}

export function labelSizeFor(width: number, height: number): number {
  return Math.max(16, Math.round(Math.max(width, height) * 0.045));
}

export function defaultLabelAt(width: number, height: number): Pt {
  return { x: Math.round(width * 0.05), y: Math.round(height * 0.05 + labelSizeFor(width, height)) };
}

/** The two short lines of an arrow head at `to`, 25 degrees either side of the shaft. */
export function arrowHead(from: Pt, to: Pt, stroke: number): [Pt, Pt] {
  const angle = Math.atan2(to.y - from.y, to.x - from.x);
  const len = stroke * 5;
  const side = (a: number): Pt => ({ x: to.x - len * Math.cos(angle + a), y: to.y - len * Math.sin(angle + a) });
  return [side(Math.PI / 7), side(-Math.PI / 7)];
}

/** An SVG path for a pen stroke (M x y L x y ...). */
export function penPath(points: Pt[]): string {
  return points.map((p, i) => `${i === 0 ? 'M' : 'L'}${p.x.toFixed(1)} ${p.y.toFixed(1)}`).join(' ');
}
