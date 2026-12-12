import { ChangeDetectionStrategy, ChangeDetectorRef, Component, OnInit, computed, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { tec } from '../../core/strings/technician';
import { w6 } from '../../core/strings/work-orders-r6a';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { OrderSteps } from '../checklists/models';
import { CreateAttempt, isRetryableFailure } from './client-id';
import { WoDialog } from './dialog';
import { WOM_VERIFY_FORM, WOM_VERIFY_REMOTE_FORM, WOM_VERIFY_RETURN_FORM } from './form-keys';
import { WorkOrderAssetLine, levelText, problemCode, problemDetail, siteInstant, siteTime, statusText } from './models';
import { ExecuteView } from './models-r4b';
import { itemsOf, timeViewOf } from './models-r5a';
import {
  CloseoutRound, CloseoutView, FAILURE_KINDS, FailureCode, OTHER_FAILURE_CODE, OutOfServiceEpisode, episodesOf, findingText, kindStem, modeText, refusalText, remoteBody, saveState,
} from './models-r6a';
import { recordCalibrationLink, returnCalibrationRefusal } from '../parts/cal-r6';
import { OpApi } from './op-api';
import { SigDialog, SignatureFactors } from './sig-dialog';
import { OVERDUE_REASON_REQUIRED, overdueReasonField, wcr1 } from './strings-cr1';
import { WoCost } from './wo-cost';
import { w4 } from './strings-run4';

interface RemoteMethod { value: string; label: string }
type SigFor = 'verify' | 'remote';

/**
 * scr-wom-verify (/work-orders/:id/verify; WOM-28, WOM-29, WOM-41 AC2, WOM-47; Closeout spec 6.1, 6.2, 13; contract F92, F95, F100,
 * F101). The completion data (who and when, finding, what was done, failure data per asset, steps, time against the estimate, photos,
 * safety panel, the completer's signature, out-of-service episodes, cost with view_costs); a separation panel ("You may verify", or the
 * reason in one sentence as the server gives it and who may); Verify and close (the signature dialog, meaning Verified, and Returned
 * to service when an episode of this order is open: the panel says so); Verify remotely for verify_remote holders (method, time,
 * reason, who was considered; the server refuses it while another eligible verifier exists); Return to technician (reason). Every
 * write carries the order's rowVersion and a client operation id; a lost answer offers Retry with the same id.
 */
@Component({
  selector: 'ww-wo-verify',
  imports: [RouterLink, StateBanner, WoDialog, SigDialog, WoCost],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;min-width:0;max-width:900px}
    h1{overflow-wrap:anywhere}
    p,li,dd{overflow-wrap:anywhere}
    .ww-vf-list{margin:0;padding-left:var(--ww-s4)}
    .ww-vf-foot{display:flex;flex-wrap:wrap;gap:var(--ww-s2)}
    @media (max-width:480px){.ww-vf-foot .ww-btn{flex:1 1 100%;min-height:48px}}
  `],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/work-orders">{{ listTitle }}</a></li>
      <li><a [routerLink]="['/work-orders', id()]">{{ w()?.number ?? '' }}</a></li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    @if (loadError(); as e) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ e.kind === 'not-found' ? s.notFound : s.crumb }}</h1></div></div>
      <ww-state [error]="e" [what]="s.what" (retry)="load()" />
    } @else if (w(); as v) {
      <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ title(v) }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>

      @if (banner(); as b) {
        <div class="ww-banner ww-banner--error" role="alert" id="vf-banner" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ b.title }}</h2>@for (l of b.lines; track $index) { <p>{{ l }}</p> }
            @if (b.link; as lk) { <p><a [routerLink]="lk.route" [queryParams]="lk.queryParams" data-testid="vf-calibration-link">{{ lk.label }}</a></p> }
            @if (b.retry) { <div class="ww-actions"><button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="retry()">{{ w6.retry }}</button></div> }</div></div>
      }

      <section class="ww-card" aria-labelledby="vf-done-h">
        <h2 id="vf-done-h">{{ s.completed }}</h2>
        @let r = round();
        <dl class="ww-kv">
          <dt>{{ s.completedBy }}</dt><dd>{{ completedByText(r, v) }}</dd>
          <dt>{{ s.finding }}</dt><dd>{{ findingName(r) }}</dd>
          @if (r?.whatWasDone) { <dt>{{ s.whatWasDone }}</dt><dd>{{ r?.whatWasDone }}</dd> }
          <dt>{{ levelLabel }}</dt><dd>{{ level(v) }}</dd>
          <dt>{{ s.mode }}</dt><dd>{{ mode() }}</dd>
          <dt>{{ s.steps }}</dt><dd>{{ stepsText() }}</dd>
          <dt>{{ s.time }}</dt><dd>{{ timeText(v) }}</dd>
          <dt>{{ s.photos }}</dt><dd>{{ files() ?? c.dash }}</dd>
          <dt>{{ s.safety }}</dt><dd>{{ safetyText(v) }}</dd>
          <dt>{{ s.signature }}</dt><dd>{{ signatureText(r, v) }}</dd>
          <dt>{{ s.oos }}</dt><dd>@if (openEpisodes().length) { @for (e of openEpisodes(); track e.assetId) { <span class="ww-chip ww-chip--warning">{{ episodeText(e, v) }}</span> } } @else { {{ s.noOos }} }</dd>
          @if (openEpisodes().length) { <dt>{{ s.pmOnReturn }}</dt><dd>{{ co()?.overdueRegulatedPm || s.noOverdueRegulated }}</dd> }
        </dl>
        @if (failureRows().length) {
          <h3>{{ s.failure }}</h3>
          @for (f of failureRows(); track f.asset) {
            <p><b>{{ f.asset }}</b></p>
            <ul class="ww-vf-list">@for (l of f.lines; track $index) { <li>{{ l }}</li> }</ul>
          }
        }
        <div class="ww-actions"><a class="ww-btn" [routerLink]="['/work-orders', v.id]">{{ s.openDetail }}</a></div>
      </section>

      @if (canCosts) { <ww-wo-cost [workOrderId]="v.id" [zone]="v.siteTimeZone" [rowVersion]="v.rowVersion" /> }

      <section class="ww-card" aria-labelledby="vf-sep-h">
        <h2 id="vf-sep-h">{{ s.separation }}</h2>
        @if (!awaiting(v)) {
          <p role="status"><b>{{ s.notAwaiting }}</b> {{ notAwaitingText(v) }}</p>
        } @else if (mayVerify()) {
          <p role="status"><span class="ww-chip ww-chip--success">{{ s.mayVerify }}</span></p>
          @if (returnsHere().length) { <p>{{ s.returnsToService }}</p> }
        } @else {
          <p role="status"><span class="ww-chip ww-chip--danger">{{ s.mayNot }}</span> {{ refusal() }}</p>
          <p>{{ whoMay() }}</p>
        }
      </section>

      @if (awaiting(v)) {
        <form class="ww-form" [attr.data-ww-form]="formKey" [attr.aria-label]="s.verifyClose" (submit)="$event.preventDefault(); openSig('verify')" novalidate>
          @if (overdueAsked(); as od) {
            <!-- Run 13 Gate 4 CR1-3 (FLT-42 warn mode): shown only after the server answered 409 overdue_regulated_reason_required -->
            <div class="ww-field" [class.is-invalid]="!!errors()['overdueRegulatedReason']"><label for="vf-od">{{ od1.label }} <span class="ww-req">{{ c.req }}</span></label>
              <span class="ww-hint" id="vf-od-h">{{ od }}</span>
              <textarea class="ww-input ww-textarea" id="vf-od" name="vf-od" rows="2" maxlength="1000" [value]="overdueReason()" (input)="overdueReason.set($any($event.target).value)"
                [attr.aria-invalid]="!!errors()['overdueRegulatedReason']" [attr.aria-describedby]="errors()['overdueRegulatedReason'] ? 'vf-od-h vf-od-e' : 'vf-od-h'"></textarea>
              @if (errors()['overdueRegulatedReason']) { <span class="ww-error" id="vf-od-e">{{ errors()['overdueRegulatedReason'] }}</span> }</div>
          }
          <div class="ww-vf-foot">
            @if (mayVerify()) { <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.verifyClose }}</button> }
            @if (canRemote) {
              <button type="button" class="ww-btn" [disabled]="busy() || co()?.mayVerifyRemote === false" [attr.aria-describedby]="co()?.mayVerifyRemote === false ? 'vf-rm-why' : null"
                (click)="openRemote()">{{ s.remote }}</button>
              @if (co()?.mayVerifyRemote === false) { <span class="ww-btn-why" id="vf-rm-why">{{ s.remoteWhy }}</span> }
            }
            @if (canVerify && co()?.mayReturn !== false) { <button type="button" class="ww-btn" [disabled]="busy()" (click)="openReturn()">{{ s.returnTech }}</button> }
            <a class="ww-btn" [routerLink]="['/work-orders', v.id]" (click)="clear()">{{ s.cancel }}</a>
          </div>
        </form>
      }

      @if (remoteOpen()) {
        <ww-wo-dialog [heading]="s.remoteTitle" [intro]="s.remoteIntro" (dismissed)="closeRemote()">
          <form class="ww-form" [attr.data-ww-form]="remoteKey" (submit)="$event.preventDefault(); remoteNext()" novalidate>
            <div class="ww-field" [class.is-invalid]="!!errors()['method']"><label for="vr-m">{{ s.method }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="vr-m" name="vr-m" (change)="method.set($any($event.target).value)" [attr.aria-invalid]="!!errors()['method']" [attr.aria-describedby]="errors()['method'] ? 'vr-m-e' : null">
                <option value="" [selected]="!method()">{{ s.chooseMethod }}</option>
                @for (m of methods(); track m.value) { <option [value]="m.value" [selected]="m.value === method()">{{ m.label }}</option> }
              </select>
              @if (methodsLoaded() && !methods().length) { <span class="ww-hint">{{ s.noMethods }}</span> }
              @if (errors()['method']) { <span class="ww-error" id="vr-m-e">{{ errors()['method'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="!!errors()['at']"><label for="vr-at">{{ s.at }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="vr-at" name="vr-at" type="datetime-local" [value]="at()" (input)="at.set($any($event.target).value)" (change)="at.set($any($event.target).value)"
                [attr.aria-invalid]="!!errors()['at']" [attr.aria-describedby]="errors()['at'] ? 'vr-at-h vr-at-e' : 'vr-at-h'" />
              <span class="ww-hint" id="vr-at-h">{{ zoneText(v) }}</span>
              @if (errors()['at']) { <span class="ww-error" id="vr-at-e">{{ errors()['at'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="!!errors()['reason']"><label for="vr-r">{{ s.reason }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-input ww-textarea" id="vr-r" name="vr-r" rows="2" maxlength="1000" [value]="remoteReason()" (input)="remoteReason.set($any($event.target).value)"
                [attr.aria-invalid]="!!errors()['reason']" [attr.aria-describedby]="errors()['reason'] ? 'vr-r-e' : null"></textarea>
              @if (errors()['reason']) { <span class="ww-error" id="vr-r-e">{{ errors()['reason'] }}</span> }</div>
            <h3>{{ s.considered }}</h3>
            @if (considered().length) {
              <ul class="ww-vf-list">@for (p of considered(); track $index) { <li>{{ p.name }}: {{ p.eligible ? s.eligible : s.notEligible }}@if (p.reason) { - {{ p.reason }} }</li> }</ul>
            } @else { <p>{{ s.nobodyEligible }}</p> }
            <div class="ww-dialog-actions">
              <button type="button" class="ww-btn" (click)="closeRemote()">{{ s.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.remoteSave }}</button>
            </div>
          </form>
        </ww-wo-dialog>
      }

      @if (returnOpen()) {
        <ww-wo-dialog [heading]="s.returnTitle" [intro]="s.returnIntro" (dismissed)="closeReturn()">
          <form class="ww-form" [attr.data-ww-form]="returnKey" (submit)="$event.preventDefault(); sendReturn(v)" novalidate>
            @if (returnFailure(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
            <div class="ww-field" [class.is-invalid]="!!errors()['returnReason']"><label for="vt-r">{{ s.returnReason }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-input ww-textarea" id="vt-r" name="vt-r" rows="3" maxlength="1000" [value]="returnReason()" (input)="returnReason.set($any($event.target).value)"
                [attr.aria-invalid]="!!errors()['returnReason']" [attr.aria-describedby]="errors()['returnReason'] ? 'vt-r-e' : null"></textarea>
              @if (errors()['returnReason']) { <span class="ww-error" id="vt-r-e">{{ errors()['returnReason'] }}</span> }</div>
            <div class="ww-dialog-actions">
              <button type="button" class="ww-btn" (click)="closeReturn()">{{ s.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--danger" [disabled]="busy()">{{ s.returnSave }}</button>
            </div>
          </form>
        </ww-wo-dialog>
      }

      @if (sigFor()) {
        <ww-sig-dialog subjectType="work_order_closeout" [subjectId]="v.id" meaning="Verified" [what]="v.number" [zone]="v.siteTimeZone" [collect]="true"
          (collected)="signed($event)" (closed)="sigFor.set(null)" />
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ c.loading }}</div></div>
    }
  `,
})
export class WorkOrderVerifyPage implements OnInit {
  readonly s = w6.verify;
  readonly w6 = w6;
  readonly c = tec.common;
  readonly listTitle = w6.list.allViews;
  readonly levelLabel = w6.closeout.level;
  readonly formKey = WOM_VERIFY_FORM;
  readonly remoteKey = WOM_VERIFY_REMOTE_FORM;
  readonly returnKey = WOM_VERIFY_RETURN_FORM;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly cdr = inject(ChangeDetectorRef);
  readonly canVerify = this.session.can('work_orders.verify');
  readonly canRemote = this.session.can('work_orders.verify_remote');
  readonly canCosts = this.session.can('work_orders.view_costs');
  private readonly attempt = new CreateAttempt();
  private pending: { path: string; body: Record<string, unknown>; done: string } | null = null;

