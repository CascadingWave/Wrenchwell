import { ChangeDetectionStrategy, Component, OnDestroy, OnInit, inject, input, output, signal } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { tec } from '../../core/strings/technician';
import { DirtyTracker } from '../../shell/dirty';
import { CreateAttempt, isRetryableFailure } from './client-id';
import { WoDialog } from './dialog';
import { SIG_DIALOG_FORM } from './form-keys';
import { problemCode, siteTime } from './models';
import { SignaturePolicy, SignatureView, meaningText, secretBody, sigFields } from './models-r4b';

/** R6a: the factors of a signature that rides in another write (closeout, verify, return to service). */
export interface SignatureFactors {
  meaning: string;
  credential: string | null;
  pin: string | null;
  secondFactor: string | null;
}
import { OpApi } from './op-api';
import { signingRefusalText } from '../regulated-records/rr-models'; // Run 15 R3 (REC-33): signature_disabled_pending_reset
import { GateDocument, policyGateDocuments } from '../regulated-records/rr-models-r4'; // Run 15 R4 (REC-48, D3)
import { RrPolicyGate } from '../regulated-records/rr-r4-pages';

/**
 * scr-sig-dialog (WOM-25, WOM-51; Checklists spec 10, D9; contract F62-F64): the one signature dialog for every subject type.
 * It reads GET /signature-policy for the subject and asks only what the policy requires: nothing (simple level, personal
 * device: the signed-in person confirms), one "Your password or PIN" field (shared device), or password and authenticator
 * code (Part-11-style, never a PIN alone). POST /signatures with a client operation id (a lost answer retried signs once).
 * The credential lives only in this component while it is open: never logged, never stored, never put in a draft (the form
 * is not opted into restore and password fields are never captured), cleared after every answer and on Cancel, which also
 * clears the form's unsaved key. A wrong credential is "Password or PIN not accepted." (the server's generic refusal); a
 * throttle shows the wait; nothing here locks an account.
 */
