import { ChangeDetectionStrategy, Component, OnInit, computed, effect, inject, signal, untracked } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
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
import { isoInstant, itemsOf, keepsOperation, operationId, siteZone } from '../pack-records/pack-models';
import {
  DefectDraft, DvirMineRow, DvirPosted, DvirReport, DvirStart, countOf, dvirBody, groupLabel, groupsOf, isFuture, isLate, meterValid, refusalOf, siteDate,
} from './dvir-models';
import { DvirReportView, DvirReviewForm, DvirSign, badgeSession, signError } from './dvir-parts';
import { FleetNav } from './fleet-pages';

const FORM_KEY = 'fleet-dvir-new';
const LATE_MAX = 500;
const DESCRIPTION_MAX = 2000;

/** The zone of a vehicle's site (the answer's, else the person's site, else the organization's). */
function zoneFor(session: Session, v: { siteId?: string | null; siteTimeZone?: string | null } | null | undefined): string {
  return v?.siteTimeZone || siteZone(session.me(), v?.siteId ?? session.siteId());
}

/** 404 and 403 read as "not available to you" (RS: the same unknown-id body for another org, another site or a pack that is off). */
const unavailable = (e: ApiError | null) => !!e && (e.kind === 'not-found' || e.kind === 'denied');

/**
 * Run 13 R2 (FLT-24, FLT-30, FLT-31, FLT-34; spec R2 section 6): scr-flt-start (/fleet/start/:assetId, checklists.execute; also the "Start a
 * report" action of the scan screen). The vehicle, a hold banner per active hold with who to call (the site's contact text), the last report
 * and its certifications, the defects reported by others, the driver's review of the last report when one is asked for (own PIN on a badge
 * session) and Start report. One column at 320 px.
 */
