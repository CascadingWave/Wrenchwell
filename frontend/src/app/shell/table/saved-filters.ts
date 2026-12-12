import { ChangeDetectionStrategy, Component, computed, inject, input, output, signal } from '@angular/core';
import { fmt } from '../../core/i18n';
import { shl } from '../../core/strings/shell';
import { Preferences } from '../preferences';
import { Toast } from '../toast';

export interface SavedFilter {
  name: string;
  filters: Record<string, string>;
}

let seq = 0;

/**
 * Saved filters per person and per list (UX1; UI Standard v2 rule 9.6, stored in preferences as filters.<listId>):
 * choose one to apply it, name the current filters to save them, delete one (Undo restores it at the same place).
 * The server checks the same rules (1-60 characters, no control characters, unique ignoring case, at most 20).
 */
@Component({
  selector: 'ww-saved-filters',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-savedfilters" data-ww-nodirty>
      <div class="ww-field">
        <label [for]="id">{{ s.saved }}</label>
        <select class="ww-select" [id]="id" (change)="choose($event)">
          <option value="" [selected]="chosen() === ''">{{ s.none }}</option>
          @for (f of list(); track f.name) { <option [value]="f.name" [selected]="chosen() === f.name">{{ f.name }}</option> }
        </select>
      </div>
      @if (chosen()) { <button type="button" class="ww-btn" (click)="remove()">{{ s.remove }}</button> }
      @if (naming()) {
        <div class="ww-field" [class.is-invalid]="!!error()">
          <label [for]="id + '-n'">{{ s.name }}</label>
          <input class="ww-input" type="text" [id]="id + '-n'" maxlength="80" [value]="name()" (input)="name.set($any($event.target).value)"
            (keydown.enter)="$event.preventDefault(); save()" [attr.aria-invalid]="error() ? 'true' : null" [attr.aria-describedby]="error() ? id + '-e' : null" />
          @if (error()) { <span class="ww-error" [id]="id + '-e'">{{ error() }}</span> }
        </div>
        <button type="button" class="ww-btn ww-btn--primary" (click)="save()">{{ s.confirm }}</button>
        <button type="button" class="ww-btn" (click)="naming.set(false)">{{ s.cancel }}</button>
      } @else {
        <button type="button" class="ww-btn" (click)="startSave()">{{ s.save }}</button>
      }
    </div>
  `,
})
export class SavedFilters {
  readonly s = shl.table;
  private readonly prefs = inject(Preferences);
  private readonly toast = inject(Toast);
  readonly listId = input.required<string>();
  readonly current = input<Record<string, string>>({});
  readonly apply = output<Record<string, string>>();

  readonly id = `ww-sf-${++seq}`;
  readonly chosen = signal('');
  readonly naming = signal(false);
  readonly name = signal('');
  readonly error = signal('');
  private readonly key = computed(() => `filters.${this.listId()}`);
  readonly list = computed(() => this.prefs.get<SavedFilter[]>(this.key(), []));

  choose(e: Event): void {
    const name = (e.target as HTMLSelectElement).value;
    this.chosen.set(name);
    const f = this.list().find((x) => x.name === name);
    if (f) this.apply.emit({ ...f.filters });
  }

  startSave(): void {
    this.name.set('');
    this.error.set('');
    this.naming.set(true);
    setTimeout(() => document.getElementById(this.id + '-n')?.focus());
  }

  save(): void {
    const name = this.name().trim();
    const list = this.list();
    let err = '';
    if (!name) err = shl.table.nameRequired;
    else if (name.length > 60) err = shl.table.nameLong;
    // CSE-UX1-09: control characters and invisible formatting characters (zero-width, bidirectional overrides)
    else if (/[\p{Cc}\p{Cf}]/u.test(name)) err = shl.table.nameControl;
    else if (list.some((f) => f.name.toLowerCase() === name.toLowerCase())) err = fmt(shl.table.nameTaken, { name });
    else if (list.length >= 20) err = shl.table.full;
    this.error.set(err);
    if (err) return;
    this.prefs.set(this.key(), [...list, { name, filters: { ...this.current() } }]);
    this.naming.set(false);
    this.chosen.set(name);
    this.toast.show(fmt(shl.table.savedOne, { name }));
  }

  remove(): void {
    const list = this.list();
    const at = list.findIndex((f) => f.name === this.chosen());
    if (at < 0) return;
    const gone = list[at];
    this.prefs.set(this.key(), list.filter((_, i) => i !== at));
    this.chosen.set('');
    this.toast.show(fmt(shl.table.removedOne, { name: gone.name }), () => {
      const now = this.prefs.get<SavedFilter[]>(this.key(), []).filter((f) => f.name.toLowerCase() !== gone.name.toLowerCase());
      now.splice(Math.min(at, now.length), 0, gone);
      this.prefs.set(this.key(), now);
    });
  }
}
