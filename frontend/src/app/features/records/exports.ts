import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { en, fmt } from '../../core/i18n';
import { rx } from '../../core/strings/records';
import { r5 } from '../../core/strings/records-r5';
import { StateBanner } from '../../shell/ui';
import { DirtyTracker } from '../../shell/dirty';
import { SortHeader, SortState } from '../../shell/table/sort';
import { StatusBadge, Tone } from '../../shell/table/status-badge';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { FilterChip, FilterChips } from '../../shell/table/filter-chips';
import { SavedFilters } from '../../shell/table/saved-filters';
import { MainAction } from '../../shell/table/main-action';
import { FriendlyPipe } from '../../shell/when';
import { EXPORTABLE_TYPES, ExportView, HashCheck, Pager, entityText, isUuid, orDash, slice, when } from './common';

export const EXPORT_KINDS = ['single_record', 'audit_packet', 'tenant_full'] as const;
export type ExportKind = (typeof EXPORT_KINDS)[number];

export function kindLabel(k: string): string {
  return (en.exports as unknown as Record<string, string>)[k] ?? k;
}

export function formatsText(formats: string[]): string {
  if (formats.includes('readable') && formats.includes('electronic')) return en.exports.both;
  return formats.map((f) => (f === 'readable' ? en.exports.readable : f === 'electronic' ? en.exports.electronic : f)).join(', ') || en.rec.dash;
}

export function chainChip(result: string): { tone: Tone; label: string } {
  if (result === 'intact') return { tone: 'success', label: en.exports.chainIntact };
  if (result === 'break_found') return { tone: 'danger', label: en.exports.chainBreak };
  if (result === 'pending') return { tone: 'neutral', label: en.exports.chainPending };
  return { tone: 'warning', label: en.exports.chainNotVerified };
}

