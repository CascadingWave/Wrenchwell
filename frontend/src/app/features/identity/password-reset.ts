import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Location } from '@angular/common';
import { cleanAddress, currentHash, primeXsrf, takeLinkToken } from '../../core/link-token'; // C-16
import { Api, ApiError } from '../../core/api';
import { en, fmt } from '../../core/i18n';
import { idn } from '../../core/strings/identity';
import { when } from '../records/common';
import { focusSoon } from './models';

/**
 * scr-idn-password-reset, request state (PLT-21). The organization comes from ?org= like the sign-in page. The answer
 * is the same confirmation whatever the server knows about the address (no account enumeration).
 */
@Component({
  selector: 'ww-password-reset-request',
  imports: [FormsModule, RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/sign-in" [queryParams]="orgQuery()">{{ t.crumbSignIn }}</a></li><li aria-current="page">{{ t.title }}</li></ol></nav>
    <h1>{{ t.title }}</h1>
    <p class="ww-sub">{{ t.intro }}</p>
    @if (orgName()) { <p class="ww-muted">{{ t.org }}: <b>{{ orgName() }}</b></p> }
    @if (state() === 'sent') {
      <div class="ww-banner ww-banner--success" role="status" id="rs-sent" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span>
        <div><h2>{{ t.sentTitle }}</h2><p>{{ t.sentBody }}</p></div></div>
      <a class="ww-btn" routerLink="/sign-in" [queryParams]="orgQuery()">{{ t.back }}</a>
    } @else {
      @if (state() === 'locked') {
        <div class="ww-banner ww-banner--locked" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><div><h2>{{ t.lockedTitle }}</h2><p>{{ t.lockedBody }}</p></div></div>
      } @else if (state() === 'unavailable') {
        <div class="ww-banner ww-banner--unavailable" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span><div><h2>{{ t.unavailableTitle }}</h2><p>{{ s.common.unavailableBody }}</p></div></div>
      }
      @if (!org) { <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span><p>{{ t.noOrg }}</p></div> }
      <div class="ww-card">
        <h2>{{ t.requestTitle }}</h2>
        <form data-ww-form="password-reset-request" class="ww-form" (ngSubmit)="request()" novalidate>
          <div class="ww-field" [class.is-invalid]="err()['email']">
            <label for="rs-email">{{ t.email }} <span class="ww-req">{{ s.common.required }}</span></label>
            <input id="rs-email" name="email" class="ww-input" type="email" autocomplete="username" [(ngModel)]="email"
              [attr.aria-invalid]="!!err()['email']" [attr.aria-describedby]="err()['email'] ? 'rs-email-e' : null" />
            @if (err()['email']) { <span class="ww-error" id="rs-email-e" role="alert">{{ err()['email'] }}</span> }
          </div>
          <div class="ww-formfoot">
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? t.requesting : t.request }}</button>
            <a class="ww-btn" routerLink="/sign-in" [queryParams]="orgQuery()">{{ t.back }}</a>
          </div>
        </form>
      </div>
    }
  `,
})
export class PasswordResetRequestPage implements OnInit {
  readonly s = en;
  readonly t = idn.reset;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  readonly state = signal<'form' | 'sent' | 'locked' | 'unavailable'>('form');
  readonly orgName = signal<string | null>(null);
  readonly err = signal<Record<string, string>>({});
  readonly busy = signal(false);
  email = '';
  org: string | null = null;

  orgQuery = () => (this.org ? { org: this.org } : {});

  async ngOnInit(): Promise<void> {
    this.org = this.route.snapshot.queryParamMap.get('org');
    try {
      const r = await this.api.get<{ name: string | null }>('/auth/organization', { org: this.org });
      this.orgName.set(r.name);
    } catch {
      this.orgName.set(null);
    }
  }

  async request(): Promise<void> {
    if (!this.email.trim()) {
      this.err.set({ email: idn.reset.emailRequired });
      focusSoon('rs-email');
      return;
    }
    this.err.set({});
    this.busy.set(true);
    try {
      await this.api.post('/auth/password-reset', { organization: this.org, email: this.email.trim() });
      this.sent();
    } catch (e) {
      const ex = e as ApiError;
      if (ex.kind === 'unavailable') this.state.set('unavailable');
      else if (ex.status === 429) this.state.set('locked');
      else if (ex.status === 422 && ex.fieldErrors()['email']) {
        this.err.set({ email: ex.fieldErrors()['email'] });
        focusSoon('rs-email');
      } else this.sent(); // any other answer reads the same: nothing is revealed about the address
    } finally {
      this.busy.set(false);
    }
  }

  private sent(): void {
    this.email = '';
    this.state.set('sent');
    focusSoon('rs-sent');
  }
}

interface ResetPeek {
  organizationName: string;
  expiresAt: string;
  passwordMinLength: number;
}

/**
 * scr-idn-password-reset, set-new-password state (PLT-21). The token stays in the path; it is never copied to a
 * query string, storage or a log.
 */
@Component({
  selector: 'ww-password-reset-complete',
  imports: [FormsModule, RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/sign-in">{{ t.crumbSignIn }}</a></li><li aria-current="page">{{ t.title }}</li></ol></nav>
    <h1>{{ t.title }}</h1>
    @switch (state()) {
      @case ('loading') {
        <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ t.loading }}</div></div>
      }
      @case ('reopen') {
        <div class="ww-banner ww-banner--info" role="alert" id="rs-reopen" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#8505;</span>
          <div><p>{{ s.invitation.reopen }}</p><div class="ww-actions"><a class="ww-btn" routerLink="/password-reset">{{ t.requestNew }}</a></div></div></div>
      }
      @case ('invalid') {
        <div class="ww-banner ww-banner--error" role="alert" id="rs-invalid" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ t.invalidTitle }}</h2><p>{{ t.invalidBody }}</p><div class="ww-actions"><a class="ww-btn" routerLink="/password-reset">{{ t.requestNew }}</a></div></div></div>
      }
      @case ('unavailable') {
        <div class="ww-banner ww-banner--unavailable" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span>
          <div><h2>{{ t.unavailableTitle }}</h2><p>{{ s.common.unavailableBody }}</p><div class="ww-actions"><button type="button" class="ww-btn" (click)="peek()">{{ s.common.retry }}</button></div></div></div>
      }
      @case ('done') {
        <div class="ww-banner ww-banner--success" role="status" id="rs-done" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span>
          <div><h2>{{ t.doneTitle }}</h2><p>{{ t.doneBody }}</p></div></div>
        <a class="ww-btn ww-btn--primary" routerLink="/sign-in">{{ t.signIn }}</a>
      }
      @case ('form') {
        @if (view(); as v) {
          @if (summary().length) {
            <div class="ww-banner ww-banner--error" role="alert" id="rs-summary" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
              <div><h2>{{ summaryTitle() }}</h2><ul>@for (m of summary(); track $index) { <li>{{ m }}</li> }</ul></div></div>
          }
          <div class="ww-card">
            <h2>{{ t.setTitle }}</h2>
            <p class="ww-muted">{{ forOrg(v) }}</p>
            <form data-ww-form="password-reset-complete" class="ww-form" (ngSubmit)="complete(v)" novalidate>
              <div class="ww-field" [class.is-invalid]="err()['password']">
                <label for="rs-pw">{{ t.password }} <span class="ww-req">{{ s.common.required }}</span></label>
                <input id="rs-pw" name="pw" class="ww-input" type="password" autocomplete="new-password" [(ngModel)]="password"
                  [attr.aria-invalid]="!!err()['password']" [attr.aria-describedby]="'rs-pw-h' + (err()['password'] ? ' rs-pw-e' : '')" />
                <span class="ww-hint" id="rs-pw-h">{{ policy(v) }}</span>
                @if (err()['password']) { <span class="ww-error" id="rs-pw-e">{{ err()['password'] }}</span> }
              </div>
              <div class="ww-field" [class.is-invalid]="err()['confirm']">
                <label for="rs-pw2">{{ t.confirm }} <span class="ww-req">{{ s.common.required }}</span></label>
                <input id="rs-pw2" name="pw2" class="ww-input" type="password" autocomplete="new-password" [(ngModel)]="confirm"
                  [attr.aria-invalid]="!!err()['confirm']" [attr.aria-describedby]="err()['confirm'] ? 'rs-pw2-e' : null" />
                @if (err()['confirm']) { <span class="ww-error" id="rs-pw2-e">{{ err()['confirm'] }}</span> }
              </div>
              <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ busy() ? t.setting : t.set }}</button></div>
            </form>
          </div>
        }
      }
    }
  `,
})
export class PasswordResetCompletePage implements OnInit {
  readonly s = en;
  readonly t = idn.reset;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  readonly state = signal<'loading' | 'invalid' | 'reopen' | 'unavailable' | 'form' | 'done'>('loading');
  readonly view = signal<ResetPeek | null>(null);
  private readonly location = inject(Location);
  readonly err = signal<Record<string, string>>({});
  readonly summary = signal<string[]>([]);
  readonly busy = signal(false);
  password = '';
  confirm = '';
  private token = '';

