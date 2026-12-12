import { ChangeDetectionStrategy, Component, DestroyRef, OnInit, computed, inject, signal } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { wo } from '../../core/strings/work-orders';
import { wo3 } from '../../core/strings/work-orders-r3b';
import { wo4 } from '../../core/strings/work-orders-r4a';
import { w7 } from '../../core/strings/work-orders-r7a';
import { StateBanner } from '../../shell/ui';
import { StatusBadge } from '../../shell/table/status-badge';
import { ListFoot } from '../../shell/table/list-foot';
import { MainAction } from '../../shell/table/main-action';
import { FilterChip, FilterChips } from '../../shell/table/filter-chips';
import { SavedFilters } from '../../shell/table/saved-filters';
import { SortHeader, SortState } from '../../shell/table/sort';
import { Pager } from '../records/common';
import { downloadFile } from '../imports/models';
import { WOM_LIST_FILTER_FORM } from './form-keys';
import { w6 } from '../../core/strings/work-orders-r6a';
import { LookupCustomField, STATUS_CODES, WorkOrderLookups, WorkOrderStatusView, statusText, statusTone } from './models';
import { PROJECT_ANY, PROJECT_CHIP, PROJECT_LABEL, ProjectPick, projectPicks } from './wo-project-pick';
import { BulkSelection, ListState, R7aListItem, SAVED_VIEWS_LIST_ID, bulkOffered, customCell, exportUrl, listParams, viewFilters, viewState } from './models-r7a';

/** The page of GET /work-orders with the R7a item fields (H3). */
interface ListPage {
  items: R7aListItem[];
  total: number;
  page: number;
  pageSize: number;
}

type BoolText = '' | 'true' | 'false';

/**
 * scr-wom-list (/work-orders; WOM-02, WOM-04, WOM-08, WOM-37, WOM-38, WOM-40): the caller's sites only (server). R7a (contract
 * F121-F124): server search (number, title, description, asset, location, alias), filters (status, type, priority, safety flag,
 * assigned to; under More filters planned or unplanned, generated, imported, the due date range and ONE custom field), the column
 * chooser for custom fields, server sort (the header buttons and Sort by) and paging, saved views (ww-saved-filters, listId
 * work-orders: filters, sort and columns), Export CSV with the same query (work_orders.export; the download comes through the API)
 * and, above the phone breakpoint for work_orders.edit holders, row selection with Bulk actions (scr-wom-bulk). At 760 px and below
 * the rows are cards with the status and the due date, and there are no bulk controls (WOM-37 AC5). The applied query is kept in
 * the URL, so a refresh or Back keeps the list. The main action Add work order is disabled with the reason for a role without create.
 * R6a (contract F100): the "Awaiting verification" view (?view=awaiting_verification; the verifier's queue), a chip like the filters.
 */
