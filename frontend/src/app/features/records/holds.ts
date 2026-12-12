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
import { DirtyTracker } from '../../shell/dirty';
import { SortHeader, SortState } from '../../shell/table/sort';
import { StatusBadge } from '../../shell/table/status-badge';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { FilterChip, FilterChips } from '../../shell/table/filter-chips';
import { SavedFilters } from '../../shell/table/saved-filters';
import { MainAction } from '../../shell/table/main-action';
import { FriendlyPipe } from '../../shell/when';
import { HoldView, Pager, RecordTypeView, isUuid, orDash, slice, when } from './common';

export const HOLD_SCOPES = ['record', 'asset', 'record_type_range', 'user'] as const;
export type HoldScope = (typeof HOLD_SCOPES)[number];

export function scopeLabel(kind: string): string {
  return (en.holds as unknown as Record<string, string>)[kind] ?? kind;
}

export function holdTarget(h: HoldView): string {
  if (h.scopeKind === 'record_type_range') {
    return fmt(en.holds.rangeTarget, { type: h.scopeRecordTypeName ?? h.scopeRecordTypeId ?? '', from: h.dateFrom ?? en.holds.anyDate, to: h.dateTo ?? en.holds.anyDate });
  }
  return h.scopeRecordId ?? en.rec.dash;
}

/** The place-hold form's values, validated on the client before the API sees them. */
export interface HoldDraft {
  scopeKind: HoldScope;
  target: string;
  recordTypeId: string;
  dateFrom: string;
  dateTo: string;
  reason: string;
}

/** Field errors for the place-hold form (ui-spec section 5 validation state: message at the field plus a summary). */
export function validateHold(d: HoldDraft): Record<string, string> {
  const e: Record<string, string> = {};
  if (d.scopeKind === 'record_type_range') {
    if (!d.recordTypeId) e['scopeRecordTypeId'] = en.holdForm.targetRequired;
    if (d.dateFrom && d.dateTo && d.dateTo < d.dateFrom) e['dateTo'] = en.holdForm.dateOrder;
  } else if (!d.target.trim()) e['scopeRecordId'] = en.holdForm.targetRequired;
  else if (!isUuid(d.target)) e['scopeRecordId'] = en.rec.uuidInvalid;
  if (!d.reason.trim()) e['reason'] = en.holdForm.reasonRequired;
  return e;
}

