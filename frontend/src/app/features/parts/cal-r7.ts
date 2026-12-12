import { ChangeDetectionStrategy, Component, inject, input, output, signal } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { WoDialog } from '../work-orders/dialog';
import { CLIENT_OPERATION_HEADER, CreateAttempt, isRetryableFailure } from '../work-orders/client-id';

/**
 * Run 15 R7 (FDA-32; spec Pack D R7 4.2): strings and helpers of the vendor certificate dates and the "send to a vendor" action of a measuring
 * instrument. Core calibration (no pack is named). English only (P3), whole sentences with named placeholders. Lazy: imported only by the
 * calibration record and the asset's calibration section. Wording: the product records the vendor's dates; it never says the work was adequate.
 */
export const cal7 = {
  certificate: {
    legend: 'Vendor certificate', date: 'Certificate date', expiry: 'Certificate expiry',
    hint: 'From the vendor\'s certificate. When a vendor did the work, approval asks for both dates and the certificate file.',
    expiryBefore: 'The certificate expiry cannot be before the certificate date.',
  },
  sendOut: {
    action: 'Send to a vendor', title: 'Send {tag} to a vendor',
    intro: 'The instrument is set out of service with the reason "At vendor". It returns to service only after an approved vendor record with its certificate and both dates.',
    vendor: 'Vendor (2 to 200 characters)', expectedBack: 'Expected back', expectedHint: 'Optional: the date the vendor gave.', note: 'Note (up to 500 characters)',
    vendorRequired: 'Name the vendor in 2 to 200 characters.', noteLong: 'Keep the note to 500 characters.', save: 'Send to the vendor', saving: 'Sending...', cancel: 'Cancel',
    sent: 'Sent to {vendor}: the instrument is out of service, reason "At vendor".', already: 'Already at {vendor}: the open "At vendor" episode is unchanged.',
    expected: 'Expected back {date}.', failed: 'The instrument was not sent out.', notSaved: 'Not saved: no answer from the server. Try again.',
  },
  codes: {
    certificate_dates_invalid: 'The certificate expiry is before the certificate date. Check both dates on the vendor\'s certificate.',
    certificate_required: 'Attach the vendor\'s calibration certificate before approving.',
    certificate_dates_required: 'Enter the certificate date and its expiry from the vendor\'s certificate before approving.',
    not_an_instrument: 'Only a measuring instrument can be sent to a vendor for calibration.',
    // Run 15 G4 (OR37-2): the instrument is out of service for another reason; nothing was changed
    instrument_not_at_vendor: 'This instrument is already out of service for another reason, so it was not marked as at a vendor. Return it to service first, then send it to the vendor.',
  } as Record<string, string>,
};

export const VENDOR_MIN = 2;
export const VENDOR_MAX = 200;
export const SEND_NOTE_MAX = 500;

/** Client check of the certificate dates (the server repeats it, 422 certificate_dates_invalid). */
export function certificateErrors(date: string, expiry: string): Record<string, string> {
  return date && expiry && expiry < date ? { certificateExpiry: cal7.certificate.expiryBefore } : {};
}

/** The certificate dates of a calibration body (yyyy-MM-dd or null). */
export function certificateBody(date: string, expiry: string): { certificateDate: string | null; certificateExpiry: string | null } {
  return { certificateDate: date || null, certificateExpiry: expiry || null };
}

/** The readable text of an R7 calibration refusal code, else null. */
export function calR7Text(x: unknown): string | null {
  const body = (x as { body?: unknown } | null)?.body as { code?: unknown } | null | undefined;
  return typeof body?.code === 'string' ? (cal7.codes[body.code] ?? null) : null;
}

export interface SendOutForm { vendor: string; expectedBack: string; note: string }

/** Client checks of the send-out form (the server repeats them). */
export function sendOutErrors(v: SendOutForm): Record<string, string> {
  const e: Record<string, string> = {};
  const vendor = (v.vendor ?? '').trim();
  if (vendor.length < VENDOR_MIN || vendor.length > VENDOR_MAX) e['vendor'] = cal7.sendOut.vendorRequired;
  if ((v.note ?? '').trim().length > SEND_NOTE_MAX) e['note'] = cal7.sendOut.noteLong;
  return e;
}

/** POST /inventory/calibration/instruments/{assetId}/send-out answer (SendOutView). */
export interface SendOutView { assetId: string; status: string; reasonKey: string; vendor: string; expectedBack: string | null; statusEventId: string | null; started: boolean }

/**
 * Run 15 R7 (FDA-32): "Send to a vendor" on a measuring instrument (inventory.edit; the server decides the site and person-only): a dialog with
 * the vendor, the expected return date and a note; POST /inventory/calibration/instruments/{id}/send-out with X-Client-Operation-Id (kept for
 * a retry after no answer; an open "At vendor" episode answers again with no second row). The answer is said in words.
 */
