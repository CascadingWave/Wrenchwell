import { ChangeDetectionStrategy, Component, OnInit, inject, input, signal } from '@angular/core';
import { FormsModule } from '@angular/forms';
import { DomSanitizer, SafeUrl } from '@angular/platform-browser';
import { MAT_DIALOG_DATA, MatDialog, MatDialogModule, MatDialogRef } from '@angular/material/dialog';
import { firstValueFrom } from 'rxjs';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { lbl } from '../../core/strings/labels';
import { when } from '../records/common';
import { ConfirmDialog, ConfirmData, StateBanner } from '../../shell/ui';
import { BadgeIssued, BadgeView, badgeHtml, printHtml, svgDataUri } from './models';

interface PinDialogData {
  title: string;
  body: string;
  confirmLabel: string;
}

/** PIN entry for Issue badge and Reset PIN: PIN, confirmation and an optional reason. The PIN policy is enforced by the server. */
@Component({
  selector: 'ww-pin-dialog',
  imports: [MatDialogModule, FormsModule],
  template: `
    <h2 mat-dialog-title>{{ data.title }}</h2>
    <mat-dialog-content>
      <p>{{ data.body }}</p>
      <div class="ww-field" [class.is-invalid]="tried() && !pin"><label for="pd-pin">{{ a.newPin }} <span class="ww-req">{{ c.req }}</span></label>
        <input class="ww-input" id="pd-pin" type="password" inputmode="numeric" autocomplete="new-password" maxlength="12" [(ngModel)]="pin" aria-describedby="pd-pin-h" />
        <span class="ww-hint" id="pd-pin-h">{{ b.pinHint }}</span></div>
      <div class="ww-field" [class.is-invalid]="tried() && pin !== confirm"><label for="pd-confirm">{{ a.confirmPin }} <span class="ww-req">{{ c.req }}</span></label>
        <input class="ww-input" id="pd-confirm" type="password" inputmode="numeric" autocomplete="new-password" maxlength="12" [(ngModel)]="confirm"
          [attr.aria-describedby]="tried() && pin !== confirm ? 'pd-confirm-e' : null" />
        @if (tried() && pin !== confirm) { <span class="ww-error" id="pd-confirm-e">{{ a.pinMismatch }}</span> }</div>
      <div class="ww-field"><label for="pd-reason">{{ a.reasonOpt }} <span class="ww-req">{{ c.opt }}</span></label>
        <input class="ww-input" id="pd-reason" maxlength="500" [(ngModel)]="reason" /></div>
    </mat-dialog-content>
    <mat-dialog-actions align="end">
      <button type="button" class="ww-btn" mat-dialog-close>{{ c.cancel }}</button>
      <button type="button" class="ww-btn ww-btn--primary" (click)="ok()">{{ data.confirmLabel }}</button>
    </mat-dialog-actions>
  `,
})
export class PinDialog {
  readonly a = lbl.badgeAdmin;
  readonly b = lbl.badge;
  readonly c = lbl.common;
  readonly data = inject<PinDialogData>(MAT_DIALOG_DATA);
  private readonly ref = inject(MatDialogRef<PinDialog>);
  readonly tried = signal(false);
  pin = '';
  confirm = '';
  reason = '';

  ok(): void {
    this.tried.set(true);
    if (!this.pin || this.pin !== this.confirm) return;
    this.ref.close({ pin: this.pin, reason: this.reason.trim() || null });
  }
}

/**
 * The Badge and PIN section of scr-idn-user-detail (PLT-53): status, Issue badge (with PIN; the code is shown once to
 * print), Revoke badge (reason), Reset PIN (also unlocks), Print badge (the QR from the server's label rendering).
 */
