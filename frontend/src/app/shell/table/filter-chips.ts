import { ChangeDetectionStrategy, Component, input, output } from '@angular/core';
import { fmt } from '../../core/i18n';
import { shl } from '../../core/strings/shell';
import { Icon } from '../icons';

export interface FilterChip {
  key: string;
  /** "Status: Failed" */
  label: string;
}

/** Applied filters as removable chips with Clear all (UX1; rule 9.6). Renders nothing when no filter applies. */
@Component({
  selector: 'ww-filter-chips',
  imports: [Icon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (chips().length) {
      <div class="ww-chipbar" role="group" [attr.aria-label]="s.appliedFilters">
        @for (c of chips(); track c.key) {
          <span class="ww-fchip">{{ c.label }}<button type="button" [attr.aria-label]="removeName(c)" (click)="remove.emit(c.key)"><ww-icon name="close" cls="ww-ico--sm" /></button></span>
        }
        <button type="button" class="ww-btn ww-btn--text ww-btn-sm" (click)="clearAll.emit()">{{ s.clearAll }}</button>
      </div>
    }
  `,
})
export class FilterChips {
  readonly s = shl.table;
  readonly chips = input<FilterChip[]>([]);
  readonly remove = output<string>();
  readonly clearAll = output<void>();

  removeName(c: FilterChip): string {
    return fmt(shl.table.removeFilter, { label: c.label });
  }
}
