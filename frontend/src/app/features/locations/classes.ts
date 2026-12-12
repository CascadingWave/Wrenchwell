import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { MatDialog } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { en, fmt } from '../../core/i18n';
import { loc } from '../../core/strings/locations';
import { cus } from '../../core/strings/custody';
import { problemCode } from '../assets/custody-models';
import { ConfirmData, ConfirmDialog, StateBanner } from '../../shell/ui';
import { Pager, day, when } from '../records/common';
import { FormErrors, routeError } from '../config/common';
import { AssetField, ClassDetail, ClassDraft, ClassPage, ClassRow, CriticalityScale, classBody, money, validateClass } from './models';
import { SortHeader, SortState } from '../../shell/table/sort';
import { sortQuery } from '../assets/models';
import { StatusBadge } from '../../shell/table/status-badge';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { FilterChips, FilterChip } from '../../shell/table/filter-chips';
import { SavedFilters } from '../../shell/table/saved-filters';
import { MainAction } from '../../shell/table/main-action';
import { Saved } from '../../shell/feedback';
import { Toast } from '../../shell/toast';
import { HttpClient } from '@angular/common/http';
import { DirtyTracker } from '../../shell/dirty';
import { uuidv7 } from '../assets/models';
import { exportCsv } from '../assets/csv-export';
import { locR7 } from './locations-strings-r7';
import { CLASS_LIBRARY_FORM } from './form-keys';

/** Run 7 R3 (ONB-R7-2): GET /asset-classes/library (ClassLibraryView) and POST /asset-classes/library/add (ClassLibraryAddResult). */
interface LibraryEntry { code: string; name: string; description: string | null; namingConvention: string | null; state: 'available' | 'present' | 'retired' | string }
interface LibraryView { version: number; groups: { name: string; entries: LibraryEntry[] }[] }
interface LibraryAddResult { added: { code: string; classId: string }[]; skipped: { code: string; reason: string }[] }

// ---------- scr-ast-class-list ----------