  forOrg = (v: ResetPeek) => fmt(idn.reset.forOrg, { org: v.organizationName, time: when(v.expiresAt) });
  policy = (v: ResetPeek) => fmt(idn.reset.policy, { min: v.passwordMinLength });
  summaryTitle = () => fmt(idn.common.fixProblems, { count: this.summary().length });

  async ngOnInit(): Promise<void> {
    // C-16: fragment (or old path) token, kept in memory only; the address bar is cleaned before any request
    this.token = takeLinkToken({ hash: currentHash(), pathToken: this.route.snapshot.paramMap.get('token') }) ?? '';
    cleanAddress(this.location, '/password-reset');
    if (!this.token) {
      this.state.set('reopen');
      return;
    }
    await this.peek();
  }

  async peek(): Promise<void> {
    this.state.set('loading');
    try {
      await primeXsrf(this.api);
      this.view.set(await this.api.post<ResetPeek>('/auth/password-reset/peek', { token: this.token }));
      this.state.set('form');
    } catch (e) {
      this.fail(e as ApiError);
    }
  }

  async complete(v: ResetPeek): Promise<void> {
    const e: Record<string, string> = {};
    if (!this.password) e['password'] = idn.reset.passwordRequired;
    else if (this.password.length < v.passwordMinLength) e['password'] = fmt(idn.reset.tooShort, { min: v.passwordMinLength });
    if (this.password && this.confirm !== this.password) e['confirm'] = idn.reset.mismatch;
    this.show(e);
    if (Object.keys(e).length) return;
    this.busy.set(true);
    try {
      await this.api.post('/auth/password-reset/complete', { token: this.token, password: this.password });
      this.password = '';
      this.confirm = '';
      this.state.set('done');
      focusSoon('rs-done');
    } catch (x) {
      const ex = x as ApiError;
      if (ex.status === 422 || ex.status === 400) this.show(ex.fieldErrors());
      else this.fail(ex);
    } finally {
      this.busy.set(false);
    }
  }

  private show(e: Record<string, string>): void {
    this.err.set(e);
    this.summary.set(Object.values(e));
    if (Object.keys(e).length) focusSoon('rs-summary');
  }

  private fail(ex: ApiError): void {
    if (ex.kind === 'unavailable') this.state.set('unavailable');
    else {
      this.state.set('invalid');
      focusSoon('rs-invalid');
    }
  }
}
