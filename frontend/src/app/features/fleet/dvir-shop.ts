import { ChangeDetectionStrategy, Component, OnInit, computed, effect, inject, signal, untracked } from '@angular/core';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { flt } from '../../core/strings/fleet';
import { DirtyTracker } from '../../shell/dirty';
import { Saved } from '../../shell/feedback';
import { StateBanner } from '../../shell/ui';
import { EmptyState } from '../../shell/table/empty-state';
import { StatusBadge } from '../../shell/table/status-badge';
import { whenIn } from '../records/common';
import { itemsOf, keepsOperation, operationId, siteZone } from '../pack-records/pack-models';
import {
  DvirDefect, DvirReport, DvirShopRow, FleetSettingDraft, FleetSettingRow, SETTING_KEYS, groupLabel, parseSetting, refusalOf, settingKind, settingText, siteDate,
  woCompleted,
} from './dvir-models';
import { DvirReportView, DvirSign, badgeSession, signError } from './dvir-parts';
import { FleetNav } from './fleet-pages';

/**
 * Run 13 R2 (FLT-28, FLT-29, FLT-30; D3): scr-flt-dvir-list (/fleet/dvir, pack_records.view). The reports at the person's sites (or the chosen
 * site), each with its vehicle, time, driver and defects and its state: held, awaiting a second certifier, late entry, reviews outstanding;
 * a filter for late entries; each row opens the certify screen (read-only without pack_records.sign).
 */
