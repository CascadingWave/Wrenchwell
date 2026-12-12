import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { MatDialog } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { ast } from '../../core/strings/assets';
import { ConfirmData, ConfirmDialog, StateBanner } from '../../shell/ui';
import { FormErrors } from '../config/common';
import { AssetLookups, RestrictionView, fieldErrorsOf, focusFirstError } from './models';
import { AssetPicker, PickedAsset } from './picker';
import { SortHeader, SortState } from '../../shell/table/sort';
import { StatusBadge } from '../../shell/table/status-badge';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { MainAction } from '../../shell/table/main-action';
import { ExactPipe, FriendlyPipe } from '../../shell/when';
import { Saved } from '../../shell/feedback';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';

export interface RestrictionDraft {
  appliesTo: 'asset' | 'asset_class' | 'location_subtree';
  targetId: string;
  roleIds: string[];
  reason: string;
}

export function validateRestriction(d: RestrictionDraft): Record<string, string> {
  const e: Record<string, string> = {};
  if (!d.targetId) e['targetId'] = ast.restrictions.targetRequired;
  if (!d.roleIds.length) e['roleIds'] = ast.restrictions.rolesRequired;
  if (!d.reason.trim()) e['reason'] = ast.restrictions.reasonRequired;
  return e;
}

/**
 * ref-ast-edit-restrictions (REF-AST-003, AST-26): restricted editing, in the style of the configuration list screens.
 * Visible to asset viewers; adding, changing roles and deactivating need asset administration. Never deleted.
 */
