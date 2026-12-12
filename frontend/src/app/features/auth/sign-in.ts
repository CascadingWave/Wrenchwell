import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal, viewChild } from '@angular/core';
import { DatePipe, Location } from '@angular/common';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { lbl } from '../../core/strings/labels'; // R5b badge sign-in link
import { idn } from '../../core/strings/identity'; // R6c forgot password link
import { DomSanitizer, SafeHtml } from '@angular/platform-browser';
import { Api, ApiError } from '../../core/api';
import { cleanAddress, currentHash, primeXsrf, takeLinkToken } from '../../core/link-token'; // C-16
import { assertionJson, requestOptions, webAuthnAvailable } from '../../core/webauthn'; // C-02
import { Session } from '../../core/session';
import { en, fmt } from '../../core/i18n';
import { wiz } from '../../core/strings/wizard';
import { cfg } from '../../core/strings/config';
import { SSO_REDIRECT, SsoStatus } from '../config/common';
import { setup } from '../../core/strings/setup';
import { AppDialog } from '../../shell/app-dialog';
import { WizardFrame } from '../../shell/wizard/wizard-frame';
import { StatusTracker, TrackerStep } from '../../shell/wizard/status-tracker';
import { WizardStep } from '../../shell/wizard/step-indicator';

/** R4b F62: the sign-in checkbox (this page is lazily loaded, so the words stay out of the initial bundle). */
const SHARED_DEVICE = { label: 'This is a shared device', hint: 'Tick on a phone or tablet that several people use. Every signature then asks for your password or PIN.' };

type Step = 'credentials' | 'code' | 'recovery' | 'enrol' | 'codes' | 'expired' | 'setup1' | 'shownOnce';

/** sessionStorage marker (no secret): set when the recovery codes were shown, cleared by "I have saved them" (Orchestrator ruling 4). */
export const CODES_SHOWN_KEY = 'ww.setup.codesShown';

/** The first-time setup steps (Standard 10.9): step n current, the earlier ones Done; the current one needs attention after a failed Next. */
export function setupSteps(current: 1 | 2 | 3, attention = false): WizardStep[] {
  return [setup.step1, setup.step2, setup.step3].map((label, i) => ({
    label, state: i + 1 < current ? 'done' : i + 1 === current ? (attention ? 'attention' : 'current') : 'upcoming',
  }));
}

/**
 * State handed over with a navigation: the router's current navigation while it runs, else the history entry (a lazily
 * loaded page is created after the navigation finished).
 */
function navState<T>(router: Router): T | undefined {
  return (router.currentNavigation()?.extras.state ?? (typeof history !== 'undefined' ? history.state : undefined)) as T | undefined;
}

/** F24: the enrolment ticket handed over by the invitation page, read once and removed from the history entry. */
function takeHandedTicket(router: Router): string | null {
  const t = navState<{ enrolTicket?: string }>(router)?.enrolTicket ?? null;
  if (t && typeof history !== 'undefined' && (history.state as { enrolTicket?: string } | null)?.enrolTicket) {
    history.replaceState({ ...(history.state as object), enrolTicket: undefined }, '');
  }
  return t;
}

function storage(): Storage | null {
  try {
    return typeof sessionStorage === 'undefined' ? null : sessionStorage;
  } catch {
    return null;
  }
}

interface SignInResponse {
  status: 'signed_in' | 'mfa_required' | 'mfa_enrolment_required' | 'failed' | 'locked' | 'org_inactive' | 'password_expired';
  ticket?: string | null;
  needsCode?: boolean;
  /** Run 15 R2 (C3, F1603): why the password must change (must_change after an administrator's recall; absent or aged for password aging). */
  reason?: string | null;
  mustChange?: boolean;
  lockedUntil?: string;
  detail?: string;
  /** C-02: the person's second-factor methods (only after a correct password). */
  methods?: string[];
}

interface EnrolStart {
  enrolmentId: string;
  manualKey: string;
  otpAuthUri: string;
  qrSvg: string;
}

/**
 * scr-idn-signin (tenant route) with the code, recovery-code and first-time enrolment steps (scr-idn-mfa-enrol).
 * The organization comes from the route (?org=code) or the installation default. One generic failure message.
 */
