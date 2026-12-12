import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { Session } from '../../core/session';
import { sg } from '../../core/strings/signing';
import { DirtyTracker } from '../../shell/dirty';
import { StateBanner } from '../../shell/ui';
import { WoDialog } from '../work-orders/dialog';
import { SlotRule, StepUpSetting, TypeRef, listOf, sentence } from './sig-models';

/**
 * scr-sig-slots (/admin/signing/slots; PEN-20, PEN-26, PEN-27, K525 pack_records.view): the signature slot rules of each record type of the
 * switched-on packs (slot, label, meaning, signer role, mode, exclusion sets, override flag, attestation flag, sign-only cap). Read only: the
 * slots come from the pack.
 */
@Component({
  selector: 'ww-sig-slots',
  imports: [StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="ww-pagehead"><div><h1>{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (list.length === 0) { <div class="ww-empty"><h2>{{ s.none }}</h2><p>{{ s.noneBody }}</p></div> }
      @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.type }}</th><th scope="col">{{ s.slot }}</th><th scope="col">{{ s.label }}</th><th scope="col">{{ s.meaning }}</th>
            <th scope="col">{{ s.role }}</th><th scope="col">{{ s.mode }}</th><th scope="col">{{ s.excluded }}</th><th scope="col">{{ s.override }}</th>
            <th scope="col">{{ s.attestation }}</th><th scope="col">{{ s.cap }}</th></tr></thead>
          <tbody>@for (r of list; track r.id) {
            <tr><td>{{ r.recordTypeName ?? r.recordTypeCode }}</td><td>{{ r.slotNo }}</td><td>{{ r.label }}</td><td>{{ r.meaning }}</td><td>{{ r.signerRole ?? c.dash }}</td>
              <td>{{ mode(r) }}</td><td>{{ r.excludedSets?.length ? r.excludedSets!.join(', ') : c.dash }}</td><td>{{ r.allowOverride ? c.yes : c.no }}</td>
              <td>{{ r.requireIdentityAttestation ? c.yes : c.no }}</td><td>{{ r.signOnlyMaxDays ?? c.dash }}</td></tr>
          }</tbody></table></div>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }
  `,
})
export class SlotRulesPage implements OnInit {
  readonly s = sg.slots;
  readonly c = sg.common;
  private readonly api = inject(Api);
  readonly rows = signal<SlotRule[] | null>(null);
  readonly error = signal<ApiError | null>(null);
  mode = (r: SlotRule) => (r.signerMode === 'group' ? `${this.s.group}${r.minSigners ? ` (${this.s.min.toLowerCase()} ${r.minSigners})` : ''}` : this.s.single);

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      const list = listOf<SlotRule>(await this.api.get<unknown>('/signing/slot-rules'));
      this.rows.set([...list].sort((a, b) => a.recordTypeCode.localeCompare(b.recordTypeCode) || a.slotNo - b.slotNo));
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }
}

/**
 * scr-sig-stepup (/admin/signing/step-up; PEN-21-AC6, K523, pack_records.administer): the step-up settings per record type, a draft form
 * (record type, mode, effective from, reason), Approve (never by the drafter: the server refuses with its sentence) and Withdraw (with a
 * reason). A draft row carries the banner "Draft: another administrator must approve".
 */
@Component({
  selector: 'ww-sig-stepup',
  imports: [StateBanner, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`.su-row{display:flex;flex-wrap:wrap;gap:var(--ww-s3);align-items:flex-end}.su-row > .ww-field{flex:1 1 200px;min-width:0}
    .su-acts{display:flex;flex-wrap:wrap;gap:var(--ww-s2)}`],
  template: `
    <div class="ww-pagehead"><div><h1>{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (notice(); as n) { <div class="ww-banner ww-banner--success" role="status"><span class="ww-banner-ico" aria-hidden="true">&#10003;</span><p>{{ n }}</p></div> }
    @if (actionError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><h2>{{ c.failed }}</h2><p>{{ f }}</p></div></div> }
    <ww-state [error]="error()" [what]="s.what" (retry)="load()" />
    @if (rows(); as list) {
      @if (list.length === 0) { <div class="ww-empty"><h2>{{ s.none }}</h2><p>{{ s.noneBody }}</p></div> }
      @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.type }}</th><th scope="col">{{ s.mode }}</th><th scope="col">{{ s.status }}</th><th scope="col">{{ s.from }}</th>
            <th scope="col">{{ s.reason }}</th><th scope="col">{{ s.by }}</th><th scope="col">{{ s.approvedBy }}</th><th scope="col">{{ s.actions }}</th></tr></thead>
          <tbody>@for (r of list; track r.id) {
            <tr><td>{{ typeName(r) }}</td><td>{{ modeLabel(r.stepUpMode) }}</td>
              <td>@if (r.status === 'draft') { <span class="ww-chip ww-chip--warning">{{ s.draft }}</span> } @else { {{ statusLabel(r.status) }} }</td>
              <td>{{ r.effectiveFrom }}</td><td>{{ r.reason }}</td><td>{{ r.draftedByName ?? c.dash }}</td><td>{{ r.approvedByName ?? c.dash }}</td>
              <td>@if (r.status === 'draft') { <span class="su-acts">
                <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="approve(r)">{{ s.approve }}</button>
                <button type="button" class="ww-btn ww-btn-sm" [disabled]="busy()" (click)="askWithdraw(r)">{{ s.withdraw }}</button></span> } @else { {{ c.dash }} }</td></tr>
          }</tbody></table></div>
      }
    } @else if (!error()) { <div class="ww-loading" role="status">{{ c.loading }}</div> }

    <div class="ww-card"><h2>{{ s.newTitle }}</h2>
      @if (formError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
      <form data-ww-form="step-up" class="ww-form" (submit)="$event.preventDefault(); save()" novalidate>
        <div class="su-row">
          <div class="ww-field" [class.is-invalid]="err()['type']"><label for="su-type">{{ s.type }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="su-type" name="recordTypeCode" (change)="type.set($any($event.target).value)">
              <option value="" [selected]="!type()">{{ s.chooseType }}</option>
              @for (t of types(); track t.code) { <option [value]="t.code" [selected]="type() === t.code">{{ t.name }}</option> }
            </select>@if (err()['type']) { <span class="ww-error">{{ err()['type'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="err()['mode']"><label for="su-mode">{{ s.mode }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="su-mode" name="stepUpMode" (change)="mode.set($any($event.target).value)">
              <option value="" [selected]="!mode()">{{ s.chooseMode }}</option>
              <option value="strict" [selected]="mode() === 'strict'">{{ s.strict }}</option>
              <option value="session_relaxed" [selected]="mode() === 'session_relaxed'">{{ s.session_relaxed }}</option>
            </select>@if (err()['mode']) { <span class="ww-error">{{ err()['mode'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="err()['from']"><label for="su-from">{{ s.from }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="su-from" name="effectiveFrom" type="date" [value]="from()" (input)="from.set($any($event.target).value)" />
            @if (err()['from']) { <span class="ww-error">{{ err()['from'] }}</span> }</div>
        </div>
        <div class="ww-field" [class.is-invalid]="err()['reason']"><label for="su-reason">{{ s.reason }} <span class="ww-req">{{ c.req }}</span></label>
          <textarea class="ww-textarea" id="su-reason" name="reason" rows="2" maxlength="1000" [value]="reason()" (input)="reason.set($any($event.target).value)"></textarea>
          @if (err()['reason']) { <span class="ww-error">{{ err()['reason'] }}</span> }</div>
        <div class="ww-formfoot"><button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.save }}</button></div>
      </form>
    </div>

    @if (withdrawing(); as w) {
      <ww-wo-dialog [heading]="s.withdrawTitle" [intro]="s.withdrawIntro" (dismissed)="closeWithdraw()">
        <form data-ww-form="step-up-withdraw" class="ww-form" (submit)="$event.preventDefault(); withdraw(w)" novalidate>
          @if (dialogError(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><p>{{ f }}</p></div> }
          <div class="ww-field" [class.is-invalid]="err()['wreason']"><label for="su-w-reason">{{ c.reason }} <span class="ww-req">{{ c.req }}</span></label>
            <textarea class="ww-textarea" id="su-w-reason" name="reason" rows="3" maxlength="1000" [value]="wReason()" (input)="wReason.set($any($event.target).value)"></textarea>
            @if (err()['wreason']) { <span class="ww-error">{{ err()['wreason'] }}</span> }</div>
          <div class="ww-formfoot"><button type="button" class="ww-btn" (click)="closeWithdraw()">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.withdraw }}</button></div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class StepUpPage implements OnInit {
  readonly s = sg.stepUp;
  readonly c = sg.common;
  private readonly api = inject(Api);
  private readonly dirty = inject(DirtyTracker);
  readonly session = inject(Session);
  readonly rows = signal<StepUpSetting[] | null>(null);
  readonly types = signal<TypeRef[]>([]);
  readonly error = signal<ApiError | null>(null);
  readonly actionError = signal<string | null>(null);
  readonly formError = signal<string | null>(null);
  readonly dialogError = signal<string | null>(null);
  readonly notice = signal<string | null>(null);
  readonly busy = signal(false);
  readonly err = signal<Record<string, string>>({});
  readonly type = signal('');
  readonly mode = signal('');
  readonly from = signal('');
  readonly reason = signal('');
  readonly withdrawing = signal<StepUpSetting | null>(null);
  readonly wReason = signal('');
  private readonly names = computed(() => new Map(this.types().map((t) => [t.code, t.name])));
  typeName = (r: StepUpSetting) => r.recordTypeName ?? this.names().get(r.recordTypeCode) ?? r.recordTypeCode;
  modeLabel = (m: string) => (m === 'session_relaxed' ? this.s.session_relaxed : m === 'strict' ? this.s.strict : m);
  statusLabel = (st: string) => ((this.s as Record<string, string>)[st] && ['approved', 'withdrawn', 'superseded'].includes(st) ? (this.s as Record<string, string>)[st] : st);

  ngOnInit(): void {
    void this.load();
    void this.loadTypes();
  }

  async load(): Promise<void> {
    this.error.set(null);
    try {
      this.rows.set(listOf<StepUpSetting>(await this.api.get<unknown>('/signing/step-up-settings')));
    } catch (e) {
      this.error.set(e as ApiError);
    }
  }

  private async loadTypes(): Promise<void> {
    try {
      this.types.set(listOf<TypeRef>(await this.api.get<unknown>('/pack-records/types')).map((t) => ({ code: t.code, name: t.name })));
    } catch {
      // the list still names each setting by its code
    }
  }

  async save(): Promise<void> {
    const e: Record<string, string> = {};
    if (!this.type()) e['type'] = this.s.typeRequired;
    if (!this.mode()) e['mode'] = this.s.modeRequired;
    if (!this.from()) e['from'] = this.s.fromRequired;
    if (this.reason().trim().length < 3) e['reason'] = this.c.reasonRequired;
    this.err.set(e);
    if (Object.keys(e).length || this.busy()) return;
    this.busy.set(true);
    this.formError.set(null);
    this.notice.set(null);
    try {
      await this.api.post('/signing/step-up-settings', { recordTypeCode: this.type(), stepUpMode: this.mode(), effectiveFrom: this.from(), reason: this.reason().trim() });
      this.dirty.clear('step-up');
      this.type.set('');
      this.mode.set('');
      this.from.set('');
      this.reason.set('');
      this.notice.set(this.s.drafted);
      await this.load();
    } catch (x) {
      this.formError.set(sentence(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }

  async approve(r: StepUpSetting): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.actionError.set(null);
    this.notice.set(null);
    try {
      await this.api.post(`/signing/step-up-settings/${r.id}/approve`, {});
      this.notice.set(this.s.approvedNotice);
      await this.load();
    } catch (x) {
      this.actionError.set(sentence(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }

  askWithdraw(r: StepUpSetting): void {
    this.dialogError.set(null);
    this.wReason.set('');
    this.err.set({});
    this.withdrawing.set(r);
  }

  closeWithdraw(): void {
    this.dirty.clear('step-up-withdraw');
    this.withdrawing.set(null);
  }

  async withdraw(r: StepUpSetting): Promise<void> {
    const reason = this.wReason().trim();
    this.err.set(reason.length < 3 ? { wreason: this.c.reasonRequired } : {});
    if (reason.length < 3 || this.busy()) return;
    this.busy.set(true);
    this.dialogError.set(null);
    try {
      await this.api.post(`/signing/step-up-settings/${r.id}/withdraw`, { reason });
      this.closeWithdraw();
      this.notice.set(this.s.withdrawnNotice);
      await this.load();
    } catch (x) {
      this.dialogError.set(sentence(x, this.c.failed));
    } finally {
      this.busy.set(false);
    }
  }
}