@Component({
  selector: 'ww-asset-restrictions',
  imports: [FormsModule, RouterLink, StateBanner, AssetPicker, SortHeader, StatusBadge, ListFoot, EmptyState, MainAction, FriendlyPipe, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/assets">{{ ast.list.title }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}
      @if (lookups() && !canAdminister()) { <span class="ww-chip ww-chip--neutral">{{ ast.common.readOnly }}</span> }</p>
      @if (lookups() && !canAdminister()) { <p class="ww-hint">{{ s.roleNote }}</p> }</div>
      @if (lookups() && !canAdminister()) { <ww-main-action [label]="s.add" [disabledReason]="s.readOnlyWhy" /> }</div>
    @if (form.summary()) { <div class="ww-banner ww-banner--error" role="alert" id="sum-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ form.summary() }}</h2><p>{{ c.fixBelow }}</p></div></div> }
    <ww-state [error]="actionError()" [what]="s.what" (retry)="load()" />
    @if (loadError()) {
      <ww-state [error]="loadError()" [what]="s.what" [whatData]="s.whatData" [unavailableTitle]="s.unavailableTitle" (retry)="load()" />
    } @else if (rows(); as all) {
      @if (all.length === 0) {
        <ww-empty-state [title]="s.empty" [body]="s.emptyBody" />
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption>{{ s.caption }}</caption>
          <thead><tr><th wwSort="appliesTo" [state]="sort" [label]="s.appliesTo"></th><th wwSort="target" [state]="sort" [label]="s.target"></th><th scope="col">{{ s.roles }}</th><th scope="col">{{ s.reason }}</th>
            <th wwSort="active" [state]="sort" [label]="s.active"></th><th wwSort="created" [state]="sort" [label]="s.created"></th>@if (canAdminister()) { <th scope="col">{{ s.actions }}</th> }</tr></thead>
          <tbody>@for (r of sorted(all); track r.id) {
            <tr><td>{{ kindLabel(r.appliesTo) }}</td>
              <td>@if (r.appliesTo === 'asset') { <a class="ww-rec" [routerLink]="['/assets', r.targetId]">{{ r.targetLabel }}</a> } @else { {{ r.targetLabel }} }</td>
              <td>{{ roleNames(r) }}</td><td>{{ r.reason ?? c.dash }}</td>
              <td><ww-status-badge [label]="r.active ? s.activeYes : s.activeNo" [tone]="r.active ? 'success' : 'neutral'" /></td>
              <td><time [attr.datetime]="r.createdAt" [title]="r.createdAt | exact">{{ r.createdAt | friendly }}</time> {{ createdBy(r) }}</td>
              @if (canAdminister()) {
                <td class="ww-rowact">@if (r.active) {
                  <button type="button" class="ww-btn ww-btn-sm" (click)="editRoles(r)">{{ s.changeRoles }}</button>
                  <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="deactivate(r)">{{ s.deactivate }}</button>
                } @else { <span class="ww-btn-why">{{ s.lockedWhy }}</span> }</td>
              }</tr>
          }</tbody>
        </table></div>
        <ww-list-foot [shown]="all.length" [total]="all.length" [noun]="s.noun" />
      }
      @if (canAdminister() && lookups(); as l) {
        @let e = form.err();
        <form data-ww-form="restrictions-save" class="ww-form ww-form--wide" (submit)="$event.preventDefault(); save()" novalidate>
          <h2 id="form-h" tabindex="-1">{{ editing() ? changeTitle() : s.addTitle }}</h2>
          @if (!editing()) {
            <fieldset class="ww-fieldset"><legend>{{ s.appliesLegend }} <span class="ww-req">{{ c.req }}</span></legend>
              @for (k of kinds; track k) {
                <div class="ww-radio"><input type="radio" name="rk" [id]="'rk-' + k" [value]="k" [checked]="d.appliesTo === k" (change)="setKind(k)" /><label [for]="'rk-' + k">{{ kindLabel(k) }}</label></div>
              }
            </fieldset>
            @switch (d.appliesTo) {
              @case ('asset') {
                <ww-asset-picker idPrefix="rt" [label]="kindLabel('asset')" [required]="true" [selected]="pickedAsset()" [error]="e['targetId']" (picked)="pickAsset($event)" />
              }
              @case ('asset_class') {
                <div class="ww-field" [class.is-invalid]="e['targetId']"><label for="rtc">{{ kindLabel('asset_class') }} <span class="ww-req">{{ c.req }}</span></label>
                  <select class="ww-select" id="rtc" name="rtc" [(ngModel)]="d.targetId" aria-describedby="rtc-e"><option value="">{{ s.chooseClass }}</option>
                    @for (x of l.classes; track x.id) { <option [value]="x.id">{{ x.label }}</option> }</select>
                  @if (e['targetId']) { <span class="ww-error" id="rtc-e">{{ e['targetId'] }}</span> }</div>
              }
              @default {
                <div class="ww-field" [class.is-invalid]="e['targetId']"><label for="rtl">{{ kindLabel('location_subtree') }} <span class="ww-req">{{ c.req }}</span></label>
                  <select class="ww-select" id="rtl" name="rtl" [(ngModel)]="d.targetId" aria-describedby="rtl-e"><option value="">{{ s.chooseLocation }}</option>
                    @for (x of l.locations; track x.id) { <option [value]="x.id">{{ x.path }}</option> }</select>
                  @if (e['targetId']) { <span class="ww-error" id="rtl-e">{{ e['targetId'] }}</span> }</div>
              }
            }
          }
          <fieldset class="ww-fieldset" [class.is-invalid]="e['roleIds']" aria-describedby="rr-h rr-e"><legend>{{ s.rolesLegend }} <span class="ww-req">{{ c.req }}</span></legend>
            <span class="ww-hint" id="rr-h">{{ s.rolesHint }}</span>
            @for (role of l.roles; track role.id) {
              <div class="ww-check"><input type="checkbox" [id]="'rr-' + role.id" [checked]="d.roleIds.includes(role.id)" (change)="toggleRole(role.id, $any($event.target).checked)" /><label [for]="'rr-' + role.id">{{ role.label }}</label></div>
            }
            @if (e['roleIds']) { <span class="ww-error" id="rr-e">{{ e['roleIds'] }}</span> }
          </fieldset>
          @if (!editing()) {
            <div class="ww-field" [class.is-invalid]="e['reason']"><label for="rre">{{ s.reason }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="rre" name="rre" maxlength="500" [(ngModel)]="d.reason" aria-describedby="rre-e"></textarea>
              @if (e['reason']) { <span class="ww-error" id="rre-e">{{ e['reason'] }}</span> }</div>
          }
          <div class="ww-formfoot">
            <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ editing() ? s.saveRoles : s.save }}</button>
            @if (editing()) { <button class="ww-btn" type="button" (click)="reset()">{{ c.cancel }}</button> }
          </div>
        </form>
      }
    } @else {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ s.loading }}</div>
    }
  `,
})
export class RestrictionsPage implements OnInit {
  readonly ast = ast;
  readonly s = ast.restrictions;
  readonly c = ast.common;
  readonly kinds: RestrictionDraft['appliesTo'][] = ['asset', 'asset_class', 'location_subtree'];
  private readonly api = inject(Api);
  private readonly dialog = inject(MatDialog);
  private readonly saved = inject(Saved);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  /** UX1 rule 9.3: the list is loaded whole, so it sorts in the browser (Run 1 order until a header is chosen). */
  readonly sort = new SortState('');
  sorted = (rows: RestrictionView[]) => this.sort.apply(rows, {
    appliesTo: (r) => this.kindLabel(r.appliesTo), target: (r) => r.targetLabel, active: (r) => r.active, created: (r) => r.createdAt,
  });
  readonly rows = signal<RestrictionView[] | null>(null);
  readonly lookups = signal<AssetLookups | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly busy = signal(false);
  readonly editing = signal<RestrictionView | null>(null);
  readonly pickedAsset = signal<PickedAsset | null>(null);
  readonly form = new FormErrors();
  d: RestrictionDraft = { appliesTo: 'asset', targetId: '', roleIds: [], reason: '' };

  canAdminister = () => !!this.lookups()?.canAdminister;
  kindLabel = (k: string) => ast.restrictions.kinds[k] ?? k;
  roleNames = (r: RestrictionView) => r.roles.map((x) => x.label).join(', ');
  createdBy = (r: RestrictionView) => fmt(ast.timeline.by, { name: r.createdByName });
  changeTitle = () => fmt(ast.restrictions.changeTitle, { target: this.editing()?.targetLabel ?? '' });

  ngOnInit(): void {
    void this.api.get<AssetLookups>('/assets/lookups').then((l) => this.lookups.set(l), () => undefined);
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      this.rows.set(await this.api.get<RestrictionView[]>('/asset-restrictions'));
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  setKind(k: RestrictionDraft['appliesTo']): void {
    this.d = { ...this.d, appliesTo: k, targetId: '' };
    this.pickedAsset.set(null);
  }

  pickAsset(a: PickedAsset | null): void {
    this.pickedAsset.set(a);
    this.d.targetId = a?.id ?? '';
  }

  toggleRole(id: string, on: boolean): void {
    const set = new Set(this.d.roleIds);
    if (on) set.add(id);
    else set.delete(id);
    this.d = { ...this.d, roleIds: [...set] };
  }

  editRoles(r: RestrictionView): void {
    this.editing.set(r);
    this.form.clear();
    this.d = { appliesTo: r.appliesTo, targetId: r.targetId, roleIds: r.roles.map((x) => x.id), reason: '' };
    setTimeout(() => document.getElementById('form-h')?.focus());
  }

  reset(): void {
    this.dirty.saved(); // review M2: only the form just used
    this.editing.set(null);
    this.form.clear();
    this.pickedAsset.set(null);
    this.d = { appliesTo: 'asset', targetId: '', roleIds: [], reason: '' };
  }

  async save(): Promise<void> {
    const r = this.editing();
    const errors = validateRestriction(r ? { ...this.d, reason: 'unchanged' } : this.d);
    if (this.form.set(errors)) {
      focusFirstError('sum-h');
      return;
    }
    this.busy.set(true);
    this.actionError.set(null);
    try {
      if (r) await this.api.put(`/asset-restrictions/${r.id}/roles`, { roleIds: this.d.roleIds, rowVersion: r.rowVersion });
      else await this.api.post('/asset-restrictions', { appliesTo: this.d.appliesTo, targetId: this.d.targetId, roleIds: this.d.roleIds, reason: this.d.reason.trim() });
      this.reset();
      this.saved.saved(r ? ast.restrictions.rolesSaved : ast.restrictions.added);
      await this.load();
    } catch (x) {
      const fields = fieldErrorsOf(x);
      if (fields) {
        this.form.set(fields);
        focusFirstError('sum-h');
      } else if (x instanceof ApiError) this.actionError.set(x);
      else throw x;
    } finally {
      this.busy.set(false);
    }
  }

  async deactivate(r: RestrictionView): Promise<void> {
    const data: ConfirmData = {
      title: fmt(ast.restrictions.deactivateTitle, { target: r.targetLabel }), body: ast.restrictions.deactivateBody, records: [`${this.kindLabel(r.appliesTo)}: ${r.targetLabel}`],
      confirmLabel: ast.restrictions.deactivate, danger: true, reasonLabel: ast.restrictions.deactivateReason,
    };
    const reason = await firstValueFrom(this.dialog.open(ConfirmDialog, { data, width: '520px' }).afterClosed());
    if (typeof reason !== 'string' || !reason.trim()) return;
    this.busy.set(true);
    this.actionError.set(null);
    try {
      await this.api.post(`/asset-restrictions/${r.id}/deactivate`, { reason: reason.trim(), rowVersion: r.rowVersion });
      this.toast.show(ast.restrictions.deactivated);
      await this.load();
    } catch (x) {
      this.actionError.set(x as ApiError);
    } finally {
      this.busy.set(false);
    }
  }
}
