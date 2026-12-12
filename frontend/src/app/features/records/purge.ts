import { StatusTracker, purgeTracker } from '../../shell/wizard/status-tracker';
import { wiz } from '../../core/strings/wizard';
import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { MatDialog } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { en, fmt } from '../../core/i18n';
import { rx } from '../../core/strings/records';
import { ConfirmData, ConfirmDialog, StateBanner } from '../../shell/ui';
import { Saved } from '../../shell/feedback';
import { SortHeader, SortState } from '../../shell/table/sort';
import { StatusBadge, Tone } from '../../shell/table/status-badge';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { FilterChip, FilterChips } from '../../shell/table/filter-chips';
import { SavedFilters } from '../../shell/table/saved-filters';
import { MainAction } from '../../shell/table/main-action';
import { FriendlyPipe } from '../../shell/when';
import { Pager, PurgePolicyView, PurgeRecordView, RecordTypeView, orDash, shortHash, slice, when } from './common';

const PURGE_STATUSES = ['draft', 'approved', 'suspended', 'withdrawn'];

export function purgeStatusLabel(k: string): string {
  return (en.purge as unknown as Record<string, string>)[k] ?? k;
}

export function purgeTone(k: string): Tone {
  return ({ draft: 'neutral', approved: 'success', suspended: 'warning', withdrawn: 'danger' } as Record<string, Tone>)[k] ?? 'neutral';
}

/** The stored criteria are JSON set by the retention engine; the standard one reads as the mockup wording. */
export function criteriaText(criteria: string): string {
  try {
    const c = JSON.parse(criteria) as { status?: string; held?: boolean };
    if (c.status === 'eligible_kept' && c.held === false) return en.purge.criteriaDefault;
  } catch {
    // shown as stored
  }
  return criteria;
}

function shortRef(id: string): string {
  return `DRY-${id.replace(/-/g, '').slice(-6).toUpperCase()}`;
}

