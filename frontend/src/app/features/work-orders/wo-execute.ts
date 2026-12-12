import { ChangeDetectionStrategy, ChangeDetectorRef, Component, OnInit, computed, inject, signal, viewChild } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { tec } from '../../core/strings/technician';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { WoDialog } from './dialog';
import { WOM_EXECUTE_HOLD_FORM, WOM_START_GATE_FORM } from './form-keys';
import { LookupValue, OTHER_REASON_CODE, WorkOrderLookups, orNull, problemCode, problemDetail, siteTime, statusText } from './models';
import { PICKABLE_STATUSES } from './models-r3b';
import { ExecStep, ExecuteView, GateMissing, SignatureView, StartWarning, gateLines, refusedMissing, softOnly } from './models-r4b';
import { SigDialog } from './sig-dialog';
import { WoSafety } from './wo-safety';
import { WoStepPanel } from './wo-step-panel';
import { WoAssetHistory } from './wo-asset-history';
import { WoAssetLines } from './wo-asset-lines';
import { WoDowntime } from './wo-downtime';
import { WoFiles } from './wo-files';
import { WoParts } from './wo-parts';
import { WoTime } from './wo-time';
import { CommentThread } from '../comments/thread';
import { implicitStartEligible } from './models-r6a';
import { WoOutOfService } from './wo-out-of-service';

type Refusal = { title: string; lines: string[] };

/**
 * scr-wom-execute (/work/:id; WOM-16, WOM-26, WOM-27, WOM-13/14, MOB-26; WorkOrders spec 9.1, contract F65/F66): phone first,
 * same route at desktop width. In order: header card (asset, location, problem, priority, due and the safety state, so the
 * first screen at 320 px shows them without scrolling), the safety panel ("I have read this", permits), Start work (the gate
 * refusal lists exactly what is missing; a reason is asked only when every missing item is soft), the steps, More (Put on
 * hold, Create follow-up, Release) and a sticky bottom bar with the next action (Start work, Mark complete: the existing
 * complete transition; the closeout screen arrives in R6). R5a (contract F75) adds, after the steps: Time, Downtime, Parts,
 * Photos, the asset outcomes ("Assets on this job") and Asset history; R5b adds the Comments section (the shared scr-cmt-thread).
 * R6a (contract F99, F101, F103): Mark complete opens the closeout (scr-wom-closeout, a bottom sheet at phone width; the complete
 * transition answers use_closeout), prefilled with "Nothing found" when tap 1 recorded it here; an order that can start with nothing to
 * acknowledge is live at once (implicit start by its first result or by the closeout); Take asset out of service follows Downtime.
 */
