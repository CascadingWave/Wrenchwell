import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { DatePipe, Location } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router } from '@angular/router';
import { DomSanitizer, SafeHtml } from '@angular/platform-browser';
import { Api, ApiError } from '../../core/api';
import { cleanAddress, currentHash, takeLinkToken } from '../../core/link-token'; // C-16
import { en, fmt } from '../../core/i18n';
import { op } from '../../core/strings/operator';
import { OperatorSession } from './operator-core';

type Step = 'credentials' | 'code' | 'recovery' | 'enrol' | 'codes' | 'setup';

interface SignInResponse {
  status: 'signed_in' | 'mfa_required' | 'mfa_enrolment_required' | 'failed' | 'locked';
  ticket?: string | null;
  lockedUntil?: string;
}

interface EnrolStart {
  enrolmentId: string;
  manualKey: string;
  otpAuthUri: string;
  qrSvg: string;
}

/**
 * Operator sign-in (/operator/sign-in, screen scr-idn-signin in the operator realm): password, then a REQUIRED second
 * factor - an operator without one enrols here before any session exists (PLT-43 AC5). One generic failure message.
 * A one-time setup link (?setup=token) from a console administrator sets the first password.
 */
@Component({
  selector: 'ww-operator-sign-in',
  imports: [FormsModule],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <h1>{{ step() === 'enrol' || step() === 'codes' ? e.mfa.title : step() === 'setup' ? s.signIn.setupTitle : s.signIn.title }}</h1>
    @if (step() === 'credentials') { <p class="ww-muted">{{ s.signIn.intro }}</p><p class="ww-hint">{{ s.signIn.mfaRequired }}</p> }
    @if (timedOut()) { <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><p>{{ e.session.timedOut }}</p></div> }
    @if (notice()) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ notice() }}</p></div> }
    @if (message(); as m) {
      <div class="ww-banner" [class.ww-banner--error]="m.kind === 'error'" [class.ww-banner--hold]="m.kind === 'locked'" role="alert">
        <span class="ww-banner-ico" aria-hidden="true">{{ m.kind === 'locked' ? '&#128274;' : '&#10006;' }}</span>
        <div>@if (m.title) { <h2>{{ m.title }}</h2> }<p>{{ m.text }}</p></div>
      </div>
    }

    @switch (step()) {
      @case ('setup') {
        <p>{{ s.signIn.setupIntro }}</p>
        <form data-ww-form="operator-sign-in-set-password" class="ww-form" (ngSubmit)="setPassword()" novalidate>
          <div class="ww-field" [class.is-invalid]="errors()['password']">
            <label for="np">{{ s.signIn.newPassword }} <span class="ww-req">{{ e.common.required }}</span></label>
            <input id="np" name="np" class="ww-input" type="password" autocomplete="new-password" [(ngModel)]="newPassword" [attr.aria-invalid]="!!errors()['password']" aria-describedby="np-e" />
            @if (errors()['password']) { <span class="ww-error" id="np-e">{{ errors()['password'] }}</span> }
          </div>
          <div class="ww-field" [class.is-invalid]="errors()['confirm']">
            <label for="cp">{{ s.signIn.confirmPassword }} <span class="ww-req">{{ e.common.required }}</span></label>
            <input id="cp" name="cp" class="ww-input" type="password" autocomplete="new-password" [(ngModel)]="confirmPassword" [attr.aria-invalid]="!!errors()['confirm']" aria-describedby="cp-e" />
            @if (errors()['confirm']) { <span class="ww-error" id="cp-e">{{ errors()['confirm'] }}</span> }
          </div>
          <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.signIn.setPassword }}</button></div>
        </form>
      }
      @case ('credentials') {
        <form data-ww-form="operator-sign-in-sign-in" class="ww-form" (ngSubmit)="signIn()" novalidate>
          <div class="ww-field" [class.is-invalid]="errors()['email']">
            <label for="email">{{ e.signIn.email }} <span class="ww-req">{{ e.common.required }}</span></label>
            <input id="email" name="email" class="ww-input" type="email" autocomplete="username" [(ngModel)]="email" [attr.aria-invalid]="!!errors()['email']" aria-describedby="email-e" />
            @if (errors()['email']) { <span class="ww-error" id="email-e">{{ errors()['email'] }}</span> }
          </div>
          <div class="ww-field" [class.is-invalid]="errors()['password']">
            <label for="password">{{ e.signIn.password }} <span class="ww-req">{{ e.common.required }}</span></label>
            <input id="password" name="password" class="ww-input" type="password" autocomplete="current-password" [(ngModel)]="password" [attr.aria-invalid]="!!errors()['password']" aria-describedby="password-e" />
            @if (errors()['password']) { <span class="ww-error" id="password-e">{{ errors()['password'] }}</span> }
          </div>
          <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? e.common.loading : e.signIn.submit }}</button></div>
        </form>
      }
      @case ('code') {
        <form data-ww-form="operator-sign-in-verify" class="ww-form" (ngSubmit)="verify()" novalidate>
          <h2>{{ e.signIn.codeTitle }}</h2>
          <div class="ww-field">
            <label for="code">{{ e.signIn.code }} <span class="ww-req">{{ e.common.required }}</span></label>
            <input id="code" name="code" class="ww-input" inputmode="numeric" autocomplete="one-time-code" maxlength="6" [(ngModel)]="code" />
            <span class="ww-hint">{{ e.signIn.codeHint }}</span>
          </div>
          <div class="ww-formfoot">
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ e.signIn.submit }}</button>
            <button type="button" class="ww-btn ww-btn--text" (click)="step.set('recovery')">{{ e.signIn.useRecovery }}</button>
          </div>
        </form>
      }
      @case ('recovery') {
        <form data-ww-form="operator-sign-in-verify-recovery" class="ww-form" (ngSubmit)="verify(true)" novalidate>
          <h2>{{ e.signIn.recoveryTitle }}</h2>
          <div class="ww-field">
            <label for="recovery">{{ e.signIn.recovery }} <span class="ww-req">{{ e.common.required }}</span></label>
            <input id="recovery" name="recovery" class="ww-input" autocomplete="off" [(ngModel)]="recovery" />
            <span class="ww-hint">{{ e.signIn.recoveryHint }}</span>
          </div>
          <div class="ww-formfoot">
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ e.signIn.submit }}</button>
            <button type="button" class="ww-btn ww-btn--text" (click)="step.set('code')">{{ e.signIn.backToCode }}</button>
          </div>
        </form>
      }
      @case ('enrol') {
        <p>{{ e.mfa.intro }}</p>
        @if (enrol(); as en) {
          <div class="ww-card">
            <div class="ww-qrbox" [innerHTML]="qr()" role="img" aria-label="Setup QR code"></div>
            <p>{{ e.mfa.manualKey }}: <code data-testid="manual-key">{{ en.manualKey }}</code></p>
          </div>
          <form data-ww-form="operator-sign-in-confirm-enrol" class="ww-form" (ngSubmit)="confirmEnrol()" novalidate>
            <div class="ww-field" [class.is-invalid]="errors()['code']">
              <label for="enrol-code">{{ e.mfa.code }} <span class="ww-req">{{ e.common.required }}</span></label>
              <input id="enrol-code" name="code" class="ww-input" inputmode="numeric" autocomplete="one-time-code" maxlength="6" [(ngModel)]="code" aria-describedby="enrol-code-e" />
              <span class="ww-hint">{{ e.mfa.codeHint }}</span>
              @if (errors()['code']) { <span class="ww-error" id="enrol-code-e">{{ errors()['code'] }}</span> }
            </div>
            <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ e.mfa.verify }}</button></div>
          </form>
        } @else {
          <div class="ww-loading" role="status"><span>{{ e.common.loading }}</span></div>
        }
      }
      @case ('codes') {
        <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ e.mfa.verified }}</p></div>
        <h2>{{ e.mfa.codesTitle }}</h2>
        <ul class="ww-codes" data-testid="recovery-codes">@for (c of codes(); track c) { <li>{{ c }}</li> }</ul>
        <p class="ww-hint">{{ e.mfa.codesHint }}</p>
        <div class="ww-formfoot"><button type="button" class="ww-btn ww-btn--primary" (click)="finish()">{{ e.mfa.saved }}</button></div>
      }
    }
  `,
})
export class OperatorSignInPage implements OnInit {
  readonly e = en;
  readonly s = op;
  private readonly api = inject(Api);
  private readonly session = inject(OperatorSession);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly sanitizer = inject(DomSanitizer);
  private readonly datePipe = new DatePipe('en-US');

  readonly step = signal<Step>('credentials');
  readonly busy = signal(false);
  readonly timedOut = signal(false);
  readonly notice = signal<string | null>(null);
  readonly message = signal<{ kind: 'error' | 'locked'; title?: string; text: string } | null>(null);
  readonly errors = signal<Record<string, string>>({});
  readonly enrol = signal<EnrolStart | null>(null);
  readonly qr = signal<SafeHtml>('');
  readonly codes = signal<string[]>([]);

  email = '';
  password = '';
  code = '';
  recovery = '';
  newPassword = '';
  confirmPassword = '';
  private ticket: string | null = null;
  private setupToken: string | null = null;
  private readonly location = inject(Location);

  ngOnInit(): void {
    const q = this.route.snapshot.queryParamMap;
    this.timedOut.set(q.get('reason') === 'timeout');
    // C-16: new setup links carry the token in the fragment (#setup=...), older ones in ?setup=; it stays in memory only
    // and the address bar is cleaned before any request
    const hadSetupLink = currentHash().startsWith('#setup=') || q.has('setup');
    this.setupToken = takeLinkToken({ hash: currentHash(), pathToken: null, queryToken: q.get('setup'), prefix: 'setup=' });
    if (this.setupToken) this.step.set('setup');
    // RF1-03: the address is cleaned whenever a setup link was opened, also when its token could not be read
    if (hadSetupLink) cleanAddress(this.location, this.location.path().split(/[?#]/)[0]);
    // RF2: a setup link whose token cannot be read says so, as an expired or used link does
    if (hadSetupLink && !this.setupToken) this.message.set({ kind: 'error', text: op.signIn.setupInvalid });
    // Double-submit CSRF (D20): the first unsafe request needs the XSRF-TOKEN cookie, which any /api response sets.
    // This page makes no other read before its first POST, so prime the cookie here (a 401 is the expected answer).
    void this.api.get('/operator/auth/me').catch(() => undefined);
  }

  async setPassword(): Promise<void> {
    const errs: Record<string, string> = {};
    if (this.newPassword.length < 12) errs['password'] = op.signIn.passwordShort;
    if (this.newPassword !== this.confirmPassword) errs['confirm'] = op.signIn.passwordMismatch;
    this.errors.set(errs);
    if (Object.keys(errs).length) {
      this.message.set({ kind: 'error', text: fmt(en.common.fixProblems, { count: Object.keys(errs).length }) });
      return;
    }

    this.busy.set(true);
    this.message.set(null);
    try {
      await this.api.post('/operator/auth/setup', { token: this.setupToken ?? '', password: this.newPassword });
      this.newPassword = this.confirmPassword = '';
      this.notice.set(op.signIn.setupDone);
      this.step.set('credentials');
      this.setupToken = null;
    } catch (e) {
      const err = e as ApiError;
      if (err.kind === 'validation') this.errors.set(err.fieldErrors());
      else this.message.set({ kind: 'error', text: err.kind === 'not-found' ? op.signIn.setupInvalid : (err.problem?.detail ?? en.common.unavailableBody) });
    } finally {
      this.busy.set(false);
    }
  }

  async signIn(): Promise<void> {
    const errs: Record<string, string> = {};
    if (!this.email.trim()) errs['email'] = en.signIn.emailRequired;
    if (!this.password) errs['password'] = en.signIn.passwordRequired;
    this.errors.set(errs);
    if (Object.keys(errs).length) {
      this.message.set({ kind: 'error', text: fmt(en.common.fixProblems, { count: Object.keys(errs).length }) });
      return;
    }
    this.notice.set(null);
    await this.run(() => this.api.post<SignInResponse>('/operator/auth/sign-in', { email: this.email.trim(), password: this.password }));
  }

  async verify(useRecovery = false): Promise<void> {
    await this.run(() => this.api.post<SignInResponse>('/operator/auth/mfa/verify', {
      ticket: this.ticket, code: useRecovery ? null : this.code.trim(), recoveryCode: useRecovery ? this.recovery.trim() : null,
    }));
  }

  async confirmEnrol(): Promise<void> {
    this.busy.set(true);
    this.errors.set({});
    try {
      const r = await this.api.post<{ recoveryCodes: string[]; signedIn: boolean }>('/operator/auth/mfa/enrol/confirm', {
        ticket: this.ticket, enrolmentId: this.enrol()!.enrolmentId, code: this.code.trim(),
      });
      this.codes.set(r.recoveryCodes);
      this.message.set(null);
      this.step.set('codes');
    } catch (e) {
      if (e instanceof ApiError && e.kind === 'validation') this.errors.set(e.fieldErrors());
      else this.message.set({ kind: 'error', text: (e as ApiError).problem?.detail ?? en.common.unavailableBody });
    } finally {
      this.busy.set(false);
    }
  }

  async finish(): Promise<void> {
    await this.session.load();
    const target = this.route.snapshot.queryParamMap.get('return');
    await this.router.navigateByUrl(target && target.startsWith('/operator') ? target : '/operator/tenants');
  }

  private async run(call: () => Promise<SignInResponse>): Promise<void> {
    this.busy.set(true);
    this.message.set(null);
    try {
      const r = await call();
      this.ticket = r.ticket ?? this.ticket;
      this.code = '';
      if (r.status === 'signed_in') await this.finish();
      else if (r.status === 'mfa_required') this.step.set('code');
      else if (r.status === 'mfa_enrolment_required') await this.startEnrol();
    } catch (e) {
      const err = e as ApiError;
      const body = (err.body ?? {}) as SignInResponse;
      if (err.status === 423) {
        const until = this.datePipe.transform(body.lockedUntil, 'yyyy-MM-dd HH:mm', 'UTC') ?? '';
        this.message.set({ kind: 'locked', title: en.signIn.locked, text: fmt(en.signIn.lockedBody, { time: `${until} UTC` }) });
      } else if (err.status === 401) {
        this.message.set({ kind: 'error', text: this.step() === 'credentials' ? en.signIn.failed : en.signIn.codeWrong });
      } else {
        this.message.set({ kind: 'error', text: err.kind === 'unavailable' ? en.common.unavailableBody : (err.problem?.detail ?? en.signIn.failed) });
      }
    } finally {
      this.busy.set(false);
    }
  }

  private async startEnrol(): Promise<void> {
    this.step.set('enrol');
    const r = await this.api.post<EnrolStart>('/operator/auth/mfa/enrol/start', { ticket: this.ticket });
    this.enrol.set(r);
    // server-generated SVG of the otpauth URI (QRCoder); no third-party script
    this.qr.set(this.sanitizer.bypassSecurityTrustHtml(r.qrSvg));
  }
}