  readonly id = signal('');
  readonly w = signal<ExecuteView | null>(null);
  readonly co = signal<CloseoutView | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly steps = signal<OrderSteps | null>(null);
  readonly hours = signal<number | null>(null);
  readonly files = signal<number | null>(null);
  readonly codes = signal<FailureCode[]>([]);
  readonly assetOut = signal<OutOfServiceEpisode[]>([]);
  readonly banner = signal<{ title: string; lines: string[]; retry: boolean; link?: { label: string; route: string[]; queryParams: Record<string, string> } } | null>(null);
  readonly busy = signal(false);
  readonly sigFor = signal<SigFor | null>(null);
  readonly remoteOpen = signal(false);
  readonly returnOpen = signal(false);
  readonly methods = signal<RemoteMethod[]>([]);
  readonly methodsLoaded = signal(false);
  readonly method = signal('');
  readonly at = signal('');
  readonly remoteReason = signal('');
  readonly returnReason = signal('');
  readonly returnFailure = signal<string | null>(null);
  readonly errors = signal<Record<string, string>>({});
  readonly od1 = wcr1.overdue;
  /** CR1-3: the server's sentence once it asked for the overdue regulated reason (null: not asked, no field shown). */
  readonly overdueAsked = signal<string | null>(null);
  readonly overdueReason = signal('');

