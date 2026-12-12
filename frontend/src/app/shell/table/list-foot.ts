import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { fmt } from '../../core/i18n';
import { shl } from '../../core/strings/shell';
import { displayZoneName } from '../../features/records/common';

/** The list footer (UX1; rule 9.3): row count ("Showing 20 of 134 assets", "(filtered)"), the time zone and the pager. */
@Component({
  selector: 'ww-list-foot',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-listfoot">
      <span role="status">{{ count() }}{{ filtered() ? ' ' + s.filtered : '' }}</span>
      @if (showZone()) { <span>{{ zone() }}</span> }
      <ng-content />
    </div>
  `,
})
export class ListFoot {
  readonly s = shl.table;
  readonly shown = input.required<number>();
  readonly total = input.required<number>();
  readonly noun = input.required<string>();
  readonly filtered = input(false);
  /** Lists without times may hide the zone line. */
  readonly showZone = input(true);
  readonly count = computed(() => fmt(shl.table.showing, { shown: this.shown(), total: this.total(), noun: this.noun() }));
  readonly zone = computed(() => fmt(shl.table.zone, { zone: displayZoneName() }));
}
