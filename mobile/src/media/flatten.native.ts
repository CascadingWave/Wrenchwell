// Run 8 WIRING ROUND W3 (MOB-11-AC4, K8-91 (3)): the DEVICE flatten - react-native-view-shot captureRef of the markup
// view (the photo with its react-native-svg marks) at the photo's own pixel size, JPEG 0.7, answered as base64 so no
// plaintext capture file is ever written. The burned-in pixels on a real device are an owed device check (Gate 5); the
// web target flattens in a canvas (flatten.ts).
import type { RefObject } from 'react';
import { captureRef } from 'react-native-view-shot';
import type { DrawEl } from './markupDraw';

export type FlattenInput = { base64: string; mime: string; width: number; height: number; marks: DrawEl[]; view?: RefObject<unknown> };

export async function flattenAsync(i: FlattenInput): Promise<{ base64: string; width: number; height: number }> {
  if (i.view?.current == null) throw new Error('markup_view_missing');
  const base64 = await captureRef(i.view as RefObject<never>, { format: 'jpg', quality: 0.7, result: 'base64', width: i.width, height: i.height });
  return { base64, width: i.width, height: i.height };
}