@Component({
  selector: 'ww-wo-execute',
  imports: [RouterLink, StateBanner, WoDialog, WoSafety, WoStepPanel, SigDialog, WoTime, WoDowntime, WoParts, WoFiles, WoAssetLines, WoAssetHistory, CommentThread, WoOutOfService],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`
    :host{display:block;min-width:0;max-width:760px}
    h1{overflow-wrap:anywhere;font-size:1.375rem;margin:0}
    .ww-ex-head p{margin:0 0 var(--ww-s1);overflow-wrap:anywhere}
    .ww-ex-k{color:var(--ww-mid);margin-right:var(--ww-s1)}
    .ww-chip{white-space:normal;max-width:100%;overflow-wrap:anywhere}
    .ww-ex-sub{margin:var(--ww-s1) 0 var(--ww-s3)}
    .ww-ex-bar{position:sticky;bottom:0;z-index:5;display:flex;justify-content:flex-end;gap:var(--ww-s2);padding:var(--ww-s2) 0;background:var(--ww-surface);border-top:1px solid var(--ww-border)}
    .ww-ex-bar .ww-btn{flex:1 1 auto;max-width:320px}
    .ww-ex-crumbs{margin-bottom:var(--ww-s1)}
    @media (max-width:480px){.ww-ex-head{padding:var(--ww-s3)}}
  `],
  template: `
    <nav class="ww-crumbs ww-ex-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/work/my">{{ x.crumb }}</a></li><li aria-current="page">{{ w()?.number ?? '' }}</li></ol></nav>
    @if (loadError(); as e) {
      <ww-state [error]="e" [what]="x.loadWhat" (retry)="load()" />
    } @else if (w(); as v) {
      <h1 id="page-h" tabindex="-1">{{ v.title }}</h1>
      <p class="ww-ex-sub">{{ v.number }} <span class="ww-chip ww-chip--info" id="status-h" tabindex="-1">{{ status(v) }}</span></p>

      <section class="ww-card ww-ex-head" [attr.aria-label]="x.problem">
        <p><span class="ww-ex-k">{{ x.asset }}:</span>{{ assetText(v) }}</p>
        <p><span class="ww-ex-k">{{ x.location }}:</span>{{ v.locationPath || v.locationName }}</p>
        <p><span class="ww-ex-k">{{ x.problem }}:</span>{{ v.description || x.noProblem }}</p>
        <p><span class="ww-ex-k">{{ x.priority }}:</span>{{ v.priorityLabel }}@if (v.dueDate) { - {{ x.due }} {{ v.dueDate }} }</p>
        <p><span [class]="'ww-chip ' + safetyTone(v)">{{ safetyText(v) }}</span>
          @if (v.safetyFlag) { <span class="ww-chip ww-chip--warning">{{ x.safetyFlag }}</span> }</p>
        @if (v.contactUserName) { <p><span class="ww-ex-k">{{ x.contact }}:</span>{{ v.contactUserName }}</p> }
      </section>

      @if (stateBanner(v); as b) {
        <div [class]="'ww-banner ' + (b.kind === 'error' ? 'ww-banner--error' : 'ww-banner--hold')" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
          <div><h2>{{ b.title }}</h2><p>{{ b.body }}</p>
            @if (b.take) { <div class="ww-actions"><button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="take(v)">{{ takeLabel }}</button></div> }</div></div>
      }

      <ww-wo-safety [view]="v" [ackable]="true" [startWarnings]="startWarnings()" (changed)="gate.set(null); load()" />

      @if (canStart(v)) {
        <section class="ww-card" aria-labelledby="ex-start-h">
          <h2 id="ex-start-h">{{ x.startTitle }}</h2>
          @if (gate(); as g) {
            <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
              <div><h3 id="ex-gate-h" tabindex="-1">{{ g.title }}</h3>
                <ul>@for (l of g.lines; track $index) { <li><span class="ww-chip ww-chip--danger">{{ x.missing }}</span> {{ l }}</li> }</ul></div></div>
            @if (soft()) {
              <form class="ww-form" [attr.data-ww-form]="gateKey" (submit)="$event.preventDefault(); start(v, true)" novalidate>
                <div class="ww-field" [class.is-invalid]="!!gateError()"><label for="ex-gr">{{ x.gateReason }} <span class="ww-req">{{ c.req }}</span></label>
                  <textarea class="ww-input ww-textarea" id="ex-gr" name="ex-gr" maxlength="500" [value]="gateReason()" (input)="gateReason.set($any($event.target).value)"
                    aria-describedby="ex-gr-h" [attr.aria-invalid]="!!gateError()"></textarea>
                  <span class="ww-hint" id="ex-gr-h">{{ x.gateReasonHint }}</span>
                  @if (gateError(); as ge) { <span class="ww-error">{{ ge }}</span> }</div>
                <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ x.startWithReason }}</button></div>
              </form>
            }
          }
          <div class="ww-actions"><button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="start(v, false)">{{ x.start }}</button></div>
        </section>
      }

      <ww-wo-step-panel [workOrderId]="v.id" [status]="v.status" [zone]="v.siteTimeZone" [assets]="v.assets" [rowVersion]="v.rowVersion"
        [signedHere]="signedHere()" (sign)="openSign($event)" (recorded)="stepRecorded(v)" [implicit]="implicit(v)" (nothingFoundRecorded)="allPassed.set(true)" />

      <!-- R5a (contract F75): Time, Downtime, Parts, Photos, the asset outcomes and Asset history -->
      <ww-wo-time [view]="v" mode="execute" />
      <ww-wo-downtime [view]="v" mode="execute" />
      @if ((v.status === 'in_progress' || implicit(v)) && v.assets.length) { <ww-wo-out-of-service [view]="v" (changed)="load()" /> }
      <ww-wo-parts [view]="v" mode="execute" />
      <ww-wo-files [view]="v" mode="execute" />
      <ww-wo-asset-lines [view]="v" mode="execute" (changed)="load()" />
      <ww-wo-asset-history [view]="v" />
      <!-- R5b WOM-57..60, WOM-64: the shared comment thread (scr-cmt-thread), 320 px -->
      <ww-cmt-thread subjectType="work_order" [subjectId]="v.id" [canPost]="canComment" [safetyFlagged]="v.safetyFlag" [hasRequester]="!!(v.requestId || v.requesterUserId)"
        [sealed]="v.status === 'closed'" />

      @if (refusal(); as r) {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2 id="ex-refusal-h" tabindex="-1">{{ r.title }}</h2>@for (l of r.lines; track $index) { <p>{{ l }}</p> }</div></div>
      }

      @if (moreActions(v).length) {
        <section class="ww-card" aria-labelledby="ex-more-h">
          <h2 id="ex-more-h">{{ x.more }}</h2>
          <div class="ww-actions">
            @if (allowed(v, 'hold')) { <button type="button" class="ww-btn" [disabled]="busy()" (click)="openHold()">{{ x.hold }}</button> }
            @if (allowed(v, 'release')) { <button type="button" class="ww-btn" [disabled]="busy()" (click)="move(v, 'release', {})">{{ x.release }}</button> }
            @if (v.status === 'in_progress') { <button type="button" class="ww-btn" (click)="followUp()">{{ x.followUp }}</button> }
          </div>
          @if (moreNote(); as n) { <p class="ww-hint" role="status">{{ n }}</p> }
        </section>
      }

      @if (nextAction(v); as n) {
        <div class="ww-ex-bar" role="region" [attr.aria-label]="x.bar">
          <button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="n === 'start' ? start(v, false) : complete(v)">{{ n === 'start' ? x.start : x.complete }}</button>
        </div>
      }

      @if (sigStep(); as st) {
        <ww-sig-dialog subjectType="work_order_step" [subjectId]="st.id" [meaning]="st.meaning ?? null" [what]="st.label" [zone]="v.siteTimeZone"
          (signed)="signed(st, $event)" (closed)="sigStep.set(null)" />
      }

      @if (holdOpen()) {
        <ww-wo-dialog [heading]="x.holdTitle" (dismissed)="closeHold()">
          <form class="ww-form" [attr.data-ww-form]="holdKey" (submit)="$event.preventDefault(); hold(v)" novalidate>
            @if (holdFailure(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
            <div class="ww-field" [class.is-invalid]="!!holdErrors()['reason']"><label for="ex-hr">{{ x.holdReason }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="ex-hr" name="ex-hr" (change)="holdReason.set($any($event.target).value)" [attr.aria-invalid]="!!holdErrors()['reason']">
                <option value="" [selected]="!holdReason()">{{ chooseLabel }}</option>
                @for (r of reasons(); track r.valueId) { <option [value]="r.valueId" [selected]="r.valueId === holdReason()">{{ r.label }}</option> }
              </select>
              @if (holdErrors()['reason']) { <span class="ww-error">{{ holdErrors()['reason'] }}</span> }</div>
            @if (holdIsOther()) {
              <div class="ww-field" [class.is-invalid]="!!holdErrors()['text']"><label for="ex-ht">{{ x.holdOther }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input" id="ex-ht" name="ex-ht" maxlength="200" [value]="holdText()" (input)="holdText.set($any($event.target).value)" [attr.aria-invalid]="!!holdErrors()['text']" />
                @if (holdErrors()['text']) { <span class="ww-error">{{ holdErrors()['text'] }}</span> }</div>
            }
            <div class="ww-dialog-actions"><button type="button" class="ww-btn" (click)="closeHold()">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ x.holdSave }}</button></div>
          </form>
        </ww-wo-dialog>
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ c.loading }}</div></div>
    }
  `,
})
export class WorkOrderExecutePage implements OnInit {
  readonly x = tec.ex;
  /** R5b: the thread's composer (the API decides per record: site scope, after close). */
  readonly canComment = inject(Session).can('comments.create');
  readonly c = tec.common;
  readonly takeLabel = tec.my.take;
  readonly chooseLabel = tec.steps.choose;
  readonly gateKey = WOM_START_GATE_FORM;
  readonly holdKey = WOM_EXECUTE_HOLD_FORM;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly cdr = inject(ChangeDetectorRef);
  private readonly panel = viewChild(WoStepPanel);

