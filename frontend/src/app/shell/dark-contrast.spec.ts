// contract assumption: the Angular unit-test builder bundles specs with esbuild, which supports the text loader import
// attribute, so the stylesheet is read as a string at build time (no node:fs, and @types/node is not installed). If the
// builder ever refuses this import, read the file with node:fs from process.cwd() + '/src/styles/ww.css' instead.
// @ts-ignore - a .css module has no type declaration; the text loader makes it a string
import WW_CSS from '../../styles/ww.css' with { loader: 'text' };

/**
 * UX1 Round A: colour tokens and contrast (UI Standard v2 sections 1 and 1b; contract "Tokens"): frontend/src/styles/ww.css
 * holds the light tokens on :root and the dark tokens under :root.ww-dark (same --ww-* names). Every pair in the
 * Standard's contrast tables is computed from the token values in the file with the WCAG relative-luminance ratio:
 * text 4.5:1, non-text (control border, focus ring, solid status icons on chip tints, button and badge edges) 3:1.
 * Light pairs the Standard marks "do not use" are skipped (they are forbidden, not required to pass).
 */
const css: string = String(WW_CSS);

type Tokens = Record<string, string>;

function parseBlocks(text: string): { selectors: string[]; body: string }[] {
  const clean = text.replace(/\/\*[\s\S]*?\*\//g, '');
  const out: { selectors: string[]; body: string }[] = [];
  const re = /([^{}]+)\{([^{}]*)\}/g;
  let m: RegExpExecArray | null;
  while ((m = re.exec(clean))) out.push({ selectors: m[1].split(',').map((s) => s.trim()), body: m[2] });
  return out;
}

function declarations(body: string): Tokens {
  const t: Tokens = {};
  for (const d of body.split(';')) {
    const i = d.indexOf(':');
    if (i < 0) continue;
    const name = d.slice(0, i).trim();
    if (name.startsWith('--ww-')) t[name] = d.slice(i + 1).trim();
  }
  return t;
}

function tokens(mode: 'light' | 'dark'): Tokens {
  const blocks = parseBlocks(css);
  const light: Tokens = {};
  for (const b of blocks) if (b.selectors.includes(':root')) Object.assign(light, declarations(b.body));
  if (mode === 'light') return light;
  const dark: Tokens = { ...light };
  for (const b of blocks) if (b.selectors.some((s) => s === ':root.ww-dark' || s === 'html.ww-dark')) Object.assign(dark, declarations(b.body));
  return dark;
}

function darkOnly(): Tokens {
  const out: Tokens = {};
  for (const b of parseBlocks(css)) if (b.selectors.some((s) => s === ':root.ww-dark' || s === 'html.ww-dark')) Object.assign(out, declarations(b.body));
  return out;
}

function resolve(t: Tokens, name: string, depth = 0): string {
  const raw = t[`--ww-${name}`];
  if (raw === undefined) throw new Error(`token --ww-${name} is not defined`);
  const v = raw.match(/^var\(\s*--ww-([a-z0-9-]+)\s*\)$/i);
  if (v && depth < 5) return resolve(t, v[1], depth + 1);
  return raw;
}

function rgb(hex: string): [number, number, number] {
  let h = hex.trim().replace('#', '');
  if (h.length === 3) h = [...h].map((c) => c + c).join('');
  if (!/^[0-9a-f]{6}$/i.test(h)) throw new Error(`not a #rrggbb colour: ${hex}`);
  return [0, 2, 4].map((i) => parseInt(h.slice(i, i + 2), 16)) as [number, number, number];
}

function luminance(hex: string): number {
  const [r, g, b] = rgb(hex).map((c) => {
    const s = c / 255;
    return s <= 0.03928 ? s / 12.92 : Math.pow((s + 0.055) / 1.055, 2.4);
  });
  return 0.2126 * r + 0.7152 * g + 0.0722 * b;
}

function ratio(a: string, b: string): number {
  const [l1, l2] = [luminance(a), luminance(b)].sort((x, y) => y - x);
  return (l1 + 0.05) / (l2 + 0.05);
}

type Pair = [fg: string, bg: string, min: number];

const TEXT_FG = ['ink', 'mid', 'muted', 'brand-strong', 'brand-dark', 'info', 'success', 'warning', 'danger'];
const CHIPS = ['success', 'warning', 'danger', 'info', 'neutral'];
const TILES = [1, 2, 3, 4, 5, 6].map((n) => `tile-${n}`);

/** Section 1 table: "do not use" pairings are skipped. */
const LIGHT_FORBIDDEN = new Set(['muted/brand', 'info/brand', 'success/sidebar', 'success/brand', 'warning/brand', 'danger/brand']);

function lightPairs(): Pair[] {
  const pairs: Pair[] = [];
  for (const fg of TEXT_FG) for (const bg of ['surface', 'page', 'tint', 'sidebar', 'brand']) if (!LIGHT_FORBIDDEN.has(`${fg}/${bg}`)) pairs.push([fg, bg, 4.5]);
  for (const c of CHIPS) pairs.push([`chip-${c}-fg`, `chip-${c}-bg`, 4.5]);
  pairs.push(['brand-dark', 'nav-active', 4.5], ['ink', 'nav-active', 4.5]);
  for (const bg of ['surface', 'page', 'tint']) pairs.push(['control-border', bg, 3.0]);
  for (const bg of ['surface', 'brand', 'sidebar']) pairs.push(['focus', bg, 3.0]);
  for (const c of ['success', 'danger', 'warning', 'info']) pairs.push([c, `chip-${c}-bg`, 3.0]); // solid status icons on their chip tint
  for (const t of TILES) pairs.push(['ink', t, 4.5]);
  pairs.push(['count-fg', 'count-bg', 4.5], ['count-bg', 'brand', 3.0]);
  pairs.push(['toast-fg', 'toast-bg', 4.5], ['toast-link', 'toast-bg', 4.5]);
  pairs.push(['primary-fg', 'primary-bg', 4.5], ['primary-border', 'surface', 3.0]);
  return pairs;
}

function darkPairs(): Pair[] {
  const pairs: Pair[] = [];
  const bgs = ['surface', 'page', 'tint', 'sidebar', 'brand', 'nav-active'];
  for (const fg of TEXT_FG) for (const bg of bgs) pairs.push([fg, bg, 4.5]);
  for (const bg of bgs) pairs.push(['control-border', bg, 3.0], ['focus', bg, 3.0]);
  for (const c of CHIPS) pairs.push([`chip-${c}-fg`, `chip-${c}-bg`, 4.5]);
  pairs.push(['primary-fg', 'primary-bg', 4.5], ['primary-bg', 'surface', 3.0]);
  pairs.push(['count-fg', 'count-bg', 4.5], ['count-bg', 'brand', 3.0]);
  pairs.push(['toast-fg', 'toast-bg', 4.5], ['toast-link', 'toast-bg', 4.5]);
  for (const t of TILES) pairs.push(['ink', t, 4.5]);
  return pairs;
}

/** The values of Standard sections 1 and 1b (and the 9.1 light tiles, 1b button/badge/toast). */
const LIGHT_VALUES: Record<string, string> = {
  brand: '#C7C4F0', 'brand-dark': '#2A2970', 'brand-strong': '#3F3D9E', tint: '#F1F0FB', 'nav-active': '#D9D6F6',
  page: '#FAFAFD', surface: '#FFFFFF', sidebar: '#E9E7F8', border: '#DCDCE4', 'control-border': '#6E6C9A',
  ink: '#1F1F2E', mid: '#4B4B60', muted: '#62627A', success: '#1E7A45', warning: '#9A4F00', danger: '#B3261E', info: '#1F5FA8',
  'chip-success-fg': '#14532D', 'chip-success-bg': '#DDF3E4', 'chip-warning-fg': '#6B3A00', 'chip-warning-bg': '#FFF0D1',
  'chip-danger-fg': '#7A1712', 'chip-danger-bg': '#FBDDDA', 'chip-info-fg': '#17497F', 'chip-info-bg': '#DCEAFB',
  'chip-neutral-fg': '#3C3C52', 'chip-neutral-bg': '#ECECF3', focus: '#2A2970',
  'tile-1': '#D8E8FF', 'tile-2': '#FFE3C8', 'tile-3': '#D6F2E0', 'tile-4': '#F6D9EE', 'tile-5': '#FFF1B8', 'tile-6': '#E3DCFF',
  'count-bg': '#B3261E', 'count-fg': '#FFFFFF', 'toast-bg': '#2A2970', 'toast-fg': '#FFFFFF', 'toast-link': '#D4CFFF',
};

const DARK_VALUES: Record<string, string> = {
  page: '#141232', surface: '#1B1840', tint: '#241F52', sidebar: '#1E1A46', brand: '#2C2766', 'nav-active': '#34306F', border: '#3A3578',
  'control-border': '#8C86C9', ink: '#EDEBFF', mid: '#D2CEF5', muted: '#B6B0E6', 'brand-strong': '#B9B2FF', 'brand-dark': '#D4CFFF', focus: '#D4CFFF',
  success: '#6FD39A', warning: '#F2B65C', danger: '#FF8A80', info: '#8DB8FF',
  'chip-success-fg': '#C9F3D8', 'chip-success-bg': '#1E4D33', 'chip-warning-fg': '#FFEDA8', 'chip-warning-bg': '#5A4A12',
  'chip-danger-fg': '#FFD2CC', 'chip-danger-bg': '#5E2424', 'chip-info-fg': '#CFE2FF', 'chip-info-bg': '#1F3C6E',
  'chip-neutral-fg': '#E3E1F5', 'chip-neutral-bg': '#3A3758', 'primary-fg': '#141232', 'primary-bg': '#B9B2FF',
  'count-fg': '#141232', 'count-bg': '#FF8A80', 'toast-fg': '#141232', 'toast-bg': '#D4CFFF',
  'tile-1': '#1F3C6E', 'tile-2': '#5A3A1C', 'tile-3': '#1E4D33', 'tile-4': '#5A2450', 'tile-5': '#5A4A12', 'tile-6': '#3D3380',
};

describe('ratio (WCAG relative luminance)', () => {
  it('matches the Standard figures for known pairs', () => {
    expect(ratio('#000000', '#FFFFFF')).toBeCloseTo(21, 1);
    expect(ratio('#1F1F2E', '#FFFFFF')).toBeCloseTo(16.23, 1); // ink on white, section 1
    expect(ratio('#62627A', '#C7C4F0')).toBeCloseTo(3.55, 1); // muted on brand ("do not use")
    expect(ratio('#EDEBFF', '#1B1840')).toBeCloseTo(14.33, 1); // dark ink on surface, section 1b
    expect(ratio('#8C86C9', '#34306F')).toBeCloseTo(3.54, 1); // dark control border on active
  });
});

describe('ww.css tokens (Standard 1 and 1b)', () => {
  it('the stylesheet was read and has a :root block and a :root.ww-dark block', () => {
    expect(css.length).toBeGreaterThan(100);
    expect(Object.keys(tokens('light')).length).toBeGreaterThan(20);
    expect(Object.keys(darkOnly()).length).toBeGreaterThan(20);
  });

  it('light tokens on :root hold the section 1 values', () => {
    const t = tokens('light');
    for (const [name, hex] of Object.entries(LIGHT_VALUES)) expect(`${name} ${resolve(t, name).toUpperCase()}`).toBe(`${name} ${hex}`);
  });

  it('dark tokens are defined under :root.ww-dark with the section 1b values (same names)', () => {
    const own = darkOnly();
    const t = tokens('dark');
    for (const [name, hex] of Object.entries(DARK_VALUES)) {
      expect(own[`--ww-${name}`], `--ww-${name} must be set under :root.ww-dark`).toBeDefined();
      expect(`${name} ${resolve(t, name).toUpperCase()}`).toBe(`${name} ${hex}`);
    }
  });
});

describe('contrast, light mode (Standard section 1 table)', () => {
  const t = tokens('light');
  for (const [fg, bg, min] of lightPairs()) {
    it(`${fg} on ${bg} >= ${min}`, () => {
      const r = ratio(resolve(t, fg), resolve(t, bg));
      expect(r, `${fg} ${resolve(t, fg)} on ${bg} ${resolve(t, bg)} = ${r.toFixed(2)}`).toBeGreaterThanOrEqual(min);
    });
  }
});

describe('contrast, dark mode (Standard section 1b table)', () => {
  const t = tokens('dark');
  for (const [fg, bg, min] of darkPairs()) {
    it(`${fg} on ${bg} >= ${min}`, () => {
      const r = ratio(resolve(t, fg), resolve(t, bg));
      expect(r, `${fg} ${resolve(t, fg)} on ${bg} ${resolve(t, bg)} = ${r.toFixed(2)}`).toBeGreaterThanOrEqual(min);
    });
  }
});
