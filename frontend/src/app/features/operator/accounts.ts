import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { MatDialog } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { en, fmt } from '../../core/i18n';
import { op } from '../../core/strings/operator';
import { ConfirmDialog, StateBanner } from '../../shell/ui';
import { Saved } from '../../shell/feedback';
import { SortHeader, SortState } from '../../shell/table/sort';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { FilterChip, FilterChips } from '../../shell/table/filter-chips';
import { MainAction } from '../../shell/table/main-action';
import { Pager, slice } from '../records/common';
import { OperatorSession, OperatorStatus, utc } from './operator-core';

export interface OperatorRow {
  id: string;
  name: string;
  email: string;
  role: string;
  status: string;
  mfaEnrolled: boolean;
  passwordSet: boolean;
}

export interface OperatorDetail extends OperatorRow {
  bootstrap: boolean;
  rowVersion: number;
}

/** scr-plt-operator-list (SCR-PLT-011): a separate realm; deactivate and reactivate, never delete. */
@Component({
  selector: 'ww-op-account-list',
  imports: [FormsModule, RouterLink, StateBanner, Pager, OperatorStatus, MainAction, SortHeader, ListFoot, EmptyState, FilterChips],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/operator/tenants">{{ s.tenants.crumb }}</a></li><li aria-current="page">{{ s.accounts.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ s.accounts.title }}</h1><p class="ww-sub">{{ s.accounts.intro }} @if (!session.isAdmin()) { <span class="ww-chip ww-chip--neutral">{{ e.common.readOnly }}</span> }</p></div>
      <ww-main-action [label]="s.accounts.add" link="/operator/accounts/new" [disabledReason]="session.isAdmin() ? '' : s.accounts.why" />
    </div>
    @if (!session.isAdmin()) {
      <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><div><h2>{{ s.accounts.readOnlyTitle }}</h2><p>{{ s.accounts.readOnlyBody }}</p></div></div>
    }
    @if (notice()) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ notice() }}</p></div> }
    <ww-state [error]="error()" [what]="s.accounts.what" [whatData]="s.accounts.whatData" [unavailableTitle]="s.accounts.unavailableTitle" [unavailableBody]="s.tenants.unavailableBody" (retry)="load()" />
    @if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading">{{ e.common.loading }}</div></div>
    } @else if (rows(); as all) {
      <form class="ww-filters" role="search" [attr.aria-label]="s.accounts.filterLabel" (ngSubmit)="apply()">
        <div class="ww-field ww-search"><label for="q">{{ e.common.search }} <span class="ww-req">{{ e.common.optional }}</span></label><input class="ww-input" id="q" name="q" type="search" [(ngModel)]="search" /></div>
        <div class="ww-field"><label for="st">{{ s.accounts.status }}</label>
          <select class="ww-select" id="st" name="st" [(ngModel)]="status"><option value="">{{ e.common.any }}</option><option value="active">{{ s.status['active'] }}</option><option value="deactivated">{{ s.status['deactivated'] }}</option></select></div>
        <button class="ww-btn" type="submit">{{ e.common.apply }}</button>
      </form>
      <ww-filter-chips [chips]="chips()" (remove)="clearOne($event)" (clearAll)="clear()" />
      @if (all.length === 0 && !filtered()) {
        <ww-empty-state [title]="s.accounts.empty" [body]="s.accounts.emptyBody" />
      } @else if (all.length === 0) {
        <ww-empty-state [title]="s.accounts.noResults" [body]="s.tenants.noResultsBody"><button type="button" class="ww-btn" (click)="clear()">{{ e.common.clear }}</button></ww-empty-state>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ s.accounts.caption }}</caption>
          <thead><tr><th wwSort="name" [state]="sort" [label]="s.accounts.name" (sorted)="pageNo.set(1)"></th><th wwSort="email" [state]="sort" [label]="s.accounts.email" (sorted)="pageNo.set(1)"></th>
            <th wwSort="role" [state]="sort" [label]="s.accounts.role" (sorted)="pageNo.set(1)"></th><th wwSort="status" [state]="sort" [label]="s.accounts.status" (sorted)="pageNo.set(1)"></th>
            <th wwSort="factor" [state]="sort" [label]="s.accounts.factor" (sorted)="pageNo.set(1)"></th><th scope="col">{{ e.common.actions }}</th></tr></thead>
          <tbody>@for (o of pageRows(); track o.id) {
            <tr><td><a class="ww-rec" [routerLink]="['/operator/accounts', o.id]">{{ o.name }}</a></td><td>{{ o.email }}</td><td>{{ s.roles[o.role] ?? o.role }}</td>
              <td><ww-op-status [status]="o.status" /></td><td>{{ factor(o) }}</td>
              <td><a class="ww-btn ww-btn-sm" [routerLink]="['/operator/accounts', o.id]">{{ s.accounts.open }}</a>
                @if (session.isAdmin() && o.id !== session.me()?.id) {
                  <button type="button" class="ww-btn ww-btn-sm" (click)="toggle(o)">{{ o.status === 'active' ? s.accounts.deactivate : s.accounts.reactivate }}</button>
                }</td></tr>
          }</tbody>
        </table></div>
        <ww-list-foot [shown]="pageRows().length" [total]="all.length" [noun]="s.list.accounts" [filtered]="filtered()" [showZone]="false"><ww-pager [total]="all.length" [(page)]="pageNo" /></ww-list-foot>
        <p class="ww-hint">{{ s.accounts.hint }}</p>
      }
    }
  `,
})
export class OperatorListPage implements OnInit {
  readonly e = en;
  readonly s = op;
  readonly session = inject(OperatorSession);
  private readonly api = inject(Api);
  private readonly dialog = inject(MatDialog);
  readonly rows = signal<OperatorRow[] | null>(null);
  readonly loading = signal(true);
  readonly error = signal<ApiError | null>(null);
  readonly notice = signal<string | null>(null);
  readonly pageNo = signal(1);
  readonly appliedF = signal({ search: '', status: '' });
  /** Operators load whole: the table sorts in the browser (rule 9.3), by name as in Run 1. */
  readonly sort = new SortState('name');
  readonly sorted = computed(() => this.sort.apply(this.rows() ?? [], {
    name: (o) => o.name, email: (o) => o.email, role: (o) => op.roles[o.role] ?? o.role, status: (o) => op.status[o.status] ?? o.status, factor: (o) => this.factor(o),
  }));
  readonly pageRows = computed(() => slice(this.sorted(), this.pageNo()));
  /** Applied filters as chips with Clear all (rule 9.6); the console keeps no saved filters (Orchestrator fork F6). */
  readonly chips = computed<FilterChip[]>(() => {
    const a = this.appliedF();
    const out: FilterChip[] = [];
    if (a.search) out.push({ key: 'search', label: fmt(en.audit.filterChip, { name: en.common.search, value: a.search }) });
    if (a.status) out.push({ key: 'status', label: fmt(en.audit.filterChip, { name: op.accounts.status, value: op.status[a.status] ?? a.status }) });
    return out;
  });
  readonly filtered = computed(() => this.chips().length > 0);
  search = '';
  status = '';

  ngOnInit(): void {
    void this.load();
  }

  factor(o: OperatorRow): string {
    if (!o.passwordSet) return op.accounts.passwordPending;
    return o.mfaEnrolled ? op.accounts.enrolled : op.accounts.notEnrolled;
  }

  apply(): void {
    this.appliedF.set({ search: this.search.trim(), status: this.status });
    this.pageNo.set(1);
    void this.load();
  }

  clear(): void {
    this.search = '';
    this.status = '';
    this.apply();
  }

  clearOne(key: string): void {
    if (key === 'search') this.search = '';
    if (key === 'status') this.status = '';
    this.apply();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      this.rows.set(await this.api.get<OperatorRow[]>('/operator/accounts', this.appliedF()));
    } catch (e) {
      this.rows.set(null);
      this.error.set(e as ApiError);
    } finally {
      this.loading.set(false);
    }
  }

  async toggle(o: OperatorRow): Promise<void> {
    const deactivate = o.status === 'active';
    const a = op.accounts;
    const reason = await firstValueFrom(this.dialog.open(ConfirmDialog, {
      data: {
        title: fmt(deactivate ? a.deactivateTitle : a.reactivateTitle, { name: o.name }), body: fmt(deactivate ? a.deactivateBody : a.reactivateBody, { name: o.name }),
        confirmLabel: deactivate ? a.deactivate : a.reactivate, danger: deactivate, reasonLabel: en.common.reason, records: [`${o.name} (${o.email})`],
      },
    }).afterClosed());
    if (typeof reason !== 'string') return;
    try {
      await this.api.post(`/operator/accounts/${o.id}/${deactivate ? 'deactivate' : 'reactivate'}`, { reason });
      this.notice.set(fmt(deactivate ? a.deactivated : a.reactivated, { name: o.name }));
      await this.load();
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }
}

export function validateOperator(d: { name: string; email: string; role: string }): Record<string, string> {
  const e: Record<string, string> = {};
  if (!d.name.trim()) e['name'] = op.accountForm.nameRequired;
  if (!/^[^\s@]+@[^\s@]+$/.test(d.email.trim())) e['email'] = op.accountForm.emailInvalid;
  if (!d.role) e['role'] = op.accountForm.roleRequired;
  return e;
}

/** scr-plt-operator-form (SCR-PLT-012): add and edit; MFA reset by another console administrator. */
@Component({
  selector: 'ww-op-account-form',
  imports: [FormsModule, RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/operator/accounts">{{ s.accounts.title }}</a></li><li aria-current="page">{{ heading() }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1>{{ heading() }}</h1></div></div>
    @if (notFound()) {
      <div class="ww-empty"><h2>{{ e.common.notFound }}</h2><p>{{ s.accountForm.notFoundBody }}</p><div class="ww-actions" style="justify-content:center"><a class="ww-btn" routerLink="/operator/accounts">{{ s.detail.back }}</a></div></div>
    } @else if (created(); as c) {
      <section class="ww-card" aria-labelledby="setup-t"><h2 id="setup-t">{{ s.accountForm.setupTitle }}</h2><p>{{ setupBody() }}</p>
        <p><code data-testid="setup-link">{{ origin + c.setupPath }}</code></p></section>
      <div class="ww-formfoot"><a class="ww-btn ww-btn--primary" routerLink="/operator/accounts">{{ s.accounts.title }}</a></div>
    } @else {
      @if (loading()) { <div class="ww-card" role="status"><div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading">{{ e.common.loading }}</div></div> }
      @if (readOnly()) { <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><div><h2>{{ s.accounts.readOnlyTitle }}</h2><p>{{ s.accountForm.readOnlyBody }}</p></div></div> }
      @if (notice()) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ notice() }}</p></div> }
      @if (summary()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ summary() }}</h2></div></div> }
      @if (conflict()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.accountForm.conflictTitle }}</h2><p>{{ conflict() }}</p>
        <div class="ww-actions"><button type="button" class="ww-btn" (click)="load()">{{ e.common.reload }}</button></div></div></div> }
      <ww-state [error]="error()" [what]="s.accountForm.errorTitle" [retryable]="false" />
      <form data-ww-form="accounts-save" class="ww-form ww-form--wide" (ngSubmit)="save()" novalidate>
        <div class="ww-grid2">
          <div class="ww-field" [class.is-invalid]="errors()['name']"><label for="on">{{ s.accounts.name }} <span class="ww-req">{{ e.common.required }}</span></label>
            <input class="ww-input" id="on" name="on" type="text" maxlength="200" [(ngModel)]="name" [disabled]="readOnly()" [attr.aria-invalid]="!!errors()['name']" aria-describedby="on-e" />
            @if (errors()['name']) { <span class="ww-error" id="on-e">{{ errors()['name'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="errors()['email']"><label for="oe">{{ s.accounts.email }} <span class="ww-req">{{ e.common.required }}</span></label>
            <input class="ww-input" id="oe" name="oe" type="email" maxlength="320" [(ngModel)]="email" [disabled]="readOnly()" [attr.aria-invalid]="!!errors()['email']" aria-describedby="oe-e" />
            @if (errors()['email']) { <span class="ww-error" id="oe-e">{{ errors()['email'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="errors()['role']"><label for="or">{{ s.accounts.role }} <span class="ww-req">{{ e.common.required }}</span></label>
            <select class="ww-select" id="or" name="or" [(ngModel)]="role" [disabled]="readOnly()" aria-describedby="or-e">
              <option value="console_administrator">{{ s.roles['console_administrator'] }}</option><option value="support">{{ s.roles['support'] }}</option></select>
            @if (errors()['role']) { <span class="ww-error" id="or-e">{{ errors()['role'] }}</span> }</div>
        </div>
        <p class="ww-hint">{{ s.accountForm.mfaNote }}</p>
        @if (detail(); as d) {
          <p><button type="button" class="ww-btn" [disabled]="!session.isAdmin() || d.id === session.me()?.id || busy()" aria-describedby="reset-why" (click)="resetMfa(d)">{{ s.accountForm.resetMfa }}</button>
            <span class="ww-hint" id="reset-why">{{ s.accountForm.resetNote }}</span></p>
        }
        @if (busy()) { <div role="status" class="ww-card"><div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading">{{ s.accountForm.saving }}</div></div> }
        @if (!readOnly()) {
          <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.accountForm.save }}</button><a class="ww-btn" routerLink="/operator/accounts">{{ e.common.cancel }}</a></div>
        }
      </form>
    }
  `,
})
export class OperatorFormPage implements OnInit {
  readonly e = en;
  readonly s = op;
  readonly session = inject(OperatorSession);
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly dialog = inject(MatDialog);
  private readonly saved = inject(Saved);
  readonly origin = typeof location === 'undefined' ? '' : location.origin;
  readonly detail = signal<OperatorDetail | null>(null);
  readonly loading = signal(false);
  readonly notFound = signal(false);
  readonly busy = signal(false);
  readonly errors = signal<Record<string, string>>({});
  readonly summary = signal<string | null>(null);
  readonly conflict = signal<string | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly notice = signal<string | null>(null);
  readonly created = signal<{ id: string; setupPath: string; setupExpiresAt: string } | null>(null);
  readonly readOnly = computed(() => !this.session.isAdmin());
  readonly heading = computed(() => (this.detail() ? fmt(op.accountForm.editTitle, { name: this.detail()!.name }) : op.accountForm.addTitle));
  readonly createdTitle = computed(() => fmt(op.accountForm.createdTitle, { name: this.name }));
  readonly setupBody = computed(() => fmt(op.accountForm.setupBody, { name: this.name, time: utc(this.created()?.setupExpiresAt) }));
  name = '';
  email = '';
  role = 'support';

