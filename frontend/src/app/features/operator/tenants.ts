import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { MAT_DIALOG_DATA, MatDialog, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { en, fmt } from '../../core/i18n';
import { op } from '../../core/strings/operator';
import { ConfirmData, ConfirmDialog, StateBanner } from '../../shell/ui';
import { Saved } from '../../shell/feedback';
import { DirtyTracker } from '../../shell/dirty';

/** Stable unsaved-changes key of the tenant limit form (one constant). */
export const TENANT_LIMIT_FORM_KEY = 'tenants-save-limit';
import { SortHeader, SortState } from '../../shell/table/sort';
import { StatusBadge } from '../../shell/table/status-badge';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { FilterChip, FilterChips } from '../../shell/table/filter-chips';
import { MainAction } from '../../shell/table/main-action';
import { FriendlyPipe } from '../../shell/when';
import { Pager, slice } from '../records/common';
import { OperatorStatus, bytesText, countText, ref, utc } from './operator-core';

export interface TenantListItem {
  id: string;
  name: string;
  code: string;
  status: string;
  users: number | null;
  sites: number | null;
  storageBytes: number | null;
  countsMeasuredAt: string | null;
}

export interface OffboardingState {
  startedAt: string;
  exportManifestId: string | null;
  exportStatus: string | null;
  exportCompletedAt: string | null;
  exportDeliveredAt: string | null;
  decision: string | null;
  decidedAt: string | null;
  canChooseKeepOrPurge: boolean;
  canMarkOffboarded: boolean;
}

export interface TenantDetail {
  id: string;
  name: string;
  code: string;
  status: string;
  defaultTimeZone: string;
  deploymentMode: string;
  templateName: string | null;
  templateVersion: number | null;
  createdAt: string;
  rowVersion: number;
  offboarding: OffboardingState | null;
}

export interface UsageCounter {
  metric: string;
  value: number;
  measuredAt: string;
}

export interface TenantLimit {
  limitKind: string;
  limitValue: number | null;
  unit: string | null;
  warningThreshold: number | null;
  effectiveFrom: string | null;
  currentUse: number | null;
  breached: boolean | null;
  rowVersion: number | null;
}

export interface LifecycleEvent {
  id: string;
  eventKind: string;
  occurredAt: string;
  operatorName: string;
  reason: string | null;
  exportManifestId: string | null;
  purgeRecordId: string | null;
}

export interface SupportGrant {
  id: string;
  operatorName: string;
  startsAt: string;
  expiresAt: string;
  revokedAt: string | null;
  reason: string;
  status: string;
}

export interface ExportStatus {
  manifestId: string;
  jobStatus: string;
  requestedAt: string;
  completedAt: string | null;
  fileCount: number | null;
  deliveredTo: string | null;
}

export interface OpsItem {
  id: string;
  kind: string;
  scope: string;
  organizationName: string | null;
  startedAt: string;
  finishedAt: string | null;
  outcome: string;
  performedBy: string;
  note: string | null;
  checksum: string | null;
}

export type TenantAction = 'suspend' | 'reactivate' | 'startOffboarding' | 'recordDelivery' | 'keepOrPurge' | 'markOffboarded' | 'resume';

/** The lifecycle actions offered for a tenant in its current state (the API enforces the same rules). */
export function tenantActions(t: Pick<TenantDetail, 'status' | 'offboarding'>): TenantAction[] {
  switch (t.status) {
    case 'provisioning':
      return ['resume'];
    case 'active':
      return ['suspend', 'startOffboarding'];
    case 'suspended':
      return ['reactivate', 'startOffboarding'];
    case 'offboarding': {
      const o = t.offboarding;
      const actions: TenantAction[] = [];
      if (o && o.exportManifestId && o.exportStatus === 'succeeded' && !o.exportDeliveredAt) actions.push('recordDelivery');
      if (o?.canChooseKeepOrPurge) actions.push('keepOrPurge');
      if (o?.canMarkOffboarded) actions.push('markOffboarded');
      return actions;
    }
    default:
      return [];
  }
}

export const TENANT_STATUSES = ['active', 'suspended', 'offboarding', 'offboarded', 'provisioning'];

/** scr-plt-tenant-list (SCR-PLT-008): registry, health and counts only. */
@Component({
  selector: 'ww-op-tenant-list',
  imports: [FormsModule, RouterLink, StateBanner, Pager, OperatorStatus, MainAction, SortHeader, ListFoot, EmptyState, FilterChips],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/operator/tenants">{{ s.tenants.crumb }}</a></li><li aria-current="page">{{ s.tenants.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ s.tenants.title }}</h1><p class="ww-sub">{{ s.tenants.intro }}</p></div>
      <ww-main-action [label]="s.tenants.provision" link="/operator/tenants/new" />
    </div>
    <ww-state [error]="error()" [what]="s.tenants.what" [whatData]="s.tenants.whatData" [unavailableTitle]="s.tenants.unavailableTitle" [unavailableBody]="s.tenants.unavailableBody" (retry)="load()" />
    @if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading">{{ e.common.loading }}</div></div>
    } @else if (tenants(); as all) {
      <form class="ww-filters" role="search" [attr.aria-label]="s.tenants.filterLabel" (ngSubmit)="apply()">
        <div class="ww-field ww-search"><label for="q">{{ e.common.search }} <span class="ww-req">{{ e.common.optional }}</span></label>
          <input class="ww-input" id="q" name="q" type="search" [(ngModel)]="search" /></div>
        <div class="ww-field"><label for="st">{{ s.tenants.status }}</label>
          <select class="ww-select" id="st" name="st" [(ngModel)]="status"><option value="">{{ e.common.any }}</option>
            @for (k of statuses; track k) { <option [value]="k">{{ s.status[k] }}</option> }</select></div>
        <button class="ww-btn" type="submit">{{ e.common.apply }}</button>
      </form>
      <ww-filter-chips [chips]="chips()" (remove)="clearOne($event)" (clearAll)="clear()" />
      @if (all.length === 0 && !filtered()) {
        <ww-empty-state [title]="s.tenants.empty" [body]="s.tenants.emptyBody"><a class="ww-btn ww-btn--primary" routerLink="/operator/tenants/new">{{ s.tenants.provision }}</a></ww-empty-state>
      } @else if (all.length === 0) {
        <ww-empty-state [title]="s.tenants.noResults" [body]="s.tenants.noResultsBody"><button type="button" class="ww-btn" (click)="clear()">{{ e.common.clear }}</button></ww-empty-state>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ s.tenants.caption }}</caption>
          <thead><tr><th wwSort="name" [state]="sort" [label]="s.tenants.name" (sorted)="pageNo.set(1)"></th><th wwSort="code" [state]="sort" [label]="s.tenants.code" (sorted)="pageNo.set(1)"></th>
            <th wwSort="status" [state]="sort" [label]="s.tenants.status" (sorted)="pageNo.set(1)"></th><th wwSort="users" [state]="sort" [label]="s.tenants.users" (sorted)="pageNo.set(1)"></th>
            <th wwSort="sites" [state]="sort" [label]="s.tenants.sites" (sorted)="pageNo.set(1)"></th><th wwSort="storage" [state]="sort" [label]="s.tenants.storage" (sorted)="pageNo.set(1)"></th>
            <th scope="col">{{ e.common.actions }}</th></tr></thead>
          <tbody>@for (t of pageRows(); track t.id) {
            <tr><td><a class="ww-rec" [routerLink]="['/operator/tenants', t.id]">{{ t.name }}</a></td><td>{{ t.code }}</td><td><ww-op-status [status]="t.status" /></td>
              <td>{{ count(t.users) }}</td><td>{{ count(t.sites) }}</td><td>{{ bytes(t.storageBytes) }}</td>
              <td><a class="ww-btn ww-btn-sm" [routerLink]="['/operator/tenants', t.id]" [attr.aria-label]="s.tenants.open + ': ' + t.name">{{ s.tenants.open }}</a></td></tr>
          }</tbody>
        </table></div>
        <ww-list-foot [shown]="pageRows().length" [total]="all.length" [noun]="s.list.tenants" [filtered]="filtered()" [showZone]="false"><ww-pager [total]="all.length" [(page)]="pageNo" /></ww-list-foot>
        <p class="ww-hint">{{ s.tenants.hint }}</p>
      }
    }
  `,
})
export class TenantListPage implements OnInit {
  readonly e = en;
  readonly s = op;
  private readonly api = inject(Api);
  readonly statuses = TENANT_STATUSES;
  readonly tenants = signal<TenantListItem[] | null>(null);
  readonly loading = signal(true);
  readonly error = signal<ApiError | null>(null);
  readonly pageNo = signal(1);
  readonly appliedF = signal({ search: '', status: '' });
  /** The registry loads whole: the table sorts in the browser (rule 9.3), by name as in Run 1. */
  readonly sort = new SortState('name');
  readonly sorted = computed(() => this.sort.apply(this.tenants() ?? [], {
    name: (t) => t.name, code: (t) => t.code, status: (t) => op.status[t.status] ?? t.status, users: (t) => t.users, sites: (t) => t.sites, storage: (t) => t.storageBytes,
  }));
  readonly pageRows = computed(() => slice(this.sorted(), this.pageNo()));
  /** Applied filters as chips with Clear all (rule 9.6); the console keeps no saved filters (Orchestrator fork F6). */
  readonly chips = computed<FilterChip[]>(() => {
    const a = this.appliedF();
    const out: FilterChip[] = [];
    if (a.search) out.push({ key: 'search', label: fmt(en.audit.filterChip, { name: en.common.search, value: a.search }) });
    if (a.status) out.push({ key: 'status', label: fmt(en.audit.filterChip, { name: op.tenants.status, value: op.status[a.status] ?? a.status }) });
    return out;
  });
  readonly filtered = computed(() => this.chips().length > 0);
  search = '';
  status = '';
  count = countText;
  bytes = bytesText;

  ngOnInit(): void {
    void this.load();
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
      this.tenants.set(await this.api.get<TenantListItem[]>('/operator/tenants', this.appliedF()));
    } catch (e) {
      this.tenants.set(null);
      this.error.set(e as ApiError);
    } finally {
      this.loading.set(false);
    }
  }
}

interface TemplateOption {
  id: string;
  name: string;
  version: number;
  active: boolean;
}

/** Client validation of the provision form (messages at the field plus a summary). */
export function validateProvision(d: { templateId: string; name: string; code: string; timeZone: string; email: string }): Record<string, string> {
  const e: Record<string, string> = {};
  if (!d.templateId) e['templateId'] = op.add.templateRequired;
  if (!d.name.trim()) e['name'] = op.add.nameRequired;
  if (!/^[a-z0-9][a-z0-9-]{1,38}[a-z0-9]$/.test(d.code.trim().toLowerCase())) e['code'] = op.add.codeInvalid;
  if (!d.timeZone) e['defaultTimeZone'] = op.add.timeZoneRequired;
  if (!/^[^\s@]+@[^\s@]+$/.test(d.email.trim())) e['firstAdminEmail'] = op.add.emailInvalid;
  return e;
}

/** scr-plt-tenant-add (SCR-PLT-009): provisioning from a template; the first administrator's link is shown once (D27). */
@Component({
  selector: 'ww-op-tenant-add',
  imports: [FormsModule, RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/operator/tenants">{{ s.tenants.title }}</a></li><li aria-current="page">{{ s.add.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1>{{ s.add.title }}</h1><p class="ww-sub">{{ s.add.intro }}</p></div></div>
    @if (done(); as d) {
      <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><div><h2>{{ doneTitle() }}</h2></div></div>
      @if (d.firstAdminAcceptPath) {
        <section class="ww-card" aria-labelledby="link-t">
          <h2 id="link-t">{{ s.add.linkTitle }}</h2>
          <p>{{ s.add.linkBody }}</p>
          <p><code data-testid="accept-link">{{ origin + d.firstAdminAcceptPath }}</code></p>
          <div class="ww-actions"><button type="button" class="ww-btn" (click)="copy(origin + d.firstAdminAcceptPath)">{{ s.add.copy }}</button>
            @if (copied()) { <span role="status" class="ww-hint">{{ s.add.copied }}</span> }</div>
        </section>
      } @else {
        <p class="ww-hint">{{ s.add.alreadyInvited }}</p>
      }
      <div class="ww-formfoot"><a class="ww-btn ww-btn--primary" [routerLink]="['/operator/tenants', d.organizationId]">{{ s.add.openTenant }}</a></div>
    } @else {
      @if (conflict()) {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.add.conflictTitle }}</h2><p>{{ conflict() }}</p></div></div>
      }
      @if (summary()) {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ summary() }}</h2></div></div>
      }
      <ww-state [error]="error()" [what]="s.add.title" [retryable]="false" />
      @if (templates()?.length === 0) { <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#8505;</span><p>{{ s.add.noTemplates }} <a routerLink="/operator/templates/new">{{ s.nav.templates }}</a></p></div> }
      <form data-ww-form="tenants-submit" class="ww-form ww-form--wide" (ngSubmit)="submit()" novalidate>
        <div class="ww-grid2">
          <div class="ww-field" [class.is-invalid]="errors()['templateId']"><label for="tt">{{ s.add.template }} <span class="ww-req">{{ e.common.required }}</span></label>
            <select class="ww-select" id="tt" name="tt" [(ngModel)]="templateId" aria-describedby="tt-e">
              <option value="">{{ e.common.any }}</option>
              @for (t of templates() ?? []; track t.id) { <option [value]="t.id">{{ t.name }} v{{ t.version }}</option> }
            </select>
            @if (errors()['templateId']) { <span class="ww-error" id="tt-e">{{ errors()['templateId'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="errors()['name']"><label for="tn">{{ s.add.name }} <span class="ww-req">{{ e.common.required }}</span></label>
            <input class="ww-input" id="tn" name="tn" type="text" maxlength="200" [(ngModel)]="name" [attr.aria-invalid]="!!errors()['name']" aria-describedby="tn-e" />
            @if (errors()['name']) { <span class="ww-error" id="tn-e">{{ errors()['name'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="errors()['code']"><label for="tc">{{ s.add.code }} <span class="ww-req">{{ e.common.required }}</span></label>
            <input class="ww-input" id="tc" name="tc" type="text" maxlength="40" [(ngModel)]="code" [attr.aria-invalid]="!!errors()['code']" aria-describedby="tc-h tc-e" />
            <span class="ww-hint" id="tc-h">{{ s.add.codeHint }}</span>
            @if (errors()['code']) { <span class="ww-error" id="tc-e">{{ errors()['code'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="errors()['defaultTimeZone']"><label for="tz">{{ s.add.timeZone }} <span class="ww-req">{{ e.common.required }}</span></label>
            <select class="ww-select" id="tz" name="tz" [(ngModel)]="timeZone" aria-describedby="tz-e">
              @for (z of zones(); track z) { <option [value]="z">{{ z }}</option> }
            </select>
            @if (errors()['defaultTimeZone']) { <span class="ww-error" id="tz-e">{{ errors()['defaultTimeZone'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="errors()['firstAdminEmail']"><label for="fa">{{ s.add.firstAdmin }} <span class="ww-req">{{ e.common.required }}</span></label>
            <input class="ww-input" id="fa" name="fa" type="email" maxlength="320" [(ngModel)]="email" [attr.aria-invalid]="!!errors()['firstAdminEmail']" aria-describedby="fa-h fa-e" />
            <span class="ww-hint" id="fa-h">{{ s.add.firstAdminHint }}</span>
            @if (errors()['firstAdminEmail']) { <span class="ww-error" id="fa-e">{{ errors()['firstAdminEmail'] }}</span> }</div>
        </div>
        <p class="ww-hint">{{ s.add.copyHint }}</p>
        @if (saving()) { <div role="status" class="ww-card"><div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading">{{ s.add.saving }}</div></div> }
        <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="saving()">{{ s.add.submit }}</button>
          <a class="ww-btn" routerLink="/operator/tenants">{{ e.common.cancel }}</a></div>
      </form>
    }
  `,
})
export class TenantAddPage implements OnInit {
  readonly e = en;
  readonly s = op;
  private readonly api = inject(Api);
  readonly origin = typeof location === 'undefined' ? '' : location.origin;
  readonly templates = signal<TemplateOption[] | null>(null);
  readonly zones = signal<string[]>(['America/Chicago']);
  readonly errors = signal<Record<string, string>>({});
  readonly summary = signal<string | null>(null);
  readonly conflict = signal<string | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly saving = signal(false);
  readonly copied = signal(false);
  readonly done = signal<{ organizationId: string; status: string; firstAdminAcceptPath: string | null } | null>(null);
  private readonly dirty = inject(DirtyTracker);
  readonly doneTitle = computed(() => fmt(op.add.doneTitle, { name: this.name.trim() }));
  templateId = '';
  name = '';
  code = '';
  timeZone = 'America/Chicago';
  email = '';