  readonly round = computed<CloseoutRound | null>(() => this.co()?.current ?? null);
  /** Unknown (an older answer without mayVerify) counts as may: the server decides and its refusal is shown. */
  readonly mayVerify = computed(() => this.canVerify && this.co()?.mayVerify !== false);
  readonly refusal = computed(() => refusalText(this.co()?.verifyRefusal ?? null));
  readonly considered = computed(() => (this.co()?.verifiers ?? []).filter((p) => !!p.name));
  readonly openEpisodes = computed<OutOfServiceEpisode[]>(() => {
    const fromView = episodesOf(this.co());
    return fromView.length ? fromView : this.assetOut();
  });
  /** The episodes this order opened: verifying signs their return to service (spec 10.1 OS3). */
  readonly returnsHere = computed(() => this.openEpisodes().filter((e) => e.thisOrder !== false));
  /** Run 4 R1c CO-2-AC3: the order is past its start here, so the mode shown was fixed at start and says so. */
  readonly mode = computed(() => {
    const m = this.round()?.verificationMode ?? this.co()?.verificationMode;
    return m ? fmt(w4.closeout.setAtStart, { mode: modeText(m) }) : modeText(m);
  });
  readonly failureRows = computed(() => {
    const v = this.w();
    if (!v) return [];
    const fromRound = this.round()?.assetFailures ?? [];
    const out: { asset: string; lines: string[] }[] = [];
    for (const a of v.assets) {
      const src = (fromRound.find((f) => f.lineId === a.lineId) ?? a) as unknown as Record<string, unknown>;
      const lines: string[] = [];
      for (const k of FAILURE_KINDS) {
        const stem = kindStem(k);
        const id = src[`${stem}Id`] as string | null | undefined;
        const label = (src[`${stem}Label`] as string | null | undefined) ?? this.codes().find((c) => c.id === id)?.label ?? null;
        const other = src[`${stem}OtherText`] as string | null | undefined;
        const isOther = !!id && this.codes().some((c) => c.id === id && c.code === OTHER_FAILURE_CODE);
        if (label || other) lines.push(`${w6.kinds[k]}: ${isOther && other ? other : (label ?? '')}${!isOther && other ? ` (${other})` : ''}`);
      }
      if (src['failureTimeUnknown'] === true) lines.push(`${w6.closeout.failureAt}: ${w6.closeout.unknown}`);
      else if (typeof src['failureOccurredAt'] === 'string') lines.push(`${w6.closeout.failureAt}: ${siteTime(src['failureOccurredAt'] as string, v.siteTimeZone)}`);
      if (lines.length) out.push({ asset: this.assetName(a), lines });
    }
    return out;
  });

