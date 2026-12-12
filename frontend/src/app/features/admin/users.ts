import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { DatePipe } from '@angular/common';
import { Tone } from '../../shell/table/status-badge';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { MatDialog } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError, Page } from '../../core/api';
import { Session } from '../../core/session';
import { en, fmt } from '../../core/i18n';
import { ConfirmDialog, ConfirmData, StateBanner } from '../../shell/ui';
import { adm } from '../../core/strings/admin';
import { SortHeader, SortState } from '../../shell/table/sort';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { FilterChip, FilterChips } from '../../shell/table/filter-chips';
import { SavedFilters } from '../../shell/table/saved-filters';
import { MainAction } from '../../shell/table/main-action';
import { StatusBadge } from '../../shell/table/status-badge';
import { ExactPipe, FriendlyPipe } from '../../shell/when';
import { Saved } from '../../shell/feedback';
import { BadgeAdminSection } from '../labels/badge-admin'; // R5b badge and PIN
import { UserIpRangesSection, UserQualificationsSection } from '../identity/user-sections'; // R6c qualifications, address ranges
import { rr2 } from '../../core/strings/regulated-records-r2'; // Run 15 R2 (C5, REC-20)
import { IdentityAttestation, attestationOf, codeOf, detailOf, refusalText } from '../regulated-records/rr-models';
import { GrantWarning, grantWarningText, grantWarnings } from '../regulated-records/rr-models-r4'; // Run 15 R4 (REC-47, D4)
import { rr4 } from '../../core/strings/regulated-records-r4';

export interface UserListItem {
  id: string;
  fullName: string;
  email: string;
  employeeNumber: string | null;
  status: string;
  roles: string[];
  lastSignInAt: string | null;
}

export interface RoleListItem {
  id: string;
  name: string;
  description: string | null;
  baseline: boolean;
  status: string;
  permissionCount: number;
  assignedUsers: number;
}

/** The badge tone of a user or role status (rule 9.3: icon plus word; the Run 1 chip colours). */
export function statusTone(status: string): Tone {
  return (({ active: 'success', invited: 'info', deactivated: 'neutral', retired: 'neutral', suspended: 'warning' }) as Record<string, Tone>)[status] ?? 'neutral';
}

/** The word of a user or role status (the Run 1 chip label: the status capitalised). */
export function statusWord(status: string): string {
  return status.charAt(0).toUpperCase() + status.slice(1);
}

