import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { MatDialog } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { en, fmt } from '../../core/i18n';
import { ConfirmDialog, StateBanner } from '../../shell/ui';
import { adm } from '../../core/strings/admin';
import { SortHeader, SortState } from '../../shell/table/sort';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { FilterChip, FilterChips } from '../../shell/table/filter-chips';
import { SavedFilters } from '../../shell/table/saved-filters';
import { MainAction } from '../../shell/table/main-action';
import { StatusBadge } from '../../shell/table/status-badge';
import { Saved } from '../../shell/feedback';
import { RoleListItem, statusTone, statusWord } from './users';
import { saf } from '../../core/strings/safety'; // Run 12 R1e (SAF-24): the role templates link

/** scr-idn-role-list. */
@Component({
  selector: 'ww-role-list',
  imports: [FormsModule, RouterLink, StateBanner, StatusBadge, SortHeader, ListFoot, EmptyState, FilterChips, SavedFilters, MainAction],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ s.nav.admin }}</li><li>{{ s.roles.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ s.roles.title }}</h1><p class="ww-sub">{{ s.roles.intro }}</p></div>
      <ww-main-action [label]="s.roles.add" link="/admin/roles/new" [disabledReason]="session.can('roles.create') ? '' : a.rolesReadOnly" />
    </div>
    <!-- Run 12 R1e (SAF-24): the role templates of the packs on for the organization -->
    <p><a class="ww-rec" routerLink="/admin/access/role-templates">{{ templatesLabel }}</a></p>
    <form class="ww-filters" role="search" (ngSubmit)="0">
      <div class="ww-field ww-search"><label for="q">{{ s.common.search }} <span class="ww-req">{{ s.common.optional }}</span></label>
        <input id="q" name="q" class="ww-input" type="search" [ngModel]="search()" (ngModelChange)="search.set($event)" /></div>
      <div class="ww-field"><label for="t">{{ s.roles.type }} <span class="ww-req">{{ s.common.optional }}</span></label>
        <select id="t" name="t" class="ww-select" [ngModel]="type()" (ngModelChange)="type.set($event)">
          <option value="">{{ s.common.any }}</option><option value="baseline">{{ s.roles.baseline }}</option><option value="custom">{{ s.roles.custom }}</option></select></div>
      <ww-saved-filters listId="roles" [current]="filters()" (apply)="applySaved($event)" />
    </form>
    <ww-filter-chips [chips]="chips()" (remove)="removeChip($event)" (clearAll)="clear()" />
    <ww-state [error]="error()" [what]="s.roles.what" [whatData]="s.roles.whatData" (retry)="load()" />
    @if (actionError()) { <ww-state [error]="actionError()" what="change" [retryable]="false" /> }
    @if (loading()) {
      <div class="ww-loading" role="status">{{ s.common.loading }}</div>
    } @else if (!error()) {
      @if (roles().length === 0) {
        <ww-empty-state [title]="a.noRolesTitle" [body]="a.noRolesBody">
          @if (session.can('roles.create')) { <a class="ww-btn ww-btn--primary" routerLink="/admin/roles/new">{{ s.roles.add }}</a> }</ww-empty-state>
      } @else if (visible().length === 0) {
        <ww-empty-state [title]="a.noRolesMatch"><button type="button" class="ww-btn" (click)="clear()">{{ s.common.clear }}</button></ww-empty-state>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption>{{ s.roles.title }}</caption>
          <thead><tr><th wwSort="name" [state]="sort" [label]="s.roles.name"></th><th wwSort="type" [state]="sort" [label]="s.roles.type"></th><th wwSort="description" [state]="sort" [label]="s.roles.description"></th><th wwSort="assigned" [state]="sort" [label]="s.roles.assigned" class="ww-r"></th><th wwSort="status" [state]="sort" [label]="s.common.status"></th><th scope="col">{{ s.common.actions }}</th></tr></thead>
          <tbody>
            @for (r of sorted(); track r.id) {
              <tr>
                <td><a class="ww-rec" [routerLink]="['/admin/roles', r.id]">{{ r.name }}</a></td>
                <td>{{ r.baseline ? s.roles.baseline : s.roles.custom }}</td>
                <td>{{ r.description }}</td>
                <td class="ww-r">{{ r.assignedUsers }}</td>
                <td><ww-status-badge [label]="word(r.status)" [tone]="tone(r.status)" /></td>
                <td>
                  @if (r.baseline) { <span class="ww-btn-why">{{ s.roles.baselineNote }}</span> }
                  @else if (r.status === 'active' && session.can('roles.administer')) { <button type="button" class="ww-btn ww-btn-sm" (click)="retire(r)">{{ s.roles.retire }}</button> }
                </td>
              </tr>
            }
          </tbody>
        </table></div>
        <ww-list-foot [shown]="visible().length" [total]="roles().length" [noun]="a.nouns['roles']" [filtered]="chips().length > 0" [showZone]="false" />
      }
    }
  `,
})
export class RoleListPage implements OnInit {
  readonly s = en;
  readonly templatesLabel = saf.templates.title;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly dialog = inject(MatDialog);
  readonly roles = signal<RoleListItem[]>([]);
  readonly loading = signal(true);
  readonly error = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly search = signal('');
  readonly type = signal('');
  readonly visible = computed(() => this.roles().filter((r) =>
    (!this.search() || r.name.toLowerCase().includes(this.search().toLowerCase())) &&
    (!this.type() || (this.type() === 'baseline') === r.baseline)));
  readonly a = adm;
  readonly tone = statusTone;
  readonly word = statusWord;
  readonly sort = new SortState('name');
  readonly sorted = computed(() => this.sort.apply(this.visible(), {
    name: (r) => r.name, type: (r) => (r.baseline ? en.roles.baseline : en.roles.custom), description: (r) => r.description, assigned: (r) => r.assignedUsers, status: (r) => r.status,
  }));
  /** The filters apply as they are typed (Run 1 behaviour); chips and saved filters follow them. */
  readonly filters = computed<Record<string, string>>(() => ({ search: this.search(), type: this.type() }));
  readonly chips = computed<FilterChip[]>(() => {
    const c: FilterChip[] = [];
    if (this.search()) c.push({ key: 'search', label: fmt(adm.chip, { label: adm.search, value: this.search() }) });
    if (this.type()) c.push({ key: 'type', label: fmt(adm.chip, { label: adm.type, value: this.type() === 'baseline' ? en.roles.baseline : en.roles.custom }) });
    return c;
  });

  clear(): void {
    this.search.set('');
    this.type.set('');
  }

  applySaved(f: Record<string, string>): void {
    this.search.set(f['search'] ?? '');
    this.type.set(f['type'] ?? '');
  }

  removeChip(key: string): void {
    if (key === 'search') this.search.set('');
    if (key === 'type') this.type.set('');
  }

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      this.roles.set(await this.api.get<RoleListItem[]>('/roles'));
    } catch (e) {
      this.error.set(e as ApiError);
    } finally {
      this.loading.set(false);
    }
  }

  async retire(r: RoleListItem): Promise<void> {
    const reason = await firstValueFrom(this.dialog.open(ConfirmDialog, {
      data: { title: `${en.roles.retire}: ${r.name}`, body: 'Retired roles keep their assignment history and cannot be assigned again.', records: [r.name], confirmLabel: en.roles.retire, danger: true, reasonLabel: en.common.reason },
    }).afterClosed());
    if (typeof reason !== 'string') return;
    this.actionError.set(null);
    try {
      await this.api.post(`/roles/${r.id}/retire`, { reason });
      await this.load();
    } catch (e) {
      this.actionError.set(e as ApiError);
    }
  }
}

interface PermissionItem {
  key: string;
  area: string;
  action: string;
  description: string;
  sensitive: boolean;
}

interface RoleDetail {
  id: string;
  name: string;
  description: string | null;
  baseline: boolean;
  status: string;
  sessionTimeoutOverrideMinutes: number | null;
  rowVersion: number;
  permissions: string[];
}

/** scr-idn-role-form: add and edit share this form; the permission matrix is saved as a whole. */
@Component({
  selector: 'ww-role-form',
  imports: [FormsModule, RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ s.nav.admin }}</li><li><a routerLink="/admin/roles">{{ s.roles.title }}</a></li><li>{{ role()?.name ?? s.roles.add }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1>{{ role()?.name ?? s.roles.add }}</h1><p class="ww-sub">Sign and approve are separate from edit.</p></div></div>
    <ww-state [error]="error()" what="role" whatData="Role" (retry)="load()" />
    @if (role()?.status === 'retired') { <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><p>This role is retired and cannot be edited.</p></div> }
    @if (summary()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ summary() }}</p></div> }
    @if (ready()) {
      <form data-ww-form="roles-save" class="ww-form ww-form--wide" (ngSubmit)="save()" novalidate>
        <div class="ww-field" [class.is-invalid]="err()['name']">
          <label for="name">{{ s.roles.name }} <span class="ww-req">{{ s.common.required }}</span></label>
          <input id="name" name="name" class="ww-input" [(ngModel)]="name" [disabled]="locked()" />
          @if (err()['name']) { <span class="ww-error">{{ err()['name'] }}</span> }
        </div>
        <div class="ww-field">
          <label for="desc">{{ s.roles.description }} <span class="ww-req">{{ s.common.optional }}</span></label>
          <input id="desc" name="desc" class="ww-input" [(ngModel)]="description" [disabled]="locked()" />
        </div>
        <div class="ww-field">
          <label for="timeout">{{ s.roles.timeout }} <span class="ww-req">{{ s.common.optional }}</span></label>
          <input id="timeout" name="timeout" class="ww-input" type="number" min="1" [(ngModel)]="timeout" [disabled]="locked()" />
          <span class="ww-hint">{{ s.roles.timeoutHint }}</span>
        </div>
      </form>
      <div class="ww-tablewrap ww-matrix-wrap" [class.is-invalid]="err()['permissions']">
        <table class="ww-table ww-matrix">
          <caption>{{ s.roles.matrix }}</caption>
          <thead><tr><th scope="col">{{ s.roles.area }}</th>@for (a of actions; track a) { <th scope="col">{{ cap(a) }}</th> }</tr></thead>
          <tbody>
            @for (area of areas(); track area) {
              <tr><th scope="row">{{ areaLabel(area) }}</th>
                @for (a of actions; track a) {
                  <td><input type="checkbox" [attr.aria-label]="cap(a) + ' ' + areaLabel(area)" [checked]="selected().has(area + '.' + a)" [disabled]="locked()" (change)="flip(area + '.' + a)" /></td>
                }
              </tr>
            }
          </tbody>
        </table>
      </div>
      @if (err()['permissions']) { <span class="ww-error">{{ err()['permissions'] }}</span> }
      @if (role(); as r) { <p class="ww-muted">{{ version(r) }}</p> }
      <div class="ww-formfoot">
        @if (!locked()) { <button type="button" class="ww-btn ww-btn--primary" (click)="save()" [disabled]="busy()">{{ s.roles.saveRole }}</button> }
        <a class="ww-btn" routerLink="/admin/roles">{{ s.common.cancel }}</a>
      </div>
    } @else if (!error()) {
      <div class="ww-loading" role="status">{{ s.common.loading }}</div>
    }
  `,
})
export class RoleFormPage implements OnInit {
  readonly s = en;
  readonly actions = ['view', 'create', 'edit', 'approve', 'sign', 'close', 'export', 'administer'];
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly saved = inject(Saved);
  readonly session = inject(Session);
  readonly role = signal<RoleDetail | null>(null);
  readonly catalog = signal<PermissionItem[]>([]);
  readonly selected = signal(new Set<string>());
  readonly error = signal<ApiError | null>(null);
  readonly err = signal<Record<string, string>>({});
  readonly summary = signal<string | null>(null);
  readonly busy = signal(false);
  readonly ready = signal(false);
  readonly areas = computed(() => [...new Set(this.catalog().map((p) => p.area))]);
  readonly locked = computed(() => this.role()?.status === 'retired' || !this.session.can(this.role() ? 'roles.edit' : 'roles.create'));
  name = '';
  description = '';
  timeout: number | null = null;
  private id: string | null = null;

