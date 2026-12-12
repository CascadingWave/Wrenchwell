import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';

const W = 160;
const H = 40;
const PAD = 4;

/**
 * Run 6 R3b Sparkline (hand-written SVG; no chart library, R 2.10; lazy, used by the dashboard tiles). One 2px line over the periods; a period
 * without a value is a gap (never drawn as 0); the last value has a dot. role="img" with the name the tile gives it; the figure itself is
 * printed beside it, so the chart is never the only carrier of the value (rule 9.3).
 */
@Component({
  selector: 'ww-sparkline',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;max-width:100%;min-width:0}
    svg{display:block;width:100%;max-width:200px;height:auto}
    .ln{fill:none;stroke:var(--ww-brand);stroke-width:2;stroke-linejoin:round;stroke-linecap:round}
    .pt{fill:var(--ww-brand)}
  `],
  template: `
    <svg role="img" [attr.aria-label]="label()" [attr.viewBox]="'0 0 ' + w + ' ' + h" preserveAspectRatio="xMidYMid meet" focusable="false">
      <path class="ln" [attr.d]="path()" />
      @if (last(); as p) { <circle class="pt" [attr.cx]="p.x" [attr.cy]="p.y" r="3" /> }
    </svg>
  `,
})
export class Sparkline {
  readonly w = W;
  readonly h = H;
  /** The values in period order; null = no data for the period (a gap). */
  readonly values = input<(number | null)[]>([]);
  readonly label = input('');

  private readonly points = computed(() => {
    const v = this.values();
    const nums = v.filter((x): x is number => x !== null && Number.isFinite(x));
    if (!nums.length) return [] as ({ x: number; y: number } | null)[];
    const lo = Math.min(...nums);
    const hi = Math.max(...nums);
    const span = hi - lo || 1;
    const step = v.length > 1 ? (W - 2 * PAD) / (v.length - 1) : 0;
    return v.map((x, i) => (x === null || !Number.isFinite(x) ? null : { x: PAD + i * step, y: H - PAD - ((x - lo) / span) * (H - 2 * PAD) }));
  });

  readonly path = computed(() => {
    let d = '';
    let pen = false;
    for (const p of this.points()) {
      if (!p) {
        pen = false;
        continue;
      }
      d += `${pen ? 'L' : 'M'}${p.x.toFixed(1)} ${p.y.toFixed(1)} `;
      pen = true;
    }
    return d.trim();
  });

  readonly last = computed(() => [...this.points()].reverse().find((p) => !!p) ?? null);
}
