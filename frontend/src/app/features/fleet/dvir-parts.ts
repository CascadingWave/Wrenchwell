import { ChangeDetectionStrategy, Component, inject, input, output, signal } from '@angular/core';
import { Api } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { flt } from '../../core/strings/fleet';
import { StatusBadge } from '../../shell/table/status-badge';
import { whenIn } from '../records/common';
import { keepsOperation, operationId } from '../pack-records/pack-models';
import { DvirCertification, DvirDefect, DvirReport, DvirReview, groupLabel, refusalOf } from './dvir-models';

/** A badge sign-in is a shared-device session: every signature needs the signer's own PIN (FL8, contract 8). */
/** A badge (shared-device) session: the server's session kind (survives a page load), else the sign-in route of this page. */
export const badgeSession = (s: Session): boolean => s.me()?.session?.sharedDevice === true || s.signInRoute === '/badge';

/**
 * Run 13 R2 (FLT-23, FLT-24, FLT-31; FL8): the signature block of a driver's report or review. On a badge (shared-device) session the
 * signer types their own PIN (never kept: the page clears it after every attempt); on a password session a confirmation box signs. The
 * server is the judge: a 403 pin_required on a session the page did not know was a badge one turns the PIN box on (pinNeeded).
 */
@Component({
  selector: 'ww-dvir-sign',
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.ds-pin{max-width:12rem}.ds-check{display:flex;gap:var(--ww-s2);align-items:flex-start;min-height:44px}
    .ds-check input{width:24px;height:24px;flex:none;margin-top:2px}`],
  template: `
    @if (pinNeeded()) {
      <div class="ww-field" [class.is-invalid]="!!error()"><label [attr.for]="idp() + '-pin'">{{ s.pin }} <span class="ww-req">{{ c.req }}</span></label>
        <input class="ww-input ds-pin" [id]="idp() + '-pin'" [attr.name]="idp() + '-pin'" type="password" inputmode="numeric" autocomplete="off" maxlength="12"
          [value]="pin()" (input)="pinChange.emit($any($event.target).value)" [attr.aria-invalid]="!!error()" [attr.aria-describedby]="idp() + '-pin-h' + (error() ? ' ' + idp() + '-sig-e' : '')" />
        <span class="ww-hint" [id]="idp() + '-pin-h'">{{ s.pinHint }}</span>
        @if (pinHelp()) { <span class="ww-hint">{{ pinHelp() }}</span> }
        @if (error()) { <span class="ww-error" [id]="idp() + '-sig-e'">{{ error() }}</span> }</div>
    } @else {
      <div class="ww-field" [class.is-invalid]="!!error()"><label class="ds-check" [attr.for]="idp() + '-confirm'">
        <input type="checkbox" [id]="idp() + '-confirm'" [attr.name]="idp() + '-confirm'" [checked]="confirm()" (change)="confirmChange.emit($any($event.target).checked)"
          [attr.aria-invalid]="!!error()" [attr.aria-describedby]="error() ? idp() + '-sig-e' : null" /><span>{{ confirmText() || s.confirm }}</span></label>
        @if (error()) { <span class="ww-error" [id]="idp() + '-sig-e'">{{ error() }}</span> }</div>
    }
  `,
})
export class DvirSign {
  readonly s = flt.sign;
  readonly c = flt.common;
  readonly idp = input('dvs');
  readonly pinNeeded = input(false);
  readonly confirmText = input('');
  readonly pinHelp = input<string | null>(null);
  readonly error = input<string | null>(null);
  // two-way [(pin)] and [(confirm)] through an input and its Change output (no model(): it would add to the initial bundle)
  readonly pin = input('');
  readonly pinChange = output<string>();
  readonly confirm = input(false);
  readonly confirmChange = output<boolean>();
}

/** The sign-block check before a post: the PIN typed on a PIN session, the box ticked otherwise; the error sentence, or null. */
export function signError(pinNeeded: boolean, pin: string, confirm: boolean): string | null {
  if (pinNeeded) return pin.trim() ? null : flt.sign.pinRequired;
  return confirm ? null : flt.sign.confirmRequired;
}

/**
 * Run 13 R2 (FLT-31; D4): the driver's review of a vehicle's last report: "reviewed" or "the unit with the defect is not in my combination",
 * signed with the driver's own PIN on a badge session (confirm otherwise). POST /fleet/dvir/{id}/reviews {status, defectEntryIds?, pin,
 * signature} with X-Client-Operation-Id; 201 tells the parent (reviewed). A refusal stays under the action; the PIN is always cleared.
 */
@Component({
  selector: 'ww-dvir-review',
  imports: [DvirSign],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.dr-opt{display:flex;gap:var(--ww-s2);align-items:flex-start;min-height:44px}.dr-opt input{width:24px;height:24px;flex:none;margin-top:2px}`],
  template: `
    <form class="ww-form" data-ww-form="fleet-dvir-review" [attr.aria-label]="r.legend" novalidate (submit)="$event.preventDefault(); submit()">
      <fieldset class="ww-fieldset"><legend>{{ r.legend }}</legend>
        <label class="dr-opt"><input type="radio" name="dvr-status" value="acknowledged" [checked]="status() === 'acknowledged'" (change)="status.set('acknowledged')" />
          <span>{{ r.acknowledged }}</span></label>
        @if (hasUnitDefects()) {
          <label class="dr-opt"><input type="radio" name="dvr-status" value="unit_not_in_combination" [checked]="status() === 'unit_not_in_combination'"
            (change)="status.set('unit_not_in_combination')" /><span>{{ r.notInCombination }}</span></label>
        }
      </fieldset>
      <ww-dvir-sign idp="dvr" [pinNeeded]="pinNeeded()" [confirmText]="sg.confirmReview" [pinHelp]="pinHelp()" [error]="signErr()" [(pin)]="pin" [(confirm)]="confirm" />
      @if (refused()) { <div class="ww-banner ww-banner--error" role="alert" data-testid="dvir-review-refused"><div><p>{{ refused() }}</p></div></div> }
      <div class="ww-actions"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ r.submit }}</button></div>
    </form>
  `,
})
export class DvirReviewForm {
  readonly r = flt.review;
  readonly sg = flt.sign;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  readonly reportId = input.required<string>();
  readonly defects = input<DvirDefect[]>([]);
  readonly pinHelp = input<string | null>(null);
  readonly reviewed = output<string>();
  readonly status = signal<'acknowledged' | 'unit_not_in_combination'>('acknowledged');
  readonly pinNeeded = signal(badgeSession(this.session));
  readonly pin = signal('');
  readonly confirm = signal(false);
  readonly signErr = signal<string | null>(null);
  readonly refused = signal<string | null>(null);
  readonly busy = signal(false);
  private op = operationId();

