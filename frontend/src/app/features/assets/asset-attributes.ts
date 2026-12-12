import { ChangeDetectionStrategy, Component, OnInit, inject, input, signal } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { pk } from '../../core/strings/pack-records';
import { DirtyTracker } from '../../shell/dirty';
import { Saved } from '../../shell/feedback';
import { StateBanner } from '../../shell/ui';
import { ExactPipe, FriendlyPipe } from '../../shell/when';
import { WoDialog } from '../work-orders/dialog';
import { CLIENT_OPERATION_HEADER } from '../work-orders/client-id';
import { decimalError, itemsOf, messageOf, operationId } from '../pack-records/pack-models';

/** An attribute value in force on the asset (GET /assets/{id}/attributes; PEN-17). */
export interface AttributeRow {
  id?: string;
  code: string;
  label: string | null;
  valueType?: string | null;
  scale?: number | null;
  protected?: boolean;
  value: string | null;
  effectiveFrom: string | null;
  editKind: string | null;
  reason: string | null;
  recordedByName?: string | null;
}

/** One row of an attribute's history (oldest first; a correction carries supersedesId and its reason). */
export interface AttributeHistoryRow {
  id: string;
  value: string | null;
  effectiveFrom: string;
  editKind: string;
  reason: string | null;
  supersedesId: string | null;
  recordedByName?: string | null;
  recordedAt: string;
}

type Ask = { kind: 'changed' | 'correct'; row: AttributeRow } | null;

/**
 * The Attributes tab of scr-ast-asset-detail (PEN-17; Functional Spec Pack enablement R2 section 6): each attribute's value in force with the
 * date it applies from, its kind (changed or corrected) and reason; "Changed on" records a new value from a date, "Correct (was wrong from
 * the start)" replaces a wrong value from its own date with a reason (the old row stays in the history). assets.view to read, assets.edit
 * to change; a protected attribute is set by a person only (the API refuses any other actor).
 */