  async ngOnInit(): Promise<void> {
    try {
      const [templates, zones] = await Promise.all([
        this.api.get<TemplateOption[]>('/operator/templates', { active: true }),
        this.api.get<string[]>('/operator/time-zones'),
      ]);
      this.templates.set(templates);
      if (zones.length) this.zones.set(zones);
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }

  async submit(): Promise<void> {
    this.conflict.set(null);
    this.error.set(null);
    const errs = validateProvision({ templateId: this.templateId, name: this.name, code: this.code, timeZone: this.timeZone, email: this.email });
    this.errors.set(errs);
    this.summary.set(Object.keys(errs).length ? fmt(en.common.fixProblems, { count: Object.keys(errs).length }) : null);
    if (Object.keys(errs).length) return;
    this.saving.set(true);
    try {
      this.done.set(await this.api.post('/operator/tenants', {
        templateId: this.templateId, name: this.name.trim(), code: this.code.trim().toLowerCase(), defaultTimeZone: this.timeZone, firstAdminEmail: this.email.trim(),
      }));
      // the save is confirmed by the "{name} is provisioned and active" banner (asserted by the Run 1 E2E), so no second
      // announcement: only the unsaved state is cleared (rule 9.10)
      this.dirty.saved(); // review M2: only the form just used
    } catch (e) {
      const err = e as ApiError;
      if (err.kind === 'validation') {
        this.errors.set(err.fieldErrors());
        this.summary.set(fmt(en.common.fixProblems, { count: Object.keys(err.fieldErrors()).length || 1 }));
      } else if (err.kind === 'conflict') {
        this.conflict.set(err.problem?.detail ?? op.add.conflictBody);
      } else {
        this.error.set(err);
      }
    } finally {
      this.saving.set(false);
    }
  }

  async copy(text: string): Promise<void> {
    try {
      await navigator.clipboard.writeText(text);
      this.copied.set(true);
    } catch {
      this.copied.set(false);
    }
  }
}

export interface DecisionData {
  name: string;
}

/** Keep-or-purge dialog (PLT-47): keep is preselected; a reason is required. */
@Component({
  selector: 'ww-op-decision',
  imports: [MatDialogModule, FormsModule],
  template: `
    <h2 mat-dialog-title>{{ title }}</h2>
    <mat-dialog-content>
      <p>{{ s.detail.decision.body }}</p>
      <fieldset class="ww-field"><legend>{{ s.detail.decision.legend }} <span class="ww-req">{{ e.common.required }}</span></legend>
        <label><input type="radio" name="decision" value="keep" [(ngModel)]="decision" /> {{ s.detail.decision.keepLabel }}</label>
        <label><input type="radio" name="decision" value="purge" [(ngModel)]="decision" /> {{ s.detail.decision.purgeLabel }}</label>
      </fieldset>
      <div class="ww-field" [class.is-invalid]="tried() && !reason().trim()">
        <label for="ww-decision-reason">{{ s.detail.decision.reason }} <span class="ww-req">{{ e.common.required }}</span></label>
        <textarea id="ww-decision-reason" class="ww-textarea" maxlength="1000" [value]="reason()" (input)="reason.set($any($event.target).value)" aria-describedby="ww-decision-reason-e"></textarea>
        @if (tried() && !reason().trim()) { <span class="ww-error" id="ww-decision-reason-e">Give a reason.</span> }
      </div>
    </mat-dialog-content>
    <mat-dialog-actions align="end">
      <button type="button" class="ww-btn" mat-dialog-close>{{ e.common.cancel }}</button>
      <button type="button" class="ww-btn" [class.ww-btn--danger]="decision === 'purge'" [class.ww-btn--primary]="decision !== 'purge'" (click)="ok()">{{ s.detail.decision.submit }}</button>
    </mat-dialog-actions>
  `,
})
export class DecisionDialog {
  readonly e = en;
  readonly s = op;
  private readonly data = inject<DecisionData>(MAT_DIALOG_DATA);
  private readonly ref = inject(MatDialogRef<DecisionDialog>);
  readonly title = fmt(op.detail.decision.title, { name: this.data.name });
  readonly reason = signal('');
  readonly tried = signal(false);
  decision: 'keep' | 'purge' = 'keep';