@Component({
  selector: 'ww-sign-in',
  imports: [FormsModule, RouterLink, WizardFrame, StatusTracker],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <h1>{{ setupStep() ? s.mfa.title : s.signIn.title }}</h1>
    @if (orgName()) { <p class="ww-muted">{{ s.signIn.org }}: <b>{{ orgName() }}</b></p> }
    <!-- R5b badge sign-in link start -->
    <p class="ww-hint"><a routerLink="/badge" queryParamsHandling="preserve">{{ badgeLink }}</a></p>
    <!-- R5b badge sign-in link end -->
    @if (timedOut()) { <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><p>{{ s.session.timedOut }}</p></div> }
    @if (accepted() && step() === 'enrol') { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ su.accepted }}</p></div> }
    @if (changed() && step() === 'credentials') { <div class="ww-banner ww-banner--success" role="status" data-testid="aging-changed"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ ag.done }}</p></div> }
    @if (message(); as m) {
      <div class="ww-banner" [class.ww-banner--error]="m.kind === 'error'" [class.ww-banner--hold]="m.kind === 'locked'" role="alert">
        <span class="ww-banner-ico" aria-hidden="true">{{ m.kind === 'locked' ? '&#128274;' : '&#10006;' }}</span>
        <div>@if (m.title) { <h2>{{ m.title }}</h2> }<p>{{ m.text }}</p></div>
      </div>
    }
    @if (ssoProblem() === 'unavailable') {
      <div class="ww-banner ww-banner--unavailable" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span>
        <div><h2>{{ sso.downTitle }}</h2><p>{{ ssoDownBody() }}</p><div class="ww-actions"><button type="button" class="ww-btn" (click)="focusEmail()">{{ sso.withEmail }}</button></div></div></div>
    } @else if (ssoProblem() === 'refused' || ssoProblem() === 'failed') {
      <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ ssoProblem() === 'refused' ? sso.refused : sso.failed }}</p></div>
    } @else if (ssoProblem() === 'throttled') {
      <div class="ww-banner ww-banner--hold" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span><p>{{ ssoThrottled }}</p></div>
    }

    <!-- review M3: step 3 has no wizard frame (a read-only tracker), so its step is announced here -->
    <p class="ww-sr su-live" aria-live="polite">{{ stepNote() }}</p>

    @switch (step()) {
      @case ('credentials') {
        @if (resumeNotice()) {
          <ww-status-tracker [steps]="resumeSteps" [caption]="su.steps" />
          <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><p>{{ su.resumeSignIn }}</p></div>
        }
        @if (ssoRedirecting()) {
          <div class="ww-card"><h2>{{ sso.redirectTitle }}</h2>
            <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ sso.redirecting }}</div></div>
            <p>{{ ssoOnly() }}</p></div>
        } @else {
        @if (ssoStatus()?.enabled && !ssoStatus()?.allowLocalSignin) { <p class="ww-hint">{{ sso.breakGlass }}</p> }
        <form data-ww-form="sign-in-sign-in" class="ww-form" (ngSubmit)="signIn()" novalidate>
          <div class="ww-field" [class.is-invalid]="errors()['email']">
            <label for="email">{{ s.signIn.email }} <span class="ww-req">{{ s.common.required }}</span></label>
            <input id="email" name="email" class="ww-input" type="email" autocomplete="username" [(ngModel)]="email" [attr.aria-invalid]="!!errors()['email']" />
            @if (errors()['email']) { <span class="ww-error">{{ errors()['email'] }}</span> }
          </div>
          <div class="ww-field" [class.is-invalid]="errors()['password']">
            <label for="password">{{ s.signIn.password }} <span class="ww-req">{{ s.common.required }}</span></label>
            <input id="password" name="password" class="ww-input" type="password" autocomplete="current-password" [(ngModel)]="password" [attr.aria-invalid]="!!errors()['password']" />
            @if (errors()['password']) { <span class="ww-error">{{ errors()['password'] }}</span> }
          </div>
          <!-- Run 3 R4b F62 shared device start -->
          <div class="ww-check"><input id="shared-device" name="shared-device" type="checkbox" [(ngModel)]="sharedDevice" aria-describedby="shared-device-h" />
            <label for="shared-device">{{ shared.label }}</label></div>
          <span class="ww-hint" id="shared-device-h">{{ shared.hint }}</span>
          <!-- Run 3 R4b F62 shared device end -->
          <div class="ww-formfoot">
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? s.common.loading : s.signIn.submit }}</button>
            @if (ssoStatus()?.enabled) { <button type="button" class="ww-btn" [disabled]="busy()" (click)="startSso()">{{ sso.button }}</button> }
            <!-- R6c forgot password start -->
            <a routerLink="/password-reset" [queryParams]="{ org: route.snapshot.queryParamMap.get('org') }">{{ forgotLink }}</a>
            <!-- R6c forgot password end -->
          </div>
        </form>
        }
      }
      @case ('code') {
        <form data-ww-form="sign-in-verify" class="ww-form" (ngSubmit)="verify()" novalidate>
          <h2>{{ s.signIn.codeTitle }}</h2>
          <div class="ww-field">
            <label for="code">{{ s.signIn.code }} <span class="ww-req">{{ s.common.required }}</span></label>
            <input id="code" name="code" class="ww-input" inputmode="numeric" autocomplete="one-time-code" maxlength="6" [(ngModel)]="code" />
            <span class="ww-hint">{{ s.signIn.codeHint }}</span>
          </div>
          <div class="ww-formfoot">
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.signIn.submit }}</button>
            <button type="button" class="ww-btn ww-btn--text" (click)="step.set('recovery')">{{ s.signIn.useRecovery }}</button>
          </div>
          @if (methods().includes('passkey')) {
            @if (passkeyReady()) {
              <div class="ww-actions"><button type="button" class="ww-btn" [disabled]="busy()" (click)="usePasskey()">{{ s.signIn.usePasskey }}</button></div>
            } @else { <p class="ww-muted">{{ s.signIn.passkeyNoBrowser }}</p> }
          }
        </form>
      }
      @case ('recovery') {
        <form data-ww-form="sign-in-verify-recovery" class="ww-form" (ngSubmit)="verify(true)" novalidate>
          <h2>{{ s.signIn.recoveryTitle }}</h2>
          <div class="ww-field">
            <label for="recovery">{{ s.signIn.recovery }} <span class="ww-req">{{ s.common.required }}</span></label>
            <input id="recovery" name="recovery" class="ww-input" autocomplete="off" [(ngModel)]="recovery" />
            <span class="ww-hint">{{ s.signIn.recoveryHint }}</span>
          </div>
          <div class="ww-formfoot">
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.signIn.submit }}</button>
            <button type="button" class="ww-btn ww-btn--text" (click)="step.set('code')">{{ s.signIn.backToCode }}</button>
          </div>
        </form>
      }
      @case ('setup1') {
        <!-- UX1 Round B: step 1 seen again from step 2 (read only: the account is active and the invitation link works once) -->
        <ww-wizard-frame [steps]="steps1" [stepsLabel]="su.steps" [current]="1" (next)="toStep2()" (cancelled)="cancelEnrol()">
          <h2 id="wz-step-h" class="wz-steph" tabindex="-1">{{ su.step1Title }}</h2>
          <dl class="ww-kv"><dt>{{ su.email }}</dt><dd>{{ email || '-' }}</dd><dt>{{ su.password }}</dt><dd>{{ su.passwordSet }}</dd></dl>
          <p class="ww-hint">{{ su.readOnly }}</p>
        </ww-wizard-frame>
      }
      @case ('enrol') {
        <!-- UX1 Round B: step 2 of the first-time setup on the wizard frame; Cancel is Sign out (ends the pending enrolment) -->
        <ww-wizard-frame [steps]="steps2()" [stepsLabel]="su.steps" [current]="2" [primaryLabel]="s.mfa.verify" [dirty]="code.length > 0" [recordName]="su.record"
          [errors]="stepErrors()" [busy]="busy() || !enrol()" (next)="confirmEnrol()" (back)="toStep1()" (stepSelect)="toStep1()" (cancelled)="cancelEnrol()">
          <h2 id="wz-step-h" class="wz-steph" tabindex="-1">{{ su.step2Title }}</h2>
          <p>{{ s.mfa.intro }}</p>
          @if (enrol(); as e) {
            <div class="ww-card">
              <div class="ww-qrbox" [innerHTML]="qr()" role="img" aria-label="Setup QR code"></div>
              <p>{{ s.mfa.manualKey }}: <code data-testid="manual-key">{{ e.manualKey }}</code></p>
            </div>
            <form data-ww-form="sign-in-confirm-enrol" class="ww-form" (ngSubmit)="confirmEnrol()" novalidate>
              <div class="ww-field" [class.is-invalid]="errors()['code']">
                <label for="enrol-code">{{ s.mfa.code }} <span class="ww-req">{{ s.common.required }}</span></label>
                <input id="enrol-code" name="code" class="ww-input" inputmode="numeric" autocomplete="one-time-code" maxlength="6" [(ngModel)]="code"
                  [attr.aria-invalid]="errors()['code'] ? 'true' : null" [attr.aria-describedby]="errors()['code'] ? 'enrol-code-e enrol-code-h' : 'enrol-code-h'" />
                <span class="ww-hint" id="enrol-code-h">{{ s.mfa.codeHint }}</span>
                @if (errors()['code']) { <span class="ww-error" id="enrol-code-e">{{ errors()['code'] }}</span> }
              </div>
            </form>
          } @else {
            <div class="ww-loading" role="status"><span>{{ s.common.loading }}</span></div>
          }
        </ww-wizard-frame>
      }
      <!-- R6d PLT-12 AC4 password aging start -->
      @case ('expired') {
        <form data-ww-form="sign-in-change-expired" class="ww-form" (ngSubmit)="changeExpired()" novalidate>
          <h2>{{ mustChange() ? ag.mustChangeTitle : ag.title }}</h2>
          <p>{{ mustChange() ? ag.mustChangeBody : ag.body }}</p>
          <div class="ww-field" [class.is-invalid]="errors()['password']">
            <label for="np">{{ ag.newPassword }} <span class="ww-req">{{ s.common.required }}</span></label>
            <input id="np" name="np" class="ww-input" type="password" autocomplete="new-password" [(ngModel)]="newPassword" [attr.aria-invalid]="!!errors()['password']" [attr.aria-describedby]="errors()['password'] ? 'np-err' : null" />
            @if (errors()['password']) { <span class="ww-error" id="np-err">{{ errors()['password'] }}</span> }
          </div>
          <div class="ww-field" [class.is-invalid]="errors()['confirm']">
            <label for="np2">{{ ag.confirm }} <span class="ww-req">{{ s.common.required }}</span></label>
            <input id="np2" name="np2" class="ww-input" type="password" autocomplete="new-password" [(ngModel)]="confirmPassword" [attr.aria-invalid]="!!errors()['confirm']" [attr.aria-describedby]="errors()['confirm'] ? 'np2-err' : null" />
            @if (errors()['confirm']) { <span class="ww-error" id="np2-err">{{ errors()['confirm'] }}</span> }
          </div>
          @if (needsCode()) {
            <div class="ww-field" [class.is-invalid]="errors()['code']">
              <label for="agc">{{ ag.code }} <span class="ww-req">{{ s.common.required }}</span></label>
              <input id="agc" name="agc" class="ww-input" inputmode="numeric" autocomplete="one-time-code" maxlength="6" [(ngModel)]="code" [attr.aria-invalid]="!!errors()['code']" [attr.aria-describedby]="errors()['code'] ? 'agc-err' : 'agc-hint'" />
              <span class="ww-hint" id="agc-hint">{{ ag.codeHint }}</span>
              @if (errors()['code']) { <span class="ww-error" id="agc-err">{{ errors()['code'] }}</span> }
            </div>
          }
          <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? s.common.loading : ag.submit }}</button></div>
        </form>
      }
      <!-- R6d PLT-12 AC4 password aging end -->
      @case ('codes') {
        <!-- UX1 Round B: step 3 is the confirmation (10.6 exception); no Back once the factor is verified (10.9), so a read-only tracker -->
        <div class="wz-frame">
          <ww-status-tracker [steps]="steps3" [caption]="su.steps" />
          <h2 id="wz-step-h" class="wz-steph" tabindex="-1">{{ su.step3Title }}</h2>
          <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ s.mfa.verified }}</p></div>
          <h3>{{ s.mfa.codesTitle }}</h3>
          <ul class="ww-codes" data-testid="recovery-codes">@for (c of codes(); track c) { <li>{{ c }}</li> }</ul>
          <p class="ww-hint">{{ s.mfa.codesHint }}</p>
          <div class="wz-bar">
            <button type="button" class="ww-btn" (click)="signOutFromSetup(true)">{{ su.signOut }}</button>
            <div class="wz-bar-end">
              <button type="button" class="ww-btn" (click)="download()">{{ s.mfa.download }}</button>
              <button type="button" class="ww-btn ww-btn--primary" (click)="finish()">{{ s.mfa.saved }}</button>
            </div>
          </div>
        </div>
      }
      @case ('shownOnce') {
        <!-- a refresh at step 3: the codes are never shown twice; new ones come from My account (Orchestrator ruling 4) -->
        <div class="wz-frame">
          <ww-status-tracker [steps]="steps3" [caption]="su.steps" />
          <h2 id="wz-step-h" class="wz-steph" tabindex="-1">{{ su.step3Title }}</h2>
          <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
            <div><p>{{ su.shownOnce }}</p><p><a routerLink="/account">{{ su.myAccount }}</a></p></div></div>
          <div class="wz-bar">
            <button type="button" class="ww-btn" (click)="signOutFromSetup(false)">{{ su.signOut }}</button>
            <div class="wz-bar-end"><button type="button" class="ww-btn ww-btn--primary" (click)="finish()">{{ s.mfa.saved }}</button></div>
          </div>
        </div>
      }
    }
  `,
})
export class SignInPage implements OnInit {
  readonly s = en;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly router = inject(Router);
  readonly route = inject(ActivatedRoute); // R6c: read by the forgot-password link
  private readonly sanitizer = inject(DomSanitizer);
  private readonly datePipe = new DatePipe('en-US');
  private readonly redirect = inject(SSO_REDIRECT);
  private readonly appDialog = inject(AppDialog);
  readonly su = setup; // UX1 Round B
  private readonly frame = viewChild(WizardFrame);
  /** The polite step announcement for step 3 (review M3). */
  readonly stepNote = signal('');
  readonly steps1 = setupSteps(1);
  /** F24: the indicator shown above the sign-in form when a pending setup resumes (step 1 Done, step 2 Current). */
  readonly resumeSteps: TrackerStep[] = setupSteps(2).map((x) => ({ label: x.label, state: x.state === 'attention' ? 'current' : x.state }));
  readonly steps3: TrackerStep[] = setupSteps(3).map((x) => ({ label: x.label, state: x.state === 'done' ? 'done' : 'current' }));
  /** Set when the invitation page sent the person here after accepting (navigation state, never the URL). */
  readonly accepted = signal(!!navState<{ accepted?: boolean }>(inject(Router))?.accepted);
  readonly sso = cfg.signInSso;
  readonly badgeLink = lbl.badge.link; // R5b
  readonly forgotLink = idn.reset.forgot; // R6c
  readonly ssoThrottled = idn.ssoThrottled; // CO-C AC2 (R7b)
  readonly ssoStatus = signal<SsoStatus | null>(null);
  readonly ssoProblem = signal<string | null>(null);
  readonly ssoRedirecting = signal(false);
  readonly ssoOnly = () => fmt(cfg.signInSso.only, { provider: this.ssoStatus()?.providerName ?? cfg.signInSso.yourProvider });
  readonly ssoDownBody = () => fmt(cfg.signInSso.downBody, { provider: this.ssoStatus()?.providerName ?? cfg.signInSso.yourProvider });

  readonly step = signal<Step>('credentials');
  readonly busy = signal(false);
  readonly orgName = signal<string | null>(null);
  readonly timedOut = signal(false);
  readonly message = signal<{ kind: 'error' | 'locked'; title?: string; text: string } | null>(null);
  readonly errors = signal<Record<string, string>>({});
  readonly enrol = signal<EnrolStart | null>(null);
  readonly qr = signal<SafeHtml>('');
  readonly codes = signal<string[]>([]);
  /** The setup step shown (1-3), or 0 outside the first-time setup. */
  readonly setupStep = computed(() => (({ setup1: 1, enrol: 2, codes: 3, shownOnce: 3 }) as Record<string, number>)[this.step()] ?? 0);
  readonly steps2 = computed(() => setupSteps(2, Object.keys(this.errors()).length > 0));
  readonly stepErrors = computed(() => Object.entries(this.errors()).map(([k, v]) => (k === 'code' ? fmt(setup.fieldError, { field: en.mfa.code, message: v }) : v)));
  // R6d PLT-12 AC4 password aging
  readonly ag = idn.aging;
  readonly needsCode = signal(false);
  /** Run 15 R2 (C3): the change step was asked by an administrator's recall, not by password aging. */
  readonly mustChange = signal(false);
  readonly changed = signal(false);
  newPassword = '';
  confirmPassword = '';

  email = '';
  password = '';
  /** R4b F62: "This is a shared device" (the session signs every signature with a fresh credential or PIN). */
  sharedDevice = false;
  readonly shared = SHARED_DEVICE;
  code = '';
  recovery = '';
  private org: string | null = null;
  private ticket: string | null = null;
  /** C-02: second-step methods from the password answer; the passkey button needs "passkey" and a WebAuthn browser. */
  readonly methods = signal<string[]>([]);
  readonly passkeyReady = signal(webAuthnAvailable());
  /** F24: a setup is pending in this browser but the page has no ticket: sign in again to continue at step 2. */
  readonly resumeNotice = signal(false);
  /** F24: the ticket handed over by the invitation page in navigation state (a reload starts a new navigation without it). */
  private handedTicket: string | null = takeHandedTicket(inject(Router));

  async ngOnInit(): Promise<void> {
    const q = this.route.snapshot.queryParamMap;
    this.org = q.get('org');
    this.timedOut.set(q.get('reason') === 'timeout');
    this.ssoProblem.set(q.get('sso'));
    void this.loadSso();
    try {
      const r = await this.api.get<{ name: string | null }>('/auth/organization', { org: this.org });
      this.orgName.set(r.name);
      if (!r.name) this.message.set({ kind: 'error', text: en.signIn.noOrg });
    } catch {
      this.message.set({ kind: 'error', text: en.common.unavailableBody });
    }
    await this.resumeSetup(q.get('setup'));
  }

  /**
   * UX1 Round B (Standard 10.7, 10.9; contract B): a refresh inside the first-time setup keeps the step. Step 3 (codes
   * shown, marker set, a session exists): the codes are not shown again. Step 2 (?setup=2): the enrolment ticket cookie
   * is still pending, so enrolment starts again from the cookie (no ticket in the body). Plain /sign-in always shows the
   * credentials form.
   */
  private async resumeSetup(marker: string | null): Promise<void> {
    if (storage()?.getItem(CODES_SHOWN_KEY)) {
      const me = await this.session.load().catch(() => null);
      if (me) {
        this.step.set('shownOnce');
        this.markUrl('3');
        return;
      }
      storage()?.removeItem(CODES_SHOWN_KEY);
    }
    if (marker !== '2') {
      if (marker) this.markUrl(null);
      return;
    }
    // UX1 F24 (CSE-UX1-01): the ticket comes only from the page that just signed in with the password (navigation state,
    // read once and removed from history); after a refresh, or for anyone else at this browser, a pending setup asks for
    // the password again and then continues at step 2
    const handed = this.handedTicket;
    this.handedTicket = null;
    if (handed) {
      this.ticket = handed;
      await this.startEnrol();
      return;
    }
    try {
      const p = await this.api.get<{ pending: boolean }>('/auth/mfa/enrol/pending');
      if (!p.pending) {
        this.markUrl(null);
        return;
      }
      this.resumeNotice.set(true);
      this.step.set('credentials');
    } catch {
      this.step.set('credentials');
      this.markUrl(null);
    }
  }

  /** Keeps the setup step in the URL (?setup=2|3) so a refresh returns to it; the place itself is the server's (10.7). */
  private markUrl(step: '2' | '3' | null): void {
    if ((this.route.snapshot.queryParamMap.get('setup') ?? null) === step) return;
    void this.router.navigate([], { relativeTo: this.route, queryParams: { setup: step }, queryParamsHandling: 'merge', replaceUrl: true });
  }

  /** Review M3: step 3 renders no wizard frame; announce "Step 3 of 3: Save recovery codes" and focus its heading (10.2). */
  private arriveCodes(): void {
    const step = this.steps3.length;
    this.stepNote.set(fmt(wiz.stepOf, { n: step, total: step, label: this.steps3[step - 1].label }));
    setTimeout(() => document.getElementById('wz-step-h')?.focus());
  }

  toStep1(): void {
    this.step.set('setup1');
    setTimeout(() => this.frame()?.arrive()); // A3: announce the step and focus its heading
  }

  toStep2(): void {
    this.step.set('enrol');
    setTimeout(() => this.frame()?.arrive()); // A3: announce the step and focus its heading
  }

  /** Cancel at step 1 or 2 = Sign out: the pending enrolment ends (cookie cleared) and sign-in starts again. */
  async cancelEnrol(): Promise<void> {
    try {
      await this.api.post('/auth/mfa/enrol/cancel');
    } catch {
      // nothing to end; the credentials form shows either way
    }
    this.ticket = null;
    this.enrol.set(null);
    this.code = '';
    this.password = '';
    this.errors.set({});
    this.accepted.set(false);
    this.step.set('credentials');
    this.markUrl(null);
    setTimeout(() => document.getElementById('email')?.focus());
  }

  /** Cancel at step 3 = Sign out (a session exists). While the codes are on screen it asks first: they are shown once. */
  async signOutFromSetup(ask: boolean): Promise<void> {
    if (ask && (await this.appDialog.confirmLeave(setup.recordCodes)) !== 'discard') return;
    storage()?.removeItem(CODES_SHOWN_KEY);
    this.codes.set([]);
    this.step.set('credentials');
    await this.session.signOut();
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
    // R4b F62: the flag is sent only when ticked, so a personal-device sign-in keeps the unchanged body
    const body = { organization: this.org, email: this.email.trim(), password: this.password, ...(this.sharedDevice ? { sharedDevice: true } : {}) };
    // Run 15 G4 (RG-7, F1732): on a cold server the page's first GETs may not have answered yet, so the XSRF cookie the POST
    // must echo (D20) can be missing; make sure it exists first (one GET only when it is absent, as C-16)
    await this.run(async () => {
      await primeXsrf(this.api);
      return this.api.post<SignInResponse>('/auth/sign-in', body);
    });
  }

  async verify(useRecovery = false): Promise<void> {
    await this.run(() => this.api.post<SignInResponse>('/auth/mfa/verify', {
      ticket: this.ticket, code: useRecovery ? null : this.code.trim(), recoveryCode: useRecovery ? this.recovery.trim() : null,
    }));
  }

  async confirmEnrol(): Promise<void> {
    if (!this.enrol() || this.busy()) return;
    this.busy.set(true);
    this.errors.set({});
    try {
      const body: Record<string, string> = { enrolmentId: this.enrol()!.enrolmentId, code: this.code.trim() };
      if (this.ticket) body['ticket'] = this.ticket; // F24: the ticket is always the page's own (never the cookie)
      const r = await this.api.post<{ recoveryCodes: string[]; signedIn: boolean }>('/auth/mfa/enrol/confirm', body);
      this.codes.set(r.recoveryCodes);
      this.message.set(null);
      this.ticket = null;
      storage()?.setItem(CODES_SHOWN_KEY, '1');
      this.step.set('codes');
      this.markUrl('3');
      this.arriveCodes();
    } catch (e) {
      if (e instanceof ApiError && e.kind === 'validation') this.errors.set(e.fieldErrors());
      else this.message.set({ kind: 'error', text: (e as ApiError).kind === 'rate-limited' ? fmt(en.common.rateLimited, { seconds: (e as ApiError).retryAfterSeconds }) : (e as ApiError).problem?.detail ?? en.common.unavailableBody });
    } finally {
      this.busy.set(false);
    }
  }

  /** GET /auth/sso/status: the company-account button shows only when SSO is enabled; a failed call hides it. */
  private async loadSso(): Promise<void> {
    try {
      this.ssoStatus.set(await this.api.get<SsoStatus>('/auth/sso/status', { org: this.org }));
    } catch {
      this.ssoStatus.set(null);
    }
  }

  async startSso(): Promise<void> {
    this.ssoRedirecting.set(true);
    this.ssoProblem.set(null);
    try {
      const r = await this.api.post<{ redirectUrl: string }>('/auth/sso/start', { organization: this.org, returnUrl: this.route.snapshot.queryParamMap.get('return') ?? '/' });
      this.redirect(r.redirectUrl);
    } catch {
      this.ssoRedirecting.set(false);
      this.ssoProblem.set('failed');
    }
  }

  focusEmail(): void {
    document.getElementById('email')?.focus();
  }

  download(): void {
    const blob = new Blob([this.codes().join('\r\n') + '\r\n'], { type: 'text/plain' });
    const a = document.createElement('a');
    a.href = URL.createObjectURL(blob);
    a.download = 'wrenchwell-recovery-codes.txt';
    a.click();
    URL.revokeObjectURL(a.href);
  }

  /** R6d PLT-12 AC4: set a new password for an expired one; no session is issued, the person signs in again with it. */
  async changeExpired(): Promise<void> {
    const errs: Record<string, string> = {};
    if (!this.newPassword) errs['password'] = this.ag.required;
    else if (this.newPassword !== this.confirmPassword) errs['confirm'] = this.ag.mismatch;
    if (this.needsCode() && !this.code.trim()) errs['code'] = this.ag.codeRequired;
    this.errors.set(errs);
    if (Object.keys(errs).length) {
      this.message.set({ kind: 'error', text: fmt(en.common.fixProblems, { count: Object.keys(errs).length }) });
      return;
    }

    this.busy.set(true);
    this.message.set(null);
    try {
      await this.api.post('/auth/password-expired', { ticket: this.ticket, newPassword: this.newPassword, code: this.needsCode() ? this.code.trim() : null });
      this.password = '';
      this.newPassword = '';
      this.confirmPassword = '';
      this.code = '';
      this.ticket = null;
      this.changed.set(true);
      this.step.set('credentials');
      setTimeout(() => document.getElementById('password')?.focus());
    } catch (e) {
      const err = e as ApiError;
      if (err.kind === 'validation') {
        this.errors.set(err.fieldErrors());
        this.message.set({ kind: 'error', text: fmt(en.common.fixProblems, { count: Object.keys(err.fieldErrors()).length }) });
      } else if (err.status === 401) {
        this.step.set('credentials');
        this.message.set({ kind: 'error', text: this.ag.expired });
      } else {
        this.message.set({ kind: 'error', text: err.kind === 'rate-limited' ? fmt(en.common.rateLimited, { seconds: err.retryAfterSeconds }) : err.kind === 'unavailable' ? en.common.unavailableBody : (err.problem?.detail ?? en.signIn.failed) });
      }
    } finally {
      this.busy.set(false);
    }
  }

  async finish(): Promise<void> {
    storage()?.removeItem(CODES_SHOWN_KEY);
    await this.session.load();
    await this.router.navigateByUrl(this.route.snapshot.queryParamMap.get('return') ?? '/');
  }

  private async run(call: () => Promise<SignInResponse>): Promise<void> {
    this.busy.set(true);
    this.message.set(null);
    try {
      const r = await call();
      this.ticket = r.ticket ?? this.ticket;
      if (r.methods) this.methods.set(r.methods);
      this.code = '';
      if (r.status === 'signed_in') await this.finish();
      else if (r.status === 'mfa_required') this.step.set('code');
      else if (r.status === 'mfa_enrolment_required') await this.startEnrol();
      else if (r.status === 'password_expired') {
        this.needsCode.set(!!r.needsCode);
        this.mustChange.set(r.mustChange === true || r.reason === 'must_change' || r.reason === 'credential_recall');
        this.errors.set({});
        this.step.set('expired');
        setTimeout(() => document.getElementById('np')?.focus());
      }
    } catch (e) {
      const err = e as ApiError;
      const body = (err.body ?? {}) as SignInResponse;
      if (err.status === 423) {
        const until = this.datePipe.transform(body.lockedUntil, 'yyyy-MM-dd HH:mm') ?? '';
        this.message.set({ kind: 'locked', title: en.signIn.locked, text: fmt(en.signIn.lockedBody, { time: until }) });
      } else if (err.status === 401) {
        this.message.set({ kind: 'error', text: this.step() === 'credentials' ? en.signIn.failed : en.signIn.codeWrong });
      } else if (body.status === 'org_inactive') {
        this.message.set({ kind: 'error', text: en.signIn.orgInactive });
      } else {
        this.message.set({ kind: 'error', text: err.kind === 'rate-limited' ? fmt(en.common.rateLimited, { seconds: err.retryAfterSeconds }) : err.kind === 'unavailable' ? en.common.unavailableBody : (err.problem?.detail ?? en.signIn.failed) });
      }
    } finally {
      this.busy.set(false);
    }
  }

  /** C-02: the second step by passkey: options for this ticket, the browser prompt, then verify (never passwordless). */
  async usePasskey(): Promise<void> {
    if (this.busy() || !this.ticket) return;
    this.busy.set(true);
    this.message.set(null);
    try {
      const o = await this.api.post<{ options: Record<string, unknown>; challengeToken: string }>('/auth/mfa/passkey/options', { ticket: this.ticket });
      let credential: PublicKeyCredential | null;
      try {
        credential = (await navigator.credentials.get({ publicKey: requestOptions(o.options) })) as PublicKeyCredential | null;
      } catch {
        credential = null;
      }
      if (!credential) {
        this.message.set({ kind: 'error', text: en.signIn.passkeyCancelled });
        return;
      }
      const r = await this.api.post<SignInResponse>('/auth/mfa/passkey/verify', { ticket: this.ticket, challengeToken: o.challengeToken, assertion: assertionJson(credential) });
      if (r.status === 'signed_in') await this.finish();
    } catch (e) {
      const err = e as ApiError;
      const body = (err.body ?? {}) as SignInResponse & { code?: string };
      if (err.status === 423) {
        const until = this.datePipe.transform(body.lockedUntil, 'yyyy-MM-dd HH:mm') ?? '';
        this.message.set({ kind: 'locked', title: en.signIn.locked, text: fmt(en.signIn.lockedBody, { time: until }) });
      } else if (body.code === 'passkey_clone_suspected') {
        this.message.set({ kind: 'error', text: body.detail ?? en.signIn.failed });
        this.methods.set(this.methods().filter((m) => m !== 'passkey'));
      } else if (err.kind === 'rate-limited') {
        this.message.set({ kind: 'error', text: fmt(en.common.rateLimited, { seconds: err.retryAfterSeconds }) });
      } else {
        this.message.set({ kind: 'error', text: err.kind === 'unavailable' ? en.common.unavailableBody : en.signIn.failed });
      }
    } finally {
      this.busy.set(false);
    }
  }

  /** Step 2: with the ticket from the sign-in answer, or (after a refresh) from the enrolment cookie: no ticket in the body. */
  private async startEnrol(): Promise<void> {
    this.step.set('enrol');
    this.enrol.set(null);
    this.markUrl('2');
    this.resumeNotice.set(false);
    const e = await this.api.post<EnrolStart>('/auth/mfa/enrol/start', this.ticket ? { ticket: this.ticket } : {});
    this.enrol.set(e);
    // server-generated SVG of the otpauth URI (QRCoder); no third-party script
    this.qr.set(this.sanitizer.bypassSecurityTrustHtml(e.qrSvg));
  }
}


interface InvitationView {
  organizationCode: string;
  organizationName: string;
  email: string;
  fullName: string;
  passwordMinLength: number;
}

/**
 * scr-idn-invitation-accept as step 1 of the first-time setup (UX1 Round B; Standard 10.9: 1 Set name and password,
 * 2 Enrol MFA, 3 Save recovery codes; mockup scr-wiz-first-time-setup). Next checks this step only (errors at the field
 * and in the frame's summary), accepts the invitation, then signs in with the new password so the enrolment ticket cookie
 * is set, and sends the person to sign-in (as in Run 1) where step 2 opens from that cookie. Cancel leaves for sign-in.
 */
@Component({
  selector: 'ww-invitation',
  imports: [FormsModule, WizardFrame],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <h1>{{ su.title }}</h1>
    @if (state() === 'loading') { <div class="ww-loading" role="status">{{ s.common.loading }}</div> }
    @if (state() === 'invalid') { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ s.invitation.invalid }}</p></div> }
    @if (state() === 'reopen') { <div class="ww-banner ww-banner--info" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#8505;</span><p>{{ s.invitation.reopen }}</p></div> }
    @if (state() === 'done') {
      <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ s.invitation.done }}</p></div>
      <a class="ww-btn ww-btn--primary" [href]="signInLink()">{{ s.signIn.submit }}</a>
    }
    @if (state() === 'form' && view(); as v) {
      <p>{{ intro() }}</p>
      <ww-wizard-frame [steps]="steps()" [stepsLabel]="su.steps" [current]="1" [dirty]="dirty()" [recordName]="su.record" [errors]="summary()" [busy]="busy()"
        (next)="accept()" (cancelled)="leave()">
        <h2 id="wz-step-h" class="wz-steph" tabindex="-1">{{ su.step1Title }}</h2>
        <form data-ww-form="sign-in-accept" class="ww-form" (ngSubmit)="accept()" novalidate>
          <div class="ww-field" [class.is-invalid]="!!errors()['fullName']">
            <label for="fn">{{ su.fullName }} <span class="ww-req">{{ s.common.required }}</span></label>
            <input id="fn" name="fn" class="ww-input" type="text" autocomplete="name" [(ngModel)]="fullName" (ngModelChange)="touched.set(true)"
              [attr.aria-invalid]="errors()['fullName'] ? 'true' : null" [attr.aria-describedby]="errors()['fullName'] ? 'fn-e' : null" />
            @if (errors()['fullName']) { <span class="ww-error" id="fn-e">{{ errors()['fullName'] }}</span> }
          </div>
          <div class="ww-field" [class.is-invalid]="!!errors()['password']">
            <label for="pw">{{ s.invitation.password }} <span class="ww-req">{{ s.common.required }}</span></label>
            <input id="pw" name="pw" class="ww-input" type="password" autocomplete="new-password" [(ngModel)]="password" (ngModelChange)="touched.set(true)"
              [attr.aria-invalid]="errors()['password'] ? 'true' : null" [attr.aria-describedby]="errors()['password'] ? 'pw-e pw-h' : 'pw-h'" />
            <span class="ww-hint" id="pw-h">{{ policy() }}</span>
            @if (errors()['password']) { <span class="ww-error" id="pw-e">{{ errors()['password'] }}</span> }
          </div>
          <div class="ww-field" [class.is-invalid]="!!errors()['confirm']">
            <label for="pw2">{{ s.invitation.confirm }} <span class="ww-req">{{ s.common.required }}</span></label>
            <input id="pw2" name="pw2" class="ww-input" type="password" autocomplete="new-password" [(ngModel)]="confirm" (ngModelChange)="touched.set(true)"
              [attr.aria-invalid]="errors()['confirm'] ? 'true' : null" [attr.aria-describedby]="errors()['confirm'] ? 'pw2-e' : null" />
            @if (errors()['confirm']) { <span class="ww-error" id="pw2-e">{{ errors()['confirm'] }}</span> }
          </div>
        </form>
        @if (busy()) { <div class="ww-loading" role="status">{{ su.accepting }}</div> }
      </ww-wizard-frame>
    }
  `,
})
export class InvitationPage implements OnInit {
  readonly s = en;
  readonly su = setup;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly session = inject(Session);
  readonly state = signal<'loading' | 'invalid' | 'reopen' | 'form' | 'done'>('loading');
  readonly view = signal<InvitationView | null>(null);
  private readonly location = inject(Location);
  /** Field errors by field (fullName, password, confirm); the frame's summary lists them with the field's label. */
  readonly errors = signal<Record<string, string>>({});
  readonly busy = signal(false);
  readonly touched = signal(false);
  readonly steps = computed(() => setupSteps(1, Object.keys(this.errors()).length > 0));
  readonly dirty = computed(() => this.touched());
  readonly summary = computed(() => {
    const labels: Record<string, string> = { fullName: setup.fullName, password: en.invitation.password, confirm: en.invitation.confirm };
    return Object.entries(this.errors()).map(([k, v]) => (labels[k] ? fmt(setup.fieldError, { field: labels[k], message: v }) : v));
  });
  fullName = '';
  password = '';
  confirm = '';
  private token = '';

