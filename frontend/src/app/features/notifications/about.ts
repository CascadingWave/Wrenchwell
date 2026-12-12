import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { fmt } from '../../core/i18n';
import { ntf } from '../../core/strings/notifications';
import { StateBanner } from '../../shell/ui';
import { SortHeader, SortState } from '../../shell/table/sort';
import { ListFoot } from '../../shell/table/list-foot';
import { MainAction } from '../../shell/table/main-action';
import { ExactPipe, FriendlyPipe } from '../../shell/when';
import { when } from '../records/common';
import { AboutView, DiagnosticBundle } from './models';

/** Run 9 R7 PEN-50: one recorded release (GET /about/releases), newest first. */
interface ReleaseRow {
  version: string; releasedOn: string; build: string | null; changeList: { id: string; summary: string; risk?: string | null }[] | null; migrationList: string[] | null;
  previousVersion: string | null; upgradeOutcome: string | null; lastCheck: { outcome: string; runAt: string } | null;
}
/** Run 9 R7 PEN-50: one stored install check (GET /about/install-checks). */
interface InstallCheckRow { id: string; version?: string | null; runAt: string; trigger: string; outcome: string; checks: { code: string; outcome: string; detail: string | null }[] | null }
/** Run 9 R7 PEN-51: one clock check and the clock-health view (GET /platform/clock-health). */
interface ClockCheck { id: string; checkedAt: string; outcome: string; hostOffsetMs: number | null }
interface ClockView {
  latest: ClockCheck | null; openEpisode: { episodeId: string; since: string; latestOffsetMs?: number | null } | null;
  settings: { toleranceSeconds: number; checkIntervalMinutes: number; provider: string };
}

/**
 * scr-plt-about (SCR-PLT-006): product version, build, licensee and deployment mode for any signed-in user, and the
 * diagnostic bundle for administrators (PLT-05). There is no licence key, expiry or activation field (PLT-42).
 */
