import { DirtyTracker } from '../../shell/dirty';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, output, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { NgTemplateOutlet } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { MAT_DIALOG_DATA, MatDialog, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { en, fmt } from '../../core/i18n';
import { loc } from '../../core/strings/locations';
import { ConfirmData, ConfirmDialog, StateBanner } from '../../shell/ui';
import { Pager, whenIn } from '../records/common';
import { FormErrors, routeError } from '../config/common';
import {
  LocationDetail, LocationDraft, LocationType, SearchPage, SearchRow, TreeLevel, TreeNodeRow, depthText, nodeLabel, typesFor, validateLocation,
} from './models';
import { SortHeader, SortState } from '../../shell/table/sort';
import { sortQuery } from '../assets/models';
import { StatusBadge } from '../../shell/table/status-badge';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { FilterChips } from '../../shell/table/filter-chips';
import { SavedFilters } from '../../shell/table/saved-filters';
import { MainAction } from '../../shell/table/main-action';
import { FriendlyPipe } from '../../shell/when';
import { Saved } from '../../shell/feedback';
import { Toast } from '../../shell/toast';
import { exportCsv } from '../assets/csv-export';
import { locR7 } from './locations-strings-r7';
import { FieldsFlags } from './fields-flags'; // Run 9 R4 (PEN-40): Fields and Flags cards

// ---------- the tree view (scr-ast-location-list) ----------

/**
 * Location tree with lazy expand/collapse: one level is fetched when a node is opened (server-side, so a tree of
 * thousands of nodes never loads at once). Each node with children has a twisty button carrying aria-expanded and a
 * name ("Expand Building A"); the node name is a link to its detail.
 */
@Component({
  selector: 'ww-location-tree',
  imports: [RouterLink, NgTemplateOutlet],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <ng-template #nodeTpl let-n>
      <li>
        <div class="ww-node" [attr.data-node]="n.id">
          @if (n.childCount > 0) {
            <button class="ww-twisty" type="button" [attr.aria-expanded]="isOpen(n.id)" [attr.aria-label]="twisty(n)" (click)="toggle(n)">@if (isOpen(n.id)) { &#9662; } @else { &#9656; }</button>
          } @else {
            <span class="ww-twisty" aria-hidden="true">&middot;</span>
          }
          <!-- Run 7 R3 (ONB-R7-3): pick nodes for Print labels (labels.create) -->
          @if (selectable()) { <input type="checkbox" [checked]="selected().includes(n.id)" [attr.aria-label]="selectLabel(n)" (change)="picked.emit(n.id)" /> }
          <a class="ww-rec" [routerLink]="['/locations', n.id]">{{ label(n) }}</a>
          <span class="ww-muted">{{ n.nodeTypeName }}</span>
          @if (n.shortCode) { <span class="ww-mono">{{ n.shortCode }}</span> }
          <span class="ww-chip" [class.ww-chip--success]="n.status === 'active'" [class.ww-chip--neutral]="n.status !== 'active'">{{ n.status === 'active' ? s.common.open : s.common.closed }}</span>
          @if (loadingIds().has(n.id)) { <span class="ww-muted" role="status">{{ loadingText(n) }}</span> }
        </div>
        @if (isOpen(n.id) && children().get(n.id); as kids) {
          <ul>@for (k of kids; track k.id) { <ng-container *ngTemplateOutlet="nodeTpl; context: { $implicit: k }" /> }</ul>
        }
      </li>
    </ng-template>
    <ul class="ww-tree" [attr.aria-label]="s.list.treeLabel">
      @for (n of roots(); track n.id) { <ng-container *ngTemplateOutlet="nodeTpl; context: { $implicit: n }" /> }
    </ul>
  `,
})
export class LocationTree {
  readonly s = loc;
  private readonly api = inject(Api);
  readonly roots = input.required<TreeNodeRow[]>();
  readonly includeClosed = input(false);
  /** Run 7 R3 (ONB-R7-3): a checkbox per node, the ids picked (in order) and the toggle. */
  readonly selectable = input(false);
  readonly selected = input<string[]>([]);
  readonly picked = output<string>();
  selectLabel = (n: TreeNodeRow) => fmt(locR7.tree.select, { name: nodeLabel(n) });
  readonly expanded = signal<ReadonlySet<string>>(new Set());
  readonly children = signal<ReadonlyMap<string, TreeNodeRow[]>>(new Map());
  readonly loadingIds = signal<ReadonlySet<string>>(new Set());
  readonly error = signal<ApiError | null>(null);
  label = (n: TreeNodeRow) => nodeLabel(n);
  isOpen = (id: string) => this.expanded().has(id);
  twisty = (n: TreeNodeRow) => fmt(this.isOpen(n.id) ? loc.list.collapse : loc.list.expand, { name: nodeLabel(n) });
  loadingText = (n: TreeNodeRow) => fmt(loc.list.loadingChildren, { name: n.name });

  async toggle(n: TreeNodeRow): Promise<void> {
    const open = new Set(this.expanded());
    if (open.has(n.id)) {
      open.delete(n.id);
      this.expanded.set(open);
      return;
    }

    if (!this.children().has(n.id)) {
      this.loadingIds.set(new Set([...this.loadingIds(), n.id]));
      try {
        const level = await this.api.get<TreeLevel>('/locations/tree', { parentId: n.id, includeClosed: this.includeClosed() });
        this.children.set(new Map([...this.children(), [n.id, level.items]]));
      } catch (x) {
        this.error.set(x as ApiError);
        return;
      } finally {
        const l = new Set(this.loadingIds());
        l.delete(n.id);
        this.loadingIds.set(l);
      }
    }

    open.add(n.id);
    this.expanded.set(open);
  }
}

// ---------- scr-ast-location-list ----------

/** scr-ast-location-list (SCR-AST-001): the tree by site, search with full paths, depth guidance from rule data. */
@Component({
  selector: 'ww-location-list',
  imports: [FormsModule, RouterLink, StateBanner, Pager, LocationTree, SortHeader, StatusBadge, ListFoot, EmptyState, FilterChips, SavedFilters, MainAction],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/locations">{{ s.nav.assets }}</a></li><li aria-current="page">{{ l.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ l.title }}</h1><p class="ww-sub">{{ l.intro }} @if (!canCreate) { <span class="ww-chip ww-chip--neutral">{{ readOnly }}</span> }</p></div>
      <div class="ww-actions">
        <a class="ww-btn" routerLink="/assets/location-types">{{ l.types }}</a>
        <!-- Run 7 R3: Print labels for the picked nodes (ONB-R7-3) and the CSV export (ONB-R7-6) -->
        @if (canLabel) {
          <span><button type="button" class="ww-btn" [disabled]="!picks().length" [attr.aria-describedby]="picks().length ? null : 'loc-print-why'" (click)="printLabels()">{{ r7.tree.print }}</button>
            @if (!picks().length) { <span class="ww-btn-why" id="loc-print-why">{{ r7.tree.printWhy }}</span> }</span>
        }
        @if (canExport) { <button type="button" class="ww-btn" [disabled]="exporting()" (click)="exportList()" aria-describedby="loc-export-h">{{ r7.exportCsv }}</button>
          <span class="ww-hint" id="loc-export-h">{{ r7.exportHint }}</span> }
        <ww-main-action [label]="l.add" link="/locations/new" [disabledReason]="canCreate ? '' : l.readOnlyWhy" />
      </div>
    </div>
    @if (exportError(); as x) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ x }}</p></div></div> }
    <ww-state [error]="error()" [what]="l.what" [whatData]="l.whatData" [unavailableTitle]="l.unavailableTitle" [unavailableBody]="l.unavailableBody" (retry)="load()" />
    @if (!error()) {
      <form class="ww-filters" role="search" [attr.aria-label]="l.filterLabel" (ngSubmit)="apply()">
        <div class="ww-field ww-search"><label for="lq">{{ l.search }} <span class="ww-req">{{ opt }}</span></label><input class="ww-input" id="lq" name="lq" type="search" [(ngModel)]="search" /></div>
        <div class="ww-field"><label for="lnt">{{ l.nodeType }} <span class="ww-req">{{ opt }}</span></label>
          <select class="ww-select" id="lnt" name="lnt" [(ngModel)]="nodeTypeId"><option value="">{{ l.any }}</option>
            @for (t of types(); track t.id) { <option [value]="t.id">{{ t.name }}</option> }</select></div>
        <div class="ww-check"><input type="checkbox" id="lclosed" name="lclosed" [(ngModel)]="showClosed" /><label for="lclosed">{{ l.showClosed }}</label></div>
        <button class="ww-btn" type="submit">{{ applyLabel }}</button>
        <ww-saved-filters listId="locations" [current]="filtersAsRecord()" (apply)="applySaved($event)" />
      </form>
      <ww-filter-chips [chips]="chipList()" (remove)="clearOne($any($event))" (clearAll)="clear()" />
    }
    @if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ loadingText }}</div></div>
    } @else if (tree(); as t) {
      @if (t.items.length === 0) {
        <ww-empty-state [title]="l.noScope" [body]="l.noScopeBody" />
      } @else {
        @if (depth(t); as d) {
          <div class="ww-banner" [class.ww-banner--info]="!t.guidance.exceeded" [class.ww-banner--stale]="t.guidance.exceeded" role="status" data-testid="depth-notice">
            <span class="ww-banner-ico" aria-hidden="true">&#9432;</span><div><h2>{{ l.depthTitle }}</h2><p>{{ d }}</p></div></div>
        }
        @if (t.treeLevels <= 1 && !filtered()) {
          <ww-empty-state [title]="l.empty" [body]="l.emptyBody">
            @if (canCreate) { <a class="ww-btn ww-btn--primary" routerLink="/locations/new">{{ l.add }}</a> }</ww-empty-state>
        }
        @if (filtered()) {
          <div class="ww-card"><h2>{{ l.resultsTitle }}</h2>
            @if (results(); as r) {
              @if (r.total === 0) {
                <ww-empty-state [title]="l.noResults" [body]="l.noResultsBody"><button type="button" class="ww-btn" (click)="clear()">{{ l.clear }}</button></ww-empty-state>
              } @else {
                <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
                  <caption class="ww-sr">{{ l.resultsCaption }}</caption>
                  <thead><tr><th wwSort="name" [state]="sort" [label]="l.location" (sorted)="resort()"></th><th scope="col">{{ l.path }}</th><th scope="col">{{ l.type }}</th><th wwSort="status" [state]="sort" [label]="l.status" (sorted)="resort()"></th><th scope="col"><span class="ww-sr">{{ l.actions }}</span></th></tr></thead>
                  <tbody>@for (row of r.items; track row.id) {
                    <tr><td><a class="ww-rec" [routerLink]="['/locations', row.id]">{{ row.name }}</a></td><td>{{ row.path }}</td><td>{{ row.nodeTypeName }}</td>
                      <td><ww-status-badge [label]="row.status === 'active' ? l2.open : l2.closed" [tone]="row.status === 'active' ? 'success' : 'neutral'" /></td>
                      <td><div class="ww-rowact"><a class="ww-btn ww-btn-sm" [routerLink]="['/locations', row.id]" [attr.aria-label]="l.openLocation + ': ' + row.name">{{ l.openLocation }}</a></div></td></tr>
                  }</tbody>
                </table></div>
                <ww-list-foot [shown]="r.items.length" [total]="r.total" [noun]="l.noun" [filtered]="true" [showZone]="false">
                  <ww-pager [total]="r.total" [page]="pageNo()" (pageChange)="goPage($event)" /></ww-list-foot>
              }
            }
          </div>
        }
        <div class="ww-card"><h2>{{ l.treeTitle }}</h2>
          <ww-location-tree [roots]="t.items" [includeClosed]="showClosedApplied()" [selectable]="canLabel" [selected]="picks()" (picked)="togglePick($event)" />
          <p class="ww-hint">{{ l.treeHint }}</p>
        </div>
      }
    }
  `,
})
export class LocationListPage implements OnInit {
  readonly s = loc;
  readonly l = loc.list;
  readonly l2 = loc.common;
  readonly opt = en.common.optional;
  readonly applyLabel = en.common.apply;
  readonly readOnly = en.common.readOnly;
  readonly loadingText = fmt(loc.common.loadingWhat, { what: 'locations' });
  private readonly api = inject(Api);
  readonly canCreate = inject(Session).can('locations.create');
  // ---------- Run 7 R3: Print labels (ONB-R7-3) and Export CSV (ONB-R7-6) ----------
  readonly r7 = locR7;
  private readonly session = inject(Session);
  private readonly http = inject(HttpClient);
  private readonly router = inject(Router);
  private readonly toast = inject(Toast);
  readonly canLabel = this.session.can('labels.create');
  readonly canExport = this.session.can('locations.export');
  /** The picked node ids, in the order picked (the label sheet keeps it). */
  readonly picks = signal<string[]>([]);
  readonly exporting = signal(false);
  readonly exportError = signal<string | null>(null);
  readonly tree = signal<TreeLevel | null>(null);
  readonly results = signal<SearchPage | null>(null);
  readonly types = signal<LocationType[]>([]);
  readonly loading = signal(true);
  readonly error = signal<ApiError | null>(null);
  readonly pageNo = signal(1);
  readonly applied = signal<{ q: string; type: string; closed: boolean }>({ q: '', type: '', closed: false });
  readonly filtered = computed(() => !!this.applied().q || !!this.applied().type);
  readonly showClosedApplied = computed(() => this.applied().closed);
  readonly chips = computed(() => {
    const a = this.applied();
    const out: { key: 'q' | 'type' | 'closed'; text: string }[] = [];
    if (a.q) out.push({ key: 'q', text: fmt(loc.list.searchChip, { q: a.q }) });
    if (a.type) out.push({ key: 'type', text: fmt(loc.list.typeChip, { type: this.types().find((t) => t.id === a.type)?.name ?? '' }) });
    if (a.closed) out.push({ key: 'closed', text: loc.list.closedChip });
    return out;
  });
  search = '';
  nodeTypeId = '';
  showClosed = false;
  depth = (t: TreeLevel) => depthText(t.treeLevels, t.guidance);
  /** UX1 rule 9.6: the applied filters as removable chips. */
  readonly chipList = computed(() => this.chips().map((c) => ({ key: c.key, label: c.text })));
  /** UX1 rule 9.3: server sort of the search results (keys name, status; contract E). */
  readonly sort = new SortState('name');
  filtersAsRecord = (): Record<string, string> => {
    const a = this.applied();
    const out: Record<string, string> = {};
    if (a.q) out['q'] = a.q;
    if (a.type) out['type'] = a.type;
    if (a.closed) out['closed'] = 'true';
    return out;
  };

  applySaved(r: Record<string, string>): void {
    this.search = r['q'] ?? '';
    this.nodeTypeId = r['type'] ?? '';
    this.showClosed = r['closed'] === 'true';
    this.apply();
  }

  resort(): void {
    this.pageNo.set(1);
    void this.loadResults();
  }

  togglePick(id: string): void {
    const now = this.picks();
    this.picks.set(now.includes(id) ? now.filter((x) => x !== id) : [...now, id]);
  }

  printLabels(): void {
    if (!this.picks().length) return;
    void this.router.navigate(['/locations/labels'], { queryParams: { ids: this.picks().join(',') } });
  }

  /** ONB-R7-6, review fix round 2 (37): the narrowed site, retired included (the server applies no list filter). */
  async exportList(): Promise<void> {
    if (this.exporting()) return;
    this.exporting.set(true);
    this.exportError.set(null);
    try {
      const refused = await exportCsv(this.http, '/locations/export.csv',
        { siteId: this.session.siteId() || null, includeRetired: 'true' }, locR7.exportFailed); // review fix round 2 (37): only what the server applies
      if (refused) this.exportError.set(refused);
      else this.toast.show(locR7.exported);
    } finally {
      this.exporting.set(false);
    }
  }

  ngOnInit(): void {
    void this.api.get<LocationType[]>('/location-types').then((t) => this.types.set(t), () => undefined);
    void this.load();
  }

  apply(): void {
    this.applied.set({ q: this.search.trim(), type: this.nodeTypeId, closed: this.showClosed });
    this.pageNo.set(1);
    void this.load();
  }

  clearOne(key: 'q' | 'type' | 'closed'): void {
    if (key === 'q') this.search = '';
    if (key === 'type') this.nodeTypeId = '';
    if (key === 'closed') this.showClosed = false;
    this.apply();
  }

  clear(): void {
    this.search = '';
    this.nodeTypeId = '';
    this.showClosed = false;
    this.apply();
  }

  goPage(p: number): void {
    this.pageNo.set(p);
    void this.loadResults();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      this.tree.set(await this.api.get<TreeLevel>('/locations/tree', { includeClosed: this.applied().closed }));
      if (this.filtered()) await this.loadResults();
      else this.results.set(null);
    } catch (x) {
      this.error.set(x as ApiError);
      this.tree.set(null);
    } finally {
      this.loading.set(false);
    }
  }

  async loadResults(): Promise<void> {
    const a = this.applied();
    try {
      this.results.set(await this.api.get<SearchPage>('/locations', { q: a.q, nodeTypeId: a.type, includeClosed: a.closed, page: this.pageNo(), pageSize: 25, ...sortQuery(this.sort, 'name') }));
    } catch (x) {
      this.error.set(x as ApiError);
    }
  }
}

// ---------- the location fields (add and overview) ----------

@Component({
  selector: 'ww-location-fields',
  imports: [FormsModule],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @let d = draft();
    @let e = errors();
    <div class="ww-field" [class.is-invalid]="e['name']"><label for="ln">{{ a.name }} <span class="ww-req">{{ req }}</span></label>
      <input class="ww-input" id="ln" name="ln" type="text" maxlength="200" [(ngModel)]="d.name" [disabled]="disabled()" [attr.aria-invalid]="!!e['name']" aria-describedby="ln-e" />
      @if (e['name']) { <span class="ww-error" id="ln-e">{{ e['name'] }}</span> }</div>
    <div class="ww-field" [class.is-invalid]="e['nodeTypeId']"><label for="lt">{{ a.nodeType }} <span class="ww-req">{{ req }}</span></label>
      <select class="ww-select" id="lt" name="lt" [ngModel]="d.nodeTypeId" (ngModelChange)="typeChanged($event)" [disabled]="disabled()" [attr.aria-invalid]="!!e['nodeTypeId']" aria-describedby="lt-h lt-e">
        <option value="">{{ a.chooseType }}</option>
        @for (t of types(); track t.id) { <option [value]="t.id">{{ t.name }}</option> }
        @if (offerSite()) { <option value="__site">{{ a.siteOption }}</option> }
      </select>
      @if (offerSite()) { <span class="ww-hint" id="lt-h">{{ a.nodeTypeHint }}</span> }
      @if (e['nodeTypeId']) { <span class="ww-error" id="lt-e">{{ e['nodeTypeId'] }}</span> }</div>
    <ng-content />
    <div class="ww-field" [class.is-invalid]="e['shortCode']"><label for="lc">{{ a.shortCode }} <span class="ww-req">{{ req }}</span></label>
      <input class="ww-input" id="lc" name="lc" type="text" maxlength="40" [(ngModel)]="d.shortCode" [disabled]="disabled()" [attr.aria-invalid]="!!e['shortCode']" aria-describedby="lc-e" />
      @if (e['shortCode']) { <span class="ww-error" id="lc-e">{{ e['shortCode'] }}</span> }</div>
    <div class="ww-field" [class.is-invalid]="e['description']"><label for="ld">{{ a.description }} <span class="ww-req">{{ opt }}</span></label>
      <textarea class="ww-textarea" id="ld" name="ld" maxlength="2000" [(ngModel)]="d.description" [disabled]="disabled()" aria-describedby="ld-e"></textarea>
      @if (e['description']) { <span class="ww-error" id="ld-e">{{ e['description'] }}</span> }</div>
    <div class="ww-field" [class.is-invalid]="e['externalKey']"><label for="lx">{{ a.externalKey }} <span class="ww-req">{{ opt }}</span></label>
      <input class="ww-input" id="lx" name="lx" type="text" maxlength="100" [(ngModel)]="d.externalKey" [disabled]="disabled()" aria-describedby="lx-h lx-e" />
      <span class="ww-hint" id="lx-h">{{ a.externalKeyHint }}</span>
      @if (e['externalKey']) { <span class="ww-error" id="lx-e">{{ e['externalKey'] }}</span> }</div>
  `,
})
export class LocationFields {
  readonly a = loc.add;
  readonly req = en.common.required;
  readonly opt = en.common.optional;
  private readonly router = inject(Router);
  private readonly dirty = inject(DirtyTracker);
  readonly draft = input.required<LocationDraft>();
  readonly errors = input<Record<string, string>>({});
  readonly types = input<LocationType[]>([]);
  readonly disabled = input(false);
  readonly offerSite = input(false);

  typeChanged(value: string): void {
    if (value === '__site') {
      this.dirty.clear(); // choosing "New site" is the app's own way to Add site, not leaving with unsaved entries (UX1)
      void this.router.navigateByUrl('/admin/sites/new');
      return;
    }
    this.draft().nodeTypeId = value;
  }
}

// ---------- scr-ast-location-add ----------

/** scr-ast-location-add (SCR-AST-002): a node under a parent; choosing Site sends the user to Add site. */
@Component({
  selector: 'ww-location-add',
  imports: [FormsModule, RouterLink, StateBanner, LocationFields, MainAction],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/locations">{{ s.nav.assets }}</a></li><li><a routerLink="/locations">{{ s.list.title }}</a></li><li aria-current="page">{{ a.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1>{{ a.title }}</h1><p class="ww-sub">{{ a.intro }}</p></div>
      @if (!canCreate) { <ww-main-action [label]="a.save" [disabledReason]="s.list.readOnlyWhy" /> }
      @else { <div class="ww-mainaction"><button class="ww-btn ww-btn--primary" type="submit" form="location-add-form" [disabled]="busy()">{{ a.save }}</button></div> }
    </div>
    @if (!canCreate) {
      <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ a.deniedTitle }}</h2><p>{{ a.deniedBody }}</p></div></div>
    }
    @if (form.summary()) {
      <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ form.summary() }}</h2><p>{{ summaryText() }}</p></div></div>
    }
    <ww-state [error]="actionError()" [what]="a.what" [retryable]="false" />
    @if (noTypes()) {
      <div class="ww-empty"><h2>{{ a.noTypes }}</h2><p>{{ a.noTypesBody }}</p><a class="ww-btn" routerLink="/assets/location-types">{{ s.nav.locationTypes }}</a></div>
    }
    <form class="ww-form" id="location-add-form" [attr.aria-label]="a.title" (submit)="$event.preventDefault(); save()" novalidate>
      <ww-location-fields [draft]="draft" [errors]="form.err()" [types]="typeOptions()" [disabled]="!canCreate || busy()" [offerSite]="true">
        <div class="ww-field"><label for="lpf">{{ a.findParent }} <span class="ww-req">{{ opt }}</span></label>
          <input class="ww-input" id="lpf" name="lpf" type="search" [(ngModel)]="parentSearch" (keydown.enter)="$event.preventDefault(); findParents()" (change)="findParents()" [disabled]="!canCreate" aria-describedby="lpf-h" />
          <span class="ww-hint" id="lpf-h">{{ a.findParentHint }}</span></div>
        <div class="ww-field" [class.is-invalid]="form.err()['parentId']"><label for="lp">{{ a.parent }} <span class="ww-req">{{ req }}</span></label>
          <select class="ww-select" id="lp" name="lp" [ngModel]="draft.parentId" (ngModelChange)="parentChanged($event)" [disabled]="!canCreate || busy()" [attr.aria-invalid]="!!form.err()['parentId']" aria-describedby="lp-h lp-e">
            <option value="">{{ a.chooseParent }}</option>
            @for (p of parents(); track p.id) { <option [value]="p.id">{{ p.path }}</option> }
          </select>
          <span class="ww-hint" id="lp-h">{{ a.parentHint }}</span>
          @if (form.err()['parentId']) { <span class="ww-error" id="lp-e">{{ form.err()['parentId'] }}</span> }</div>
      </ww-location-fields>
      @if (busy()) { <div role="status" class="ww-card"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ a.saving }}</div></div> }
      <div class="ww-formfoot"><a class="ww-btn" routerLink="/locations">{{ s.common.cancel }}</a></div>
    </form>
  `,
})
export class LocationAddPage implements OnInit {
  readonly s = loc;
  readonly a = loc.add;
  readonly req = en.common.required;
  readonly opt = en.common.optional;
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly saved = inject(Saved);
  readonly canCreate = inject(Session).can('locations.create');
  readonly types = signal<LocationType[]>([]);
  readonly parents = signal<SearchRow[]>([]);
  readonly parentTypeId = signal<string | null>(null);
  readonly typeOptions = computed(() => typesFor(this.types(), this.parentTypeId()));
  readonly noTypes = computed(() => this.typesLoaded() && this.types().filter((t) => !t.isRootType && t.active).length === 0);
  readonly typesLoaded = signal(false);
  readonly busy = signal(false);
  readonly actionError = signal<ApiError | null>(null);
  readonly form = new FormErrors();
  draft: LocationDraft = { name: '', nodeTypeId: '', parentId: '', shortCode: '', description: '', externalKey: '' };
  parentSearch = '';
  summaryText = () => Object.values(this.form.err()).join(' ');

  async ngOnInit(): Promise<void> {
    try {
      this.types.set(await this.api.get<LocationType[]>('/location-types'));
      this.typesLoaded.set(true);
      await this.findParents();
      const preset = this.route.snapshot.queryParamMap.get('parentId');
      if (preset) {
        if (!this.parents().some((p) => p.id === preset)) {
          const d = await this.api.get<LocationDetail>(`/locations/${preset}`);
          const row: SearchRow = { id: d.id, name: d.name, shortCode: d.shortCode, nodeTypeId: d.nodeTypeId, nodeTypeName: d.nodeTypeName, path: d.path.map((p) => p.name).join(' / '), status: d.status, level: d.level };
          this.parents.set([row, ...this.parents()]);
        }
        this.parentChanged(preset);
      }
    } catch (x) {
      this.actionError.set(x as ApiError);
    }
  }

  async findParents(): Promise<void> {
    const page = await this.api.get<{ items: SearchRow[] }>('/locations', { q: this.parentSearch.trim(), pageSize: 100 });
    const chosen = this.parents().find((p) => p.id === this.draft.parentId);
    this.parents.set(chosen && !page.items.some((p) => p.id === chosen.id) ? [chosen, ...page.items] : page.items);
  }

  parentChanged(id: string): void {
    this.draft.parentId = id;
    const p = this.parents().find((x) => x.id === id);
    this.parentTypeId.set(p?.nodeTypeId ?? null);
    if (this.draft.nodeTypeId && !this.typeOptions().some((t) => t.id === this.draft.nodeTypeId)) this.draft.nodeTypeId = '';
  }

  async save(): Promise<void> {
    if (this.form.set(validateLocation(this.draft))) return;
    this.busy.set(true);
    this.actionError.set(null);
    try {
      const d = this.draft;
      const created = await this.api.post<LocationDetail>('/locations', {
        name: d.name.trim(), nodeTypeId: d.nodeTypeId, parentId: d.parentId, shortCode: d.shortCode.trim(), description: d.description.trim() || null, externalKey: d.externalKey.trim() || null,
      });
      this.saved.saved(fmt(loc.add.savedToast, { name: created.name })); // UX1 rule 9.10: the toast replaces the Run 1 "was added" banner
      await this.router.navigate(['/locations', created.id]);
    } catch (x) {
      routeError(x, this.form, this.actionError);
    } finally {
      this.busy.set(false);
    }
  }
}

// ---------- move dialog ----------

export interface MoveData {
  id: string;
  name: string;
  rowVersion: number;
}

/** The Move location dialog (scr-ast-location-detail state "Move dialog"); it posts the move and shows field errors in place. */
@Component({
  selector: 'ww-move-dialog',
  imports: [FormsModule, MatDialogModule],
  template: `
    <h2 mat-dialog-title>{{ d.moveTitle }}</h2>
    <mat-dialog-content>
      <p>{{ body }}</p>
      @if (problem()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ problem() }}</p></div> }
      <div class="ww-field"><label for="mf">{{ a.findParent }} <span class="ww-req">{{ opt }}</span></label>
        <input class="ww-input" id="mf" type="search" [(ngModel)]="q" (keydown.enter)="$event.preventDefault(); find()" (change)="find()" /></div>
      <div class="ww-field" [class.is-invalid]="err()['newParentId']"><label for="mt">{{ d.moveTarget }} <span class="ww-req">{{ req }}</span></label>
        <select class="ww-select" id="mt" [(ngModel)]="target" [attr.aria-invalid]="!!err()['newParentId']" aria-describedby="mt-e">
          <option value="">{{ a.chooseParent }}</option>
          @for (p of options(); track p.id) { <option [value]="p.id">{{ p.path }}</option> }
        </select>
        @if (err()['newParentId']) { <span class="ww-error" id="mt-e">{{ err()['newParentId'] }}</span> }</div>
      <div class="ww-field" [class.is-invalid]="err()['reason']"><label for="mr">{{ d.moveReason }} <span class="ww-req">{{ req }}</span></label>
        <textarea class="ww-textarea" id="mr" maxlength="500" [(ngModel)]="reason" [attr.aria-invalid]="!!err()['reason']" aria-describedby="mr-e"></textarea>
        @if (err()['reason']) { <span class="ww-error" id="mr-e">{{ err()['reason'] }}</span> }</div>
    </mat-dialog-content>
    <mat-dialog-actions align="end">
      <button type="button" class="ww-btn" mat-dialog-close>{{ s.common.cancel }}</button>
      <button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="move()">{{ d.move }}</button>
    </mat-dialog-actions>
  `,
})
export class MoveDialog implements OnInit {
  readonly s = loc;
  readonly d = loc.detail;
  readonly a = loc.add;
  readonly req = en.common.required;
  readonly opt = en.common.optional;
  readonly data = inject<MoveData>(MAT_DIALOG_DATA);
  private readonly ref = inject(MatDialogRef<MoveDialog>);
  private readonly api = inject(Api);
  readonly body = fmt(loc.detail.moveBody, { name: this.data.name });
  readonly options = signal<SearchRow[]>([]);
  readonly err = signal<Record<string, string>>({});
  readonly problem = signal<string | null>(null);
  readonly busy = signal(false);
  q = '';
  target = '';
  reason = '';

  ngOnInit(): void {
    void this.find();
  }

  async find(): Promise<void> {
    const page = await this.api.get<{ items: SearchRow[] }>('/locations', { q: this.q.trim(), pageSize: 100 });
    this.options.set(page.items.filter((p) => p.id !== this.data.id));
  }

  async move(): Promise<void> {
    const e: Record<string, string> = {};
    if (!this.target) e['newParentId'] = loc.add.parentRequired;
    if (!this.reason.trim()) e['reason'] = loc.common.reason + ': ' + en.common.required;
    this.err.set(e);
    if (Object.keys(e).length) return;
    this.busy.set(true);
    this.problem.set(null);
    try {
      const r = await this.api.post<{ nodesMoved: number }>(`/locations/${this.data.id}/move`, { newParentId: this.target, reason: this.reason.trim(), rowVersion: this.data.rowVersion });
      this.ref.close(r);
    } catch (x) {
      if (x instanceof ApiError && x.kind === 'validation') this.err.set(x.fieldErrors());
      else this.problem.set(x instanceof ApiError ? (x.problem?.detail ?? x.message) : String(x));
    } finally {
      this.busy.set(false);
    }
  }
}

// ---------- scr-ast-location-detail ----------

export type LocationTab = 'overview' | 'children' | 'assets' | 'moves' | 'history';

/** scr-ast-location-detail (SCR-AST-003): overview edit, children, assets here, move history, roll-up link; move, close, reopen. */
@Component({
  selector: 'ww-location-detail',
  imports: [RouterLink, StateBanner, LocationFields, FormsModule, SortHeader, StatusBadge, ListFoot, MainAction, FriendlyPipe, FieldsFlags],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/locations">{{ s.nav.assets }}</a></li><li><a routerLink="/locations">{{ s.list.title }}</a></li><li aria-current="page">{{ node()?.name ?? s.list.title }}</li></ol></nav>
    @if (loadError(); as e) {
      @if (e.kind === 'not-found') {
        <div class="ww-empty"><h2>{{ notFound }}</h2><p>{{ s.common.notFoundBody }}</p><div class="ww-actions" style="justify-content:center"><a class="ww-btn" routerLink="/locations">{{ s.common.backToLocations }}</a></div></div>
      } @else {
        <ww-state [error]="e" [what]="d.what" [whatData]="d.whatData" [unavailableTitle]="d.unavailableTitle" [unavailableBody]="d.unavailableBody" (retry)="load()" />
      }
    } @else if (node(); as v) {
      <div class="ww-pagehead">
        <div><h1>{{ v.name }}</h1><p class="ww-sub">{{ sub(v) }}</p></div>
        <div class="ww-actions"><a class="ww-btn" routerLink="/records/exports/new">{{ d.exportTrail }}</a>
          @if (tab() === 'overview') {
            @if (saveWhy(v); as why) { <ww-main-action [label]="d.save" [disabledReason]="why" /> }
            @else { <div class="ww-mainaction"><button class="ww-btn ww-btn--primary" type="submit" form="location-form" [disabled]="busy()">{{ d.save }}</button></div> }
          }</div>
      </div>
      @if (!canEdit) { <p><span class="ww-chip ww-chip--info">{{ d.roleNote }}</span> {{ d.roleNoteBody }}</p> }
      @if (v.status === 'closed') {
        <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span>
          <div><h2>{{ v.isRoot ? d.siteClosedTitle : d.lockedTitle }}</h2><p>{{ v.isRoot ? d.siteClosedBody : lockedBody(v) }}</p>
            @if (canClose && !v.isRoot) { <div class="ww-actions"><button class="ww-btn" type="button" [disabled]="busy()" (click)="setOpen(v, true)">{{ d.reopen }}</button></div> }</div></div>
      } @else if (v.closedAncestorName) {
        <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><div><h2>{{ d.closedAboveTitle }}</h2><p>{{ closedAbove(v) }}</p></div></div>
      }
      @if (v.guidance.exceeded) {
        <div class="ww-banner ww-banner--stale" role="status" data-testid="depth-notice"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><div><h2>{{ d.depthTitle }}</h2><p>{{ depthBody(v) }}</p></div></div>
      }
      @if (notice()) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ notice() }}</p></div> }
      @if (form.summary()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ form.summary() }}</h2><p>{{ s.common.fixBelow }}</p></div></div> }
      @if (conflict()) {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ d.conflictTitle }}</h2><p>{{ conflictBody(v) }}</p><div class="ww-actions"><button type="button" class="ww-btn" (click)="load()">{{ d.reloadLatest }}</button></div></div></div>
      }
      <ww-state [error]="actionError()" [what]="d.what" (retry)="load()" />
      <nav class="ww-tabs" [attr.aria-label]="d.tabs">
        @for (t of tabs; track t.key) {
          <a [routerLink]="['/locations', v.id]" [queryParams]="t.key === 'overview' ? {} : { tab: t.key }" [attr.aria-current]="tab() === t.key ? 'page' : null">{{ t.label }}</a>
        }
      </nav>
      <div class="ww-actions" style="margin-bottom:16px">
        @if (canEdit && !v.isRoot) { <span><button class="ww-btn" type="button" [disabled]="busy() || v.status === 'closed'" (click)="move(v)">{{ d.move }}</button></span> }
        @if (canClose && !v.isRoot) {
          @if (v.status === 'active') { <span><button class="ww-btn" type="button" [disabled]="busy()" (click)="setOpen(v, false)">{{ d.close }}</button></span> }
          @else { <span><button class="ww-btn" type="button" [disabled]="busy()" (click)="setOpen(v, true)">{{ d.reopen }}</button></span> }
        }
        @if (canCreate) { <span><a class="ww-btn" [class.is-disabled]="!placeable(v)" [attr.aria-disabled]="!placeable(v)" [routerLink]="placeable(v) ? '/locations/new' : null" [queryParams]="{ parentId: v.id }">{{ d.addChild }}</a></span> }
        <a class="ww-btn" routerLink="/assets" [queryParams]="{ locationId: v.id }">{{ d.showAssets }}</a>
        <a class="ww-btn" [routerLink]="['/locations', v.id, 'timeline']">{{ d.openHistory }}</a>
        <a class="ww-btn" routerLink="/assets/labels" [queryParams]="{ locationId: v.id }">{{ d.printLabels }}</a>
      </div>
      @switch (tab()) {
        @case ('overview') {
          <div class="ww-card"><h2>{{ d.overview }}</h2>
            <form class="ww-form" id="location-form" [attr.aria-label]="d.overview" (submit)="$event.preventDefault(); save(v)" novalidate>
              <ww-location-fields [draft]="draft" [errors]="form.err()" [types]="typeOptions(v)" [disabled]="locked(v)">
                <div class="ww-field"><label for="lpar">{{ a.parent }} <span class="ww-req">{{ v.isRoot ? opt : req }}</span></label>
                  <select class="ww-select" id="lpar" disabled aria-describedby="lpar-h"><option>{{ v.parentPath ?? s.common.none }}</option></select>
                  <span class="ww-hint" id="lpar-h">{{ d.parentLocked }}</span></div>
              </ww-location-fields>
              <p><b>{{ d.statusLabel }}</b> <ww-status-badge [label]="v.status === 'active' ? s.common.open : s.common.closed" [tone]="v.status === 'active' ? 'success' : 'neutral'" />
                &nbsp; <b>{{ d.versionLabel }}</b> <span class="ww-num">{{ v.rowVersion }}</span> &nbsp; <b>{{ d.siteLabel }}</b> {{ siteText(v) }}</p>
              @if (v.isRoot) {
                <p class="ww-hint">{{ d.siteProfileRoot }} <a [routerLink]="['/admin/sites', v.id]">{{ d.siteDetail }}</a>. {{ d.rootEdit }}</p>
              } @else {
                <p class="ww-hint">{{ d.siteProfileNode }}</p>
              }
              <p class="ww-asof">{{ updated(v) }}</p>
            </form>
          </div>
          <!-- Run 9 R4 (PEN-40-AC1/AC2/AC4): custom fields and pack flags; writes need locations.edit on an open location -->
          @if (!v.isRoot) { <ww-fields-flags [base]="'/locations/' + v.id" [initial]="v" [canEdit]="canEdit && v.status === 'active'" /> }
        }
        @case ('children') {
          <div class="ww-card"><h2>{{ d.childrenTitle }}</h2>
            @if (v.children.length === 0) { <p>{{ d.noChildren }}</p> } @else {
              <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ d.childrenCaption }}</caption>
                <thead><tr><th wwSort="name" [state]="childSort" [label]="d.name"></th><th wwSort="type" [state]="childSort" [label]="d.type"></th><th wwSort="shortCode" [state]="childSort" [label]="d.shortCode"></th><th wwSort="status" [state]="childSort" [label]="d.status"></th></tr></thead>
                <tbody>@for (c of childRows(v); track c.id) {
                  <tr><td><a class="ww-rec" [routerLink]="['/locations', c.id]">{{ c.name }}</a></td><td>{{ c.nodeTypeName }}</td><td>{{ c.shortCode ?? s.common.dash }}</td>
                    <td><ww-status-badge [label]="c.status === 'active' ? s.common.open : s.common.closed" [tone]="c.status === 'active' ? 'success' : 'neutral'" /></td></tr>
                }</tbody></table></div>
              <ww-list-foot [shown]="v.children.length" [total]="v.children.length" [noun]="d.childrenNoun" [showZone]="false" />
            }
          </div>
        }
        @case ('assets') {
          <div class="ww-card"><h2>{{ d.assetsTitle }}</h2>
            @if (v.assets.length === 0) { <p>{{ d.noAssets }}</p> } @else {
              <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ d.assetsCaption }}</caption>
                <thead><tr><th wwSort="tag" [state]="assetSort" [label]="d.assetTag"></th><th wwSort="name" [state]="assetSort" [label]="d.assetName"></th><th wwSort="status" [state]="assetSort" [label]="d.status"></th></tr></thead>
                <tbody>@for (x of assetRows(v); track x.id) {
                  <tr><td><a class="ww-rec" [routerLink]="['/assets', x.id]">{{ x.tag }}</a></td><td>{{ x.name }}</td><td><ww-status-badge [label]="assetStatus(x.status)" [tone]="assetTone(x.status)" /></td></tr>
                }</tbody></table></div>
              <ww-list-foot [shown]="v.assets.length" [total]="v.assetCount" [noun]="d.assetsNoun" [showZone]="false" />
            }
          </div>
        }
        @case ('moves') {
          <div class="ww-card"><h2>{{ d.movesTitle }}</h2>
            @if (v.moves.length === 0) { <p>{{ d.noMoves }}</p> } @else {
              <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ d.movesCaption }}</caption>
                <thead><tr><th wwSort="movedAt" [state]="moveSort" [label]="d.movedAt"></th><th wwSort="by" [state]="moveSort" [label]="d.by"></th><th wwSort="old" [state]="moveSort" [label]="d.oldParent"></th><th wwSort="new" [state]="moveSort" [label]="d.newParent"></th><th scope="col">{{ s.common.reason }}</th></tr></thead>
                <tbody>@for (m of moveRows(v); track m.id) {
                  <tr><td><time [attr.datetime]="m.movedAt" [title]="at(m.movedAt, v)">{{ m.movedAt | friendly }}</time></td><td>{{ m.byName }}</td><td>{{ m.previousParentPath }}</td><td>{{ m.newParentPath }}</td><td>{{ m.reason }}</td></tr>
                }</tbody></table></div>
              <ww-list-foot [shown]="v.moves.length" [total]="v.moves.length" [noun]="d.movesNoun" [showZone]="false" />
            }
            <p class="ww-hint">{{ d.movesHint }}</p>
          </div>
        }
        @case ('history') {
          <div class="ww-card"><h2>{{ d.historyTitle }}</h2><p>{{ d.historyBody }}</p><a class="ww-btn" [routerLink]="['/locations', v.id, 'timeline']">{{ d.openHistory }}</a></div>
        }
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ loadingText }}</div></div>
    }
  `,
})
export class LocationDetailPage implements OnInit {
  readonly s = loc;
  readonly d = loc.detail;
  readonly a = loc.add;
  readonly req = en.common.required;
  readonly opt = en.common.optional;
  readonly notFound = en.common.notFound;
  readonly loadingText = fmt(loc.common.loadingWhat, { what: 'location' });
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly dialog = inject(MatDialog);
  private readonly session = inject(Session);
  private readonly saved = inject(Saved);
  // UX1 rule 9.3: the section tables come whole with the record and sort in the browser (Run 1 order until a header is chosen)
  readonly childSort = new SortState('');
  readonly assetSort = new SortState('');
  readonly moveSort = new SortState('');
  childRows = (v: LocationDetail) => this.childSort.apply(v.children, {
    name: (c) => c.name, type: (c) => c.nodeTypeName, shortCode: (c) => c.shortCode, status: (c) => c.status,
  });
  assetRows = (v: LocationDetail) => this.assetSort.apply(v.assets, { tag: (x) => x.tag, name: (x) => x.name, status: (x) => this.assetStatus(x.status) });
  moveRows = (v: LocationDetail) => this.moveSort.apply(v.moves, {
    movedAt: (m) => m.movedAt, by: (m) => m.byName, old: (m) => m.previousParentPath, new: (m) => m.newParentPath,
  });
  assetTone = (st: string) => (st === 'in_service' ? 'success' : st === 'out_of_service' ? 'danger' : 'neutral') as 'success' | 'danger' | 'neutral';
  /** UX1 rule 9.4: why Save is unavailable, or null when it can be used. */
  saveWhy = (v: LocationDetail): string | null =>
    !this.canEdit ? loc.detail.readOnlySaveWhy : v.isRoot ? loc.detail.rootEdit : v.status === 'closed' ? loc.detail.lockedWhy : null;
  readonly canEdit = this.session.can('locations.edit');
  readonly canCreate = this.session.can('locations.create');
  readonly canClose = this.session.can('locations.close');
  readonly node = signal<LocationDetail | null>(null);
  readonly types = signal<LocationType[]>([]);
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly conflict = signal(false);
  readonly notice = signal<string | null>(null);
  readonly busy = signal(false);
  readonly tab = signal<LocationTab>('overview');
  readonly form = new FormErrors();
  readonly tabs: { key: LocationTab; label: string }[] = [
    { key: 'overview', label: loc.detail.tabOverview }, { key: 'children', label: loc.detail.tabChildren }, { key: 'assets', label: loc.detail.tabAssets },
    { key: 'moves', label: loc.detail.tabMoves }, { key: 'history', label: loc.detail.tabHistory },
  ];
  private id = '';
  draft: LocationDraft = { name: '', nodeTypeId: '', parentId: '', shortCode: '', description: '', externalKey: '' };

  sub = (v: LocationDetail) => (v.isRoot ? loc.detail.subRoot : fmt(loc.detail.sub, { type: v.nodeTypeName, parent: v.parentPath ?? '' }));
  locked = (v: LocationDetail) => !this.canEdit || v.isRoot || v.status === 'closed';
  placeable = (v: LocationDetail) => v.status === 'active' && !v.closedAncestorName;
  siteText = (v: LocationDetail) => nodeLabel({ name: v.siteName, shortCode: v.siteShortCode, isRoot: true });
  at = (iso: string, v: LocationDetail) => whenIn(iso, v.siteTimeZone || 'UTC');
  updated = (v: LocationDetail) => fmt(loc.detail.updated, { time: this.at(v.updatedAt, v), name: v.updatedByName ?? '' });
  lockedBody = (v: LocationDetail) => fmt(loc.detail.lockedBody, { time: this.at(v.updatedAt, v), name: v.updatedByName ?? '' });
  closedAbove = (v: LocationDetail) => fmt(loc.detail.closedAboveBody, { name: v.closedAncestorName ?? '' });
  depthBody = (v: LocationDetail) => fmt(loc.detail.depthBody, { level: v.level, levels: v.guidance.warnAboveLevels ?? '', citation: v.guidance.citation ?? '' });
  conflictBody = (v: LocationDetail) => fmt(loc.detail.conflictBody, { name: v.name });
  assetStatus = (st: string) => loc.detail.assetStatus[st] ?? st;
  moreAssets = (v: LocationDetail) => fmt(loc.detail.moreAssets, { shown: v.assets.length, total: v.assetCount });

  /** The type of this node may change to another type allowed under its parent (its own type is always listed). */
  typeOptions(v: LocationDetail): LocationType[] {
    if (v.isRoot) return this.types().filter((t) => t.id === v.nodeTypeId);
    const parentType = v.path.length > 1 ? v.path[v.path.length - 2].nodeTypeId : null;
    const list = typesFor(this.types(), parentType);
    return list.some((t) => t.id === v.nodeTypeId) ? list : [...this.types().filter((t) => t.id === v.nodeTypeId), ...list];
  }

  ngOnInit(): void {
    this.route.queryParamMap.subscribe((q) => {
      const t = q.get('tab') as LocationTab | null;
      this.tab.set(t && this.tabs.some((x) => x.key === t) ? t : 'overview');
    });
    this.route.paramMap.subscribe((p) => {
      this.id = p.get('id') ?? '';
      this.node.set(null);
      this.notice.set(null);
      void this.load();
    });
    void this.api.get<LocationType[]>('/location-types').then((t) => this.types.set(t), () => undefined);
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    this.actionError.set(null);
    this.conflict.set(false);
    try {
      this.fill(await this.api.get<LocationDetail>(`/locations/${this.id}`));
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  private fill(v: LocationDetail): void {
    this.node.set(v);
    this.form.clear();
    this.draft = { name: v.name, nodeTypeId: v.nodeTypeId, parentId: v.parentId ?? '', shortCode: v.shortCode ?? '', description: v.description ?? '', externalKey: v.externalKey ?? '' };
  }

  async save(v: LocationDetail): Promise<void> {
    if (this.form.set(validateLocation(this.draft, false))) return;
    this.busy.set(true);
    this.actionError.set(null);
    this.notice.set(null);
    try {
      const d = this.draft;
      this.fill(await this.api.put<LocationDetail>(`/locations/${v.id}`, {
        name: d.name.trim(), nodeTypeId: d.nodeTypeId, shortCode: d.shortCode.trim(), description: d.description.trim() || null, externalKey: d.externalKey.trim() || null, rowVersion: v.rowVersion,
      }));
      this.saved.saved(fmt(loc.detail.savedToast, { name: this.node()?.name ?? v.name }));
    } catch (x) {
      if (x instanceof ApiError && x.status === 412) this.conflict.set(true);
      else routeError(x, this.form, this.actionError);
    } finally {
      this.busy.set(false);
    }
  }

  async move(v: LocationDetail): Promise<void> {
    const data: MoveData = { id: v.id, name: v.name, rowVersion: v.rowVersion };
    const r = await firstValueFrom(this.dialog.open(MoveDialog, { data, width: '560px' }).afterClosed());
    if (!r) return;
    await this.load();
    this.notice.set(fmt(loc.detail.moveDone, { name: v.name, nodes: (r as { nodesMoved: number }).nodesMoved }));
  }

  async setOpen(v: LocationDetail, open: boolean): Promise<void> {
    const data: ConfirmData = {
      title: fmt(open ? loc.detail.reopenTitle : loc.detail.closeTitle, { name: v.name }), body: open ? loc.detail.reopenBody : loc.detail.closeBody,
      records: [v.path.map((p) => p.name).join(' / ')], confirmLabel: open ? loc.detail.reopen : loc.detail.close, danger: !open, reasonLabel: loc.common.reasonForChange,
    };
    const reason = await firstValueFrom(this.dialog.open(ConfirmDialog, { data, width: '520px' }).afterClosed());
    if (typeof reason !== 'string' || !reason.trim()) return;
    this.busy.set(true);
    this.actionError.set(null);
    this.notice.set(null);
    try {
      this.fill(await this.api.post<LocationDetail>(`/locations/${v.id}/${open ? 'reopen' : 'close'}`, { reason, rowVersion: v.rowVersion }));
      this.notice.set(open ? loc.detail.reopenedNotice : loc.detail.closedNotice);
    } catch (x) {
      if (x instanceof ApiError && x.status === 412) this.conflict.set(true);
      else this.actionError.set(x as ApiError);
    } finally {
      this.busy.set(false);
    }
  }
}
