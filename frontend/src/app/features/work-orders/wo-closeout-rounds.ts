import { ChangeDetectionStrategy, ChangeDetectorRef, Component, computed, effect, inject, input, output, signal, untracked } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { tec } from '../../core/strings/technician';
import { w6 } from '../../core/strings/work-orders-r6a';
import { Toast } from '../../shell/toast';
import { CreateAttempt, isRetryableFailure } from './client-id';
import { WorkOrderView, problemDetail, siteTime } from './models';
import { CloseoutRound, CloseoutView, OutOfServiceEpisode, episodesOf, findingText, modeText, roundStateText } from './models-r6a';
import { recordCalibrationLink, returnCalibrationRefusal } from '../parts/cal-r6';
import { OpApi } from './op-api';
import { SigDialog, SignatureFactors } from './sig-dialog';

/**
 * The closeout rounds on scr-wom-detail (WOM-28, WOM-29, WOM-47; Closeout spec 6.1, 10.1; contract F100-F102): each completion round
 * with its state (superseded rounds stay, marked), who completed it and when, the finding, the verification mode, the verifier or the
 * remote method and time, a return reason, a self-certification reason and the creator exception. Actions: Verify (a link to
 * scr-wom-verify while a round awaits verification, for verify holders), Close work order (V5, a round recorded or certified, for
 * close holders) and "Return to service" per open out-of-service episode for verify holders (the defect report case: the signature,
 * meaning Returned to service, rides in POST /work-orders/{id}/return-to-service).
 */