@Component({
  selector: 'ww-about',
  imports: [RouterLink, StateBanner, SortHeader, ListFoot, MainAction, FriendlyPipe, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/about">{{ s.about.crumbHelp }}</a></li><li aria-current="page">{{ s.about.title }}</li></ol></nav>
    <div class="ww-pagehead">
      <div><h1>{{ s.about.title }}</h1><p class="ww-sub">{{ s.about.intro }}</p></div>
      @if (canExport()) {
        <div class="ww-mainaction"><button type="button" class="ww-btn ww-btn--primary" [disabled]="exporting()" (click)="exportBundle()">{{ exporting() ? s.about.exporting : s.about.export }}</button></div>
      } @else {
        <ww-main-action [label]="s.about.export" [disabledReason]="s.about.needsAdmin" />
      }
    </div>
    @if (exported(); as b) {
      <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span>
        <div><p>{{ exportedText(b) }}</p><div class="ww-actions"><a class="ww-btn" [href]="downloadUrl(b)" download>{{ s.about.download }}<span class="ww-sr"> {{ b.reference }}</span></a></div></div></div>
    }
    <ww-state [error]="actionError()" what="diagnostic bundle" [retryable]="false" />
    <ww-state [error]="error()" [what]="s.about.what" [unavailableTitle]="s.about.unavailableTitle" [unavailableBody]="s.about.unavailableBody" (retry)="load()" />
    @if (loading()) {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-progress"><i></i></div><div class="ww-loading">{{ s.about.loading }}</div></div>
    } @else if (about(); as a) {
      <div class="ww-grid2">
        <div class="ww-card"><dl class="ww-kv">
          <dt>{{ s.about.version }}</dt><dd>{{ a.productVersion }}</dd>
          <dt>{{ s.about.build }}</dt><dd>{{ a.build }}</dd>
          <dt>{{ s.about.licensee }}</dt><dd>{{ a.licenseeName }}</dd>
          <dt>{{ s.about.mode }}</dt><dd>{{ a.deploymentMode }}</dd>
          <dt>{{ s.about.installed }}</dt><dd>{{ a.installedAt ? day(a.installedAt) : s.about.notRecorded }}</dd>
          <dt>{{ s.about.keyRing }}</dt><dd>{{ a.secretsProtectedAtRest ? s.about.keyRingEncrypted : s.about.keyRingPlain }}</dd>
          <dt>{{ s.about.storage }}</dt><dd>{{ storage(a) }}</dd>
        </dl><p class="ww-hint">{{ source(a) }}</p></div>
        <div class="ww-card"><h2>{{ s.about.docs }}</h2><ul><li><a href="/api/v1/about/notices" target="_blank" rel="noopener">{{ s.about.notices }}</a></li></ul></div>
      </div>
      <p class="ww-hint">{{ s.about.noLicence }}</p>
      <!-- Run 9 R7 PEN-50 / PEN-51 start (strings inline: this file is lazy, the shared strings file is eager) -->
      <section class="ww-card" aria-labelledby="ab-rel">
        <h2 id="ab-rel">Release</h2>
        @if (relError()) { <p class="ww-error" role="alert">The release record could not be loaded. {{ relError() }}</p> }
        @else if (releases().length === 0) { <p class="ww-muted">No release is recorded yet.</p> }
        @else {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">Recorded releases, newest first</caption>
            <thead><tr><th scope="col">Version</th><th scope="col">Released on</th><th scope="col">Build</th><th scope="col">Previous version</th><th scope="col">Upgrade</th><th scope="col">Changes</th><th scope="col">Last install check</th></tr></thead>
            <tbody>@for (r of releases(); track r.version) {
              <tr><td>{{ r.version }}</td><td>{{ r.releasedOn }}</td><td>{{ r.build ?? dash }}</td><td>{{ r.previousVersion ?? dash }}</td><td>{{ r.upgradeOutcome ?? dash }}</td>
                <td>@if (r.changeList?.length) { <ul>@for (c of r.changeList; track c.id) { <li>{{ c.id }}: {{ c.summary }}@if (c.risk?.trim()) { <span class="ww-hint about-risk" style="display:block">Risk: {{ c.risk }}</span> }</li> }</ul> } @else { {{ dash }} }</td>
                <td>@if (r.lastCheck; as lc) { {{ outcomeText(lc.outcome) }} <span class="ww-muted">{{ time(lc.runAt) }}</span> } @else { {{ dash }} }</td></tr>
            }</tbody></table></div>
        }
      </section>
      @if (canViewConfig()) {
        <section class="ww-card" aria-labelledby="ab-ic">
          <h2 id="ab-ic">Install checks</h2>
          @if (canAdminister()) {
            <div class="ww-actions"><button type="button" class="ww-btn" [disabled]="icBusy()" (click)="runInstallCheck()">Run install check</button></div>
          }
          @if (icError()) { <p class="ww-error" role="alert">{{ icError() }}</p> }
          @if (installChecks().length === 0) { <p class="ww-muted">No install check has run yet.</p> }
          @else {
            <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">Install check results, newest first</caption>
              <thead><tr><th scope="col">Run at</th><th scope="col">Version</th><th scope="col">Trigger</th><th scope="col">Outcome</th><th scope="col">Checks</th></tr></thead>
              <tbody>@for (r of installChecks(); track r.id) {
                <tr><td>{{ time(r.runAt) }}</td><td>{{ r.version ?? dash }}</td><td>{{ r.trigger }}</td><td>{{ outcomeText(r.outcome) }}</td>
                  <td><ul>@for (c of r.checks ?? []; track c.code) { <li>{{ c.code }}: {{ outcomeText(c.outcome) }}@if (c.detail) { ({{ c.detail }}) }</li> }</ul></td></tr>
              }</tbody></table></div>
          }
        </section>
        <section class="ww-card" aria-labelledby="ab-clk">
          <h2 id="ab-clk">Server clock</h2>
          @if (clockError()) { <p class="ww-error" role="alert">{{ clockError() }}</p> }
          @if (clock(); as k) {
            @if (k.openEpisode; as ep) {
              <div class="ww-banner ww-banner--stale" role="alert" data-testid="clock-drift-banner"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span>
                <p>The server clock has drifted beyond the limit since {{ time(ep.since) }}.@if (ep.latestOffsetMs !== null && ep.latestOffsetMs !== undefined) { Latest offset {{ ep.latestOffsetMs }} ms. }</p></div>
            }
            <dl class="ww-kv">
              <dt>Latest check</dt><dd>@if (k.latest; as l) { {{ clockText(l.outcome) }} <span class="ww-muted">{{ time(l.checkedAt) }}</span> } @else { No clock check has run yet. }</dd>
              @if (k.latest; as l) { <dt>Offset</dt><dd>{{ l.hostOffsetMs ?? dash }} ms</dd> }
              <dt>Drift limit</dt><dd>{{ k.settings.toleranceSeconds }} seconds</dd>
              <dt>Check every</dt><dd>{{ k.settings.checkIntervalMinutes }} minutes</dd>
              <dt>Time source</dt><dd>{{ k.settings.provider === 'none' ? 'None (database clock only)' : k.settings.provider }}</dd>
            </dl>
            @if (canAdminister()) {
              <div class="ww-actions"><button type="button" class="ww-btn" [disabled]="clockBusy()" (click)="checkClock()">Check clock now</button>
                @if (!editingClock()) { <button type="button" class="ww-btn" (click)="editClock(k)">Edit clock settings</button> }</div>
              @if (editingClock()) {
              <form class="ww-form" data-ww-form="clock-settings" novalidate (submit)="$event.preventDefault(); saveClock()">
                <div class="ww-field"><label for="ck-tol">Drift limit (seconds)</label>
                  <input class="ww-input" id="ck-tol" type="number" inputmode="numeric" [value]="tol()" (input)="tol.set(val($event))" /></div>
                <div class="ww-field"><label for="ck-int">Check every (minutes)</label>
                  <input class="ww-input" id="ck-int" type="number" inputmode="numeric" [value]="interval()" (input)="interval.set(val($event))" /></div>
                @if (settingsError()) { <p class="ww-error" role="alert">{{ settingsError() }}</p> }
                <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="settingsBusy()">Save clock settings</button>
                  <button type="button" class="ww-btn" (click)="editingClock.set(false); settingsError.set(null)">Cancel</button></div>
              </form>
              }
            }
          } @else if (!clockError()) { <div class="ww-loading" role="status">Loading the server clock...</div> }
        </section>
      }
      <!-- Run 9 R7 PEN-50 / PEN-51 end -->
      @if (canExport()) {
        <p class="ww-hint">{{ s.about.exportHint }}</p>
        @if (bundles().length) {
          <h2>{{ s.about.bundles }}</h2>
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.about.caption }}</caption>
            <thead><tr><th wwSort="reference" [state]="sort" [label]="s.about.reference"></th><th wwSort="requestedAt" [state]="sort" [label]="s.about.requestedAt"></th><th wwSort="requestedBy" [state]="sort" [label]="s.about.requestedBy"></th><th wwSort="files" [state]="sort" [label]="s.about.files"></th><th scope="col"><span class="ww-sr">{{ s.about.download }}</span></th></tr></thead>
            <tbody>@for (b of sortedBundles(); track b.id) {
              <tr><td>{{ b.reference }}</td><td><time [attr.datetime]="b.requestedAt" [title]="b.requestedAt | exact">{{ b.requestedAt | friendly }}</time></td><td>{{ b.requestedByName }}</td><td>{{ b.fileCount ?? dash }}</td>
                <td><a class="ww-btn ww-btn-sm" [href]="downloadUrl(b)" download>{{ s.about.download }}<span class="ww-sr"> {{ b.reference }}</span></a></td></tr>
            }</tbody></table></div>
          <ww-list-foot [shown]="bundles().length" [total]="bundles().length" [noun]="u.nouns['bundles']" />
        }
      } @else {
        <div class="ww-banner ww-banner--locked" role="status"><span class="ww-banner-ico" aria-hidden="true">&#128274;</span><div><h2>{{ s.about.readOnlyTitle }}</h2><p>{{ s.about.readOnlyBody }}</p></div></div>
      }
    }
  `,
})
export class AboutPage implements OnInit {
  readonly s = ntf;
  readonly dash = ntf.common.dash;
  private readonly api = inject(Api);
  readonly session = inject(Session);
  readonly about = signal<AboutView | null>(null);
  readonly bundles = signal<DiagnosticBundle[]>([]);
  readonly exported = signal<DiagnosticBundle | null>(null);
  readonly loading = signal(true);
  readonly exporting = signal(false);
  readonly error = signal<ApiError | null>(null);
  readonly actionError = signal<ApiError | null>(null);
  readonly canExport = computed(() => this.session.can('organization.export'));
  readonly u = ntf.ux;
  /** Newest first, as Run 1 listed them. */
  readonly sort = new SortState('requestedAt', 'desc');
  readonly sortedBundles = computed(() => this.sort.apply(this.bundles(), {
    reference: (b) => b.reference, requestedAt: (b) => b.requestedAt, requestedBy: (b) => b.requestedByName, files: (b) => b.fileCount,
  }));
  time = (v: string | null) => when(v);
  day = (v: string) => v.slice(0, 10);
  source = (a: AboutView) => fmt(ntf.about.source, { source: a.profileSource });
  /** Run 18 R2 (FX18-18): the storage provider by name only; an older server without the field reads "Not recorded". */
  storage = (a: AboutView) =>
    a.storageProvider === 'Local' ? ntf.about.storageLocal : a.storageProvider === 'AzureBlob' ? ntf.about.storageAzureBlob
      : a.storageProvider === 'S3' ? ntf.about.storageS3 : ntf.about.notRecorded;
  exportedText = (b: DiagnosticBundle) => fmt(ntf.about.exported, { ref: b.reference });
  downloadUrl = (b: DiagnosticBundle) => `/api/v1/diagnostics/bundles/${b.id}/download`;

  // ---- Run 9 R7 PEN-50 / PEN-51: release record, install checks and the server clock ----
  readonly canViewConfig = computed(() => this.session.can('configuration.view'));
  readonly canAdminister = computed(() => this.session.can('configuration.administer'));
  readonly releases = signal<ReleaseRow[]>([]);
  readonly installChecks = signal<InstallCheckRow[]>([]);
  readonly clock = signal<ClockView | null>(null);
  readonly relError = signal<string | null>(null);
  readonly icError = signal<string | null>(null);
  readonly clockError = signal<string | null>(null);
  readonly settingsError = signal<string | null>(null);
  readonly icBusy = signal(false);
  readonly clockBusy = signal(false);
  readonly settingsBusy = signal(false);
  readonly tol = signal('');
  readonly interval = signal('');
  /** The settings form opens from "Edit clock settings" (the card reads first; the form is for a deliberate change). */
  readonly editingClock = signal(false);
  editClock(k: ClockView): void {
    this.tol.set(String(k.settings.toleranceSeconds));
    this.interval.set(String(k.settings.checkIntervalMinutes));
    this.settingsError.set(null);
    this.editingClock.set(true);
  }
  val = (e: Event) => (e.target as HTMLInputElement).value;
  /** PEN-50-AC3: an error outcome reads "check could not run", never pass. */
  outcomeText = (o: string | null | undefined) => (o === 'error' ? 'check could not run (error)' : o === 'not_available' ? 'not available' : (o ?? this.dash));
  /** PEN-51-AC3: an unreachable provider reads "time source not reachable". */
  clockText = (o: string) =>
    o === 'ok' ? 'ok, within the drift limit' : o === 'drift' ? 'drift beyond the limit' : o === 'provider_unavailable' ? 'time source not reachable' : o === 'error' ? 'check could not run (error)' : o;

  ngOnInit(): void {
    void this.load();
    void this.loadReleases();
    if (this.canViewConfig()) {
      void this.loadInstallChecks();
      void this.loadClock();
    }
  }

  private why(e: unknown): string {
    const x = e as ApiError | null;
    return x?.problem?.detail ?? x?.message ?? 'Something went wrong.';
  }

  async loadReleases(): Promise<void> {
    try {
      const b = await this.api.get<{ releases?: ReleaseRow[] }>('/about/releases');
      this.releases.set(Array.isArray(b?.releases) ? b.releases : []);
      this.relError.set(null);
    } catch (e) {
      this.relError.set(this.why(e));
    }
  }

  async loadInstallChecks(): Promise<void> {
    try {
      const b = await this.api.get<{ results?: InstallCheckRow[] }>('/about/install-checks');
      this.installChecks.set(Array.isArray(b?.results) ? b.results : []);
    } catch (e) {
      this.icError.set(this.why(e));
    }
  }

  async loadClock(): Promise<void> {
    try {
      const v = await this.api.get<ClockView>('/platform/clock-health');
      this.clock.set(v);
      this.tol.set(String(v?.settings?.toleranceSeconds ?? ''));
      this.interval.set(String(v?.settings?.checkIntervalMinutes ?? ''));
      this.clockError.set(null);
    } catch (e) {
      this.clockError.set(this.why(e));
    }
  }

  /** POST /about/install-check (configuration.administer): the new result heads the list; 429 run_too_soon and 409 release_not_recorded are shown. */
  async runInstallCheck(): Promise<void> {
    this.icBusy.set(true);
    this.icError.set(null);
    try {
      const r = await this.api.post<InstallCheckRow>('/about/install-check');
      if (r?.id) this.installChecks.set([r, ...this.installChecks().filter((x) => x.id !== r.id)]);
      void this.loadReleases();
    } catch (e) {
      this.icError.set(this.why(e));
    } finally {
      this.icBusy.set(false);
    }
  }

  /** POST /platform/clock-health/check (configuration.administer): the new check becomes the latest; the view is read again for the episode. */
  async checkClock(): Promise<void> {
    this.clockBusy.set(true);
    this.clockError.set(null);
    try {
      const latest = await this.api.post<ClockCheck>('/platform/clock-health/check');
      const k = this.clock();
      if (k && latest) this.clock.set({ ...k, latest });
      void this.loadClock();
    } catch (e) {
      this.clockError.set(this.why(e));
    } finally {
      this.clockBusy.set(false);
    }
  }

  /** PUT /platform/clock-health/settings: the server checks the ranges (422 clock_tolerance_invalid, clock_interval_invalid); nothing is stored on a refusal. */
  async saveClock(): Promise<void> {
    const k = this.clock();
    if (!k) return;
    this.settingsBusy.set(true);
    this.settingsError.set(null);
    try {
      const body = { toleranceSeconds: Number(this.tol()), checkIntervalMinutes: Number(this.interval()), provider: k.settings.provider };
      await this.api.put('/platform/clock-health/settings', body);
      this.clock.set({ ...k, settings: body });
      this.editingClock.set(false);
      void this.loadClock();
    } catch (e) {
      const errs = e instanceof ApiError ? Object.values(e.fieldErrors()) : [];
      this.settingsError.set(errs[0] ?? this.why(e));
    } finally {
      this.settingsBusy.set(false);
    }
  }

  async load(): Promise<void> {
    this.loading.set(true);
    this.error.set(null);
    try {
      this.about.set(await this.api.get<AboutView>('/about'));
      if (this.canExport()) this.bundles.set(await this.api.get<DiagnosticBundle[]>('/diagnostics/bundles'));
    } catch (e) {
      this.error.set(e as ApiError);
      this.about.set(null);
    } finally {
      this.loading.set(false);
    }
  }

  async exportBundle(): Promise<void> {
    this.exporting.set(true);
    this.actionError.set(null);
    try {
      const b = await this.api.post<DiagnosticBundle>('/diagnostics/bundles');
      this.exported.set(b);
      this.bundles.set([b, ...this.bundles().filter((x) => x.id !== b.id)]);
    } catch (e) {
      this.actionError.set(e as ApiError);
    } finally {
      this.exporting.set(false);
    }
  }
}