@Component({
  selector: 'ww-fleet-start',
  imports: [RouterLink, StateBanner, StatusBadge, DvirReviewForm, FleetNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:block;min-width:0}.fs-actions .ww-btn{min-height:48px}@media (max-width:480px){.fs-actions .ww-btn{flex:1 1 100%}}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ title() }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <ww-fleet-nav />
    @if (unavailable(error())) {
      <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
        <div><h2>{{ d.notFound }}</h2><p>{{ d.notFoundBody }}</p></div></div>
    } @else {
      <ww-state [error]="error()" [what]="d.what" (retry)="load()" />
    }
    @if (start(); as v) {
      @for (h of v.holds ?? []; track h.id) {
        <div class="ww-banner ww-banner--hold" role="status" data-testid="dvir-held"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
          <div><h2>{{ s.heldTitle }}</h2>@if (h.reason) { <p>{{ heldReason(h.reason) }}</p> }@if (h.startedAt) { <p>{{ heldSince(h.startedAt) }}</p> }
            <p data-testid="dvir-contact"><strong>{{ h.contactText ? call(h.contactText) : s.callUnknown }}</strong></p></div></div>
      }
      <div class="ww-card"><h2>{{ s.lastTitle }}</h2>
        @if (v.lastReport; as l) {
          <p data-testid="dvir-last">{{ lastLine(l.checkKind, l.occurredAt) }}</p>
          @if (l.defects?.length) {
            <ul>@for (x of l.defects!; track x.id) { <li>{{ group(x.groupCode) }}: {{ x.description || c.dash }}
              <ww-status-badge [label]="defectStatus(x.status)" [tone]="x.status === 'open' ? 'warning' : 'success'" /></li> }</ul>
          }
          @for (x of l.certifications ?? []; track x.id) { <p>{{ certLine(x.outcome, x.recordedAt ?? x.certifiedAt, x.certifiedByName ?? x.certifierName) }}</p> }
        } @else { <p>{{ s.noLast }}</p> }
        @if (others(); as n) { <p class="ww-hint" data-testid="dvir-others">{{ othersLine(n) }}</p> }
      </div>
      @if (v.reviewRequired && v.lastReport && !reviewed()) {
        <div class="ww-card" data-testid="dvir-review-prompt"><h2>{{ s.reviewTitle }}</h2><p>{{ s.reviewIntro }}</p>
          <ww-dvir-review [reportId]="v.lastReport.id" [defects]="v.lastReport.defects ?? []" [pinHelp]="v.pinHelp ?? null" (reviewed)="onReviewed()" /></div>
      } @else if (reviewed()) { <p role="status" data-testid="dvir-reviewed">{{ s.reviewDone }}</p> }
      <div class="ww-actions fs-actions"><a class="ww-btn ww-btn--primary" [routerLink]="['/fleet/dvir/new', v.vehicle.id]">{{ s.startReport }}</a>
        <a class="ww-btn" routerLink="/fleet/dvir/mine">{{ d.back }}</a></div>
      @if (v.pinHelp) { <p class="ww-hint"><strong>{{ s.pinHelpTitle }}</strong> {{ v.pinHelp }}</p> }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class FleetStartPage implements OnInit {
  readonly s = flt.start;
  readonly d = flt.dvir;
  readonly c = flt.common;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly session = inject(Session);
  private readonly saved = inject(Saved);
  readonly start = signal<DvirStart | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly reviewed = signal(false);
  private assetId = '';
  readonly unavailable = unavailable;
  readonly zone = computed(() => zoneFor(this.session, this.start()?.vehicle));
  readonly title = computed(() => fmt(this.s.title, { vehicle: this.start()?.vehicle.tag || this.start()?.vehicle.name || '' }).replace(/:\s*$/, ''));
  readonly others = computed(() => countOf(this.start()?.reportedByOthers?.open));
  heldReason = (r: string) => fmt(this.s.heldReason, { reason: r });
  heldSince = (iso: string) => fmt(this.s.heldSince, { when: whenIn(iso, this.zone()) });
  call = (contact: string) => fmt(this.s.call, { contact });
  group = (code: string) => groupLabel(code, this.start()?.groups);
  defectStatus = (s: string) => flt.dvir.defectStatus[s] ?? s;
  lastLine = (kind: string | null | undefined, at: string | null | undefined) =>
    fmt(this.s.lastLine, { kind: kind ? (flt.dvir.kinds[kind] ?? kind) : flt.common.dash, when: whenIn(at, this.zone()) });
  certLine = (outcome: string, at: string | null | undefined, who: string | null | undefined) =>
    fmt(flt.dvir.certLine, { outcome: flt.dvir.outcome[outcome] ?? outcome, when: whenIn(at, this.zone()), who: who || flt.common.dash });
  othersLine = (n: number) => fmt(this.s.reportedByOthers, { n });

  ngOnInit(): void {
    this.route.paramMap.subscribe((p) => {
      this.assetId = p.get('assetId') ?? '';
      void this.load();
    });
  }

  async load(): Promise<void> {
    this.error.set(null);
    this.start.set(null);
    try {
      this.start.set(await this.api.get<DvirStart>(`/fleet/dvir/start/${encodeURIComponent(this.assetId)}`));
    } catch (x) {
      this.error.set(x as ApiError);
    }
  }

  onReviewed(): void {
    this.reviewed.set(true);
    this.saved.saved(flt.review.saved);
  }
}

/**
 * Run 13 R2 (FLT-23, FLT-25, FLT-26, FLT-27, FLT-30, FLT-33; D2; spec R2 section 6): scr-flt-dvir-new (/fleet/dvir/new/:assetId,
 * checklists.execute). The inspection time (site wall clock, zone named; empty = now), each of the twelve groups OK or Defect, a description
 * per defect (item optional), the odometer, the late-entry reason when the inspection is more than the margin ago or the server asks for it,
 * and the signature (own PIN on a badge session, a confirmation otherwise). A one-step "No defects: sign report" path when the site allows it
 * and the vehicle is not held. POST /fleet/dvir with X-Client-Operation-Id (kept for a retry after an answer that was not definitive). The
 * answer names the holds and work orders and asks "Another vehicle?". The PIN is cleared after every attempt (never kept on the device).
 */
@Component({
  selector: 'ww-dvir-new',
  imports: [RouterLink, StateBanner, DvirSign, FleetNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:block;min-width:0}
    .dn-group{border:1px solid var(--ww-border);border-radius:var(--ww-radius,6px);padding:var(--ww-s3);margin:0 0 var(--ww-s3);min-width:0}
    .dn-group legend{font-weight:600;padding:0 var(--ww-s1)}
    .dn-opts{display:flex;flex-wrap:wrap;gap:var(--ww-s2)}
    .dn-opt{display:inline-flex;align-items:center;gap:var(--ww-s2);min-height:44px;min-width:44px;padding:0 var(--ww-s3);border:1px solid var(--ww-border);border-radius:var(--ww-radius,6px);cursor:pointer}
    .dn-opt input{width:22px;height:22px}
    .dn-form textarea,.dn-form input[type=text],.dn-form input[type=datetime-local]{width:100%;box-sizing:border-box}
    .dn-actions .ww-btn{min-height:48px}@media (max-width:480px){.dn-actions .ww-btn{flex:1 1 100%}}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ f.crumb }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ title() }}</h1><p class="ww-sub">{{ f.intro }}</p></div></div>
    <ww-fleet-nav />
    @if (unavailable(error())) {
      <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
        <div><h2>{{ d.notFound }}</h2><p>{{ d.notFoundBody }}</p></div></div>
    } @else {
      <ww-state [error]="error()" [what]="d.what" (retry)="load()" />
    }
    @if (posted(); as p) {
      <div class="ww-banner ww-banner--success" role="status" id="dvir-posted" tabindex="-1" data-testid="dvir-posted"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span>
        <div><h2>{{ postedLine() }}</h2>
          @if (p.holds?.length) { <p data-testid="dvir-posted-holds">{{ holdsLine(p.holds!.length) }}</p> }
          @if (ordersLine(); as o) { <p>{{ o }}</p> }</div></div>
      <div class="ww-card" data-testid="dvir-another"><h2>{{ f.anotherTitle }}</h2>
        <div class="ww-actions dn-actions"><a class="ww-btn ww-btn--primary" routerLink="/assets/scan">{{ f.scanNext }}</a>
          <a class="ww-btn" routerLink="/fleet/dvir/mine">{{ f.mine }}</a>
          <a class="ww-btn" [routerLink]="['/fleet/dvir', p.id]">{{ d.what }}</a></div></div>
    } @else if (start(); as v) {
      @if (held()) {
        <div class="ww-banner ww-banner--hold" role="status" data-testid="dvir-held"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
          <div><h2>{{ st.heldTitle }}</h2><p>{{ f.heldNoDefect }}</p>
            @if (contact(); as k) { <p><strong>{{ k }}</strong></p> }</div></div>
      }
      @if (refused(); as r) {
        <div class="ww-banner ww-banner--error" role="alert" id="dvir-refused" tabindex="-1" data-testid="dvir-refused"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ f.refused }}</h2><p>{{ r }}</p></div></div>
      }
      <form class="ww-form dn-form" [attr.data-ww-form]="key" [attr.aria-label]="title()" novalidate (submit)="$event.preventDefault(); submit(false)">
        <div class="ww-field" [class.is-invalid]="!!errs()['occurred']"><label for="dn-occ">{{ f.occurredAt }} <span class="ww-req">{{ c.opt }}</span></label>
          <input class="ww-input" id="dn-occ" name="dn-occ" type="datetime-local" [value]="occurred()" (input)="occurred.set($any($event.target).value)"
            [attr.aria-invalid]="!!errs()['occurred']" [attr.aria-describedby]="'dn-occ-h' + (errs()['occurred'] ? ' dn-occ-e' : '')" />
          <span class="ww-hint" id="dn-occ-h">{{ occurredHint() }}</span>
          @if (errs()['occurred']) { <span class="ww-error" id="dn-occ-e">{{ errs()['occurred'] }}</span> }</div>

        @if (lateShown()) {
          <div class="ww-field" [class.is-invalid]="!!errs()['late']" data-testid="dvir-late"><label for="dn-late">{{ f.lateReason }} <span class="ww-req">{{ c.req }}</span></label>
            <textarea class="ww-input" id="dn-late" name="dn-late" rows="2" [attr.maxlength]="lateMax" [value]="lateReason()" (input)="lateReason.set($any($event.target).value)"
              [attr.aria-invalid]="!!errs()['late']" [attr.aria-describedby]="'dn-late-h' + (errs()['late'] ? ' dn-late-e' : '')"></textarea>
            <span class="ww-hint" id="dn-late-h">{{ lateHint() }}</span>
            @if (errs()['late']) { <span class="ww-error" id="dn-late-e">{{ errs()['late'] }}</span> }</div>
        }

        @if (quickAllowed()) {
          <div class="ww-card" data-testid="dvir-quick"><h2>{{ f.noDefectTitle }}</h2><p>{{ f.noDefectBody }}</p>
            <ww-dvir-sign idp="dnq" [pinNeeded]="pinNeeded()" [pinHelp]="v.pinHelp ?? null" [error]="quickSignErr()" [(pin)]="pin" [(confirm)]="confirm" />
            <div class="ww-actions dn-actions"><button class="ww-btn ww-btn--primary" type="button" [disabled]="busy()" (click)="submit(true)">{{ busy() ? f.signing : f.noDefectButton }}</button></div></div>
        } @else if (v.noDefectAllowed === false) { <p class="ww-hint">{{ f.noDefectOff }}</p> }

        <fieldset class="ww-fieldset"><legend>{{ f.groupsLegend }}</legend>
          @if (starter(); as sl) { <p class="ww-hint">{{ sl }}</p> }
          @for (g of groups(); track g.code) {
            <fieldset class="dn-group" [attr.data-group]="g.code" [class.is-invalid]="!!errs()['g-' + g.code]">
              <legend>{{ g.label || group(g.code) }}</legend>
              <div class="dn-opts">
                <label class="dn-opt"><input type="radio" [attr.name]="'dn-g-' + g.code" value="ok" [checked]="results()[g.code] === 'ok'" (change)="setResult(g.code, 'ok')" />{{ f.ok }}</label>
                <label class="dn-opt"><input type="radio" [attr.name]="'dn-g-' + g.code" value="defect" [checked]="results()[g.code] === 'defect'" (change)="setResult(g.code, 'defect')" />{{ f.defect }}</label>
                @if (g.reviewFirst) { <span class="ww-chip ww-chip--info">{{ d.reviewFirst }}</span> }
              </div>
              @if (errs()['g-' + g.code]) { <span class="ww-error" [id]="'dn-g-' + g.code + '-e'">{{ errs()['g-' + g.code] }}</span> }
              @if (results()[g.code] === 'defect') {
                <div class="ww-field"><label [attr.for]="'dn-i-' + g.code">{{ f.item }}</label>
                  <input class="ww-input" type="text" [id]="'dn-i-' + g.code" [attr.name]="'dn-i-' + g.code" maxlength="200" [value]="defect(g.code).item"
                    (input)="setDefect(g.code, 'item', $any($event.target).value)" /></div>
                <div class="ww-field" [class.is-invalid]="!!errs()['d-' + g.code]"><label [attr.for]="'dn-d-' + g.code">{{ f.description }} <span class="ww-req">{{ c.req }}</span></label>
                  <textarea class="ww-input" rows="2" [id]="'dn-d-' + g.code" [attr.name]="'dn-d-' + g.code" [attr.maxlength]="descriptionMax" [value]="defect(g.code).description"
                    (input)="setDefect(g.code, 'description', $any($event.target).value)" [attr.aria-invalid]="!!errs()['d-' + g.code]"
                    [attr.aria-describedby]="errs()['d-' + g.code] ? 'dn-d-' + g.code + '-e' : null"></textarea>
                  @if (errs()['d-' + g.code]) { <span class="ww-error" [id]="'dn-d-' + g.code + '-e'">{{ errs()['d-' + g.code] }}</span> }</div>
              }
            </fieldset>
          }
        </fieldset>

        <div class="ww-field" [class.is-invalid]="!!errs()['meter']"><label for="dn-meter">{{ f.meter }}</label>
          <input class="ww-input" id="dn-meter" name="dn-meter" type="text" inputmode="decimal" maxlength="20" [value]="meter()" (input)="meter.set($any($event.target).value)"
            [attr.aria-invalid]="!!errs()['meter']" [attr.aria-describedby]="'dn-meter-h' + (errs()['meter'] ? ' dn-meter-e' : '')" />
          <span class="ww-hint" id="dn-meter-h">{{ f.meterHint }}</span>
          @if (errs()['meter']) { <span class="ww-error" id="dn-meter-e">{{ errs()['meter'] }}</span> }</div>

        <ww-dvir-sign idp="dn" [pinNeeded]="pinNeeded()" [pinHelp]="v.pinHelp ?? null" [error]="signErr()" [(pin)]="pin" [(confirm)]="confirm" />
        <div class="ww-actions dn-actions"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ busy() ? f.signing : f.sign }}</button>
          <a class="ww-btn" [routerLink]="['/fleet/start', v.vehicle.id]">{{ c.cancel }}</a></div>
      </form>
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class DvirNewPage implements OnInit {
  readonly f = flt.dvirForm;
  readonly st = flt.start;
  readonly d = flt.dvir;
  readonly c = flt.common;
  readonly key = FORM_KEY;
  readonly lateMax = LATE_MAX;
  readonly descriptionMax = DESCRIPTION_MAX;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly saved = inject(Saved);
  readonly unavailable = unavailable;
  private assetId = '';
  private op = operationId();

  readonly start = signal<DvirStart | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly occurred = signal('');
  readonly results = signal<Record<string, 'ok' | 'defect' | ''>>({});
  readonly defects = signal<Record<string, DefectDraft>>({});
  readonly meter = signal('');
  readonly lateReason = signal('');
  /** The server asked for the late reason (422 fleet_dvir_late_reason_required) where the page's own clock did not see the lateness. */
  readonly lateAsked = signal(false);
  readonly pinNeeded = signal(badgeSession(this.session));
  readonly pin = signal('');
  readonly confirm = signal(false);
  readonly errs = signal<Record<string, string>>({});
  readonly signErr = signal<string | null>(null);
  readonly quickSignErr = signal<string | null>(null);
  readonly refused = signal<string | null>(null);
  readonly noDefectRefused = signal(false);
  readonly busy = signal(false);
  readonly posted = signal<DvirPosted | null>(null);
  /** The clock the late and future checks read (moved on every input so the box appears as the time is typed). */
  private readonly now = signal(Date.now());

  readonly zone = computed(() => zoneFor(this.session, this.start()?.vehicle));
  readonly vehicleName = computed(() => this.start()?.vehicle.tag || this.start()?.vehicle.name || '');
  readonly title = computed(() => fmt(this.f.title, { vehicle: this.vehicleName() }));
  readonly groups = computed(() => groupsOf(this.start()));
  readonly held = computed(() => (this.start()?.holds?.length ?? 0) > 0);
  readonly contact = computed(() => {
    const t = this.start()?.holds?.find((h) => !!h.contactText)?.contactText;
    return t ? fmt(flt.start.call, { contact: t }) : null;
  });
  readonly starter = computed(() => {
    const label = this.start()?.starterLabel ?? this.start()?.groups?.find((g) => !!g.starterLabel)?.starterLabel;
    return label ? fmt(this.f.starterNote, { label }) : null;
  });
  readonly occurredIso = computed(() => (this.occurred() ? isoInstant(this.occurred(), this.zone()) : null));
  readonly margin = computed(() => this.start()?.lateMarginMinutes ?? null);
  readonly lateShown = computed(() => this.lateAsked() || isLate(this.occurredIso(), this.now(), this.margin()));
  readonly quickAllowed = computed(() => this.start()?.noDefectAllowed !== false && !this.held() && !this.noDefectRefused()
    && !Object.values(this.results()).some((r) => r === 'defect'));
  readonly occurredHint = computed(() => fmt(this.f.occurredHint, { zone: this.zone() }));
  readonly lateHint = computed(() => fmt(this.f.lateHint, { minutes: this.margin() ?? flt.common.dash }));
  readonly postedLine = computed(() => fmt(this.f.posted, { vehicle: this.vehicleName() }));
  readonly ordersLine = computed(() => {
    const list = (this.posted()?.workOrders ?? []).map((w) => w.number).filter(Boolean);
    return list.length ? fmt(this.f.postedOrders, { numbers: list.join(', ') }) : null;
  });
  holdsLine = (n: number) => fmt(this.f.postedHolds, { n });
  group = (code: string) => groupLabel(code, this.start()?.groups);
  defect = (code: string): DefectDraft => this.defects()[code] ?? { groupCode: code, item: '', description: '' };

  constructor() {
    // the late box follows the typed time: the page's clock moves with each change of the inspection time
    effect(() => {
      this.occurred();
      untracked(() => this.now.set(Date.now()));
    });
  }

  ngOnInit(): void {
    this.route.paramMap.subscribe((p) => {
      this.assetId = p.get('assetId') ?? '';
      void this.load();
    });
  }

  async load(): Promise<void> {
    this.error.set(null);
    this.start.set(null);
    this.posted.set(null);
    try {
      this.start.set(await this.api.get<DvirStart>(`/fleet/dvir/start/${encodeURIComponent(this.assetId)}`));
    } catch (x) {
      this.error.set(x as ApiError);
    }
  }

  setResult(code: string, r: 'ok' | 'defect'): void {
    this.results.update((m) => ({ ...m, [code]: r }));
    this.errs.update((e) => {
      const rest = { ...e };
        delete rest['g-' + code];
        return rest;
    });
  }

  setDefect(code: string, field: 'item' | 'description', value: string): void {
    this.defects.update((m) => ({ ...m, [code]: { ...this.defect(code), [field]: value } }));
  }

  /** Checks the form (all groups for the full path; none for the one-step no-defect path), then posts the report. */
  async submit(quick: boolean): Promise<void> {
    if (this.busy()) return;
    this.now.set(Date.now());
    this.refused.set(null);
    const e: Record<string, string> = {};
    const occurredAt = this.occurredIso();
    if (this.occurred() && !occurredAt) e['occurred'] = this.f.future;
    else if (isFuture(occurredAt, this.now(), this.start()?.futureToleranceMinutes)) e['occurred'] = this.f.future;
    const lr = this.lateReason().trim();
    if (this.lateShown() && (lr.length < 3 || lr.length > LATE_MAX)) e['late'] = this.f.lateRequired;
    if (!meterValid(this.meter())) e['meter'] = this.f.meterInvalid;
    const codes = this.groups().map((g) => g.code);
    if (!quick) {
      for (const g of codes) {
        const r = this.results()[g];
        if (!r) e['g-' + g] = fmt(this.f.groupRequired, { group: this.group(g) });
        else if (r === 'defect') {
          const t = this.defect(g).description.trim();
          if (!t) e['d-' + g] = fmt(this.f.descriptionRequired, { group: this.group(g) });
          else if (t.length > DESCRIPTION_MAX) e['d-' + g] = this.f.descriptionLong;
        }
      }
    }
    const sig = signError(this.pinNeeded(), this.pin(), this.confirm());
    (quick ? this.quickSignErr : this.signErr).set(sig);
    (quick ? this.signErr : this.quickSignErr).set(null);
    this.errs.set(e);
    if (Object.keys(e).length || sig) {
      this.focusFirst(e, quick);
      return;
    }

    const results: Record<string, 'ok' | 'defect' | ''> = quick ? Object.fromEntries(codes.map((g) => [g, 'ok' as const])) : this.results();
    const body = dvirBody({
      assetId: this.start()!.vehicle.id, occurredAt, results, defects: quick ? [] : codes.map((g) => this.defect(g)), meter: this.meter(),
      lateReason: this.lateShown() ? lr : '', pin: this.pinNeeded() ? this.pin().trim() : null, groups: codes,
    });
    this.pin.set(''); // never kept on a shared device
    this.busy.set(true);
    try {
      const answer = await this.api.post<DvirPosted>('/fleet/dvir', body, { 'X-Client-Operation-Id': this.op });
      this.op = operationId();
      this.dirty.clear(FORM_KEY);
      this.posted.set(answer);
      this.saved.saved(this.postedLine());
      setTimeout(() => document.getElementById('dvir-posted')?.focus());
    } catch (x) {
      if (!keepsOperation(x)) this.op = operationId();
      this.refusedBy(x, quick);
    } finally {
      this.busy.set(false);
    }
  }

  /** A refusal at the field it names (PIN, late reason, time, Other description), else in the banner above the form. */
  private refusedBy(x: unknown, quick: boolean): void {
    const f = refusalOf(x, this.f.refused);
    const sig = quick ? this.quickSignErr : this.signErr;
    switch (f.code) {
      case 'pin_required': this.pinNeeded.set(true); sig.set(flt.sign.pinRequired); return;
      case 'pin_invalid': sig.set(flt.sign.pinInvalid); return;
      case 'pin_not_allowed': this.pinNeeded.set(false); sig.set(flt.sign.pinNotAllowed); return;
      case 'signature_confirm_required': this.confirm.set(false); sig.set(flt.sign.confirmRequired); return; // fix round 1 (F1275)
      case 'fleet_dvir_late_reason_required':
        this.lateAsked.set(true);
        this.errs.update((e) => ({ ...e, late: this.f.lateRequired }));
        setTimeout(() => document.getElementById('dn-late')?.focus());
        return;
      case 'fleet_dvir_future_time': this.errs.update((e) => ({ ...e, occurred: this.f.future })); return;
      case 'fleet_dvir_other_description_required': this.errs.update((e) => ({ ...e, 'd-other': f.text })); return;
      case 'fleet_dvir_no_defect_check_off':
      case 'fleet_dvir_vehicle_held':
        this.noDefectRefused.set(true);
        break;
    }
    this.refused.set(f.text);
    setTimeout(() => document.getElementById('dvir-refused')?.focus());
  }

  private focusFirst(e: Record<string, string>, quick: boolean): void {
    const first = Object.keys(e)[0];
    const id = first === 'occurred' ? 'dn-occ' : first === 'late' ? 'dn-late' : first === 'meter' ? 'dn-meter'
      : first?.startsWith('d-') ? 'dn-d-' + first.slice(2) : first?.startsWith('g-') ? null : (quick ? 'dnq-pin' : 'dn-pin');
    setTimeout(() => {
      if (first?.startsWith('g-')) (document.querySelector(`[data-group="${first.slice(2)}"] input`) as HTMLElement | null)?.focus();
      else if (id) (document.getElementById(id) ?? document.getElementById(quick ? 'dnq-confirm' : 'dn-confirm'))?.focus();
      else (document.getElementById(quick ? 'dnq-pin' : 'dn-pin') ?? document.getElementById(quick ? 'dnq-confirm' : 'dn-confirm'))?.focus();
    });
  }
}