@Component({
  selector: 'ww-wo-closeout-rounds',
  imports: [RouterLink, SigDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:block;min-width:0} p,li,dd{overflow-wrap:anywhere} .ww-chip{white-space:normal;max-width:100%}
    .ww-cr-round{border-top:1px solid var(--ww-border);padding-top:var(--ww-s2);margin-top:var(--ww-s2)}`],
  template: `
    <section class="ww-card" aria-labelledby="cr-h">
      <h2 id="cr-h">{{ s.title }}</h2>
      @if (failed()) {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><p>{{ s.loadFailed }}</p><div class="ww-actions"><button type="button" class="ww-btn" (click)="load()">{{ w6.retry }}</button></div></div></div>
      } @else if (co()) {
        @if (message(); as m) { <p [class]="m.error ? 'ww-error' : 'ww-hint'" [attr.role]="m.error ? 'alert' : 'status'">{{ m.text }}</p>
          @if (m.link; as l) { <p><a [routerLink]="l.route" [queryParams]="l.queryParams" data-testid="rts-calibration-link">{{ l.label }}</a></p> } }
        @if (actions().length) {
          <div class="ww-actions">
            @if (actions().includes('verify')) { <a class="ww-btn ww-btn--primary" [routerLink]="['/work-orders', view().id, 'verify']">{{ s.verify }}</a> }
            @if (actions().includes('close')) { <button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="close()">{{ s.close }}</button> }
          </div>
        }
        @for (e of openEpisodes(); track e.assetId) {
          <p><span class="ww-chip ww-chip--warning">{{ episodeName(e) }}</span>
            @if (canVerify) { <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="openRts(e)">{{ rtsLabel(e) }}</button> }</p>
        }
        @for (r of rounds(); track r.id) {
          <div class="ww-cr-round">
            <p><b>{{ roundTitle(r) }}</b> <span [class]="'ww-chip ' + (r.state === 'superseded' ? 'ww-chip--neutral' : 'ww-chip--info')">{{ state(r) }}</span></p>
            <dl class="ww-kv">
              <dt>{{ s.by }}</dt><dd>{{ by(r) }}</dd>
              <dt>{{ s.finding }}</dt><dd>{{ finding(r) }}</dd>
              <dt>{{ s.mode }}</dt><dd>{{ mode(r) }}</dd>
              @if (r.verifierName || r.verifiedAt) { <dt>{{ s.verifier }}</dt><dd>{{ verifier(r) }}</dd> }
            </dl>
            @if (r.remoteAt) { <p>{{ remoteText(r) }}</p> }
            @if (r.selfCertReason) { <p>{{ selfText(r) }}</p> }
            @if (r.returnReason) { <p>{{ returnText(r) }}</p> }
            @if (r.exceptionKind === 'creator_may_verify') { <p class="ww-hint">{{ s.creatorException }}</p> }
          </div>
        } @empty { <p class="ww-muted">{{ s.none }}</p> }
      } @else {
        <div class="ww-loading" role="status">{{ c.loading }}</div>
      }
    </section>
    @if (rts(); as e) {
      <ww-sig-dialog subjectType="work_order_closeout" [subjectId]="view().id" meaning="Returned to service" [what]="episodeName(e)" [zone]="view().siteTimeZone" [collect]="true"
        (collected)="sendRts(e, $event)" (closed)="rts.set(null)" />
    }
  `,
})
export class WoCloseoutRounds {
  readonly view = input.required<WorkOrderView>();
  readonly changed = output<void>();
  readonly s = w6.rounds;
  readonly w6 = w6;
  readonly c = tec.common;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly session = inject(Session);
  private readonly toast = inject(Toast);
  private readonly cdr = inject(ChangeDetectorRef);
  readonly canVerify = this.session.can('work_orders.verify');
  readonly canClose = this.session.can('work_orders.close');
  private readonly attempt = new CreateAttempt();

  readonly co = signal<CloseoutView | null>(null);
  readonly failed = signal(false);
  readonly busy = signal(false);
  readonly rts = signal<OutOfServiceEpisode | null>(null);
  readonly message = signal<{ text: string; error: boolean; link?: { label: string; route: string[]; queryParams: Record<string, string> } } | null>(null);

  readonly rounds = computed<CloseoutRound[]>(() => {
    const co = this.co();
    if (!co) return [];
    const list = [...(co.rounds ?? [])];
    if (co.current && !list.some((r) => r.id === co.current!.id)) list.push(co.current);
    return list.sort((a, b) => (b.roundNo ?? 0) - (a.roundNo ?? 0));
  });
  readonly openEpisodes = computed(() => episodesOf(this.co()));
  readonly actions = computed(() => {
    const st = this.co()?.current?.state;
    const status = this.view().status;
    const out: string[] = [];
    if (status === 'completed' && st === 'awaiting_verification' && (this.canVerify || this.session.can('work_orders.verify_remote'))) out.push('verify');
    if (status === 'completed' && (st === 'recorded' || st === 'certified') && (this.co()?.mayClose ?? this.canClose)) out.push('close');
    return out;
  });

  constructor() {
    effect(() => {
      void this.view().rowVersion;
      untracked(() => void this.load());
    });
  }

  async load(): Promise<void> {
    try {
      this.co.set(await this.api.get<CloseoutView>(`/work-orders/${this.view().id}/closeout`));
      this.failed.set(false);
    } catch {
      this.failed.set(true);
    }
  }

  roundTitle = (r: CloseoutRound) => fmt(this.s.round, { n: r.roundNo ?? 1 });
  state = (r: CloseoutRound) => roundStateText(r.state);
  finding = (r: CloseoutRound) => findingText(r.finding) || this.c.dash;
  mode = (r: CloseoutRound) => modeText(r.verificationMode) || this.c.dash;
  by = (r: CloseoutRound) => `${r.completedByName ?? r.completedBy ?? ''} ${siteTime(r.completedAt ?? null, this.view().siteTimeZone)}`.trim();
  verifier = (r: CloseoutRound) => `${r.verifierName ?? ''} ${r.verifiedAt ? siteTime(r.verifiedAt, this.view().siteTimeZone) : ''}`.trim();
  remoteText = (r: CloseoutRound) => fmt(this.s.remote, { method: r.remoteMethodLabel ?? r.remoteMethod ?? '', time: siteTime(r.remoteAt ?? null, this.view().siteTimeZone) });
  selfText = (r: CloseoutRound) => fmt(this.s.selfCert, { reason: r.selfCertReason ?? '' });
  returnText = (r: CloseoutRound) => fmt(this.s.returnReason, { reason: r.returnReason ?? '' });

  episodeName(e: OutOfServiceEpisode): string {
    const a = this.view().assets.find((x) => x.assetId === e.assetId);
    const name = e.assetName ?? (a ? `${a.tag || a.shortCode} ${a.name}`.trim() : '');
    return fmt(w6.oos.isOut, { asset: name });
  }

  rtsLabel(e: OutOfServiceEpisode): string {
    const a = this.view().assets.find((x) => x.assetId === e.assetId);
    return fmt(this.s.returnToService, { asset: e.assetName ?? (a ? `${a.tag || a.shortCode}`.trim() : '') });
  }

  openRts(e: OutOfServiceEpisode): void {
    this.message.set(null);
    this.attempt.reset();
    this.rts.set(e);
    this.cdr.detectChanges();
  }

  async sendRts(e: OutOfServiceEpisode, f: SignatureFactors): Promise<void> {
    this.rts.set(null);
    this.busy.set(true);
    try {
      await this.op.post(`/work-orders/${this.view().id}/return-to-service`,
        { assetId: e.assetId, signature: { meaning: 'Returned to service', credential: f.credential, pin: f.pin, secondFactor: f.secondFactor } }, this.attempt.current());
      this.attempt.reset();
      this.toast.show(fmt(this.s.rtsDone, { asset: e.assetName ?? '' }).trim());
      this.changed.emit();
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (!isRetryableFailure(x)) this.attempt.reset();
      // Run 15 R6 (FDA-28): an instrument out of calibration returns only after a passing calibration is approved; the link records one
      const cal = returnCalibrationRefusal(x, e.assetId);
      this.message.set(cal ? { text: cal.text, error: true, link: recordCalibrationLink(e.assetId) }
        : { text: isRetryableFailure(x) ? w6.notSavedOffline : problemDetail(x) || this.c.refused, error: true });
    } finally {
      this.busy.set(false);
    }
  }

  /** V5: a holder of work_orders.close closes a round that needs no verification (recorded or certified). */
  async close(): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.message.set(null);
    const v = this.view();
    try {
      await this.op.post(`/work-orders/${v.id}/close`, { rowVersion: v.rowVersion }, this.attempt.current());
      this.attempt.reset();
      this.toast.show(fmt(this.s.closedDone, { number: v.number }));
      this.changed.emit();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (!isRetryableFailure(x)) this.attempt.reset();
      this.message.set({ text: isRetryableFailure(x) ? w6.notSavedOffline : problemDetail(x) || this.c.refused, error: true });
    } finally {
      this.busy.set(false);
    }
  }
}