@Component({
  selector: 'ww-badge-admin',
  imports: [StateBanner, MatDialogModule],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="ww-card" id="t-badge" aria-labelledby="t-badge-h">
      <h2 id="t-badge-h">{{ a.title }}</h2>
      @if (error(); as e) {
        @if (e.kind === 'validation') {
          <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ fieldText(e) }}</p></div>
        } @else { <ww-state [error]="e" what="badge" whatData="Badge" (retry)="load()" /> }
      }
      @if (notice()) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ notice() }}</p></div> }
      @if (badge(); as b) {
        <dl class="ww-kv">
          <dt>{{ a.token }}</dt><dd><span class="ww-chip" [class]="'ww-chip ww-chip--' + tone(b)">{{ chip(b) }}</span> {{ a.opaque }}</dd>
          <dt>{{ a.issued }}</dt><dd>{{ b.issuedAt ? at(b.issuedAt) : c.dash }}</dd>
          <dt>{{ a.revoked }}</dt><dd>{{ b.revokedAt ? at(b.revokedAt) + (b.revokeReason ? ' - ' + b.revokeReason : '') : a.notRevoked }}</dd>
          <dt>{{ a.pinLabel }}</dt><dd>@if (b.pinSet) { <span class="ww-chip ww-chip--success">{{ a.pinSet }}</span> {{ a.neverShown }} } @else { {{ c.dash }} }
            @if (b.lockedUntil) { <span class="ww-chip ww-chip--danger">{{ lockedText(b) }}</span> }</dd>
        </dl>
        @if (!b.eligible) { <p class="ww-hint">{{ ineligibleText(b) }}</p> }
        @if (canAdmin) {
          <div class="ww-actions">
            @if (b.eligible) { <button type="button" class="ww-btn" (click)="issue()">{{ b.status === 'none' || b.status === 'revoked' ? a.issue : a.reissue }}</button> }
            @if (b.status === 'issued' || b.status === 'locked') {
              <button type="button" class="ww-btn ww-btn--danger" (click)="revoke()">{{ a.revoke }}</button>
              <button type="button" class="ww-btn" (click)="resetPin()">{{ a.resetPin }}</button>
            }
          </div>
        }
      }
      @if (issued(); as i) {
        <div class="ww-card" data-testid="badge-issued">
          <h3>{{ a.issuedTitle }}</h3><p>{{ a.issuedBody }}</p>
          <img [src]="qr()" [alt]="qrAlt(i)" width="160" height="160" style="width:160px;height:160px" />
          <dl class="ww-kv"><dt>{{ a.code }}</dt><dd class="ww-mono">{{ i.code }}</dd></dl>
          <div class="ww-actions"><button type="button" class="ww-btn ww-btn--primary" (click)="print(i)">{{ a.print }}</button>
            <button type="button" class="ww-btn" (click)="issued.set(null)">{{ a.done }}</button></div>
        </div>
      }
      <p class="ww-hint">{{ a.hint }}</p>
    </section>
  `,
})
export class BadgeAdminSection implements OnInit {
  readonly a = lbl.badgeAdmin;
  readonly c = lbl.common;
  readonly userId = input.required<string>();
  readonly userName = input.required<string>();
  private readonly api = inject(Api);
  private readonly dialog = inject(MatDialog);
  private readonly sanitizer = inject(DomSanitizer);
  readonly canAdmin = inject(Session).can('users.administer');
  readonly badge = signal<BadgeView | null>(null);
  readonly issued = signal<BadgeIssued | null>(null);
  readonly qr = signal<SafeUrl>('');
  readonly error = signal<ApiError | null>(null);
  readonly notice = signal<string | null>(null);

  async ngOnInit(): Promise<void> {
    await this.load();
  }

  at = (v: string) => when(v);
  fieldText = (e: ApiError) => Object.values(e.fieldErrors()).join(' ') || (e.problem?.detail ?? '');
  qrAlt = (i: BadgeIssued) => fmt(this.a.qrAlt, { name: i.userName });
  lockedText = (b: BadgeView) => fmt(this.a.lockedUntil, { time: when(b.lockedUntil) });
  ineligibleText = (b: BadgeView) => fmt(this.a.ineligible, { reason: b.ineligibleReason ?? '' });
  tone = (b: BadgeView) => ({ issued: 'success', revoked: 'neutral', locked: 'danger', none: 'neutral' })[b.status];
  chip = (b: BadgeView) => ({ issued: this.a.issuedChip, revoked: this.a.revokedChip, locked: this.a.lockedChip, none: this.a.noneChip })[b.status];

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.badge.set(await this.api.get<BadgeView>(`/users/${this.userId()}/badge`));
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }

  async issue(): Promise<void> {
    const r = await this.pinDialog(fmt(this.a.issueTitle, { name: this.userName() }), this.a.issueBody, this.a.issue);
    if (!r) return;
    await this.act(async () => {
      const issued = await this.api.post<BadgeIssued>(`/users/${this.userId()}/badge`, r);
      // the QR is the server's own SVG (label rendering), shown as an image so nothing in it can run
      this.qr.set(this.sanitizer.bypassSecurityTrustUrl(svgDataUri(issued.qrSvg)));
      this.issued.set(issued);
    });
  }

  async resetPin(): Promise<void> {
    const r = await this.pinDialog(fmt(this.a.resetTitle, { name: this.userName() }), this.a.resetBody, this.a.resetPin);
    if (r) await this.act(() => this.api.post(`/users/${this.userId()}/badge/pin`, r), this.a.saved);
  }

  async revoke(): Promise<void> {
    const data: ConfirmData = { title: fmt(this.a.revokeTitle, { name: this.userName() }), body: this.a.revokeBody, confirmLabel: this.a.revoke, danger: true,
      reasonLabel: this.a.reasonOpt, records: [this.userName()] };
    const reason = await firstValueFrom(this.dialog.open(ConfirmDialog, { data, width: '520px' }).afterClosed());
    if (typeof reason === 'string') await this.act(() => this.api.post(`/users/${this.userId()}/badge/revoke`, { reason }), this.a.saved);
  }

  print(i: BadgeIssued): void {
    printHtml(badgeHtml(i));
  }

  private async pinDialog(title: string, body: string, confirmLabel: string): Promise<{ pin: string; reason: string | null } | undefined> {
    return firstValueFrom(this.dialog.open(PinDialog, { data: { title, body, confirmLabel }, width: '480px' }).afterClosed());
  }

  private async act(call: () => Promise<unknown>, notice: string | null = null): Promise<void> {
    this.error.set(null);
    this.notice.set(null);
    try {
      await call();
      this.notice.set(notice);
      await this.load();
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }
}
