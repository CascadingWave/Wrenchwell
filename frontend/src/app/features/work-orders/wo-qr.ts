import { ChangeDetectionStrategy, Component, effect, input, signal } from '@angular/core';
import { fmt } from '../../core/i18n';
import { w7 } from '../../core/strings/work-orders-r7a';

/**
 * The QR image of a work order's deep link (F127, WOM-39; scr-wom-print, scr-wom-detail). Drawn in the browser from the link by
 * the uqr encoder (MIT, no dependencies, no network call), imported lazily so it stays out of every bundle until a QR is shown.
 * The image is an SVG path with role="img" and the name "QR code for <number>"; black on white so it prints and scans.
 */
@Component({
  selector: 'ww-wo-qr',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:inline-block}
    svg{display:block;width:var(--ww-qr-size,120px);height:var(--ww-qr-size,120px);background:#fff}
  `],
  template: `
    @if (path(); as d) {
      <svg role="img" [attr.aria-label]="name()" [attr.viewBox]="'0 0 ' + size() + ' ' + size()" shape-rendering="crispEdges" focusable="false">
        <rect [attr.width]="size()" [attr.height]="size()" fill="#fff" /><path [attr.d]="d" fill="#000" />
      </svg>
    } @else if (failed()) {
      <p class="ww-hint">{{ s.failed }}</p>
    }
  `,
})
export class WoQr {
  readonly s = w7.qr;
  /** The text to encode (woDeepLink). */
  readonly text = input.required<string>();
  /** The order number, for the image's accessible name. */
  readonly number = input.required<string>();
  readonly path = signal('');
  readonly size = signal(0);
  readonly failed = signal(false);
  private seq = 0;

  name = () => fmt(w7.qr.name, { number: this.number() });

  constructor() {
    effect(() => {
      const text = this.text();
      void this.draw(text);
    });
  }

  private async draw(text: string): Promise<void> {
    const mine = ++this.seq;
    if (!text) return;
    try {
      const { encode } = await import('uqr');
      const qr = encode(text, { ecc: 'M', border: 2 });
      if (mine !== this.seq) return;
      let d = '';
      qr.data.forEach((row, y) => row.forEach((on, x) => {
        if (on) d += `M${x} ${y}h1v1h-1z`;
      }));
      this.size.set(qr.data.length);
      this.path.set(d);
      this.failed.set(false);
    } catch {
      if (mine === this.seq) this.failed.set(true);
    }
  }
}
