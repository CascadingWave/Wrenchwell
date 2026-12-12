import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Saved } from '../../shell/feedback';
import { StateBanner } from '../../shell/ui';
import { ExactPipe, FriendlyPipe } from '../../shell/when';
import { WoDialog } from '../work-orders/dialog';
import { DEV_FORMS, SyncConflict, fieldWord, reasonError, refusal, valueText } from './dev-models';

/**
 * scr-dev-conflicts (/admin/devices/conflicts; MOB-09-R8, D11; K8-50 child route under work_orders.edit): the open same-field conflicts
 * between a technician and the office for the planner to resolve - the work order number (K8-62(7)), the field, both values and who raised it.
 * Resolve keeps the technician value or the office value with a reason (3 to 500 characters); the device value stays in the record whatever the
 * choice (the server keeps it).
 */
@Component({
  selector: 'ww-dev-conflicts',
  imports: [RouterLink, StateBanner, WoDialog, FriendlyPipe, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol>@if (canDevices) { <li><a routerLink="/admin/devices">Devices</a></li> }<li aria-current="page">Sync conflicts</li></ol></nav>
    <div class="ww-pagehead"><div><h1>Sync conflicts</h1><p class="ww-sub">Same-field conflicts between a technician and the office, for the planner to resolve.</p></div></div>
    @if (error(); as e) {
      <ww-state [error]="e" what="conflicts" whatData="Conflicts" (retry)="load()" />
    } @else if (items(); as all) {
      @if (open().length) {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">Open conflicts</caption>
          <thead><tr><th scope="col">Record</th><th scope="col">Field</th><th scope="col">Technician value</th><th scope="col">Office value</th>
            <th scope="col">Waiting since</th><th scope="col"><span class="ww-sr">Action</span></th></tr></thead>
          <tbody>@for (c of open(); track c.id) {
            <tr><th scope="row">{{ record(c) }}</th><td>{{ field(c.field) }}</td>
              <td>{{ value(c.deviceValue) }} <span class="ww-hint">({{ c.raisedByName ?? 'technician' }})</span></td><td>{{ value(c.serverValue) }}</td>
              <td><time [attr.datetime]="c.raisedAt" [title]="c.raisedAt | exact">{{ c.raisedAt | friendly }}</time></td>
              <td><button class="ww-btn ww-btn-sm" type="button" [attr.aria-label]="'Resolve ' + record(c) + ' ' + field(c.field)" (click)="resolve(c)">Resolve</button></td></tr>
          }</tbody></table>
          <div class="ww-listfoot"><span role="status">{{ open().length }} open conflicts</span><span>Technician-owned fields are never overwritten</span></div></div>
      } @else {
        <div class="ww-empty"><h2>No open conflicts</h2><p>Conflicts appear when the office and a technician change the same field.</p></div>
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">Loading conflicts</div></div>
    }
    @if (resolving(); as c) {
      <ww-wo-dialog [heading]="record(c) + ' ' + field(c.field).toLowerCase()" (dismissed)="close()">
        <form class="ww-form" [attr.data-ww-form]="forms.resolve" (submit)="$event.preventDefault(); submit(c)" novalidate>
          <fieldset class="ww-fieldset"><legend>Keep</legend>
            <div class="ww-radio"><input type="radio" id="dev-cf-device" name="dev-cf" value="device" [checked]="choice() === 'device'" (change)="choice.set('device')" />
              <label for="dev-cf-device">Technician value: {{ value(c.deviceValue) }}</label></div>
            <div class="ww-radio"><input type="radio" id="dev-cf-server" name="dev-cf" value="server" [checked]="choice() === 'server'" (change)="choice.set('server')" />
              <label for="dev-cf-server">Office value: {{ value(c.serverValue) }}</label></div>
          </fieldset>
          <div class="ww-field" [class.is-invalid]="!!reasonErr()"><label for="dev-cf-reason">Reason (required)</label>
            <input class="ww-input" id="dev-cf-reason" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)"
              [attr.aria-invalid]="reasonErr() ? 'true' : null" [attr.aria-describedby]="reasonErr() ? 'dev-cf-reason-e' : null">
            @if (reasonErr(); as re) { <span class="ww-error" id="dev-cf-reason-e">{{ re }}</span> }</div>
          @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ f }}</p></div></div> }
          <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="close()">Cancel</button>
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">Resolve</button></div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class DevConflicts implements OnInit {
  readonly forms = DEV_FORMS;
  private readonly api = inject(Api);
  private readonly saved = inject(Saved);
  private readonly dirty = inject(DirtyTracker);
  readonly canDevices = inject(Session).can('devices.view');
  readonly items = signal<SyncConflict[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly resolving = signal<SyncConflict | null>(null);
  readonly choice = signal<'device' | 'server'>('device');
  readonly reason = signal('');
  readonly reasonErr = signal<string | null>(null);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly open = computed(() => (this.items() ?? []).filter((c) => c.status === 'open'));
  readonly field = fieldWord;
  readonly value = valueText;

  record(c: SyncConflict): string {
    return c.workOrderNumber || fieldWord(c.recordType);
  }

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.items.set((await this.api.get<{ items: SyncConflict[] }>('/sync-conflicts')).items);
    } catch (e) {
      this.items.set(null);
      this.error.set(e as ApiError);
    }
  }

  resolve(c: SyncConflict): void {
    this.choice.set('device');
    this.reason.set('');
    this.reasonErr.set(null);
    this.failure.set(null);
    this.resolving.set(c);
  }

  close(): void {
    this.resolving.set(null);
    this.dirty.clear(DEV_FORMS.resolve);
  }

  async submit(c: SyncConflict): Promise<void> {
    if (this.busy()) return;
    const err = reasonError(this.reason());
    this.reasonErr.set(err);
    if (err) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      await this.api.post(`/sync-conflicts/${encodeURIComponent(c.id)}/resolve`, { choice: this.choice(), reason: this.reason().trim() });
      this.close();
      this.saved.saved(`Conflict on ${this.record(c)} resolved.`);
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
