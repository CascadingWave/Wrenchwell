import { ChangeDetectionStrategy, Component, OnDestroy, OnInit, computed, effect, inject, signal, untracked } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Session } from '../../core/session'; // R5b labels
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { ast } from '../../core/strings/assets';
import { cus } from '../../core/strings/custody';
import { StateBanner } from '../../shell/ui';
import { Pager } from '../records/common';
import { SortHeader, SortState } from '../../shell/table/sort';
import { StatusBadge } from '../../shell/table/status-badge';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { FilterChips } from '../../shell/table/filter-chips';
import { SavedFilters } from '../../shell/table/saved-filters';
import { MainAction } from '../../shell/table/main-action';
import { AssetListItem, AssetLookups, AssetPage, BrowseLocation, sortQuery, statusText, statusTone } from './models';
import { HttpClient } from '@angular/common/http';
import { Toast } from '../../shell/toast';
import { exportCsv } from './csv-export';
import { astR7, astR15 } from './assets-strings-r7';

/** localStorage key of the last used location: the chain of node ids from the root to the node. */
export const LAST_LOCATION_KEY = 'ww.assets.lastLocation';

export interface AssetFilters {
  search: string;
  locationId: string;
  classId: string;
  status: string;
  criticalityLevelId: string;
  safetyCritical: string;
  siteId: string;
  packFlag: string;
  showRetired: boolean;
  /** Round E custody (AST-30): only assets that are checked out now. */
  checkedOut: boolean;
  /** Run 15 R7 (FDA-34): the control type attribute value in force today (sent as attr=control_type:<value>). */
  controlType: string;
}

/** Run 15 R7 (FDA-34): the choices of the control_type attribute (pack data: process, allergen, sanitation, other). */
export const CONTROL_TYPES = ['process', 'allergen', 'sanitation', 'other'];

export function emptyFilters(): AssetFilters {
  return { search: '', locationId: '', classId: '', status: '', criticalityLevelId: '', safetyCritical: '', siteId: '', packFlag: '', showRetired: false, checkedOut: false, controlType: '' };
}

/** The list query for a set of filters (blank values are not sent). Search is sent from 3 characters, or on Enter. */
export function assetQuery(f: AssetFilters, page: number, pageSize: number, forceSearch = false): Record<string, string | number | boolean | null> {
  const term = f.search.trim();
  return {
    search: term.length >= 3 || (forceSearch && term) ? term : null,
    locationId: f.locationId || null,
    includeBelow: f.locationId ? true : null,
    classId: f.classId || null,
    status: f.status || null,
    criticalityLevelId: f.criticalityLevelId || null,
    safetyCritical: f.safetyCritical === 'yes' ? true : f.safetyCritical === 'no' ? false : null,
    siteId: f.siteId || null,
    packFlag: f.packFlag || null,
    showRetired: f.showRetired ? true : null,
    checkedOut: f.checkedOut ? true : null,
    attr: f.controlType ? `control_type:${f.controlType}` : null, // Run 15 R7 (FDA-34)
    page,
    pageSize,
  };
}

interface TreeNode {
  node: BrowseLocation;
  depth: number;
  expanded: boolean;
  children: TreeNode[] | null;
}

interface Chip {
  key: keyof AssetFilters;
  label: string;
}

