import { ChangeDetectionStrategy, Component, OnInit, computed, effect, inject, signal, untracked } from '@angular/core';
import { ActivatedRoute, RouterLink, RouterLinkActive } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { ref, refR3, refR4, refR5 } from '../../core/strings/refrigerant';
import { Saved } from '../../shell/feedback';
import { DirtyTracker } from '../../shell/dirty';
import { StateBanner } from '../../shell/ui';
import { EmptyState } from '../../shell/table/empty-state';
import { WoDialog } from '../work-orders/dialog';
import { uuidv7 } from '../assets/models';
import { PackNoticeComponent } from '../safety/pack-notice';
import { ApplianceRow, ContentSummary, ProvisionalClock, ageDays, itemsOf } from './refrigerant-models';

/** The refrigerant notice code (data of the pack; the route's data.noticeCode names the same code). */
export const REFRIGERANT_NOTICE = 'refrigerant_applicability';

/** A stored code in words: "comfort_cooling" -> "Comfort cooling" (codes the strings do not name are shown this way). */
export const words = (code: string | null | undefined): string => (code ? code.charAt(0).toUpperCase() + code.slice(1).replace(/_/g, ' ') : ref.common.dash);
export const ruleSetText = (code: string | null | undefined): string => (code ? (ref.ruleSets[code] ?? words(code)) : ref.common.dash);
export const missingText = (items: string[]): string => items.map((m) => ref.missing[m] ?? words(m).toLowerCase()).join(', ');

/** The failure of a write keeps its operation id for a retry only when the answer was not definitive (no answer, timeout, 5xx). */
export const keepsOp = (x: unknown): boolean => {
  const st = (x as { status?: unknown } | null)?.status;
  return typeof st !== 'number' || st === 0 || st === 408 || st >= 500;
};

