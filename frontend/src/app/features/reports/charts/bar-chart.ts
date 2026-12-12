import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';

export interface BarChartBar {
  label: string;
  value: number | null;
}

const ROW = 28;
const LABEL_W = 160;
const W = 640;
const PAD_R = 72;

/**
 * Run 6 R3b BarChart (hand-written SVG; no chart library, R 2.10; lazy, used by the report viewer and the builder for a grouped result). One
 * horizontal bar per group with its value printed at the end (rule 9.3: the number is always text too); a group without a value draws no bar
 * and prints "-" (never 0). role="img" with a name; the table below the chart carries the same values.
 */
@Component({
  selector: 'ww-bar-chart',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;max-width:100%;min-width:0}
    svg{display:block;width:100%;height:auto;max-width:100%}
    .bar{fill:var(--ww-brand)}
    .lbl,.val{fill:var(--ww-ink);font-size:12px}
  `],
  template: `
    <svg role="img" [attr.aria-label]="label()" [attr.viewBox]="'0 0 ' + w + ' ' + height()" preserveAspectRatio="xMinYMin meet" focusable="false">
      @for (b of shapes(); track $index) {
        <text class="lbl" [attr.x]="labelW - 8" [attr.y]="b.y + 17" text-anchor="end">{{ b.label }}</text>
        @if (b.width !== null) { <rect class="bar" [attr.x]="labelW" [attr.y]="b.y + 5" [attr.width]="b.width" height="18" rx="2" /> }
        <text class="val" [attr.x]="labelW + (b.width ?? 0) + 6" [attr.y]="b.y + 17">{{ b.text }}</text>
      }
    </svg>
  `,
})
export class BarChart {
  readonly w = W;
  readonly labelW = LABEL_W;
  readonly bars = input<BarChartBar[]>([]);
  readonly label = input('');
  readonly format = input<(v: number) => string>((v) => String(v));

  readonly height = computed(() => Math.max(1, this.bars().length) * ROW + 4);

  readonly shapes = computed(() => {
    const list = this.bars();
    const max = Math.max(0, ...list.map((b) => (b.value !== null && Number.isFinite(b.value) ? Math.abs(b.value) : 0))) || 1;
    const room = W - LABEL_W - PAD_R;
    return list.map((b, i) => ({
      y: i * ROW,
      label: b.label.length > 22 ? `${b.label.slice(0, 21)}…` : b.label,
      width: b.value === null || !Number.isFinite(b.value) ? null : Math.max(1, (Math.abs(b.value) / max) * room),
      text: b.value === null || !Number.isFinite(b.value) ? '-' : this.format()(b.value),
    }));
  });
}