  hasUnitDefects = () => this.defects().some((d) => !!d.unitAssetId);

  async submit(): Promise<void> {
    if (this.busy()) return;
    const e = signError(this.pinNeeded(), this.pin(), this.confirm());
    this.signErr.set(e);
    this.refused.set(null);
    if (e) return;
    const pin = this.pinNeeded() ? this.pin().trim() : null;
    this.pin.set('');
    const defectEntryIds = this.status() === 'unit_not_in_combination' ? this.defects().filter((d) => !!d.unitAssetId).map((d) => d.id) : null;
    this.busy.set(true);
    try {
      const made = await this.api.post<{ id: string }>(`/fleet/dvir/${encodeURIComponent(this.reportId())}/reviews`,
        { status: this.status(), defectEntryIds, pin, signature: { pin, confirm: true } }, { 'X-Client-Operation-Id': this.op });
      this.op = operationId();
      this.reviewed.emit(made?.id ?? '');
    } catch (x) {
      if (!keepsOperation(x)) this.op = operationId();
      const f = refusalOf(x, flt.dvirForm.refused);
      if (f.code === 'pin_required') { this.pinNeeded.set(true); this.signErr.set(flt.sign.pinRequired); }
      else if (f.code === 'pin_invalid') this.signErr.set(flt.sign.pinInvalid);
      else if (f.code === 'pin_not_allowed') { this.pinNeeded.set(false); this.signErr.set(flt.sign.pinNotAllowed); }
      else if (f.code === 'signature_confirm_required') { this.confirm.set(false); this.signErr.set(flt.sign.confirmRequired); } // fix round 1 (F1275)
      else if (f.code === 'fleet_review_already_recorded') this.reviewed.emit('');
      else this.refused.set(f.text);
    } finally {
      this.busy.set(false);
    }
  }
}

/**
 * Run 13 R2 (FLT-28, FLT-31, FLT-33; D3): a DVIR as the driver and the shop read it: when and by whom, the result, the late flag and reason,
 * each defect with its status (work order, review first, awaiting second certifier), the repair certifications and the driver reviews.
 * The times are the site's, the zone named.
 */