/** scr-ast-asset-list (SCR-AST-006, AST-04): location tree first, search and filters, server paging; retired hidden by default. */
@Component({
  selector: 'ww-asset-list',
  imports: [FormsModule, RouterLink, StateBanner, Pager, SortHeader, StatusBadge, ListFoot, EmptyState, FilterChips, SavedFilters, MainAction],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/assets">{{ s.title }}</a></li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}
        @if (lookups() && !lookups()!.canCreate) { <span class="ww-chip ww-chip--neutral">{{ c.readOnly }}</span> }</p>
        <p class="ww-hint">{{ s.roleNote }}</p></div>
      @if (lookups(); as lk) { <ww-main-action [label]="s.add" link="/assets/new" [disabledReason]="lk.canCreate ? '' : s.readOnlyWhy" /> }
    </div>
    <div class="ww-grid2">
      <div class="ww-card">
        <h2>{{ s.treeTitle }}</h2>
        @if (treeError()) { <p class="ww-hint" role="status">{{ s.treeUnavailable }}</p> }
        <ul class="ww-tree" [attr.aria-label]="s.treeLabel">
          <li><div class="ww-node" [attr.aria-current]="!filters.locationId ? 'true' : null">
            <button type="button" class="ww-btn--text ww-rec" (click)="pickLocation(null)">{{ s.allLocations }}</button></div></li>
          @for (t of visibleTree(); track t.node.id) {
            <li [style.margin-inline-start.px]="t.depth * 16">
              <div class="ww-node" [attr.aria-current]="filters.locationId === t.node.id ? 'true' : null">
                @if (t.node.hasChildren) {
                  <button class="ww-twisty" type="button" [attr.aria-expanded]="t.expanded" [attr.aria-label]="(t.expanded ? s.collapse : s.expand).replace('{name}', t.node.name)" (click)="toggle(t)">@if (t.expanded) { &#9662; } @else { &#9656; }</button>
                } @else { <span class="ww-twisty" aria-hidden="true"></span> }
                <button type="button" class="ww-btn--text ww-rec" (click)="pickLocation(t)">{{ nodeLabel(t) }}</button>
                @if (t.node.id === lastUsedId()) { <span class="ww-hint">&nbsp;{{ s.lastUsed }}</span> }
              </div>
            </li>
          }
        </ul>
      </div>
      <div>
        <form class="ww-filters" role="search" [attr.aria-label]="s.filterLabel" (ngSubmit)="apply(true)">
          <div class="ww-field ww-search"><label for="aq">{{ s.search }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="aq" name="aq" type="search" [(ngModel)]="filters.search" (ngModelChange)="searchTyped()" aria-describedby="aq-h" />
            <span class="ww-hint" id="aq-h">{{ s.searchHint }}</span></div>
          <div class="ww-field"><label for="aloc">{{ s.location }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="aloc" name="aloc" [(ngModel)]="filters.locationId"><option value="">{{ c.any }}</option>
              @for (l of lookups()?.locations ?? []; track l.id) { <option [value]="l.id">{{ l.path }}</option> }</select></div>
          <div class="ww-field"><label for="acls">{{ s.class }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="acls" name="acls" [(ngModel)]="filters.classId"><option value="">{{ c.any }}</option>
              @for (x of lookups()?.classes ?? []; track x.id) { <option [value]="x.id">{{ x.label }}</option> }</select></div>
          <div class="ww-field"><label for="ast">{{ s.status }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="ast" name="ast" [(ngModel)]="filters.status"><option value="">{{ c.any }}</option>
              @for (st of statuses(); track st) { <option [value]="st">{{ statusLabel(st) }}</option> }</select></div>
          <div class="ww-field"><label for="acr">{{ s.criticality }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="acr" name="acr" [(ngModel)]="filters.criticalityLevelId"><option value="">{{ c.any }}</option>
              @for (x of lookups()?.criticalityLevels ?? []; track x.id) { <option [value]="x.id">{{ x.label }}</option> }</select></div>
          <div class="ww-field"><label for="asc">{{ s.safety }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="asc" name="asc" [(ngModel)]="filters.safetyCritical"><option value="">{{ c.any }}</option><option value="yes">{{ c.yes }}</option><option value="no">{{ c.no }}</option></select></div>
          <div class="ww-field"><label for="asi">{{ s.site }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="asi" name="asi" [(ngModel)]="filters.siteId"><option value="">{{ c.any }}</option>
              @for (x of lookups()?.sites ?? []; track x.id) { <option [value]="x.id">{{ x.label }}</option> }</select></div>
          <div class="ww-field"><label for="apf">{{ s.packFlag }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="apf" name="apf" [(ngModel)]="filters.packFlag"><option value="">{{ c.any }}</option>
              @for (x of lookups()?.packFlags ?? []; track x.code) { <option [value]="x.code">{{ x.name }}</option> }</select></div>
          @if (foodFlags()) {
            <div class="ww-field"><label for="actl">{{ r15.controlType }} <span class="ww-req">{{ c.opt }}</span></label>
              <select class="ww-select" id="actl" name="actl" [(ngModel)]="filters.controlType"><option value="">{{ c.any }}</option>
                @for (x of controlTypes; track x) { <option [value]="x">{{ r15.controlTypes[x] ?? x }}</option> }</select></div>
          }
          <div class="ww-check"><input type="checkbox" id="aret" name="aret" [(ngModel)]="filters.showRetired" /><label for="aret">{{ s.showRetired }}</label></div>
          <div class="ww-check"><input type="checkbox" id="aout" name="aout" [(ngModel)]="filters.checkedOut" /><label for="aout">{{ cu.filter }}</label></div>
          <button class="ww-btn" type="submit">{{ c.apply }}</button>
          <ww-saved-filters listId="assets" [current]="filtersAsRecord()" (apply)="applySaved($event)" />
        </form>
        <ww-filter-chips [chips]="chips()" (remove)="clearOne($any($event))" (clearAll)="clearAll()" />
        <div class="ww-actions" style="margin-bottom:12px">
          <!-- R5b labels start -->
          <span><a class="ww-btn" routerLink="/assets/scan">{{ s.scan }}</a></span>
          @if (canLabel) { <span><a class="ww-btn" routerLink="/assets/labels" [queryParams]="labelQuery()">{{ s.print }}</a></span> }
          <!-- R5b labels end -->
          <!-- Run 7 R3 (ONB-R7-6): the CSV export of the applied filters -->
          @if (canExport) { <span><button type="button" class="ww-btn" [disabled]="exporting()" (click)="exportList()" aria-describedby="ast-export-h">{{ r7.exportCsv }}</button>
            <span class="ww-hint" id="ast-export-h">{{ r7.exportHint }}</span></span> }
        </div>
        @if (exportError(); as x) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ x }}</p></div></div> }
        <ww-state [error]="error()" [what]="s.what" [whatData]="s.whatData" [unavailableTitle]="s.unavailableTitle" [unavailableBody]="s.unavailableBody" (retry)="load()" />
        @if (loading()) {
          <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
        } @else if (page(); as p) {
          @if (!p.anyAssets) {
            <ww-empty-state [title]="s.empty" [body]="s.emptyBody">
              @if (lookups()?.canCreate) { <a class="ww-btn ww-btn--primary" routerLink="/assets/new">{{ s.add }}</a> }</ww-empty-state>
          } @else if (p.items.length === 0) {
            <ww-empty-state [title]="s.noResults" [body]="s.noResultsBody">
              <button type="button" class="ww-btn" (click)="clearAll()">{{ c.clearAll }}</button></ww-empty-state>
          } @else {
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
              <caption class="ww-sr">{{ s.caption }}</caption>
              <thead><tr><th wwSort="tag" [state]="sort" [label]="s.tag" (sorted)="resort()"></th><th wwSort="name" [state]="sort" [label]="s.name" (sorted)="resort()"></th><th scope="col">{{ s.className }}</th><th scope="col">{{ s.locationCol }}</th>
                <th wwSort="status" [state]="sort" [label]="s.statusCol" (sorted)="resort()"></th><th scope="col">{{ s.criticalityCol }}</th><th scope="col">{{ s.flags }}</th><th scope="col"><span class="ww-sr">{{ s.actions }}</span></th></tr></thead>
              <tbody>@for (r of p.items; track r.id) {
                <tr>
                  <td><a class="ww-rec" [routerLink]="['/assets', r.id]">{{ r.tag }}</a>
                    @if (r.matchedOldTag) { <span class="ww-hint">&nbsp;{{ oldTag(r) }}</span> }</td>
                  <td>{{ r.name }}</td><td>{{ r.className }}</td><td>{{ r.locationPath }}</td>
                  <td><ww-status-badge [label]="statusLabel(r.status)" [tone]="tone(r.status)" />
                    @if (r.checkedOut) { <span class="ww-chip ww-chip--info">{{ r.custodyOverdue ? cu.outOverdue : cu.out }}</span> }</td>
                  <td>{{ r.criticalityLabel ?? c.dash }}</td>
                  <td>@if (hasFlags(r)) {
                      <span class="ww-chip-set">
                        @if (r.safetyCritical) { <span class="ww-chip ww-chip--warning">{{ s.safetyCritical }}</span> }
                        @if (r.needsCompletion) { <span class="ww-chip ww-chip--info">{{ s.needsCompletion }}</span> }
                        @if (r.isCatchAll) { <span class="ww-chip ww-chip--neutral">{{ s.catchAll }}</span> }
                        @for (f of r.packFlags; track f) { <span class="ww-chip ww-chip--neutral">{{ flagName(f) }}</span> }
                      </span>
                    } @else { {{ c.dash }} }</td>
                  <td><div class="ww-rowact"><a class="ww-btn ww-btn-sm" [routerLink]="['/assets', r.id]" [attr.aria-label]="openLabel(r)">{{ c.view }}</a></div></td>
                </tr>
              }</tbody>
            </table></div>
            <ww-list-foot [shown]="p.items.length" [total]="p.total" [noun]="s.noun" [filtered]="chips().length > 0" [showZone]="false">
              <ww-pager [total]="p.total" [size]="pageSize" [page]="pageNo()" (pageChange)="goPage($event)" /></ww-list-foot>
          }
        }
      </div>
    </div>
  `,
})
export class AssetListPage implements OnInit, OnDestroy {
  readonly s = ast.list;
  readonly c = ast.common;
  readonly cu = cus.assetList;
  readonly pageSize = 25;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  // R5b labels start
  readonly canLabel = inject(Session).can('labels.view');
  // Run 7 R3 (ONB-R7-6): Export CSV with assets.export
  readonly r7 = astR7;
  private readonly http = inject(HttpClient);
  private readonly toast = inject(Toast);
  readonly canExport = inject(Session).can('assets.export');
  readonly exporting = signal(false);
  readonly exportError = signal<string | null>(null);
  async exportList(): Promise<void> {
    if (this.exporting()) return;
    const f = this.applied();
    this.exporting.set(true);
    this.exportError.set(null);
    try {
      const refused = await exportCsv(this.http, '/assets/export.csv', {
        siteId: f.siteId || null, includeRetired: 'true', // review fix round 2 (37): only what the server applies
      }, astR7.exportFailed);
      if (refused) this.exportError.set(refused);
      else this.toast.show(astR7.exported);
    } finally {
      this.exporting.set(false);
    }
  }
  /** The label print selection: the location filter's subtree, else the assets on this page. */
  readonly labelQuery = () => (this.applied().locationId ? { locationId: this.applied().locationId } : { assetIds: (this.page()?.items ?? []).map((a) => a.id).join(',') || null });
  // R5b labels end
  readonly lookups = signal<AssetLookups | null>(null);
  readonly page = signal<AssetPage | null>(null);
  readonly loading = signal(true);
  readonly error = signal<ApiError | null>(null);
  readonly treeError = signal(false);
  readonly pageNo = signal(1);
  readonly tree = signal<TreeNode[]>([]);
  readonly lastUsedId = signal<string | null>(null);
  /** The filters last applied (chips show these, not half-typed values). */
  readonly applied = signal<AssetFilters>(emptyFilters());
  readonly visibleTree = computed(() => {
    const out: TreeNode[] = [];
    const walk = (nodes: TreeNode[]) => {
      for (const t of nodes) {
        out.push(t);
        if (t.expanded && t.children) walk(t.children);
      }
    };
    walk(this.tree());
    return out;
  });
  readonly chips = computed<Chip[]>(() => {
    const f = this.applied();
    const l = this.lookups();
    const out: Chip[] = [];
    if (f.search.trim()) out.push({ key: 'search', label: fmt(ast.list.chipSearch, { value: f.search.trim() }) });
    if (f.locationId) out.push({ key: 'locationId', label: fmt(ast.list.chipLocation, { value: l?.locations.find((x) => x.id === f.locationId)?.path ?? this.nodeName(f.locationId) }) });
    if (f.classId) out.push({ key: 'classId', label: fmt(ast.list.chipClass, { value: l?.classes.find((x) => x.id === f.classId)?.label ?? '' }) });
    if (f.status) out.push({ key: 'status', label: fmt(ast.list.chipStatus, { value: statusText(f.status) }) });
    if (f.criticalityLevelId) out.push({ key: 'criticalityLevelId', label: fmt(ast.list.chipCriticality, { value: l?.criticalityLevels.find((x) => x.id === f.criticalityLevelId)?.label ?? '' }) });
    if (f.safetyCritical) out.push({ key: 'safetyCritical', label: fmt(ast.list.chipSafety, { value: f.safetyCritical === 'yes' ? ast.common.yes : ast.common.no }) });
    if (f.siteId) out.push({ key: 'siteId', label: fmt(ast.list.chipSite, { value: l?.sites.find((x) => x.id === f.siteId)?.label ?? '' }) });
    if (f.packFlag) out.push({ key: 'packFlag', label: fmt(ast.list.chipPack, { value: this.flagName(f.packFlag) }) });
    if (f.showRetired) out.push({ key: 'showRetired', label: ast.list.chipRetired });
    if (f.checkedOut) out.push({ key: 'checkedOut', label: cus.assetList.chip });
    if (f.controlType) out.push({ key: 'controlType', label: fmt(astR15.chipControlType, { value: astR15.controlTypes[f.controlType] ?? f.controlType }) });
    return out;
  });
  // R6d PLT-11 AC4: the top-bar site switcher narrows the list to the chosen site (the API never widens past the scope)
  private readonly session = inject(Session);
  filters: AssetFilters = { ...emptyFilters(), siteId: this.session.siteId() };
  private readonly followSite = effect(() => {
    const site = this.session.siteId();
    untracked(() => {
      if (this.filters.siteId === site) return;
      this.filters.siteId = site;
      this.apply(true);
    });
  });
  private searchTimer: ReturnType<typeof setTimeout> | null = null;
  private seq = 0;

  statusLabel = statusText;
  /** Run 15 R7 (FDA-34): the control type filter is shown where a Food flag is known (the lookups list a food.* pack flag). */
  readonly r15 = astR15;
  readonly controlTypes = CONTROL_TYPES;
  readonly foodFlags = computed(() => (this.lookups()?.packFlags ?? []).some((x) => (x.code ?? '').startsWith('food.')));
  statuses = () => (this.filters.showRetired ? ['in_service', 'out_of_service', 'standby', 'retired', 'disposed'] : ['in_service', 'out_of_service', 'standby']);
  tone = statusTone;
  /** UX1 rule 9.3: server sort (keys tag, name, status; contract E), kept across paging. */
  readonly sort = new SortState('tag');
  oldTag = (r: AssetListItem) => fmt(ast.list.oldTag, { tag: r.matchedOldTag ?? '' });
  openLabel = (r: AssetListItem) => fmt(ast.list.openAsset, { tag: r.tag });
  hasFlags = (r: AssetListItem) => r.safetyCritical || r.needsCompletion || r.isCatchAll || r.packFlags.length > 0;
  nodeLabel = (t: TreeNode) => fmt(ast.list.count, { name: t.node.name, count: t.node.assetCount });
  /** UX1 rule 9.6: the applied filters as a saved-filter record (blank values left out). */
  filtersAsRecord = (): Record<string, string> => {
    const out: Record<string, string> = {};
    for (const [k, v] of Object.entries(this.applied())) if (v !== '' && v !== false) out[k] = String(v);
    return out;
  };

  ngOnInit(): void {
    void this.api.get<AssetLookups>('/assets/lookups').then((l) => this.lookups.set(l), () => undefined);
    void this.loadTree();
    // UX1 rule 9.2: quick find's "Show all assets" opens /assets?q=<text>: the list starts filtered by that search
    const q = this.route.snapshot.queryParamMap.get('q')?.trim();
    if (q) {
      this.filters.search = q.slice(0, 100);
      this.apply(true);
      return;
    }
    void this.load();
  }

  ngOnDestroy(): void {
    if (this.searchTimer) clearTimeout(this.searchTimer);
  }

  flagName(code: string): string {
    return this.lookups()?.packFlags.find((f) => f.code === code)?.name ?? code;
  }

  private nodeName(id: string): string {
    return this.visibleTree().find((t) => t.node.id === id)?.node.name ?? '';
  }

  /** Search runs as the user types from 3 characters (debounced); clearing the box reloads too. */
  searchTyped(): void {
    if (this.searchTimer) clearTimeout(this.searchTimer);
    const term = this.filters.search.trim();
    if (term.length >= 3 || term.length === 0) this.searchTimer = setTimeout(() => this.apply(false), 300);
  }

  apply(forceSearch: boolean): void {
    if (this.searchTimer) clearTimeout(this.searchTimer);
    this.pageNo.set(1);
    void this.load(forceSearch);
  }

  clearOne(key: keyof AssetFilters): void {
    const blank = emptyFilters();
    (this.filters as unknown as Record<string, unknown>)[key] = blank[key];
    this.apply(true);
  }

  clearAll(): void {
    this.filters = emptyFilters();
    this.apply(false);
    setTimeout(() => document.getElementById('aq')?.focus());
  }

  applySaved(r: Record<string, string>): void {
    this.filters = { ...emptyFilters(), ...r, showRetired: r['showRetired'] === 'true', checkedOut: r['checkedOut'] === 'true' } as AssetFilters;
    this.apply(true);
  }

  resort(): void {
    this.pageNo.set(1);
    void this.load(true);
  }

  goPage(n: number): void {
    this.pageNo.set(n);
    void this.load(true);
  }

  async load(forceSearch = true): Promise<void> {
    const mine = ++this.seq;
    const snapshot = { ...this.filters };
    this.loading.set(true);
    this.error.set(null);
    try {
      const page = await this.api.get<AssetPage>('/assets', { ...assetQuery(snapshot, this.pageNo(), this.pageSize, forceSearch), ...sortQuery(this.sort, 'tag') });
      if (mine !== this.seq) return;
      this.applied.set(snapshot);
      this.page.set(page);
    } catch (x) {
      if (mine !== this.seq) return;
      this.page.set(null);
      this.error.set(x as ApiError);
    } finally {
      if (mine === this.seq) this.loading.set(false);
    }
  }

  // ---------- location tree ----------

  private async children(parentId: string | null): Promise<TreeNode[]> {
    const nodes = await this.api.get<BrowseLocation[]>('/assets/browse/locations', { parentId });
    return nodes.map((node) => ({ node, depth: 0, expanded: false, children: null }));
  }

  /** Roots first, then the remembered chain expanded down to the last used location (AST-04 S1). */
  async loadTree(): Promise<void> {
    try {
      const roots = await this.children(null);
      let chain: string[] = [];
      try {
        chain = JSON.parse(localStorage.getItem(LAST_LOCATION_KEY) ?? '[]') as string[];
      } catch {
        chain = [];
      }
      let level = roots;
      let depth = 0;
      for (const id of Array.isArray(chain) ? chain : []) {
        const t = level.find((x) => x.node.id === id);
        if (!t) break;
        t.depth = depth;
        this.lastUsedId.set(id);
        if (!t.node.hasChildren) break;
        t.children = (await this.children(t.node.id)).map((c) => ({ ...c, depth: depth + 1 }));
        t.expanded = true;
        level = t.children;
        depth++;
      }
      this.tree.set(roots);
    } catch {
      this.treeError.set(true);
    }
  }

  async toggle(t: TreeNode): Promise<void> {
    if (!t.expanded && !t.children) {
      try {
        t.children = (await this.children(t.node.id)).map((c) => ({ ...c, depth: t.depth + 1 }));
      } catch {
        this.treeError.set(true);
        return;
      }
    }
    t.expanded = !t.expanded;
    this.tree.set([...this.tree()]);
  }

  /** Choosing a node filters the list to that location and everything below, and remembers it. */
  pickLocation(t: TreeNode | null): void {
    this.filters.locationId = t ? t.node.id : '';
    if (t) {
      const chain = this.chainTo(t.node.id);
      try {
        localStorage.setItem(LAST_LOCATION_KEY, JSON.stringify(chain));
      } catch {
        // storage may be unavailable (private mode); the tree still works
      }
      this.lastUsedId.set(t.node.id);
    }
    this.apply(true);
  }

  private chainTo(id: string): string[] {
    const find = (nodes: TreeNode[], path: string[]): string[] | null => {
      for (const t of nodes) {
        const next = [...path, t.node.id];
        if (t.node.id === id) return next;
        if (t.children) {
          const r = find(t.children, next);
          if (r) return r;
        }
      }
      return null;
    };
    return find(this.tree(), []) ?? [id];
  }
}
