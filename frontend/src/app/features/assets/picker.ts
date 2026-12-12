import { ChangeDetectionStrategy, Component, OnDestroy, inject, input, output, signal } from '@angular/core';
import { Api } from '../../core/api';
import { fmt } from '../../core/i18n';
import { ast } from '../../core/strings/assets';
import { AssetListItem, AssetPage } from './models';

export interface PickedAsset {
  id: string;
  label: string;
  locationId?: string;
  locationPath?: string;
}

/**
 * Picks one asset by search (tag, name or short code): a search box (3 characters or Enter) and a select of the
 * matches. Used for the parent asset, the transfer asset and an asset restriction target.
 */
@Component({
  selector: 'ww-asset-picker',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-field" [class.is-invalid]="!!error()">
      <label [for]="idPrefix() + '-q'">{{ label() }} <span class="ww-req">{{ required() ? s.common.req : s.common.opt }}</span></label>
      <input class="ww-input" type="search" [id]="idPrefix() + '-q'" [value]="query()" [disabled]="disabled()" (input)="typed($any($event.target).value)"
        (keydown.enter)="$event.preventDefault(); search()" [attr.aria-describedby]="idPrefix() + '-h ' + idPrefix() + '-e'" [attr.aria-invalid]="!!error()" />
      <span class="ww-hint" [id]="idPrefix() + '-h'">{{ p.findHint }}</span>
      <label class="ww-sr" [for]="idPrefix()">{{ selectLabel() }}</label>
      <select class="ww-select" [id]="idPrefix()" [disabled]="disabled()" (change)="choose($any($event.target).value)" [attr.aria-describedby]="idPrefix() + '-e'" [attr.aria-invalid]="!!error()">
        <option value="" [selected]="!selected()">{{ required() ? p.choose : p.none }}</option>
        @if (selected(); as sel) { <option [value]="sel.id" selected>{{ sel.label }}</option> }
        @for (r of results(); track r.id) {
          @if (r.id !== selected()?.id && r.id !== excludeId()) { <option [value]="r.id">{{ labelOf(r) }}</option> }
        }
      </select>
      <span class="ww-hint" role="status" aria-live="polite">{{ searching() ? p.searching : noMatch() ? p.noMatch : '' }}</span>
      @if (error()) { <span class="ww-error" [id]="idPrefix() + '-e'">{{ error() }}</span> }
    </div>
  `,
})
export class AssetPicker implements OnDestroy {
  readonly s = ast;
  readonly p = ast.picker;
  private readonly api = inject(Api);
  readonly idPrefix = input('asset');
  readonly label = input(ast.picker.find);
  readonly required = input(false);
  readonly disabled = input(false);
  readonly error = input<string | null | undefined>(null);
  readonly excludeId = input<string | null>(null);
  readonly selected = input<PickedAsset | null>(null);
  readonly picked = output<PickedAsset | null>();
  readonly query = signal('');
  readonly results = signal<AssetListItem[]>([]);
  readonly searching = signal(false);
  readonly noMatch = signal(false);
  private timer: ReturnType<typeof setTimeout> | null = null;

  selectLabel = () => fmt('{label}: {what}', { label: this.label(), what: ast.picker.results });
  labelOf = (r: AssetListItem) => fmt(ast.picker.label, { tag: r.tag, name: r.name });

  typed(value: string): void {
    this.query.set(value);
    if (this.timer) clearTimeout(this.timer);
    if (value.trim().length >= 3) this.timer = setTimeout(() => void this.search(), 300);
  }

  async search(): Promise<void> {
    if (this.timer) clearTimeout(this.timer);
    const q = this.query().trim();
    if (!q) return;
    this.searching.set(true);
    try {
      const page = await this.api.get<AssetPage>('/assets', { search: q, page: 1, pageSize: 20 });
      this.results.set(page.items);
      this.noMatch.set(page.items.length === 0);
    } catch {
      this.results.set([]);
      this.noMatch.set(true);
    } finally {
      this.searching.set(false);
    }
  }

  choose(id: string): void {
    if (!id) {
      this.picked.emit(null);
      return;
    }
    if (id === this.selected()?.id) return;
    const r = this.results().find((x) => x.id === id);
    if (r) this.picked.emit({ id: r.id, label: this.labelOf(r), locationId: r.locationId, locationPath: r.locationPath });
  }

  ngOnDestroy(): void {
    if (this.timer) clearTimeout(this.timer);
  }
}