@Component({
  selector: 'ww-sig-dialog',
  imports: [WoDialog, RrPolicyGate],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <ww-wo-dialog [heading]="heading()" (dismissed)="cancel()">
      <form class="ww-form" [attr.data-ww-form]="formKey" [attr.aria-label]="s.form" (submit)="$event.preventDefault(); sign()" novalidate autocomplete="off">
        @if (banner(); as b) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ b }}</p></div></div> }
        <ww-rr-policy-gate [documents]="gateDocs()" />
        <p><b>{{ s.meaning }}</b> {{ meaningWords() }}</p>
        <dl class="ww-kv"><dt>{{ s.signer }}</dt><dd>{{ signer() }}</dd><dt>{{ s.time }}</dt><dd>{{ now }}</dd></dl>
        @if (policy(); as p) {
          @switch (fields()) {
            @case ('confirm') { <p class="ww-hint">{{ s.confirm }}</p> }
            @case ('secret') {
              @if (p.deviceClass === 'shared') { <p class="ww-hint">{{ s.shared }}</p> }
              <div class="ww-field" [class.is-invalid]="!!errors()['secret']">
                <label for="sig-secret">{{ s.secret }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input" id="sig-secret" name="sig-secret" type="password" autocomplete="current-password" [value]="secret()"
                  (input)="secret.set($any($event.target).value)" [attr.aria-invalid]="!!errors()['secret']"
                  [attr.aria-describedby]="errors()['secret'] ? 'sig-secret-h sig-secret-e' : 'sig-secret-h'" />
                <span class="ww-hint" id="sig-secret-h">{{ s.secretHint }}</span>
                @if (errors()['secret']) { <span class="ww-error" id="sig-secret-e">{{ errors()['secret'] }}</span> }
              </div>
            }
            @case ('full') {
              <div class="ww-field" [class.is-invalid]="!!errors()['secret']">
                <label for="sig-pw">{{ s.password }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input" id="sig-pw" name="sig-pw" type="password" autocomplete="current-password" [value]="secret()"
                  (input)="secret.set($any($event.target).value)" [attr.aria-invalid]="!!errors()['secret']"
                  [attr.aria-describedby]="errors()['secret'] ? 'sig-pw-h sig-pw-e' : 'sig-pw-h'" />
                <span class="ww-hint" id="sig-pw-h">{{ s.passwordHint }}</span>
                @if (errors()['secret']) { <span class="ww-error" id="sig-pw-e">{{ errors()['secret'] }}</span> }
              </div>
              <div class="ww-field" [class.is-invalid]="!!errors()['code']">
                <label for="sig-code">{{ s.code }} <span class="ww-req">{{ c.req }}</span></label>
                <input class="ww-input" id="sig-code" name="sig-code" type="text" inputmode="numeric" autocomplete="one-time-code" maxlength="6" [value]="code()"
                  (input)="code.set($any($event.target).value)" [attr.aria-invalid]="!!errors()['code']"
                  [attr.aria-describedby]="errors()['code'] ? 'sig-code-h sig-code-e' : 'sig-code-h'" />
                <span class="ww-hint" id="sig-code-h">{{ s.codeHint }}</span>
                @if (errors()['code']) { <span class="ww-error" id="sig-code-e">{{ errors()['code'] }}</span> }
              </div>
            }
          }
        } @else if (!banner()) {
          <div class="ww-loading" role="status">{{ s.loading }}</div>
        }
        <div class="ww-dialog-actions">
          <button type="button" class="ww-btn" (click)="cancel()">{{ s.cancel }}</button>
          <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy() || !policy()">{{ s.sign }}</button>
        </div>
      </form>
    </ww-wo-dialog>
  `,
})
export class SigDialog implements OnInit, OnDestroy {
  readonly subjectType = input.required<string>();
  readonly subjectId = input.required<string>();
  /** The meaning the subject asks for (a step's meaning); the policy's first meaning otherwise. */
  readonly meaning = input<string | null>(null);
  readonly what = input.required<string>();
  readonly zone = input('UTC');
  readonly signed = output<SignatureView>();
  readonly closed = output<void>();
  /**
   * R6a (closeout, verify, return to service; R6aQa H2): the signature rides in the subject's own write, so the dialog only collects
   * the factors the policy asks for and hands them over (never stored, never logged); the parent sends them and clears them.
   */
  readonly collect = input(false);
  readonly collected = output<SignatureFactors>();
  /**
   * Run 12 R2e (D-R2-1): the signer slot of a permit. Given, the collect-mode policy is read for the subject and the slot (a permit slot is
   * always Part 11 style: the password and the code); without it, collect mode reads the generic policy as before.
   */
  readonly slotNo = input<number | null>(null);

  readonly s = tec.sig;
  readonly c = tec.common;
  readonly formKey = SIG_DIALOG_FORM;
  private readonly api = inject(Api);
  private readonly op = inject(OpApi);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly attempt = new CreateAttempt();

  readonly policy = signal<SignaturePolicy | null>(null);
  readonly secret = signal('');
  readonly code = signal('');
  readonly errors = signal<Record<string, string>>({});
  readonly banner = signal<string | null>(null);
  /** Run 15 R4 (D3): the documents of a 409 policy_ack_required (links to acknowledge them). */
  readonly gateDocs = signal<GateDocument[]>([]);
  readonly busy = signal(false);
  now = '';

  readonly heading = () => fmt(this.s.title, { what: this.what() });
  readonly signer = () => this.session.me()?.user.name ?? '';
  readonly fields = () => sigFields(this.policy());

  meaningWords(): string {
    return meaningText(this.chosenMeaning());
  }

  private chosenMeaning(): string | null {
    if (this.meaning()) return this.meaning();
    const m = this.policy()?.meanings?.[0];
    if (!m) return null;
    return typeof m === 'string' ? m : (m.code ?? m.label ?? null);
  }

  ngOnInit(): void {
    this.now = siteTime(new Date().toISOString(), this.zone());
    void this.loadPolicy();
  }

  ngOnDestroy(): void {
    this.forget();
  }

  private async loadPolicy(): Promise<void> {
    try {
      const slot = this.slotNo();
      const params = !this.collect() ? { subjectType: this.subjectType(), subjectId: this.subjectId() }
        : slot != null ? { subjectType: this.subjectType(), subjectId: this.subjectId(), slotNo: String(slot) } : {};
      this.policy.set(await this.api.get<SignaturePolicy>('/signature-policy', params));
    } catch (x) {
      this.banner.set(this.refusalText(x));
    }
  }

  /** Clears every entered value (after each answer, on Cancel and when the dialog goes). */
  private forget(): void {
    this.secret.set('');
    this.code.set('');
  }

  cancel(): void {
    this.forget();
    this.dirty.clear(this.formKey);
    this.closed.emit();
  }

  async sign(): Promise<void> {
    if (this.busy() || !this.policy()) return;
    const kind = this.fields();
    const e: Record<string, string> = {};
    if (kind !== 'confirm' && !this.secret()) e['secret'] = kind === 'full' ? this.s.passwordRequired : this.s.secretRequired;
    if (kind === 'full' && !/^\d{6}$/.test(this.code().trim())) e['code'] = this.s.codeRequired;
    this.errors.set(e);
    if (Object.keys(e).length) {
      setTimeout(() => document.getElementById(e['secret'] ? (kind === 'full' ? 'sig-pw' : 'sig-secret') : 'sig-code')?.focus());
      return;
    }
    const level = this.policy()?.level ?? null;
    const secret = kind === 'confirm' ? { credential: null, pin: null } : kind === 'full' ? { credential: this.secret(), pin: null } : secretBody(this.secret(), level);
    if (this.collect()) {
      const factors: SignatureFactors = { meaning: this.chosenMeaning() ?? '', credential: secret.credential, pin: secret.pin, secondFactor: kind === 'full' ? this.code().trim() : null };
      this.forget();
      this.dirty.clear(this.formKey);
      this.collected.emit(factors);
      return;
    }
    this.busy.set(true);
    this.banner.set(null);
    try {
      const view = await this.op.post<SignatureView>('/signatures', {
        subjectType: this.subjectType(), subjectId: this.subjectId(), meaning: this.chosenMeaning(), signerRole: null,
        credential: secret.credential, pin: secret.pin, secondFactor: kind === 'full' ? this.code().trim() : null, occurredAt: null,
      }, this.attempt.current());
      this.attempt.reset();
      this.forget();
      this.dirty.clear(this.formKey);
      this.signed.emit(view);
    } catch (x) {
      // a definite answer ends this attempt (the next Sign is a new one); a lost answer keeps the id for the retry
      if (!isRetryableFailure(x as { status: number })) this.attempt.reset();
      this.forget();
      if (x instanceof ApiError && problemCode(x) === 'signature_credential_invalid') {
        this.errors.set(kind === 'full' && /code|factor/i.test(x.problem?.detail ?? '') ? { code: this.s.wrong } : { secret: this.s.wrong });
        setTimeout(() => document.getElementById(kind === 'full' ? 'sig-pw' : 'sig-secret')?.focus());
      } else {
        this.banner.set(this.refusalText(x));
      }
    } finally {
      this.busy.set(false);
    }
  }

  private refusalText(x: unknown): string {
    this.gateDocs.set(policyGateDocuments(x)); // Run 15 R4 (D3): the policies to acknowledge before this signature
    if (!(x instanceof ApiError)) return this.s.failed;
    const named = signingRefusalText(x); // Run 15 R3 (E4): signing turned off after repeated failures (and the R2 signing refusals)
    if (named) return named;
    if (x.status === 429) return fmt(this.s.throttled, { seconds: x.retryAfterSeconds });
    if (x.status === 401) return this.s.expired;
    if (x.status === 403) return this.s.denied;
    if (x.kind === 'unavailable') return this.s.unavailable;
    // other refusals (a missing factor, a subject not ready to sign) carry the server's sentence, never an entered value
    return x.problem?.detail || this.s.failed;
  }
}