/** scr-ast-class-list (SCR-AST-004): the class library (ships empty); a class in use is retired, never deleted. */
@Component({
  selector: 'ww-class-list',
  imports: [FormsModule, RouterLink, StateBanner, Pager, SortHeader, StatusBadge, ListFoot, EmptyState, FilterChips, SavedFilters, MainAction],
  changeDetection: ChangeDetectionStrategy.OnPush,
  // Run 7 R3 (320 px): the page head now carries four actions and the library entries a description; both wrap instead of widening the page
  styles: [`:host{display:block;min-width:0} .ww-actions{flex-wrap:wrap} .ww-check{flex-wrap:wrap;min-width:0} .ww-check .ww-hint{flex-basis:100%;overflow-wrap:anywhere} fieldset{min-width:0}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/assets/classes">{{ s.nav.assets }}</a></li><li aria-current="page">{{ c.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ c.title }}</h1><p class="ww-sub">{{ c.intro }}</p></div>
      <div class="ww-actions"><a class="ww-btn" routerLink="/assets/criticality">{{ c.criticality }}</a>
        <!-- Run 7 R3: the starter class library (ONB-R7-2) and the CSV export (ONB-R7-6) -->
        @if (canExport) { <button type="button" class="ww-btn" [disabled]="exporting()" (click)="exportList()" aria-describedby="cls-export-h">{{ r7.exportCsv }}</button>
          <span class="ww-hint" id="cls-export-h">{{ r7.exportClassesHint }}</span> }
        <button type="button" class="ww-btn" [attr.aria-expanded]="libOpen()" aria-controls="cls-lib" (click)="toggleLibrary()">{{ lib.open }}</button>
        <ww-main-action [label]="c.add" link="/assets/classes/new" [disabledReason]="canCreate ? '' : c.readOnlyWhy" /></div>
    </div>
    @if (exportError(); as x) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ x }}</p></div></div> }
    @if (libResult(); as r) {
      <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
        <div><h3>{{ lib.addedTitle }}</h3><p>{{ r.added }}</p>@if (r.skipped) { <p>{{ r.skipped }}</p> }</div></div>
    }
    @if (libOpen()) {
      <section class="ww-card" id="cls-lib" aria-labelledby="cls-lib-h"><h2 id="cls-lib-h">{{ lib.title }}</h2><p class="ww-hint">{{ lib.intro }}</p>
        @if (libFailure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ f }}</p></div></div> }
        <ww-state [error]="libError()" [what]="lib.what" (retry)="loadLibrary()" />
        @if (library(); as v) {
          <form data-ww-form="ast-class-library" class="ww-form" novalidate (ngSubmit)="addFromLibrary()">
            @for (g of v.groups; track g.name) {
              <fieldset class="ww-fieldset"><legend>{{ g.name }}</legend>
                @for (e of g.entries; track e.code) {
                  <div class="ww-check"><input type="checkbox" [id]="'lib-' + e.code" [name]="'lib-' + e.code" [checked]="picked().includes(e.code)"
                      [disabled]="e.state !== 'available'" [attr.aria-describedby]="'lib-' + e.code + '-d'" (change)="pick(e.code)" />
                    <label [for]="'lib-' + e.code">{{ e.name }}</label>
                    <span class="ww-hint" [id]="'lib-' + e.code + '-d'">{{ e.description }}</span>
                    @if (e.state === 'present') { <span class="ww-status ww-status--neutral">{{ lib.present }}</span> }
                    @else if (e.state === 'retired') { <span class="ww-status ww-status--neutral">{{ lib.retired }}</span> }</div>
                }
              </fieldset>
            }
            <div class="ww-actions">
              <button type="button" class="ww-btn" (click)="closeLibrary()">{{ lib.cancel }}</button>
              <span><button type="submit" class="ww-btn ww-btn--primary" [disabled]="!!addWhy() || busy()" [attr.aria-describedby]="addWhy() ? 'cls-lib-why' : null">{{ lib.add }}</button>
                @if (addWhy()) { <span class="ww-btn-why" id="cls-lib-why">{{ addWhy() }}</span> }</span>
            </div>
          </form>
        } @else if (!libError()) { <div class="ww-loading" role="status">{{ lib.loading }}</div> }
      </section>
    }
    @if (!canRetire) { <p><span class="ww-chip ww-chip--info">{{ c.roleNote }}</span> {{ c.roleNoteBody }}</p> }
    <ww-state [error]="actionError()" [what]="c.what" (retry)="load()" />
    <ww-state [error]="error()" [what]="c.what" [whatData]="c.whatData" [unavailableTitle]="c.unavailableTitle" [unavailableBody]="c.unavailableBody" (retry)="load()" />
    @if (!error()) {
      <form class="ww-filters" role="search" [attr.aria-label]="c.filterLabel" (ngSubmit)="apply()">
        <div class="ww-field ww-search"><label for="cq">{{ c.search }} <span class="ww-req">{{ opt }}</span></label><input class="ww-input" id="cq" name="cq" type="search" [(ngModel)]="search" /></div>
        <div class="ww-field"><label for="cst">{{ c.status }} <span class="ww-req">{{ opt }}</span></label>
          <select class="ww-select" id="cst" name="cst" [(ngModel)]="status"><option value="">{{ c.any }}</option><option value="active">{{ s.common.active }}</option><option value="retired">{{ s.common.retired }}</option></select></div>
        <button class="ww-btn" type="submit">{{ applyLabel }}</button>
        <ww-saved-filters listId="asset-classes" [current]="filtersAsRecord()" (apply)="applySaved($event)" />
      </form>
      <ww-filter-chips [chips]="chips()" (remove)="clearOne($event)" (clearAll)="clear()" />
    }
    @if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ loadingText }}</div></div>
    } @else if (page(); as p) {
      @if (p.total === 0 && !filtered()) {
        <ww-empty-state [title]="c.empty" [body]="c.emptyBody">
          @if (canCreate) { <a class="ww-btn ww-btn--primary" routerLink="/assets/classes/new">{{ c.add }}</a><a class="ww-btn" routerLink="/imports/new">{{ c.importClasses }}</a> }</ww-empty-state>
      } @else if (p.total === 0) {
        <ww-empty-state [title]="c.noResults" [body]="c.noResultsBody"><button type="button" class="ww-btn" (click)="clear()">{{ c.clear }}</button></ww-empty-state>
      } @else {
        <p class="ww-hint">{{ c.hint }}</p>
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ c.caption }}</caption>
          <thead><tr><th wwSort="name" [state]="sort" [label]="c.name" (sorted)="resort()"></th><th scope="col">{{ c.parent }}</th><th wwSort="namingConvention" [state]="sort" [label]="c.naming" (sorted)="resort()"></th><th scope="col">{{ c.criticalityCol }}</th><th scope="col">{{ c.rate }}</th><th wwSort="status" [state]="sort" [label]="c.statusCol" (sorted)="resort()"></th><th scope="col">{{ c.assets }}</th><th scope="col"><span class="ww-sr">{{ c.actions }}</span></th></tr></thead>
          <tbody>@for (r of p.items; track r.id) {
            <tr><td><a class="ww-rec" [routerLink]="['/assets/classes', r.id]">{{ r.name }}</a></td><td>{{ r.parentClassName ?? s.common.dash }}</td><td><span class="ww-mono">{{ r.namingConvention ?? s.common.dash }}</span></td>
              <td>{{ r.defaultCriticalityLabel ?? s.common.dash }}</td><td>{{ rate(r) }}</td>
              <td><ww-status-badge [label]="r.status === 'active' ? s.common.active : s.common.retired" [tone]="r.status === 'active' ? 'success' : 'neutral'" /></td>
              <td><span class="ww-num">{{ r.assetCount }}</span></td>
              <td><div class="ww-rowact"><a class="ww-btn ww-btn-sm" [routerLink]="['/assets/classes', r.id]" [attr.aria-label]="c.open + ': ' + r.name">{{ c.open }}</a>
                @if (canRetire && r.status === 'active') { <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" [attr.aria-label]="c.retire + ': ' + r.name" (click)="retire(r)">{{ c.retire }}</button> }</div></td></tr>
          }</tbody>
        </table></div>
        <ww-list-foot [shown]="p.items.length" [total]="p.total" [noun]="c.noun" [filtered]="filtered()" [showZone]="false">
          <ww-pager [total]="p.total" [page]="pageNo()" (pageChange)="goPage($event)" /></ww-list-foot>
      }
    }
  `,
})
export class ClassListPage implements OnInit {
  readonly s = loc;
  readonly c = loc.classes;
  readonly opt = en.common.optional;
  readonly applyLabel = en.common.apply;
  readonly loadingText = fmt(loc.common.loadingWhat, { what: 'asset classes' });
  private readonly api = inject(Api);
  private readonly dialog = inject(MatDialog);
  private readonly session = inject(Session);
  private readonly toast = inject(Toast);
  readonly canCreate = this.session.can('asset_classes.create');
  readonly canRetire = this.session.can('asset_classes.administer');
  // ---------- Run 7 R3: starter class library (ONB-R7-2) and Export CSV (ONB-R7-6) ----------
  readonly r7 = locR7;
  readonly lib = locR7.library;
  private readonly http = inject(HttpClient);
  private readonly tracker = inject(DirtyTracker);
  readonly canExport = this.session.can('asset_classes.export');
  readonly exporting = signal(false);
  readonly exportError = signal<string | null>(null);
  readonly libOpen = signal(false);
  readonly library = signal<LibraryView | null>(null);
  readonly libError = signal<ApiError | null>(null);
  readonly libFailure = signal<string | null>(null);
  readonly libResult = signal<{ added: string; skipped: string } | null>(null);
  /** The picked entry codes, in the order picked. */
  readonly picked = signal<string[]>([]);
  readonly addWhy = computed(() => (!this.canCreate ? locR7.library.readOnlyWhy : this.picked().length ? '' : locR7.library.noneWhy));
  /** One client operation id per attempt: a retry of the same codes reuses it. */
  private libOp: { codes: string; id: string } | null = null;
  /** UX1 rule 9.3: server sort (keys name, namingConvention, status; contract E). */
  readonly sort = new SortState('name');
  /** UX1 rule 9.6: the filters last applied (chips and saved filters show these, not half-typed values). */
  readonly applied = signal<{ q: string; status: string }>({ q: '', status: '' });
  readonly chips = computed<FilterChip[]>(() => {
    const a = this.applied();
    const out: FilterChip[] = [];
    if (a.q) out.push({ key: 'q', label: fmt(loc.classes.chipSearch, { value: a.q }) });
    if (a.status) out.push({ key: 'status', label: fmt(loc.classes.chipStatus, { value: a.status === 'active' ? loc.common.active : loc.common.retired }) });
    return out;
  });
  readonly page = signal<ClassPage | null>(null);
  readonly loading = signal(true);
  readonly busy = signal(false);
  readonly error = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly pageNo = signal(1);
  readonly filtered = signal(false);
  search = '';
  status = '';
  rate = (r: ClassRow) => money(r.downtimeRatePerHour);

  ngOnInit(): void {
    void this.load();
  }

  apply(): void {
    this.filtered.set(!!this.search.trim() || !!this.status);
    this.pageNo.set(1);
    void this.load();
  }

  clear(): void {
    this.search = '';
    this.status = '';
    this.apply();
  }

  clearOne(key: string): void {
    if (key === 'q') this.search = '';
    if (key === 'status') this.status = '';
    this.apply();
  }

  filtersAsRecord = (): Record<string, string> => {
    const a = this.applied();
    const out: Record<string, string> = {};
    if (a.q) out['q'] = a.q;
    if (a.status) out['status'] = a.status;
    return out;
  };

  applySaved(r: Record<string, string>): void {
    this.search = r['q'] ?? '';
    this.status = r['status'] ?? '';
    this.apply();
  }

  resort(): void {
    this.pageNo.set(1);
    void this.load();
  }

  goPage(p: number): void {
    this.pageNo.set(p);
    void this.load();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      const snapshot = { q: this.search.trim(), status: this.status };
      this.page.set(await this.api.get<ClassPage>('/asset-classes', { q: snapshot.q, status: snapshot.status, page: this.pageNo(), pageSize: 25, ...sortQuery(this.sort, 'name') }));
      this.applied.set(snapshot);
    } catch (x) {
      this.error.set(x as ApiError);
      this.page.set(null);
    } finally {
      this.loading.set(false);
    }
  }

  toggleLibrary(): void {
    if (this.libOpen()) {
      this.closeLibrary();
      return;
    }
    this.libOpen.set(true);
    this.libResult.set(null);
    void this.loadLibrary();
  }

  /** Reads the library only when the panel opens (opening writes nothing). */
  async loadLibrary(): Promise<void> {
    this.libError.set(null);
    this.library.set(null);
    try {
      this.library.set(await this.api.get<LibraryView>('/asset-classes/library'));
    } catch (x) {
      this.libError.set(x as ApiError);
    }
  }

  pick(code: string): void {
    const now = this.picked();
    this.picked.set(now.includes(code) ? now.filter((c) => c !== code) : [...now, code]);
  }

  /** Cancel: the panel closes and its unsaved picks are forgotten. */
  closeLibrary(): void {
    this.tracker.clear(CLASS_LIBRARY_FORM);
    this.libOpen.set(false);
    this.picked.set([]);
    this.libFailure.set(null);
  }

  async addFromLibrary(): Promise<void> {
    if (this.addWhy() || this.busy()) return;
    const codes = [...this.picked()];
    const key = codes.join(',');
    if (this.libOp?.codes !== key) this.libOp = { codes: key, id: uuidv7() };
    this.busy.set(true);
    this.libFailure.set(null);
    try {
      const r = await this.api.post<LibraryAddResult>('/asset-classes/library/add', { codes }, { 'X-Client-Operation-Id': this.libOp.id });
      this.libOp = null;
      const nameOf = (code: string) => (this.library()?.groups ?? []).flatMap((g) => g.entries).find((e) => e.code === code)?.name ?? null;
      const added = r.added.map((a) => nameOf(a.code) ?? a.code);
      const skipped = r.skipped.map((x) => {
        const name = nameOf(x.code);
        if (name && x.reason === 'present') return fmt(locR7.library.skipPresent, { name });
        if (name && x.reason === 'retired') return fmt(locR7.library.skipRetired, { name });
        return fmt(locR7.library.skipUnknown, { name: name ?? x.code });
      });
      this.libResult.set({ added: added.length ? fmt(locR7.library.added, { names: added.join(', ') }) : locR7.library.addedNone,
        skipped: skipped.length ? fmt(locR7.library.skipped, { list: skipped.join(', ') }) : '' });
      this.closeLibrary();
      await this.load();
    } catch (x) {
      const e = x as ApiError;
      if (e.status !== 0 && e.status < 500) this.libOp = null;
      this.libFailure.set(e.problem?.detail || locR7.library.failed);
    } finally {
      this.busy.set(false);
    }
  }

  /** ONB-R7-6, review fix round 2 (37): every class, retired included (the server applies no list filter). */
  async exportList(): Promise<void> {
    if (this.exporting()) return;
    this.exporting.set(true);
    this.exportError.set(null);
    try {
      const refused = await exportCsv(this.http, '/asset-classes/export.csv', { includeRetired: 'true' }, locR7.exportFailed); // review fix round 2 (37): only what the server applies
      if (refused) this.exportError.set(refused);
      else this.toast.show(locR7.exported);
    } finally {
      this.exporting.set(false);
    }
  }

  async retire(r: ClassRow): Promise<void> {
    const data: ConfirmData = {
      title: fmt(loc.classes.retireTitle, { name: r.name }), body: loc.classes.retireBody, records: [r.name], confirmLabel: loc.classes.retire, danger: true,
      reasonLabel: loc.common.reasonForChange,
    };
    const reason = await firstValueFrom(this.dialog.open(ConfirmDialog, { data, width: '520px' }).afterClosed());
    if (typeof reason !== 'string' || !reason.trim()) return;
    this.busy.set(true);
    this.actionError.set(null);
    try {
      const d = await this.api.get<ClassDetail>(`/asset-classes/${r.id}`);
      await this.api.post(`/asset-classes/${r.id}/retire`, { reason, rowVersion: d.rowVersion });
      this.toast.show(loc.classes.retired); // a retirement is not undone from a toast
      await this.load();
    } catch (x) {
      this.actionError.set(x as ApiError);
    } finally {
      this.busy.set(false);
    }
  }
}

