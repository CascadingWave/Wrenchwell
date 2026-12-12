import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { MatDialog } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { en, fmt } from '../../core/i18n';
import { loc } from '../../core/strings/locations';
import { ConfirmData, ConfirmDialog, StateBanner } from '../../shell/ui';
import { FormErrors, routeError } from '../config/common';
import { CriticalityLevel, CriticalityScale, LocationType } from './models';
import { SortHeader, SortState } from '../../shell/table/sort';
import { StatusBadge } from '../../shell/table/status-badge';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { MainAction } from '../../shell/table/main-action';
import { Saved } from '../../shell/feedback';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';

// ---------- ref-ast-location-types ----------

/** ref-ast-location-types (REF-AST-001): add, rename, allowed parent types, make inactive; the site type is the only root. */
@Component({
  selector: 'ww-location-types',
  imports: [FormsModule, RouterLink, StateBanner, SortHeader, StatusBadge, ListFoot, MainAction],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/locations">{{ s.nav.assets }}</a></li><li><a routerLink="/locations">{{ s.list.title }}</a></li><li aria-current="page">{{ t.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1>{{ t.title }}</h1><p class="ww-sub">{{ t.intro }} @if (!canEdit) { <span class="ww-chip ww-chip--neutral">{{ readOnly }}</span> }</p></div>
      @if (!canEdit) { <ww-main-action [label]="t.add" [disabledReason]="t.readOnlyWhy" /> }</div>
    @if (form.summary()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ form.summary() }}</h2><p>{{ s.common.fixBelow }}</p></div></div> }
    <ww-state [error]="actionError()" [what]="t.what" (retry)="load()" />
    @if (loadError()) {
      <ww-state [error]="loadError()" [what]="t.what" [whatData]="t.whatData" [unavailableTitle]="t.unavailableTitle" (retry)="load()" />
    } @else if (types(); as list) {
      <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
        <caption class="ww-sr">{{ t.caption }}</caption>
        <thead><tr><th wwSort="name" [state]="sort" [label]="t.name"></th><th scope="col">{{ t.guidance }}</th><th wwSort="parents" [state]="sort" [label]="t.parents"></th><th wwSort="inUse" [state]="sort" [label]="t.inUse"></th><th wwSort="status" [state]="sort" [label]="t.status"></th>@if (canEdit) { <th scope="col">{{ t.actions }}</th> }</tr></thead>
        <tbody>@for (x of sorted(list); track x.id) {
          <tr><td>{{ x.name }}</td><td>{{ x.levelGuidance ?? s.common.dash }}</td><td>{{ parentsText(x) }}</td><td><span class="ww-num">{{ x.nodeCount }}</span></td>
            <td><ww-status-badge [label]="x.active ? s.common.active : s.common.inactive" [tone]="x.active ? 'success' : 'neutral'" /></td>
            @if (canEdit) {
              <td class="ww-rowact"><button type="button" class="ww-btn ww-btn-sm" (click)="edit(x)">{{ t.rename }}</button>
                @if (!x.isRootType) { <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="setActive(x, !x.active)">{{ x.active ? t.deactivate : t.activate }}</button> }</td>
            }</tr>
        }</tbody>
      </table></div>
      <ww-list-foot [shown]="list.length" [total]="list.length" [noun]="t.noun" [showZone]="false" />
      @if (canEdit) {
        <form data-ww-form="location-type-save" class="ww-form ww-form--wide" (ngSubmit)="save()" novalidate>
          <h2>{{ editing() ? editTitle() : t.addTitle }}</h2>
          <div class="ww-grid2">
            <div class="ww-field" [class.is-invalid]="form.err()['name']"><label for="tn">{{ t.name }} <span class="ww-req">{{ req }}</span></label>
              <input class="ww-input" id="tn" name="tn" type="text" maxlength="100" [(ngModel)]="name" [attr.aria-invalid]="!!form.err()['name']" aria-describedby="tn-e" />
              @if (form.err()['name']) { <span class="ww-error" id="tn-e">{{ form.err()['name'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="form.err()['levelGuidance']"><label for="tg">{{ t.guidance }} <span class="ww-req">{{ opt }}</span></label>
              <input class="ww-input" id="tg" name="tg" type="text" maxlength="500" [(ngModel)]="guidance" aria-describedby="tg-e" />
              @if (form.err()['levelGuidance']) { <span class="ww-error" id="tg-e">{{ form.err()['levelGuidance'] }}</span> }</div>
          </div>
          @if (editing()?.isRootType) {
            <p class="ww-hint">{{ t.rootHint }}</p>
          } @else {
            <fieldset class="ww-fieldset" [class.is-invalid]="form.err()['allowedParentTypeIds']"><legend>{{ t.parents }} <span class="ww-req">{{ opt }}</span></legend>
              @for (p of list; track p.id) {
                <div class="ww-check"><input type="checkbox" [id]="'tp-' + p.id" [name]="'tp-' + p.id" [checked]="parents().has(p.id)" (change)="toggleParent(p.id)" /><label [for]="'tp-' + p.id">{{ p.name }}</label></div>
              }
              <span class="ww-hint">{{ t.parentsHint }}</span>
              @if (form.err()['allowedParentTypeIds']) { <span class="ww-error">{{ form.err()['allowedParentTypeIds'] }}</span> }
            </fieldset>
          }
          <div class="ww-formfoot">
            <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ editing() ? s.common.save : t.add }}</button>
            @if (editing()) { <button class="ww-btn" type="button" (click)="reset()">{{ s.common.cancel }}</button> }
          </div>
        </form>
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ loadingText }}</div></div>
    }
  `,
})
export class LocationTypesPage implements OnInit {
  readonly s = loc;
  readonly t = loc.types;
  readonly req = en.common.required;
  readonly opt = en.common.optional;
  readonly readOnly = en.common.readOnly;
  readonly loadingText = fmt(loc.common.loadingWhat, { what: loc.types.what });
  private readonly api = inject(Api);
  private readonly dialog = inject(MatDialog);
  readonly canEdit = inject(Session).can('locations.administer');
  private readonly saved = inject(Saved);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  /** UX1 rule 9.3: loaded whole, sorted in the browser (Run 1 order until a header is chosen). */
  readonly sort = new SortState('');
  sorted = (list: LocationType[]) => this.sort.apply(list, {
    name: (x) => x.name, parents: (x) => this.parentsText(x), inUse: (x) => x.nodeCount, status: (x) => (x.active ? loc.common.active : loc.common.inactive),
  });
  readonly types = signal<LocationType[] | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly busy = signal(false);
  readonly editing = signal<LocationType | null>(null);
  readonly parents = signal<ReadonlySet<string>>(new Set());
  readonly form = new FormErrors();
  name = '';
  guidance = '';
  editTitle = () => fmt(loc.types.editTitle, { name: this.editing()?.name ?? '' });
  parentsText = (x: LocationType) =>
    x.isRootType ? loc.types.root : x.allowedParentTypeIds.length === 0 ? loc.types.anyParent
      : x.allowedParentTypeIds.map((id) => this.types()?.find((t) => t.id === id)?.name ?? '').filter((n) => !!n).join(', ');

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      this.types.set(await this.api.get<LocationType[]>('/location-types'));
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  toggleParent(id: string): void {
    const next = new Set(this.parents());
    if (next.has(id)) next.delete(id);
    else next.add(id);
    this.parents.set(next);
  }

  edit(x: LocationType): void {
    this.editing.set(x);
    this.name = x.name;
    this.guidance = x.levelGuidance ?? '';
    this.parents.set(new Set(x.allowedParentTypeIds));
    this.form.clear();
    setTimeout(() => document.getElementById('tn')?.focus());
  }

  reset(): void {
    this.dirty.saved(); // review M2: only the form just used
    this.editing.set(null);
    this.name = '';
    this.guidance = '';
    this.parents.set(new Set());
    this.form.clear();
  }

  async save(): Promise<void> {
    if (this.form.set(this.name.trim() ? {} : { name: loc.types.nameRequired })) return;
    const ed = this.editing();
    const body = { name: this.name.trim(), levelGuidance: this.guidance.trim() || null, allowedParentTypeIds: ed?.isRootType ? [] : [...this.parents()], rowVersion: ed?.rowVersion ?? null };
    this.busy.set(true);
    this.actionError.set(null);
    try {
      if (ed) await this.api.put(`/location-types/${ed.id}`, body);
      else await this.api.post('/location-types', body);
      this.reset();
      this.saved.saved(fmt(loc.types.savedToast, { name: body.name }));
      await this.load();
    } catch (x) {
      routeError(x, this.form, this.actionError);
    } finally {
      this.busy.set(false);
    }
  }

  async setActive(x: LocationType, active: boolean): Promise<void> {
    const data: ConfirmData = {
      title: fmt(active ? loc.types.activateTitle : loc.types.deactivateTitle, { name: x.name }), body: active ? loc.types.activateBody : loc.types.deactivateBody,
      records: [x.name], confirmLabel: active ? loc.types.activate : loc.types.deactivate, danger: !active, reasonLabel: loc.common.reasonForChange,
    };
    const reason = await firstValueFrom(this.dialog.open(ConfirmDialog, { data, width: '520px' }).afterClosed());
    if (typeof reason !== 'string' || !reason.trim()) return;
    this.busy.set(true);
    this.actionError.set(null);
    try {
      await this.api.post(`/location-types/${x.id}/${active ? 'activate' : 'deactivate'}`, { reason });
      this.toast.show(fmt(loc.types.savedToast, { name: x.name }));
      await this.load();
    } catch (x2) {
      this.actionError.set(x2 as ApiError);
    } finally {
      this.busy.set(false);
    }
  }
}

// ---------- ref-ast-criticality ----------

/** ref-ast-criticality (REF-AST-002): ordered levels with the consequence of failure; administrators maintain it (AST-10 AC4). */
@Component({
  selector: 'ww-criticality',
  imports: [FormsModule, RouterLink, StateBanner, StatusBadge, ListFoot, EmptyState, MainAction],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/assets/classes">{{ s.nav.assets }}</a></li><li><a routerLink="/assets/classes">{{ s.classes.title }}</a></li><li aria-current="page">{{ c.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1>{{ c.title }}</h1><p class="ww-sub">{{ c.intro }} @if (!canEdit) { <span class="ww-chip ww-chip--neutral">{{ readOnly }}</span> }</p></div>
      @if (!canEdit) { <ww-main-action [label]="c.add" [disabledReason]="c.readOnlyWhy" /> }</div>
    <p class="ww-hint">{{ c.inUseHint }} {{ c.deferred }}</p>
    @if (form.summary()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ form.summary() }}</h2><p>{{ s.common.fixBelow }}</p></div></div> }
    <ww-state [error]="actionError()" [what]="c.what" (retry)="load()" />
    @if (loadError()) {
      <ww-state [error]="loadError()" [what]="c.what" [whatData]="c.whatData" [unavailableTitle]="c.unavailableTitle" (retry)="load()" />
    } @else if (scale(); as sc) {
      @if (sc.levels.length === 0) {
        <ww-empty-state [title]="c.empty" [body]="c.emptyBody" />
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ c.caption }}</caption>
          <thead><tr><th scope="col">{{ c.rank }}</th><th scope="col">{{ c.label }}</th><th scope="col">{{ c.consequence }}</th><th scope="col">{{ c.assets }}</th><th scope="col">{{ c.classes }}</th><th scope="col">{{ c.status }}</th>@if (canEdit) { <th scope="col">{{ c.actions }}</th> }</tr></thead>
          <tbody>@for (l of sc.levels; track l.id; let i = $index, last = $last) {
            <tr [attr.data-level]="l.label"><td><span class="ww-num">{{ l.rank }}</span></td><td><b>{{ l.label }}</b></td><td>{{ l.consequenceText }}</td><td><span class="ww-num">{{ l.assetCount }}</span></td><td><span class="ww-num">{{ l.classCount }}</span></td>
              <td><ww-status-badge [label]="l.active ? s.common.active : s.common.inactive" [tone]="l.active ? 'success' : 'neutral'" /></td>
              @if (canEdit) {
                <td class="ww-rowact">
                  <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy() || i === 0" [attr.aria-label]="upLabel(l)" (click)="shift(sc, i, -1)">&#8593;</button>
                  <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy() || last" [attr.aria-label]="downLabel(l)" (click)="shift(sc, i, 1)">&#8595;</button>
                  <button type="button" class="ww-btn ww-btn-sm" (click)="edit(l)">{{ c.edit }}</button>
                  <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="setActive(l, !l.active)">{{ l.active ? c.deactivate : c.activate }}</button></td>
              }</tr>
          }</tbody>
        </table></div>
        <ww-list-foot [shown]="sc.levels.length" [total]="sc.levels.length" [noun]="c.noun" [showZone]="false" />
      }
      @if (canEdit) {
        <form data-ww-form="criticality-save" class="ww-form ww-form--wide" (ngSubmit)="save()" novalidate>
          <h2>{{ editing() ? editTitle() : c.addTitle }}</h2>
          <div class="ww-field" [class.is-invalid]="form.err()['label']"><label for="cl">{{ c.label }} <span class="ww-req">{{ req }}</span></label>
            <input class="ww-input" id="cl" name="cl" type="text" maxlength="20" [(ngModel)]="label" [attr.aria-invalid]="!!form.err()['label']" aria-describedby="cl-e" />
            @if (form.err()['label']) { <span class="ww-error" id="cl-e">{{ form.err()['label'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="form.err()['consequenceText']"><label for="cc">{{ c.consequence }} <span class="ww-req">{{ req }}</span></label>
            <textarea class="ww-textarea" id="cc" name="cc" maxlength="1000" [(ngModel)]="consequence" [attr.aria-invalid]="!!form.err()['consequenceText']" aria-describedby="cc-e"></textarea>
            @if (form.err()['consequenceText']) { <span class="ww-error" id="cc-e">{{ form.err()['consequenceText'] }}</span> }</div>
          <div class="ww-formfoot">
            <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ editing() ? s.common.save : c.add }}</button>
            @if (editing()) { <button class="ww-btn" type="button" (click)="reset()">{{ s.common.cancel }}</button> }
          </div>
        </form>
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ loadingText }}</div></div>
    }
  `,
})
export class CriticalityPage implements OnInit {
  readonly s = loc;
  readonly c = loc.crit;
  readonly req = en.common.required;
  readonly readOnly = en.common.readOnly;
  readonly loadingText = fmt(loc.common.loadingWhat, { what: loc.crit.what });
  private readonly api = inject(Api);
  private readonly dialog = inject(MatDialog);
  readonly canEdit = inject(Session).can('asset_classes.administer');
  private readonly saved = inject(Saved);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  readonly scale = signal<CriticalityScale | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly busy = signal(false);
  readonly editing = signal<CriticalityLevel | null>(null);
  readonly form = new FormErrors();
  readonly count = computed(() => this.scale()?.levels.length ?? 0);
  label = '';
  consequence = '';
  editTitle = () => fmt(loc.crit.editTitle, { label: this.editing()?.label ?? '' });
  upLabel = (l: CriticalityLevel) => fmt(loc.crit.up, { label: l.label });
  downLabel = (l: CriticalityLevel) => fmt(loc.crit.down, { label: l.label });

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      this.scale.set(await this.api.get<CriticalityScale>('/criticality'));
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  edit(l: CriticalityLevel): void {
    this.editing.set(l);
    this.label = l.label;
    this.consequence = l.consequenceText;
    this.form.clear();
    setTimeout(() => document.getElementById('cc')?.focus());
  }