/** scr-aud-purge-list (SCR-AUD-010). */
@Component({
  selector: 'ww-purge-list',
  imports: [FormsModule, RouterLink, StateBanner, Pager, MainAction, SortHeader, StatusBadge, ListFoot, EmptyState, FilterChips, SavedFilters, FriendlyPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/records/retention">{{ s.recNav.records }}</a></li><li aria-current="page">{{ s.purge.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ s.purge.title }}</h1><p class="ww-sub">{{ s.purge.intro }}</p></div>
      <ww-main-action [label]="s.purge.add" link="/records/purge/new" [disabledReason]="session.can('records.administer') ? '' : r.why.purgeAdd" />
    </div>
    @if (!session.can('records.administer') && !session.can('records.approve')) { <p class="ww-asof"><span class="ww-chip ww-chip--neutral">{{ s.common.readOnly }}</span></p> }
    <ww-state [error]="error()" [what]="s.purge.what" [whatData]="s.purge.whatData" [unavailableTitle]="s.purge.unavailableTitle" [unavailableBody]="s.purge.unavailableBody" (retry)="load()" />
    @if (loading()) {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ s.common.loading }}</div>
    } @else if (policies(); as all) {
      @if (all.length === 0) {
        <ww-empty-state [title]="s.purge.empty" [body]="s.purge.emptyBody">
          @if (session.can('records.administer')) { <a class="ww-btn ww-btn--primary" routerLink="/records/purge/new">{{ s.purge.add }}</a> }</ww-empty-state>
      } @else {
        <form class="ww-filters" role="search" [attr.aria-label]="s.purge.filterLabel" (ngSubmit)="apply()">
          <div class="ww-field"><label for="st">{{ s.purge.status }} <span class="ww-req">{{ s.common.optional }}</span></label>
            <select class="ww-select" id="st" name="st" [(ngModel)]="status"><option value="">{{ s.common.any }}</option>
              @for (k of statuses; track k) { <option [value]="k">{{ statusLabel(k) }}</option> }</select></div>
          <div class="ww-field"><label for="rt">{{ s.purge.recordType }} <span class="ww-req">{{ s.common.optional }}</span></label>
            <select class="ww-select" id="rt" name="rt" [(ngModel)]="recordType"><option value="">{{ s.common.any }}</option>
              @for (t of typeNames(); track t) { <option [value]="t">{{ t }}</option> }</select></div>
          <button class="ww-btn" type="submit">{{ s.common.apply }}</button>
          <ww-saved-filters listId="purge-policies" [current]="applied()" (apply)="applySaved($event)" />
        </form>
        <ww-filter-chips [chips]="chips()" (remove)="clearOne($event)" (clearAll)="clear()" />
        @if (rows().length === 0) {
          <ww-empty-state [title]="s.purge.noResults" [body]="s.audit.noResultsBody"><button type="button" class="ww-btn" (click)="clear()">{{ s.common.clear }}</button></ww-empty-state>
        } @else {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
            <caption class="ww-sr">{{ s.purge.caption }}</caption>
            <thead><tr><th wwSort="policy" [state]="sort" [label]="s.purge.policy" (sorted)="pageNo.set(1)"></th><th wwSort="recordType" [state]="sort" [label]="s.purge.recordType" (sorted)="pageNo.set(1)"></th>
              <th wwSort="criteria" [state]="sort" [label]="s.purge.criteria" (sorted)="pageNo.set(1)"></th><th wwSort="status" [state]="sort" [label]="s.purge.status" (sorted)="pageNo.set(1)"></th>
              <th wwSort="preview" [state]="sort" [label]="s.purge.preview" (sorted)="pageNo.set(1)"></th><th wwSort="approvedBy" [state]="sort" [label]="s.purge.approvedBy" (sorted)="pageNo.set(1)"></th>
              <th wwSort="approvedAt" [state]="sort" [label]="s.purge.approvedAt" (sorted)="pageNo.set(1)"></th></tr></thead>
            <tbody>@for (p of pageRows(); track p.id) {
              <tr><td><a class="ww-rec" [routerLink]="['/records/purge', p.id]">{{ p.reference }}</a></td><td>{{ p.recordTypeName }}</td><td>{{ criteria(p.criteria) }}</td>
                <td><ww-status-badge [label]="statusLabel(p.status)" [tone]="tone(p.status)" /></td>
                <td>{{ previewText(p) }}</td><td>{{ dash(p.approvedByName) }}</td>
                <td>@if (p.approvedAt) { <time [attr.datetime]="p.approvedAt" [title]="time(p.approvedAt)">{{ p.approvedAt | friendly }}</time> } @else { {{ s.rec.dash }} }</td></tr>
            }</tbody>
          </table></div>
          <ww-list-foot [shown]="pageRows().length" [total]="rows().length" [noun]="r.noun.purge" [filtered]="filtered()"><ww-pager [total]="rows().length" [(page)]="pageNo" /></ww-list-foot>
          <p class="ww-hint">{{ hint() }}</p>
        }
      }
    }
  `,
})
export class PurgeListPage implements OnInit {
  readonly s = en;
  readonly r = rx;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  readonly statuses = PURGE_STATUSES;
  readonly policies = signal<PurgePolicyView[] | null>(null);
  readonly loading = signal(true);
  readonly error = signal<ApiError | null>(null);
  readonly pageNo = signal(1);
  readonly appliedF = signal({ status: '', recordType: '' });
  /** Purge policies load whole: the table sorts in the browser (rule 9.3), most recently approved first. */
  readonly sort = new SortState('approvedAt', 'desc');
  status = '';
  recordType = '';

  readonly typeNames = computed(() => [...new Set((this.policies() ?? []).map((p) => p.recordTypeName))].sort());
  readonly rows = computed(() => {
    const a = this.appliedF();
    return this.sort.apply((this.policies() ?? []).filter((p) => (!a.status || p.status === a.status) && (!a.recordType || p.recordTypeName === a.recordType)), {
      policy: (p) => p.reference, recordType: (p) => p.recordTypeName, criteria: (p) => criteriaText(p.criteria), status: (p) => purgeStatusLabel(p.status),
      preview: (p) => p.preview?.wouldPurge ?? null, approvedBy: (p) => p.approvedByName, approvedAt: (p) => p.approvedAt,
    });
  });
  readonly pageRows = computed(() => slice(this.rows(), this.pageNo()));
  readonly chips = computed<FilterChip[]>(() => {
    const a = this.appliedF();
    const out: FilterChip[] = [];
    if (a.status) out.push({ key: 'status', label: fmt(en.audit.filterChip, { name: en.purge.status, value: purgeStatusLabel(a.status) }) });
    if (a.recordType) out.push({ key: 'recordType', label: fmt(en.audit.filterChip, { name: en.purge.recordType, value: a.recordType }) });
    return out;
  });
  readonly filtered = computed(() => this.chips().length > 0);
  readonly applied = computed(() => Object.fromEntries(Object.entries(this.appliedF()).filter(([, v]) => !!v)) as Record<string, string>);
  readonly hint = computed(() => fmt(en.purge.hint, { org: this.session.me()?.organization.name }));
  statusLabel = purgeStatusLabel;
  tone = purgeTone;
  criteria = criteriaText;
  dash = orDash;
  time = (v: string | null) => when(v);
  previewText = (p: PurgePolicyView) => (p.preview ? fmt(en.purge.previewCount, { count: p.preview.wouldPurge }) : en.purge.previewFirst);

  ngOnInit(): void {
    void this.load();
  }

  apply(): void {
    this.appliedF.set({ status: this.status, recordType: this.recordType });
    this.pageNo.set(1);
  }

  clear(): void {
    this.status = '';
    this.recordType = '';
    this.apply();
  }

  clearOne(key: string): void {
    if (key === 'status') this.status = '';
    if (key === 'recordType') this.recordType = '';
    this.apply();
  }

  applySaved(v: Record<string, string>): void {
    this.status = v['status'] ?? '';
    this.recordType = v['recordType'] ?? '';
    this.apply();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      this.policies.set(await this.api.get<PurgePolicyView[]>('/records/purge-policies'));
    } catch (e) {
      this.error.set(e as ApiError);
      this.policies.set(null);
    } finally {
      this.loading.set(false);
    }
  }
}

/** scr-aud-purge-add (SCR-AUD-011): saves a draft only; criteria are fixed by the retention engine. */
@Component({
  selector: 'ww-purge-add',
  imports: [FormsModule, RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/records/retention">{{ s.recNav.records }}</a></li><li><a routerLink="/records/purge">{{ s.purge.title }}</a></li><li aria-current="page">{{ s.purgeAdd.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1>{{ s.purgeAdd.title }}</h1><p class="ww-sub">{{ s.purgeAdd.intro }}</p></div></div>
    @if (summary()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ summary() }}</h2><p>{{ s.rec.fixBelow }}</p></div></div> }
    <ww-state [error]="actionError()" [what]="s.purgeAdd.what" [retryable]="false" />
    <form data-ww-form="purge-save" class="ww-form" (ngSubmit)="save()" novalidate>
      <div class="ww-field"><label for="org">{{ s.rec.organization }}</label><input class="ww-input" id="org" type="text" [value]="orgName()" readonly /></div>
      <div class="ww-field" [class.is-invalid]="err()['recordTypeId']"><label for="rt">{{ s.purge.recordType }} <span class="ww-req">{{ s.common.required }}</span></label>
        <select class="ww-select" id="rt" name="rt" [(ngModel)]="recordTypeId" aria-describedby="rt-e"><option value="">{{ s.purgeAdd.choose }}</option>
          @for (t of types(); track t.id) { <option [value]="t.id" [disabled]="!t.purgeSupported">{{ t.name }} @if (!t.purgeSupported) { {{ s.purgeAdd.notPurgeable }} }</option> }</select>
        @if (err()['recordTypeId']) { <span class="ww-error" id="rt-e">{{ err()['recordTypeId'] }}</span> }</div>
      <div class="ww-field"><label for="cr">{{ s.purge.criteria }}</label>
        <textarea class="ww-textarea" id="cr" readonly aria-describedby="cr-h" [value]="s.purge.criteriaDefault"></textarea><span class="ww-hint" id="cr-h">{{ s.purgeAdd.criteriaHint }}</span></div>
      <div class="ww-field"><label for="stt">{{ s.purge.status }}</label><input class="ww-input" id="stt" type="text" [value]="s.purgeAdd.statusDraft" readonly /></div>
      <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.purgeAdd.save }}</button><a class="ww-btn" routerLink="/records/purge">{{ s.common.cancel }}</a></div>
    </form>
  `,
})
export class PurgeAddPage implements OnInit {
  readonly s = en;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly saved = inject(Saved);
  readonly types = signal<RecordTypeView[]>([]);
  readonly err = signal<Record<string, string>>({});
  readonly summary = signal<string | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly busy = signal(false);
  readonly orgName = computed(() => this.session.me()?.organization.name ?? '');
  recordTypeId = '';

