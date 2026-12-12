import { ChangeDetectionStrategy, Component, OnInit, computed, inject, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Api, ApiError } from '../../core/api';
import { fmt } from '../../core/i18n';
import { Session } from '../../core/session';
import { calc } from '../../core/strings/calculations';
import { DirtyTracker } from '../../shell/dirty';
import { StatusBadge } from '../../shell/table/status-badge';
import { Toast } from '../../shell/toast';
import { StateBanner } from '../../shell/ui';
import { CalcFields, checkFields } from './calc-fields';
import { setTone } from './calc-list';
import { CALC_SET_FORM } from './form-keys';
import { CalcDescriptor, CalcParameterSet, calcKey, calcLabel, fieldErrorsOf, itemsOf, labelOf, parametersOf } from './models';

/** Fields of the set form that the server may name in a 422 (others are listed in the banner). */
const SET_FIELDS = ['code', 'calculation', 'calculationVersion', 'citation', 'effectiveFrom', 'effectiveTo', 'packCode'];

/**
 * scr-calc-parameter-set-form (/admin/calculations/sets/new and /admin/calculations/sets/:id; PEN-06-AC4). A new set is drafted with
 * "Save draft" (calculations.edit): its code, the calculation and version, the calculation's declared parameters typed as text, the
 * citation and the effective dates; the server stores it as a draft. A stored set is shown read only (a set is never edited: a change is a
 * new set) with its status; "Approve" (calculations.approve) is offered to another person than the author only, and "Withdraw"
 * (calculations.edit) takes a draft or an approved set out of use.
 */
