import { ChangeDetectionStrategy, ChangeDetectorRef, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { wo } from '../../core/strings/work-orders';
import { w6 } from '../../core/strings/work-orders-r6a';
import { DirtyTracker } from '../../shell/dirty';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { StatusBadge } from '../../shell/table/status-badge';
import { ListFoot } from '../../shell/table/list-foot';
import { CreateAttempt } from './client-id';
import { WoDialog } from './dialog';
import { WOM_FAILURE_CODE_FORM, WOM_FAILURE_RETIRE_FORM } from './form-keys';
import { problemDetail } from './models';
import { itemsOf } from './models-r5a';
import { FAILURE_KINDS, FailureCode, OTHER_FAILURE_CODE } from './models-r6a';

interface ClassOption { id: string; label: string }

/** A code from a label: lower case letters, digits and underscores (the server checks it again). */
export function failureCodeOf(label: string): string {
  return label.trim().toLowerCase().normalize('NFKD').replace(/[^a-z0-9]+/g, '_').replace(/^_+|_+$/g, '').slice(0, 60);
}

/**
 * The Failure lists tab of scr-wom-status-reasons (WOM-20; Closeout spec 8.3; contract F97): the values of the six failure lists
 * (observed failure, cause, mechanism, failed component, how detected, remedy), generic or scoped to an asset class. List with a list
 * filter, Add (form wom-failure-code) and Retire with a reason (form wom-failure-retire). No delete: a retired value stays on old work
 * orders; the system value "Other" cannot be retired (the server says so). Changes need work_orders.administer. Layout follows
 * the reasons tabs of the same screen (UI Standard tables and dialogs).
 */
@Component({
  selector: 'ww-wo-failure-codes',
  imports: [StateBanner, StatusBadge, ListFoot, WoDialog],
  changeDetection: ChangeDetectionStrategy.OnPush,
  styles: [`:host{display:block;min-width:0} .ww-fc-bar{display:flex;flex-wrap:wrap;gap:var(--ww-s3);align-items:flex-end;margin-bottom:var(--ww-s3)}`],
  template: `
    <p class="ww-hint">{{ s.intro }}</p>
    <div class="ww-fc-bar">
      <div class="ww-field"><label for="fc-k">{{ s.kind }} <span class="ww-req">{{ c.opt }}</span></label>
        <select class="ww-select" id="fc-k" name="fc-k" (change)="kind.set($any($event.target).value)">
          <option value="" [selected]="!kind()">{{ s.allKinds }}</option>
          @for (k of kinds; track k) { <option [value]="k" [selected]="k === kind()">{{ kindName(k) }}</option> }
        </select></div>
      @if (canAdmin) { <button type="button" class="ww-btn ww-btn--primary" (click)="openAdd()">{{ s.add }}</button> }
    </div>
    @if (blocked(); as b) { <div class="ww-banner ww-banner--error" role="alert" id="fc-blocked" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ b }}</p></div></div> }
    @if (loadError(); as e) {
      <ww-state [error]="e" [what]="s.what" (retry)="load()" />
    } @else if (codes(); as list) {
      @if (!shown().length) {
        <div class="ww-empty"><h2>{{ s.empty }}</h2></div>
      } @else {
        <div class="ww-tablewrap ww-tablewrap--scroll"><table class="ww-table"><caption class="ww-sr">{{ s.caption }}</caption>
          <thead><tr><th scope="col">{{ s.label }}</th><th scope="col">{{ s.kind }}</th><th scope="col">{{ s.assetClass }}</th><th scope="col">{{ s.code }}</th>
            <th scope="col">{{ s.status }}</th><th scope="col">{{ s.actions }}</th></tr></thead>
          <tbody>@for (f of shown(); track f.id) {
            <tr><td>{{ label(f) }}@if (f.system) { <span class="ww-hint"> ({{ s.system }})</span> }</td><td>{{ kindName(f.kind) }}</td><td>{{ className(f.assetClassId) }}</td>
              <td><code>{{ f.code }}</code></td>
              <td><ww-status-badge [label]="f.active !== false ? c.active : c.retired" [tone]="f.active !== false ? 'success' : 'neutral'" /></td>
              <td>@if (canAdmin && f.active !== false && !f.system) {
                <button type="button" class="ww-btn ww-btn-sm" [attr.aria-label]="retireName(f)" [disabled]="busy()" (click)="openRetire(f)">{{ s.retire }}</button>
              }</td></tr>
          }</tbody></table></div>
        <ww-list-foot [shown]="shown().length" [total]="list.length" [noun]="s.noun" [showZone]="false" />
      }
    } @else {
      <div class="ww-loading" role="status">{{ s.loading }}</div>
    }

    @if (adding()) {
      <ww-wo-dialog [heading]="s.addTitle" (dismissed)="closeAdd()">
        <form class="ww-form" [attr.data-ww-form]="addKey" (submit)="$event.preventDefault(); save()" novalidate>
          <div class="ww-field" [class.is-invalid]="!!errors()['kind']"><label for="fa-k">{{ s.kind }} <span class="ww-req">{{ c.req }}</span></label>
            <select class="ww-select" id="fa-k" name="fa-k" (change)="newKind.set($any($event.target).value); attempt.reset()" [attr.aria-invalid]="!!errors()['kind']"
              [attr.aria-describedby]="errors()['kind'] ? 'fa-k-e' : null">
              <option value="" [selected]="!newKind()">{{ s.chooseKind }}</option>
              @for (k of kinds; track k) { <option [value]="k" [selected]="k === newKind()">{{ kindName(k) }}</option> }
            </select>
            @if (errors()['kind']) { <span class="ww-error" id="fa-k-e">{{ errors()['kind'] }}</span> }</div>
          <div class="ww-field" [class.is-invalid]="!!errors()['label']"><label for="fa-l">{{ s.label }} <span class="ww-req">{{ c.req }}</span></label>
            <input class="ww-input" id="fa-l" name="fa-l" type="text" maxlength="200" [value]="newLabel()" (input)="newLabel.set($any($event.target).value); attempt.reset()"
              [attr.aria-invalid]="!!errors()['label']" [attr.aria-describedby]="errors()['label'] ? 'fa-l-h fa-l-e' : 'fa-l-h'" />
            <span class="ww-hint" id="fa-l-h">{{ s.code }}: <code>{{ codePreview() }}</code>. {{ s.codeHint }}</span>
            @if (errors()['label']) { <span class="ww-error" id="fa-l-e">{{ errors()['label'] }}</span> }</div>
          <div class="ww-field"><label for="fa-c">{{ s.assetClass }} <span class="ww-req">{{ c.opt }}</span></label>
            <select class="ww-select" id="fa-c" name="fa-c" (change)="newClass.set($any($event.target).value); attempt.reset()">
              <option value="" [selected]="!newClass()">{{ s.generic }}</option>
              @for (k of classes(); track k.id) { <option [value]="k.id" [selected]="k.id === newClass()">{{ k.label }}</option> }
            </select></div>
          @if (failure(); as f) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ f }}</p></div></div> }
          <div class="ww-dialog-actions">
            <button type="button" class="ww-btn" (click)="closeAdd()">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--primary" [disabled]="busy()">{{ s.add }}</button>
          </div>
        </form>
      </ww-wo-dialog>
    }
    @if (retiring(); as f) {
      <ww-wo-dialog [heading]="retireTitle(f)" [intro]="s.retireIntro" (dismissed)="closeRetire()">
        <form class="ww-form" [attr.data-ww-form]="retireKey" (submit)="$event.preventDefault(); retire(f)" novalidate>
          <div class="ww-field" [class.is-invalid]="!!errors()['reason']"><label for="fr-r">{{ s.retireReason }} <span class="ww-req">{{ c.req }}</span></label>
            <textarea class="ww-input ww-textarea" id="fr-r" name="fr-r" rows="2" maxlength="500" [value]="reason()" (input)="reason.set($any($event.target).value)"
              [attr.aria-invalid]="!!errors()['reason']" [attr.aria-describedby]="errors()['reason'] ? 'fr-r-e' : null"></textarea>
            @if (errors()['reason']) { <span class="ww-error" id="fr-r-e">{{ errors()['reason'] }}</span> }</div>
          @if (failure(); as x) { <div class="ww-banner ww-banner--error" role="alert"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ x }}</p></div></div> }
          <div class="ww-dialog-actions">
            <button type="button" class="ww-btn" (click)="closeRetire()">{{ c.cancel }}</button>
            <button type="submit" class="ww-btn ww-btn--danger" [disabled]="busy()">{{ s.retireSave }}</button>
          </div>
        </form>
      </ww-wo-dialog>
    }
  `,
})
export class WoFailureCodes implements OnInit {
  readonly s = w6.failures;
  readonly c = wo.common;
  readonly kinds = FAILURE_KINDS;
  readonly addKey = WOM_FAILURE_CODE_FORM;
  readonly retireKey = WOM_FAILURE_RETIRE_FORM;
  private readonly api = inject(Api);
  private readonly session = inject(Session);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly cdr = inject(ChangeDetectorRef);
  readonly canAdmin = this.session.can('work_orders.administer');
  readonly attempt = new CreateAttempt();

  readonly codes = signal<FailureCode[] | null>(null);
  readonly classes = signal<ClassOption[]>([]);
  readonly loadError = signal<ApiError | null>(null);
  readonly kind = signal('');
  readonly busy = signal(false);
  readonly blocked = signal<string | null>(null);
  readonly adding = signal(false);
  readonly retiring = signal<FailureCode | null>(null);
  readonly newKind = signal('');
  readonly newLabel = signal('');
  readonly newClass = signal('');
  readonly reason = signal('');
  readonly errors = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);

  readonly shown = computed(() => {
    const k = this.kind();
    const order = new Map<string, number>(FAILURE_KINDS.map((x, i) => [x, i]));
    return (this.codes() ?? []).filter((f) => !k || f.kind === k)
      .sort((a, b) => (order.get(a.kind) ?? 9) - (order.get(b.kind) ?? 9) || (a.code === OTHER_FAILURE_CODE ? 1 : 0) - (b.code === OTHER_FAILURE_CODE ? 1 : 0) || a.label.localeCompare(b.label));
  });
  readonly codePreview = computed(() => failureCodeOf(this.newLabel()) || '-');

  kindName = (k: string) => w6.kinds[k] ?? k;
  label = (f: FailureCode) => (f.code === OTHER_FAILURE_CODE ? w6.closeout.other : f.label);
  className = (id: string | null | undefined) => (id ? (this.classes().find((x) => x.id === id)?.label ?? id) : this.s.generic);
  retireName = (f: FailureCode) => fmt(this.s.retireNamed, { name: `${this.kindName(f.kind)} ${f.label}` });
  retireTitle = (f: FailureCode) => fmt(this.s.retireTitle, { name: f.label });

  ngOnInit(): void {
    void this.load();
    void this.loadClasses();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    try {
      // administrators read every value (retired too); a reader without work_orders.administer sees the offered (active) values
      const path = this.canAdmin ? '/admin/failure-codes' : '/work-orders/failure-codes';
      this.codes.set(itemsOf<FailureCode>(await this.api.get<unknown>(path)));
    } catch (x) {
      this.loadError.set(x as ApiError);
    }
  }

  private async loadClasses(): Promise<void> {
    try {
      const lk = await this.api.get<{ classes?: { id: string; label: string; active?: boolean }[] }>('/assets/lookups');
      this.classes.set((lk.classes ?? []).filter((x) => x.active !== false).map((x) => ({ id: x.id, label: x.label })));
    } catch {
      this.classes.set([]);
    }
  }

  openAdd(): void {
    this.newKind.set(this.kind());
    this.newLabel.set('');
    this.newClass.set('');
    this.errors.set({});
    this.failure.set(null);
    this.attempt.reset();
    this.adding.set(true);
    this.cdr.detectChanges();
  }

  closeAdd(): void {
    this.dirty.clear(this.addKey);
    this.newLabel.set('');
    this.adding.set(false);
  }

  async save(): Promise<void> {
    if (this.busy()) return;
    const label = this.newLabel().trim();
    const e: Record<string, string> = {};
    if (!this.newKind()) e['kind'] = this.s.kindRequired;
    if (!label || !failureCodeOf(label)) e['label'] = this.s.labelRequired;
    else if (label.length > 200) e['label'] = fmt(this.c.tooLong, { max: 200 });
    this.errors.set(e);
    if (Object.keys(e).length) return;
    this.busy.set(true);
    this.failure.set(null);
    try {
      await this.api.post('/admin/failure-codes', { kind: this.newKind(), code: failureCodeOf(label), label, assetClassId: this.newClass() || null }, this.attempt.headers());
      this.attempt.reset();
      this.closeAdd();
      this.toast.show(fmt(this.s.saved, { name: label }));
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const f = x.fieldErrors();
      const fe: Record<string, string> = {};
      if (f['label'] || f['code']) fe['label'] = f['label'] ?? f['code'];
      if (f['kind']) fe['kind'] = f['kind'];
      if (Object.keys(fe).length) this.errors.set(fe);
      else this.failure.set(problemDetail(x) || this.c.notSavedBody);
    } finally {
      this.busy.set(false);
    }
  }

  openRetire(f: FailureCode): void {
    this.reason.set('');
    this.errors.set({});
    this.failure.set(null);
    this.blocked.set(null);
    this.retiring.set(f);
    this.cdr.detectChanges();
  }

  closeRetire(): void {
    this.dirty.clear(this.retireKey);
    this.reason.set('');
    this.retiring.set(null);
  }

  async retire(f: FailureCode): Promise<void> {
    if (this.busy()) return;
    const reason = this.reason().trim();
    if (!reason) {
      this.errors.set({ reason: wo.detail.reasonRequired });
      return;
    }
    this.busy.set(true);
    this.failure.set(null);
    try {
      await this.api.post(`/admin/failure-codes/${f.id}/retire`, { reason });
      this.closeRetire();
      this.toast.show(fmt(this.s.retiredDone, { name: f.label }));
      await this.load();
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = x.fieldErrors();
      if (fe['reason']) this.errors.set({ reason: fe['reason'] });
      else this.failure.set(problemDetail(x) || this.c.notSavedBody);
    } finally {
      this.busy.set(false);
    }
  }
}