  intro = () => fmt(setup.intro, { org: this.view()?.organizationName, email: this.view()?.email });
  policy = () => fmt(en.invitation.policy, { min: this.view()?.passwordMinLength });
  signInLink = () => `/sign-in?org=${encodeURIComponent(this.view()?.organizationCode ?? '')}`;

  async ngOnInit(): Promise<void> {
    // C-16: the token comes from the fragment (or the old path form), stays in memory only, and the address bar is
    // cleaned before any request; it travels only in POST bodies
    const pathToken = this.route.snapshot.paramMap.get('token') ?? this.route.parent?.snapshot.paramMap.get('token') ?? null;
    this.token = takeLinkToken({ hash: currentHash(), pathToken }) ?? '';
    cleanAddress(this.location, '/invitation');
    if (!this.token) {
      this.state.set('reopen');
      return;
    }
    try {
      await primeXsrf(this.api);
      const v = await this.api.post<InvitationView>('/auth/invitations/peek', { token: this.token });
      this.view.set(v);
      this.fullName = v.fullName ?? '';
      this.state.set('form');
    } catch {
      this.state.set('invalid');
    }
  }

  /** Next: this step's checks, then accept, then sign in with the new password (sets the enrolment cookie) and go to step 2. */
  async accept(): Promise<void> {
    if (this.busy()) return;
    const errs: Record<string, string> = {};
    if (!this.fullName.trim()) errs['fullName'] = setup.nameRequired;
    if (!this.password) errs['password'] = setup.passwordRequired;
    else if (this.password !== this.confirm) errs['confirm'] = en.invitation.mismatch;
    this.errors.set(errs);
    if (Object.keys(errs).length) return;
    const v = this.view()!;
    this.busy.set(true);
    try {
      // fullName: sent for step 1 "Set name and password"; the Run 1 API (AcceptInvitationRequest) reads only the password
      await this.api.post('/auth/invitations/accept', { token: this.token, password: this.password, fullName: this.fullName.trim() });
    } catch (e) {
      const err = e as ApiError;
      this.busy.set(false);
      if (err.kind === 'validation') {
        const f = err.fieldErrors();
        const out: Record<string, string> = {};
        for (const [k, m] of Object.entries(f)) out[k.toLowerCase() === 'fullname' ? 'fullName' : k.toLowerCase().includes('password') ? 'password' : k] = m;
        this.errors.set(Object.keys(out).length ? out : { password: en.invitation.invalid });
      } else {
        this.state.set('invalid');
      }
      return;
    }
    this.touched.set(false);
    await this.continueToEnrolment(v.organizationCode, v.email);
  }

  /** After accepting: a password sign-in answers mfa_enrolment_required and sets the enrolment cookie; step 2 opens in sign-in. */
  private async continueToEnrolment(org: string, email: string): Promise<void> {
    try {
      const r = await this.api.post<{ status: string; ticket?: string }>('/auth/sign-in', { organization: org, email, password: this.password });
      this.password = '';
      this.confirm = '';
      if (r.status === 'mfa_enrolment_required') {
        // F24: the enrolment ticket is handed over in navigation state (read once by the sign-in page), never a cookie
        await this.router.navigate(['/sign-in'], { queryParams: { org, setup: '2' }, state: { accepted: true, enrolTicket: r.ticket } });
        return;
      }
      if (r.status === 'signed_in') {
        await this.session.load();
        await this.router.navigateByUrl('/');
        return;
      }
    } catch {
      // the password is set either way; the person signs in from the link below (Run 1 behaviour)
    } finally {
      this.busy.set(false);
    }
    this.password = '';
    this.confirm = '';
    this.state.set('done');
  }

  async leave(): Promise<void> {
    await this.router.navigateByUrl(this.signInLink());
  }
}
