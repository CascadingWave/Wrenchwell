import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { food } from '../../core/strings/food';

/** Run 15 R5 (FDA-05; spec 4.2): a live pack flag as the scan result and the work order asset line carry it (read-only). */
export interface PackFlagChip { code: string; label: string }

/**
 * Run 15 R5 (FDA-05): the live pack flags of an asset as chips (read-only), drawn on the scan result and on the work order asset line. Nothing
 * is drawn when the asset has none (or an older server sends no list).
 */
@Component({
  selector: 'ww-pack-flag-chips',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:inline}.pfc{display:inline-flex;flex-wrap:wrap;gap:var(--ww-s1);list-style:none;margin:0;padding:0}
    .pfc .ww-chip{white-space:normal;overflow-wrap:anywhere}`],
  template: `
    @if (flags()?.length) {
      <ul class="pfc" [attr.aria-label]="label" data-testid="pack-flag-chips">@for (f of flags() ?? []; track f.code) { <li class="ww-chip ww-chip--neutral" [attr.data-flag]="f.code">{{ f.label }}</li> }</ul>
    }
  `,
})
export class PackFlagChips {
  readonly flags = input<PackFlagChip[] | null | undefined>([]);
  readonly label = food.flags.shownLabel;
}