/** The links between the refrigerant screens (the shell menu keeps its one Refrigerant item), each shown by the verb its route needs. */
@Component({
  selector: 'ww-ref-nav',
  imports: [RouterLink, RouterLinkActive],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rn{display:flex;flex-wrap:wrap;gap:var(--ww-s2) var(--ww-s4);list-style:none;margin:0 0 var(--ww-s3);padding:0}
    .rn a[aria-current=page]{font-weight:600}`],
  template: `
    <nav [attr.aria-label]="s.label"><ul class="rn">
      @for (l of links; track l.route) {
        <li><a [routerLink]="l.route" routerLinkActive [routerLinkActiveOptions]="{ exact: true }" #a="routerLinkActive" [attr.aria-current]="a.isActive ? 'page' : null">{{ l.label }}</a></li>
      }
    </ul></nav>
  `,
})
export class RefrigerantNav {
  readonly s = ref.nav;
  private readonly session = inject(Session);
  readonly links = [
    { route: '/refrigerant/appliances', label: ref.nav.appliances, verb: 'refrigerant.view' },
    { route: '/refrigerant/post', label: ref.nav.post, verb: 'refrigerant.create' },
    { route: '/refrigerant/provisional', label: ref.nav.provisional, verb: 'refrigerant.view' },
    { route: '/refrigerant/cylinders', label: ref.nav.cylinders, verb: 'refrigerant.view' }, // Run 14 R2
    { route: '/refrigerant/settings', label: ref.nav.settings, verb: 'refrigerant.view' }, // Run 14 R2
    { route: '/refrigerant/exceedances', label: refR4.nav.exceedances, verb: 'refrigerant.view' }, // Run 14 R4 (spec R4 8)
    { route: '/refrigerant/confirm-tasks', label: refR4.nav.confirm, verb: 'refrigerant.view' }, // Run 14 R4
    { route: '/refrigerant/ald', label: refR5.nav.ald, verb: 'refrigerant.view' }, // Run 14 R5 (spec R5 6)
    { route: '/refrigerant/plans', label: refR5.nav.plans, verb: 'refrigerant.view' }, // Run 14 R5
    { route: '/refrigerant/chronic-leakers', label: refR5.nav.chronic, verb: 'refrigerant.view' }, // Run 14 R5
    { route: '/refrigerant/epa', label: refR5.nav.epa, verb: 'refrigerant.view' }, // Run 14 R5
    { route: '/refrigerant/restated', label: refR3.restatedList.title, verb: 'refrigerant.view' }, // Run 14 R3 (spec 8 screen 7)
    { route: '/refrigerant/self-test', label: refR3.selfTest.title, verb: 'calculations.administer' }, // Run 14 R3 (spec 8 screen 5)
    { route: '/refrigerant/notice', label: ref.nav.notice, verb: 'refrigerant.view' },
  ].filter((l) => this.session.can(l.verb));
}

/**
 * Run 14 R1 (REF-01, REF-02; spec R1 section 6): /refrigerant/notice (refrigerant.view). The applicability notice in force at the chosen site
 * through the shared ww-pack-notice (statements, "Sections not read", "This switch turns on"), and the content versions and rule-set content
 * with their effective dates from GET /refrigerant/content-summary; an "Unverified" chip with its reason while the latest content is unverified.
 */
@Component({
  selector: 'ww-ref-notice',
  imports: [PackNoticeComponent, RefrigerantNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}
      @if (unverified()) { <span class="ww-chip ww-chip--neutral" data-testid="content-unverified">{{ c.unverified }}</span> }</p></div></div>
    <ww-ref-nav />
    @if (unverified(); as u) { <p class="ww-hint" data-testid="content-unverified-reason">{{ u }}</p> }
    <ww-pack-notice [noticeCode]="code" />
    @if (summary(); as sm) {
      <section class="ww-card" aria-labelledby="rn-v"><h2 id="rn-v">{{ s.versions }}</h2>
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" data-testid="ref-content-versions"><caption class="ww-sr">{{ s.versionsCaption }}</caption>
          <thead><tr><th scope="col">{{ s.version }}</th><th scope="col">{{ s.effective }}</th><th scope="col">{{ s.status }}</th><th scope="col">{{ s.reason }}</th></tr></thead>
          <tbody>@for (v of sm.contentVersions; track v.version + v.effectiveFrom) {
            <tr><td>{{ v.version }}</td><td>{{ v.effectiveFrom }}</td>
              <td>@if (v.status === 'unverified') { <span class="ww-chip ww-chip--neutral">{{ c.unverified }}</span> } @else { {{ words(v.status) }} }</td>
              <td>{{ v.unverifiedReason ?? c.dash }}</td></tr>
          }</tbody></table></div>
        @if (sm.ruleSets.length) {
          <h3>{{ s.ruleSets }}</h3>
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" data-testid="ref-rule-sets"><caption class="ww-sr">{{ s.ruleSetsCaption }}</caption>
            <thead><tr><th scope="col">{{ s.ruleSet }}</th><th scope="col">{{ s.version }}</th><th scope="col">{{ s.effective }}</th><th scope="col">{{ s.effectiveTo }}</th><th scope="col">{{ s.citation }}</th></tr></thead>
            <tbody>@for (r of sm.ruleSets; track r.name + r.version) {
              <tr><td>{{ r.name }}</td><td>{{ r.version }}</td><td>{{ r.effectiveFrom }}</td><td>{{ r.effectiveTo ?? s.open }}</td><td>{{ r.citation || c.dash }}</td></tr>
            }</tbody></table></div>
        }
      </section>
    } @else if (summaryFailed()) { <p class="ww-hint">{{ s.summaryFailed }}</p> }
  `,
})
export class RefrigerantNoticePage implements OnInit {
  readonly s = ref.notice;
  readonly c = ref.common;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  readonly code: string = (this.route.snapshot.data['noticeCode'] as string | undefined) ?? REFRIGERANT_NOTICE;
  readonly summary = signal<ContentSummary | null>(null);
  readonly summaryFailed = signal(false);
  words = words;
  /** The unverified line of the latest content version, or null. */
  readonly unverified = computed(() => {
    const vs = this.summary()?.contentVersions ?? [];
    const v = vs[vs.length - 1];
    if (v?.status !== 'unverified') return null;
    return v.unverifiedReason ? fmt(ref.notice.unverifiedLine, { reason: v.unverifiedReason }) : ref.notice.unverifiedPlain;
  });

  ngOnInit(): void {
    void this.api.get<ContentSummary>('/refrigerant/content-summary').then(
      (v) => this.summary.set({ contentVersions: v?.contentVersions ?? [], ruleSets: v?.ruleSets ?? [], notRead: v?.notRead ?? [] }),
      () => this.summaryFailed.set(true),
    );
  }
}