/** scr-aud-export-list (SCR-AUD-013): manifests with download and hash verification (PLT-24 AC5). */
@Component({
  selector: 'ww-export-list',
  imports: [FormsModule, RouterLink, StateBanner, Pager, MainAction, SortHeader, StatusBadge, ListFoot, EmptyState, FilterChips, SavedFilters, FriendlyPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/records/retention">{{ s.recNav.records }}</a></li><li aria-current="page">{{ s.exports.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ s.exports.title }}</h1><p class="ww-sub">{{ s.exports.intro }}</p></div>
      <ww-main-action [label]="s.exports.request" link="/records/exports/new" />
    </div>
    <p class="ww-asof">{{ s.exports.roleNote }}</p>
    @if (notice()) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ notice() }}</p></div> }
    @if (check(); as c) {
      @if (c.result.passed) {
        <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><div><h2>{{ s.exports.passedTitle }}</h2><p>{{ passedBody(c.ref, c.result) }}</p></div></div>
      } @else {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ s.exports.mismatchTitle }}</h2><p>{{ mismatchBody(c.ref, c.result) }}</p>
          <div class="ww-actions"><a class="ww-btn" routerLink="/records/exports/new">{{ s.exports.request }}</a></div></div></div>
      }
    }
    <ww-state [error]="actionError()" what="hash check" [retryable]="false" />
    <form class="ww-filters" role="search" [attr.aria-label]="s.exports.filterLabel" (ngSubmit)="apply()">
      <div class="ww-field"><label for="k">{{ s.exports.kind }} <span class="ww-req">{{ s.common.optional }}</span></label>
        <select class="ww-select" id="k" name="k" [(ngModel)]="kind"><option value="">{{ s.common.any }}</option>
          @for (k of kinds; track k) { <option [value]="k">{{ label(k) }}</option> }</select></div>
      <div class="ww-field"><label for="d1">{{ s.exports.from }} <span class="ww-req">{{ s.common.optional }}</span></label><input class="ww-input" id="d1" name="d1" type="date" [(ngModel)]="from" /></div>
      <div class="ww-field"><label for="d2">{{ s.exports.to }} <span class="ww-req">{{ s.common.optional }}</span></label><input class="ww-input" id="d2" name="d2" type="date" [(ngModel)]="to" /></div>
      <button class="ww-btn" type="submit">{{ s.common.apply }}</button>
      <ww-saved-filters listId="exports" [current]="applied()" (apply)="applySaved($event)" />
    </form>
    <ww-filter-chips [chips]="chips()" (remove)="clearOne($event)" (clearAll)="clear()" />
    <ww-state [error]="error()" [what]="s.exports.what" [whatData]="s.exports.whatData" [unavailableTitle]="s.exports.unavailableTitle" [unavailableBody]="s.exports.unavailableBody" (retry)="load()" />
    @if (loading()) {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ s.common.loading }}</div>
    } @else if (exports(); as all) {
      @if (cutText(); as cut) { <p class="ww-hint" role="status" data-testid="exports-cut">{{ cut }}</p> }
      @if (all.length === 0 && !filtered()) {
        <ww-empty-state [title]="s.exports.empty" [body]="s.exports.emptyBody"><a class="ww-btn ww-btn--primary" routerLink="/records/exports/new">{{ s.exports.request }}</a></ww-empty-state>
      } @else if (rows().length === 0) {
        <ww-empty-state [title]="s.exports.noResults" [body]="s.audit.noResultsBody"><button type="button" class="ww-btn" (click)="clear()">{{ s.common.clear }}</button></ww-empty-state>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ s.exports.caption }}</caption>
          <thead><tr><th wwSort="manifest" [state]="sort" [label]="s.exports.manifest" (sorted)="pageNo.set(1)"></th><th wwSort="kind" [state]="sort" [label]="s.exports.kind" (sorted)="pageNo.set(1)"></th>
            <th wwSort="scope" [state]="sort" [label]="s.exports.scope" (sorted)="pageNo.set(1)"></th><th wwSort="requestedBy" [state]="sort" [label]="s.exports.requestedBy" (sorted)="pageNo.set(1)"></th>
            <th wwSort="requestedAt" [state]="sort" [label]="s.exports.requestedAt" (sorted)="pageNo.set(1)"></th><th wwSort="completedAt" [state]="sort" [label]="s.exports.completedAt" (sorted)="pageNo.set(1)"></th>
            <th wwSort="schema" [state]="sort" [label]="s.exports.schema" (sorted)="pageNo.set(1)"></th><th wwSort="rows" [state]="sort" [label]="s.exports.rows" (sorted)="pageNo.set(1)"></th>
            <th wwSort="files" [state]="sort" [label]="s.exports.files" (sorted)="pageNo.set(1)"></th><th wwSort="formats" [state]="sort" [label]="s.exports.formats" (sorted)="pageNo.set(1)"></th>
            <th wwSort="chain" [state]="sort" [label]="s.exports.chain" (sorted)="pageNo.set(1)"></th><th wwSort="retention" [state]="sort" [label]="s.exports.retention" (sorted)="pageNo.set(1)"></th>
            <th wwSort="deliveredTo" [state]="sort" [label]="s.exports.deliveredTo" (sorted)="pageNo.set(1)"></th><th scope="col"><span class="ww-sr">{{ s.common.actions }}</span></th></tr></thead>
          <tbody>@for (x of pageRows(); track x.id) {
            <tr>
              <td>{{ x.reference }}</td><td>{{ label(x.kind) }}</td><td>{{ x.scopeSummary }}</td><td>{{ x.requestedByName }}</td>
              <td><time [attr.datetime]="x.requestedAt" [title]="time(x.requestedAt)">{{ x.requestedAt | friendly }}</time></td>
              <td>@if (x.completedAt) { <time [attr.datetime]="x.completedAt" [title]="time(x.completedAt)">{{ x.completedAt | friendly }}</time> } @else { {{ s.rec.dash }} }</td>
              <td>{{ x.schemaVersion }}</td><td>{{ dash(x.rowCount) }}</td><td>{{ dash(x.fileCount) }}</td><td>{{ formats(x.formats) }}</td>
              <td><ww-status-badge [label]="chain(x.chainResult).label" [tone]="chain(x.chainResult).tone" /></td>
              <td>{{ dash(x.retentionSummary) }}</td><td>{{ x.deliveredTo ?? x.requestedByName }}</td>
              <td><div class="ww-rowact">
                @if (x.outputFileId) {
                  <a class="ww-btn" [href]="downloadUrl(x)" download>{{ s.exports.download }}</a>
                  <button type="button" class="ww-btn" [disabled]="checking() === x.id" (click)="verify(x)">{{ checking() === x.id ? s.exports.verifying : s.exports.verify }}</button>
                } @else {
                  <ww-status-badge [label]="jobLabel(x.jobStatus)" [tone]="x.jobStatus === 'failed' ? 'danger' : 'info'" />
                  <!-- R6d PLT-41 AC5: a complete export runs as a background job; open it in the job monitor -->
                  @if (x.jobId && canSeeJobs) { <a class="ww-btn" routerLink="/admin/jobs" [queryParams]="{ kind: 'tenant_full_export' }" [attr.data-job]="x.jobId">{{ s.exports.openJob }}</a> }
                }
              </div></td>
            </tr>
          }</tbody>
        </table></div>
        <ww-list-foot [shown]="pageRows().length" [total]="rows().length" [noun]="r.noun.exports" [filtered]="filtered()"><ww-pager [total]="rows().length" [(page)]="pageNo" /></ww-list-foot>
        <p class="ww-hint">{{ hint() }}</p>
      }
    }
  `,
})
export class ExportListPage implements OnInit {
  readonly s = en;
  readonly r = rx;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  readonly kinds = [...EXPORT_KINDS];
  readonly canSeeJobs = this.session.can('organization.view'); // R6d PLT-41 AC5
  readonly exports = signal<ExportView[] | null>(null);
  /** Run 13 R5 F1112: the server's cap when the list is cut, else null. */
  readonly cutAt = signal<number | null>(null);
  readonly cutText = computed(() => (this.cutAt() === null ? null : fmt(r5.exportsCut, { n: this.cutAt() })));
  readonly loading = signal(true);
  readonly error = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly check = signal<{ ref: string; result: HashCheck } | null>(null);
  readonly checking = signal<string | null>(null);
  readonly notice = signal<string | null>(null);
  readonly appliedF = signal({ kind: '', from: '', to: '' });
  readonly pageNo = signal(1);
  /** Exports load whole: the table sorts in the browser (rule 9.3), newest request first. */
  readonly sort = new SortState('requestedAt', 'desc');
  kind = '';
  from = '';
  to = '';

  /** The API filters by kind; the requested-at date range is applied here (the list endpoint takes no dates). */
  readonly rows = computed(() => {
    const { from, to } = this.appliedF();
    return this.sort.apply((this.exports() ?? []).filter((x) => (!from || x.requestedAt.slice(0, 10) >= from) && (!to || x.requestedAt.slice(0, 10) <= to)), {
      manifest: (x) => x.reference, kind: (x) => kindLabel(x.kind), scope: (x) => x.scopeSummary, requestedBy: (x) => x.requestedByName, requestedAt: (x) => x.requestedAt,
      completedAt: (x) => x.completedAt, schema: (x) => x.schemaVersion, rows: (x) => x.rowCount, files: (x) => x.fileCount, formats: (x) => formatsText(x.formats),
      chain: (x) => chainChip(x.chainResult).label, retention: (x) => x.retentionSummary, deliveredTo: (x) => x.deliveredTo ?? x.requestedByName,
    });
  });
  readonly pageRows = computed(() => slice(this.rows(), this.pageNo()));
  readonly chips = computed<FilterChip[]>(() => {
    const a = this.appliedF();
    const out: FilterChip[] = [];
    const add = (key: string, name: string, value: string) => { if (value) out.push({ key, label: fmt(en.audit.filterChip, { name, value }) }); };
    add('kind', en.exports.kind, a.kind ? kindLabel(a.kind) : '');
    add('from', en.exports.from, a.from);
    add('to', en.exports.to, a.to);
    return out;
  });
  readonly filtered = computed(() => this.chips().length > 0);
  readonly applied = computed(() => Object.fromEntries(Object.entries(this.appliedF()).filter(([, v]) => !!v)) as Record<string, string>);
  readonly hint = computed(() => fmt(en.exports.hint, { org: this.session.me()?.organization.name }));
  label = kindLabel;
  formats = formatsText;
  chain = chainChip;
  dash = orDash;
  time = (v: string | null) => when(v);
  jobLabel = (s: string) => (s === 'failed' ? en.exports.jobFailed : s === 'running' ? en.exports.jobRunning : en.exports.jobQueued);
  downloadUrl = (x: ExportView) => `/api/v1/exports/${x.id}/download`;
  passedBody = (ref: string, r: HashCheck) => fmt(en.exports.passedBody, { ref, count: r.filesChecked });
  mismatchBody = (ref: string, r: HashCheck) => fmt(en.exports.mismatchBody, { ref, detail: r.mismatches.join(' ') });

  ngOnInit(): void {
    const ref = this.route.snapshot.queryParamMap.get('requested');
    if (ref) this.notice.set(fmt(en.exportAdd.requested, { ref }));
    void this.load();
  }

  apply(): void {
    this.appliedF.set({ kind: this.kind, from: this.from, to: this.to });
    this.pageNo.set(1);
    void this.load();
  }

  clear(): void {
    this.kind = '';
    this.from = '';
    this.to = '';
    this.apply();
  }

  clearOne(key: string): void {
    if (key === 'kind') this.kind = '';
    if (key === 'from') this.from = '';
    if (key === 'to') this.to = '';
    this.apply();
  }

  applySaved(v: Record<string, string>): void {
    this.kind = v['kind'] ?? '';
    this.from = v['from'] ?? '';
    this.to = v['to'] ?? '';
    this.apply();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      // Run 13 R5 FX13-4 F1112, Run 13 Gate 4 (relay item 3): the list is a bare array; a cut list says so in X-Truncated and X-Truncated-At
      const res = await this.api.getWithHeaders<ExportView[]>('/exports', { kind: this.appliedF().kind });
      const items = Array.isArray(res.body) ? res.body : [];
      const cutAt = Number(res.header('X-Truncated-At'));
      this.exports.set(items);
      this.cutAt.set(res.header('X-Truncated') === 'true' ? (Number.isFinite(cutAt) && cutAt > 0 ? cutAt : items.length) : null);
    } catch (e) {
      this.error.set(e as ApiError);
      this.exports.set(null);
      this.cutAt.set(null);
    } finally {
      this.loading.set(false);
    }
  }

  async verify(x: ExportView): Promise<void> {
    this.checking.set(x.id);
    this.actionError.set(null);
    this.check.set(null);
    try {
      this.check.set({ ref: x.reference, result: await this.api.post<HashCheck>(`/exports/${x.id}/verify`) });
    } catch (e) {
      this.actionError.set(e as ApiError);
    } finally {
      this.checking.set(null);
    }
  }
}

/** The request-export form's values. */
export interface ExportDraft {
  kind: ExportKind | '';
  entityType: string;
  entityId: string;
  from: string;
  to: string;
  readable: boolean;
  electronic: boolean;
  deliveredTo: string;
}

export function validateExport(d: ExportDraft): Record<string, string> {
  const e: Record<string, string> = {};
  if (!d.kind) e['kind'] = en.exportAdd.kindRequired;
  if (d.kind === 'single_record') {
    if (!d.entityType || !d.entityId.trim()) e['entityId'] = en.exportAdd.recordRequired;
    else if (!isUuid(d.entityId)) e['entityId'] = en.rec.uuidInvalid;
  }
  if (d.kind === 'audit_packet') {
    if (!d.from || !d.to) e['from'] = en.exportAdd.rangeRequired;
    else if (d.to < d.from) e['from'] = en.exportAdd.dateOrder;
  }
  if (!d.readable && !d.electronic) e['formats'] = en.exportAdd.formatRequired;
  return e;
}

/** scr-aud-export-add (SCR-AUD-014): single record with audit trail, audit packet, or the complete tenant export. */
@Component({
  selector: 'ww-export-add',
  imports: [FormsModule, RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/records/retention">{{ s.recNav.records }}</a></li><li><a routerLink="/records/exports">{{ s.exports.title }}</a></li><li aria-current="page">{{ s.exportAdd.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1>{{ s.exportAdd.title }}</h1><p class="ww-sub">{{ s.exportAdd.intro }}</p></div></div>
    <p class="ww-asof">{{ s.exportAdd.roleNote }}</p>
    @if (prefilled()) {
      <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><div><h2>{{ prefilledTitle() }}</h2><p>{{ s.exportAdd.prefilledBody }}</p></div></div>
    }
    @if (summary()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ summary() }}</h2><p>{{ s.rec.fixBelow }}</p></div></div> }
    <ww-state [error]="actionError()" [what]="s.exportAdd.what" [retryable]="false" />
    <form data-ww-form="exports-submit" class="ww-form" (ngSubmit)="submit()" novalidate>
      <fieldset class="ww-fieldset" [class.is-invalid]="err()['kind']"><legend>{{ s.exportAdd.kindLegend }}</legend>
        @for (k of kinds; track k) {
          <div class="ww-radio"><input type="radio" name="k" [id]="'k-' + k" [value]="k" [(ngModel)]="d.kind" /><label [for]="'k-' + k">{{ label(k) }}</label></div>
        }
        <div class="ww-radio"><input type="radio" name="k" id="k-diag" disabled /><label for="k-diag">{{ s.exportAdd.diagnosticNote }}</label></div>
        @if (err()['kind']) { <span class="ww-error">{{ err()['kind'] }}</span> }
      </fieldset>
      <div class="ww-field"><label for="org">{{ s.rec.organization }}</label><input class="ww-input" id="org" type="text" [value]="orgName()" readonly /></div>
      <fieldset class="ww-fieldset" [class.is-invalid]="err()['entityId'] || err()['from']"><legend>{{ s.exportAdd.scopeLegend }}</legend>
        <p class="ww-hint">{{ s.exportAdd.scopeHint }}</p>
        @switch (d.kind) {
          @case ('single_record') {
            <div class="ww-field"><label for="et">{{ s.exportAdd.recordType }} <span class="ww-req">{{ s.common.required }}</span></label>
              <select class="ww-select" id="et" name="et" [(ngModel)]="d.entityType"><option value="">{{ s.purgeAdd.choose }}</option>
                @for (t of types; track t) { <option [value]="t">{{ entity(t) }}</option> }</select></div>
            <div class="ww-field" [class.is-invalid]="err()['entityId']"><label for="eid">{{ s.exportAdd.recordId }} <span class="ww-req">{{ s.common.required }}</span></label>
              <input class="ww-input" id="eid" name="eid" type="text" [(ngModel)]="d.entityId" aria-describedby="eid-h eid-e" />
              <span class="ww-hint" id="eid-h">{{ s.exportAdd.recordIdHint }}</span>
              @if (err()['entityId']) { <span class="ww-error" id="eid-e">{{ err()['entityId'] }}</span> }</div>
          }
          @case ('audit_packet') {
            <div class="ww-field" [class.is-invalid]="err()['from']"><label for="xf">{{ s.exportAdd.from }} <span class="ww-req">{{ s.common.required }}</span></label>
              <input class="ww-input" id="xf" name="xf" type="date" [(ngModel)]="d.from" aria-describedby="xf-e" />
              @if (err()['from']) { <span class="ww-error" id="xf-e">{{ err()['from'] }}</span> }</div>
            <div class="ww-field"><label for="xt">{{ s.exportAdd.to }} <span class="ww-req">{{ s.common.required }}</span></label>
              <input class="ww-input" id="xt" name="xt" type="date" [(ngModel)]="d.to" /></div>
          }
          @case ('tenant_full') {
            <div class="ww-field"><label for="sc">{{ s.exports.scope }}</label><input class="ww-input" id="sc" type="text" [value]="s.exportAdd.whole" readonly /></div>
          }
        }
      </fieldset>
      <fieldset class="ww-fieldset" [class.is-invalid]="err()['formats']"><legend>{{ s.exportAdd.formatsLegend }}</legend>
        <div class="ww-check"><input type="checkbox" id="f1" name="f1" [(ngModel)]="d.readable" /><label for="f1">{{ s.exportAdd.readable }}</label></div>
        <div class="ww-check"><input type="checkbox" id="f2" name="f2" [(ngModel)]="d.electronic" /><label for="f2">{{ s.exportAdd.electronic }}</label></div>
        @if (err()['formats']) { <span class="ww-error">{{ err()['formats'] }}</span> }
      </fieldset>
      <div class="ww-field"><label for="dl">{{ s.exportAdd.deliveredTo }} <span class="ww-req">{{ s.common.optional }}</span></label>
        <input class="ww-input" id="dl" name="dl" type="text" maxlength="320" [(ngModel)]="d.deliveredTo" aria-describedby="dl-h" /><span class="ww-hint" id="dl-h">{{ s.exportAdd.deliveredHint }}</span></div>
      <div class="ww-field"><label for="rb">{{ s.exportAdd.requestedBy }}</label><input class="ww-input" id="rb" type="text" [value]="session.me()?.user?.name ?? ''" readonly /></div>
      <p class="ww-hint">{{ s.exportAdd.setLater }}</p>
      <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? s.exportAdd.requesting : s.exports.request }}</button><a class="ww-btn" routerLink="/records/exports">{{ s.common.cancel }}</a></div>
    </form>
  `,
})
export class ExportAddPage implements OnInit {
  readonly s = en;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly dirty = inject(DirtyTracker);
  readonly kinds = [...EXPORT_KINDS];
  readonly types = EXPORTABLE_TYPES;
  readonly err = signal<Record<string, string>>({});
  readonly summary = signal<string | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly busy = signal(false);
  readonly prefilled = signal<{ type: string; id: string } | null>(null);
  readonly orgName = computed(() => this.session.me()?.organization.name ?? '');
  readonly prefilledTitle = computed(() => { const p = this.prefilled(); return p ? fmt(en.exportAdd.prefilledTitle, { type: entityText(p.type), id: p.id }) : ''; });
  d: ExportDraft = { kind: 'tenant_full', entityType: '', entityId: '', from: '', to: '', readable: true, electronic: true, deliveredTo: '' };
  label = kindLabel;
  entity = entityText;

