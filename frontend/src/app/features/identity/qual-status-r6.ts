import { ChangeDetectionStrategy, Component, effect, inject, input, output, signal, untracked } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { idnR6 } from '../../core/strings/identity-r6';
import { DirtyTracker } from '../../shell/dirty';
import { WoDialog } from '../work-orders/dialog';
import { OperationIds } from './r4-models';

/**
 * Run 14 R6 (REF-59; spec R6 sections 4.1, 6, 9): the suspend and reinstate dialog of one qualification and its status history list. The
 * server decides every rule (the transitions, the effective date window, the reason length, person-only types); a refusal is shown in its
 * words. Writes carry a client operation id (a replay answers the first body). Lazy: imported by the qualification section only.
 */

export interface StatusHistoryRow {
  id?: string; changeKind: string; status: string; certificateNumber: string | null; issuer?: string | null; effectiveOn: string; recordedAt: string;
  recordedBy?: string | null; recordedByName?: string | null; reason: string | null; enteredLater?: boolean; reconstructed?: boolean;
}

const siteToday = () => new Intl.DateTimeFormat('en-CA', { timeZone: 'America/Chicago', year: 'numeric', month: '2-digit', day: '2-digit' }).format(new Date());

/** The refusal of the server in words (its detail, else its title). */
const words = (x: unknown) => (x as ApiError)?.problem?.detail ?? (x as ApiError)?.problem?.title ?? (x as Error)?.message ?? '';

@Component({
  selector: 'ww-qual-status-dialog',
  imports: [WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <ww-wo-dialog [heading]="heading()" [intro]="action() === 'suspend' ? s.suspendIntro : s.reinstateIntro" (dismissed)="cancel()">
      <form data-ww-form="qual-status-r6" class="ww-form" (submit)="$event.preventDefault(); save()" novalidate>
        @if (err()) { <div class="ww-banner ww-banner--error" role="alert" data-testid="qual-error"><p>{{ err() }}</p></div> }
        <div class="ww-field"><label for="q-effective">{{ s.effectiveOn }}</label>
          <input class="ww-input" id="q-effective" type="date" [value]="effectiveOn()" (input)="effectiveOn.set($any($event.target).value)" aria-describedby="q-effective-h" />
          <span class="ww-hint" id="q-effective-h">{{ s.effectiveHint }}</span></div>
        <div class="ww-field"><label for="q-reason">{{ s.reason }} <span class="ww-req">{{ s.required }}</span></label>
          <textarea class="ww-textarea" id="q-reason" rows="3" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)"></textarea></div>
        <div class="ww-dialog-actions">
          <button type="button" class="ww-btn" (click)="cancel()">{{ s.cancel }}</button>
          <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.save }}</button>
        </div>
      </form>
    </ww-wo-dialog>
  `,
})
export class QualStatusDialog {
  readonly s = idnR6.status;
  readonly qualificationId = input.required<string>();
  readonly typeName = input('');
  readonly action = input.required<'suspend' | 'reinstate'>();
  /** True when the change was stored (the parent reloads); false on cancel. */
  readonly done = output<boolean>();
  private readonly api = inject(Api);
  private readonly dirty = inject(DirtyTracker);
  private readonly ops = new OperationIds();
  readonly effectiveOn = signal(siteToday());
  readonly reason = signal('');
  readonly busy = signal(false);
  readonly err = signal('');

  heading = () => fmt(this.action() === 'suspend' ? this.s.suspendTitle : this.s.reinstateTitle, { type: this.typeName() });

  async save(): Promise<void> {
    this.err.set('');
    const reason = this.reason().trim();
    if (reason.length < 10 || reason.length > 500) { this.err.set(this.s.reasonRequired); return; }
    this.busy.set(true);
    try {
      await this.ops.run('qual-status', (h) => this.api.post(`/qualifications/${this.qualificationId()}/${this.action()}`, { effectiveOn: this.effectiveOn() || null, reason }, h));
      this.dirty.clear('qual-status-r6'); // F1448: the stored change leaves no leave guard
      this.done.emit(true);
    } catch (x) {
      this.err.set(words(x) || this.s.refused);
    } finally { this.busy.set(false); }
  }

  cancel(): void {
    this.dirty.clear('qual-status-r6');
    this.done.emit(false);
  }
}

@Component({
  selector: 'ww-qual-status-history',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="ww-card" data-testid="qual-history" [attr.aria-labelledby]="'qsh-' + qualificationId()">
      <h3 [id]="'qsh-' + qualificationId()">{{ title() }}</h3>
      @if (err()) { <p class="ww-error" role="alert">{{ err() }}</p> }
      @if (rows(); as list) {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ title() }}</caption>
          <thead><tr><th scope="col">{{ s.change }}</th><th scope="col">{{ s.statusCol }}</th><th scope="col">{{ s.number }}</th><th scope="col">{{ s.effective }}</th>
            <th scope="col">{{ s.recorded }}</th><th scope="col">{{ s.reason }}</th></tr></thead>
          <tbody>
            @for (r of list; track $index) {
              <tr><td>{{ kind(r.changeKind) }}@if (r.reconstructed || r.changeKind === 'backfilled') { <br /><span class="ww-hint">{{ s.reconstructed }}</span> }</td>
                <td>{{ statusText(r.status) }}</td><td>{{ r.certificateNumber ?? s.dash }}</td><td>{{ r.effectiveOn }}</td>
                <td><time [attr.datetime]="r.recordedAt">{{ r.recordedAt.slice(0, 10) }}</time>@if (later(r)) { <span class="ww-chip ww-chip--warning">{{ s.enteredLater }}</span> }</td>
                <td>{{ r.reason ?? s.dash }}</td></tr>
            } @empty { <tr><td colspan="6">{{ s.none }}</td></tr> }
          </tbody></table></div>
      } @else if (!err()) { <div class="ww-loading" role="status">{{ s.loading }}</div> }
    </section>
  `,
})
export class QualStatusHistory {
  readonly s = idnR6.history;
  readonly qualificationId = input.required<string>();
  readonly typeName = input('');
  /** Bumped by the parent after a change so the list reads again. */
  readonly version = input(0);
  private readonly api = inject(Api);
  readonly rows = signal<StatusHistoryRow[] | null>(null);
  readonly err = signal('');

  title = () => fmt(this.s.title, { type: this.typeName() });
  kind = (k: string) => this.s.kinds[k] ?? k;
  statusText = (st: string) => this.s.statuses[st] ?? st;
  /** "entered later": recorded after its effective day (back-dated), as the server marks it or as the dates say. */
  later = (r: StatusHistoryRow) => r.enteredLater ?? r.recordedAt.slice(0, 10) > r.effectiveOn;

  constructor() {
    effect(() => {
      this.qualificationId();
      this.version();
      untracked(() => void this.load());
    });
  }

  async load(): Promise<void> {
    this.err.set('');
    try {
      const b = await this.api.get<StatusHistoryRow[] | { items: StatusHistoryRow[] }>(`/qualifications/${this.qualificationId()}/status-history`);
      this.rows.set(Array.isArray(b) ? b : (b?.items ?? []));
    } catch (x) { this.err.set(words(x)); }
  }
}
