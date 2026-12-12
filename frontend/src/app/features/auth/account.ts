import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { en } from '../../core/i18n';
import { adm } from '../../core/strings/admin';
import { StateBanner } from '../../shell/ui';
import { SortHeader, SortState } from '../../shell/table/sort';
import { ListFoot } from '../../shell/table/list-foot';
import { EmptyState } from '../../shell/table/empty-state';
import { ExactPipe, FriendlyPipe } from '../../shell/when';
import { Saved } from '../../shell/feedback';
import { MatDialog } from '@angular/material/dialog';
import { confirmWith } from '../identity/common';
import { attestationJson, creationOptions, webAuthnAvailable } from '../../core/webauthn'; // C-02
import { PASSKEY_ENROL_FORM_KEY } from './form-keys';
import { RrAccountCheck } from '../regulated-records/rr-account-check'; // Run 15 R3 (REC-34, REC-33): authenticator check and signing status

interface SessionView {
  id: string;
  kind: string;
  startedAt: string;
  lastActivityAt: string;
  deviceDescription: string | null;
  sourceAddress: string | null;
  current: boolean;
}

/** scr-idn-account: password change (other sessions end), second factors, own sessions. */
@Component({
  selector: 'ww-account',
  imports: [FormsModule, StateBanner, SortHeader, ListFoot, EmptyState, FriendlyPipe, ExactPipe, RrAccountCheck],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-pagehead"><div><h1>{{ s.account.title }}</h1><p class="ww-sub">{{ s.account.intro }}</p></div></div>
    <section class="ww-card">
      <h2>{{ s.account.profile }}</h2>
      <dl class="ww-kv">
        <dt>{{ s.userAdd.fullName }}</dt><dd>{{ session.me()?.user?.name }}</dd>
        <dt>{{ s.users.email }}</dt><dd>{{ session.me()?.user?.email }}</dd>
        <dt>{{ s.signIn.org }}</dt><dd>{{ session.me()?.organization?.name }}</dd>
      </dl>
    </section>
    <section class="ww-card">
      <h2>{{ s.account.password }}</h2>
      <ww-state [error]="pwError()" what="password change" [retryable]="false" />
      <form data-ww-form="account-change-password" class="ww-form" (ngSubmit)="changePassword()" novalidate>
        <div class="ww-field" [class.is-invalid]="pwErr()['currentPassword']">
          <label for="cur">{{ s.account.current }} <span class="ww-req">{{ s.common.required }}</span></label>
          <input id="cur" name="cur" class="ww-input" type="password" autocomplete="current-password" [(ngModel)]="current" />
          @if (pwErr()['currentPassword']) { <span class="ww-error">{{ pwErr()['currentPassword'] }}</span> }
        </div>
        <div class="ww-field" [class.is-invalid]="pwErr()['password']">
          <label for="new">{{ s.account.newPassword }} <span class="ww-req">{{ s.common.required }}</span></label>
          <input id="new" name="new" class="ww-input" type="password" autocomplete="new-password" [(ngModel)]="next" />
          <span class="ww-hint">{{ s.account.policyHint }}</span>
          @if (pwErr()['password']) { <span class="ww-error">{{ pwErr()['password'] }}</span> }
        </div>
        <div class="ww-field" [class.is-invalid]="pwErr()['confirm']">
          <label for="conf">{{ s.account.confirm }} <span class="ww-req">{{ s.common.required }}</span></label>
          <input id="conf" name="conf" class="ww-input" type="password" autocomplete="new-password" [(ngModel)]="confirm" />
          @if (pwErr()['confirm']) { <span class="ww-error">{{ pwErr()['confirm'] }}</span> }
        </div>
        <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary">{{ s.account.change }}</button></div>
      </form>
    </section>
    <section class="ww-card">
      <h2>{{ s.account.multiFactor }}</h2>
      <ww-state [error]="mfaError()" what="factor change" [retryable]="false" />
      @if (factors().length === 0) {
        <ww-empty-state [title]="a.noFactors" />
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption>{{ a.factorsCaption }}</caption>
          <thead><tr><th wwSort="label" [state]="factorSort" [label]="a.factor"></th><th wwSort="added" [state]="factorSort" [label]="a.added"></th><th wwSort="lastUsed" [state]="factorSort" [label]="a.lastUsed"></th><th scope="col">{{ s.common.actions }}</th></tr></thead>
          <tbody>@for (f of sortedFactors(); track f.id) {
            <tr><td>{{ f.label }}@if (f.backedUp) { <span class="ww-muted"> ({{ a.syncedPasskey }})</span> }</td><td><time [attr.datetime]="f.enrolledAt" [title]="f.enrolledAt | exact">{{ f.enrolledAt | friendly }}</time></td>
              <td>@if (f.lastUsedAt) { <time [attr.datetime]="f.lastUsedAt" [title]="f.lastUsedAt | exact">{{ f.lastUsedAt | friendly }}</time> } @else { {{ a.never }} }</td>
              <td><button type="button" class="ww-btn ww-btn-sm" (click)="removeFactor(f)">{{ s.mfa.removeFactor }}</button></td></tr>
          }</tbody></table></div>
        <ww-list-foot [shown]="factors().length" [total]="factors().length" [noun]="a.nouns['factors']" />
      }
      <form [attr.data-ww-form]="passkeyFormKey" class="ww-form" (ngSubmit)="addPasskey()" novalidate>
        <div class="ww-field">
          <label for="pk-name">{{ a.passkeyName }} <span class="ww-req">{{ s.common.optional }}</span></label>
          <input id="pk-name" name="pkName" class="ww-input" maxlength="60" [(ngModel)]="passkeyName" aria-describedby="pk-name-h" />
          <span class="ww-hint" id="pk-name-h">{{ a.passkeyNameHint }}</span>
        </div>
        <div class="ww-formfoot"><button type="submit" class="ww-btn" [disabled]="busyPasskey() || !passkeyReady">{{ a.addPasskey }}</button>
          @if (!passkeyReady) { <span class="ww-hint">{{ a.passkeyNoBrowser }}</span> }</div>
      </form>
      @if (passkeyNotice()) { <p class="ww-hint" role="status">{{ passkeyNotice() }}</p> }
      @if (newCodes(); as codes) {
        <div class="ww-card" role="status"><h3>{{ s.mfa.codesTitle }}</h3><p class="ww-hint">{{ s.mfa.codesHint }}</p>
          <ul class="ww-codes">@for (c of codes; track c) { <li><code>{{ c }}</code></li> }</ul>
          <div class="ww-actions"><button type="button" class="ww-btn" (click)="newCodes.set(null)">{{ s.mfa.saved }}</button></div></div>
      }
    </section>
    <!-- Run 15 R3 (REC-34, REC-33): shown only while the regulated records pack is on (the routes answer 404 otherwise) -->
    <ww-rr-account-check />
    <section class="ww-card">
      <h2>{{ s.account.sessions }}</h2>
      @if (sessions().length === 0) {
        <ww-empty-state [title]="a.noSessions" />
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption>{{ s.account.sessions }}</caption>
          <thead><tr><th wwSort="device" [state]="sessionSort" [label]="s.account.device"></th><th wwSort="last" [state]="sessionSort" [label]="s.account.lastActivity"></th><th wwSort="started" [state]="sessionSort" [label]="s.account.signedIn"></th><th scope="col">{{ s.common.actions }}</th></tr></thead>
          <tbody>@for (x of sortedSessions(); track x.id) {
            <tr><td>{{ device(x) }}</td>
              <td><time [attr.datetime]="x.lastActivityAt" [title]="x.lastActivityAt | exact">{{ x.lastActivityAt | friendly }}</time></td>
              <td><time [attr.datetime]="x.startedAt" [title]="x.startedAt | exact">{{ x.startedAt | friendly }}</time></td>
              <td>@if (x.current) { {{ s.account.thisSession }} } @else { <button type="button" class="ww-btn ww-btn-sm" (click)="revoke(x.id)">{{ s.account.revokeOther }}</button> }</td></tr>
          }</tbody></table></div>
        <ww-list-foot [shown]="sessions().length" [total]="sessions().length" [noun]="a.nouns['sessions']" />
      }
    </section>
  `,
})
export class AccountPage implements OnInit {
  readonly s = en;
  readonly a = adm;
  readonly session = inject(Session);
  private readonly api = inject(Api);
  private readonly saved = inject(Saved);
  readonly sessions = signal<SessionView[]>([]);
  readonly factors = signal<{ id: string; kind?: string; label: string; enrolledAt: string; lastUsedAt?: string | null; backedUp?: boolean | null }[]>([]);
  private readonly dialog = inject(MatDialog);
  readonly passkeyFormKey = PASSKEY_ENROL_FORM_KEY;
  readonly passkeyReady = webAuthnAvailable();
  readonly busyPasskey = signal(false);
  readonly passkeyNotice = signal<string | null>(null);
  /** Recovery codes returned by the first second factor: shown once, never stored. */
  readonly newCodes = signal<string[] | null>(null);
  passkeyName = '';
  readonly sessionSort = new SortState('last', 'desc');
  readonly factorSort = new SortState('added');
  readonly sortedSessions = computed(() => this.sessionSort.apply(this.sessions(), {
    device: (x) => this.device(x), last: (x) => x.lastActivityAt, started: (x) => x.startedAt,
  }));
  readonly sortedFactors = computed(() => this.factorSort.apply(this.factors(), { label: (f) => f.label, added: (f) => f.enrolledAt, lastUsed: (f) => f.lastUsedAt ?? '' }));
  readonly pwErr = signal<Record<string, string>>({});
  readonly pwError = signal<ApiError | null>(null);
  readonly mfaError = signal<ApiError | null>(null);
  readonly pwDone = signal(false);
  current = '';
  next = '';
  confirm = '';

  device = (x: SessionView) => `${x.deviceDescription ?? x.kind} ${x.sourceAddress ? '(' + x.sourceAddress + ')' : ''}`.trim();

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.sessions.set(await this.api.get<SessionView[]>('/account/sessions'));
    this.factors.set(await this.api.get('/account/mfa'));
  }

  async changePassword(): Promise<void> {
    this.pwDone.set(false);
    this.pwError.set(null);
    if (this.next !== this.confirm) {
      this.pwErr.set({ confirm: en.invitation.mismatch });
      return;
    }
    try {
      await this.api.post('/account/password', { currentPassword: this.current, newPassword: this.next });
      this.pwErr.set({});
      this.current = this.next = this.confirm = '';
      this.pwDone.set(true);
      this.saved.saved(en.account.changed);
      await this.load();
    } catch (e) {
      const ex = e as ApiError;
      if (ex.kind === 'validation') this.pwErr.set(ex.fieldErrors());
      else this.pwError.set(ex);
    }
  }

  /** Removing a factor is confirmed first, naming it; the last factor is refused by the server (mfa last factor). */
  async removeFactor(f: { id: string; label: string }): Promise<void> {
    const ok = await confirmWith(this.dialog, {
      title: this.a.removeTitle.replace('{name}', f.label), body: this.a.removeBody, records: [f.label], confirmLabel: this.a.removeConfirm, danger: true,
    });
    if (!ok) return;
    this.mfaError.set(null);
    try {
      await this.api.post(`/account/mfa/${f.id}/remove`);
      this.saved.saved(this.a.factorRemoved);
      await this.load();
    } catch (e) {
      this.mfaError.set(e as ApiError);
    }
  }

  /** C-02: add a passkey (signed-in session): options, the browser prompt, confirm with the name; codes shown once if issued. */
  async addPasskey(): Promise<void> {
    if (this.busyPasskey()) return;
    this.busyPasskey.set(true);
    this.mfaError.set(null);
    this.passkeyNotice.set(null);
    try {
      const o = await this.api.post<{ options: Record<string, unknown>; challengeToken: string }>('/account/mfa/passkey/register/options', {});
      let credential: PublicKeyCredential | null;
      try {
        credential = (await navigator.credentials.create({ publicKey: creationOptions(o.options) })) as PublicKeyCredential | null;
      } catch {
        credential = null;
      }
      if (!credential) {
        this.passkeyNotice.set(this.a.passkeyCancelled);
        return;
      }
      const r = await this.api.post<{ factorId: string; recoveryCodes: string[] | null }>('/account/mfa/passkey/register/confirm', {
        challengeToken: o.challengeToken, attestation: attestationJson(credential), label: this.passkeyName.trim() || null,
      });
      this.newCodes.set(r.recoveryCodes && r.recoveryCodes.length ? r.recoveryCodes : null);
      this.passkeyName = '';
      this.saved.saved(this.a.passkeyAdded);
      await this.load();
    } catch (e) {
      this.mfaError.set(e as ApiError);
    } finally {
      this.busyPasskey.set(false);
    }
  }


  async revoke(id: string): Promise<void> {
    await this.api.post(`/account/sessions/${id}/revoke`);
    await this.load();
  }
}
