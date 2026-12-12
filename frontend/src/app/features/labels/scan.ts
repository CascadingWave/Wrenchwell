import { ChangeDetectionStrategy, Component, ElementRef, OnDestroy, OnInit, inject, signal, viewChild } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink, RouterOutlet } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { lbl } from '../../core/strings/labels';
import { flt } from '../../core/strings/fleet'; // Run 13 R2: lazy strings (this chunk only)
import { rq } from '../../core/strings/requests';
import { ScanResult, isBadgePayload, labelCode } from './models';
import { astR12 } from '../assets/assets-strings-r7'; // Run 12 R4 (SAF-58): lazy strings (F727)
import { whenIn } from '../records/common';
import { CameraState, CodeScanner, cameraBlocker, cameraErrorState } from './scanner';
import { PackFlagChips } from '../assets/pack-flag-chips'; // Run 15 R5 (FDA-05)
import { ScanChip, scanChips, scanNeedsReading } from '../food/food-r7-models'; // Run 15 R7 (FDA-31): the chip words only

/** Bare phone shell for scanning (ui-spec: `ww-bare ww-phone`, 48px primary actions): brand, Assets link, the signed-in person, sign out. */
@Component({
  selector: 'ww-phone-shell',
  imports: [RouterOutlet, RouterLink],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <a class="ww-skip" href="#main">Skip to content</a>
    <div class="ww-bare ww-phone">
      <header class="ww-top">
        <a class="ww-brandname" routerLink="/">Wrenchwell</a><span class="ww-spacer"></span>
        @if (session.can('assets.view')) { <a class="ww-iconbtn" routerLink="/assets">{{ s.assets }}</a> }
        <span class="ww-user"><span class="ww-uname">{{ session.me()?.user?.name }}</span></span>
        <button type="button" class="ww-iconbtn" (click)="session.signOut()">{{ b.signOut }}</button>
      </header>
      <main class="ww-main" id="main" tabindex="-1"><router-outlet /></main>
    </div>
  `,
})
export class PhoneShell {
  readonly s = lbl.scan;
  readonly b = lbl.badge;
  readonly session = inject(Session);
}

/**
 * scr-ast-scan (SCR-AST-015; AST-04 S5/S6, AST-24 S3-S6): camera scan with the typed-code fallback always visible.
 * A decoded or typed code is resolved in the signed-in organization and the asset opens in one step, no confirmation.
 * Route /a/:code (the URL a QR label encodes) resolves straight away; signed out, the guard returns here after sign-in.
 * Run 12 R4 (SAF-58-AC1): an out-of-service asset does not open at once: its banner "OUT OF SERVICE: <reason>" with the since (site zone named)
 * is shown first on this page, with Open asset beside it.
 */
@Component({
  selector: 'ww-scan',
  imports: [FormsModule, RouterLink, PackFlagChips],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/assets">{{ s.assets }}</a></li><li aria-current="page">{{ s.crumb }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1>{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <!-- Run 12 R4 (SAF-58-AC1): an out-of-service asset shows its banner first, with the reason and since (site zone named); the page stays -->
    @if (found(); as f) {
      @if (isOos(f)) {
        <div class="ww-banner ww-banner--error" role="alert" id="scan-oos" tabindex="-1" data-testid="scan-oos"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span>
          <div><h2>{{ oosTitle(f) }}</h2><ww-pack-flag-chips [flags]="f.packFlags" />@if (chips(f).length) { <p class="ww-chips" data-testid="scan-status-chips">@for (x of chips(f); track x.code) { <span class="ww-chip ww-chip--neutral"><span aria-hidden="true">{{ icon(x) }} </span>{{ x.label }}</span> }</p> }@if (f.outOfServiceSince) { <p data-testid="scan-oos-since">{{ oosSince(f) }}</p> }<p>{{ oos.oosBody }}</p>
            <div class="ww-actions"><a class="ww-btn" [routerLink]="['/assets', f.assetId]">{{ s.open }}</a>
              @if (canReport) { <a class="ww-btn" routerLink="/requests/new" [queryParams]="{ asset: f.assetId }">{{ reportLabel }}</a> }
              @if (canStart && f.fleetVehicle !== false) { <a class="ww-btn ww-btn--primary" [routerLink]="['/fleet/start', f.assetId]" data-testid="scan-start-dvir">{{ startLabel }}</a> }</div></div></div>
      }
    }

    @switch (problem()) {
      @case ('not-found') {
        <div class="ww-banner ww-banner--error" role="alert" id="scan-problem" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.notFoundTitle }}</h2><p>{{ s.notFoundBody }}</p></div></div>
      }
      @case ('denied') {
        <div class="ww-banner ww-banner--error" role="alert" id="scan-problem" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
      }
      @case ('unavailable') {
        <div class="ww-banner ww-banner--unavailable" role="alert" id="scan-problem" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span>
          <div><h2>{{ s.unavailableTitle }}</h2><p>{{ offline() ? s.offline : s.unavailableBody }}</p></div></div>
      }
      @case ('badge') {
        <div class="ww-banner ww-banner--error" role="alert" id="scan-problem" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.notAssetLabel }}</h2></div></div>
      }
    }
    @if (found(); as f) {
      @if (!isOos(f)) {
      <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span>
        <div><h2>{{ foundTitle(f) }}</h2><p>{{ foundBody(f) }}</p><ww-pack-flag-chips [flags]="f.packFlags" />
        @if (chips(f).length) { <p class="ww-chips" data-testid="scan-status-chips">@for (x of chips(f); track x.code) { <span class="ww-chip ww-chip--neutral"><span aria-hidden="true">{{ icon(x) }} </span>{{ x.label }}</span> }</p> }<div class="ww-actions"><a class="ww-btn" [routerLink]="['/assets', f.assetId]">{{ s.open }}</a>
          @if (canReport) { <a class="ww-btn" routerLink="/requests/new" [queryParams]="{ asset: f.assetId }">{{ reportLabel }}</a> }
              @if (canStart && f.fleetVehicle !== false) { <a class="ww-btn ww-btn--primary" [routerLink]="['/fleet/start', f.assetId]" data-testid="scan-start-dvir">{{ startLabel }}</a> }</div></div></div>
      }
    }
    @if (camera() === 'denied') {
      <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9873;</span>
        <div><h2>{{ s.camDeniedTitle }}</h2><p>{{ s.camDeniedBody }}</p></div></div>
    } @else if (camera() === 'unavailable') {
      <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9873;</span>
        <div><h2>{{ s.camUnavailableTitle }}</h2><p>{{ s.camUnavailableBody }}</p></div></div>
    }

    <div class="ww-scan">
      <div class="ww-viewfinder" [hidden]="camera() === 'running'">{{ viewfinderText() }}</div>
      <video #video class="ww-viewfinder" [hidden]="camera() !== 'running'" [attr.aria-label]="s.videoLabel" playsinline muted></video>
      <div class="ww-actions" style="justify-content:center;margin-bottom:12px">
        @if (camera() === 'running') {
          <span><button class="ww-btn" type="button" (click)="stopCamera()">{{ s.stop }}</button></span>
          @if (torchSupported()) { <span><button class="ww-btn" type="button" [attr.aria-pressed]="torchOn()" (click)="toggleTorch()">{{ s.torch }}</button></span> }
        } @else {
          <span><button class="ww-btn ww-btn--primary" type="button" [disabled]="camera() === 'denied' || camera() === 'unavailable' || camera() === 'starting'" (click)="startCamera()">{{ s.start }}</button></span>
        }
      </div>
      @if (camera() === 'running' && !torchSupported()) { <p class="ww-hint">{{ s.noTorch }}</p> }
      <p class="ww-hint">{{ s.oneStep }}</p>
      <div class="ww-fallback">
        <form class="ww-form" (ngSubmit)="openTyped()" novalidate data-ww-nodirty>
          <div class="ww-field" [class.is-invalid]="typedError()">
            <label for="scan-code">{{ s.typed }} <span class="ww-req">{{ c.opt }}</span></label>
            <input class="ww-input" id="scan-code" name="code" type="text" autocomplete="off" autocapitalize="characters" maxlength="200" [(ngModel)]="typed"
              [attr.aria-invalid]="typedError() ? 'true' : null" [attr.aria-describedby]="typedError() ? 'scan-code-e' : 'scan-code-h'" />
            <span class="ww-hint" id="scan-code-h">{{ s.typedHint }}</span>
            @if (typedError()) { <span class="ww-error" id="scan-code-e">{{ s.emptyCode }}</span> }
          </div>
          <span><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.open }}</button></span>
        </form>
      </div>
      @if (busy()) { <p class="ww-loading" role="status">{{ lookingText() }}</p> }
    </div>
  `,
})
export class ScanPage implements OnInit, OnDestroy {
  readonly s = lbl.scan;
  readonly c = lbl.common;
  private readonly api = inject(Api);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly scanner = new CodeScanner();
  /** Run 3 R2a SF-19: a holder of requests.create can report a problem with the scanned asset (staff add, asset chosen). */
  readonly canReport = inject(Session).can('requests.create');
  readonly reportLabel = rq.pub.title;
  /** Run 13 R2 (FLT-24; spec R2 section 6): a driver (checklists.execute) starts a vehicle inspection report from the scanned vehicle. */
  readonly canStart = inject(Session).can('checklists.execute');
  readonly startLabel = flt.start.scanAction;
  readonly video = viewChild<ElementRef<HTMLVideoElement>>('video');
  readonly camera = signal<CameraState>('idle');
  readonly torchSupported = signal(false);
  readonly torchOn = signal(false);
  readonly problem = signal<'not-found' | 'denied' | 'unavailable' | 'badge' | null>(null);
  readonly found = signal<ScanResult | null>(null);
  readonly busy = signal(false);
  readonly typedError = signal(false);
  readonly offline = signal(false);
  readonly lastCode = signal('');
  /** Run 12 R4 (SAF-58): the site zone the out-of-service since is shown in (read from the asset; the organization's zone until then). */
  readonly oosZone = signal('');
  readonly oos = astR12.scan;
  private readonly session = inject(Session);
  typed = '';