  readonly w = signal<ExecuteView | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly busy = signal(false);
  readonly gate = signal<Refusal | null>(null);
  /** Run 12 R1e (SAF-35-AC2): the warnings the start answered (shown on the safety panel). */
  readonly startWarnings = signal<StartWarning[]>([]);
  readonly soft = signal(false);
  readonly gateReason = signal('');
  readonly gateError = signal<string | null>(null);
  readonly refusal = signal<Refusal | null>(null);
  readonly moreNote = signal<string | null>(null);
  readonly sigStep = signal<ExecStep | null>(null);
  readonly signedHere = signal<Record<string, SignatureView>>({});
  /** R6a MOB-24: tap 1 ("Nothing found - all steps pass") was recorded on this visit; the closeout opens with that finding. */
  readonly allPassed = signal(false);
  readonly holdOpen = signal(false);
  readonly reasons = signal<LookupValue[]>([]);
  readonly holdReason = signal('');
  readonly holdText = signal('');
  readonly holdErrors = signal<Record<string, string>>({});
  readonly holdFailure = signal<string | null>(null);
  readonly holdIsOther = computed(() => this.reasons().find((r) => r.valueId === this.holdReason())?.code === OTHER_REASON_CODE);
  private readonly meId = computed(() => this.session.me()?.user.id ?? '');

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    const id = this.route.snapshot.paramMap.get('id') ?? '';
    try {
      this.w.set(await this.api.get<ExecuteView>(`/work-orders/${id}`));
      this.loadError.set(null);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (!this.w()) this.loadError.set(x);
    }
  }

  status = (v: ExecuteView) => statusText(v.status, v.statusLabel);
  allowed = (v: ExecuteView, t: string) => (v.allowedTransitions ?? []).includes(t);
  canStart = (v: ExecuteView) => this.allowed(v, 'start');

  assetText(v: ExecuteView): string {
    if (!v.assets?.length) return this.c.dash;
    return v.assets.map((a) => `${a.tag || a.shortCode} ${a.name}`.trim()).join(', ');
  }

  safetyText(v: ExecuteView): string {
    const sf = v.safety;
    if (!sf?.items?.length) return this.x.safetyNone;
    if (sf.acknowledged) return fmt(this.x.safetyRead, { name: sf.acknowledgedByName ?? sf.acknowledgedBy ?? '' });
    return this.x.safetyUnread;
  }

  safetyTone(v: ExecuteView): string {
    const sf = v.safety;
    return !sf?.items?.length ? 'ww-chip--neutral' : sf.acknowledged ? 'ww-chip--success' : 'ww-chip--warning';
  }

  private assignedToMe(v: ExecuteView): boolean {
    return (v.assignees ?? []).some((a) => a.userId === this.meId());
  }

  stateBanner(v: ExecuteView): { kind: 'error' | 'hold'; title: string; body: string; take: boolean } | null {
    if (v.status === 'closed') return { kind: 'hold', title: this.x.closed, body: this.x.closedBody, take: false };
    if (v.status === 'completed') return { kind: 'hold', title: this.x.completed, body: '', take: false };
    if (v.status === 'on_hold') return { kind: 'hold', title: this.x.onHold, body: this.x.onHoldBody, take: false };
    if (!this.assignedToMe(v) && PICKABLE_STATUSES.includes(v.status)) {
      const free = !(v.assignees ?? []).length;
      return { kind: 'error', title: this.x.notAssigned, body: this.x.notAssignedBody, take: free && this.session.can('work_orders.pick') };
    }
    return null;
  }

  moreActions(v: ExecuteView): string[] {
    return ['hold', 'release'].filter((t) => this.allowed(v, t)).concat(v.status === 'in_progress' ? ['follow_up'] : []);
  }

  /** F99: startable with nothing to acknowledge; the first result or Mark complete starts it (spec 11). */
  implicit = (v: ExecuteView) => implicitStartEligible(v) && this.assignedToMe(v);

  nextAction(v: ExecuteView): 'start' | 'complete' | null {
    if (v.status === 'in_progress' && (this.allowed(v, 'complete') || this.assignedToMe(v))) return 'complete';
    if (this.implicit(v)) return 'complete';
    if (this.allowed(v, 'start')) return 'start';
    if (this.allowed(v, 'complete')) return 'complete';
    return null;
  }

  // ------------------------------------------------------------------------------------------ start (WO9 with the gate)

  async start(v: ExecuteView, withReason: boolean): Promise<void> {
    if (this.busy()) return;
    if (withReason && !this.gateReason().trim()) {
      this.gateError.set(this.c.reasonRequired);
      return;
    }
    this.gateError.set(null);
    this.refusal.set(null);
    this.busy.set(true);
    try {
      const started = await this.api.post<{ warnings?: StartWarning[] | null } | null>(`/work-orders/${v.id}/transitions`, {
        transition: 'start', rowVersion: v.rowVersion, occurredAt: null, lateReason: null, gateReason: withReason ? this.gateReason().trim() : null,
      });
      // Run 12 R1e (SAF-35-AC2): the start's authorized-employee warnings stay shown on the panel (only the start answer carries them)
      this.startWarnings.set(Array.isArray(started?.warnings) ? started.warnings : []);
      this.gate.set(null);
      this.soft.set(false);
      this.gateReason.set('');
      this.dirty.clear(this.gateKey);
      this.toast.show(fmt(this.x.started, { number: v.number }));
      await this.load();
      setTimeout(() => document.getElementById('status-h')?.focus());
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (x.status === 412) {
        await this.load();
        this.refusal.set({ title: this.x.startBlocked, lines: [problemDetail(x)] });
        return;
      }
      let missing: GateMissing[] = refusedMissing(x);
      if (!missing.length || (problemCode(x) === 'wo_gate_blocked' && missing.length === 1 && !missing[0].kind)) {
        const fromView = v.safety?.gate?.missing ?? [];
        if (fromView.length && !missing.some((m) => m.kind)) missing = fromView.concat(missing.filter((m) => !fromView.some((f) => f.message === m.message)));
      }
      if (x.kind === 'unavailable' || x.status >= 500) missing = [{ message: this.x.gateUnknown, hard: true }];
      const lines = gateLines(missing);
      this.gate.set({ title: this.x.startBlocked, lines: lines.length ? lines : [problemDetail(x) || this.c.refused] });
      this.soft.set(softOnly(missing));
      setTimeout(() => document.getElementById('ex-gate-h')?.focus());
    } finally {
      this.busy.set(false);
    }
  }

  // ------------------------------------------------------------------------------------------ complete, hold, release, take

  /** F103: completion goes only through the closeout (the old transition answers use_closeout); tap 2 of the 3-tap path. */
  async complete(v: ExecuteView): Promise<void> {
    await this.router.navigate(['/work', v.id, 'closeout'], this.allPassed() ? { queryParams: { finding: 'nothing_found' } } : {});
  }

  async move(v: ExecuteView, transition: string, extra: Record<string, unknown>): Promise<boolean> {
    if (this.busy()) return false;
    this.busy.set(true);
    this.refusal.set(null);
    this.moreNote.set(null);
    try {
      await this.api.post(`/work-orders/${v.id}/transitions`, { transition, rowVersion: v.rowVersion, occurredAt: null, lateReason: null, ...extra });
      const done = transition === 'complete' ? this.x.completed2 : transition === 'hold' ? this.x.held : this.x.released;
      this.toast.show(fmt(done, { number: v.number }));
      await this.load();
      setTimeout(() => document.getElementById('status-h')?.focus());
      return true;
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const lines = gateLines(refusedMissing(x));
      if (transition === 'hold' && this.holdOpen()) {
        this.holdFailure.set(lines.join(' ') || problemDetail(x) || this.c.refused);
        return false;
      }
      this.refusal.set({ title: transition === 'complete' ? this.x.completeRefused : this.c.refused, lines: lines.length ? lines : [problemDetail(x) || this.c.notSavedBody] });
      if (x.status === 412) await this.load();
      setTimeout(() => document.getElementById('ex-refusal-h')?.focus());
      return false;
    } finally {
      this.busy.set(false);
    }
  }

  async take(v: ExecuteView): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.refusal.set(null);
    try {
      await this.api.post(`/work-orders/${v.id}/pick`, { rowVersion: v.rowVersion, acknowledgeWarnings: false, reason: null });
      this.toast.show(fmt(tec.my.taken, { number: v.number }));
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const code = problemCode(x);
      this.refusal.set({
        title: code === 'wo_already_taken' ? tec.my.takenTitle : code === 'qualification_warning' ? tec.my.qualTitle : tec.my.takeRefused,
        lines: [code === 'qualification_warning' ? tec.my.qualBody : problemDetail(x) || this.c.notSavedBody],
      });
      await this.load();
      setTimeout(() => document.getElementById('ex-refusal-h')?.focus());
    } finally {
      this.busy.set(false);
    }
  }

  async openHold(): Promise<void> {
    this.holdReason.set('');
    this.holdText.set('');
    this.holdErrors.set({});
    this.holdFailure.set(null);
    this.holdOpen.set(true);
    this.cdr.detectChanges();
    try {
      this.reasons.set((await this.api.get<WorkOrderLookups>('/work-orders/lookups')).holdReasons ?? []);
    } catch {
      this.reasons.set([]);
    }
  }

  closeHold(): void {
    this.dirty.clear(this.holdKey);
    this.holdOpen.set(false);
  }

  async hold(v: ExecuteView): Promise<void> {
    const e: Record<string, string> = {};
    if (!this.holdReason()) e['reason'] = this.c.reasonRequired;
    if (this.holdIsOther() && !this.holdText().trim()) e['text'] = this.c.reasonRequired;
    this.holdErrors.set(e);
    if (Object.keys(e).length) return;
    if (await this.move(v, 'hold', { reasonId: this.holdReason(), reasonText: orNull(this.holdText()) })) this.closeHold();
  }

  followUp(): void {
    const st = this.panel()?.firstFailed();
    if (!st) {
      this.moreNote.set(this.x.followUpNone);
      return;
    }
    this.moreNote.set(null);
    void this.panel()?.followUp(st, false);
  }

  // ------------------------------------------------------------------------------------------ steps and signatures

  openSign(st: ExecStep): void {
    this.sigStep.set(st);
    this.cdr.detectChanges();
  }

  signed(st: ExecStep, sig: SignatureView): void {
    this.signedHere.set({ ...this.signedHere(), [st.id]: sig });
    this.sigStep.set(null);
    const v = this.w();
    this.toast.show(fmt(tec.sig.signed, { name: sig.signerName, time: siteTime(sig.signedAt ?? new Date().toISOString(), v?.siteTimeZone ?? 'UTC') }));
    void this.panel()?.load();
  }

  stepRecorded(v: ExecuteView): void {
    // before start, a before-start step changes what the gate is missing
    if (v.status !== 'in_progress') void this.load();
  }
}
