import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { provideRouter } from '@angular/router';
import { Preferences } from './preferences';
import { ViewOptions, ViewOptionsMenu } from './view-options';

/**
 * UX1 Round A: view options per person (UI Standard v2 rule 9.11; contract "shell/view-options.ts"): density, text
 * size (14, 15, 16, 18, 20; default 16) and theme (light, dark, device) applied to document.documentElement at once and
 * saved through Preferences (view.density, view.text_size, view.theme).
 *
 * contract assumption: ViewOptions exposes apply() (applies the stored values) and setDensity / setTextSize / setTheme
 * (apply at once and save through Preferences.set); "device" follows matchMedia('(prefers-color-scheme: dark)') including
 * its change event.
 */
class FakePreferences {
  readonly store = signal<Record<string, unknown>>({});
  readonly set = vi.fn((key: string, value: unknown) => this.store.update((s) => ({ ...s, [key]: value })));
  readonly load = vi.fn(async () => undefined);
  get<T>(key: string, fallback: T): T {
    const v = this.store()[key];
    return v === undefined ? fallback : (v as T);
  }
}

type Listener = (e: { matches: boolean }) => void;

function fakeMatchMedia(initial: boolean) {
  const listeners: Listener[] = [];
  const mql = {
    matches: initial,
    media: '(prefers-color-scheme: dark)',
    onchange: null,
    addEventListener: vi.fn((_: string, l: Listener) => listeners.push(l)),
    removeEventListener: vi.fn(),
    addListener: vi.fn((l: Listener) => listeners.push(l)),
    removeListener: vi.fn(),
    dispatchEvent: vi.fn(),
  };
  const fn = vi.fn(() => mql);
  return {
    fn,
    change(matches: boolean) {
      mql.matches = matches;
      for (const l of listeners) l({ matches });
    },
  };
}

const root = () => document.documentElement;

function textSizeIs(n: number): boolean {
  return root().classList.contains(`ww-text-${n}`) || root().style.fontSize === `${n}px`;
}

