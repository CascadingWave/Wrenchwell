import { ChangeDetectionStrategy, Component, OnInit, inject, input, output, signal } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { whenIn } from '../records/common';
import { wo } from '../../core/strings/work-orders';
import { w6 } from '../../core/strings/work-orders-r6a';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { WOM_CLOSEOUT_DRAFT_FORM, WOM_CLOSEOUT_SETTINGS_FORM } from './form-keys';
import { WorkOrderTypeView, levelText, problemDetail } from './models';
import { FAILURE_FIELDS_RANGE, LOW_RISK_RANK_RANGE, REOPEN_WINDOW_RANGE } from './models-r6a';
import { w7 } from './strings-r7';

/** The organization's closeout settings (rule set workorders.closeout; Closeout spec 7). */
export interface CloseoutSettings {
  reopenWindowDays: number | null;
  verifierMayBeCreator: boolean | null;
  failureFieldsMax: number | null;
  lowRiskExcludedRankMax: number | null;
  version?: number | null;
  effectiveFrom?: string | null;
  rowVersion?: number | null;
  /** Run 7 CO-R7-3: the change waiting for a different administrator (the server decides who may approve: draftedByYou). */
  pendingDraft?: CloseoutPendingDraft | null;
}

export interface CloseoutPendingDraft {
  id: string;
  version: number;
  reopenWindowDays: number | null;
  verifierMayBeCreator: boolean | null;
  failureFieldsMax: number | null;
  lowRiskExcludedRankMax: number | null;
  effectiveFrom: string;
  draftedByName: string | null;
  draftedAt: string;
  draftedByYou: boolean;
}

interface Draft { reopen: string; fields: string; rank: string; creator: boolean }

function intIn(v: string, r: { min: number; max: number }): number | null {
  const t = v.trim();
  if (!/^\d+$/.test(t)) return null;
  const n = Number(t);
  return n >= r.min && n <= r.max ? n : null;
}

/**
 * The Closeout settings tab of scr-wom-type-list (WOM-03 AC2/AC5, WOM-28, WOM-29, WOM-31; Closeout spec 7; contract F90, F92, F97,
 * F98): per type the closeout level, Verification required and Regulated (edited with the type's own dialog, so one form owns a type),
 * and the organization's settings: the low-risk criticality rank, the creator exception, the reopen window and the number of failure
 * fields shown. Values come from the server (rule data); none is a default here. Changes need work_orders.administer and apply to
 * work orders completed from then on. Layout follows the type list and the UI Standard form rules.
 */