  ngOnInit(): void {
    this.id.set(this.route.snapshot.paramMap.get('id') ?? '');
    void this.load();
  }

  async load(): Promise<void> {
    const id = this.id();
    try {
      const [v, co] = await Promise.all([this.api.get<ExecuteView>(`/work-orders/${id}`), this.api.get<CloseoutView>(`/work-orders/${id}/closeout`)]);
      this.w.set(v);
      this.co.set(co);
      this.loadError.set(null);
      void this.loadSide(v, co);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  private async loadSide(v: ExecuteView, co: CloseoutView): Promise<void> {
    void this.api.get<OrderSteps>(`/work-orders/${v.id}/steps`).then((s) => this.steps.set(s), () => this.steps.set(null));
    void this.api.get<unknown>(`/work-orders/${v.id}/time`).then((t) => this.hours.set(timeViewOf(t).actualHours ?? null), () => this.hours.set(null));
    void this.api.get<unknown>(`/work-orders/${v.id}/attachments`).then((f) => this.files.set(itemsOf(f).length), () => this.files.set(null));
    void this.api.get<unknown>('/work-orders/failure-codes').then((f) => this.codes.set(itemsOf<FailureCode>(f)), () => this.codes.set([]));
    // the out-of-service episodes: from the closeout view when it sends them, else the assets' own status (an asset still out)
    if (!co.openEpisodes && !(co.outOfService ?? []).length) {
      const out: OutOfServiceEpisode[] = [];
      for (const a of v.assets) {
        try {
          const d = await this.api.get<{ status?: string; outOfServiceSince?: string | null; outOfServiceReason?: string | null }>(`/assets/${a.assetId}`);
          if (d.status === 'out_of_service') out.push({ assetId: a.assetId, assetName: this.assetName(a), open: true, since: d.outOfServiceSince ?? null, reason: d.outOfServiceReason ?? null });
        } catch {
          // no asset access: the server still signs the return to service at verification
        }
      }
      this.assetOut.set(out);
    }
  }

  // ------------------------------------------------------------------------------------------ view helpers

  title = (v: ExecuteView) => fmt(this.s.title, { number: v.number });
  level = (v: ExecuteView) => levelText(this.co()?.level ?? v.closeoutLevel);
  assetName = (a: WorkOrderAssetLine) => `${a.tag || a.shortCode || ''} ${a.name ?? ''}`.trim();
  zoneText = (v: ExecuteView) => fmt(w6.closeout.zone, { zone: v.siteTimeZone });
  findingName = (r: CloseoutRound | null) => findingText(r?.finding) || this.c.dash;
  awaiting = (v: ExecuteView) => this.round()?.state === 'awaiting_verification' || (!this.round()?.state && v.status === 'completed');
  notAwaitingText = (v: ExecuteView) => fmt(this.s.notAwaitingBody, { status: statusText(v.status, v.statusLabel) });

  completedByText(r: CloseoutRound | null, v: ExecuteView): string {
    if (!r) return this.c.dash;
    return fmt(this.s.completedByText, { name: r.completedByName ?? r.completedBy ?? '', time: siteTime(r.completedAt ?? null, v.siteTimeZone) });
  }

  stepsText(): string {
    const st = this.steps();
    if (!st) return this.c.dash;
    if (!st.progress.total) return w6.closeout.stepsNone;
    const failed = st.groups.flatMap((g) => g.steps).filter((x) => x.result === 'failed').length;
    return fmt(w6.closeout.stepsText, { done: st.progress.done, total: st.progress.total, failed });
  }

  timeText(v: ExecuteView): string {
    const h = this.hours();
    if (typeof h !== 'number') return this.c.dash;
    return typeof v.estimatedHours === 'number' ? fmt(this.s.timeEstimate, { hours: h, estimate: v.estimatedHours }) : fmt(this.s.timeText, { hours: h });
  }

  safetyText(v: ExecuteView): string {
    if (!v.safety?.items?.length) return w6.closeout.safetyNone;
    return v.safety.acknowledged ? w6.closeout.safetyRead : w6.closeout.safetyNotRead;
  }

  signatureText(r: CloseoutRound | null, v: ExecuteView): string {
    const sg = r?.completerSignature;
    if (!sg) return this.s.noSignature;
    return fmt(this.s.signatureText, { name: sg.signerName ?? '', meaning: sg.meaning ?? '', time: siteTime(sg.signedAt ?? null, v.siteTimeZone) });
  }

  episodeText(e: OutOfServiceEpisode, v: ExecuteView): string {
    const a = v.assets.find((x) => x.assetId === e.assetId);
    const name = e.assetName ?? (a ? this.assetName(a) : '');
    return e.since ? `${name}: ${fmt(this.s.oosOpen, { time: siteTime(e.since, v.siteTimeZone) })}` : `${name}: ${w6.oos.isOut.replace(': {asset}', '')}`;
  }

  whoMay(): string {
    const names = (this.co()?.verifiers ?? []).filter((p) => p.eligible && p.name).map((p) => p.name as string);
    return names.length ? fmt(this.s.whoMay, { names: names.join(', ') }) : this.s.nobodyEligible;
  }

  // ------------------------------------------------------------------------------------------ verify (V2) and remote (V3)

  openSig(kind: SigFor): void {
    if (this.busy()) return;
    this.banner.set(null);
    this.sigFor.set(kind);
    this.cdr.detectChanges();
  }

  signed(f: SignatureFactors): void {
    const kind = this.sigFor();
    this.sigFor.set(null);
    const v = this.w();
    if (!v || !kind) return;
    // CR1-3: once the server asked for the overdue regulated reason it rides in the verify (or remote verify); an empty one is not sent
    const od = overdueReasonField(this.overdueAsked() !== null, this.overdueReason());
    const others = Object.fromEntries(Object.entries(this.errors()).filter(([k]) => k !== 'overdueRegulatedReason'));
    if (!od) {
      this.errors.set({ ...others, overdueRegulatedReason: this.od1.required });
      setTimeout(() => document.getElementById('vf-od')?.focus());
      return;
    }
    this.errors.set(others);
    const factors = { credential: f.credential, pin: f.pin, secondFactor: f.secondFactor };
    if (kind === 'verify') {
      this.attempt.reset();
      void this.post(`/work-orders/${v.id}/verify`, { signature: { meaning: 'Verified', ...factors }, rowVersion: v.rowVersion, ...od }, this.s.closedDone);
      return;
    }
    const at = siteInstant(this.at(), v.siteTimeZone) ?? new Date().toISOString();
    this.attempt.reset();
    void this.post(`/work-orders/${v.id}/verify-remote`, { ...remoteBody(this.method(), at, this.remoteReason().trim(), v.rowVersion, factors), ...od }, this.s.closedDone);
  }

  retry(): void {
    const p = this.pending;
    if (p) void this.post(p.path, p.body, p.done);
  }

  private async post(path: string, body: Record<string, unknown>, done: string): Promise<boolean> {
    const v = this.w();
    if (!v || this.busy()) return false;
    this.busy.set(true);
    this.banner.set(null);
    this.pending = { path, body, done };
    try {
      await this.op.post(path, body, this.attempt.current());
      this.attempt.reset();
      this.pending = null;
      this.clear();
      this.toast.show(fmt(done, { number: v.number }));
      await this.router.navigate(['/work-orders', v.id]);
      return true;
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (saveState(x.status) === 'not_saved' || isRetryableFailure(x)) {
        this.banner.set({ title: w6.notSavedOffline, lines: [w6.closeout.notSaved], retry: true });
      } else {
        this.attempt.reset();
        this.pending = null;
        const code = problemCode(x);
        if (code === OVERDUE_REASON_REQUIRED) this.overdueAsked.set(problemDetail(x) || this.od1.asked); // CR1-3: the reason field is shown from now on
        // Run 15 R6 (FDA-28): an instrument out of calibration is not returned by the verify-and-close; the link records a calibration (the one
        // instrument of the order when there is one, else the calibration list)
        const cal = returnCalibrationRefusal(x, v.assets.length === 1 ? v.assets[0].assetId : null);
        const sentence = cal ? cal.text : code === 'wo_separation_of_duties' || code === 'wo_verifier_qualification'
          ? refusalText({ reason: (x.body as { reason?: string } | null)?.reason ?? null, detail: problemDetail(x) })
          : problemDetail(x) || tec.common.refused;
        this.banner.set({ title: this.s.refused, lines: [sentence], retry: false, ...(cal ? { link: { label: recordCalibrationLink(null).label, route: cal.route, queryParams: cal.queryParams } } : {}) });
        if (x.status === 409 || x.status === 412 || x.status === 403) void this.load();
      }
      setTimeout(() => document.getElementById('vf-banner')?.focus());
      return false;
    } finally {
      this.busy.set(false);
    }
  }

  async openRemote(): Promise<void> {
    this.method.set('');
    this.at.set(this.nowLocal());
    this.remoteReason.set('');
    this.errors.set({});
    this.remoteOpen.set(true);
    this.cdr.detectChanges();
    if (this.methods().length) return;
    try {
      const lk = await this.api.get<Record<string, unknown>>('/work-orders/lookups');
      const raw = (lk['remoteVerificationMethods'] ?? lk['remoteMethods'] ?? []) as { code?: string; valueId?: string; id?: string; label?: string; active?: boolean }[];
      this.methods.set((Array.isArray(raw) ? raw : []).filter((m) => m.active !== false).map((m) => ({ value: (m.code ?? m.valueId ?? m.id ?? '') as string, label: m.label ?? m.code ?? '' }))
        .filter((m) => !!m.value));
    } catch {
      this.methods.set([]);
    } finally {
      this.methodsLoaded.set(true);
    }
  }

  closeRemote(): void {
    this.dirty.clear(this.remoteKey);
    this.method.set('');
    this.remoteReason.set('');
    this.remoteOpen.set(false);
  }

  remoteNext(): void {
    const e: Record<string, string> = {};
    if (!this.method()) e['method'] = this.s.methodRequired;
    if (!this.at()) e['at'] = this.s.atRequired;
    if (!this.remoteReason().trim()) e['reason'] = this.s.reasonRequired;
    this.errors.set(e);
    if (Object.keys(e).length) {
      setTimeout(() => document.getElementById(e['method'] ? 'vr-m' : e['at'] ? 'vr-at' : 'vr-r')?.focus());
      return;
    }
    this.dirty.clear(this.remoteKey);
    this.remoteOpen.set(false);
    this.openSig('remote');
  }

  // ------------------------------------------------------------------------------------------ return (V4)

  openReturn(): void {
    this.returnReason.set('');
    this.returnFailure.set(null);
    this.errors.set({});
    this.returnOpen.set(true);
    this.cdr.detectChanges();
  }

  closeReturn(): void {
    this.dirty.clear(this.returnKey);
    this.returnReason.set('');
    this.returnOpen.set(false);
  }

  async sendReturn(v: ExecuteView): Promise<void> {
    const reason = this.returnReason().trim();
    if (!reason) {
      this.errors.set({ returnReason: this.s.reasonRequired });
      setTimeout(() => document.getElementById('vt-r')?.focus());
      return;
    }
    this.attempt.reset();
    const ok = await this.post(`/work-orders/${v.id}/return`, { reason, rowVersion: v.rowVersion }, this.s.returned);
    if (ok) this.closeReturn();
    else if (this.banner()) {
      this.returnFailure.set(this.banner()!.lines.join(' '));
    }
  }

  clear(): void {
    this.dirty.clear(this.formKey);
    this.dirty.clear(this.remoteKey);
    this.dirty.clear(this.returnKey);
  }

  /** Now as a datetime-local value in the site's zone (the field is read back in that zone). */
  private nowLocal(): string {
    const t = siteTime(new Date().toISOString(), this.w()?.siteTimeZone ?? 'UTC');
    return /^\d{4}-\d{2}-\d{2} \d{2}:\d{2}$/.test(t) ? t.replace(' ', 'T') : '';
  }
}