  ok(): void {
    this.tried.set(true);
    if (!this.reason().trim()) return;
    this.ref.close({ decision: this.decision, reason: this.reason().trim() });
  }
}

type Tab = 'status' | 'usage' | 'limits' | 'backup' | 'events' | 'grants';

/** scr-plt-tenant-detail (SCR-PLT-010): lifecycle, counts, limits, export request and ledger; no tenant content is offered. */
@Component({
  selector: 'ww-op-tenant-detail',
  imports: [FormsModule, RouterLink, StateBanner, OperatorStatus, SortHeader, StatusBadge, ListFoot, FriendlyPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/operator/tenants">{{ s.tenants.title }}</a></li><li aria-current="page">{{ t()?.name ?? s.detail.what }}</li></ol></nav>
    @if (notFound()) {
      <div class="ww-empty"><h2>{{ e.common.notFound }}</h2><p>{{ s.detail.notFoundBody }}</p><div class="ww-actions" style="justify-content:center"><a class="ww-btn" routerLink="/operator/tenants">{{ s.detail.back }}</a></div></div>
    } @else {
      <ww-state [error]="error()" [what]="s.detail.what" [whatData]="s.detail.whatData" [unavailableTitle]="s.detail.unavailableTitle" [unavailableBody]="s.detail.unavailableBody" (retry)="load()" />
      @if (loading()) {
        <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading">{{ e.common.loading }}</div></div>
      } @else if (t(); as d) {
        <div class="ww-pagehead"><div><h1>{{ title() }}</h1><p class="ww-sub">{{ s.detail.intro }}</p></div></div>
        @if (notice()) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ notice() }}</p></div> }
        @if (actionError(); as ae) { <ww-state [error]="ae" [what]="s.detail.what" [retryable]="ae.kind === 'conflict'" (retry)="load()" /> }
        <nav class="ww-tabs" [attr.aria-label]="s.detail.sections">
          @for (k of tabKeys; track k) {
            <a href="#" [attr.aria-current]="tab() === k ? 'page' : null" (click)="$event.preventDefault(); open(k)">{{ s.detail.tabs[k] }}</a>
          }
        </nav>
        @switch (tab()) {
          @case ('status') {
            @if (d.status === 'suspended') {
              <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><div><h2>{{ s.detail.suspendedTitle }}</h2><p>{{ s.detail.suspendedBody }}</p></div></div>
            }
            @if (d.status === 'offboarded') {
              <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><div><h2>{{ s.detail.lockedTitle }}</h2><p>{{ s.detail.lockedBody }}</p></div></div>
            }
            @if (d.status === 'provisioning') {
              <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span><div><h2>{{ s.detail.provisioningTitle }}</h2><p>{{ s.detail.provisioningBody }}</p></div></div>
            }
            <dl class="ww-kv">
              <dt>{{ s.detail.name }}</dt><dd>{{ d.name }}</dd>
              <dt>{{ s.detail.code }}</dt><dd>{{ d.code }}</dd>
              <dt>{{ s.detail.status }}</dt><dd><ww-op-status [status]="d.status" /></dd>
              <dt>{{ s.detail.template }}</dt><dd>{{ templateText() }}</dd>
              <dt>{{ s.detail.timeZone }}</dt><dd>{{ d.defaultTimeZone }}</dd>
              <dt>{{ s.detail.mode }}</dt><dd>{{ d.deploymentMode }}</dd>
              <dt>{{ s.detail.created }}</dt><dd>{{ time(d.createdAt) }}</dd>
            </dl>
            @if (d.offboarding; as o) {
              <section class="ww-card" aria-labelledby="ob-t">
                <h2 id="ob-t">{{ s.detail.offboardTitle }}</h2>
                <dl class="ww-kv">
                  <dt>{{ s.detail.offboardTitle }}</dt><dd>{{ startedText() }}</dd>
                  <dt>{{ s.detail.exportStep }}</dt><dd>{{ exportText() }}</dd>
                  <dt>{{ s.detail.deliveryStep }}</dt><dd>{{ o.exportDeliveredAt ? deliveredText() : s.detail.deliveryNone }}</dd>
                  <dt>{{ s.detail.decisionStep }}</dt><dd>{{ o.decision ? decisionText() : s.detail.decisionNone }}</dd>
                </dl>
                <p class="ww-hint">{{ s.detail.gateNote }}</p>
              </section>
            }
            <p class="ww-actions">
              @for (a of actions(); track a) {
                <button type="button" class="ww-btn" [class.ww-btn--danger]="a === 'suspend'" [class.ww-btn--primary]="a !== 'suspend'" [disabled]="busy()" (click)="act(a)">{{ actionLabel(a) }}</button>
              }
            </p>
            <p class="ww-hint">{{ s.detail.neverDeleted }}</p>
          }
          @case ('usage') {
            @if (usage(); as u) {
              <div class="ww-grid2">
                <div class="ww-kpi"><div class="ww-kpi-val">{{ metric('users') }}</div><div class="ww-kpi-def">{{ s.detail.usage.users }}</div></div>
                <div class="ww-kpi"><div class="ww-kpi-val">{{ metric('sites') }}</div><div class="ww-kpi-def">{{ s.detail.usage.sites }}</div></div>
                <div class="ww-kpi"><div class="ww-kpi-val">{{ metric('assets') }}</div><div class="ww-kpi-def">{{ s.detail.usage.assets }}</div></div>
                <div class="ww-kpi"><div class="ww-kpi-val">{{ storage() }}</div><div class="ww-kpi-def">{{ s.detail.usage.storage }}</div></div>
              </div>
              @if (u.length) { <p class="ww-asof">{{ asOf() }}</p> }
            } @else { <div class="ww-loading" role="status">{{ e.common.loading }}</div> }
            <p class="ww-hint">{{ s.detail.usage.hint }}</p>
          }
          @case ('limits') {
            @if (limits(); as ls) {
              <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
                <caption class="ww-sr">{{ s.detail.limits.caption }}</caption>
                <thead><tr><th wwSort="limit" [state]="limitSort" [label]="s.detail.limits.limit"></th><th wwSort="value" [state]="limitSort" [label]="s.detail.limits.value"></th>
                  <th wwSort="currentUse" [state]="limitSort" [label]="s.detail.limits.currentUse"></th><th wwSort="breach" [state]="limitSort" [label]="s.detail.limits.breach"></th>
                  <th scope="col">{{ e.common.actions }}</th></tr></thead>
                <tbody>@for (l of limitsSorted(); track l.limitKind) {
                  <tr><td>{{ s.detail.limits.kinds[l.limitKind] }}</td><td>{{ l.limitValue === null ? s.detail.limits.notSet : l.limitValue + ' ' + (l.unit ?? '') }}</td>
                    <td>{{ l.limitKind === 'file_storage_bytes' ? bytes(l.currentUse) : s.detail.limits.unknown }}</td>
                    <td>@if (l.breached === true) { <ww-op-status status="failed" [label]="s.detail.limits.breached" /> } @else if (l.breached === false) { <ww-op-status status="succeeded" [label]="s.detail.limits.none" /> } @else { {{ s.detail.limits.unknown }} }</td>
                    <td><button type="button" class="ww-btn ww-btn-sm" [disabled]="d.status === 'offboarded'" (click)="editLimit(l)">{{ s.detail.limits.edit }}</button></td></tr>
                }</tbody>
              </table></div>
              <ww-list-foot [shown]="ls.length" [total]="ls.length" [noun]="s.list.limits" [showZone]="false" />
              @if (limitDraft(); as ld) {
                <form [attr.data-ww-form]="limitFormKey" class="ww-form ww-card" (ngSubmit)="saveLimit()" novalidate>
                  <h2>{{ s.detail.limits.edit }}: {{ s.detail.limits.kinds[ld.kind] }}</h2>
                  <div class="ww-grid2">
                    <div class="ww-field" [class.is-invalid]="limitErrors()['limitValue']"><label for="lv">{{ s.detail.limits.value }} <span class="ww-req">{{ e.common.required }}</span></label>
                      <input class="ww-input" id="lv" name="lv" type="number" min="0" [(ngModel)]="limitValue" aria-describedby="lv-e" />
                      @if (limitErrors()['limitValue']) { <span class="ww-error" id="lv-e">{{ limitErrors()['limitValue'] }}</span> }</div>
                    <div class="ww-field" [class.is-invalid]="limitErrors()['unit']"><label for="lu">{{ s.detail.limits.unit }} <span class="ww-req">{{ e.common.required }}</span></label>
                      <input class="ww-input" id="lu" name="lu" type="text" maxlength="30" [(ngModel)]="limitUnit" aria-describedby="lu-e" />
                      @if (limitErrors()['unit']) { <span class="ww-error" id="lu-e">{{ limitErrors()['unit'] }}</span> }</div>
                    <div class="ww-field" [class.is-invalid]="limitErrors()['warningThreshold']"><label for="lw">{{ s.detail.limits.warning }} <span class="ww-req">{{ e.common.optional }}</span></label>
                      <input class="ww-input" id="lw" name="lw" type="number" min="0" [(ngModel)]="limitWarning" aria-describedby="lw-e" />
                      @if (limitErrors()['warningThreshold']) { <span class="ww-error" id="lw-e">{{ limitErrors()['warningThreshold'] }}</span> }</div>
                  </div>
                  <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.detail.limits.save }}</button>
                    <button type="button" class="ww-btn" (click)="cancelLimit()">{{ e.common.cancel }}</button></div>
                </form>
              }
            } @else { <div class="ww-loading" role="status">{{ e.common.loading }}</div> }
            <p class="ww-hint">{{ s.detail.limits.hint }}</p>
          }
          @case ('backup') {
            <p class="ww-actions">
              <button type="button" class="ww-btn" disabled aria-describedby="bk-why">{{ s.detail.backup.requestBackup }}</button>
              <button type="button" class="ww-btn" disabled aria-describedby="bk-why">{{ s.detail.backup.requestRestore }}</button>
              <button type="button" class="ww-btn ww-btn--primary" [disabled]="busy() || d.status === 'offboarded' || d.status === 'provisioning'" (click)="requestExport()">{{ s.detail.backup.requestExport }}</button>
              <button type="button" class="ww-btn" disabled aria-describedby="bk-why">{{ s.detail.backup.restoreTest }}</button>
            </p>
            <p class="ww-btn-why" id="bk-why">{{ s.detail.backup.byCommand }}</p>
            @if (exportStatus(); as x) { <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#8505;</span><p>{{ exportNotice(x) }}</p></div> }
            @if (backups(); as bs) {
              @if (bs.length === 0) { <div class="ww-empty"><p>{{ s.detail.backup.empty }}</p></div> } @else {
                <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
                  <caption class="ww-sr">{{ s.detail.backup.caption }}</caption>
                  <thead><tr><th wwSort="kind" [state]="backupSort" [label]="s.detail.backup.kind"></th><th wwSort="scope" [state]="backupSort" [label]="s.detail.backup.scope"></th>
                    <th wwSort="started" [state]="backupSort" [label]="s.detail.backup.started"></th><th wwSort="outcome" [state]="backupSort" [label]="s.detail.backup.outcome"></th>
                    <th wwSort="by" [state]="backupSort" [label]="s.detail.backup.by"></th><th wwSort="checksum" [state]="backupSort" [label]="s.detail.backup.checksum"></th></tr></thead>
                  <tbody>@for (b of backupsSorted(); track b.id) {
                    <tr><td>{{ s.operations.kinds[b.kind] ?? b.kind }}</td><td>{{ b.organizationName ?? s.operations.scopes[b.scope] }}</td>
                      <td><time [attr.datetime]="b.startedAt" [title]="time(b.startedAt)">{{ b.startedAt | friendly }}</time></td>
                      <td><ww-op-status [status]="b.outcome" [label]="s.operations.outcomes[b.outcome] ?? b.outcome" /></td><td>{{ b.performedBy }}</td><td>{{ checksum(b.checksum) }}</td></tr>
                  }</tbody>
                </table></div>
                <ww-list-foot [shown]="bs.length" [total]="bs.length" [noun]="s.list.backups" [showZone]="false"><span>{{ s.list.zone }}</span></ww-list-foot>
              }
            } @else { <div class="ww-loading" role="status">{{ e.common.loading }}</div> }
          }
          @case ('events') {
            @if (events(); as evs) {
              @if (evs.length === 0) { <div class="ww-empty"><p>{{ s.detail.events.empty }}</p></div> } @else {
                <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
                  <caption class="ww-sr">{{ s.detail.events.caption }}</caption>
                  <thead><tr><th wwSort="when" [state]="eventSort" [label]="s.detail.events.when"></th><th wwSort="event" [state]="eventSort" [label]="s.detail.events.event"></th>
                    <th wwSort="reason" [state]="eventSort" [label]="s.detail.events.reason"></th><th wwSort="by" [state]="eventSort" [label]="s.detail.events.by"></th></tr></thead>
                  <tbody>@for (ev of eventsSorted(); track ev.id) {
                    <tr><td><time [attr.datetime]="ev.occurredAt" [title]="time(ev.occurredAt)">{{ ev.occurredAt | friendly }}</time></td><td>{{ s.detail.events.kinds[ev.eventKind] ?? ev.eventKind }}</td><td>{{ eventReason(ev) }}</td><td>{{ ev.operatorName }}</td></tr>
                  }</tbody>
                </table></div>
                <ww-list-foot [shown]="evs.length" [total]="evs.length" [noun]="s.list.events" [showZone]="false"><span>{{ s.list.zone }}</span></ww-list-foot>
              }
            } @else { <div class="ww-loading" role="status">{{ e.common.loading }}</div> }
          }
          @case ('grants') {
            @if (grants(); as gs) {
              @if (gs.length === 0) { <div class="ww-empty"><h2>{{ s.detail.grants.empty }}</h2><p>{{ s.detail.grants.emptyBody }}</p></div> } @else {
                <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
                  <caption class="ww-sr">{{ s.detail.grants.caption }}</caption>
                  <thead><tr><th wwSort="operator" [state]="grantSort" [label]="s.detail.grants.operator"></th><th wwSort="starts" [state]="grantSort" [label]="s.detail.grants.starts"></th>
                    <th wwSort="expires" [state]="grantSort" [label]="s.detail.grants.expires"></th><th wwSort="status" [state]="grantSort" [label]="s.detail.grants.status"></th>
                    <th wwSort="reason" [state]="grantSort" [label]="s.detail.grants.reason"></th></tr></thead>
                  <tbody>@for (g of grantsSorted(); track g.id) {
                    <tr><td>{{ g.operatorName }}</td><td><time [attr.datetime]="g.startsAt" [title]="time(g.startsAt)">{{ g.startsAt | friendly }}</time></td>
                      <td><time [attr.datetime]="g.expiresAt" [title]="time(g.expiresAt)">{{ g.expiresAt | friendly }}</time></td>
                      <td><ww-status-badge [label]="g.status" [tone]="g.status === 'active' ? 'success' : 'neutral'" /></td><td>{{ g.reason }}</td></tr>
                  }</tbody>
                </table></div>
                <ww-list-foot [shown]="gs.length" [total]="gs.length" [noun]="s.list.grants" [showZone]="false"><span>{{ s.list.zone }}</span></ww-list-foot>
              }
            } @else { <div class="ww-loading" role="status">{{ e.common.loading }}</div> }
          }
        }
        <div class="ww-banner ww-banner--info" role="note"><span class="ww-banner-ico" aria-hidden="true">&#8505;</span><div><h2>{{ s.noTenantData.title }}</h2><p>{{ s.noTenantData.body }}</p></div></div>
      }
    }
  `,
})
export class TenantDetailPage implements OnInit {
  readonly e = en;
  readonly s = op;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly dialog = inject(MatDialog);
  readonly tabKeys: Tab[] = ['status', 'usage', 'limits', 'backup', 'events', 'grants'];
  readonly tab = signal<Tab>('status');
  readonly t = signal<TenantDetail | null>(null);
  readonly loading = signal(true);
  readonly notFound = signal(false);
  readonly error = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly notice = signal<string | null>(null);
  readonly busy = signal(false);
  readonly usage = signal<UsageCounter[] | null>(null);
  readonly limits = signal<TenantLimit[] | null>(null);
  readonly events = signal<LifecycleEvent[] | null>(null);
  readonly grants = signal<SupportGrant[] | null>(null);
  readonly backups = signal<OpsItem[] | null>(null);
  readonly exportStatus = signal<ExportStatus | null>(null);
  readonly limitDraft = signal<{ kind: string } | null>(null);
  private readonly limitDirty = inject(DirtyTracker);
  readonly limitFormKey = TENANT_LIMIT_FORM_KEY;

  /** UX1 Cancel lead: closing the limit form also clears its unsaved key (local fix; no app-wide listener). */
  cancelLimit(): void {
    this.limitDraft.set(null);
    this.limitDirty.clear(TENANT_LIMIT_FORM_KEY);
  }
  readonly limitErrors = signal<Record<string, string>>({});
  limitValue: number | null = null;
  limitUnit = '';
  limitWarning: number | null = null;
  private readonly saved = inject(Saved);
  /** The tabs' tables load whole and sort in the browser (rule 9.3). */
  readonly limitSort = new SortState('limit');
  readonly backupSort = new SortState('started', 'desc');
  readonly eventSort = new SortState('when', 'desc');
  readonly grantSort = new SortState('starts', 'desc');
  readonly limitsSorted = computed(() => this.limitSort.apply(this.limits() ?? [], {
    limit: (l) => op.detail.limits.kinds[l.limitKind] ?? l.limitKind, value: (l) => l.limitValue, currentUse: (l) => l.currentUse,
    breach: (l) => (l.breached === true ? op.detail.limits.breached : l.breached === false ? op.detail.limits.none : null),
  }));
  readonly backupsSorted = computed(() => this.backupSort.apply(this.backups() ?? [], {
    kind: (b) => op.operations.kinds[b.kind] ?? b.kind, scope: (b) => b.organizationName ?? op.operations.scopes[b.scope], started: (b) => b.startedAt,
    outcome: (b) => op.operations.outcomes[b.outcome] ?? b.outcome, by: (b) => b.performedBy, checksum: (b) => b.checksum,
  }));
  readonly eventsSorted = computed(() => this.eventSort.apply(this.events() ?? [], {
    when: (ev) => ev.occurredAt, event: (ev) => op.detail.events.kinds[ev.eventKind] ?? ev.eventKind, reason: (ev) => this.eventReason(ev), by: (ev) => ev.operatorName,
  }));
  readonly grantsSorted = computed(() => this.grantSort.apply(this.grants() ?? [], {
    operator: (g) => g.operatorName, starts: (g) => g.startsAt, expires: (g) => g.expiresAt, status: (g) => g.status, reason: (g) => g.reason,
  }));

  readonly title = computed(() => fmt(op.detail.title, { name: this.t()?.name, code: this.t()?.code }));
  readonly actions = computed(() => (this.t() ? tenantActions(this.t()!) : []));
  readonly templateText = computed(() => {
    const d = this.t();
    return d?.templateName ? fmt(op.detail.templateValue, { name: d.templateName, version: d.templateVersion }) : op.detail.noTemplate;
  });
  readonly startedText = computed(() => fmt(op.detail.offboardStarted, { time: utc(this.t()?.offboarding?.startedAt) }));
  readonly exportText = computed(() => {
    const o = this.t()?.offboarding;
    return o?.exportManifestId ? fmt(op.detail.exportState, { ref: ref('EXP', o.exportManifestId), status: o.exportStatus ?? '' }) : op.detail.exportNone;
  });
  readonly deliveredText = computed(() => fmt(op.detail.deliveryDone, { time: utc(this.t()?.offboarding?.exportDeliveredAt) }));
  readonly decisionText = computed(() => {
    const o = this.t()?.offboarding;
    return fmt(op.detail.decisionDone, { decision: o?.decision === 'purge' ? op.detail.purge : op.detail.keep, time: utc(o?.decidedAt) });
  });
  readonly asOf = computed(() => fmt(op.detail.usage.asOf, { time: utc(this.usage()?.[0]?.measuredAt) }));
  time = utc;
  bytes = bytesText;

  private get id(): string {
    return this.route.snapshot.paramMap.get('id') ?? '';
  }

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    this.actionError.set(null);
    try {
      this.t.set(await this.api.get<TenantDetail>(`/operator/tenants/${this.id}`));
      this.notFound.set(false);
    } catch (e) {
      const err = e as ApiError;
      if (err.kind === 'not-found') this.notFound.set(true);
      else this.error.set(err);
      this.t.set(null);
    } finally {
      this.loading.set(false);
    }
  }

  open(tab: Tab): void {
    this.tab.set(tab);
    void this.loadTab(tab);
  }

  private async loadTab(tab: Tab): Promise<void> {
    try {
      switch (tab) {
        case 'usage':
          this.usage.set(null);
          this.usage.set((await this.api.post<{ counters: UsageCounter[] }>(`/operator/tenants/${this.id}/usage/refresh`)).counters);
          break;
        case 'limits':
          this.limits.set(await this.api.get<TenantLimit[]>(`/operator/tenants/${this.id}/limits`));
          break;
        case 'events':
          this.events.set(await this.api.get<LifecycleEvent[]>(`/operator/tenants/${this.id}/events`));
          break;
        case 'grants':
          this.grants.set(await this.api.get<SupportGrant[]>(`/operator/tenants/${this.id}/grants`));
          break;
        case 'backup':
          this.backups.set((await this.api.get<{ items: OpsItem[] }>(`/operator/tenants/${this.id}/backups`)).items);
          break;
      }
    } catch (e) {
      this.actionError.set(e as ApiError);
    }
  }

  metric(name: string): string {
    const c = this.usage()?.find((x) => x.metric === name);
    return countText(c?.value);
  }

  storage(): string {
    return bytesText(this.usage()?.find((x) => x.metric === 'file_bytes')?.value);
  }

  checksum(c: string | null): string {
    return c ? `sha256:${c.slice(0, 4)}...${c.slice(-4)}` : en.rec.dash;
  }

  eventReason(ev: LifecycleEvent): string {
    if (ev.purgeRecordId) return `${ev.reason ?? ''} (${fmt(op.detail.events.purgeRef, { ref: ref('PUR', ev.purgeRecordId) })})`;
    if (ev.exportManifestId) return fmt(op.detail.events.exportRef, { ref: ref('EXP', ev.exportManifestId) });
    return ev.reason ?? en.rec.dash;
  }

  exportNotice(x: ExportStatus): string {
    return fmt(op.detail.backup.exportDone, { ref: ref('EXP', x.manifestId), status: x.jobStatus });
  }

  actionLabel(a: TenantAction): string {
    return a === 'resume' ? op.detail.resume : op.detail[a];
  }

  async act(a: TenantAction): Promise<void> {
    const d = this.t()!;
    const c = op.detail.confirm;
    const name = d.name;
    if (a === 'keepOrPurge') {
      const res = await firstValueFrom(this.dialog.open(DecisionDialog, { data: { name } }).afterClosed());
      if (!res) return;
      await this.post('offboarding/decision', { decision: res.decision, reason: res.reason, rowVersion: d.rowVersion }, (r: { decision: string; purges: { recordsPurged: number }[] }) =>
        r.decision === 'purge'
          ? fmt(op.detail.decision.purged, { count: r.purges.reduce((n, p) => n + p.recordsPurged, 0), runs: r.purges.length })
          : op.detail.decision.kept);
      return;
    }

    if (a === 'resume') {
      const email = await this.confirm({ title: op.detail.provisioningTitle, body: op.detail.provisioningBody, confirmLabel: op.detail.resume, reasonLabel: op.detail.resumeEmail });
      if (typeof email !== 'string') return;
      await this.post('provision/resume', { firstAdminEmail: email }, () => op.detail.done['resumed']);
      return;
    }

    const spec: Record<Exclude<TenantAction, 'keepOrPurge' | 'resume'>, { data: ConfirmData; path: string; done: string; body: (reason: string) => object }> = {
      suspend: { data: { title: fmt(c.suspendTitle, { name }), body: fmt(c.suspendBody, { name }), confirmLabel: op.detail.suspend, danger: true, reasonLabel: c.reason, records: [name] }, path: 'suspend', done: 'suspended', body: (r) => ({ reason: r, rowVersion: d.rowVersion }) },
      reactivate: { data: { title: fmt(c.reactivateTitle, { name }), body: fmt(c.reactivateBody, { name }), confirmLabel: op.detail.reactivate, reasonLabel: c.reason }, path: 'reactivate', done: 'reactivated', body: (r) => ({ reason: r, rowVersion: d.rowVersion }) },
      startOffboarding: { data: { title: fmt(c.offboardTitle, { name }), body: c.offboardBody, confirmLabel: op.detail.startOffboarding, danger: true, reasonLabel: c.reason, records: [name] }, path: 'offboarding/start', done: 'offboarding', body: (r) => ({ reason: r, rowVersion: d.rowVersion }) },
      recordDelivery: { data: { title: fmt(c.deliveryTitle, { name }), body: c.deliveryBody, confirmLabel: op.detail.recordDelivery, reasonLabel: c.deliveryLabel }, path: 'offboarding/export-delivery', done: 'delivered', body: (r) => ({ exportManifestId: d.offboarding?.exportManifestId, deliveredTo: r, rowVersion: d.rowVersion }) },
      markOffboarded: { data: { title: fmt(c.completeTitle, { name }), body: c.completeBody, confirmLabel: op.detail.markOffboarded, danger: true, reasonLabel: c.reason, records: [name] }, path: 'offboarding/complete', done: 'offboarded', body: (r) => ({ reason: r, rowVersion: d.rowVersion }) },
    };
    const s = spec[a];
    const reason = await this.confirm(s.data);
    if (typeof reason !== 'string') return;
    await this.post(s.path, s.body(reason), () => op.detail.done[s.done]);
  }

  async requestExport(): Promise<void> {
    this.busy.set(true);
    this.actionError.set(null);
    try {
      this.exportStatus.set(await this.api.post<ExportStatus>(`/operator/tenants/${this.id}/exports`));
      await this.load();
      this.tab.set('backup');
      await this.loadTab('backup');
    } catch (e) {
      this.actionError.set(e as ApiError);
    } finally {
      this.busy.set(false);
    }
  }

  editLimit(l: TenantLimit): void {
    this.limitDraft.set({ kind: l.limitKind });
    this.limitValue = l.limitValue;
    this.limitUnit = l.unit ?? '';
    this.limitWarning = l.warningThreshold;
    this.limitErrors.set({});
  }

  async saveLimit(): Promise<void> {
    const errs: Record<string, string> = {};
    if (this.limitValue === null || this.limitValue === undefined || Number(this.limitValue) < 0 || Number.isNaN(Number(this.limitValue))) errs['limitValue'] = op.detail.limits.valueInvalid;
    if (!this.limitUnit.trim()) errs['unit'] = op.detail.limits.unitRequired;
    this.limitErrors.set(errs);
    if (Object.keys(errs).length) return;
    this.busy.set(true);
    try {
      this.limits.set(await this.api.put<TenantLimit[]>(`/operator/tenants/${this.id}/limits`, {
        limitKind: this.limitDraft()!.kind, limitValue: Number(this.limitValue), unit: this.limitUnit.trim(), warningThreshold: this.limitWarning === null || (this.limitWarning as unknown) === '' ? null : Number(this.limitWarning),
      }));
      this.limitDraft.set(null);
      this.saved.saved(op.detail.limits.saved);
    } catch (e) {
      const err = e as ApiError;
      if (err.kind === 'validation') this.limitErrors.set(err.fieldErrors());
      else this.actionError.set(err);
    } finally {
      this.busy.set(false);
    }
  }

  private async confirm(data: ConfirmData): Promise<string | boolean | undefined> {
    return firstValueFrom(this.dialog.open(ConfirmDialog, { data }).afterClosed());
  }

  private async post<T>(path: string, body: object, done: (r: T) => string): Promise<void> {
    this.busy.set(true);
    this.notice.set(null);
    this.actionError.set(null);
    try {
      const r = await this.api.post<T>(`/operator/tenants/${this.id}/${path}`, body);
      await this.load();
      this.notice.set(done(r));
      if (this.tab() !== 'status') await this.loadTab(this.tab());
    } catch (e) {
      this.actionError.set(e as ApiError);
    } finally {
      this.busy.set(false);
    }
  }

}
