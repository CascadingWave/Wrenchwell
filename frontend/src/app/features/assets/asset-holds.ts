import { ChangeDetectionStrategy, Component, computed, inject, input, output, signal } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Api } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { DirtyTracker } from '../../shell/dirty';
import { Saved } from '../../shell/feedback';
import { StatusBadge } from '../../shell/table/status-badge';
import { whenIn } from '../records/common';
import { OperationIds, sentence } from '../identity/r4-models';
import { AssetHold, LookupItem } from './models';

/** Run 9 R5 (PEN-37) words of the Holds card and the holds list (lazy chunks only; the initial bundle is at its budget). */
export const HOLD_TEXT = {
  title: 'Holds', none: 'No open holds on this asset.', place: 'Place hold', restore: 'Restore', clear: 'Clear', cancel: 'Cancel',
  reason: 'Reason', chooseReason: 'Choose a reason', note: 'Note', downtime: 'Counts as downtime', downtimeHint: 'The hold is added to the derived downtime of the asset.',
  override: 'Override reason', overrideHint: 'Only where the hold reason allows an override; otherwise the hold is cleared through its certification.',
  req: 'Required', opt: 'Optional', reasonRequired: 'Choose the reason for the hold.', overrideRequired: 'Give the override reason.', saving: 'Saving...',
  noReasons: 'No hold reasons are configured. An administrator adds them to the configuration list "Hold reason".',
  statusNote: 'A hold does not change the asset status.', placed: 'Hold placed.', restored: 'Hold restored.', cleared: 'Hold cleared.',
  failed: 'The change was not saved. Try again.', started: 'Since {when}', allHolds: 'All holds', asOf: 'As of {when}', countsDowntime: 'counts as downtime',
  restoreName: 'Restore hold: {reason}', clearName: 'Clear hold: {reason}',
  certification: 'Certification', chooseCertification: 'Choose a certification', certificationRequired: 'Choose the certification that clears the hold.',
  certificationHint: 'The hold reason needs a passing certification of the hold to clear it.', loadingCertifications: 'Loading certifications...',
  noCertification: 'No passing certification of this hold is recorded, so it cannot be cleared yet. A certifier records one first (POST /api/v1/certifications with subject type hold and this hold), then the hold is cleared here.',
  states: { active: 'Active', restored_awaiting_signoff: 'Restored, awaiting sign-off', cleared: 'Cleared' } as Record<string, string>,
};

/** U1: a certification of a hold as GET /certifications/for-subject lists it (CertificationView, the fields the form shows). */
interface HoldCertification { id: string; outcome: string; certificationTypeLabel: string; certifiedAt: string; certifierName: string | null }
/** The outcomes that clear a hold (HoldService.PassingOutcomes). */
const PASSING = ['certified', 'repair_unnecessary'];

export const holdStateText = (s: string) => HOLD_TEXT.states[s] ?? s;
export const holdTone = (s: string) => (s === 'active' ? 'danger' : s === 'restored_awaiting_signoff' ? 'warning' : 'success') as 'danger' | 'warning' | 'success';

/** "45 min", "2 h", "3 d 4 h": the age of a hold from the server's whole minutes. */
export function holdAge(minutes: number | null | undefined): string {
  if (minutes === null || minutes === undefined || minutes < 0) return '';
  if (minutes < 60) return `${minutes} min`;
  const h = Math.floor(minutes / 60);
  if (h < 24) return `${h} h`;
  const d = Math.floor(h / 24);
  return h % 24 ? `${d} d ${h % 24} h` : `${d} d`;
}

/**
 * Run 9 R5 (PEN-37-AC1, PEN-31-AC8; D17): the Holds card of the asset detail. Everyone who sees the asset sees its open holds (reason, state,
 * since when); with assets.edit "Place hold" (form hold: reason from the lookups' holdReasons, note, counts as downtime; POST /holds with an
 * X-Client-Operation-Id) and "Restore" (with an X-Client-Operation-Id, K684 U2); with assets.approve "Clear" of a restored hold: where the
 * hold's clearanceRequired is true (K684 U1) the form reads GET /certifications/for-subject and offers the passing certifications of the hold
 * (none: a sentence naming how to record one, nothing posted); otherwise an override reason. The server's refusal sentence is shown as given.
 */