  cap = (a: string) => a.charAt(0).toUpperCase() + a.slice(1);
  areaLabel = (a: string) => this.cap(a.replace(/_/g, ' '));
  version = (r: RoleDetail) => fmt(en.common.version, { v: r.rowVersion });

  ngOnInit(): void {
    this.id = this.route.snapshot.paramMap.get('id');
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.catalog.set(await this.api.get<PermissionItem[]>('/permissions'));
      if (this.id) {
        const r = await this.api.get<RoleDetail>(`/roles/${this.id}`);
        this.role.set(r);
        this.name = r.name;
        this.description = r.description ?? '';
        this.timeout = r.sessionTimeoutOverrideMinutes;
        this.selected.set(new Set(r.permissions));
      }
      this.ready.set(true);
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }

  flip(key: string): void {
    const next = new Set(this.selected());
    if (next.has(key)) next.delete(key);
    else next.add(key);
    this.selected.set(next);
  }

  async save(): Promise<void> {
    const e: Record<string, string> = {};
    if (!this.name.trim()) e['name'] = en.roles.nameRequired;
    if (this.selected().size === 0) e['permissions'] = en.roles.permRequired;
    this.err.set(e);
    this.summary.set(Object.keys(e).length ? fmt(en.common.fixProblems, { count: Object.keys(e).length }) : null);
    if (Object.keys(e).length) return;
    this.busy.set(true);
    const body = { name: this.name.trim(), description: this.description.trim() || null, sessionTimeoutOverrideMinutes: this.timeout || null, permissions: [...this.selected()], rowVersion: this.role()?.rowVersion ?? null };
    try {
      if (this.id) await this.api.put(`/roles/${this.id}`, body);
      else await this.api.post('/roles', body);
      this.saved.saved(fmt(adm.roleSaved, { name: body.name }));
      await this.router.navigateByUrl('/admin/roles');
    } catch (x) {
      const ex = x as ApiError;
      if (ex.kind === 'validation') {
        this.err.set(ex.fieldErrors());
        this.summary.set(fmt(en.common.fixProblems, { count: Object.keys(ex.fieldErrors()).length }));
      } else this.error.set(ex);
    } finally {
      this.busy.set(false);
    }
  }
}
