import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { cus } from '../../core/strings/custody';
import { DirtyTracker } from '../../shell/dirty';
import { Saved } from '../../shell/feedback';
import { StateBanner } from '../../shell/ui';
import { whenIn } from '../records/common';
import { CUSTODY_CHECKIN_FORM } from './custody-forms';
import { AssetCustodyViewModel, CustodyConditionView, CustodyRecordView, FIELD_CODES, problemCode, siteDay, unitOf } from './custody-models';

/** The condition value that offers "also take this item out of service" (rule data: the custody_condition value damaged). */
const DAMAGED = 'damaged';

/**
 * scr-ast-custody-checkin (SCR-AST-021, AST-30 / INV-29): the record summary, Condition now (required), Notes, the
 * out-of-service option when the condition is Damaged (disabled with the reason without assets.edit), and a Reason
 * for the administrator path. An already returned record says who and when.
 */
@Component({
  selector: 'ww-custody-checkin',
  imports: [RouterLink, StateBanner],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li><a routerLink="/assets">{{ n.crumbAssets }}</a></li>
      <li><a routerLink="/assets/custody">{{ n.crumbCustody }}</a></li><li aria-current="page">{{ s.title }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (loadError(); as e) {
      @if (e.kind === 'not-found') {
        <div class="ww-empty"><h2>{{ c.notFoundTitle }}</h2><p>{{ c.notFoundBody }}</p></div>
      } @else if (e.kind === 'denied') {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
      } @else {
        <ww-state [error]="e" [what]="s.what" [unavailableTitle]="c.unavailableTitle" [unavailableBody]="c.unavailableBody" (retry)="load()" />
      }
    } @else if (noRecord()) {
      <div class="ww-empty"><h2>{{ s.notOutTitle }}</h2><p>{{ s.noOpenRecord }}</p></div>
    } @else if (rec(); as r) {
      @if (r.status !== 'out') {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.notOutTitle }}</h2><p>{{ returnedText(r) }}</p>
            <div class="ww-actions"><a class="ww-btn" [routerLink]="['/assets', r.assetId]">{{ c.openCustody }}</a></div></div></div>
      } @else if (!r.canCheckIn) {
        <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
          <div><h2>{{ s.deniedTitle }}</h2><p>{{ s.deniedBody }}</p></div></div>
      } @else {
        @if (r.overdue) {
          <div class="ww-banner ww-banner--hold" role="status"><span class="ww-banner-ico" aria-hidden="true">&#8505;</span>
            <div><h2>{{ lateTitle(r) }}</h2><p>{{ lateBody(r) }}</p></div></div>
        }
        @if (failure(); as f) {
          <div class="ww-banner ww-banner--error" role="alert" id="in-fail" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
            <div><h2>{{ f.title }}</h2><p>{{ f.body }}</p></div></div>
        }
        @if (summary()) {
          <div class="ww-banner ww-banner--error" role="alert" id="sum-h" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span>
            <div><h2>{{ summary() }}</h2><p>{{ c.fixBelow }}</p></div></div>
        }
        @let e = errors();
        <form class="ww-form" [attr.data-ww-form]="formKey" [attr.aria-label]="s.formLabel" (submit)="$event.preventDefault(); submit(r)" novalidate>
          <dl class="ww-kv">
            <dt>{{ s.asset }}</dt><dd>{{ r.assetShortCode }} {{ r.assetName }}</dd>
            <dt>{{ s.holder }}</dt><dd>{{ r.holderName ?? c.dash }}</dd>
            <dt>{{ s.checkedOut }}</dt><dd>{{ outLine(r) }}</dd>
            <dt>{{ s.dueBack }}</dt><dd>{{ day(r.dueBackAt, r) }}</dd>
          </dl>
          <div class="ww-field" [class.is-invalid]="e['condition']"><label for="ic">{{ s.conditionNow }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="ic" name="ic" [attr.aria-invalid]="!!e['condition']" aria-describedby="ic-e" (change)="condition.set($any($event.target).value)">
              <option value="" [selected]="!condition()">{{ c.conditionPlaceholder }}</option>
              @for (v of conditions(); track v.code) { <option [value]="v.code" [selected]="v.code === condition()">{{ v.label }}</option> }
            </select>
            @if (e['condition']) { <span class="ww-error" id="ic-e">{{ e['condition'] }}</span> }</div>
          @if (condition() === damaged) {
            <div class="ww-check"><input type="checkbox" id="ioos" name="ioos" [checked]="outOfService()" [disabled]="!canOutOfService" aria-describedby="ioos-h"
                (change)="outOfService.set($any($event.target).checked)" />
              <label for="ioos">{{ s.outOfService }}</label>
              <span class="ww-hint" id="ioos-h">{{ canOutOfService ? s.outOfServiceHint : s.outOfServiceWhy }}</span></div>
          }
          @if (needsReason(r)) {
            <div class="ww-field" [class.is-invalid]="e['reason']"><label for="ir">{{ s.reason }} <span class="ww-muted">{{ c.opt }}</span></label>
              <textarea class="ww-textarea" id="ir" name="ir" rows="3" maxlength="500" [value]="reason()" [attr.aria-invalid]="!!e['reason']" aria-describedby="ir-h ir-e"
                (input)="reason.set($any($event.target).value)"></textarea>
              <span class="ww-hint" id="ir-h">{{ s.reasonHint }}</span>
              @if (e['reason']) { <span class="ww-error" id="ir-e">{{ e['reason'] }}</span> }</div>
          }
          <div class="ww-field"><label for="in">{{ s.notes }} <span class="ww-muted">{{ c.opt }}</span></label>
            <textarea class="ww-textarea" id="in" name="in" rows="4" maxlength="1000" [value]="note()" aria-describedby="in-h" (input)="note.set($any($event.target).value)"></textarea>
            <span class="ww-hint" id="in-h">{{ s.notesHint }}</span></div>
          @if (busy()) { <div role="status" class="ww-loading">{{ s.saving }}</div> }
          <div class="ww-formfoot">
            <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy()">{{ s.submit }}</button>
            <button class="ww-btn" type="button" (click)="cancel()">{{ c.cancel }}</button>
          </div>
        </form>
      }
    } @else {
      <div class="ww-progress" aria-hidden="true"><i></i></div><div class="ww-loading" role="status">{{ c.loading }}</div>
    }
  `,
})
export class CustodyCheckInPage implements OnInit {
  readonly s = cus.checkin;
  readonly c = cus.common;
  readonly n = cus.checkout;
  readonly formKey = CUSTODY_CHECKIN_FORM;
  readonly damaged = DAMAGED;
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly saved = inject(Saved);

  /** Taking the asset out of service needs assets.edit (the server checks it at the asset's site). */
  readonly canOutOfService = this.session.can('assets.edit');
  readonly rec = signal<CustodyRecordView | null>(null);
  readonly loadError = signal<ApiError | null>(null);
  readonly noRecord = signal(false);
  readonly conditions = signal<CustodyConditionView[]>([]);
  readonly condition = signal('');
  readonly outOfService = signal(false);
  readonly reason = signal('');
  readonly note = signal('');
  readonly busy = signal(false);
  readonly errors = signal<Record<string, string>>({});
  readonly summary = signal<string | null>(null);
  readonly failure = signal<{ title: string; body: string } | null>(null);
  private id = '';
  private assetId: string | null = null;

  day = (iso: string, r: CustodyRecordView) => siteDay(iso, r.siteTimeZone);
  outLine = (r: CustodyRecordView) => fmt(this.s.checkedOutValue, { date: this.day(r.checkedOutAt, r), condition: this.conditionLabel(r.conditionOut) });
  conditionLabel = (code: string | null) => this.conditions().find((v) => v.code === code)?.label ?? code ?? this.c.dash;
  returnedText = (r: CustodyRecordView) =>
    r.checkedInByName
      ? fmt(this.s.notOutBody, { when: whenIn(r.checkedInAt, r.siteTimeZone), who: r.checkedInByName })
      : fmt(this.s.notOutBodyNoWho, { when: whenIn(r.checkedInAt, r.siteTimeZone) });
  lateTitle = (r: CustodyRecordView) => fmt(this.s.lateTitle, { days: r.daysOverdue ?? 0, unit: unitOf(r.daysOverdue ?? 0) });
  lateBody = (r: CustodyRecordView) => fmt(this.s.lateBody, { due: this.day(r.dueBackAt, r) });

  /**
   * RF2: the Reason field is offered, optional, to anyone who is neither the holder nor the person who checked it out. The
   * server requires it only when that person also lacks custody.edit at the record's site (the administrator path,
   * spec 8); the record view cannot tell, so the client never blocks a blank reason and shows the server's
   * custody_reason_required answer on this field.
   */
  needsReason(r: CustodyRecordView): boolean {
    const me = this.session.me()?.user.id;
    return r.holderUserId !== me && r.checkedOutBy !== me;
  }

  ngOnInit(): void {
    this.route.paramMap.subscribe((p) => {
      this.id = p.get('id') ?? '';
      this.assetId = this.route.snapshot.queryParamMap.get('asset');
      void this.load();
    });
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    this.noRecord.set(false);
    this.failure.set(null);
    try {
      if (!this.id && this.assetId) {
        // ?asset=<id> resolves the open record of that asset
        const view = await this.api.get<AssetCustodyViewModel>(`/assets/${this.assetId}/custody`);
        if (!view.current) {
          this.noRecord.set(true);
          return;
        }
        this.id = view.current.id;
        this.fill(view.current);
      } else {
        this.fill(await this.api.get<CustodyRecordView>(`/custody/${this.id}`));
      }
      void this.loadConditions();
      setTimeout(() => document.getElementById('page-h')?.focus());
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  private fill(r: CustodyRecordView): void {
    this.rec.set(r);
    this.assetId = r.assetId;
  }

  private async loadConditions(): Promise<void> {
    try {
      const list = await this.api.get<CustodyConditionView[]>('/custody/conditions');
      this.conditions.set(list);
      const out = this.rec()?.conditionOut;
      if (!this.condition() && out && list.some((v) => v.code === out)) this.condition.set(out); // usually comes back as it left
    } catch {
      this.conditions.set([]);
    }
  }

  async submit(r: CustodyRecordView): Promise<void> {
    if (this.busy()) return;
    this.failure.set(null);
    const errs: Record<string, string> = {};
    if (!this.condition()) errs['condition'] = this.c.conditionRequired;
    if (this.showErrors(errs)) return;
    this.busy.set(true);
    try {
      const done = await this.api.post<CustodyRecordView>(`/custody/${r.id}/check-in`, {
        conditionIn: this.condition(),
        conditionInNote: this.note().trim() || null,
        setOutOfService: this.condition() === DAMAGED && this.canOutOfService && this.outOfService(),
        returnReason: this.needsReason(r) ? this.reason().trim() || null : null,
        rowVersion: r.rowVersion,
      });
      this.saved.saved(fmt(this.s.done, { asset: done.assetShortCode, condition: this.conditionLabel(done.conditionIn ?? this.condition()) }));
      await this.router.navigate(['/assets', done.assetId]);
    } catch (x) {
      await this.fail(x);
    } finally {
      this.busy.set(false);
    }
  }

  /** A 409 (already returned) or 412 reloads the record, which then says who and when; field errors go to the fields. */
  private async fail(x: unknown): Promise<void> {
    if (!(x instanceof ApiError)) throw x;
    const code = problemCode(x);
    const detail = x.problem?.detail ?? '';
    if (code === 'custody_not_open' || x.status === 412) {
      await this.load();
      return;
    }
    const map: Record<string, string> = { conditionIn: 'condition', returnReason: 'reason' };
    const errs: Record<string, string> = {};
    for (const [k, msg] of Object.entries(x.fieldErrors())) if (map[k]) errs[map[k]] = msg;
    const fc = code ? FIELD_CODES[code] : undefined;
    if (fc?.field === 'condition' && !errs['condition']) errs['condition'] = detail || fc.text;
    if (code === 'custody_reason_required' && !errs['reason']) errs['reason'] = detail || this.s.reasonRequired;
    if (Object.keys(errs).length && this.showErrors(errs)) return;
    if (x.kind === 'denied') this.failure.set({ title: this.s.deniedTitle, body: detail || this.s.deniedBody });
    else this.failure.set({ title: this.s.notSavedTitle, body: detail || this.c.unavailableBody });
    setTimeout(() => document.getElementById('in-fail')?.focus());
  }

  private showErrors(errs: Record<string, string>): boolean {
    this.errors.set(errs);
    const n = Object.keys(errs).length;
    this.summary.set(n === 0 ? null : n === 1 ? this.c.fixField : fmt(this.c.fixFields, { count: n }));
    if (n) setTimeout(() => document.getElementById('sum-h')?.focus());
    return n > 0;
  }

  /** Cancel discards what was typed, so nothing is left unsaved and the leave prompt never fires. */
  cancel(): void {
    this.dirty.clear(this.formKey);
    const asset = this.rec()?.assetId ?? this.assetId;
    void this.router.navigate(asset ? ['/assets', asset] : ['/assets/custody']);
  }
}
