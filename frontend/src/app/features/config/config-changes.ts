import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { Api, ApiError, Page } from '../../core/api';
import { Session } from '../../core/session';
import { en, fmt } from '../../core/i18n';
import { cfg } from '../../core/strings/config';
import { StateBanner } from '../../shell/ui';
import { SortHeader, SortState } from '../../shell/table/sort';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { FilterChip, FilterChips } from '../../shell/table/filter-chips';
import { SavedFilters } from '../../shell/table/saved-filters';
import { ExactPipe, FriendlyPipe } from '../../shell/when';
import { Pager, when } from '../records/common';
import { ConfigChange } from './common';

export const ITEM_TYPES = ['setting', 'list_value', 'custom_field', 'numbering_sequence', 'pack_switch', 'identity_provider', 'business_calendar', 'template'];

export function itemTypeLabel(type: string): string {
  return cfg.changes.types[type] ?? type;
}

interface Filters {
  search: string;
  itemType: string;
  from: string;
  to: string;
}

/** scr-plt-configchange-list (SCR-PLT-005): read-only log, server-paged, each row linked to its audit event. */
@Component({
  selector: 'ww-config-changes',
  imports: [FormsModule, RouterLink, StateBanner, Pager, SortHeader, ListFoot, EmptyState, FilterChips, SavedFilters, FriendlyPipe, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/settings">{{ c.nav.admin }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1>{{ s.title }}</h1><p class="ww-sub">{{ s.intro }} <span class="ww-chip ww-chip--neutral">{{ readOnly }}</span></p></div></div>
    @if (summary()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ summary() }}</h2><p>{{ c.common.fixBelow }}</p></div></div> }
    <ww-state [error]="error()" [what]="s.what" [whatData]="s.whatData" [unavailableTitle]="s.unavailableTitle" [unavailableBody]="s.unavailableBody" (retry)="load()" />
    <form class="ww-filters" role="search" [attr.aria-label]="s.filterLabel" (ngSubmit)="apply()" novalidate>
      <div class="ww-field ww-search"><label for="q">{{ s.search }} <span class="ww-req">{{ opt }}</span></label><input class="ww-input" id="q" name="q" type="search" [(ngModel)]="f.search" /></div>
      <div class="ww-field"><label for="it">{{ s.itemType }}</label>
        <select class="ww-select" id="it" name="it" [(ngModel)]="f.itemType"><option value="">{{ any }}</option>
          @for (t of types; track t) { <option [value]="t">{{ typeLabel(t) }}</option> }</select></div>
      <div class="ww-field"><label for="df">{{ s.from }} <span class="ww-req">{{ opt }}</span></label><input class="ww-input" id="df" name="df" type="date" [(ngModel)]="f.from" /></div>
      <div class="ww-field" [class.is-invalid]="dateError()"><label for="dt">{{ s.to }} <span class="ww-req">{{ opt }}</span></label>
        <input class="ww-input" id="dt" name="dt" type="date" [(ngModel)]="f.to" aria-describedby="dt-e" />
        @if (dateError()) { <span class="ww-error" id="dt-e">{{ dateError() }}</span> }</div>
      <button class="ww-btn" type="submit">{{ applyLabel }}</button>
      <ww-saved-filters listId="config-changes" [current]="filtersAsRecord()" (apply)="applySaved($event)" />
    </form>
    <ww-filter-chips [chips]="chips()" (remove)="clearOne($any($event))" (clearAll)="clear()" />
    @if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ loadingText }}</div></div>
    } @else if (page(); as p) {
      @if (p.total === 0 && !filtered()) {
        <ww-empty-state [title]="s.empty" [body]="s.emptyBody"><a class="ww-btn" routerLink="/admin/settings">{{ s.openSettings }}</a></ww-empty-state>
      } @else if (p.total === 0) {
        <ww-empty-state [title]="s.noResults" [body]="s.noResultsBody"><button type="button" class="ww-btn" (click)="clear()">{{ clearLabel }}</button></ww-empty-state>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th wwSort="at" [state]="sort" [label]="s.when" (sorted)="reload()"></th><th wwSort="byName" [state]="sort" [label]="s.who" (sorted)="reload()"></th><th wwSort="itemType" [state]="sort" [label]="s.itemType" (sorted)="reload()"></th><th wwSort="summary" [state]="sort" [label]="s.summary" (sorted)="reload()"></th><th scope="col">{{ s.note }}</th><th scope="col">{{ s.audit }}</th></tr></thead>
          <tbody>@for (r of p.items; track r.id) {
            <tr><td><time [attr.datetime]="r.at" [title]="r.at | exact">{{ r.at | friendly }}</time></td><td>{{ r.byName }}</td><td>{{ typeLabel(r.itemType) }}</td><td>{{ r.summary }}</td><td>{{ r.note ?? c.common.dash }}</td>
              <td>@if (r.auditEventId) { <a class="ww-btn ww-btn-sm" [routerLink]="['/audit/events', r.auditEventId]">{{ s.openAudit }}</a> } @else { {{ c.common.dash }} }</td></tr>
          }</tbody>
        </table></div>
        <ww-list-foot [shown]="p.items.length" [total]="p.total" [noun]="u.nouns['changes']" [filtered]="filtered()">
          <ww-pager [total]="p.total" [size]="size" [page]="pageNo()" (pageChange)="go($event)" />
        </ww-list-foot>
      }
    }
  `,
})
export class ConfigChangeListPage implements OnInit {
  readonly c = cfg;
  readonly s = cfg.changes;
  readonly types = ITEM_TYPES;
  readonly opt = en.common.optional;
  readonly any = en.common.any;
  readonly applyLabel = en.common.apply;
  readonly clearLabel = en.common.clear;
  readonly readOnly = en.common.readOnly;
  readonly loadingText = cfg.changes.loading;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  readonly size = 25;
  readonly page = signal<Page<ConfigChange> | null>(null);
  readonly loading = signal(true);
  readonly error = signal<ApiError | null>(null);
  readonly pageNo = signal(1);
  readonly applied = signal<Filters>({ search: '', itemType: '', from: '', to: '' });
  readonly dateError = signal<string | null>(null);
  readonly summary = signal<string | null>(null);
  readonly filtered = computed(() => Object.values(this.applied()).some((v) => !!v));
  readonly u = cfg.ux;
  readonly sort = new SortState('at', 'desc');
  readonly chips = computed<FilterChip[]>(() => {
    const a = this.applied();
    const out: FilterChip[] = [];
    const add = (key: keyof Filters, name: string, value: string) => {
      if (value) out.push({ key, label: fmt(cfg.changes.chip, { name, value }) });
    };
    add('search', cfg.changes.search, a.search);
    add('itemType', cfg.changes.itemType, a.itemType ? itemTypeLabel(a.itemType) : '');
    add('from', cfg.changes.from, a.from);
    add('to', cfg.changes.to, a.to);
    return out;
  });
  f: Filters = { search: '', itemType: '', from: '', to: '' };
  typeLabel = itemTypeLabel;
  time = (v: string) => when(v);

  ngOnInit(): void {
    void this.load();
  }

  apply(): void {
    const bad = this.f.from && this.f.to && this.f.to < this.f.from;
    this.dateError.set(bad ? cfg.changes.dateOrder : null);
    this.summary.set(bad ? fmt(cfg.common.fixFields, { count: 1 }) : null);
    if (bad) return;
    this.applied.set({ ...this.f, search: this.f.search.trim() });
    this.pageNo.set(1);
    void this.load();
  }

  clear(): void {
    this.f = { search: '', itemType: '', from: '', to: '' };
    this.apply();
  }

  clearOne(key: keyof Filters): void {
    this.f = { ...this.applied(), [key]: '' };
    this.apply();
  }

  filtersAsRecord = (): Record<string, string> => ({ ...this.applied() });

  applySaved(f: Record<string, string>): void {
    this.f = { search: f['search'] ?? '', itemType: f['itemType'] ?? '', from: f['from'] ?? '', to: f['to'] ?? '' };
    this.apply();
  }

  /** A new sort starts again at page 1; the order is the server's, so it survives paging (rule 9.3). */
  reload(): void {
    this.pageNo.set(1);
    void this.load();
  }

  go(n: number): void {
    this.pageNo.set(n);
    void this.load();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    const a = this.applied();
    try {
      this.page.set(await this.api.get<Page<ConfigChange>>('/config-changes', {
        search: a.search, itemType: a.itemType, from: a.from, to: a.to, page: this.pageNo(), pageSize: this.size, ...this.sort.query(),
      }));
    } catch (x) {
      this.error.set(x as ApiError);
      this.page.set(null);
    } finally {
      this.loading.set(false);
    }
  }
}