/**
 * Run 13 R2 (FLT-33; D3): scr-flt-dvir-mine (/fleet/dvir/mine, checklists.execute). The driver's own reports of the site day (today by
 * default; the site's zone), each with its vehicle, time, result, defects, holds and the late flag; "Another vehicle?" offers the scan
 * screen and Done (a badge session signs out: the device is shared).
 */
@Component({
  selector: 'ww-dvir-mine',
  imports: [RouterLink, StateBanner, EmptyState, StatusBadge, FleetNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:block;min-width:0}.dm-list{list-style:none;margin:0;padding:0;display:grid;gap:var(--ww-s2)}
    .dm-list a{display:flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:center;min-height:48px;overflow-wrap:anywhere}
    .dm-actions .ww-btn{min-height:48px}@media (max-width:480px){.dm-actions .ww-btn{flex:1 1 100%}}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <ww-fleet-nav />
    <form role="search" class="ww-form" [attr.aria-label]="s.caption" (submit)="$event.preventDefault()" novalidate>
      @if (sites().length > 1) {
        <div class="ww-field"><label for="dm-site">{{ c.site }}</label>
          <select class="ww-select" id="dm-site" name="siteId" (change)="siteId.set($any($event.target).value)">
            @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="siteId() === x.id">{{ x.name }}</option> }
          </select></div>
      }
      <div class="ww-field"><label for="dm-date">{{ s.date }}</label>
        <input class="ww-input" id="dm-date" name="date" type="date" [value]="date()" (change)="date.set($any($event.target).value)" /></div>
    </form>
    <ww-state [error]="error()" [what]="d.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (!list.length) { <ww-empty-state [title]="s.empty" [body]="s.emptyBody" /> }
      @else {
        <p class="ww-hint" role="status">{{ countLine(list.length) }}</p>
        <ul class="dm-list" data-testid="dvir-mine">@for (r of list; track r.id) {
          <li><a [routerLink]="['/fleet/dvir', r.id]" [attr.aria-label]="openLabel(r)"><strong>{{ r.vehicleName || c.dash }}</strong>
            <span>{{ at(r.occurredAt) }}</span><span>{{ kind(r.checkKind) }}</span>
            @if (r.defectCount) { <span>{{ s.defects }}: {{ r.defectCount }}</span> }
            @if (r.holdsActive) { <ww-status-badge [label]="d.held" tone="warning" /> }
            @if (r.lateEntry) { <ww-status-badge [label]="d.late" tone="warning" /> }</a></li>
        }</ul>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
    <div class="ww-card" data-testid="dvir-another"><h2>{{ f.anotherTitle }}</h2>
      <div class="ww-actions dm-actions"><a class="ww-btn ww-btn--primary" routerLink="/assets/scan">{{ f.scanNext }}</a>
        <button class="ww-btn" type="button" (click)="done()">{{ f.done }}</button></div></div>
  `,
})
export class DvirMinePage {
  readonly s = flt.mine;
  readonly f = flt.dvirForm;
  readonly d = flt.dvir;
  readonly c = flt.common;
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  readonly session = inject(Session);
  readonly sites = computed(() => this.session.me()?.sites ?? []);
  readonly siteId = signal(this.session.siteId() || this.session.me()?.sites?.[0]?.id || '');
  readonly zone = computed(() => siteZone(this.session.me(), this.siteId()));
  readonly date = signal(siteDate(Date.now(), siteZone(this.session.me(), this.siteId())));
  readonly rows = signal<DvirMineRow[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  countLine = (n: number) => fmt(this.s.count, { n });
  at = (iso: string | null | undefined) => whenIn(iso, this.zone());
  kind = (k: string | null | undefined) => (k ? (flt.dvir.kinds[k] ?? k) : flt.common.dash);
  openLabel = (r: DvirMineRow) => fmt(this.s.open, { vehicle: r.vehicleName || '' });

  constructor() {
    effect(() => {
      this.siteId();
      this.date();
      untracked(() => void this.load());
    });
  }

  async load(): Promise<void> {
    this.error.set(null);
    this.rows.set(null);
    try {
      this.rows.set(itemsOf<DvirMineRow>(await this.api.get<unknown>('/fleet/dvir/mine', { siteId: this.siteId() || null, date: this.date() || null })));
    } catch (x) {
      this.error.set(x as ApiError);
    }
  }

  /** Done: a badge session signs out (a shared device keeps no driver signed in); a password session goes home. */
  done(): void {
    if (badgeSession(this.session)) void this.session.signOut();
    else void this.router.navigateByUrl('/');
  }
}

/**
 * Run 13 R2 (FLT-31; D3, D4): scr-flt-dvir-driver (/fleet/dvir/:id, checklists.execute). The driver's limited view of a report (own report,
 * or the vehicle's last report): the report, its defects with their status, the certifications and the reviews; the review with the
 * driver's own PIN when the driver has not reviewed it yet and it is not their own report.
 */
@Component({
  selector: 'ww-dvir-driver',
  imports: [RouterLink, StateBanner, DvirReportView, DvirReviewForm, FleetNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li><a routerLink="/fleet/dvir/mine">{{ d.back }}</a></li>
      <li aria-current="page">{{ crumb() }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ crumb() }}</h1></div></div>
    <ww-fleet-nav />
    @if (unavailable(error())) {
      <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
        <div><h2>{{ d.notFound }}</h2><p>{{ d.notFoundBody }}</p></div></div>
    } @else {
      <ww-state [error]="error()" [what]="d.what" (retry)="load()" />
    }
    @if (report(); as v) {
      <ww-dvir-report [report]="v" [zone]="zone()" />
      @if (canReview()) {
        <div class="ww-card" data-testid="dvir-review-prompt"><h2>{{ st.reviewTitle }}</h2><p>{{ st.reviewIntro }}</p>
          <ww-dvir-review [reportId]="v.id" [defects]="v.defects ?? []" (reviewed)="onReviewed()" /></div>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class DvirDriverPage implements OnInit {
  readonly d = flt.dvir;
  readonly st = flt.start;
  readonly c = flt.common;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly session = inject(Session);
  private readonly saved = inject(Saved);
  readonly unavailable = unavailable;
  readonly report = signal<DvirReport | null>(null);
  readonly error = signal<ApiError | null>(null);
  private id = '';
  readonly zone = computed(() => zoneFor(this.session, { siteId: this.report()?.siteId ?? this.report()?.vehicle?.siteId, siteTimeZone: this.report()?.vehicle?.siteTimeZone }));
  readonly crumb = computed(() => fmt(flt.dvir.reportTitle, { vehicle: this.report()?.vehicle?.tag || this.report()?.vehicleName || '' }).trim());
  readonly canReview = computed(() => {
    const v = this.report();
    const me = this.session.me()?.user.id;
    if (!v || !me) return false;
    if ((v.reviews ?? []).some((r) => r.driverUserId === me)) return false;
    if (v.reviewRequired === false) return false;
    return v.reviewRequired === true || (v.driverUserId !== me && (v.defects?.length ?? 0) > 0);
  });

  ngOnInit(): void {
    this.route.paramMap.subscribe((p) => {
      this.id = p.get('id') ?? '';
      void this.load();
    });
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.report.set(await this.api.get<DvirReport>(`/fleet/dvir/${encodeURIComponent(this.id)}`));
    } catch (x) {
      this.report.set(null);
      this.error.set(x as ApiError);
    }
  }

  onReviewed(): void {
    this.saved.saved(flt.review.saved);
    void this.load();
  }
}