/** scr-idn-user-list: server-side paging (standard 3), search and status filter, specific empty and no-results states. */
@Component({
  selector: 'ww-user-list',
  imports: [FormsModule, RouterLink, StateBanner, StatusBadge, SortHeader, ListFoot, EmptyState, FilterChips, SavedFilters, MainAction, FriendlyPipe, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ s.nav.admin }}</li><li>{{ s.users.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ s.users.title }}</h1><p class="ww-sub">{{ s.users.intro }}</p></div>
      <div class="ww-actions">
        <!-- Run 7 R3 (ONB-R7-1): the users import, beside the unchanged main action -->
        @if (session.can('users.create') && session.can('imports.create')) {
          <a class="ww-btn" routerLink="/imports/new" [queryParams]="{ kind: 'users' }">{{ a.importPeople }}</a>
        }
        <ww-main-action [label]="s.users.invite" link="/admin/users/new" [disabledReason]="session.can('users.create') ? '' : a.usersReadOnly" />
      </div>
    </div>
    @if (!session.can('users.edit')) { <p><span class="ww-chip ww-chip--neutral">{{ s.common.readOnly }}</span></p> }
    <form class="ww-filters" (ngSubmit)="apply()" role="search">
      <div class="ww-field ww-search"><label for="q">{{ s.common.search }} <span class="ww-req">{{ s.common.optional }}</span></label>
        <input id="q" name="q" class="ww-input" type="search" [(ngModel)]="search" /></div>
      <div class="ww-field"><label for="st">{{ s.common.status }} <span class="ww-req">{{ s.common.optional }}</span></label>
        <select id="st" name="st" class="ww-select" [(ngModel)]="status">
          <option value="">{{ s.common.any }}</option><option value="invited">{{ s.users.statusInvited }}</option>
          <option value="active">{{ s.users.statusActive }}</option><option value="deactivated">{{ s.users.statusDeactivated }}</option>
        </select></div>
      <button type="submit" class="ww-btn">{{ s.common.apply }}</button>
      <ww-saved-filters listId="users" [current]="applied()" (apply)="applySaved($event)" />
    </form>
    <ww-filter-chips [chips]="chips()" (remove)="removeChip($event)" (clearAll)="clear()" />
    <ww-state [error]="error()" [what]="s.users.what" [whatData]="s.users.whatData" (retry)="load()" />
    @if (loading()) {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ s.common.loading }}</div>
    } @else if (page(); as p) {
      @if (p.total === 0 && !filtered()) {
        <ww-empty-state [title]="s.users.empty" [body]="s.users.emptyBody">
          @if (session.can('users.create')) { <a class="ww-btn ww-btn--primary" routerLink="/admin/users/new">{{ s.users.invite }}</a> }</ww-empty-state>
      } @else if (p.total === 0) {
        <ww-empty-state [title]="s.users.noResults" [body]="s.users.noResultsBody">
          <button type="button" class="ww-btn" (click)="clear()">{{ s.common.clear }}</button></ww-empty-state>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll">
          <table class="ww-table">
            <caption>{{ s.users.title }}</caption>
            <thead><tr><th wwSort="name" [state]="sort" [label]="s.users.name" (sorted)="reload()"></th><th wwSort="email" [state]="sort" [label]="s.users.email" (sorted)="reload()"></th><th wwSort="status" [state]="sort" [label]="s.common.status" (sorted)="reload()"></th><th scope="col">{{ s.users.roles }}</th><th scope="col">{{ s.account.lastActivity }}</th></tr></thead>
            <tbody>
              @for (u of p.items; track u.id) {
                <tr>
                  <td><a class="ww-rec" [routerLink]="['/admin/users', u.id]">{{ u.fullName }}</a></td>
                  <td>{{ u.email }}</td>
                  <td><ww-status-badge [label]="word(u.status)" [tone]="tone(u.status)" /></td>
                  <td>{{ u.roles.join(', ') }}</td>
                  <td>@if (u.lastSignInAt) { <time [attr.datetime]="u.lastSignInAt" [title]="u.lastSignInAt | exact">{{ u.lastSignInAt | friendly }}</time> }</td>
                </tr>
              }
            </tbody>
          </table>
        </div>
        <ww-list-foot [shown]="p.items.length" [total]="p.total" [noun]="a.nouns['users']" [filtered]="filtered()">
          <div class="ww-paginator">
            <span>{{ range() }}</span>
            <button type="button" class="ww-btn ww-btn-sm" [disabled]="pageNo() <= 1" (click)="go(-1)">{{ s.common.previous }}</button>
            <button type="button" class="ww-btn ww-btn-sm" [disabled]="pageNo() * size >= p.total" (click)="go(1)">{{ s.common.next }}</button>
          </div>
        </ww-list-foot>
      }
    }
  `,
})
export class UserListPage implements OnInit {
  readonly s = en;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  readonly page = signal<Page<UserListItem> | null>(null);
  readonly loading = signal(true);
  readonly error = signal<ApiError | null>(null);
  readonly pageNo = signal(1);
  readonly filtered = signal(false);
  readonly size = 25;
  readonly a = adm;
  readonly tone = statusTone;
  readonly word = statusWord;
  readonly sort = new SortState('name');
  readonly applied = signal<Record<string, string>>({ search: '', status: '' });
  readonly chips = computed<FilterChip[]>(() => {
    const a = this.applied();
    const c: FilterChip[] = [];
    if (a['search']) c.push({ key: 'search', label: fmt(adm.chip, { label: adm.search, value: a['search'] }) });
    if (a['status']) c.push({ key: 'status', label: fmt(adm.chip, { label: adm.status, value: statusWord(a['status']) }) });
    return c;
  });
  search = '';
  status = '';

  readonly range = computed(() => {
    const p = this.page();
    if (!p) return '';
    const from = (this.pageNo() - 1) * this.size + 1;
    return fmt(en.common.of, { from, to: Math.min(from + p.items.length - 1, p.total), total: p.total });
  });

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      const a = this.applied();
      this.page.set(await this.api.get<Page<UserListItem>>('/users', { page: this.pageNo(), pageSize: this.size, search: a['search'], status: a['status'], ...this.sort.query() }));
    } catch (e) {
      this.error.set(e as ApiError);
      this.page.set(null);
    } finally {
      this.loading.set(false);
    }
  }

  apply(): void {
    this.filtered.set(!!(this.search || this.status));
    this.applied.set({ search: this.search, status: this.status });
    this.pageNo.set(1);
    void this.load();
  }

  clear(): void {
    this.search = '';
    this.status = '';
    this.apply();
  }

  /** A new sort starts again at page 1; the order is the server's, so it survives paging (rule 9.3). */
  reload(): void {
    this.pageNo.set(1);
    void this.load();
  }

  applySaved(f: Record<string, string>): void {
    this.search = f['search'] ?? '';
    this.status = f['status'] ?? '';
    this.apply();
  }

  removeChip(key: string): void {
    if (key === 'search') this.search = '';
    if (key === 'status') this.status = '';
    this.apply();
  }

  go(delta: number): void {
    this.pageNo.update((n) => n + delta);
    void this.load();
  }
}

/** scr-idn-user-add: creates an invitation; shows the one-time link until email delivery exists (R3). */
@Component({
  selector: 'ww-user-add',
  imports: [FormsModule, RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ s.nav.admin }}</li><li><a routerLink="/admin/users">{{ s.users.title }}</a></li><li>{{ s.userAdd.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1>{{ s.userAdd.title }}</h1><p class="ww-sub">{{ s.userAdd.intro }}</p></div></div>
    @if (result(); as r) {
      <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span>
        <div><h2>{{ sentTitle() }}</h2><p>{{ s.userAdd.link }}</p><p><code data-testid="invite-link">{{ origin }}{{ r.acceptPath }}</code></p>
          <div class="ww-actions"><a class="ww-btn" [routerLink]="['/admin/users', r.userId]">{{ s.users.open }}</a></div></div></div>
      @if (inviteWarns().length) {
        <!-- Run 16 R5 (FX16-43): the invitation answer's training warning for the attached role; the invitation is sent all the same -->
        <div class="ww-banner ww-banner--warning" role="status" data-testid="invite-grant-warnings"><span class="ww-banner-ico" aria-hidden="true">!</span>
          <div><h3>{{ r4g.title }}</h3><p>{{ r4g.inviteIntro }}</p>
            <ul>@for (w of inviteWarns(); track $index) { <li [attr.data-code]="w.code">{{ warnText(w) }}</li> }</ul>
            <p class="ww-hint">{{ r4g.hint }}</p></div></div>
      }
    } @else {
      @if (summary()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ summary() }}</p></div> }
      <ww-state [error]="otherError()" what="invitation" [retryable]="false" />
      <form data-ww-form="users-send" class="ww-form" (ngSubmit)="send()" novalidate>
        <div class="ww-field" [class.is-invalid]="err()['email']">
          <label for="email">{{ s.users.email }} <span class="ww-req">{{ s.common.required }}</span></label>
          <input id="email" name="email" class="ww-input" type="email" [(ngModel)]="email" />
          <span class="ww-hint">Must not belong to an active user in this organization.</span>
          @if (err()['email']) { <span class="ww-error">{{ err()['email'] }}</span> }
        </div>
        <div class="ww-field" [class.is-invalid]="err()['fullName']">
          <label for="name">{{ s.userAdd.fullName }} <span class="ww-req">{{ s.common.required }}</span></label>
          <input id="name" name="name" class="ww-input" [(ngModel)]="fullName" />
          @if (err()['fullName']) { <span class="ww-error">{{ err()['fullName'] }}</span> }
        </div>
        <div class="ww-field" [class.is-invalid]="err()['roleId']">
          <label for="role">{{ s.userAdd.role }} <span class="ww-req">{{ s.common.required }}</span></label>
          <select id="role" name="role" class="ww-select" [(ngModel)]="roleId">
            @for (r of roles(); track r.id) { <option [value]="r.id">{{ r.name }}</option> }
          </select>
          @if (err()['roleId']) { <span class="ww-error">{{ err()['roleId'] }}</span> }
        </div>
        <fieldset class="ww-fieldset" [class.is-invalid]="err()['siteIds']">
          <legend>{{ s.userAdd.scope }} <span class="ww-req">{{ s.common.required }}</span></legend>
          <label class="ww-check"><input type="checkbox" name="all" [(ngModel)]="allSites" /> {{ s.userAdd.allSites }}</label>
          @if (!allSites) {
            @for (site of session.me()?.sites ?? []; track site.id) {
              <label class="ww-check"><input type="checkbox" [name]="'site-' + site.id" [ngModel]="picked.has(site.id)" (ngModelChange)="toggle(site.id, $event)" /> {{ site.name }} ({{ site.shortCode }})</label>
            }
          }
          @if (err()['siteIds']) { <span class="ww-error">{{ err()['siteIds'] }}</span> }
        </fieldset>
        <label class="ww-check"><input type="checkbox" name="op" [(ngModel)]="operator" /> {{ s.userAdd.operator }}</label>
        <p class="ww-hint">{{ s.userAdd.ttl }} {{ s.userAdd.self }}</p>
        <div class="ww-formfoot">
          <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? 'Sending...' : s.userAdd.send }}</button>
          <a class="ww-btn" routerLink="/admin/users">{{ s.common.cancel }}</a>
        </div>
      </form>
    }
  `,
})
export class UserAddPage implements OnInit {
  readonly s = en;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly saved = inject(Saved);
  readonly origin = location.origin;
  readonly roles = signal<RoleListItem[]>([]);
  readonly err = signal<Record<string, string>>({});
  readonly summary = signal<string | null>(null);
  readonly otherError = signal<ApiError | null>(null);
  readonly busy = signal(false);
  readonly result = signal<{ userId: string; acceptPath: string; warnings?: unknown } | null>(null);
  // Run 16 R5 (FX16-43): the advisory training warning of the invitation's role (absent or empty: no box)
  readonly inviteWarns = computed(() => grantWarnings(this.result()));
  readonly r4g = rr4.grant;
  warnText = grantWarningText;
  email = '';
  fullName = '';
  roleId = '';
  allSites = true;
  operator = false;
  readonly picked = new Set<string>();

