import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { MatDialog } from '@angular/material/dialog';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { en, fmt } from '../../core/i18n';
import { idn } from '../../core/strings/identity';
import { StateBanner } from '../../shell/ui';
import { SortHeader, SortState } from '../../shell/table/sort';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { FilterChip, FilterChips } from '../../shell/table/filter-chips';
import { SavedFilters } from '../../shell/table/saved-filters';
import { MainAction } from '../../shell/table/main-action';
import { Saved } from '../../shell/feedback';
import { DirtyTracker } from '../../shell/dirty';
import { ConflictBanner, ErrorSummary, IdnChip, confirmWith } from './common';
import { QualificationType, focusSoon } from './models';

/**
 * Qualification types (PLT-18 AC6). There is no mockup for this screen: it follows the admin list and form style of
 * the role screens (scr-idn-role-list / role-form): a filtered list with an add and edit form on the same page.
 * There is no delete; a type in use can only be made inactive.
 */
@Component({
  selector: 'ww-qualification-types',
  imports: [FormsModule, StateBanner, IdnChip, ErrorSummary, ConflictBanner, SortHeader, ListFoot, EmptyState, FilterChips, SavedFilters, MainAction],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ s.nav.admin }}</li><li aria-current="page">{{ t.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ t.title }}</h1><p class="ww-sub">{{ t.intro }}</p></div>
      <ww-main-action [label]="t.add" [disabledReason]="canAdminister() ? '' : u.qtReadOnly" (act)="startAdd()" />
    </div>
    @if (!canAdminister()) { <p><span class="ww-chip ww-chip--neutral">{{ t.readOnly }}</span></p> }
    <form class="ww-filters" role="search" [attr.aria-label]="t.statusFilter" (ngSubmit)="apply()">
      <div class="ww-field"><label for="qt-st">{{ t.statusFilter }} <span class="ww-req">{{ s.common.optional }}</span></label>
        <select id="qt-st" name="st" class="ww-select" [(ngModel)]="status">
          <option value="">{{ s.common.any }}</option><option value="active">{{ c.active }}</option><option value="retired">{{ c.inactive }}</option>
        </select></div>
      <button type="submit" class="ww-btn">{{ s.common.apply }}</button>
      <ww-saved-filters listId="qualification-types" [current]="applied()" (apply)="applySaved($event)" />
    </form>
    <ww-filter-chips [chips]="chips()" (remove)="clear()" (clearAll)="clear()" />
    <ww-state [error]="error()" [what]="t.what" [whatData]="t.whatData" (retry)="load()" />
    <ww-state [error]="actionError()" what="change" [retryable]="false" />
    @if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ t.loading }}</div></div>
    } @else if (!error()) {
      @if (types().length === 0 && !applied()['status']) {
        <ww-empty-state [title]="t.empty" [body]="t.emptyBody">
          @if (canAdminister()) { <button type="button" class="ww-btn ww-btn--primary" (click)="startAdd()">{{ t.add }}</button> }</ww-empty-state>
      } @else if (types().length === 0) {
        <ww-empty-state [title]="t.noResults"><button type="button" class="ww-btn" (click)="clear()">{{ s.common.clear }}</button></ww-empty-state>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ t.caption }}</caption>
          <thead><tr><th wwSort="name" [state]="sort" [label]="t.name"></th><th wwSort="guidance" [state]="sort" [label]="t.guidance"></th><th wwSort="expiry" [state]="sort" [label]="t.requiresExpiry"></th><th wwSort="evidence" [state]="sort" [label]="t.requiresEvidence"></th>
            <th wwSort="inUse" [state]="sort" [label]="t.inUse" class="ww-r"></th><th wwSort="status" [state]="sort" [label]="s.common.status"></th><th scope="col">{{ s.common.actions }}</th></tr></thead>
          <tbody>
            @for (q of sorted(); track q.id) {
              <tr><td>{{ q.name }}</td><td>{{ q.issuerGuidance ?? c.dash }}</td><td>{{ q.requiresExpiry ? c.yes : c.no }}</td><td>{{ q.requiresEvidence ? c.yes : c.no }}</td>
                <td class="ww-r">{{ q.inUse }}</td>
                <td><ww-idn-chip [status]="q.status === 'active' ? 'active' : 'inactive'" [label]="q.status === 'active' ? c.active : c.inactive" /></td>
                <td>@if (canAdminister()) { <div class="ww-rowact">
                  @if (q.status === 'active') {
                    <button type="button" class="ww-btn ww-btn-sm" (click)="startEdit(q)" [attr.aria-label]="t.edit + ': ' + q.name">{{ t.edit }}</button>
                    <button type="button" class="ww-btn ww-btn-sm" (click)="deactivate(q)" [attr.aria-label]="t.deactivate + ': ' + q.name">{{ t.deactivate }}</button>
                  } @else {
                    <button type="button" class="ww-btn ww-btn-sm" (click)="reactivate(q)" [attr.aria-label]="t.reactivate + ': ' + q.name">{{ t.reactivate }}</button>
                  }
                </div> }</td></tr>
            }
          </tbody>
        </table></div>
        <ww-list-foot [shown]="types().length" [total]="types().length" [noun]="u.nouns['qt']" [filtered]="!!applied()['status']" [showZone]="false" />
      }
      <p class="ww-hint">{{ t.noDelete }}</p>
    }
    @if (formOpen()) {
      <section class="ww-card" aria-labelledby="qt-form-h">
        <h2 id="qt-form-h" tabindex="-1">{{ editing() ? editTitle() : t.addTitle }}</h2>
        @if (conflict()) { <ww-idn-conflict [what]="t.whatOne" (reload)="reloadEditing()" (overwrite)="save(true)" /> }
        <ww-idn-summary [errors]="err()" summaryId="qt-summary" />
        <form data-ww-form="qualification-types-save" class="ww-form" (ngSubmit)="save(false)" novalidate>
          <div class="ww-field" [class.is-invalid]="err()['name']">
            <label for="qt-name">{{ t.name }} <span class="ww-req">{{ s.common.required }}</span></label>
            <input id="qt-name" name="name" class="ww-input" maxlength="150" [(ngModel)]="name" [attr.aria-invalid]="!!err()['name']" [attr.aria-describedby]="err()['name'] ? 'qt-name-e' : null" />
            @if (err()['name']) { <span class="ww-error" id="qt-name-e">{{ err()['name'] }}</span> }
          </div>
          <div class="ww-field" [class.is-invalid]="err()['issuerGuidance']">
            <label for="qt-guidance">{{ t.guidance }} <span class="ww-req">{{ s.common.optional }}</span></label>
            <textarea id="qt-guidance" name="guidance" class="ww-textarea" maxlength="500" [(ngModel)]="guidance" [attr.aria-invalid]="!!err()['issuerGuidance']" [attr.aria-describedby]="err()['issuerGuidance'] ? 'qt-guidance-e' : null"></textarea>
            @if (err()['issuerGuidance']) { <span class="ww-error" id="qt-guidance-e">{{ err()['issuerGuidance'] }}</span> }
          </div>
          <div class="ww-check"><input type="checkbox" id="qt-expiry" name="expiry" [(ngModel)]="requiresExpiry" /><label for="qt-expiry">{{ t.requiresExpiryCheck }}</label></div>
          <div class="ww-check"><input type="checkbox" id="qt-evidence" name="evidence" [(ngModel)]="requiresEvidence" /><label for="qt-evidence">{{ t.requiresEvidenceCheck }}</label></div>
          @if (editing(); as q) { <p class="ww-muted">{{ versionText(q) }}</p> }
          <div class="ww-formfoot">
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? c.saving : t.save }}</button>
            <button type="button" class="ww-btn" (click)="closeForm()">{{ s.common.cancel }}</button>
          </div>
        </form>
      </section>
    }
  `,
})
export class QualificationTypesPage implements OnInit {
  readonly s = en;
  readonly t = idn.qt;
  readonly c = idn.common;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly dialog = inject(MatDialog);
  readonly types = signal<QualificationType[]>([]);
  readonly loading = signal(true);
  readonly error = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly formOpen = signal(false);
  readonly editing = signal<QualificationType | null>(null);
  readonly err = signal<Record<string, string>>({});
  readonly conflict = signal(false);
  readonly busy = signal(false);
  readonly u = idn.ux;
  private readonly saved = inject(Saved);
  private readonly dirty = inject(DirtyTracker);
  readonly sort = new SortState('name');
  readonly sorted = computed(() => this.sort.apply(this.types(), {
    name: (q) => q.name, guidance: (q) => q.issuerGuidance, expiry: (q) => q.requiresExpiry, evidence: (q) => q.requiresEvidence, inUse: (q) => q.inUse, status: (q) => q.status,
  }));
  readonly applied = signal<Record<string, string>>({ status: '' });
  readonly chips = computed<FilterChip[]>(() => {
    const st = this.applied()['status'];
    return st ? [{ key: 'status', label: fmt(idn.ux.chip, { label: idn.ux.status, value: st === 'active' ? idn.common.active : idn.common.inactive }) }] : [];
  });
  status = '';
  name = '';
  guidance = '';
  requiresExpiry = false;
  requiresEvidence = false;

  canAdminister = () => this.session.can('qualifications.administer');
  editTitle = () => fmt(idn.qt.editTitle, { name: this.editing()?.name ?? '' });
  versionText = (q: QualificationType) => fmt(en.common.version, { v: q.rowVersion });

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      this.types.set(await this.api.get<QualificationType[]>('/qualification-types', { status: this.applied()['status'] }));
    } catch (e) {
      this.error.set(e as ApiError);
    } finally {
      this.loading.set(false);
    }
  }

  apply(): void {
    this.applied.set({ status: this.status });
    void this.load();
  }

  clear(): void {
    this.status = '';
    this.apply();
  }

  applySaved(f: Record<string, string>): void {
    this.status = f['status'] ?? '';
    this.apply();
  }

  startAdd(): void {
    this.open(null);
  }

  startEdit(q: QualificationType): void {
    this.open(q);
  }

  private open(q: QualificationType | null): void {
    this.editing.set(q);
    this.name = q?.name ?? '';
    this.guidance = q?.issuerGuidance ?? '';
    this.requiresExpiry = q?.requiresExpiry ?? false;
    this.requiresEvidence = q?.requiresEvidence ?? false;
    this.err.set({});
    this.conflict.set(false);
    this.formOpen.set(true);
    focusSoon('qt-form-h');
  }

  /** Closing the form (Cancel or after a save) discards what was typed, so the page is no longer unsaved. */
  closeForm(): void {
    this.formOpen.set(false);
    this.editing.set(null);
    this.dirty.saved(); // review M2: only the form just used
  }

  async reloadEditing(): Promise<void> {
    await this.load();
    const fresh = this.types().find((t) => t.id === this.editing()?.id) ?? null;
    this.open(fresh);
  }

  async save(overwrite: boolean): Promise<void> {
    if (!this.name.trim()) {
      this.err.set({ name: idn.qt.nameRequired });
      focusSoon('qt-summary');
      return;
    }
    this.err.set({});
    this.busy.set(true);
    try {
      const q = this.editing();
      let rowVersion = q?.rowVersion ?? null;
      if (overwrite && q) {
        const latest = (await this.api.get<QualificationType[]>('/qualification-types')).find((x) => x.id === q.id);
        rowVersion = latest?.rowVersion ?? rowVersion;
      }
      const body = { name: this.name.trim(), issuerGuidance: this.guidance.trim() || null, requiresExpiry: this.requiresExpiry, requiresEvidence: this.requiresEvidence, rowVersion };
      this.conflict.set(false);
      if (q) await this.api.put(`/qualification-types/${q.id}`, body);
      else await this.api.post('/qualification-types', body);
      this.closeForm();
      this.saved.saved(fmt(idn.ux.qtSaved, { name: body.name }));
      await this.load();
    } catch (x) {
      const ex = x as ApiError;
      if (ex.status === 412) {
        this.conflict.set(true);
        focusSoon('ww-conflict');
      } else if (ex.kind === 'validation') {
        this.err.set(ex.fieldErrors());
        focusSoon('qt-summary');
      } else this.actionError.set(ex);
    } finally {
      this.busy.set(false);
    }
  }

  async deactivate(q: QualificationType): Promise<void> {
    const ok = await confirmWith(this.dialog, { title: fmt(idn.qt.deactivateTitle, { name: q.name }), body: fmt(idn.qt.deactivateBody, { count: q.inUse }), records: [q.name], confirmLabel: idn.qt.deactivate, danger: true });
    if (ok === true) await this.act(`/qualification-types/${q.id}/deactivate`);
  }

  async reactivate(q: QualificationType): Promise<void> {
    const ok = await confirmWith(this.dialog, { title: fmt(idn.qt.reactivateTitle, { name: q.name }), body: idn.qt.reactivateBody, records: [q.name], confirmLabel: idn.qt.reactivate });
    if (ok === true) await this.act(`/qualification-types/${q.id}/reactivate`);
  }

  private async act(path: string): Promise<void> {
    this.actionError.set(null);
    try {
      await this.api.post(path);
      await this.load();
    } catch (e) {
      this.actionError.set(e as ApiError);
    }
  }
}
