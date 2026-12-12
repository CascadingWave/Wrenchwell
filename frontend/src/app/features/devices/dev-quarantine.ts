import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Saved } from '../../shell/feedback';
import { StateBanner } from '../../shell/ui';
import { ExactPipe, FriendlyPipe } from '../../shell/when';
import { WoDialog } from '../work-orders/dialog';
import { DEV_FORMS, QuarantineItem, entryLabel, heldReasonWord, heldStatusWord, isFact, reasonError, refusal } from './dev-models';

/**
 * scr-dev-quarantine (/admin/devices/quarantine; MR8-21-AC2, MR8-15, D13): entries held from revoked devices or deactivated users, each
 * named by what it is (kind and record label, K8-62(7)), its author and its device. The list is devices.view (K8-50); Accept and Reject need
 * devices.administer and a reason (3 to 500 characters); the author of an entry never gets decide controls (another administrator decides).
 * Accept replays a technician-owned fact as the original user; anything else (a signature, a closeout) is recorded as reviewed and re-entered
 * by hand. The mockup's "Office corrections" tab has no server route and is not built (K8-62(9)).
 */
@Component({
  selector: 'ww-dev-quarantine',
  imports: [RouterLink, StateBanner, WoDialog, FriendlyPipe, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/admin/devices">Devices</a></li><li aria-current="page">Held entries</li></ol></nav>
    <div class="ww-pagehead"><div><h1>Held entries</h1><p class="ww-sub">Entries held from revoked devices or deactivated users. Each is accepted or rejected with a reason.</p></div></div>
    @if (error(); as e) {
      <ww-state [error]="e" what="held entries" whatData="Held entries" (retry)="load()" />
    } @else if (items(); as list) {
      @if (list.length) {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">Held entries</caption>
          <thead><tr><th scope="col">Entry</th><th scope="col">Author</th><th scope="col">From</th><th scope="col">Held since</th><th scope="col">Kind</th>
            <th scope="col">Status</th><th scope="col"><span class="ww-sr">Action</span></th></tr></thead>
          <tbody>@for (q of list; track q.id) {
            <tr><th scope="row">{{ label(q) }}</th><td>{{ q.userName ?? '-' }}@if (q.authorVerified === false) { <span class="ww-hint"> (author not verified)</span> }</td><td>{{ q.deviceName || 'Unnamed device' }} ({{ why(q.reasonCode) }})</td>
              <td><time [attr.datetime]="q.createdAt" [title]="q.createdAt | exact">{{ q.createdAt | friendly }}</time></td>
              <td>{{ fact(q.kind) ? 'Technician-owned' : 'Not replayed: re-entered by hand' }}</td>
              <td>{{ status(q.status) }}@if (q.decisionReason) { <span class="ww-hint">: {{ q.decisionReason }}</span> }</td>
              <td>@if (q.status === 'held' && canDecide) {
                @if (q.userId === me) { <span class="ww-hint">Your own entry: another administrator decides</span> }
                @else { <button class="ww-btn ww-btn-sm" type="button" [attr.aria-label]="'Review ' + label(q)" (click)="review(q)">Review</button> }
              }</td></tr>
          }</tbody></table>
          <div class="ww-listfoot"><span role="status">{{ heldCount() }} of {{ list.length }} entries held</span>
            @if (!canDecide) { <span>Accepting or rejecting needs the devices.administer permission</span> }</div></div>
      } @else {
        <div class="ww-empty"><h2>No held entries</h2><p>Entries from revoked devices or deactivated users appear here.</p></div>
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">Loading held entries</div></div>
    }
    @if (open(); as q) {
      <ww-wo-dialog [heading]="label(q)" intro="Accepting applies the entry as the original user with your name in the audit record. Your decision is logged." (dismissed)="close()">
        <dl class="ww-kv"><dt>Author</dt><dd>{{ q.userName ?? '-' }}@if (q.authorVerified === false) { <span class="ww-hint"> - author not verified: the person named never signed in on this device, so it was recorded as the device owner</span> }</dd><dt>Device</dt><dd>{{ q.deviceName || 'Unnamed device' }} ({{ why(q.reasonCode) }})</dd>
          <dt>Occurred at</dt><dd>@if (q.occurredAt) { {{ q.occurredAt | exact }} } @else { - }</dd><dt>Held since</dt><dd>{{ q.createdAt | exact }}</dd></dl>
        <form class="ww-form" [attr.data-ww-form]="forms.decision" (submit)="$event.preventDefault()" novalidate>
          <div class="ww-field" [class.is-invalid]="!!reasonErr()"><label for="dev-q-reason">Reason (required)</label>
            <input class="ww-input" id="dev-q-reason" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)"
              [attr.aria-invalid]="reasonErr() ? 'true' : null" [attr.aria-describedby]="reasonErr() ? 'dev-q-reason-e' : null">
            @if (reasonErr(); as re) { <span class="ww-error" id="dev-q-reason-e">{{ re }}</span> }</div>
          @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ f }}</p></div></div> }
          <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="close()">Cancel</button>
            <button type="button" class="ww-btn ww-btn--danger" [disabled]="busy()" (click)="decide(q, 'reject')">Reject</button>
            <button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="decide(q, 'accept')">{{ fact(q.kind) ? 'Accept: apply as ' + (q.userName ?? 'the author') : 'Accept as reviewed' }}</button></div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class DevQuarantine implements OnInit {
  readonly forms = DEV_FORMS;
  private readonly api = inject(Api);
  private readonly saved = inject(Saved);
  private readonly dirty = inject(DirtyTracker);
  private readonly session = inject(Session);
  readonly canDecide = this.session.can('devices.administer');
  readonly me = this.session.me()?.user.id ?? '';
  readonly items = signal<QuarantineItem[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly open = signal<QuarantineItem | null>(null);
  readonly reason = signal('');
  readonly reasonErr = signal<string | null>(null);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly heldCount = computed(() => (this.items() ?? []).filter((q) => q.status === 'held').length);
  readonly label = entryLabel;
  readonly status = heldStatusWord;
  readonly why = heldReasonWord;
  readonly fact = isFact;

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.items.set((await this.api.get<{ items: QuarantineItem[] }>('/devices/quarantine')).items);
    } catch (e) {
      this.items.set(null);
      this.error.set(e as ApiError);
    }
  }

  review(q: QuarantineItem): void {
    this.reason.set('');
    this.reasonErr.set(null);
    this.failure.set(null);
    this.open.set(q);
  }

  close(): void {
    this.open.set(null);
    this.dirty.clear(DEV_FORMS.decision);
  }

  async decide(q: QuarantineItem, verb: 'accept' | 'reject'): Promise<void> {
    if (this.busy()) return;
    const err = reasonError(this.reason());
    this.reasonErr.set(err);
    if (err) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      await this.api.post(`/devices/quarantine/${encodeURIComponent(q.id)}/${verb}`, { reason: this.reason().trim() });
      this.close();
      this.saved.saved(`${entryLabel(q)} ${verb === 'accept' ? 'accepted' : 'rejected'}.`);
      await this.load();
    } catch (e) {
      const field = (e as ApiError)?.fieldErrors?.()['reason'];
      if (field) this.reasonErr.set(field);
      else this.failure.set(refusal(e));
    } finally {
      this.busy.set(false);
    }
  }
}