/** scr-aud-hold-list (SCR-AUD-008). */
@Component({
  selector: 'ww-hold-list',
  imports: [FormsModule, RouterLink, StateBanner, Pager, MainAction, SortHeader, StatusBadge, ListFoot, EmptyState, FilterChips, SavedFilters, FriendlyPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/records/retention">{{ s.recNav.records }}</a></li><li aria-current="page">{{ s.holds.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ s.holds.title }}</h1><p class="ww-sub">{{ s.holds.intro }}</p></div>
      <ww-main-action [label]="s.holds.place" link="/records/holds/new" [disabledReason]="session.can('records.administer') ? '' : r.why.placeHold" />
    </div>
    @if (!session.can('records.administer') && !session.can('records.approve')) { <p class="ww-asof"><span class="ww-chip ww-chip--neutral">{{ s.common.readOnly }}</span></p> }
    @if (notice()) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ notice() }}</p></div> }
    <ww-state [error]="error()" [what]="s.holds.what" [whatData]="s.holds.whatData" [unavailableTitle]="s.holds.unavailableTitle" [unavailableBody]="s.holds.unavailableBody" (retry)="load()" />
    @if (loading()) {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ s.common.loading }}</div>
    } @else if (holds(); as all) {
      @if (activeCount() > 0) {
        <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span><div><h2>{{ activeTitle() }}</h2><p>{{ s.holds.activeBody }}</p></div></div>
      }
      <form class="ww-filters" role="search" [attr.aria-label]="s.holds.filterLabel" (ngSubmit)="apply()">
        <div class="ww-field"><label for="st">{{ s.holds.status }} <span class="ww-req">{{ s.common.optional }}</span></label>
          <select class="ww-select" id="st" name="st" [(ngModel)]="status"><option value="">{{ s.common.any }}</option><option value="true">{{ s.holds.active }}</option><option value="false">{{ s.holds.released }}</option></select></div>
        <div class="ww-field"><label for="sc">{{ s.holds.scope }} <span class="ww-req">{{ s.common.optional }}</span></label>
          <select class="ww-select" id="sc" name="sc" [(ngModel)]="scope"><option value="">{{ s.common.any }}</option>
            @for (k of scopes; track k) { <option [value]="k">{{ label(k) }}</option> }</select></div>
        <button class="ww-btn" type="submit">{{ s.common.apply }}</button>
        <ww-saved-filters listId="legal-holds" [current]="applied()" (apply)="applySaved($event)" />
      </form>
      <ww-filter-chips [chips]="chips()" (remove)="clearOne($event)" (clearAll)="clear()" />
      @if (all.length === 0 && !filtered()) {
        <ww-empty-state [title]="s.holds.empty" [body]="s.holds.emptyBody">
          @if (session.can('records.administer')) { <a class="ww-btn ww-btn--primary" routerLink="/records/holds/new">{{ s.holds.place }}</a> }</ww-empty-state>
      } @else if (rows().length === 0) {
        <ww-empty-state [title]="s.holds.noResults" [body]="s.audit.noResultsBody"><button type="button" class="ww-btn" (click)="clear()">{{ s.common.clear }}</button></ww-empty-state>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table">
          <caption class="ww-sr">{{ s.holds.caption }}</caption>
          <thead><tr><th wwSort="hold" [state]="sort" [label]="s.holds.hold" (sorted)="pageNo.set(1)"></th><th wwSort="scope" [state]="sort" [label]="s.holds.scope" (sorted)="pageNo.set(1)"></th>
            <th wwSort="target" [state]="sort" [label]="s.holds.target" (sorted)="pageNo.set(1)"></th><th wwSort="reason" [state]="sort" [label]="s.holds.reason" (sorted)="pageNo.set(1)"></th>
            <th wwSort="placedBy" [state]="sort" [label]="s.holds.placedBy" (sorted)="pageNo.set(1)"></th><th wwSort="placedAt" [state]="sort" [label]="s.holds.placedAt" (sorted)="pageNo.set(1)"></th>
            <th wwSort="releasedBy" [state]="sort" [label]="s.holds.releasedBy" (sorted)="pageNo.set(1)"></th><th wwSort="releasedAt" [state]="sort" [label]="s.holds.releasedAt" (sorted)="pageNo.set(1)"></th>
            <th wwSort="releaseReason" [state]="sort" [label]="s.holds.releaseReason" (sorted)="pageNo.set(1)"></th><th wwSort="status" [state]="sort" [label]="s.holds.status" (sorted)="pageNo.set(1)"></th></tr></thead>
          <tbody>@for (h of pageRows(); track h.id) {
            <tr><td><a class="ww-rec" [routerLink]="['/records/holds', h.id]">{{ h.reference }}</a></td><td>{{ label(h.scopeKind) }}</td><td>{{ target(h) }}</td><td>{{ h.reason }}</td>
              <td>{{ h.placedByName }}</td><td><time [attr.datetime]="h.placedAt" [title]="time(h.placedAt)">{{ h.placedAt | friendly }}</time></td><td>{{ dash(h.releasedByName) }}</td>
              <td>@if (h.releasedAt) { <time [attr.datetime]="h.releasedAt" [title]="time(h.releasedAt)">{{ h.releasedAt | friendly }}</time> } @else { {{ s.rec.dash }} }</td><td>{{ dash(h.releaseReason) }}</td>
              <td><ww-status-badge [label]="h.releasedAt ? s.holds.released : s.holds.active" [tone]="h.releasedAt ? 'neutral' : 'warning'" /></td></tr>
          }</tbody>
        </table></div>
        <ww-list-foot [shown]="pageRows().length" [total]="rows().length" [noun]="r.noun.holds" [filtered]="filtered()"><ww-pager [total]="rows().length" [(page)]="pageNo" /></ww-list-foot>
        <p class="ww-hint">{{ hint() }}</p>
      }
    }
  `,
})
export class HoldListPage implements OnInit {
  readonly s = en;
  readonly r = rx;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  readonly scopes = HOLD_SCOPES;
  readonly holds = signal<HoldView[] | null>(null);
  readonly loading = signal(true);
  readonly error = signal<ApiError | null>(null);
  readonly appliedF = signal({ status: '', scope: '' });
  readonly pageNo = signal(1);
  readonly notice = signal<string | null>(null);
  /** Holds load whole: the table sorts in the browser (rule 9.3), newest placed first. */
  readonly sort = new SortState('placedAt', 'desc');
  status = '';
  scope = '';

  readonly rows = computed(() => this.sort.apply((this.holds() ?? []).filter((h) => !this.appliedF().scope || h.scopeKind === this.appliedF().scope), {
    hold: (h) => h.reference, scope: (h) => scopeLabel(h.scopeKind), target: (h) => holdTarget(h), reason: (h) => h.reason, placedBy: (h) => h.placedByName,
    placedAt: (h) => h.placedAt, releasedBy: (h) => h.releasedByName, releasedAt: (h) => h.releasedAt, releaseReason: (h) => h.releaseReason,
    status: (h) => (h.releasedAt ? en.holds.released : en.holds.active),
  }));
  readonly pageRows = computed(() => slice(this.rows(), this.pageNo()));
  readonly chips = computed<FilterChip[]>(() => {
    const a = this.appliedF();
    const out: FilterChip[] = [];
    if (a.status) out.push({ key: 'status', label: fmt(en.audit.filterChip, { name: en.holds.status, value: a.status === 'true' ? en.holds.active : en.holds.released }) });
    if (a.scope) out.push({ key: 'scope', label: fmt(en.audit.filterChip, { name: en.holds.scope, value: scopeLabel(a.scope) }) });
    return out;
  });
  readonly filtered = computed(() => this.chips().length > 0);
  readonly applied = computed(() => Object.fromEntries(Object.entries(this.appliedF()).filter(([, v]) => !!v)) as Record<string, string>);
  readonly activeCount = computed(() => (this.holds() ?? []).filter((h) => !h.releasedAt).length);
  readonly activeTitle = computed(() => fmt(en.holds.activeTitle, { count: this.activeCount() }));
  readonly hint = computed(() => fmt(en.holds.hint, { org: this.session.me()?.organization.name }));
  label = scopeLabel;
  target = holdTarget;
  dash = orDash;
  time = (v: string | null) => when(v);

  ngOnInit(): void {
    const placed = this.route.snapshot.queryParamMap.get('placed');
    if (placed) this.notice.set(fmt(en.holdForm.placed, { ref: placed }));
    void this.load();
  }

  apply(): void {
    this.appliedF.set({ status: this.status, scope: this.scope });
    this.pageNo.set(1);
    void this.load();
  }

  clear(): void {
    this.status = '';
    this.scope = '';
    this.apply();
  }

  clearOne(key: string): void {
    if (key === 'status') this.status = '';
    if (key === 'scope') this.scope = '';
    this.apply();
  }

  applySaved(v: Record<string, string>): void {
    this.status = v['status'] ?? '';
    this.scope = v['scope'] ?? '';
    this.apply();
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      this.holds.set(await this.api.get<HoldView[]>('/records/holds', { active: this.appliedF().status }));
    } catch (e) {
      this.error.set(e as ApiError);
      this.holds.set(null);
    } finally {
      this.loading.set(false);
    }
  }
}

/** scr-aud-hold-form (SCR-AUD-009): place a hold (/records/holds/new) or release one (/records/holds/:id). */
@Component({
  selector: 'ww-hold-form',
  imports: [FormsModule, RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/records/retention">{{ s.recNav.records }}</a></li><li><a routerLink="/records/holds">{{ s.holds.title }}</a></li><li aria-current="page">{{ hold()?.reference ?? s.holdForm.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1>{{ s.holdForm.title }}</h1><p class="ww-sub">{{ s.holdForm.intro }}</p></div></div>
    @if (summary()) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ summary() }}</h2><p>{{ s.rec.fixBelow }}</p></div></div> }
    @if (loadError(); as e) {
      @if (e.kind === 'not-found') {
        <div class="ww-empty"><h2>{{ s.common.notFound }}</h2><p>{{ s.rec.notFoundBody }}</p><a class="ww-btn" routerLink="/records/holds">{{ s.rec.back }}</a></div>
      } @else {
        <ww-state [error]="e" what="legal hold" [whatData]="s.holdForm.whatData" [unavailableTitle]="s.holds.unavailableTitle" [unavailableBody]="s.holds.unavailableBody" (retry)="load()" />
      }
    } @else if (!id) {
      <ww-state [error]="actionError()" what="legal hold" [retryable]="false" />
      <form data-ww-form="holds-place" class="ww-form" (ngSubmit)="place()" novalidate>
        <fieldset class="ww-fieldset"><legend>{{ s.holdForm.scopeLegend }}</legend>
          @for (k of scopes; track k) {
            <div class="ww-radio"><input type="radio" name="sc" [id]="'sc-' + k" [value]="k" [(ngModel)]="draft.scopeKind" /><label [for]="'sc-' + k">{{ label(k) }}</label></div>
          }
        </fieldset>
        <div class="ww-field"><label for="org">{{ s.rec.organization }}</label><input class="ww-input" id="org" type="text" [value]="orgName()" readonly /></div>
        @if (draft.scopeKind === 'record_type_range') {
          <div class="ww-field" [class.is-invalid]="err()['scopeRecordTypeId']"><label for="rtt">{{ s.holdForm.rangeType }} <span class="ww-req">{{ s.common.required }}</span></label>
            <select class="ww-select" id="rtt" name="rtt" [(ngModel)]="draft.recordTypeId" aria-describedby="rtt-e"><option value="">{{ s.purgeAdd.choose }}</option>
              @for (t of types(); track t.id) { <option [value]="t.id">{{ t.name }}</option> }</select>
            @if (err()['scopeRecordTypeId']) { <span class="ww-error" id="rtt-e">{{ err()['scopeRecordTypeId'] }}</span> }</div>
          <div class="ww-field"><label for="hf">{{ s.holdForm.dateFrom }} <span class="ww-req">{{ s.common.optional }}</span></label><input class="ww-input" id="hf" name="hf" type="date" [(ngModel)]="draft.dateFrom" /></div>
          <div class="ww-field" [class.is-invalid]="err()['dateTo']"><label for="ht">{{ s.holdForm.dateTo }} <span class="ww-req">{{ s.common.optional }}</span></label>
            <input class="ww-input" id="ht" name="ht" type="date" [(ngModel)]="draft.dateTo" aria-describedby="ht-e" />
            @if (err()['dateTo']) { <span class="ww-error" id="ht-e">{{ err()['dateTo'] }}</span> }</div>
        } @else {
          <div class="ww-field" [class.is-invalid]="err()['scopeRecordId']"><label for="tg">{{ s.holds.target }} <span class="ww-req">{{ s.common.required }}</span></label>
            <input class="ww-input" id="tg" name="tg" type="text" [(ngModel)]="draft.target" aria-describedby="tg-h tg-e" />
            <span class="ww-hint" id="tg-h">{{ s.holdForm.targetHint }}</span>
            @if (err()['scopeRecordId']) { <span class="ww-error" id="tg-e">{{ err()['scopeRecordId'] }}</span> }</div>
        }
        <div class="ww-field" [class.is-invalid]="err()['reason']"><label for="rs">{{ s.holds.reason }} <span class="ww-req">{{ s.common.required }}</span></label>
          <textarea class="ww-textarea" id="rs" name="rs" maxlength="2000" [(ngModel)]="draft.reason" aria-describedby="rs-e"></textarea>
          @if (err()['reason']) { <span class="ww-error" id="rs-e">{{ err()['reason'] }}</span> }</div>
        <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? s.holdForm.placing : s.holds.place }}</button><a class="ww-btn" routerLink="/records/holds">{{ s.common.cancel }}</a></div>
      </form>
    } @else if (hold(); as h) {
      @if (notice()) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ notice() }}</p></div> }
      <ww-state [error]="actionError()" what="release" (retry)="load()" />
      @if (h.releasedAt) {
        <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><div><h2>{{ lockedTitle(h) }}</h2><p>{{ lockedBody(h) }}</p></div></div>
      } @else {
        <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span><div><h2>{{ activeTitle(h) }}</h2><p>{{ activeBody(h) }}</p></div></div>
      }
      <form data-ww-form="holds-release" class="ww-form" (ngSubmit)="release(h)" novalidate>
        <div class="ww-field"><label for="o2">{{ s.rec.organization }}</label><input class="ww-input" id="o2" type="text" [value]="orgName()" readonly /></div>
        <div class="ww-field"><label for="t2">{{ s.holds.target }}</label><input class="ww-input" id="t2" type="text" [value]="targetText(h)" readonly /></div>
        <div class="ww-field"><label for="r2">{{ s.holds.reason }}</label><textarea class="ww-textarea" id="r2" readonly [value]="h.reason"></textarea></div>
        <div class="ww-field"><label for="pb">{{ s.holds.placedBy }}</label><input class="ww-input" id="pb" type="text" [value]="h.placedByName" readonly /></div>
        <div class="ww-field"><label for="pa">{{ s.holds.placedAt }}</label><input class="ww-input" id="pa" type="text" [value]="time(h.placedAt)" readonly /></div>
        @if (h.releasedAt) {
          <div class="ww-field"><label for="lk">{{ s.holds.releaseReason }}</label><input class="ww-input" id="lk" type="text" [value]="h.releaseReason ?? ''" readonly /></div>
          <div class="ww-field"><label for="rb">{{ s.holds.releasedBy }}</label><input class="ww-input" id="rb" type="text" [value]="h.releasedByName ?? ''" readonly /></div>
          <div class="ww-field"><label for="ra">{{ s.holds.releasedAt }}</label><input class="ww-input" id="ra" type="text" [value]="time(h.releasedAt)" readonly /></div>
          @if (session.can('records.approve')) { <div class="ww-formfoot"><button class="ww-btn" type="button" disabled aria-disabled="true" aria-describedby="rel-why">{{ s.holdForm.release }}</button><span class="ww-btn-why" id="rel-why">{{ s.holdForm.alreadyReleased }}</span></div> }
        } @else {
          @if (session.can('records.approve')) {
            <div class="ww-field" [class.is-invalid]="err()['reason']"><label for="rr">{{ s.holds.releaseReason }} <span class="ww-req">{{ s.common.required }}</span></label>
              <textarea class="ww-textarea" id="rr" name="rr" maxlength="2000" [(ngModel)]="releaseReason" [disabled]="self(h)" aria-describedby="rr-h rr-e"></textarea>
              <span class="ww-hint" id="rr-h">{{ releaseHint(h) }}</span>
              @if (err()['reason']) { <span class="ww-error" id="rr-e">{{ err()['reason'] }}</span> }</div>
          }
          <div class="ww-field"><label for="rb">{{ s.holds.releasedBy }}</label><input class="ww-input" id="rb" type="text" [value]="s.holdForm.setOnRelease" readonly /></div>
          <div class="ww-field"><label for="ra">{{ s.holds.releasedAt }}</label><input class="ww-input" id="ra" type="text" [value]="s.holdForm.setOnRelease" readonly /></div>
          <div class="ww-formfoot">
            @if (session.can('records.approve')) {
              @if (self(h)) { <button class="ww-btn ww-btn--primary" type="button" disabled aria-disabled="true" aria-describedby="rel-why">{{ s.holdForm.release }}</button><span class="ww-btn-why" id="rel-why">{{ s.holdForm.releaseWhySelf }}</span> }
              @else { <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.holdForm.release }}</button> }
            } @else { <button class="ww-btn ww-btn--primary" type="button" disabled aria-disabled="true" aria-describedby="rel-why">{{ s.holdForm.release }}</button><span class="ww-btn-why" id="rel-why">{{ r.why.releaseHold }}</span> }
            <a class="ww-btn" routerLink="/records/holds">{{ s.common.cancel }}</a>
          </div>
        }
      </form>
    } @else {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ s.common.loading }}</div>
    }
  `,
})
export class HoldFormPage implements OnInit {
  readonly s = en;
  readonly r = rx;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly dialog = inject(MatDialog);
  private readonly saved = inject(Saved);
  private readonly dirty = inject(DirtyTracker);
  readonly scopes = HOLD_SCOPES;
  readonly types = signal<RecordTypeView[]>([]);
  readonly hold = signal<HoldView | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly err = signal<Record<string, string>>({});
  readonly summary = signal<string | null>(null);
  readonly busy = signal(false);
  readonly notice = signal<string | null>(null);
  id: string | null = null;
  draft: HoldDraft = { scopeKind: 'record', target: '', recordTypeId: '', dateFrom: '', dateTo: '', reason: '' };
  releaseReason = '';