  ngOnInit(): void {
    const q = this.route.snapshot.queryParamMap;
    const type = q.get('entityType');
    const id = q.get('entityId');
    const kind = q.get('kind');
    if (type && id && EXPORTABLE_TYPES.includes(type)) {
      this.d.kind = 'single_record';
      this.d.entityType = type;
      this.d.entityId = id;
      this.prefilled.set({ type, id });
    } else if (kind && (EXPORT_KINDS as readonly string[]).includes(kind)) this.d.kind = kind as ExportKind;
  }

  async submit(): Promise<void> {
    const e = validateExport(this.d);
    this.err.set(e);
    this.summary.set(Object.keys(e).length ? fmt(en.rec.fieldsNeedAttention, { count: Object.keys(e).length }) : null);
    if (Object.keys(e).length) return;
    const d = this.d;
    this.busy.set(true);
    this.actionError.set(null);
    try {
      const r = await this.api.post<{ id: string }>('/exports', {
        kind: d.kind, entityType: d.kind === 'single_record' ? d.entityType : null, entityId: d.kind === 'single_record' ? d.entityId.trim() : null,
        from: d.kind === 'audit_packet' ? d.from : null, to: d.kind === 'audit_packet' ? d.to : null,
        formats: [...(d.readable ? ['readable'] : []), ...(d.electronic ? ['electronic'] : [])], deliveredTo: d.deliveredTo.trim() || null,
      });
      const view = await this.api.get<ExportView>(`/exports/${r.id}`);
      // the save is confirmed by the list's "Export ... requested." banner (asserted by the Run 1 E2E), so no second
      // announcement: only the unsaved state is cleared before leaving (rule 9.10)
      this.dirty.saved(); // review M2: only the form just used
      await this.router.navigate(['/records/exports'], { queryParams: { requested: view.reference } });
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