// ---------- scr-ast-class-form ----------

export function emptyClass(): ClassDraft {
  return { name: '', parentClassId: '', description: '', namingConvention: '', defaultCriticalityLevelId: '', rate: '', isPortable: false, fields: [] };
}

export function classDraft(v: ClassDetail): ClassDraft {
  return {
    name: v.name, parentClassId: v.parentClassId ?? '', description: v.description ?? '', namingConvention: v.namingConvention ?? '',
    defaultCriticalityLevelId: v.defaultCriticalityLevelId ?? '', rate: v.currentRate ? v.currentRate.ratePerHour.toFixed(2) : '', isPortable: !!v.isPortable,
    fields: v.defaultFields.map((f) => ({ customFieldDefinitionId: f.customFieldDefinitionId, label: f.label, dataKind: f.dataKind, choices: f.choices, defaultValue: f.defaultValue ?? '', required: f.required })),
  };
}

/** scr-ast-class-form (SCR-AST-005): one form for add and edit; default fields, naming convention, criticality and downtime rate; retire. */
@Component({
  selector: 'ww-class-form',
  imports: [FormsModule, RouterLink, StateBanner, SortHeader, MainAction],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/assets/classes">{{ s.nav.assets }}</a></li><li><a routerLink="/assets/classes">{{ s.classes.title }}</a></li><li aria-current="page">{{ current()?.name ?? f.addTitle }}</li></ol></nav>
    @if (loadError(); as e) {
      @if (e.kind === 'not-found') {
        <div class="ww-empty"><h2>{{ notFound }}</h2><p>{{ s.common.notFoundBody }}</p><div class="ww-actions" style="justify-content:center"><a class="ww-btn" routerLink="/assets/classes">{{ s.common.backToClasses }}</a></div></div>
      } @else {
        <ww-state [error]="e" [what]="f.what" [whatData]="f.whatData" [unavailableTitle]="f.unavailableTitle" (retry)="load()" />
      }
    } @else if (ready()) {
      <div class="ww-pagehead"><div><h1>{{ heading() }}</h1><p class="ww-sub">{{ f.intro }}</p></div>
        @if (saveWhy(); as why) { <ww-main-action [label]="f.save" [disabledReason]="why" /> }
        @else { <div class="ww-mainaction"><button class="ww-btn ww-btn--primary" type="submit" form="class-form" [disabled]="busy()">{{ f.save }}</button></div> }
      </div>
      @if (!canRetire) { <p><span class="ww-chip ww-chip--info">{{ f.roleNote }}</span> {{ f.roleNoteBody }}</p> }
      @if (current(); as v) {
        @if (v.status === 'retired') {
          <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><div><h2>{{ f.lockedTitle }}</h2><p>{{ lockedBody(v) }}</p></div></div>
        }
      }
      @if (form.summary()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ form.summary() }}</h2><p>{{ summaryText() }}</p></div></div> }
      @if (openCustody()) {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ cu.openCustodyTitle }}</h2><p>{{ cu.openCustodyBody }}</p></div></div>
      }
      <ww-state [error]="actionError()" [what]="f.what" [retryable]="false" />
      @let e = form.err();
      @let d = draft;
      <form class="ww-form ww-form--wide" id="class-form" [attr.aria-label]="s.classes.caption" (submit)="$event.preventDefault(); save()" novalidate>
        <div class="ww-field" [class.is-invalid]="e['name']"><label for="cn">{{ f.name }} <span class="ww-req">{{ req }}</span></label>
          <input class="ww-input" id="cn" name="cn" type="text" maxlength="150" [(ngModel)]="d.name" [disabled]="locked()" [attr.aria-invalid]="!!e['name']" aria-describedby="cn-e" />
          @if (e['name']) { <span class="ww-error" id="cn-e">{{ e['name'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="e['parentClassId']"><label for="cp">{{ f.parent }} <span class="ww-req">{{ opt }}</span></label>
          <select class="ww-select" id="cp" name="cp" [(ngModel)]="d.parentClassId" [disabled]="locked()" aria-describedby="cp-e"><option value="">{{ f.none }}</option>
            @for (p of parentOptions(); track p.id) { <option [value]="p.id">{{ p.name }}</option> }</select>
          @if (e['parentClassId']) { <span class="ww-error" id="cp-e">{{ e['parentClassId'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="e['description']"><label for="cd">{{ f.description }} <span class="ww-req">{{ opt }}</span></label>
          <textarea class="ww-textarea" id="cd" name="cd" maxlength="1000" [(ngModel)]="d.description" [disabled]="locked()" aria-describedby="cd-e"></textarea>
          @if (e['description']) { <span class="ww-error" id="cd-e">{{ e['description'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="e['namingConvention']"><label for="cnc">{{ f.naming }} <span class="ww-req">{{ opt }}</span></label>
          <input class="ww-input" id="cnc" name="cnc" type="text" maxlength="200" [(ngModel)]="d.namingConvention" [disabled]="locked()" [attr.aria-invalid]="!!e['namingConvention']" aria-describedby="cnc-h cnc-p cnc-e" />
          <span class="ww-hint" id="cnc-h">{{ f.namingHint }}</span>
          @if (placeholders()) { <span class="ww-hint" id="cnc-p">{{ placeholders() }}</span> }
          @if (e['namingConvention']) { <span class="ww-error" id="cnc-e">{{ e['namingConvention'] }}</span> }</div>
        <div class="ww-field" [class.is-invalid]="e['defaultCriticalityLevelId']"><label for="ccl">{{ f.criticality }} <span class="ww-req">{{ opt }}</span></label>
          <select class="ww-select" id="ccl" name="ccl" [(ngModel)]="d.defaultCriticalityLevelId" [disabled]="locked()" aria-describedby="ccl-h ccl-e"><option value="">{{ f.none }}</option>
            @for (l of levels(); track l.id) { @if (l.active || l.id === d.defaultCriticalityLevelId) { <option [value]="l.id">{{ l.active ? l.label : inactive(l.label) }}</option> } }</select>
          @if (consequence(d.defaultCriticalityLevelId); as text) { <span class="ww-hint" id="ccl-h" data-testid="consequence">{{ text }}</span> }
          @if (e['defaultCriticalityLevelId']) { <span class="ww-error" id="ccl-e">{{ e['defaultCriticalityLevelId'] }}</span> }</div>
        <div class="ww-check"><input type="checkbox" id="cport" name="cport" [(ngModel)]="d.isPortable" [disabled]="locked()" aria-describedby="cport-h" />
          <label for="cport">{{ cu.portable }}</label><span class="ww-hint" id="cport-h">{{ cu.portableHint }}</span></div>
        <div class="ww-field" [class.is-invalid]="e['downtimeRatePerHour']"><label for="cr">{{ f.rate }} <span class="ww-req">{{ opt }}</span></label>
          <input class="ww-input" id="cr" name="cr" type="text" inputmode="decimal" [(ngModel)]="d.rate" [disabled]="locked()" [attr.aria-invalid]="!!e['downtimeRatePerHour']" aria-describedby="cr-h cr-e" />
          <span class="ww-hint" id="cr-h">{{ f.rateHint }} @if (rateLine(); as rl) { {{ rl }} }</span>
          @if (e['downtimeRatePerHour']) { <span class="ww-error" id="cr-e">{{ e['downtimeRatePerHour'] }}</span> }</div>
      </form>

      <div class="ww-card"><h3>{{ f.defaultsTitle }}</h3>
        @if (d.fields.length === 0) { <p>{{ f.noDefaults }}</p> } @else {
          <div class="ww-tablewrap"><table class="ww-table"><caption class="ww-sr">{{ f.defaultsCaption }}</caption>
            <thead><tr><th scope="col">{{ f.field }}</th><th scope="col">{{ f.defaultValue }}</th><th scope="col">{{ f.required }}</th><th scope="col"><span class="ww-sr">{{ s.list.actions }}</span></th></tr></thead>
            <tbody>@for (x of d.fields; track x.customFieldDefinitionId; let i = $index) {
              <tr [class.is-invalid]="e['defaultFields[' + i + ']']"><td>{{ x.label }}</td>
                <td>
                  @switch (x.dataKind) {
                    @case ('choice') {
                      <select class="ww-select" [id]="'dv' + i" [name]="'dv' + i" [(ngModel)]="x.defaultValue" [disabled]="locked()" [attr.aria-label]="valueLabel(x.label)"><option value="">{{ s.common.dash }}</option>
                        @for (o of x.choices ?? []; track o) { <option [value]="o">{{ o }}</option> }</select>
                    }
                    @case ('boolean') {
                      <select class="ww-select" [id]="'dv' + i" [name]="'dv' + i" [(ngModel)]="x.defaultValue" [disabled]="locked()" [attr.aria-label]="valueLabel(x.label)"><option value="">{{ s.common.dash }}</option><option value="yes">{{ s.common.yes }}</option><option value="no">{{ s.common.no }}</option></select>
                    }
                    @case ('date') { <input class="ww-input" type="date" [id]="'dv' + i" [name]="'dv' + i" [(ngModel)]="x.defaultValue" [disabled]="locked()" [attr.aria-label]="valueLabel(x.label)" /> }
                    @case ('number') { <input class="ww-input" type="text" inputmode="decimal" [id]="'dv' + i" [name]="'dv' + i" [(ngModel)]="x.defaultValue" [disabled]="locked()" [attr.aria-label]="valueLabel(x.label)" /> }
                    @default { <input class="ww-input" type="text" maxlength="1000" [id]="'dv' + i" [name]="'dv' + i" [(ngModel)]="x.defaultValue" [disabled]="locked()" [attr.aria-label]="valueLabel(x.label)" /> }
                  }
                  @if (e['defaultFields[' + i + ']']) { <span class="ww-error">{{ e['defaultFields[' + i + ']'] }}</span> }
                </td>
                <td><input type="checkbox" [id]="'dr' + i" [name]="'dr' + i" [(ngModel)]="x.required" [disabled]="locked()" [attr.aria-label]="requiredLabel(x.label)" /> <label [for]="'dr' + i">{{ f.required }}</label></td>
                <td><span><button class="ww-btn" type="button" [disabled]="locked()" [attr.aria-label]="removeLabel(x.label)" (click)="removeField(i)">{{ f.removeDefault }}</button></span></td></tr>
            }</tbody></table></div>
        }
        <p class="ww-hint">{{ f.defaultsHint }}</p>
        @if (!locked()) {
          @if (available().length) {
            <div class="ww-inline-form">
              <div class="ww-field"><label for="cadd">{{ f.chooseField }}</label>
                <select class="ww-select" id="cadd" name="cadd" [(ngModel)]="toAdd">@for (o of available(); track o.id) { <option [value]="o.id">{{ o.label }}</option> }</select></div>
              <span><button class="ww-btn" type="button" (click)="addField()">{{ f.addDefault }}</button></span>
            </div>
          } @else { <p class="ww-hint">{{ f.noFields }}</p> }
        }
      </div>
      @if (current(); as v) {
        @if (v.rateHistory.length) {
          <div class="ww-card"><h3>{{ f.rateHistory }}</h3>
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ f.rateHistoryCaption }}</caption>
              <thead><tr><th wwSort="from" [state]="rateSort" [label]="f.from"></th><th wwSort="to" [state]="rateSort" [label]="f.to"></th><th wwSort="rate" [state]="rateSort" [label]="f.ratePerHour"></th></tr></thead>
              <tbody>@for (r of rateRows(v); track r.id) { <tr><td>{{ r.effectiveFrom }}</td><td>{{ r.effectiveTo ?? f.open }}</td><td>{{ usd(r.ratePerHour) }}</td></tr> }</tbody></table></div>
            <p class="ww-hint">{{ s.common.customerFigure }}</p>
          </div>
        }
      }
      <div class="ww-card"><h3>{{ f.documentsTitle }}</h3><p>{{ f.documentsBody }}</p></div>
      <div class="ww-card"><h3>{{ f.deferredTitle }}</h3><p><span class="ww-chip ww-chip--info">{{ f.deferredChip }}</span> {{ f.deferredBody }}</p></div>
      @if (busy()) { <div role="status" class="ww-card"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ f.saving }}</div></div> }
      <div class="ww-formfoot">
        @if (canRetire) { <span><button class="ww-btn ww-btn--danger" type="button" [disabled]="busy() || !current() || current()?.status === 'retired'" (click)="retire()">{{ f.retire }}</button></span> }
        <a class="ww-btn" routerLink="/assets/classes">{{ s.common.cancel }}</a>
      </div>
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ loadingText }}</div></div>
    }
  `,
})
export class ClassFormPage implements OnInit {
  readonly s = loc;
  readonly f = loc.form;
  readonly cu = cus.classForm;
  /** 409 class_has_open_custody: Portable cannot be cleared while assets of the class are checked out. */
  readonly openCustody = signal(false);
  readonly req = en.common.required;
  readonly opt = en.common.optional;
  readonly notFound = en.common.notFound;
  readonly loadingText = fmt(loc.common.loadingWhat, { what: 'asset class' });
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly dialog = inject(MatDialog);
  private readonly session = inject(Session);
  private readonly saved = inject(Saved);
  private readonly toast = inject(Toast);
  readonly rateSort = new SortState(''); // UX1 rule 9.3: loaded whole; Run 1 order until a header is chosen
  rateRows = (v: ClassDetail) => this.rateSort.apply(v.rateHistory, { from: (r) => r.effectiveFrom, to: (r) => r.effectiveTo, rate: (r) => r.ratePerHour });
  readonly canCreate = this.session.can('asset_classes.create');
  readonly canEdit = this.session.can('asset_classes.edit');
  readonly canRetire = this.session.can('asset_classes.administer');
  readonly current = signal<ClassDetail | null>(null);
  readonly ready = signal(false);
  readonly levels = signal<CriticalityScale['levels']>([]);
  readonly parents = signal<{ id: string; name: string }[]>([]);
  readonly fieldOptions = signal<AssetField[]>([]);
  readonly placeholders = signal<string | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly busy = signal(false);
  readonly fieldsVersion = signal(0);
  readonly form = new FormErrors();
  readonly available = computed(() => {
    this.fieldsVersion();
    return this.fieldOptions().filter((o) => o.active && !this.draft.fields.some((x) => x.customFieldDefinitionId === o.id));
  });
  readonly parentOptions = computed(() => this.parents().filter((p) => p.id !== this.current()?.id));
  draft: ClassDraft = emptyClass();
  toAdd = '';
  note = '';
  private id: string | null = null;

  heading = () => (this.current() ? fmt(loc.form.editTitle, { name: this.current()!.name }) : loc.form.addTitle);
  locked = () => this.current()?.status === 'retired' || !(this.current() ? this.canEdit : this.canCreate);
  canSave = () => !this.locked();
  /** UX1 rule 9.4: why Save class is unavailable, or null when it can be used. */
  saveWhy = (): string | null => (this.current()?.status === 'retired' ? loc.form.lockedWhy : this.locked() ? loc.form.readOnlyWhy : null);
  summaryText = () => Object.values(this.form.err()).join(' ');
  inactive = (label: string) => fmt(loc.form.inactiveLevel, { label });
  consequence = (id: string) => {
    const l = this.levels().find((x) => x.id === id);
    return l ? `${l.label}: ${l.consequenceText}` : null;
  };
  usd = (v: number) => money(v);
  rateLine = () => {
    const v = this.current();
    const r = v?.currentRate;
    const next = v?.rateHistory.find((x) => !x.effectiveTo && x.id !== r?.id);
    if (next) return fmt(loc.form.rateNext, { from: next.effectiveFrom, rate: next.ratePerHour.toFixed(2) });
    return r ? fmt(loc.form.rateInForce, { from: r.effectiveFrom, rate: r.ratePerHour.toFixed(2) }) : null;
  };
  lockedBody = (v: ClassDetail) => fmt(loc.form.lockedBody, { time: v.retiredAt ? day(v.retiredAt) : '', name: v.retiredByName ?? '', count: v.assetCount });
  valueLabel = (label: string) => fmt(loc.form.defaultValueFor, { name: label });
  requiredLabel = (label: string) => fmt(loc.form.markRequired, { name: label });
  removeLabel = (label: string) => fmt(loc.form.removeDefaultLabel, { name: label });
  updatedText = (v: ClassDetail) => when(v.updatedAt);

  ngOnInit(): void {
    this.route.paramMap.subscribe((p) => {
      const id = p.get('id');
      this.id = id && id !== 'new' ? id : null;
      void this.load();
    });
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    this.ready.set(false);
    try {
      const [scale, selectable, fields, ph] = await Promise.all([
        this.api.get<CriticalityScale>('/criticality'),
        this.api.get<{ id: string; name: string }[]>('/asset-classes/selectable'),
        this.api.get<AssetField[]>('/asset-classes/field-options', { classId: this.id }),
        this.api.get<{ placeholders: string[] }>('/asset-classes/naming-placeholders'),
      ]);
      this.levels.set(scale.levels);
      this.fieldOptions.set(fields);
      this.placeholders.set(fmt(loc.form.placeholders, { list: ph.placeholders.join(', ') }));
      let parents = selectable.map((c) => ({ id: c.id, name: c.name }));
      if (this.id) {
        const v = await this.api.get<ClassDetail>(`/asset-classes/${this.id}`);
        this.current.set(v);
        this.draft = classDraft(v);
        if (v.parentClassId && !parents.some((p) => p.id === v.parentClassId)) parents = [{ id: v.parentClassId, name: v.parentClassName ?? '' }, ...parents];
      } else {
        this.current.set(null);
        this.draft = emptyClass();
      }
      this.parents.set(parents);
      this.fieldsVersion.update((x) => x + 1);
      this.toAdd = this.available()[0]?.id ?? '';
      this.ready.set(true);
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  addField(): void {
    const o = this.fieldOptions().find((x) => x.id === this.toAdd);
    if (!o) return;
    this.draft.fields.push({ customFieldDefinitionId: o.id, label: o.label, dataKind: o.dataKind, choices: o.choices, defaultValue: '', required: false });
    this.fieldsVersion.update((v) => v + 1);
    this.toAdd = this.available()[0]?.id ?? '';
  }

  removeField(i: number): void {
    this.draft.fields.splice(i, 1);
    this.fieldsVersion.update((v) => v + 1);
    this.toAdd = this.available()[0]?.id ?? '';
  }

  async save(): Promise<void> {
    if (this.form.set(validateClass(this.draft))) return;
    this.busy.set(true);
    this.actionError.set(null);
    this.openCustody.set(false);
    try {
      const v = this.current();
      const saved = v
        ? await this.api.put<ClassDetail>(`/asset-classes/${v.id}`, { ...classBody(this.draft, v.rowVersion, this.note.trim() || null), isPortable: this.draft.isPortable })
        : await this.api.post<ClassDetail>('/asset-classes', { ...classBody(this.draft, null, this.note.trim() || null), isPortable: this.draft.isPortable });
      this.saved.saved(fmt(loc.form.savedToast, { name: saved.name })); // UX1 rule 9.10: the toast replaces the Run 1 banner
      if (!v) {
        await this.router.navigate(['/assets/classes', saved.id]);
        return;
      }
      this.current.set(saved);
      this.draft = classDraft(saved);
      this.fieldsVersion.update((x) => x + 1);
    } catch (x) {
      if (problemCode(x) === 'class_has_open_custody') this.openCustody.set(true);
      else routeError(x, this.form, this.actionError);
    } finally {
      this.busy.set(false);
    }
  }

  async retire(): Promise<void> {
    const v = this.current();
    if (!v) return;
    const data: ConfirmData = {
      title: fmt(loc.classes.retireTitle, { name: v.name }), body: loc.classes.retireBody, records: [v.name], confirmLabel: loc.form.retire, danger: true,
      reasonLabel: loc.common.reasonForChange,
    };
    const reason = await firstValueFrom(this.dialog.open(ConfirmDialog, { data, width: '520px' }).afterClosed());
    if (typeof reason !== 'string' || !reason.trim()) return;
    this.busy.set(true);
    this.actionError.set(null);
    try {
      const saved = await this.api.post<ClassDetail>(`/asset-classes/${v.id}/retire`, { reason, rowVersion: v.rowVersion });
      this.current.set(saved);
      this.draft = classDraft(saved);
      this.toast.show(loc.classes.retired);
    } catch (x) {
      this.actionError.set(x as ApiError);
    } finally {
      this.busy.set(false);
    }
  }
}