  reset(): void {
    this.dirty.saved(); // review M2: only the form just used
    this.editing.set(null);
    this.label = '';
    this.consequence = '';
    this.form.clear();
  }

  /** Runs a change; a form save confirms with Saved (toast, clears unsaved changes), a reorder or (de)activation with a toast. */
  private async run(call: () => Promise<CriticalityScale>, savedText?: string): Promise<boolean> {
    this.busy.set(true);
    this.actionError.set(null);
    try {
      this.scale.set(await call());
      if (savedText) this.saved.saved(savedText);
      else this.toast.show(loc.crit.changedToast);
      return true;
    } catch (x) {
      routeError(x, this.form, this.actionError);
      return false;
    } finally {
      this.busy.set(false);
    }
  }

  async save(): Promise<void> {
    const e: Record<string, string> = {};
    if (!this.label.trim()) e['label'] = loc.crit.labelRequired;
    if (!this.consequence.trim()) e['consequenceText'] = loc.crit.consequenceRequired;
    if (this.form.set(e)) return;
    const ed = this.editing();
    const body = { label: this.label.trim(), consequenceText: this.consequence.trim(), rowVersion: ed?.rowVersion ?? null };
    const text = fmt(loc.crit.savedToast, { label: body.label });
    if (await this.run(() => (ed ? this.api.put<CriticalityScale>(`/criticality/levels/${ed.id}`, body) : this.api.post<CriticalityScale>('/criticality/levels', body)), text)) this.reset();
  }

  async shift(sc: CriticalityScale, index: number, by: number): Promise<void> {
    const ids = sc.levels.map((l) => l.id);
    const [moved] = ids.splice(index, 1);
    ids.splice(index + by, 0, moved);
    await this.run(() => this.api.post<CriticalityScale>('/criticality/reorder', { levelIds: ids }));
  }

  async setActive(l: CriticalityLevel, active: boolean): Promise<void> {
    const data: ConfirmData = {
      title: fmt(active ? loc.crit.activateTitle : loc.crit.deactivateTitle, { label: l.label }),
      body: active ? loc.crit.activateBody : fmt(loc.crit.deactivateBody, { count: l.assetCount }),
      records: [`${l.label}: ${l.consequenceText}`], confirmLabel: active ? loc.crit.activate : loc.crit.deactivate, danger: !active, reasonLabel: loc.common.reasonForChange,
    };
    const reason = await firstValueFrom(this.dialog.open(ConfirmDialog, { data, width: '520px' }).afterClosed());
    if (typeof reason !== 'string' || !reason.trim()) return;
    await this.run(() => this.api.post<CriticalityScale>(`/criticality/levels/${l.id}/${active ? 'activate' : 'deactivate'}`, { reason }));
  }
}