/**
 * Run 14 R1 (REF-04, REF-07; spec R1 section 6): /refrigerant/appliances (refrigerant.view). The appliances of the refrigerant class at the
 * person's sites (asset list pattern): tag, name, equipment, site, rule set, category, full charge or "unknown", the incomplete and late chips;
 * filters site, rule set, incomplete and late. Each tag opens the appliance.
 */
@Component({
  selector: 'ww-ref-appliances',
  imports: [RouterLink, StateBanner, EmptyState, RefrigerantNav],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div>
      @if (canPost) { <div class="ww-actions"><a class="ww-btn ww-btn--primary" routerLink="/refrigerant/post">{{ s.post }}</a></div> }</div>
    <ww-ref-nav />
    <form role="search" class="ww-filters" [attr.aria-label]="s.filters" (submit)="$event.preventDefault()" novalidate>
      <div class="ww-field"><label for="ra-site">{{ c.site }}</label>
        <select class="ww-select" id="ra-site" name="siteId" (change)="siteId.set($any($event.target).value)">
          <option value="" [selected]="!siteId()">{{ c.allSites }}</option>
          @for (x of sites(); track x.id) { <option [value]="x.id" [selected]="siteId() === x.id">{{ x.name }}</option> }
        </select></div>
      <div class="ww-field"><label for="ra-rs">{{ s.filterRuleSet }}</label>
        <select class="ww-select" id="ra-rs" name="ruleSet" (change)="ruleSet.set($any($event.target).value)">
          <option value="" [selected]="!ruleSet()">{{ c.any }}</option>
          @for (k of ruleSetCodes; track k) { <option [value]="k" [selected]="ruleSet() === k">{{ rsText(k) }}</option> }
        </select></div>
      <div class="ww-check"><input type="checkbox" id="ra-inc" name="incomplete" [checked]="incomplete()" (change)="incomplete.set($any($event.target).checked)" /><label for="ra-inc">{{ s.filterIncomplete }}</label></div>
      <div class="ww-check"><input type="checkbox" id="ra-late" name="late" [checked]="late()" (change)="late.set($any($event.target).checked)" /><label for="ra-late">{{ s.filterLate }}</label></div>
    </form>
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (!list.length) { <ww-empty-state [title]="s.empty" [body]="s.emptyBody" /> }
      @else {
        <p class="ww-hint" role="status">{{ countLine(list.length) }}</p>
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" data-testid="ref-appliances"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.tag }}</th><th scope="col">{{ s.name }}</th><th scope="col">{{ s.equipment }}</th><th scope="col">{{ c.site }}</th>
            <th scope="col">{{ s.ruleSet }}</th><th scope="col">{{ s.category }}</th><th scope="col">{{ s.fullCharge }}</th><th scope="col">{{ s.state }}</th></tr></thead>
          <tbody>@for (r of list; track r.id) {
            <tr [attr.data-appliance]="r.tag"><td><a class="ww-rec" [routerLink]="['/refrigerant/appliances', r.id]">{{ r.tag }}</a></td><td>{{ r.name }}</td>
              <td>@if (r.parentAssetId) { <a [routerLink]="['/assets', r.parentAssetId]">{{ r.parentTag ?? c.dash }}</a> } @else { {{ c.dash }} }</td>
              <td>{{ siteName(r.siteId) }}</td><td>{{ rsText(r.ruleSet) }}</td><td>{{ words(r.category) }}</td>
              <td class="ww-num">{{ charge(r) }}</td>
              <td>@if (r.needsCompletion) { <span class="ww-chip ww-chip--warning" [title]="missingLine(r)">{{ s.incomplete }}</span> }
                @if (r.late === true) { <span class="ww-chip ww-chip--danger">{{ s.late }}</span> }
                @if (!r.needsCompletion && r.late !== true) { <span class="ww-chip ww-chip--success">{{ s.complete }}</span> }
                @if (r.needsCompletion) { <span class="ww-sr">{{ missingLine(r) }}</span> }</td></tr>
          }</tbody></table></div>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class ApplianceListPage {
  readonly s = ref.appliances;
  readonly c = ref.common;
  private readonly session = inject(Session);
  private readonly api = inject(Api);
  readonly canPost = this.session.can('refrigerant.create');
  readonly sites = computed(() => this.session.me()?.sites ?? []);
  readonly ruleSetCodes = Object.keys(ref.ruleSets);
  readonly siteId = signal(this.session.siteId() || '');
  readonly ruleSet = signal('');
  readonly incomplete = signal(false);
  readonly late = signal(false);
  readonly rows = signal<ApplianceRow[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  private seq = 0;
  words = words;
  rsText = ruleSetText;
  countLine = (n: number) => fmt(ref.appliances.count, { n });
  missingLine = (r: ApplianceRow) => fmt(ref.appliances.missing, { items: missingText(r.missing ?? []) });
  charge = (r: ApplianceRow) => (r.fullCharge?.state === 'set' && r.fullCharge.value ? fmt(ref.appliances.lb, { v: r.fullCharge.value }) : ref.common.unknown);
  siteName = (id: string) => this.sites().find((x) => x.id === id)?.name ?? ref.common.dash;

  constructor() {
    effect(() => {
      this.siteId();
      this.ruleSet();
      this.incomplete();
      this.late();
      untracked(() => void this.load());
    });
  }

  async load(): Promise<void> {
    const mine = ++this.seq;
    this.error.set(null);
    this.rows.set(null);
    try {
      const b = await this.api.get<unknown>('/refrigerant/appliances', {
        siteId: this.siteId() || null, ruleSet: this.ruleSet() || null, incomplete: this.incomplete() || null, late: this.late() || null,
      });
      if (mine === this.seq) this.rows.set(itemsOf<ApplianceRow>(b));
    } catch (x) {
      if (mine === this.seq) this.error.set(x as ApiError);
    }
  }
}

/**
 * Run 14 R1 (REF-03; spec R1 section 6): /refrigerant/provisional (refrigerant.view). The daily list of open provisional clocks at the
 * person's sites; "Decide" (refrigerant.approve) opens a dialog: convert or void with a reason of 10 to 500 characters.
 */
@Component({
  selector: 'ww-ref-provisional',
  imports: [RouterLink, StateBanner, EmptyState, RefrigerantNav, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.rp-dialog .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <ww-ref-nav />
    @if (!canApprove) { <p class="ww-hint">{{ s.needsApprove }}</p> }
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (!list.length) { <ww-empty-state [title]="s.empty" [body]="s.emptyBody" /> }
      @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table" data-testid="ref-provisional"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.subject }}</th><th scope="col">{{ c.site }}</th><th scope="col">{{ s.startedOn }}</th><th scope="col">{{ s.due }}</th>
            <th scope="col">{{ s.status }}</th><th scope="col">{{ s.age }}</th><th scope="col">{{ s.advisory }}</th>@if (canApprove) { <th scope="col"><span class="ww-sr">{{ s.decide }}</span></th> }</tr></thead>
          <tbody>@for (r of list; track r.clockId) {
            <tr [attr.data-clock]="r.clockId">
              <td>@if (applianceOf(r); as id) { <a class="ww-rec" [routerLink]="['/refrigerant/appliances', id]">{{ r.applianceTag ?? s.open }}</a> {{ r.applianceName ?? '' }} }
                @else { {{ words(r.subjectKind) }} }</td>
              <td>{{ siteName(r.siteId) }}</td><td>{{ r.startedOn ?? c.dash }}</td><td>{{ r.dueLocalDate ?? c.dash }}</td><td>{{ words(r.deadlineStatus) }}</td>
              <td class="ww-num">{{ age(r) }}</td><td>{{ r.advisoryText ?? c.dash }}</td>
              @if (canApprove) { <td><button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="decideFor(r)" (click)="open(r)">{{ s.decide }}</button></td> }</tr>
          }</tbody></table></div>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
    @if (asking(); as a) {
      <ww-wo-dialog [heading]="s.dialogTitle" [intro]="s.dialogIntro" (dismissed)="close()">
        <form class="rp-dialog" data-ww-form="ref-decide" (submit)="$event.preventDefault(); save(a)" novalidate>
          <fieldset class="ww-field" [attr.aria-describedby]="err()['decision'] ? 'rp-d-e' : null"><legend>{{ s.decision }} {{ c.req }}</legend>
            <div class="ww-radio"><input type="radio" id="rp-conv" name="decision" value="convert" [checked]="decision() === 'convert'" (change)="decision.set('convert')" /><label for="rp-conv">{{ s.convert }}</label></div>
            <div class="ww-radio"><input type="radio" id="rp-void" name="decision" value="void" [checked]="decision() === 'void'" (change)="decision.set('void')" /><label for="rp-void">{{ s.void }}</label></div>
            @if (err()['decision']) { <span class="ww-error" id="rp-d-e">{{ err()['decision'] }}</span> }
          </fieldset>
          <div class="ww-field"><label for="rp-reason">{{ s.reason }} {{ c.req }}</label>
            <textarea class="ww-textarea" id="rp-reason" name="reason" rows="3" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)"
              [attr.aria-invalid]="err()['reason'] ? true : null" [attr.aria-describedby]="err()['reason'] ? 'rp-r-e' : null"></textarea>
            @if (err()['reason']) { <span class="ww-error" id="rp-r-e">{{ err()['reason'] }}</span> }</div>
          @if (failure()) { <p class="ww-error" role="alert">{{ failure() }}</p> }
          <div class="ww-actions"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? c.saving : s.save }}</button>
            <button type="button" class="ww-btn" (click)="close()">{{ c.cancel }}</button></div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class ProvisionalPage implements OnInit {
  readonly s = ref.provisional;
  readonly c = ref.common;
  private readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly saved = inject(Saved);
  private readonly dirty = inject(DirtyTracker);
  readonly canApprove = this.session.can('refrigerant.approve');
  readonly rows = signal<ProvisionalClock[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly asking = signal<ProvisionalClock | null>(null);
  readonly decision = signal<'convert' | 'void' | ''>('');
  readonly reason = signal('');
  readonly err = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  private op: string | null = null;
  words = words;
  siteName = (id: string) => this.session.me()?.sites?.find((x) => x.id === id)?.name ?? ref.common.dash;
  /** The age the server gives (else counted from the start date). */
  age = (r: ProvisionalClock) => { const n = r.ageDays ?? ageDays(r.startedOn); return n === null ? ref.common.dash : fmt(ref.provisional.ageDays, { n }); };
  applianceOf = (r: ProvisionalClock) => r.applianceId ?? (r.subjectKind === 'asset' ? r.subjectId : null);
  decideFor = (r: ProvisionalClock) => fmt(ref.provisional.decideFor, { date: r.startedOn ?? ref.common.dash });

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.rows.set(itemsOf<ProvisionalClock>(await this.api.get<unknown>('/refrigerant/provisional-clocks')));
    } catch (x) {
      this.error.set(x as ApiError);
    }
  }

  open(r: ProvisionalClock): void {
    this.decision.set('');
    this.reason.set('');
    this.err.set({});
    this.failure.set(null);
    this.op = null;
    this.asking.set(r);
  }

  close(): void {
    this.dirty.clear('ref-decide');
    this.asking.set(null);
  }

  async save(r: ProvisionalClock): Promise<void> {
    const e: Record<string, string> = {};
    const reason = this.reason().trim();
    if (!this.decision()) e['decision'] = this.s.decisionRequired;
    if (reason.length < 10 || reason.length > 500) e['reason'] = ref.common.reasonLength;
    this.err.set(e);
    if (Object.keys(e).length || this.busy()) return;
    this.busy.set(true);
    this.failure.set(null);
    this.op ??= uuidv7();
    try {
      await this.api.post(`/refrigerant/provisional-clocks/${r.clockId}/decision`, { decision: this.decision(), reason }, { 'X-Client-Operation-Id': this.op });
      this.op = null;
      this.close();
      this.saved.saved(this.s.saved);
      await this.load();
    } catch (x) {
      if (!keepsOp(x)) this.op = null;
      const ex = x as ApiError;
      if (ex instanceof ApiError && ex.kind === 'validation') this.err.set(ex.fieldErrors());
      this.failure.set((ex as ApiError)?.problem?.detail ?? this.s.failed);
    } finally {
      this.busy.set(false);
    }
  }
}
