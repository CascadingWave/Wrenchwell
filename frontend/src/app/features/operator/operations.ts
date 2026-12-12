import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { en, fmt } from '../../core/i18n';
import { op } from '../../core/strings/operator';
import { StateBanner } from '../../shell/ui';
import { SortHeader, SortState } from '../../shell/table/sort';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { FilterChip, FilterChips } from '../../shell/table/filter-chips';
import { FriendlyPipe } from '../../shell/when';
import { Pager, slice } from '../records/common';
import { OperatorStatus, utc } from './operator-core';
import { OpsItem } from './tenants';

/** scr-plt-opsregister-list (SCR-PLT-015): read-only register; operations are run by documented commands (A18). */
@Component({
  selector: 'ww-op-operations',
  imports: [FormsModule, RouterLink, StateBanner, Pager, OperatorStatus, SortHeader, ListFoot, EmptyState, FilterChips, FriendlyPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/operator/tenants">{{ s.tenants.crumb }}</a></li><li aria-current="page">{{ s.operations.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1>{{ s.operations.title }}</h1><p class="ww-sub">{{ s.operations.intro }} <span class="ww-chip ww-chip--neutral">{{ e.common.readOnly }}</span></p></div></div>
    <ww-state [error]="error()" [what]="s.operations.what" [whatData]="s.operations.whatData" [unavailableTitle]="s.operations.unavailableTitle" [unavailableBody]="s.tenants.unavailableBody" (retry)="load()" />
    @if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading">{{ e.common.loading }}</div></div>
    } @else if (items(); as all) {
      <form class="ww-filters" role="search" [attr.aria-label]="s.operations.filterLabel" (ngSubmit)="apply()">
        <div class="ww-field"><label for="fk">{{ s.operations.kind }}</label><select class="ww-select" id="fk" name="fk" [(ngModel)]="kind"><option value="">{{ e.common.any }}</option>
          @for (k of kinds; track k) { <option [value]="k">{{ s.operations.kinds[k] }}</option> }</select></div>
        <div class="ww-field"><label for="fs">{{ s.operations.scope }}</label><select class="ww-select" id="fs" name="fs" [(ngModel)]="scope"><option value="">{{ e.common.any }}</option>
          <option value="installation">{{ s.operations.scopes['installation'] }}</option><option value="organization">{{ s.operations.scopes['organization'] }}</option></select></div>
        <div class="ww-field"><label for="fo">{{ s.operations.outcome }}</label><select class="ww-select" id="fo" name="fo" [(ngModel)]="outcome"><option value="">{{ e.common.any }}</option>
          @for (o of outcomes; track o) { <option [value]="o">{{ s.operations.outcomes[o] }}</option> }</select></div>
        <button class="ww-btn" type="submit">{{ e.common.apply }}</button>
      </form>
      <ww-filter-chips [chips]="chips()" (remove)="clearOne($event)" (clearAll)="clear()" />
      @if (all.length === 0 && !filtered()) {
        <ww-empty-state [title]="s.operations.empty" [body]="s.operations.emptyBody" />
      } @else if (all.length === 0) {
        <ww-empty-state [title]="s.operations.noResults" [body]="s.tenants.noResultsBody"><button type="button" class="ww-btn" (click)="clear()">{{ e.common.clear }}</button></ww-empty-state>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ s.operations.caption }}</caption>
          <thead><tr><th wwSort="kind" [state]="sort" [label]="s.operations.kind" (sorted)="pageNo.set(1)"></th><th wwSort="scope" [state]="sort" [label]="s.operations.scope" (sorted)="pageNo.set(1)"></th>
            <th wwSort="started" [state]="sort" [label]="s.operations.started" (sorted)="pageNo.set(1)"></th><th wwSort="outcome" [state]="sort" [label]="s.operations.outcome" (sorted)="pageNo.set(1)"></th>
            <th wwSort="by" [state]="sort" [label]="s.operations.by" (sorted)="pageNo.set(1)"></th><th wwSort="note" [state]="sort" [label]="s.operations.note" (sorted)="pageNo.set(1)"></th>
            <th wwSort="checksum" [state]="sort" [label]="s.operations.checksum" (sorted)="pageNo.set(1)"></th></tr></thead>
          <tbody>@for (i of pageRows(); track i.id) {
            <tr><td>{{ s.operations.kinds[i.kind] ?? i.kind }}</td><td>{{ i.organizationName ?? s.operations.scopes[i.scope] }}</td>
              <td><time [attr.datetime]="i.startedAt" [title]="time(i.startedAt)">{{ i.startedAt | friendly }}</time></td>
              <td><ww-op-status [status]="i.outcome" [label]="s.operations.outcomes[i.outcome] ?? i.outcome" /></td><td>{{ i.performedBy }}</td><td>{{ i.note ?? dash }}</td><td>{{ checksum(i.checksum) }}</td></tr>
          }</tbody>
        </table></div>
        <ww-list-foot [shown]="pageRows().length" [total]="all.length" [noun]="s.list.operations" [filtered]="filtered()" [showZone]="false"><span>{{ s.list.zone }}</span><ww-pager [total]="all.length" [(page)]="pageNo" /></ww-list-foot>
      }
      <p class="ww-asof">{{ lastPassed() }} {{ s.operations.byCommand }}</p>
    }
  `,
})
export class OpsRegisterPage implements OnInit {
  readonly e = en;
  readonly s = op;
  private readonly api = inject(Api);
  readonly kinds = ['upgrade', 'backup', 'restore', 'restore_test'];
  readonly outcomes = ['succeeded', 'failed', 'passed', 'refused'];
  readonly items = signal<OpsItem[] | null>(null);
  readonly last = signal<string | null>(null);
  readonly loading = signal(true);
  readonly error = signal<ApiError | null>(null);
  readonly pageNo = signal(1);
  readonly appliedF = signal({ kind: '', scope: '', outcome: '' });
  /** The register loads whole: the table sorts in the browser (rule 9.3), newest operation first. */
  readonly sort = new SortState('started', 'desc');
  readonly sorted = computed(() => this.sort.apply(this.items() ?? [], {
    kind: (i) => op.operations.kinds[i.kind] ?? i.kind, scope: (i) => i.organizationName ?? op.operations.scopes[i.scope], started: (i) => i.startedAt,
    outcome: (i) => op.operations.outcomes[i.outcome] ?? i.outcome, by: (i) => i.performedBy, note: (i) => i.note, checksum: (i) => i.checksum,
  }));
  readonly pageRows = computed(() => slice(this.sorted(), this.pageNo()));
  /** Applied filters as chips with Clear all (rule 9.6); the console keeps no saved filters (Orchestrator fork F6). */
  readonly chips = computed<FilterChip[]>(() => {
    const a = this.appliedF();
    const out: FilterChip[] = [];
    if (a.kind) out.push({ key: 'kind', label: fmt(en.audit.filterChip, { name: op.operations.kind, value: op.operations.kinds[a.kind] ?? a.kind }) });
    if (a.scope) out.push({ key: 'scope', label: fmt(en.audit.filterChip, { name: op.operations.scope, value: op.operations.scopes[a.scope] ?? a.scope }) });
    if (a.outcome) out.push({ key: 'outcome', label: fmt(en.audit.filterChip, { name: op.operations.outcome, value: op.operations.outcomes[a.outcome] ?? a.outcome }) });
    return out;
  });
  readonly filtered = computed(() => this.chips().length > 0);
  readonly lastPassed = computed(() => (this.last() ? fmt(op.operations.lastPassed, { date: utc(this.last()) }) : op.operations.noPassed));
  readonly dash = en.rec.dash;
  time = utc;
  kind = '';
  scope = '';
  outcome = '';

  ngOnInit(): void {
    void this.load();
  }

  checksum(c: string | null): string {
    return c ? `sha256:${c.slice(0, 4)}...${c.slice(-4)}` : en.rec.dash;
  }

  apply(): void {
    this.appliedF.set({ kind: this.kind, scope: this.scope, outcome: this.outcome });
    this.pageNo.set(1);
    void this.load();
  }

  clear(): void {
    this.kind = this.scope = this.outcome = '';
    this.apply();
  }

  clearOne(key: string): void {
    if (key === 'kind') this.kind = '';
    if (key === 'scope') this.scope = '';
    if (key === 'outcome') this.outcome = '';
    this.apply();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      const page = await this.api.get<{ items: OpsItem[]; lastPassedRestoreTest: string | null }>('/operator/operations', this.appliedF());
      this.items.set(page.items);
      this.last.set(page.lastPassedRestoreTest);
    } catch (e) {
      this.items.set(null);
      this.error.set(e as ApiError);
    } finally {
      this.loading.set(false);
    }
  }
}