  readonly orgName = computed(() => this.session.me()?.organization.name ?? '');
  label = scopeLabel;
  time = (v: string | null) => when(v);
  self = (h: HoldView) => h.placedBy === this.session.me()?.user.id;
  targetText = (h: HoldView) => `${scopeLabel(h.scopeKind)}: ${holdTarget(h)}`;
  activeTitle = (h: HoldView) => fmt(en.holdForm.activeTitle, { ref: h.reference });
  activeBody = (h: HoldView) => fmt(en.holdForm.activeBody, { target: holdTarget(h) });
  releaseHint = (h: HoldView) => fmt(en.holdForm.releaseHint, { name: h.placedByName });
  lockedTitle = (h: HoldView) => fmt(en.holdForm.lockedTitle, { ref: h.reference });
  lockedBody = (h: HoldView) => fmt(en.holdForm.lockedBody, { name: h.releasedByName, time: when(h.releasedAt), reason: h.releaseReason });

  async ngOnInit(): Promise<void> {
    this.id = this.route.snapshot.paramMap.get('id');
    if (this.id) {
      await this.load();
      return;
    }
    const q = this.route.snapshot.queryParamMap;
    const kind = q.get('scopeKind');
    if (kind && (HOLD_SCOPES as readonly string[]).includes(kind)) this.draft.scopeKind = kind as HoldScope;
    this.draft.target = q.get('recordId') ?? '';
    try {
      this.types.set(await this.api.get<RecordTypeView[]>('/records/record-types'));
    } catch (e) {
      this.actionError.set(e as ApiError);
    }
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      this.hold.set(await this.api.get<HoldView>(`/records/holds/${this.id}`));
    } catch (e) {
      this.loadError.set(e as ApiError);
    }
  }

  private showErrors(e: Record<string, string>): boolean {
    this.err.set(e);
    const n = Object.keys(e).length;
    this.summary.set(n ? fmt(en.rec.fieldsNeedAttention, { count: n }) : null);
    return n > 0;
  }

  async place(): Promise<void> {
    if (this.showErrors(validateHold(this.draft))) return;
    const d = this.draft;
    const range = d.scopeKind === 'record_type_range';
    this.busy.set(true);
    this.actionError.set(null);
    try {
      const r = await this.api.post<{ id: string }>('/records/holds', {
        scopeKind: d.scopeKind, scopeRecordTypeId: range ? d.recordTypeId : null, scopeRecordId: range ? null : d.target.trim(),
        dateFrom: range && d.dateFrom ? d.dateFrom : null, dateTo: range && d.dateTo ? d.dateTo : null, reason: d.reason.trim(),
      });
      const placed = await this.api.get<HoldView>(`/records/holds/${r.id}`);
      // the save is confirmed by the list's "Legal hold ... placed." banner (asserted by the Run 1 E2E), so no second
      // announcement: only the unsaved state is cleared before leaving (rule 9.10)
      this.dirty.saved(); // review M2: only the form just used
      await this.router.navigate(['/records/holds'], { queryParams: { placed: placed.reference } });
    } catch (x) {
      const ex = x as ApiError;
      if (ex.kind === 'validation') this.showErrors(ex.fieldErrors());
      else this.actionError.set(ex);
    } finally {
      this.busy.set(false);
    }
  }

  async release(h: HoldView): Promise<void> {
    if (this.showErrors(this.releaseReason.trim() ? {} : { reason: en.holdForm.releaseRequired })) return;
    const data: ConfirmData = { title: fmt(en.holdForm.releaseTitle, { ref: h.reference }), body: en.holdForm.releaseBody, records: [this.targetText(h)], confirmLabel: en.holdForm.release, danger: true };
    const ok = await firstValueFrom(this.dialog.open(ConfirmDialog, { data, width: '520px' }).afterClosed());
    if (!ok) return;
    this.busy.set(true);
    this.actionError.set(null);
    try {
      await this.api.post(`/records/holds/${h.id}/release`, { reason: this.releaseReason.trim(), rowVersion: h.rowVersion });
      this.releaseReason = '';
      this.saved.saved(en.holdForm.releasedNotice);
      await this.load();
    } catch (x) {
      const ex = x as ApiError;
      if (ex.kind === 'validation') this.showErrors(ex.fieldErrors());
      else this.actionError.set(ex);
    } finally {
      this.busy.set(false);
    }
  }
}