@Component({
  selector: 'ww-asset-attributes',
  imports: [StateBanner, WoDialog, FriendlyPipe, ExactPipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.at-dialog .ww-input,.at-dialog .ww-textarea{width:100%;max-width:100%;box-sizing:border-box}.at-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2)}`],
  template: `
    <div class="ww-card" id="t-attributes">
      <h2 id="t-attributes-h" tabindex="-1">{{ s.title }}</h2>
      <p class="ww-hint">{{ s.intro }}</p>
      @if (!canEdit()) { <p class="ww-asof"><span class="ww-chip ww-chip--neutral">{{ s.viewOnly }}</span></p> }
      @if (notice()) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ notice() }}</p></div> }
      <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
      @if (rows(); as list) {
        @if (list.length) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
            <thead><tr><th scope="col">{{ s.attribute }}</th><th scope="col">{{ s.value }}</th><th scope="col">{{ s.effectiveFrom }}</th><th scope="col">{{ s.kind }}</th>
              <th scope="col">{{ s.reason }}</th><th scope="col">{{ s.actions }}</th></tr></thead>
            <tbody>@for (r of list; track r.code) {
              <tr><td>{{ name(r) }} @if (r.protected) { <span class="ww-chip ww-chip--neutral">{{ s.protectedNote }}</span> }</td>
                <td><span class="ww-num">{{ r.value ?? s.noValue }}</span></td><td>{{ r.effectiveFrom ?? c.dash }}</td><td>{{ kind(r.editKind) }}</td><td>{{ r.reason ?? c.dash }}</td>
                <td><div class="at-acts">
                  @if (canEdit()) {
                    <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="fmtText(s.changedOnFor, { label: name(r) })" (click)="open('changed', r)">{{ s.changedOn }}</button>
                    @if (r.value !== null && r.effectiveFrom) {
                      <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="fmtText(s.correctFor, { label: name(r) })" (click)="open('correct', r)">{{ s.correct }}</button>
                    }
                  }
                  <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="fmtText(s.historyFor, { label: name(r) })" [attr.aria-expanded]="historyOf() === r.code" (click)="toggleHistory(r)">{{ historyOf() === r.code ? s.hideHistory : s.history }}</button>
                </div></td></tr>
            }</tbody></table></div>
        } @else { <p class="ww-muted">{{ s.none }}</p> }
      } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
      @if (historyOf(); as code) {
        @if (history(); as h) {
          <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption>{{ fmtText(s.historyCaption, { label: labelOf(code) }) }}</caption>
            <thead><tr><th scope="col">{{ s.valueField }}</th><th scope="col">{{ s.effectiveFrom }}</th><th scope="col">{{ s.kind }}</th><th scope="col">{{ s.reason }}</th>
              <th scope="col">{{ s.recordedBy }}</th><th scope="col">{{ s.recordedAt }}</th></tr></thead>
            <tbody>@for (x of h; track x.id) {
              <tr><td><span class="ww-num">{{ x.value ?? c.dash }}</span></td><td>{{ x.effectiveFrom }}</td><td>{{ kind(x.editKind) }}</td><td>{{ x.reason ?? c.dash }}</td>
                <td>{{ x.recordedByName ?? c.dash }}</td><td><time [attr.datetime]="x.recordedAt" [title]="x.recordedAt | exact">{{ x.recordedAt | friendly }}</time></td></tr>
            }</tbody></table></div>
        } @else { <div class="ww-loading" role="status">{{ c.loading }}</div> }
      }
    </div>
    @if (asking(); as a) {
      @if (a.kind === 'changed') {
        <ww-wo-dialog [heading]="fmtText(s.changedTitle, { label: name(a.row) })" (dismissed)="dismiss('attr-changed')">
          <form data-ww-form="attr-changed" class="ww-form at-dialog" (submit)="$event.preventDefault(); post(a.row, 'changed')" novalidate>
            @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
            <div class="ww-field" [class.is-invalid]="err()['value']"><label for="at-value">{{ s.valueField }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="at-value" name="value" type="text" [attr.inputmode]="a.row.valueType === 'decimal' ? 'decimal' : null" maxlength="1000" [value]="value()"
                [attr.aria-invalid]="err()['value'] ? 'true' : null" [attr.aria-describedby]="err()['value'] ? 'at-value-e' : null" (input)="value.set($any($event.target).value)" />
              @if (err()['value']) { <span class="ww-error" id="at-value-e">{{ err()['value'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="err()['effectiveFrom']"><label for="at-from">{{ s.effectiveFrom }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="at-from" name="effectiveFrom" type="date" [value]="from()" [attr.aria-invalid]="err()['effectiveFrom'] ? 'true' : null"
                [attr.aria-describedby]="err()['effectiveFrom'] ? 'at-from-e' : null" (input)="from.set($any($event.target).value)" />
              @if (err()['effectiveFrom']) { <span class="ww-error" id="at-from-e">{{ err()['effectiveFrom'] }}</span> }</div>
            <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss('attr-changed')">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.save }}</button></div>
          </form>
        </ww-wo-dialog>
      } @else {
        <ww-wo-dialog [heading]="fmtText(s.correctTitle, { label: name(a.row) })" [intro]="fmtText(s.correctIntro, { date: a.row.effectiveFrom ?? '' })" (dismissed)="dismiss('attr-correct')">
          <form data-ww-form="attr-correct" class="ww-form at-dialog" (submit)="$event.preventDefault(); post(a.row, 'correction')" novalidate>
            @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
            <p><b>{{ s.correctedDate }}:</b> {{ a.row.effectiveFrom }}</p>
            <div class="ww-field" [class.is-invalid]="err()['value']"><label for="at-cvalue">{{ s.valueField }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="at-cvalue" name="value" type="text" [attr.inputmode]="a.row.valueType === 'decimal' ? 'decimal' : null" maxlength="1000" [value]="value()"
                [attr.aria-invalid]="err()['value'] ? 'true' : null" [attr.aria-describedby]="err()['value'] ? 'at-cvalue-e' : null" (input)="value.set($any($event.target).value)" />
              @if (err()['value']) { <span class="ww-error" id="at-cvalue-e">{{ err()['value'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="err()['reason']"><label for="at-reason">{{ s.reason }} <span class="ww-req">{{ c.req }}</span></label>
              <textarea class="ww-textarea" id="at-reason" name="reason" rows="3" maxlength="1000" [value]="reason()" [attr.aria-invalid]="err()['reason'] ? 'true' : null"
                [attr.aria-describedby]="err()['reason'] ? 'at-reason-e' : null" (input)="reason.set($any($event.target).value)"></textarea>
              @if (err()['reason']) { <span class="ww-error" id="at-reason-e">{{ err()['reason'] }}</span> }</div>
            <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="dismiss('attr-correct')">{{ c.cancel }}</button>
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.saveCorrection }}</button></div>
          </form>
        </ww-wo-dialog>
      }
    }
  `,
})
export class AssetAttributesSection implements OnInit {
  readonly s = pk.attrs;
  readonly c = pk.common;
  readonly assetId = input.required<string>();
  readonly canEdit = input(false);
  private readonly api = inject(Api);
  private readonly dirty = inject(DirtyTracker);
  private readonly saved = inject(Saved);
  readonly rows = signal<AttributeRow[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  readonly historyOf = signal<string | null>(null);
  readonly history = signal<AttributeHistoryRow[] | null>(null);
  readonly asking = signal<Ask>(null);
  readonly value = signal('');
  readonly from = signal('');
  readonly reason = signal('');
  readonly err = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly notice = signal<string | null>(null);
  readonly busy = signal(false);
  /** One attempt keeps its operation id, so a retry after a lost answer never records the value twice. */
  private op: string | null = null;
  fmtText = fmt;
  name = (r: AttributeRow) => r.label ?? r.code;
  labelOf = (code: string) => this.rows()?.find((r) => r.code === code)?.label ?? code;
  kind = (k: string | null) => (k === 'correction' ? this.s.correction : k === 'changed' ? this.s.changed : this.c.dash);

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.rows.set(itemsOf<AttributeRow>(await this.api.get<unknown>(`/assets/${this.assetId()}/attributes`)));
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }

  async toggleHistory(r: AttributeRow): Promise<void> {
    if (this.historyOf() === r.code) {
      this.historyOf.set(null);
      return;
    }
    this.historyOf.set(r.code);
    this.history.set(null);
    try {
      this.history.set(itemsOf<AttributeHistoryRow>(await this.api.get<unknown>(`/assets/${this.assetId()}/attributes/${encodeURIComponent(r.code)}/history`)));
    } catch (e) {
      this.error.set(e as ApiError);
      this.historyOf.set(null);
    }
  }

  open(kind: 'changed' | 'correct', row: AttributeRow): void {
    this.value.set('');
    this.from.set('');
    this.reason.set('');
    this.err.set({});
    this.failure.set(null);
    this.notice.set(null);
    this.op = null;
    this.asking.set({ kind, row });
  }

  dismiss(key: string): void {
    this.dirty.clear(key);
    this.asking.set(null);
  }

  async post(row: AttributeRow, editKind: 'changed' | 'correction'): Promise<void> {
    const e: Record<string, string> = {};
    const v = this.value().trim();
    const label = this.name(row);
    if (!v) e['value'] = this.s.valueRequired;
    else if (row.valueType === 'decimal') {
      const x = decimalError(v, label, row.scale ?? null, true);
      if (x) e['value'] = x;
    }
    const from = editKind === 'correction' ? (row.effectiveFrom ?? '') : this.from();
    if (!from) e['effectiveFrom'] = this.s.dateRequired;
    const reason = this.reason().trim();
    if (editKind === 'correction') {
      if (!reason) e['reason'] = this.s.reasonRequired;
      else if (reason.length < 10) e['reason'] = this.s.reasonShort;
    }
    this.err.set(e);
    if (Object.keys(e).length || this.busy()) return;
    const key = editKind === 'correction' ? 'attr-correct' : 'attr-changed';
    this.busy.set(true);
    this.failure.set(null);
    this.op ??= operationId();
    try {
      await this.api.post(`/assets/${this.assetId()}/attributes/${encodeURIComponent(row.code)}`,
        { value: v, effectiveFrom: from, editKind, reason: editKind === 'correction' ? reason : null }, { [CLIENT_OPERATION_HEADER]: this.op });
      this.op = null;
      this.dirty.clear(key);
      this.asking.set(null);
      this.saved.saved(editKind === 'correction' ? this.s.corrected : this.s.saved);
      if (this.historyOf() === row.code) this.historyOf.set(null);
      await this.load();
    } catch (x) {
      const ex = x as ApiError;
      if (ex.status && ex.status < 500) this.op = null;
      if (ex.kind === 'validation' && Object.keys(ex.fieldErrors()).length) this.err.set(ex.fieldErrors());
      this.failure.set(messageOf(x, this.s.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