@Component({
  selector: 'ww-wo-closeout-settings',
  imports: [StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:block;min-width:0} td,th,p,dd{overflow-wrap:anywhere} .ww-cs-num{max-width:160px} .ww-cs-draft{border-left:4px solid var(--ww-warning);padding-left:var(--ww-s3);margin-bottom:var(--ww-s4)} .ww-cs-dl{display:grid;grid-template-columns:minmax(0,1fr) auto;gap:var(--ww-s1) var(--ww-s3)} .ww-cs-dl dd{margin:0}`],
  template: `
    <p class="ww-hint">{{ s.intro }}</p>
    <section class="ww-card" aria-labelledby="cs-types-h">
      <h2 id="cs-types-h">{{ s.perType }}</h2>
      <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.perTypeCaption }}</caption>
        <thead><tr><th scope="col">{{ s.type }}</th><th scope="col">{{ s.level }}</th><th scope="col">{{ s.verification }}</th><th scope="col">{{ s.regulated }}</th>
          <th scope="col"><span class="ww-sr">{{ s.edit }}</span></th></tr></thead>
        <tbody>@for (t of types(); track t.valueId) {
          <tr><td>{{ t.label }}</td><td>{{ level(t.closeoutLevel) }}</td><td>{{ yesNo(t.verificationRequired) }}</td><td>{{ yesNo(t.regulated) }}</td>
            <td>@if (canAdmin) { <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="editName(t)" (click)="edit.emit(t)">{{ s.edit }}</button> }</td></tr>
        }</tbody></table></div>
    </section>

    <section class="ww-card" aria-labelledby="cs-org-h">
      <h2 id="cs-org-h">{{ s.org }}</h2>
      @if (unavailable()) {
        <p role="status">{{ s.unavailable }}</p>
      } @else if (loadError(); as e) {
        <ww-state [error]="e" [what]="s.what" (retry)="load()" />
      } @else if (settings(); as cur) {
        @if (cur.version) { <p class="ww-hint">{{ sourceText(cur) }}</p> }
        @if (cur.pendingDraft; as pd) {
          <section class="ww-cs-draft" aria-labelledby="cs-draft-h">
            <h3 id="cs-draft-h">{{ t.heading }}</h3>
            <p>{{ draftBy(pd) }}</p>
            <dl class="ww-cs-dl">
              <dt>{{ s.lowRisk }}</dt><dd>{{ num(pd.lowRiskExcludedRankMax) }}</dd>
              <dt>{{ s.creator }}</dt><dd>{{ pd.verifierMayBeCreator === null ? t.unchanged : yesNo(pd.verifierMayBeCreator) }}</dd>
              <dt>{{ s.reopen }}</dt><dd>{{ num(pd.reopenWindowDays) }}</dd>
              <dt>{{ s.fieldsMax }}</dt><dd>{{ num(pd.failureFieldsMax) }}</dd>
            </dl>
            @if (pd.draftedByYou) { <p class="ww-hint">{{ t.yours }}</p> }
            @if (draftFailure(); as df) { <p class="ww-error" role="alert">{{ df }}</p> }
            @if (canAdmin && !rejecting()) {
              <div class="ww-formfoot">
                @if (!pd.draftedByYou) {
                  <button type="button" class="ww-btn ww-btn--primary" [disabled]="busy()" (click)="approve(pd)">{{ t.approve }}</button>
                  <button type="button" class="ww-btn" [disabled]="busy()" (click)="openReject()">{{ t.reject }}</button>
                } @else {
                  <button type="button" class="ww-btn" [disabled]="busy()" (click)="openReject()">{{ t.withdraw }}</button>
                }
              </div>
            }
            @if (rejecting()) {
              <form class="ww-form" [attr.data-ww-form]="draftFormKey" [attr.aria-label]="pd.draftedByYou ? t.withdraw : t.reject" (submit)="$event.preventDefault(); reject(pd)" novalidate>
                <div class="ww-field" [class.is-invalid]="!!reasonError()"><label for="cs-draft-reason">{{ t.reason }} <span class="ww-req">{{ c.req }}</span></label>
                  <textarea class="ww-input ww-textarea" id="cs-draft-reason" name="cs-draft-reason" rows="3" maxlength="1000" [value]="reason()" (input)="reason.set($any($event.target).value)"
                    [attr.aria-invalid]="!!reasonError()" [attr.aria-describedby]="reasonError() ? 'cs-draft-reason-e' : null"></textarea>
                  @if (reasonError(); as re) { <span class="ww-error" id="cs-draft-reason-e">{{ re }}</span> }</div>
                <div class="ww-formfoot">
                  <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ pd.draftedByYou ? t.withdraw : t.reject }}</button>
                  <button type="button" class="ww-btn" (click)="closeReject()">{{ c.cancel }}</button>
                </div>
              </form>
            }
          </section>
        }
        <form class="ww-form" [attr.data-ww-form]="formKey" [attr.aria-label]="s.org" (submit)="$event.preventDefault(); save(cur)" novalidate>
          <div class="ww-field" [class.is-invalid]="!!errors()['rank']"><label for="cs-rank">{{ s.lowRisk }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input ww-cs-num" id="cs-rank" name="cs-rank" type="text" inputmode="numeric" [value]="d().rank" [disabled]="!canAdmin" (input)="set('rank', $any($event.target).value)"
              [attr.aria-invalid]="!!errors()['rank']" [attr.aria-describedby]="errors()['rank'] ? 'cs-rank-h cs-rank-e' : 'cs-rank-h'" />
            <span class="ww-hint" id="cs-rank-h">{{ s.lowRiskHint }}</span>
            @if (errors()['rank']) { <span class="ww-error" id="cs-rank-e">{{ errors()['rank'] }}</span> }</div>
          <div class="ww-check"><input type="checkbox" id="cs-creator" name="cs-creator" [checked]="d().creator" [disabled]="!canAdmin" (change)="set('creator', $any($event.target).checked)"
            aria-describedby="cs-creator-h" /><label for="cs-creator">{{ s.creator }}</label></div>
          <p class="ww-hint" id="cs-creator-h">{{ s.creatorHint }}</p>
          <div class="ww-field" [class.is-invalid]="!!errors()['reopen']"><label for="cs-reopen">{{ s.reopen }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input ww-cs-num" id="cs-reopen" name="cs-reopen" type="text" inputmode="numeric" [value]="d().reopen" [disabled]="!canAdmin" (input)="set('reopen', $any($event.target).value)"
              [attr.aria-invalid]="!!errors()['reopen']" [attr.aria-describedby]="errors()['reopen'] ? 'cs-reopen-h cs-reopen-e' : 'cs-reopen-h'" />
            <span class="ww-hint" id="cs-reopen-h">{{ reopenHint }}</span>
            @if (errors()['reopen']) { <span class="ww-error" id="cs-reopen-e">{{ errors()['reopen'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!errors()['fields']"><label for="cs-fields">{{ s.fieldsMax }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input ww-cs-num" id="cs-fields" name="cs-fields" type="text" inputmode="numeric" [value]="d().fields" [disabled]="!canAdmin" (input)="set('fields', $any($event.target).value)"
              [attr.aria-invalid]="!!errors()['fields']" [attr.aria-describedby]="errors()['fields'] ? 'cs-fields-h cs-fields-e' : 'cs-fields-h'" />
            <span class="ww-hint" id="cs-fields-h">{{ fieldsHint }}</span>
            @if (errors()['fields']) { <span class="ww-error" id="cs-fields-e">{{ errors()['fields'] }}</span> }</div>
          @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ f }}</p></div></div> }
          @if (canAdmin) {
            <div class="ww-formfoot">
              <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.save }}</button>
              <button type="button" class="ww-btn" (click)="cancel(cur)">{{ c.cancel }}</button>
            </div>
          } @else { <p class="ww-hint">{{ c.readOnlyWhy }}</p> }
        </form>
      } @else {
        <div class="ww-loading" role="status">{{ s.loading }}</div>
      }
    </section>
  `,
})
export class WoCloseoutSettings implements OnInit {
  readonly types = input<WorkOrderTypeView[]>([]);
  readonly edit = output<WorkOrderTypeView>();
  readonly s = w6.settings;
  readonly c = wo.common;
  readonly formKey = WOM_CLOSEOUT_SETTINGS_FORM;
  readonly draftFormKey = WOM_CLOSEOUT_DRAFT_FORM;
  readonly t = w7.draft;
  readonly reopenHint = fmt(w6.settings.reopenHint, REOPEN_WINDOW_RANGE);
  readonly fieldsHint = fmt(w6.settings.fieldsMaxHint, FAILURE_FIELDS_RANGE);
  private readonly api = inject(Api);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly session = inject(Session);
  readonly canAdmin = this.session.can('work_orders.administer');

  readonly settings = signal<CloseoutSettings | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly unavailable = signal(false);
  readonly d = signal<Draft>({ reopen: '', fields: '', rank: '', creator: false });
  readonly errors = signal<Record<string, string>>({});
  /** Gate 4 item 41: an approve refused on the drafted values says so inside the pending draft region. */
  readonly draftFailure = signal<string | null>(null);
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);
  readonly rejecting = signal(false);
  readonly reason = signal('');
  readonly reasonError = signal<string | null>(null);

  level = (code: string | null) => levelText(code);
  yesNo = (b: boolean) => (b ? this.c.yes : this.c.no);
  editName = (t: WorkOrderTypeView) => fmt(this.s.editNamed, { name: t.label });
  sourceText = (cur: CloseoutSettings) => fmt(this.s.source, { v: cur.version ?? '', from: cur.effectiveFrom ?? '' });
  // REL-R7-2 (review item 9): the drafted time in the organization's zone (whenIn), not the UTC date of the ISO text
  draftBy = (pd: CloseoutPendingDraft) =>
    fmt(this.t.by, { name: pd.draftedByName || this.t.someone, at: whenIn(pd.draftedAt, this.session.me()?.organization.defaultTimeZone ?? 'UTC'), from: pd.effectiveFrom });
  num = (n: number | null) => (typeof n === 'number' ? String(n) : this.t.unchanged);

  ngOnInit(): void {
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    this.rejecting.set(false); // REL-R7-2 (review item 9): a reload never leaves a reject form open on the region it replaces
    try {
      this.show(await this.api.get<CloseoutSettings>('/work-orders/settings/closeout'));
    } catch (x) {
      if (x instanceof ApiError && (x.status === 404 || x.status === 405)) this.unavailable.set(true);
      else this.loadError.set(x as ApiError);
    }
  }

  /** REL-R7-2 (review item 10): the one way a server view replaces the screen (load, save and decide). */
  private show(view: CloseoutSettings): void {
    this.settings.set(view);
    this.d.set(this.draftOf(view));
  }

  /** The server answer of save or decide: the view when it is one, else a reload. */
  private async applyView(view: CloseoutSettings | null | undefined): Promise<void> {
    if (view && typeof view === 'object' && 'reopenWindowDays' in view) this.show(view);
    else await this.load();
  }

  private draftOf(cur: CloseoutSettings): Draft {
    const str = (n: number | null | undefined) => (typeof n === 'number' ? String(n) : '');
    return { reopen: str(cur.reopenWindowDays), fields: str(cur.failureFieldsMax), rank: str(cur.lowRiskExcludedRankMax), creator: cur.verifierMayBeCreator === true };
  }

  set<K extends keyof Draft>(k: K, v: Draft[K]): void {
    this.d.update((d) => ({ ...d, [k]: v }));
  }

  cancel(cur: CloseoutSettings): void {
    this.dirty.clear(this.formKey);
    this.d.set(this.draftOf(cur));
    this.errors.set({});
    this.failure.set(null);
  }

  async save(cur: CloseoutSettings): Promise<void> {
    if (this.busy() || !this.canAdmin) return;
    const d = this.d();
    const reopen = intIn(d.reopen, REOPEN_WINDOW_RANGE);
    const fields = intIn(d.fields, FAILURE_FIELDS_RANGE);
    const rank = intIn(d.rank, LOW_RISK_RANK_RANGE);
    const e: Record<string, string> = {};
    if (rank === null) e['rank'] = fmt(this.s.range, LOW_RISK_RANK_RANGE);
    if (reopen === null) e['reopen'] = fmt(this.s.range, REOPEN_WINDOW_RANGE);
    if (fields === null) e['fields'] = fmt(this.s.range, FAILURE_FIELDS_RANGE);
    this.errors.set(e);
    if (Object.keys(e).length) {
      setTimeout(() => document.getElementById(e['rank'] ? 'cs-rank' : e['reopen'] ? 'cs-reopen' : 'cs-fields')?.focus());
      return;
    }
    this.busy.set(true);
    this.failure.set(null);
    try {
      const saved = await this.api.put<CloseoutSettings>('/work-orders/settings/closeout', {
        reopenWindowDays: reopen, verifierMayBeCreator: d.creator, failureFieldsMax: fields, lowRiskExcludedRankMax: rank, rowVersion: cur.rowVersion ?? null,
      });
      this.dirty.clear(this.formKey);
      // REL-R7-2 (review item 9): "sent for approval" only for a draft this save created, not for a draft that was already waiting
      this.toast.show(saved?.pendingDraft && saved.pendingDraft.id !== cur.pendingDraft?.id ? this.t.sent : this.s.saved);
      await this.applyView(saved);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = this.valueErrors(x);
      if (Object.keys(fe).length) this.errors.set(fe);
      else this.failure.set(problemDetail(x) || this.c.notSavedBody);
    } finally {
      this.busy.set(false);
    }
  }

  /** The server's value errors keyed by this form's fields (save and approve). */
  private valueErrors(x: ApiError): Record<string, string> {
    const f = x.fieldErrors();
    const fe: Record<string, string> = {};
    if (f['reopenWindowDays']) fe['reopen'] = f['reopenWindowDays'];
    if (f['failureFieldsMax']) fe['fields'] = f['failureFieldsMax'];
    if (f['lowRiskExcludedRankMax']) fe['rank'] = f['lowRiskExcludedRankMax'];
    return fe;
  }

  openReject(): void {
    this.reason.set('');
    this.reasonError.set(null);
    this.rejecting.set(true);
    setTimeout(() => document.getElementById('cs-draft-reason')?.focus());
  }

  closeReject(): void {
    this.dirty.clear(this.draftFormKey);
    this.rejecting.set(false);
    this.reason.set('');
    this.reasonError.set(null);
    this.failure.set(null); // REL-R7-2 (review item 9)
  }

  async approve(pd: CloseoutPendingDraft): Promise<void> {
    await this.decide(() => this.api.post<CloseoutSettings>(`/work-orders/settings/closeout/${pd.id}/approve`, {}), this.t.approved);
  }

  async reject(pd: CloseoutPendingDraft): Promise<void> {
    const reason = this.reason().trim();
    if (!reason) {
      this.reasonError.set(this.t.reasonRequired);
      setTimeout(() => document.getElementById('cs-draft-reason')?.focus());
      return;
    }

    if (await this.decide(() => this.api.post<CloseoutSettings>(`/work-orders/settings/closeout/${pd.id}/reject`, { reason }), this.t.withdrawn)) this.closeReject();
  }

  private async decide(call: () => Promise<CloseoutSettings>, done: string): Promise<boolean> {
    if (this.busy() || !this.canAdmin) return false;
    this.busy.set(true);
    this.failure.set(null);
    this.draftFailure.set(null);
    try {
      const view = await call();
      this.toast.show(done);
      // REL-R7-2 (review item 9): the decided draft replaces the form's values, so its dirty key goes and no reject form stays open
      this.dirty.clear(this.formKey);
      this.rejecting.set(false);
      await this.applyView(view);
      return true;
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      // Review fix round 1 (8): the draft is gone or no longer open (404, 409): reload so no stale draft and dead buttons stay on screen;
      // review fix round 2 (28): the reject form is closed through closeReject (its dirty key and reason cleared); REL-R7-2 (review item 9):
      // closed first, since closeReject also clears the failure banner that the lines below set
      const gone = x.status === 404 || x.status === 409;
      if (gone) this.closeReject();
      const f = x.fieldErrors();
      // Review fix round 1 (7): a 422 on the start date (approve after the date passed) is shown, not lost
      // Review fix round 2 (28): an approve 422 on a drafted value is shown by its field
      const fe = this.valueErrors(x);
      if (f['reason']) this.reasonError.set(f['reason']);
      else if (Object.keys(fe).length) {
        this.errors.set(fe);
        this.draftFailure.set(this.t.notApproved);
      } else this.failure.set(f['effectiveFrom'] || problemDetail(x) || this.c.notSavedBody);
      if (gone) await this.load();
      return false;
    } finally {
      this.busy.set(false);
    }
  }
}
