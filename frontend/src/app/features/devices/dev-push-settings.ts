import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Saved } from '../../shell/feedback';
import { StateBanner } from '../../shell/ui';
import { ExactPipe, FriendlyPipe } from '../../shell/when';
import { DEV_FORMS, PushSettings, refusal } from './dev-models';

const PROVIDERS: [string, string][] = [
  ['fake', 'Test provider (no message leaves the server; testing only)'],
  ['expo', 'Expo push service (chosen by the licensee)'],
  ['fcm_apns', 'Licensee-registered app (own store accounts and push key)'],
  ['cw_relay', 'CascadingWave-published app and hosted push relay'],
];
const PAYLOADS: [string, string][] = [
  ['minimal', 'No job detail'],
  ['wo_number', 'Work order number only (no job detail)'],
];

/**
 * scr-dev-push-settings (/admin/devices/push-settings; MR8-20, MOB-14, MOB-29, PLT-27; K8-56): the push provider, message content, the
 * credential (only ever "Set"; replaced, never shown, and cleared from the screen after a save - MR8-20-AC3) and the enable step. An ENABLING
 * change is a proposal a DIFFERENT administrator approves (D41); the proposer has no Approve. The CascadingWave relay is a hosted exception
 * that must be acknowledged before it can be proposed (DE8c); any provider other than the test provider needs a credential.
 */
