import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';

/** One period of the chart: its label (the period start), the value (null = no data, a gap) and the target in force for it (null = none). */
export interface TrendChartPoint {
  label: string;
  value: number | null;
  target: number | null;
  /** The tooltip of the point (period, value, version). */
  title: string;
}

/** A definition change marker: drawn at the first period on or after its date (C-04). */
export interface TrendChartMarker {
  index: number;
  label: string;
}

const W = 640;
const H = 240;
const PAD = { l: 48, r: 16, t: 16, b: 32 };

/**
 * Run 6 R1b TrendChart (hand-written SVG; no chart library, R 2.10; lazy, used only by scr-kpi-trend). One value series (2px line, 8px point
 * markers with a native tooltip, gaps where a period has no data, never drawn as 0), the target as a dashed step line when one exists, and a
 * dotted vertical line per definition change. role="img" with a name; the table "Values behind the chart" on the page carries the same values.
 * Selector contract: [data-series="value"], [data-series="target"], [data-series="marker"]. Colours come from the --ww-* tokens.
 */
@Component({
  selector: 'ww-trend-chart',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;max-width:100%;min-width:0}
    svg{display:block;width:100%;height:auto;max-width:100%}
    .grid{stroke:var(--ww-border);stroke-width:1}
    .axis{fill:var(--ww-mid);font-size:12px}
    .val{fill:none;stroke:var(--ww-brand);stroke-width:2;stroke-linejoin:round;stroke-linecap:round}
    .pt{fill:var(--ww-brand);stroke:var(--ww-surface);stroke-width:2}
    .tgt{fill:none;stroke:var(--ww-ink);stroke-width:2;stroke-dasharray:6 4}
    .mk{stroke:var(--ww-mid);stroke-width:1.5;stroke-dasharray:2 3}
    .mk-t{fill:var(--ww-mid);font-size:12px}
    .legend{display:flex;flex-wrap:wrap;gap:var(--ww-s3);font-size:13px;color:var(--ww-mid);margin-top:var(--ww-s1)}
    .sw{display:inline-block;width:18px;height:0;border-top:2px solid var(--ww-brand);vertical-align:middle;margin-inline-end:6px}
    .sw-t{border-top:2px dashed var(--ww-ink)}
  `],
  template: `
    <svg role="img" [attr.aria-label]="label()" [attr.viewBox]="'0 0 ' + w + ' ' + h" preserveAspectRatio="xMidYMid meet" focusable="false">
      @for (g of grid(); track g.y) {
        <line class="grid" [attr.x1]="pad.l" [attr.x2]="w - pad.r" [attr.y1]="g.y" [attr.y2]="g.y" />
        <text class="axis" [attr.x]="pad.l - 6" [attr.y]="g.y + 4" text-anchor="end">{{ g.text }}</text>
      }
      @for (x of xLabels(); track x.i) { <text class="axis" [attr.x]="x.x" [attr.y]="h - 10" [attr.text-anchor]="x.anchor">{{ x.text }}</text> }
      @if (targetPath(); as tp) { <path class="tgt" data-series="target" [attr.d]="tp" /> }
      @for (m of markerLines(); track m.index) {
        <g data-series="marker"><line class="mk" [attr.x1]="m.x" [attr.x2]="m.x" [attr.y1]="pad.t" [attr.y2]="h - pad.b" />
          <text class="mk-t" [attr.x]="m.x + 4" [attr.y]="pad.t + 10">{{ m.label }}</text></g>
      }
      <path class="val" data-series="value" [attr.d]="valuePath()" />
      @for (p of dots(); track p.i) { <circle class="pt" [attr.cx]="p.x" [attr.cy]="p.y" r="4"><title>{{ p.title }}</title></circle> }
    </svg>
    @if (targetPath()) {
      <div class="legend" aria-hidden="true"><span><span class="sw"></span>{{ valueLegend() }}</span><span><span class="sw sw-t"></span>{{ targetLegend() }}</span></div>
    }
  `,
})
export class TrendChart {
  readonly w = W;
  readonly h = H;
  readonly pad = PAD;
  readonly points = input<TrendChartPoint[]>([]);
  readonly markers = input<TrendChartMarker[]>([]);
  readonly label = input('');
  readonly valueLegend = input('Value');
  readonly targetLegend = input('Target');
  /** Formats a y-axis value (the KPI's unit). */
  readonly format = input<(v: number) => string>((v) => String(v));

  private readonly range = computed(() => {
    const vals = this.points().flatMap((p) => [p.value, p.target]).filter((v): v is number => v !== null && Number.isFinite(v));
    if (!vals.length) return { lo: 0, hi: 1 };
    let lo = Math.min(...vals);
    let hi = Math.max(...vals);
    if (lo === hi) {
      lo -= Math.abs(lo) * 0.1 || 1;
      hi += Math.abs(hi) * 0.1 || 1;
    }
    const padY = (hi - lo) * 0.1;
    return { lo: lo >= 0 && lo - padY < 0 ? 0 : lo - padY, hi: hi + padY };
  });

  private x(i: number): number {
    const n = this.points().length;
    const span = W - PAD.l - PAD.r;
    return n <= 1 ? PAD.l + span / 2 : PAD.l + (span * i) / (n - 1);
  }

  private y(v: number): number {
    const { lo, hi } = this.range();
    return PAD.t + (H - PAD.t - PAD.b) * (1 - (v - lo) / (hi - lo));
  }

  readonly grid = computed(() => {
    const { lo, hi } = this.range();
    return [0, 1, 2, 3].map((k) => {
      const v = lo + ((hi - lo) * k) / 3;
      return { y: this.y(v), text: this.format()(Math.round(v * 100) / 100) };
    });
  });

  readonly xLabels = computed(() => {
    const pts = this.points();
    if (!pts.length) return [];
    const idx = pts.length === 1 ? [0] : [0, pts.length - 1];
    return idx.map((i) => ({ i, x: this.x(i), text: pts[i].label, anchor: pts.length === 1 ? 'middle' : i === 0 ? 'start' : 'end' }));
  });

  /** The value line with a gap at every period without data (never drawn as 0). */
  readonly valuePath = computed(() => {
    let d = '';
    let pen = false;
    this.points().forEach((p, i) => {
      if (p.value === null) {
        pen = false;
        return;
      }
      d += `${pen ? 'L' : 'M'}${this.x(i).toFixed(1)} ${this.y(p.value).toFixed(1)} `;
      pen = true;
    });
    return d.trim();
  });

  readonly dots = computed(() => this.points().map((p, i) => ({ i, p })).filter((x) => x.p.value !== null)
    .map(({ i, p }) => ({ i, x: this.x(i), y: this.y(p.value!), title: p.title })));

  /** The target as a step line over the periods it applies to; null when no period has a target. */
  readonly targetPath = computed(() => {
    const pts = this.points();
    if (!pts.some((p) => p.target !== null)) return null;
    const half = pts.length > 1 ? (this.x(1) - this.x(0)) / 2 : (W - PAD.l - PAD.r) / 2;
    let d = '';
    let last: number | null = null;
    pts.forEach((p, i) => {
      if (p.target === null) {
        last = null;
        return;
      }
      const x0 = Math.max(PAD.l, this.x(i) - half);
      const x1 = Math.min(W - PAD.r, this.x(i) + half);
      const y = this.y(p.target).toFixed(1);
      d += `${last === null ? 'M' : 'L'}${x0.toFixed(1)} ${y} L${x1.toFixed(1)} ${y} `;
      last = p.target;
    });
    return d.trim();
  });

  readonly markerLines = computed(() => this.markers().filter((m) => m.index >= 0 && m.index < this.points().length).map((m) => ({ ...m, x: this.x(m.index) })));
}
