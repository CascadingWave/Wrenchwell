// Run 8 R3a MOB-15 (R8-38): the WCAG contrast arithmetic as BUILD QUALITY (P3: WCAG is not a target; the numbers
// are). Text pairs hold 4.5:1 and control borders 3:1; the token test pins every pair so screens cannot drift.
export function contrast(fg: string, bg: string): number {
  const l1 = luminance(fg);
  const l2 = luminance(bg);
  const lighter = Math.max(l1, l2);
  const darker = Math.min(l1, l2);
  return (lighter + 0.05) / (darker + 0.05);
}

function luminance(hex: string): number {
  const value = hex.replace('#', '');
  const r = channel(parseInt(value.slice(0, 2), 16) / 255);
  const g = channel(parseInt(value.slice(2, 4), 16) / 255);
  const b = channel(parseInt(value.slice(4, 6), 16) / 255);
  return 0.2126 * r + 0.7152 * g + 0.0722 * b;
}

function channel(c: number): number {
  return c <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4;
}