@Component({
  selector: 'ww-wo-list',
  imports: [RouterLink, StateBanner, StatusBadge, ListFoot, MainAction, FilterChips, Pager, SavedFilters, SortHeader],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: { class: 'ww-wo' },
  styles: [`
    .ww-wl-more{flex:1 1 100%;min-width:0}
    .ww-wl-more>summary{cursor:pointer;font-weight:600;padding:var(--ww-s1) 0}
    .ww-wl-more .ww-filters{margin:var(--ww-s2) 0 0}
    .ww-wl-bar{margin-bottom:var(--ww-s3)}
    .ww-wl-cols{display:flex;flex-wrap:wrap;gap:var(--ww-s2) var(--ww-s4)}
    .ww-wl-sel{width:2.5rem}
    .ww-wl-cards{list-style:none;margin:0;padding:0}
    .ww-wl-cards>li{margin-bottom:var(--ww-s2);min-width:0}
    .ww-wl-cards p{margin:0 0 var(--ww-s1);overflow-wrap:anywhere}
    .ww-wl-head{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:center}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/work-orders">{{ s.title }}</a></li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p>
        <p class="ww-sub"><a routerLink="/work-orders/approvals">{{ approvalsLink }}</a><span aria-hidden="true"> | </span><a routerLink="/work-orders"
          [queryParams]="{ view: awaitingView }" (click)="showView(awaitingView)">{{ awaitingLabel }}</a>@if (canChecklists) { <span aria-hidden="true"> | </span><a routerLink="/checklists/templates">{{ checklistsLink }}</a> }</p></div>
      <ww-main-action [label]="s.add" [link]="canCreate ? '/work-orders/new' : null" [disabledReason]="canCreate ? '' : s.addWhy" />
    </div>
    @if (denied()) {
      <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
        <div><h2>{{ s.deniedTitle }}</h2><p>{{ deniedText() }}</p></div></div>
    } @else {
      @let f = draft();
      <form class="ww-filters" role="search" [attr.data-ww-form]="formKey" [attr.aria-label]="s.filterLabel" (submit)="$event.preventDefault(); apply()">
        <div class="ww-field ww-search"><label for="wq">{{ s.search }} <span class="ww-req">{{ c.opt }}</span></label>
          <input class="ww-input" id="wq" name="wq" type="search" maxlength="200" [value]="f.q ?? ''" (input)="set('q', $any($event.target).value)" aria-describedby="wq-h" />
          <span class="ww-hint" id="wq-h">{{ s.searchHint }}</span></div>
        <div class="ww-field"><label for="wst">{{ s.status }} <span class="ww-req">{{ c.opt }}</span></label>
          <select class="ww-select" id="wst" name="wst" (change)="set('status', $any($event.target).value)">
            <option value="" [selected]="!f.status">{{ s.anyStatus }}</option>
            @for (st of statusOptions(); track st.code) { <option [value]="st.code" [selected]="st.code === f.status">{{ st.label }}</option> }
          </select></div>
        <div class="ww-field"><label for="wty">{{ r.type }} <span class="ww-req">{{ c.opt }}</span></label>
          <select class="ww-select" id="wty" name="wty" (change)="set('typeId', $any($event.target).value)">
            <option value="" [selected]="!f.typeId">{{ r.any }}</option>
            @for (t of types(); track t.valueId) { <option [value]="t.valueId" [selected]="t.valueId === f.typeId">{{ t.label }}</option> }
          </select></div>
        <div class="ww-field"><label for="wpr">{{ r.priority }} <span class="ww-req">{{ c.opt }}</span></label>
          <select class="ww-select" id="wpr" name="wpr" (change)="set('priorityId', $any($event.target).value)">
            <option value="" [selected]="!f.priorityId">{{ r.any }}</option>
            @for (p of priorities(); track p.valueId) { <option [value]="p.valueId" [selected]="p.valueId === f.priorityId">{{ p.label }}</option> }
          </select></div>
        <div class="ww-field"><label for="wsf">{{ r.safety }} <span class="ww-req">{{ c.opt }}</span></label>
          <select class="ww-select" id="wsf" name="wsf" (change)="setBool('safety', $any($event.target).value)">
            <option value="" [selected]="b(f.safety) === ''">{{ r.any }}</option>
            <option value="true" [selected]="b(f.safety) === 'true'">{{ r.safetyOn }}</option>
            <option value="false" [selected]="b(f.safety) === 'false'">{{ r.safetyOff }}</option>
          </select></div>
        <div class="ww-field"><label for="wass">{{ r.assigned }} <span class="ww-req">{{ c.opt }}</span></label>
          <select class="ww-select" id="wass" name="wass" (change)="setAssigned($any($event.target).value)">
            <option value="" [selected]="assigned() === ''">{{ r.anyone }}</option>
            <option value="me" [selected]="assigned() === 'me'">{{ r.mine }}</option>
            <option value="none" [selected]="assigned() === 'none'">{{ r.unassigned }}</option>
          </select></div>
        <button class="ww-btn" type="submit">{{ s.apply }}</button>
        <details class="ww-wl-more" [open]="moreOpen()" (toggle)="moreOpen.set($any($event.target).open)">
          <summary>{{ r.more }}</summary>
          <div class="ww-filters">
            @if (canProjects) {
              <div class="ww-field"><label for="wprj">{{ projectLabel }} <span class="ww-req">{{ c.opt }}</span></label>
                <select class="ww-select" id="wprj" name="wprj" (change)="set('projectId', $any($event.target).value)">
                  <option value="" [selected]="!f.projectId">{{ projectAny }}</option>
                  @for (p of projects(); track p.id) { <option [value]="p.id" [selected]="p.id === f.projectId">{{ p.label }}</option> }
                </select></div>
            }
            <div class="ww-field"><label for="wpl">{{ r.planned }} <span class="ww-req">{{ c.opt }}</span></label>
              <select class="ww-select" id="wpl" name="wpl" (change)="setBool('planned', $any($event.target).value)">
                <option value="" [selected]="b(f.planned) === ''">{{ r.any }}</option>
                <option value="true" [selected]="b(f.planned) === 'true'">{{ r.plannedYes }}</option>
                <option value="false" [selected]="b(f.planned) === 'false'">{{ r.plannedNo }}</option>
              </select></div>
            <div class="ww-field"><label for="wgen">{{ r.generated }} <span class="ww-req">{{ c.opt }}</span></label>
              <select class="ww-select" id="wgen" name="wgen" (change)="setBool('generated', $any($event.target).value)">
                <option value="" [selected]="b(f.generated) === ''">{{ r.any }}</option>
                <option value="true" [selected]="b(f.generated) === 'true'">{{ r.generatedYes }}</option>
                <option value="false" [selected]="b(f.generated) === 'false'">{{ r.generatedNo }}</option>
              </select></div>
            <div class="ww-field"><label for="wimp">{{ r.imported }} <span class="ww-req">{{ c.opt }}</span></label>
              <select class="ww-select" id="wimp" name="wimp" (change)="setBool('imported', $any($event.target).value)">
                <option value="" [selected]="b(f.imported) === ''">{{ r.any }}</option>
                <option value="true" [selected]="b(f.imported) === 'true'">{{ r.importedYes }}</option>
                <option value="false" [selected]="b(f.imported) === 'false'">{{ r.importedNo }}</option>
              </select></div>
            <div class="ww-field"><label for="wdf">{{ r.dueFrom }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="wdf" name="wdf" type="date" [value]="f.dueFrom ?? ''" (change)="set('dueFrom', $any($event.target).value)" /></div>
            <div class="ww-field"><label for="wdt">{{ r.dueTo }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="wdt" name="wdt" type="date" [value]="f.dueTo ?? ''" (change)="set('dueTo', $any($event.target).value)" /></div>
            <div class="ww-field"><label for="wso">{{ r.sort }} <span class="ww-req">{{ c.opt }}</span></label>
              <select class="ww-select" id="wso" name="wso" (change)="set('sort', $any($event.target).value)">
                @for (o of sortOptions; track o.value) { <option [value]="o.value" [selected]="(f.sort ?? '') === o.value">{{ o.label }}</option> }
              </select></div>
            <div class="ww-field"><label for="wsd">{{ r.dir }} <span class="ww-req">{{ c.opt }}</span></label>
              <select class="ww-select" id="wsd" name="wsd" (change)="set('dir', $any($event.target).value)">
                <option value="" [selected]="!f.dir">{{ r.any }}</option>
                <option value="asc" [selected]="f.dir === 'asc'">{{ r.asc }}</option>
                <option value="desc" [selected]="f.dir === 'desc'">{{ r.desc }}</option>
              </select></div>
            @if (customFields().length) {
              <div class="ww-field"><label for="wcf">{{ r.custom }} <span class="ww-req">{{ c.opt }}</span></label>
                <select class="ww-select" id="wcf" name="wcf" (change)="setCustomField($any($event.target).value)" aria-describedby="wcf-h">
                  <option value="" [selected]="!f.customFieldId">{{ r.noCustom }}</option>
                  @for (cf of customFields(); track cf.id) { <option [value]="cf.id" [selected]="cf.id === f.customFieldId">{{ cf.label }}</option> }
                </select>
                <span class="ww-hint" id="wcf-h">{{ r.customHint }}</span></div>
              @if (customField(); as cf) {
                @switch (cf.dataKind) {
                  @case ('number') {
                    <div class="ww-field"><label for="wcmin">{{ r.customMin }} <span class="ww-req">{{ c.opt }}</span></label>
                      <input class="ww-input" id="wcmin" name="wcmin" type="text" inputmode="decimal" [value]="f.customMin ?? ''" (input)="set('customMin', $any($event.target).value)" /></div>
                    <div class="ww-field"><label for="wcmax">{{ r.customMax }} <span class="ww-req">{{ c.opt }}</span></label>
                      <input class="ww-input" id="wcmax" name="wcmax" type="text" inputmode="decimal" [value]="f.customMax ?? ''" (input)="set('customMax', $any($event.target).value)" /></div>
                  }
                  @case ('date') {
                    <div class="ww-field"><label for="wcfr">{{ r.customMin }} <span class="ww-req">{{ c.opt }}</span></label>
                      <input class="ww-input" id="wcfr" name="wcfr" type="date" [value]="f.customFrom ?? ''" (change)="set('customFrom', $any($event.target).value)" /></div>
                    <div class="ww-field"><label for="wcto">{{ r.customMax }} <span class="ww-req">{{ c.opt }}</span></label>
                      <input class="ww-input" id="wcto" name="wcto" type="date" [value]="f.customTo ?? ''" (change)="set('customTo', $any($event.target).value)" /></div>
                  }
                  @case ('choice') {
                    <div class="ww-field"><label for="wcv">{{ r.customValue }} <span class="ww-req">{{ c.opt }}</span></label>
                      <select class="ww-select" id="wcv" name="wcv" (change)="set('customValue', $any($event.target).value)">
                        <option value="" [selected]="!f.customValue">{{ r.any }}</option>
                        @for (ch of cf.choices ?? []; track ch) { <option [value]="ch" [selected]="ch === f.customValue">{{ ch }}</option> }
                      </select></div>
                  }
                  @case ('boolean') {
                    <div class="ww-field"><label for="wcv">{{ r.customValue }} <span class="ww-req">{{ c.opt }}</span></label>
                      <select class="ww-select" id="wcv" name="wcv" (change)="set('customValue', $any($event.target).value)">
                        <option value="" [selected]="!f.customValue">{{ r.any }}</option>
                        <option value="true" [selected]="f.customValue === 'true'">{{ c.yes }}</option>
                        <option value="false" [selected]="f.customValue === 'false'">{{ c.no }}</option>
                      </select></div>
                  }
                  @default {
                    <div class="ww-field"><label for="wcv">{{ r.customValue }} <span class="ww-req">{{ c.opt }}</span></label>
                      <input class="ww-input" id="wcv" name="wcv" type="text" maxlength="200" [value]="f.customValue ?? ''" (input)="set('customValue', $any($event.target).value)" /></div>
                  }
                }
              }
            }
          </div>
        </details>
      </form>
      <ww-saved-filters [listId]="savedListId" [current]="savedCurrent()" (apply)="applySaved($event)" />
      <ww-filter-chips [chips]="chips()" (remove)="removeChip($event)" (clearAll)="clearAll()" />
      @if (customFields().length) {
        <details class="ww-wl-more ww-wl-bar">
          <summary>{{ r.columns }}</summary>
          <fieldset class="ww-fieldset" aria-describedby="wcol-h"><legend class="ww-sr">{{ r.columns }}</legend>
            <p class="ww-hint" id="wcol-h">{{ r.columnsHint }}</p>
            <div class="ww-wl-cols">@for (cf of customFields(); track cf.id) {
              <div class="ww-check"><input type="checkbox" [id]="'wcol-' + $index" [checked]="shownColumns().includes(cf.id)" (change)="toggleColumn(cf.id, $any($event.target).checked)" />
                <label [for]="'wcol-' + $index">{{ cf.label }}</label></div>
            }</div>
          </fieldset>
        </details>
      }
      @if (canExport || bulk() || canImport) {
        <div class="ww-actions ww-wl-bar">
          @if (bulk()) {
            <button type="button" class="ww-btn" [attr.aria-disabled]="selectedCount() === 0 ? 'true' : null" [attr.aria-describedby]="selectedCount() === 0 ? 'wbulk-h' : null" (click)="openBulk()">{{ bulkLabel() }}</button>
            @if (selectedCount() === 0) { <span class="ww-hint" id="wbulk-h">{{ r.bulkWhy }}</span> }
          }
          @if (canExport) { <button type="button" class="ww-btn" [disabled]="exporting()" (click)="exportCsv()">{{ r.exportCsv }}</button><span class="ww-hint">{{ r.exportHint }}</span> }
          @if (canImport) { <a class="ww-btn" routerLink="/work-orders/import">{{ r.importHistory }}</a> }
        </div>
        @if (exportError(); as m) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ m }}</p></div></div> }
      }
      @if (loadError(); as e) {
        @if (e.kind === 'unavailable') {
          <ww-state [error]="e" [what]="s.what" [unavailableTitle]="s.unavailableTitle" [unavailableBody]="s.unavailableBody" (retry)="load()" />
        } @else {
          <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
            <div><h2>{{ s.errorTitle }}</h2><p>{{ e.problem?.detail ?? '' }}</p>
              <div class="ww-actions"><button type="button" class="ww-btn" (click)="load()">{{ c.tryAgain }}</button></div></div></div>
        }
      } @else if (loading()) {
        <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
      } @else if (page(); as p) {
        @if (p.items.length === 0) {
          @if (filtered()) {
            <div class="ww-empty"><h2>{{ s.noResults }}</h2><p>{{ s.noResultsBody }}</p>
              <div class="ww-actions ww-empty-actions"><button class="ww-btn" type="button" (click)="clearAll()">{{ s.clear }}</button></div></div>
          } @else {
            <div class="ww-empty"><h2>{{ s.empty }}</h2><p>{{ s.emptyBody }}</p>
              @if (canCreate) { <div class="ww-actions ww-empty-actions"><a class="ww-btn ww-btn--primary" routerLink="/work-orders/new">{{ s.add }}</a></div> }</div>
          }
        } @else if (phone()) {
          <ul class="ww-wl-cards" [attr.aria-label]="r.cards">
            @for (x of p.items; track x.id) {
              <li class="ww-card">
                <p class="ww-wl-head"><a class="ww-rec" [routerLink]="['/work-orders', x.id]">{{ x.number }}</a> <ww-status-badge [label]="label(x)" [tone]="tone(x)" />
                  @if (x.safetyFlag) { <ww-status-badge [label]="s.safety" tone="warning" /> }</p>
                <p>{{ x.title }}</p>
                <p class="ww-muted">{{ cardLine(x) }}@if (x.dueDate) { - <time [attr.datetime]="x.dueDate">{{ dueLine(x.dueDate) }}</time> }</p>
              </li>
            }
          </ul>
          <ww-list-foot [shown]="p.items.length" [total]="p.total" [noun]="s.noun" [filtered]="filtered()" [showZone]="false">
            <ww-pager [total]="p.total" [size]="pageSize" [page]="pageNo()" (pageChange)="goPage($event)" /></ww-list-foot>
        } @else {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
            <caption class="ww-sr">{{ s.caption }}</caption>
            <thead><tr>
              @if (bulk()) {
                <th scope="col" class="ww-wl-sel"><input type="checkbox" [checked]="allChecked()" [attr.aria-label]="r.selectAll" (change)="selectPage($any($event.target).checked)" /></th>
              }
              <th wwSort="number" [state]="sort" [label]="s.number" (sorted)="sorted($event)"></th><th scope="col">{{ s.titleCol }}</th><th scope="col">{{ r.type1 }}</th>
              <th wwSort="priority" [state]="sort" [label]="s.priority" (sorted)="sorted($event)"></th><th scope="col">{{ s.statusCol }}</th>
              <th scope="col">{{ s.site }}</th><th scope="col">{{ s.asset }}</th><th wwSort="due" [state]="sort" [label]="s.due" (sorted)="sorted($event)"></th>
              @for (col of columnFields(); track col.id) { <th scope="col">{{ col.label }}</th> }
              <th scope="col">{{ s.flags }}</th></tr></thead>
            <tbody>@for (x of p.items; track x.id) {
              <tr>
                @if (bulk()) {
                  <td><input type="checkbox" [checked]="isSelected(x.id)" [attr.aria-label]="selectName(x)" (change)="select(x, $any($event.target).checked)" /></td>
                }
                <td><a class="ww-rec" [routerLink]="['/work-orders', x.id]">{{ x.number }}</a></td><td>{{ x.title }}</td><td>{{ x.typeLabel || c.dash }}</td><td>{{ x.priorityLabel }}</td>
                <td><ww-status-badge [label]="label(x)" [tone]="tone(x)" /></td><td>{{ x.siteName }}</td><td>{{ x.assetName ?? c.dash }}</td>
                <td>@if (x.dueDate) { <time [attr.datetime]="x.dueDate">{{ x.dueDate }}</time> } @else { {{ c.dash }} }</td>
                @for (col of columnFields(); track col.id) { <td>{{ cell(x, col.id) || c.dash }}</td> }
                <td>@if (x.safetyFlag) { <ww-status-badge [label]="s.safety" tone="warning" /> } @else { {{ c.dash }} }</td></tr>
            }</tbody>
          </table></div>
          <ww-list-foot [shown]="p.items.length" [total]="p.total" [noun]="s.noun" [filtered]="filtered()" [showZone]="false">
            <ww-pager [total]="p.total" [size]="pageSize" [page]="pageNo()" (pageChange)="goPage($event)" /></ww-list-foot>
        }
      }
    }
  `,
})
export class WorkOrderListPage implements OnInit {
  readonly s = wo.list;
  readonly c = wo.common;
  readonly r = w7.list;
  readonly formKey = WOM_LIST_FILTER_FORM;
  readonly savedListId = SAVED_VIEWS_LIST_ID;
  /** R3b WOM-34: the approvals list is linked from here (no new menu item; the initial bundle stays as it is). */
  readonly approvalsLink = wo3.approvals.link;
  /** R4a: Checklist templates is linked here and from Work order types (no new menu item: the initial bundle is at its budget). */
  readonly checklistsLink = wo4.links.checklistTemplates;
  readonly pageSize = 25;
  private readonly api = inject(Api);
  private readonly http = inject(HttpClient);
  private readonly session = inject(Session);
  readonly canChecklists = this.session.can('checklists.view');
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  readonly canCreate = this.session.can('work_orders.create');
  readonly canEdit = this.session.can('work_orders.edit');
  readonly canExport = this.session.can('work_orders.export');
  readonly canImport = this.session.can('work_orders.import');

  /** R6a: the verifier's queue (?view=awaiting_verification). */
  readonly awaitingView = 'awaiting_verification';
  readonly awaitingLabel = w6.list.awaiting;
  readonly sortOptions = [
    { value: '', label: w7.list.sortDefault }, { value: 'number', label: w7.list.sortNumber }, { value: 'priority', label: w7.list.sortPriority },
    { value: 'due', label: w7.list.sortDue }, { value: 'created', label: w7.list.sortCreated }, { value: 'updated', label: w7.list.sortUpdated },
  ];
  readonly sort = new SortState('', 'desc');
  /** The filter entries (applied with Apply filters) and the filters of the shown page (chips, the query, saved views, export). */
  readonly draft = signal<ListState>({});
  readonly applied = signal<ListState>({});
  readonly page = signal<ListPage | null>(null);
  readonly loading = signal(true);
  readonly loadError = signal<ApiError | null>(null);
  readonly denied = signal<ApiError | null>(null);
  readonly pageNo = signal(1);
  readonly statuses = signal<WorkOrderStatusView[]>([]);
  readonly types = signal<{ valueId: string; label: string }[]>([]);
  readonly priorities = signal<{ valueId: string; label: string }[]>([]);
  readonly customFields = signal<LookupCustomField[]>([]);
  /** Run 4 Gate 4 cheap gap: the Project filter (projects.view; GET /projects, read once). */
  readonly canProjects = this.session.can('projects.view');
  readonly projects = signal<ProjectPick[]>([]);
  readonly projectLabel = PROJECT_LABEL;
  readonly projectAny = PROJECT_ANY;
  readonly moreOpen = signal(false);
  readonly exporting = signal(false);
  readonly exportError = signal<string | null>(null);
  /** The selected orders (kept across pages until the filters change). */
  readonly selected = signal<Map<string, BulkSelection>>(new Map());
  readonly width = signal(typeof window === 'undefined' ? 1280 : window.innerWidth);
  private seq = 0;

  readonly phone = computed(() => !bulkOffered(this.width(), true));
  readonly bulk = computed(() => bulkOffered(this.width(), this.canEdit));
  readonly selectedCount = computed(() => this.selected().size);
  readonly bulkLabel = computed(() => (this.selectedCount() ? fmt(this.r.bulk, { count: this.selectedCount() }) : this.r.bulkNone));
  readonly statusOptions = computed(() => {
    const byCode = new Map(this.statuses().map((x) => [x.status, x] as const));
    return STATUS_CODES.map((code) => ({ code, label: statusText(code, byCode.get(code)?.label) }));
  });
  readonly assigned = computed(() => (this.draft().unassigned ? 'none' : this.draft().assigneeId ? 'me' : ''));
  readonly customField = computed(() => this.customFields().find((x) => x.id === this.draft().customFieldId) ?? null);
  readonly shownColumns = computed(() => this.applied().columns ?? []);
  readonly columnFields = computed(() => this.shownColumns().map((id) => this.customFields().find((x) => x.id === id)).filter((x): x is LookupCustomField => !!x));
  readonly savedCurrent = computed(() => viewFilters(this.applied()));
  readonly filtered = computed(() => {
    const p = viewFilters(this.applied());
    delete p['sort'];
    delete p['dir'];
    delete p['columns'];
    return Object.keys(p).length > 0;
  });
  readonly allChecked = computed(() => {
    const items = this.page()?.items ?? [];
    return items.length > 0 && items.every((x) => this.selected().has(x.id));
  });
  readonly chips = computed<FilterChip[]>(() => {
    const a = this.applied();
    const out: FilterChip[] = [];
    const yesNo = (v: boolean, yes: string, no: string) => (v ? yes : no);
    if (a.view === this.awaitingView) out.push({ key: 'view', label: w6.list.awaitingChip });
    if (a.q) out.push({ key: 'q', label: fmt(this.s.searchChip, { q: a.q }) });
    if (a.status) out.push({ key: 'status', label: fmt(this.s.statusChip, { status: this.statusOptions().find((o) => o.code === a.status)?.label ?? a.status }) });
    if (a.typeId) out.push({ key: 'typeId', label: fmt(this.r.typeChip, { value: this.types().find((t) => t.valueId === a.typeId)?.label ?? a.typeId }) });
    if (a.priorityId) out.push({ key: 'priorityId', label: fmt(this.r.priorityChip, { value: this.priorities().find((t) => t.valueId === a.priorityId)?.label ?? a.priorityId }) });
    if (a.safety === true || a.safety === false) out.push({ key: 'safety', label: fmt(this.r.safetyChip, { value: yesNo(a.safety, this.r.safetyOn, this.r.safetyOff) }) });
    if (a.unassigned) out.push({ key: 'assigned', label: fmt(this.r.assignedChip, { value: this.r.unassigned }) });
    else if (a.assigneeId) out.push({ key: 'assigned', label: fmt(this.r.assignedChip, { value: this.r.mine }) });
    if (a.planned === true || a.planned === false) out.push({ key: 'planned', label: yesNo(a.planned, this.r.plannedYes, this.r.plannedNo) });
    if (a.generated === true || a.generated === false) out.push({ key: 'generated', label: yesNo(a.generated, this.r.generatedYes, this.r.generatedNo) });
    if (a.imported === true || a.imported === false) out.push({ key: 'imported', label: yesNo(a.imported, this.r.importedYes, this.r.importedNo) });
    if (a.projectId) out.push({ key: 'projectId', label: fmt(PROJECT_CHIP, { value: this.projects().find((p) => p.id === a.projectId)?.label ?? a.projectId }) });
    if (a.dueFrom || a.dueTo) out.push({ key: 'due', label: fmt(this.r.dueChip, { from: a.dueFrom || this.c.dash, to: a.dueTo || this.c.dash }) });
    if (a.customFieldId) {
      const v = [a.customValue, a.customMin, a.customFrom].filter(Boolean).join('') + (a.customMax || a.customTo ? ` - ${a.customMax || a.customTo}` : '');
      if (v) out.push({ key: 'custom', label: fmt(this.r.customChip, { field: this.customFields().find((x) => x.id === a.customFieldId)?.label ?? '', value: v }) });
    }
    return out;
  });

  label = (x: R7aListItem) => statusText(x.status, x.statusLabel);
  tone = (x: R7aListItem) => statusTone(x.status);
  cell = (x: R7aListItem, id: string) => customCell(x, id);
  b = (v: boolean | null | undefined): BoolText => (v === true ? 'true' : v === false ? 'false' : '');
  selectName = (x: R7aListItem) => fmt(this.r.select, { number: x.number });
  isSelected = (id: string) => this.selected().has(id);
  cardLine = (x: R7aListItem) => [x.assetName, x.siteName, x.priorityLabel].filter(Boolean).join(' - ');
  dueLine = (d: string) => fmt(this.r.dueLine, { date: d });
  deniedText = () => this.denied()?.problem?.detail ?? '';

  constructor() {
    if (typeof window !== 'undefined') {
      const onResize = () => this.width.set(window.innerWidth);
      window.addEventListener('resize', onResize);
      inject(DestroyRef).onDestroy(() => window.removeEventListener('resize', onResize));
    }
  }

  ngOnInit(): void {
    const qp = this.route.snapshot.queryParamMap;
    const f: Record<string, string> = {};
    for (const k of qp.keys) f[k] = qp.get(k) ?? '';
    const state = viewState(f);
    if (state.view !== this.awaitingView) delete state.view;
    if (state.assigneeId) state.assigneeId = this.meId(); // only "assigned to me" is offered
    this.draft.set({ ...state });
    this.applied.set(this.clean(state));
    this.sort.key.set(state.sort ?? '');
    this.sort.dir.set(state.dir === 'asc' ? 'asc' : 'desc');
    this.moreOpen.set(this.hasMore(state));
    void this.loadStatuses();
    void this.loadLookups();
    if (this.canProjects) void this.loadProjects();
    void this.load();
  }

  private meId(): string {
    return this.session.me()?.user.id ?? '';
  }

  private hasMore(s: ListState): boolean {
    return [s.planned, s.generated, s.imported].some((v) => v === true || v === false) || !!(s.dueFrom || s.dueTo || s.customFieldId || s.sort || s.projectId);
  }

  private async loadStatuses(): Promise<void> {
    try {
      this.statuses.set(await this.api.get<WorkOrderStatusView[]>('/work-orders/settings/statuses'));
    } catch {
      // the built-in labels are used
    }
  }

  /** Type, priority and custom field choices (GET /work-orders/lookups; no configuration.view needed). */
  private async loadLookups(): Promise<void> {
    try {
      const lk = await this.api.get<WorkOrderLookups>('/work-orders/lookups');
      this.types.set(lk.types.map((t) => ({ valueId: t.valueId, label: t.label })));
      this.priorities.set([...lk.priorities].sort((a, b) => a.rank - b.rank).map((p) => ({ valueId: p.valueId, label: p.label })));
      this.customFields.set([...(lk.customFields ?? [])].sort((a, b) => (a.sortOrder ?? 0) - (b.sortOrder ?? 0) || a.label.localeCompare(b.label)));
    } catch {
      // the filters that need the lookups are left empty; search and status still work
    }
  }

  private async loadProjects(): Promise<void> {
    try {
      this.projects.set(projectPicks(await this.api.get<unknown>('/projects')));
    } catch {
      // the filter offers no projects; the rest of the list works
    }
  }

  async load(): Promise<void> {
    const mine = ++this.seq;
    this.loading.set(true);
    this.loadError.set(null);
    try {
      const p = await this.api.get<ListPage>('/work-orders', { ...this.query(), page: this.pageNo(), pageSize: this.pageSize });
      if (mine !== this.seq) return;
      this.page.set(p);
    } catch (x) {
      if (mine !== this.seq) return;
      if (x instanceof ApiError && x.kind === 'denied') this.denied.set(x);
      else this.loadError.set(x as ApiError);
    } finally {
      if (mine === this.seq) this.loading.set(false);
    }
  }

  /** The applied filters as the H1 query, with the site the shell has chosen. */
  private query(): Record<string, string> {
    return listParams({ ...this.applied(), siteId: this.session.siteId() || null });
  }

  set(key: keyof ListState, value: string): void {
    this.draft.update((d) => ({ ...d, [key]: value }));
  }

  setBool(key: 'safety' | 'planned' | 'generated' | 'imported', value: string): void {
    this.draft.update((d) => ({ ...d, [key]: value === 'true' ? true : value === 'false' ? false : null }));
  }

  setAssigned(v: string): void {
    this.draft.update((d) => ({ ...d, assigneeId: v === 'me' ? this.meId() : null, unassigned: v === 'none' ? true : null }));
  }

  /** One custom field at a time: choosing another field clears the value entered for the previous one. */
  setCustomField(id: string): void {
    this.draft.update((d) => ({ ...d, customFieldId: id || null, customValue: null, customMin: null, customMax: null, customFrom: null, customTo: null }));
  }

  private clean(s: ListState): ListState {
    const out: ListState = { ...s, q: (s.q ?? '').trim() || null };
    delete out.page;
    delete out.pageSize;
    return out;
  }

  apply(): void {
    this.applied.set(this.clean({ ...this.draft(), columns: this.applied().columns ?? this.draft().columns }));
    this.sort.key.set(this.applied().sort ?? '');
    this.sort.dir.set(this.applied().dir === 'asc' ? 'asc' : 'desc');
    this.pageNo.set(1);
    this.selected.set(new Map());
    this.syncUrl();
    void this.load();
  }

  removeChip(key: string): void {
    const d = { ...this.draft() };
    if (key === 'assigned') {
      d.assigneeId = null;
      d.unassigned = null;
    } else if (key === 'due') {
      d.dueFrom = null;
      d.dueTo = null;
    } else if (key === 'custom') {
      d.customFieldId = null;
      d.customValue = d.customMin = d.customMax = d.customFrom = d.customTo = null;
    } else {
      (d as unknown as Record<string, unknown>)[key] = null;
    }
    this.draft.set(d);
    this.apply();
  }

  /** R6a: open a named view (the link sets the query too; the page is the same route, so it applies here). */
  showView(v: string): void {
    this.draft.update((d) => ({ ...d, view: v }));
    this.apply();
  }

  clearAll(): void {
    const keep = this.applied();
    this.draft.set({ sort: keep.sort, dir: keep.dir, columns: keep.columns });
    this.apply();
  }

  /** F121: a saved view restores its filters, sort and columns. */
  applySaved(f: Record<string, string>): void {
    const state = viewState(f);
    if (state.view !== this.awaitingView) delete state.view;
    if (state.assigneeId) state.assigneeId = this.meId();
    this.draft.set({ ...state });
    this.applied.set(this.clean({ ...state, columns: state.columns ?? [] }));
    this.moreOpen.set(this.hasMore(state));
    this.sort.key.set(state.sort ?? '');
    this.sort.dir.set(state.dir === 'asc' ? 'asc' : 'desc');
    this.pageNo.set(1);
    this.selected.set(new Map());
    this.syncUrl();
    void this.load();
  }

  /** A header sort reloads the first page from the server (paging keeps the order). */
  sorted(q: { sort: string; dir: string }): void {
    this.draft.update((d) => ({ ...d, sort: q.sort, dir: q.dir }));
    this.applied.update((a) => ({ ...a, sort: q.sort, dir: q.dir }));
    this.pageNo.set(1);
    this.syncUrl();
    void this.load();
  }

  toggleColumn(id: string, on: boolean): void {
    const now = this.shownColumns().filter((x) => x !== id);
    const next = on ? [...now, id] : now;
    this.applied.update((a) => ({ ...a, columns: next }));
    this.draft.update((d) => ({ ...d, columns: next }));
    this.syncUrl();
    void this.load();
  }

  goPage(n: number): void {
    this.pageNo.set(n);
    void this.load();
  }

  select(x: R7aListItem, on: boolean): void {
    this.selected.update((m) => {
      const next = new Map(m);
      if (on) next.set(x.id, { id: x.id, number: x.number, title: x.title, status: x.status, statusLabel: x.statusLabel });
      else next.delete(x.id);
      return next;
    });
  }

  selectPage(on: boolean): void {
    for (const x of this.page()?.items ?? []) this.select(x, on);
  }

  /** scr-wom-bulk with the selection (router state); with nothing selected the button says why and stays here. */
  openBulk(): void {
    if (!this.selectedCount()) return;
    void this.router.navigate(['/work-orders/bulk'], { state: { wwBulk: [...this.selected().values()] } });
  }

  /** F124 / WOM-38 AC2: the CSV of the applied filters and columns, fetched through the API (audited there) and saved. */
  async exportCsv(): Promise<void> {
    if (this.exporting()) return;
    this.exporting.set(true);
    this.exportError.set(null);
    try {
      const url = exportUrl({ ...this.applied(), siteId: this.session.siteId() || null });
      await downloadFile(this.http, url.replace(/^\/api\/v1/, ''), 'work-orders.csv');
    } catch (x) {
      this.exportError.set(x instanceof ApiError && x.status === 403 ? this.r.exportDenied : this.r.exportFailed);
    } finally {
      this.exporting.set(false);
    }
  }

  private syncUrl(): void {
    void this.router.navigate([], { relativeTo: this.route, queryParams: viewFilters(this.applied()), replaceUrl: true });
  }
}
