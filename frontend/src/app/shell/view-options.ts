import { ChangeDetectionStrategy, Component, ElementRef, Injectable, effect, inject, signal } from '@angular/core';
import { shl } from '../core/strings/shell';
import { Icon, IconName } from './icons';
import { Preferences } from './preferences';

export type Density = 'comfortable' | 'compact';
export type Theme = 'light' | 'dark' | 'device';
export const TEXT_SIZES = [14, 15, 16, 18, 20] as const;
export type TextSize = (typeof TEXT_SIZES)[number];

/**
 * View options per person (UX1; UI Standard v2 rule 9.11): row density, text size (5 steps, default 16px) and colours
 * (light, dark, follow device). Applied to <html> at once (ww-compact, ww-text-N, ww-dark; the dark tokens of Standard 1b
 * live under :root.ww-dark) and remembered per person through Preferences.
 */
@Injectable({ providedIn: 'root' })
export class ViewOptions {
  private readonly prefs = inject(Preferences);
  private readonly deviceDark = signal(false);

  readonly density = () => this.prefs.get<Density>('view.density', 'comfortable');
  readonly textSize = () => this.prefs.get<TextSize>('view.text_size', 16);
  readonly theme = () => this.prefs.get<Theme>('view.theme', 'light');

  constructor() {
    if (typeof window !== 'undefined' && typeof window.matchMedia === 'function') {
      const mql = window.matchMedia('(prefers-color-scheme: dark)');
      this.deviceDark.set(mql.matches);
      const onChange = (e: { matches: boolean }) => this.deviceDark.set(e.matches);
      if (typeof mql.addEventListener === 'function') mql.addEventListener('change', onChange);
      else mql.addListener?.(onChange);
    }
    effect(() => this.paint(this.density(), this.textSize(), this.theme(), this.deviceDark()));
  }

  /** Applies the stored values now (also done by an effect whenever they change). */
  apply(): void {
    this.paint(this.density(), this.textSize(), this.theme(), this.deviceDark());
  }

  setDensity(d: Density): void {
    this.prefs.set('view.density', d);
    this.apply();
  }

  setTextSize(n: TextSize): void {
    this.prefs.set('view.text_size', n);
    this.apply();
  }

  setTheme(t: Theme): void {
    this.prefs.set('view.theme', t);
    this.apply();
  }

  private paint(density: Density, size: number, theme: Theme, deviceDark: boolean): void {
    if (typeof document === 'undefined') return;
    const c = document.documentElement.classList;
    c.toggle('ww-compact', density === 'compact');
    for (const n of TEXT_SIZES) c.toggle(`ww-text-${n}`, n === size);
    if (!TEXT_SIZES.includes(size as TextSize)) c.add('ww-text-16');
    c.toggle('ww-dark', theme === 'dark' || (theme === 'device' && deviceDark));
  }
}

let menuSeq = 0;

/** The top-bar "View options" button and its popover (scr-shell-usability; rule 9.11). */
@Component({
  selector: 'ww-view-options',
  imports: [Icon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'ww-popwrap', '(document:click)': 'outside($event)', '(keydown.escape)': 'close(true)' },
  template: `
    <button type="button" class="ww-iconbtn" #opener [attr.aria-label]="s.button" [attr.aria-expanded]="open()" [attr.aria-controls]="id" [title]="s.button" (click)="toggle()">
      <ww-icon name="sliders" />
    </button>
    <div class="ww-pop ww-viewopts" [id]="id" role="dialog" [attr.aria-labelledby]="id + '-h'" [hidden]="!open()">
      <div class="ww-pop-head"><h2 [id]="id + '-h'" tabindex="-1">{{ s.title }}</h2></div>
      <fieldset><legend>{{ s.density }}</legend>
        <div class="ww-seg">
          @for (o of densities; track o.value) {
            <label><input type="radio" [name]="id + '-d'" [checked]="view.density() === o.value" (change)="view.setDensity(o.value)" /><ww-icon [name]="o.icon" cls="ww-ico--sm" />{{ o.label }}</label>
          }
        </div>
      </fieldset>
      <fieldset><legend>{{ s.textSize }}</legend>
        <div class="ww-seg">
          @for (n of sizes; track n) {
            <label><input type="radio" [name]="id + '-t'" [checked]="view.textSize() === n" (change)="view.setTextSize(n)" [attr.aria-label]="n + 'px'" /><span [style.font-size.px]="n">{{ n }}</span></label>
          }
        </div>
      </fieldset>
      <fieldset><legend>{{ s.theme }}</legend>
        <div class="ww-seg">
          @for (o of themes; track o.value) {
            <label><input type="radio" [name]="id + '-c'" [checked]="view.theme() === o.value" (change)="view.setTheme(o.value)" /><ww-icon [name]="o.icon" cls="ww-ico--sm" />{{ o.label }}</label>
          }
        </div>
      </fieldset>
      <p class="ww-hint">{{ s.note }}</p>
    </div>
  `,
})
export class ViewOptionsMenu {
  readonly s = shl.view;
  readonly view = inject(ViewOptions);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);
  readonly id = `ww-view-${++menuSeq}`;
  readonly open = signal(false);
  readonly sizes = TEXT_SIZES;
  readonly densities: { value: Density; label: string; icon: IconName }[] = [
    { value: 'comfortable', label: shl.view.comfortable, icon: 'dens' },
    { value: 'compact', label: shl.view.compact, icon: 'menu' },
  ];
  readonly themes: { value: Theme; label: string; icon: IconName }[] = [
    { value: 'light', label: shl.view.light, icon: 'sun' },
    { value: 'dark', label: shl.view.dark, icon: 'moon' },
    { value: 'device', label: shl.view.device, icon: 'monitor' },
  ];

  toggle(): void {
    this.open.set(!this.open());
    if (this.open()) setTimeout(() => this.host.nativeElement.querySelector<HTMLElement>(`#${this.id}-h`)?.focus());
  }

  close(returnFocus: boolean): void {
    if (!this.open()) return;
    this.open.set(false);
    if (returnFocus) this.host.nativeElement.querySelector<HTMLElement>('button.ww-iconbtn')?.focus();
  }

  outside(e: Event): void {
    if (this.open() && !this.host.nativeElement.contains(e.target as Node)) this.close(false);
  }
}