describe('ViewOptions (Standard 9.11)', () => {
  let prefs: FakePreferences;
  let originalMatchMedia: typeof window.matchMedia;

  function setup(stored: Record<string, unknown>, deviceDark = false) {
    const mm = fakeMatchMedia(deviceDark);
    window.matchMedia = mm.fn as unknown as typeof window.matchMedia;
    prefs = new FakePreferences();
    prefs.store.set(stored);
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([]), { provide: Preferences, useValue: prefs }],
    });
    const view = TestBed.inject(ViewOptions);
    view.apply();
    TestBed.tick();
    return { view, mm };
  }

  beforeEach(() => {
    originalMatchMedia = window.matchMedia;
  });

  afterEach(() => {
    window.matchMedia = originalMatchMedia;
    root().classList.remove('ww-compact', 'ww-dark', 'ww-text-14', 'ww-text-15', 'ww-text-16', 'ww-text-18', 'ww-text-20');
    root().style.fontSize = '';
  });

  it('defaults: comfortable, 16px, light', () => {
    setup({});
    expect(root().classList.contains('ww-compact')).toBe(false);
    expect(root().classList.contains('ww-dark')).toBe(false);
    expect(textSizeIs(16) || (!root().style.fontSize && ![14, 15, 18, 20].some(textSizeIs))).toBe(true);
  });

  it('applies the stored values: compact -> ww-compact, 18 -> text size 18, dark -> ww-dark', () => {
    setup({ 'view.density': 'compact', 'view.text_size': 18, 'view.theme': 'dark' });
    expect(root().classList.contains('ww-compact')).toBe(true);
    expect(textSizeIs(18)).toBe(true);
    expect(root().classList.contains('ww-dark')).toBe(true);
  });

  it('setDensity applies at once and saves view.density', () => {
    const { view } = setup({});
    view.setDensity('compact');
    TestBed.tick();
    expect(root().classList.contains('ww-compact')).toBe(true);
    expect(prefs.set).toHaveBeenCalledWith('view.density', 'compact');
    view.setDensity('comfortable');
    TestBed.tick();
    expect(root().classList.contains('ww-compact')).toBe(false);
  });

  it('setTextSize applies each of the 5 steps and saves view.text_size; only one size at a time', () => {
    const { view } = setup({});
    for (const n of [14, 15, 16, 18, 20] as const) {
      view.setTextSize(n);
      TestBed.tick();
      expect(textSizeIs(n)).toBe(true);
      for (const other of [14, 15, 18, 20].filter((o) => o !== n)) expect(root().classList.contains(`ww-text-${other}`)).toBe(false);
      expect(prefs.set).toHaveBeenCalledWith('view.text_size', n);
    }
  });

  it('setTheme dark / light toggles ww-dark and saves view.theme', () => {
    const { view } = setup({});
    view.setTheme('dark');
    TestBed.tick();
    expect(root().classList.contains('ww-dark')).toBe(true);
    expect(prefs.set).toHaveBeenCalledWith('view.theme', 'dark');
    view.setTheme('light');
    TestBed.tick();
    expect(root().classList.contains('ww-dark')).toBe(false);
  });

  it('device follows matchMedia(prefers-color-scheme: dark): dark when it matches', () => {
    const { mm } = setup({ 'view.theme': 'device' }, true);
    expect(mm.fn).toHaveBeenCalledWith('(prefers-color-scheme: dark)');
    expect(root().classList.contains('ww-dark')).toBe(true);
  });

  it('device follows matchMedia: light when it does not match', () => {
    setup({ 'view.theme': 'device' }, false);
    expect(root().classList.contains('ww-dark')).toBe(false);
  });

  it('device follows a change of the device setting while open', () => {
    const { mm } = setup({ 'view.theme': 'device' }, false);
    mm.change(true);
    TestBed.tick();
    expect(root().classList.contains('ww-dark')).toBe(true);
    mm.change(false);
    TestBed.tick();
    expect(root().classList.contains('ww-dark')).toBe(false);
  });

  it('an explicit light theme ignores a dark device', () => {
    const { mm } = setup({ 'view.theme': 'light' }, true);
    expect(root().classList.contains('ww-dark')).toBe(false);
    mm.change(true);
    TestBed.tick();
    expect(root().classList.contains('ww-dark')).toBe(false);
  });
});

describe('ViewOptionsMenu (Standard 9.11: reachable from the top bar)', () => {
  const originalMatchMedia = window.matchMedia;
  afterEach(() => {
    window.matchMedia = originalMatchMedia;
    root().classList.remove('ww-compact', 'ww-dark');
  });

  it('offers density, text size and colours with their labels, and choosing Dark applies it', () => {
    const prefs = new FakePreferences();
    window.matchMedia = fakeMatchMedia(false).fn as unknown as typeof window.matchMedia;
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([]), { provide: Preferences, useValue: prefs }] });
    const f = TestBed.createComponent(ViewOptionsMenu);
    f.detectChanges();
    const el: HTMLElement = f.nativeElement;
    const opener = [...el.querySelectorAll('button')].find((b) => (b.getAttribute('aria-label') ?? b.textContent ?? '').includes('View options'));
    if (opener) {
      opener.click();
      f.detectChanges();
    }
    const text = el.textContent ?? '';
    for (const word of ['Row density', 'Comfortable', 'Compact', 'Text size', 'Light', 'Dark', 'Follow device']) expect(text).toContain(word);

    const dark = [...el.querySelectorAll('button, label, [role="menuitemradio"], [role="radio"]')].find((b) => b.textContent?.trim() === 'Dark') as HTMLElement;
    expect(dark).toBeTruthy();
    dark.click();
    f.detectChanges();
    TestBed.tick();
    expect(prefs.set).toHaveBeenCalledWith('view.theme', 'dark');
    expect(root().classList.contains('ww-dark')).toBe(true);
  });
});