  async ngOnInit(): Promise<void> {
    try {
      this.types.set(await this.api.get<RecordTypeView[]>('/records/record-types'));
    } catch (e) {
      this.actionError.set(e as ApiError);
    }
  }

  async save(): Promise<void> {
    const e: Record<string, string> = this.recordTypeId ? {} : { recordTypeId: en.purgeAdd.typeRequired };
    this.err.set(e);
    this.summary.set(Object.keys(e).length ? fmt(en.rec.fieldsNeedAttention, { count: 1 }) : null);
    if (Object.keys(e).length) return;
    this.busy.set(true);
    this.actionError.set(null);
    try {
      const r = await this.api.post<{ id: string }>('/records/purge-policies', { recordTypeId: this.recordTypeId });
      this.saved.saved(fmt(rx.purgeDraftSaved, { type: this.types().find((t) => t.id === this.recordTypeId)?.name ?? '' }));
      await this.router.navigate(['/records/purge', r.id]);
    } catch (x) {
      const ex = x as ApiError;
      if (ex.kind === 'validation') {
        this.err.set(ex.fieldErrors());
        this.summary.set(fmt(en.rec.fieldsNeedAttention, { count: Object.keys(ex.fieldErrors()).length || 1 }));
      } else this.actionError.set(ex);
    } finally {
      this.busy.set(false);
    }
  }
}

