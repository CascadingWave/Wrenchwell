import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { en, fmt } from '../../core/i18n';
import { op } from '../../core/strings/operator';
import { StateBanner } from '../../shell/ui';
import { DirtyTracker } from '../../shell/dirty';
import { SortHeader, SortState } from '../../shell/table/sort';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { FilterChip, FilterChips } from '../../shell/table/filter-chips';
import { MainAction } from '../../shell/table/main-action';
import { Pager, slice } from '../records/common';
import { OperatorStatus } from './operator-core';

export interface TemplateRow {
  id: string;
  name: string;
  version: number;
  active: boolean;
  updatedAt: string;
}

export interface TemplateDetail {
  id: string;
  name: string;
  version: number;
  active: boolean;
  defaultConfig: string;
  defaultPackSwitches: string | null;
  defaultRoles: string;
  firstAdminInvitation: string | null;
  rowVersion: number;
  isLatest: boolean;
}

/** scr-plt-template-list (SCR-PLT-013): name, version and active state. */
@Component({
  selector: 'ww-op-template-list',
  imports: [FormsModule, RouterLink, StateBanner, Pager, OperatorStatus, MainAction, SortHeader, ListFoot, EmptyState, FilterChips],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/operator/tenants">{{ s.tenants.crumb }}</a></li><li aria-current="page">{{ s.templates.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1>{{ s.templates.title }}</h1><p class="ww-sub">{{ s.templates.intro }}</p></div>
      <ww-main-action [label]="s.templates.add" link="/operator/templates/new" /></div>
    <ww-state [error]="error()" [what]="s.templates.what" [whatData]="s.templates.whatData" [unavailableTitle]="s.templates.unavailableTitle" [unavailableBody]="s.tenants.unavailableBody" (retry)="load()" />
    @if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading">{{ e.common.loading }}</div></div>
    } @else if (rows(); as all) {
      <form class="ww-filters" role="search" [attr.aria-label]="s.templates.filterLabel" (ngSubmit)="apply()">
        <div class="ww-field ww-search"><label for="q">{{ e.common.search }} <span class="ww-req">{{ e.common.optional }}</span></label><input class="ww-input" id="q" name="q" type="search" [(ngModel)]="search" /></div>
        <div class="ww-field"><label for="fa">{{ s.templates.activeFilter }}</label>
          <select class="ww-select" id="fa" name="fa" [(ngModel)]="active"><option value="">{{ e.common.any }}</option><option value="true">{{ s.templates.activeYes }}</option><option value="false">{{ s.templates.activeNo }}</option></select></div>
        <button class="ww-btn" type="submit">{{ e.common.apply }}</button>
      </form>
      <ww-filter-chips [chips]="chips()" (remove)="clearOne($event)" (clearAll)="clear()" />
      @if (all.length === 0 && !filtered()) {
        <ww-empty-state [title]="s.templates.empty" [body]="s.templates.emptyBody"><a class="ww-btn ww-btn--primary" routerLink="/operator/templates/new">{{ s.templates.add }}</a></ww-empty-state>
      } @else if (all.length === 0) {
        <ww-empty-state [title]="s.templates.noResults" [body]="s.tenants.noResultsBody"><button type="button" class="ww-btn" (click)="clear()">{{ e.common.clear }}</button></ww-empty-state>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ s.templates.caption }}</caption>
          <thead><tr><th wwSort="name" [state]="sort" [label]="s.templates.name" (sorted)="pageNo.set(1)"></th><th wwSort="version" [state]="sort" [label]="s.templates.version" (sorted)="pageNo.set(1)"></th>
            <th wwSort="active" [state]="sort" [label]="s.templates.active" (sorted)="pageNo.set(1)"></th><th scope="col">{{ e.common.actions }}</th></tr></thead>
          <tbody>@for (t of pageRows(); track t.id) {
            <tr><td><a class="ww-rec" [routerLink]="['/operator/templates', t.id]">{{ t.name }}</a></td><td>{{ t.version }}</td>
              <td><ww-op-status [status]="t.active ? 'active' : 'deactivated'" [label]="t.active ? s.templates.activeYes : s.templates.activeNo" /></td>
              <td><a class="ww-btn ww-btn-sm" [routerLink]="['/operator/templates', t.id]">{{ s.templates.open }}</a>
                <button type="button" class="ww-btn ww-btn-sm" (click)="toggle(t)">{{ t.active ? s.templates.deactivate : s.templates.reactivate }}</button></td></tr>
          }</tbody>
        </table></div>
        <ww-list-foot [shown]="pageRows().length" [total]="all.length" [noun]="s.list.templates" [filtered]="filtered()" [showZone]="false"><ww-pager [total]="all.length" [(page)]="pageNo" /></ww-list-foot>
      }
    }
  `,
})
export class TemplateListPage implements OnInit {
  readonly e = en;
  readonly s = op;
  private readonly api = inject(Api);
  readonly rows = signal<TemplateRow[] | null>(null);
  readonly loading = signal(true);
  readonly error = signal<ApiError | null>(null);
  readonly pageNo = signal(1);
  readonly appliedF = signal({ search: '', active: '' });
  /** Templates load whole: the table sorts in the browser (rule 9.3), by name as in Run 1. */
  readonly sort = new SortState('name');
  readonly sorted = computed(() => this.sort.apply(this.rows() ?? [], {
    name: (t) => t.name, version: (t) => t.version, active: (t) => (t.active ? op.templates.activeYes : op.templates.activeNo),
  }));
  readonly pageRows = computed(() => slice(this.sorted(), this.pageNo()));
  /** Applied filters as chips with Clear all (rule 9.6); the console keeps no saved filters (Orchestrator fork F6). */
  readonly chips = computed<FilterChip[]>(() => {
    const a = this.appliedF();
    const out: FilterChip[] = [];
    if (a.search) out.push({ key: 'search', label: fmt(en.audit.filterChip, { name: en.common.search, value: a.search }) });
    if (a.active) out.push({ key: 'active', label: fmt(en.audit.filterChip, { name: op.templates.activeFilter, value: a.active === 'true' ? op.templates.activeYes : op.templates.activeNo }) });
    return out;
  });
  readonly filtered = computed(() => this.chips().length > 0);
  search = '';
  active = '';

  ngOnInit(): void {
    void this.load();
  }

  apply(): void {
    this.appliedF.set({ search: this.search.trim(), active: this.active });
    this.pageNo.set(1);
    void this.load();
  }

  clear(): void {
    this.search = '';
    this.active = '';
    this.apply();
  }

  clearOne(key: string): void {
    if (key === 'search') this.search = '';
    if (key === 'active') this.active = '';
    this.apply();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      this.rows.set(await this.api.get<TemplateRow[]>('/operator/templates', this.appliedF()));
    } catch (e) {
      this.rows.set(null);
      this.error.set(e as ApiError);
    } finally {
      this.loading.set(false);
    }
  }

  async toggle(t: TemplateRow): Promise<void> {
    try {
      await this.api.post(`/operator/templates/${t.id}/${t.active ? 'deactivate' : 'reactivate'}`);
      await this.load();
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }
}

/** Client check: each JSON field parses (the server validates keys and values against what is known). */
export function validateTemplate(d: { name: string; config: string; packs: string; roles: string; invitation: string }): Record<string, string> {
  const e: Record<string, string> = {};
  if (!d.name.trim()) e['name'] = op.templateForm.nameRequired;
  const json: [string, string][] = [['defaultConfig', d.config], ['defaultPackSwitches', d.packs], ['defaultRoles', d.roles], ['firstAdminInvitation', d.invitation]];
  for (const [field, text] of json) {
    if (!text.trim()) continue;
    try {
      JSON.parse(text);
    } catch {
      e[field] = op.templateForm.jsonInvalid;
    }
  }
  return e;
}

/** scr-plt-template-form (SCR-PLT-014): add and edit; saving an existing template records a new version. */
@Component({
  selector: 'ww-op-template-form',
  imports: [FormsModule, RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/operator/templates">{{ s.templates.title }}</a></li><li aria-current="page">{{ s.templateForm.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1>{{ s.templateForm.title }}</h1></div></div>
    @if (notFound()) {
      <div class="ww-empty"><h2>{{ e.common.notFound }}</h2><p>{{ s.templateForm.notFoundBody }}</p><div class="ww-actions" style="justify-content:center"><a class="ww-btn" routerLink="/operator/templates">{{ s.detail.back }}</a></div></div>
    } @else {
      @if (loading()) { <div class="ww-card" role="status"><div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading">{{ e.common.loading }}</div></div> }
      @if (locked()) { <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><div><h2>{{ s.accounts.readOnlyTitle }}</h2><p>{{ lockedText() }}</p></div></div> }
      @if (notice()) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ notice() }}</p></div> }
      @if (summary()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ summary() }}</h2></div></div> }
      <ww-state [error]="error()" [what]="s.templateForm.errorTitle" [retryable]="error()?.kind === 'conflict'" (retry)="load()" />
      <form data-ww-form="templates-save" class="ww-form ww-form--wide" (ngSubmit)="save()" novalidate>
        <div class="ww-grid2">
          <div class="ww-field" [class.is-invalid]="errors()['name']"><label for="tn">{{ s.templateForm.name }} <span class="ww-req">{{ e.common.required }}</span></label>
            <input class="ww-input" id="tn" name="tn" type="text" maxlength="120" [(ngModel)]="name" [disabled]="locked() || !!detail()" [attr.aria-invalid]="!!errors()['name']" aria-describedby="tn-e" />
            @if (errors()['name']) { <span class="ww-error" id="tn-e">{{ errors()['name'] }}</span> }</div>
          <div class="ww-field"><label for="tv">{{ s.templateForm.version }} <span class="ww-req">{{ e.common.optional }}</span></label>
            <input class="ww-input" id="tv" name="tv" type="text" [value]="versionText()" disabled /></div>
          @for (f of fields; track f.key) {
            <div class="ww-field" [class.is-invalid]="errors()[f.key]"><label [for]="f.key">{{ f.label }} <span class="ww-req">{{ e.common.optional }}</span></label>
              <textarea class="ww-textarea" [id]="f.key" [name]="f.key" rows="4" [disabled]="locked()" [ngModel]="values[f.key]" (ngModelChange)="values[f.key] = $event" [attr.aria-describedby]="f.key + '-h ' + f.key + '-e'"></textarea>
              <span class="ww-hint" [id]="f.key + '-h'">{{ f.hint }}</span>
              @if (errors()[f.key]) { <span class="ww-error" [id]="f.key + '-e'">{{ errors()[f.key] }}</span> }</div>
          }
        </div>
        <p class="ww-hint">{{ s.templateForm.keepsVersion }}</p>
        @if (busy()) { <div role="status" class="ww-card"><div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading">{{ savingText() }}</div></div> }
        @if (!locked()) {
          <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.templateForm.save }}</button><a class="ww-btn" routerLink="/operator/templates">{{ e.common.cancel }}</a></div>
        }
      </form>
    }
  `,
})
export class TemplateFormPage implements OnInit {
  readonly e = en;
  readonly s = op;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly dirty = inject(DirtyTracker);
  readonly fields = [
    { key: 'defaultConfig', label: op.templateForm.config, hint: op.templateForm.configHint },
    { key: 'defaultPackSwitches', label: op.templateForm.packs, hint: op.templateForm.packsHint },
    { key: 'defaultRoles', label: op.templateForm.roles, hint: op.templateForm.rolesHint },
    { key: 'firstAdminInvitation', label: op.templateForm.invitation, hint: op.templateForm.invitationHint },
  ];
  readonly detail = signal<TemplateDetail | null>(null);
  readonly loading = signal(false);
  readonly notFound = signal(false);
  readonly busy = signal(false);
  readonly errors = signal<Record<string, string>>({});
  readonly summary = signal<string | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly notice = signal<string | null>(null);
  readonly locked = computed(() => !!this.detail() && (!this.detail()!.active || !this.detail()!.isLatest));
  readonly lockedText = computed(() => (this.detail() && !this.detail()!.isLatest ? op.templateForm.olderBody : op.templateForm.lockedBody));
  readonly versionText = computed(() => (this.detail() ? fmt(op.templateForm.versionValue, { version: this.detail()!.version }) : op.templateForm.versionNew));
  readonly savingText = computed(() => (this.detail() ? fmt(op.templateForm.savingVersion, { version: this.detail()!.version + 1 }) : op.templateForm.saving));
  name = '';
  values: Record<string, string> = { defaultConfig: '{}', defaultPackSwitches: '{"core": "on"}', defaultRoles: '["Administrator"]', firstAdminInvitation: '' };