@Component({
  selector: 'ww-dvir-shop',
  imports: [RouterLink, StateBanner, EmptyState, StatusBadge, FleetNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.dl-state{display:inline-flex;flex-wrap:wrap;gap:var(--ww-s1)}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <ww-fleet-nav />
    <form role="search" class="ww-form" [attr.aria-label]="s.caption" (submit)="$event.preventDefault()" novalidate>
      <div class="ww-field"><label for="dl-site">{{ c.site }}</label>
        <select class="ww-select" id="dl-site" name="siteId" (change)="siteId.set($any($event.target).value)">
          <option value="" [selected]="!siteId()">{{ c.allSites }}</option>
          @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="siteId() === x.id">{{ x.name }}</option> }
        </select></div>
      <div class="ww-field"><label for="dl-late">{{ s.lateFilter }}</label>
        <select class="ww-select" id="dl-late" name="lateEntry" (change)="late.set($any($event.target).value)">
          <option value="" [selected]="!late()">{{ s.all }}</option><option value="true" [selected]="late() === 'true'">{{ s.lateOnly }}</option>
        </select></div>
    </form>
    <ww-state [error]="error()" [what]="d.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (!list.length) { <ww-empty-state [title]="s.empty" [body]="s.emptyBody" /> }
      @else {
        <p class="ww-hint" role="status">{{ countLine(list.length) }}</p>
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" data-testid="dvir-shop"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.vehicle }}</th><th scope="col">{{ s.occurred }}</th><th scope="col">{{ s.driver }}</th><th scope="col">{{ s.defects }}</th>
            <th scope="col">{{ s.state }}</th></tr></thead>
          <tbody>@for (r of list; track r.id) {
            <tr [attr.data-report]="r.id" [attr.data-vehicle]="r.tag || r.vehicleName">
              <td><a class="ww-rec" [routerLink]="['/fleet/dvir', r.id, 'certify']" [attr.aria-label]="openLabel(r)">{{ r.tag || r.vehicleName || c.dash }}</a></td>
              <td>{{ at(r.occurredAt) }}</td><td>{{ r.driverName || c.dash }}</td><td class="ww-num">{{ r.defectCount ?? c.dash }}</td>
              <td><span class="dl-state">
                @if (r.held) { <ww-status-badge [label]="d.held" tone="warning" /> }
                @if (r.awaitingSecondCertifier) { <ww-status-badge [label]="d.awaitingSecond" tone="warning" /> }
                @if (r.lateEntry) { <ww-status-badge [label]="d.late" tone="info" /> }
                @if (r.reviewsOutstanding) { <ww-status-badge [label]="s.reviewsOutstanding" tone="info" /> }
                @if (!r.held && !r.awaitingSecondCertifier && !r.lateEntry && !r.reviewsOutstanding) { {{ d.notHeld }} }</span></td></tr>
          }</tbody></table></div>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class DvirShopListPage {
  readonly s = flt.shop;
  readonly d = flt.dvir;
  readonly c = flt.common;
  private readonly api = inject(Api);
  readonly session = inject(Session);
  readonly sites = computed(() => this.session.me()?.sites ?? []);
  readonly siteId = signal(this.session.siteId() || '');
  readonly late = signal('');
  readonly rows = signal<DvirShopRow[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  countLine = (n: number) => fmt(this.s.count, { n });
  at = (iso: string | null | undefined) => whenIn(iso, siteZone(this.session.me(), this.siteId()));
  openLabel = (r: DvirShopRow) => fmt(this.s.open, { vehicle: r.tag || r.vehicleName || '' });

  constructor() {
    effect(() => {
      this.siteId();
      this.late();
      untracked(() => void this.load());
    });
  }

  async load(): Promise<void> {
    this.error.set(null);
    this.rows.set(null);
    try {
      this.rows.set(itemsOf<DvirShopRow>(await this.api.get<unknown>('/fleet/dvir', { siteId: this.siteId() || null, lateEntry: this.late() || null })));
    } catch (x) {
      this.error.set(x as ApiError);
    }
  }
}

interface CertDraft { outcome: string; reason: string; override: string; showOverride: boolean; reasonAsked: boolean; error: string | null; errs: Record<string, string> }
interface WoInfo { number: string; status: string; statusLabel?: string | null }

/**
 * Run 13 R2 (FLT-28, FLT-29; D5): scr-flt-dvir-certify (/fleet/dvir/:id/certify, pack_records.view; recording needs pack_records.sign and
 * the DVIR certifier role, the server decides). The report, then one form per open defect: the outcome (repaired, repair unnecessary, repair
 * not accepted), the reason only for "repair unnecessary" (or when the server asks for one), the defect's work order with its status (a
 * repair needs it Completed), the review-first and awaiting-second-certifier marks, and the override reason after a separation refusal
 * (the approved small-fleet exception). POST /fleet/dvir/{id}/certifications {scope defect, defectEntryIds, outcome, reason, workOrderId,
 * overrideReason?, signature} with X-Client-Operation-Id; the report is read again after each.
 */
@Component({
  selector: 'ww-dvir-certify',
  imports: [RouterLink, StateBanner, StatusBadge, DvirReportView, DvirSign, FleetNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:block;min-width:0}.dc-form textarea{width:100%;box-sizing:border-box}.dc-chips{display:inline-flex;flex-wrap:wrap;gap:var(--ww-s2)}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/fleet/dvir">{{ sh.title }}</a></li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ title() }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <ww-fleet-nav />
    @if (error(); as e) {
      @if (e.kind === 'not-found' || e.kind === 'denied') {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ d.notFound }}</h2><p>{{ d.notFoundBody }}</p></div></div>
      } @else { <ww-state [error]="e" [what]="d.what" (retry)="load()" /> }
    }
    @if (report(); as v) {
      @if (!canSign) { <p><span class="ww-chip ww-chip--info">{{ s.needsSign }}</span></p> }
      @for (x of v.defects ?? []; track x.id; let i = $index) {
        <section class="ww-card" [attr.data-defect]="x.id" [attr.aria-labelledby]="'dc-h-' + x.id">
          <h2 [id]="'dc-h-' + x.id">{{ legend(i, x) }}</h2>
          <p>@if (x.item) { {{ x.item }}: } {{ x.description || c.dash }}</p>
          <p class="dc-chips"><ww-status-badge [label]="defectStatus(x.status)" [tone]="x.status === 'open' ? 'warning' : 'success'" />
            @if (x.reviewFirst) { <ww-status-badge [label]="d.reviewFirst" tone="info" /> }
            @if (x.awaitingSecondCertifier) { <ww-status-badge [label]="d.awaitingSecond" tone="warning" /> }</p>
          <p data-testid="dvir-wo">{{ woLine(x) }}</p>
          @if (x.status !== 'open') { <p class="ww-hint">{{ closedLine(x) }}</p> }
          @else if (canSign) {
            <form class="ww-form dc-form" [attr.data-ww-form]="'fleet-dvir-certify-' + x.id" [attr.aria-label]="legend(i, x)" novalidate (submit)="$event.preventDefault(); certify(x)">
              <div class="ww-field" [class.is-invalid]="!!draft(x.id).errs['outcome']"><label [attr.for]="'dc-o-' + x.id">{{ s.outcome }} <span class="ww-req">{{ c.req }}</span></label>
                <select class="ww-select" [id]="'dc-o-' + x.id" [attr.name]="'dc-o-' + x.id" (change)="set(x.id, { outcome: $any($event.target).value })"
                  [attr.aria-invalid]="!!draft(x.id).errs['outcome']">
                  <option value="" [selected]="!draft(x.id).outcome">{{ s.chooseOutcome }}</option>
                  @for (o of outcomes; track o) { <option [value]="o" [selected]="draft(x.id).outcome === o">{{ outcomeText(o) }}</option> }
                </select>
                @if (draft(x.id).errs['outcome']) { <span class="ww-error">{{ draft(x.id).errs['outcome'] }}</span> }</div>
              @if (reasonShown(x.id)) {
                <div class="ww-field" [class.is-invalid]="!!draft(x.id).errs['reason']"><label [attr.for]="'dc-r-' + x.id">{{ s.reason }} <span class="ww-req">{{ c.req }}</span></label>
                  <textarea class="ww-input" rows="3" maxlength="2000" [id]="'dc-r-' + x.id" [attr.name]="'dc-r-' + x.id" [value]="draft(x.id).reason"
                    (input)="set(x.id, { reason: $any($event.target).value })" [attr.aria-invalid]="!!draft(x.id).errs['reason']"></textarea>
                  <span class="ww-hint">{{ s.reasonHint }}</span>
                  @if (draft(x.id).errs['reason']) { <span class="ww-error">{{ draft(x.id).errs['reason'] }}</span> }</div>
              }
              @if (draft(x.id).showOverride) {
                <div class="ww-field" [class.is-invalid]="!!draft(x.id).errs['override']"><label [attr.for]="'dc-v-' + x.id">{{ s.override }}</label>
                  <textarea class="ww-input" rows="2" maxlength="500" [id]="'dc-v-' + x.id" [attr.name]="'dc-v-' + x.id" [value]="draft(x.id).override"
                    (input)="set(x.id, { override: $any($event.target).value })"></textarea>
                  <span class="ww-hint">{{ s.overrideHint }}</span>
                  @if (draft(x.id).errs['override']) { <span class="ww-error">{{ draft(x.id).errs['override'] }}</span> }</div>
              }
              <ww-dvir-sign [idp]="'dc-' + x.id" [pinNeeded]="pinNeeded()" [error]="draft(x.id).errs['sign'] ?? null" [(pin)]="pin" [(confirm)]="confirm" />
              @if (draft(x.id).error) { <div class="ww-banner ww-banner--error" role="alert" data-testid="dvir-cert-refused"><div><h3>{{ s.refused }}</h3><p>{{ draft(x.id).error }}</p></div></div> }
              <div class="ww-actions"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.submit }}</button></div>
            </form>
          }
        </section>
      }
      <ww-dvir-report [report]="v" [zone]="zone()" />
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class DvirCertifyPage implements OnInit {
  readonly s = flt.certify;
  readonly sh = flt.shop;
  readonly d = flt.dvir;
  readonly c = flt.common;
  readonly outcomes = ['certified', 'repair_unnecessary', 'not_certified'];
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly saved = inject(Saved);
  readonly canSign = this.session.can('pack_records.sign');
  readonly report = signal<DvirReport | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly drafts = signal<Record<string, CertDraft>>({});
  readonly orders = signal<Record<string, WoInfo>>({});
  readonly pinNeeded = signal(badgeSession(this.session));
  readonly pin = signal('');
  readonly confirm = signal(false);
  readonly busy = signal(false);
  private id = '';
  private op = operationId();
  readonly zone = computed(() => siteZone(this.session.me(), this.report()?.siteId ?? this.report()?.vehicle?.siteId ?? this.session.siteId()));
  readonly title = computed(() => fmt(this.s.title, { vehicle: this.report()?.vehicle?.tag || this.report()?.vehicleName || '' }));
  legend = (i: number, x: DvirDefect) => fmt(this.s.defectLegend, { n: i + 1, group: groupLabel(x.groupCode) });
  defectStatus = (s: string) => flt.dvir.defectStatus[s] ?? s;
  outcomeText = (o: string) => flt.dvir.outcome[o] ?? o;
  closedLine = (x: DvirDefect) => fmt(this.s.closed, { status: this.defectStatus(x.status) });
  draft = (id: string): CertDraft => this.drafts()[id] ?? { outcome: '', reason: '', override: '', showOverride: false, reasonAsked: false, error: null, errs: {} };
  reasonShown = (id: string) => this.draft(id).outcome === 'repair_unnecessary' || this.draft(id).reasonAsked;
  wo = (x: DvirDefect): WoInfo | null => {
    if (!x.workOrderId) return null;
    const extra = this.orders()[x.workOrderId];
    return { number: x.workOrderNumber || extra?.number || '', status: x.workOrderStatus || extra?.status || '', statusLabel: extra?.statusLabel ?? null };
  };
  woLine = (x: DvirDefect) => {
    const w = this.wo(x);
    if (!w) return flt.dvir.noWorkOrder;
    return w.status ? fmt(flt.dvir.workOrderStatus, { number: w.number, status: w.statusLabel || w.status }) : fmt(flt.dvir.workOrder, { number: w.number });
  };

  ngOnInit(): void {
    this.route.paramMap.subscribe((p) => {
      this.id = p.get('id') ?? '';
      void this.load();
    });
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const v = await this.api.get<DvirReport>(`/fleet/dvir/${encodeURIComponent(this.id)}`);
      this.report.set(v);
      for (const x of v.defects ?? []) if (x.workOrderId && (!x.workOrderNumber || !x.workOrderStatus)) void this.loadOrder(x.workOrderId);
    } catch (x) {
      this.report.set(null);
      this.error.set(x as ApiError);
    }
  }

  /** The work order's number and status when the defect names only its id (work_orders.view; the line keeps the id-less text otherwise). */
  private async loadOrder(id: string): Promise<void> {
    try {
      const w = await this.api.get<{ number: string; status: string; statusLabel?: string }>(`/work-orders/${encodeURIComponent(id)}`);
      this.orders.update((m) => ({ ...m, [id]: { number: w.number, status: w.status, statusLabel: w.statusLabel ?? null } }));
    } catch {
      // the line names the work order without its status
    }
  }

  set(id: string, patch: Partial<CertDraft>): void {
    this.drafts.update((m) => ({ ...m, [id]: { ...this.draft(id), ...patch } }));
  }

  async certify(x: DvirDefect): Promise<void> {
    if (this.busy()) return;
    const dr = this.draft(x.id);
    const errs: Record<string, string> = {};
    if (!dr.outcome) errs['outcome'] = this.s.outcomeRequired;
    const reason = dr.reason.trim();
    if (this.reasonShown(x.id) && (reason.length < 3 || reason.length > 2000)) errs['reason'] = this.s.reasonRequired;
    const override = dr.override.trim();
    if (dr.showOverride && override && (override.length < 10 || override.length > 500)) errs['override'] = this.s.overrideRequired;
    const w = this.wo(x);
    if (dr.outcome === 'certified' && w?.status && !woCompleted(w.status)) errs['outcome'] = fmt(this.s.woNotCompleted, { number: w.number, status: w.statusLabel || w.status });
    const sig = signError(this.pinNeeded(), this.pin(), this.confirm());
    if (sig) errs['sign'] = sig;
    this.set(x.id, { errs, error: null });
    if (Object.keys(errs).length) return;
    const pin = this.pinNeeded() ? this.pin().trim() : null;
    this.pin.set('');
    this.busy.set(true);
    try {
      await this.api.post(`/fleet/dvir/${encodeURIComponent(this.id)}/certifications`, {
        scope: 'defect', defectEntryIds: [x.id], outcome: dr.outcome, reason: this.reasonShown(x.id) ? reason : null, workOrderId: x.workOrderId ?? null,
        overrideReason: dr.showOverride && override ? override : null, supersedesId: null, signature: { pin, confirm: true },
      }, { 'X-Client-Operation-Id': this.op });
      this.op = operationId();
      this.dirty.clear('fleet-dvir-certify-' + x.id);
      this.drafts.update((m) => {
        const rest = { ...m };
        delete rest[x.id];
        return rest;
      });
      this.confirm.set(false);
      this.saved.saved(fmt(this.s.saved, { group: groupLabel(x.groupCode) }));
      await this.load();
    } catch (e) {
      if (!keepsOperation(e)) this.op = operationId();
      const f = refusalOf(e, this.s.refused);
      const now = this.draft(x.id);
      if (f.code === 'pin_required') { this.pinNeeded.set(true); this.set(x.id, { errs: { sign: flt.sign.pinRequired } }); }
      else if (f.code === 'pin_invalid') this.set(x.id, { errs: { sign: flt.sign.pinInvalid } });
      else if (f.code === 'reason_required') this.set(x.id, { reasonAsked: true, errs: { reason: this.s.reasonRequired } });
      else if (f.code === 'certification_separation') this.set(x.id, { showOverride: true, error: f.text });
      else {
        this.set(x.id, { ...now, error: f.text });
        if (f.code === 'hold_already_cleared' || f.code === 'certification_irreversible') void this.load();
      }
    } finally {
      this.busy.set(false);
    }
  }
}

interface SettingDraftForm { value: string; reason: string; from: string; errs: Record<string, string> }

/**
 * Run 13 R2 (FLT-25, FLT-56-AC4; D6; contract 3): scr-flt-settings (/fleet/settings, fleet.view; changes need fleet.administer at the site,
 * the server decides). The seven Fleet settings in force at the chosen site (or the organization value) with where the value comes from
 * (site, organization, pack default) and the drafts; a draft is a value with a reason and an effective date (site date, not in the past);
 * a different administrator approves it, the drafter or another administrator withdraws it with a reason. 409 approver_must_differ and
 * setting_not_draft are shown at the draft; the list is read again after each change.
 */
@Component({
  selector: 'ww-fleet-settings',
  imports: [StateBanner, FleetNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:block;min-width:0}.st-drafts{list-style:none;margin:0;padding:0;display:grid;gap:var(--ww-s2)}
    .st-form textarea,.st-form input[type=text]{width:100%;box-sizing:border-box}.st-draft{overflow-wrap:anywhere}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <ww-fleet-nav />
    <form role="search" class="ww-form" [attr.aria-label]="s.site" (submit)="$event.preventDefault()" novalidate>
      <div class="ww-field"><label for="st-site">{{ s.site }}</label>
        <select class="ww-select" id="st-site" name="siteId" (change)="siteId.set($any($event.target).value)">
          <option value="" [selected]="!siteId()">{{ s.organization }}</option>
          @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="siteId() === x.id">{{ x.name }}</option> }
        </select></div>
    </form>
    @if (!canEdit) { <p><span class="ww-chip ww-chip--info">{{ s.readOnly }}</span></p> }
    <ww-state [error]="error()" [what]="s.title" (retry)="load()" />
    @if (rows(); as list) {
      @for (r of list; track r.key) {
        <section class="ww-card" [attr.data-setting]="r.key" [attr.aria-labelledby]="'st-h-' + slug(r.key)">
          <h2 [id]="'st-h-' + slug(r.key)">{{ label(r.key) }}</h2>
          <dl class="ww-kv"><dt>{{ s.value }}</dt><dd data-testid="setting-value">{{ text(r.key, r.value) }}</dd>
            <dt>{{ s.source }}</dt><dd data-testid="setting-source">{{ source(r.source) }}</dd></dl>
          <h3>{{ s.drafts }}</h3>
          @if (r.drafts?.length) {
            <ul class="st-drafts">@for (x of r.drafts!; track x.id) {
              <li class="st-draft" [attr.data-draft]="x.id"><p>{{ draftLine(r.key, x) }}</p>
                @if (canEdit && (x.status ?? 'draft') === 'draft') {
                  <div class="ww-actions"><button class="ww-btn ww-btn--primary" type="button" [disabled]="busy()" (click)="approve(x)">{{ s.approve }}</button>
                    <button class="ww-btn" type="button" [disabled]="busy()" (click)="withdrawOpen.set(x.id)">{{ s.withdraw }}</button></div>
                  @if (withdrawOpen() === x.id) {
                    <form class="ww-form st-form" [attr.data-ww-form]="'fleet-setting-withdraw-' + x.id" [attr.aria-label]="s.withdraw" novalidate (submit)="$event.preventDefault(); withdraw(x)">
                      <div class="ww-field" [class.is-invalid]="!!withdrawErr()"><label [attr.for]="'st-w-' + x.id">{{ s.withdrawReason }} <span class="ww-req">{{ c.req }}</span></label>
                        <input class="ww-input" type="text" maxlength="500" [id]="'st-w-' + x.id" [attr.name]="'st-w-' + x.id" [value]="withdrawReason()" (input)="withdrawReason.set($any($event.target).value)" />
                        @if (withdrawErr()) { <span class="ww-error">{{ withdrawErr() }}</span> }</div>
                      <div class="ww-actions"><button class="ww-btn" type="button" (click)="withdrawOpen.set(null)">{{ c.cancel }}</button>
                        <button class="ww-btn ww-btn--danger" type="submit" [disabled]="busy()">{{ s.withdraw }}</button></div>
                    </form>
                  }
                }
                @if (rowError()[x.id]) { <div class="ww-banner ww-banner--error" role="alert" data-testid="setting-refused"><div><p>{{ rowError()[x.id] }}</p></div></div> }
              </li>
            }</ul>
          } @else { <p>{{ s.noDrafts }}</p> }
          @if (canEdit) {
            <form class="ww-form st-form" [attr.data-ww-form]="'fleet-setting-' + r.key" [attr.aria-label]="s.draft" novalidate (submit)="$event.preventDefault(); draft(r.key)">
              <h3>{{ s.draft }}</h3>
              <div class="ww-field" [class.is-invalid]="!!form(r.key).errs['value']"><label [attr.for]="'st-v-' + slug(r.key)">{{ s.newValue }} <span class="ww-req">{{ c.req }}</span></label>
                @switch (kind(r.key)) {
                  @case ('bool') {
                    <select class="ww-select" [id]="'st-v-' + slug(r.key)" [attr.name]="'st-v-' + slug(r.key)" (change)="setForm(r.key, { value: $any($event.target).value })">
                      <option value="" [selected]="!form(r.key).value"></option><option value="true" [selected]="form(r.key).value === 'true'">{{ s.on }}</option>
                      <option value="false" [selected]="form(r.key).value === 'false'">{{ s.off }}</option></select>
                  }
                  @case ('mode') {
                    <select class="ww-select" [id]="'st-v-' + slug(r.key)" [attr.name]="'st-v-' + slug(r.key)" (change)="setForm(r.key, { value: $any($event.target).value })">
                      <option value="" [selected]="!form(r.key).value"></option>
                      <option value="per_report" [selected]="form(r.key).value === 'per_report'">{{ s.modes['per_report'] }}</option>
                      <option value="per_defect" [selected]="form(r.key).value === 'per_defect'">{{ s.modes['per_defect'] }}</option></select>
                  }
                  @default {
                    <input class="ww-input" type="text" [attr.inputmode]="kind(r.key) === 'int' ? 'numeric' : null" [attr.maxlength]="kind(r.key) === 'int' ? 4 : 200"
                      [id]="'st-v-' + slug(r.key)" [attr.name]="'st-v-' + slug(r.key)" [value]="form(r.key).value" (input)="setForm(r.key, { value: $any($event.target).value })" />
                  }
                }
                @if (form(r.key).errs['value']) { <span class="ww-error">{{ form(r.key).errs['value'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="!!form(r.key).errs['reason']"><label [attr.for]="'st-r-' + slug(r.key)">{{ s.reason }} <span class="ww-req">{{ c.req }}</span></label>
                <textarea class="ww-input" rows="2" maxlength="500" [id]="'st-r-' + slug(r.key)" [attr.name]="'st-r-' + slug(r.key)" [value]="form(r.key).reason"
                  (input)="setForm(r.key, { reason: $any($event.target).value })"></textarea>
                <span class="ww-hint">{{ s.reasonHint }}</span>
                @if (form(r.key).errs['reason']) { <span class="ww-error">{{ form(r.key).errs['reason'] }}</span> }</div>
              <div class="ww-field" [class.is-invalid]="!!form(r.key).errs['from']"><label [attr.for]="'st-f-' + slug(r.key)">{{ s.effectiveFrom }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input" type="date" [id]="'st-f-' + slug(r.key)" [attr.name]="'st-f-' + slug(r.key)" [value]="form(r.key).from" (change)="setForm(r.key, { from: $any($event.target).value })" />
                <span class="ww-hint">{{ s.effectiveHint }}</span>
                @if (form(r.key).errs['from']) { <span class="ww-error">{{ form(r.key).errs['from'] }}</span> }</div>
              @if (form(r.key).errs['server']) { <div class="ww-banner ww-banner--error" role="alert" data-testid="setting-refused"><div><p>{{ form(r.key).errs['server'] }}</p></div></div> }
              <div class="ww-actions"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.saveDraft }}</button></div>
            </form>
          }
        </section>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class FleetSettingsPage {
  readonly s = flt.settings;
  readonly c = flt.common;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly saved = inject(Saved);
  readonly canEdit = this.session.can('fleet.administer');
  readonly sites = computed(() => this.session.me()?.sites ?? []);
  readonly siteId = signal(this.session.siteId() || this.session.me()?.sites?.[0]?.id || '');
  readonly rows = signal<FleetSettingRow[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly forms = signal<Record<string, SettingDraftForm>>({});
  readonly rowError = signal<Record<string, string>>({});
  readonly withdrawOpen = signal<string | null>(null);
  readonly withdrawReason = signal('');
  readonly withdrawErr = signal<string | null>(null);
  readonly busy = signal(false);
  readonly today = computed(() => siteDate(Date.now(), siteZone(this.session.me(), this.siteId())));
  slug = (key: string) => key.replace(/\./g, '-');
  label = (key: string) => this.s.labels[key] ?? key;
  kind = settingKind;
  text = settingText;
  source = (src: string | null | undefined) => (src ? (this.s.sources[src] ?? src) : flt.common.dash);
  draftLine = (key: string, x: FleetSettingDraft) => fmt(this.s.draftLine, {
    value: settingText(key, x.value), from: x.effectiveFrom ?? flt.common.dash, who: x.draftedByName || flt.common.dash, reason: x.reason ?? '',
  });
  form = (key: string): SettingDraftForm => this.forms()[key] ?? { value: '', reason: '', from: this.today(), errs: {} };

  constructor() {
    effect(() => {
      this.siteId();
      untracked(() => void this.load());
    });
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const list = itemsOf<FleetSettingRow>(await this.api.get<unknown>('/fleet/settings', { siteId: this.siteId() || null }));
      // the seven keys in their fixed order; a key the server does not list yet still shows (its pack default)
      this.rows.set(SETTING_KEYS.map((k) => list.find((r) => r.key === k) ?? { key: k, value: null, source: 'pack_default', drafts: [] })
        .concat(list.filter((r) => !(SETTING_KEYS as readonly string[]).includes(r.key))));
    } catch (x) {
      this.rows.set(null);
      this.error.set(x as ApiError);
    }
  }

  setForm(key: string, patch: Partial<SettingDraftForm>): void {
    this.forms.update((m) => ({ ...m, [key]: { ...this.form(key), ...patch } }));
  }

  async draft(key: string): Promise<void> {
    if (this.busy()) return;
    const f = this.form(key);
    const errs: Record<string, string> = {};
    const parsed = parseSetting(key, f.value);
    if ('error' in parsed) errs['value'] = parsed.error;
    const reason = f.reason.trim();
    if (reason.length < 3 || reason.length > 500) errs['reason'] = this.s.reasonRequired;
    if (!f.from) errs['from'] = this.s.effectiveRequired;
    this.setForm(key, { errs });
    if (Object.keys(errs).length) return;
    this.busy.set(true);
    try {
      await this.api.put(`/fleet/settings/${encodeURIComponent(key)}`, { siteId: this.siteId() || null, value: 'value' in parsed ? parsed.value : null, reason, effectiveFrom: f.from },
        { 'X-Client-Operation-Id': operationId() });
      this.dirty.clear('fleet-setting-' + key);
      this.forms.update((m) => {
        const rest = { ...m };
        delete rest[key];
        return rest;
      });
      this.saved.saved(this.s.drafted);
      await this.load();
    } catch (x) {
      const r = refusalOf(x, this.s.valueInvalid);
      const fe = x instanceof ApiError ? x.fieldErrors() : {};
      const valueErr = Object.entries(fe).find(([k]) => k.toLowerCase().includes('value'))?.[1];
      const fromErr = Object.entries(fe).find(([k]) => k.toLowerCase().includes('effective'))?.[1];
      this.setForm(key, { errs: { ...(valueErr ? { value: valueErr } : {}), ...(fromErr ? { from: fromErr } : {}), ...(!valueErr && !fromErr ? { server: r.text } : {}) } });
    } finally {
      this.busy.set(false);
    }
  }

  async approve(x: FleetSettingDraft): Promise<void> {
    await this.decide(x, `/fleet/settings/${encodeURIComponent(x.id)}/approve`, {}, this.s.approved);
  }

  async withdraw(x: FleetSettingDraft): Promise<void> {
    const reason = this.withdrawReason().trim();
    if (reason.length < 3 || reason.length > 500) {
      this.withdrawErr.set(this.s.reasonRequired);
      return;
    }
    this.withdrawErr.set(null);
    if (await this.decide(x, `/fleet/settings/${encodeURIComponent(x.id)}/withdraw`, { reason }, this.s.withdrawn)) {
      this.dirty.clear('fleet-setting-withdraw-' + x.id);
      this.withdrawOpen.set(null);
      this.withdrawReason.set('');
    }
  }

  private async decide(x: FleetSettingDraft, path: string, body: Record<string, unknown>, done: string): Promise<boolean> {
    if (this.busy()) return false;
    this.busy.set(true);
    this.rowError.update((m) => ({ ...m, [x.id]: '' }));
    try {
      await this.api.post(path, body, { 'X-Client-Operation-Id': operationId() });
      this.saved.saved(done);
      await this.load();
      return true;
    } catch (e) {
      const r = refusalOf(e, flt.dvirForm.refused);
      this.rowError.update((m) => ({ ...m, [x.id]: r.code === 'setting_not_draft' ? this.s.notDraft : r.code === 'approver_must_differ' ? this.s.approverMustDiffer : r.text }));
      if (r.code === 'setting_not_draft') void this.load();
      return false;
    } finally {
      this.busy.set(false);
    }
  }
}