@Component({
  selector: 'ww-dvir-report',
  imports: [StatusBadge],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.dv-list{list-style:none;margin:0;padding:0;display:grid;gap:var(--ww-s2)}.dv-list li{overflow-wrap:anywhere}
    .dv-chips{display:inline-flex;flex-wrap:wrap;gap:var(--ww-s2);align-items:center}`],
  template: `
    @if (report(); as v) {
      <div class="ww-card" data-testid="dvir-report"><h2>{{ title() }}</h2>
        <dl class="ww-kv">
          <dt>{{ d.occurredAt }}</dt><dd>{{ at(v.occurredAt) }}</dd>
          <dt>{{ d.recordedAt }}</dt><dd>{{ at(v.recordedAt) }}</dd>
          <dt>{{ d.driver }}</dt><dd>{{ v.driverName || v.reportedByName || c.dash }}</dd>
          <dt>{{ d.checkKind }}</dt><dd><span class="dv-chips">{{ kind(v.checkKind) }}
            @if (v.lateEntry) { <ww-status-badge [label]="d.late" tone="warning" /> }
            @if (v.usedBeforeReport) { <ww-status-badge [label]="d.usedBefore" tone="warning" /> }</span></dd>
          @if (v.lateReason) { <dt>{{ d.lateReasonShown }}</dt><dd>{{ v.lateReason }}</dd> }
          @if (v.meterReading !== null && v.meterReading !== undefined && v.meterReading !== '') { <dt>{{ d.meter }}</dt><dd class="ww-num">{{ v.meterReading }}</dd> }
        </dl></div>
      <div class="ww-card"><h2>{{ d.defects }}</h2>
        @if (v.defects?.length) {
          <ul class="dv-list" data-testid="dvir-defects">@for (x of v.defects!; track x.id) {
            <li [attr.data-defect]="x.groupCode"><strong>{{ group(x.groupCode) }}</strong>@if (x.item) { - {{ x.item }} }: {{ x.description || c.dash }}
              <span class="dv-chips"><ww-status-badge [label]="defectStatus(x.status)" [tone]="x.status === 'open' ? 'warning' : 'success'" />
                @if (x.reviewFirst) { <ww-status-badge [label]="d.reviewFirst" tone="info" /> }
                @if (x.awaitingSecondCertifier) { <ww-status-badge [label]="d.awaitingSecond" tone="warning" /> }</span></li>
          }</ul>
        } @else { <p>{{ d.noDefects }}</p> }</div>
      <div class="ww-card"><h2>{{ d.certifications }}</h2>
        @if (v.certifications?.length) {
          <ul class="dv-list" data-testid="dvir-certifications">@for (x of v.certifications!; track x.id) { <li>{{ certLine(x) }}</li> }</ul>
        } @else { <p>{{ d.noCertifications }}</p> }</div>
      <div class="ww-card"><h2>{{ d.reviews }}</h2>
        @if (v.reviews?.length) {
          <ul class="dv-list" data-testid="dvir-reviews">@for (x of v.reviews!; track $index) { <li>{{ reviewLine(x) }}</li> }</ul>
        } @else { <p>{{ d.noReviews }}</p> }</div>
    }
  `,
})
export class DvirReportView {
  readonly d = flt.dvir;
  readonly c = flt.common;
  readonly report = input<DvirReport | null>(null);
  readonly zone = input('UTC');
  vehicleName = () => {
    const v = this.report();
    return v?.vehicle?.tag || v?.vehicle?.name || v?.vehicleName || '';
  };
  title = () => fmt(flt.dvir.reportTitle, { vehicle: this.vehicleName() });
  at = (iso: string | null | undefined) => whenIn(iso, this.zone());
  kind = (k: string | null | undefined) => (k ? (flt.dvir.kinds[k] ?? k) : flt.common.dash);
  group = (code: string) => groupLabel(code);
  defectStatus = (s: string) => flt.dvir.defectStatus[s] ?? s;
  certLine = (x: DvirCertification) => fmt(flt.dvir.certLine, {
    outcome: flt.dvir.outcome[x.outcome] ?? x.outcome, when: this.at(x.recordedAt ?? x.certifiedAt), who: x.certifiedByName || x.certifierName || flt.common.dash,
  }) + (x.reason ? ` (${x.reason})` : '');
  reviewLine = (x: DvirReview) => fmt(flt.dvir.reviewLine, { status: flt.dvir.reviewStatus[x.status] ?? x.status, who: x.driverName || flt.common.dash, when: this.at(x.recordedAt) });
}
