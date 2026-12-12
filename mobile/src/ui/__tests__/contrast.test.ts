// Run 8 R3a MOB-15-AC2 contrast from tokens (QA Engineer, tests first, RED until src/ui/contrast exists).
// Contract P9 in src/testing/r3Contract.ts: contrast(fg, bg) computes the WCAG relative-luminance ratio for
// '#RRGGBB'. The pairs below are the src/ui/tokens.ts text and border pairs as the screens use them; the values
// were verified computable to >= 4.5:1 / >= 3:1 before pinning (QA report). Build quality, not a WCAG gate (P3).
// Red reason today: "not implemented: ../contrast arrives in R3 (MOB-15)".
import { Color } from '../tokens';
import { load, type ContrastModule } from '../../testing/r3Contract';

const C = () => load<ContrastModule>('../ui/contrast', 'MOB-15');

test('the calculator is the WCAG one: white on black is 21:1, a colour against itself is 1:1, order does not matter', () => {
  const { contrast } = C();
  expect(contrast('#FFFFFF', '#000000')).toBeCloseTo(21, 1);
  expect(contrast('#2A2970', '#2A2970')).toBeCloseTo(1, 3);
  expect(contrast(Color.ink, Color.surface)).toBeCloseTo(contrast(Color.surface, Color.ink), 5);
});

describe('MOB-15-AC2 text pairs reach 4.5:1', () => {
  const textPairs: Array<[string, string, string]> = [
    ['ink on surface', Color.ink, Color.surface],
    ['ink on page', Color.ink, Color.page],
    ['ink on tint', Color.ink, Color.tint],
    ['mid on surface', Color.mid, Color.surface],
    ['muted on surface', Color.muted, Color.surface],
    ['primary button label', Color.primaryFg, Color.primaryBg],
    ['success chip', Color.chipSuccessFg, Color.chipSuccessBg],
    ['warning chip', Color.chipWarningFg, Color.chipWarningBg],
    ['danger chip', Color.chipDangerFg, Color.chipDangerBg],
    ['info chip', Color.chipInfoFg, Color.chipInfoBg],
    ['neutral chip', Color.chipNeutralFg, Color.chipNeutralBg],
    ['success text on surface', Color.success, Color.surface],
    ['warning text on surface', Color.warning, Color.surface],
    ['danger text on surface', Color.danger, Color.surface],
    ['info text on surface', Color.info, Color.surface],
  ];

  test.each(textPairs)('%s is at least 4.5:1', (_name, fg, bg) => {
    expect(C().contrast(fg, bg)).toBeGreaterThanOrEqual(4.5);
  });
});

describe('MOB-15-AC2 control borders reach 3:1 against their surface', () => {
  const borderPairs: Array<[string, string, string]> = [
    ['control border on surface', Color.controlBorder, Color.surface],
    ['control border on page', Color.controlBorder, Color.page],
    ['primary button border on surface', Color.primaryBorder, Color.surface],
    ['focus ring on surface', Color.focus, Color.surface],
    ['focus ring on page', Color.focus, Color.page],
  ];

  test.each(borderPairs)('%s is at least 3:1', (_name, fg, bg) => {
    expect(C().contrast(fg, bg)).toBeGreaterThanOrEqual(3);
  });
});
