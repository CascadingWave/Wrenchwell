import { ChangeDetectionStrategy, Component, ElementRef, Injectable, OnDestroy, OnInit, inject, signal, viewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { lbl } from '../../core/strings/labels';
import { BADGE_PREFIX, deviceId } from './models';
import { CameraState, CodeScanner, cameraBlocker, cameraErrorState } from './scanner';

/**
 * The badge last used on this tab, held in memory only (never in storage, so a shared device keeps nothing after a
 * reload): after the short idle timeout the operator enters the PIN again without rescanning (PLT-53 AC3).
 */
@Injectable({ providedIn: 'root' })
export class BadgeMemory {
  code: string | null = null;
  org: string | null = null;
}

type Step = 'scan' | 'checking' | 'pin' | 'signed-in';

interface BadgeAnswer {
  status: string;
  attemptsUsed?: number | null;
  attemptsAllowed?: number | null;
  lockedUntil?: string | null;
  userName?: string | null;
  siteNames?: string[] | null;
}

/**
 * scr-idn-badge-signin (SCR-IDN-016; PLT-53): scan the badge (camera, or the typed badge code when the camera is not
 * available or the page is not on https), then the PIN. Operators and drivers are exempt from MFA on this path only.
 * Unknown, revoked, deactivated and other-organization badges all get the same generic refusal.
 */
@Component({
  selector: 'ww-badge-signin',
  imports: [FormsModule, RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/sign-in" [queryParams]="org ? { org } : {}">{{ s.crumbSignIn }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1>{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>

    @switch (message()) {
      @case ('error') {
        <div class="ww-banner ww-banner--error" role="alert" id="badge-msg" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.errorTitle }}</h2><p>{{ s.errorBody }}</p></div></div>
      }
      @case ('locked') {
        <div class="ww-banner ww-banner--locked" role="alert" id="badge-msg" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span>
          <div><h2>{{ s.lockedTitle }}</h2><p>{{ s.lockedBody }}</p></div></div>
      }
      @case ('limited') {
        <div class="ww-banner ww-banner--hold" role="alert" id="badge-msg" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#9873;</span>
          <div><h2>{{ s.limitedTitle }}</h2><p>{{ s.limitedBody }}</p></div></div>
      }
      @case ('unavailable') {
        <div class="ww-banner ww-banner--unavailable" role="alert" id="badge-msg" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span>
          <div><h2>{{ s.unavailableTitle }}</h2><p>{{ s.unavailableBody }}</p></div></div>
      }
      @case ('not-badge') {
        <div class="ww-banner ww-banner--error" role="alert" id="badge-msg" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ s.notBadge }}</p></div>
      }
    }

    @switch (step()) {
      @case ('scan') {
        @if (camera() === 'unavailable' || camera() === 'denied') {
          <div class="ww-banner ww-banner--unavailable" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span>
            <div><h2>{{ s.noCameraTitle }}</h2><p>{{ s.noCameraBody }}</p></div></div>
        }
        <div class="ww-scan">
          <div class="ww-viewfinder" [hidden]="camera() === 'running'">{{ s.viewfinder }}</div>
          <video #video class="ww-viewfinder" [hidden]="camera() !== 'running'" [attr.aria-label]="s.viewfinder" playsinline muted></video>
          <div class="ww-actions">
            @if (camera() === 'running') {
              <button class="ww-btn" type="button" (click)="stopCamera()">{{ s.stop }}</button>
            } @else if (camera() !== 'unavailable' && camera() !== 'denied') {
              <button class="ww-btn ww-btn--primary" type="button" [disabled]="camera() === 'starting'" (click)="startCamera()">{{ s.scanBadge }}</button>
            }
          </div>
          <div class="ww-fallback">
            <form data-ww-form="badge-typed-next" class="ww-form" (ngSubmit)="typedNext()" novalidate>
              <div class="ww-field" [class.is-invalid]="codeError()">
                <label for="bc">{{ s.typed }} <span class="ww-req">{{ cameraOff() ? c.req : c.opt }}</span></label>
                <input class="ww-input" id="bc" name="bc" type="text" autocomplete="off" autocapitalize="characters" maxlength="60" [(ngModel)]="code"
                  [attr.aria-invalid]="codeError() ? 'true' : null" [attr.aria-describedby]="codeError() ? 'bc-e' : null" />
                @if (codeError()) { <span class="ww-error" id="bc-e">{{ s.enterCode }}</span> }
              </div>
              <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit">{{ s.next }}</button></div>
            </form>
          </div>
        </div>
      }
      @case ('checking') {
        <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.loading }}</div></div>
      }
      @case ('pin') {
        @if (idle()) {
          <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#8505;</span>
            <div><h2>{{ s.idleTitle }}</h2><p>{{ s.idleBody }}</p></div></div>
        }
        <div class="ww-card"><h2 id="pin-h" tabindex="-1">{{ s.pinTitle }}</h2>
          <form data-ww-form="badge-sign-in" class="ww-form" (ngSubmit)="signIn()" novalidate>
            <div class="ww-field" [class.is-invalid]="pinError()">
              <label for="pn">{{ s.pin }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="pn" name="pn" type="password" inputmode="numeric" autocomplete="off" maxlength="12" [(ngModel)]="pin"
                [attr.aria-invalid]="pinError() ? 'true' : null" [attr.aria-describedby]="pinError() ? 'pn-e' : 'pn-h'" />
              @if (pinError()) { <span class="ww-error" id="pn-e" role="alert">{{ pinError() }}</span> } @else { <span class="ww-hint" id="pn-h">{{ s.pinHint }}</span> }
            </div>
            <div class="ww-formfoot"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.signIn }}</button>
              <button class="ww-btn" type="button" (click)="back()">{{ s.back }}</button></div>
          </form></div>
      }
      @case ('signed-in') {
        <div class="ww-banner ww-banner--success" role="status" id="badge-done" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span>
          <div><h2>{{ signedInTitle() }}</h2><p>{{ signedInBody() }}</p>
            <div class="ww-actions"><a class="ww-btn ww-btn--primary" routerLink="/assets/scan">{{ s.continue }}</a>
              <button class="ww-btn" type="button" (click)="signOut()">{{ s.signOut }}</button></div></div></div>
      }
    }
  `,
})
export class BadgeSignInPage implements OnInit, OnDestroy {
  readonly s = lbl.badge;
  readonly c = lbl.common;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly session = inject(Session);
  private readonly memory = inject(BadgeMemory);
  private readonly scanner = new CodeScanner();
  readonly video = viewChild<ElementRef<HTMLVideoElement>>('video');
  readonly step = signal<Step>('scan');
  readonly camera = signal<CameraState>('idle');
  readonly message = signal<'error' | 'locked' | 'limited' | 'unavailable' | 'not-badge' | null>(null);
  readonly codeError = signal(false);
  readonly pinError = signal<string | null>(null);
  readonly busy = signal(false);
  readonly idle = signal(false);
  readonly answer = signal<BadgeAnswer | null>(null);
  org: string | null = null;
  code = '';
  pin = '';

  ngOnInit(): void {
    const q = this.route.snapshot.queryParamMap;
    this.org = q.get('org') ?? this.memory.org;
    // a fresh shared device has no XSRF-TOKEN cookie yet: one GET first, or the badge check POST is refused (403)
    // by the double-submit CSRF check (R5 live run; same fix as operator sign-in in R3)
    void this.api.get('/auth/organization', { org: this.org ?? '' }).catch(() => undefined);
    if (cameraBlocker()) this.camera.set('unavailable');
    // PLT-53 AC3: after the short idle timeout on this device the remembered badge needs only the PIN again
    if (q.get('reason') === 'timeout' && this.memory.code) {
      this.code = this.memory.code;
      this.idle.set(true);
      this.step.set('pin');
    }
  }

  ngOnDestroy(): void {
    this.scanner.stop();
  }

  cameraOff = () => this.camera() === 'unavailable' || this.camera() === 'denied';
  signedInTitle = () => fmt(this.s.signedInTitle, { name: this.answer()?.userName ?? '' });
  signedInBody = () => fmt(this.s.signedInBody, { sites: this.answer()?.siteNames?.length ? this.answer()!.siteNames!.join(', ') : this.s.allSites });

  async startCamera(): Promise<void> {
    const video = this.video()?.nativeElement;
    if (!video || cameraBlocker()) {
      this.camera.set('unavailable');
      return;
    }

    this.camera.set('starting');
    try {
      await this.scanner.start(video, (text) => {
        this.camera.set('idle');
        void this.check(text);
      });
      this.camera.set('running');
    } catch (e) {
      this.camera.set(cameraErrorState(e));
    }
  }

  stopCamera(): void {
    this.scanner.stop();
    this.camera.set('idle');
  }

  async typedNext(): Promise<void> {
    if (!this.code.trim()) {
      this.codeError.set(true);
      document.getElementById('bc')?.focus();
      return;
    }

    this.codeError.set(false);
    await this.check(this.code);
  }

  /** Step 1: is the badge usable here? A scanned asset label is pointed out; everything else unusable is one generic answer. */
  async check(raw: string): Promise<void> {
    this.message.set(null);
    const text = raw.trim();
    if (/^https?:\/\//i.test(text)) {
      this.message.set('not-badge');
      return;
    }

    this.code = text.toUpperCase().startsWith(BADGE_PREFIX) ? text.slice(BADGE_PREFIX.length) : text;
    this.step.set('checking');
    try {
      await this.api.post<BadgeAnswer>('/auth/badge/check', { organization: this.org, code: this.code, deviceId: deviceId() });
      this.pin = '';
      this.pinError.set(null);
      this.step.set('pin');
      setTimeout(() => document.getElementById('pn')?.focus(), 0);
    } catch (e) {
      this.step.set('scan');
      this.fail(e);
    }
  }

  async signIn(): Promise<void> {
    if (!this.pin) {
      this.pinError.set(this.s.enterPin);
      return;
    }

    this.busy.set(true);
    this.message.set(null);
    try {
      const a = await this.api.post<BadgeAnswer>('/auth/badge/sign-in', { organization: this.org, code: this.code, pin: this.pin, deviceId: deviceId() });
      this.memory.code = this.code;
      this.memory.org = this.org;
      this.session.signInRoute = '/badge';
      await this.session.load();
      this.answer.set(a);
      this.idle.set(false);
      this.step.set('signed-in');
      setTimeout(() => document.getElementById('badge-done')?.focus(), 0);
    } catch (e) {
      const body = e instanceof ApiError ? (e.body as BadgeAnswer | null) : null;
      if (e instanceof ApiError && e.status === 401 && body?.attemptsUsed) {
        this.pinError.set(fmt(this.s.wrongPin, { used: body.attemptsUsed, allowed: body.attemptsAllowed ?? '' }));
        this.pin = '';
        document.getElementById('pn')?.focus();
      } else {
        this.step.set('scan');
        this.fail(e);
      }
    } finally {
      this.busy.set(false);
    }
  }

  back(): void {
    this.idle.set(false);
    this.step.set('scan');
    this.code = '';
    this.pin = '';
  }

  async signOut(): Promise<void> {
    this.memory.code = null;
    await this.session.signOut();
  }

  private fail(e: unknown): void {
    const status = e instanceof ApiError ? e.status : 0;
    this.message.set(status === 423 ? 'locked' : status === 429 ? 'limited' : status === 401 || status === 403 || status === 422 ? 'error' : 'unavailable');
    setTimeout(() => document.getElementById('badge-msg')?.focus(), 0);
  }
}