  sentTitle = () => fmt(en.userAdd.sent, { email: this.email });

  async ngOnInit(): Promise<void> {
    const roles = (await this.api.get<RoleListItem[]>('/roles', { status: 'active' }));
    this.roles.set(roles);
    this.roleId = roles.find((r) => r.name === 'Technician')?.id ?? roles[0]?.id ?? '';
  }

  toggle(id: string, on: boolean): void {
    if (on) this.picked.add(id);
    else this.picked.delete(id);
  }

  async send(): Promise<void> {
    const e: Record<string, string> = {};
    if (!/^[^@\s]+@[^@\s]+\.[^@\s]+$/.test(this.email.trim())) e['email'] = en.userAdd.emailInvalid;
    if (!this.fullName.trim()) e['fullName'] = en.userAdd.nameRequired;
    if (!this.allSites && this.picked.size === 0) e['siteIds'] = en.userAdd.scopeRequired;
    this.err.set(e);
    this.summary.set(Object.keys(e).length ? fmt(en.common.fixProblems, { count: Object.keys(e).length }) : null);
    if (Object.keys(e).length) return;
    this.busy.set(true);
    this.otherError.set(null);
    try {
      this.result.set(await this.api.post('/users', {
        fullName: this.fullName.trim(), email: this.email.trim(), roleId: this.roleId, allSites: this.allSites,
        siteIds: this.allSites ? [] : [...this.picked], reason: 'Invited', isOperatorDriver: this.operator,
      }));
      this.saved.saved(fmt(adm.invitationSaved, { email: this.email.trim() }));
    } catch (x) {
      const ex = x as ApiError;
      if (ex.kind === 'validation') {
        this.err.set(ex.fieldErrors());
        this.summary.set(fmt(en.common.fixProblems, { count: Object.keys(ex.fieldErrors()).length }));
      } else this.otherError.set(ex);
    } finally {
      this.busy.set(false);
    }
  }
}