  ngOnInit(): void {
    const blocked = cameraBlocker();
    if (blocked) this.camera.set('unavailable');
    const code = this.route.snapshot.paramMap.get('code');
    if (code) {
      this.typed = code;
      void this.resolve(code);
    }
  }

  ngOnDestroy(): void {
    this.scanner.stop();
  }

  viewfinderText(): string {
    const c = this.camera();
    if (c === 'denied') return this.s.blocked;
    if (c === 'unavailable') return this.s.noCamera;
    return this.problem() ? this.s.again : this.s.viewfinder;
  }

  foundTitle = (f: ScanResult) => fmt(this.s.foundTitle, { tag: f.tag });
  foundBody = (f: ScanResult) => fmt(this.s.foundBody, { name: f.name, tag: f.tag });
  lookingText = () => fmt(this.s.looking, { code: this.lastCode() });
  isOos = (f: ScanResult) => f.status === 'out_of_service' || !!f.outOfServiceReason;
  /** Run 15 R7 (FDA-31; spec 4.1): the calibration status and a pending clean-and-release in words, each with an icon (never colour alone). */
  chips = (f: ScanResult): ScanChip[] => scanChips(f);
  icon = (x: ScanChip) => (x.code === 'release_pending' ? '⏳' : x.code === 'calibration_current' ? '✓' : '⚠');
  oosTitle = (f: ScanResult) => fmt(this.oos.oosTitle, { reason: f.outOfServiceReason || this.oos.noReason });
  oosSince = (f: ScanResult) => fmt(this.oos.oosSince, { since: whenIn(f.outOfServiceSince, this.oosZone() || this.session.me()?.organization.defaultTimeZone || 'UTC') });