@Component({
  selector: 'ww-asset-holds',
  imports: [RouterLink, StatusBadge],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="ww-card" id="t-holds">
      <h2 id="t-holds-h" tabindex="-1">{{ s.title }}</h2>
      <p class="ww-hint">{{ s.statusNote }} @if (asOf()) { <span class="ww-asof">{{ asOfText() }}</span> }</p>
      @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
      @if (holds().length) {
        <ul>
          @for (h of holds(); track h.id) {
            <li><b>{{ h.reasonLabel }}</b> <ww-status-badge [label]="state(h.state)" [tone]="tone(h.state)" />
              <span class="ww-hint">{{ since(h) }}@if (h.countsAsDowntime) { , {{ s.countsDowntime }} }@if (h.reasonNote) { . {{ h.reasonNote }} }</span>
              @if (canEdit && h.state === 'active') {
                <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" [attr.aria-label]="named(s.restoreName, h)" (click)="restore(h)">{{ s.restore }}</button>
              }
              @if (canApprove && h.state === 'restored_awaiting_signoff') {
                <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" [attr.aria-label]="named(s.clearName, h)" (click)="startClear(h)">{{ s.clear }}</button>
              }
              @if (clearing() === h.id) {
                <form class="ww-form" data-ww-form="hold-clear" (submit)="$event.preventDefault(); clear(h)" novalidate>
                  @if (h.clearanceRequired) {
                    @if (certs(); as list) {
                      @if (list.length) {
                        <div class="ww-field" [class.is-invalid]="!!errors()['certification']"><label for="hold-c">{{ s.certification }} <span class="ww-req">{{ s.req }}</span></label>
                          <select class="ww-select" id="hold-c" name="hold-c" [value]="certId()" (change)="certId.set($any($event.target).value)" [attr.aria-invalid]="!!errors()['certification']" aria-describedby="hold-c-h hold-c-e">
                            <option value="">{{ s.chooseCertification }}</option>
                            @for (c of list; track c.id) { <option [value]="c.id">{{ certLabel(c) }}</option> }
                          </select>
                          <span class="ww-hint" id="hold-c-h">{{ s.certificationHint }}</span>
                          @if (errors()['certification']) { <span class="ww-error" id="hold-c-e">{{ errors()['certification'] }}</span> }</div>
                      } @else { <div class="ww-banner ww-banner--warning" role="status"><span class="ww-banner-ico" aria-hidden="true">&#9888;</span><p>{{ s.noCertification }}</p></div> }
                    } @else { <div role="status" class="ww-loading">{{ s.loadingCertifications }}</div> }
                  } @else {
                  <div class="ww-field" [class.is-invalid]="!!errors()['override']"><label for="hold-ov">{{ s.override }} <span class="ww-req">{{ s.req }}</span></label>
                    <textarea class="ww-textarea" id="hold-ov" name="hold-ov" maxlength="500" [value]="override()" (input)="override.set($any($event.target).value)" aria-describedby="hold-ov-h hold-ov-e"></textarea>
                    <span class="ww-hint" id="hold-ov-h">{{ s.overrideHint }}</span>
                    @if (errors()['override']) { <span class="ww-error" id="hold-ov-e">{{ errors()['override'] }}</span> }</div>
                  }
                  <div class="ww-formfoot">@if (!h.clearanceRequired || certs()?.length) { <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.clear }}</button> }
                    <button type="button" class="ww-btn" (click)="clearing.set(null)">{{ s.cancel }}</button></div>
                </form>
              }
            </li>
          }
        </ul>
      } @else { <p class="ww-muted">{{ s.none }}</p> }
      @if (canEdit) {
        @if (placing()) {
          <form class="ww-form" data-ww-form="hold" [attr.aria-label]="s.place" (submit)="$event.preventDefault(); place()" novalidate>
            <div class="ww-field" [class.is-invalid]="!!errors()['reason']"><label for="hold-r">{{ s.reason }} <span class="ww-req">{{ s.req }}</span></label>
              <select class="ww-select" id="hold-r" name="hold-r" [value]="reasonId()" (change)="reasonId.set($any($event.target).value)" [attr.aria-invalid]="!!errors()['reason']" aria-describedby="hold-r-e">
                <option value="">{{ s.chooseReason }}</option>
                @for (r of reasonOptions(); track r.id) { <option [value]="r.id">{{ r.label }}</option> }
              </select>
              @if (!reasonOptions().length) { <span class="ww-hint">{{ s.noReasons }}</span> }
              @if (errors()['reason']) { <span class="ww-error" id="hold-r-e">{{ errors()['reason'] }}</span> }</div>
            <div class="ww-field"><label for="hold-n">{{ s.note }} <span class="ww-req">{{ s.opt }}</span></label>
              <textarea class="ww-textarea" id="hold-n" name="hold-n" maxlength="1000" [value]="note()" (input)="note.set($any($event.target).value)"></textarea></div>
            <div class="ww-field"><div class="ww-check"><input type="checkbox" id="hold-d" name="hold-d" [checked]="downtime()" (change)="downtime.set($any($event.target).checked)" aria-describedby="hold-d-h" />
              <label for="hold-d">{{ s.downtime }}</label></div><span class="ww-hint" id="hold-d-h">{{ s.downtimeHint }}</span></div>
            @if (busy()) { <div role="status" class="ww-loading">{{ s.saving }}</div> }
            <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.place }}</button>
              <button type="button" class="ww-btn" (click)="closeForm()">{{ s.cancel }}</button></div>
          </form>
        } @else {
          <div class="ww-actions"><button type="button" class="ww-btn" (click)="openForm()">{{ s.place }}</button></div>
        }
      }
      <p><a class="ww-rec" routerLink="/holds">{{ s.allHolds }}</a></p>
    </section>
  `,
})
export class AssetHoldsCard {
  readonly assetId = input.required<string>();
  readonly holds = input<AssetHold[]>([]);
  readonly reasons = input<LookupItem[]>([]);
  readonly zone = input('UTC');
  readonly asOf = input<string | null | undefined>(null);
  /** The asset changed (a hold placed, restored or cleared): the page reads the asset again. */
  readonly changed = output<void>();

  readonly s = HOLD_TEXT;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly saved = inject(Saved);
  private readonly ops = new OperationIds();
  readonly canEdit = this.session.can('assets.edit');
  readonly canApprove = this.session.can('assets.approve');

  readonly placing = signal(false);
  readonly clearing = signal<string | null>(null);
  readonly reasonId = signal('');
  readonly note = signal('');
  readonly downtime = signal(false);
  readonly override = signal('');
  /** U1: the passing certifications of the hold being cleared (null while loading). */
  readonly certs = signal<HoldCertification[] | null>(null);
  readonly certId = signal('');
  readonly errors = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly reasonOptions = computed(() => (this.reasons() ?? []).filter((r) => r.active));

  state = holdStateText;
  tone = holdTone;
  since = (h: AssetHold) => fmt(this.s.started, { when: whenIn(h.startedAt, this.zone()) });
  asOfText = () => fmt(this.s.asOf, { when: whenIn(this.asOf(), this.zone()) });
  named = (t: string, h: AssetHold) => fmt(t, { reason: h.reasonLabel });

  openForm(): void {
    this.errors.set({});
    this.failure.set(null);
    this.reasonId.set('');
    this.note.set('');
    this.downtime.set(false);
    this.placing.set(true);
  }

  closeForm(): void {
    this.dirty.clear('hold');
    this.placing.set(false);
  }

  async place(): Promise<void> {
    if (this.busy()) return;
    this.failure.set(null);
    if (!this.reasonId()) {
      this.errors.set({ reason: this.s.reasonRequired });
      return;
    }
    this.errors.set({});
    const body = {
      targetKind: 'asset', targetId: this.assetId(), reasonValueId: this.reasonId(), reasonNote: this.note().trim() || null, source: 'manual', sourceRefId: null,
      expectedEndOn: null, countsAsDowntime: this.downtime(),
    };
    await this.write(() => this.ops.run('place', (headers) => this.api.post('/holds', body, headers)), this.s.placed, () => {
      this.dirty.clear('hold');
      this.placing.set(false);
    });
  }

  async restore(h: AssetHold): Promise<void> {
    if (this.busy()) return;
    await this.write(() => this.ops.run(`restore-${h.id}`, (headers) => this.api.post(`/holds/${h.id}/restore`, {}, headers)), this.s.restored);
  }

  certLabel = (c: HoldCertification) => `${c.certificationTypeLabel}, ${whenIn(c.certifiedAt, this.zone())}${c.certifierName ? `, ${c.certifierName}` : ''}`;

  async startClear(h: AssetHold): Promise<void> {
    this.errors.set({});
    this.failure.set(null);
    this.override.set('');
    this.certId.set('');
    this.certs.set(null);
    this.clearing.set(h.id);
    if (!h.clearanceRequired) return;
    try {
      const res = await this.api.get<{ items: HoldCertification[] }>('/certifications/for-subject', { subjectType: 'hold', subjectId: h.id });
      if (this.clearing() !== h.id) return;
      const passing = (res.items ?? []).filter((c) => PASSING.includes(c.outcome));
      this.certs.set(passing);
      if (passing.length === 1) this.certId.set(passing[0].id);
    } catch (x) {
      this.certs.set([]);
      this.failure.set(sentence(x, this.s.failed));
    }
  }

  async clear(h: AssetHold): Promise<void> {
    if (this.busy()) return;
    let body: { certificationId: string | null; overrideReason: string | null };
    if (h.clearanceRequired) {
      if (!this.certs()?.length) return;
      if (!this.certId()) {
        this.errors.set({ certification: this.s.certificationRequired });
        return;
      }
      body = { certificationId: this.certId(), overrideReason: null };
    } else {
      if (!this.override().trim()) {
        this.errors.set({ override: this.s.overrideRequired });
        return;
      }
      body = { certificationId: null, overrideReason: this.override().trim() };
    }
    this.errors.set({});
    await this.write(() => this.ops.run(`clear-${h.id}`, (headers) => this.api.post(`/holds/${h.id}/clear`, body, headers)), this.s.cleared, () => {
      this.dirty.clear('hold-clear');
      this.clearing.set(null);
    });
  }

  private async write(call: () => Promise<unknown>, done: string, after?: () => void): Promise<void> {
    this.busy.set(true);
    this.failure.set(null);
    try {
      await call();
      after?.();
      this.saved.saved(done);
      this.changed.emit();
    } catch (x) {
      this.failure.set(sentence(x, this.s.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
