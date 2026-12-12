// Run 8 (Addendum 2.1, patterns-applied section 14, MS1): the --ww-* tokens of design/ui-spec/assets/mockups.css
// re-expressed for React Native StyleSheet. Values are COPIED from the UI Standard, never invented. Status is never
// shown by colour alone: every status carries its label (R8-20).
export const Color = {
  brand: '#C7C4F0',
  brandDark: '#2A2970',
  brandStrong: '#3F3D9E',
  tint: '#F1F0FB',
  page: '#FAFAFD',
  surface: '#FFFFFF',
  border: '#DCDCE4',
  controlBorder: '#6E6C9A',
  ink: '#1F1F2E',
  mid: '#4B4B60',
  muted: '#62627A',
  success: '#1E7A45',
  warning: '#9A4F00',
  danger: '#B3261E',
  info: '#1F5FA8',
  chipSuccessFg: '#14532D', chipSuccessBg: '#DDF3E4',
  chipWarningFg: '#6B3A00', chipWarningBg: '#FFF0D1',
  chipDangerFg: '#7A1712', chipDangerBg: '#FBDDDA',
  chipInfoFg: '#17497F', chipInfoBg: '#DCEAFB',
  chipNeutralFg: '#3C3C52', chipNeutralBg: '#ECECF3',
  focus: '#2A2970',
  primaryBg: '#C7C4F0', primaryFg: '#2A2970', primaryBorder: '#6E6C9A',
} as const;

// MS1: targets 48 dp (56 glove), spacing 8 dp grid; MOB-15 usability baseline (WCAG N/A by P3)
export const Size = {
  target: 48,
  targetGlove: 56,
  s1: 4, s2: 8, s3: 12, s4: 16, s5: 24, s6: 32,
  radius: 6,
  radiusLarge: 10,
} as const;

export const Font = {
  body: 16, // 16 px body minimum
  critical: 18, // critical actions
  heading: 20,
  caption: 13, // caption floor per patterns-applied 14 (12 px absolute floor)
} as const;
