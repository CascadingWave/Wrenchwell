import { ChangeDetectionStrategy, Component, computed, input, output, signal } from '@angular/core';
import { Icon } from '../icons';

export type SortDir = 'asc' | 'desc';

/**
 * Sort state of one list (UX1; UI Standard v2 rule 9.3): the same key flips the direction, a new key starts ascending.
 * query() is what a paged list sends to the server (sort and dir), so the order survives paging; apply() sorts a list
 * that is loaded whole, stably (ties keep their order in both directions), numbers as numbers.
 */
export class SortState {
  readonly key = signal('');
  readonly dir = signal<SortDir>('asc');

  constructor(defaultKey: string, defaultDir: SortDir = 'asc') {
    this.key.set(defaultKey);
    this.dir.set(defaultDir);
  }

  toggle(key: string): void {
    if (this.key() === key) this.dir.set(this.dir() === 'asc' ? 'desc' : 'asc');
    else {
      this.key.set(key);
      this.dir.set('asc');
    }
  }

  ariaSort(key: string): 'ascending' | 'descending' | 'none' {
    return this.key() !== key ? 'none' : this.dir() === 'asc' ? 'ascending' : 'descending';
  }

  query(): { sort: string; dir: SortDir } {
    return { sort: this.key(), dir: this.dir() };
  }

  apply<T>(rows: readonly T[], accessors: Record<string, (row: T) => unknown>): T[] {
    const get = accessors[this.key()];
    if (!get) return [...rows];
    const sign = this.dir() === 'asc' ? 1 : -1;
    return rows
      .map((row, i) => ({ row, i, v: get(row) }))
      .sort((a, b) => sign * compare(a.v, b.v) || a.i - b.i)
      .map((x) => x.row);
  }
}

function compare(a: unknown, b: unknown): number {
  if (a === b) return 0;
  if (a === null || a === undefined || a === '') return 1;
  if (b === null || b === undefined || b === '') return -1;
  if (typeof a === 'number' && typeof b === 'number') return a - b;
  if (typeof a === 'boolean' && typeof b === 'boolean') return a === b ? 0 : a ? -1 : 1;
  return String(a).localeCompare(String(b), 'en', { sensitivity: 'base', numeric: true });
}

/**
 * A sortable column header (rule 9.3): `<th wwSort="name" [state]="sort" label="Name">` renders a header button and
 * carries aria-sort. The list reloads (paged) or re-sorts (whole) on `sorted`.
 */
@Component({
  selector: 'th[wwSort]',
  imports: [Icon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { scope: 'col', '[attr.aria-sort]': 'aria()' },
  template: `<button type="button" class="ww-sortbtn" (click)="click()">{{ label() }} <ww-icon [name]="icon()" cls="ww-ico--sm" /></button>`,
})
export class SortHeader {
  readonly wwSort = input.required<string>();
  readonly state = input.required<SortState>();
  readonly label = input.required<string>();
  readonly sorted = output<{ sort: string; dir: SortDir }>();
  readonly aria = computed(() => this.state().ariaSort(this.wwSort()));
  readonly icon = computed(() => (this.aria() === 'ascending' ? 'sortup' : this.aria() === 'descending' ? 'sortdown' : 'sort'));

  click(): void {
    this.state().toggle(this.wwSort());
    this.sorted.emit(this.state().query());
  }
}
