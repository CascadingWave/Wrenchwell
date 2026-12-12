import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { en, fmt } from '../../core/i18n';
import { cfg } from '../../core/strings/config';
import { StateBanner } from '../../shell/ui';
import { SortHeader, SortState } from '../../shell/table/sort';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { StatusBadge } from '../../shell/table/status-badge';
import { Saved } from '../../shell/feedback';
import { DirtyTracker } from '../../shell/dirty';
import { ConfigListView, ConfigValue, FormErrors, routeError, text } from './common';

export interface ValueDraft {
  code: string;
  label: string;
  sortOrder: string;
}

export function validateValue(d: ValueDraft): Record<string, string> {
  const e: Record<string, string> = {};
  if (!d.code.trim()) e['code'] = cfg.lists.codeRequired;
  if (!d.label.trim()) e['label'] = cfg.lists.labelRequired;
  if (d.sortOrder.trim() && !/^-?\d+$/.test(d.sortOrder.trim())) e['sortOrder'] = cfg.lists.orderInvalid;
  return e;
}

/** ref-plt-config-lists (REF-PLT-004): list values are added, relabelled and made inactive; never deleted. */
@Component({
  selector: 'ww-config-lists',
  imports: [FormsModule, RouterLink, StateBanner, SortHeader, ListFoot, EmptyState, StatusBadge],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/settings">{{ c.nav.admin }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1>{{ s.title }}</h1><p class="ww-sub">{{ s.intro }} @if (!canEdit) { <span class="ww-chip ww-chip--neutral">{{ readOnly }}</span> }</p></div></div>
    @if (form.summary()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ form.summary() }}</h2><p>{{ c.common.fixBelow }}</p></div></div> }
    <ww-state [error]="actionError()" [what]="s.what" (retry)="load()" />
    @if (loadError()) {
      <ww-state [error]="loadError()" [what]="s.what" [whatData]="s.whatData" [unavailableTitle]="s.unavailableTitle" (retry)="load()" />
    } @else if (lists(); as all) {
      @if (all.length === 0) {
        <ww-empty-state [title]="s.empty" />
      } @else {
        <form class="ww-filters" [attr.aria-label]="s.select" data-ww-nodirty>
          <div class="ww-field"><label for="ls">{{ s.select }}</label>
            <select class="ww-select" id="ls" name="ls" [ngModel]="selectedId()" (ngModelChange)="choose($event)">
              @for (l of all; track l.id) { <option [value]="l.id">{{ l.name }}</option> }</select></div>
        </form>
        @if (selected(); as l) {
          <p class="ww-hint">{{ owning(l) }}</p>
          @if (l.values.length === 0) { <ww-empty-state [title]="s.noValues" /> } @else {
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
              <caption>{{ caption(l) }}</caption>
              <thead><tr><th wwSort="code" [state]="sort" [label]="s.code"></th><th wwSort="label" [state]="sort" [label]="s.label"></th><th wwSort="order" [state]="sort" [label]="s.order"></th><th wwSort="active" [state]="sort" [label]="s.active"></th><th wwSort="system" [state]="sort" [label]="s.system"></th><th wwSort="inUse" [state]="sort" [label]="s.inUse"></th>@if (canEdit) { <th scope="col">{{ s.actions }}</th> }</tr></thead>
              <tbody>@for (v of sortedValues(); track v.id) {
                <tr><td class="ww-mono">{{ v.code }}</td><td>{{ v.label }}</td><td>{{ v.sortOrder }}</td>
                  <td><ww-status-badge [label]="v.active ? c.common.active : c.common.inactive" [tone]="v.active ? 'success' : 'neutral'" /></td>
                  <td><ww-status-badge [label]="v.systemDefined ? s.systemValue : s.custom" [tone]="v.systemDefined ? 'info' : 'neutral'" /></td>
                  <td>{{ v.inUse ? c.common.yes : c.common.no }}</td>
                  @if (canEdit) {
                    <td class="ww-rowact">
                      <button type="button" class="ww-btn ww-btn-sm" (click)="edit(v)">{{ c.common.edit }}</button>
                      @if (v.active) {
                        @if (v.systemDefined) {
                          <button type="button" class="ww-btn ww-btn-sm" disabled aria-disabled="true" [attr.aria-describedby]="'why-' + v.id">{{ s.deactivate }}</button><span class="ww-btn-why" [id]="'why-' + v.id">{{ s.systemWhy }}</span>
                        } @else { <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="setActive(v, false)">{{ s.deactivate }}</button> }
                      } @else { <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="setActive(v, true)">{{ s.reactivate }}</button> }
                    </td>
                  }</tr>
              }</tbody>
            </table></div>
            <ww-list-foot [shown]="l.values.length" [total]="l.values.length" [noun]="u.nouns['values']" [showZone]="false" />
          }
          @if (canEdit) {
            <form data-ww-form="lists-save" class="ww-form" (ngSubmit)="save(l)" novalidate>
              <h2>{{ editing() ? editTitle() : s.addTitle }}</h2>
              @if (!editing() && l.isSystemLocked) { <p class="ww-btn-why">{{ s.lockedWhy }}</p> }
              <div class="ww-grid2">
                <div class="ww-field" [class.is-invalid]="e()['code']"><label for="vc">{{ s.code }} <span class="ww-req">{{ req }}</span></label>
                  <input class="ww-input" id="vc" name="vc" type="text" maxlength="60" [(ngModel)]="draft.code" [readonly]="!!editing()" aria-describedby="vc-h vc-e" />
                  @if (editing()) { <span class="ww-hint" id="vc-h">{{ s.codeReadOnly }}</span> }
                  @if (e()['code']) { <span class="ww-error" id="vc-e">{{ e()['code'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="e()['label']"><label for="vl">{{ s.label }} <span class="ww-req">{{ req }}</span></label>
                  <input class="ww-input" id="vl" name="vl" type="text" maxlength="200" [(ngModel)]="draft.label" aria-describedby="vl-e" />
                  @if (e()['label']) { <span class="ww-error" id="vl-e">{{ e()['label'] }}</span> }</div>
                <div class="ww-field" [class.is-invalid]="e()['sortOrder']"><label for="vo">{{ s.order }} <span class="ww-req">{{ opt }}</span></label>
                  <input class="ww-input" id="vo" name="vo" type="text" inputmode="numeric" [(ngModel)]="draft.sortOrder" aria-describedby="vo-h vo-e" />
                  <span class="ww-hint" id="vo-h">{{ s.orderHint }}</span>
                  @if (e()['sortOrder']) { <span class="ww-error" id="vo-e">{{ e()['sortOrder'] }}</span> }</div>
              </div>
              <div class="ww-field"><label for="vn">{{ c.common.note }} <span class="ww-req">{{ opt }}</span></label>
                <textarea class="ww-textarea" id="vn" name="vn" maxlength="1000" [(ngModel)]="note" aria-describedby="vn-h"></textarea><span class="ww-hint" id="vn-h">{{ c.common.noteHint }}</span></div>
              <div class="ww-formfoot">
                <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy() || (!editing() && l.isSystemLocked)">{{ editing() ? c.common.save : s.add }}</button>
                @if (editing()) { <button class="ww-btn" type="button" (click)="reset()">{{ c.common.cancel }}</button> }
              </div>
            </form>
          }
        }
      }
    } @else {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ loading }}</div>
    }
  `,
})
export class ConfigListsPage implements OnInit {
  readonly c = cfg;
  readonly s = cfg.lists;
  readonly req = en.common.required;
  readonly opt = en.common.optional;
  readonly readOnly = en.common.readOnly;
  readonly loading = fmt(cfg.common.loadingWhat, { what: cfg.lists.what });
  readonly session = inject(Session);
  private readonly api = inject(Api);
  readonly canEdit = this.session.can('configuration.edit');
  readonly lists = signal<ConfigListView[] | null>(null);
  readonly selectedId = signal('');
  readonly selected = computed(() => (this.lists() ?? []).find((l) => l.id === this.selectedId()) ?? null);
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  private readonly saved = inject(Saved);
  private readonly dirty = inject(DirtyTracker);
  readonly busy = signal(false);
  readonly editing = signal<ConfigValue | null>(null);
  readonly u = cfg.ux;
  readonly sort = new SortState('order');
  readonly sortedValues = computed(() => this.sort.apply(this.selected()?.values ?? [], {
    code: (v) => v.code, label: (v) => v.label, order: (v) => v.sortOrder, active: (v) => v.active, system: (v) => v.systemDefined, inUse: (v) => v.inUse,
  }));
  readonly form = new FormErrors();
  readonly e = this.form.err;
  draft: ValueDraft = { code: '', label: '', sortOrder: '' };
  note = '';
  caption = (l: ConfigListView) => fmt(cfg.lists.caption, { list: l.name });
  owning = (l: ConfigListView) => fmt(cfg.lists.owning, { area: l.owningArea });
  editTitle = () => fmt(cfg.lists.editTitle, { code: this.editing()?.code ?? '' });

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    this.actionError.set(null);
    try {
      const all = await this.api.get<ConfigListView[]>('/config/lists');
      this.lists.set(all);
      if (!all.some((l) => l.id === this.selectedId())) this.selectedId.set(all[0]?.id ?? '');
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  choose(id: string): void {
    this.selectedId.set(id);
    this.reset();
  }

  edit(v: ConfigValue): void {
    this.editing.set(v);
    this.draft = { code: v.code, label: v.label, sortOrder: text(v.sortOrder) };
    this.form.clear();
    setTimeout(() => document.getElementById('vl')?.focus());
  }

  /** Cancel, a new list or a save empties the form, so nothing typed is left unsaved. */
  reset(): void {
    this.editing.set(null);
    this.draft = { code: '', label: '', sortOrder: '' };
    this.form.clear();
    this.dirty.saved(); // review M2: only the form just used
  }

  private replace(updated: ConfigListView): void {
    this.lists.update((all) => (all ?? []).map((l) => (l.id === updated.id ? updated : l)));
  }

  private async run(call: () => Promise<ConfigListView>, done: string): Promise<void> {
    this.busy.set(true);
    this.actionError.set(null);
    try {
      this.replace(await call());
      this.note = '';
      this.reset();
      this.saved.saved(done);
    } catch (x) {
      routeError(x, this.form, this.actionError);
    } finally {
      this.busy.set(false);
    }
  }

  async save(l: ConfigListView): Promise<void> {
    if (this.form.set(validateValue(this.draft))) return;
    const order = this.draft.sortOrder.trim() ? Number(this.draft.sortOrder.trim()) : null;
    const note = this.note.trim() || null;
    const ed = this.editing();
    if (ed) {
      await this.run(() => this.api.put<ConfigListView>(`/config/values/${ed.id}`, { code: ed.code, label: this.draft.label.trim(), sortOrder: order ?? ed.sortOrder, rowVersion: ed.rowVersion, note }), fmt(cfg.ux.valueSaved, { label: this.draft.label.trim() }));
    } else {
      await this.run(() => this.api.post<ConfigListView>(`/config/lists/${l.id}/values`, { code: this.draft.code.trim(), label: this.draft.label.trim(), sortOrder: order, note }), fmt(cfg.ux.valueSaved, { label: this.draft.label.trim() }));
    }
  }

  async setActive(v: ConfigValue, active: boolean): Promise<void> {
    await this.run(() => this.api.post<ConfigListView>(`/config/values/${v.id}/${active ? 'reactivate' : 'deactivate'}`, { note: this.note.trim() || null }), fmt(cfg.ux.valueSaved, { label: v.label }));
  }
}