  async startCamera(): Promise<void> {
    if (cameraBlocker()) {
      this.camera.set('unavailable');
      return;
    }

    const video = this.video()?.nativeElement;
    if (!video) return;
    this.camera.set('starting');
    try {
      await this.scanner.start(video, (text) => {
        this.camera.set('idle');
        void this.resolve(text);
      });
      this.torchSupported.set(this.scanner.torchSupported);
      this.camera.set('running');
    } catch (e) {
      this.camera.set(cameraErrorState(e));
    }
  }

  stopCamera(): void {
    this.scanner.stop();
    this.camera.set('idle');
  }

  async toggleTorch(): Promise<void> {
    this.torchOn.set(!this.torchOn());
    await this.scanner.torch(this.torchOn());
  }

  async openTyped(): Promise<void> {
    if (!this.typed.trim()) {
      this.typedError.set(true);
      document.getElementById('scan-code')?.focus();
      return;
    }

    this.typedError.set(false);
    await this.resolve(this.typed);
  }

  /** Resolves a scanned or typed code and opens the asset at once (AST-04 S5: one step, no confirmation). */
  async resolve(raw: string): Promise<void> {
    this.problem.set(null);
    this.found.set(null);
    if (isBadgePayload(raw)) {
      this.problem.set('badge');
      return;
    }

    const code = labelCode(raw);
    if (!code) {
      this.problem.set('not-found');
      this.focusProblem();
      return;
    }

    this.lastCode.set(code);
    this.busy.set(true);
    try {
      const r = await this.api.get<ScanResult>('/scan/resolve', { code });
      this.found.set(r);
      if (this.isOos(r)) {
        // Run 12 R4 (SAF-58-AC1): the banner is read here before anything else; the asset opens from the banner's Open button
        await this.showOutOfService(r);
        return;
      }
      // Run 15 R7 (FDA-31): an in-service asset with a calibration status to read (not in date) or a pending clean-and-release stays here with its
      // chip row and Open asset, like the out-of-service banner; one in date with nothing pending opens at once (AST-04 S5)
      if (scanNeedsReading(r)) return;
      await this.router.navigate(['/assets', r.assetId], { replaceUrl: this.route.snapshot.paramMap.has('code') });
    } catch (e) {
      const kind = e instanceof ApiError ? e.kind : 'error';
      this.offline.set(typeof navigator !== 'undefined' && navigator.onLine === false);
      this.problem.set(kind === 'denied' ? 'denied' : kind === 'unavailable' || kind === 'error' ? 'unavailable' : 'not-found');
      this.focusProblem();
    } finally {
      this.busy.set(false);
    }
  }

  /** The site zone of the out-of-service asset (best effort: the banner shows at once, the time is shown in the organization's zone if the read fails). */
  private async showOutOfService(r: ScanResult): Promise<void> {
    this.oosZone.set('');
    setTimeout(() => document.getElementById('scan-oos')?.focus(), 0);
    try {
      const a = await this.api.get<{ siteTimeZone?: string | null }>(`/assets/${r.assetId}`);
      if (this.found() === r && a?.siteTimeZone) this.oosZone.set(a.siteTimeZone);
    } catch {
      // the banner keeps the organization's zone (still named)
    }
  }

  private focusProblem(): void {
    setTimeout(() => document.getElementById('scan-problem')?.focus(), 0);
  }
}