/** scr-aud-purge-detail (SCR-AUD-012): dry run, approval by a second person, suspend, withdraw, execute and the purge records. */
@Component({
  selector: 'ww-purge-detail',
  imports: [RouterLink, StateBanner, Pager, StatusTracker],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/records/retention">{{ s.recNav.records }}</a></li><li><a routerLink="/records/purge">{{ s.purge.title }}</a></li><li aria-current="page">{{ policy()?.reference }}</li></ol></nav>
    @if (error(); as e) {
      @if (e.kind === 'not-found') {
        <div class="ww-empty"><h2>{{ s.common.notFound }}</h2><p>{{ s.rec.notFoundBody }}</p><a class="ww-btn" routerLink="/records/purge">{{ s.rec.back }}</a></div>
      } @else {
        <ww-state [error]="e" what="purge policy" [whatData]="s.purgeDetail.whatData" [unavailableTitle]="s.purgeDetail.unavailableTitle" [unavailableBody]="s.purge.unavailableBody" (retry)="load()" />
      }
    } @else if (policy(); as p) {
      <div class="ww-pagehead">
        <div><h1>{{ title() }}</h1><p class="ww-sub">{{ s.purgeDetail.intro }}</p></div>
        @if (admin() && p.status !== 'withdrawn') { <div class="ww-actions"><button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="preview(p)">{{ s.purgeDetail.runPreview }}</button></div> }
      </div>
      <!-- UX1 Standard 10.8/10.9: Draft and preview, Approved, Executed (from the purge run records); Suspended, Withdrawn as words -->
      <ww-status-tracker [steps]="tracker(p.status, records().length > 0)" [caption]="trackerCaption" />
      @if (!admin() && !approver()) { <p class="ww-asof"><span class="ww-chip ww-chip--neutral">{{ s.common.readOnly }}</span></p> }
      @if (p.status === 'withdrawn') {
        <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><div><h2>{{ s.purgeDetail.lockedTitle }}</h2><p>{{ lockedBody() }}</p></div></div>
      }
      @if (notice()) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ notice() }}</p></div> }
      <ww-state [error]="actionError()" what="change" (retry)="load()" />
      <div class="ww-tabs" role="navigation" [attr.aria-label]="s.purgeDetail.sections">
        <a href="#t-preview" (click)="jump($event, 't-preview')">{{ s.purgeDetail.tabPreview }}</a>
        <a href="#t-approval" (click)="jump($event, 't-approval')">{{ s.purgeDetail.tabApproval }}</a>
        <a href="#t-records" (click)="jump($event, 't-records')">{{ s.purgeDetail.tabRecords }}</a>
      </div>
      <div class="ww-card"><h2>{{ s.purgeDetail.card }}</h2>
        <dl class="ww-kv">
          <dt>{{ s.rec.organization }}</dt><dd>{{ session.me()?.organization?.name }}</dd>
          <dt>{{ s.purge.policy }}</dt><dd>{{ p.reference }}</dd>
          <dt>{{ s.purge.recordType }}</dt><dd>{{ p.recordTypeName }}</dd>
          <dt>{{ s.purge.criteria }}</dt><dd>{{ criteria(p.criteria) }}</dd>
          <dt>{{ s.purge.status }}</dt><dd><span class="ww-chip" [class]="'ww-chip ww-chip--' + tone(p.status)" data-testid="purge-status">{{ statusLabel(p.status) }}</span> {{ s.purgeDetail.statusOptions }}</dd>
          <dt>{{ s.purgeDetail.approvedByAt }}</dt><dd>{{ approvedText(p) }}</dd>
        </dl>
      </div>
      <div class="ww-card" id="t-preview" tabindex="-1"><h2>{{ s.purgeDetail.tabPreview }}</h2>
        @if (p.preview; as pv) {
          <dl class="ww-kv">
            <dt>{{ s.purgeDetail.previewResult }}</dt><dd>{{ wouldPurge(pv.wouldPurge) }}</dd>
            <dt>{{ s.purgeDetail.dryRunRef }}</dt><dd>{{ dryRun(pv.dryRunRef, pv.ranAt) }}</dd>
            <dt>{{ s.purgeDetail.ruleVersion }}</dt><dd>{{ pv.ruleVersion }}</dd>
          </dl>
          @if (pv.excludedByHold > 0) {
            <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span><div><h2>{{ heldTitle(pv.excludedByHold) }}</h2><p>{{ s.purgeDetail.heldBody }}</p></div></div>
          }
        } @else { <p class="ww-muted">{{ s.purgeDetail.noPreview }}</p> }
        @if (admin() && p.status !== 'withdrawn') { <p><button type="button" class="ww-btn" [disabled]="busy()" (click)="preview(p)">{{ s.purgeDetail.runPreview }}</button></p> }
      </div>
      <div class="ww-card" id="t-approval" tabindex="-1"><h2>{{ s.purgeDetail.tabApproval }}</h2>
        <dl class="ww-kv">
          <dt>{{ s.purgeDetail.approvalNeeds }}</dt><dd>{{ s.purgeDetail.approvalNeedsValue }}</dd>
          <dt>{{ s.purgeDetail.createdBy }}</dt><dd>{{ p.createdByName }}</dd>
          <dt>{{ s.purge.approvedBy }}</dt><dd>{{ p.approvedByName ?? s.purgeDetail.pending }}</dd>
        </dl>
        @if (p.status !== 'withdrawn') {
          <div class="ww-actions">
            @if (approver()) {
              @if (approveWhy(p); as why) { <button class="ww-btn" type="button" disabled aria-disabled="true" aria-describedby="ap-why">{{ s.purgeDetail.approve }}</button><span class="ww-btn-why" id="ap-why">{{ why }}</span> }
              @else { <button class="ww-btn ww-btn--primary" type="button" [disabled]="busy()" (click)="approve(p)">{{ s.purgeDetail.approve }}</button> }
            }
            @if (admin()) {
              @if (p.status !== 'suspended') { <button class="ww-btn" type="button" [disabled]="busy()" (click)="setStatus(p, 'suspended')">{{ s.purgeDetail.suspend }}</button> }
              <button class="ww-btn" type="button" [disabled]="busy()" (click)="setStatus(p, 'withdrawn')">{{ s.purgeDetail.withdraw }}</button>
              @if (p.status === 'approved') { <button class="ww-btn ww-btn--danger" type="button" [disabled]="busy()" (click)="execute(p)">{{ s.purgeDetail.execute }}</button> }
              @else { <button class="ww-btn" type="button" disabled aria-disabled="true" aria-describedby="ex-why">{{ s.purgeDetail.execute }}</button><span class="ww-btn-why" id="ex-why">{{ s.purgeDetail.executeWhy }}</span> }
            }
          </div>
        }
      </div>
      <div class="ww-card" id="t-records" tabindex="-1"><h2>{{ s.purgeDetail.tabRecords }}</h2>
        @if (records().length === 0) { <p class="ww-muted">{{ s.purgeDetail.noRecords }}</p> }
        @else {
          <div class="ww-tablewrap"><table class="ww-table">
            <caption class="ww-sr">{{ s.purgeDetail.recordsCaption }}</caption>
            <thead><tr><th scope="col">{{ s.purgeDetail.recordPolicy }}</th><th scope="col">{{ s.purge.recordType }}</th><th scope="col">{{ s.purgeDetail.countPurged }}</th><th scope="col">{{ s.purgeDetail.ruleVersion }}</th>
              <th scope="col">{{ s.purge.approvedBy }}</th><th scope="col">{{ s.purgeDetail.executedBy }}</th><th scope="col">{{ s.purgeDetail.executedAt }}</th><th scope="col">{{ s.purgeDetail.manifestHash }}</th><th scope="col">{{ s.purgeDetail.dryRunRef }}</th></tr></thead>
            <tbody>@for (r of recordsPage(); track r.id) {
              <tr><td>{{ p.reference }}</td><td>{{ r.recordTypeName }}</td><td>{{ r.recordsPurged }}</td><td>{{ r.ruleVersion }}</td><td>{{ r.approvedByName }}</td><td>{{ r.executedByName }}</td>
                <td>{{ time(r.executedAt) }}</td><td><code>{{ short(r.manifestHash) }}</code></td><td>{{ ref(r.dryRunRef) }}</td></tr>
            }</tbody>
          </table><ww-pager [total]="records().length" [(page)]="pageNo" /></div>
        }
      </div>
      <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><div><h2>{{ s.purgeDetail.backupsTitle }}</h2><p>{{ s.purgeDetail.backupsBody }}</p></div></div>
    } @else {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ s.common.loading }}</div>
    }
  `,
})
export class PurgeDetailPage implements OnInit {
  readonly tracker = purgeTracker;
  readonly trackerCaption = wiz.purgeCaption;
  readonly s = en;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly dialog = inject(MatDialog);
  readonly policy = signal<PurgePolicyView | null>(null);
  readonly records = signal<PurgeRecordView[]>([]);
  readonly error = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly notice = signal<string | null>(null);
  readonly busy = signal(false);
  readonly pageNo = signal(1);
  private id = '';

  readonly admin = computed(() => this.session.can('records.administer'));
  readonly approver = computed(() => this.session.can('records.approve'));
  readonly title = computed(() => fmt(en.purgeDetail.title, { ref: this.policy()?.reference ?? '' }));
  readonly lockedBody = computed(() => fmt(en.purgeDetail.lockedBody, { ref: this.policy()?.reference ?? '' }));
  readonly recordsPage = computed(() => slice(this.records(), this.pageNo()));
  statusLabel = purgeStatusLabel;
  tone = purgeTone;
  criteria = criteriaText;
  short = shortHash;
  ref = shortRef;
  time = (v: string | null) => when(v);
  approvedText = (p: PurgePolicyView) => (p.approvedByName ? fmt(en.purgeDetail.approvedValue, { name: p.approvedByName, time: when(p.approvedAt) }) : en.purgeDetail.notApproved);
  wouldPurge = (n: number) => fmt(en.purgeDetail.wouldPurge, { count: n });
  dryRun = (id: string, at: string) => fmt(en.purgeDetail.dryRunValue, { ref: shortRef(id), time: when(at) });
  heldTitle = (n: number) => fmt(en.purgeDetail.heldTitle, { count: n });

  /** Why approval is not available, or null when it is (mirrors the server's checks; the server still decides). */
  approveWhy(p: PurgePolicyView): string | null {
    if (p.status !== 'draft' && p.status !== 'suspended') return en.purgeDetail.approveWhyStatus;
    if (!p.preview) return en.purgeDetail.approveWhyPreview;
    if (p.createdBy === this.session.me()?.user.id) return en.purgeDetail.approveWhySelf;
    return null;
  }

  ngOnInit(): void {
    this.id = this.route.snapshot.paramMap.get('id') ?? '';
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const r = await this.api.get<{ policy: PurgePolicyView; records: PurgeRecordView[] }>(`/records/purge-policies/${this.id}`);
      this.policy.set(r.policy);
      this.records.set(r.records);
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }

  jump(ev: Event, id: string): void {
    ev.preventDefault();
    const el = document.getElementById(id);
    el?.scrollIntoView({ block: 'start' });
    el?.focus({ preventScroll: true });
  }

  async preview(p: PurgePolicyView): Promise<void> {
    await this.act(() => this.api.post(`/records/purge-policies/${p.id}/preview`), en.purgeDetail.previewed);
  }

  async approve(p: PurgePolicyView): Promise<void> {
    const ok = await this.confirm({
      title: fmt(en.purgeDetail.approveTitle, { ref: p.reference }), body: fmt(en.purgeDetail.approveBody, { count: p.preview?.wouldPurge ?? 0, type: p.recordTypeName }),
      records: [`${p.reference}: ${p.recordTypeName}`], confirmLabel: en.purgeDetail.approve,
    });
    if (ok) await this.act(() => this.api.post(`/records/purge-policies/${p.id}/approve`, { rowVersion: p.rowVersion }), en.purgeDetail.saved);
  }

  async setStatus(p: PurgePolicyView, status: 'suspended' | 'withdrawn'): Promise<void> {
    const suspend = status === 'suspended';
    const reason = await this.confirm({
      title: fmt(suspend ? en.purgeDetail.suspendTitle : en.purgeDetail.withdrawTitle, { ref: p.reference }), body: suspend ? en.purgeDetail.suspendBody : en.purgeDetail.withdrawBody,
      records: [`${p.reference}: ${p.recordTypeName}`], confirmLabel: suspend ? en.purgeDetail.suspend : en.purgeDetail.withdraw, danger: !suspend, reasonLabel: en.common.reason,
    });
    if (typeof reason === 'string') await this.act(() => this.api.post(`/records/purge-policies/${p.id}/status`, { status, reason }), en.purgeDetail.saved);
  }

  async execute(p: PurgePolicyView): Promise<void> {
    const ok = await this.confirm({
      title: fmt(en.purgeDetail.executeTitle, { ref: p.reference }),
      body: fmt(en.purgeDetail.executeBody, { count: p.preview?.wouldPurge ?? 0, type: p.recordTypeName, v: p.preview?.ruleVersion ?? '' }),
      records: [`${p.reference}: ${p.recordTypeName}`], confirmLabel: en.purgeDetail.execute, danger: true,
    });
    if (!ok) return;
    let purged = 0;
    await this.act(async () => { purged = (await this.api.post<PurgeRecordView>(`/records/purge-policies/${p.id}/execute`)).recordsPurged; }, null);
    if (!this.actionError()) this.notice.set(fmt(en.purgeDetail.executed, { count: purged }));
  }

  private confirm(data: ConfirmData): Promise<string | boolean | undefined> {
    return firstValueFrom(this.dialog.open(ConfirmDialog, { data, width: '520px' }).afterClosed());
  }

  private async act(call: () => Promise<unknown>, notice: string | null): Promise<void> {
    this.busy.set(true);
    this.actionError.set(null);
    this.notice.set(null);
    try {
      await call();
      this.notice.set(notice);
      await this.load();
    } catch (e) {
      this.actionError.set(e as ApiError);
    } finally {
      this.busy.set(false);
    }
  }
}