  private get id(): string | null {
    return this.route.snapshot.paramMap.get('id');
  }

  ngOnInit(): void {
    if (this.id) void this.load();
  }

  async load(): Promise<void> {
    if (!this.id) return;
    this.loading.set(true);
    this.conflict.set(null);
    try {
      const d = await this.api.get<OperatorDetail>(`/operator/accounts/${this.id}`);
      this.detail.set(d);
      this.name = d.name;
      this.email = d.email;
      this.role = d.role;
    } catch (e) {
      if ((e as ApiError).kind === 'not-found') this.notFound.set(true);
      else this.error.set(e as ApiError);
    } finally {
      this.loading.set(false);
    }
  }

  async save(): Promise<void> {
    this.conflict.set(null);
    this.error.set(null);
    const errs = validateOperator({ name: this.name, email: this.email, role: this.role });
    this.errors.set(errs);
    this.summary.set(Object.keys(errs).length ? fmt(en.common.fixProblems, { count: Object.keys(errs).length }) : null);
    if (Object.keys(errs).length) return;
    this.busy.set(true);
    try {
      const body = { name: this.name.trim(), email: this.email.trim(), role: this.role, rowVersion: this.detail()?.rowVersion ?? null };
      if (this.detail()) {
        this.detail.set(await this.api.put<OperatorDetail>(`/operator/accounts/${this.detail()!.id}`, body));
        this.saved.saved(op.accountForm.saved);
      } else {
        this.created.set(await this.api.post(`/operator/accounts`, body));
        this.saved.saved(this.createdTitle());
      }
    } catch (e) {
      const err = e as ApiError;
      if (err.kind === 'validation') {
        this.errors.set(err.fieldErrors());
        this.summary.set(fmt(en.common.fixProblems, { count: Object.keys(err.fieldErrors()).length || 1 }));
      } else if (err.kind === 'conflict') {
        this.conflict.set(err.problem?.detail ?? en.common.conflictBody);
      } else {
        this.error.set(err);
      }
    } finally {
      this.busy.set(false);
    }
  }

  async resetMfa(d: OperatorDetail): Promise<void> {
    const reason = await firstValueFrom(this.dialog.open(ConfirmDialog, {
      data: { title: fmt(op.accountForm.resetTitle, { name: d.name }), body: fmt(op.accountForm.resetBody, { name: d.name }), confirmLabel: op.accountForm.resetMfa, danger: true, reasonLabel: en.common.reason, records: [d.email] },
    }).afterClosed());
    if (typeof reason !== 'string') return;
    try {
      await this.api.post(`/operator/accounts/${d.id}/mfa-reset`, { reason });
      this.notice.set(op.accountForm.resetDone);
      await this.load();
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }

  /** After a create the list is the next step. */
  async back(): Promise<void> {
    await this.router.navigate(['/operator/accounts']);
  }
}
