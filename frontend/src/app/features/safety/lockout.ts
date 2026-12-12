import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { saf } from '../../core/strings/safety';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { EmptyState } from '../../shell/table/empty-state';
import { StatusBadge } from '../../shell/table/status-badge';
import { WoDialog } from '../work-orders/dialog';
import { itemsOf, keepsOperation, messageOf, operationId, siteZone } from '../pack-records/pack-models';
import { PackNoticeComponent } from './pack-notice';
import { SafetyNav } from './safety-nav';
import { reportSite } from './safety-lists';
import { NOTICE_CODE } from './safety-models';
import { LockoutOpenItem, LockoutRecord, LockoutSkippedItem, WoOption, labelFrom, lockoutFieldErrors, zoned } from './lockout-models';
import { LockoutTabs, LockoutWoPicker } from './lockout-shared';

const FORM = 'lockout-new';
const REASON_MIN = 10;
const REASON_MAX = 500;
const DESCRIPTION_MAX = 300;

/**
 * Run 12 R5 (SAF-37, SAF-44; spec R5 section 6; F514, F727): /safety/lockout (pack_records.view). The open lockout records of one site (R1g
 * D2: the switcher's site, else the person's first; never asked without one): record, site, work order and its status, status, devices
 * applied, responsible and when it was opened (site time, zone named). New lockout record (pack_records.create) opens on a work order chosen
 * here or handed over by the work order safety panel (?workOrderId=); the entries survive a refused create (A5).
 */