interface RoleAssignmentView {
  id: string;
  roleId: string;
  roleName: string;
  allSites: boolean;
  siteIds: string[];
  effectiveFrom: string;
  effectiveTo: string | null;
  grantReason: string;
}

interface UserDetail {
  id: string;
  fullName: string;
  email: string;
  employeeNumber: string | null;
  status: string;
  primarySiteId: string | null;
  timeZone: string | null;
  isOperatorDriver: boolean;
  deactivatedAt: string | null;
  deactivationReason: string | null;
  mfaEnrolled: boolean;
  rowVersion: number;
  assignments: RoleAssignmentView[];
  activeSessions: number;
  /** Run 15 R2 (C5, REC-25): the latest identity check of the person (null when none). */
  identityAttestation?: unknown;
}

/** scr-idn-user-detail: profile edit with row version, role assignments, MFA reset, deactivate (never delete). */
@Component({
  selector: 'ww-user-detail',
  imports: [FormsModule, RouterLink, StateBanner, StatusBadge, DatePipe, BadgeAdminSection, UserQualificationsSection, UserIpRangesSection],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ s.nav.admin }}</li><li><a routerLink="/admin/users">{{ s.users.title }}</a></li><li>{{ user()?.fullName }}</li></ol></nav>
    <ww-state [error]="error()" what="user" whatData="User" (retry)="load()" />
    @if (user(); as u) {
      <div class="ww-pagehead">
        <div><h1>{{ u.fullName }}</h1><p class="ww-sub"><ww-status-badge [label]="word(u.status)" [tone]="tone(u.status)" /></p></div>
        <div class="ww-actions">
          @if (session.can('records.export')) { <a class="ww-btn" routerLink="/records/exports/new" [queryParams]="{ entityType: 'app_user', entityId: u.id }">{{ s.userExport.link }}</a> }
          @if (u.status === 'invited' && session.can('users.administer')) {
            <button type="button" class="ww-btn" (click)="withdrawInvitation(u)">{{ s.userDetail.withdrawInvitation }}</button>
          }
          @if (u.status !== 'deactivated' && session.can('users.administer')) {
            <button type="button" class="ww-btn ww-btn--danger" (click)="deactivate(u)">{{ s.userDetail.deactivate }}</button>
          }
        </div>
      </div>
      @if (u.status === 'deactivated') {
        <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span>
          <p>{{ deactivatedText(u) }}</p></div>
      }
      <ww-state [error]="actionError()" what="change" [retryable]="false" />
      <section class="ww-card">
        <h2>{{ s.userDetail.profile }}</h2>
        <form class="ww-form" (ngSubmit)="saveProfile(u)" novalidate data-ww-form="user-profile">
          <div class="ww-field" [class.is-invalid]="fieldErr()['fullName']">
            <label for="fn">{{ s.userAdd.fullName }} <span class="ww-req">{{ s.common.required }}</span></label>
            <input id="fn" name="fn" class="ww-input" [(ngModel)]="fullName" [disabled]="!canEdit(u)" />
            @if (fieldErr()['fullName']) { <span class="ww-error">{{ fieldErr()['fullName'] }}</span> }
          </div>
          <div class="ww-field"><label for="em">{{ s.users.email }}</label><input id="em" class="ww-input" [value]="u.email" readonly /></div>
          <div class="ww-field"><label for="emp">{{ s.users.employee }} <span class="ww-req">{{ s.common.optional }}</span></label>
            <input id="emp" name="emp" class="ww-input" [(ngModel)]="employee" [disabled]="!canEdit(u)" /></div>
          <p class="ww-muted">{{ versionText(u) }}</p>
          @if (canEdit(u)) { <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary">{{ s.userDetail.saveProfile }}</button></div> }
        </form>
      </section>
      <section class="ww-card">
        <h2>{{ s.userDetail.rolesTitle }}</h2>
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption>Role assignments</caption>
          <thead><tr><th scope="col">Role</th><th scope="col">{{ s.userDetail.sites }}</th><th scope="col">{{ s.userDetail.from }}</th><th scope="col">{{ s.common.reason }}</th><th scope="col">{{ s.common.actions }}</th></tr></thead>
          <tbody>
            @for (a of u.assignments; track a.id) {
              <tr><td>{{ a.roleName }}</td><td>{{ siteNames(a) }}</td><td>{{ a.effectiveFrom | date: 'yyyy-MM-dd' }}</td><td>{{ a.grantReason }}</td>
                <td>@if (session.can('users.administer') && u.status !== 'deactivated') { <button type="button" class="ww-btn ww-btn-sm" (click)="endAssignment(u, a)">{{ s.userDetail.endAssignment }}</button> }</td></tr>
            }
          </tbody>
        </table></div>
        <p class="ww-hint">{{ s.userDetail.assignmentsNote }}</p>
        <form class="ww-inline-form" (ngSubmit)="showAccess(u)" data-ww-nodirty>
          <div class="ww-field"><label for="asof">{{ s.userDetail.asOf }} <span class="ww-req">{{ s.common.optional }}</span></label>
            <input id="asof" name="asof" class="ww-input" type="date" [(ngModel)]="asOf" /><span class="ww-hint">{{ s.userDetail.asOfHint }}</span></div>
          <button type="submit" class="ww-btn">{{ s.userDetail.showAccess }}</button>
        </form>
        @if (access(); as a) {
          <p data-testid="effective-access">{{ a.permissions.length ? accessOnText(a.asOf) + ' ' + a.permissions.join(', ') : accessNoneText(a.asOf) }}</p>
        }
        @if (session.can('users.administer') && u.status !== 'deactivated') {
          <form class="ww-inline-form" (ngSubmit)="assign(u)" data-ww-form="user-assign">
            <div class="ww-field"><label for="ar">Role</label>
              <select id="ar" name="ar" class="ww-select" [(ngModel)]="assignRole">@for (r of roles(); track r.id) { <option [value]="r.id">{{ r.name }}</option> }</select></div>
            <div class="ww-field"><label for="areason">{{ s.common.reason }} <span class="ww-req">{{ s.common.required }}</span></label>
              <input id="areason" name="areason" class="ww-input" [(ngModel)]="assignReason" /></div>
            <button type="submit" class="ww-btn">{{ s.userDetail.assign }}</button>
          </form>
        }
        @if (grantWarns().length) {
          <!-- Run 15 R4 (REC-47, D4): the grant answer's warnings (training missing or not current); the role is assigned all the same -->
          <div class="ww-banner ww-banner--warning" role="status" data-testid="grant-warnings"><span class="ww-banner-ico" aria-hidden="true">!</span>
            <div><h3>{{ r4g.title }}</h3><p>{{ r4g.intro }}</p>
              <ul>@for (w of grantWarns(); track $index) { <li [attr.data-code]="w.code">{{ warnText(w) }}</li> }</ul>
              <p class="ww-hint">{{ r4g.hint }}</p></div></div>
        }
      </section>
      <section class="ww-card">
        <h2>{{ s.userDetail.mfaTitle }}</h2>
        <p><ww-status-badge [label]="u.mfaEnrolled ? s.userDetail.mfaEnrolled : s.userDetail.mfaNone" [tone]="u.mfaEnrolled ? 'success' : 'neutral'" />
          {{ s.userDetail.sessionsTitle }}: {{ u.activeSessions }}</p>
        @if (u.mfaEnrolled && session.can('users.administer') && u.id !== session.me()?.user?.id) {
          <button type="button" class="ww-btn" (click)="resetMfa(u)">{{ s.userDetail.resetMfa }}</button>
        }
        <p class="ww-hint">{{ s.userDetail.resetMfaNote }}</p>
        <!-- Run 15 R2 (REC-20): a person who holds a signing right is reset through a credential request a second administrator approves -->
        @if (credentialNeeded(); as m) {
          <div class="ww-banner ww-banner--warning" role="alert" data-testid="credential-request-needed"><span class="ww-banner-ico" aria-hidden="true">!</span>
            <p>{{ m }} <a routerLink="/regulated-records/credential-requests" [queryParams]="{ targetUserId: u.id, kind: 'second_factor_reset' }">{{ r2.requests.create }}</a></p></div>
        }
        @if (mfaNotice(); as m) { <p class="ww-hint" role="status">{{ m }}</p> }
      </section>
      <!-- Run 15 R2 (C5, REC-25): the identity check recorded for the person -->
      <section class="ww-card" data-testid="identity-attestation" aria-labelledby="ua-h">
        <h2 id="ua-h">{{ r2.user.attestation }}</h2>
        @if (attestation(); as a) {
          <dl class="ww-kv">
            <dt>{{ r2.user.method }}</dt><dd>{{ a.methodLabel ?? a.methodCode ?? r2.settings.dash }}</dd>
            <dt>{{ r2.user.verifiedOn }}</dt><dd>{{ a.verifiedOn ? a.verifiedOn.slice(0, 10) : r2.settings.dash }}</dd>
            <dt>{{ r2.user.verifiedBy }}</dt><dd>{{ a.verifiedByName ?? r2.settings.dash }}</dd>
            <dt>{{ r2.user.status }}</dt><dd>{{ attestationStatus(a) }}</dd>
          </dl>
        } @else { <p class="ww-muted">{{ r2.user.noAttestation }}</p> }
      </section>
      <!-- R5b badge start -->
      @if (u.isOperatorDriver) { <ww-badge-admin [userId]="u.id" [userName]="u.fullName" /> }
      <!-- R5b badge end -->
      <!-- R6c qualifications start -->
      @if (session.can('qualifications.view')) { <ww-user-qualifications [userId]="u.id" [userName]="u.fullName" [locked]="u.status === 'deactivated'" /> }
      <!-- R6c qualifications end -->
      <!-- R6c ip ranges start -->
      @if (session.can('users.view')) { <ww-user-ip-ranges [userId]="u.id" [locked]="u.status === 'deactivated'" /> }
      <!-- R6c ip ranges end -->
    } @else if (!error()) {
      <div class="ww-loading" role="status">{{ s.common.loading }}</div>
    }
  `,
})
export class UserDetailPage implements OnInit {
  readonly s = en;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly dialog = inject(MatDialog);
  private readonly saved = inject(Saved);
  readonly tone = statusTone;
  readonly word = statusWord;
  readonly user = signal<UserDetail | null>(null);
  readonly roles = signal<RoleListItem[]>([]);
  readonly error = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly fieldErr = signal<Record<string, string>>({});
  readonly r2 = rr2;
  /** Run 15 R2 (C5): the identity check of the loaded person. */
  readonly attestation = computed<IdentityAttestation | null>(() => attestationOf(this.user()));
  /** Run 15 R2 (REC-20): the server's 409 credential_request_required message of the MFA reset (with the link to the request screen). */
  readonly credentialNeeded = signal<string | null>(null);
  readonly mfaNotice = signal<string | null>(null);
  /** Run 15 R4 (REC-47, D4): the warnings of the last role grant (cleared by the next one). */
  readonly grantWarns = signal<GrantWarning[]>([]);
  readonly r4g = rr4.grant;
  warnText = grantWarningText;
  attestationStatus = (a: IdentityAttestation) => (a.status ? (rr2.user.attestationStatuses[a.status] ?? a.status) : rr2.settings.dash);
  fullName = '';
  employee = '';
  assignRole = '';
  assignReason = '';
  private id = '';

  async ngOnInit(): Promise<void> {
    this.id = this.route.snapshot.paramMap.get('id') ?? '';
    await this.load();
    if (this.session.can('roles.view')) {
      const roles = await this.api.get<RoleListItem[]>('/roles', { status: 'active' });
      this.roles.set(roles);
      this.assignRole = roles[0]?.id ?? '';
    }
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const u = await this.api.get<UserDetail>(`/users/${this.id}`);
      this.user.set(u);
      this.fullName = u.fullName;
      this.employee = u.employeeNumber ?? '';
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }

  canEdit = (u: UserDetail) => u.status !== 'deactivated' && this.session.can('users.edit');
  versionText = (u: UserDetail) => fmt(en.common.version, { v: u.rowVersion });
  deactivatedText = (u: UserDetail) => fmt(en.userDetail.deactivated, { date: (u.deactivatedAt ?? '').slice(0, 10), reason: u.deactivationReason });
  siteNames = (a: RoleAssignmentView) => (a.allSites ? en.userAdd.allSites : a.siteIds.map((id) => this.session.me()?.sites.find((s) => s.id === id)?.name ?? id).join(', '));

  async saveProfile(u: UserDetail): Promise<void> {
    await this.act(() => this.api.put(`/users/${u.id}`, { fullName: this.fullName, employeeNumber: this.employee || null, primarySiteId: u.primarySiteId, timeZone: u.timeZone, rowVersion: u.rowVersion }), fmt(adm.userSaved, { name: this.fullName.trim() || u.fullName }));
  }

  readonly access = signal<{ asOf: string | null; permissions: string[] } | null>(null);
  asOf = '';

  accessOnText = (d: string | null) => fmt(en.userDetail.accessOn, { date: d ?? 'today' });
  accessNoneText = (d: string | null) => fmt(en.userDetail.accessNone, { date: d ?? 'today' });

  async showAccess(u: UserDetail): Promise<void> {
    this.actionError.set(null);
    try {
      this.access.set(await this.api.get(`/users/${u.id}/effective-access`, { asOf: this.asOf || null }));
    } catch (e) {
      this.actionError.set(e as ApiError);
    }
  }

  /** PLT-15 AC3: withdraw the pending invitation (the link stops working; the person can be invited again). */
  async withdrawInvitation(u: UserDetail): Promise<void> {
    const reason = await this.confirm({ title: fmt(en.userDetail.withdrawInvitationTitle, { name: u.fullName }), body: en.userDetail.withdrawInvitationBody, confirmLabel: en.userDetail.withdrawInvitation, reasonLabel: en.common.reason });
    if (typeof reason === 'string') await this.act(() => this.api.post(`/users/${u.id}/invitation/withdraw`, { reason, rowVersion: u.rowVersion }), en.userDetail.withdrawInvitationDone);
  }

  async reactivate(u: UserDetail): Promise<void> {
    const reason = await this.confirm({ title: fmt(en.userDetail.reactivateTitle, { name: u.fullName }), body: en.userDetail.reactivateBody, confirmLabel: en.userDetail.reactivate, reasonLabel: en.common.reason });
    if (typeof reason === 'string') await this.act(() => this.api.post(`/users/${u.id}/reactivate`, { reason, rowVersion: u.rowVersion }), null);
  }

  async deactivate(u: UserDetail): Promise<void> {
    const reason = await this.confirm({ title: fmt(en.userDetail.deactivateTitle, { name: u.fullName }), body: en.userDetail.deactivateBody, records: [`${u.fullName} (${u.email})`], confirmLabel: en.userDetail.deactivate, danger: true, reasonLabel: en.common.reason });
    if (typeof reason === 'string') await this.act(() => this.api.post(`/users/${u.id}/deactivate`, { reason, rowVersion: u.rowVersion }), null);
  }

  async endAssignment(u: UserDetail, a: RoleAssignmentView): Promise<void> {
    const reason = await this.confirm({ title: en.userDetail.endAssignment, body: `${a.roleName}: ${u.fullName}. Their sessions end so the change takes effect.`, confirmLabel: en.userDetail.endAssignment, reasonLabel: en.common.reason });
    if (typeof reason === 'string') await this.act(() => this.api.post(`/users/role-assignments/${a.id}/revoke`, { reason }), null);
  }

  async assign(u: UserDetail): Promise<void> {
    const role = this.roles().find((r) => r.id === this.assignRole)?.name ?? '';
    this.grantWarns.set([]);
    await this.act(async () => {
      const answer = await this.api.post<unknown>(`/users/${u.id}/role-assignments`, { roleId: this.assignRole, allSites: true, siteIds: [], reason: this.assignReason });
      this.grantWarns.set(grantWarnings(answer));
    }, fmt(adm.roleAssigned, { role, name: u.fullName }));
    this.assignReason = '';
  }

  async resetMfa(u: UserDetail): Promise<void> {
    const reason = await this.confirm({ title: en.userDetail.resetMfa, body: `${u.fullName} must set up their authenticator again at next sign-in. Their sessions end.`, confirmLabel: en.userDetail.resetMfa, danger: true, reasonLabel: en.common.reason });
    if (typeof reason !== 'string') return;
    this.credentialNeeded.set(null);
    this.mfaNotice.set(null);
    await this.act(async () => {
      try {
        const r = await this.api.post<unknown>(`/users/${u.id}/mfa-reset`, { reason });
        // Run 15 R2 (REC-20): a reset of a signer answers 202 with the pending request (a second administrator approves it)
        const st = r && typeof r === 'object' ? (r as Record<string, unknown>)['status'] : null;
        if (st === 'pending') this.mfaNotice.set(rr2.user.requestCreated);
      } catch (e) {
        if (codeOf(e) === 'credential_request_required') {
          this.credentialNeeded.set(detailOf(e) ?? refusalText(e, '')); // the server's sentence, else the product's
          return;
        }
        throw e;
      }
    }, null);
  }

  private async confirm(data: ConfirmData): Promise<string | boolean | undefined> {
    return firstValueFrom(this.dialog.open(ConfirmDialog, { data, width: '520px' }).afterClosed());
  }

  private async act(call: () => Promise<unknown>, notice: string | null): Promise<void> {
    this.actionError.set(null);
    this.fieldErr.set({});
    try {
      await call();
      if (notice) this.saved.saved(notice);
      await this.load();
    } catch (e) {
      const ex = e as ApiError;
      if (ex.kind === 'validation') this.fieldErr.set(ex.fieldErrors());
      this.actionError.set(ex);
    }
  }
}

/** Shown when a route needs a permission the user does not have. */
@Component({
  selector: 'ww-denied',
  template: `<div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h1>{{ s.common.deniedTitle }}</h1></div></div>`,
})
export class DeniedPage {
  readonly s = en;
}

/** Home for Run 1 until the Assets module home arrives (R4). */
@Component({
  selector: 'ww-home',
  imports: [RouterLink],
  template: `
    <h1>{{ session.me()?.organization?.name }}</h1>
    <p class="ww-sub">Signed in as {{ session.me()?.user?.name }}.</p>
    <div class="ww-grid2">
      @if (session.can('users.view')) { <a class="ww-card" routerLink="/admin/users"><h2>{{ s.nav.users }}</h2><p>{{ s.users.intro }}</p></a> }
      @if (session.can('roles.view')) { <a class="ww-card" routerLink="/admin/roles"><h2>{{ s.nav.roles }}</h2><p>{{ s.roles.intro }}</p></a> }
      <a class="ww-card" routerLink="/account"><h2>{{ s.account.title }}</h2><p>{{ s.account.intro }}</p></a>
    </div>
  `,
})
export class HomePage {
  readonly s = en;
  readonly session = inject(Session);
}
