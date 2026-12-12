import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Saved } from '../../shell/feedback';
import { StateBanner } from '../../shell/ui';
import { ExactPipe, FriendlyPipe } from '../../shell/when';
import { WoDialog } from '../work-orders/dialog';
import { DEV_FORMS, DeviceDetail, deviceNameOf, entries, modeWord, platformWord, reasonError, refusal, statusTone, statusWord } from './dev-models';

type Action = 'revoke' | 'wipe' | 'cancel';

/**
 * scr-dev-detail (/admin/devices/:id; MR8-21-AC1, MOB-20, MOB-22, MOB-23): the device's facts (user, mode, app version, last sign-in and sync,
 * unsynced count, state, Stale) and, with devices.administer, Revoke device (reason; the dialog states the unsynced entries that will be held),
 * Wipe device (wait for the final send - the default - or wipe now with the loss accepted; reason) and Cancel wipe. Revoke stays offered on a
 * device mid-wipe (K8-61(3)). The mode control (K8-57; PUT /devices/{id}/mode) is in the mockup's action pattern and absent without
 * devices.administer (K8-62(5)). A refusal shows the server's sentence; the state is re-read after every action.
 */
@Component({
  selector: 'ww-dev-detail',
  imports: [RouterLink, StateBanner, WoDialog, FriendlyPipe, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.dev-why{font-size:13px;color:var(--ww-mid);margin:var(--ww-s1) 0 0}`],
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/devices">Devices</a></li><li aria-current="page">{{ title() }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1>{{ title() }}</h1><p class="ww-sub">Last sync, app version, unsynced count, and the revoke and wipe actions with confirmation.</p></div></div>
    @if (error(); as e) {
      <ww-state [error]="e" what="device" whatData="This device" (retry)="load()" />
    } @else if (detail(); as d) {
      @if (d.row.status === 'wipe_requested' || d.row.status === 'wipe_acknowledged') {
        <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
          <div><h2>Wipe requested, waiting for the device</h2><p>The device learns of the wipe on its next contact.@if (d.wipeRequestedAt) { Requested {{ d.wipeRequestedAt | friendly }}. }</p></div></div>
      }
      @if (d.revokedAt) {
        <div class="ww-banner ww-banner--info" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9432;</span>
          <div><h2>Device revoked</h2><p>Revoked <time [attr.datetime]="d.revokedAt" [title]="d.revokedAt | exact">{{ d.revokedAt | friendly }}</time>.@if (d.revokedReason) { Reason: {{ d.revokedReason }}. }
            Entries it had not sent are held for review.</p></div></div>
      }
      <div class="ww-card"><h2>{{ title() }}</h2>
        <dl class="ww-kv">
          <dt>Device</dt><dd>{{ title() }} ({{ platform(d.row.platform) }})</dd>
          <dt>User</dt><dd>{{ d.row.userName }}</dd>
          <dt>Mode</dt><dd>{{ mode(d.row.mode) }}</dd>
          <dt>App version</dt><dd>{{ d.row.appVersion ?? '-' }}</dd>
          <dt>Last sign-in</dt><dd>@if (d.row.lastSignInAt) { <time [attr.datetime]="d.row.lastSignInAt" [title]="d.row.lastSignInAt | exact">{{ d.row.lastSignInAt | friendly }}</time> } @else { - }</dd>
          <dt>Last sync</dt><dd>@if (d.row.lastSyncAt) { <time [attr.datetime]="d.row.lastSyncAt" [title]="d.row.lastSyncAt | exact">{{ d.row.lastSyncAt | friendly }}</time> } @else { - }</dd>
          <dt>Unsynced entries</dt><dd><b>{{ unsynced() }}</b> on the device</dd>
          <dt>State</dt><dd><span [class]="'ww-chip ww-chip--' + tone(d.row.status)">{{ word(d.row.status) }}</span>
            @if (d.row.stale) { <span class="ww-chip ww-chip--warning"> Stale </span> }</dd>
        </dl></div>
      @if (failure(); as f) {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>Nothing was changed</h2><p>{{ f }}</p></div></div>
      }
      @if (canAdminister) {
        <div class="ww-actions">
          @if (d.revokedAt) { <a class="ww-btn ww-btn--primary" routerLink="/admin/devices/quarantine">Review held entries</a> }
          @if (canRevoke()) { <button class="ww-btn ww-btn--danger" type="button" (click)="open('revoke')">Revoke device</button> }
          @if (canWipe()) { <button class="ww-btn ww-btn--danger" type="button" (click)="open('wipe')">Wipe device</button> }
          @if (d.row.status === 'wipe_requested') { <button class="ww-btn" type="button" (click)="open('cancel')">Cancel wipe</button> }
        </div>
        <form class="ww-card ww-form" [attr.data-ww-form]="forms.mode" (submit)="$event.preventDefault(); saveMode()" novalidate>
          <fieldset class="ww-fieldset"><legend>Device mode</legend>
            <div class="ww-radio"><input type="radio" id="dev-mode-p" name="dev-mode" value="personal" [checked]="modeChoice() === 'personal'" (change)="modeChoice.set('personal')" /><label for="dev-mode-p">Personal: one technician's phone</label></div>
            <div class="ww-radio"><input type="radio" id="dev-mode-w" name="dev-mode" value="workstation" [checked]="modeChoice() === 'workstation'" (change)="modeChoice.set('workstation')" /><label for="dev-mode-w">Workstation: a shared device, each user signs in</label></div>
          </fieldset>
          <p class="ww-hint">Set by an administrator; the technician cannot change it. This is logged.</p>
          <div class="ww-actions"><button class="ww-btn" type="submit" [disabled]="busy() || modeChoice() === d.row.mode">Change mode</button></div>
        </form>
      } @else {
        <div class="ww-actions"><button class="ww-btn ww-btn--danger" type="button" disabled aria-describedby="dev-why">Revoke device</button>
          <button class="ww-btn ww-btn--danger" type="button" disabled aria-describedby="dev-why">Wipe device</button></div>
        <p class="dev-why" id="dev-why">Revoke, wipe and the device mode need the devices.administer permission.</p>
      }
      <p class="ww-hint">Revoke never deletes server data. Entries not yet sent are held for review on the Held entries page.</p>

      @if (acting() === 'revoke') {
        <ww-wo-dialog [heading]="'Revoke ' + title() + '?'" [intro]="revokeIntro()" (dismissed)="close()">
          <form class="ww-form" [attr.data-ww-form]="forms.revoke" (submit)="$event.preventDefault(); revoke()" novalidate>
            <div class="ww-field" [class.is-invalid]="!!reasonErr()"><label for="dev-rv-reason">Reason (required)</label>
              <input class="ww-input" id="dev-rv-reason" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)"
                [attr.aria-invalid]="reasonErr() ? 'true' : null" [attr.aria-describedby]="reasonErr() ? 'dev-rv-reason-e' : null">
              @if (reasonErr(); as re) { <span class="ww-error" id="dev-rv-reason-e">{{ re }}</span> }</div>
            @if (dialogFailure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ f }}</p></div></div> }
            <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="close()">Cancel</button>
              <button type="submit" class="ww-btn ww-btn--danger" [disabled]="busy()">Revoke device</button></div>
          </form>
        </ww-wo-dialog>
      }
      @if (acting() === 'wipe') {
        <ww-wo-dialog [heading]="'Wipe ' + title() + '?'" (dismissed)="close()">
          <form class="ww-form" [attr.data-ww-form]="forms.wipe" (submit)="$event.preventDefault(); wipe()" novalidate>
            <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
              <div><h3>{{ unsentTitle() }}</h3><p>The device tries a final send on its next connection before it erases its data.</p></div></div>
            <fieldset class="ww-fieldset"><legend>Choose</legend>
              <div class="ww-radio"><input type="radio" id="dev-wp-wait" name="dev-wp" value="wait" [checked]="finalSync()" (change)="finalSync.set(true)" /><label for="dev-wp-wait">Wait for the device to connect and send, then wipe</label></div>
              <div class="ww-radio"><input type="radio" id="dev-wp-now" name="dev-wp" value="now" [checked]="!finalSync()" (change)="finalSync.set(false)" /><label for="dev-wp-now">Wipe now: {{ lostText() }} (logged, loss accepted)</label></div>
            </fieldset>
            <div class="ww-field" [class.is-invalid]="!!reasonErr()"><label for="dev-wp-reason">Reason (required)</label>
              <input class="ww-input" id="dev-wp-reason" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)"
                [attr.aria-invalid]="reasonErr() ? 'true' : null" [attr.aria-describedby]="reasonErr() ? 'dev-wp-reason-e' : null">
              @if (reasonErr(); as re) { <span class="ww-error" id="dev-wp-reason-e">{{ re }}</span> }</div>
            @if (dialogFailure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ f }}</p></div></div> }
            <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="close()">Cancel</button>
              <button type="submit" class="ww-btn ww-btn--danger" [disabled]="busy()">Wipe device</button></div>
          </form>
        </ww-wo-dialog>
      }
      @if (acting() === 'cancel') {
        <ww-wo-dialog heading="Cancel the wipe?" intro="The device keeps its data and stays signed in. This is logged." (dismissed)="close()">
          <form class="ww-form" [attr.data-ww-form]="forms.cancelWipe" (submit)="$event.preventDefault(); cancelWipe()" novalidate>
            <div class="ww-field"><label for="dev-cw-reason">Reason (optional)</label>
              <input class="ww-input" id="dev-cw-reason" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)"></div>
            @if (dialogFailure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ f }}</p></div></div> }
            <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="close()">Keep the wipe</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">Cancel wipe</button></div>
          </form>
        </ww-wo-dialog>
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">Loading the device</div></div>
    }
  `,
})
export class DevDetail implements OnInit {
  readonly forms = DEV_FORMS;
  private readonly api = inject(Api);
  private readonly saved = inject(Saved);
  private readonly dirty = inject(DirtyTracker);
  private readonly pageTitle = inject(Title);
  readonly id = inject(ActivatedRoute).snapshot.paramMap.get('id') ?? '';
  readonly canAdminister = inject(Session).can('devices.administer');
  readonly detail = signal<DeviceDetail | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly acting = signal<Action | null>(null);
  readonly reason = signal('');
  readonly reasonErr = signal<string | null>(null);
  readonly dialogFailure = signal<string | null>(null);
  readonly finalSync = signal(true);
  readonly modeChoice = signal<string | null>(null);
  readonly busy = signal(false);
  readonly word = statusWord;
  readonly tone = statusTone;
  readonly platform = platformWord;
  readonly mode = modeWord;

  readonly title = computed(() => {
    const d = this.detail();
    return d ? deviceNameOf(d.row) : 'Device';
  });
  readonly count = computed(() => this.detail()?.row.unsyncedCount ?? 0);
  readonly unsynced = computed(() => this.detail()?.row.unsyncedCount ?? '-');
  readonly canRevoke = computed(() => {
    const d = this.detail();
    return !!d && !d.revokedAt && d.row.status !== 'revoked' && d.row.status !== 'wiped';
  });
  readonly canWipe = computed(() => {
    const s = this.detail()?.row.status;
    return s === 'active' || s === 'revoked';
  });
  readonly revokeIntro = computed(() => {
    const n = this.count();
    const held = n ? `${entries(n)} not yet sent will be held for you to accept or reject.` : 'Anything it has not yet sent will be held for you to accept or reject.';
    return `Every session and sign-in on this device ends at once. ${held} Server data is not deleted. This is logged.`;
  });
  readonly unsentTitle = computed(() => {
    const n = this.count();
    return n ? `${entries(n)} ${n === 1 ? 'is' : 'are'} not sent` : 'No entries are waiting to be sent';
  });
  readonly lostText = computed(() => {
    const n = this.count();
    return n ? `the ${entries(n)} are lost` : 'anything not yet sent is lost';
  });

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const d = await this.api.get<DeviceDetail>(`/devices/${encodeURIComponent(this.id)}`);
      this.detail.set(d);
      this.modeChoice.set(d.row.mode);
      this.pageTitle.setTitle(`${deviceNameOf(d.row)} - Wrenchwell`);
    } catch (e) {
      this.detail.set(null);
      this.error.set(e as ApiError);
    }
  }

  open(a: Action): void {
    this.reason.set('');
    this.reasonErr.set(null);
    this.dialogFailure.set(null);
    this.failure.set(null);
    this.finalSync.set(true);
    this.acting.set(a);
  }

  close(): void {
    this.acting.set(null);
    this.dirty.clear(DEV_FORMS.revoke);
    this.dirty.clear(DEV_FORMS.wipe);
    this.dirty.clear(DEV_FORMS.cancelWipe);
  }

  revoke(): Promise<void> {
    return this.act('revoke', { reason: this.reason().trim() }, true, `${this.title()} revoked.`);
  }

  wipe(): Promise<void> {
    return this.act('wipe', { finalSync: this.finalSync(), reason: this.reason().trim() }, true, `Wipe of ${this.title()} requested.`);
  }

  cancelWipe(): Promise<void> {
    const reason = this.reason().trim();
    return this.act('cancel-wipe', reason ? { reason } : {}, false, `Wipe of ${this.title()} cancelled.`);
  }

  async saveMode(): Promise<void> {
    const mode = this.modeChoice();
    if (!mode || this.busy()) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      await this.api.put(`/devices/${encodeURIComponent(this.id)}/mode`, { mode });
      this.saved.saved(`${this.title()} is now ${modeWord(mode).toLowerCase()}.`);
      await this.load();
    } catch (e) {
      this.failure.set(refusal(e));
    } finally {
      this.busy.set(false);
    }
  }

  private async act(verb: string, body: object, needsReason: boolean, done: string): Promise<void> {
    if (this.busy()) return;
    const err = needsReason ? reasonError(this.reason()) : null;
    this.reasonErr.set(err);
    if (err) return;
    this.busy.set(true);
    this.dialogFailure.set(null);
    try {
      await this.api.post(`/devices/${encodeURIComponent(this.id)}/${verb}`, body);
      this.close();
      this.saved.saved(done);
      await this.load();
    } catch (e) {
      const ae = e as ApiError;
      const field = ae?.fieldErrors?.()['reason'];
      if (field) this.reasonErr.set(field);
      else this.dialogFailure.set(refusal(e));
    } finally {
      this.busy.set(false);
    }
  }
}
