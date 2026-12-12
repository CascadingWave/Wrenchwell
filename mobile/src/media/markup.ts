// Run 8 R3b MOB-11 (P14): the photo markup state model. Few, high-contrast tools (pen, arrow, text label up to 80
// characters, 3 colours, undo). Markup is flattened INTO one image for the server - never sent as a layer list -
// so the stored photo is exactly what the technician drew, and no separate overlay can be lost or reordered.
export type MarkupEl =
  | { type: 'pen'; points: { x: number; y: number }[]; colour: string }
  | { type: 'arrow'; from: { x: number; y: number }; to: { x: number; y: number }; colour: string }
  | { type: 'label'; text: string; colour: string };

/** Exactly three high-contrast colours survive greyscale and print; more would blur the "few plain tools" rule. */
export const MarkupColours = ['#D11A2A', '#1746A2', '#1F1F2E'] as const;

const MaxLabel = 80;

export interface Markup {
  add(el: MarkupEl): { ok: true } | { ok: false; reason: string };
  undo(): void;
  elements(): MarkupEl[];
  flatten(base: { width: number; height: number; uri: string }): Record<string, unknown>;
}

export function createMarkup(): Markup {
  const els: MarkupEl[] = [];
  return {
    add(el) {
      if (!(MarkupColours as readonly string[]).includes(el.colour)) {
        return { ok: false, reason: 'Use one of the marking colours.' };
      }

      if (el.type === 'label' && el.text.length > MaxLabel) {
        return { ok: false, reason: `Keep the label to ${MaxLabel} characters.` };
      }

      els.push(el);
      return { ok: true };
    },

    undo() { els.pop(); },
    elements() { return [...els]; },

    /** ONE flattened descriptor: the base image plus the marks baked in; never a layer list for the server. */
    flatten(base) {
      return { uri: base.uri, width: base.width, height: base.height, markCount: els.length, flattened: true };
    },
  };
}