@Component({
  selector: 'ww-cal-send-out',
  imports: [WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:block;min-width:0}.so-form .ww-input,.so-form .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}`],
  template: `
    @if (canEdit) { <div class="ww-actions"><button type="button" class="ww-btn" (click)="open()">{{ s.action }}</button></div> }
    @if (done(); as d) { <p class="ww-hint" role="status" data-testid="cal-sent-out">{{ doneText(d) }}</p> }
    @if (asking()) {
      <ww-wo-dialog [heading]="heading()" [intro]="s.intro" (dismissed)="close()">
        <form class="ww-form so-form" data-ww-form="cal-send-out" (submit)="$event.preventDefault(); send()" novalidate>
          <div class="ww-field" [class.is-invalid]="!!e()['vendor']"><label for="so-vendor">{{ s.vendor }} <span class="ww-req">(required)</span></label>
            <input class="ww-input" id="so-vendor" name="vendor" type="text" maxlength="200" [value]="vendor()" (input)="vendor.set($any($event.target).value)"
              [attr.aria-invalid]="e()['vendor'] ? 'true' : null" [attr.aria-describedby]="e()['vendor'] ? 'so-vendor-e' : null" />
            @if (e()['vendor']) { <span class="ww-error" id="so-vendor-e">{{ e()['vendor'] }}</span> }</div>
          <div class="ww-field"><label for="so-back">{{ s.expectedBack }} <span class="ww-req">(optional)</span></label>
            <input class="ww-input" id="so-back" name="expectedBack" type="date" [value]="expectedBack()" (input)="expectedBack.set($any($event.target).value)"
              (change)="expectedBack.set($any($event.target).value)" aria-describedby="so-back-h" />
            <span class="ww-hint" id="so-back-h">{{ s.expectedHint }}</span></div>
          <div class="ww-field" [class.is-invalid]="!!e()['note']"><label for="so-note">{{ s.note }} <span class="ww-req">(optional)</span></label>
            <textarea class="ww-textarea" id="so-note" name="note" rows="2" maxlength="500" [value]="note()" (input)="note.set($any($event.target).value)"
              [attr.aria-invalid]="e()['note'] ? 'true' : null" [attr.aria-describedby]="e()['note'] ? 'so-note-e' : null"></textarea>
            @if (e()['note']) { <span class="ww-error" id="so-note-e">{{ e()['note'] }}</span> }</div>
          @if (failure(); as f) { <p class="ww-error" role="alert">{{ f }}</p> }
          <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? s.saving : s.save }}</button>
            <button type="button" class="ww-btn" (click)="close()">{{ s.cancel }}</button></div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class CalSendOut {
  readonly assetId = input.required<string>();
  /** The instrument's tag for the dialog heading (optional). */
  readonly tag = input<string>('');
  /** The instrument was sent out (the page may read the asset again). */
  readonly sent = output<SendOutView>();
  readonly s = cal7.sendOut;
  private readonly api = inject(Api);
  readonly canEdit = inject(Session).can('inventory.edit');
  readonly asking = signal(false);
  readonly vendor = signal('');
  readonly expectedBack = signal('');
  readonly note = signal('');
  readonly e = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly done = signal<SendOutView | null>(null);
  private readonly attempt = new CreateAttempt();

  heading = () => fmt(this.s.title, { tag: this.tag() || '' }).replace(/\s+/g, ' ');
  doneText = (d: SendOutView) => `${fmt(d.started ? this.s.sent : this.s.already, { vendor: d.vendor })}${d.expectedBack ? ' ' + fmt(this.s.expected, { date: d.expectedBack }) : ''}`;

  open(): void {
    this.e.set({});
    this.failure.set(null);
    this.attempt.reset();
    this.asking.set(true);
  }

  close(): void {
    this.asking.set(false);
  }

  async send(): Promise<void> {
    const v = { vendor: this.vendor(), expectedBack: this.expectedBack(), note: this.note() };
    const e = sendOutErrors(v);
    this.e.set(e);
    if (Object.keys(e).length) {
      setTimeout(() => document.getElementById(e['vendor'] ? 'so-vendor' : 'so-note')?.focus());
      return;
    }
    if (this.busy()) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      const r = await this.api.post<SendOutView>(`/inventory/calibration/instruments/${this.assetId()}/send-out`,
        { vendor: v.vendor.trim(), expectedBack: v.expectedBack || null, note: v.note.trim() || null }, { [CLIENT_OPERATION_HEADER]: this.attempt.current() });
      this.attempt.reset();
      this.asking.set(false);
      this.done.set(r);
      this.sent.emit(r);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      if (!isRetryableFailure(x)) this.attempt.reset();
      // Run 15 G4 (OR37-3): the server's field errors (expectedBack: today at the site to two years ahead) are shown on their fields
      const fields = x.kind === 'validation' ? x.fieldErrors() : {};
      if (Object.keys(fields).length) this.e.set(fields);
      this.failure.set(isRetryableFailure(x) ? this.s.notSaved : fields['expectedBack'] ?? calR7Text(x) ?? x.problem?.detail ?? this.s.failed);
    } finally {
      this.busy.set(false);
    }
  }
}