@Component({
  selector: 'ww-calc-set',
  imports: [RouterLink, StatusBadge, StateBanner, CalcFields],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <nav class="ww-crumbs" aria-label="Breadcrumb"><ol><li>{{ c.crumb }}</li><li><a routerLink="/admin/calculations">{{ c.list }}</a></li>
      <li aria-current="page">{{ view()?.code ?? (isNew() ? s.newTitle : s.title) }}</li></ol></nav>
    <div class="ww-pagehead"><div><h1 id="page-h" tabindex="-1">{{ isNew() ? s.newTitle : s.title }}</h1><p class="ww-sub">{{ s.intro }}</p></div></div>
    @if (loadError(); as e) {
      @if (e.kind === 'not-found') { <div class="ww-empty"><h2>{{ s.notFound }}</h2></div> }
      @else { <ww-state [error]="e" [what]="s.what" (retry)="load()" /> }
    } @else if (ready()) {
      @if (failure(); as f) {
        <div class="ww-banner ww-banner--error" role="alert" id="cs-fail" tabindex="-1"><span class="ww-banner-ico" aria-hidden="true">&#10006;</span><div><p>{{ f }}</p></div></div>
      }
      @if (view(); as v) {
        <section class="ww-card" aria-labelledby="cs-h">
          <h2 id="cs-h">{{ v.code }}</h2>
          <dl class="ww-kv">
            <dt>{{ s.status }}</dt><dd><ww-status-badge [label]="status(v.status)" [tone]="tone(v.status)" /></dd>
            <dt>{{ s.calculation }}</dt><dd>{{ v.calculation }} v{{ v.calculationVersion }}</dd>
            <dt>{{ s.setVersion }}</dt><dd>v{{ v.setVersion }}</dd>
            @for (p of paramList(v); track p.name) { <dt>{{ p.label }}</dt><dd>{{ p.value }}</dd> }
            <dt>{{ s.citation }}</dt><dd>{{ v.citation }}</dd>
            <dt>{{ s.effectiveFrom }}</dt><dd>{{ v.effectiveFrom }}</dd>
            <dt>{{ s.effectiveTo }}</dt><dd>{{ v.effectiveTo ?? c.dash }}</dd>
            @if (v.packCode) { <dt>{{ s.pack }}</dt><dd>{{ v.packCode }}</dd> }
            <dt>{{ s.createdBy }}</dt><dd>{{ v.createdByName ?? (mine() ? s.you : s.other) }}</dd>
            @if (v.approvedAt || v.approvedBy) { <dt>{{ s.approvedBy }}</dt><dd>{{ v.approvedByName ?? (v.approvedBy === me ? s.you : s.other) }}@if (v.approvedAt) { , {{ v.approvedAt }} }</dd> }
          </dl>
          <p class="ww-hint">{{ s.readOnly }}</p>
          <div class="ww-actions">
            @if (!mine()) {
              <button type="button" class="ww-btn ww-btn--primary" [disabled]="busy() || !!approveWhy()" [attr.aria-describedby]="approveWhy() ? 'cs-why-approve' : null" (click)="approve()">{{ s.approve }}</button>
            }
            <button type="button" class="ww-btn" [disabled]="busy() || !!withdrawWhy()" [attr.aria-describedby]="withdrawWhy() ? 'cs-why-withdraw' : null" (click)="withdraw()">{{ s.withdraw }}</button>
          </div>
          @if (mine() && v.status === 'draft') { <span class="ww-btn-why">{{ s.ownDraft }}</span> }
          @if (!mine() && approveWhy(); as why) { <span class="ww-btn-why" id="cs-why-approve">{{ s.approve }}: {{ why }}</span> }
          @if (withdrawWhy(); as why) { <span class="ww-btn-why" id="cs-why-withdraw">{{ s.withdraw }}: {{ why }}</span> }
        </section>
      } @else {
        @let d = draft();
        @let e = errors();
        <form class="ww-form" [attr.data-ww-form]="k.CALC_SET_FORM" [attr.aria-label]="s.formLabel" (submit)="$event.preventDefault(); save()" novalidate>
          <fieldset class="ww-fieldset" [disabled]="!canEdit"><legend class="ww-sr">{{ s.formLabel }}</legend>
            <div class="ww-field" [class.is-invalid]="e['code']"><label for="cs-code">{{ s.code }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="cs-code" type="text" maxlength="120" autocomplete="off" [value]="d.code" (input)="set('code', $any($event.target).value)"
                [attr.aria-invalid]="e['code'] ? 'true' : null" aria-describedby="cs-code-h cs-code-e" />
              <span class="ww-hint" id="cs-code-h">{{ s.codeHint }}</span>
              @if (e['code']) { <span class="ww-error" id="cs-code-e">{{ e['code'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['calculation']"><label for="cs-calc">{{ s.calculation }} <span class="ww-req">{{ c.req }}</span></label>
              <select class="ww-select" id="cs-calc" (change)="chooseCalc($any($event.target).value)" [attr.aria-invalid]="e['calculation'] ? 'true' : null" aria-describedby="cs-calc-e">
                <option value="" [selected]="!d.calc">{{ s.choose }}</option>
                @for (x of calcs(); track key(x)) { <option [value]="key(x)" [selected]="key(x) === d.calc">{{ label(x) }}</option> }
              </select>
              @if (e['calculation']) { <span class="ww-error" id="cs-calc-e">{{ e['calculation'] }}</span> }</div>
            @if (paramFields().length) {
              <p class="ww-hint">{{ s.parametersHint }}</p>
              <ww-calc-fields prefix="cs-p" [fields]="paramFields()" [values]="params()" [errors]="e" (changed)="setParam($event.name, $event.value)" />
            }
            <div class="ww-field" [class.is-invalid]="e['citation']"><label for="cs-cit">{{ s.citation }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="cs-cit" type="text" maxlength="500" [value]="d.citation" (input)="set('citation', $any($event.target).value)"
                [attr.aria-invalid]="e['citation'] ? 'true' : null" aria-describedby="cs-cit-e" />
              @if (e['citation']) { <span class="ww-error" id="cs-cit-e">{{ e['citation'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['effectiveFrom']"><label for="cs-from">{{ s.effectiveFrom }} <span class="ww-req">{{ c.req }}</span></label>
              <input class="ww-input" id="cs-from" type="date" [value]="d.effectiveFrom" (input)="set('effectiveFrom', $any($event.target).value)"
                [attr.aria-invalid]="e['effectiveFrom'] ? 'true' : null" aria-describedby="cs-from-e" />
              @if (e['effectiveFrom']) { <span class="ww-error" id="cs-from-e">{{ e['effectiveFrom'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['effectiveTo']"><label for="cs-to">{{ s.effectiveTo }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="cs-to" type="date" [value]="d.effectiveTo" (input)="set('effectiveTo', $any($event.target).value)"
                [attr.aria-invalid]="e['effectiveTo'] ? 'true' : null" aria-describedby="cs-to-h cs-to-e" />
              <span class="ww-hint" id="cs-to-h">{{ s.effectiveToHint }}</span>
              @if (e['effectiveTo']) { <span class="ww-error" id="cs-to-e">{{ e['effectiveTo'] }}</span> }</div>
            <div class="ww-field" [class.is-invalid]="e['packCode']"><label for="cs-pack">{{ s.pack }} <span class="ww-req">{{ c.opt }}</span></label>
              <input class="ww-input" id="cs-pack" type="text" maxlength="60" [value]="d.packCode" (input)="set('packCode', $any($event.target).value)"
                [attr.aria-invalid]="e['packCode'] ? 'true' : null" aria-describedby="cs-pack-e" />
              @if (e['packCode']) { <span class="ww-error" id="cs-pack-e">{{ e['packCode'] }}</span> }</div>
          </fieldset>
          <div class="ww-formfoot">
            <button class="ww-btn ww-btn--primary" type="submit" [disabled]="busy() || !canEdit" [attr.aria-describedby]="canEdit ? null : 'cs-why'">{{ s.saveDraft }}</button>
            <button class="ww-btn" type="button" (click)="cancel()">{{ c.cancel }}</button>
            @if (!canEdit) { <span class="ww-btn-why" id="cs-why">{{ s.needEdit }}</span> }
            @if (busy()) { <span role="status" class="ww-loading">{{ c.saving }}</span> }
          </div>
        </form>
      }
    } @else {
      <div class="ww-card" role="status" aria-live="polite"><div class="ww-loading">{{ c.loading }}</div></div>
    }
  `,
})
export class CalcSet implements OnInit {
  readonly s = calc.set;
  readonly c = calc.common;
  readonly k = { CALC_SET_FORM };
  private readonly api = inject(Api);
  private readonly route = inject(ActivatedRoute);
  private readonly router = inject(Router);
  private readonly title = inject(Title);
  private readonly dirty = inject(DirtyTracker);
  private readonly toast = inject(Toast);
  private readonly session = inject(Session);
  readonly canEdit = this.session.can('calculations.edit');
  readonly canApprove = this.session.can('calculations.approve');
  readonly me = this.session.me()?.user.id ?? '';

  readonly id = signal<string | null>(null);
  readonly isNew = computed(() => !this.id());
  readonly ready = signal(false);
  readonly loadError = signal<ApiError | null>(null);
  readonly view = signal<CalcParameterSet | null>(null);
  readonly calcs = signal<CalcDescriptor[]>([]);
  readonly allSets = signal<CalcParameterSet[]>([]);
  readonly draft = signal({ code: '', calc: '', citation: '', effectiveFrom: '', effectiveTo: '', packCode: '' });
  readonly params = signal<Record<string, string>>({});
  readonly errors = signal<Record<string, string>>({});
  readonly failure = signal<string | null>(null);
  readonly busy = signal(false);

  readonly chosen = computed(() => this.calcs().find((x) => calcKey(x) === this.draft().calc));
  readonly paramFields = computed(() => parametersOf(this.chosen(), this.allSets()));
  readonly mine = computed(() => !!this.view() && this.view()!.createdBy === this.me);
  readonly approveWhy = computed(() => {
    const v = this.view();
    if (!v) return '';
    if (!this.canApprove) return this.s.needApprove;
    if (v.status !== 'draft') return this.s.notDraft;
    return '';
  });
  readonly withdrawWhy = computed(() => {
    const v = this.view();
    if (!v) return '';
    if (!this.canEdit) return this.s.needEdit;
    if (v.status !== 'draft' && v.status !== 'approved') return calc.statuses[v.status] ?? v.status;
    return '';
  });

  key = calcKey;
  label = calcLabel;
  status = (v: string) => calc.statuses[v] ?? v;
  tone = setTone;
  paramList = (v: CalcParameterSet) => Object.entries(v.parameters ?? {}).map(([name, value]) => ({ name, label: labelOf(name), value }));

  ngOnInit(): void {
    this.id.set(this.route.snapshot.paramMap.get('id'));
    this.title.setTitle(this.isNew() ? this.s.newPageTitle : this.s.pageTitle);
    void this.load();
  }

  async load(): Promise<void> {
    this.loadError.set(null);
    const id = this.id();
    try {
      if (id) {
        this.view.set(await this.api.get<CalcParameterSet>(`/calculations/parameter-sets/${id}`));
      } else {
        const [list, sets] = await Promise.all([
          this.api.get<CalcDescriptor[] | { items: CalcDescriptor[] }>('/calculations'),
          this.api.get<CalcParameterSet[] | { items: CalcParameterSet[] }>('/calculations/parameter-sets').catch(() => [] as CalcParameterSet[]),
        ]);
        this.calcs.set(itemsOf(list));
        this.allSets.set(itemsOf(sets));
      }
      this.ready.set(true);
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.loadError.set(x);
    }
  }

  set(key: 'code' | 'citation' | 'effectiveFrom' | 'effectiveTo' | 'packCode', value: string): void {
    this.draft.set({ ...this.draft(), [key]: value });
  }

  chooseCalc(key: string): void {
    this.draft.set({ ...this.draft(), calc: key });
    this.params.set({});
  }

  setParam(name: string, value: string): void {
    this.params.set({ ...this.params(), [name]: value });
  }

  private validate(): Record<string, string> {
    const d = this.draft();
    const e: Record<string, string> = {};
    if (!d.code.trim()) e['code'] = this.s.codeRequired;
    if (!this.chosen()) e['calculation'] = this.s.calcRequired;
    Object.assign(e, checkFields(this.paramFields(), this.params(), this.s.valueRequired));
    if (!d.citation.trim()) e['citation'] = this.s.citationRequired;
    if (!d.effectiveFrom) e['effectiveFrom'] = this.s.fromRequired;
    return e;
  }

  async save(): Promise<void> {
    if (this.busy() || !this.canEdit) return;
    const e = this.validate();
    this.errors.set(e);
    const n = Object.keys(e).length;
    this.failure.set(n ? (n === 1 ? this.s.fixOne : fmt(this.s.fix, { count: n })) : null);
    if (n) {
      setTimeout(() => document.getElementById('cs-fail')?.focus());
      return;
    }
    const d = this.draft();
    const ch = this.chosen()!;
    const parameters: Record<string, string> = {};
    for (const [k, v] of Object.entries(this.params())) if (v !== '') parameters[k] = v;
    this.busy.set(true);
    try {
      const res = await this.api.post<CalcParameterSet>('/calculations/parameter-sets', {
        code: d.code.trim(), calculation: ch.name, calculationVersion: ch.version, parameters, citation: d.citation.trim(), effectiveFrom: d.effectiveFrom,
        effectiveTo: d.effectiveTo || null, packCode: d.packCode.trim() || null,
      });
      this.dirty.clear(CALC_SET_FORM);
      this.toast.show(fmt(this.s.saved, { code: res.code }));
      // the stored set opens on its own page (status Draft; Approve is for another person)
      void this.router.navigate(['/admin/calculations/sets', res.id], { replaceUrl: true });
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      const fe = fieldErrorsOf(x);
      const known = new Set([...SET_FIELDS, ...this.paramFields().map((f) => f.name)]);
      const mapped: Record<string, string> = {};
      for (const [k, v] of Object.entries(fe)) if (known.has(k)) mapped[k === 'calculationVersion' ? 'calculation' : k] = v;
      this.errors.set(mapped);
      const other = Object.entries(fe).filter(([k]) => !known.has(k)).map(([, v]) => v);
      this.failure.set(`${this.s.notSaved}. ${[x.problem?.detail, ...other].filter(Boolean).join(' ')}`.trim());
      setTimeout(() => document.getElementById('cs-fail')?.focus());
    } finally {
      this.busy.set(false);
    }
  }

  approve(): Promise<void> {
    return this.act('approve', this.s.approved);
  }

  withdraw(): Promise<void> {
    return this.act('withdraw', this.s.withdrawn);
  }

  private async act(verb: 'approve' | 'withdraw', done: string): Promise<void> {
    const v = this.view();
    if (!v || this.busy()) return;
    this.failure.set(null);
    this.busy.set(true);
    try {
      const res = await this.api.post<CalcParameterSet>(`/calculations/parameter-sets/${v.id}/${verb}`, {});
      this.view.set(res);
      this.toast.show(fmt(done, { code: res.code }));
    } catch (x) {
      if (!(x instanceof ApiError)) throw x;
      this.failure.set(`${this.s.notChanged}. ${x.problem?.detail ?? Object.values(fieldErrorsOf(x))[0] ?? ''}`.trim());
    } finally {
      this.busy.set(false);
    }
  }

  cancel(): void {
    this.dirty.clear(CALC_SET_FORM);
    void this.router.navigate(['/admin/calculations']);
  }
}