@Component({
  selector: 'ww-dev-push-settings',
  imports: [RouterLink, StateBanner, FriendlyPipe, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/devices">Devices</a></li><li><a routerLink="/admin/devices/settings">Mobile settings</a></li><li aria-current="page">Push settings</li></ol></nav>
    <div class="ww-pagehead"><div><h1>Push settings</h1><p class="ww-sub">Push provider status, message content, quiet hours and the enable step that needs a second person.</p></div></div>
    @if (failure(); as f) {
      <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>Push settings could not be saved</h2><p>{{ f }}</p></div></div>
    }
    @if (error(); as e) {
      <ww-state [error]="e" what="push settings" whatData="Push settings" (retry)="load()" />
    } @else if (view(); as v) {
      @if (v.pending; as p) {
        <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
          <div><h2>Waiting for a second administrator</h2>
            <p>{{ p.proposedByName ?? 'An administrator' }} proposed {{ providerWord(p.provider) }}, push {{ p.enabled ? 'on' : 'off' }}, <time [attr.datetime]="p.proposedAt" [title]="p.proposedAt | exact">{{ p.proposedAt | friendly }}</time>.
              A different administrator must approve it. Until then the settings in force apply.</p>
            @if (p.proposedBy === me) { <p>You proposed this change, so another administrator must approve it.</p> }
            @else { <div class="ww-actions"><button class="ww-btn ww-btn--primary" type="button" [disabled]="busy()" (click)="approve(p.proposalId)">Approve</button></div> }</div></div>
      }
      <div class="ww-card"><h2>In force</h2>
        <dl class="ww-kv"><dt>Quiet hours</dt><dd>Respected; emergencies always override</dd>
          <dt>Provider</dt><dd>{{ providerWord(v.provider) }}</dd>
          <dt>Push enabled</dt><dd><span class="ww-chip" [class.ww-chip--success]="v.enabled" [class.ww-chip--neutral]="!v.enabled">{{ v.enabled ? 'On' : 'Off' }}</span></dd>
          <dt>Message content</dt><dd>{{ payloadWord(v.payloadMode) }}</dd>
          <dt>Credential</dt><dd>@if (v.credential) { <span class="ww-chip ww-chip--success"> Set </span> Stored encrypted; never shown. Replaced, not edited. } @else { Not set }</dd>
          <dt>App icon badge</dt><dd>{{ v.badgeCountEnabled ? 'On' : 'Off' }}</dd></dl></div>
      <form class="ww-card ww-form" [attr.data-ww-form]="forms.push" (submit)="$event.preventDefault(); save()" novalidate>
        <h2>Change push settings</h2>
        <div class="ww-field" [class.is-invalid]="!!errors()['provider']"><label for="dev-p-prov">Provider</label>
          <select class="ww-select" id="dev-p-prov" (change)="provider.set($any($event.target).value)">
            @for (o of providers; track o[0]) { <option [value]="o[0]" [selected]="provider() === o[0]">{{ o[1] }}</option> }
          </select>
          @if (errors()['provider']; as pe) { <span class="ww-error">{{ pe }}</span> }</div>
        <div class="ww-field"><label for="dev-p-pay">Message content</label>
          <select class="ww-select" id="dev-p-pay" (change)="payload.set($any($event.target).value)">
            @for (o of payloads; track o[0]) { <option [value]="o[0]" [selected]="payload() === o[0]">{{ o[1] }}</option> }
          </select></div>
        @if (provider() !== 'fake') {
          <div class="ww-field" [class.is-invalid]="!!errors()['credential']"><label for="dev-p-cred">Provider credential</label>
            <input class="ww-input" id="dev-p-cred" type="password" autocomplete="off" [value]="credential()" (input)="credential.set($any($event.target).value)"
              [attr.aria-invalid]="errors()['credential'] ? 'true' : null" [attr.aria-describedby]="'dev-p-cred-h' + (errors()['credential'] ? ' dev-p-cred-e' : '')">
            <span class="ww-hint" id="dev-p-cred-h">{{ storedForProvider() ? 'A credential is stored for this provider; leave empty to keep it.' : 'No credential is stored for this provider.' }}</span>
            @if (errors()['credential']; as ce) { <span class="ww-error" id="dev-p-cred-e">{{ ce }}</span> }</div>
        }
        <div class="ww-check"><input type="checkbox" id="dev-p-on" [checked]="enabled()" (change)="enabled.set($any($event.target).checked)" /><label for="dev-p-on">Enable push</label></div>
        @if (provider() === 'cw_relay') {
          <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9650;</span>
            <div><h3>Hosted push relay needs acknowledgement</h3><p>Using the CascadingWave-published app and push relay is a documented exception to installed-mode isolation.
              An administrator must acknowledge it; a second person enables it.</p></div></div>
          <div class="ww-field" [class.is-invalid]="!!errors()['hostedExceptionAcknowledged']">
            <div class="ww-check"><input type="checkbox" id="dev-p-ack" [checked]="ack()" (change)="ack.set($any($event.target).checked)" /><label for="dev-p-ack">I acknowledge this exception</label></div>
            @if (errors()['hostedExceptionAcknowledged']; as ae) { <span class="ww-error" role="alert">{{ ae }}</span> }</div>
        }
        <div class="ww-actions"><button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy() || needsAck()">{{ enabled() ? 'Request enable' : 'Save push settings' }}</button>
          @if (needsAck()) { <span class="ww-btn-why">Acknowledge the hosted exception first.</span> }</div>
        <p class="ww-hint">Turning push on, or changing the provider while it is on, waits for a different administrator. Turning it off applies at once.</p>
      </form>
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">Loading push settings</div></div>
    }
  `,
})
export class DevPushSettings implements OnInit {
  readonly forms = DEV_FORMS;
  readonly providers = PROVIDERS;
  readonly payloads = PAYLOADS;
  private readonly api = inject(Api);
  private readonly saved = inject(Saved);
  private readonly dirty = inject(DirtyTracker);
  readonly me = inject(Session).me()?.user.id ?? '';
  readonly view = signal<PushSettings | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly failure = signal<string | null>(null);
  readonly errors = signal<Record<string, string>>({});
  readonly busy = signal(false);
  readonly provider = signal('fake');
  readonly payload = signal('minimal');
  readonly enabled = signal(false);
  readonly credential = signal('');
  readonly ack = signal(false);

  /** A credential is already stored for the chosen provider (the server keeps it when none is typed). */
  readonly storedForProvider = computed(() => {
    const v = this.view();
    return !!v?.credential && v.provider === this.provider();
  });
  /** The relay, being enabled, without an acknowledgement now or on the version in force. */
  readonly needsAck = computed(() => {
    const v = this.view();
    const acked = this.ack() || (v?.provider === 'cw_relay' && !!v.hostedExceptionAcknowledgedAt);
    return this.provider() === 'cw_relay' && this.enabled() && !acked;
  });

  providerWord(p: string): string {
    return PROVIDERS.find((x) => x[0] === p)?.[1] ?? p;
  }

  payloadWord(p: string): string {
    return PAYLOADS.find((x) => x[0] === p)?.[1] ?? p;
  }

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const v = await this.api.get<PushSettings>('/devices/push-settings');
      this.view.set(v);
      this.provider.set(v.provider);
      this.payload.set(v.payloadMode || 'minimal');
      this.enabled.set(v.enabled);
      this.credential.set('');
      this.ack.set(false);
      this.errors.set({});
      this.dirty.clear(DEV_FORMS.push);
    } catch (e) {
      this.view.set(null);
      this.error.set(e as ApiError);
    }
  }

  async save(): Promise<void> {
    if (this.busy() || this.needsAck()) return;
    this.failure.set(null);
    const provider = this.provider();
    const credential = this.credential().trim();
    const errs: Record<string, string> = {};
    if (this.enabled() && provider !== 'fake' && !credential && !this.storedForProvider()) errs['credential'] = 'Enter the provider credential to enable this provider.';
    this.errors.set(errs);
    if (Object.keys(errs).length) {
      setTimeout(() => document.getElementById('dev-p-cred')?.focus());
      return;
    }
    const body: Record<string, unknown> = { provider, payloadMode: this.payload(), enabled: this.enabled() };
    if (credential && provider !== 'fake') body['credential'] = credential;
    if (provider === 'cw_relay' && this.ack()) body['hostedExceptionAcknowledged'] = true;
    this.busy.set(true);
    try {
      const r = await this.api.put<{ status: string }>('/devices/push-settings', body);
      this.credential.set(''); // the typed credential is never kept on screen (MR8-20-AC3)
      this.saved.saved(r?.status === 'pending_approval' ? 'Push settings proposed. A second administrator must approve them.' : 'Push settings saved.');
      await this.load();
    } catch (e) {
      this.credential.set('');
      const err = e as ApiError;
      const fe = err?.fieldErrors?.() ?? {};
      if (err?.kind === 'validation' && Object.keys(fe).length) this.errors.set(fe);
      else this.failure.set(refusal(e));
    } finally {
      this.busy.set(false);
    }
  }

  async approve(id: string): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      await this.api.post(`/devices/push-settings/${encodeURIComponent(id)}/approve`, {});
      this.saved.saved('Push settings approved and in force.');
      await this.load();
    } catch (e) {
      this.failure.set(refusal(e));
    } finally {
      this.busy.set(false);
    }
  }
}