@Component({
  selector: 'ww-lockout-list',
  imports: [RouterLink, StateBanner, EmptyState, StatusBadge, WoDialog, PackNoticeComponent, SafetyNav, LockoutTabs, LockoutWoPicker],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.lk-filters{display:flex;flex-wrap:wrap;gap:var(--ww-s3);align-items:flex-end}.lk-filters > .ww-field{flex:1 1 160px;min-width:0}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      @if (canCreate) { <button type="button" class="ww-btn ww-btn--primary" (click)="openNew(null)">{{ s.newRecord }}</button> }</div>
    <ww-safety-nav />
    <ww-pack-notice [noticeCode]="noticeCode" [siteId]="siteId() || null" />
    <ww-lockout-tabs />
    <form role="search" class="ww-form lk-filters" [attr.aria-label]="c.filter" (submit)="$event.preventDefault(); load()" novalidate>
      <div class="ww-field"><label for="lk-site">{{ c.site }}</label>
        <select class="ww-select" id="lk-site" name="siteId" (change)="siteId.set($any($event.target).value); load()">
          @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="siteId() === x.id">{{ x.name }}</option> }
        </select></div>
      <div class="ww-field"><label for="lk-status">{{ s.statusFilter }}</label>
        <select class="ww-select" id="lk-status" name="status"><option value="open" selected>{{ s.statusOpen }}</option></select></div>
    </form>
    @if (done(); as m) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ m }}</p></div> }
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (!list.length) { @if (!siteId()) { <ww-empty-state [title]="c.noSite" [body]="c.noSiteBody" /> } @else { <ww-empty-state [title]="s.none" [body]="s.noneBody" /> } }
      @else {
        <p class="ww-hint" role="status">{{ countLine(list.length) }} {{ zoneLine() }}</p>
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.record }}</th><th scope="col">{{ s.site }}</th><th scope="col">{{ s.workOrder }}</th><th scope="col">{{ s.status }}</th>
            <th scope="col">{{ s.devicesApplied }}</th><th scope="col">{{ s.responsible }}</th><th scope="col">{{ s.openedAt }}</th></tr></thead>
          <tbody>@for (r of list; track r.id) {
            <tr><td><a class="ww-rec" [routerLink]="['/safety/lockout', r.id]" [attr.aria-label]="openName(r)">{{ s.openRecord }}</a></td><td>{{ siteName(r.siteId) }}</td>
              <td>@if (r.workOrderId) { <a [routerLink]="['/work-orders', r.workOrderId]">{{ r.workOrderNumber ?? c.dash }}</a> } @else { {{ c.dash }} }
                @if (r.workOrderStatus) { <br /><span class="ww-muted">{{ woStatus(r.workOrderStatus) }}</span> }</td>
              <td><ww-status-badge [label]="s.statusOpen" tone="warning" /></td><td>{{ r.devicesApplied }}</td><td>{{ r.responsibleName ?? s.noResponsible }}</td>
              <td><time [attr.datetime]="r.openedAt">{{ at(r.openedAt, r.siteId) }}</time></td></tr>
          }</tbody></table></div>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }

    @if (creating()) {
      <ww-wo-dialog [heading]="s.newTitle" [intro]="s.newIntro" (dismissed)="closeNew()">
        <form [attr.data-ww-form]="form" class="ww-form" (submit)="$event.preventDefault(); create()" novalidate>
          @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
          <ww-lockout-wo-picker inputId="ln-wo" [error]="err()['workOrderId'] ?? null" [initial]="wo()" (chosen)="wo.set($event)" />
          <div class="ww-check"><input type="checkbox" id="ln-group" name="groupMode" [checked]="groupMode()" (change)="groupMode.set($any($event.target).checked)" /><label for="ln-group">{{ s.groupMode }}</label></div>
          <div class="ww-field" [class.is-invalid]="err()['workDescription']"><label for="ln-desc">{{ s.workDescription }} <span class="ww-hint">{{ c.opt }}</span></label>
            <textarea class="ww-textarea" id="ln-desc" name="workDescription" rows="2" [attr.maxlength]="descriptionMax" [value]="description()" [attr.aria-invalid]="err()['workDescription'] ? 'true' : null" [attr.aria-describedby]="err()['workDescription'] ? 'ln-desc-e' : null" (input)="description.set($any($event.target).value)"></textarea>
            @if (err()['workDescription']) { <span class="ww-error" id="ln-desc-e">{{ err()['workDescription'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="err()['noProcedureReason']"><label for="ln-np">{{ s.noProcedureReason }} <span class="ww-hint">{{ c.opt }}</span></label>
            <textarea class="ww-textarea" id="ln-np" name="noProcedureReason" rows="2" maxlength="500" [value]="noProcedure()" [attr.aria-invalid]="err()['noProcedureReason'] ? 'true' : null" [attr.aria-describedby]="err()['noProcedureReason'] ? 'ln-np-e' : 'ln-np-h'" (input)="noProcedure.set($any($event.target).value)"></textarea>
            <span class="ww-hint" id="ln-np-h">{{ s.noProcedureHint }}</span>
            @if (err()['noProcedureReason']) { <span class="ww-error" id="ln-np-e">{{ err()['noProcedureReason'] }}</span> }</div>
          <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="closeNew()">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.create }}</button></div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class LockoutListPage implements OnInit {
  readonly s = saf.lockout;
  readonly c = saf.common;
  readonly form = FORM;
  readonly noticeCode = NOTICE_CODE;
  readonly descriptionMax = DESCRIPTION_MAX;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  readonly canCreate = this.session.can('pack_records.create');
  readonly siteId = signal(reportSite(this.session)); // Run 12 R1g (D2, F656)
  readonly rows = signal<LockoutOpenItem[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly done = signal<string | null>(null);
  readonly sites = computed(() => this.session.me()?.sites ?? []);
  readonly creating = signal(false);
  readonly wo = signal<WoOption | null>(null);
  readonly groupMode = signal(false);
  readonly description = signal('');
  readonly noProcedure = signal('');
  readonly err = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  private op = operationId();
  countLine = (n: number) => fmt(this.s.count, { n });
  zoneLine = () => fmt(this.s.zoneNote, { zone: siteZone(this.session.me(), this.siteId()) });
  siteName = (id: string) => this.sites().find((x) => x.id === id)?.name ?? this.c.dash;
  woStatus = (st: string) => labelFrom(this.s.woStatuses, st);
  at = (iso: string, site: string) => zoned(iso, siteZone(this.session.me(), site));
  openName = (r: LockoutOpenItem) => fmt(this.s.openRecordName, { wo: r.workOrderNumber ?? '' });

  ngOnInit(): void {
    void this.load();
    const woId = this.route.snapshot.queryParamMap.get('workOrderId');
    if (woId && this.canCreate) void this.fromOrder(woId);
  }

  async load(): Promise<void> {
    this.error.set(null);
    this.rows.set(null);
    try {
      if (!this.siteId()) {
        this.rows.set([]); // no site of the person's own: never asked without one (D2)
        return;
      }
      this.rows.set(itemsOf<LockoutOpenItem>(await this.api.get<unknown>('/lockout-records/open', { siteId: this.siteId() })));
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }

  /** The work order safety panel's link: the order is read for its number, then the form opens on it. */
  private async fromOrder(id: string): Promise<void> {
    let w: WoOption = { id, number: id, title: '' };
    try {
      const v = await this.api.get<{ id: string; number?: string; title?: string }>(`/work-orders/${id}`);
      w = { id, number: v?.number ?? id, title: v?.title ?? '' };
    } catch {
      // the server decides on create; the id alone is enough
    }
    this.openNew(w);
  }

  openNew(w: WoOption | null): void {
    this.wo.set(w);
    this.groupMode.set(false);
    this.description.set('');
    this.noProcedure.set('');
    this.err.set({});
    this.failure.set(null);
    this.op = operationId();
    this.creating.set(true);
  }

  closeNew(): void {
    this.dirty.clear(FORM);
    this.creating.set(false);
  }

  async create(): Promise<void> {
    if (this.busy()) return;
    const e: Record<string, string> = {};
    const reason = this.noProcedure().trim();
    if (!this.wo()) e['workOrderId'] = this.s.woRequired;
    if (reason && (reason.length < REASON_MIN || reason.length > REASON_MAX)) e['noProcedureReason'] = fmt(this.c.reasonLength, { min: REASON_MIN, max: REASON_MAX });
    this.err.set(e);
    if (Object.keys(e).length) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      const made = await this.api.post<LockoutRecord>('/lockout-records', {
        workOrderId: this.wo()!.id, procedureRevisionId: null, groupMode: this.groupMode(), workDescription: this.description().trim() || null, noProcedureReason: reason || null,
      }, { 'X-Client-Operation-Id': this.op });
      this.op = operationId();
      this.dirty.clear(FORM);
      this.creating.set(false);
      this.toast.show(this.s.created);
      await this.router.navigate(['/safety/lockout', made.id]);
    } catch (x) {
      if (!keepsOperation(x)) this.op = operationId();
      const fe = lockoutFieldErrors(x, {
        workOrderId: 'workOrderId', noProcedureReason: 'noProcedureReason', no_procedure_reason: 'noProcedureReason', procedure_required: 'noProcedureReason',
        workDescription: 'workDescription', work_order_closed: 'workOrderId',
      });
      this.err.set(fe);
      this.failure.set(keepsOperation(x) ? this.c.notSaved : messageOf(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }
}

/**
 * Run 12 R5 (SAF-38; spec R5 section 6): /safety/lockout/skipped (pack_records.view). The skipped steps (with the reason) and the steps
 * recorded out of order at one site (D2), with the record, the work order, the person and when; a date range narrows it.
 */
@Component({
  selector: 'ww-lockout-skipped',
  imports: [RouterLink, StateBanner, EmptyState, StatusBadge, PackNoticeComponent, SafetyNav, LockoutTabs],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.lk-filters{display:flex;flex-wrap:wrap;gap:var(--ww-s3);align-items:flex-end}.lk-filters > .ww-field{flex:1 1 160px;min-width:0}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li><a routerLink="/safety/lockout">{{ l.crumb }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <ww-safety-nav />
    <ww-pack-notice [noticeCode]="noticeCode" [siteId]="siteId() || null" />
    <ww-lockout-tabs />
    <form role="search" class="ww-form lk-filters" [attr.aria-label]="s.filter" (submit)="$event.preventDefault(); search()" novalidate>
      <div class="ww-field"><label for="ks-site">{{ c.site }}</label>
        <select class="ww-select" id="ks-site" name="siteId" (change)="siteId.set($any($event.target).value)">
          @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="siteId() === x.id">{{ x.name }}</option> }
        </select></div>
      <div class="ww-field"><label for="ks-from">{{ c.from }}</label><input class="ww-input" id="ks-from" name="from" type="date" [value]="from()" (input)="from.set($any($event.target).value)" /></div>
      <div class="ww-field" [class.is-invalid]="rangeError()"><label for="ks-to">{{ c.to }}</label><input class="ww-input" id="ks-to" name="to" type="date" [value]="to()" [attr.aria-invalid]="rangeError() ? 'true' : null" [attr.aria-describedby]="rangeError() ? 'ks-to-e' : null" (input)="to.set($any($event.target).value)" />
        @if (rangeError()) { <span class="ww-error" id="ks-to-e">{{ rangeError() }}</span> }</div>
      <div><button type="submit" class="ww-btn">{{ s.filter }}</button></div>
    </form>
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (!list.length) { @if (!siteId()) { <ww-empty-state [title]="c.noSite" [body]="c.noSiteBody" /> } @else { <ww-empty-state [title]="s.none" [body]="s.noneBody" /> } }
      @else {
        <p class="ww-hint">{{ zoneLine() }}</p>
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ l.when }}</th><th scope="col">{{ l.record }}</th><th scope="col">{{ l.workOrder }}</th><th scope="col">{{ l.step }}</th>
            <th scope="col">{{ l.stepStatus }}</th><th scope="col">{{ l.reason }}</th><th scope="col">{{ l.by }}</th></tr></thead>
          <tbody>@for (r of list; track r.entryId) {
            <tr><td><time [attr.datetime]="r.occurredAt">{{ at(r.occurredAt, r.siteId) }}</time></td>
              <td><a class="ww-rec" [routerLink]="['/safety/lockout', r.recordId]">{{ l.openRecord }}</a></td>
              <td>@if (r.workOrderId) { <a [routerLink]="['/work-orders', r.workOrderId]">{{ r.workOrderNumber ?? c.dash }}</a> } @else { {{ c.dash }} }</td>
              <td>{{ stepLabel(r.code) }}</td>
              <td><ww-status-badge [label]="statusLabel(r.status)" [tone]="r.status === 'skipped' ? 'warning' : 'neutral'" />
                @if (r.outOfOrder) { <span class="ww-chip ww-chip--warning">{{ l.outOfOrder }}</span> }</td>
              <td>{{ r.reason ?? c.dash }}</td><td>{{ r.actorName ?? c.dash }}</td></tr>
          }</tbody></table></div>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class LockoutSkippedPage implements OnInit {
  readonly s = saf.skipped;
  readonly l = saf.lockout;
  readonly c = saf.common;
  readonly noticeCode = NOTICE_CODE;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  readonly siteId = signal(reportSite(this.session)); // Run 12 R1g (D2, F656)
  readonly from = signal('');
  readonly to = signal('');
  readonly rangeError = signal<string | null>(null);
  readonly rows = signal<LockoutSkippedItem[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly sites = computed(() => this.session.me()?.sites ?? []);
  stepLabel = (code: string) => labelFrom(this.l.stepCodes, code);
  statusLabel = (st: string) => labelFrom(this.l.stepStatuses, st);
  at = (iso: string, site: string) => zoned(iso, siteZone(this.session.me(), site));
  zoneLine = () => fmt(this.l.zoneNote, { zone: siteZone(this.session.me(), this.siteId()) });

  ngOnInit(): void {
    void this.load();
  }

  search(): void {
    if (this.from() && this.to() && this.to() < this.from()) {
      this.rangeError.set(this.s.rangeInvalid);
      return;
    }
    this.rangeError.set(null);
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      if (!this.siteId()) {
        this.rows.set([]); // never asked without a site (D2)
        return;
      }
      this.rows.set(itemsOf<LockoutSkippedItem>(await this.api.get<unknown>('/lockout-records/skipped-steps', { siteId: this.siteId(), from: this.from() || null, to: this.to() || null })));
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }
}