  private get id(): string | null {
    return this.route.snapshot.paramMap.get('id');
  }

  ngOnInit(): void {
    if (this.id) void this.load();
  }

  async load(): Promise<void> {
    const id = this.detail()?.id ?? this.id;
    if (!id) return;
    this.loading.set(true);
    this.error.set(null);
    try {
      const d = await this.api.get<TemplateDetail>(`/operator/templates/${id}`);
      this.detail.set(d);
      this.name = d.name;
      this.values = { defaultConfig: d.defaultConfig, defaultPackSwitches: d.defaultPackSwitches ?? '', defaultRoles: d.defaultRoles, firstAdminInvitation: d.firstAdminInvitation ?? '' };
    } catch (e) {
      if ((e as ApiError).kind === 'not-found') this.notFound.set(true);
      else this.error.set(e as ApiError);
    } finally {
      this.loading.set(false);
    }
  }

  async save(): Promise<void> {
    this.error.set(null);
    this.notice.set(null);
    const v = this.values;
    const errs = validateTemplate({ name: this.name, config: v['defaultConfig'], packs: v['defaultPackSwitches'], roles: v['defaultRoles'], invitation: v['firstAdminInvitation'] });
    this.errors.set(errs);
    this.summary.set(Object.keys(errs).length ? fmt(en.common.fixProblems, { count: Object.keys(errs).length }) : null);
    if (Object.keys(errs).length) return;
    this.busy.set(true);
    const blank = (s: string) => (s.trim() ? s : null);
    const body = {
      name: this.name.trim(), defaultConfig: blank(v['defaultConfig']), defaultPackSwitches: blank(v['defaultPackSwitches']), defaultRoles: blank(v['defaultRoles']),
      firstAdminInvitation: blank(v['firstAdminInvitation']), rowVersion: this.detail()?.rowVersion ?? null,
    };
    try {
      const saved = this.detail()
        ? await this.api.put<TemplateDetail>(`/operator/templates/${this.detail()!.id}`, body)
        : await this.api.post<TemplateDetail>('/operator/templates', body);
      this.detail.set(saved);
      // the save is confirmed by the "Template saved as version N." banner (asserted by the Run 1 E2E), so no second
      // announcement: only the unsaved state is cleared (rule 9.10)
      this.notice.set(fmt(op.templateForm.saved, { version: saved.version }));
      this.dirty.saved(); // review M2: only the form just used
    } catch (e) {
      const err = e as ApiError;
      if (err.kind === 'validation') {
        this.errors.set(err.fieldErrors());
        this.summary.set(fmt(en.common.fixProblems, { count: Object.keys(err.fieldErrors()).length || 1 }));
      } else {
        this.error.set(err);
      }
    } finally {
      this.busy.set(false);
    }
  }
}
